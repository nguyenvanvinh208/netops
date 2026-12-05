using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    public class InfraPolicyDto
    {
        public string? AzureVm { get; set; }
        public string? Role { get; set; }
        public bool? AutoRestart { get; set; }
        public bool? AutoRebuild { get; set; }
        public bool? RebuildApproval { get; set; }
        public string? ScaleMode { get; set; }
        public string? MaxSize { get; set; }
        public bool? AutoReinstall { get; set; }
    }

    public class InfraActionDto
    {
        public string Kind { get; set; } = "";
        public string? Size { get; set; }
        public string? Container { get; set; }
        public string? Reason { get; set; }
    }

    public class CreateServerDto
    {
        public string Name { get; set; } = "";
        public string Role { get; set; } = "Docker";
        public string Size { get; set; } = "Standard_B1s";
    }

    /// <summary>
    /// Hạ tầng: trạng thái máy ảo Azure, chính sách tự động, thao tác (bật / khởi động lại / redeploy / đổi cỡ / GPU /
    /// cài lại container / dựng lại), duyệt đề xuất, tạo và xóa server.
    /// Xem: Admin + Operator. Bật / khởi động lại / cài lại container: Admin + Operator. Còn lại: Admin.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize(Roles = "Admin,Operator")]
    public class InfraController : ControllerBase
    {
        private static readonly string[] ScaleModes = { "Off", "Suggest", "Auto" };
        private static readonly string[] OperatorKinds = { "start", "restart", "reinstall" };

        private readonly InfraService _infra;
        private readonly InfraStore _store;
        private readonly SshRunner _ssh;
        private readonly MonitorState _state;
        private readonly TelegramNotifier _tg;

        public InfraController(InfraService infra, InfraStore store, SshRunner ssh, MonitorState state, TelegramNotifier tg)
        {
            _infra = infra; _store = store; _ssh = ssh; _state = state; _tg = tg;
        }

        private string Me => User.FindFirstValue(ClaimTypes.Email) ?? "unknown";
        private bool IsAdmin => User.IsInRole("Admin");

        // GET api/Infra/status -> Azure đã kết nối chưa, cấu hình đang dùng
        [HttpGet("status")]
        public async Task<IActionResult> Status()
        {
            var az = _infra.Azure;
            var ready = await az.EnsureReadyAsync();
            var o = _infra.Options;
            return Ok(new
            {
                azure = new
                {
                    ready,
                    error = ready ? null : az.LastError,
                    auth = az.AuthMode,
                    subscription = az.Subscription.Length > 8 ? az.Subscription[..8] + "…" : az.Subscription,
                    resourceGroup = az.ResourceGroup,
                    location = az.Location,
                    selfVm = az.SelfVm
                },
                telegram = _tg.Enabled,
                sizeLadder = o.SizeLadder,
                gpuSize = o.GpuSize,
                rules = new
                {
                    o.OfflineMinutesBeforeRestart, o.MinutesBeforeRedeploy, o.MinutesBeforeRebuild,
                    o.ScaleCpuP95, o.ScaleRamAvg, o.ScaleWindowMinutes, o.ScaleCooldownMinutes, o.MissingGraceMinutes
                }
            });
        }

        // GET api/Infra/servers?refresh=true
        [HttpGet("servers")]
        public async Task<IActionResult> Servers([FromQuery] bool refresh = false)
        {
            var list = new List<object>();
            foreach (var e in _ssh.Servers.ToList())
            {
                var snap = _state.Get(e.Id);
                var (vm, err) = await _infra.VmStateAsync(e.AzureVm, refresh);
                var specs = _store.Specs(e.Id);
                var present = snap?.Containers.Select(c => c.Name).ToHashSet() ?? new HashSet<string>();
                var pending = _store.Pending(e.Id);
                list.Add(new
                {
                    id = e.Id, name = e.Name, host = e.Host, role = e.Role, managed = e.Managed,
                    azureVm = e.AzureVm, self = _infra.IsSelf(e.AzureVm),
                    online = snap?.Online ?? false,
                    cpu = Math.Round(snap?.Cpu ?? 0), ram = Math.Round(snap?.Ram ?? 0), disk = Math.Round(snap?.Disk ?? 0),
                    gpu = snap?.Gpu ?? "",
                    vm = vm == null ? null : new { size = vm.Size, power = vm.PowerState, provisioning = vm.ProvisioningState, location = vm.Location },
                    vmError = err,
                    policy = _store.Policy(e.Id),
                    specs = specs.Count,
                    missing = snap?.Online == true ? specs.Where(s => !present.Contains(s.Name)).Select(s => s.Name).ToList() : new List<string>(),
                    needsGpu = specs.Any(s => s.NeedsGpu),
                    pending = pending == null ? null : InfraService.Dto(pending)
                });
            }
            return Ok(list);
        }

        // PUT api/Infra/servers/2/policy
        [Authorize(Roles = "Admin")]
        [HttpPut("servers/{id:int}/policy")]
        public IActionResult Policy(int id, [FromBody] InfraPolicyDto dto)
        {
            var e = _ssh.Find(id);
            if (e == null) return NotFound(new { message = "Không có server này." });
            var p = _store.Policy(id);
            if (dto.AzureVm != null)
            {
                var name = dto.AzureVm.Trim();
                if (name != "" && !System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$"))
                    return BadRequest(new { message = "Tên máy ảo không hợp lệ." });
                if (e.Managed) return BadRequest(new { message = "Server do NetOps tạo đã gắn sẵn máy ảo." });
                p.AzureVm = name;
            }
            if (dto.Role != null) { if (!InfraService.ValidRole(dto.Role)) return BadRequest(new { message = "Vai trò phải là App, Database, Web hoặc Docker." }); p.Role = dto.Role; }
            if (dto.ScaleMode != null) { if (!ScaleModes.Contains(dto.ScaleMode)) return BadRequest(new { message = "ScaleMode phải là Off, Suggest hoặc Auto." }); p.ScaleMode = dto.ScaleMode; }
            if (dto.MaxSize != null) { if (!_infra.Options.SizeLadder.Contains(dto.MaxSize)) return BadRequest(new { message = "Cỡ tối đa phải nằm trong thang cỡ máy." }); p.MaxSize = dto.MaxSize; }
            if (dto.AutoRestart is bool ar) p.AutoRestart = ar;
            if (dto.AutoRebuild is bool rb) p.AutoRebuild = rb;
            if (dto.RebuildApproval is bool ra) p.RebuildApproval = ra;
            if (dto.AutoReinstall is bool ri) p.AutoReinstall = ri;
            p.UpdatedAt = DateTime.UtcNow; p.UpdatedBy = Me;
            _store.SetPolicy(id, p);
            _ssh.Override(id, p.AzureVm, p.Role);
            return Ok(new { message = "Đã lưu chính sách.", policy = p });
        }

        // POST api/Infra/servers/2/actions { kind: "restart" | "resize", size: "Standard_B2s" | "reinstall", container: "postgres" }
        [HttpPost("servers/{id:int}/actions")]
        public IActionResult Act(int id, [FromBody] InfraActionDto dto)
        {
            if (!IsAdmin && !OperatorKinds.Contains(dto.Kind)) return StatusCode(403, new { message = "Chỉ Admin được thực hiện thao tác này." });
            if (dto.Kind is "create" or "delete") return BadRequest(new { message = "Dùng POST/DELETE api/Infra/servers." });
            var (a, err) = _infra.Request(id, dto.Kind, "manual", string.IsNullOrWhiteSpace(dto.Reason) ? "Thao tác thủ công" : dto.Reason.Trim(),
                toSize: dto.Size, param: dto.Kind == "reinstall" ? (string.IsNullOrWhiteSpace(dto.Container) ? "*" : dto.Container) : null, by: Me);
            if (err != null) return BadRequest(new { message = err });
            return Accepted(new { message = $"Đã bắt đầu: {a!.Title}.", action = InfraService.Dto(a) });
        }

        // GET api/Infra/servers/2/sizes -> cỡ có thể đổi tới (trong thang cho phép)
        [HttpGet("servers/{id:int}/sizes")]
        public async Task<IActionResult> Sizes(int id)
        {
            var e = _ssh.Find(id);
            if (e == null) return NotFound(new { message = "Không có server này." });
            var o = _infra.Options;
            var (vm, err) = await _infra.VmStateAsync(e.AzureVm, true);
            if (vm == null) return BadRequest(new { message = err ?? "Server chưa gắn máy ảo Azure." });
            List<string> inPlace = new();
            try { if (vm.Running) inPlace = await _infra.Azure.ResizeOptionsAsync(e.AzureVm); } catch { }
            return Ok(new
            {
                current = vm.Size,
                sizes = o.SizeLadder.Append(o.GpuSize).Distinct().Select(s => new
                {
                    name = s,
                    current = string.Equals(s, vm.Size, StringComparison.OrdinalIgnoreCase),
                    inPlace = inPlace.Contains(s, StringComparer.OrdinalIgnoreCase),
                    gpu = s == o.GpuSize
                })
            });
        }

        // GET api/Infra/servers/2/specs -> công thức container đã lưu (ẩn biến môi trường)
        [HttpGet("servers/{id:int}/specs")]
        public IActionResult Specs(int id)
        {
            if (_ssh.Find(id) == null) return NotFound(new { message = "Không có server này." });
            var present = _state.Get(id)?.Containers.Select(c => c.Name).ToHashSet() ?? new HashSet<string>();
            return Ok(_store.Specs(id).OrderBy(s => s.Name).Select(s => new
            {
                s.Name, s.Image, s.Ports, s.Volumes, s.NeedsGpu, s.CapturedAt,
                method = s.ComposeCmd != null ? "compose" : "run",
                present = present.Contains(s.Name)
            }));
        }

        // POST api/Infra/servers/2/specs/capture -> chụp lại ngay
        [HttpPost("servers/{id:int}/specs/capture")]
        public async Task<IActionResult> Capture(int id)
        {
            if (_ssh.Find(id) == null) return NotFound(new { message = "Không có server này." });
            var n = await _infra.CaptureSpecsAsync(id);
            return n < 0 ? StatusCode(502, new { message = "Không SSH được vào server." }) : Ok(new { message = $"Đã lưu công thức {n} container." });
        }

        // DELETE api/Infra/servers/2/specs/web -> không tự cài lại container này nữa
        [Authorize(Roles = "Admin")]
        [HttpDelete("servers/{id:int}/specs/{name}")]
        public IActionResult Forget(int id, string name)
            => _store.ForgetSpec(id, name) ? Ok(new { message = $"Sẽ không tự cài lại {name} nữa." }) : NotFound(new { message = "Không có công thức này." });

        // POST api/Infra/servers { name, role, size } -> tạo máy ảo mới + đưa vào giám sát
        [Authorize(Roles = "Admin")]
        [HttpPost("servers")]
        public IActionResult Create([FromBody] CreateServerDto dto)
        {
            var name = (dto.Name ?? "").Trim().ToLowerInvariant();
            if (!InfraService.ValidName(name)) return BadRequest(new { message = "Tên 3–41 ký tự: chữ thường, số, dấu gạch ngang; bắt đầu bằng chữ." });
            if (!InfraService.ValidRole(dto.Role)) return BadRequest(new { message = "Vai trò phải là App, Database, Web hoặc Docker." });
            var o = _infra.Options;
            if (!o.SizeLadder.Contains(dto.Size) && dto.Size != o.GpuSize) return BadRequest(new { message = "Cỡ máy không nằm trong danh sách cho phép." });
            if (_ssh.Servers.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(s.AzureVm, name, StringComparison.OrdinalIgnoreCase)))
                return Conflict(new { message = "Đã có server tên này." });
            var param = JsonSerializer.Serialize(new InfraService.CreateParams(name, dto.Role, dto.Size));
            var (a, err) = _infra.Request(0, "create", "manual", $"Tạo server {name} ({dto.Role}, {dto.Size})", param: param, by: Me);
            if (err != null) return BadRequest(new { message = err });
            return Accepted(new { message = $"Đang tạo {name} (khoảng 3–8 phút).", action = InfraService.Dto(a!) });
        }

        // DELETE api/Infra/servers/105 -> xóa máy ảo do NetOps tạo
        [Authorize(Roles = "Admin")]
        [HttpDelete("servers/{id:int}")]
        public IActionResult Delete(int id)
        {
            var (a, err) = _infra.Request(id, "delete", "manual", "Xóa server", by: Me);
            if (err != null) return BadRequest(new { message = err });
            return Accepted(new { message = "Đang xóa server.", action = InfraService.Dto(a!) });
        }

        // GET api/Infra/actions?take=100&serverId=2
        [HttpGet("actions")]
        public IActionResult Actions([FromQuery] int take = 100, [FromQuery] int? serverId = null)
            => Ok(_store.Actions(Math.Clamp(take, 1, 500), serverId).Select(InfraService.Dto));

        // GET api/Infra/actions/7 -> kèm nhật ký từng bước
        [HttpGet("actions/{id:int}")]
        public IActionResult Action(int id)
        {
            var a = _store.Action(id);
            return a == null ? NotFound(new { message = "Không tìm thấy thao tác." }) : Ok(new { action = InfraService.Dto(a), log = a.Log });
        }

        [Authorize(Roles = "Admin")]
        [HttpPost("actions/{id:int}/approve")]
        public IActionResult Approve(int id)
        {
            var err = _infra.Approve(id, Me);
            return err == null ? Ok(new { message = "Đã duyệt, đang thực hiện." }) : BadRequest(new { message = err });
        }

        [Authorize(Roles = "Admin")]
        [HttpPost("actions/{id:int}/reject")]
        public IActionResult Reject(int id)
        {
            var err = _infra.Reject(id, Me);
            return err == null ? Ok(new { message = "Đã từ chối." }) : BadRequest(new { message = err });
        }
    }
}
