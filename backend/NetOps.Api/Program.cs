using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.IdentityModel.Tokens;
using NetOps.Api.Data;
using NetOps.Api.Hubs;
using NetOps.Api.Models;
using NetOps.Api.Services;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// 1. THÊM DỊCH VỤ VÀO ĐÂY
builder.Services.AddControllers(); // Nhận diện các Controller
builder.Services.AddOpenApi();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(); // Đăng ký dịch vụ tạo Swagger
builder.Services.AddHttpClient();
builder.Services.AddSignalR();    // realtime: metrics, alerts, healing, backup, live logs

// CORS: Web Admin chạy trên web server riêng (Nginx - Server 3, domain khác) nên phải cho phép domain đó gọi API.
// Cấu hình Cors__AllowedOrigins = "https://netops-admin.koreacentral.cloudapp.azure.com" (nhiều domain cách nhau bằng dấu phẩy)
var corsOrigins = (builder.Configuration["Cors:AllowedOrigins"] ?? "")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
builder.Services.AddCors(o => o.AddPolicy("WebAdmin", p => p
    .WithOrigins(corsOrigins)
    .AllowAnyHeader()
    .WithMethods("GET", "POST", "PUT", "DELETE")));

// Cấu hình kết nối PostgreSQL
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection"))
           // migration viết tay: bỏ qua cảnh báo "model khác snapshot" để Migrate() không dừng app
           .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning)));

// Cấu hình
builder.Services.AddMemoryCache();
builder.Services.Configure<MonitoringOptions>(builder.Configuration.GetSection("Monitoring"));
builder.Services.Configure<HealingOptions>(builder.Configuration.GetSection("Healing"));
builder.Services.Configure<BackupOptions>(builder.Configuration.GetSection("Backup"));
builder.Services.Configure<RegistryOptions>(builder.Configuration.GetSection("Registry"));
builder.Services.Configure<InfraOptions>(builder.Configuration.GetSection("Infra"));
// Binder của .NET NỐI mảng trong appsettings vào mảng mặc định -> thang cỡ máy bị lặp 2 lần. Bỏ trùng, giữ thứ tự.
builder.Services.PostConfigure<HealingOptions>(o => { if (o.BackoffSeconds.Length == 0) o.BackoffSeconds = new[] { 0, 30, 120 }; });
builder.Services.PostConfigure<InfraOptions>(o =>
    o.SizeLadder = o.SizeLadder.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
builder.Services.Configure<TelegramOptions>(builder.Configuration.GetSection("Telegram"));

// Giám sát + điều khiển server qua SSH
builder.Services.AddSingleton<SshRunner>();
builder.Services.AddSingleton<ServerMonitor>();
builder.Services.AddSingleton<DockerManager>();
builder.Services.AddSingleton<MonitorState>();
builder.Services.AddSingleton<AlertEngine>();
builder.Services.AddSingleton<HealingService>();
builder.Services.AddSingleton<RegistryService>();
builder.Services.AddSingleton<BackupService>();
builder.Services.AddSingleton<BackupQueue>();
builder.Services.AddSingleton<Notifier>();
builder.Services.AddSingleton<LogStreamManager>();
builder.Services.AddScoped<TerminalService>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddSingleton<TelegramNotifier>();

// Lớp hạ tầng: điều khiển máy ảo Azure (bật lại, redeploy, đổi cỡ, GPU, dựng lại, tạo/xóa server)
builder.Services.AddSingleton<InfraStore>();
builder.Services.AddSingleton<AzureClient>();
builder.Services.AddSingleton<InfraService>();

// Tiến trình chạy nền
builder.Services.AddHostedService<MonitorWorker>();   // đo server -> cảnh báo -> auto-healing -> realtime
builder.Services.AddHostedService<BackupWorker>();    // hàng đợi backup/restore + lịch backup
builder.Services.AddHostedService<InfraWorker>();     // máy chết -> bật lại/redeploy/dựng lại; container mất -> cài lại; nâng cấp

// Gửi email OTP (Gmail SMTP) + tạo/kiểm tra mã xác minh
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
builder.Services.AddScoped<IEmailSender, EmailSender>();
builder.Services.AddScoped<AuthCodeService>();

// CẤU HÌNH JWT AUTHENTICATION (BẮT BUỘC ĐỂ DÙNG [Authorize])
builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = builder.Configuration["JwtSettings:Issuer"],
        ValidAudience = builder.Configuration["JwtSettings:Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration["JwtSettings:Secret"]!))
    };
    // WebSocket không gửi được header Authorization -> SignalR gửi JWT qua ?access_token=
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = ctx =>
        {
            var token = ctx.Request.Query["access_token"];
            if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                ctx.Token = token;
            return Task.CompletedTask;
        }
    };
});

