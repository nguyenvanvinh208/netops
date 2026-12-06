using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetOps.Api.Data;

namespace NetOps.Api.Services
{
    /// <summary>
    /// Vòng tự động của lớp hạ tầng (mỗi 30 giây), chạy độc lập với database:
    ///  1. Máy mất kết nối: Start/Restart → Redeploy → (tùy chính sách) Dựng lại – leo thang theo thời gian.
    ///  2. Container có công thức mà biến mất: tự cài lại (giữ volume dữ liệu).
    ///  3. Chụp công thức container định kỳ khi máy khỏe.
    ///  4. CPU/RAM cao kéo dài: đề xuất hoặc tự đổi lên cỡ máy kế tiếp (có trần, có thời gian nghỉ).
    ///  5. Container cần GPU mà máy không có GPU: đề xuất chuyển máy GPU (luôn chờ duyệt vì tốn tiền).
    /// </summary>
    public class InfraWorker : BackgroundService
    {
        private readonly InfraService _infra;
        private readonly InfraStore _store;
        private readonly SshRunner _ssh;
        private readonly MonitorState _state;
        private readonly IServiceScopeFactory _scopes;
        private readonly InfraOptions _o;
        private readonly ILogger<InfraWorker> _log;

        private class Incident { public DateTime Since; public int Level; public DateTime LevelAt; }
        private readonly Dictionary<int, Incident> _offline = new();
        private readonly Dictionary<string, DateTime> _missingSince = new();     // "serverId:name"
        private readonly Dictionary<int, DateTime> _lastCapture = new();
        private readonly Dictionary<int, DateTime> _gpuProposed = new();
        private DateTime _lastScale = DateTime.MinValue;

        public InfraWorker(InfraService infra, InfraStore store, SshRunner ssh, MonitorState state,
            IServiceScopeFactory scopes, IOptions<InfraOptions> o, ILogger<InfraWorker> log)
        {
            _infra = infra; _store = store; _ssh = ssh; _state = state; _scopes = scopes; _o = o.Value; _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            if (!_o.Enabled) return;
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch { return; }   // chờ vòng giám sát có số liệu
            await ReconcileAsync();
            while (!ct.IsCancellationRequested)
            {
                try { await CycleAsync(); }
                catch (Exception ex) { _log.LogError(ex, "Vòng hạ tầng lỗi"); }
                try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch { break; }
            }
        }

        /// <summary>Thao tác đang chạy khi API khởi động lại (vd đổi cỡ chính máy chạy API): kiểm tra kết quả thật.</summary>
        private async Task ReconcileAsync()
        {
            foreach (var a in _store.Interrupted())
            {
                string status = "Failed", note = "API khởi động lại giữa chừng; kiểm tra lại máy rồi thử lại nếu cần.";
                if (a.Kind is "resize" or "gpu" && a.ToSize != null)
                {
                    var (vm, _) = await _infra.VmStateAsync(_infra.VmOf(a.ServerId), fresh: true);
                    if (vm != null && string.Equals(vm.Size, a.ToSize, StringComparison.OrdinalIgnoreCase) && vm.Running)
                    { status = "Success"; note = $"Máy đã ở cỡ {vm.Size} và đang chạy (API khởi động lại trong lúc đổi cỡ – bình thường khi đổi cỡ chính máy chạy API)."; }
                }
                _store.Update(a.Id, x => { x.Status = status; x.FinishedAt = DateTime.UtcNow; x.Log.Add($"{DateTime.UtcNow:HH:mm:ss} {note}"); });
            }
        }

