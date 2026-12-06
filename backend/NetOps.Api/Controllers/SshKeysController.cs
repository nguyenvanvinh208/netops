using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetOps.Api.Data;
using NetOps.Api.Models;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    public class UploadKeyDto
    {
        public string Name { get; set; } = "";
        public string PublicKey { get; set; } = "";       // nguyên dòng id_ed25519.pub: "ssh-ed25519 AAAA... comment"
        public List<int> ServerIds { get; set; } = new() { 1, 2 };
        public int? ExpiresInDays { get; set; }
    }

    public class UpdateKeyDto
    {
        public string? Name { get; set; }
        public int? ExpiresInDays { get; set; }   // >0: hết hạn sau N ngày kể từ bây giờ; 0: không hết hạn; null: giữ nguyên
    }

    /// <summary>
    /// SSH Key Manager: cấp / thu hồi quyền SSH vào server bằng cách thêm / xóa public key trong ~/.ssh/authorized_keys.
    /// Key "hệ thống" (NetOps dùng để giám sát) chỉ xem, không thu hồi từ app (thu hồi là mất giám sát).
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class SshKeysController : ControllerBase
    {
        private static readonly Regex KeyRule = new(@"^(ssh-ed25519|ssh-rsa|ecdsa-sha2-nistp256|ecdsa-sha2-nistp384|ecdsa-sha2-nistp521)\s+([A-Za-z0-9+/]+={0,3})(\s.*)?$", RegexOptions.Compiled);

        private readonly AppDbContext _db;
        private readonly SshRunner _ssh;
        private readonly MonitorState _state;
        private readonly AuditService _audit;

        public SshKeysController(AppDbContext db, SshRunner ssh, MonitorState state, AuditService audit)
        {
            _db = db; _ssh = ssh; _state = state; _audit = audit;
        }

        private static object KeyDto(SshKeyRecord k, Func<int, string> name) => new
        {
            id = k.Id,
            name = k.Name,
            keyType = k.KeyType,
            fingerprint = k.Fingerprint,
            status = k.Status,
            servers = k.ServerIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Select(i => new { id = i, name = name(i) }),
            createdAt = k.CreatedAt,
            expiresAt = k.ExpiresAt,
            revokedAt = k.RevokedAt,
            createdBy = k.CreatedBy
        };

        // GET api/SshKeys -> key hệ thống + các key đã cấp.
        // Chỉ Admin (quyền tối thiểu): Operator / Viewer không cần biết IP, user SSH, ai đang giữ key.
        [Authorize(Roles = "Admin")]
        [HttpGet]
        public async Task<IActionResult> List()
        {
            var (type, fp) = _ssh.SystemKeyInfo();
            var servers = _ssh.Servers.Select(e =>
            {
                var s = _state.Get(e.Id);
                return new { id = e.Id, name = e.Name, host = e.Host, user = e.User, access = s == null ? "UNKNOWN" : s.Online ? "GRANTED" : "NO ACCESS", lastCheck = s?.At };
            }).ToList();
            var keys = await _db.SshKeys.OrderByDescending(k => k.CreatedAt).ToListAsync();
            return Ok(new
            {
                systemKey = new { name = "netops-monitor", keyType = type, fingerprint = fp, status = "ACTIVE", servers },
                keys = keys.Select(k => KeyDto(k, _ssh.ServerName))
            });
        }

        // POST api/SshKeys -> cấp quyền SSH cho 1 public key (chỉ Admin)
        [Authorize(Roles = "Admin")]
        [HttpPost]
        public async Task<IActionResult> Upload([FromBody] UploadKeyDto dto)
        {
            var m = KeyRule.Match((dto.PublicKey ?? "").Trim());
            if (!m.Success) return BadRequest(new { message = "Public key không hợp lệ (cần dạng 'ssh-ed25519 AAAA...')." });
            var type = m.Groups[1].Value;
            var body = m.Groups[2].Value;
            byte[] blob;
            try { blob = Convert.FromBase64String(body); } catch { return BadRequest(new { message = "Public key không phải base64 hợp lệ." }); }
            var fp = "SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=');
            if (await _db.SshKeys.AnyAsync(k => k.Fingerprint == fp && k.Status == "Active"))
                return Conflict(new { message = "Key này đã được cấp quyền." });
            var ids = dto.ServerIds.Distinct().Where(_ssh.IsValidServer).ToList();
            if (ids.Count == 0) return BadRequest(new { message = "Chọn ít nhất 1 server." });
            var name = Regex.Replace(dto.Name ?? "", @"[^A-Za-z0-9 _.@-]", "").Trim();
            if (name.Length == 0) name = "key-" + DateTime.UtcNow.ToString("yyyyMMdd");

            var rec = new SshKeyRecord
            {
                Name = name, KeyType = type, PublicKey = body, Fingerprint = fp, ServerIds = string.Join(',', ids),
                Status = "Active", CreatedAt = DateTime.UtcNow, CreatedBy = User.FindFirstValue(ClaimTypes.Email),
                ExpiresAt = dto.ExpiresInDays is > 0 ? DateTime.UtcNow.AddDays(dto.ExpiresInDays.Value) : null
            };
            _db.SshKeys.Add(rec);
            await _db.SaveChangesAsync();

            // comment do NetOps tự đặt (không dùng comment người dùng gửi) -> không thể chèn lệnh
            var line = $"{type} {body} netops-key-{rec.Id}";
            var errors = new List<string>();
            foreach (var id in ids)
            {
                var r = await _ssh.RunAsync(id,
                    "mkdir -p ~/.ssh && chmod 700 ~/.ssh && touch ~/.ssh/authorized_keys && chmod 600 ~/.ssh/authorized_keys && " +
                    $"(grep -qF {SshRunner.Q(body)} ~/.ssh/authorized_keys || echo {SshRunner.Q(line)} >> ~/.ssh/authorized_keys)", 20);
                if (!r.Ok) errors.Add($"{_ssh.ServerName(id)}: {r.Text}");
            }
            await _audit.LogAsync(User, "sshkey.upload", fp, errors.Count == 0, string.Join("; ", errors));
            if (errors.Count > 0) return StatusCode(502, new { message = "Một số server lỗi: " + string.Join("; ", errors), key = KeyDto(rec, _ssh.ServerName) });
            return Ok(new { message = "Đã cấp quyền SSH.", key = KeyDto(rec, _ssh.ServerName) });
        }

        // PUT api/SshKeys/5 -> đổi tên gợi nhớ / hạn dùng (không đổi nội dung key)
        [Authorize(Roles = "Admin")]
        [HttpPut("{id:int}")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateKeyDto dto)
        {
            var k = await _db.SshKeys.FindAsync(id);
            if (k == null) return NotFound(new { message = "Không tìm thấy key." });
            if (dto.Name != null)
            {
                var name = Regex.Replace(dto.Name, @"[^A-Za-z0-9 _.@-]", "").Trim();
                if (name.Length == 0) return BadRequest(new { message = "Tên chỉ gồm chữ, số, dấu cách và _ . @ -" });
                k.Name = name.Length > 60 ? name[..60] : name;
            }
            if (dto.ExpiresInDays is int d)
            {
                if (d < 0 || d > 3650) return BadRequest(new { message = "Hạn dùng từ 0 đến 3650 ngày." });
                k.ExpiresAt = d == 0 ? null : DateTime.UtcNow.AddDays(d);
            }
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "sshkey.update", k.Fingerprint, true, $"name={k.Name} expires={k.ExpiresAt:yyyy-MM-dd}");
            return Ok(new { message = "Đã cập nhật key.", key = KeyDto(k, _ssh.ServerName) });
        }

        // DELETE api/SshKeys/5/record -> xóa hẳn bản ghi của key ĐÃ thu hồi (dọn danh sách)
        [Authorize(Roles = "Admin")]
        [HttpDelete("{id:int}/record")]
        public async Task<IActionResult> Purge(int id)
        {
            var k = await _db.SshKeys.FindAsync(id);
            if (k == null) return NotFound(new { message = "Không tìm thấy key." });
            if (k.Status != "Revoked") return BadRequest(new { message = "Phải thu hồi key trước khi xóa bản ghi." });
            _db.SshKeys.Remove(k);
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "sshkey.purge", k.Fingerprint, true, k.Name);
            return Ok(new { message = "Đã xóa bản ghi key." });
        }

        // DELETE api/SshKeys/5 -> thu hồi: xóa dòng key khỏi authorized_keys trên mọi server đã cấp
        [Authorize(Roles = "Admin")]
        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Revoke(int id)
        {
            var k = await _db.SshKeys.FindAsync(id);
            if (k == null) return NotFound(new { message = "Không tìm thấy key." });
            if (k.Status == "Revoked") return Ok(new { message = "Key đã bị thu hồi trước đó." });

            var errors = new List<string>();
            foreach (var sid in k.ServerIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Where(_ssh.IsValidServer))
            {
                // base64 không chứa '#', nên dùng # làm dấu phân cách cho sed
                var r = await _ssh.RunAsync(sid, $"[ -f ~/.ssh/authorized_keys ] && sed -i {SshRunner.Q("\\#" + k.PublicKey + "#d")} ~/.ssh/authorized_keys; true", 20);
                if (!r.Ok) errors.Add($"{_ssh.ServerName(sid)}: {r.Text}");
            }
            k.Status = "Revoked";
            k.RevokedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "sshkey.revoke", k.Fingerprint, errors.Count == 0, string.Join("; ", errors));
            return Ok(new { message = errors.Count == 0 ? "Đã thu hồi key." : "Đã thu hồi (một số server lỗi): " + string.Join("; ", errors) });
        }
    }
}
