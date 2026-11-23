using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Renci.SshNet;

namespace NetOps.Api.Services
{
    /// <summary>Chạy lệnh docker start/stop/restart trên server qua SSH.</summary>
    public class DockerManager
    {
        public static readonly HashSet<string> Actions = new() { "start", "stop", "restart" };
        private static readonly Regex NameRule = new(@"^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,63}$", RegexOptions.Compiled);

        private readonly MonitoringOptions _opt;
        public DockerManager(IOptions<MonitoringOptions> opt) { _opt = opt.Value; }

        public bool IsValidServer(int id) => id >= 1 && id <= _opt.Servers.Count;

        // Chống command injection: chỉ cho tên container hợp lệ
        public static bool IsValidName(string name) => NameRule.IsMatch(name);

        // Không cho tự dừng container của chính API/Caddy trên Server 1
        // (chạy `docker ps` trên server để xem tên thật rồi chỉnh lại nếu cần)
        public bool IsProtected(int serverId, string name)
            => serverId == 1 && (name.Contains("api", StringComparison.OrdinalIgnoreCase)
                              || name.Contains("caddy", StringComparison.OrdinalIgnoreCase));

        public Task<(bool Ok, string Output)> RunAsync(int serverId, string action, string container)
            => Task.Run(() => Run(serverId, action, container));

        private (bool, string) Run(int serverId, string action, string container)
        {
            var e = _opt.Servers[serverId - 1];
            try
            {
                using var key = new PrivateKeyFile(_opt.KeyPath);
                using var client = new SshClient(e.Host, e.Port, e.User, key);
                client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(5);
                client.Connect();
                var cmd = client.RunCommand($"docker {action} {container}");
                client.Disconnect();
                return cmd.ExitStatus == 0
                    ? (true, cmd.Result.Trim())
                    : (false, cmd.Error.Trim());
            }
            catch (Exception ex)
            {
                return (false, "Không kết nối được SSH: " + ex.Message);
            }
        }
    }
}