        private async Task CycleAsync()
        {
            var snaps = _state.All();
            if (snaps.Count == 0) return;
            var now = DateTime.UtcNow;

            foreach (var entry in _ssh.Servers.ToList())
            {
                var snap = snaps.FirstOrDefault(s => s.Id == entry.Id);
                if (snap == null) continue;
                var policy = _store.Policy(entry.Id);
                if (!snap.Online) { await OfflineAsync(entry, policy, now); continue; }

                // máy đã online lại sau sự cố
                if (_offline.Remove(entry.Id, out var inc) && inc.Level > 0)
                    _log.LogInformation("{Name} online trở lại sau {Min:0} phút", entry.Name, (now - inc.Since).TotalMinutes);

                // chụp công thức container định kỳ
                if (!_lastCapture.TryGetValue(entry.Id, out var lc) || now - lc > TimeSpan.FromMinutes(_o.SpecCaptureMinutes))
                {
                    _lastCapture[entry.Id] = now;
                    try { await _infra.CaptureSpecsAsync(entry.Id); } catch (Exception ex) { _log.LogWarning("Chụp công thức {Name} lỗi: {Msg}", entry.Name, ex.Message); }
                }

                if (policy.AutoReinstall) Missing(entry, snap, now);
                GpuNeed(entry, snap, now);
            }

            if (now - _lastScale > TimeSpan.FromMinutes(5))
            {
                _lastScale = now;
                try { await ScaleAsync(); } catch (Exception ex) { _log.LogInformation("Bỏ qua xét nâng cấp (DB lỗi?): {Msg}", ex.Message); }
            }
        }

        // ---------------------------------------------------------------- 1. máy mất kết nối
        private async Task OfflineAsync(ServerEntry e, ServerPolicy p, DateTime now)
        {
            if (!_offline.TryGetValue(e.Id, out var inc)) { inc = new Incident { Since = now, LevelAt = now }; _offline[e.Id] = inc; }
            if (!p.AutoRestart || e.AzureVm == "" || _infra.IsSelf(e.AzureVm)) return;
            if (_store.Pending(e.Id) != null) return;                  // đang có thao tác (vd đang dựng lại) -> chờ
            var down = now - inc.Since;
            var sinceLevel = now - inc.LevelAt;

            if (inc.Level == 0 && down >= TimeSpan.FromMinutes(_o.OfflineMinutesBeforeRestart))
            {
                var (vm, err) = await _infra.VmStateAsync(e.AzureVm, fresh: true);
                if (vm == null) { _log.LogWarning("{Name} offline, không đọc được máy ảo: {Err}", e.Name, err); return; }
                if (vm.PowerState is "starting" or "stopping" or "deallocating") return;   // Azure đang tự xử lý
                var kind = vm.Deallocated ? "start" : "restart";
                Bump(inc, now);
                _infra.Request(e.Id, kind, "auto",
                    $"Mất kết nối SSH {down.TotalMinutes:0} phút; máy ảo đang {vm.PowerState}.");
            }
            else if (inc.Level == 1 && sinceLevel >= TimeSpan.FromMinutes(_o.MinutesBeforeRedeploy))
            {
                Bump(inc, now);
                _infra.Request(e.Id, "redeploy", "auto",
                    $"Khởi động lại không giúp được (đã {down.TotalMinutes:0} phút): chuyển máy sang host vật lý khác.");
            }
            else if (inc.Level == 2 && sinceLevel >= TimeSpan.FromMinutes(_o.MinutesBeforeRebuild) && p.AutoRebuild)
            {
                Bump(inc, now);
                _infra.Request(e.Id, "rebuild", "auto",
                    $"Máy vẫn không phản hồi sau khởi động lại và redeploy ({down.TotalMinutes:0} phút): dựng lại máy, cài lại container, khôi phục dữ liệu.",
                    needApproval: p.RebuildApproval);
            }
        }

        private static void Bump(Incident inc, DateTime now) { inc.Level++; inc.LevelAt = now; }

        // ---------------------------------------------------------------- 2. container biến mất
        private void Missing(ServerEntry e, ServerSnapshot snap, DateTime now)
        {
            var present = snap.Containers.Select(c => c.Name).ToHashSet();
            var specs = _store.Specs(e.Id);
            var missing = new List<string>();
            foreach (var s in specs)
            {
                var key = e.Id + ":" + s.Name;
                if (present.Contains(s.Name)) { _missingSince.Remove(key); continue; }
                if (!_missingSince.TryGetValue(key, out var since)) { _missingSince[key] = now; continue; }
                if (now - since >= TimeSpan.FromMinutes(_o.MissingGraceMinutes)) missing.Add(s.Name);
            }
            if (missing.Count == 0 || _store.Pending(e.Id) != null) return;
            // đã thử cài lại mà vẫn lỗi trong 30 phút gần đây -> không lặp liên tục
            var recent = _store.Actions(20, e.Id).FirstOrDefault(a => a.Kind == "reinstall" && a.Trigger == "auto");
            if (recent != null && recent.Status == "Failed" && now - recent.CreatedAt < TimeSpan.FromMinutes(30)) return;
            _infra.Request(e.Id, "reinstall", "auto",
                $"Container {string.Join(", ", missing)} không còn trên máy (bị xóa hoặc mất khi máy hỏng).", param: "*");
            foreach (var m in missing) _missingSince.Remove(e.Id + ":" + m);
        }

