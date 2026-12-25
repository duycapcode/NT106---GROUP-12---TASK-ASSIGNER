namespace TaskFlow.Api.Models;

/// <summary>Kết quả AI phân tích một task. Mỗi lần bấm "AI phân tích" thêm một dòng mới.</summary>
public class TaskAiAnalysis
{
    public int AnalysisId { get; set; }
    public int TaskId { get; set; }
    public decimal? EstimatedHours { get; set; }
    public string? Feasibility { get; set; }        // high | medium | low
    public string? Reason { get; set; }
    public string? StepsJson { get; set; }          // mảng chuỗi dạng JSON: ["bước 1","bước 2"]
    public string? Model { get; set; }              // model đã dùng, vd. gemini-3.5-flash-lite
    public DateTime? CreatedAt { get; set; }

    public TaskItem Task { get; set; } = default!;
}
