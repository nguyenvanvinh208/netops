using System.Globalization;

namespace NetOps.Api.Services
{
    public class ServerEntry
    {
        /// <summary>Id cố định (không đổi khi thêm/xóa server). Server trong cấu hình: 1, 2, ... theo thứ tự; server tạo từ app: >= 100.</summary>
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Host { get; set; } = "";
        public int Port { get; set; } = 22;
        public string User { get; set; } = "azureuser";
        /// <summary>Tên máy ảo trên Azure (để tự bật lại / đổi cỡ / dựng lại). Bỏ trống = chỉ giám sát qua SSH.</summary>
        public string AzureVm { get; set; } = "";
        /// <summary>App | Database | Web | Docker – quyết định cách dựng lại / cài ứng dụng mặc định.</summary>
        public string Role { get; set; } = "App";
        /// <summary>true = do NetOps tạo từ app (được phép xóa từ app).</summary>
        public bool Managed { get; set; }
    }

    public class MonitoringOptions
    {
        public string KeyPath { get; set; } = "/run/secrets/netops_ssh_key";
        public List<ServerEntry> Servers { get; set; } = new List<ServerEntry>();
    }

    /// <summary>
    /// Status: Running | Stopped. State: trạng thái gốc của docker (running, exited, restarting, paused...).
    /// Health: healthy | unhealthy | starting | none (chỉ có khi image khai báo HEALTHCHECK).
    /// </summary>
    public record ContainerInfo(
        string Name, string Image, string Status, double Cpu,
        double Mem = 0, string MemUsage = "", string StatusText = "", string Ports = "",
        string State = "", string Health = "none");

    public record ServerSnapshot(
        int Id, string Name, string Host, bool Online,
        double Cpu, double Ram, double Disk, long UptimeSeconds,
        List<ContainerInfo> Containers,
        long RamTotalMb = 0, long RamFreeMb = 0, long DiskTotalKb = 0, long DiskUsedKb = 0,
        DateTime? At = null, string Gpu = "");

    /// <summary>Đăng nhập SSH vào từng server, chạy một đoạn lệnh và đọc kết quả.</summary>
    public class ServerMonitor
    {
        private readonly SshRunner _ssh;
        private readonly ILogger<ServerMonitor> _log;

        public ServerMonitor(SshRunner ssh, ILogger<ServerMonitor> log)
        {
            _ssh = ssh;
            _log = log;
        }

        public IReadOnlyList<ServerEntry> Servers => _ssh.Servers;

        // Mỗi dòng in ra có nhãn đầu dòng để C# đọc lại.
        private const string Script = """
a=$(head -1 /proc/stat); sleep 1; b=$(head -1 /proc/stat)
echo "CPU1 $a"
echo "CPU2 $b"
echo "MEM $(free -m | awk '/^Mem:/ {print $2, $7}')"
echo "DISK $(df -P / | awk 'NR==2 {print $2, $3}')"
echo "UP $(cut -d' ' -f1 /proc/uptime)"
command -v nvidia-smi >/dev/null 2>&1 && nvidia-smi --query-gpu=name,utilization.gpu,memory.used,memory.total --format=csv,noheader,nounits 2>/dev/null | sed 's/^/GPU /' 
if command -v docker >/dev/null 2>&1; then
  docker ps -a --format 'CT|{{.Names}}|{{.Image}}|{{.Status}}|{{.State}}|{{.Ports}}' 2>/dev/null
  docker stats --no-stream --format 'ST|{{.Name}}|{{.CPUPerc}}|{{.MemPerc}}|{{.MemUsage}}' 2>/dev/null
fi
""";

        public Task<ServerSnapshot> CollectAsync(int id, ServerEntry e) => Task.Run(() => Collect(id, e));

        public async Task<List<ServerSnapshot>> CollectAllAsync()
        {
            var tasks = Servers.Select(e => CollectAsync(e.Id, e));
            return (await Task.WhenAll(tasks)).ToList();
        }

        private ServerSnapshot Collect(int id, ServerEntry e)
        {
            var r = _ssh.Run(id, Script, 30);
            if (r.ExitCode < 0 && string.IsNullOrEmpty(r.Output))
            {
                _log.LogWarning("Khong ket noi duoc {Name} ({Host}): {Err}", e.Name, e.Host, r.Error);
                return new ServerSnapshot(id, e.Name, e.Host, false, 0, 0, 0, 0, new List<ContainerInfo>(), At: DateTime.UtcNow);
            }
            return Parse(id, e, r.Output);
        }

