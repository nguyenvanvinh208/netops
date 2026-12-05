using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace NetOps.Api.Services
{
    public class AzureException : Exception
    {
        public string Code { get; }
        public int Status { get; }
        public AzureException(int status, string code, string message) : base(message) { Status = status; Code = code; }
    }

    /// <summary>Thông tin máy ảo đọc từ Azure.</summary>
    public record VmInfo(string Name, string Size, string PowerState, string ProvisioningState, string Location,
        List<string> NicIds, string? OsDiskId, string? OsDiskName, JsonNode Raw)
    {
        public bool Running => PowerState == "running";
        public bool Deallocated => PowerState is "deallocated" or "stopped";
    }

    /// <summary>
    /// Gọi thẳng REST API của Azure Resource Manager (không cần thêm thư viện).
    /// Xác thực: Managed Identity của máy ảo chạy API (mặc định, không lưu bí mật) hoặc Service Principal (TenantId/ClientId/ClientSecret).
    /// Mọi thao tác dài (start, resize, tạo máy...) đều chờ tới khi Azure báo xong (Azure-AsyncOperation / Location).
    /// </summary>
    public class AzureClient
    {
        private const string Arm = "https://management.azure.com";
        private const string ComputeApi = "2024-03-01";
        private const string NetworkApi = "2023-09-01";
        private const string Imds = "http://169.254.169.254/metadata";

        private readonly InfraOptions _o;
        private readonly IHttpClientFactory _http;
        private readonly ILogger<AzureClient> _log;
        private readonly SemaphoreSlim _tokenLock = new(1, 1);
        private readonly SemaphoreSlim _metaLock = new(1, 1);   // nhiều yêu cầu cùng lúc chỉ đọc metadata 1 lần, các yêu cầu khác CHỜ
        private string? _token;
        private DateTime _tokenExp;
        private string _sub = "", _rg = "", _loc = "", _selfVm = "";
        private DateTime _metaTried = DateTime.MinValue;

        public AzureClient(IOptions<InfraOptions> o, IHttpClientFactory http, ILogger<AzureClient> log)
        {
            _o = o.Value; _http = http; _log = log;
            _sub = _o.SubscriptionId; _rg = _o.ResourceGroup; _loc = _o.Location;
        }

        public string AuthMode => string.IsNullOrWhiteSpace(_o.ClientId) ? "ManagedIdentity" : "ServicePrincipal";
        public string Subscription => _sub;
        public string ResourceGroup => _rg;
        public string Location => _loc;
        /// <summary>Tên máy ảo đang chạy API (đọc từ metadata). Máy này không được tự tắt chính nó.</summary>
        public string SelfVm => _selfVm;
        public string? LastError { get; private set; }

        private HttpClient Client(TimeSpan? timeout = null)
        {
            var c = _http.CreateClient("azure");
            c.Timeout = timeout ?? TimeSpan.FromSeconds(60);
            return c;
        }

        // ------------------------------------------------------------------ cấu hình + xác thực
        /// <summary>Đọc subscription / resource group / vùng / tên máy từ Instance Metadata (chỉ có trên máy ảo Azure).</summary>
        public async Task<bool> EnsureReadyAsync()
        {
            if (!_o.Enabled) { LastError = "Infra:Enabled = false"; return false; }
            if (_sub == "" || _rg == "" || _loc == "" || _selfVm == "")
            {
                await _metaLock.WaitAsync();
                try
                {
                    // kiểm tra lại sau khi chờ: yêu cầu trước có thể đã đọc xong
                    if ((_sub == "" || _rg == "" || _loc == "" || _selfVm == "") && DateTime.UtcNow - _metaTried > TimeSpan.FromSeconds(30))
                    {
                        _metaTried = DateTime.UtcNow;
                    using var req = new HttpRequestMessage(HttpMethod.Get, Imds + "/instance/compute?api-version=2021-02-01");
                    req.Headers.Add("Metadata", "true");
                    using var res = await Client(TimeSpan.FromSeconds(3)).SendAsync(req);
                    var j = JsonNode.Parse(await res.Content.ReadAsStringAsync())!;
                    if (_sub == "") _sub = (string?)j["subscriptionId"] ?? "";
                    if (_rg == "") _rg = (string?)j["resourceGroupName"] ?? "";
                    if (_loc == "") _loc = (string?)j["location"] ?? "";
                    _selfVm = (string?)j["name"] ?? "";
                    }
                }
                catch (Exception ex) { _log.LogInformation("Không đọc được Azure metadata (không chạy trên VM Azure?): {Msg}", ex.Message); }
                finally { _metaLock.Release(); }
            }
            if (_sub == "" || _rg == "") { LastError = "Chưa biết subscription / resource group (đặt Infra__SubscriptionId, Infra__ResourceGroup)."; return false; }
            try { await TokenAsync(); LastError = null; return true; }
            catch (Exception ex) { LastError = ex.Message; return false; }
        }

        private async Task<string> TokenAsync()
        {
            if (_token != null && DateTime.UtcNow < _tokenExp) return _token;
            await _tokenLock.WaitAsync();
            try
            {
                if (_token != null && DateTime.UtcNow < _tokenExp) return _token;
                HttpResponseMessage res;
                if (AuthMode == "ManagedIdentity")
                {
                    var req = new HttpRequestMessage(HttpMethod.Get,
                        Imds + "/identity/oauth2/token?api-version=2018-02-01&resource=" + Uri.EscapeDataString(Arm + "/"));
                    req.Headers.Add("Metadata", "true");
                    res = await Client(TimeSpan.FromSeconds(10)).SendAsync(req);
                }
                else
                {
                    res = await Client().PostAsync($"https://login.microsoftonline.com/{_o.TenantId}/oauth2/v2.0/token",
                        new FormUrlEncodedContent(new Dictionary<string, string>
                        {
                            ["grant_type"] = "client_credentials",
                            ["client_id"] = _o.ClientId,
                            ["client_secret"] = _o.ClientSecret,
                            ["scope"] = Arm + "/.default"
                        }));
                }
                var body = await res.Content.ReadAsStringAsync();
                if (!res.IsSuccessStatusCode)
                    throw new AzureException((int)res.StatusCode, "AuthFailed", AuthMode == "ManagedIdentity"
                        ? "Không lấy được token Managed Identity. Bật System assigned identity cho máy ảo chạy API và cấp quyền trên resource group."
                        : "Service Principal đăng nhập thất bại: " + Short(body));
                var j = JsonNode.Parse(body)!;
                _token = (string)j["access_token"]!;
                // MI trả expires_on (unix), SP trả expires_in (giây)
                var exp = (string?)j["expires_on"]?.ToString();
                _tokenExp = exp != null && long.TryParse(exp, out var unix)
                    ? DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime.AddMinutes(-5)
                    : DateTime.UtcNow.AddSeconds(int.Parse(j["expires_in"]!.ToString()) - 300);
                return _token;
            }
            finally { _tokenLock.Release(); }
        }

        private static string Short(string s) => s.Length > 400 ? s[..400] : s;

        // ------------------------------------------------------------------ gửi yêu cầu + chờ thao tác dài
        /// <summary>Gửi 1 yêu cầu ARM. wait=true: chờ thao tác bất đồng bộ của Azure hoàn tất (tối đa timeout).</summary>
        public async Task<JsonNode?> SendAsync(HttpMethod method, string path, object? body = null, bool wait = true,
            TimeSpan? timeout = null, Action<string>? progress = null, bool allow404 = false)
        {
            var url = path.StartsWith("http") ? path : Arm + path;
            var res = await RawAsync(method, url, body);
            var text = await res.Content.ReadAsStringAsync();
            if (allow404 && res.StatusCode == HttpStatusCode.NotFound) return null;
            if (!res.IsSuccessStatusCode) throw Error(res, text);

            if (wait && (res.StatusCode == HttpStatusCode.Accepted || res.StatusCode == HttpStatusCode.Created ||
                         res.Headers.Contains("Azure-AsyncOperation")))
                await WaitAsync(res, timeout ?? TimeSpan.FromMinutes(20), progress);
            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
        }

        private async Task<HttpResponseMessage> RawAsync(HttpMethod method, string url, object? body)
        {
            var req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync());
            if (body != null)
                req.Content = new StringContent(body is JsonNode n ? n.ToJsonString() : JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            return await Client().SendAsync(req);
        }

        private async Task WaitAsync(HttpResponseMessage first, TimeSpan timeout, Action<string>? progress)
        {
            var async = first.Headers.TryGetValues("Azure-AsyncOperation", out var a) ? a.FirstOrDefault() : null;
            var location = first.Headers.Location?.ToString();
            if (async == null && location == null) return;
            var deadline = DateTime.UtcNow + timeout;
            var delay = RetryAfter(first);
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(delay);
                var res = await RawAsync(HttpMethod.Get, async ?? location!, null);
                var text = await res.Content.ReadAsStringAsync();
                delay = RetryAfter(res);
                if (async != null)
                {
                    if (!res.IsSuccessStatusCode) throw Error(res, text);
                    var j = JsonNode.Parse(text);
                    var status = (string?)j?["status"] ?? "InProgress";
                    if (status == "Succeeded") return;
                    if (status is "Failed" or "Canceled")
                        throw new AzureException(500, (string?)j?["error"]?["code"] ?? status, (string?)j?["error"]?["message"] ?? "Azure báo thao tác thất bại.");
                    progress?.Invoke("Azure: đang xử lý…");
                }
                else
                {
                    if (res.StatusCode == HttpStatusCode.Accepted) continue;
                    if (!res.IsSuccessStatusCode) throw Error(res, text);
                    return;
                }
            }
            throw new AzureException(504, "Timeout", $"Azure chưa xong sau {timeout.TotalMinutes:0} phút.");
        }

        private static TimeSpan RetryAfter(HttpResponseMessage r)
            => TimeSpan.FromSeconds(Math.Clamp(r.Headers.RetryAfter?.Delta?.TotalSeconds ?? 5, 3, 30));

        private static AzureException Error(HttpResponseMessage res, string text)
        {
            string code = res.StatusCode.ToString(), msg = Short(text);
            try
            {
                var e = JsonNode.Parse(text)?["error"];
                if (e != null) { code = (string?)e["code"] ?? code; msg = (string?)e["message"] ?? msg; }
            }
            catch { }
            if (res.StatusCode == HttpStatusCode.Forbidden)
                msg = "Không đủ quyền trên Azure (" + code + "). Cấp vai trò Virtual Machine Contributor + Network Contributor trên resource group. " + msg;
            return new AzureException((int)res.StatusCode, code, msg);
        }

        // ------------------------------------------------------------------ máy ảo
        public string VmPath(string vm) => $"/subscriptions/{_sub}/resourceGroups/{_rg}/providers/Microsoft.Compute/virtualMachines/{vm}";

        public async Task<VmInfo?> GetVmAsync(string vm)
        {
            var j = await SendAsync(HttpMethod.Get, VmPath(vm) + $"?$expand=instanceView&api-version={ComputeApi}", wait: false, allow404: true);
            if (j == null) return null;
            var p = j["properties"]!;
            var statuses = p["instanceView"]?["statuses"]?.AsArray() ?? new JsonArray();
            string power = "unknown", prov = (string?)p["provisioningState"] ?? "";
            foreach (var s in statuses)
            {
                var code = (string?)s?["code"] ?? "";
                if (code.StartsWith("PowerState/")) power = code["PowerState/".Length..];
            }
            var nics = p["networkProfile"]?["networkInterfaces"]?.AsArray().Select(n => (string)n!["id"]!).ToList() ?? new List<string>();
            var os = p["storageProfile"]?["osDisk"];
            return new VmInfo(vm, (string?)p["hardwareProfile"]?["vmSize"] ?? "", power, prov, (string?)j["location"] ?? _loc,
                nics, (string?)os?["managedDisk"]?["id"], (string?)os?["name"], j);
        }

        /// <summary>start | restart | redeploy | deallocate | powerOff</summary>
        public Task PowerAsync(string vm, string op, Action<string>? progress = null)
            => SendAsync(HttpMethod.Post, VmPath(vm) + $"/{op}?api-version={ComputeApi}", wait: true, timeout: TimeSpan.FromMinutes(op == "redeploy" ? 30 : 15), progress: progress);

        /// <summary>Các cỡ máy đổi được ngay (không cần tắt hẳn máy) trên phần cứng hiện tại.</summary>
        public async Task<List<string>> ResizeOptionsAsync(string vm)
        {
            var j = await SendAsync(HttpMethod.Get, VmPath(vm) + $"/vmSizes?api-version={ComputeApi}", wait: false);
            return j?["value"]?.AsArray().Select(x => (string)x!["name"]!).ToList() ?? new List<string>();
        }

        public Task ResizeInPlaceAsync(string vm, string size, Action<string>? progress = null)
            => SendAsync(HttpMethod.Patch, VmPath(vm) + $"?api-version={ComputeApi}",
                new JsonObject { ["properties"] = new JsonObject { ["hardwareProfile"] = new JsonObject { ["vmSize"] = size } } },
                wait: true, timeout: TimeSpan.FromMinutes(20), progress: progress);

        public Task DeleteVmAsync(string vm, Action<string>? progress = null)
            => SendAsync(HttpMethod.Delete, VmPath(vm) + $"?api-version={ComputeApi}", wait: true, timeout: TimeSpan.FromMinutes(20), progress: progress, allow404: true);

        public Task DeleteResourceAsync(string id, string apiVersion)
            => SendAsync(HttpMethod.Delete, id + "?api-version=" + apiVersion, wait: true, timeout: TimeSpan.FromMinutes(10), allow404: true);

        /// <summary>Trước khi xóa máy để dựng lại: đặt card mạng, ổ OS (nếu giữ) và ổ dữ liệu thành "Detach" để không bị xóa theo.</summary>
        public Task DetachOnDeleteAsync(VmInfo vm, bool keepOsDisk)
        {
            var p = vm.Raw["properties"]!;
            var nics = new JsonArray();
            var src = p["networkProfile"]?["networkInterfaces"]?.AsArray() ?? new JsonArray();
            for (int i = 0; i < src.Count; i++)
                nics.Add(new JsonObject
                {
                    ["id"] = (string)src[i]!["id"]!,
                    ["properties"] = new JsonObject { ["primary"] = (bool?)src[i]!["properties"]?["primary"] ?? i == 0, ["deleteOption"] = "Detach" }
                });
            var data = new JsonArray();
            foreach (var d in p["storageProfile"]?["dataDisks"]?.AsArray() ?? new JsonArray())
                data.Add(new JsonObject
                {
                    ["lun"] = (int)d!["lun"]!,
                    ["createOption"] = "Attach",
                    ["managedDisk"] = new JsonObject { ["id"] = (string?)d["managedDisk"]?["id"] },
                    ["deleteOption"] = "Detach"
                });
            var body = new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["networkProfile"] = new JsonObject { ["networkInterfaces"] = nics },
                    ["storageProfile"] = new JsonObject
                    {
                        ["osDisk"] = new JsonObject { ["deleteOption"] = keepOsDisk ? "Detach" : "Delete" },
                        ["dataDisks"] = data
                    }
                }
            };
            return SendAsync(HttpMethod.Patch, VmPath(vm.Name) + $"?api-version={ComputeApi}", body, wait: true);
        }

        /// <summary>
        /// Tạo máy ảo. reuseFrom != null: dựng lại – giữ nguyên card mạng (nên giữ IP riêng), cỡ máy, image, SSH key,
        /// ổ dữ liệu, cấu hình bảo mật của máy cũ.
        /// </summary>
        public async Task CreateVmAsync(string name, string size, string nicId, string adminUser, List<string> sshKeys,
            string cloudInit, Dictionary<string, string> tags, VmInfo? reuseFrom, Action<string>? progress)
        {
            var old = reuseFrom?.Raw["properties"];
            var img = old?["storageProfile"]?["imageReference"];
            var image = img != null && img["publisher"] != null
                ? new JsonObject { ["publisher"] = (string?)img["publisher"], ["offer"] = (string?)img["offer"], ["sku"] = (string?)img["sku"], ["version"] = "latest" }
                : new JsonObject { ["publisher"] = _o.ImagePublisher, ["offer"] = _o.ImageOffer, ["sku"] = _o.ImageSku, ["version"] = "latest" };

            var keys = new JsonArray();
            foreach (var k in sshKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct())
                keys.Add(new JsonObject { ["path"] = $"/home/{adminUser}/.ssh/authorized_keys", ["keyData"] = k.Trim() });

            var dataDisks = new JsonArray();
            foreach (var d in old?["storageProfile"]?["dataDisks"]?.AsArray() ?? new JsonArray())
                dataDisks.Add(new JsonObject
                {
                    ["lun"] = (int)d!["lun"]!,
                    ["createOption"] = "Attach",
                    ["managedDisk"] = new JsonObject { ["id"] = (string?)d["managedDisk"]?["id"] },
                    ["deleteOption"] = "Detach"
                });

            var props = new JsonObject
            {
                ["hardwareProfile"] = new JsonObject { ["vmSize"] = size },
                ["storageProfile"] = new JsonObject
                {
                    ["imageReference"] = image,
                    ["osDisk"] = new JsonObject
                    {
                        ["createOption"] = "FromImage",
                        ["deleteOption"] = "Delete",
                        ["diskSizeGB"] = (int?)old?["storageProfile"]?["osDisk"]?["diskSizeGB"] ?? _o.OsDiskGb,
                        ["managedDisk"] = new JsonObject { ["storageAccountType"] = (string?)old?["storageProfile"]?["osDisk"]?["managedDisk"]?["storageAccountType"] ?? _o.OsDiskType }
                    },
                    ["dataDisks"] = dataDisks
                },
                ["osProfile"] = new JsonObject
                {
                    ["computerName"] = name,
                    ["adminUsername"] = adminUser,
                    ["customData"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(cloudInit)),
                    ["linuxConfiguration"] = new JsonObject
                    {
                        ["disablePasswordAuthentication"] = true,
                        ["ssh"] = new JsonObject { ["publicKeys"] = keys }
                    }
                },
                ["networkProfile"] = new JsonObject
                {
                    ["networkInterfaces"] = new JsonArray { new JsonObject
                    {
                        ["id"] = nicId,
                        ["properties"] = new JsonObject { ["primary"] = true, ["deleteOption"] = reuseFrom == null ? "Delete" : "Detach" }
                    } }
                }
            };
            // giữ cấu hình bảo mật (Trusted Launch), availability set, chẩn đoán khởi động của máy cũ
            foreach (var k in new[] { "securityProfile", "availabilitySet", "diagnosticsProfile" })
                if (old?[k] != null) props[k] = JsonNode.Parse(old[k]!.ToJsonString());

            var vm = new JsonObject { ["location"] = reuseFrom?.Location ?? _loc, ["properties"] = props };
            var t = new JsonObject();
            foreach (var (k, v) in tags) t[k] = v;
            vm["tags"] = t;
            if (reuseFrom?.Raw["zones"] is JsonArray zones) vm["zones"] = JsonNode.Parse(zones.ToJsonString());

            await SendAsync(HttpMethod.Put, VmPath(name) + $"?api-version={ComputeApi}", vm, wait: true, timeout: TimeSpan.FromMinutes(30), progress: progress);
        }

        public Task InstallGpuDriverAsync(string vm, string location, Action<string>? progress)
            => SendAsync(HttpMethod.Put, VmPath(vm) + $"/extensions/NvidiaGpuDriverLinux?api-version={ComputeApi}", new JsonObject
            {
                ["location"] = location,
                ["properties"] = new JsonObject
                {
                    ["publisher"] = "Microsoft.HpcCompute",
                    ["type"] = "NvidiaGpuDriverLinux",
                    ["typeHandlerVersion"] = "1.6",
                    ["autoUpgradeMinorVersion"] = true,
                    ["settings"] = new JsonObject()
                }
            }, wait: true, timeout: TimeSpan.FromMinutes(40), progress: progress);

        // ------------------------------------------------------------------ mạng
        public async Task<string> SubnetIdAsync()
        {
            if (!string.IsNullOrWhiteSpace(_o.SubnetId)) return _o.SubnetId;
            if (_selfVm == "") throw new AzureException(400, "NoSubnet", "Chưa biết subnet: đặt Infra__SubnetId hoặc chạy API trên máy ảo Azure.");
            var self = await GetVmAsync(_selfVm) ?? throw new AzureException(404, "NoSelf", "Không đọc được máy ảo " + _selfVm);
            var nic = await SendAsync(HttpMethod.Get, self.NicIds[0] + $"?api-version={NetworkApi}", wait: false);
            return (string)nic!["properties"]!["ipConfigurations"]![0]!["properties"]!["subnet"]!["id"]!;
        }

        /// <summary>Tạo card mạng chỉ có IP riêng trong VNet (Server 1 SSH tới qua mạng nội bộ).</summary>
        public async Task<(string Id, string PrivateIp)> CreateNicAsync(string name, string subnetId)
        {
            var path = $"/subscriptions/{_sub}/resourceGroups/{_rg}/providers/Microsoft.Network/networkInterfaces/{name}-nic?api-version={NetworkApi}";
            var body = new JsonObject
            {
                ["location"] = _loc,
                ["tags"] = new JsonObject { ["managed-by"] = "netops" },
                ["properties"] = new JsonObject
                {
                    ["ipConfigurations"] = new JsonArray { new JsonObject
                    {
                        ["name"] = "ipconfig1",
                        ["properties"] = new JsonObject { ["subnet"] = new JsonObject { ["id"] = subnetId }, ["privateIPAllocationMethod"] = "Dynamic" }
                    } }
                }
            };
            var j = await SendAsync(HttpMethod.Put, path, body, wait: true);
            var id = (string)j!["id"]!;
            var ip = await PrivateIpAsync(id);
            return (id, ip);
        }

        public async Task<string> PrivateIpAsync(string nicId)
        {
            for (int i = 0; i < 10; i++)
            {
                var n = await SendAsync(HttpMethod.Get, nicId + $"?api-version={NetworkApi}", wait: false);
                var ip = (string?)n?["properties"]?["ipConfigurations"]?[0]?["properties"]?["privateIPAddress"];
                if (!string.IsNullOrEmpty(ip)) return ip;
                await Task.Delay(3000);
            }
            throw new AzureException(500, "NoIp", "Azure chưa cấp IP riêng cho card mạng.");
        }

        /// <summary>Cố định IP riêng của card mạng (Static) để máy dựng lại vẫn giữ đúng địa chỉ cũ.</summary>
        public async Task PinPrivateIpAsync(string nicId)
        {
            var n = await SendAsync(HttpMethod.Get, nicId + $"?api-version={NetworkApi}", wait: false);
            var cfg = n?["properties"]?["ipConfigurations"]?[0]?["properties"];
            if (cfg == null || (string?)cfg["privateIPAllocationMethod"] == "Static") return;
            cfg["privateIPAllocationMethod"] = "Static";
            // PUT lại toàn bộ tài nguyên (bỏ các trường chỉ đọc không gây lỗi)
            await SendAsync(HttpMethod.Put, nicId + $"?api-version={NetworkApi}", n, wait: true);
        }

        public const string NetworkApiVersion = NetworkApi;
        public const string ComputeApiVersion = ComputeApi;
    }
}
