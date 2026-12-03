using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace NetOps.Api.Services
{
    public record ImageItem(string Repository, string Tag, string FullName, string Digest, long SizeBytes, string Size,
                            DateTime? PushedAt, string Source);

    /// <summary>
    /// Danh sách image: đọc từ Azure Container Registry (REST API, đăng nhập bằng Admin user của ACR).
    /// Chưa cấu hình ACR thì đọc image đang có trên các server (docker images).
    /// </summary>
    public class RegistryService
    {
        private readonly RegistryOptions _o;
        private readonly IHttpClientFactory _http;
        private readonly DockerManager _docker;
        private readonly SshRunner _ssh;
        private readonly ILogger<RegistryService> _log;

        public RegistryService(IOptions<RegistryOptions> o, IHttpClientFactory http, DockerManager docker, SshRunner ssh, ILogger<RegistryService> log)
        {
            _o = o.Value; _http = http; _docker = docker; _ssh = ssh; _log = log;
        }

        public bool AcrConfigured => !string.IsNullOrWhiteSpace(_o.LoginServer) && !string.IsNullOrWhiteSpace(_o.Username);
        public string LoginServer => _o.LoginServer;

        public static string Human(long bytes)
        {
            if (bytes <= 0) return "—";
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes; int i = 0;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return v.ToString(v >= 100 || i == 0 ? "0" : "0.#", CultureInfo.InvariantCulture) + " " + u[i];
        }

        public async Task<(List<ImageItem> Items, string Source, string? Error)> ListAsync()
        {
            if (AcrConfigured)
            {
                try { return (await FromAcr(), "acr", null); }
                catch (Exception ex)
                {
                    _log.LogWarning("Không đọc được ACR: {Msg}", ex.Message);
                    var fb = await FromServers();
                    return (fb, "servers", "ACR lỗi: " + ex.Message);
                }
            }
            return (await FromServers(), "servers", null);
        }

        private HttpClient Client()
        {
            var c = _http.CreateClient("acr");
            c.BaseAddress = new Uri("https://" + _o.LoginServer.Trim().TrimEnd('/') + "/");
            c.Timeout = TimeSpan.FromSeconds(20);
            var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(_o.Username + ":" + _o.Password));
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", basic);
            return c;
        }

        private async Task<List<ImageItem>> FromAcr()
        {
            using var c = Client();
            var items = new List<ImageItem>();
            using var cat = JsonDocument.Parse(await c.GetStringAsync("v2/_catalog?n=100"));
            if (!cat.RootElement.TryGetProperty("repositories", out var repos)) return items;

            foreach (var r in repos.EnumerateArray())
            {
                var repo = r.GetString() ?? "";
                if (repo.Length == 0) continue;
                using var man = JsonDocument.Parse(await c.GetStringAsync($"acr/v1/{repo}/_manifests?orderby=timedesc&n=10"));
                if (!man.RootElement.TryGetProperty("manifests", out var ms)) continue;
                foreach (var m in ms.EnumerateArray())
                {
                    if (!m.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Array) continue;
                    long size = m.TryGetProperty("imageSize", out var sz) && sz.TryGetInt64(out var s) ? s : 0;
                    DateTime? at = m.TryGetProperty("lastUpdateTime", out var lu) && lu.TryGetDateTime(out var d) ? d.ToUniversalTime() : null;
                    var digest = m.TryGetProperty("digest", out var dg) ? dg.GetString() ?? "" : "";
                    foreach (var t in tags.EnumerateArray())
                    {
                        var tag = t.GetString() ?? "latest";
                        items.Add(new ImageItem(repo, tag, $"{_o.LoginServer}/{repo}:{tag}", digest, size, Human(size), at, "acr"));
                    }
                }
            }
            return items.OrderByDescending(i => i.PushedAt).ToList();
        }

        private async Task<List<ImageItem>> FromServers()
        {
            var tasks = Enumerable.Range(1, _ssh.Servers.Count).Select(id => _docker.ImagesAsync(id));
            var all = (await Task.WhenAll(tasks)).SelectMany(x => x).ToList();
            return all
                .GroupBy(i => i.Repository + ":" + i.Tag)
                .Select(g =>
                {
                    var i = g.First();
                    var created = DateTime.TryParse(i.CreatedAt.Replace(" +0000 UTC", "Z").Replace(" UTC", ""),
                        CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : (DateTime?)null;
                    var digest = i.Digest == "<none>" ? "sha256:" + i.Id : i.Digest;
                    var where = string.Join(", ", g.Select(x => _ssh.ServerName(x.ServerId)).Distinct());
                    return new ImageItem(i.Repository, i.Tag, i.Repository + ":" + i.Tag, digest, 0, i.Size, created, where);
                })
                .OrderByDescending(i => i.PushedAt)
                .ToList();
        }
    }
}
