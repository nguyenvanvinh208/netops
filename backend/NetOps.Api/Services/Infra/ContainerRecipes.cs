using System.Text;
using System.Text.Json;

namespace NetOps.Api.Services
{
    /// <summary>
    /// Dựng "công thức" để tạo lại container từ kết quả docker inspect (giống công cụ runlike):
    /// image, biến môi trường, cổng, volume, mạng, chính sách restart, GPU. Container do docker compose
    /// tạo thì ưu tiên chạy lại bằng compose (nếu file compose còn trên máy), không thì dùng docker run.
    /// Dữ liệu trong named volume / thư mục bind được giữ nguyên vì volume không bị xóa khi container mất.
    /// </summary>
    public static class ContainerRecipes
    {
        private static string Q(string s) => SshRunner.Q(s);

        /// <summary>Lệnh SSH lấy inspect của mọi container (kể cả đã dừng).</summary>
        public const string InspectAll = "ids=$(docker ps -aq 2>/dev/null); [ -n \"$ids\" ] && docker inspect $ids 2>/dev/null || echo '[]'";

        public static List<ContainerSpec> Parse(string inspectJson)
        {
            var list = new List<ContainerSpec>();
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(inspectJson) ? "[]" : inspectJson);
            foreach (var c in doc.RootElement.EnumerateArray())
            {
                try { list.Add(FromInspect(c)); } catch { /* bỏ qua container lạ, không làm hỏng cả lượt */ }
            }
            return list;
        }

