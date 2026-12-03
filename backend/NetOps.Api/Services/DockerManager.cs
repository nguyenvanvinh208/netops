using System.Globalization;
using System.Text.RegularExpressions;

namespace NetOps.Api.Services
{
    public record ContainerDetail(
        string Name, string Image, string ImageId, string RestartPolicy,
        DateTime? StartedAt, DateTime? CreatedAt, string State, int ExitCode, int RestartCount, List<string> Ports);

    public record ServerImage(int ServerId, string Repository, string Tag, string Digest, string Id, string Size, string CreatedAt);

    /// <summary>Mọi thao tác docker trên server (qua SSH). Tên/ảnh/cổng đều được kiểm tra bằng regex trước khi ghép lệnh.</summary>
    public class DockerManager
    {
        public static readonly HashSet<string> Actions = new() { "start", "stop", "restart" };
        private static readonly Regex NameRule = new(@"^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,63}$", RegexOptions.Compiled);
        private static readonly Regex ImageRule = new(@"^[a-z0-9][a-z0-9._\-/:@]{0,254}$", RegexOptions.Compiled);
        private static readonly Regex PortRule = new(@"^(\d{1,5}:)?\d{1,5}(/(tcp|udp))?$", RegexOptions.Compiled);

        private readonly SshRunner _ssh;
        public DockerManager(SshRunner ssh) { _ssh = ssh; }

        public bool IsValidServer(int id) => _ssh.IsValidServer(id);

        // Chống command injection: chỉ cho tên container hợp lệ
        public static bool IsValidName(string? name) => name != null && NameRule.IsMatch(name);
        public static bool IsValidImage(string? image) => image != null && ImageRule.IsMatch(image) && !image.Contains("..");
        public static bool IsValidPort(string? p)
        {
            if (p == null || !PortRule.IsMatch(p)) return false;
            foreach (var part in p.Split('/')[0].Split(':'))
                if (!int.TryParse(part, out var n) || n < 1 || n > 65535) return false;
            return true;
        }

        // Không cho tự dừng / xóa container của chính NetOps API và Caddy trên Server 1.
        // docker compose đặt tên theo thư mục: "netops-api-1", "netops-caddy-1"
        // (chạy `docker ps` trên server để xem tên thật rồi chỉnh lại nếu khác)
        public bool IsProtected(int serverId, string name)
            => serverId == 1 && (name.Contains("caddy", StringComparison.OrdinalIgnoreCase)
                              || (name.StartsWith("netops", StringComparison.OrdinalIgnoreCase)
                                  && name.Contains("api", StringComparison.OrdinalIgnoreCase)));

        /// <summary>docker start | stop | restart</summary>
        public async Task<(bool Ok, string Output)> RunAsync(int serverId, string action, string container)
        {
            if (!Actions.Contains(action) || !IsValidName(container)) return (false, "Tham số không hợp lệ.");
            var r = await _ssh.RunAsync(serverId, $"docker {action} {container}", 90);
            return (r.Ok, r.Text);
        }

        public async Task<ContainerDetail?> InspectAsync(int serverId, string name)
        {
            if (!IsValidName(name)) return null;
            const string fmt = "{{.Config.Image}}|{{.Image}}|{{.HostConfig.RestartPolicy.Name}}|{{.State.StartedAt}}|{{.Created}}|{{.State.Status}}|{{.State.ExitCode}}|{{.RestartCount}}|{{range $p, $c := .NetworkSettings.Ports}}{{range $c}}{{.HostPort}}:{{end}}{{$p}},{{end}}";
            var r = await _ssh.RunAsync(serverId, $"docker inspect --format {SshRunner.Q(fmt)} {name}", 20);
            if (!r.Ok) return null;
            var p = r.Output.Trim().Split('|');
            if (p.Length < 8) return null;
            var ports = p.Length > 8
                ? p[8].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Replace("/tcp", "")).Distinct().ToList()
                : new List<string>();
            return new ContainerDetail(name, p[0], p[1], p[2] == "" ? "no" : p[2], Date(p[3]), Date(p[4]), p[5],
                int.TryParse(p[6], out var ec) ? ec : 0, int.TryParse(p[7], out var rc) ? rc : 0, ports);
        }

        private static DateTime? Date(string s)
        {
            if (string.IsNullOrWhiteSpace(s) || s.StartsWith("0001")) return null;
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
        }

        /// <summary>N dòng log cuối (gộp stdout + stderr).</summary>
        public async Task<List<string>> LogsAsync(int serverId, string name, int tail)
        {
            if (!IsValidName(name)) return new List<string>();
            tail = Math.Clamp(tail, 1, 1000);
            var r = await _ssh.RunAsync(serverId, $"docker logs --tail {tail} --timestamps {name} 2>&1", 30);
            return r.Output.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        }

        /// <summary>Kéo image rồi tạo container mới. Trả về (ok, output).</summary>
        public async Task<(bool Ok, string Output)> DeployAsync(int serverId, string name, string image, IEnumerable<string> ports, string restartPolicy)
        {
            if (!IsValidName(name) || !IsValidImage(image)) return (false, "Tên container hoặc image không hợp lệ.");
            var portList = ports.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
            if (portList.Any(p => !IsValidPort(p))) return (false, "Cổng không hợp lệ (dạng 8888:80).");
            if (restartPolicy is not ("no" or "always" or "unless-stopped" or "on-failure")) restartPolicy = "unless-stopped";

            var portArgs = string.Join(" ", portList.Select(p => "-p " + p));
            // pull lỗi (image chỉ có ở máy, không có trên registry) thì vẫn chạy được nếu image đã có sẵn
            var cmd = $"{{ docker pull {image} || docker image inspect {image} >/dev/null; }} && docker run -d --name {name} {portArgs} --restart {restartPolicy} --label netops.managed=true {image}";
            var r = await _ssh.RunAsync(serverId, cmd, 600);   // kéo image lớn có thể mất vài phút
            return (r.Ok, r.Text);
        }

        public async Task<(bool Ok, string Output)> RemoveAsync(int serverId, string name)
        {
            if (!IsValidName(name)) return (false, "Tên container không hợp lệ.");
            var r = await _ssh.RunAsync(serverId, $"docker rm -f {name}", 60);
            return (r.Ok, r.Text);
        }

        public async Task<List<ServerImage>> ImagesAsync(int serverId)
        {
            var r = await _ssh.RunAsync(serverId,
                "docker images --digests --format '{{.Repository}}|{{.Tag}}|{{.Digest}}|{{.ID}}|{{.Size}}|{{.CreatedAt}}'", 30);
            var list = new List<ServerImage>();
            if (!r.Ok) return list;
            foreach (var line in r.Output.Split('\n'))
            {
                var p = line.Trim().Split('|');
                if (p.Length < 6 || p[0] == "<none>") continue;
                list.Add(new ServerImage(serverId, p[0], p[1], p[2], p[3], p[4], p[5]));
            }
            return list;
        }
    }
}
