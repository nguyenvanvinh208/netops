namespace NetOps.Api.Services
{
    /// <summary>
    /// Bộ nhớ chung giữ số liệu đo mới nhất của mọi server (do MonitorWorker cập nhật mỗi chu kỳ).
    /// API đọc từ đây nên không phải SSH lại mỗi lần app gọi.
    /// </summary>
    public class MonitorState
    {
        private readonly object _lock = new();
        private List<ServerSnapshot> _snaps = new();
        public DateTime UpdatedAt { get; private set; } = DateTime.MinValue;

        public void Set(List<ServerSnapshot> snaps)
        {
            lock (_lock) { _snaps = snaps; UpdatedAt = DateTime.UtcNow; }
        }

        public List<ServerSnapshot> All() { lock (_lock) return _snaps.ToList(); }

        public bool IsFresh(int maxAgeSeconds) => (DateTime.UtcNow - UpdatedAt).TotalSeconds <= maxAgeSeconds && _snaps.Count > 0;

        public ServerSnapshot? Get(int serverId) { lock (_lock) return _snaps.FirstOrDefault(s => s.Id == serverId); }

        public ContainerInfo? Container(int serverId, string name)
            => Get(serverId)?.Containers.FirstOrDefault(c => c.Name == name);

        /// <summary>Sau khi start/stop: sửa tạm trạng thái trong bộ nhớ để app thấy ngay, chu kỳ sau sẽ đo lại thật.</summary>
        public void Patch(int serverId, string name, bool running)
        {
            lock (_lock)
            {
                var s = _snaps.FirstOrDefault(x => x.Id == serverId);
                if (s == null) return;
                var i = s.Containers.FindIndex(c => c.Name == name);
                if (i < 0) return;
                var c = s.Containers[i];
                s.Containers[i] = c with { Status = running ? "Running" : "Stopped", Cpu = running ? c.Cpu : 0, Mem = running ? c.Mem : 0 };
            }
        }
    }
}
