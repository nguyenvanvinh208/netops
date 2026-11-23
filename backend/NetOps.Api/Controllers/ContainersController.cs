using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ContainersController : ControllerBase
    {
        private readonly DockerManager _docker;
        private readonly IMemoryCache _cache;
        private readonly ILogger<ContainersController> _log;

        public ContainersController(DockerManager docker, IMemoryCache cache, ILogger<ContainersController> log)
        {
            _docker = docker; _cache = cache; _log = log;
        }

        // POST: api/Containers/{serverId}/{name}/{action}   (action: start | stop | restart)
        [Authorize(Roles = "Admin,Operator")]
        [HttpPost("{serverId:int}/{name}/{action}")]
        public async Task<IActionResult> Act(int serverId, string name, string action)
        {
            if (!_docker.IsValidServer(serverId))
                return NotFound(new { message = "Không có server này." });
            if (!DockerManager.Actions.Contains(action))
                return BadRequest(new { message = "Hành động không hợp lệ." });
            if (!DockerManager.IsValidName(name))
                return BadRequest(new { message = "Tên container không hợp lệ." });
            if (_docker.IsProtected(serverId, name))
                return StatusCode(403, new { message = "Container này được bảo vệ, không thể thao tác." });

            var (ok, output) = await _docker.RunAsync(serverId, action, name);
            var who = User.FindFirstValue(ClaimTypes.Email);
            _log.LogInformation("AUDIT {User} {Action} {Name} on server {Id} => {Ok}", who, action, name, serverId, ok);

            _cache.Remove("overview"); // để /overview đo lại ngay, không trả bản cache cũ
            if (!ok) return StatusCode(502, new { message = output });
            return Ok(new { message = $"{action} {name} thành công." });
        }
    }
}
