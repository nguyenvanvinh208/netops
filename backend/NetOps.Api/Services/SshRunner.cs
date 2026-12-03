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

        public SshRunner(IOptions<MonitoringOptions> opt, ILogger<SshRunner> log)
        {
            _opt = opt.Value;
            _log = log;
        }

        public IReadOnlyList<ServerEntry> Servers => _opt.Servers;
        public bool IsValidServer(int id) => id >= 1 && id <= _opt.Servers.Count;
        public ServerEntry Server(int id) => _opt.Servers[id - 1];
        public string ServerName(int id) => IsValidServer(id) ? Server(id).Name : "Server " + id;

        /// <summary>Bọc chuỗi trong dấu nháy đơn cho shell (chống chèn lệnh).</summary>
        public static string Q(string s) => "'" + (s ?? "").Replace("'", "'\\''") + "'";

        private SshClient Connect(int serverId)
        {
            var e = Server(serverId);
            var key = new PrivateKeyFile(_opt.KeyPath);
            var client = new SshClient(e.Host, e.Port, e.User, key);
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
