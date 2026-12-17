using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Models;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

public record CreateProjectInviteRequest(int? Hours = 168, int? MaxUses = null);
public record JoinProjectInviteRequest(string? Code);

[ApiController]
[Authorize]
[Route("api")]
public class ProjectInvitesController(AppDbContext db) : ControllerBase
{
    private async Task<IActionResult?> AuthorizeInviteManagerAsync(int projectId, Guid userId, CancellationToken ct)
    {
        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: false, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("MANAGE_MEMBERS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền quản lý mã mời.");

        return null;
    }

    [HttpGet("projects/{id:int}/invites")]
    public async Task<IActionResult> List(int id, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        if (await AuthorizeInviteManagerAsync(id, userId, ct) is IActionResult denied)
            return denied;

        var invites = await (
            from i in db.ProjectInvites.AsNoTracking()
            where i.ProjectId == id && i.RevokedAt == null
            join u in db.Users.AsNoTracking() on i.CreatedBy equals (Guid?)u.UserId into authors
            from u in authors.DefaultIfEmpty()
            orderby i.InviteId descending
            select new
            {
                i.InviteId,
                i.Code,
                i.CreatedBy,
                CreatedByUsername = u != null ? u.Username : "",
                i.CreatedAt,
                i.ExpiresAt,
                i.MaxUses,
                i.Uses
            }
        ).ToListAsync(ct);

        return Ok(invites);
    }

    [HttpPost("projects/{id:int}/invites")]
    public async Task<IActionResult> Create(int id, CreateProjectInviteRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var now = DateTime.UtcNow;
        if (request.Hours is int hours && (hours < 1 || hours > (DateTime.MaxValue - now).TotalHours))
            return BadRequest("Thời hạn mã mời không hợp lệ.");
        if (request.MaxUses is <= 0)
            return BadRequest("Giới hạn lượt dùng phải lớn hơn 0.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, id, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("MANAGE_MEMBERS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền tạo mã mời.");

        var invite = new ProjectInvite
        {
            ProjectId = id,
            Code = Guid.NewGuid(),
            CreatedBy = userId,
            ExpiresAt = request.Hours is int duration ? now.AddHours(duration) : null,
            MaxUses = request.MaxUses
        };

        db.ProjectInvites.Add(invite);
        ProjectAccess.AddAudit(db, id, userId, "đã tạo lời mời", invite.Code.ToString(), "link");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return StatusCode(StatusCodes.Status201Created, new
        {
            invite.InviteId, invite.ProjectId, invite.Code, invite.CreatedAt, invite.ExpiresAt, invite.MaxUses
        });
    }

    [HttpDelete("projects/{id:int}/invites/{rawCode}")]
    public async Task<IActionResult> Revoke(int id, string rawCode, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();
        if (!Guid.TryParse(rawCode, out var code))
            return BadRequest("Mã mời không đúng định dạng.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, id, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("MANAGE_MEMBERS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền thu hồi mã mời.");

        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."ProjectInvites"
            SET "RevokedAt" = clock_timestamp()
            WHERE "Project_Id" = {id}
              AND "Code" = {code}
              AND "RevokedAt" IS NULL
            """, ct);

        if (updated == 0 && !await db.ProjectInvites.AnyAsync(i => i.ProjectId == id && i.Code == code, ct))
            return NotFound("Không tìm thấy mã mời.");

        if (updated > 0)
        {
            ProjectAccess.AddAudit(db, id, userId, "đã thu hồi lời mời", code.ToString(), "x");
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        return NoContent();
    }

    [HttpGet("invites/{rawCode}")]
    public async Task<IActionResult> Preview(string rawCode, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();
        if (!Guid.TryParse(rawCode, out var code))
            return BadRequest("Mã mời không đúng định dạng.");

        var info = await (
            from i in db.ProjectInvites.AsNoTracking()
            join p in db.Projects.AsNoTracking() on i.ProjectId equals p.ProjectId
            where i.Code == code
            select new
            {
                i.ProjectId,
                i.ExpiresAt,
                i.RevokedAt,
                i.MaxUses,
                i.Uses,
                Name = p.ProjectName,
                Description = p.Description ?? "",
                p.Color,
                p.AvatarPath,
                MemberCount = p.Members.Count(),
                AlreadyMember = p.Members.Any(m => m.UserId == userId),
                IsBanned = db.ProjectBans.Any(b => b.ProjectId == p.ProjectId && b.UserId == userId)
            }
        ).SingleOrDefaultAsync(ct);

        if (info is null)
            return NotFound("Không tìm thấy mã mời.");
        if (info.IsBanned)
            return Forbid();

        if (!info.AlreadyMember)
        {
            var now = DateTime.UtcNow;
            if (info.RevokedAt is not null ||
                (info.ExpiresAt is DateTime exp && exp <= now) ||
                (info.MaxUses is int max && info.Uses >= max))
            {
                return Conflict("Mã mời đã hết hạn, bị thu hồi hoặc hết lượt.");
            }
        }

        return Ok(new
        {
            info.ProjectId,
            info.Name,
            info.Description,
            info.Color,
            AvatarUrl = ProjectsController.ToAvatarUrl(info.AvatarPath),
            info.MemberCount,
            info.AlreadyMember,
            info.ExpiresAt
        });
    }

    [HttpPost("invites/join")]
    public async Task<IActionResult> Join(JoinProjectInviteRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();
        if (!Guid.TryParse(request.Code, out var code))
            return BadRequest("Mã mời không đúng định dạng.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var invite = await db.ProjectInvites
            .Where(i => i.Code == code)
            .Select(i => new { i.InviteId, i.ProjectId })
            .SingleOrDefaultAsync(ct);

        if (invite is null)
            return NotFound("Không tìm thấy mã mời.");

        var projectId = invite.ProjectId;
        await ProjectAccess.AcquireMembershipLockAsync(db, projectId, userId, ct);

        if (await db.ProjectBans.AnyAsync(b => b.ProjectId == projectId && b.UserId == userId, ct))
            return Forbid();

        var username = await db.Users
            .AsNoTracking()
            .Where(u => u.UserId == userId)
            .Select(u => u.Username)
            .SingleOrDefaultAsync(ct);
        if (username is null)
            return Conflict("Tài khoản chưa có hồ sơ trong Users.");

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            insert into public."ProjectMembers" ("User_Id", "Project_Id", "Role", "JoinedAt", "JoinedVia")
            values ({userId}, {projectId}, 'member', clock_timestamp(), 'code')
            on conflict ("User_Id", "Project_Id") do nothing
            """, ct);

        if (inserted == 0)
            return Ok(new { projectId, alreadyMember = true });

        var consumed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            update public."ProjectInvites"
            set "Uses" = "Uses" + 1
            where "Invite_Id" = {invite.InviteId}
              and "RevokedAt" is null
              and ("ExpiresAt" is null or "ExpiresAt" > clock_timestamp())
              and ("MaxUses" is null or "Uses" < "MaxUses")
              and "Uses" < {int.MaxValue}
            """, ct);

        if (consumed == 0)
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Mã mời đã hết hạn, bị thu hồi hoặc hết lượt.");
        }

        await ProjectAccess.AssignDefaultMemberRoleAsync(db, projectId, userId, ct);
        ProjectAccess.AddAudit(db, projectId, userId, "đã tham gia nhóm bằng mã", username, "link");
        await db.SaveChangesAsync(ct);

        await transaction.CommitAsync(ct);
        return Ok(new { projectId, alreadyMember = false });
    }
}
