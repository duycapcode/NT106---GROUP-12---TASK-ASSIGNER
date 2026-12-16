using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskFlow.Api.Data;
using TaskFlow.Api.Models;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

public record CreateChannelMessageRequest(string? Content, Guid? ClientRequestId = null);

public record ChannelMessageDto(
    int MessageId,
    int ProjectId,
    int ChannelId,
    Guid AuthorId,
    string AuthorUsername,
    string Content,
    DateTime SendAt,
    Guid? ClientRequestId
);

[ApiController]
[Authorize]
[Route("api/projects/{projectId:int}/channels/{channelId:int}/messages")]
public class ChannelMessagesController(AppDbContext db) : ControllerBase
{
    private static readonly Regex LinkPattern = new(@"(https?://|www\.)\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MentionPattern = new(@"@\S", RegexOptions.Compiled);

    [HttpGet]
    public async Task<IActionResult> List(int projectId, int channelId, [FromQuery] int? limit, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: false, ct);
        if (access is null)
            return NotFound();

        var channel = await db.Channels
            .AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new
            {
                c.ChannelId,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (channel is null)
            return NotFound("Không tìm thấy kênh.");
        if (!access.CanSeeChannel(channel.IsPrivate, channel.AllowedRoleIds))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền xem kênh này.");

        var take = Math.Clamp(limit ?? 100, 1, 200);

        var items = await db.ProjectMessages
            .Where(m => m.ProjectId == projectId && m.ChannelId == channelId)
            .OrderByDescending(m => m.SendAt)
            .ThenByDescending(m => m.MessageId)
            .Take(take)
            .Select(m => new ChannelMessageDto(
                m.MessageId,
                m.ProjectId,
                m.ChannelId,
                m.SentByUserId,
                m.SentByUser.Username,
                m.Content,
                m.SendAt,
                m.ClientRequestId
            ))
            .ToListAsync(ct);

        items.Reverse();
        return Ok(items);
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        int projectId,
        int channelId,
        CreateChannelMessageRequest request,
        CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        // Giữ tư cách thành viên và vai trò ổn định cho đến khi lưu xong tin nhắn.
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (access.IsTimedOut)
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn đang bị tạm khoá chat trong nhóm này.");

        var channel = await db.Channels
            .AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new
            {
                c.ChannelId,
                c.Type,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (channel is null)
            return NotFound("Không tìm thấy kênh.");
        if (!access.CanSeeChannel(channel.IsPrivate, channel.AllowedRoleIds))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền xem kênh này.");
        if (channel.Type == "voice")
            return BadRequest("Không thể gửi tin nhắn vào kênh thoại.");
        if (!access.Has("SEND_MESSAGES"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền gửi tin nhắn.");
        if (channel.Type == "announcement" && !access.Has("MANAGE_CHANNELS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Chỉ người quản lý kênh mới đăng được thông báo.");

        var content = request.Content?.Trim();
        if (string.IsNullOrEmpty(content))
            return BadRequest("Tin nhắn không được để trống.");
        if (content.Length > 2000)
            return BadRequest("Tin nhắn tối đa 2000 ký tự.");
        if (request.ClientRequestId == Guid.Empty)
            return BadRequest("ClientRequestId không hợp lệ.");
        if (content.Contains("@everyone", StringComparison.Ordinal) && !access.Has("MENTION_EVERYONE"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền nhắc @everyone.");

        var automod = await db.Projects
            .AsNoTracking()
            .Where(p => p.ProjectId == projectId)
            .Select(p => new
            {
                p.AutomodEnabled,
                p.AutomodBlockedWords,
                p.AutomodBlockLinks,
                p.AutomodMaxMentions
            })
            .SingleOrDefaultAsync(ct);

        if (automod is { AutomodEnabled: true })
        {
            var vi = new CultureInfo("vi-VN");
            var lower = content.ToLower(vi);
            var blockedWord = automod.AutomodBlockedWords
                .FirstOrDefault(w => !string.IsNullOrWhiteSpace(w) && lower.Contains(w.ToLower(vi), StringComparison.Ordinal));
            if (blockedWord is not null)
                return BadRequest($"Tin nhắn bị chặn bởi bộ lọc: chứa từ “{blockedWord}”.");
            if (automod.AutomodBlockLinks && LinkPattern.IsMatch(content))
                return BadRequest("Nhóm này không cho phép gửi liên kết.");
            if (MentionPattern.Matches(content).Count > automod.AutomodMaxMentions)
                return BadRequest($"Tối đa {automod.AutomodMaxMentions} lượt nhắc trong một tin.");
        }

        if (request.ClientRequestId is Guid reqId)
        {
            var existing = await FindByRequestAsync(projectId, channelId, userId, reqId, ct);
            if (existing is not null)
                return Ok(existing);
        }

        var message = new ProjectMessage
        {
            ProjectId = projectId,
            ChannelId = channelId,
            SentByUserId = userId,
            Content = content,
            ClientRequestId = request.ClientRequestId
        };

        db.ProjectMessages.Add(message);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (
            request.ClientRequestId is Guid dupReqId &&
            ex.InnerException is PostgresException pg &&
            pg.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            db.Entry(message).State = EntityState.Detached;
            var existing = await FindByRequestAsync(projectId, channelId, userId, dupReqId, ct);
            if (existing is not null)
                return Ok(existing);
            throw;
        }

        await tx.CommitAsync(ct);

        var username = await db.Users
            .Where(u => u.UserId == userId)
            .Select(u => u.Username)
            .SingleOrDefaultAsync(ct) ?? "user";

        var dto = new ChannelMessageDto(
            message.MessageId,
            message.ProjectId,
            message.ChannelId,
            message.SentByUserId,
            username,
            message.Content,
            message.SendAt,
            message.ClientRequestId
        );

        return StatusCode(StatusCodes.Status201Created, dto);
    }

    private Task<ChannelMessageDto?> FindByRequestAsync(
        int projectId,
        int channelId,
        Guid userId,
        Guid clientRequestId,
        CancellationToken ct)
    {
        return db.ProjectMessages
            .Where(m =>
                m.ProjectId == projectId &&
                m.ChannelId == channelId &&
                m.SentByUserId == userId &&
                m.ClientRequestId == clientRequestId)
            .Select(m => new ChannelMessageDto(
                m.MessageId,
                m.ProjectId,
                m.ChannelId,
                m.SentByUserId,
                m.SentByUser.Username,
                m.Content,
                m.SendAt,
                m.ClientRequestId
            ))
            .SingleOrDefaultAsync(ct);
    }
}
