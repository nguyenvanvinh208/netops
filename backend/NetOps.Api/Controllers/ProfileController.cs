using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using NetOps.Api.Data;
using NetOps.Api.Models;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    public class SettingsDto
    {
        public int? PollSeconds { get; set; }
        public bool? NotifyEnabled { get; set; }
        public bool? DarkMode { get; set; }
        public bool? Biometric { get; set; }
    }

    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ProfileController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly AuditService _audit;

        public ProfileController(AppDbContext context, AuditService audit)
        {
            _context = context;
            _audit = audit;
        }

        private async Task<User?> Me()
        {
            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) return null;
            return await _context.Users.FindAsync(id);
        }

        /// <summary>Quyền theo vai trò (RBAC) - app hiển thị ở mục "Current permissions".</summary>
        public static object Permissions(string role) => new
        {
            containers = role == "Viewer" ? "view" : "control",
            database = "view",
            backupRestore = role == "Admin" ? "full" : role == "Operator" ? "backup" : "view",
            sshKeys = role == "Admin" ? "manage" : "none",
            users = role == "Admin" ? "manage" : "none"
        };

        private static object Dto(User u) => new
        {
            id = u.Id,
            email = u.Email,
            role = u.Role,
            displayName = string.IsNullOrWhiteSpace(u.DisplayName) ? u.Email.Split('@')[0] : u.DisplayName,
            avatar = u.Avatar,
            permissions = Permissions(u.Role),
            settings = new { pollSeconds = u.PollSeconds, notifyEnabled = u.NotifyEnabled, darkMode = u.DarkMode, biometric = u.Biometric }
        };

        // 1. Xem thông tin cá nhân (kèm vai trò, quyền, cài đặt)
        [HttpGet("me")]
        public async Task<IActionResult> GetMyProfile()
        {
            var user = await Me();
            if (user == null) return Unauthorized(new { message = "Token không hợp lệ hoặc đã hết hạn." });
            return Ok(Dto(user));
        }

        // 2. Cập nhật thông tin cá nhân (tên hiển thị, avatar, email)
        [HttpPut("update")]
        public async Task<IActionResult> UpdateProfile([FromBody] NetOps.Api.DTOs.UpdateProfileDto model)
        {
            var user = await Me();
            if (user == null) return Unauthorized(new { message = "Token không hợp lệ hoặc đã hết hạn." });

            if (!string.IsNullOrEmpty(model.Email))
            {
                var mail = model.Email.Trim().ToLowerInvariant();
                var existingUser = await _context.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == mail);
                if (existingUser != null && existingUser.Id != user.Id)
                    return BadRequest(new { message = "Email này đã được sử dụng bởi tài khoản khác." });
                user.Email = mail;
            }
            if (model.DisplayName != null)
            {
                var n = model.DisplayName.Trim();
                user.DisplayName = n.Length == 0 ? null : n[..Math.Min(n.Length, 40)];
            }
            if (model.Avatar is >= 0 and <= 3) user.Avatar = model.Avatar.Value;

            await _context.SaveChangesAsync();
            return Ok(new { message = "Cập nhật thông tin thành công!", profile = Dto(user) });
        }

        // 3. Đổi mật khẩu
        [HttpPut("change-password")]
        public async Task<IActionResult> ChangePassword([FromBody] NetOps.Api.DTOs.ChangePasswordDto model)
        {
            var user = await Me();
            if (user == null) return Unauthorized(new { message = "Token không hợp lệ hoặc đã hết hạn." });

            if (!BCrypt.Net.BCrypt.Verify(model.OldPassword, user.PasswordHash))
                return BadRequest(new { message = "Mật khẩu cũ không chính xác." });
            if (string.IsNullOrEmpty(model.NewPassword) || model.NewPassword.Length < 8
                || !model.NewPassword.Any(char.IsDigit) || !model.NewPassword.Any(char.IsLetter))
                return BadRequest(new { message = "Mật khẩu tối thiểu 8 ký tự, gồm cả chữ và số." });

            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(model.NewPassword);
            await _context.SaveChangesAsync();
            await _audit.LogAsync(User, "user.change_password", user.Email, true);
            return Ok(new { message = "Đổi mật khẩu thành công!" });
        }

        // 4. Cài đặt app (đồng bộ giữa các thiết bị)
        [HttpPut("settings")]
        public async Task<IActionResult> UpdateSettings([FromBody] SettingsDto dto)
        {
            var user = await Me();
            if (user == null) return Unauthorized(new { message = "Token không hợp lệ hoặc đã hết hạn." });
            if (dto.PollSeconds is int p) user.PollSeconds = Math.Clamp(p, 5, 300);
            if (dto.NotifyEnabled is bool n) user.NotifyEnabled = n;
            if (dto.DarkMode is bool d) user.DarkMode = d;
            if (dto.Biometric is bool b) user.Biometric = b;
            await _context.SaveChangesAsync();
            return Ok(Dto(user));
        }
    }
}
