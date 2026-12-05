using Microsoft.Extensions.Options;

namespace NetOps.Api.Services
{
    /// <summary>appsettings "Telegram" – dùng chung bot với watchdog trên Server 3.</summary>
    public class TelegramOptions
    {
        public string BotToken { get; set; } = "";
        public string ChatId { get; set; } = "";
        /// <summary>critical = chỉ gửi cảnh báo nghiêm trọng; all = gửi mọi cảnh báo.</summary>
        public string MinSeverity { get; set; } = "critical";
    }

    /// <summary>
    /// Kênh dự phòng cho cảnh báo nghiêm trọng và sự kiện hạ tầng: tới được điện thoại kể cả khi app NetOps đang tắt.
    /// Gửi không chặn luồng chính; lỗi mạng chỉ ghi log.
    /// </summary>
    public class TelegramNotifier
    {
        private readonly TelegramOptions _o;
        private readonly IHttpClientFactory _http;
        private readonly ILogger<TelegramNotifier> _log;

        public TelegramNotifier(IOptions<TelegramOptions> o, IHttpClientFactory http, ILogger<TelegramNotifier> log)
        {
            _o = o.Value; _http = http; _log = log;
        }

        public bool Enabled => !string.IsNullOrWhiteSpace(_o.BotToken) && !string.IsNullOrWhiteSpace(_o.ChatId);
        public bool Wants(string severity) => _o.MinSeverity == "all" || severity == "critical";

        public void Send(string text)
        {
            if (!Enabled) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var c = _http.CreateClient("telegram");
                    c.Timeout = TimeSpan.FromSeconds(15);
                    var res = await c.PostAsync($"https://api.telegram.org/bot{_o.BotToken}/sendMessage", new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["chat_id"] = _o.ChatId,
                        ["text"] = text.Length > 3900 ? text[..3900] : text,
                        ["disable_web_page_preview"] = "true"
                    }));
                    if (!res.IsSuccessStatusCode) _log.LogWarning("Telegram trả {Code}", (int)res.StatusCode);
                }
                catch (Exception ex) { _log.LogWarning("Gửi Telegram lỗi: {Msg}", ex.Message); }
            });
        }
    }
}
