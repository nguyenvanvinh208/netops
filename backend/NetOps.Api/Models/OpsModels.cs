using System.ComponentModel.DataAnnotations;

namespace NetOps.Api.Models
{
    /// <summary>Một mẫu CPU/RAM/Disk của server (lưu mỗi phút) để vẽ biểu đồ 1H/24H/7D/30D.</summary>
    public class MetricSample
    {
        [Key] public long Id { get; set; }
        public int ServerId { get; set; }
        public DateTime At { get; set; }
        public double Cpu { get; set; }
        public double Ram { get; set; }
        public double Disk { get; set; }
    }

    /// <summary>Cảnh báo. Key dùng để không tạo trùng: mỗi vấn đề chỉ có 1 cảnh báo đang mở.</summary>
    public class Alert
    {
        [Key] public int Id { get; set; }
        [Required] public string Key { get; set; } = string.Empty;          // vd "cpu:1", "container:2:postgres"
        [Required] public string Severity { get; set; } = "warning";        // critical | warning | info
        [Required] public string Kind { get; set; } = string.Empty;         // server_offline | cpu | ram | disk | container_down | container_unhealthy | heal_failed
        [Required] public string Title { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public int ServerId { get; set; }
        public string? Container { get; set; }
        public double? Value { get; set; }                                  // giá trị đo lúc phát hiện (vd CPU 97)
        public double? PeakValue { get; set; }
        public string Status { get; set; } = "Active";                      // Active | Resolved
        public DateTime CreatedAt { get; set; }
        public DateTime? ResolvedAt { get; set; }
        public DateTime? AcknowledgedAt { get; set; }
        public string? AcknowledgedBy { get; set; }
    }

    /// <summary>Chính sách cho từng container: có tự phục hồi không, trạng thái mong muốn là gì.</summary>
    public class ContainerPolicy
    {
        [Key] public int Id { get; set; }
        public int ServerId { get; set; }
        [Required] public string Name { get; set; } = string.Empty;
        public bool AutoHeal { get; set; } = true;
        public string Desired { get; set; } = "Running";                    // Running | Stopped (admin chủ động stop)
        public DateTime UpdatedAt { get; set; }
        public string? UpdatedBy { get; set; }
    }

    /// <summary>Lịch sử mỗi lần auto-healing ra tay.</summary>
    public class HealingEvent
    {
        [Key] public int Id { get; set; }
        public int ServerId { get; set; }
        [Required] public string Container { get; set; } = string.Empty;
        [Required] public string Reason { get; set; } = string.Empty;       // crashed | unhealthy | high_cpu | high_ram
        [Required] public string Action { get; set; } = "restart";          // start | restart | give_up
        [Required] public string Result { get; set; } = "Success";          // Success | Failed | GaveUp
        public int Attempt { get; set; }
        public double DurationSeconds { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
    }

    /// <summary>Một bản backup database.</summary>
    public class BackupRecord
    {
        [Key] public int Id { get; set; }
        [Required] public string DbKey { get; set; } = string.Empty;        // khớp Backup:Databases[].Key
        [Required] public string FileName { get; set; } = string.Empty;
        public string Location { get; set; } = string.Empty;                // đường dẫn blob hoặc đường dẫn file trên server
        public string Storage { get; set; } = "AzureBlob";                  // Local | AzureBlob | AzureCool
        public long SizeBytes { get; set; }
        public bool Compressed { get; set; } = true;
        public string Kind { get; set; } = "Manual";                        // Manual | Scheduled
        public string Status { get; set; } = "Running";                     // Running | Success | Failed | Deleted
        public string Message { get; set; } = string.Empty;
        public DateTime StartedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
        public string? CreatedBy { get; set; }
    }

    /// <summary>Lịch backup tự động cho từng database.</summary>
    public class BackupSchedule
    {
        [Key] public int Id { get; set; }
        [Required] public string DbKey { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
        public string Frequency { get; set; } = "Daily";                    // Daily | Weekly | Monthly
        public int Hour { get; set; } = 2;                                  // giờ UTC
        public int Minute { get; set; } = 0;
        public bool Compress { get; set; } = true;
        public string Storage { get; set; } = "AzureBlob";
        public int RetentionDays { get; set; } = 30;
        public DateTime? LastRunAt { get; set; }
    }

    /// <summary>SSH public key được cấp quyền vào các server (thêm vào ~/.ssh/authorized_keys).</summary>
    public class SshKeyRecord
    {
        [Key] public int Id { get; set; }
        [Required] public string Name { get; set; } = string.Empty;
        [Required] public string KeyType { get; set; } = string.Empty;      // ssh-ed25519, ssh-rsa...
        [Required] public string PublicKey { get; set; } = string.Empty;    // phần base64
        [Required] public string Fingerprint { get; set; } = string.Empty;  // SHA256:...
        public string ServerIds { get; set; } = "1,2";
        public string Status { get; set; } = "Active";                      // Active | Revoked
        public DateTime CreatedAt { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public DateTime? RevokedAt { get; set; }
        public string? CreatedBy { get; set; }
    }

    /// <summary>Nhật ký: ai làm gì, lúc nào, thành công hay không.</summary>
    public class AuditLog
    {
        [Key] public long Id { get; set; }
        public int? UserId { get; set; }
        public string Email { get; set; } = "system";
        [Required] public string Action { get; set; } = string.Empty;       // vd container.stop, backup.restore
        public string Target { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public bool Success { get; set; } = true;
        public string? Ip { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
