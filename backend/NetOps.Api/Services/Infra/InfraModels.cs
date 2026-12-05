namespace NetOps.Api.Services
{
    /// <summary>Cấu hình lớp hạ tầng (appsettings: "Infra"). Mọi giá trị đều có mặc định hợp lý.</summary>
    public class InfraOptions
    {
        public bool Enabled { get; set; } = true;
        /// <summary>Thư mục lưu trạng thái hạ tầng (volume Docker trên Server 1, KHÔNG nằm trong DB ở Server 2).</summary>
        public string DataDir { get; set; } = "/app/data";

        // ---- Azure: để trống ClientId => dùng Managed Identity của máy ảo chạy API (khuyến nghị, không cần lưu bí mật)
        public string TenantId { get; set; } = "";
        public string ClientId { get; set; } = "";
        public string ClientSecret { get; set; } = "";
        /// <summary>Để trống => tự đọc từ Azure Instance Metadata của máy đang chạy API.</summary>
        public string SubscriptionId { get; set; } = "";
        public string ResourceGroup { get; set; } = "";
        public string Location { get; set; } = "";
        /// <summary>Subnet cho máy ảo mới. Để trống => dùng subnet của máy đang chạy API.</summary>
        public string SubnetId { get; set; } = "";
        public string AdminUser { get; set; } = "azureuser";

        // ---- cỡ máy: thang nâng cấp (từ nhỏ đến lớn) và máy GPU
        // Dòng B-series v2 (AMD), cùng dòng với máy đang dùng: B2ats 2 vCPU/1 GB → B2als 2/4 → B2as 2/8 → B4als 4/8 → B4as 4/16.
        // Đổi trong cùng một dòng thường làm được tại chỗ (chỉ khởi động lại), không phải tắt hẳn máy.
        public string[] SizeLadder { get; set; } = { "Standard_B2ats_v2", "Standard_B2als_v2", "Standard_B2as_v2", "Standard_B4als_v2", "Standard_B4as_v2" };
        public string GpuSize { get; set; } = "Standard_NC4as_T4_v3";

        // ---- image cho máy mới (máy dựng lại thì dùng lại image của máy cũ)
        public string ImagePublisher { get; set; } = "Canonical";
        public string ImageOffer { get; set; } = "0001-com-ubuntu-server-jammy";
        public string ImageSku { get; set; } = "22_04-lts-gen2";
        public string OsDiskType { get; set; } = "StandardSSD_LRS";
        public int OsDiskGb { get; set; } = 30;
        /// <summary>Giữ lại ổ OS cũ khi dựng lại (để điều tra nguyên nhân). Tắt để tiết kiệm chi phí.</summary>
        public bool KeepOldDiskOnRebuild { get; set; } = true;

        // ---- leo thang khi máy mất kết nối
        public int OfflineMinutesBeforeRestart { get; set; } = 3;
        public int MinutesBeforeRedeploy { get; set; } = 8;
        public int MinutesBeforeRebuild { get; set; } = 20;

        // ---- tự nâng cấp
        public double ScaleCpuP95 { get; set; } = 85;
        public double ScaleRamAvg { get; set; } = 90;
        public int ScaleWindowMinutes { get; set; } = 15;
        public int ScaleCooldownMinutes { get; set; } = 60;

        // ---- ứng dụng
        public int SpecCaptureMinutes { get; set; } = 10;
        public int MissingGraceMinutes { get; set; } = 2;
        public string PostgresImage { get; set; } = "postgres:16";
        public string SqlServerImage { get; set; } = "mcr.microsoft.com/mssql/server:2022-latest";
    }

    /// <summary>Chính sách tự động cho từng server (sửa được từ app / Web Admin).</summary>
    public class ServerPolicy
    {
        public string? AzureVm { get; set; }               // ghi đè cho server trong cấu hình
        public string? Role { get; set; }
        public bool AutoRestart { get; set; } = true;       // mất kết nối -> Start/Restart -> Redeploy
        public bool AutoRebuild { get; set; } = false;      // vẫn chết -> dựng lại máy (mặc định tắt)
        public bool RebuildApproval { get; set; } = true;   // dựng lại phải được Admin duyệt
        public string ScaleMode { get; set; } = "Suggest";  // Off | Suggest (chờ duyệt) | Auto
        public string MaxSize { get; set; } = "Standard_B4als_v2";
        public bool AutoReinstall { get; set; } = true;     // container bị xóa mất -> tự cài lại
        public DateTime UpdatedAt { get; set; }
        public string? UpdatedBy { get; set; }
    }

    /// <summary>"Công thức" dựng lại 1 container, chụp từ docker inspect khi container còn chạy tốt.</summary>
    public class ContainerSpec
    {
        public string Name { get; set; } = "";
        public string Image { get; set; } = "";
        public string RunCmd { get; set; } = "";          // docker run ... dựng từ inspect
        public string? ComposeCmd { get; set; }           // nếu container do docker compose tạo
        public string? ComposeFile { get; set; }
        public bool NeedsGpu { get; set; }
        public string Ports { get; set; } = "";
        public string Volumes { get; set; } = "";
        public DateTime CapturedAt { get; set; }
    }

    /// <summary>Một thao tác hạ tầng (tự động hoặc do người dùng), có nhật ký từng bước.</summary>
    public class InfraAction
    {
        public int Id { get; set; }
        public int ServerId { get; set; }
        public string ServerName { get; set; } = "";
        /// <summary>start | restart | redeploy | deallocate | resize | rebuild | gpu | reinstall | create | delete</summary>
        public string Kind { get; set; } = "";
        public string Trigger { get; set; } = "manual";     // manual | auto
        /// <summary>AwaitingApproval | Running | Success | Failed | Rejected</summary>
        public string Status { get; set; } = "Running";
        public string Title { get; set; } = "";
        public string Reason { get; set; } = "";
        public string? FromSize { get; set; }
        public string? ToSize { get; set; }
        public string? Param { get; set; }                 // vd tên container cần cài lại, role khi tạo server
        public string? RequestedBy { get; set; }
        public string? ApprovedBy { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
        public List<string> Log { get; set; } = new();
        public bool Done => Status is "Success" or "Failed" or "Rejected";
    }

    /// <summary>Toàn bộ trạng thái lưu xuống file infra.json.</summary>
    public class InfraState
    {
        public int NextServerId { get; set; } = 100;
        public int NextActionId { get; set; } = 1;
        public Dictionary<int, ServerPolicy> Policies { get; set; } = new();
        public List<ServerEntry> Managed { get; set; } = new();
        public Dictionary<int, List<ContainerSpec>> Specs { get; set; } = new();
        public List<InfraAction> Actions { get; set; } = new();
    }
}
