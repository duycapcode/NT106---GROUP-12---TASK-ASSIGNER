using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace TaskFlow.Api.Services;

public enum AiFailure
{
    /// <summary>Không gọi được AI: thiếu/sai API key, mất mạng, hết thời gian...</summary>
    Unavailable,
    /// <summary>Hết lượt gọi của gói API (theo phút hoặc theo ngày).</summary>
    RateLimited,
    /// <summary>AI trả lời nhưng sai định dạng, kể cả sau khi thử lại.</summary>
    BadOutput
}

public class AiException : Exception
{
    public AiFailure Failure { get; }
    /// <summary>Model này đang quá tải hoặc hết lượt: thử model khác có thể được.</summary>
    public bool TryOtherModel { get; init; }
    public int StatusCode => Failure switch { AiFailure.Unavailable => 503, AiFailure.RateLimited => 429, _ => 502 };
    public AiException(AiFailure failure, string message, Exception? inner = null) : base(message, inner) => Failure = failure;
}

/// <summary>
/// Gọi model ngôn ngữ qua API kiểu OpenAI (/chat/completions). Mặc định là Gemini; đổi nhà cung cấp chỉ cần
/// đổi Ai:BaseUrl, Ai:Model, Ai:ReasoningEffort và API key.
/// </summary>
public class AiClient
{
    private readonly HttpClient _http;
    private readonly AiOptions _opt;
    private readonly ILogger? _log;

    public string ModelName => _opt.Model;

    public AiClient(HttpClient http, IOptions<AiOptions> opt, ILogger<AiClient>? log = null)
    {
        _log = log;
        _http = http;
        _opt = opt.Value;
    }

    public async Task<string> ChatJsonAsync(string system, string user, CancellationToken ct)
    {
        Touch();
        AiProgress.Report("reading");
        var messages = new[]
        {
            new { role = "system", content = system },
            new { role = "user", content = user }
        };

        using var res = await SendAsync(new Dictionary<string, object>
        {
            ["messages"] = messages,
            ["temperature"] = 0.2,
            ["response_format"] = new { type = "json_object" },
        }, HttpCompletionOption.ResponseContentRead, ct);
        return ParseToolReply(await res.Content.ReadAsStringAsync(ct)).Text;
    }

