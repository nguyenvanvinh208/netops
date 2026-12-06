using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using NetOps.Api.Models;

namespace NetOps.Api.Services
{
    public record DbStats(
        string Health, long LatencyMs, string Version, long SizeBytes, int Connections, int MaxConnections,
        double CacheHit, long Transactions, string? Error);

    /// <summary>
    /// Backup / restore / thống kê database chạy trên server DB (Server 2) qua SSH + docker exec.
    /// - PostgreSQL: pg_dump -Fc (định dạng nén của Postgres) / pg_restore.
    /// - SQL Server: BACKUP DATABASE ... TO DISK (.bak) / RESTORE DATABASE.
    /// - Lưu trữ: upload lên Azure Blob Storage bằng SAS URL (curl PUT), hoặc giữ lại trên ổ đĩa server.
    /// Mật khẩu DB không đi qua lệnh: dùng biến môi trường có sẵn trong container (POSTGRES_USER, MSSQL_SA_PASSWORD).
    /// </summary>
    public class BackupService
    {
        private static readonly Regex DbName = new(@"^[A-Za-z0-9_]{1,128}$", RegexOptions.Compiled);
        private static readonly Regex UserName = new(@"^[A-Za-z0-9_.-]{1,64}$", RegexOptions.Compiled);

        private readonly BackupOptions _o;
        private readonly SshRunner _ssh;
        private readonly IHttpClientFactory _http;
        private readonly ILogger<BackupService> _log;

        public BackupService(IOptions<BackupOptions> o, SshRunner ssh, IHttpClientFactory http, ILogger<BackupService> log)
        {
            _o = o.Value; _ssh = ssh; _http = http; _log = log;
        }

        public IReadOnlyList<ManagedDatabase> Databases => _o.Databases;
        public ManagedDatabase? Get(string key) => _o.Databases.FirstOrDefault(d => d.Key == key);
        public bool BlobConfigured => _o.BlobSasUrl.Contains('?') && _o.BlobSasUrl.StartsWith("https://");

        public static bool Valid(ManagedDatabase d)
            => DockerManager.IsValidName(d.Container) && DbName.IsMatch(d.Database) && UserName.IsMatch(d.User);

        private static string Q(string s) => SshRunner.Q(s);

        /// <summary>URL của 1 blob = phần trước dấu ? của SAS + "/" + đường dẫn + "?" + token SAS.</summary>
        private string BlobUrl(string path)
        {
            var i = _o.BlobSasUrl.IndexOf('?');
            return _o.BlobSasUrl[..i].TrimEnd('/') + "/" + path + _o.BlobSasUrl[i..];
        }

        // ---------------- lệnh sqlcmd trong container SQL Server ----------------
        private static string SqlCmd(ManagedDatabase d, string sql, bool useDb, string flags = "-h -1 -W -s \"|\"")
        {
            var script =
                "S=/opt/mssql-tools18/bin/sqlcmd; X=-C; [ -x \"$S\" ] || { S=/opt/mssql-tools/bin/sqlcmd; X=; }; " +
                $"\"$S\" -S localhost -U {d.User} -P \"${{P:-${{MSSQL_SA_PASSWORD:-$SA_PASSWORD}}}}\" $X -b {flags} " +
                (useDb ? $"-d {d.Database} " : "") +
                "-Q \"SET NOCOUNT ON; $Q\"";
            return $"docker exec -e Q={Q(sql)} -e P={Q(d.Password)} {d.Container} sh -c {Q(script)}";
        }

