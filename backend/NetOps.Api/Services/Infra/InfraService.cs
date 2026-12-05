using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using NetOps.Api.Data;
using NetOps.Api.Hubs;
using NetOps.Api.Models;

namespace NetOps.Api.Services
{
    /// <summary>
    /// Thực thi các thao tác hạ tầng: bật / khởi động lại / chuyển host (redeploy) máy ảo, đổi cỡ máy, chuyển sang máy GPU,
    /// cài lại container bị mất, dựng lại cả máy (giữ IP, cài Docker, dựng lại container, khôi phục DB từ Azure Blob),
    /// tạo và xóa server. Mỗi thao tác chạy nền, ghi nhật ký từng bước, báo qua SignalR + Telegram.
    /// Không phụ thuộc PostgreSQL (database nằm trên Server 2 – máy có thể đang được sửa); ghi audit vào DB khi có thể.
    /// </summary>
    public class InfraService
    {
        public static readonly string[] Kinds = { "start", "restart", "redeploy", "deallocate", "resize", "rebuild", "gpu", "reinstall", "create", "delete" };
        private static readonly Regex VmName = new(@"^[a-z][a-z0-9-]{2,40}$", RegexOptions.Compiled);
        private static readonly string[] Roles = { "App", "Database", "Web", "Docker" };

        private readonly InfraStore _store;
        private readonly AzureClient _az;
        private readonly SshRunner _ssh;
        private readonly MonitorState _state;
        private readonly BackupService _backup;
        private readonly RegistryOptions _reg;
        private readonly Notifier _notify;
        private readonly TelegramNotifier _tg;
        private readonly IServiceScopeFactory _scopes;
        private readonly IConfiguration _cfg;
        private readonly InfraOptions _o;
        private readonly ILogger<InfraService> _log;
        private readonly ConcurrentDictionary<string, (VmInfo? Vm, string? Error, DateTime At)> _vmCache = new();

        public InfraService(InfraStore store, AzureClient az, SshRunner ssh, MonitorState state, BackupService backup,
            IOptions<RegistryOptions> reg, Notifier notify, TelegramNotifier tg, IServiceScopeFactory scopes,
            IConfiguration cfg, IOptions<InfraOptions> o, ILogger<InfraService> log)
        {
            _store = store; _az = az; _ssh = ssh; _state = state; _backup = backup; _reg = reg.Value;
            _notify = notify; _tg = tg; _scopes = scopes; _cfg = cfg; _o = o.Value; _log = log;
        }

        public InfraOptions Options => _o;
        public AzureClient Azure => _az;
        public InfraStore Store => _store;
        public string VmOf(int serverId) => _ssh.Find(serverId)?.AzureVm ?? "";
        public bool IsSelf(string vm) => vm != "" && string.Equals(vm, _az.SelfVm, StringComparison.OrdinalIgnoreCase);

        // ================================================================== trạng thái máy ảo (có cache)
        public async Task<(VmInfo? Vm, string? Error)> VmStateAsync(string vm, bool fresh = false)
        {
            if (vm == "") return (null, null);
            // kết quả tốt giữ 60 giây; kết quả lỗi chỉ giữ 10 giây để tự hết lỗi nhanh khi Azure / quyền đã sẵn sàng
            if (!fresh && _vmCache.TryGetValue(vm, out var c) && DateTime.UtcNow - c.At < TimeSpan.FromSeconds(c.Vm != null ? 60 : 10)) return (c.Vm, c.Error);
            try
            {
                if (!await _az.EnsureReadyAsync()) return Cache(vm, null, _az.LastError);
                var info = await _az.GetVmAsync(vm);
                return Cache(vm, info, info == null ? "Không tìm thấy máy ảo " + vm + " trong resource group " + _az.ResourceGroup : null);
            }
            catch (Exception ex) { return Cache(vm, null, ex.Message); }
        }

        private (VmInfo?, string?) Cache(string vm, VmInfo? info, string? err)
        {
            _vmCache[vm] = (info, err, DateTime.UtcNow);
            return (info, err);
        }

