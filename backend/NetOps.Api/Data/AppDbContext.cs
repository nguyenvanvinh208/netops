using Microsoft.EntityFrameworkCore;
using NetOps.Api.Models;

namespace NetOps.Api.Data
{
    public class AppDbContext : DbContext
    {
        // Constructor bắt buộc phải có để nhận cấu hình kết nối từ Program.cs
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        public DbSet<User> Users { get; set; }
        public DbSet<AuthCode> AuthCodes { get; set; }
        public DbSet<DeviceSession> DeviceSessions { get; set; }

        // ----- giám sát / vận hành -----
        public DbSet<MetricSample> MetricSamples { get; set; }
        public DbSet<Alert> Alerts { get; set; }
        public DbSet<ContainerPolicy> ContainerPolicies { get; set; }
        public DbSet<HealingEvent> HealingEvents { get; set; }
        public DbSet<BackupRecord> Backups { get; set; }
        public DbSet<BackupSchedule> BackupSchedules { get; set; }
        public DbSet<SshKeyRecord> SshKeys { get; set; }
        public DbSet<AuditLog> AuditLogs { get; set; }

        protected override void OnModelCreating(ModelBuilder b)
        {
            b.Entity<AuthCode>().HasIndex(c => new { c.Email, c.Purpose });
            b.Entity<DeviceSession>().HasIndex(s => s.TokenHash).IsUnique();
            b.Entity<DeviceSession>().HasIndex(s => s.UserId);

            b.Entity<MetricSample>().HasIndex(m => new { m.ServerId, m.At });
            b.Entity<Alert>().HasIndex(a => new { a.Key, a.Status });
            b.Entity<Alert>().HasIndex(a => a.CreatedAt);
            b.Entity<ContainerPolicy>().HasIndex(p => new { p.ServerId, p.Name }).IsUnique();
            b.Entity<HealingEvent>().HasIndex(h => h.CreatedAt);
            b.Entity<BackupRecord>().HasIndex(r => new { r.DbKey, r.StartedAt });
            b.Entity<BackupSchedule>().HasIndex(s => s.DbKey).IsUnique();
            b.Entity<AuditLog>().HasIndex(a => a.CreatedAt);
        }
    }
}
