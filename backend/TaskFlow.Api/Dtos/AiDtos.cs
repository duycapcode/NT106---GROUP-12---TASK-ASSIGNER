using System.Text.Json;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Dtos;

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
    public static AnalysisDto From(TaskAiAnalysis a) => new(
        a.AnalysisId, a.TaskId, a.EstimatedHours, a.Feasibility, a.Reason,
        ParseSteps(a.StepsJson), a.Model, a.CreatedAt);

    private static IReadOnlyList<string> ParseSteps(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<string>();
        try { return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>(); }
        catch (JsonException) { return Array.Empty<string>(); }
    }
}
