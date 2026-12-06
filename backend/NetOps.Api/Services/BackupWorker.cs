using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using NetOps.Api.Data;
using NetOps.Api.Hubs;
using NetOps.Api.Models;

namespace NetOps.Api.Services
{
    public record BackupJob(string Type, int RecordId, string? User);   // Type: backup | restore

    public class RestoreStatus
    {
        public string Status { get; set; } = "Running";   // Running | Success | Failed
        public int BackupId { get; set; }
        public string Message { get; set; } = "";
        public string? User { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
    }

    /// <summary>Hàng đợi việc backup/restore: chạy lần lượt từng việc (tránh 2 backup cùng lúc làm nặng server).</summary>
    public class BackupQueue
    {
        private readonly Channel<BackupJob> _ch = Channel.CreateUnbounded<BackupJob>();
        public ConcurrentDictionary<string, RestoreStatus> Restores { get; } = new();   // theo DbKey

        public ValueTask Enqueue(BackupJob job) => _ch.Writer.WriteAsync(job);
        public IAsyncEnumerable<BackupJob> ReadAll(CancellationToken ct) => _ch.Reader.ReadAllAsync(ct);
    }

    /// <summary>Chạy nền: (1) xử lý hàng đợi backup/restore, (2) đến giờ thì tạo backup theo lịch + xóa bản quá hạn.</summary>
    public class BackupWorker : BackgroundService
    {
        private readonly BackupQueue _queue;
        private readonly BackupService _backup;
        private readonly IServiceScopeFactory _scopes;
        private readonly Notifier _notify;
        private readonly ILogger<BackupWorker> _log;

        public BackupWorker(BackupQueue queue, BackupService backup, IServiceScopeFactory scopes, Notifier notify, ILogger<BackupWorker> log)
        {
            _queue = queue; _backup = backup; _scopes = scopes; _notify = notify; _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(8), ct);
            await EnsureSchedules();
            await FailStaleRunning();
            var scheduler = SchedulerLoop(ct);
            await foreach (var job in _queue.ReadAll(ct))
            {
                try
                {
                    if (job.Type == "restore") await DoRestore(job);
                    else await DoBackup(job);
                }
                catch (Exception ex) { _log.LogError(ex, "Backup job lỗi"); }
            }
            await scheduler;
        }

        private async Task DoBackup(BackupJob job)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var r = await db.Backups.FindAsync(job.RecordId);
            if (r == null) return;
            await _backup.RunBackupAsync(r);
            db.AuditLogs.Add(new AuditLog
            {
                Email = job.User ?? "scheduler", Action = "backup.create", Target = r.DbKey,
                Detail = r.Message, Success = r.Status == "Success", CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            await _notify.Send("backup", new { type = "backup", id = r.Id, dbKey = r.DbKey, status = r.Status, message = r.Message, sizeBytes = r.SizeBytes });
        }

        private async Task DoRestore(BackupJob job)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var r = await db.Backups.AsNoTracking().FirstOrDefaultAsync(x => x.Id == job.RecordId);
            if (r == null) return;
            var st = _queue.Restores.GetOrAdd(r.DbKey, _ => new RestoreStatus());

            // Nếu khôi phục CHÍNH database của NetOps thì danh sách backup + lịch backup (lưu trong DB đó)
            // cũng bị đưa về quá khứ: bản backup làm sau thời điểm đó "biến mất", bản đang chạy kẹt ở Running.
            // -> chụp lại 2 bảng này trước khi restore và ghi trả sau khi restore xong.
            var target = _backup.Get(r.DbKey);
            bool selfDb = target != null && target.Engine != "sqlserver"
                && string.Equals(target.Database, db.Database.GetDbConnection().Database, StringComparison.OrdinalIgnoreCase);
            List<BackupRecord> keepBackups = new();
            List<BackupSchedule> keepSchedules = new();
            if (selfDb)
            {
                keepBackups = await db.Backups.AsNoTracking().ToListAsync();
                keepSchedules = await db.BackupSchedules.AsNoTracking().ToListAsync();
            }

            var (ok, msg) = await _backup.RestoreAsync(r);
            if (ok && selfDb)
            {
                try { await RestoreCatalog(keepBackups, keepSchedules); }
                catch (Exception ex) { _log.LogWarning(ex, "Ghi lại danh sách backup sau restore lỗi"); }
            }
            st.Status = ok ? "Success" : "Failed";
            st.Message = msg;
            st.FinishedAt = DateTime.UtcNow;

            // DB vừa restore có thể chính là DB của NetOps -> tạo scope mới để ghi log
            using var scope2 = _scopes.CreateScope();
            var db2 = scope2.ServiceProvider.GetRequiredService<AppDbContext>();
            db2.AuditLogs.Add(new AuditLog
            {
                Email = job.User ?? "system", Action = "backup.restore", Target = $"{r.DbKey}#{r.Id}",
                Detail = msg, Success = ok, CreatedAt = DateTime.UtcNow
            });
            await db2.SaveChangesAsync();
            await _notify.Send("backup", new { type = "restore", id = r.Id, dbKey = r.DbKey, status = st.Status, message = msg });
        }

        /// <summary>Sau khi restore DB của NetOps: đưa bảng Backups / BackupSchedules về đúng như trước khi restore.</summary>
        private async Task RestoreCatalog(List<BackupRecord> backups, List<BackupSchedule> schedules)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var curB = await db.Backups.ToDictionaryAsync(x => x.Id);
            foreach (var b in backups)
            {
                if (curB.TryGetValue(b.Id, out var e)) db.Entry(e).CurrentValues.SetValues(b);
                else db.Backups.Add(b);
            }
            var keepIds = backups.Select(x => x.Id).ToHashSet();
            db.Backups.RemoveRange(curB.Values.Where(x => !keepIds.Contains(x.Id)));

