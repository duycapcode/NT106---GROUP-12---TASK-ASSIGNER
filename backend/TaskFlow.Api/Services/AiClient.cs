using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace TaskFlow.Api.Services;

public enum AiFailure
{
    /// <summary>Không gọi được AI: Ollama chưa mở, sai địa chỉ, hết thời gian, sai key...</summary>
    Unavailable,
    /// <summary>AI trả lời nhưng sai định dạng, kể cả sau khi thử lại.</summary>
    BadOutput
}

public class AiException : Exception
{
    public AiFailure Failure { get; }
    public AiException(AiFailure failure, string message, Exception? inner = null) : base(message, inner) => Failure = failure;
}

/// <summary>Gọi model ngôn ngữ và trả về chuỗi JSON thô do model sinh ra.</summary>
public class AiClient
{
    private readonly HttpClient _http;
    private readonly AiOptions _opt;

    public string ModelName => _opt.Model;

    public AiClient(HttpClient http, IOptions<AiOptions> opt)
    {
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

        string url;
        object body;
        if (_opt.Provider.Equals("ollama", StringComparison.OrdinalIgnoreCase))
        {
            url = $"{_opt.BaseUrl.TrimEnd('/')}/api/chat";
            body = new
            {
                model = _opt.Model,
                stream = false,
                think = false,          // Qwen3.5 mặc định "suy nghĩ" rất dài, tắt để nhanh và ra JSON sạch
                format = "json",
                keep_alive = _opt.KeepAlive,   // giữ model trong RAM để lần gọi sau không phải nạp lại
                options = new { temperature = 0.2, num_ctx = _opt.NumCtx },
                messages
            };
        }
        else
        {
            url = $"{_opt.BaseUrl.TrimEnd('/')}/chat/completions";
            body = new
            {
                model = _opt.Model,
                temperature = 0.2,
                response_format = new { type = "json_object" },
                messages
            };
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(_opt.ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _opt.ApiKey);

        try
        {
            using var res = await _http.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                throw new AiException(AiFailure.Unavailable, $"AI trả về mã {(int)res.StatusCode}: {Truncate(text, 300)}");

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var content = _opt.Provider.Equals("ollama", StringComparison.OrdinalIgnoreCase)
                ? root.GetProperty("message").GetProperty("content").GetString()
                : root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();

            return content ?? "";
        }
        catch (AiException) { throw; }
        catch (HttpRequestException ex)
        {
            throw new AiException(AiFailure.Unavailable, $"Không kết nối được AI tại {_opt.BaseUrl}. Ollama đã chạy chưa?", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AiException(AiFailure.Unavailable, $"AI không trả lời trong {_opt.TimeoutSeconds} giây.", ex);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new AiException(AiFailure.Unavailable, "Phản hồi của AI không đúng cấu trúc mong đợi.", ex);
        }
    }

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

    private bool IsOllama => _opt.Provider.Equals("ollama", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Nạp sẵn model vào RAM (Ollama) để câu hỏi đầu tiên không phải chờ. Cho model đọc luôn
    /// lời dặn kèm dữ liệu công việc rồi sinh đúng 1 token: lần đọc prompt dài đầu tiên sau khi nạp
    /// luôn chậm gấp mấy lần, nên để nó xảy ra lúc người dùng còn đang gõ câu hỏi.
    /// Trả về false nếu không gọi được; API ngoài thì không cần làm gì.
    /// </summary>
    public async Task<bool> WarmUpAsync(string systemPrompt, CancellationToken ct)
    {
        Touch();
        if (!IsOllama) return true;
        var body = new
        {
            model = _opt.Model, stream = false, think = false, keep_alive = _opt.KeepAlive,
            options = new { temperature = 0.4, num_predict = 1, num_ctx = _opt.NumCtx },
            messages = new[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = "Chào" }
            }
        };
        try
        {
            using var res = await _http.PostAsync($"{_opt.BaseUrl.TrimEnd('/')}/api/chat",
                new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"), ct);
            return res.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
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
        string url;
        object body;
        if (IsOllama)
        {
            url = $"{_opt.BaseUrl.TrimEnd('/')}/api/chat";
            body = new { model = _opt.Model, stream = true, think = false, keep_alive = _opt.KeepAlive,
                         options = new { temperature, num_predict = limit, num_ctx = _opt.NumCtx }, messages = msgs };
        }
        else
        {
            url = $"{_opt.BaseUrl.TrimEnd('/')}/chat/completions";
            body = new { model = _opt.Model, stream = true, temperature, max_tokens = limit, messages = msgs };
        }

        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(_opt.ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _opt.ApiKey);

        HttpResponseMessage res;
        try
        {
            res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            req.Dispose();
            throw new AiException(AiFailure.Unavailable, $"Không kết nối được AI tại {_opt.BaseUrl}. Ollama đã chạy chưa?", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            req.Dispose();
            throw new AiException(AiFailure.Unavailable, $"AI không trả lời trong {_opt.TimeoutSeconds} giây.", ex);
        }

        if (!res.IsSuccessStatusCode)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            res.Dispose();
            req.Dispose();
            throw new AiException(AiFailure.Unavailable, $"AI trả về mã {(int)res.StatusCode}: {Truncate(text, 300)}");
        }

        return ReadChunks(req, res, ct);
    }

    /// <summary>Ollama gửi mỗi dòng một JSON {"message":{"content":"..."},"done":false};
    /// OpenAI-compatible gửi "data: {...choices[0].delta.content...}" và kết thúc bằng "data: [DONE]".</summary>
    private async IAsyncEnumerable<string> ReadChunks(
        HttpRequestMessage req, HttpResponseMessage res,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var _req = req;
        using var _res = res;
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var json = line;
            if (!IsOllama)
            {
                if (!line.StartsWith("data:")) continue;
                json = line[5..].Trim();
                if (json == "[DONE]") yield break;
            }

            string? piece = null;
            var done = false;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (IsOllama)
                {
                    if (root.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c))
                        piece = c.GetString();
                    done = root.TryGetProperty("done", out var d) && d.ValueKind == JsonValueKind.True;
                }
                else if (root.TryGetProperty("choices", out var ch) && ch.GetArrayLength() > 0 &&
                         ch[0].TryGetProperty("delta", out var delta) && delta.TryGetProperty("content", out var c2))
                {
                    piece = c2.ValueKind == JsonValueKind.String ? c2.GetString() : null;
                }
            }
            catch (JsonException) { continue; }   // bỏ qua dòng hỏng, không làm đứt cả câu trả lời

            if (!string.IsNullOrEmpty(piece)) yield return piece;
            if (done) yield break;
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
    /// Ollama trả tham số dạng đối tượng, API kiểu OpenAI trả dạng chuỗi JSON: cả hai đều đổi về chuỗi JSON.
    /// </summary>
    public async Task<AiToolReply> ChatToolsAsync(
        IReadOnlyList<(string Role, string Content)> messages, IReadOnlyList<object> tools, CancellationToken ct)
    {
        Touch();
        AiProgress.Report("reading");
        var msgs = messages.Select(m => new { role = m.Role, content = m.Content }).ToArray();
        string url;
        object body;
        if (IsOllama)
        {
            url = $"{_opt.BaseUrl.TrimEnd('/')}/api/chat";
            body = new
            {
                model = _opt.Model, stream = false, think = false, keep_alive = _opt.KeepAlive,
                options = new { temperature = 0.1, num_predict = 300, num_ctx = _opt.NumCtx },
                messages = msgs, tools
            };
        }
        else
        {
            url = $"{_opt.BaseUrl.TrimEnd('/')}/chat/completions";
            body = new { model = _opt.Model, temperature = 0.1, max_tokens = 300, messages = msgs, tools };
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(_opt.ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _opt.ApiKey);

        try
        {
            using var res = await _http.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                throw new AiException(AiFailure.Unavailable, $"AI trả về mã {(int)res.StatusCode}: {Truncate(text, 300)}");
            return ParseToolReply(text, IsOllama);
        }
        catch (AiException) { throw; }
        catch (HttpRequestException ex)
        {
            throw new AiException(AiFailure.Unavailable, $"Không kết nối được AI tại {_opt.BaseUrl}. Ollama đã chạy chưa?", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AiException(AiFailure.Unavailable, $"AI không trả lời trong {_opt.TimeoutSeconds} giây.", ex);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new AiException(AiFailure.BadOutput, "Phản hồi của AI không đúng cấu trúc mong đợi.", ex);
        }
    }

    /// <summary>Đọc phản hồi có tool_calls (Ollama: message.tool_calls, OpenAI: choices[0].message.tool_calls).</summary>
    public static AiToolReply ParseToolReply(string json, bool ollama)
    {
        using var doc = JsonDocument.Parse(json);
        var msg = ollama ? doc.RootElement.GetProperty("message") : doc.RootElement.GetProperty("choices")[0].GetProperty("message");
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

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}

/// <summary>Một lần model gọi công cụ: tên công cụ và tham số (chuỗi JSON).</summary>
public record AiToolCall(string Name, string ArgumentsJson);

public record AiToolReply(IReadOnlyList<AiToolCall> Calls, string Text);
