using System.Globalization;
using System.Text.Json;

namespace TaskFlow.Api.Services;

/// <summary>Thông tin về một task. Model chỉ được thấy Title và Description; phần còn lại dùng để tự tính độ khả thi.</summary>
public record AnalyzeInput(
    string Title,
    string? Description,
    DateTime? StartDate,
    DateTime? DueDate,
    DateTime Today,
    int OpenTasksOfAssignee);

public record AiAnalysisResult(decimal EstimatedHours, string Feasibility, string Reason, IReadOnlyList<string> Steps);

public class TaskAnalyzer
{
    /// <summary>Số giờ làm việc thật mỗi ngày, dùng để so với giờ ước lượng. Chỉnh theo nhóm.</summary>
    public const decimal WorkHoursPerDay = 4m;

    /// <summary>Từ ngần này việc đang mở trở lên thì coi người nhận là quá tải (hạ một bậc khả thi).</summary>
    public const int OverloadedAt = 5;

    // Model chỉ ước lượng giờ và chia bước, dựa trên nội dung công việc.
    // Hạn chót và khối lượng việc KHÔNG đưa cho model: chúng làm số giờ lệch theo hạn (cùng việc, hạn xa gấp đôi giờ).
    private const string SystemPrompt =
        "Bạn là trợ lý quản lý dự án. Chỉ trả về MỘT đối tượng JSON, không viết gì khác, đúng khuôn: " +
        "{\"estimatedHours\": số, \"reason\": \"chuỗi\", \"steps\": [\"chuỗi\"]}. " +
        "estimatedHours là số giờ làm việc thực tế để hoàn thành task, chỉ dựa vào nội dung công việc. " +
        "reason giải thích ngắn gọn vì sao ước lượng như vậy, trong 1-2 câu. " +
        "steps có 3 đến 7 bước cụ thể để LÀM task, mỗi bước một câu ngắn. " +
        // Model hay tự gán công nghệ (vd. "React") cho task không hề nhắc tới
        "Chỉ nêu tên công nghệ, thư viện hay công cụ khi tiêu đề hoặc mô tả có nhắc tới; " +
        "không có thì viết bước chung, không tự đoán. " +
        "Viết tiếng Việt.";

    private readonly AiClient _ai;

    public TaskAnalyzer(AiClient ai) => _ai = ai;

    public string ModelName => _ai.ModelName;

    public async Task<AiAnalysisResult> AnalyzeAsync(AnalyzeInput input, CancellationToken ct)
    {
        var prompt = BuildUserPrompt(input);
        string? lastProblem = null;

        // Thử tối đa 2 lần nếu model trả sai định dạng. Lỗi kết nối (AiFailure.Unavailable) thì không thử lại.
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var user = lastProblem is null
                ? prompt
                : $"{prompt}\n\nLần trước câu trả lời bị lỗi: {lastProblem}. Hãy trả lại JSON đúng khuôn.";

            var raw = await _ai.ChatJsonAsync(SystemPrompt, user, ct);
            var (result, problem) = ParseAndValidate(raw);
            if (result is not null)
                return result with { Feasibility = ComputeFeasibility(result.EstimatedHours, input) };
            lastProblem = problem;
        }

        throw new AiException(AiFailure.BadOutput, $"AI trả lời không đúng định dạng: {lastProblem}");
    }

    /// <summary>Phần model được thấy: chỉ nội dung công việc.</summary>
    public static string BuildUserPrompt(AnalyzeInput i) =>
        $"Tiêu đề: {i.Title}\n" +
        $"Mô tả: {(string.IsNullOrWhiteSpace(i.Description) ? "không có" : i.Description)}";

    /// <summary>
    /// Độ khả thi tính bằng phép so sánh, không nhờ model: giờ cần so với giờ làm việc còn lại đến hạn chót
    /// (tính cả hôm nay), hạ một bậc nếu người nhận đang quá tải.
    /// </summary>
    public static string ComputeFeasibility(decimal hours, AnalyzeInput i)
    {
        if (i.DueDate is null) return "medium";                    // không có hạn thì chưa đánh giá được
        var days = (i.DueDate.Value.Date - i.Today.Date).Days;
        if (days < 0) return "low";                                // đã quá hạn

        var ratio = hours / ((days + 1) * WorkHoursPerDay);        // giờ cần / giờ có
        var level = ratio <= 0.5m ? 2 : ratio <= 1m ? 1 : 0;       // 2 = high, 1 = medium, 0 = low
        if (i.OpenTasksOfAssignee >= OverloadedAt) level = Math.Max(0, level - 1);
        return level switch { 2 => "high", 1 => "medium", _ => "low" };
    }

    /// <summary>Không có mô tả và tiêu đề dưới 4 từ thì AI chỉ có thể bịa, nên không phân tích.</summary>
    public static bool IsTooVague(string title, string? description) =>
        string.IsNullOrWhiteSpace(description) &&
        title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 4;

    /// <summary>Đọc và kiểm tra JSON do AI sinh. Trả về (kết quả, null) hoặc (null, lý do lỗi).
    /// Feasibility ở kết quả chỉ là chỗ giữ, AnalyzeAsync sẽ tính lại.</summary>
    public static (AiAnalysisResult? Result, string? Problem) ParseAndValidate(string raw)
    {
        var json = ExtractJsonObject(raw);
        if (json is null) return (null, "không tìm thấy đối tượng JSON");

        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return (null, "JSON không hợp lệ"); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, "JSON gốc phải là đối tượng");

            // estimatedHours: nhận số hoặc chuỗi số ("3", "3.5")
            if (!root.TryGetProperty("estimatedHours", out var h)) return (null, "thiếu estimatedHours");
            decimal hours;
            if (h.ValueKind == JsonValueKind.Number) hours = h.GetDecimal();
            else if (h.ValueKind == JsonValueKind.String &&
                     decimal.TryParse(h.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)) hours = parsed;
            else return (null, "estimatedHours không phải số");
            if (hours <= 0 || hours > 500) return (null, "estimatedHours ngoài khoảng 0–500");
            hours = Math.Round(hours, 1);

            var reason = root.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String
                ? r.GetString()?.Trim() : null;
            if (string.IsNullOrWhiteSpace(reason)) return (null, "thiếu reason");

            if (!root.TryGetProperty("steps", out var s) || s.ValueKind != JsonValueKind.Array)
                return (null, "thiếu steps");
            var steps = s.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!.Trim())
                .Where(t => t.Length > 0)
                .Take(7)
                .ToList();
            // Mô tả dài hay làm model chỉ trả 1 bước; báo lỗi để lần thử lại viết đủ bước
            if (steps.Count < 3) return (null, $"steps chỉ có {steps.Count} bước, cần 3 đến 7 bước");

            return (new AiAnalysisResult(hours, "medium", reason!, steps), null);
        }
    }

    /// <summary>Lấy đoạn từ '{' đầu tiên đến '}' cuối cùng, phòng khi model bọc JSON trong ```json hoặc thêm lời dẫn.</summary>
    private static string? ExtractJsonObject(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var a = raw.IndexOf('{');
        var b = raw.LastIndexOf('}');
        return a >= 0 && b > a ? raw[a..(b + 1)] : null;
    }
}
