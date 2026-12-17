using System.Security.Cryptography;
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

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateProjectMuteRequest(bool Muted);

[ApiController]
[Route("api/projects")]
[Authorize]
public class ProjectsController(
    AppDbContext db,
    PresenceTracker presence,
    IHubContext<ChatHub> hub,
    IWebHostEnvironment env) : ControllerBase
{
    private const int MaxMembersPerRequest = 50;
    private const long MaxAvatarBytes = 5L * 1024 * 1024;
    private static readonly Regex AvatarFileNamePattern = new(
        @"\A[1-9]\d*_[0-9a-fA-F]{16}\.(jpg|png)\z",
        RegexOptions.Compiled);

    private string AvatarsRoot => Path.GetFullPath(Path.Combine(env.ContentRootPath, "App_Data", "uploads", "project-avatars"));

    public static string? ToAvatarUrl(string? avatarPath)
    {
        if (string.IsNullOrWhiteSpace(avatarPath)) return null;
        var trimmed = avatarPath.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }
        return $"/api/projects/avatars/{trimmed}";
    }

    private void DeleteAvatarFileIfOwned(string? avatarPath)
    {
        if (string.IsNullOrWhiteSpace(avatarPath)) return;
        var trimmed = avatarPath.Trim();
        if (!AvatarFileNamePattern.IsMatch(trimmed)) return;
        var fullPath = Path.GetFullPath(Path.Combine(AvatarsRoot, trimmed));
        if (!fullPath.StartsWith(AvatarsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return;
        if (System.IO.File.Exists(fullPath))
        {
            try
            {
                System.IO.File.Delete(fullPath);
            }
            catch
            {
                // Không làm hỏng thao tác cập nhật DB nếu xoá file cũ không thành công
            }
        }
    }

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

    private static Task<List<object>> LoadMemberDtosAsync(AppDbContext db, int projectId, CancellationToken ct) =>
        db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.ProjectId == projectId)
            .OrderBy(m => m.JoinedAt)
            .ThenBy(m => m.UserId)
            .Select(m => (object)new
            {
                m.UserId,
                m.User.Username,
                m.User.JobTitle,
                AvatarUrl = UsersController.ToAvatarUrl(m.User.AvataPath),
                m.Role,
                RoleIds = m.MemberRoles.Select(mr => mr.RoleId).ToList(),
                m.JoinedAt,
                m.JoinedVia,
                m.Nickname,
                m.TimeoutUntil
            })
            .ToListAsync(ct);

    [HttpGet]
    public async Task<IActionResult> GetMine(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var projects = await db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.UserId == userId &&
                !db.ProjectBans.Any(b => b.ProjectId == m.ProjectId && b.UserId == userId))
            .OrderByDescending(m => m.ProjectId)
            .Select(m => new
            {
                m.ProjectId,
                Name = m.Project.ProjectName,
                m.Project.Description,
                m.Project.Color,
                AvatarUrl = ToAvatarUrl(m.Project.AvatarPath),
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
                AvatarUrl = ToAvatarUrl(p.AvatarPath),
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
            .Select(p => new { p.ProjectId, p.ProjectName, p.IsPublic })
            .SingleOrDefaultAsync(ct);

        if (project is null || !project.IsPublic)
            return NotFound("Nhóm công khai không tồn tại hoặc đã chuyển sang riêng tư.");

        await ProjectAccess.AcquireMembershipLockAsync(db, id, userId, ct);

        if (await db.ProjectBans.AnyAsync(b => b.ProjectId == id && b.UserId == userId, ct))
            return Forbid();

        var username = await db.Users
            .AsNoTracking()
            .Where(u => u.UserId == userId)
            .Select(u => u.Username)
            .SingleOrDefaultAsync(ct);
        if (username is null)
            return Conflict("Tài khoản chưa có hồ sơ trong Users.");

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public."ProjectMembers" ("User_Id", "Project_Id", "Role", "JoinedAt", "JoinedVia")
            VALUES ({userId}, {id}, 'member', clock_timestamp(), 'invite')
            ON CONFLICT ("User_Id", "Project_Id") DO NOTHING
            """, ct);

        if (inserted > 0)
        {
            await ProjectAccess.AssignDefaultMemberRoleAsync(db, id, userId, ct);
            ProjectAccess.AddAudit(db, id, userId, "đã tham gia nhóm công khai", username, "user-plus");
            await db.SaveChangesAsync(ct);
        }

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
        var templateKey = string.IsNullOrWhiteSpace(request.Template) ? "blank" : request.Template.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(name) || name.Length > 60)
            return BadRequest("Tên nhóm cần từ 1 đến 60 ký tự.");
        if (description is { Length: > 160 })
            return BadRequest("Mô tả tối đa 160 ký tự.");
        if (!Regex.IsMatch(color, @"\A#[0-9a-fA-F]{6}\z"))
            return BadRequest("Màu cần có dạng #7060fa.");
        if (!ProjectAccess.TemplateLayouts.TryGetValue(templateKey, out var layout))
            return BadRequest("Mẫu nhóm không hợp lệ.");

        var memberIds = ParseUserIds(request.MemberIds, userId);
        if (memberIds is null)
            return BadRequest("Danh sách thành viên có ID không hợp lệ.");
        if (memberIds.Count > MaxMembersPerRequest)
            return BadRequest($"Chỉ thêm tối đa {MaxMembersPerRequest} người mỗi lần.");
        if (!await db.Users.AnyAsync(u => u.UserId == userId, ct))
            return Conflict("Tài khoản chưa có hồ sơ trong Users.");

        var invitedUsers = memberIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Users
                .AsNoTracking()
                .Where(u => memberIds.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => u.Username, ct);

        if (invitedUsers.Count != memberIds.Count)
            return BadRequest("Có người dùng không tồn tại trong danh bạ.");

        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var project = new Project
        {
            ProjectName = name,
            Description = description,
            Color = color,
            IsPublic = request.IsPublic,
            AutomodEnabled = true,
            AutomodBlockLinks = false,
            AutomodMaxMentions = 5,
            AutomodBlockedWords = [],
            StartDate = now,
            DueDate = null
        };

        project.Members.Add(new ProjectMember
        {
            UserId = userId,
            Role = "owner",
            JoinedAt = now,
            JoinedVia = "owner"
        });
        foreach (var memberId in memberIds)
        {
            project.Members.Add(new ProjectMember
            {
                UserId = memberId,
                Role = "member",
                JoinedAt = now,
                JoinedVia = "added"
            });
        }

        var defaultRoles = ProjectAccess.CreateDefaultRoles();
        foreach (var role in defaultRoles)
            project.Roles.Add(role);

        var channelPos = 0;
        for (var ci = 0; ci < layout.Length; ci++)
        {
            var catSpec = layout[ci];
            var category = new ChannelCategory
            {
                Name = catSpec.Name,
                Position = ci,
                Project = project
            };
            project.Categories.Add(category);

            foreach (var chSpec in catSpec.Channels)
            {
                var channel = new ProjectChannel
                {
                    Name = chSpec.Name,
                    Type = chSpec.Type,
                    Topic = chSpec.Topic,
                    IsPrivate = false,
                    AiAccess = chSpec.Type != "voice",
                    Position = channelPos++,
                    Project = project,
                    Category = category
                };
                category.Channels.Add(channel);
                project.Channels.Add(channel);
            }
        }

        db.Projects.Add(project);
        await db.SaveChangesAsync(ct);

        var adminRole = defaultRoles[0];
        var memberRole = defaultRoles[1];

        db.ProjectMemberRoles.Add(new ProjectMemberRole
        {
            ProjectId = project.ProjectId,
            UserId = userId,
            RoleId = adminRole.RoleId
        });
        foreach (var memberId in memberIds)
        {
            db.ProjectMemberRoles.Add(new ProjectMemberRole
            {
                ProjectId = project.ProjectId,
                UserId = memberId,
                RoleId = memberRole.RoleId
            });
        }

        ProjectAccess.AddAudit(db, project.ProjectId, userId, "đã tạo nhóm", name, "sparkles");
        foreach (var memberId in memberIds)
        {
            ProjectAccess.AddAudit(
                db,
                project.ProjectId,
                userId,
                "đã thêm thành viên",
                ProjectAccess.SafeTargetName(invitedUsers.GetValueOrDefault(memberId), memberId),
                "user-plus");
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var defaultChannelId = project.Channels
            .FirstOrDefault(c => c.Type == "text" && c.Name == "chung")?.ChannelId
            ?? project.Channels.FirstOrDefault(c => c.Type != "voice")?.ChannelId
            ?? project.Channels.FirstOrDefault()?.ChannelId
            ?? 0;

        return CreatedAtAction(nameof(GetById), new { id = project.ProjectId },
            new { project.ProjectId, Name = project.ProjectName, ChannelId = defaultChannelId, project.IsPublic });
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

        var access = await ProjectAccess.LoadContextAsync(db, id, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("MANAGE_MEMBERS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền thêm thành viên.");

        var targetUsers = await db.Users
            .AsNoTracking()
            .Where(u => targetIds.Contains(u.UserId))
            .ToDictionaryAsync(u => u.UserId, u => u.Username, ct);

        if (targetUsers.Count != targetIds.Count)
            return BadRequest("Có người dùng không tồn tại trong danh bạ.");
        if (await db.ProjectBans.AnyAsync(b => b.ProjectId == id && targetIds.Contains(b.UserId), ct))
            return Conflict("Có người dùng đang bị cấm khỏi nhóm. Hãy gỡ cấm trước khi thêm.");

        var added = 0;
        foreach (var targetId in targetIds.OrderBy(x => x))
        {
            await ProjectAccess.AcquireMembershipLockAsync(db, id, targetId, ct);
            if (await db.ProjectBans.AnyAsync(b => b.ProjectId == id && b.UserId == targetId, ct))
                return Conflict("Có người dùng đang bị cấm khỏi nhóm. Hãy gỡ cấm trước khi thêm.");

            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public."ProjectMembers" ("User_Id", "Project_Id", "Role", "JoinedAt", "JoinedVia")
                VALUES ({targetId}, {id}, 'member', clock_timestamp(), 'added')
                ON CONFLICT ("User_Id", "Project_Id") DO NOTHING
                """, ct);

            if (inserted > 0)
            {
                added++;
                await ProjectAccess.AssignDefaultMemberRoleAsync(db, id, targetId, ct);
                ProjectAccess.AddAudit(
                    db,
                    id,
                    userId,
                    "đã thêm thành viên",
                    ProjectAccess.SafeTargetName(targetUsers.GetValueOrDefault(targetId), targetId),
                    "user-plus");
            }
        }

        if (added > 0)
            await db.SaveChangesAsync(ct);

        await tx.CommitAsync(ct);

        var members = await LoadMemberDtosAsync(db, id, ct);
        return Ok(new { ProjectId = id, Added = added, Members = members });
    }

    [HttpDelete("{id:int}/members/me")]
    public async Task<IActionResult> Leave(int id, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var member = await db.ProjectMembers
            .FromSql($"""
                SELECT *
                FROM public."ProjectMembers"
                WHERE "Project_Id" = {id} AND "User_Id" = {userId}
                FOR UPDATE
                """)
            .AsNoTracking()
            .SingleOrDefaultAsync(ct);

        if (member is null)
            return NoContent();
        if (member.Role == "owner")
            return Conflict("Chủ nhóm không thể rời nhóm.");

        var username = await db.Users
            .AsNoTracking()
            .Where(u => u.UserId == userId)
            .Select(u => u.Username)
            .SingleOrDefaultAsync(ct);

        await db.ProjectMemberRoles
            .Where(mr => mr.ProjectId == id && mr.UserId == userId)
            .ExecuteDeleteAsync(ct);

        await db.ProjectMembers
            .Where(m => m.ProjectId == id && m.UserId == userId)
            .ExecuteDeleteAsync(ct);

        if (!await db.ProjectBans.AnyAsync(b => b.ProjectId == id && b.UserId == userId, ct))
        {
            ProjectAccess.AddAudit(
                db,
                id,
                userId,
                "đã rời nhóm",
                ProjectAccess.SafeTargetName(username, userId),
                "log-out");
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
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
                SELECT *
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

        var lockedProject = await db.Projects
            .FromSql($"""
                SELECT *
                FROM public."Projects"
                WHERE "Project_Id" = {id}
                FOR UPDATE
                """)
            .AsNoTracking()
            .Select(p => new { p.ProjectId, p.AvatarPath })
            .SingleOrDefaultAsync(ct);
        if (lockedProject is null)
            return NotFound();

        // Xoá theo thứ tự khoá ngoại trong cùng giao dịch; thông báo cũ chỉ tách khỏi việc đã xoá.
        await db.ChannelReadStates.Where(r => r.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.ChannelAllowedRoles
            .Where(ar => db.Channels.Any(c => c.ProjectId == id && c.ChannelId == ar.ChannelId))
            .ExecuteDeleteAsync(ct);
        await db.ProjectMemberRoles.Where(mr => mr.ProjectId == id).ExecuteDeleteAsync(ct);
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
            .Where(n => n.ProjectId == id || (n.TaskId != null && db.Tasks.Any(t => t.ProjectId == id && t.TaskId == n.TaskId)))
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.TaskId, (int?)null)
                .SetProperty(n => n.ProjectId, (int?)null)
                .SetProperty(n => n.ChannelId, (int?)null)
                .SetProperty(n => n.MessageId, (int?)null), ct);
        await db.Tasks.Where(t => t.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.ProjectMessages.Where(m => m.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.Channels.Where(c => c.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.ChannelCategories.Where(cat => cat.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.ProjectRoles.Where(r => r.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.ProjectAuditLogs.Where(a => a.ProjectId == id).ExecuteDeleteAsync(ct);
        await db.CalendarEvents
            .Where(e => e.ProjectId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, (int?)null), ct);
        await db.Projects.Where(p => p.ProjectId == id).ExecuteDeleteAsync(ct);

        await tx.CommitAsync(ct);

        DeleteAvatarFileIfOwned(lockedProject.AvatarPath);

        var uploadDir = Path.Combine(env.ContentRootPath, "App_Data", "uploads", id.ToString());
        if (Directory.Exists(uploadDir))
        {
            try { Directory.Delete(uploadDir, recursive: true); } catch { }
        }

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

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, id, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("ADMINISTRATOR"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền sửa nhóm.");

        var project = await db.Projects.SingleOrDefaultAsync(p => p.ProjectId == id, ct);
        if (project is null)
            return NotFound();

        var renamed = !string.Equals(project.ProjectName, name, StringComparison.Ordinal);
        project.ProjectName = name;
        project.Description = description;
        project.Color = color;
        project.IsPublic = request.IsPublic;

        ProjectAccess.AddAudit(
            db,
            id,
            userId,
            renamed ? "đã đổi tên nhóm thành" : "đã cập nhật thông tin nhóm",
            name,
            renamed ? "pencil" : "settings");

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Ok(new { ProjectId = id, Name = name, Description = description, Color = color, request.IsPublic });
    }

    [HttpPost("{id:int}/avatar")]
    [RequestSizeLimit(6_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 6_000_000)]
    public async Task<IActionResult> UploadAvatar(int id, IFormFile? file, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        if (file is null || file.Length == 0)
            return BadRequest("Vui lòng chọn tệp ảnh JPG hoặc PNG.");
        if (file.Length > MaxAvatarBytes)
            return BadRequest("Ảnh đại diện tối đa 5 MB.");

        var header = new byte[8];
        int read;
        await using (var peek = file.OpenReadStream())
        {
            read = await peek.ReadAsync(header, ct);
        }

        var ext = UsersController.DetectAvatarExtension(header, read);
        if (ext is null)
            return BadRequest("Chỉ nhận tệp ảnh JPG hoặc PNG hợp lệ.");

        var access = await ProjectAccess.LoadContextAsync(db, id, userId, lockMemberForShare: false, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("ADMINISTRATOR"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền sửa ảnh đại diện nhóm.");

        var project = await db.Projects.SingleOrDefaultAsync(p => p.ProjectId == id, ct);
        if (project is null)
            return NotFound();

        Directory.CreateDirectory(AvatarsRoot);
        var randomHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var fileName = $"{id}_{randomHex}.{ext}";
        var fullPath = Path.GetFullPath(Path.Combine(AvatarsRoot, fileName));
        if (!fullPath.StartsWith(AvatarsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return BadRequest("Đường dẫn tệp không hợp lệ.");

        var oldAvatar = project.AvatarPath;

        await using (var fs = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await file.CopyToAsync(fs, ct);
        }

        try
        {
            project.AvatarPath = fileName;
            ProjectAccess.AddAudit(db, id, userId, "đã cập nhật ảnh đại diện nhóm", project.ProjectName, "camera");
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            if (System.IO.File.Exists(fullPath))
                System.IO.File.Delete(fullPath);
            throw;
        }

        if (!string.Equals(oldAvatar, fileName, StringComparison.Ordinal))
            DeleteAvatarFileIfOwned(oldAvatar);

        await ChatHub.BroadcastProjectUpdatedAsync(hub, id, ct);

        return Ok(new { ProjectId = id, AvatarUrl = ToAvatarUrl(project.AvatarPath) });
    }

    [HttpDelete("{id:int}/avatar")]
    public async Task<IActionResult> DeleteAvatar(int id, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var access = await ProjectAccess.LoadContextAsync(db, id, userId, lockMemberForShare: false, ct);
        if (access is null)
            return NotFound();
        if (!access.Has("ADMINISTRATOR"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền sửa ảnh đại diện nhóm.");

        var project = await db.Projects.SingleOrDefaultAsync(p => p.ProjectId == id, ct);
        if (project is null)
            return NotFound();

        var oldAvatar = project.AvatarPath;
        project.AvatarPath = null;
        ProjectAccess.AddAudit(db, id, userId, "đã gỡ ảnh đại diện nhóm", project.ProjectName, "camera");
        await db.SaveChangesAsync(ct);

        DeleteAvatarFileIfOwned(oldAvatar);

        await ChatHub.BroadcastProjectUpdatedAsync(hub, id, ct);

        return Ok(new { ProjectId = id, AvatarUrl = (string?)null });
    }

    [HttpGet("avatars/{fileName}")]
    [AllowAnonymous]
    public IActionResult GetAvatar(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || !AvatarFileNamePattern.IsMatch(fileName))
            return NotFound();

        var fullPath = Path.GetFullPath(Path.Combine(AvatarsRoot, fileName));
        if (!fullPath.StartsWith(AvatarsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return NotFound();

        if (!System.IO.File.Exists(fullPath))
            return NotFound();

        var contentType = fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? "image/png"
            : "image/jpeg";

        Response.Headers.CacheControl = "public, max-age=86400";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return PhysicalFile(fullPath, contentType);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var access = await ProjectAccess.LoadContextAsync(db, id, userId, lockMemberForShare: false, ct);
        if (access is null)
            return NotFound();

        var project = await db.Projects
            .AsNoTracking()
            .Where(p => p.ProjectId == id)
            .Select(p => new
            {
                p.ProjectId,
                Name = p.ProjectName,
                p.Description,
                p.Color,
                p.AvatarPath,
                p.IsPublic,
                p.CreatedAt,
                Automod = new
                {
                    Enabled = p.AutomodEnabled,
                    BlockLinks = p.AutomodBlockLinks,
                    MaxMentions = p.AutomodMaxMentions,
                    BlockedWords = p.AutomodBlockedWords
                }
            })
            .SingleOrDefaultAsync(ct);

        if (project is null)
            return NotFound();

        var members = await db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.ProjectId == id)
            .OrderBy(m => m.JoinedAt)
            .ThenBy(m => m.UserId)
            .Select(m => new
            {
                m.UserId,
                m.User.Username,
                m.Role,
                RoleIds = m.MemberRoles.Select(mr => mr.RoleId).ToList(),
                m.JoinedAt,
                m.JoinedVia,
                m.Nickname,
                m.TimeoutUntil
            })
            .ToListAsync(ct);

        var ownerId = members.FirstOrDefault(m => m.Role == "owner")?.UserId ?? Guid.Empty;

        var roles = access.Roles.Select(r => new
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
        }).ToList();

        var categories = await db.ChannelCategories
            .AsNoTracking()
            .Where(c => c.ProjectId == id)
            .OrderBy(c => c.Position)
            .ThenBy(c => c.CategoryId)
            .Select(c => new
            {
                c.CategoryId,
                c.Name,
                c.Position
            })
            .ToListAsync(ct);

        var rawChannels = await db.Channels
            .AsNoTracking()
            .Where(c => c.ProjectId == id)
            .OrderBy(c => c.Position)
            .ThenBy(c => c.ChannelId)
            .Select(c => new
            {
                c.ChannelId,
                c.Name,
                c.Type,
                c.CategoryId,
                c.Topic,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList(),
                c.AiAccess,
                c.Position
            })
            .ToListAsync(ct);

        var visibleChannels = rawChannels
            .Where(c => access.CanSeeChannel(c.IsPrivate, c.AllowedRoleIds))
            .ToList();

        var readStates = await db.ChannelReadStates
            .AsNoTracking()
            .Where(r => r.ProjectId == id && r.UserId == userId)
            .ToDictionaryAsync(r => r.ChannelId, r => r.LastReadAt, ct);

        var textChannelIds = visibleChannels
            .Where(c => c.Type != "voice")
            .Select(c => c.ChannelId)
            .ToArray();

        var meMember = members.FirstOrDefault(m => m.UserId == userId);
        var mentionTargets = new HashSet<string>(StringComparer.Ordinal) { "@everyone" };
        if (meMember is not null)
        {
            if (!string.IsNullOrWhiteSpace(meMember.Username)) mentionTargets.Add($"@{meMember.Username}");
            if (!string.IsNullOrWhiteSpace(meMember.Nickname)) mentionTargets.Add($"@{meMember.Nickname}");
        }
        foreach (var role in access.Roles)
        {
            if (!role.IsDefault && role.Mentionable && access.AssignedRoleIds.Contains(role.RoleId))
                mentionTargets.Add($"@{role.Name}");
        }

        var unreadCandidates = textChannelIds.Length == 0
            ? []
            : await db.ProjectMessages
                .AsNoTracking()
                .Where(m => m.ProjectId == id &&
                    textChannelIds.Contains(m.ChannelId) &&
                    m.ThreadParentId == null &&
                    m.SentByUserId != userId)
                .Select(m => new { m.ChannelId, m.SendAt, m.Content })
                .ToListAsync(ct);

        var unreadCounts = textChannelIds
            .Select(cid =>
            {
                var hasSince = readStates.TryGetValue(cid, out var since);
                var unreadMsgs = unreadCandidates
                    .Where(m => m.ChannelId == cid && (!hasSince || m.SendAt > since))
                    .ToList();
                var mentions = unreadMsgs.Count(m =>
                    mentionTargets.Any(t => m.Content.Contains(t, StringComparison.Ordinal)));
                return new { ChannelId = cid, Count = unreadMsgs.Count, Mentions = mentions };
            })
            .ToList();

        var memberSet = members.Select(m => m.UserId).ToHashSet();
        var onlineUserIds = presence.GetOnlineUserIds().Where(memberSet.Contains).ToArray();

        object[] bans = [];
        if (access.Has("MANAGE_MEMBERS"))
        {
            var banRows = await (
                from b in db.ProjectBans.AsNoTracking()
                where b.ProjectId == id
                join targetUser in db.Users.AsNoTracking() on b.UserId equals targetUser.UserId into targets
                from targetUser in targets.DefaultIfEmpty()
                join actorUser in db.Users.AsNoTracking() on b.BannedBy equals (Guid?)actorUser.UserId into actors
                from actorUser in actors.DefaultIfEmpty()
                orderby b.BannedAt descending
                select (object)new
                {
                    b.UserId,
                    Username = targetUser != null ? targetUser.Username : "",
                    b.Reason,
                    b.BannedAt,
                    b.BannedBy,
                    BannedByUsername = actorUser != null ? actorUser.Username : ""
                }
            ).ToListAsync(ct);
            bans = [.. banRows];
        }

        object[] auditLog = [];
        if (access.Has("ADMINISTRATOR"))
        {
            var auditRows = await (
                from a in db.ProjectAuditLogs.AsNoTracking()
                where a.ProjectId == id
                join actorUser in db.Users.AsNoTracking() on a.ActorUserId equals (Guid?)actorUser.UserId into actors
                from actorUser in actors.DefaultIfEmpty()
                orderby a.AuditId descending
                select (object)new
                {
                    a.AuditId,
                    ActorId = a.ActorUserId,
                    ActorUsername = actorUser != null ? actorUser.Username : "",
                    a.Action,
                    a.Target,
                    a.Icon,
                    a.CreatedAt
                }
            ).Take(100).ToListAsync(ct);
            auditLog = [.. auditRows];
        }

        var linkedEventId = await db.CalendarEvents
            .AsNoTracking()
            .Where(e => e.ProjectId == id)
            .OrderByDescending(e => e.EventId)
            .Select(e => (int?)e.EventId)
            .FirstOrDefaultAsync(ct);

        return Ok(new
        {
            project.ProjectId,
            project.Name,
            project.Description,
            project.Color,
            AvatarUrl = ToAvatarUrl(project.AvatarPath),
            project.IsPublic,
            project.CreatedAt,
            EventId = linkedEventId,
            OwnerId = ownerId == Guid.Empty ? (Guid?)null : ownerId,
            Muted = access.Member.IsMuted,
            ReadStates = readStates,
            UnreadCounts = unreadCounts,
            OnlineUserIds = onlineUserIds,
            project.Automod,
            Roles = roles,
            Categories = categories,
            Members = members,
            Channels = visibleChannels,
            Bans = bans,
            AuditLog = auditLog
        });
    }

    [HttpPut("{id:int}/mute")]
    public async Task<IActionResult> UpdateMute(
        int id, UpdateProjectMuteRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var access = await ProjectAccess.LoadContextAsync(db, id, userId, lockMemberForShare: false, ct);
        if (access is null)
            return NotFound();

        await db.ProjectMembers
            .Where(m => m.ProjectId == id && m.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsMuted, request.Muted), ct);

        await hub.Clients.Group(ChatHub.UserGroup(userId))
            .SendAsync("ProjectMuteUpdated", new { projectId = id, muted = request.Muted }, ct);

        return Ok(new { ProjectId = id, request.Muted });
    }

    [HttpPost("{id:int}/read")]
    public async Task<IActionResult> MarkProjectRead(int id, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var access = await ProjectAccess.LoadContextAsync(db, id, userId, lockMemberForShare: false, ct);
        if (access is null)
            return NotFound();

        var channels = await db.Channels
            .AsNoTracking()
            .Where(c => c.ProjectId == id && c.Type != "voice")
            .Select(c => new
            {
                c.ChannelId,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .ToListAsync(ct);

        var visibleIds = channels
            .Where(c => access.CanSeeChannel(c.IsPrivate, c.AllowedRoleIds))
            .Select(c => c.ChannelId)
            .ToList();

        var now = DateTime.UtcNow;
        foreach (var cid in visibleIds)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public."ChannelReadStates" ("User_Id", "Channel_Id", "Project_Id", "LastReadAt")
                VALUES ({userId}, {cid}, {id}, {now})
                ON CONFLICT ("User_Id", "Channel_Id") DO UPDATE
                SET "LastReadAt" = GREATEST(public."ChannelReadStates"."LastReadAt", EXCLUDED."LastReadAt")
                """, ct);

            await hub.Clients.Group(ChatHub.UserGroup(userId))
                .SendAsync("ReadStateUpdated", new { projectId = id, channelId = cid, lastReadAt = now }, ct);
        }

        return NoContent();
    }
}