            var curS = await db.BackupSchedules.ToDictionaryAsync(x => x.Id);
            foreach (var sc in schedules)
            {
                if (curS.TryGetValue(sc.Id, out var e)) db.Entry(e).CurrentValues.SetValues(sc);
                else db.BackupSchedules.Add(sc);
            }
            await db.SaveChangesAsync();

            // id tự tăng phải chạy tiếp từ id lớn nhất, nếu không bản backup sau sẽ trùng id
            if (db.Database.IsNpgsql())
            {
                await db.Database.ExecuteSqlRawAsync(
                    "SELECT setval(pg_get_serial_sequence('\"Backups\"','Id'), GREATEST((SELECT COALESCE(MAX(\"Id\"),1) FROM \"Backups\"),1))");
                await db.Database.ExecuteSqlRawAsync(
                    "SELECT setval(pg_get_serial_sequence('\"BackupSchedules\"','Id'), GREATEST((SELECT COALESCE(MAX(\"Id\"),1) FROM \"BackupSchedules\"),1))");
            }
        }

        /// <summary>Lần chạy đầu: tạo lịch mặc định hằng ngày 02:00 UTC cho mỗi database.</summary>
        private async Task EnsureSchedules()
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // chỉ tạo lịch mặc định ở lần chạy đầu tiên; Admin xóa lịch thì không tự tạo lại
            if (await db.BackupSchedules.AnyAsync()) return;
            int hour = 2;
            foreach (var d in _backup.Databases)
            {
                if (!await db.BackupSchedules.AnyAsync(s => s.DbKey == d.Key))
                    db.BackupSchedules.Add(new BackupSchedule
                    {
                        DbKey = d.Key, Enabled = true, Frequency = "Daily", Hour = hour, Minute = 0, Compress = true,
                        Storage = _backup.BlobConfigured ? "AzureBlob" : "Local", RetentionDays = 30, LastRunAt = DateTime.UtcNow
                    });
                hour++;
            }
            await db.SaveChangesAsync();
        }

        /// <summary>App khởi động lại giữa chừng: bản ghi "Running" cũ không bao giờ xong nữa.</summary>
        private async Task FailStaleRunning()
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stale = await db.Backups.Where(b => b.Status == "Running").ToListAsync();
            foreach (var b in stale) { b.Status = "Failed"; b.Message = "Bị gián đoạn do API khởi động lại."; b.FinishedAt = DateTime.UtcNow; }
            if (stale.Count > 0) await db.SaveChangesAsync();
        }

        /// <summary>Lần đến hạn gần nhất (<= now) theo lịch.</summary>
        public static DateTime LastDue(BackupSchedule s, DateTime now)
        {
            var today = new DateTime(now.Year, now.Month, now.Day, Math.Clamp(s.Hour, 0, 23), Math.Clamp(s.Minute, 0, 59), 0, DateTimeKind.Utc);
            switch (s.Frequency)
            {
                case "Weekly":
                    var sunday = today.AddDays(-(int)today.DayOfWeek);
                    return sunday > now ? sunday.AddDays(-7) : sunday;
                case "Monthly":
                    var first = new DateTime(now.Year, now.Month, 1, today.Hour, today.Minute, 0, DateTimeKind.Utc);
                    return first > now ? first.AddMonths(-1) : first;
                default:
                    return today > now ? today.AddDays(-1) : today;
            }
        }

        public static DateTime NextDue(BackupSchedule s, DateTime now)
        {
            var last = LastDue(s, now);
            return s.Frequency switch { "Weekly" => last.AddDays(7), "Monthly" => last.AddMonths(1), _ => last.AddDays(1) };
        }

        private async Task SchedulerLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var now = DateTime.UtcNow;
                    foreach (var s in await db.BackupSchedules.Where(x => x.Enabled).ToListAsync())
                    {
                        var d = _backup.Get(s.DbKey);
                        if (d == null) continue;
                        var due = LastDue(s, now);
                        if (s.LastRunAt != null && s.LastRunAt >= due) continue;

                        s.LastRunAt = now;
                        var r = new BackupRecord
                        {
                            DbKey = d.Key, FileName = BackupService.FileNameFor(d, now), Storage = s.Storage,
                            Compressed = s.Compress, Kind = "Scheduled", Status = "Running", StartedAt = now, CreatedBy = "scheduler"
                        };
                        db.Backups.Add(r);
                        await db.SaveChangesAsync();
                        await _queue.Enqueue(new BackupJob("backup", r.Id, "scheduler"));

                        // xóa bản backup quá hạn giữ lại
                        var cut = now.AddDays(-Math.Max(1, s.RetentionDays));
                        var old = await db.Backups.Where(b => b.DbKey == d.Key && b.StartedAt < cut && b.Status == "Success").ToListAsync();
                        foreach (var o in old)
                            if (await _backup.DeleteFileAsync(o)) { o.Status = "Deleted"; o.Message = "Xóa tự động (quá hạn giữ lại)."; }
                        await db.SaveChangesAsync();
                    }
                }
                catch (Exception ex) { _log.LogError(ex, "Scheduler backup lỗi"); }
                try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { break; }
            }
        }
    }
}
