using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetOps.Api.Data;
using NetOps.Api.Hubs;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class AlertsController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly SshRunner _ssh;
        private readonly DockerManager _docker;
        private readonly AuditService _audit;
        private readonly Notifier _notify;

        public AlertsController(AppDbContext db, SshRunner ssh, DockerManager docker, AuditService audit, Notifier notify)
        {
            _db = db; _ssh = ssh; _docker = docker; _audit = audit; _notify = notify;
        }

        // GET api/Alerts?filter=all|active|critical|resolved&take=50
        [HttpGet]
        public async Task<IActionResult> List([FromQuery] string filter = "all", [FromQuery] int take = 50)
        {
            take = Math.Clamp(take, 1, 200);
            var q = _db.Alerts.AsQueryable();
            q = filter switch
            {
                "active" => q.Where(a => a.Status == "Active"),
                "critical" => q.Where(a => a.Severity == "critical" && a.Status == "Active"),
                "resolved" => q.Where(a => a.Status == "Resolved"),
                _ => q
            };
            var items = await q.OrderByDescending(a => a.Status == "Active").ThenByDescending(a => a.CreatedAt).Take(take).ToListAsync();
            var since = DateTime.UtcNow.AddHours(-24);
            return Ok(new
            {
                active = await _db.Alerts.CountAsync(a => a.Status == "Active"),
                critical = await _db.Alerts.CountAsync(a => a.Status == "Active" && a.Severity == "critical"),
                resolved24h = await _db.Alerts.CountAsync(a => a.Status == "Resolved" && a.ResolvedAt >= since),
                items = items.Select(a => AlertEngine.Dto(a, _ssh.ServerName(a.ServerId)))
            });
        }

        // GET api/Alerts/5 -> chi tiết + log gần nhất của container + số lần auto-heal
        [HttpGet("{id:int}")]
        public async Task<IActionResult> Detail(int id)
        {
            var a = await _db.Alerts.FindAsync(id);
            if (a == null) return NotFound(new { message = "Không tìm thấy cảnh báo." });

            List<string> logs = new();
            int restarts = 0;
            if (!string.IsNullOrEmpty(a.Container) && DockerManager.IsValidName(a.Container))
            {
                logs = await _docker.LogsAsync(a.ServerId, a.Container, 20);
                restarts = await _db.HealingEvents.CountAsync(h => h.ServerId == a.ServerId && h.Container == a.Container && h.CreatedAt >= a.CreatedAt.AddMinutes(-5));
            }
            else
            {
                var samples = await _db.MetricSamples.Where(m => m.ServerId == a.ServerId && m.At >= a.CreatedAt.AddMinutes(-10))
                    .OrderBy(m => m.At).Take(20).ToListAsync();
                logs = samples.Select(m => $"[{m.At:HH:mm:ss}] cpu={m.Cpu}% ram={m.Ram}% disk={m.Disk}%").ToList();
            }
            return Ok(new { alert = AlertEngine.Dto(a, _ssh.ServerName(a.ServerId)), restarts, logs });
        }

        // POST api/Alerts/5/ack -> đánh dấu đã xem (không đóng cảnh báo)
        [Authorize(Roles = "Admin,Operator")]
        [HttpPost("{id:int}/ack")]
        public async Task<IActionResult> Ack(int id)
        {
            var a = await _db.Alerts.FindAsync(id);
            if (a == null) return NotFound(new { message = "Không tìm thấy cảnh báo." });
            a.AcknowledgedAt = DateTime.UtcNow;
            a.AcknowledgedBy = User.FindFirstValue(ClaimTypes.Email);
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "alert.ack", a.Key, true, a.Title);
            return Ok(new { message = "Đã ghi nhận cảnh báo." });
        }

        // POST api/Alerts/5/resolve -> đóng tay
        [Authorize(Roles = "Admin,Operator")]
        [HttpPost("{id:int}/resolve")]
        public async Task<IActionResult> Resolve(int id)
        {
            var a = await _db.Alerts.FindAsync(id);
            if (a == null) return NotFound(new { message = "Không tìm thấy cảnh báo." });
            if (a.Status != "Resolved")
            {
                a.Status = "Resolved";
                a.ResolvedAt = DateTime.UtcNow;
                a.AcknowledgedAt ??= DateTime.UtcNow;
                a.AcknowledgedBy ??= User.FindFirstValue(ClaimTypes.Email);
                await _db.SaveChangesAsync();
                await _audit.LogAsync(User, "alert.resolve", a.Key, true, a.Title);
                await _notify.Send("alert", AlertEngine.Dto(a, _ssh.ServerName(a.ServerId)));
            }
            return Ok(new { message = "Đã đóng cảnh báo." });
        }

        // DELETE api/Alerts/5 -> xóa cảnh báo ĐÃ đóng (chỉ Admin); cảnh báo đang mở phải đóng trước
        [Authorize(Roles = "Admin")]
        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Delete(int id)
        {
            var a = await _db.Alerts.FindAsync(id);
            if (a == null) return NotFound(new { message = "Không tìm thấy cảnh báo." });
            if (a.Status == "Active") return BadRequest(new { message = "Cảnh báo đang mở. Đóng cảnh báo trước khi xóa." });
            _db.Alerts.Remove(a);
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "alert.delete", a.Key, true, a.Title);
            return Ok(new { message = "Đã xóa cảnh báo." });
        }
    }
}
