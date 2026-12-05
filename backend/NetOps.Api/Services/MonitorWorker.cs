using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetOps.Api.Data;
using NetOps.Api.Hubs;
using NetOps.Api.Models;

namespace NetOps.Api.Services
{
    /// <summary>
    /// Tiến trình chạy nền (BackgroundService) của backend - "người gác":
    /// mỗi chu kỳ đo mọi server -> lưu mẫu biểu đồ -> xét cảnh báo -> auto-healing -> đẩy realtime xuống app.
    /// </summary>
    public class MonitorWorker : BackgroundService
    {
        private readonly ServerMonitor _monitor;
        private readonly MonitorState _state;
        private readonly AlertEngine _alerts;
        private readonly HealingService _healing;
        private readonly Notifier _notify;
        private readonly TelegramNotifier _tg;
        private readonly IServiceScopeFactory _scopes;
        private readonly HealingOptions _o;
        private readonly ILogger<MonitorWorker> _log;
        private DateTime _lastSample = DateTime.MinValue, _lastPrune = DateTime.MinValue;

        public MonitorWorker(ServerMonitor monitor, MonitorState state, AlertEngine alerts, HealingService healing,
            Notifier notify, TelegramNotifier tg, IServiceScopeFactory scopes, IOptions<HealingOptions> o, ILogger<MonitorWorker> log)
        {
            _monitor = monitor; _state = state; _alerts = alerts; _healing = healing;
            _notify = notify; _tg = tg; _scopes = scopes; _o = o.Value; _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);   // đợi app khởi động xong (migration...)
            while (!ct.IsCancellationRequested)
            {
                var started = DateTime.UtcNow;
                try { await CycleAsync(); }
                catch (Exception ex) { _log.LogError(ex, "Chu kỳ giám sát lỗi"); }

                var wait = TimeSpan.FromSeconds(Math.Max(5, _o.IntervalSeconds)) - (DateTime.UtcNow - started);
                if (wait > TimeSpan.Zero)
                {
                    try { await Task.Delay(wait, ct); } catch (OperationCanceledException) { break; }
                }
            }
        }

        private async Task CycleAsync()
        {
            if (_monitor.Servers.Count == 0) return;
            var snaps = await _monitor.CollectAllAsync();
            _state.Set(snaps);
            // đẩy số liệu xuống app TRƯỚC khi đụng database: Server 2 (DB) chết thì app vẫn thấy server nào đang chết
            await _notify.Send("metrics", OverviewBuilder.Build(snaps, _o));

            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;

            // 1) mẫu cho biểu đồ
            if ((now - _lastSample).TotalSeconds >= _o.SampleEverySeconds)
            {
                foreach (var s in snaps.Where(s => s.Online))
                    db.MetricSamples.Add(new MetricSample { ServerId = s.Id, At = now, Cpu = Math.Round(s.Cpu, 1), Ram = Math.Round(s.Ram, 1), Disk = Math.Round(s.Disk, 1) });
                await db.SaveChangesAsync();
                _lastSample = now;
            }
            // dọn dữ liệu cũ mỗi giờ
            if ((now - _lastPrune).TotalHours >= 1)
            {
                var cut = now.AddDays(-_o.KeepMetricDays);
                await db.MetricSamples.Where(m => m.At < cut).ExecuteDeleteAsync();
                _lastPrune = now;
            }

            // 2) policy cho container + cảnh báo
            var policies = await HealingService.SyncPoliciesAsync(db, snaps, _o.DefaultAutoHeal);
            var (opened, resolved) = await _alerts.EvaluateAsync(db, snaps, policies);

            // 3) realtime: cảnh báo (+ Telegram cho cảnh báo nghiêm trọng – tới điện thoại kể cả khi app đang tắt)
            foreach (var a in opened.Concat(resolved))
                await _notify.Send("alert", AlertEngine.Dto(a, Name(snaps, a.ServerId)));
            foreach (var a in opened.Where(a => _tg.Wants(a.Severity)))
                _tg.Send($"[NetOps] {(a.Severity == "critical" ? "NGHIÊM TRỌNG" : "CẢNH BÁO")}: {a.Title}\n{a.Message}\n{Name(snaps, a.ServerId)}{(a.Container != null ? " · " + a.Container : "")}");
            foreach (var a in resolved.Where(a => _tg.Wants(a.Severity)))
                _tg.Send($"[NetOps] Đã ổn: {a.Title} ({Name(snaps, a.ServerId)})");

            // 4) auto-healing
            await _healing.ProcessAsync(db, snaps, policies);
        }

        private static string Name(List<ServerSnapshot> snaps, int id) => snaps.FirstOrDefault(s => s.Id == id)?.Name ?? "Server " + id;
    }
}
