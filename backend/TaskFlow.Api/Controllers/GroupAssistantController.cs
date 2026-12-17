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

    /// <summary>Câu trả lời đã tính sẵn từ dữ liệu công việc (mode = fact): hạn, ai làm, đếm, danh sách.
    /// Model 4B hay đếm/lọc sai nên những câu này không qua AI; bot chỉ đăng lại vào kênh.</summary>
    [StringLength(1500)] public string? Answer { get; set; }

    /// <summary>Hôm nay theo giờ máy người dùng.</summary>
    public DateTime? Today { get; set; }

    /// <summary>Nhóm và kênh trên máy chủ. Có cả hai (và đã cấu hình bot) thì câu trả lời được lưu vào kênh
    /// dưới tên bot "AI TaskFlow" cho cả nhóm thấy.</summary>
    public int? ProjectId { get; set; }
    public int? ChannelId { get; set; }

    /// <summary>Tin bot trả lời vào (mode = message: tin được hỏi) và luồng chứa câu hỏi, nếu có.</summary>
    public int? ReplyToId { get; set; }
    public int? ThreadParentId { get; set; }
}

/// <param name="Saved">Tin của bot đã lưu vào kênh; null nếu không lưu (nhóm cục bộ hoặc chưa cấu hình bot).</param>
public record GroupAiResponse(string Text, IReadOnlyList<GroupPlanItem>? Plan, string Model, ChannelMessageDto? Saved = null);

/// <summary>
/// Trợ lý AI trong kênh chat nhóm. Chỉ ghi vào DB một việc: lưu câu trả lời vào kênh dưới tên bot
/// (khi gửi kèm ProjectId/ChannelId, xem AiChannelBot), sau khi kiểm tra quyền của người hỏi.
/// </summary>
[ApiController]
[Authorize]
[Route("api/ai")]
public class GroupAssistantController : ControllerBase
{
    /// <summary>Mỗi người một yêu cầu cùng lúc, tránh làm nghẽn model chạy trên CPU.</summary>
    private static readonly ConcurrentDictionary<string, byte> InFlight = new();

    private readonly GroupAssistant _assistant;
    private readonly AiClient _ai;
    private readonly AiChannelBot _bot;
    private readonly ILogger<GroupAssistantController> _log;

    public GroupAssistantController(GroupAssistant assistant, AiClient ai, AiChannelBot bot, ILogger<GroupAssistantController> log)
    {
        _assistant = assistant;
        _ai = ai;
        _bot = bot;
        _log = log;
    }

    /// <summary>Hỏi AI rồi soát câu trả lời với danh sách việc đã gửi (AnswerCheck): sai thì hỏi lại một lần
    /// kèm chỉ chỗ sai; vẫn sai thì trả câu báo "chưa chắc" thay vì để bot đăng câu bịa cho cả nhóm.</summary>
    private async Task<GroupAiResult> AskCheckedAsync(
        string channel, string question, List<GroupChatLine> lines, string? tasks, DateTime today, CancellationToken ct)
    {
        var facts = AnswerCheck.ParseTasks(tasks);
        var people = lines.Select(l => l.Author).Distinct().ToList();
        var result = await _assistant.AskAsync(channel, question, lines, tasks, today, ct);
        var issues = AnswerCheck.Check(result.Text, question, facts, people, today);
        if (issues.Count == 0) return result;

        _log.LogInformation("Câu trả lời AI không khớp dữ liệu, hỏi lại: {Issues}", string.Join("; ", issues));
        var retry = await _assistant.AskAsync(channel, question + "\n" + AnswerCheck.RetryNote(issues), lines, tasks, today, ct);
        var again = AnswerCheck.Check(retry.Text, question, facts, people, today);
        if (again.Count == 0) return retry;
        _log.LogInformation("Hỏi lại vẫn sai, không đăng câu trả lời của AI: {Issues}", string.Join("; ", again));
        return new GroupAiResult(AnswerCheck.UnsureText(again), null);
    }