        private static double Num(string s)
            => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

        private static long[] CpuFields(string line)
        {
            // "CPU1 cpu  user nice system idle iowait irq softirq steal ..."
            var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var list = new List<long>();
            for (int i = 2; i < p.Length && list.Count < 8; i++)
                list.Add(long.TryParse(p[i], out var v) ? v : 0);
            return list.ToArray();
        }

        private static ServerSnapshot Parse(int id, ServerEntry e, string output)
        {
            long[]? c1 = null, c2 = null;
            double ram = 0, disk = 0, up = 0;
            long ramTotal = 0, ramFree = 0, diskTotal = 0, diskUsed = 0;
            var stats = new Dictionary<string, (double Cpu, double Mem, string MemUsage)>();
            var ct = new List<string[]>();
            var gpus = new List<string>();

            foreach (var raw in output.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith("CPU1 ")) c1 = CpuFields(line);
                else if (line.StartsWith("CPU2 ")) c2 = CpuFields(line);
                else if (line.StartsWith("MEM "))
                {
                    var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length >= 3 && Num(p[1]) > 0)
                    {
                        ramTotal = (long)Num(p[1]); ramFree = (long)Num(p[2]);
                        ram = (Num(p[1]) - Num(p[2])) / Num(p[1]) * 100;
                    }
                }
                else if (line.StartsWith("DISK "))
                {
                    var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length >= 3 && Num(p[1]) > 0)
                    {
                        diskTotal = (long)Num(p[1]); diskUsed = (long)Num(p[2]);
                        disk = Num(p[2]) / Num(p[1]) * 100;
                    }
                }
                else if (line.StartsWith("UP ")) up = Num(line.Substring(3));
                else if (line.StartsWith("GPU "))
                {
                    // "GPU Tesla T4, 37, 1200, 15360" -> "Tesla T4 · 37% · 1.2/15.0 GB"
                    var p = line.Substring(4).Split(',').Select(x => x.Trim()).ToArray();
                    gpus.Add(p.Length >= 4
                        ? $"{p[0]} · {p[1]}% · {Num(p[2]) / 1024:0.0}/{Num(p[3]) / 1024:0.0} GB"
                        : p[0]);
                }
                else if (line.StartsWith("CT|"))
                {
                    var p = line.Split('|');
                    if (p.Length >= 4) ct.Add(p);
                }
                else if (line.StartsWith("ST|"))
                {
                    var p = line.Split('|');
                    if (p.Length >= 3)
                        stats[p[1]] = (Num(p[2].TrimEnd('%')),
                                       p.Length > 3 ? Num(p[3].TrimEnd('%')) : 0,
                                       p.Length > 4 ? p[4].Trim() : "");
                }
            }

            double cpu = 0;
            if (c1 != null && c2 != null && c1.Length >= 5 && c2.Length >= 5)
            {
                double total1 = c1.Sum(), total2 = c2.Sum();
                double idle1 = c1[3] + c1[4], idle2 = c2[3] + c2[4];
                double dTotal = total2 - total1;
                if (dTotal > 0) cpu = (dTotal - (idle2 - idle1)) / dTotal * 100;
            }

            var containers = ct.Select(p =>
            {
                string name = p[1], image = p[2], statusText = p[3];
                string state = p.Length > 4 ? p[4] : "";
                string ports = p.Length > 5 ? p[5] : "";
                bool running = statusText.StartsWith("Up");
                string health = statusText.Contains("(unhealthy)") ? "unhealthy"
                              : statusText.Contains("(healthy)") ? "healthy"
                              : statusText.Contains("(health: starting)") ? "starting" : "none";
                stats.TryGetValue(name, out var st);
                return new ContainerInfo(name, image, running ? "Running" : "Stopped",
                    running ? st.Cpu : 0, running ? st.Mem : 0, running ? (st.MemUsage ?? "") : "",
                    statusText, ports, state, health);
            }).ToList();

            return new ServerSnapshot(id, e.Name, e.Host, true,
                Math.Clamp(cpu, 0, 100), Math.Clamp(ram, 0, 100), Math.Clamp(disk, 0, 100),
                (long)up, containers, ramTotal, ramFree, diskTotal, diskUsed, DateTime.UtcNow, string.Join(" | ", gpus));
        }
    }
}
