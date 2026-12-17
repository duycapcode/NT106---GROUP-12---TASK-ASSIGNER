using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskFlow.Api.Data;
using TaskFlow.Api.Hubs;
using TaskFlow.Api.Models;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CreateChannelCategoryRequest(string? Name);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CreateProjectChannelRequest(
    string? Name,
    string Type = "text",
    int? CategoryId = null,
    string? Topic = null,
    bool IsPrivate = false,
    int[]? AllowedRoleIds = null,
    bool AiAccess = true
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateProjectChannelRequest(
    string? Name = null,
    string? Topic = null,
    bool? IsPrivate = null,
    int[]? AllowedRoleIds = null,
    bool? AiAccess = null,
    int? CategoryId = null
);

[ApiController]
[Authorize]
[Route("api/projects/{projectId:int}")]
public class ProjectChannelsController(AppDbContext db, IHubContext<ChatHub> hub) : ControllerBase
{
    private static object ToDto(ProjectChannel c, int[] allowedRoleIds) => new
    {
        c.ChannelId,
        c.Name,
        c.Type,
        c.CategoryId,
        c.Topic,
        c.IsPrivate,
        AllowedRoleIds = allowedRoleIds,
        c.AiAccess,
        c.Position
    };

    [HttpPost("categories")]
    public async Task<IActionResult> CreateCategory(
        int projectId, CreateChannelCategoryRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 30)
            return BadRequest("Tên danh mục cần từ 1 đến 30 ký tự.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("MANAGE_CHANNELS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền tạo danh mục.");

        var nextPos = (await db.ChannelCategories
            .Where(c => c.ProjectId == projectId)
            .MaxAsync(c => (int?)c.Position, ct) ?? -1) + 1;

        var category = new ChannelCategory
        {
            ProjectId = projectId,
            Name = name,
            Position = nextPos
        };

        db.ChannelCategories.Add(category);
        ProjectAccess.AddAudit(db, projectId, userId, "đã tạo danh mục", name, "folder");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);

        return StatusCode(StatusCodes.Status201Created, new
        {
            category.CategoryId,
            category.Name,
            category.Position
        });
    }

    [HttpPost("channels")]
    public async Task<IActionResult> CreateChannel(
        int projectId, CreateProjectChannelRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var type = request.Type?.Trim() ?? "text";
        if (type == "voice")
            return BadRequest("Gọi thoại là tính năng mở rộng, sẽ có trong phiên bản sau.");
        if (type is not ("text" or "announcement"))
            return BadRequest("Loại kênh không hợp lệ.");

        var name = ProjectAccess.NormalizeChannelName(request.Name, type);
        if (string.IsNullOrEmpty(name))
            return BadRequest("Vui lòng nhập tên kênh hợp lệ.");

        var topic = (request.Topic ?? "").Trim();
        if (topic.Length > 120)
            return BadRequest("Chủ đề kênh tối đa 120 ký tự.");

        var allowedIds = (request.AllowedRoleIds ?? []).Distinct().ToArray();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("MANAGE_CHANNELS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền tạo kênh.");

        if (request.CategoryId is int catId &&
            !await db.ChannelCategories.AnyAsync(c => c.ProjectId == projectId && c.CategoryId == catId, ct))
        {
            return BadRequest("Danh mục không thuộc nhóm này.");
        }

        if (request.IsPrivate && allowedIds.Length > 0)
        {
            var validCount = await db.ProjectRoles.CountAsync(
                r => r.ProjectId == projectId && !r.IsDefault && !r.IsManaged && allowedIds.Contains(r.RoleId), ct);
            if (validCount != allowedIds.Length)
                return BadRequest("Có vai trò không thuộc nhóm này.");
        }

        if (await db.Channels.AnyAsync(c => c.ProjectId == projectId && c.Name == name, ct))
            return Conflict("Đã có kênh trùng tên.");

        var nextPos = (await db.Channels
            .Where(c => c.ProjectId == projectId)
            .MaxAsync(c => (int?)c.Position, ct) ?? -1) + 1;

        var channel = new ProjectChannel
        {
            ProjectId = projectId,
            CategoryId = request.CategoryId,
            Name = name,
            Type = type,
            Topic = topic,
            IsPrivate = request.IsPrivate,
            AiAccess = request.AiAccess,
            Position = nextPos
        };

        db.Channels.Add(channel);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (
            ex.InnerException is PostgresException pg &&
            pg.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Conflict("Đã có kênh trùng tên.");
        }

        if (request.IsPrivate && allowedIds.Length > 0)
        {
            foreach (var roleId in allowedIds)
            {
                db.ChannelAllowedRoles.Add(new ChannelAllowedRole
                {
                    ChannelId = channel.ChannelId,
                    RoleId = roleId
                });
            }
        }

        ProjectAccess.AddAudit(db, projectId, userId, "đã tạo kênh", $"#{channel.Name}", "hash");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);

        return StatusCode(StatusCodes.Status201Created, ToDto(channel, request.IsPrivate ? allowedIds : []));
    }

    [HttpPut("channels/{channelId:int}")]
    public async Task<IActionResult> UpdateChannel(
        int projectId, int channelId, UpdateProjectChannelRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("MANAGE_CHANNELS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền sửa kênh.");

        var channel = await db.Channels
            .SingleOrDefaultAsync(c => c.ProjectId == projectId && c.ChannelId == channelId, ct);
        if (channel is null)
            return NotFound("Không tìm thấy kênh.");

        if (request.Name is not null)
        {
            var normalized = ProjectAccess.NormalizeChannelName(request.Name, channel.Type);
            if (string.IsNullOrEmpty(normalized))
                return BadRequest("Vui lòng nhập tên kênh hợp lệ.");

            if (!string.Equals(normalized, channel.Name, StringComparison.Ordinal) &&
                await db.Channels.AnyAsync(c => c.ProjectId == projectId && c.ChannelId != channelId && c.Name == normalized, ct))
            {
                return Conflict("Đã có kênh trùng tên.");
            }
            channel.Name = normalized;
        }

        if (request.Topic is not null)
        {
            var topic = request.Topic.Trim();
            if (topic.Length > 120)
                return BadRequest("Chủ đề kênh tối đa 120 ký tự.");
            channel.Topic = channel.Type == "voice" ? "" : topic;
        }

        if (request.CategoryId is int catId)
        {
            if (!await db.ChannelCategories.AnyAsync(c => c.ProjectId == projectId && c.CategoryId == catId, ct))
                return BadRequest("Danh mục không thuộc nhóm này.");
            channel.CategoryId = catId;
        }

        if (request.AiAccess is bool aiAccess)
            channel.AiAccess = channel.Type != "voice" && aiAccess;

        if (request.IsPrivate is bool isPrivate)
            channel.IsPrivate = isPrivate;

        int[] finalAllowedIds;
        if (!channel.IsPrivate)
        {
            await db.ChannelAllowedRoles.Where(ar => ar.ChannelId == channelId).ExecuteDeleteAsync(ct);
            finalAllowedIds = [];
        }
        else if (request.AllowedRoleIds is not null)
        {
            var allowedIds = request.AllowedRoleIds.Distinct().ToArray();
            if (allowedIds.Length > 0)
            {
                var validCount = await db.ProjectRoles.CountAsync(
                    r => r.ProjectId == projectId && !r.IsDefault && !r.IsManaged && allowedIds.Contains(r.RoleId), ct);
                if (validCount != allowedIds.Length)
                    return BadRequest("Có vai trò không thuộc nhóm này.");
            }

            await db.ChannelAllowedRoles.Where(ar => ar.ChannelId == channelId).ExecuteDeleteAsync(ct);
            foreach (var roleId in allowedIds)
            {
                db.ChannelAllowedRoles.Add(new ChannelAllowedRole
                {
                    ChannelId = channelId,
                    RoleId = roleId
                });
            }
            finalAllowedIds = allowedIds;
        }
        else
        {
            finalAllowedIds = await db.ChannelAllowedRoles
                .AsNoTracking()
                .Where(ar => ar.ChannelId == channelId)
                .Select(ar => ar.RoleId)
                .ToArrayAsync(ct);
        }

        ProjectAccess.AddAudit(
            db,
            projectId,
            userId,
            "đã cập nhật kênh",
            channel.Type == "voice" ? channel.Name : $"#{channel.Name}",
            "settings");

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (
            ex.InnerException is PostgresException pg &&
            pg.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Conflict("Đã có kênh trùng tên.");
        }

        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);
        return Ok(ToDto(channel, finalAllowedIds));
    }

    [HttpDelete("channels/{channelId:int}")]
    public async Task<IActionResult> DeleteChannel(int projectId, int channelId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("MANAGE_CHANNELS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền xoá kênh.");

        var channels = await db.Channels
            .FromSql($"""
                SELECT *
                FROM public."Channels"
                WHERE "Project_Id" = {projectId}
                ORDER BY "Channel_Id"
                FOR UPDATE
                """)
            .AsNoTracking()
            .Select(c => new { c.ChannelId, c.Name, c.Type })
            .ToListAsync(ct);

        var channel = channels.SingleOrDefault(c => c.ChannelId == channelId);
        if (channel is null)
            return NotFound("Không tìm thấy kênh.");

        if (channel.Type != "voice" && channels.Count(c => c.Type != "voice") <= 1)
            return BadRequest("Nhóm cần ít nhất một kênh văn bản.");

        await db.ProjectMessages.Where(m => m.ChannelId == channelId).ExecuteDeleteAsync(ct);
        await db.ChannelAllowedRoles.Where(ar => ar.ChannelId == channelId).ExecuteDeleteAsync(ct);
        await db.Channels.Where(c => c.ChannelId == channelId && c.ProjectId == projectId).ExecuteDeleteAsync(ct);

        ProjectAccess.AddAudit(
            db,
            projectId,
            userId,
            "đã xoá kênh",
            channel.Type == "voice" ? channel.Name : $"#{channel.Name}",
            "trash");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);

        return NoContent();
    }
}
