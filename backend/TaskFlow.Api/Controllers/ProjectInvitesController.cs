
using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Controllers;

public record CreateProjectInviteRequest(int? Hours = 168, int? MaxUses = null);
public record JoinProjectInviteRequest(string? Code);

[ApiController]
[Authorize]
[Route("api")]
public class ProjectInvitesController(AppDbContext db) : ControllerBase
{
    [HttpPost("projects/{id:int}/invites")]
    public async Task<IActionResult> Create(int id, CreateProjectInviteRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var member = await db.ProjectMembers
            .Where(m => m.ProjectId == id && m.UserId == userId)
            .Select(m => new { m.Role })
            .SingleOrDefaultAsync(ct);

        if (member is null)
            return NotFound();
        if (member.Role != "owner")
            return Forbid();

        var now = DateTime.UtcNow;
        if (request.Hours is int hours && (hours < 1 || hours > (DateTime.MaxValue - now).TotalHours))
            return BadRequest("Thời hạn mã mời không hợp lệ.");
        if (request.MaxUses is <= 0)
            return BadRequest("Giới hạn lượt dùng phải lớn hơn 0.");

        var invite = new ProjectInvite
        {
            ProjectId = id,
            CreatedBy = userId,
            ExpiresAt = request.Hours is int duration ? now.AddHours(duration) : null,
            MaxUses = request.MaxUses
        };

        db.ProjectInvites.Add(invite);
        await db.SaveChangesAsync(ct);

        return StatusCode(StatusCodes.Status201Created, new
        {
            invite.InviteId, invite.ProjectId, invite.Code, invite.ExpiresAt, invite.MaxUses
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
        if (await db.ProjectBans.AnyAsync(b => b.ProjectId == projectId && b.UserId == userId, ct))
            return Forbid();
        if (!await db.Users.AnyAsync(u => u.UserId == userId, ct))
            return Conflict("Tài khoản chưa có hồ sơ trong Users.");

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            insert into public."ProjectMembers" ("User_Id", "Project_Id", "Role")
            values ({userId}, {projectId}, 'member')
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

        await transaction.CommitAsync(ct);
        return Ok(new { projectId, alreadyMember = false });
    }
}