    /// <summary>Thông tin bot cho frontend (để nhận ra tin của bot khi tải lịch sử kênh).</summary>
    [HttpGet("bot")]
    public async Task<IActionResult> Bot(CancellationToken ct) =>
        Ok(new { userId = await _bot.BotIdAsync(ct), name = GroupAssistant.BotName });

    [HttpPost("group")]
    public async Task<IActionResult> Ask([FromBody] GroupAiRequest req, CancellationToken ct)
    {
        var user = User.FindFirst("sub")?.Value;
        if (string.IsNullOrEmpty(user)) return Unauthorized();

        var mode = req.Mode.Trim().ToLowerInvariant();
        if (mode is not ("summary" or "plan" or "ask" or "message" or "fact"))
            return BadRequest(new { error = "Mode phải là summary, plan, ask, message hoặc fact." });
        if (mode == "fact" && string.IsNullOrWhiteSpace(req.Answer))
            return BadRequest(new { error = "Thiếu câu trả lời." });
        if (mode == "plan" && string.IsNullOrWhiteSpace(req.Topic))
            return BadRequest(new { error = "Hãy cho biết cần lập kế hoạch cho việc gì." });
        if (mode == "ask" && string.IsNullOrWhiteSpace(req.Question))
            return BadRequest(new { error = "Câu hỏi đang trống." });
        if (mode == "message" && string.IsNullOrWhiteSpace(req.Target?.Text))
            return BadRequest(new { error = "Thiếu tin nhắn cần phân tích." });

        if (req.ProjectId.HasValue != req.ChannelId.HasValue)
            return BadRequest(new { error = "Cần gửi cả ProjectId và ChannelId." });
        if ((req.ReplyToId ?? req.ThreadParentId) is not null && req.ChannelId is null)
            return BadRequest(new { error = "ReplyToId/ThreadParentId cần đi kèm ProjectId và ChannelId." });
        if (!Guid.TryParse(user, out var userId)) return Unauthorized();

        // Kiểm tra quyền trước khi gọi AI (AI chạy CPU mất vài chục giây)
        Guid? botId = null;
        if (req.ProjectId is int pid && req.ChannelId is int cid)
        {
            if (await _bot.CheckAsync(userId, pid, cid, req.ReplyToId, req.ThreadParentId, ct) is { } denied)
                return StatusCode(denied.Status, new { error = denied.Error });
            botId = await _bot.BotIdAsync(ct);
        }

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
                "fact" => new GroupAiResult(req.Answer!.Trim(), null),
                "summary" => await _assistant.SummarizeAsync(channel, lines, ct),
                "plan" => await _assistant.PlanAsync(req.Topic!.Trim(), lines, today, ct),
                "message" => await _assistant.ExplainMessageAsync(
                    channel, new GroupChatLine(req.Target!.Author.Trim(), req.Target.Text, req.Target.At), req.Question, lines, today, ct),
                _ => await AskCheckedAsync(channel, req.Question.Trim(), lines, req.Tasks, today, ct),
            };
            ChannelMessageDto? saved = null;
            if (botId is Guid bot && req.ProjectId is int projectId && req.ChannelId is int channelId)
            {
                // Trả lời đúng vào tin được hỏi thì không cần trích lại; kế hoạch thành thẻ "plan"
                var content = GroupAssistant.ForChannel(mode, result, req.Target?.Author,
                    req.ReplyToId is null ? req.Target?.Text : null, req.Topic, planAsText: false);
                // Không dùng token của người dùng (có thể đã huỷ) để khỏi mất câu trả lời đã tạo xong
                saved = await _bot.PostAsync(bot, projectId, channelId, content,
                    AiChannelBot.PlanEmbed(req.Topic, result.Plan), req.ReplyToId, req.ThreadParentId, CancellationToken.None);
            }
            return Ok(new GroupAiResponse(result.Text, result.Plan, _ai.ModelName, saved));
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