        // ---------------- thống kê cho màn Database Tracker ----------------
        public async Task<DbStats> StatsAsync(ManagedDatabase d)
        {
            if (!Valid(d)) return new DbStats("DOWN", 0, "", 0, 0, 0, 0, 0, "Cấu hình database không hợp lệ.");
            string inner;
            if (d.Engine == "sqlserver")
            {
                const string sql =
                    "SELECT (SELECT SUM(CAST(size AS bigint))*8192 FROM sys.master_files WHERE database_id = DB_ID()), " +
                    "(SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE is_user_process = 1), @@MAX_CONNECTIONS, " +
                    "CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(50)), " +
                    "(SELECT CAST(100.0 * a.cntr_value / NULLIF(b.cntr_value, 0) AS decimal(6,1)) FROM sys.dm_os_performance_counters a " +
                    " JOIN sys.dm_os_performance_counters b ON a.object_name = b.object_name " +
                    " WHERE a.counter_name = 'Buffer cache hit ratio' AND b.counter_name = 'Buffer cache hit ratio base'), " +
                    "(SELECT TOP 1 cntr_value FROM sys.dm_os_performance_counters WHERE counter_name = 'Batch Requests/sec')";
                inner = SqlCmd(d, sql, true);
            }
            else
            {
                const string sql =
                    "SELECT pg_database_size(current_database()), " +
                    "(SELECT count(*) FROM pg_stat_activity WHERE datname = current_database()), " +
                    "current_setting('max_connections'), current_setting('server_version'), " +
                    "COALESCE((SELECT round(100.0*blks_hit/nullif(blks_hit+blks_read,0),1) FROM pg_stat_database WHERE datname = current_database()), 100), " +
                    "(SELECT xact_commit + xact_rollback FROM pg_stat_database WHERE datname = current_database())";
                inner = $"docker exec {d.Container} psql -U {d.User} -d {d.Database} -At -F '|' -c {Q(sql)}";
            }
            var cmd = $"s=$(date +%s%N); out=$({inner} 2>&1); rc=$?; e=$(date +%s%N); echo \"LAT $(( (e-s)/1000000 ))\"; echo \"RC $rc\"; echo \"$out\"";
            var r = await _ssh.RunAsync(d.ServerId, cmd, 30);
            if (r.ExitCode < 0 && r.Output.Length == 0) return new DbStats("DOWN", 0, "", 0, 0, 0, 0, 0, r.Error);

            long lat = 0; int rc = 1; string? row = null;
            var errLines = new List<string>();
            foreach (var raw in r.Output.Split('\n'))
            {
                var l = raw.Trim();
                if (l.StartsWith("LAT ")) long.TryParse(l[4..], out lat);
                else if (l.StartsWith("RC ")) int.TryParse(l[3..], out rc);
                else if (l.Contains('|') && row == null) row = l;
                else if (l.Length > 0) errLines.Add(l);
            }
            if (rc != 0 || row == null)
                return new DbStats("DOWN", lat, "", 0, 0, 0, 0, 0, string.Join(" ", errLines).Trim());

            var p = row.Split('|');
            long L(int i) => i < p.Length && long.TryParse(p[i].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0;
            double D(int i) => i < p.Length && double.TryParse(p[i].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0;
            string version = p.Length > 3 ? p[3].Trim() : "";
            if (d.Engine == "sqlserver")
            {
                var major = version.Split('.')[0];
                version = "SQL Server " + (major switch { "16" => "2022", "15" => "2019", "14" => "2017", "17" => "2025", _ => version });
            }
            else version = "PostgreSQL " + version.Split(' ')[0];

            string health = lat > 1500 ? "SLOW" : "HEALTHY";
            return new DbStats(health, lat, version, L(0), (int)L(1), (int)L(2), D(4), L(5), null);
        }

        /// <summary>Lỗi kiểu "database chưa sẵn sàng" – đợi một lúc là hết.</summary>
        static bool Transient(string err)
        {
            var e = (err ?? "").ToLowerInvariant();
            return e.Contains("msg 904") || e.Contains("msg 922") || e.Contains("msg 926") || e.Contains("msg 942")
                || e.Contains("being recovered") || e.Contains("cannot be autostarted") || e.Contains("in recovery")
                || e.Contains("login failed") || e.Contains("login timeout") || e.Contains("not currently available")
                || e.Contains("is not running") || e.Contains("is restarting") || e.Contains("starting up")
                || e.Contains("connection refused") || e.Contains("could not connect") || e.Contains("timeout");
        }

        // ---------------- backup ----------------
        /// <summary>Thực hiện backup cho bản ghi r (đã có trong DB, Status=Running). Cập nhật r tại chỗ.</summary>
        public async Task RunBackupAsync(BackupRecord r)
        {
            var d = Get(r.DbKey);
            if (d == null || !Valid(d)) { Fail(r, "Không có cấu hình database " + r.DbKey); return; }

            var work = _o.WorkDir.TrimEnd('/');
            var tmp = $"{work}/{r.FileName}";
            string cmd;
            if (d.Engine == "sqlserver")
            {
                var inPath = "/var/opt/mssql/backup/" + r.FileName;
                string Bak(bool compress) => SqlCmd(d,
                    $"BACKUP DATABASE [{d.Database}] TO DISK = N'{inPath}' WITH INIT" + (compress ? ", COMPRESSION" : ""), false, "");
                // Bản Express không hỗ trợ COMPRESSION -> thử lại không nén
                var bak = r.Compressed ? $"( {Bak(true)} || {Bak(false)} )" : Bak(false);
                cmd = $"mkdir -p {Q(work)} && docker exec {d.Container} mkdir -p /var/opt/mssql/backup && {bak} " +
                      $"&& docker cp {d.Container}:{inPath} {Q(tmp)} && docker exec {d.Container} rm -f {inPath} && stat -c %s {Q(tmp)}";
            }
            else
            {
                cmd = $"mkdir -p {Q(work)} && docker exec {d.Container} pg_dump -U {d.User} -Fc -Z {(r.Compressed ? 6 : 0)} {d.Database} > {Q(tmp)} && stat -c %s {Q(tmp)}";
            }

            // Database vừa khởi động (vd máy chủ vừa bật lại -> lịch backup chạy bù ngay) thường báo lỗi tạm thời:
            // SQL Server "Msg 904/922 ... cannot be autostarted / is being recovered", "Login failed", container chưa chạy...
            // -> thử lại tối đa 3 lần, mỗi lần cách 60 giây, rồi mới báo FAILED.
            var res = await _ssh.RunAsync(d.ServerId, cmd, 3600);
            for (int attempt = 2; !res.Ok && attempt <= 3 && Transient(res.Text); attempt++)
            {
                _log.LogWarning("Backup {Key} lỗi tạm thời, thử lại lần {N} sau 60s: {Err}", d.Key, attempt, res.Text);
                await _ssh.RunAsync(d.ServerId, $"rm -f {Q(tmp)}", 20);
                await Task.Delay(TimeSpan.FromSeconds(60));
                res = await _ssh.RunAsync(d.ServerId, cmd, 3600);
            }
            if (!res.Ok)
            {
                await _ssh.RunAsync(d.ServerId, $"rm -f {Q(tmp)}", 20);
                Fail(r, res.Text);
                return;
            }
            r.SizeBytes = long.TryParse(res.Output.Split('\n').Last().Trim(), out var size) ? size : 0;

            // lưu trữ
            if (r.Storage != "Local" && !BlobConfigured)
            {
                r.Storage = "Local";
                r.Message = "Chưa cấu hình Azure Blob (Backup__BlobSasUrl) -> lưu trên ổ đĩa server. ";
            }
            if (r.Storage == "Local")
            {
                var dir = _o.LocalDir.TrimEnd('/');
                var dest = $"{dir}/{r.FileName}";
                var mv = await _ssh.RunAsync(d.ServerId, $"mkdir -p {Q(dir)} && mv {Q(tmp)} {Q(dest)}", 120);
                if (!mv.Ok) { Fail(r, mv.Text); return; }
                r.Location = dest;
            }
            else
            {
                var path = $"{d.Key}/{r.StartedAt:yyyy/MM}/{r.FileName}";
                var tier = r.Storage == "AzureCool" ? " -H 'x-ms-access-tier: Cool'" : "";
                var up = await _ssh.RunAsync(d.ServerId,
                    $"curl -fsS -X PUT -H 'x-ms-blob-type: BlockBlob'{tier} -T {Q(tmp)} {Q(BlobUrl(path))}; rc=$?; rm -f {Q(tmp)}; exit $rc", 3600);
                if (!up.Ok) { Fail(r, "Upload Azure Blob lỗi: " + up.Text); return; }
                r.Location = path;
            }
            r.Status = "Success";
            r.Message += $"Backup xong {RegistryService.Human(r.SizeBytes)}.";
            r.FinishedAt = DateTime.UtcNow;
        }

        private static void Fail(BackupRecord r, string msg)
        {
            r.Status = "Failed";
            r.Message = (r.Message + " " + msg).Trim();
            if (r.Message.Length > 900) r.Message = r.Message[..900];
            r.FinishedAt = DateTime.UtcNow;
        }

        // ---------------- restore ----------------
        public async Task<(bool Ok, string Message)> RestoreAsync(BackupRecord r)
        {
            var d = Get(r.DbKey);
            if (d == null || !Valid(d)) return (false, "Không có cấu hình database " + r.DbKey);
            if (r.Status != "Success") return (false, "Bản backup này không dùng được.");

            var work = _o.WorkDir.TrimEnd('/');
            string file;
            bool temp = r.Storage != "Local";
            if (temp)
            {
                if (!BlobConfigured) return (false, "Chưa cấu hình Azure Blob.");
                file = $"{work}/restore-{r.FileName}";
                var dl = await _ssh.RunAsync(d.ServerId, $"mkdir -p {Q(work)} && curl -fsS -o {Q(file)} {Q(BlobUrl(r.Location))}", 3600);
                if (!dl.Ok) return (false, "Tải file từ Azure Blob lỗi: " + dl.Text);
            }
            else file = r.Location;

            string cmd;
            if (d.Engine == "sqlserver")
            {
                var inPath = "/var/opt/mssql/backup/restore-" + r.FileName;
                var sql = $"IF DB_ID(N'{d.Database}') IS NOT NULL ALTER DATABASE [{d.Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; " +
                          $"RESTORE DATABASE [{d.Database}] FROM DISK = N'{inPath}' WITH REPLACE; " +
                          $"ALTER DATABASE [{d.Database}] SET MULTI_USER;";
                cmd = $"docker exec {d.Container} mkdir -p /var/opt/mssql/backup && docker cp {Q(file)} {d.Container}:{inPath} " +
                      $"&& docker exec -u 0 {d.Container} chmod 644 {inPath} && {SqlCmd(d, sql, false, "")}; rc=$?; " +
                      $"docker exec -u 0 {d.Container} rm -f {inPath}; exit $rc";
            }
            else
            {
                cmd = $"docker exec -i {d.Container} pg_restore -U {d.User} -d {d.Database} --clean --if-exists --no-owner < {Q(file)}";
            }
            var res = await _ssh.RunAsync(d.ServerId, cmd, 3600);
            if (temp) await _ssh.RunAsync(d.ServerId, $"rm -f {Q(file)}", 20);

            // pg_restore trả mã 1 khi chỉ có cảnh báo ("errors ignored on restore") -> vẫn coi là xong
            bool ok = res.Ok || (d.Engine != "sqlserver" && res.Text.Contains("errors ignored on restore"));
            return ok ? (true, $"Đã khôi phục {d.Name} về bản {r.StartedAt:yyyy-MM-dd HH:mm} UTC.")
                      : (false, "Restore lỗi: " + (res.Text.Length > 600 ? res.Text[..600] : res.Text));
        }

        // ---------------- tải về / xóa ----------------
        public async Task<(Stream Stream, long Length)> OpenAsync(BackupRecord r)
        {
            var d = Get(r.DbKey) ?? throw new InvalidOperationException("Không có cấu hình database.");
            if (r.Storage == "Local") return _ssh.OpenRead(d.ServerId, r.Location);

            var http = _http.CreateClient("blob");
            http.Timeout = TimeSpan.FromHours(1);
            var resp = await http.GetAsync(BlobUrl(r.Location), HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            return (await resp.Content.ReadAsStreamAsync(), resp.Content.Headers.ContentLength ?? r.SizeBytes);
        }

        public async Task<bool> DeleteFileAsync(BackupRecord r)
        {
            var d = Get(r.DbKey);
            if (d == null || string.IsNullOrEmpty(r.Location)) return true;
            try
            {
                if (r.Storage == "Local")
                    return (await _ssh.RunAsync(d.ServerId, $"rm -f {Q(r.Location)}", 30)).Ok;
                if (!BlobConfigured) return false;
                var http = _http.CreateClient("blob");
                var resp = await http.DeleteAsync(BlobUrl(r.Location));
                return resp.IsSuccessStatusCode || (int)resp.StatusCode == 404;
            }
            catch (Exception ex)
            {
                _log.LogWarning("Xóa file backup lỗi: {Msg}", ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Tìm bản sao lưu mới nhất của 1 database NGAY TRÊN Azure Blob (không cần bảng Backups trong PostgreSQL).
        /// Dùng khi dựng lại Server 2: lúc đó chính database NetOps đã mất nên không tra lịch sử được.
        /// Đường dẫn blob: key/yyyy/MM/key-db-yyyyMMdd-HHmmss.ext -> so chuỗi cũng là so thời gian.
        /// </summary>
        public async Task<BackupRecord?> LatestInBlobAsync(ManagedDatabase d)
        {
            if (!BlobConfigured) return null;
            var i = _o.BlobSasUrl.IndexOf('?');
            var container = _o.BlobSasUrl[..i].TrimEnd('/');
            var sas = _o.BlobSasUrl[(i + 1)..];
            var http = _http.CreateClient("blob");
            string? marker = null, best = null;
            do
            {
                var url = $"{container}?restype=container&comp=list&prefix={Uri.EscapeDataString(d.Key + "/")}"
                          + (marker != null ? "&marker=" + Uri.EscapeDataString(marker) : "") + "&" + sas;
                var doc = System.Xml.Linq.XDocument.Parse(await http.GetStringAsync(url));
                foreach (var name in doc.Descendants("Blob").Select(b => (string?)b.Element("Name")))
                    if (name != null && (best == null || string.CompareOrdinal(name, best) > 0)) best = name;
                marker = (string?)doc.Root?.Element("NextMarker");
                if (string.IsNullOrEmpty(marker)) marker = null;
            } while (marker != null);
            if (best == null) return null;

            var file = best[(best.LastIndexOf('/') + 1)..];
            var m = Regex.Match(file, @"(\d{8}-\d{6})");
            var at = m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var t) ? t : DateTime.UtcNow;
            return new BackupRecord
            {
                DbKey = d.Key, FileName = file, Location = best, Storage = "AzureBlob",
                Status = "Success", Compressed = true, Kind = "Scheduled", StartedAt = at
            };
        }

        public static string FileNameFor(ManagedDatabase d, DateTime at)
            => $"{d.Key}-{d.Database}-{at:yyyyMMdd-HHmmss}.{(d.Engine == "sqlserver" ? "bak" : "dump")}";
    }
}
