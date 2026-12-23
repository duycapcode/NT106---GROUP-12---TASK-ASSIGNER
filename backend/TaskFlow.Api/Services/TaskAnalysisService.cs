using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Dtos;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Services;

/// <summary>
/// Chạy AI phân tích một task rồi lưu vào Task_AiAnalyses, và đọc lại kèm cảnh báo/giải pháp tính từ dữ liệu
/// hiện tại. Dùng chung cho nút "AI phân tích" (TaskAnalysisController) và phân tích tự động (AutoTaskAnalyzer).
/// </summary>
public class TaskAnalysisService(AppDbContext db, TaskAnalyzer analyzer)
{
    /// <summary>Số việc chưa xong khác của người nhận (chưa giao ai thì 0).</summary>
    private Task<int> OpenTasksOf(TaskItem task, CancellationToken ct) =>
        task.AssignedToUserId is { } assignee
            ? db.Tasks.CountAsync(t => t.AssignedToUserId == assignee && t.TaskId != task.TaskId && t.Status != TaskRules.Done, ct)
            : Task.FromResult(0);

    private static AnalyzeInput Input(TaskItem task, int openTasks) =>
        new(task.Title ?? "", task.Description, task.StartDate, task.DueDate, DateTime.UtcNow, openTasks);

    /// <summary>Phân tích và lưu. Ném AiException nếu AI lỗi. Gọi khi đã giữ khoá <see cref="TaskAnalyzer.Busy"/>.</summary>
    public async Task<AnalysisDto> AnalyzeAndSaveAsync(TaskItem task, CancellationToken ct)
    {
        var open = await OpenTasksOf(task, ct);
        var input = Input(task, open);
        var result = await analyzer.AnalyzeAsync(input, ct);

        var analysis = new TaskAiAnalysis
        {
            TaskId = task.TaskId,
            EstimatedHours = result.EstimatedHours,
            Feasibility = result.Feasibility,
            Reason = result.Reason,
            StepsJson = AnalysisStore.Write(result, TaskAnalyzer.SourceHash(task.Title, task.Description)),
            Model = analyzer.ModelName,
            CreatedAt = DateTime.UtcNow
        };
        db.Set<TaskAiAnalysis>().Add(analysis);

        // Chỉ điền giờ ước lượng khi chưa có, không ghi đè số người dùng đã nhập.
        var hours = db.Entry(task).Property<decimal?>(AiModel.EstimatedHours);
        if (hours.CurrentValue is null) hours.CurrentValue = result.EstimatedHours;

        await db.SaveChangesAsync(ct);
        return AnalysisDto.From(analysis, TaskAnalyzer.DataAdvice(result.EstimatedHours, input, task.AssignedToUserId is not null),
            TaskAnalyzer.SourceHash(task.Title, task.Description));
    }

    /// <summary>Kết quả gần nhất (null nếu chưa có), cảnh báo tính lại theo hạn/khối lượng việc hiện tại.</summary>
    public async Task<AnalysisDto?> LatestAsync(TaskItem task, CancellationToken ct)
    {
        var latest = await db.Set<TaskAiAnalysis>().AsNoTracking()
            .Where(a => a.TaskId == task.TaskId)
            .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.AnalysisId)
            .FirstOrDefaultAsync(ct);
        if (latest is null) return null;
        var input = Input(task, await OpenTasksOf(task, ct));
        var advice = task.Status == TaskRules.Done
            ? []
            : TaskAnalyzer.DataAdvice(latest.EstimatedHours ?? 0, input, task.AssignedToUserId is not null);
        return AnalysisDto.From(latest, advice, TaskAnalyzer.SourceHash(task.Title, task.Description));
    }
}
