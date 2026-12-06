using System.Net.Mail;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetOps.Api.Data;
using NetOps.Api.Models;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    public class UpdateUserDto
    {
        public string? Email { get; set; }
        public string? Role { get; set; }        // Admin | Operator | Viewer
        public bool? Disabled { get; set; }
        public string? DisplayName { get; set; }
    }

    public class CreateUserDto
    {
        public string Email { get; set; } = "";
        public string Password { get; set; } = "";
        public string Role { get; set; } = "Operator";
        public string? DisplayName { get; set; }
    }

    public class AdminResetPasswordDto { public string NewPassword { get; set; } = ""; }

    /// <summary>
    /// Quản trị (Web Admin): CRUD người dùng + RBAC, nhật ký audit, thống kê / phân tích, danh sách sao lưu & lịch.
    /// Toàn bộ chỉ dành cho vai trò Admin.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(Roles = "Admin")]
    public class AdminController : ControllerBase
    {
        private static readonly string[] AllRoles = { "Admin", "Operator", "Viewer" };
        private readonly AppDbContext _db;
        private readonly AuditService _audit;
        private readonly MonitorState _state;
        private readonly SshRunner _ssh;
        private readonly BackupService _backup;

        public AdminController(AppDbContext db, AuditService audit, MonitorState state, SshRunner ssh, BackupService backup)
        {
            _db = db; _audit = audit; _state = state; _ssh = ssh; _backup = backup;
        }

        private int MeId => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;
        private static string Norm(string? e) => (e ?? "").Trim().ToLowerInvariant();
        private static bool ValidEmail(string e) { try { return new MailAddress(e).Address == e; } catch { return false; } }
        private static bool PasswordOk(string? p) => p != null && p.Length >= 8 && p.Any(char.IsDigit) && p.Any(char.IsLetter);
        private static string? RoleOf(string? r) => AllRoles.FirstOrDefault(x => string.Equals(x, r, StringComparison.OrdinalIgnoreCase));

        /// <summary>Số Admin còn hoạt động (không bị khóa), trừ người có id = exceptId.</summary>
        private Task<int> OtherActiveAdmins(int exceptId) =>
            _db.Users.CountAsync(u => u.Id != exceptId && u.Role == "Admin" && !u.Disabled);

        private async Task<object> UserDto(User u)
        {
            var now = DateTime.UtcNow;
            var s = await _db.DeviceSessions.Where(x => x.UserId == u.Id && x.RevokedAt == null && x.ExpiresAt > now).ToListAsync();
            return new
            {
                u.Id, u.Email, u.Role, u.DisplayName, u.Disabled, u.EmailPending, u.CreatedAt,
                activeSessions = s.Count, lastSeen = s.Count == 0 ? (DateTime?)null : s.Max(x => x.LastUsedAt)
            };
        }

        // ================================================================== USERS (CRUD)

        // GET api/Admin/users
        [HttpGet("users")]
        public async Task<IActionResult> Users()
        {
            var now = DateTime.UtcNow;
            var users = await _db.Users.OrderBy(u => u.Id).ToListAsync();
            var sessions = await _db.DeviceSessions.Where(s => s.RevokedAt == null && s.ExpiresAt > now)
                .GroupBy(s => s.UserId).Select(g => new { g.Key, n = g.Count(), last = g.Max(x => x.LastUsedAt) }).ToListAsync();
            return Ok(users.Select(u =>
            {
                var s = sessions.FirstOrDefault(x => x.Key == u.Id);
                return new
                {
                    u.Id, u.Email, u.Role, u.DisplayName, u.Disabled, u.EmailPending, u.CreatedAt,
                    activeSessions = s?.n ?? 0, lastSeen = s?.last
                };
            }));
        }

        // GET api/Admin/users/3 -> chi tiết + các thiết bị đang đăng nhập + 10 thao tác gần nhất
        [HttpGet("users/{id:int}")]
        public async Task<IActionResult> GetUser(int id)
        {
            var u = await _db.Users.FindAsync(id);
            if (u == null) return NotFound(new { message = "Không tìm thấy người dùng." });
            var now = DateTime.UtcNow;
            var devices = await _db.DeviceSessions.Where(s => s.UserId == id && s.RevokedAt == null && s.ExpiresAt > now)
                .OrderByDescending(s => s.LastUsedAt).Select(s => new { s.Id, s.DeviceName, s.CreatedAt, s.LastUsedAt }).ToListAsync();
            var activity = await _db.AuditLogs.Where(a => a.UserId == id).OrderByDescending(a => a.CreatedAt).Take(10).ToListAsync();
            return Ok(new { user = await UserDto(u), devices, activity });
        }

        // POST api/Admin/users -> tạo tài khoản (dùng được ngay, không cần xác minh email)
        [HttpPost("users")]
        public async Task<IActionResult> CreateUser([FromBody] CreateUserDto dto)
        {
            var email = Norm(dto.Email);
            if (!ValidEmail(email)) return BadRequest(new { message = "Email không hợp lệ." });
            if (!PasswordOk(dto.Password)) return BadRequest(new { message = "Mật khẩu tối thiểu 8 ký tự, gồm cả chữ và số." });
            var role = RoleOf(dto.Role);
            if (role == null) return BadRequest(new { message = "Vai trò phải là Admin, Operator hoặc Viewer." });
            if (await _db.Users.AnyAsync(u => u.Email.ToLower() == email)) return Conflict(new { message = "Email này đã có tài khoản." });

            var name = (dto.DisplayName ?? "").Trim();
            var u = new User
            {
                Email = email, PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password), Role = role,
                DisplayName = name.Length == 0 ? null : name[..Math.Min(name.Length, 40)], CreatedAt = DateTime.UtcNow
            };
            _db.Users.Add(u);
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "user.create", email, true, "role=" + role);
            return StatusCode(201, await UserDto(u));
        }

        // PUT api/Admin/users/3 -> sửa email / tên / vai trò / khóa
        [HttpPut("users/{id:int}")]
        public async Task<IActionResult> UpdateUser(int id, [FromBody] UpdateUserDto dto)
        {
            var u = await _db.Users.FindAsync(id);
            if (u == null) return NotFound(new { message = "Không tìm thấy người dùng." });
            var changes = new List<string>();

            if (dto.Email != null)
            {
                var email = Norm(dto.Email);
                if (!ValidEmail(email)) return BadRequest(new { message = "Email không hợp lệ." });
                if (email != u.Email && await _db.Users.AnyAsync(x => x.Id != id && x.Email.ToLower() == email))
                    return Conflict(new { message = "Email này đã thuộc tài khoản khác." });
                if (email != u.Email) { changes.Add($"email {u.Email} -> {email}"); u.Email = email; }
            }
            if (dto.Role != null)
            {
                var role = RoleOf(dto.Role);
                if (role == null) return BadRequest(new { message = "Vai trò phải là Admin, Operator hoặc Viewer." });
                if (u.Id == MeId && role != "Admin") return BadRequest(new { message = "Không thể tự hạ quyền chính mình." });
                if (u.Role == "Admin" && role != "Admin" && !u.Disabled && await OtherActiveAdmins(u.Id) == 0)
                    return BadRequest(new { message = "Đây là Admin duy nhất còn hoạt động. Cấp quyền Admin cho người khác trước." });
                if (role != u.Role) { changes.Add($"role {u.Role} -> {role}"); u.Role = role; }
            }
            if (dto.Disabled is bool dis && dis != u.Disabled)
            {
                if (u.Id == MeId && dis) return BadRequest(new { message = "Không thể tự khóa chính mình." });
                if (dis && u.Role == "Admin" && await OtherActiveAdmins(u.Id) == 0)
                    return BadRequest(new { message = "Không thể khóa Admin duy nhất còn hoạt động." });
                u.Disabled = dis;
                changes.Add(dis ? "locked" : "unlocked");
                if (dis)   // khóa -> đăng xuất mọi thiết bị
                {
                    var now = DateTime.UtcNow;
                    foreach (var s in await _db.DeviceSessions.Where(s => s.UserId == u.Id && s.RevokedAt == null).ToListAsync()) s.RevokedAt = now;
                }
            }
            if (dto.DisplayName != null)
            {
                var n = dto.DisplayName.Trim();
                var name = n.Length == 0 ? null : n[..Math.Min(n.Length, 40)];
                if (name != u.DisplayName) { changes.Add("name"); u.DisplayName = name; }
            }
            await _db.SaveChangesAsync();
            if (changes.Count > 0) await _audit.LogAsync(User, "user.update", u.Email, true, string.Join(", ", changes));
            return Ok(await UserDto(u));
        }

        // POST api/Admin/users/3/password -> đặt lại mật khẩu (đăng xuất mọi thiết bị của người đó)
        [HttpPost("users/{id:int}/password")]
        public async Task<IActionResult> ResetPassword(int id, [FromBody] AdminResetPasswordDto dto)
        {
            var u = await _db.Users.FindAsync(id);
            if (u == null) return NotFound(new { message = "Không tìm thấy người dùng." });
            if (!PasswordOk(dto.NewPassword)) return BadRequest(new { message = "Mật khẩu tối thiểu 8 ký tự, gồm cả chữ và số." });
            u.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);
            var now = DateTime.UtcNow;
            foreach (var s in await _db.DeviceSessions.Where(s => s.UserId == id && s.RevokedAt == null).ToListAsync()) s.RevokedAt = now;
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "user.reset_password", u.Email, true);
            return Ok(new { message = "Đã đặt lại mật khẩu và đăng xuất mọi thiết bị của người dùng." });
        }

        // DELETE api/Admin/users/3
        [HttpDelete("users/{id:int}")]
        public async Task<IActionResult> DeleteUser(int id)
        {
            if (id == MeId) return BadRequest(new { message = "Không thể tự xóa chính mình." });
            var u = await _db.Users.FindAsync(id);
            if (u == null) return NotFound(new { message = "Không tìm thấy người dùng." });
            if (u.Role == "Admin" && !u.Disabled && await OtherActiveAdmins(u.Id) == 0)
                return BadRequest(new { message = "Không thể xóa Admin duy nhất còn hoạt động." });
            _db.DeviceSessions.RemoveRange(_db.DeviceSessions.Where(s => s.UserId == id));
            _db.Users.Remove(u);
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "user.delete", u.Email, true);
            return Ok(new { message = "Đã xóa người dùng." });
        }

        // ================================================================== AUDIT (chỉ đọc)

        // GET api/Admin/audit?skip=0&take=50&action=container.&email=vinh&success=false&from=...&to=...
        [HttpGet("audit")]
        public async Task<IActionResult> Audit([FromQuery] int skip = 0, [FromQuery] int take = 50,
            [FromQuery] string? action = null, [FromQuery] string? email = null, [FromQuery] bool? success = null,
            [FromQuery] DateTimeOffset? from = null, [FromQuery] DateTimeOffset? to = null)
        {
            take = Math.Clamp(take, 1, 2000);
            skip = Math.Max(0, skip);
            var q = _db.AuditLogs.AsQueryable();
            if (!string.IsNullOrWhiteSpace(action)) q = q.Where(a => a.Action.StartsWith(action));
            if (!string.IsNullOrWhiteSpace(email)) { var e = email.Trim().ToLower(); q = q.Where(a => a.Email.ToLower().Contains(e)); }
            if (success.HasValue) q = q.Where(a => a.Success == success.Value);
            if (from.HasValue) { var f = from.Value.UtcDateTime; q = q.Where(a => a.CreatedAt >= f); }
            if (to.HasValue) { var t = to.Value.UtcDateTime; q = q.Where(a => a.CreatedAt < t); }
            var total = await q.CountAsync();
            var items = await q.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).Skip(skip).Take(take).ToListAsync();
            return Ok(new { total, skip, take, items });
        }

        // ================================================================== SAO LƯU (danh sách tổng hợp)

        // GET api/Admin/backups?dbKey=&status=&kind=&skip=0&take=50
        [HttpGet("backups")]
        public async Task<IActionResult> Backups([FromQuery] string? dbKey = null, [FromQuery] string? status = null,
            [FromQuery] string? kind = null, [FromQuery] int skip = 0, [FromQuery] int take = 50)
        {
            take = Math.Clamp(take, 1, 500);
            var q = _db.Backups.Where(b => b.Status != "Deleted");
            if (!string.IsNullOrWhiteSpace(dbKey)) q = q.Where(b => b.DbKey == dbKey);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(b => b.Status == status);
            if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(b => b.Kind == kind);
            var total = await q.CountAsync();
            var items = await q.OrderByDescending(b => b.StartedAt).Skip(Math.Max(0, skip)).Take(take).ToListAsync();
            return Ok(new
            {
                total,
                databases = _backup.Databases.Select(d => new { d.Key, d.Name, d.Engine, d.Database }),
                items = items.Select(DatabasesController.BackupDto)
            });
        }

        // GET api/Admin/schedules -> lịch sao lưu của mọi database (kể cả DB chưa có lịch)
        [HttpGet("schedules")]
        public async Task<IActionResult> Schedules()
        {
            var all = await _db.BackupSchedules.ToListAsync();
            var now = DateTime.UtcNow;
            return Ok(_backup.Databases.Select(d =>
            {
                var s = all.FirstOrDefault(x => x.DbKey == d.Key);
                return new
                {
                    dbKey = d.Key, name = d.Name, engine = d.Engine, database = d.Database, serverName = _ssh.ServerName(d.ServerId),
                    exists = s != null,
                    id = s?.Id, enabled = s?.Enabled ?? false, frequency = s?.Frequency, hour = s?.Hour, minute = s?.Minute,
                    compress = s?.Compress, storage = s?.Storage, retentionDays = s?.RetentionDays, lastRunAt = s?.LastRunAt,
                    nextRunAt = s != null && s.Enabled ? BackupWorker.NextDue(s, now) : (DateTime?)null
                };
            }));
        }

        // ================================================================== THỐNG KÊ

        // GET api/Admin/stats?days=7|14|30 -> số liệu theo ngày (giữ cho tương thích)
        [HttpGet("stats")]
        public async Task<IActionResult> Stats([FromQuery] int days = 7)
        {
            days = Math.Clamp(days, 7, 90);
            var since = DateTime.UtcNow.Date.AddDays(-(days - 1));
            var alerts = await _db.Alerts.Where(a => a.CreatedAt >= since).Select(a => new { a.CreatedAt, a.Severity }).ToListAsync();
            var heals = await _db.HealingEvents.Where(h => h.CreatedAt >= since).Select(h => new { h.CreatedAt, h.Result }).ToListAsync();
            var backups = await _db.Backups.Where(b => b.StartedAt >= since).Select(b => new { b.StartedAt, b.Status, b.SizeBytes }).ToListAsync();
            var dayList = Enumerable.Range(0, days).Select(i => since.AddDays(i)).ToList();
            return Ok(new
            {
                users = await _db.Users.CountAsync(),
                days = dayList.Select(d => d.ToString("yyyy-MM-dd")),
                alerts = dayList.Select(d => alerts.Count(a => a.CreatedAt.Date == d)),
                criticalAlerts = dayList.Select(d => alerts.Count(a => a.CreatedAt.Date == d && a.Severity == "critical")),
                heals = dayList.Select(d => heals.Count(h => h.CreatedAt.Date == d && h.Result == "Success")),
                healFailures = dayList.Select(d => heals.Count(h => h.CreatedAt.Date == d && h.Result != "Success")),
                backups = dayList.Select(d => backups.Count(b => b.StartedAt.Date == d && b.Status == "Success")),
                backupBytes = dayList.Select(d => backups.Where(b => b.StartedAt.Date == d && b.Status == "Success").Sum(b => b.SizeBytes))
            });
        }

        // GET api/Admin/analytics?days=7|14|30|90
        // Mọi chỉ số đều có định nghĩa rõ ràng (xem chú thích từng dòng) để số liệu "hợp lý", kiểm chứng được.
        [HttpGet("analytics")]
        public async Task<IActionResult> Analytics([FromQuery] int days = 30, [FromQuery] int tz = 0)
        {
            days = Math.Clamp(days, 1, 90);
            tz = Math.Clamp(tz, -720, 840);                       // lệch múi giờ của trình duyệt (phút), VN = 420
            var off = TimeSpan.FromMinutes(tz);
            var now = DateTime.UtcNow;
            var localToday = (now + off).Date;
            var dayList = Enumerable.Range(0, days).Select(i => localToday.AddDays(i - (days - 1))).ToList();   // ngày theo giờ người xem
            var since = DateTime.SpecifyKind(dayList[0] - off, DateTimeKind.Utc);   // 00:00 giờ người xem, đổi về UTC (Npgsql cần Kind=Utc)
            DateTime Day(DateTime utc) => (utc + off).Date;        // sự kiện thuộc ngày nào (giờ người xem)

            var alerts = await _db.Alerts.Where(a => a.CreatedAt >= since).ToListAsync();
            var heals = await _db.HealingEvents.Where(h => h.CreatedAt >= since).ToListAsync();
            var backups = await _db.Backups.Where(b => b.StartedAt >= since && b.Status != "Running").ToListAsync();
            var audit = await _db.AuditLogs.Where(a => a.CreatedAt >= since).Select(a => new { a.Action, a.Email, a.Success, a.CreatedAt }).ToListAsync();
            var users = await _db.Users.Select(u => new { u.Role, u.Disabled }).ToListAsync();
            var activeUserIds = await _db.DeviceSessions.Where(s => s.LastUsedAt >= since).Select(s => s.UserId).Distinct().CountAsync();

            // --- Độ sẵn sàng (trong thời gian NetOps đang giám sát):
            // mỗi phút MonitorWorker ghi 1 "vòng đo" chung cho mọi server đang SSH được (cùng mốc At).
            // Độ sẵn sàng = số vòng server có mặt ÷ số vòng đo kể từ khi server bắt đầu được đo.
            // Lúc cả hệ thống tắt (tắt máy ảo để tiết kiệm phí) không có vòng đo nào -> không tính là sự cố.
            var rounds = await _db.MetricSamples.Where(m => m.At >= since).Select(m => m.At).Distinct().ToListAsync();
            var servers = new List<object>();
            foreach (var entry in _ssh.Servers.ToList())
            {
                var sid = entry.Id;
                var firstEver = await _db.MetricSamples.Where(m => m.ServerId == sid).MinAsync(m => (DateTime?)m.At);
                var rows = await _db.MetricSamples.Where(m => m.ServerId == sid && m.At >= since)
                    .Select(m => new { m.At, m.Cpu, m.Ram, m.Disk }).ToListAsync();
                var start = firstEver.HasValue && firstEver.Value > since ? firstEver.Value : since;
                var expected = Math.Max(1, rounds.Count(t => t >= start));
                var snap = _state.Get(sid);
                servers.Add(new
                {
                    id = sid,
                    name = _ssh.ServerName(sid),
                    online = snap?.Online ?? false,
                    samples = rows.Count,
                    measuredSince = firstEver,
                    availability = firstEver == null ? (double?)null : Math.Round(Math.Min(100, rows.Count * 100.0 / expected), 2),
                    cpuAvg = rows.Count == 0 ? 0 : Math.Round(rows.Average(r => r.Cpu), 1),
                    cpuP95 = rows.Count == 0 ? 0 : Math.Round(Percentile(rows.Select(r => r.Cpu), 95), 1),
                    cpuPeak = rows.Count == 0 ? 0 : Math.Round(rows.Max(r => r.Cpu), 1),
                    ramAvg = rows.Count == 0 ? 0 : Math.Round(rows.Average(r => r.Ram), 1),
                    ramPeak = rows.Count == 0 ? 0 : Math.Round(rows.Max(r => r.Ram), 1),
                    diskNow = Math.Round(snap?.Disk ?? (rows.Count == 0 ? 0 : rows[^1].Disk), 1)
                });
            }

            // --- Cảnh báo: thời gian xử lý trung bình (MTTR cảnh báo) = trung bình (ResolvedAt - CreatedAt) của cảnh báo đã đóng
            var resolved = alerts.Where(a => a.ResolvedAt != null).ToList();
            // --- Tự phục hồi: MTTR = trung bình thời gian từ lúc ra lệnh tới khi container chạy lại (chỉ lần thành công)
            var healTries = heals.Where(h => h.Action != "give_up").ToList();
            var healOk = healTries.Where(h => h.Result == "Success").ToList();
            // --- Sao lưu: tỉ lệ thành công = Success / (Success + Failed) trong khoảng
            // bản "Deleted" là bản đã thành công rồi bị xóa do quá hạn giữ -> vẫn tính là thành công
            var bOk = backups.Where(b => b.Status is "Success" or "Deleted").ToList();
            var bStored = backups.Where(b => b.Status == "Success").ToList();     // còn đang lưu (dung lượng)
            var bDone = backups.Where(b => b.Status is "Success" or "Failed" or "Deleted").ToList();

            var containers = _state.All().SelectMany(s => s.Containers.Select(c => new { s.Id, c.Status, c.Health })).ToList();
            string Group(string action) => action.Split('.')[0];

            return Ok(new
            {
                days,
                from = since,
                generatedAt = now,
                series = new
                {
                    days = dayList.Select(d => d.ToString("yyyy-MM-dd")),
                    alertsCritical = dayList.Select(d => alerts.Count(a => Day(a.CreatedAt) == d && a.Severity == "critical")),
                    alertsWarning = dayList.Select(d => alerts.Count(a => Day(a.CreatedAt) == d && a.Severity != "critical")),
                    healOk = dayList.Select(d => healTries.Count(h => Day(h.CreatedAt) == d && h.Result == "Success")),
                    healFail = dayList.Select(d => healTries.Count(h => Day(h.CreatedAt) == d && h.Result != "Success")),
                    backupOk = dayList.Select(d => bOk.Count(b => Day(b.StartedAt) == d)),
                    backupFail = dayList.Select(d => backups.Count(b => Day(b.StartedAt) == d && b.Status == "Failed")),
                    backupBytes = dayList.Select(d => bStored.Where(b => Day(b.StartedAt) == d).Sum(b => b.SizeBytes)),
                    actions = dayList.Select(d => audit.Count(a => Day(a.CreatedAt) == d))
                },
                servers,
                alerts = new
                {
                    total = alerts.Count,
                    critical = alerts.Count(a => a.Severity == "critical"),
                    open = await _db.Alerts.CountAsync(a => a.Status == "Active"),
                    mttrSeconds = resolved.Count == 0 ? (double?)null : Math.Round(resolved.Average(a => (a.ResolvedAt!.Value - a.CreatedAt).TotalSeconds)),
                    byKind = alerts.GroupBy(a => a.Kind).Select(g => new { kind = g.Key, count = g.Count() }).OrderByDescending(x => x.count)
                },
                healing = new
                {
                    attempts = healTries.Count,
                    success = healOk.Count,
                    gaveUp = heals.Count(h => h.Action == "give_up"),
                    successRate = healTries.Count == 0 ? (double?)null : Math.Round(healOk.Count * 100.0 / healTries.Count, 1),
                    mttrSeconds = healOk.Count == 0 ? (double?)null : Math.Round(healOk.Average(h => h.DurationSeconds), 1),
                    topContainers = healTries.GroupBy(h => new { h.ServerId, h.Container })
                        .Select(g => new { container = g.Key.Container, serverName = _ssh.ServerName(g.Key.ServerId), count = g.Count() })
                        .OrderByDescending(x => x.count).Take(5)
                },
                backups = new
                {
                    success = bOk.Count,
                    failed = backups.Count(b => b.Status == "Failed"),
                    successRate = bDone.Count == 0 ? (double?)null : Math.Round(bOk.Count * 100.0 / bDone.Count, 1),
                    totalBytes = bStored.Sum(b => b.SizeBytes),
                    byDb = _backup.Databases.Select(d => new
                    {
                        key = d.Key, name = d.Name,
                        count = bOk.Count(b => b.DbKey == d.Key),
                        bytes = bStored.Where(b => b.DbKey == d.Key).Sum(b => b.SizeBytes),
                        last = bOk.Where(b => b.DbKey == d.Key).OrderByDescending(b => b.StartedAt).Select(b => (DateTime?)b.StartedAt).FirstOrDefault()
                    })
                },
                users = new
                {
                    total = users.Count,
                    active = activeUserIds,
                    locked = users.Count(u => u.Disabled),
                    byRole = AllRoles.Select(r => new { role = r, count = users.Count(u => u.Role == r) })
                },
                containers = new
                {
                    total = containers.Count,
                    running = containers.Count(c => c.Status == "Running" && c.Health != "unhealthy"),
                    unhealthy = containers.Count(c => c.Status == "Running" && c.Health == "unhealthy"),
                    stopped = containers.Count(c => c.Status != "Running")
                },
                activity = new
                {
                    total = audit.Count,
                    failed = audit.Count(a => !a.Success),
                    byGroup = audit.GroupBy(a => Group(a.Action)).Select(g => new { group = g.Key, count = g.Count() }).OrderByDescending(x => x.count),
                    topActors = audit.GroupBy(a => a.Email).Select(g => new { email = g.Key, count = g.Count() }).OrderByDescending(x => x.count).Take(5)
                }
            });
        }

        private static double Percentile(IEnumerable<double> values, double p)
        {
            var arr = values.OrderBy(v => v).ToArray();
            if (arr.Length == 0) return 0;
            var rank = p / 100.0 * (arr.Length - 1);
            int lo = (int)Math.Floor(rank), hi = (int)Math.Ceiling(rank);
            return arr[lo] + (arr[hi] - arr[lo]) * (rank - lo);
        }
    }
}
