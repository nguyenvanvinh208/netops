using System.Text.Json;
using Microsoft.Extensions.Options;

namespace NetOps.Api.Services
{
    /// <summary>
    /// Kho trạng thái của lớp hạ tầng: chính sách từng server, server do NetOps tạo, "công thức" container,
    /// lịch sử thao tác. Lưu ra file JSON trên volume của Server 1 thay vì PostgreSQL, vì database nằm trên
    /// Server 2 – chính là máy có thể cần được dựng lại. Lớp sửa lỗi không được phụ thuộc vào thứ nó cần sửa.
    /// </summary>
    public class InfraStore
    {
        private const int KeepActions = 500;
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
        private readonly object _lock = new();
        private readonly string _file;
        private readonly ILogger<InfraStore> _log;
        private InfraState _s;

        public InfraStore(IOptions<InfraOptions> o, SshRunner ssh, ILogger<InfraStore> log, IWebHostEnvironment env)
        {
            _log = log;
            var dir = o.Value.DataDir;
            try { Directory.CreateDirectory(dir); }
            catch
            {
                dir = Path.Combine(env.ContentRootPath, "data");       // chạy ngoài Docker (dev)
                Directory.CreateDirectory(dir);
            }
            _file = Path.Combine(dir, "infra.json");
            _s = Load();
            // áp dụng: server do NetOps tạo + ghi đè AzureVm/Role cho server trong cấu hình
            ssh.SetManaged(_s.Managed);
            foreach (var (id, p) in _s.Policies) ssh.Override(id, p.AzureVm, p.Role);
            // thao tác đang chạy dở khi API khởi động lại -> đánh dấu để InfraWorker đối chiếu
            foreach (var a in _s.Actions.Where(a => a.Status == "Running"))
                a.Log.Add($"{DateTime.UtcNow:HH:mm:ss} API khởi động lại khi thao tác đang chạy.");
            Save();
        }

        private InfraState Load()
        {
            try
            {
                if (File.Exists(_file)) return JsonSerializer.Deserialize<InfraState>(File.ReadAllText(_file)) ?? new InfraState();
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Không đọc được {File}, tạo trạng thái mới (bản cũ đổi tên .broken)", _file);
                try { File.Move(_file, _file + ".broken", true); } catch { }
            }
            return new InfraState();
        }

