using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetOps.Api.Data;
using NetOps.Api.Models;

namespace NetOps.Api.Services
{
    /// <summary>
    /// Mỗi chu kỳ: so số liệu với ngưỡng -> mở cảnh báo mới (nếu chưa có) hoặc đóng cảnh báo khi đã bình thường lại.
    /// Mỗi vấn đề có 1 "key" duy nhất nên không bao giờ tạo cảnh báo trùng.
    /// </summary>
    public class AlertEngine
    {
        private readonly HealingOptions _o;
        private readonly Dictionary<string, int> _streak = new();   // số chu kỳ liên tiếp vượt ngưỡng

        public AlertEngine(IOptions<HealingOptions> o) { _o = o.Value; }

        private record Cond(string Key, string Kind, string Severity, string Title, string Message, int ServerId, string? Container, double? Value);

        private bool Sustained(string key, bool over)
        {
            if (!over) { _streak.Remove(key); return false; }
            _streak[key] = _streak.TryGetValue(key, out var n) ? n + 1 : 1;
            return _streak[key] >= _o.SustainedCycles;
        }

        /// <summary>Trả về (cảnh báo mới, cảnh báo vừa đóng) để đẩy realtime.</summary>
        public async Task<(List<Alert> Opened, List<Alert> Resolved)> EvaluateAsync(AppDbContext db, List<ServerSnapshot> snaps, Dictionary<string, ContainerPolicy> policies)
        {
            var now = DateTime.UtcNow;
            var conds = new List<Cond>();
            var known = new HashSet<string>();   // key thuộc server đang online (đo được) -> mới được phép đóng

            foreach (var s in snaps)
            {
                known.Add($"offline:{s.Id}");
                if (!s.Online)
                {
                    conds.Add(new Cond($"offline:{s.Id}", "server_offline", "critical", $"{s.Name} offline",
                        $"Không SSH được vào {s.Host}. Server có thể đã tắt hoặc mất mạng.", s.Id, null, null));
                    continue;
                }
                known.Add($"cpu:{s.Id}"); known.Add($"ram:{s.Id}"); known.Add($"disk:{s.Id}");
                if (Sustained($"cpu:{s.Id}", s.Cpu >= _o.CpuThreshold))
                    conds.Add(new Cond($"cpu:{s.Id}", "cpu", "critical", $"High CPU on {s.Name}",
                        $"CPU {Math.Round(s.Cpu)}% vượt ngưỡng {_o.CpuThreshold}%.", s.Id, null, Math.Round(s.Cpu)));
                if (Sustained($"ram:{s.Id}", s.Ram >= _o.RamThreshold))
                    conds.Add(new Cond($"ram:{s.Id}", "ram", "critical", $"High memory on {s.Name}",
                        $"RAM {Math.Round(s.Ram)}% vượt ngưỡng {_o.RamThreshold}%.", s.Id, null, Math.Round(s.Ram)));
                if (s.Disk >= _o.DiskThreshold)
                    conds.Add(new Cond($"disk:{s.Id}", "disk", s.Disk >= 95 ? "critical" : "warning", $"Disk almost full on {s.Name}",
                        $"Ổ đĩa đã dùng {Math.Round(s.Disk)}%.", s.Id, null, Math.Round(s.Disk)));

                foreach (var c in s.Containers)
                {
                    var down = $"container:{s.Id}:{c.Name}";
                    var unh = $"unhealthy:{s.Id}:{c.Name}";
                    known.Add(down); known.Add(unh);
                    policies.TryGetValue($"{s.Id}:{c.Name}", out var p);
                    bool wantRunning = p == null || p.Desired == "Running";
                    if (c.Status != "Running" && wantRunning)
                        conds.Add(new Cond(down, "container_down", "critical", $"{c.Name} stopped unexpectedly",
                            $"{c.Name} trên {s.Name}: {c.StatusText}", s.Id, c.Name, null));
                    if (c.Health == "unhealthy")
                        conds.Add(new Cond(unh, "container_unhealthy", "warning", $"{c.Name} health check failing",
                            $"{c.Name} trên {s.Name} báo (unhealthy).", s.Id, c.Name, null));
                }
                // container đã bị xóa khỏi server: đóng các cảnh báo cũ của nó
                foreach (var key in policies.Keys.Where(k => k.StartsWith(s.Id + ":")))
                {
                    var name = key[(key.IndexOf(':') + 1)..];
                    known.Add($"container:{s.Id}:{name}");
                    known.Add($"unhealthy:{s.Id}:{name}");
                }
            }

            var active = await db.Alerts.Where(a => a.Status == "Active").ToListAsync();
            var opened = new List<Alert>();
            var resolved = new List<Alert>();

            foreach (var c in conds)
            {
                var cur = active.FirstOrDefault(a => a.Key == c.Key);
                if (cur != null)
                {
                    if (c.Value.HasValue && (cur.PeakValue ?? 0) < c.Value) cur.PeakValue = c.Value;
                    continue;
                }
                var a = new Alert
                {
                    Key = c.Key, Kind = c.Kind, Severity = c.Severity, Title = c.Title, Message = c.Message,
                    ServerId = c.ServerId, Container = c.Container, Value = c.Value, PeakValue = c.Value,
                    Status = "Active", CreatedAt = now
                };
                db.Alerts.Add(a);
                opened.Add(a);
            }

            var condKeys = conds.Select(c => c.Key).ToHashSet();
            foreach (var a in active)
            {
                if (a.Kind == "heal_failed") continue;          // HealingService tự đóng khi container chạy lại
                if (!known.Contains(a.Key) || condKeys.Contains(a.Key)) continue;
                a.Status = "Resolved";
                a.ResolvedAt = now;
                resolved.Add(a);
            }

            await db.SaveChangesAsync();
            return (opened, resolved);
        }

        public static object Dto(Alert a, string serverName) => new
        {
            id = a.Id,
            kind = a.Kind,
            severity = a.Severity,
            title = a.Title,
            message = a.Message,
            serverId = a.ServerId,
            serverName,
            container = a.Container,
            value = a.Value,
            peakValue = a.PeakValue,
            status = a.Status,
            createdAt = a.CreatedAt,
            resolvedAt = a.ResolvedAt,
            acknowledgedAt = a.AcknowledgedAt,
            acknowledgedBy = a.AcknowledgedBy,
            durationSeconds = (long)((a.ResolvedAt ?? DateTime.UtcNow) - a.CreatedAt).TotalSeconds
        };
    }
}
