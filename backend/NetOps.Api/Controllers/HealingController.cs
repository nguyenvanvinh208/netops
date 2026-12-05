using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetOps.Api.Data;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    public class PolicyEditDto
    {
        public bool? AutoHeal { get; set; }
        public string? Desired { get; set; }   // Running | Stopped
    }

    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class HealingController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly SshRunner _ssh;
        private readonly HealingOptions _o;

        private readonly AuditService _audit;

        public HealingController(AppDbContext db, SshRunner ssh, IOptions<HealingOptions> o, AuditService audit)
        {
            _db = db; _ssh = ssh; _o = o.Value; _audit = audit;
        }

        // GET api/Healing?take=50 -> lịch sử auto-healing + thống kê hôm nay
        [HttpGet]
        public async Task<IActionResult> List([FromQuery] int take = 50)
        {
            take = Math.Clamp(take, 1, 200);
            var today = DateTime.UtcNow.Date;
            var todayEvents = await _db.HealingEvents.Where(h => h.CreatedAt >= today && h.Action != "give_up").ToListAsync();
            int ok = todayEvents.Count(h => h.Result == "Success");
            var items = await _db.HealingEvents.OrderByDescending(h => h.CreatedAt).Take(take).ToListAsync();
            return Ok(new
            {
                enabled = _o.Enabled,
                today = todayEvents.Count,
                todaySuccess = ok,
                successRate = todayEvents.Count == 0 ? 100 : Math.Round(100.0 * ok / todayEvents.Count),
                total = await _db.HealingEvents.CountAsync(h => h.Action != "give_up"),
                items = items.Select(h => HealingService.Dto(h, _ssh.ServerName(h.ServerId)))
            });
        }

        // GET api/Healing/policies -> container nào đang bật auto-healing, trạng thái mong muốn
        [HttpGet("policies")]
        public async Task<IActionResult> Policies()
        {
            var list = await _db.ContainerPolicies.OrderBy(p => p.ServerId).ThenBy(p => p.Name).ToListAsync();
            return Ok(list.Select(p => new
            {
                p.Id, p.ServerId, serverName = _ssh.ServerName(p.ServerId), p.Name, p.AutoHeal, p.Desired, p.UpdatedAt, p.UpdatedBy
            }));
        }

        // GET api/Healing/rules -> ngưỡng & luật đang áp dụng (chỉ đọc, sửa trong appsettings / biến môi trường)
        [HttpGet("rules")]
        public IActionResult Rules() => Ok(new
        {
            _o.Enabled, _o.IntervalSeconds, _o.CpuThreshold, _o.RamThreshold, _o.DiskThreshold, _o.SustainedCycles,
            _o.ContainerCpuThreshold, _o.ContainerRamThreshold, _o.HealOnHighUsage, _o.MaxAttempts, _o.WindowMinutes, _o.BackoffSeconds
        });

        // PUT api/Healing/policies/5  { autoHeal: true, desired: "Running" }
        [Authorize(Roles = "Admin,Operator")]
        [HttpPut("policies/{id:int}")]
        public async Task<IActionResult> UpdatePolicy(int id, [FromBody] PolicyEditDto dto)
        {
            var p = await _db.ContainerPolicies.FindAsync(id);
            if (p == null) return NotFound(new { message = "Không tìm thấy chính sách." });
            if (dto.Desired != null && dto.Desired is not ("Running" or "Stopped"))
                return BadRequest(new { message = "Trạng thái mong muốn phải là Running hoặc Stopped." });
            if (dto.AutoHeal is bool a) p.AutoHeal = a;
            if (dto.Desired != null) p.Desired = dto.Desired;
            p.UpdatedAt = DateTime.UtcNow;
            p.UpdatedBy = User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value ?? "user";
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "container.policy", $"{p.ServerId}/{p.Name}", true, $"autoHeal={p.AutoHeal} desired={p.Desired}");
            return Ok(new { message = "Đã cập nhật chính sách.", p.Id, p.AutoHeal, p.Desired });
        }

        // DELETE api/Healing/policies/5 -> xóa chính sách (container còn tồn tại thì lần đo sau sẽ tạo lại mặc định)
        [Authorize(Roles = "Admin")]
        [HttpDelete("policies/{id:int}")]
        public async Task<IActionResult> DeletePolicy(int id)
        {
            var p = await _db.ContainerPolicies.FindAsync(id);
            if (p == null) return NotFound(new { message = "Không tìm thấy chính sách." });
            _db.ContainerPolicies.Remove(p);
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "container.policy.delete", $"{p.ServerId}/{p.Name}", true);
            return Ok(new { message = "Đã xóa chính sách." });
        }
    }
}
