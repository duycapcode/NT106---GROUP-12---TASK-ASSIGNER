using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

public class AnalyzeDraftRequest
{
    [Required, StringLength(200, MinimumLength = 1)]
    public string Title { get; set; } = "";

    [StringLength(4000)]
    public string? Description { get; set; }

    public DateTime? StartDate { get; set; }
    public DateTime? DueDate { get; set; }

    /// <summary>Ngày hôm nay theo giờ của người dùng (frontend gửi lên để tính "còn mấy ngày" đúng múi giờ). Bỏ trống = hôm nay theo UTC.</summary>
    public DateTime? Today { get; set; }

    /// <summary>Số task chưa xong của người được giao.</summary>
    [Range(0, 500)]
    public int OpenTasks { get; set; }

    /// <summary>Việc đã giao cho ai chưa (để code cảnh báo "chưa giao ai").</summary>
    public bool Assigned { get; set; } = true;
}

public record AnalyzeDraftResponse(
    decimal EstimatedHours,
    string Feasibility,
    string Reason,
    IReadOnlyList<string> Steps,
    string Model,
    IReadOnlyList<TaskFlow.Api.Dtos.SolutionDto> Solutions);

/// <summary>
/// Phân tích thẳng nội dung một task do frontend gửi lên, không cần task đã nằm trong database
/// (task trên giao diện hiện còn lưu cục bộ). Không ghi gì vào DB.
/// </summary>
[ApiController]
[Authorize]
[Route("api/ai")]
public class AiController : ControllerBase
{
    /// <summary>Mỗi người chỉ chạy một phân tích tại một thời điểm, tránh bấm liên tục làm nghẽn model local.</summary>
    private static readonly ConcurrentDictionary<string, byte> InFlight = new();

    private readonly TaskAnalyzer _analyzer;

    public AiController(TaskAnalyzer analyzer) => _analyzer = analyzer;

    [HttpPost("analyze")]
    public async Task<IActionResult> Analyze([FromBody] AnalyzeDraftRequest req, CancellationToken ct)
    {
        var user = User.FindFirst("sub")?.Value;
        if (string.IsNullOrEmpty(user)) return Unauthorized();

        if (string.IsNullOrWhiteSpace(req.Title))
            return BadRequest(new { error = "Task chưa có tiêu đề nên chưa phân tích được." });

        if (TaskAnalyzer.IsTooVague(req.Title, req.Description))
            return BadRequest(new { error = "Việc này quá chung chung. Hãy thêm mô tả để AI phân tích chính xác hơn." });

        if (req.StartDate is { } s && req.DueDate is { } d && d < s)
            return BadRequest(new { error = "Hạn chót không được trước ngày bắt đầu." });

        if (!InFlight.TryAdd(user, 0))
            return Conflict(new { error = "AI đang phân tích một việc khác của bạn, vui lòng chờ." });

        try
        {
            var input = new AnalyzeInput(
                req.Title.Trim(), req.Description, req.StartDate, req.DueDate,
                req.Today ?? DateTime.UtcNow, req.OpenTasks);

            var r = await _analyzer.AnalyzeAsync(input, ct);
            var solutions = TaskAnalyzer.DataAdvice(r.EstimatedHours, input, req.Assigned).Concat(r.Solutions)
                .Select(x => new TaskFlow.Api.Dtos.SolutionDto(x.Problem, x.Solution, x.FromData)).ToList();
            return Ok(new AnalyzeDraftResponse(r.EstimatedHours, r.Feasibility, r.Reason, r.Steps, _analyzer.ModelName, solutions));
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
            InFlight.TryRemove(user, out _);
        }
    }
}