        // ================================================================== tạo yêu cầu / duyệt
        /// <summary>
        /// Tạo 1 thao tác. needApproval = true -> chờ Admin duyệt (trạng thái AwaitingApproval).
        /// Trả về (thao tác, null) hoặc (null, lý do từ chối).
        /// </summary>
        public (InfraAction? Action, string? Error) Request(int serverId, string kind, string trigger, string reason,
            string? toSize = null, string? param = null, string? by = null, bool needApproval = false)
        {
            if (!Kinds.Contains(kind)) return (null, "Thao tác không hợp lệ.");
            var entry = kind == "create" ? null : _ssh.Find(serverId);
            if (kind != "create" && entry == null) return (null, "Không có server này.");
            if (kind != "create" && _store.Pending(serverId) is { } p)
                return (null, $"Server đang có thao tác #{p.Id} ({Title(p.Kind)}) {(p.Status == "AwaitingApproval" ? "chờ duyệt" : "đang chạy")}.");

            var vm = entry?.AzureVm ?? "";
            bool needsVm = kind is not ("reinstall" or "create");
            if (needsVm && vm == "") return (null, "Server chưa gắn với máy ảo Azure (đặt tên máy ảo trong chính sách server).");
            if (IsSelf(vm) && kind is "deallocate" or "rebuild" or "gpu" or "delete")
                return (null, "Đây là máy đang chạy API: không thể tự tắt hẳn / dựng lại / xóa chính nó. Watchdog trên Server 3 lo phần này.");
            if (kind == "delete" && entry is { Managed: false })
                return (null, "Chỉ xóa được server do NetOps tạo. Server trong cấu hình phải xóa trên Azure Portal.");
            if (kind == "resize" && (string.IsNullOrWhiteSpace(toSize) || !(_o.SizeLadder.Contains(toSize) || toSize == _o.GpuSize)))
                return (null, "Cỡ máy không nằm trong danh sách cho phép (Infra:SizeLadder).");

            var a = _store.AddAction(new InfraAction
            {
                ServerId = serverId,
                ServerName = entry?.Name ?? (kind == "create" ? CreateName(param) : ""),
                Kind = kind,
                Trigger = trigger,
                Status = needApproval ? "AwaitingApproval" : "Running",
                Title = Title(kind) + (toSize != null ? " → " + toSize : "") + (kind == "reinstall" && param != null && param != "*" ? " " + param : ""),
                Reason = reason,
                ToSize = kind == "gpu" ? _o.GpuSize : toSize,
                Param = param,
                RequestedBy = by ?? "system"
            });
            Announce(a, needApproval
                ? $"[NetOps] CẦN DUYỆT: {a.Title} trên {a.ServerName}\nLý do: {reason}\nMở app hoặc Web Admin → Hạ tầng để duyệt."
                : trigger == "auto" ? $"[NetOps] Tự động: {a.Title} trên {a.ServerName}\nLý do: {reason}" : null);
            if (!needApproval) Run(a.Id);
            return (a, null);
        }

        public string? Approve(int id, string by)
        {
            var a = _store.Action(id);
            if (a == null) return "Không tìm thấy thao tác.";
            if (a.Status != "AwaitingApproval") return "Thao tác không ở trạng thái chờ duyệt.";
            _store.Update(id, x => { x.Status = "Running"; x.ApprovedBy = by; x.Log.Add($"{DateTime.UtcNow:HH:mm:ss} {by} đã duyệt."); });
            Run(id);
            return null;
        }

        public string? Reject(int id, string by)
        {
            var a = _store.Update(id, x =>
            {
                if (x.Status != "AwaitingApproval") return;
                x.Status = "Rejected"; x.ApprovedBy = by; x.FinishedAt = DateTime.UtcNow;
                x.Log.Add($"{DateTime.UtcNow:HH:mm:ss} {by} đã từ chối.");
            });
            if (a == null) return "Không tìm thấy thao tác.";
            if (a.Status != "Rejected") return "Thao tác không ở trạng thái chờ duyệt.";
            Announce(a, null);
            return null;
        }

        public static string Title(string kind) => kind switch
        {
            "start" => "Bật máy ảo",
            "restart" => "Khởi động lại máy ảo",
            "redeploy" => "Chuyển máy ảo sang host khác",
            "deallocate" => "Tắt hẳn máy ảo",
            "resize" => "Đổi cỡ máy",
            "rebuild" => "Dựng lại server",
            "gpu" => "Chuyển sang máy GPU",
            "reinstall" => "Cài lại container",
            "create" => "Tạo server",
            "delete" => "Xóa server",
            _ => kind
        };

        // ================================================================== thực thi
        private void Run(int id) => _ = Task.Run(() => ExecuteAsync(id));

