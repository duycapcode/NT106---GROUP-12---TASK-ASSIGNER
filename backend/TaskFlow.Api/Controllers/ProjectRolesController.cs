using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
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
public record CreateProjectRoleRequest(
    string? Name = null,
    string? Color = null,
    string[]? Permissions = null,
    bool Hoist = false,
    bool Mentionable = true
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateProjectRoleRequest(
    string? Name,
    string? Color,
    string[]? Permissions,
    bool Hoist,
    bool Mentionable
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record MoveProjectRoleRequest(int Direction);

[ApiController]
[Authorize]
[Route("api/projects/{projectId:int}/roles")]
public class ProjectRolesController(AppDbContext db, IHubContext<ChatHub> hub) : ControllerBase
{
    private static object ToDto(ProjectRole r) => new
    {
        r.RoleId,
        r.Name,
        r.Color,
        r.Permissions,
        r.Hoist,
        r.Mentionable,
        r.IsDefault,
        r.IsManaged,
        r.Position
    };

    [HttpPost]
    public async Task<IActionResult> Create(int projectId, CreateProjectRoleRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var name = string.IsNullOrWhiteSpace(request.Name) ? "Vai trò mới" : request.Name.Trim();
        if (name.Length > 32)
            return BadRequest("Tên vai trò tối đa 32 ký tự.");

        var color = string.IsNullOrWhiteSpace(request.Color) ? "#94a4bf" : request.Color.Trim();
        if (!Regex.IsMatch(color, @"\A#[0-9a-fA-F]{6}\z"))
            return BadRequest("Màu vai trò cần có dạng #94a4bf.");

        var perms = request.Permissions is null
            ? ["VIEW_CHANNELS", "SEND_MESSAGES"]
            : ProjectAccess.NormalizePermissions(request.Permissions);
        if (perms is null)
            return BadRequest("Danh sách quyền có mã không hợp lệ.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("MANAGE_ROLES"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền tạo vai trò.");
        if (perms.Contains("ADMINISTRATOR", StringComparer.Ordinal) && !access.IsAll)
            return StatusCode(StatusCodes.Status403Forbidden, "Chỉ quản trị viên mới cấp được quyền Quản trị viên.");

        var roles = await db.ProjectRoles
            .FromSql($"""
                SELECT *
                FROM public."ProjectRoles"
                WHERE "Project_Id" = {projectId}
                ORDER BY "Position", "Role_Id"
                FOR UPDATE
                """)
            .ToListAsync(ct);

        var defaultIndex = roles.FindIndex(r => r.IsDefault);
        var insertIndex = defaultIndex == -1 ? roles.Count : defaultIndex;

        var role = new ProjectRole
        {
            ProjectId = projectId,
            Name = name,
            Color = color,
            Permissions = perms,
            Hoist = request.Hoist,
            Mentionable = request.Mentionable,
            IsDefault = false,
            IsManaged = false,
            Position = insertIndex
        };

        roles.Insert(insertIndex, role);
        for (var i = 0; i < roles.Count; i++)
            roles[i].Position = i;

        db.ProjectRoles.Add(role);
        await db.SaveChangesAsync(ct);

        ProjectAccess.AddAudit(db, projectId, userId, "đã tạo vai trò", role.Name, "shield");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);

        return StatusCode(StatusCodes.Status201Created, ToDto(role));
    }

    [HttpPut("{roleId:int}")]
    public async Task<IActionResult> Update(
        int projectId, int roleId, UpdateProjectRoleRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 32)
            return BadRequest("Tên vai trò cần từ 1 đến 32 ký tự.");

        var color = request.Color?.Trim();
        if (color is null || !Regex.IsMatch(color, @"\A#[0-9a-fA-F]{6}\z"))
            return BadRequest("Màu vai trò cần có dạng #94a4bf.");

        var perms = ProjectAccess.NormalizePermissions(request.Permissions);
        if (perms is null)
            return BadRequest("Danh sách quyền có mã không hợp lệ.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();

        var role = await db.ProjectRoles
            .SingleOrDefaultAsync(r => r.ProjectId == projectId && r.RoleId == roleId, ct);
        if (role is null)
            return NotFound("Không tìm thấy vai trò.");
        if (role.IsManaged)
            return BadRequest("Không thể chỉnh sửa vai trò do hệ thống quản lý.");
        if (!access.CanManageRole(role))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn chỉ chỉnh được vai trò thấp hơn vai trò cao nhất của mình.");
        if (role.IsDefault && !string.Equals(name, role.Name, StringComparison.Ordinal))
            return BadRequest("Không thể đổi tên @everyone.");
        if (perms.Contains("ADMINISTRATOR", StringComparer.Ordinal) && !access.IsAll)
            return StatusCode(StatusCodes.Status403Forbidden, "Chỉ quản trị viên mới cấp được quyền Quản trị viên.");

        role.Name = name;
        role.Color = color;
        role.Permissions = perms;
        role.Hoist = request.Hoist;
        role.Mentionable = request.Mentionable;

        ProjectAccess.AddAudit(db, projectId, userId, "đã cập nhật vai trò", role.Name, "shield");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);

        return Ok(ToDto(role));
    }

    [HttpPost("{roleId:int}/move")]
    public async Task<IActionResult> Move(
        int projectId, int roleId, MoveProjectRoleRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();
        if (request.Direction is not (-1 or 1))
            return BadRequest("Hướng di chuyển chỉ nhận -1 hoặc 1.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();

        var roles = await db.ProjectRoles
            .FromSql($"""
                SELECT *
                FROM public."ProjectRoles"
                WHERE "Project_Id" = {projectId}
                ORDER BY "Position", "Role_Id"
                FOR UPDATE
                """)
            .ToListAsync(ct);

        var index = roles.FindIndex(r => r.RoleId == roleId);
        if (index < 0)
            return NotFound("Không tìm thấy vai trò.");

        var target = index + request.Direction;
        if (target < 0 || target >= roles.Count)
            return BadRequest("Không thể di chuyển vai trò.");

        var current = roles[index];
        var other = roles[target];
        if (current.IsDefault || other.IsDefault)
            return BadRequest("Không thể di chuyển vai trò @everyone.");
        if (!access.CanManageRole(current) || !access.CanManageRole(other))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không thể vượt quá vai trò cao nhất của mình.");

        roles[index] = other;
        roles[target] = current;
        for (var i = 0; i < roles.Count; i++)
            roles[i].Position = i;

        ProjectAccess.AddAudit(db, projectId, userId, "đã sắp xếp vai trò", current.Name, "shield");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);

        return Ok(roles.Select(ToDto).ToList());
    }

    [HttpDelete("{roleId:int}")]
    public async Task<IActionResult> Delete(int projectId, int roleId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();

        var roles = await db.ProjectRoles
            .FromSql($"""
                SELECT *
                FROM public."ProjectRoles"
                WHERE "Project_Id" = {projectId}
                ORDER BY "Position", "Role_Id"
                FOR UPDATE
                """)
            .ToListAsync(ct);

        var role = roles.SingleOrDefault(r => r.RoleId == roleId);
        if (role is null)
            return NotFound("Không tìm thấy vai trò.");
        if (role.IsDefault || role.IsManaged)
            return BadRequest("Không thể xoá vai trò hệ thống.");
        if (!access.CanManageRole(role))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền xoá vai trò này.");

        await db.ChannelAllowedRoles.Where(ar => ar.RoleId == roleId).ExecuteDeleteAsync(ct);
        await db.ProjectMemberRoles.Where(mr => mr.RoleId == roleId).ExecuteDeleteAsync(ct);

        var roleName = role.Name;
        roles.Remove(role);
        db.ProjectRoles.Remove(role);
        for (var i = 0; i < roles.Count; i++)
            roles[i].Position = i;

        ProjectAccess.AddAudit(db, projectId, userId, "đã xoá vai trò", roleName, "trash");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);

        return NoContent();
    }

    [HttpPut("{roleId:int}/members/{targetUserId:guid}")]
    public async Task<IActionResult> AssignMember(
        int projectId, int roleId, Guid targetUserId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();

        var role = await db.ProjectRoles
            .AsNoTracking()
            .SingleOrDefaultAsync(r => r.ProjectId == projectId && r.RoleId == roleId, ct);
        if (role is null)
            return NotFound("Không tìm thấy vai trò.");
        if (role.IsDefault || role.IsManaged)
            return BadRequest("Vai trò này được quản lý tự động.");
        if (!access.CanManageRole(role))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền gán vai trò này.");

        var target = await db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.UserId == targetUserId &&
                !db.ProjectBans.Any(b => b.ProjectId == projectId && b.UserId == targetUserId))
            .Select(m => new { m.UserId, m.User.Username })
            .SingleOrDefaultAsync(ct);
        if (target is null)
            return NotFound("Không tìm thấy thành viên.");

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public."ProjectMemberRoles" ("Project_Id", "User_Id", "Role_Id")
            VALUES ({projectId}, {targetUserId}, {roleId})
            ON CONFLICT ("Project_Id", "User_Id", "Role_Id") DO NOTHING
            """, ct);

        if (inserted > 0)
        {
            ProjectAccess.AddAudit(
                db,
                projectId,
                userId,
                $"đã gán vai trò {role.Name} cho",
                ProjectAccess.SafeTargetName(target.Username, targetUserId),
                "shield");
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);
        return Ok(new { assigned = true });
    }

    [HttpDelete("{roleId:int}/members/{targetUserId:guid}")]
    public async Task<IActionResult> RemoveMember(
        int projectId, int roleId, Guid targetUserId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();

        var role = await db.ProjectRoles
            .AsNoTracking()
            .SingleOrDefaultAsync(r => r.ProjectId == projectId && r.RoleId == roleId, ct);
        if (role is null)
            return NotFound("Không tìm thấy vai trò.");
        if (role.IsDefault || role.IsManaged)
            return BadRequest("Vai trò này được quản lý tự động.");
        if (!access.CanManageRole(role))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền gỡ vai trò này.");

        var target = await db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.UserId == targetUserId &&
                !db.ProjectBans.Any(b => b.ProjectId == projectId && b.UserId == targetUserId))
            .Select(m => new { m.UserId, m.User.Username })
            .SingleOrDefaultAsync(ct);
        if (target is null)
            return NotFound("Không tìm thấy thành viên.");

        var deleted = await db.ProjectMemberRoles
            .Where(mr => mr.ProjectId == projectId && mr.UserId == targetUserId && mr.RoleId == roleId)
            .ExecuteDeleteAsync(ct);

        if (deleted > 0)
        {
            ProjectAccess.AddAudit(
                db,
                projectId,
                userId,
                $"đã gỡ vai trò {role.Name} khỏi",
                ProjectAccess.SafeTargetName(target.Username, targetUserId),
                "shield");
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        await ChatHub.BroadcastProjectUpdatedAsync(hub, projectId, ct);
        return NoContent();
    }
}