        private static string Str(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        private static JsonElement Obj(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

        private static ContainerSpec FromInspect(JsonElement c)
        {
            var name = Str(c, "Name").TrimStart('/');
            var cfg = Obj(c, "Config");
            var host = Obj(c, "HostConfig");
            var image = Str(cfg, "Image");
            var sb = new StringBuilder("docker run -d --name ").Append(Q(name));

            // chính sách restart
            var rp = Obj(host, "RestartPolicy");
            var rpName = Str(rp, "Name");
            if (rpName is "always" or "unless-stopped") sb.Append(" --restart ").Append(rpName);
            else if (rpName == "on-failure")
            {
                var max = rp.TryGetProperty("MaximumRetryCount", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt32() : 0;
                sb.Append(" --restart on-failure").Append(max > 0 ? ":" + max : "");
            }
            else sb.Append(" --restart unless-stopped");     // container dựng lại nên tự chạy khi máy khởi động lại

            var user = Str(cfg, "User");
            if (user != "") sb.Append(" -u ").Append(Q(user));

            // biến môi trường
            if (cfg.ValueKind == JsonValueKind.Object && cfg.TryGetProperty("Env", out var env) && env.ValueKind == JsonValueKind.Array)
                foreach (var e in env.EnumerateArray())
                {
                    var s = e.GetString() ?? "";
                    if (s.StartsWith("PATH=")) continue;          // PATH lấy theo image
                    sb.Append(" -e ").Append(Q(s));
                }

            // cổng
            var ports = new List<string>();
            if (host.ValueKind == JsonValueKind.Object && host.TryGetProperty("PortBindings", out var pb) && pb.ValueKind == JsonValueKind.Object)
                foreach (var p in pb.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.Array) continue;
                    foreach (var b in p.Value.EnumerateArray())
                    {
                        var hip = Str(b, "HostIp");
                        var hport = Str(b, "HostPort");
                        var spec = (hip is "" or "0.0.0.0" or "::" ? "" : hip + ":") + (hport == "" ? "" : hport + ":") + p.Name;
                        if (ports.Contains(spec)) continue;
                        ports.Add(spec);
                        sb.Append(" -p ").Append(Q(spec));
                    }
                }

            // volume / thư mục gắn
            var vols = new List<string>();
            if (c.TryGetProperty("Mounts", out var mounts) && mounts.ValueKind == JsonValueKind.Array)
                foreach (var m in mounts.EnumerateArray())
                {
                    var type = Str(m, "Type");
                    var dest = Str(m, "Destination");
                    var src = type == "volume" ? Str(m, "Name") : type == "bind" ? Str(m, "Source") : "";
                    if (src == "" || dest == "") continue;
                    var ro = m.TryGetProperty("RW", out var rw) && rw.ValueKind == JsonValueKind.False ? ":ro" : "";
                    var v = $"{src}:{dest}{ro}";
                    vols.Add(v);
                    sb.Append(" -v ").Append(Q(v));
                }

            // mạng
            var net = Str(host, "NetworkMode");
            var prelude = "";
            if (net == "host") sb.Append(" --network host");
            else if (net != "" && net is not ("default" or "bridge" or "none") && !net.StartsWith("container:"))
            {
                prelude = $"docker network inspect {Q(net)} >/dev/null 2>&1 || docker network create {Q(net)} >/dev/null; ";
                sb.Append(" --network ").Append(Q(net));
            }

            // GPU
            bool gpu = false;
            if (host.ValueKind == JsonValueKind.Object && host.TryGetProperty("DeviceRequests", out var dr) && dr.ValueKind == JsonValueKind.Array)
                foreach (var d in dr.EnumerateArray())
                    if (d.TryGetProperty("Capabilities", out var caps) && caps.ToString().Contains("gpu")) gpu = true;
            if (gpu) sb.Append(" --gpus all");

            sb.Append(' ').Append(Q(image));
            if (cfg.ValueKind == JsonValueKind.Object && cfg.TryGetProperty("Cmd", out var cmd) && cmd.ValueKind == JsonValueKind.Array)
                foreach (var a in cmd.EnumerateArray()) sb.Append(' ').Append(Q(a.GetString() ?? ""));

            // compose
            string? composeCmd = null, composeFile = null;
            if (cfg.ValueKind == JsonValueKind.Object && cfg.TryGetProperty("Labels", out var labels) && labels.ValueKind == JsonValueKind.Object)
            {
                var proj = Str(labels, "com.docker.compose.project");
                var svc = Str(labels, "com.docker.compose.service");
                var wd = Str(labels, "com.docker.compose.project.working_dir");
                var files = Str(labels, "com.docker.compose.project.config_files");
                if (proj != "" && svc != "" && wd != "" && files != "")
                {
                    var fs = files.Split(',', StringSplitOptions.RemoveEmptyEntries);
                    composeFile = fs[0];
                    composeCmd = $"cd {Q(wd)} && docker compose -p {Q(proj)} " + string.Join(" ", fs.Select(f => "-f " + Q(f))) + $" up -d --no-deps {Q(svc)}";
                }
            }

            return new ContainerSpec
            {
                Name = name,
                Image = image,
                RunCmd = prelude + sb.ToString(),
                ComposeCmd = composeCmd,
                ComposeFile = composeFile,
                NeedsGpu = gpu,
                Ports = string.Join(", ", ports),
                Volumes = string.Join(", ", vols),
                CapturedAt = DateTime.UtcNow
            };
        }

        /// <summary>Lệnh cài lại: xóa xác container hỏng (nếu còn) -> compose (nếu còn file) hoặc docker run.</summary>
        public static string ReinstallScript(ContainerSpec s)
        {
            var run = $"docker pull {Q(s.Image)} >/dev/null 2>&1 || true; {s.RunCmd}";
            var body = s.ComposeCmd != null && s.ComposeFile != null
                ? $"if [ -f {Q(s.ComposeFile)} ]; then {s.ComposeCmd}; else {run}; fi"
                : run;
            return $"docker rm -f {Q(s.Name)} >/dev/null 2>&1; {body}";
        }

        /// <summary>Lỗi của Docker khi container đòi GPU mà máy không có.</summary>
        public static bool IsMissingGpu(string output)
            => output.Contains("could not select device driver", StringComparison.OrdinalIgnoreCase)
               || output.Contains("nvidia-container-cli", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Mẫu cloud-init cho máy ảo mới / dựng lại: cài Docker, cho user dùng docker, (tùy chọn) bộ GPU cho Docker.</summary>
    public static class CloudInit
    {
        public static string Docker(string adminUser, bool gpu = false)
        {
            var sb = new StringBuilder();
            sb.AppendLine("#cloud-config");
            sb.AppendLine("package_update: true");
            sb.AppendLine("packages: [ca-certificates, curl]");
            sb.AppendLine("runcmd:");
            sb.AppendLine("  - [sh, -c, 'curl -fsSL https://get.docker.com | sh']");
            sb.AppendLine($"  - [usermod, -aG, docker, {adminUser}]");
            sb.AppendLine("  - [systemctl, enable, --now, docker]");
            // YAML: chuỗi trong nháy đơn, dấu nháy đơn bên trong viết thành ''
            if (gpu) foreach (var l in GpuToolkitLines()) sb.AppendLine("  - [sh, -c, '" + l.Replace("'", "''") + "']");
            sb.AppendLine("  - [sh, -c, 'echo netops-ready > /var/lib/netops-ready']");
            return sb.ToString();
        }

        /// <summary>Cài NVIDIA Container Toolkit để container dùng được GPU (driver do VM extension cài).</summary>
        public static IEnumerable<string> GpuToolkitLines() => new[]
        {
            "curl -fsSL https://nvidia.github.io/libnvidia-container/gpgkey | gpg --dearmor -o /usr/share/keyrings/nvidia-container-toolkit-keyring.gpg",
            "curl -fsSL https://nvidia.github.io/libnvidia-container/stable/deb/nvidia-container-toolkit.list | sed 's#deb https://#deb [signed-by=/usr/share/keyrings/nvidia-container-toolkit-keyring.gpg] https://#g' > /etc/apt/sources.list.d/nvidia-container-toolkit.list",
            "apt-get update && apt-get install -y nvidia-container-toolkit",
            "nvidia-ctk runtime configure --runtime=docker && systemctl restart docker"
        };

        public static string GpuToolkitScript() => "sudo sh -c " + SshRunner.Q(string.Join(" && ", GpuToolkitLines()));
    }
}