        // ---------------------------------------------------------------- 5. thiếu GPU
        private void GpuNeed(ServerEntry e, ServerSnapshot snap, DateTime now)
        {
            if (e.AzureVm == "" || !string.IsNullOrEmpty(snap.Gpu)) return;
            var needs = _store.Specs(e.Id).Where(s => s.NeedsGpu).Select(s => s.Name).ToList();
            if (needs.Count == 0) return;
            if (_gpuProposed.TryGetValue(e.Id, out var at) && now - at < TimeSpan.FromHours(24)) return;
            if (_store.Pending(e.Id) != null) return;
            _gpuProposed[e.Id] = now;
            _infra.Request(e.Id, "gpu", "auto",
                $"Container {string.Join(", ", needs)} khai báo dùng GPU (--gpus) nhưng máy không có GPU.", needApproval: true);
        }

        // ---------------------------------------------------------------- 4. nâng cấp CPU / RAM
        private async Task ScaleAsync()
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var since = DateTime.UtcNow.AddMinutes(-_o.ScaleWindowMinutes);
            foreach (var e in _ssh.Servers.ToList())
            {
                var p = _store.Policy(e.Id);
                if (p.ScaleMode == "Off" || e.AzureVm == "" || _store.Pending(e.Id) != null) continue;
                var last = _store.LastFinished(e.Id, "resize");   // thất bại (vd hết hạn mức CPU) cũng phải nghỉ, không thử lại mỗi 5 phút
                if (last?.FinishedAt != null && DateTime.UtcNow - last.FinishedAt.Value < TimeSpan.FromMinutes(_o.ScaleCooldownMinutes)) continue;

                var rows = await db.MetricSamples.Where(m => m.ServerId == e.Id && m.At >= since).Select(m => new { m.Cpu, m.Ram }).ToListAsync();
                if (rows.Count < Math.Max(5, _o.ScaleWindowMinutes * 2 / 3)) continue;     // chưa đủ mẫu để kết luận
                // Quá tải KÉO DÀI: CPU ≥ ngưỡng trong ít nhất 80% số mẫu của cửa sổ (vd ≥ 12/15 phút).
                // (Bản cũ dùng P95: chỉ cần ~1 phút cao trong 15 phút là đủ -> một đợt tải ngắn cũng bị nâng cấp nhầm.)
                double hotShare = rows.Count(r => r.Cpu >= _o.ScaleCpuP95) / (double)rows.Count;
                var ramAvg = rows.Average(r => r.Ram);
                if (hotShare < 0.8 && ramAvg < _o.ScaleRamAvg) continue;

                var (vm, _) = await _infra.VmStateAsync(e.AzureVm, fresh: true);
                if (vm == null) continue;
                var ladder = _o.SizeLadder.ToList();
                int cur = ladder.FindIndex(s => string.Equals(s, vm.Size, StringComparison.OrdinalIgnoreCase));
                int max = ladder.FindIndex(s => string.Equals(s, p.MaxSize, StringComparison.OrdinalIgnoreCase));
                if (cur < 0 || cur + 1 >= ladder.Count || (max >= 0 && cur + 1 > max)) continue;    // không nằm trên thang hoặc đã chạm trần
                var reason = $"{_o.ScaleWindowMinutes} phút qua: CPU ≥ {_o.ScaleCpuP95}% trong {hotShare:P0} thời gian (cần ≥ 80%), RAM TB {ramAvg:0}% (ngưỡng {_o.ScaleRamAvg}%).";
                _infra.Request(e.Id, "resize", "auto", reason, toSize: ladder[cur + 1], needApproval: p.ScaleMode != "Auto");
            }
        }
    }
}