        private async Task ExecuteAsync(int id)
        {
            var a = _store.Update(id, x => { x.Status = "Running"; x.StartedAt = DateTime.UtcNow; });
            if (a == null) return;
            Announce(a, null);
            void L(string line) { _store.Log(id, line); _log.LogInformation("[infra #{Id}] {Line}", id, line); }
            string? summary = null;
            bool ok = false;
            try
            {
                summary = a.Kind switch
                {
                    "start" or "restart" or "redeploy" or "deallocate" => await PowerAsync(a, L),
                    "resize" => await ResizeAsync(a, a.ToSize!, L),
                    "gpu" => await GpuAsync(a, L),
                    "reinstall" => await ReinstallAsync(a.ServerId, a.Param, L),
                    "rebuild" => await RebuildAsync(a, L),
                    "create" => await CreateAsync(a, L),
                    "delete" => await DeleteAsync(a, L),
                    _ => throw new InvalidOperationException("Thao tác không hỗ trợ")
                };
                ok = true;
                L("Hoàn tất. " + summary);
            }
            catch (Exception ex)
            {
                summary = ex is AzureException az ? $"Azure: {az.Message} ({az.Code})" : ex.Message;
                L("THẤT BẠI: " + summary);
                _log.LogWarning(ex, "Thao tác hạ tầng #{Id} lỗi", id);
            }
            var done = _store.Update(id, x => { x.Status = ok ? "Success" : "Failed"; x.FinishedAt = DateTime.UtcNow; })!;
            var vm = VmOf(done.ServerId);
            if (vm != "") _vmCache.TryRemove(vm, out _);
            Announce(done, $"[NetOps] {(ok ? "XONG" : "THẤT BẠI")}: {done.Title} trên {done.ServerName}\n{summary}");
            await AuditAsync(done, ok, summary ?? "");
        }

        // ---------------------------------------------------------------- bật / tắt / khởi động lại / redeploy
        private async Task<string> PowerAsync(InfraAction a, Action<string> L)
        {
            var vm = VmOf(a.ServerId);
            await RequireAzureAsync();
            var before = await _az.GetVmAsync(vm) ?? throw new Exception("Không tìm thấy máy ảo " + vm);
            L($"Máy ảo {vm}: trạng thái {before.PowerState}, cỡ {before.Size}.");
            var op = a.Kind == "restart" && before.Deallocated ? "start" : a.Kind;   // máy đang tắt hẳn thì restart không được -> start
            L($"Gửi lệnh {op} tới Azure…");
            await _az.PowerAsync(vm, op, L);
            if (op is "deallocate")
            {
                // tắt chủ động -> không để vòng tự động bật lại; bật lại bằng nút "Bật" hoặc bật lại chính sách
                var p = _store.Policy(a.ServerId);
                if (p.AutoRestart) { p.AutoRestart = false; p.UpdatedAt = DateTime.UtcNow; p.UpdatedBy = a.RequestedBy; _store.SetPolicy(a.ServerId, p); }
                return "Máy ảo đã tắt hẳn (không tính tiền CPU). Đã tắt \"Tự bật lại\" cho server này.";
            }
            if (op == "start")
            {
                // bật thủ công sau khi tắt hẳn -> bật lại tự sửa như cũ
                var p = _store.Policy(a.ServerId);
                if (!p.AutoRestart && a.Trigger == "manual") { p.AutoRestart = true; p.UpdatedAt = DateTime.UtcNow; p.UpdatedBy = a.RequestedBy; _store.SetPolicy(a.ServerId, p); L("Bật lại chính sách \"Tự bật lại\"."); }
            }
            var ready = await WaitSshAsync(a.ServerId, TimeSpan.FromMinutes(op == "redeploy" ? 15 : 8), L);
            return ready ? "Máy ảo chạy lại, SSH đã kết nối được." : "Azure báo máy chạy nhưng SSH chưa vào được – kiểm tra Boot diagnostics.";
        }

