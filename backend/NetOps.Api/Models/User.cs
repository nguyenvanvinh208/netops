using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace NetOps.Api.Models
{
	public class User
	{
		[Key]
		public int Id { get; set; }

		[Required]
		public string Email { get; set; } = string.Empty;

		[Required]
		[JsonIgnore] // Giấu mật khẩu, không bao giờ vô tình gửi password xuống App Android
		public string PasswordHash { get; set; } = string.Empty;

		[Required]
		public string Role { get; set; } = "Operator"; // Admin | Operator | Viewer

		// true = vừa đăng ký, chưa nhập mã xác minh email (chưa được đăng nhập)
		// Tài khoản cũ có sẵn trong DB sẽ mặc định false = đã xác minh, vẫn đăng nhập bình thường.
		public bool EmailPending { get; set; } = false;

		// ----- hồ sơ + cài đặt app -----
		public string? DisplayName { get; set; }
		public int Avatar { get; set; } = 0;              // 0 Classic, 1 Shield, 2 Server, 3 Bolt
		public int PollSeconds { get; set; } = 15;        // tần suất làm mới dự phòng khi mất realtime
		public bool NotifyEnabled { get; set; } = true;
		public bool DarkMode { get; set; } = true;
		public bool Biometric { get; set; } = false;
		public bool Disabled { get; set; } = false;       // Admin khóa tài khoản
		public DateTime? CreatedAt { get; set; }
	}
}
