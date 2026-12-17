using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Hubs;
using TaskFlow.Api.Models;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateNicknameRequest(string? Nickname);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record TimeoutMemberRequest(int Minutes);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record BanMemberRequest(Guid UserId, string? Reason = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateAutomodRequest(
    bool Enabled,
    string[]? BlockedWords,
    bool BlockLinks,
    int MaxMentions
);

[ApiController]
[Authorize]
[Route("api/projects/{projectId:int}")]
public class ProjectModerationController(AppDbContext db, IHubContext<ChatHub> hub) : ControllerBase
{
    private async Task<int> ComputeTargetTopPositionAsync(
        int projectId, Guid targetUserId, bool targetIsOwner, IReadOnlyList<ProjectRole> roles, CancellationToken ct)
    {
        if (targetIsOwner) return -1;
        var assignedIds = await db.ProjectMemberRoles
            .AsNoTracking()
            .Where(mr => mr.ProjectId == projectId && mr.UserId == targetUserId)
            .Select(mr => mr.RoleId)
            .ToListAsync(ct);
        var byId = roles.ToDictionary(r => r.RoleId);
        var defaultPos = roles.FirstOrDefault(r => r.IsDefault)?.Position ?? int.MaxValue;
        return ProjectAccess.ComputeMemberTopPosition(false, assignedIds, byId, defaultPos);
    }

    [HttpPut("members/{targetUserId:guid}/nickname")]
    public async Task<IActionResult> UpdateNickname(
        int projectId, Guid targetUserId, UpdateNicknameRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var trimmed = request.Nickname?.Trim();
        if (trimmed is { Length: > 32 })
            return BadRequest("Biệt danh tối đa 32 ký tự.");
        var clean = string.IsNullOrEmpty(trimmed) ? null : trimmed;

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();

        var target = await db.ProjectMembers
            .SingleOrDefaultAsync(m => m.ProjectId == projectId && m.UserId == targetUserId &&
                !db.ProjectBans.Any(b => b.ProjectId == projectId && b.UserId == targetUserId), ct);
        if (target is null)
            return NotFound("Không tìm thấy thành viên.");

        if (targetUserId != userId)
        {
            var targetTop = await ComputeTargetTopPositionAsync(
                projectId, targetUserId, target.Role == "owner", access.Roles, ct);
            if (!access.CanModerate(targetUserId, target.Role == "owner", targetTop))
                return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền đổi biệt danh người này.");
        }

        var username = await db.Users
            .AsNoTracking()
            .Where(u => u.UserId == targetUserId)
            .Select(u => u.Username)
            .SingleOrDefaultAsync(ct);

        target.Nickname = clean;
        ProjectAccess.AddAudit(
            db,
            projectId,
            userId,
            "đã đổi biệt danh",
            clean ?? ProjectAccess.SafeTargetName(username, targetUserId),
            "pencil");

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);

        return Ok(new { UserId = targetUserId, Nickname = clean });
    }

    [HttpPut("members/{targetUserId:guid}/timeout")]
    public async Task<IActionResult> UpdateTimeout(
        int projectId, Guid targetUserId, TimeoutMemberRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();
        if (request.Minutes < 0 || request.Minutes > 40320)
            return BadRequest("Thời gian tạm khoá cần từ 0 đến 40320 phút.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();

        var target = await db.ProjectMembers
            .SingleOrDefaultAsync(m => m.ProjectId == projectId && m.UserId == targetUserId &&
                !db.ProjectBans.Any(b => b.ProjectId == projectId && b.UserId == targetUserId), ct);
        if (target is null)
            return NotFound("Không tìm thấy thành viên.");

        var targetTop = await ComputeTargetTopPositionAsync(
            projectId, targetUserId, target.Role == "owner", access.Roles, ct);
        if (!access.CanModerate(targetUserId, target.Role == "owner", targetTop))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền tạm khoá thành viên này.");

        var username = await db.Users
            .AsNoTracking()
            .Where(u => u.UserId == targetUserId)
            .Select(u => u.Username)
            .SingleOrDefaultAsync(ct);

        target.TimeoutUntil = request.Minutes > 0
            ? DateTime.UtcNow.AddMinutes(request.Minutes)
            : null;

        ProjectAccess.AddAudit(
            db,
            projectId,
            userId,
            request.Minutes > 0 ? $"đã tạm khoá {request.Minutes} phút" : "đã gỡ tạm khoá",
            ProjectAccess.SafeTargetName(username, targetUserId),
            "clock");

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);

        return Ok(new { UserId = targetUserId, target.TimeoutUntil });
    }

    [HttpDelete("members/{targetUserId:guid}")]
    public async Task<IActionResult> KickMember(int projectId, Guid targetUserId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();

        var target = await db.ProjectMembers
            .FromSql($"""
                SELECT *
                FROM public."ProjectMembers"
                WHERE "Project_Id" = {projectId} AND "User_Id" = {targetUserId}
                FOR UPDATE
                """)
            .AsNoTracking()
            .SingleOrDefaultAsync(ct);
        if (target is null || await db.ProjectBans.AnyAsync(b => b.ProjectId == projectId && b.UserId == targetUserId, ct))
            return NotFound("Không tìm thấy thành viên.");

        var targetTop = await ComputeTargetTopPositionAsync(
            projectId, targetUserId, target.Role == "owner", access.Roles, ct);
        if (!access.CanModerate(targetUserId, target.Role == "owner", targetTop))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền mời thành viên này ra khỏi nhóm.");

        var username = await db.Users
            .AsNoTracking()
            .Where(u => u.UserId == targetUserId)
            .Select(u => u.Username)
            .SingleOrDefaultAsync(ct);

        await db.ProjectMemberRoles
            .Where(mr => mr.ProjectId == projectId && mr.UserId == targetUserId)
            .ExecuteDeleteAsync(ct);
        await db.ProjectMembers
            .Where(m => m.ProjectId == projectId && m.UserId == targetUserId)
            .ExecuteDeleteAsync(ct);

        ProjectAccess.AddAudit(
            db,
            projectId,
            userId,
            "đã mời ra khỏi nhóm",
            ProjectAccess.SafeTargetName(username, targetUserId),
            "log-out");

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct, targetUserId);

        return NoContent();
    }

    [HttpGet("bans")]
    public async Task<IActionResult> ListBans(int projectId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: false, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("MANAGE_MEMBERS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền xem danh sách cấm.");

        var bans = await (
            from b in db.ProjectBans.AsNoTracking()
            where b.ProjectId == projectId
            join targetUser in db.Users.AsNoTracking() on b.UserId equals targetUser.UserId into targets
            from targetUser in targets.DefaultIfEmpty()
            join actorUser in db.Users.AsNoTracking() on b.BannedBy equals (Guid?)actorUser.UserId into actors
            from actorUser in actors.DefaultIfEmpty()
            orderby b.BannedAt descending
            select new
            {
                b.UserId,
                Username = targetUser != null ? targetUser.Username : "",
                b.Reason,
                b.BannedAt,
                b.BannedBy,
                BannedByUsername = actorUser != null ? actorUser.Username : ""
            }
        ).ToListAsync(ct);

        return Ok(bans);
    }

    [HttpPost("bans")]
    public async Task<IActionResult> BanMember(int projectId, BanMemberRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();
        if (request.UserId == Guid.Empty)
            return BadRequest("ID người dùng không hợp lệ.");

        var reason = (request.Reason ?? "").Trim();
        if (reason.Length > 120)
            return BadRequest("Lý do tối đa 120 ký tự.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("MANAGE_MEMBERS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền cấm thành viên.");
        if (request.UserId == userId)
            return BadRequest("Không thể tự cấm chính mình.");

        var targetUser = await db.Users
            .AsNoTracking()
            .Where(u => u.UserId == request.UserId)
            .Select(u => new { u.UserId, u.Username })
            .SingleOrDefaultAsync(ct);
        if (targetUser is null)
            return NotFound("Không tìm thấy người dùng.");

        await ProjectAccess.AcquireMembershipLockAsync(db, projectId, request.UserId, ct);

        var targetMember = await db.ProjectMembers
            .FromSql($"""
                SELECT *
                FROM public."ProjectMembers"
                WHERE "Project_Id" = {projectId} AND "User_Id" = {request.UserId}
                FOR UPDATE
                """)
            .AsNoTracking()
            .SingleOrDefaultAsync(ct);

        if (targetMember is not null)
        {
            var targetTop = await ComputeTargetTopPositionAsync(
                projectId, request.UserId, targetMember.Role == "owner", access.Roles, ct);
            if (!access.CanModerate(request.UserId, targetMember.Role == "owner", targetTop))
                return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền cấm thành viên này.");

            await db.ProjectMemberRoles
                .Where(mr => mr.ProjectId == projectId && mr.UserId == request.UserId)
                .ExecuteDeleteAsync(ct);
            await db.ProjectMembers
                .Where(m => m.ProjectId == projectId && m.UserId == request.UserId)
                .ExecuteDeleteAsync(ct);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public."ProjectBans" ("Project_Id", "User_Id", "BannedBy", "BannedAt", "Reason")
            VALUES ({projectId}, {request.UserId}, {userId}, clock_timestamp(), {reason})
            ON CONFLICT ("Project_Id", "User_Id") DO UPDATE
            SET "BannedBy" = EXCLUDED."BannedBy",
                "BannedAt" = EXCLUDED."BannedAt",
                "Reason" = EXCLUDED."Reason"
            """, ct);

        ProjectAccess.AddAudit(
            db,
            projectId,
            userId,
            "đã cấm",
            ProjectAccess.SafeTargetName(targetUser.Username, request.UserId),
            "ban");

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct, request.UserId);

        var ban = await db.ProjectBans
            .AsNoTracking()
            .Where(b => b.ProjectId == projectId && b.UserId == request.UserId)
            .Select(b => new
            {
                b.UserId,
                targetUser.Username,
                b.Reason,
                b.BannedAt,
                b.BannedBy
            })
            .SingleAsync(ct);

        return Ok(ban);
    }

    [HttpDelete("bans/{targetUserId:guid}")]
    public async Task<IActionResult> UnbanMember(int projectId, Guid targetUserId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("MANAGE_MEMBERS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền gỡ cấm.");

        var deleted = await db.ProjectBans
            .Where(b => b.ProjectId == projectId && b.UserId == targetUserId)
            .ExecuteDeleteAsync(ct);

        if (deleted > 0)
        {
            var username = await db.Users
                .AsNoTracking()
                .Where(u => u.UserId == targetUserId)
                .Select(u => u.Username)
                .SingleOrDefaultAsync(ct);

            ProjectAccess.AddAudit(
                db,
                projectId,
                userId,
                "đã gỡ cấm",
                ProjectAccess.SafeTargetName(username, targetUserId),
                "check");
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct, targetUserId);
        return NoContent();
    }

    [HttpPut("automod")]
    public async Task<IActionResult> UpdateAutomod(
        int projectId, UpdateAutomodRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();
        if (request.MaxMentions < 1 || request.MaxMentions > 50)
            return BadRequest("Số lượt nhắc tối đa cần từ 1 đến 50.");

        var vi = new CultureInfo("vi-VN");
        var words = new List<string>();
        foreach (var raw in request.BlockedWords ?? [])
        {
            var clean = raw?.Trim().ToLower(vi);
            if (string.IsNullOrEmpty(clean)) continue;
            if (clean.Length > 30) clean = clean[..30];
            if (!words.Contains(clean, StringComparer.Ordinal)) words.Add(clean);
            if (words.Count >= 100) break;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("ADMINISTRATOR"))
            return StatusCode(StatusCodes.Status403Forbidden, "Chỉ quản trị viên mới đổi được kiểm duyệt.");

        var project = await db.Projects.SingleOrDefaultAsync(p => p.ProjectId == projectId, ct);
        if (project is null)
            return NotFound();

        project.AutomodEnabled = request.Enabled;
        project.AutomodBlockLinks = request.BlockLinks;
        project.AutomodMaxMentions = request.MaxMentions;
        project.AutomodBlockedWords = [.. words];

        ProjectAccess.AddAudit(db, projectId, userId, "đã cập nhật kiểm duyệt tự động", project.ProjectName, "filter");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);

        return Ok(new
        {
            Enabled = project.AutomodEnabled,
            BlockLinks = project.AutomodBlockLinks,
            MaxMentions = project.AutomodMaxMentions,
            BlockedWords = project.AutomodBlockedWords
        });
    }

    [HttpGet("audit-logs")]
    public async Task<IActionResult> ListAuditLogs(
        int projectId, [FromQuery] int? limit, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: false, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("ADMINISTRATOR"))
            return StatusCode(StatusCodes.Status403Forbidden, "Chỉ quản trị viên mới xem được nhật ký hoạt động.");

        var take = Math.Clamp(limit ?? 100, 1, 200);
        var logs = await (
            from a in db.ProjectAuditLogs.AsNoTracking()
            where a.ProjectId == projectId
            join actorUser in db.Users.AsNoTracking() on a.ActorUserId equals (Guid?)actorUser.UserId into actors
            from actorUser in actors.DefaultIfEmpty()
            orderby a.AuditId descending
            select new
            {
                a.AuditId,
                ActorId = a.ActorUserId,
                ActorUsername = actorUser != null ? actorUser.Username : "",
                a.Action,
                a.Target,
                a.Icon,
                a.CreatedAt
            }
        ).Take(take).ToListAsync(ct);

        return Ok(logs);
    }
}
