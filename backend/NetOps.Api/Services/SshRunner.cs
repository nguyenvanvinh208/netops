using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Renci.SshNet;

namespace NetOps.Api.Services
{
    public record SshResult(bool Ok, string Output, string Error, int ExitCode)
    {
        public string Text => Ok ? Output : (string.IsNullOrWhiteSpace(Error) ? Output : Error);
    }

    /// <summary>
    /// Mọi lệnh tới server đều đi qua đây: SSH bằng private key (mount chỉ đọc vào container),
    /// có timeout, có bản streaming (đọc từng dòng) cho live logs, và SFTP để tải file backup.
    /// </summary>
    public class SshRunner
    {
        private readonly MonitoringOptions _opt;
        private readonly ILogger<SshRunner> _log;
        private readonly List<ServerEntry> _config;
        private volatile List<ServerEntry> _servers;          // thay cả danh sách khi đổi (đọc không cần khóa)
        private readonly object _lock = new();

        public SshRunner(IOptions<MonitoringOptions> opt, ILogger<SshRunner> log)
        {
            _opt = opt.Value;
            _log = log;
            // server khai báo trong cấu hình: id = vị trí + 1 (giữ tương thích dữ liệu cũ: MetricSamples, SshKeys "1,2")
            _config = _opt.Servers.Select((e, i) => { if (e.Id <= 0) e.Id = i + 1; return e; }).Where(e => !string.IsNullOrWhiteSpace(e.Host)).ToList();
            _servers = _config.ToList();
        }

        public IReadOnlyList<ServerEntry> Servers => _servers;
        public bool IsValidServer(int id) => _servers.Any(s => s.Id == id);
        public ServerEntry Server(int id) => _servers.First(s => s.Id == id);
        public ServerEntry? Find(int id) => _servers.FirstOrDefault(s => s.Id == id);
        public string ServerName(int id) => Find(id)?.Name ?? "Server " + id;
        public string KeyPath => _opt.KeyPath;

        /// <summary>Đặt lại danh sách server do NetOps tạo (đọc từ InfraStore). Server trong cấu hình luôn giữ nguyên.</summary>
        public void SetManaged(IEnumerable<ServerEntry> managed)
        {
            lock (_lock)
            {
                var ids = _config.Select(c => c.Id).ToHashSet();
                _servers = _config.Concat(managed.Where(m => !ids.Contains(m.Id))).OrderBy(s => s.Id).ToList();
            }
        }

        /// <summary>Ghi đè thông tin Azure cho server trong cấu hình (đặt từ app, lưu ở InfraStore).</summary>
        public void Override(int id, string? azureVm, string? role)
        {
            var e = Find(id);
            if (e == null) return;
            if (azureVm != null) e.AzureVm = azureVm;
            if (!string.IsNullOrWhiteSpace(role)) e.Role = role;
        }

        /// <summary>Bọc chuỗi trong dấu nháy đơn cho shell (chống chèn lệnh).</summary>
        public static string Q(string s) => "'" + (s ?? "").Replace("'", "'\\''") + "'";

        private SshClient Connect(int serverId)
        {
            var e = Server(serverId);
            var key = new PrivateKeyFile(_opt.KeyPath);
            var client = new SshClient(e.Host, e.Port, e.User, key);
            // Không cố định host key: máy được NetOps dựng lại sẽ có host key mới nhưng vẫn là server của mình (mạng nội bộ VNet).
            client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(8);
            client.Connect();
            return client;
        }

        /// <summary>Chạy 1 lệnh và chờ kết quả.</summary>
        public Task<SshResult> RunAsync(int serverId, string command, int timeoutSeconds = 60)
            => Task.Run(() => Run(serverId, command, timeoutSeconds));

        public SshResult Run(int serverId, string command, int timeoutSeconds = 60)
        {
            if (!IsValidServer(serverId)) return new SshResult(false, "", "Không có server " + serverId, -1);
            try
            {
                using var client = Connect(serverId);
                using var cmd = client.CreateCommand(command);
                cmd.CommandTimeout = TimeSpan.FromSeconds(timeoutSeconds);
                cmd.Execute();
                int code = cmd.ExitStatus is int x ? x : -1;   // chạy được cả khi ExitStatus là int hay int?
                client.Disconnect();
                return new SshResult(code == 0, (cmd.Result ?? "").TrimEnd(), (cmd.Error ?? "").Trim(), code);
            }
            catch (Exception ex)
            {
                _log.LogWarning("SSH {Server} lỗi: {Msg}", serverId, ex.Message);
                return new SshResult(false, "", "SSH lỗi: " + ex.Message, -1);
            }
        }

