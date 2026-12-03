using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NetOps.Api.Services;

namespace NetOps.Api.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize] // Bắt buộc có token (đã đăng nhập)
    public class HomeController : ControllerBase
    {
        private readonly ServerMonitor _monitor;
        private readonly MonitorState _state;
        private readonly IMemoryCache _cache;
        private readonly HealingOptions _o;

        public HomeController(ServerMonitor monitor, MonitorState state, IMemoryCache cache, IOptions<HealingOptions> o)
        {
            _monitor = monitor;
            _state = state;
            _cache = cache;
            _o = o.Value;
        }

        // GET: api/Home/overview
        // Lấy số liệu mới nhất do MonitorWorker đo sẵn; nếu worker chưa chạy kịp thì tự đo (cache 5 giây).
        [HttpGet("overview")]
        public async Task<IActionResult> GetOverview()
        {
            if (_state.IsFresh(_o.IntervalSeconds * 2 + 10))
                return Ok(OverviewBuilder.Build(_state.All(), _o));

            var data = await _cache.GetOrCreateAsync("overview", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(5);
                var snaps = await _monitor.CollectAllAsync();
                _state.Set(snaps);
                return OverviewBuilder.Build(snaps, _o);
            });
            return Ok(data);
        }
    }
}
