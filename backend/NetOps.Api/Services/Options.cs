namespace NetOps.Api.Services
{
    /// <summary>Ngưỡng cảnh báo + luật auto-healing (appsettings: "Healing").</summary>
    public class HealingOptions
    {
        public bool Enabled { get; set; } = true;
        public int IntervalSeconds { get; set; } = 20;        // chu kỳ vòng lặp giám sát
        public double CpuThreshold { get; set; } = 85;         // % CPU server -> cảnh báo
        public double RamThreshold { get; set; } = 90;
        public double DiskThreshold { get; set; } = 90;
        public int SustainedCycles { get; set; } = 3;          // vượt ngưỡng liên tục N chu kỳ mới tính (tránh báo nhầm khi CPU nhảy 1 lần)
        public double ContainerCpuThreshold { get; set; } = 85; // % CPU container -> healing restart (nếu bật HealOnHighUsage)
        public double ContainerRamThreshold { get; set; } = 90;
        public bool HealOnHighUsage { get; set; } = true;
        public int MaxAttempts { get; set; } = 3;              // thử tối đa N lần trong WindowMinutes
        public int WindowMinutes { get; set; } = 10;
        public int[] BackoffSeconds { get; set; } = Array.Empty<int>();   // trống = mặc định 0/30/120 (xem Program.cs; tránh bị cộng dồn với appsettings)
        public bool DefaultAutoHeal { get; set; } = true;      // container mới phát hiện có bật auto-heal không
        public int SampleEverySeconds { get; set; } = 60;      // lưu mẫu biểu đồ mỗi N giây
        public int KeepMetricDays { get; set; } = 31;
    }

    public class ManagedDatabase
    {
        public string Key { get; set; } = "";                  // postgres | sqlserver
        public string Engine { get; set; } = "postgres";       // postgres | sqlserver
        public string Name { get; set; } = "";                 // tên hiển thị
        public int ServerId { get; set; } = 2;
        public string Container { get; set; } = "";            // tên container trên server
        public string Database { get; set; } = "";
        public string User { get; set; } = "postgres";
        public string Password { get; set; } = "";             // SQL Server: bỏ trống = dùng biến MSSQL_SA_PASSWORD có sẵn trong container
    }

    /// <summary>Backup (appsettings: "Backup").</summary>
    public class BackupOptions
    {
        /// <summary>SAS URL của Blob container, dạng https://acc.blob.core.windows.net/backups?sv=...&sig=... (quyền rcwdl).</summary>
        public string BlobSasUrl { get; set; } = "";
        public string WorkDir { get; set; } = "/tmp/netops-backup";       // thư mục tạm trên server DB
        public string LocalDir { get; set; } = "/var/backups/netops";     // lưu khi chọn Local disk
        public List<ManagedDatabase> Databases { get; set; } = new();
    }

    /// <summary>Azure Container Registry (appsettings: "Registry"). Bỏ trống = đọc image có sẵn trên các server.</summary>
    public class RegistryOptions
    {
        public string LoginServer { get; set; } = "";   // vd netopsprod.azurecr.io
        public string Username { get; set; } = "";      // Admin user của ACR
        public string Password { get; set; } = "";
    }
}