        // ---------------------------------------------------------------- đổi cỡ máy
        private async Task<string> ResizeAsync(InfraAction a, string size, Action<string> L)
        {
            var vm = VmOf(a.ServerId);
            await RequireAzureAsync();
            var info = await _az.GetVmAsync(vm) ?? throw new Exception("Không tìm thấy máy ảo " + vm);
            _store.Update(a.Id, x => x.FromSize = info.Size);
            if (string.Equals(info.Size, size, StringComparison.OrdinalIgnoreCase)) return "Máy đã ở cỡ " + size + ".";
            L($"Cỡ hiện tại {info.Size} → {size}.");
            var options = info.Running ? await _az.ResizeOptionsAsync(vm) : new List<string>();
            if (options.Contains(size, StringComparer.OrdinalIgnoreCase))
            {
                L("Phần cứng hiện tại hỗ trợ cỡ mới: đổi tại chỗ (Azure tự khởi động lại máy, mất vài phút).");
                await _az.ResizeInPlaceAsync(vm, size, L);
            }
            else
            {
                if (IsSelf(vm)) throw new Exception("Cỡ " + size + " cần tắt hẳn máy để đổi, mà đây là máy đang chạy API – thực hiện trên Azure Portal.");
                if (!info.Deallocated) { L("Cỡ mới cần phần cứng khác: tắt hẳn máy (deallocate)…"); await _az.PowerAsync(vm, "deallocate", L); }
                L("Đổi cỡ máy…");
                try { await _az.ResizeInPlaceAsync(vm, size, L); }
                catch (AzureException ex) when (ex.Code.Contains("Quota", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("quota", StringComparison.OrdinalIgnoreCase))
                {
                    L("Không đủ quota → bật lại máy với cỡ cũ.");
                    await _az.PowerAsync(vm, "start", L);
                    throw new Exception($"Subscription không đủ quota cho {size}. Xin tăng quota trong Azure Portal → Quotas → Compute.");
                }
                L("Bật lại máy…");
                await _az.PowerAsync(vm, "start", L);
            }
            await WaitSshAsync(a.ServerId, TimeSpan.FromMinutes(10), L);
            return $"Đã đổi {info.Size} → {size}.";
        }

        // ---------------------------------------------------------------- GPU
        private async Task<string> GpuAsync(InfraAction a, Action<string> L)
        {
            var vm = VmOf(a.ServerId);
            L("GPU là phần cứng: không cắm thêm vào máy đang chạy được, phải chuyển máy sang dòng có GPU (" + _o.GpuSize + ").");
            await ResizeAsync(a, _o.GpuSize, L);
            var info = await _az.GetVmAsync(vm) ?? throw new Exception("Không tìm thấy máy ảo");
            L("Cài driver NVIDIA bằng VM extension NvidiaGpuDriverLinux (10–20 phút)…");
            await _az.InstallGpuDriverAsync(vm, info.Location, L);
            L("Cài NVIDIA Container Toolkit để Docker dùng được GPU…");
            var r = await _ssh.RunAsync(a.ServerId, CloudInit.GpuToolkitScript(), 1200);
            if (!r.Ok) L("Cảnh báo: cài toolkit lỗi: " + Short(r.Text));
            var smi = await _ssh.RunAsync(a.ServerId, "nvidia-smi --query-gpu=name --format=csv,noheader", 60);
            if (!smi.Ok) throw new Exception("Đã đổi sang máy GPU nhưng nvidia-smi chưa chạy: " + Short(smi.Text));
            L("GPU: " + smi.Output.Trim());
            var missing = await ReinstallAsync(a.ServerId, "*gpu", L);
            return "Máy đã có GPU " + smi.Output.Trim() + ". " + missing;
        }

        // ---------------------------------------------------------------- cài lại container
        /// <summary>param: tên container | "*" (mọi container đang thiếu) | "*all" (mọi container có công thức) | "*gpu" (container cần GPU)</summary>
        public async Task<string> ReinstallAsync(int serverId, string? param, Action<string> L)
        {
            var specs = _store.Specs(serverId);
            var snap = _state.Get(serverId);
            var present = snap?.Containers.Select(c => c.Name).ToHashSet() ?? new HashSet<string>();
            var todo = param switch
            {
                null or "*" => specs.Where(s => !present.Contains(s.Name)).ToList(),
                "*all" => specs,
                "*gpu" => specs.Where(s => s.NeedsGpu).ToList(),
                _ => specs.Where(s => s.Name == param).ToList()
            };
            if (todo.Count == 0) return "Không có container nào cần cài lại.";
            await RegistryLoginAsync(serverId, L);
            int ok = 0;
            var gpuMissing = new List<string>();
            foreach (var s in todo)
            {
                L($"Cài lại {s.Name} ({s.Image}){(s.ComposeCmd != null ? " bằng docker compose nếu còn file" : "")}…");
                var r = await _ssh.RunAsync(serverId, ContainerRecipes.ReinstallScript(s), 900);
                if (r.Ok) { ok++; L($"  {s.Name}: đã chạy."); }
                else
                {
                    L($"  {s.Name}: lỗi – {Short(r.Text)}");
                    if (ContainerRecipes.IsMissingGpu(r.Text)) gpuMissing.Add(s.Name);
                }
            }
            if (gpuMissing.Count > 0)
            {
                // thiếu GPU: không tự đổi máy (tốn tiền) mà tạo đề xuất chờ Admin duyệt
                var (_, err) = Request(serverId, "gpu", "auto", $"Container {string.Join(", ", gpuMissing)} cần GPU nhưng máy không có.", needApproval: true);
                L(err == null ? "Đã tạo đề xuất chuyển sang máy GPU (chờ duyệt)." : "Không tạo được đề xuất GPU: " + err);
            }
            if (ok < todo.Count && gpuMissing.Count == 0) throw new Exception($"Cài lại được {ok}/{todo.Count} container.");
            return $"Cài lại {ok}/{todo.Count} container.";
        }

        // ---------------------------------------------------------------- dựng lại cả máy
        private async Task<string> RebuildAsync(InfraAction a, Action<string> L)
        {
            var entry = _ssh.Server(a.ServerId);
            var vm = entry.AzureVm;
            await RequireAzureAsync();
            var info = await _az.GetVmAsync(vm) ?? throw new Exception("Không tìm thấy máy ảo " + vm);
            if (info.NicIds.Count == 0) throw new Exception("Máy ảo không có card mạng.");
            if (info.NicIds.Count > 1) L("Lưu ý: máy có nhiều card mạng, chỉ giữ card chính.");
            var specs = _store.Specs(a.ServerId);
            L($"Bắt đầu dựng lại {vm} ({info.Size}). Có {specs.Count} công thức container đã lưu.");

            L("1/7 Cố định IP riêng của card mạng để máy mới giữ nguyên địa chỉ " + entry.Host + "…");
            await _az.PinPrivateIpAsync(info.NicIds[0]);

            var os = info.Raw["properties"]?["osProfile"];
            var admin = (string?)os?["adminUsername"] ?? entry.User;
            var keys = os?["linuxConfiguration"]?["ssh"]?["publicKeys"]?.AsArray().Select(k => (string?)k?["keyData"] ?? "").ToList() ?? new List<string>();
            var sys = _ssh.SystemPublicKey();
            if (sys != null && !keys.Any(k => k.Contains(sys.Split(' ')[1]))) keys.Add(sys);

            L($"2/7 Giữ lại card mạng{(_o.KeepOldDiskOnRebuild ? ", ổ OS cũ" : "")} và ổ dữ liệu khi xóa máy…");
            await _az.DetachOnDeleteAsync(info, _o.KeepOldDiskOnRebuild);
            L("3/7 Xóa máy ảo hỏng…");
            await _az.DeleteVmAsync(vm, L);

            var tags = new Dictionary<string, string>();
            if (info.Raw["tags"] is System.Text.Json.Nodes.JsonObject t) foreach (var (k, v) in t) tags[k] = v?.ToString() ?? "";
            tags["rebuilt-by"] = "netops";
            tags["rebuilt-at"] = DateTime.UtcNow.ToString("u");
            bool gpu = info.Size.StartsWith("Standard_N", StringComparison.OrdinalIgnoreCase);
            L($"4/7 Tạo máy mới cùng tên, cùng cỡ {info.Size}, cùng image, cài Docker bằng cloud-init…");
            await _az.CreateVmAsync(vm, info.Size, info.NicIds[0], admin, keys, CloudInit.Docker(admin, gpu), tags, info, L);
            if (gpu) { L("Máy GPU: cài driver NVIDIA…"); await _az.InstallGpuDriverAsync(vm, info.Location, L); }

            L("5/7 Chờ máy khởi động, cloud-init cài Docker xong…");
            if (!await WaitSshAsync(a.ServerId, TimeSpan.FromMinutes(20), L, needDocker: true))
                throw new Exception("Máy mới đã tạo nhưng chưa SSH được / Docker chưa sẵn sàng sau 20 phút.");

            L("6/7 Dựng lại container…");
            string apps;
            if (specs.Count > 0) apps = await ReinstallAsync(a.ServerId, "*all", L);
            else apps = await InstallRoleAsync(a.ServerId, entry.Role, L, fromConfig: true);

            L("7/7 Khôi phục database từ bản sao lưu mới nhất trên Azure Blob…");
            var restored = await RestoreDatabasesAsync(a.ServerId, L);
            if (_o.KeepOldDiskOnRebuild && info.OsDiskName != null)
                L($"Ổ OS cũ được giữ lại để điều tra: {info.OsDiskName}. Xóa trên Azure Portal khi không cần nữa.");
            return $"Máy mới đã chạy. {apps} {restored}";
        }

        private async Task<string> RestoreDatabasesAsync(int serverId, Action<string> L)
        {
            var dbs = _backup.Databases.Where(d => d.ServerId == serverId).ToList();
            if (dbs.Count == 0) return "Không có database nào cần khôi phục.";
            if (!_backup.BlobConfigured) return "Chưa cấu hình Azure Blob nên không khôi phục được database.";
            var parts = new List<string>();
            foreach (var d in dbs)
            {
                L($"  {d.Name}: chờ database sẵn sàng…");
                var probe = d.Engine == "sqlserver"
                    ? $"docker exec {d.Container} sh -c 'S=/opt/mssql-tools18/bin/sqlcmd; X=-C; [ -x \"$S\" ] || {{ S=/opt/mssql-tools/bin/sqlcmd; X=; }}; \"$S\" -S localhost -U {d.User} -P \"${{MSSQL_SA_PASSWORD:-$SA_PASSWORD}}\" $X -Q \"SELECT 1\"'"
                    : $"docker exec {d.Container} pg_isready -U {d.User}";
                bool up = false;
                for (int i = 0; i < 24 && !up; i++) { up = (await _ssh.RunAsync(serverId, probe, 30)).Ok; if (!up) await Task.Delay(5000); }
                if (!up) { parts.Add(d.Name + ": chưa sẵn sàng"); L($"  {d.Name}: container chưa sẵn sàng sau 2 phút, bỏ qua."); continue; }
                if (d.Engine != "sqlserver")
                    await _ssh.RunAsync(serverId, $"docker exec {d.Container} psql -U {d.User} -tc \"SELECT 1 FROM pg_database WHERE datname='{d.Database}'\" | grep -q 1 || docker exec {d.Container} createdb -U {d.User} {d.Database}", 60);
                BackupRecord? rec;
                try { rec = await _backup.LatestInBlobAsync(d); }
                catch (Exception ex) { L($"  {d.Name}: không đọc được danh sách trên Blob – {ex.Message}"); parts.Add(d.Name + ": lỗi Blob"); continue; }
                if (rec == null) { L($"  {d.Name}: không có bản sao lưu nào trên Blob."); parts.Add(d.Name + ": không có bản sao lưu"); continue; }
                L($"  {d.Name}: khôi phục bản {rec.FileName}…");
                var (ok, msg) = await _backup.RestoreAsync(rec);
                L("  " + msg);
                parts.Add(ok ? $"{d.Name} về {rec.StartedAt:dd/MM HH:mm} UTC" : $"{d.Name}: lỗi");
            }
            return "Khôi phục: " + string.Join("; ", parts) + ".";
        }

        // ---------------------------------------------------------------- tạo / xóa server
        public record CreateParams(string Name, string Role, string Size);

        private async Task<string> CreateAsync(InfraAction a, Action<string> L)
        {
            var p = JsonSerializer.Deserialize<CreateParams>(a.Param ?? "{}", new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            await RequireAzureAsync();
            if (await _az.GetVmAsync(p.Name) != null) throw new Exception("Đã có máy ảo tên " + p.Name);
            var sys = _ssh.SystemPublicKey() ?? throw new Exception("Không đọc được public key của NetOps.");
            bool gpu = p.Size == _o.GpuSize;

            L("Lấy subnet (cùng VNet với Server 1)…");
            var subnet = await _az.SubnetIdAsync();
            L("Tạo card mạng (chỉ IP riêng, không mở ra Internet)…");
            var (nicId, ip) = await _az.CreateNicAsync(p.Name, subnet);
            L("IP riêng: " + ip);
            try
            {
                L($"Tạo máy ảo {p.Name} ({p.Size}, Ubuntu 22.04, cài Docker bằng cloud-init)…");
                await _az.CreateVmAsync(p.Name, p.Size, nicId, _o.AdminUser, new List<string> { sys }, CloudInit.Docker(_o.AdminUser, gpu),
                    new Dictionary<string, string> { ["managed-by"] = "netops", ["role"] = p.Role, ["created-by"] = a.RequestedBy ?? "" }, null, L);
            }
            catch
            {
                L("Dọn card mạng vừa tạo…");
                try { await _az.DeleteResourceAsync(nicId, AzureClient.NetworkApiVersion); } catch { }
                throw;
            }
            if (gpu) { L("Cài driver NVIDIA…"); await _az.InstallGpuDriverAsync(p.Name, _az.Location, L); }

            var entry = new ServerEntry { Id = _store.NextServerId(), Name = p.Name, Host = ip, User = _o.AdminUser, AzureVm = p.Name, Role = p.Role, Managed = true };
            _store.AddManaged(entry);
            _ssh.SetManaged(_store.Managed());
            _store.SetPolicy(entry.Id, new ServerPolicy { UpdatedAt = DateTime.UtcNow, UpdatedBy = a.RequestedBy });
            _store.Update(a.Id, x => { x.ServerId = entry.Id; x.ServerName = entry.Name; });
            L($"Đã thêm vào danh sách giám sát (id {entry.Id}). Chờ cloud-init cài Docker…");

            if (!await WaitSshAsync(entry.Id, TimeSpan.FromMinutes(20), L, needDocker: true))
                throw new Exception("Máy đã tạo nhưng chưa SSH được sau 20 phút. Xem Boot diagnostics trên Azure Portal.");
            var apps = await InstallRoleAsync(entry.Id, p.Role, L, fromConfig: false);
            await CaptureSpecsAsync(entry.Id);
            return $"Server {p.Name} ({ip}) sẵn sàng. {apps}";
        }

        private async Task<string> DeleteAsync(InfraAction a, Action<string> L)
        {
            var entry = _ssh.Server(a.ServerId);
            await RequireAzureAsync();
            var info = await _az.GetVmAsync(entry.AzureVm);
            if (info != null)
            {
                L($"Xóa máy ảo {entry.AzureVm} (kèm ổ OS và card mạng)…");
                await _az.DeleteVmAsync(entry.AzureVm, L);
                foreach (var nic in info.NicIds)
                    try { await _az.DeleteResourceAsync(nic, AzureClient.NetworkApiVersion); } catch (Exception ex) { L("Không xóa được card mạng: " + ex.Message); }
            }
            else L("Máy ảo không còn trên Azure, chỉ bỏ khỏi danh sách.");
            _store.RemoveServer(entry.Id);
            _ssh.SetManaged(_store.Managed());
            return $"Đã xóa {entry.Name}.";
        }

        /// <summary>Ứng dụng mặc định theo vai trò (dùng khi tạo máy mới, hoặc dựng lại mà chưa có công thức container).</summary>
        private async Task<string> InstallRoleAsync(int serverId, string role, Action<string> L, bool fromConfig)
        {
            var cmds = new List<(string Name, string Cmd)>();
            if (role == "Web")
                cmds.Add(("web", "docker run -d --name web --restart unless-stopped -p 80:80 nginx:alpine"));
            else if (role == "Database")
            {
                var dbs = fromConfig ? _backup.Databases.Where(d => d.ServerId == serverId).ToList() : new List<ManagedDatabase>();
                if (dbs.Count == 0) dbs.Add(new ManagedDatabase { Engine = "postgres", Container = "postgres", User = "postgres", Database = "app" });
                foreach (var d in dbs)
                {
                    if (d.Engine == "sqlserver")
                    {
                        var pw = string.IsNullOrEmpty(d.Password) ? NewPassword() + "Aa1!" : d.Password;
                        cmds.Add((d.Container, $"docker run -d --name {d.Container} --restart unless-stopped -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD={SshRunner.Q(pw)} " +
                                               $"-v mssqldata:/var/opt/mssql -p 1433:1433 {SshRunner.Q(_o.SqlServerImage)}"));
                    }
                    else
                    {
                        var pw = PostgresPassword() ?? NewPassword();
                        cmds.Add((d.Container, $"docker run -d --name {d.Container} --restart unless-stopped -e POSTGRES_PASSWORD={SshRunner.Q(pw)} " +
                                               $"-e POSTGRES_DB={SshRunner.Q(d.Database)} -v pgdata:/var/lib/postgresql/data -p 5432:5432 {SshRunner.Q(_o.PostgresImage)}"));
                    }
                }
            }
            if (cmds.Count == 0) return "Máy Docker trống, sẵn sàng triển khai image.";
            await RegistryLoginAsync(serverId, L);
            int ok = 0;
            foreach (var (name, cmd) in cmds)
            {
                L($"Cài {name}…");
                var r = await _ssh.RunAsync(serverId, $"docker rm -f {name} >/dev/null 2>&1; {cmd}", 900);
                if (r.Ok) ok++; else L($"  {name}: lỗi – {Short(r.Text)}");
            }
            L("Mật khẩu database nằm trong biến môi trường của container (docker inspect), không ghi vào nhật ký.");
            return $"Cài {ok}/{cmds.Count} ứng dụng mặc định cho vai trò {role}.";
        }

        // ================================================================== công thức container
        public async Task<int> CaptureSpecsAsync(int serverId)
        {
            var r = await _ssh.RunAsync(serverId, ContainerRecipes.InspectAll, 60);
            if (!r.Ok && string.IsNullOrWhiteSpace(r.Output)) return -1;
            var specs = ContainerRecipes.Parse(r.Output);
            _store.MergeSpecs(serverId, specs);
            return specs.Count;
        }

        // ================================================================== tiện ích
        private async Task RequireAzureAsync()
        {
            if (!await _az.EnsureReadyAsync()) throw new Exception("Chưa kết nối được Azure: " + _az.LastError);
        }

        /// <summary>Chờ SSH vào được (và Docker sẵn sàng nếu cần).</summary>
        private async Task<bool> WaitSshAsync(int serverId, TimeSpan timeout, Action<string> L, bool needDocker = false)
        {
            var until = DateTime.UtcNow + timeout;
            var cmd = needDocker
                ? "(test -f /var/lib/netops-ready || cloud-init status 2>/dev/null | grep -q done) && docker version --format '{{.Server.Version}}'"
                : "uptime -p";
            int tries = 0;
            while (DateTime.UtcNow < until)
            {
                var r = await _ssh.RunAsync(serverId, cmd, 25);
                if (r.Ok) { L((needDocker ? "Docker " : "SSH OK, ") + r.Output.Trim()); return true; }
                if (++tries % 4 == 0) L("  vẫn đang chờ…");
                await Task.Delay(15000);
            }
            return false;
        }

        private async Task RegistryLoginAsync(int serverId, Action<string> L)
        {
            if (string.IsNullOrWhiteSpace(_reg.LoginServer) || string.IsNullOrWhiteSpace(_reg.Password)) return;
            var r = await _ssh.RunAsync(serverId,
                $"printf %s {SshRunner.Q(_reg.Password)} | docker login {SshRunner.Q(_reg.LoginServer)} -u {SshRunner.Q(_reg.Username)} --password-stdin", 60);
            L(r.Ok ? "Đăng nhập registry " + _reg.LoginServer + "." : "Không đăng nhập được registry: " + Short(r.Text));
        }

        private string? PostgresPassword()
        {
            var cs = _cfg.GetConnectionString("DefaultConnection");
            if (string.IsNullOrEmpty(cs)) return null;
            var m = Regex.Match(cs, @"Password=([^;]*)", RegexOptions.IgnoreCase);
            return m.Success && m.Groups[1].Value is { Length: > 0 } v && v != "SET_VIA_ENV" ? v : null;
        }

        private static string NewPassword() => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        private static string Short(string s) => s.Length > 300 ? s[..300] + "…" : s;

        public static object Dto(InfraAction a) => new
        {
            a.Id, a.ServerId, a.ServerName, a.Kind, a.Trigger, a.Status, a.Title, a.Reason, a.FromSize, a.ToSize, a.Param,
            a.RequestedBy, a.ApprovedBy, a.CreatedAt, a.StartedAt, a.FinishedAt,
            lastLog = a.Log.LastOrDefault(),
            durationSeconds = a.StartedAt == null ? (double?)null : Math.Round(((a.FinishedAt ?? DateTime.UtcNow) - a.StartedAt.Value).TotalSeconds)
        };

        private void Announce(InfraAction a, string? telegram)
        {
            _ = _notify.Send("infra", Dto(a));
            if (telegram != null) _tg.Send(telegram);
        }

        private async Task AuditAsync(InfraAction a, bool ok, string detail)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.AuditLogs.Add(new AuditLog
                {
                    Email = a.ApprovedBy ?? a.RequestedBy ?? "system",
                    Action = "infra." + a.Kind,
                    Target = a.ServerName,
                    Detail = $"#{a.Id} {a.Trigger}: {detail}".Length > 1000 ? $"#{a.Id} {a.Trigger}: {detail}"[..1000] : $"#{a.Id} {a.Trigger}: {detail}",
                    Success = ok,
                    CreatedAt = DateTime.UtcNow
                });
                await db.SaveChangesAsync();
            }
            catch (Exception ex) { _log.LogInformation("Chưa ghi được audit (DB đang lỗi?): {Msg}", ex.Message); }
        }

        private static string CreateName(string? json)
        {
            try { return JsonSerializer.Deserialize<CreateParams>(json ?? "{}", new JsonSerializerOptions { PropertyNameCaseInsensitive = true })?.Name ?? ""; }
            catch { return ""; }
        }

        public static bool ValidName(string name) => VmName.IsMatch(name);
        public static bool ValidRole(string role) => Roles.Contains(role);
    }
}
