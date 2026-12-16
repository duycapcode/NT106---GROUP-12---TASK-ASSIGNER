using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaskFlow.Api.Data;
using TaskFlow.Api.Models;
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

    /// <summary>Nhóm và kênh trên máy chủ. Có cả hai (và đã cấu hình bot) thì câu trả lời được lưu vào kênh
    /// dưới tên bot "AI TaskFlow" cho cả nhóm thấy.</summary>
    public int? ProjectId { get; set; }
    public int? ChannelId { get; set; }
}

/// <param name="Saved">Tin của bot đã lưu vào kênh; null nếu không lưu (nhóm cục bộ hoặc chưa cấu hình bot).</param>
public record GroupAiResponse(string Text, IReadOnlyList<GroupPlanItem>? Plan, string Model, ChannelMessageDto? Saved = null);

/// <summary>
/// Trợ lý AI trong kênh chat nhóm. Chỉ ghi vào DB một việc: lưu câu trả lời vào kênh dưới tên bot
/// (khi gửi kèm ProjectId/ChannelId), sau khi kiểm tra người hỏi được gửi tin và dùng AI trong kênh đó.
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
    private readonly AppDbContext _db;
    private readonly AiOptions _opt;

    public GroupAssistantController(GroupAssistant assistant, AiClient ai, AppDbContext db, IOptions<AiOptions> opt)
    {
        _assistant = assistant;
        _ai = ai;
        _db = db;
        _opt = opt.Value;
    }

    /// <summary>Tài khoản bot đã cấu hình và có trong bảng Users chưa.</summary>
    private async Task<Guid?> BotIdAsync(CancellationToken ct) =>
        Guid.TryParse(_opt.BotUserId, out var id) && await _db.Users.AnyAsync(u => u.UserId == id, ct) ? id : null;

    /// <summary>Thông tin bot cho frontend (để nhận ra tin của bot khi tải lịch sử kênh).</summary>
    [HttpGet("bot")]
    public async Task<IActionResult> Bot(CancellationToken ct) =>
        Ok(new { userId = await BotIdAsync(ct), name = GroupAssistant.BotName });

    /// <summary>Người hỏi có được để bot trả lời công khai trong kênh này không. null = được.</summary>
    private async Task<IActionResult?> CheckPostAccessAsync(Guid userId, int projectId, int channelId, CancellationToken ct)
    {
        var access = await ProjectAccess.LoadContextAsync(_db, projectId, userId, lockMemberForShare: false, ct);
        if (access is null) return NotFound(new { error = "Không tìm thấy nhóm." });
        var ch = await _db.Channels.AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new { c.Type, c.IsPrivate, c.AiAccess, AllowedRoleIds = c.AllowedRoles.Select(r => r.RoleId).ToList() })
            .SingleOrDefaultAsync(ct);
        if (ch is null) return NotFound(new { error = "Không tìm thấy kênh." });
        if (!access.CanSeeChannel(ch.IsPrivate, ch.AllowedRoleIds)) return StatusCode(403, new { error = "Bạn không có quyền xem kênh này." });
        if (ch.Type == "voice" || !ch.AiAccess) return StatusCode(403, new { error = "Kênh này chưa bật Trợ lý AI." });
        if (access.IsTimedOut) return StatusCode(403, new { error = "Bạn đang bị tạm khoá chat trong nhóm này." });
        if (!access.Has("SEND_MESSAGES") || !access.Has("USE_AI")) return StatusCode(403, new { error = "Bạn chưa có quyền dùng Trợ lý AI trong kênh này." });
        if (ch.Type == "announcement" && !access.Has("MANAGE_CHANNELS")) return StatusCode(403, new { error = "Chỉ người quản lý kênh mới đăng được thông báo." });
        return null;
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

        if (req.ProjectId.HasValue != req.ChannelId.HasValue)
            return BadRequest(new { error = "Cần gửi cả ProjectId và ChannelId." });
        if (!Guid.TryParse(user, out var userId)) return Unauthorized();

        // Kiểm tra quyền trước khi gọi AI (AI chạy CPU mất vài chục giây)
        Guid? botId = null;
        if (req.ProjectId is int pid && req.ChannelId is int cid)
        {
            if (await CheckPostAccessAsync(userId, pid, cid, ct) is { } denied) return denied;
            botId = await BotIdAsync(ct);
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
                "summary" => await _assistant.SummarizeAsync(channel, lines, ct),
                "plan" => await _assistant.PlanAsync(req.Topic!.Trim(), lines, today, ct),
                "message" => await _assistant.ExplainMessageAsync(
                    channel, new GroupChatLine(req.Target!.Author.Trim(), req.Target.Text, req.Target.At), req.Question, lines, today, ct),
                _ => await _assistant.AskAsync(channel, req.Question.Trim(), lines, req.Tasks, today, ct),
            };
            ChannelMessageDto? saved = null;
            if (botId is Guid bot && req.ProjectId is int projectId && req.ChannelId is int channelId)
            {
                var content = GroupAssistant.ForChannel(mode, result, req.Target?.Author, req.Target?.Text, req.Topic);
                var msg = new ProjectMessage { ProjectId = projectId, ChannelId = channelId, SentByUserId = bot, Content = content };
                _db.ProjectMessages.Add(msg);
                // Không dùng token của người dùng (có thể đã huỷ) để khỏi mất câu trả lời đã tạo xong
                await _db.SaveChangesAsync(CancellationToken.None);
                saved = new ChannelMessageDto(msg.MessageId, msg.ProjectId, msg.ChannelId, bot, GroupAssistant.BotName,
                    msg.Content, msg.SendAt, null);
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