        /// <summary>Ghi nguyên tử: ghi file tạm rồi đổi tên, tránh hỏng file nếu mất điện giữa chừng.</summary>
        private void Save()
        {
            try
            {
                if (_s.Actions.Count > KeepActions) _s.Actions = _s.Actions.OrderByDescending(a => a.Id).Take(KeepActions).ToList();
                var tmp = _file + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_s, Json));
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);  // có biến môi trường của container
                File.Move(tmp, _file, true);
            }
            catch (Exception ex) { _log.LogError(ex, "Không ghi được {File}", _file); }
        }

        private T Locked<T>(Func<InfraState, T> f, bool save)
        {
            lock (_lock)
            {
                var r = f(_s);
                if (save) Save();
                return r;
            }
        }

        // ------------------------------------------------------------------ chính sách
        public ServerPolicy Policy(int serverId) => Locked(s =>
        {
            if (!s.Policies.TryGetValue(serverId, out var p)) { p = new ServerPolicy(); s.Policies[serverId] = p; }
            return Clone(p);
        }, false);

        public void SetPolicy(int serverId, ServerPolicy p) => Locked(s => { s.Policies[serverId] = Clone(p); return 0; }, true);

        // ------------------------------------------------------------------ server do NetOps tạo
        public List<ServerEntry> Managed() => Locked(s => s.Managed.Select(Clone).ToList(), false);
        public int NextServerId() => Locked(s => s.NextServerId++, true);

        public void AddManaged(ServerEntry e) => Locked(s => { s.Managed.RemoveAll(m => m.Id == e.Id); s.Managed.Add(Clone(e)); return 0; }, true);

        public void UpdateManagedHost(int id, string host) => Locked(s =>
        {
            var m = s.Managed.FirstOrDefault(x => x.Id == id);
            if (m != null) m.Host = host;
            return 0;
        }, true);

        public void RemoveServer(int id) => Locked(s =>
        {
            s.Managed.RemoveAll(m => m.Id == id);
            s.Policies.Remove(id);
            s.Specs.Remove(id);
            return 0;
        }, true);

        // ------------------------------------------------------------------ công thức container
        public List<ContainerSpec> Specs(int serverId) => Locked(s => s.Specs.TryGetValue(serverId, out var l) ? l.Select(Clone).ToList() : new List<ContainerSpec>(), false);

        /// <summary>Cập nhật công thức của các container đang có; KHÔNG xóa công thức của container đang vắng mặt (chính là thứ cần cài lại).</summary>
        public void MergeSpecs(int serverId, IEnumerable<ContainerSpec> current) => Locked(s =>
        {
            if (!s.Specs.TryGetValue(serverId, out var list)) { list = new List<ContainerSpec>(); s.Specs[serverId] = list; }
            foreach (var c in current)
            {
                list.RemoveAll(x => x.Name == c.Name);
                list.Add(Clone(c));
            }
            return 0;
        }, true);

        public bool ForgetSpec(int serverId, string name) => Locked(s => s.Specs.TryGetValue(serverId, out var l) && l.RemoveAll(x => x.Name == name) > 0, true);

        // ------------------------------------------------------------------ thao tác
        public InfraAction AddAction(InfraAction a) => Locked(s =>
        {
            a.Id = s.NextActionId++;
            a.CreatedAt = DateTime.UtcNow;
            s.Actions.Add(a);
            return Clone(a);
        }, true);

        public InfraAction? Action(int id) => Locked(s => s.Actions.FirstOrDefault(a => a.Id == id) is { } a ? Clone(a) : null, false);

        public List<InfraAction> Actions(int take = 100, int? serverId = null) => Locked(s =>
            s.Actions.Where(a => serverId == null || a.ServerId == serverId).OrderByDescending(a => a.Id).Take(take).Select(Clone).ToList(), false);

        /// <summary>Sửa 1 thao tác (trạng thái, nhật ký...) rồi lưu; trả về bản sao sau khi sửa.</summary>
        public InfraAction? Update(int id, Action<InfraAction> change) => Locked(s =>
        {
            var a = s.Actions.FirstOrDefault(x => x.Id == id);
            if (a == null) return null;
            change(a);
            return Clone(a);
        }, true);

        public void Log(int id, string line) => Update(id, a => a.Log.Add($"{DateTime.UtcNow:HH:mm:ss} {line}"));

        /// <summary>Server đang có thao tác chạy hoặc chờ duyệt (mỗi server chỉ 1 thao tác cùng lúc).</summary>
        public InfraAction? Pending(int serverId) => Locked(s =>
            s.Actions.Where(a => a.ServerId == serverId && (a.Status == "Running" || a.Status == "AwaitingApproval"))
                     .OrderByDescending(a => a.Id).FirstOrDefault() is { } a ? Clone(a) : null, false);

        public InfraAction? LastDone(int serverId, string kind) => Locked(s =>
            s.Actions.Where(a => a.ServerId == serverId && a.Kind == kind && a.Status == "Success")
                     .OrderByDescending(a => a.Id).FirstOrDefault() is { } a ? Clone(a) : null, false);

        /// <summary>Lần chạy gần nhất đã kết thúc (thành công HOẶC thất bại) – để không thử lại liên tục khi Azure từ chối.</summary>
        public InfraAction? LastFinished(int serverId, string kind) => Locked(s =>
            s.Actions.Where(a => a.ServerId == serverId && a.Kind == kind && (a.Status == "Success" || a.Status == "Failed"))
                     .OrderByDescending(a => a.Id).FirstOrDefault() is { } a ? Clone(a) : null, false);

        public List<InfraAction> Interrupted() => Locked(s => s.Actions.Where(a => a.Status == "Running").Select(Clone).ToList(), false);

        private static T Clone<T>(T x) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(x))!;
    }
}
