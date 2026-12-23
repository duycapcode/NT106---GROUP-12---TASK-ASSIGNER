using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Models;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/tasks/{id:int}")]
public class TaskAnalysisController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly TaskAnalysisService _analysis;

    public TaskAnalysisController(AppDbContext db, TaskAnalysisService analysis)
    {
        _db = db;
        _analysis = analysis;
    }

    private bool TryGetUserId(out Guid userId) =>
        Guid.TryParse(User.FindFirst("sub")?.Value, out userId);

    /// <summary>Xem phân tích cần đúng quyền như xem công việc: còn trong nhóm, không bị cấm, có VIEW_TASKS.</summary>
    public static bool CanView(ProjectAccessContext? access) => access is not null && access.Has("VIEW_TASKS");

    /// <summary>Task nếu người gọi được xem công việc của nhóm, ngược lại null (trả 404, không lộ task có tồn tại).</summary>
    private async Task<TaskItem?> FindAccessibleTask(int id, Guid me, CancellationToken ct)
    {
        var task = await _db.Tasks.FirstOrDefaultAsync(t => t.TaskId == id, ct);
        if (task is null) return null;
        var access = await ProjectAccess.LoadContextAsync(_db, task.ProjectId, me, lockMemberForShare: false, ct);
        return CanView(access) ? task : null;
    }

    /// <summary>Kết quả phân tích gần nhất đã lưu, kèm cảnh báo/giải pháp theo dữ liệu hiện tại.
    /// 404 nếu chưa từng phân tích (pending = true khi AI đang tự phân tích việc này).</summary>
    [HttpGet("analysis")]
    public async Task<IActionResult> GetLatest(int id, CancellationToken ct)
    {
        if (!TryGetUserId(out var me)) return Unauthorized();
        var task = await FindAccessibleTask(id, me, ct);
        if (task is null) return NotFound();

        var latest = await _analysis.LatestAsync(task, ct);
        return latest is null ? NotFound(new { pending = TaskAnalyzer.Busy.ContainsKey(id) }) : Ok(latest);
    }

    /// <summary>Gọi AI phân tích task: giờ ước lượng, độ khả thi, các bước, khó khăn và giải pháp.
    /// Có thể mất 15–60 giây với model local.</summary>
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

        if (!TaskAnalyzer.Busy.TryAdd(id, 0))
            return Conflict(new { error = "AI đang phân tích task này, vui lòng chờ." });

        try
        {
            return Ok(await _analysis.AnalyzeAndSaveAsync(task, ct));
        }
        catch (AiException ex) when (ex.Failure == AiFailure.Unavailable)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = ex.Message });
        }
        catch (AiException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = ex.Message });
        }
        finally
        {
            TaskAnalyzer.Busy.TryRemove(id, out _);
        }
    }
}
