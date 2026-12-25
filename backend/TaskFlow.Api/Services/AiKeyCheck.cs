using System.Net.Http.Headers;
using Microsoft.Extensions.Options;

namespace TaskFlow.Api.Services;

/// <summary>Trạng thái AI hiện tại, để /api/ai/status và app desktop biết AI đã sẵn sàng chưa.</summary>
public sealed class AiRuntimeState
{
    public const string NoKey = "Máy chủ chưa có API key cho AI. Xem mục AI trong desktop/README.md.";

    private volatile string _state = "starting";
    private volatile string _detail = "Đang kiểm tra AI…";

    /// <summary>starting | ready | unavailable</summary>
    public string State => _state;
    public string Detail => _detail;

    public void Set(string state, string detail)
    {
        _state = state;
        _detail = detail;
    }
}

/// <summary>
/// Khi backend khởi động: thử API key bằng lời gọi xem danh sách model (không gửi dữ liệu của người dùng),
/// để biết ngay key thiếu hay sai thay vì đợi người dùng hỏi mới lỗi.
/// </summary>
public sealed class AiKeyCheck(
    IOptions<AiOptions> options, IHttpClientFactory httpFactory, AiRuntimeState state, ILogger<AiKeyCheck> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var opt = options.Value;
        if (string.IsNullOrWhiteSpace(opt.ApiKey))
        {
            state.Set("unavailable", AiRuntimeState.NoKey);
            log.LogWarning("{Detail}", state.Detail);
            return;
        }
        // Mạng chập chờn lúc khởi động thì thử lại; key sai thì báo luôn
        for (var wait = 5; !ct.IsCancellationRequested; wait = Math.Min(wait * 2, 300))
        {
            try
            {
                using var http = httpFactory.CreateClient();
                http.Timeout = TimeSpan.FromSeconds(15);
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{opt.BaseUrl.TrimEnd('/')}/models");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", opt.ApiKey);
                using var res = await http.SendAsync(req, ct);
                if (res.IsSuccessStatusCode)
                {
                    state.Set("ready", $"AI sẵn sàng ({opt.Model}).");
                    log.LogInformation("AI sẵn sàng: {Model}", opt.Model);
                    return;
                }
                state.Set("unavailable", AiClient.FailureFor((int)res.StatusCode, await res.Content.ReadAsStringAsync(ct)).Message);
                log.LogWarning("Kiểm tra AI: {Detail}", state.Detail);
                if ((int)res.StatusCode is >= 400 and < 429) return;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (ct.IsCancellationRequested) return;
                state.Set("unavailable", "Không kết nối được dịch vụ AI. Kiểm tra mạng của máy chủ.");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(wait), ct); }
            catch (OperationCanceledException) { return; }
        }
    }
}
