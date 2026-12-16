using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Dtos;
using TaskFlow.Api.Models;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/tasks/{id:int}")]
public class TaskAnalysisController : ControllerBase
{
    /// <summary>Các task đang được AI phân tích, để chặn bấm liên tục làm model nhỏ bị nghẽn.</summary>
    private static readonly ConcurrentDictionary<int, byte> InFlight = new();

    private readonly AppDbContext _db;
    private readonly TaskAnalyzer _analyzer;

    public TaskAnalysisController(AppDbContext db, TaskAnalyzer analyzer)
    {
        _db = db;
        _analyzer = analyzer;
    }

    private bool TryGetUserId(out Guid userId) =>
        Guid.TryParse(User.FindFirst("sub")?.Value, out userId);

    /// <summary>Task nếu người gọi là thành viên project của task, ngược lại null (trả 404, không lộ task có tồn tại).</summary>
    private async Task<TaskItem?> FindAccessibleTask(int id, Guid me, CancellationToken ct)
    {
        var task = await _db.Tasks.FirstOrDefaultAsync(t => t.TaskId == id, ct);
        if (task is null) return null;
        var isMember = await _db.ProjectMembers.AsNoTracking()
            .AnyAsync(m => m.ProjectId == task.ProjectId && m.UserId == me, ct);
        return isMember ? task : null;
    }

    /// <summary>Kết quả phân tích gần nhất đã lưu. 404 nếu task chưa từng được phân tích.</summary>
    [HttpGet("analysis")]
    public async Task<IActionResult> GetLatest(int id, CancellationToken ct)
    {
        if (!TryGetUserId(out var me)) return Unauthorized();
        if (await FindAccessibleTask(id, me, ct) is null) return NotFound();

        var latest = await _db.Set<TaskAiAnalysis>().AsNoTracking()
            .Where(a => a.TaskId == id)
            .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.AnalysisId)
            .FirstOrDefaultAsync(ct);

        return latest is null ? NotFound() : Ok(AnalysisDto.From(latest));
    }

    /// <summary>Gọi AI phân tích task: giờ ước lượng, độ khả thi, các bước gợi ý. Có thể mất 15–60 giây với model local.</summary>
    [HttpPost("analyze")]
    public async Task<IActionResult> Analyze(int id, CancellationToken ct)
    {
        if (!TryGetUserId(out var me)) return Unauthorized();

        var task = await FindAccessibleTask(id, me, ct);
        if (task is null) return NotFound();

        if (string.IsNullOrWhiteSpace(task.Title))
            return BadRequest(new { error = "Task chưa có tiêu đề nên chưa phân tích được." });

        if (TaskAnalyzer.IsTooVague(task.Title!, task.Description))
            return BadRequest(new { error = "Việc này quá chung chung. Hãy thêm mô tả để AI phân tích chính xác hơn." });

        if (!InFlight.TryAdd(id, 0))
            return Conflict(new { error = "AI đang phân tích task này, vui lòng chờ." });

        try
        {
            // Khối lượng việc của người nhận (không tính task đang phân tích). Chưa giao ai thì tính 0.
            var openTasks = task.AssignedToUserId is { } assignee
                ? await _db.Tasks.CountAsync(t => t.AssignedToUserId == assignee && t.TaskId != id && t.Status != TaskRules.Done, ct)
                : 0;

            var input = new AnalyzeInput(task.Title!, task.Description, task.StartDate, task.DueDate, DateTime.UtcNow, openTasks);

            AiAnalysisResult result;
            try
            {
                result = await _analyzer.AnalyzeAsync(input, ct);
            }
            catch (AiException ex) when (ex.Failure == AiFailure.Unavailable)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = ex.Message });
            }
            catch (AiException ex)
            {
                return StatusCode(StatusCodes.Status502BadGateway, new { error = ex.Message });
            }

            var analysis = new TaskAiAnalysis
            {
                TaskId = id,
                EstimatedHours = result.EstimatedHours,
                Feasibility = result.Feasibility,
                Reason = result.Reason,
                StepsJson = JsonSerializer.Serialize(result.Steps),
                Model = _analyzer.ModelName,
                CreatedAt = DateTime.UtcNow
            };
            _db.Set<TaskAiAnalysis>().Add(analysis);

            // Chỉ điền giờ ước lượng khi chưa có, không ghi đè số người dùng đã nhập.
            var hours = _db.Entry(task).Property<decimal?>(AiModel.EstimatedHours);
            if (hours.CurrentValue is null) hours.CurrentValue = result.EstimatedHours;

            await _db.SaveChangesAsync(ct);
            return Ok(AnalysisDto.From(analysis));
        }
        finally
        {
            InFlight.TryRemove(id, out _);
        }
    }
}
