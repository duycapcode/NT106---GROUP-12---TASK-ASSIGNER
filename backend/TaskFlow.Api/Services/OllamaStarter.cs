using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace TaskFlow.Api.Services;

/// <summary>Trạng thái AI hiện tại, để /api/ai/status và app desktop biết AI đã sẵn sàng chưa.</summary>
public sealed class AiRuntimeState
{
    private volatile string _state = "starting";
    private volatile string _detail = "Đang khởi động AI…";

    /// <summary>starting | pulling | ready | unavailable | external</summary>
    public string State => _state;
    public string Detail => _detail;

    public void Set(string state, string detail)
    {
        _state = state;
        _detail = detail;
    }
}

/// <summary>
/// Bật backend là có AI: nếu Ollama trên máy này chưa chạy thì tự chạy <c>ollama serve</c>,
/// thiếu model thì tự tải (chỉ lần đầu), rồi nạp sẵn model vào RAM.
/// Ollama đã chạy sẵn thì để nguyên. Tắt bằng Ai:AutoStart = false.
/// </summary>
public sealed class OllamaStarter(
    IOptions<AiOptions> options,
    IHttpClientFactory httpFactory,
    AiRuntimeState state,
    ILogger<OllamaStarter> log) : BackgroundService
{
    private readonly AiOptions _opt = options.Value;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!_opt.Provider.Equals("ollama", StringComparison.OrdinalIgnoreCase))
        {
            state.Set("external", $"Dùng AI ngoài ({_opt.Provider}).");
            return;
        }

        var baseUrl = _opt.BaseUrl.TrimEnd('/');
        using var http = httpFactory.CreateClient();
        http.Timeout = Timeout.InfiniteTimeSpan;

        try
        {
            if (!await IsUpAsync(http, baseUrl, ct))
            {
                if (!_opt.AutoStart || !IsLocal(baseUrl) || !StartServe())
                {
                    state.Set("unavailable", $"Không kết nối được Ollama ở {baseUrl}. Cài Ollama (https://ollama.com) rồi khởi động lại backend.");
                    return;
                }
                for (var i = 0; i < 30 && !await IsUpAsync(http, baseUrl, ct); i++)
                    await Task.Delay(1000, ct);
                if (!await IsUpAsync(http, baseUrl, ct))
                {
                    state.Set("unavailable", "Đã chạy ollama serve nhưng Ollama không phản hồi.");
                    return;
                }
                log.LogInformation("Đã tự khởi động Ollama.");
            }

            if (!await HasModelAsync(http, baseUrl, ct))
            {
                if (!_opt.AutoStart)
                {
                    state.Set("unavailable", $"Ollama chưa có model {_opt.Model}. Chạy: ollama pull {_opt.Model}");
                    return;
                }
                state.Set("pulling", $"Đang tải model {_opt.Model} lần đầu (vài GB, có thể mất nhiều phút)…");
                log.LogInformation("Đang tải model {Model}…", _opt.Model);
                if (!await PullAsync(http, baseUrl, ct))
                {
                    state.Set("unavailable", $"Tải model {_opt.Model} thất bại. Thử chạy tay: ollama pull {_opt.Model}");
                    return;
                }
            }

            state.Set("ready", $"AI sẵn sàng ({_opt.Model}).");
            log.LogInformation("AI sẵn sàng: {Model}", _opt.Model);
            await WarmAsync(http, baseUrl, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Không chuẩn bị được AI");
            state.Set("unavailable", "Không chuẩn bị được AI: " + ex.Message);
        }
    }

    private static bool IsLocal(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) && (u.IsLoopback || u.Host == "localhost");

    private static async Task<bool> IsUpAsync(HttpClient http, string baseUrl, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            using var res = await http.GetAsync($"{baseUrl}/api/version", cts.Token);
            return res.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private bool StartServe()
    {
        foreach (var exe in OllamaCandidates())
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo(exe, "serve")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false,
                });
                if (p is not null) return true;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
            {
                // thử đường dẫn tiếp theo
            }
        }
        log.LogWarning("Không tìm thấy Ollama trên máy chủ.");
        return false;
    }

    private static IEnumerable<string> OllamaCandidates()
    {
        yield return "ollama";
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local)) yield return Path.Combine(local, "Programs", "Ollama", "ollama.exe");
        yield return "/usr/local/bin/ollama";
        yield return "/usr/bin/ollama";
    }

    private async Task<bool> HasModelAsync(HttpClient http, string baseUrl, CancellationToken ct)
    {
        using var res = await http.GetAsync($"{baseUrl}/api/tags", ct);
        if (!res.IsSuccessStatusCode) return false;
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var want = _opt.Model.Contains(':') ? _opt.Model : _opt.Model + ":latest";
        return doc.RootElement.TryGetProperty("models", out var models)
            && models.EnumerateArray().Any(m =>
                m.TryGetProperty("name", out var n) && string.Equals(n.GetString(), want, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<bool> PullAsync(HttpClient http, string baseUrl, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { model = _opt.Model, stream = false });
        using var res = await http.PostAsync($"{baseUrl}/api/pull",
            new StringContent(body, Encoding.UTF8, "application/json"), ct);
        return res.IsSuccessStatusCode;
    }

    private async Task WarmAsync(HttpClient http, string baseUrl, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new
        {
            model = _opt.Model, stream = false, think = false, keep_alive = _opt.KeepAlive,
            options = new { num_predict = 1, num_ctx = _opt.NumCtx },
            messages = new[] { new { role = "user", content = "Chào" } },
        });
        try
        {
            using var res = await http.PostAsync($"{baseUrl}/api/chat",
                new StringContent(body, Encoding.UTF8, "application/json"), ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // nạp sẵn không được thì câu hỏi đầu tiên chỉ chậm hơn
        }
    }
}
