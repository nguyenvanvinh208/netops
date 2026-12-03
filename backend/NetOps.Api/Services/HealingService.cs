using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetOps.Api.Data;
using NetOps.Api.Hubs;
using NetOps.Api.Models;

namespace NetOps.Api.Services
{
    /// <summary>
    /// AUTO-HEALING = vòng lặp đối chiếu (reconciliation loop):
    ///   1. Quan sát: trạng thái container (đo qua SSH mỗi chu kỳ).
    ///   2. So sánh: trạng thái mong muốn (ContainerPolicy.Desired) với thực tế.
    ///   3. Hành động: docker start / restart.
    ///   4. Xác minh: chờ vài giây rồi kiểm tra lại, ghi lịch sử.
    /// Luật an toàn: không đụng container admin chủ động Stop, tối đa N lần trong M phút,
    /// giãn cách (backoff) giữa các lần thử, quá giới hạn thì dừng và báo Critical cho người xử lý.
    /// </summary>
    public class HealingService
    {
        private readonly HealingOptions _o;
        private readonly SshRunner _ssh;
        private readonly DockerManager _docker;
        private readonly Notifier _notify;
        private readonly ILogger<HealingService> _log;

        private readonly Dictionary<string, List<DateTime>> _attempts = new();
        private readonly Dictionary<string, int> _highStreak = new();
        private readonly HashSet<string> _gaveUp = new();

        public HealingService(IOptions<HealingOptions> o, SshRunner ssh, DockerManager docker, Notifier notify, ILogger<HealingService> log)
        {
            _o = o.Value; _ssh = ssh; _docker = docker; _notify = notify; _log = log;
        }

        /// <summary>Đảm bảo mọi container đều có policy. Lần đầu thấy: Desired = trạng thái hiện tại.</summary>
        public static async Task<Dictionary<string, ContainerPolicy>> SyncPoliciesAsync(AppDbContext db, List<ServerSnapshot> snaps, bool defaultAutoHeal)
        {
            var all = await db.ContainerPolicies.ToListAsync();
            var map = all.ToDictionary(p => $"{p.ServerId}:{p.Name}");
            bool changed = false;
            foreach (var s in snaps.Where(s => s.Online))
                foreach (var c in s.Containers)
                {
                    var key = $"{s.Id}:{c.Name}";
                    if (!map.TryGetValue(key, out var p))
                    {
                        p = new ContainerPolicy
                        {
                            ServerId = s.Id, Name = c.Name, AutoHeal = defaultAutoHeal,
                            Desired = c.Status == "Running" ? "Running" : "Stopped",
                            UpdatedAt = DateTime.UtcNow, UpdatedBy = "system"
                        };
                        db.ContainerPolicies.Add(p);
                        map[key] = p;
                        changed = true;
                    }
                    else if (c.Status == "Running" && p.Desired == "Stopped")
                    {
                        // có người bật lại container (ngoài app) -> coi như muốn nó chạy
                        p.Desired = "Running";
                        p.UpdatedAt = DateTime.UtcNow;
                        p.UpdatedBy = "observed";
                        changed = true;
                    }
                }
            if (changed) await db.SaveChangesAsync();
            return map;
        }

        public async Task ProcessAsync(AppDbContext db, List<ServerSnapshot> snaps, Dictionary<string, ContainerPolicy> policies)
        {
            if (!_o.Enabled) return;
            var now = DateTime.UtcNow;

            foreach (var s in snaps.Where(s => s.Online))
            foreach (var c in s.Containers)
            {
                var key = $"{s.Id}:{c.Name}";
                if (!policies.TryGetValue(key, out var p) || !p.AutoHeal) continue;
                if (_docker.IsProtected(s.Id, c.Name)) continue;   // không tự restart chính API / Caddy

                string? reason = null;
                if (c.Status != "Running" && p.Desired == "Running") reason = "crashed";
                else if (c.Health == "unhealthy") reason = "unhealthy";
                else if (_o.HealOnHighUsage && c.Status == "Running")
                {
                    bool high = c.Cpu >= _o.ContainerCpuThreshold || c.Mem >= _o.ContainerRamThreshold;
                    _highStreak[key] = high ? (_highStreak.TryGetValue(key, out var n) ? n + 1 : 1) : 0;
                    if (high && _highStreak[key] >= _o.SustainedCycles + 1)
                        reason = c.Cpu >= _o.ContainerCpuThreshold ? "high_cpu" : "high_ram";
                }

                if (reason == null)
                {
                    // đã ổn định trở lại: xóa trạng thái "bỏ cuộc" và đóng cảnh báo heal_failed
                    if (_gaveUp.Remove(key)) await CloseHealFailedAlert(db, key);
                    continue;
                }

                var list = _attempts.TryGetValue(key, out var l) ? l : (_attempts[key] = new List<DateTime>());
                list.RemoveAll(t => (now - t).TotalMinutes > _o.WindowMinutes);

                if (list.Count >= _o.MaxAttempts)
                {
                    if (_gaveUp.Add(key)) await GiveUp(db, s, c, reason, list.Count);
                    continue;
                }

                if (list.Count > 0)
                {
                    int idx = Math.Min(list.Count, _o.BackoffSeconds.Length - 1);
                    var wait = _o.BackoffSeconds.Length == 0 ? 0 : _o.BackoffSeconds[idx];
                    if ((now - list[^1]).TotalSeconds < wait) continue;   // chưa hết thời gian chờ (backoff)
                }

                list.Add(now);
                await Heal(db, s, c, reason, list.Count);
                _highStreak[key] = 0;
            }
        }

