using System.Security.Claims;

namespace NetOps.Api.Services
{
    /// <summary>
    /// "Terminal" an toàn: KHÔNG mở shell tự do. Chỉ nhận một số lệnh trong danh sách cho phép,
    /// backend tự ghép lệnh thật (tên container đã kiểm tra bằng regex), nên không thể chèn lệnh lạ.
    /// </summary>
    public class TerminalService
    {
        private readonly SshRunner _ssh;
        private readonly AuditService _audit;

        public TerminalService(SshRunner ssh, AuditService audit) { _ssh = ssh; _audit = audit; }

        public static readonly string[] Help =
        {
            "commands:",
            "  help                 danh sách lệnh",
            "  docker ps            container trên server",
            "  docker stats         CPU/RAM từng container",
            "  docker top           tiến trình trong container",
            "  docker inspect       cấu hình container (JSON)",
            "  logs [n]             n dòng log cuối (mặc định 50)",
            "  uptime | df -h | free -m | whoami | hostname | date",
            "  clear                xóa màn hình (trên app)"
        };

        private static string? Map(string cmd, string name)
        {
            var parts = cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var head = string.Join(' ', parts.Take(2));
            switch (cmd)
            {
                case "uptime": return "uptime";
                case "df -h": return "df -h";
                case "free -m": return "free -m";
                case "whoami": return "whoami";
                case "hostname": return "hostname";
                case "date": return "date -u";
                case "docker ps": return "docker ps -a --format 'table {{.Names}}\\t{{.Image}}\\t{{.Status}}'";
                case "docker stats": return "docker stats --no-stream";
            }
            if (head == "docker top") return $"docker top {name}";
            if (head == "docker inspect") return $"docker inspect {name}";
            if (parts.Length >= 1 && parts[0] == "logs")
            {
                int n = parts.Length > 1 && int.TryParse(parts[1], out var x) ? Math.Clamp(x, 1, 500) : 50;
                return $"docker logs --tail {n} {name} 2>&1";
            }
            return null;
        }

        public async Task<List<string>> RunAsync(int serverId, string name, string command, ClaimsPrincipal? user)
        {
            command = (command ?? "").Trim();
            if (command.Length == 0) return new List<string>();
            if (command == "help") return Help.ToList();
            if (!_ssh.IsValidServer(serverId) || !DockerManager.IsValidName(name))
                return new List<string> { "invalid target" };

            var real = Map(command, name);
            if (real == null)
                return new List<string> { $"netops: '{command.Split(' ')[0]}' không nằm trong danh sách cho phép. Gõ help." };

            var r = await _ssh.RunAsync(serverId, real, 30);
            await _audit.LogAsync(user, "terminal.run", $"{serverId}/{name}", r.Ok, command);
            var text = r.Ok ? r.Output : r.Text;
            return text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        }
    }
}
