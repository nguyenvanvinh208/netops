using System.Security.Claims;
using NetOps.Api.Data;
using NetOps.Api.Models;

namespace NetOps.Api.Services
{
    /// <summary>Ghi nhật ký kiểm toán (Audit log): ai, làm gì, trên đối tượng nào, kết quả.</summary>
    public class AuditService
    {
        private readonly AppDbContext _db;
        private readonly ILogger<AuditService> _log;

        public AuditService(AppDbContext db, ILogger<AuditService> log) { _db = db; _log = log; }

        public async Task LogAsync(ClaimsPrincipal? user, string action, string target, bool success, string detail = "", string? ip = null)
        {
            int? uid = int.TryParse(user?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
            var email = user?.FindFirstValue(ClaimTypes.Email) ?? "system";
            _log.LogInformation("AUDIT {User} {Action} {Target} => {Ok} {Detail}", email, action, target, success, detail);
            _db.AuditLogs.Add(new AuditLog
            {
                UserId = uid,
                Email = email,
                Action = action,
                Target = target,
                Detail = detail.Length > 1000 ? detail[..1000] : detail,
                Success = success,
                Ip = ip,
                CreatedAt = DateTime.UtcNow
            });
            await _db.SaveChangesAsync();
        }
    }
}
