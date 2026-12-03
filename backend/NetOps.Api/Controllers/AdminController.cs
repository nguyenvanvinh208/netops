using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetOps.Api.Data;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    public class UpdateUserDto
    {
        public string? Role { get; set; }        // Admin | Operator | Viewer
        public bool? Disabled { get; set; }
        public string? DisplayName { get; set; }
    }

    /// <summary>Quản trị (cho Web Admin / Postman): người dùng + phân quyền RBAC, nhật ký audit, thống kê. Chỉ Admin.</summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(Roles = "Admin")]
    public class AdminController : ControllerBase
    {
        private static readonly string[] Roles = { "Admin", "Operator", "Viewer" };
        private readonly AppDbContext _db;
        private readonly AuditService _audit;

        public AdminController(AppDbContext db, AuditService audit) { _db = db; _audit = audit; }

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

        // PUT api/Admin/users/3 -> đổi vai trò / khóa / mở khóa
        [HttpPut("users/{id:int}")]
        public async Task<IActionResult> UpdateUser(int id, [FromBody] UpdateUserDto dto)
        {
            var u = await _db.Users.FindAsync(id);
            if (u == null) return NotFound(new { message = "Không tìm thấy người dùng." });
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var me);

            if (dto.Role != null)
            {
                var role = Roles.FirstOrDefault(r => string.Equals(r, dto.Role, StringComparison.OrdinalIgnoreCase));
                if (role == null) return BadRequest(new { message = "Vai trò phải là Admin, Operator hoặc Viewer." });
                if (u.Id == me && role != "Admin") return BadRequest(new { message = "Không thể tự hạ quyền chính mình." });
                u.Role = role;
            }
            if (dto.Disabled is bool dis)
            {
                if (u.Id == me && dis) return BadRequest(new { message = "Không thể tự khóa chính mình." });
                u.Disabled = dis;
                if (dis)   // khóa -> đăng xuất mọi thiết bị
                {
                    var now = DateTime.UtcNow;
                    foreach (var s in await _db.DeviceSessions.Where(s => s.UserId == u.Id && s.RevokedAt == null).ToListAsync()) s.RevokedAt = now;
                }
            }
            if (dto.DisplayName != null) u.DisplayName = dto.DisplayName.Trim().Length == 0 ? null : dto.DisplayName.Trim();
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "user.update", u.Email, true, $"role={u.Role} disabled={u.Disabled}");
            return Ok(new { message = "Đã cập nhật.", u.Id, u.Email, u.Role, u.Disabled });
        }

        // DELETE api/Admin/users/3
        [HttpDelete("users/{id:int}")]
        public async Task<IActionResult> DeleteUser(int id)
        {
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var me);
            if (id == me) return BadRequest(new { message = "Không thể tự xóa chính mình." });
            var u = await _db.Users.FindAsync(id);
            if (u == null) return NotFound(new { message = "Không tìm thấy người dùng." });
            _db.DeviceSessions.RemoveRange(_db.DeviceSessions.Where(s => s.UserId == id));
            _db.Users.Remove(u);
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "user.delete", u.Email, true);
            return Ok(new { message = "Đã xóa người dùng." });
        }

        // GET api/Admin/audit?take=100&action=container.
        [HttpGet("audit")]
        public async Task<IActionResult> Audit([FromQuery] int take = 100, [FromQuery] string? action = null, [FromQuery] string? email = null)
        {
            take = Math.Clamp(take, 1, 500);
            var q = _db.AuditLogs.AsQueryable();
            if (!string.IsNullOrWhiteSpace(action)) q = q.Where(a => a.Action.StartsWith(action));
            if (!string.IsNullOrWhiteSpace(email)) q = q.Where(a => a.Email == email);
            return Ok(await q.OrderByDescending(a => a.CreatedAt).Take(take).ToListAsync());
        }

        // GET api/Admin/stats -> số liệu cho biểu đồ thống kê của Web Admin (7 ngày gần nhất)
        [HttpGet("stats")]
        public async Task<IActionResult> Stats()
        {
            var since = DateTime.UtcNow.Date.AddDays(-6);
            var alerts = await _db.Alerts.Where(a => a.CreatedAt >= since).Select(a => new { a.CreatedAt, a.Severity }).ToListAsync();
            var heals = await _db.HealingEvents.Where(h => h.CreatedAt >= since).Select(h => new { h.CreatedAt, h.Result }).ToListAsync();
            var backups = await _db.Backups.Where(b => b.StartedAt >= since).Select(b => new { b.StartedAt, b.Status, b.SizeBytes }).ToListAsync();
            var days = Enumerable.Range(0, 7).Select(i => since.AddDays(i)).ToList();
            return Ok(new
            {
                users = await _db.Users.CountAsync(),
                days = days.Select(d => d.ToString("yyyy-MM-dd")),
                alerts = days.Select(d => alerts.Count(a => a.CreatedAt.Date == d)),
                criticalAlerts = days.Select(d => alerts.Count(a => a.CreatedAt.Date == d && a.Severity == "critical")),
                heals = days.Select(d => heals.Count(h => h.CreatedAt.Date == d && h.Result == "Success")),
                healFailures = days.Select(d => heals.Count(h => h.CreatedAt.Date == d && h.Result != "Success")),
                backups = days.Select(d => backups.Count(b => b.StartedAt.Date == d && b.Status == "Success")),
                backupBytes = days.Select(d => backups.Where(b => b.StartedAt.Date == d && b.Status == "Success").Sum(b => b.SizeBytes))
            });
        }
    }
}
