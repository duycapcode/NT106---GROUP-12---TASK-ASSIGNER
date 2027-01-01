using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaskFlow.Api.Controllers;
using TaskFlow.Api.Data;
using TaskFlow.Api.Hubs;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Services;

/// <summary>
/// Bot "AI TaskFlow" (tài khoản tạo bằng Data/sql/002_ai_bot_user.sql): đăng câu trả lời của Trợ lý AI
/// vào kênh chat nhóm như một tin nhắn thường, cả nhóm thấy ngay qua SignalR và vẫn còn khi tải lại.
/// </summary>
public class AiChannelBot
{
    private readonly AppDbContext _db;
    private readonly IHubContext<ChatHub> _hub;
    private readonly AiOptions _opt;

    public AiChannelBot(AppDbContext db, IHubContext<ChatHub> hub, IOptions<AiOptions> opt)
    {
        _db = db;
        _hub = hub;
        _opt = opt.Value;
    }

    /// <summary>Id bot nếu đã cấu hình và có trong bảng Users.</summary>
    public async Task<Guid?> BotIdAsync(CancellationToken ct) =>
        Guid.TryParse(_opt.BotUserId, out var id) && await _db.Users.AnyAsync(u => u.UserId == id, ct) ? id : null;

    /// <summary>
    /// Người hỏi có được để bot trả lời công khai trong kênh này không (giống quyền gửi tin của nhóm,
    /// thêm quyền USE_AI và kênh phải bật AI). null = được; không thì (mã HTTP, lý do).
    /// </summary>
    public async Task<(int Status, string Error)?> CheckAsync(
        Guid userId, int projectId, int channelId, int? replyToId, int? threadParentId, CancellationToken ct)
    {
        var access = await ProjectAccess.LoadContextAsync(_db, projectId, userId, lockMemberForShare: false, ct);
        if (access is null) return (404, "Không tìm thấy nhóm.");
        var ch = await _db.Channels.AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new { c.Type, c.IsPrivate, c.AiAccess, AllowedRoleIds = c.AllowedRoles.Select(r => r.RoleId).ToList() })
            .SingleOrDefaultAsync(ct);
        if (ch is null) return (404, "Không tìm thấy kênh.");
        if (!access.CanSeeChannel(ch.IsPrivate, ch.AllowedRoleIds)) return (403, "Bạn không có quyền xem kênh này.");
        if (ch.Type == "voice" || !ch.AiAccess) return (403, "Kênh này chưa bật Trợ lý nhóm.");
        if (access.IsTimedOut) return (403, "Bạn đang bị tạm khoá chat trong nhóm này.");
        if (!access.Has("SEND_MESSAGES") || !access.Has("USE_AI")) return (403, "Bạn chưa có quyền dùng Trợ lý nhóm trong kênh này.");
        if (ch.Type == "announcement" && !access.Has("MANAGE_CHANNELS")) return (403, "Chỉ người quản lý kênh mới đăng được thông báo.");

        var inChannel = _db.ProjectMessages.AsNoTracking().Where(m => m.ProjectId == projectId && m.ChannelId == channelId);
        if (replyToId is int r && !await inChannel.AnyAsync(m => m.MessageId == r, ct))
            return (400, "Tin nhắn được trả lời không thuộc kênh này.");
        if (threadParentId is int t && !await inChannel.AnyAsync(m => m.MessageId == t && m.ThreadParentId == null, ct))
            return (400, "Luồng không thuộc kênh này.");
        return null;
    }

    /// <summary>Lưu câu trả lời thành tin của bot (kế hoạch thành thẻ "plan") rồi phát cho cả kênh.</summary>
    public async Task<ChannelMessageDto> PostAsync(
        Guid botId, int projectId, int channelId, string content, string? embedJson,
        int? replyToId, int? threadParentId, CancellationToken ct)
    {
        var msg = new ProjectMessage
        {
            ProjectId = projectId,
            ChannelId = channelId,
            SentByUserId = botId,
            Content = content.Length <= 2000 ? content : content[..1999] + "…",
            EmbedJson = embedJson,
            ReplyToMessageId = replyToId,
            ThreadParentId = threadParentId,
        };
        _db.ProjectMessages.Add(msg);
        await _db.SaveChangesAsync(ct);

        var dto = new ChannelMessageDto(
            msg.MessageId, msg.ProjectId, msg.ChannelId, botId, GroupAssistant.BotName, msg.Content, msg.SendAt,
            null, replyToId, threadParentId, false, false, null, [], [], ChannelMessagesController.ParseEmbed(embedJson));

        var ch = await _db.Channels.AsNoTracking()
            .Where(c => c.ChannelId == channelId)
            .Select(c => new { c.IsPrivate, AllowedRoleIds = c.AllowedRoles.Select(r => r.RoleId).ToList() })
            .SingleAsync(ct);
        await ChatHub.BroadcastChannelEventAsync(_hub, _db, projectId, ch.IsPrivate, ch.AllowedRoleIds, "MessageCreated", dto, ct);
        return dto;
    }

    /// <summary>Thẻ kế hoạch giống thẻ "plan" của frontend (MessageEmbed).</summary>
    public static string? PlanEmbed(string? topic, IReadOnlyList<GroupPlanItem>? plan) =>
        plan is { Count: > 0 }
            ? JsonSerializer.Serialize(new
            {
                type = "plan",
                title = $"Kế hoạch: {topic}",
                items = plan.Select(p => new { title = p.Title, due = p.Due, priority = p.Priority, existing = p.Existing }),
            })
            : null;
}