        private async Task Heal(AppDbContext db, ServerSnapshot s, ContainerInfo c, string reason, int attempt)
        {
            string action = reason == "crashed" ? "start" : "restart";
            var t0 = DateTime.UtcNow;
            var (ok, output) = await _docker.RunAsync(s.Id, action, c.Name);

            // Xác minh: chờ rồi hỏi lại docker container có đang chạy không
            bool running = false;
            if (ok)
            {
                await Task.Delay(TimeSpan.FromSeconds(6));
                var chk = await _ssh.RunAsync(s.Id, $"docker inspect -f '{{{{.State.Running}}}}' {c.Name}", 15);
                running = chk.Ok && chk.Output.Trim() == "true";
            }
            var dur = (DateTime.UtcNow - t0).TotalSeconds;

            var ev = new HealingEvent
            {
                ServerId = s.Id, Container = c.Name, Reason = reason, Action = action, Attempt = attempt,
                Result = running ? "Success" : "Failed", DurationSeconds = Math.Round(dur, 1),
                Message = running ? $"{c.Name} {ReasonText(reason)} → {action} tự động, đã chạy lại."
                                  : $"{c.Name} {ReasonText(reason)} → {action} lần {attempt} thất bại: {Short(output)}",
                CreatedAt = DateTime.UtcNow
            };
            db.HealingEvents.Add(ev);
            db.AuditLogs.Add(new AuditLog
            {
                Email = "auto-healing", Action = "healing." + action, Target = $"{s.Id}/{c.Name}",
                Detail = ev.Message, Success = running, CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            _log.LogInformation("Auto-heal {Container} on {Server}: {Reason} -> {Action} = {Result}", c.Name, s.Name, reason, action, ev.Result);
            await _notify.Send("healing", Dto(ev, s.Name));
        }

        private async Task GiveUp(AppDbContext db, ServerSnapshot s, ContainerInfo c, string reason, int attempts)
        {
            var ev = new HealingEvent
            {
                ServerId = s.Id, Container = c.Name, Reason = reason, Action = "give_up", Attempt = attempts, Result = "GaveUp",
                Message = $"{c.Name}: đã thử {attempts} lần trong {_o.WindowMinutes} phút vẫn lỗi → dừng tự động, cần người xử lý.",
                CreatedAt = DateTime.UtcNow
            };
            db.HealingEvents.Add(ev);
            var key = $"healfail:{s.Id}:{c.Name}";
            if (!await db.Alerts.AnyAsync(a => a.Key == key && a.Status == "Active"))
            {
                var alert = new Alert
                {
                    Key = key, Kind = "heal_failed", Severity = "critical",
                    Title = $"Auto-heal failed: {c.Name}",
                    Message = ev.Message, ServerId = s.Id, Container = c.Name, Status = "Active", CreatedAt = DateTime.UtcNow
                };
                db.Alerts.Add(alert);
                await db.SaveChangesAsync();
                await _notify.Send("alert", AlertEngine.Dto(alert, s.Name));
            }
            else await db.SaveChangesAsync();
            await _notify.Send("healing", Dto(ev, s.Name));
        }

        private static async Task CloseHealFailedAlert(AppDbContext db, string policyKey)
        {
            var key = "healfail:" + policyKey;
            var list = await db.Alerts.Where(a => a.Key == key && a.Status == "Active").ToListAsync();
            foreach (var a in list) { a.Status = "Resolved"; a.ResolvedAt = DateTime.UtcNow; }
            if (list.Count > 0) await db.SaveChangesAsync();
        }

        public static string ReasonText(string r) => r switch
        {
            "crashed" => "bị dừng ngoài ý muốn",
            "unhealthy" => "health check thất bại",
            "high_cpu" => "CPU quá cao kéo dài",
            "high_ram" => "RAM quá cao kéo dài",
            _ => r
        };

        private static string Short(string s) => s.Length > 160 ? s[..160] : s;

        public static object Dto(HealingEvent e, string serverName) => new
        {
            id = e.Id,
            serverId = e.ServerId,
            serverName,
            container = e.Container,
            reason = e.Reason,
            action = e.Action,
            result = e.Result,
            attempt = e.Attempt,
            durationSeconds = e.DurationSeconds,
            message = e.Message,
            createdAt = e.CreatedAt
        };
    }
}
