using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

public class GroupAiMessageDto
{
    [Required, StringLength(80)] public string Author { get; set; } = "";
    [Required, StringLength(2000)] public string Text { get; set; } = "";
    public DateTime? At { get; set; }
}

public class GroupAiRequest
{
    /// <summary>summary | plan | ask | message</summary>
    [Required] public string Mode { get; set; } = "";

    /// <summary>Tin nhắn người dùng vừa gửi (đã bỏ phần "@Trợ lý AI"); với mode = message là câu hỏi thêm, có thể để trống.</summary>
    [StringLength(1500)] public string Question { get; set; } = "";

    /// <summary>Tin nhắn cần phân tích (mode = message). Messages là các tin trước nó.</summary>
    public GroupAiMessageDto? Target { get; set; }

    /// <summary>Chủ đề kế hoạch (mode = plan).</summary>
    [StringLength(200)] public string? Topic { get; set; }

    [StringLength(80)] public string? ChannelName { get; set; }

    /// <summary>Các tin gần nhất trong kênh, cũ trước mới sau.</summary>
    [MaxLength(60)] public List<GroupAiMessageDto> Messages { get; set; } = new();

    /// <summary>Danh sách công việc của nhóm do frontend dựng (mode = ask).</summary>
    [StringLength(8000)] public string? Tasks { get; set; }

    /// <summary>Hôm nay theo giờ máy người dùng.</summary>
    public DateTime? Today { get; set; }
}

public record GroupAiResponse(string Text, IReadOnlyList<GroupPlanItem>? Plan, string Model);

/// <summary>Trợ lý AI trong kênh chat nhóm. Chỉ đọc dữ liệu gửi lên, không ghi gì vào DB.</summary>
[ApiController]
[Authorize]
[Route("api/ai")]
public class GroupAssistantController : ControllerBase
{
    /// <summary>Mỗi người một yêu cầu cùng lúc, tránh làm nghẽn model chạy trên CPU.</summary>
    private static readonly ConcurrentDictionary<string, byte> InFlight = new();

    private readonly GroupAssistant _assistant;
    private readonly AiClient _ai;

    public GroupAssistantController(GroupAssistant assistant, AiClient ai)
    {
        _assistant = assistant;
        _ai = ai;
    }

    [HttpPost("group")]
    public async Task<IActionResult> Ask([FromBody] GroupAiRequest req, CancellationToken ct)
    {
        var user = User.FindFirst("sub")?.Value;
        if (string.IsNullOrEmpty(user)) return Unauthorized();

        var mode = req.Mode.Trim().ToLowerInvariant();
        if (mode is not ("summary" or "plan" or "ask" or "message"))
            return BadRequest(new { error = "Mode phải là summary, plan, ask hoặc message." });
        if (mode == "plan" && string.IsNullOrWhiteSpace(req.Topic))
            return BadRequest(new { error = "Hãy cho biết cần lập kế hoạch cho việc gì." });
        if (mode == "ask" && string.IsNullOrWhiteSpace(req.Question))
            return BadRequest(new { error = "Câu hỏi đang trống." });
        if (mode == "message" && string.IsNullOrWhiteSpace(req.Target?.Text))
            return BadRequest(new { error = "Thiếu tin nhắn cần phân tích." });

        if (!InFlight.TryAdd(user, 0))
            return Conflict(new { error = "Trợ lý đang trả lời yêu cầu trước của bạn, vui lòng chờ." });

        try
        {
            var channel = string.IsNullOrWhiteSpace(req.ChannelName) ? "kênh" : req.ChannelName.Trim().TrimStart('#');
            var lines = req.Messages
                .Where(m => !string.IsNullOrWhiteSpace(m.Text))
                .Select(m => new GroupChatLine(m.Author.Trim(), m.Text, m.At))
                .ToList();
            var today = req.Today ?? DateTime.UtcNow;

            var result = mode switch
            {
                "summary" => await _assistant.SummarizeAsync(channel, lines, ct),
                "plan" => await _assistant.PlanAsync(req.Topic!.Trim(), lines, today, ct),
                "message" => await _assistant.ExplainMessageAsync(
                    channel, new GroupChatLine(req.Target!.Author.Trim(), req.Target.Text, req.Target.At), req.Question, lines, today, ct),
                _ => await _assistant.AskAsync(channel, req.Question.Trim(), lines, req.Tasks, today, ct),
            };
            return Ok(new GroupAiResponse(result.Text, result.Plan, _ai.ModelName));
        }
        catch (AiException ex) when (ex.Failure == AiFailure.Unavailable)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = ex.Message });
        }
        catch (AiException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = ex.Message });
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "AI bị ngắt giữa chừng, hãy thử lại." });
        }
        finally
        {
            InFlight.TryRemove(user, out _);
        }
    }
}
