using System.Text.Json;
using TaskFlow.Api.Models;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Dtos;

/// <summary>Một khó khăn và cách xử lý, gửi cho frontend. FromData: do code tính từ dữ liệu thật (không phải AI đoán).</summary>
public record SolutionDto(string Problem, string Solution, bool FromData);

/// <summary>Kết quả AI phân tích một task, trả về cho frontend.</summary>
public record AnalysisDto(
    int Id,
    int TaskId,
    decimal? EstimatedHours,
    string? Feasibility,
    string? Reason,
    IReadOnlyList<string> Steps,
    string? Model,
    DateTime? CreatedAt)
{
    /// <summary>Cảnh báo tính từ dữ liệu hiện tại của việc (luôn mới), rồi tới khó khăn – giải pháp do AI viết.</summary>
    public IReadOnlyList<SolutionDto> Solutions { get; init; } = [];

    /// <summary>Nội dung việc đã đổi sau lần phân tích này (kết quả có thể đã cũ, AI sẽ tự phân tích lại).</summary>
    public bool Outdated { get; init; }

    public static AnalysisDto From(TaskAiAnalysis a, IReadOnlyList<AiSolution>? advice = null, string? currentHash = null)
    {
        var stored = AnalysisStore.Read(a.StepsJson);
        return new AnalysisDto(a.AnalysisId, a.TaskId, a.EstimatedHours, a.Feasibility, a.Reason, stored.Steps, a.Model, a.CreatedAt)
        {
            Solutions = (advice ?? []).Concat(stored.Solutions)
                .Select(s => new SolutionDto(s.Problem, s.Solution, s.FromData)).ToList(),
            Outdated = currentHash is not null && stored.Source is not null && stored.Source != currentHash,
        };
    }
}

/// <summary>
/// Cột StepsJson của Task_AiAnalyses: bản cũ là mảng bước ["…"], bản mới là đối tượng
/// {"steps":[…],"solutions":[{problem,solution}],"src":"dấu nội dung"} để khỏi phải đổi cấu trúc bảng.
/// </summary>
public static class AnalysisStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public record Stored(IReadOnlyList<string> Steps, IReadOnlyList<AiSolution> Solutions, string? Source);

    private record Row(List<string>? Steps, List<SolutionRow>? Solutions, string? Src);
    private record SolutionRow(string? Problem, string? Solution);

    public static string Write(AiAnalysisResult r, string source) =>
        JsonSerializer.Serialize(new Row(r.Steps.ToList(),
            r.Solutions.Select(s => new SolutionRow(s.Problem, s.Solution)).ToList(), source), Json);

    public static Stored Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new([], [], null);
        try
        {
            if (json.TrimStart().StartsWith('['))
                return new(JsonSerializer.Deserialize<List<string>>(json) ?? [], [], null);
            var row = JsonSerializer.Deserialize<Row>(json, Json);
            var solutions = (row?.Solutions ?? [])
                .Where(s => !string.IsNullOrWhiteSpace(s.Problem) && !string.IsNullOrWhiteSpace(s.Solution))
                .Select(s => new AiSolution(s.Problem!, s.Solution!)).ToList();
            return new(row?.Steps ?? [], solutions, row?.Src);
        }
        catch (JsonException)
        {
            return new([], [], null);
        }
    }
}
