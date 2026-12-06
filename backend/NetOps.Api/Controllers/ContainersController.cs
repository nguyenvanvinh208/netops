using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using NetOps.Api.Data;
using NetOps.Api.Hubs;
using NetOps.Api.Models;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    public class DeployDto
    {
        public int ServerId { get; set; } = 1;
        public string Name { get; set; } = "";
        public string Image { get; set; } = "";
        public List<string> Ports { get; set; } = new();          // ["8888:80"]
        public string RestartPolicy { get; set; } = "unless-stopped";
        public bool AutoHeal { get; set; } = true;
        public bool ReplaceExisting { get; set; } = false;        // trùng tên thì xóa container cũ rồi tạo lại
    }

    public class PolicyDto { public bool AutoHeal { get; set; } }

    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ContainersController : ControllerBase
    {
        private readonly DockerManager _docker;
        private readonly MonitorState _state;
        private readonly ServerMonitor _monitor;
        private readonly AppDbContext _db;
        private readonly AuditService _audit;
        private readonly Notifier _notify;
        private readonly IMemoryCache _cache;
        private readonly SshRunner _ssh;
        private readonly InfraStore _infra;

        public ContainersController(DockerManager docker, MonitorState state, ServerMonitor monitor, AppDbContext db,
            AuditService audit, Notifier notify, IMemoryCache cache, SshRunner ssh, InfraStore infra)
        {
            _docker = docker; _state = state; _monitor = monitor; _db = db;
            _audit = audit; _notify = notify; _cache = cache; _ssh = ssh; _infra = infra;
        }

        private async Task EnsureState()
        {
            if (_state.IsFresh(120)) return;
            _state.Set(await _monitor.CollectAllAsync());
        }

        // GET api/Containers?serverId=1  -> danh sách container (mọi server hoặc 1 server)
        [HttpGet]
        public async Task<IActionResult> List([FromQuery] int? serverId)
        {
            await EnsureState();
            var policies = await _db.ContainerPolicies.ToListAsync();
            var list = _state.All()
                .Where(s => serverId == null || s.Id == serverId)
                .SelectMany(s => s.Containers.Select(c =>
                {
                    var p = policies.FirstOrDefault(x => x.ServerId == s.Id && x.Name == c.Name);
                    return new
                    {
                        serverId = s.Id,
                        serverName = s.Name,
                        name = c.Name,
                        image = c.Image,
                        status = c.Status,
                        state = c.State,
                        statusText = c.StatusText,
                        health = c.Health,
                        cpu = Math.Round(c.Cpu, 1),
                        mem = Math.Round(c.Mem, 1),
                        memUsage = c.MemUsage,
                        ports = c.Ports,
                        autoHeal = p?.AutoHeal ?? true,
                        desired = p?.Desired ?? "Running",
                        isProtected = _docker.IsProtected(s.Id, c.Name)
                    };
                }))
                .ToList();
            return Ok(new { updatedAt = _state.UpdatedAt, items = list });
        }

        // GET api/Containers/2/postgres -> chi tiết (docker inspect + số đo mới nhất)
        [HttpGet("{serverId:int}/{name}")]
        public async Task<IActionResult> Detail(int serverId, string name)
        {
            if (!_docker.IsValidServer(serverId)) return NotFound(new { message = "Không có server này." });
            if (!DockerManager.IsValidName(name)) return BadRequest(new { message = "Tên container không hợp lệ." });
            await EnsureState();
            var c = _state.Container(serverId, name);
            var d = await _docker.InspectAsync(serverId, name);
            if (c == null && d == null) return NotFound(new { message = "Không tìm thấy container." });
            var p = await _db.ContainerPolicies.FirstOrDefaultAsync(x => x.ServerId == serverId && x.Name == name);
            var heals = await _db.HealingEvents.CountAsync(h => h.ServerId == serverId && h.Container == name);
            var snap = _state.Get(serverId);

            return Ok(new
            {
                serverId,
                serverName = _ssh.ServerName(serverId),
                name,
                image = d?.Image ?? c?.Image,
                imageId = d?.ImageId,
                restartPolicy = d?.RestartPolicy,
                startedAt = d?.StartedAt,
                createdAt = d?.CreatedAt,
                state = d?.State ?? c?.State,
                exitCode = d?.ExitCode,
                restartCount = d?.RestartCount ?? 0,
                ports = d?.Ports ?? new List<string>(),
                status = c?.Status ?? (d?.State == "running" ? "Running" : "Stopped"),
                statusText = c?.StatusText,
                health = c?.Health ?? "none",
                cpu = Math.Round(c?.Cpu ?? 0, 1),
                mem = Math.Round(c?.Mem ?? 0, 1),
                memUsage = c?.MemUsage ?? "",
                serverRamTotalMb = snap?.RamTotalMb ?? 0,
                autoHeal = p?.AutoHeal ?? true,
                desired = p?.Desired ?? "Running",
                healCount = heals,
                isProtected = _docker.IsProtected(serverId, name)
            });
        }

        // GET api/Containers/2/postgres/logs?tail=200
        [HttpGet("{serverId:int}/{name}/logs")]
        public async Task<IActionResult> Logs(int serverId, string name, [FromQuery] int tail = 200)
        {
            if (!_docker.IsValidServer(serverId)) return NotFound(new { message = "Không có server này." });
            if (!DockerManager.IsValidName(name)) return BadRequest(new { message = "Tên container không hợp lệ." });
            return Ok(new { lines = await _docker.LogsAsync(serverId, name, tail) });
        }

        // POST: api/Containers/{serverId}/{name}/{op}   (op: start | stop | restart)
        // Lưu ý: KHÔNG đặt tên tham số route là {action}/{controller} vì ASP.NET Core dành riêng 2 tên này -> route không khớp, trả 404
        [Authorize(Roles = "Admin,Operator")]
        [HttpPost("{serverId:int}/{name}/{op}")]
        public async Task<IActionResult> Act(int serverId, string name, string op)
        {
            var action = (op ?? "").ToLowerInvariant();
            if (!_docker.IsValidServer(serverId))
                return NotFound(new { message = "Không có server này." });
            if (!DockerManager.Actions.Contains(action))
                return BadRequest(new { message = "Hành động không hợp lệ." });
            if (!DockerManager.IsValidName(name))
                return BadRequest(new { message = "Tên container không hợp lệ." });
            if (_docker.IsProtected(serverId, name))
                return StatusCode(403, new { message = "Container này được bảo vệ, không thể thao tác." });

            // Ghi "trạng thái mong muốn" TRƯỚC khi chạy lệnh: admin Stop thì auto-healing không bật lại
            var p = await _db.ContainerPolicies.FirstOrDefaultAsync(x => x.ServerId == serverId && x.Name == name);
            if (p == null)
            {
                p = new ContainerPolicy { ServerId = serverId, Name = name, AutoHeal = true };
                _db.ContainerPolicies.Add(p);
            }
            p.Desired = action == "stop" ? "Stopped" : "Running";
            p.UpdatedAt = DateTime.UtcNow;
            p.UpdatedBy = User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value ?? "user";
            await _db.SaveChangesAsync();

            var (ok, output) = await _docker.RunAsync(serverId, action, name);
            await _audit.LogAsync(User, "container." + action, $"{serverId}/{name}", ok, output, HttpContext.Connection.RemoteIpAddress?.ToString());

            _cache.Remove("overview"); // để /overview đo lại ngay, không trả bản cache cũ
            if (!ok) return StatusCode(502, new { message = output });
            _state.Patch(serverId, name, action != "stop");
            await _notify.Send("container", new { serverId, name, action, status = action == "stop" ? "Stopped" : "Running" });
            return Ok(new { message = $"{action} {name} thành công." });
        }

        // PUT api/Containers/2/postgres/policy  { autoHeal: false }
        [Authorize(Roles = "Admin,Operator")]
        [HttpPut("{serverId:int}/{name}/policy")]
        public async Task<IActionResult> SetPolicy(int serverId, string name, [FromBody] PolicyDto dto)
        {
            if (!_docker.IsValidServer(serverId) || !DockerManager.IsValidName(name))
                return BadRequest(new { message = "Tham số không hợp lệ." });
            var p = await _db.ContainerPolicies.FirstOrDefaultAsync(x => x.ServerId == serverId && x.Name == name);
            if (p == null)
            {
                p = new ContainerPolicy { ServerId = serverId, Name = name, Desired = "Running" };
                _db.ContainerPolicies.Add(p);
            }
            p.AutoHeal = dto.AutoHeal;
            p.UpdatedAt = DateTime.UtcNow;
            p.UpdatedBy = User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value ?? "user";
            await _db.SaveChangesAsync();
            await _audit.LogAsync(User, "container.policy", $"{serverId}/{name}", true, "autoHeal=" + dto.AutoHeal);
            return Ok(new { message = dto.AutoHeal ? "Đã bật auto-healing." : "Đã tắt auto-healing.", autoHeal = p.AutoHeal });
        }

        // POST api/Containers/deploy -> kéo image và tạo container mới
        [Authorize(Roles = "Admin,Operator")]
        [HttpPost("deploy")]
        public async Task<IActionResult> Deploy([FromBody] DeployDto dto)
        {
            if (!_docker.IsValidServer(dto.ServerId)) return NotFound(new { message = "Không có server này." });
            var name = (dto.Name ?? "").Trim();
            var image = (dto.Image ?? "").Trim().ToLowerInvariant();
            if (!DockerManager.IsValidName(name)) return BadRequest(new { message = "Tên container chỉ gồm chữ, số, - _ . (tối đa 64 ký tự)." });
            if (!DockerManager.IsValidImage(image)) return BadRequest(new { message = "Tên image không hợp lệ." });
            if (dto.Ports.Any(p => !DockerManager.IsValidPort(p.Trim()))) return BadRequest(new { message = "Cổng không hợp lệ, dạng HOST:CONTAINER (vd 8888:80)." });
            if (_docker.IsProtected(dto.ServerId, name)) return StatusCode(403, new { message = "Tên này trùng container được bảo vệ." });

            await EnsureState();
            if (_state.Container(dto.ServerId, name) != null)
            {
                if (!dto.ReplaceExisting) return Conflict(new { message = $"Đã có container tên {name} trên server này." });
                var (rmOk, rmOut) = await _docker.RemoveAsync(dto.ServerId, name);
                if (!rmOk) return StatusCode(502, new { message = "Không xóa được container cũ: " + rmOut });
            }

            var (ok, output) = await _docker.DeployAsync(dto.ServerId, name, image, dto.Ports, dto.RestartPolicy);
            await _audit.LogAsync(User, "container.deploy", $"{dto.ServerId}/{name}", ok, $"{image} ports={string.Join(',', dto.Ports)}");
            if (!ok) return StatusCode(502, new { message = output });

            var p = await _db.ContainerPolicies.FirstOrDefaultAsync(x => x.ServerId == dto.ServerId && x.Name == name);
            if (p == null) { p = new ContainerPolicy { ServerId = dto.ServerId, Name = name }; _db.ContainerPolicies.Add(p); }
            p.AutoHeal = dto.AutoHeal;
            // restart=no (image chạy 1 lần rồi thoát, vd hello-world): dừng là bình thường -> không cảnh báo, không tự bật lại
            p.Desired = dto.RestartPolicy == "no" ? "Stopped" : "Running";
            p.UpdatedAt = DateTime.UtcNow;
            p.UpdatedBy = User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value ?? "user";
            await _db.SaveChangesAsync();

            _cache.Remove("overview");
            _state.Set(await _monitor.CollectAllAsync());
            await _notify.Send("container", new { serverId = dto.ServerId, name, action = "deploy", status = "Running" });
            return Ok(new { message = $"Đã deploy {name} lên {_ssh.ServerName(dto.ServerId)}.", containerId = output.Split('\n').LastOrDefault() });
        }

        // DELETE api/Containers/2/web-api-canary -> xóa container (chỉ Admin)
        [Authorize(Roles = "Admin")]
        [HttpDelete("{serverId:int}/{name}")]
        public async Task<IActionResult> Remove(int serverId, string name)
        {
            if (!_docker.IsValidServer(serverId) || !DockerManager.IsValidName(name))
                return BadRequest(new { message = "Tham số không hợp lệ." });
            if (_docker.IsProtected(serverId, name)) return StatusCode(403, new { message = "Container này được bảo vệ." });
            var (ok, output) = await _docker.RemoveAsync(serverId, name);
            await _audit.LogAsync(User, "container.remove", $"{serverId}/{name}", ok, output);
            if (!ok) return StatusCode(502, new { message = output });
            var p = await _db.ContainerPolicies.FirstOrDefaultAsync(x => x.ServerId == serverId && x.Name == name);
            if (p != null) { _db.ContainerPolicies.Remove(p); await _db.SaveChangesAsync(); }
            _infra.ForgetSpec(serverId, name);      // xóa chủ động -> lớp hạ tầng không tự cài lại container này
            _cache.Remove("overview");
            return Ok(new { message = $"Đã xóa {name}." });
        }
    }
}