// 2. CHỐT CẤU HÌNH VÀ BUILD APP
var app = builder.Build();

// Tự áp migration khi khởi động (DB mới trên server sẽ tự có bảng) + tạo Admin đầu tiên nếu DB trống
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();

    var seedEmail = (app.Configuration["Seed:AdminEmail"] ?? "").Trim().ToLowerInvariant();
    var seedPass = app.Configuration["Seed:AdminPassword"] ?? "";
    if (seedEmail.Length > 0 && seedPass.Length >= 8 && !db.Users.Any())
    {
        db.Users.Add(new User
        {
            Email = seedEmail,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(seedPass),
            Role = "Admin",
            DisplayName = "Admin",
            CreatedAt = DateTime.UtcNow
        });
        db.SaveChanges();
        app.Logger.LogWarning("Đã tạo tài khoản Admin đầu tiên: {Email}", seedEmail);
    }
}

// 3. CẤU HÌNH HTTP PIPELINE
// Swagger chỉ bật khi phát triển (production không lộ danh sách API)
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "NetOps API V1");
        c.RoutePrefix = string.Empty; // Swagger ở trang chủ (http://localhost:5146/)
    });
    app.MapOpenApi();
}

// Endpoint kiểm tra sống (deploy.sh dùng)
app.MapGet("/health", () => Results.Ok("ok"));

// Kiểm tra sâu cho watchdog bên ngoài (Server 3): database còn kết nối được và vòng giám sát còn chạy.
// Trả 503 nếu có thành phần hỏng -> watchdog biết "API sống nhưng không làm việc được".
// Không cần đăng nhập, chỉ trả trạng thái (không lộ dữ liệu).
app.MapGet("/health/ready", async (AppDbContext db, MonitorState state, Microsoft.Extensions.Options.IOptions<HealingOptions> o) =>
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    bool dbOk;
    try { dbOk = await db.Database.CanConnectAsync(); } catch { dbOk = false; }
    var dbMs = sw.ElapsedMilliseconds;
    var maxAge = Math.Max(60, o.Value.IntervalSeconds * 4);            // cho phép trễ ~4 chu kỳ giám sát
    var ageSec = state.UpdatedAt == DateTime.MinValue ? (double?)null : Math.Round((DateTime.UtcNow - state.UpdatedAt).TotalSeconds);
    var monitorOk = ageSec != null && ageSec <= maxAge;
    var body = new
    {
        status = dbOk && monitorOk ? "ok" : "degraded",
        database = new { ok = dbOk, latencyMs = dbMs },
        monitor = new { ok = monitorOk, lastRunSecondsAgo = ageSec, maxAgeSeconds = maxAge },
        serversOnline = state.All().Count(s => s.Online),
        serversTotal = state.All().Count,
        time = DateTime.UtcNow
    };
    return dbOk && monitorOk ? Results.Ok(body) : Results.Json(body, statusCode: 503);
});


// HTTPS do Caddy xử lý ở phía trước, nên không redirect trong app

// KÍCH HOẠT XÁC THỰC VÀ PHÂN QUYỀN (Rất quan trọng: Phải đặt trước UseAuthorization và MapControllers)
app.UseCors("WebAdmin");   // phải đặt trước Authentication
app.UseAuthentication();
app.UseAuthorization();

// Map các Controller + kênh realtime
app.MapControllers();
app.MapHub<NetOpsHub>("/hubs/netops");

// 4. LỆNH CHẠY KHỞI ĐỘNG SERVER
app.Run();
