using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using TaskFlow.Api.Data;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Controllers;

public record CreateProjectRequest(
    string? Name,
    string? Description = null,
    string? Color = null,
    string Template = "blank",
    string[]? MemberIds = null,
    bool IsPublic = false
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record AddProjectMembersRequest(string[]? UserIds);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateProjectSettingsRequest(string? Name, string Description, string? Color, bool IsPublic = false);

[ApiController]
[Route("api/projects")]
[Authorize]
public class ProjectsController(AppDbContext db) : ControllerBase
{
    private const int MaxMembersPerRequest = 50;

    /// <summary>Chuyển danh sách ID chuỗi thành Guid khác nhau, bỏ chính người gọi. Trả null nếu có ID sai định dạng.</summary>
    private static List<Guid>? ParseUserIds(string[]? raw, Guid self)
    {
        var result = new List<Guid>();
        foreach (var item in raw ?? [])
        {
            if (!Guid.TryParse(item, out var id)) return null;
            if (id != self && !result.Contains(id)) result.Add(id);
        }
        return result;
    }

    [HttpGet]
    public async Task<IActionResult> GetMine(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var projects = await db.ProjectMembers
            .Where(m => m.UserId == userId)
            .OrderByDescending(m => m.ProjectId)
            .Select(m => new
            {
                m.ProjectId,
                Name = m.Project.ProjectName,
                m.Project.Description,
                m.Project.Color,
                m.Project.IsPublic,
                m.Role
            })
            .ToListAsync(ct);

        return Ok(projects);
    }

    [HttpGet("public")]
    public async Task<IActionResult> ListPublic([FromQuery] string? q, [FromQuery] int? limit, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var take = Math.Clamp(limit ?? 30, 1, 50);
        var query = db.Projects
            .AsNoTracking()
            .Where(p => p.IsPublic && !db.ProjectBans.Any(b => b.ProjectId == p.ProjectId && b.UserId == userId));

        if (!string.IsNullOrWhiteSpace(q))
        {
            var lower = q.Trim().ToLower();
            query = query.Where(p =>
                p.ProjectName.ToLower().Contains(lower) ||
                (p.Description != null && p.Description.ToLower().Contains(lower)));
        }

        var list = await query
            .OrderByDescending(p => p.ProjectId)
            .Take(take)
            .Select(p => new
            {
                p.ProjectId,
                Name = p.ProjectName,
                Description = p.Description ?? "",
                p.Color,
                MemberCount = p.Members.Count(),
                Joined = p.Members.Any(m => m.UserId == userId)
            })
            .ToListAsync(ct);

        return Ok(list);
    }

    [HttpPost("{id:int}/join")]
    public async Task<IActionResult> JoinPublic(int id, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var project = await db.Projects
            .FromSql($"""
                SELECT *
                FROM public."Projects"
                WHERE "Project_Id" = {id}
                FOR SHARE
                """)
            .AsNoTracking()
            .Select(p => new { p.ProjectId, p.IsPublic })
            .SingleOrDefaultAsync(ct);

        if (project is null || !project.IsPublic)
            return NotFound("Nhóm công khai không tồn tại hoặc đã chuyển sang riêng tư.");

        if (await db.ProjectBans.AnyAsync(b => b.ProjectId == id && b.UserId == userId, ct))
            return Forbid();
        if (!await db.Users.AnyAsync(u => u.UserId == userId, ct))
            return Conflict("Tài khoản chưa có hồ sơ trong Users.");

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public."ProjectMembers" ("User_Id", "Project_Id", "Role")
            VALUES ({userId}, {id}, 'member')
            ON CONFLICT ("User_Id", "Project_Id") DO NOTHING
            """, ct);

        await tx.CommitAsync(ct);
        return Ok(new { projectId = id, alreadyMember = inserted == 0 });
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateProjectRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var name = request.Name?.Trim();
        var description = request.Description?.Trim();
        var color = request.Color ?? "#7060fa";

        if (string.IsNullOrWhiteSpace(name) || name.Length > 60)
            return BadRequest("Tên nhóm cần từ 1 đến 60 ký tự.");
        if (description is { Length: > 160 })
            return BadRequest("Mô tả tối đa 160 ký tự.");
        if (!Regex.IsMatch(color, @"\A#[0-9a-fA-F]{6}\z"))
            return BadRequest("Màu cần có dạng #7060fa.");
        if (request.Template != "blank")
            return BadRequest("Bước này chỉ hỗ trợ mẫu Tự tạo.");
        var memberIds = ParseUserIds(request.MemberIds, userId);
        if (memberIds is null)
            return BadRequest("Danh sách thành viên có ID không hợp lệ.");
        if (memberIds.Count > MaxMembersPerRequest)
            return BadRequest($"Chỉ thêm tối đa {MaxMembersPerRequest} người mỗi lần.");
        if (!await db.Users.AnyAsync(u => u.UserId == userId, ct))
            return Conflict("Tài khoản chưa có hồ sơ trong Users.");
        if (memberIds.Count > 0 &&
            await db.Users.CountAsync(u => memberIds.Contains(u.UserId), ct) != memberIds.Count)
            return BadRequest("Có người dùng không tồn tại trong danh bạ.");

        var project = new Project
        {
            ProjectName = name,
            Description = description,
            Color = color,
            IsPublic = request.IsPublic,
            StartDate = DateTime.UtcNow,
            DueDate = null
        };

        project.Members.Add(new ProjectMember
        {
            UserId = userId,
            Role = "owner"
        });
        foreach (var memberId in memberIds)
            project.Members.Add(new ProjectMember { UserId = memberId, Role = "member" });

        var channel = new ProjectChannel { Name = "chung", Type = "text" };
        project.Channels.Add(channel);
        db.Projects.Add(project);
        await db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(GetById), new { id = project.ProjectId },
            new { project.ProjectId, Name = project.ProjectName, channel.ChannelId, project.IsPublic });
    }

    [HttpPost("{id:int}/members")]
    public async Task<IActionResult> AddMembers(int id, AddProjectMembersRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var targetIds = ParseUserIds(request.UserIds, userId);
        if (targetIds is null)
            return BadRequest("Danh sách người dùng có ID không hợp lệ.");
        if (targetIds.Count == 0)
            return BadRequest("Chọn ít nhất một người để thêm.");
        if (targetIds.Count > MaxMembersPerRequest)
            return BadRequest($"Chỉ thêm tối đa {MaxMembersPerRequest} người mỗi lần.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Giữ dòng thành viên của chủ nhóm để không bị xoá nhóm/rời nhóm chen ngang.
        var actor = await db.ProjectMembers
            .FromSql($"""
                SELECT "Project_Id", "User_Id", "Role"
                FROM public."ProjectMembers"
                WHERE "Project_Id" = {id} AND "User_Id" = {userId}
                FOR SHARE
                """)
            .AsNoTracking()
            .SingleOrDefaultAsync(ct);

        if (actor is null || await db.ProjectBans.AnyAsync(b => b.ProjectId == id && b.UserId == userId, ct))
            return NotFound();
        if (actor.Role != "owner")
            return Forbid();

        if (await db.Users.CountAsync(u => targetIds.Contains(u.UserId), ct) != targetIds.Count)
            return BadRequest("Có người dùng không tồn tại trong danh bạ.");
        if (await db.ProjectBans.AnyAsync(b => b.ProjectId == id && targetIds.Contains(b.UserId), ct))
            return Conflict("Có người dùng đang bị cấm khỏi nhóm. Hãy gỡ cấm trước khi thêm.");

        var added = 0;
        foreach (var targetId in targetIds)
        {
            added += await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public."ProjectMembers" ("User_Id", "Project_Id", "Role")
                VALUES ({targetId}, {id}, 'member')
                ON CONFLICT ("User_Id", "Project_Id") DO NOTHING
                """, ct);
        }

        await tx.CommitAsync(ct);

        var members = await db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.ProjectId == id)
            .Select(m => new { m.UserId, m.User.Username, m.Role })
            .ToListAsync(ct);

        return Ok(new { ProjectId = id, Added = added, Members = members });
    }

    [HttpDelete("{id:int}/members/me")]
    public async Task<IActionResult> Leave(int id, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var membership = db.ProjectMembers
            .Where(m => m.ProjectId == id && m.UserId == userId);

        // Chỉ gỡ tư cách thành viên của chính người gọi. Không xoá dữ liệu nhóm.
        var removed = await membership
            .Where(m => m.Role != "owner")
            .ExecuteDeleteAsync(ct);

        if (removed == 0 && await membership.AnyAsync(m => m.Role == "owner", ct))
            return Conflict("Chủ nhóm không thể rời nhóm.");

        // Gửi lại sau khi mất phản hồi vẫn thành công nếu đã rời trước đó.
        return NoContent();
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Khoá các dòng thành viên theo thứ tự ổn định trước khi khoá nhóm để tránh deadlock với chat/công việc.
        var members = await db.ProjectMembers
            .FromSql($"""
                SELECT "Project_Id", "User_Id", "Role"
                FROM public."ProjectMembers"
                WHERE "Project_Id" = {id}
                ORDER BY "User_Id"
                FOR UPDATE
                """)
            .AsNoTracking()
            .ToListAsync(ct);

        var actor = members.SingleOrDefault(m => m.UserId == userId);
        if (actor is null || await db.ProjectBans.AnyAsync(b => b.ProjectId == id && b.UserId == userId, ct))
            return NotFound();
        if (actor.Role != "owner")
            return Forbid();

        var lockedId = await db.Projects
            .FromSql($"""
                SELECT *
                FROM public."Projects"
                WHERE "Project_Id" = {id}
                FOR UPDATE
                """)
            .AsNoTracking()
            .Select(p => p.ProjectId)
            .SingleOrDefaultAsync(ct);
        if (lockedId == 0)
            return NotFound();

        // Xoá theo thứ tự khoá ngoại trong cùng giao dịch; thông báo cũ chỉ tách khỏi việc đã xoá.
        await db.ProjectInvites.Where(i => i.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.ProjectBans.Where(b => b.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.ProjectMembers.Where(m => m.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.TaskMessages
            .Where(m => m.ProjectId == id || (m.TaskId != null && db.Tasks.Any(t => t.ProjectId == id && t.TaskId == m.TaskId)))
            .ExecuteDeleteAsync(ct);
        await db.TaskHistory
            .Where(h => db.Tasks.Any(t => t.ProjectId == id && t.TaskId == h.TaskId))
            .ExecuteDeleteAsync(ct);
        await db.Notifications
            .Where(n => n.TaskId != null && db.Tasks.Any(t => t.ProjectId == id && t.TaskId == n.TaskId))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.TaskId, (int?)null), ct);
        await db.Tasks.Where(t => t.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.ProjectMessages.Where(m => m.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.Channels.Where(c => c.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.Projects.Where(p => p.ProjectId == id).ExecuteDeleteAsync(ct);

        await tx.CommitAsync(ct);
        return NoContent();
    }

    [HttpPut("{id:int}/settings")]
    public async Task<IActionResult> UpdateSettings(
        int id, UpdateProjectSettingsRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var name = request.Name?.Trim();
        var description = request.Description?.Trim();
        var color = request.Color?.Trim();

        if (string.IsNullOrWhiteSpace(name) || name.Length > 60)
            return BadRequest("Tên nhóm cần từ 1 đến 60 ký tự.");
        if (description is null || description.Length > 160)
            return BadRequest("Mô tả tối đa 160 ký tự. Để trống nếu muốn xoá.");
        if (color is null || !Regex.IsMatch(color, @"\A#[0-9a-fA-F]{6}\z"))
            return BadRequest("Màu cần có dạng #7060fa.");

        // Kiểm tra thành viên, lệnh cấm và vai trò ngay trong câu UPDATE.
        var accessible = db.Projects.Where(p => p.ProjectId == id &&
            p.Members.Any(m => m.UserId == userId) &&
            !db.ProjectBans.Any(b => b.ProjectId == p.ProjectId && b.UserId == userId));

        var count = await accessible
            .Where(p => p.Members.Any(m => m.UserId == userId && m.Role == "owner"))
            .ExecuteUpdateAsync(set => set
                .SetProperty(p => p.ProjectName, name)
                .SetProperty(p => p.Description, description)
                .SetProperty(p => p.Color, color)
                .SetProperty(p => p.IsPublic, request.IsPublic), ct);

        if (count == 0)
        {
            if (!await accessible.AnyAsync(ct)) return NotFound();
            return Forbid();
        }

        return Ok(new { ProjectId = id, Name = name, Description = description, Color = color, request.IsPublic });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var project = await db.Projects
            .Where(p => p.ProjectId == id && p.Members.Any(m => m.UserId == userId))
            .AsSingleQuery()
            .Select(p => new
            {
                p.ProjectId,
                Name = p.ProjectName,
                p.Description,
                p.Color,
                p.IsPublic,
                p.CreatedAt,
                Members = p.Members.Select(m => new
                {
                    m.UserId, m.User.Username, m.Role
                }).ToList(),
                Channels = p.Channels.OrderBy(c => c.ChannelId).Select(c => new
                {
                    c.ChannelId, c.Name, c.Type
                }).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (project is null)
            return NotFound();

        return Ok(project);
    }
}