using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskFlow.Api.Data;
using TaskFlow.Api.Models;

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
    [HttpGet]
    public async Task<IActionResult> List(int projectId, int channelId, [FromQuery] int? limit, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var isMember = await db.ProjectMembers
            .AnyAsync(m => m.ProjectId == projectId && m.UserId == userId, ct);
        if (!isMember)
            return NotFound();

        var channelExists = await db.Channels
            .AnyAsync(c => c.ChannelId == channelId && c.ProjectId == projectId, ct);
        if (!channelExists)
            return NotFound("Không tìm thấy kênh.");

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

        // Giữ tư cách thành viên ổn định cho đến khi lưu xong tin nhắn.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var member = await db.ProjectMembers
            .FromSql($"""
                SELECT "Project_Id", "User_Id", "Role"
                FROM public."ProjectMembers"
                WHERE "Project_Id" = {projectId} AND "User_Id" = {userId}
                FOR SHARE
                """)
            .AsNoTracking()
            .Select(m => new { m.Role })
            .SingleOrDefaultAsync(ct);

        if (member is null)
            return NotFound();

        var channel = await db.Channels
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new { c.ChannelId, c.Type })
            .SingleOrDefaultAsync(ct);

        if (channel is null)
            return NotFound("Không tìm thấy kênh.");
        if (channel.Type == "voice")
            return BadRequest("Không thể gửi tin nhắn vào kênh thoại.");
        if (channel.Type == "announcement" && member.Role != "owner")
            return Forbid();

        var content = request.Content?.Trim();
        if (string.IsNullOrEmpty(content))
            return BadRequest("Tin nhắn không được để trống.");
        if (content.Length > 2000)
            return BadRequest("Tin nhắn tối đa 2000 ký tự.");
        if (request.ClientRequestId == Guid.Empty)
            return BadRequest("ClientRequestId không hợp lệ.");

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