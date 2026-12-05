using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetOps.Api.Data;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ServersController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly MonitorState _state;
        private readonly SshRunner _ssh;

        public ServersController(AppDbContext db, MonitorState state, SshRunner ssh) { _db = db; _state = state; _ssh = ssh; }

        // GET api/Servers -> danh sách server + số đo mới nhất
        [HttpGet]
        public IActionResult List()
        {
            var list = _ssh.Servers.Select(e =>
            {
                var s = _state.Get(e.Id);
                return new
                {
                    id = e.Id,
                    name = e.Name,
                    host = e.Host,
                    online = s?.Online ?? false,
                    cpu = Math.Round(s?.Cpu ?? 0),
                    ram = Math.Round(s?.Ram ?? 0),
                    disk = Math.Round(s?.Disk ?? 0),
                    ramTotalMb = s?.RamTotalMb ?? 0,
                    ramFreeMb = s?.RamFreeMb ?? 0,
                    containers = s?.Containers.Count ?? 0,
                    uptime = s?.UptimeSeconds ?? 0,
                    measuredAt = s?.At
                };
            });
            return Ok(list);
        }

        // GET api/Servers/1/metrics?range=1h|24h|7d|30d -> dữ liệu biểu đồ CPU/RAM (trung bình theo từng khoảng)
        [HttpGet("{id:int}/metrics")]
        public async Task<IActionResult> Metrics(int id, [FromQuery] string range = "24h")
        {
            if (!_ssh.IsValidServer(id)) return NotFound(new { message = "Không có server này." });

            (TimeSpan span, int buckets) = range switch
            {
                "1h" => (TimeSpan.FromHours(1), 60),      // 1 điểm/phút = đúng nhịp lưu mẫu, thấy được cả đợt tải ngắn
                "7d" => (TimeSpan.FromDays(7), 28),
                "30d" => (TimeSpan.FromDays(30), 30),
                _ => (TimeSpan.FromHours(24), 48)
            };
            var now = DateTime.UtcNow;
            var from = now - span;
            var rows = await _db.MetricSamples
                .Where(m => m.ServerId == id && m.At >= from)
                .OrderBy(m => m.At)
                .Select(m => new { m.At, m.Cpu, m.Ram })
                .ToListAsync();

            var step = span.TotalSeconds / buckets;
            var cpu = new double?[buckets];
            var ram = new double?[buckets];
            var cpuMax = new double?[buckets];   // đỉnh trong từng ô: đợt tải ngắn không bị trung bình "làm phẳng"
            for (int b = 0; b < buckets; b++)
            {
                var b0 = from.AddSeconds(b * step);
                var b1 = from.AddSeconds((b + 1) * step);
                var inB = rows.Where(r => r.At >= b0 && r.At < b1).ToList();
                if (inB.Count == 0) continue;
                cpu[b] = Math.Round(inB.Average(r => r.Cpu), 1);
                ram[b] = Math.Round(inB.Average(r => r.Ram), 1);
                cpuMax[b] = Math.Round(inB.Max(r => r.Cpu), 1);
            }

            // Mẫu lưu ~1 lần/phút nhưng lệch vài giây, nên có ô 1 phút bị trống dù máy vẫn chạy.
            // Lỗ ngắn (≤ 3 phút) nằm giữa 2 ô có dữ liệu -> nội suy; lỗ ở cuối (mẫu phút này chưa lưu) -> giữ giá trị cuối.
            // Lỗ dài hơn = máy tắt / API không chạy thật -> để null cho biểu đồ để trống.
            int maxRun = (int)Math.Floor(180 / step);
            double?[] Bridge(double?[] a)
            {
                var r = (double?[])a.Clone();
                int i = 0;
                while (i < r.Length)
                {
                    if (r[i].HasValue) { i++; continue; }
                    int s0 = i; while (i < r.Length && !r[i].HasValue) i++;
                    int len = i - s0;
                    bool hasPrev = s0 > 0, hasNext = i < r.Length;
                    if (len > maxRun || !hasPrev) continue;
                    for (int k = 0; k < len; k++)
                        r[s0 + k] = hasNext
                            ? Math.Round(r[s0 - 1]!.Value + (r[i]!.Value - r[s0 - 1]!.Value) * (k + 1) / (len + 1), 1)
                            : r[s0 - 1];
                }
                return r;
            }

            // ô trống (chưa có dữ liệu) lấy theo ô gần nhất để đường biểu đồ liền mạch
            double[] Fill(double?[] a)
            {
                var res = new double[a.Length];
                double? last = a.FirstOrDefault(x => x.HasValue);
                for (int i = 0; i < a.Length; i++) { if (a[i].HasValue) last = a[i]; res[i] = last ?? 0; }
                return res;
            }

            string Label(DateTime t) => range switch
            {
                "1h" => "-" + Math.Round((now - t).TotalMinutes) + "m",
                "24h" => t.ToString("HH:mm", CultureInfo.InvariantCulture),
                _ => t.ToString("MMM d", CultureInfo.InvariantCulture)
            };
            var labels = new List<string>();
            for (int i = 0; i < 4; i++) labels.Add(Label(from.AddSeconds(span.TotalSeconds * i / 4)));
            labels.Add("Now");

            bool has = rows.Count > 0;
            static long Ms(DateTime t) => new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
            var cpuTop = has ? rows.OrderByDescending(r => r.Cpu).ThenByDescending(r => r.At).First() : null;
            var ramTop = has ? rows.OrderByDescending(r => r.Ram).ThenByDescending(r => r.At).First() : null;
            // Các LẦN quá tải: chuỗi mẫu liên tiếp có CPU ≥ ngưỡng (mẫu cách nhau ≤ 3 phút coi là cùng 1 lần)
            const double hot = 85;
            var episodes = new List<object>();
            DateTime? eStart = null, eEnd = null; double ePeak = 0;
            void Close()
            {
                if (eStart == null) return;
                var mins = Math.Max(1, (int)Math.Round((eEnd!.Value - eStart.Value).TotalMinutes) + 1);   // mỗi mẫu đại diện ~1 phút
                episodes.Add(new { startMs = Ms(eStart.Value), endMs = Ms(eEnd.Value.AddMinutes(1)), minutes = mins, peak = Math.Round(ePeak) });
                eStart = null;
            }
            foreach (var r in rows)
            {
                if (r.Cpu >= hot)
                {
                    if (eStart != null && (r.At - eEnd!.Value).TotalMinutes > 3) Close();
                    if (eStart == null) { eStart = r.At; ePeak = 0; }
                    eEnd = r.At; ePeak = Math.Max(ePeak, r.Cpu);
                }
                else Close();                                   // mẫu bình thường -> kết thúc lần quá tải đang mở
            }
            Close();

            return Ok(new
            {
                serverId = id,
                range,
                hasData = has,
                samples = rows.Count,
                cpu = Fill(cpu),                 // bản cũ (đã lấp chỗ trống) – Web Admin đang dùng
                ram = Fill(ram),
                // bản mới cho app: null = không có mẫu đo (máy tắt / API chưa chạy) -> biểu đồ để trống, không vẽ đường giả
                cpuPts = Bridge(cpu),
                ramPts = Bridge(ram),
                cpuMaxPts = Bridge(cpuMax),
                firstAt = has ? rows[0].At : (DateTime?)null,
                // mốc thời gian (epoch ms, UTC) để app đổi sang giờ điện thoại: ô thứ i bắt đầu lúc fromMs + i*stepMs
                fromMs = Ms(from),
                stepMs = (long)(step * 1000),
                cpuPeakAtMs = cpuTop != null ? Ms(cpuTop.At) : 0,
                ramPeak = ramTop != null ? Math.Round(ramTop.Ram) : 0,
                ramPeakAtMs = ramTop != null ? Ms(ramTop.At) : 0,
                hotThreshold = hot,
                hotEpisodes = episodes.TakeLast(50).ToList(),   // theo thời gian, cũ -> mới (tối đa 50 lần gần nhất)
                labels,
                cpuAvg = has ? Math.Round(rows.Average(r => r.Cpu)) : 0,
                cpuPeak = has ? Math.Round(rows.Max(r => r.Cpu)) : 0,
                cpuMin = has ? Math.Round(rows.Min(r => r.Cpu)) : 0,
                ramAvg = has ? Math.Round(rows.Average(r => r.Ram)) : 0
            });
        }
    }
}
