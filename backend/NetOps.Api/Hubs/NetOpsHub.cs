using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using NetOps.Api.Services;

namespace NetOps.Api.Hubs
{
    /// <summary>
    /// Kênh realtime (WebSocket) giữa backend và app.
    /// Server -> app: "metrics", "alert", "healing", "backup", "container", "log".
    /// App -> server: StartLogs / StopLogs (xem log trực tiếp), RunCommand (lệnh trong danh sách cho phép).
    /// </summary>
    [Authorize]
    public class NetOpsHub : Hub
    {
        private readonly LogStreamManager _logs;
        private readonly TerminalService _terminal;

        public NetOpsHub(LogStreamManager logs, TerminalService terminal)
        {
            _logs = logs;
            _terminal = terminal;
        }

        /// <summary>Bắt đầu "docker logs -f" cho 1 container; mỗi dòng gửi về bằng sự kiện "log".</summary>
        public Task<bool> StartLogs(int serverId, string name, int tail = 100)
            => Task.FromResult(_logs.Start(Context.ConnectionId, serverId, name, tail));

        public Task StopLogs()
        {
            _logs.Stop(Context.ConnectionId);
            return Task.CompletedTask;
        }

        /// <summary>Chạy 1 lệnh trong danh sách cho phép (không phải shell tự do) và trả về các dòng kết quả.</summary>
        public async Task<List<string>> RunCommand(int serverId, string name, string command)
        {
            var user = Context.User;
            bool canRun = user != null && (user.IsInRole("Admin") || user.IsInRole("Operator"));
            if (!canRun) return new List<string> { "permission denied: role Viewer chỉ được xem" };
            return await _terminal.RunAsync(serverId, name, command, user);
        }

        public override Task OnDisconnectedAsync(Exception? exception)
        {
            _logs.Stop(Context.ConnectionId);
            return base.OnDisconnectedAsync(exception);
        }
    }

    /// <summary>Gửi sự kiện realtime từ bất kỳ đâu trong backend (worker, controller).</summary>
    public class Notifier
    {
        private readonly IHubContext<NetOpsHub> _hub;
        public Notifier(IHubContext<NetOpsHub> hub) { _hub = hub; }

        public Task Send(string evt, object payload) => _hub.Clients.All.SendAsync(evt, payload);
        public Task SendTo(string connectionId, string evt, object payload) => _hub.Clients.Client(connectionId).SendAsync(evt, payload);
    }

    /// <summary>Quản lý các luồng "docker logs -f" đang mở, mỗi kết nối app tối đa 1 luồng.</summary>
    public class LogStreamManager
    {
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _streams = new();
        private readonly SshRunner _ssh;
        private readonly Notifier _notify;

        public LogStreamManager(SshRunner ssh, Notifier notify) { _ssh = ssh; _notify = notify; }

        public bool Start(string connectionId, int serverId, string name, int tail)
        {
            if (!_ssh.IsValidServer(serverId) || !DockerManager.IsValidName(name)) return false;
            Stop(connectionId);
            var cts = new CancellationTokenSource(TimeSpan.FromMinutes(30));   // tự đóng sau 30 phút
            _streams[connectionId] = cts;
            tail = Math.Clamp(tail, 0, 500);
            _ = _ssh.StreamAsync(serverId, $"docker logs -f --tail {tail} --timestamps {name}",
                line => _notify.SendTo(connectionId, "log", new { serverId, name, line }), cts.Token)
                .ContinueWith(_ => _notify.SendTo(connectionId, "log", new { serverId, name, line = "[netops] log stream closed", end = true }));
            return true;
        }

        public void Stop(string connectionId)
        {
            if (_streams.TryRemove(connectionId, out var cts))
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
            }
        }
    }
}