        /// <summary>Chạy lệnh dài (vd docker logs -f) và gọi onLine cho từng dòng cho tới khi bị hủy.</summary>
        public Task StreamAsync(int serverId, string command, Func<string, Task> onLine, CancellationToken ct)
            => Task.Run(async () =>
            {
                SshClient? client = null;
                try
                {
                    client = Connect(serverId);
                    using var reg = ct.Register(() => { try { client.Dispose(); } catch { } });
                    using var cmd = client.CreateCommand(command + " 2>&1");
                    var ar = cmd.BeginExecute();
                    using var reader = new StreamReader(cmd.OutputStream, Encoding.UTF8);
                    while (!ct.IsCancellationRequested)
                    {
                        var line = reader.ReadLine();
                        if (line == null)
                        {
                            if (ar.IsCompleted) break;
                            await Task.Delay(200, ct);
                            continue;
                        }
                        await onLine(line);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested) await onLine("[netops] stream lỗi: " + ex.Message);
                }
                finally
                {
                    try { client?.Dispose(); } catch { }
                }
            }, CancellationToken.None);

        /// <summary>Mở file trên server để đọc (stream sẽ tự đóng kết nối SFTP khi Dispose).</summary>
        public (Stream Stream, long Length) OpenRead(int serverId, string path)
        {
            var e = Server(serverId);
            var key = new PrivateKeyFile(_opt.KeyPath);
            var sftp = new SftpClient(e.Host, e.Port, e.User, key);
            sftp.ConnectionInfo.Timeout = TimeSpan.FromSeconds(8);
            sftp.Connect();
            var attrs = sftp.GetAttributes(path);
            var s = sftp.OpenRead(path);
            return (new OwnedStream(s, sftp), attrs.Size);
        }

        /// <summary>Fingerprint SHA256 của public key mà NetOps dùng để SSH (giống lệnh ssh-keygen -lf).</summary>
        public (string Type, string Fingerprint) SystemKeyInfo()
        {
            try
            {
                using var key = new PrivateKeyFile(_opt.KeyPath);
                var alg = key.HostKeyAlgorithms.First();
                var blob = alg.Data;
                var fp = "SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=');
                return (alg.Name, fp);
            }
            catch (Exception ex)
            {
                _log.LogWarning("Không đọc được SSH key: {Msg}", ex.Message);
                return ("unknown", "—");
            }
        }

        /// <summary>Public key của NetOps dạng OpenSSH ("ssh-ed25519 AAAA... netops-monitor") để gắn vào máy ảo mới.</summary>
        public string? SystemPublicKey()
        {
            try
            {
                using var key = new PrivateKeyFile(_opt.KeyPath);
                var blob = key.HostKeyAlgorithms.First().Data;
                // blob = [uint32 độ dài][tên loại key][...]; tên loại thật (ssh-rsa / ssh-ed25519) nằm ở đầu blob
                int len = (blob[0] << 24) | (blob[1] << 16) | (blob[2] << 8) | blob[3];
                var type = Encoding.ASCII.GetString(blob, 4, len);
                return $"{type} {Convert.ToBase64String(blob)} netops-monitor";
            }
            catch (Exception ex)
            {
                _log.LogWarning("Không đọc được public key: {Msg}", ex.Message);
                return null;
            }
        }

        /// <summary>Stream bọc ngoài: Dispose thì đóng luôn SFTP client.</summary>
        private sealed class OwnedStream : Stream
        {
            private readonly Stream _inner;
            private readonly IDisposable _owner;
            public OwnedStream(Stream inner, IDisposable owner) { _inner = inner; _owner = owner; }
            public override bool CanRead => _inner.CanRead;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _inner.Length;
            public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            protected override void Dispose(bool disposing)
            {
                if (disposing) { try { _inner.Dispose(); } catch { } try { _owner.Dispose(); } catch { } }
                base.Dispose(disposing);
            }
        }
    }
}
