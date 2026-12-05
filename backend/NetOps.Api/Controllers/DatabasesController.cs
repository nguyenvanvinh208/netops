using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using NetOps.Api.Data;
using NetOps.Api.Models;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    public class TriggerBackupDto
    {
        public bool? Compress { get; set; }
        public string? Storage { get; set; }          // Local | AzureBlob | AzureCool (bỏ trống = theo lịch)
    }

    public class ScheduleDto
    {
        public bool Enabled { get; set; } = true;
        public string Frequency { get; set; } = "Daily";
        public int Hour { get; set; } = 2;
        public int Minute { get; set; } = 0;
        public bool Compress { get; set; } = true;
        public string Storage { get; set; } = "AzureBlob";
        public int RetentionDays { get; set; } = 30;
    }

    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class DatabasesController : ControllerBase
    {
        private static readonly string[] Storages = { "Local", "AzureBlob", "AzureCool" };
        private static readonly string[] Freqs = { "Daily", "Weekly", "Monthly" };

        private readonly AppDbContext _db;
        private readonly BackupService _backup;
        private readonly BackupQueue _queue;
        private readonly MonitorState _state;
        private readonly SshRunner _ssh;
        private readonly AuditService _audit;
        private readonly IMemoryCache _cache;

        public DatabasesController(AppDbContext db, BackupService backup, BackupQueue queue, MonitorState state,
            SshRunner ssh, AuditService audit, IMemoryCache cache)
        {
            _db = db; _backup = backup; _queue = queue; _state = state; _ssh = ssh; _audit = audit; _cache = cache;
        }

        public static object BackupDto(BackupRecord b) => new
        {
            id = b.Id,
            dbKey = b.DbKey,
            fileName = b.FileName,
            storage = b.Storage,
            sizeBytes = b.SizeBytes,
            size = RegistryService.Human(b.SizeBytes),
            compressed = b.Compressed,
            kind = b.Kind,
            status = b.Status,
            message = b.Message,
            startedAt = b.StartedAt,
            finishedAt = b.FinishedAt,
            createdBy = b.CreatedBy
        };

        private static object ScheduleOut(BackupSchedule s) => new
        {
            s.DbKey, s.Enabled, s.Frequency, s.Hour, s.Minute, s.Compress, s.Storage, s.RetentionDays, s.LastRunAt,
            nextRunAt = s.Enabled ? BackupWorker.NextDue(s, DateTime.UtcNow) : (DateTime?)null
        };

        // GET api/Databases -> trạng thái từng database (đo thật trong container) + bản backup gần nhất
        [HttpGet]
        public async Task<IActionResult> List()
        {
            var result = new List<object>();
            foreach (var d in _backup.Databases)
            {
                var stats = await _cache.GetOrCreateAsync("dbstats:" + d.Key, async e =>
                {
                    e.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(15);
                    return await _backup.StatsAsync(d);
                });
                var last = await _db.Backups.Where(b => b.DbKey == d.Key && b.Status == "Success")
                    .OrderByDescending(b => b.StartedAt).FirstOrDefaultAsync();
                var running = await _db.Backups.AnyAsync(b => b.DbKey == d.Key && b.Status == "Running");
                var sched = await _db.BackupSchedules.FirstOrDefaultAsync(s => s.DbKey == d.Key);
                var snap = _state.Get(d.ServerId);
                _queue.Restores.TryGetValue(d.Key, out var restore);

                result.Add(new
                {
                    key = d.Key,
                    name = d.Name,
                    engine = d.Engine,
                    database = d.Database,
                    container = d.Container,
                    serverId = d.ServerId,
                    serverName = _ssh.ServerName(d.ServerId),
                    health = stats!.Health,
                    error = stats.Error,
                    latencyMs = stats.LatencyMs,
                    version = stats.Version,
                    sizeBytes = stats.SizeBytes,
                    size = RegistryService.Human(stats.SizeBytes),
                    connections = stats.Connections,
                    maxConnections = stats.MaxConnections,
                    cacheHit = stats.CacheHit,
                    transactions = stats.Transactions,
                    diskPct = Math.Round(snap?.Disk ?? 0),
                    diskUsedGb = Math.Round((snap?.DiskUsedKb ?? 0) / 1024d / 1024d, 1),
                    diskTotalGb = Math.Round((snap?.DiskTotalKb ?? 0) / 1024d / 1024d, 1),
                    lastBackup = last == null ? null : BackupDto(last),
                    backupRunning = running,
                    restore,
                    schedule = sched == null ? null : ScheduleOut(sched),
                    blobConfigured = _backup.BlobConfigured
                });
            }
            return Ok(result);
        }

        // GET api/Databases/postgres/backups?take=30 -> các điểm khôi phục (mới nhất trước)
        [HttpGet("{key}/backups")]
        public async Task<IActionResult> Backups(string key, [FromQuery] int take = 30)
        {
            if (_backup.Get(key) == null) return NotFound(new { message = "Không có database này." });
            take = Math.Clamp(take, 1, 200);
            var all = _db.Backups.Where(b => b.DbKey == key && b.Status != "Deleted");
            var items = await all.OrderByDescending(b => b.StartedAt).Take(take).ToListAsync();
            var ok = all.Where(b => b.Status == "Success");
            return Ok(new
            {
                count = await ok.CountAsync(),
                totalBytes = await ok.SumAsync(b => (long?)b.SizeBytes) ?? 0,
                totalSize = RegistryService.Human(await ok.SumAsync(b => (long?)b.SizeBytes) ?? 0),
                latestAt = await ok.MaxAsync(b => (DateTime?)b.StartedAt),
                items = items.Select(BackupDto)
            });
        }

        // POST api/Databases/postgres/backups -> backup ngay (nút "Trigger Backup")
        [Authorize(Roles = "Admin,Operator")]
        [HttpPost("{key}/backups")]
        public async Task<IActionResult> Trigger(string key, [FromBody] TriggerBackupDto? dto)
        {
            var d = _backup.Get(key);
            if (d == null) return NotFound(new { message = "Không có database này." });
            if (await _db.Backups.AnyAsync(b => b.DbKey == key && b.Status == "Running"))
                return Conflict(new { message = "Đang có bản backup chạy cho database này." });

            var sched = await _db.BackupSchedules.FirstOrDefaultAsync(s => s.DbKey == key);
            var storage = dto?.Storage != null && Storages.Contains(dto.Storage) ? dto.Storage : sched?.Storage ?? "AzureBlob";
            var now = DateTime.UtcNow;
            var r = new BackupRecord
            {
                DbKey = key, FileName = BackupService.FileNameFor(d, now), Storage = storage,
                Compressed = dto?.Compress ?? sched?.Compress ?? true, Kind = "Manual", Status = "Running",
                StartedAt = now, CreatedBy = User.FindFirstValue(ClaimTypes.Email)
            };
            _db.Backups.Add(r);
            await _db.SaveChangesAsync();
            await _queue.Enqueue(new BackupJob("backup", r.Id, r.CreatedBy));
            return Accepted(new { message = $"Đã đưa backup {d.Name} vào hàng đợi.", backup = BackupDto(r) });
        }

        // GET api/Databases/postgres/schedule
        [HttpGet("{key}/schedule")]
        public async Task<IActionResult> GetSchedule(string key)
        {
            var s = await _db.BackupSchedules.FirstOrDefaultAsync(x => x.DbKey == key);
            if (s == null) return NotFound(new { message = "Chưa có lịch cho database này." });
            return Ok(ScheduleOut(s));
        }

        // PUT api/Databases/postgres/schedule -> đổi lịch / nơi lưu / nén
        [Authorize(Roles = "Admin")]
        [HttpPut("{key}/schedule")]
        public async Task<IActionResult> PutSchedule(string key, [FromBody] ScheduleDto dto)
        {
            if (_backup.Get(key) == null) return NotFound(new { message = "Không có database này." });
            if (!Freqs.Contains(dto.Frequency)) return BadRequest(new { message = "Frequency phải là Daily, Weekly hoặc Monthly." });
            if (!Storages.Contains(dto.Storage)) return BadRequest(new { message = "Storage phải là Local, AzureBlob hoặc AzureCool." });
            if (dto.Hour is < 0 or > 23 || dto.Minute is < 0 or > 59) return BadRequest(new { message = "Giờ không hợp lệ." });

            var s = await _db.BackupSchedules.FirstOrDefaultAsync(x => x.DbKey == key);
            if (s == null) { s = new BackupSchedule { DbKey = key }; _db.BackupSchedules.Add(s); }
            bool timeChanged = s.Frequency != dto.Frequency || s.Hour != dto.Hour || s.Minute != dto.Minute;
            s.Enabled = dto.Enabled; s.Frequency = dto.Frequency; s.Hour = dto.Hour; s.Minute = dto.Minute;
            s.Compress = dto.Compress; s.Storage = dto.Storage; s.RetentionDays = Math.Clamp(dto.RetentionDays, 1, 3650);
            if (timeChanged || s.LastRunAt == null) s.LastRunAt = DateTime.UtcNow;   // không chạy bù ngay khi vừa đổi giờ
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "backup.schedule", key, true, $"{s.Frequency} {s.Hour:00}:{s.Minute:00} {s.Storage} compress={s.Compress}");
            return Ok(ScheduleOut(s));
        }

        // DELETE api/Databases/postgres/schedule -> xóa lịch (không còn sao lưu tự động cho DB này)
        [Authorize(Roles = "Admin")]
        [HttpDelete("{key}/schedule")]
        public async Task<IActionResult> DeleteSchedule(string key)
        {
            var s = await _db.BackupSchedules.FirstOrDefaultAsync(x => x.DbKey == key);
            if (s == null) return NotFound(new { message = "Database này chưa có lịch sao lưu." });
            _db.BackupSchedules.Remove(s);
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "backup.schedule.delete", key, true);
            return Ok(new { message = "Đã xóa lịch sao lưu." });
        }
    }

    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class BackupsController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly BackupService _backup;
        private readonly BackupQueue _queue;
        private readonly AuditService _audit;

        public BackupsController(AppDbContext db, BackupService backup, BackupQueue queue, AuditService audit)
        {
            _db = db; _backup = backup; _queue = queue; _audit = audit;
        }

        // POST api/Backups/12/restore -> khôi phục database về bản này (chỉ Admin)
        [Authorize(Roles = "Admin")]
        [HttpPost("{id:int}/restore")]
        public async Task<IActionResult> Restore(int id)
        {
            var r = await _db.Backups.FindAsync(id);
            if (r == null) return NotFound(new { message = "Không tìm thấy bản backup." });
            if (r.Status != "Success") return BadRequest(new { message = "Chỉ khôi phục được từ bản backup thành công." });
            if (_queue.Restores.TryGetValue(r.DbKey, out var cur) && cur.Status == "Running")
                return Conflict(new { message = "Đang có một lần khôi phục chạy cho database này." });

            var email = User.FindFirstValue(ClaimTypes.Email);
            _queue.Restores[r.DbKey] = new RestoreStatus { Status = "Running", BackupId = id, User = email, StartedAt = DateTime.UtcNow, Message = "Đang khôi phục…" };
            await _audit.LogAsync(User, "backup.restore.request", $"{r.DbKey}#{r.Id}", true, r.FileName);
            await _queue.Enqueue(new BackupJob("restore", id, email));
            return Accepted(new { message = "Đã bắt đầu khôi phục. App sẽ nhận thông báo khi xong." });
        }

        // GET api/Backups/12/download -> tải file backup về máy
        [Authorize(Roles = "Admin,Operator")]
        [HttpGet("{id:int}/download")]
        public async Task<IActionResult> Download(int id)
        {
            var r = await _db.Backups.FindAsync(id);
            if (r == null || r.Status != "Success") return NotFound(new { message = "Không tìm thấy bản backup." });
            try
            {
                var (stream, length) = await _backup.OpenAsync(r);
                if (length > 0) Response.ContentLength = length;
                await _audit.LogAsync(User, "backup.download", $"{r.DbKey}#{r.Id}", true, r.FileName);
                return File(stream, "application/octet-stream", r.FileName);
            }
            catch (Exception ex)
            {
                return StatusCode(502, new { message = "Không tải được file: " + ex.Message });
            }
        }

        // DELETE api/Backups/12 -> xóa bản backup (file + bản ghi)
        [Authorize(Roles = "Admin")]
        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Delete(int id)
        {
            var r = await _db.Backups.FindAsync(id);
            if (r == null) return NotFound(new { message = "Không tìm thấy bản backup." });
            if (r.Status == "Running") return Conflict(new { message = "Bản backup đang chạy." });
            var ok = await _backup.DeleteFileAsync(r);
            r.Status = "Deleted";
            r.Message = ok ? "Đã xóa." : "Đã xóa bản ghi (không xóa được file, kiểm tra lại nơi lưu).";
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "backup.delete", $"{r.DbKey}#{r.Id}", ok, r.FileName);
            return Ok(new { message = r.Message });
        }
    }
}