    /// <summary>
    /// Gửi một lời gọi /chat/completions. Mọi lỗi (thiếu key, sai key, hết lượt, mất mạng, hết giờ) đổi thành
    /// <see cref="AiException"/> với câu báo không lộ nội dung phản hồi gốc; chi tiết chỉ ghi vào log máy chủ.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(
        Dictionary<string, object> body, HttpCompletionOption completion, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_opt.ApiKey))
            throw new AiException(AiFailure.Unavailable, AiRuntimeState.NoKey);

        try
        {
            return await SendAsync(_opt.Model, body, completion, ct);
        }
        catch (AiException ex) when (ex.TryOtherModel && !string.IsNullOrEmpty(_opt.FallbackModel) && _opt.FallbackModel != _opt.Model)
        {
            _log?.LogInformation("{Model} chưa trả lời được, chuyển sang {Fallback}", _opt.Model, _opt.FallbackModel);
            return await SendAsync(_opt.FallbackModel, body, completion, ct);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        string model, Dictionary<string, object> body, HttpCompletionOption completion, CancellationToken ct)
    {
        body["model"] = model;
        if (!string.IsNullOrEmpty(_opt.ReasoningEffort)) body["reasoning_effort"] = _opt.ReasoningEffort;
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_opt.BaseUrl.TrimEnd('/')}/chat/completions")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _opt.ApiKey);

        HttpResponseMessage res;
        try
        {
            res = await _http.SendAsync(req, completion, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new AiException(AiFailure.Unavailable, "Không kết nối được dịch vụ AI. Kiểm tra mạng của máy chủ.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AiException(AiFailure.Unavailable, $"AI không trả lời trong {_opt.TimeoutSeconds} giây.", ex);
        }
        if (res.IsSuccessStatusCode) return res;

        using (res)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            _log?.LogWarning("AI trả về mã {Status}: {Body}", (int)res.StatusCode, Truncate(text, 500));
            throw FailureFor((int)res.StatusCode, text);
        }
    }

    /// <summary>Đổi mã lỗi của nhà cung cấp thành lỗi dễ hiểu. Gemini báo sai key bằng mã 400.</summary>
    public static AiException FailureFor(int status, string body) => status switch
    {
        429 => new(AiFailure.RateLimited, "Đã hết lượt gọi AI của gói hiện tại. Chờ một lát rồi thử lại.") { TryOtherModel = true },
        >= 500 => new(AiFailure.Unavailable, "Dịch vụ AI đang quá tải. Chờ một lát rồi thử lại.") { TryOtherModel = true },
        403 when body.Contains("free tier", StringComparison.OrdinalIgnoreCase)
            => new(AiFailure.Unavailable, "API key đúng nhưng dự án của key không dùng được gói miễn phí. Xem dự án trong Google AI Studio."),
        413 => new(AiFailure.Unavailable, "Dữ liệu gửi kèm câu hỏi quá dài so với gói AI hiện tại."),
        401 or 403 => new(AiFailure.Unavailable, "API key của AI không hợp lệ hoặc không có quyền."),
        400 when body.Contains("API key", StringComparison.OrdinalIgnoreCase) || body.Contains("API_KEY", StringComparison.Ordinal)
            => new(AiFailure.Unavailable, "API key của AI không hợp lệ hoặc không có quyền."),
        _ => new(AiFailure.Unavailable, $"Dịch vụ AI đang lỗi (mã {status})."),
    };

    private static readonly AsyncLocal<bool> Background = new();

    /// <summary>Lần cuối người dùng gọi AI (không tính việc chạy nền), để việc nền chỉ chạy lúc AI rảnh.</summary>
    public static DateTime LastInteractiveUtc { get; private set; } = DateTime.MinValue;

    /// <summary>Đánh dấu các lời gọi AI trong khối using là việc chạy nền (không tính là người dùng đang hỏi).</summary>
    public static IDisposable AsBackground()
    {
        Background.Value = true;
        return new EndBackground();
    }

    private sealed class EndBackground : IDisposable
    {
        public void Dispose() => Background.Value = false;
    }

    private static void Touch()
    {
        if (!Background.Value) LastInteractiveUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Mở một cuộc trò chuyện trả chữ dần. Lỗi kết nối được ném ra NGAY tại đây (trước khi có chữ nào),
    /// để controller còn trả được mã 503; sau đó đọc từng đoạn chữ qua kết quả trả về.
    /// </summary>
    public async Task<IAsyncEnumerable<string>> OpenChatStreamAsync(
        IReadOnlyList<(string Role, string Content)> messages, CancellationToken ct, int? maxTokens = null, double temperature = 0.4)
    {
        Touch();
        var msgs = messages.Select(m => new { role = m.Role, content = m.Content }).ToArray();
        var limit = maxTokens ?? _opt.ChatMaxTokens;
        var res = await SendAsync(new Dictionary<string, object>
        {
            ["messages"] = msgs,
            ["stream"] = true,
            ["temperature"] = temperature,
            ["max_tokens"] = limit + _opt.ThinkingTokens,
        }, HttpCompletionOption.ResponseHeadersRead, ct);
        return ReadChunks(res, ct);
    }

    /// <summary>API gửi "data: {...choices[0].delta.content...}" và kết thúc bằng "data: [DONE]".</summary>
    private static async IAsyncEnumerable<string> ReadChunks(
        HttpResponseMessage res,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var _res = res;
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (!line.StartsWith("data:")) continue;
            var json = line[5..].Trim();
            if (json == "[DONE]") yield break;

            string? piece = null;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("choices", out var ch) && ch.GetArrayLength() > 0 &&
                    ch[0].TryGetProperty("delta", out var delta) && delta.TryGetProperty("content", out var c))
                    piece = c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            }
            catch (JsonException) { continue; }   // bỏ qua dòng hỏng, không làm đứt cả câu trả lời

            if (!string.IsNullOrEmpty(piece)) yield return piece;
        }
    }

    /// <summary>Hỏi một câu và chờ lấy trọn câu trả lời dạng chữ (không phải JSON). Lỗi kết nối ném AiException.</summary>
    public async Task<string> ChatTextAsync(string system, string user, int maxTokens, CancellationToken ct, double temperature = 0.4)
    {
        AiProgress.Report("reading");
        var chunks = await OpenChatStreamAsync(new[] { ("system", system), ("user", user) }, ct, maxTokens, temperature);
        var sb = new StringBuilder();
        await foreach (var piece in chunks.WithCancellation(ct))
        {
            sb.Append(piece);
            AiProgress.Report("writing", sb.ToString());   // người hỏi thấy chữ hiện dần (xem AiProgress)
        }
        return sb.ToString().Trim();
    }

    /// <summary>
    /// Function calling: gửi kèm danh sách công cụ (JSON schema), model chọn công cụ và điền tham số.
    /// Trả về các lần gọi công cụ (tên + tham số dạng JSON) và chữ model viết nếu nó không gọi công cụ nào.
    /// </summary>
    public async Task<AiToolReply> ChatToolsAsync(
        IReadOnlyList<(string Role, string Content)> messages, IReadOnlyList<object> tools, CancellationToken ct)
    {
        Touch();
        AiProgress.Report("reading");
        var msgs = messages.Select(m => new { role = m.Role, content = m.Content }).ToArray();
        using var res = await SendAsync(new Dictionary<string, object>
        {
            ["messages"] = msgs,
            ["tools"] = tools,
            ["temperature"] = 0.1,
            ["max_tokens"] = 300 + _opt.ThinkingTokens,
        }, HttpCompletionOption.ResponseContentRead, ct);
        return ParseToolReply(await res.Content.ReadAsStringAsync(ct));
    }

    /// <summary>Đọc choices[0].message: các lần gọi công cụ (nếu có) và chữ model viết.</summary>
    public static AiToolReply ParseToolReply(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var msg = doc.RootElement.GetProperty("choices")[0].GetProperty("message");
            var calls = new List<AiToolCall>();
            if (msg.TryGetProperty("tool_calls", out var tc) && tc.ValueKind == JsonValueKind.Array)
                foreach (var c in tc.EnumerateArray())
                {
                    if (!c.TryGetProperty("function", out var f) || !f.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String)
                        continue;
                    var args = f.TryGetProperty("arguments", out var a)
                        ? a.ValueKind == JsonValueKind.String ? a.GetString() ?? "{}" : a.GetRawText()
                        : "{}";
                    calls.Add(new AiToolCall(n.GetString()!, args));
                }
            var content = msg.TryGetProperty("content", out var ct) && ct.ValueKind == JsonValueKind.String ? ct.GetString() ?? "" : "";
            return new AiToolReply(calls, content.Trim());
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            throw new AiException(AiFailure.BadOutput, "Phản hồi của AI không đúng cấu trúc mong đợi.", ex);
        }
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}

/// <summary>Một lần model gọi công cụ: tên công cụ và tham số (chuỗi JSON).</summary>
public record AiToolCall(string Name, string ArgumentsJson);

public record AiToolReply(IReadOnlyList<AiToolCall> Calls, string Text);
