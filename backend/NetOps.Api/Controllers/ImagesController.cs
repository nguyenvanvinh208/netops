using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ImagesController : ControllerBase
    {
        private readonly RegistryService _registry;
        private readonly IMemoryCache _cache;

        public ImagesController(RegistryService registry, IMemoryCache cache) { _registry = registry; _cache = cache; }

        // GET api/Images?refresh=true  -> image trong Azure Container Registry (hoặc trên server nếu chưa cấu hình ACR)
        [HttpGet]
        public async Task<IActionResult> List([FromQuery] bool refresh = false)
        {
            if (refresh) _cache.Remove("images");
            var data = await _cache.GetOrCreateAsync("images", async e =>
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
                var (items, source, error) = await _registry.ListAsync();
                long total = items.GroupBy(i => i.Digest).Sum(g => g.First().SizeBytes);
                return new
                {
                    source,                                    // "acr" | "servers"
                    registry = source == "acr" ? _registry.LoginServer : "local docker",
                    online = error == null,
                    error,
                    count = items.Count,
                    totalSize = RegistryService.Human(total),
                    syncedAt = DateTime.UtcNow,
                    items = items.Select(i => new
                    {
                        repository = i.Repository,
                        tag = i.Tag,
                        fullName = i.FullName,
                        digest = i.Digest,
                        sizeBytes = i.SizeBytes,
                        size = i.Size,
                        pushedAt = i.PushedAt,
                        source = i.Source
                    })
                };
            });
            return Ok(data);
        }
    }
}
