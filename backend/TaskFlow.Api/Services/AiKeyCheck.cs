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
/// Khi backend khởi động: hỏi thử AI một câu ngắn (không có dữ liệu của người dùng), để biết ngay key thiếu, sai
/// hay hết lượt. Xem danh sách model thì không đủ: Google trả lời được cả khi dự án không được phép gọi AI.
/// Chưa được thì thử lại dần, nên sửa xong tài khoản là tự chạy; đổi key thì phải khởi động lại backend.
/// </summary>
public sealed class AiKeyCheck(
    IOptions<AiOptions> options, IServiceScopeFactory scopes, AiRuntimeState state, ILogger<AiKeyCheck> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.Value.ApiKey))
        {
            state.Set("unavailable", AiRuntimeState.NoKey);
            log.LogWarning("{Detail}", state.Detail);
            return;
        }
        try
        {
            for (var wait = 10; ; wait = Math.Min(wait * 2, 300))
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    using (AiClient.AsBackground())
                        await scope.ServiceProvider.GetRequiredService<AiClient>().ChatTextAsync("Trả lời một từ.", "Chào", 10, ct);
                    state.Set("ready", $"AI sẵn sàng ({options.Value.Model}).");
                    log.LogInformation("{Detail}", state.Detail);
                    return;
                }
                catch (Exception ex) when (ex is AiException or HttpRequestException or IOException)
                {
                    state.Set("unavailable", ex is AiException ? ex.Message : "Mất kết nối tới dịch vụ AI.");
                    log.LogWarning("Kiểm tra AI: {Detail}", state.Detail);
                }
                await Task.Delay(TimeSpan.FromSeconds(wait), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }
}
