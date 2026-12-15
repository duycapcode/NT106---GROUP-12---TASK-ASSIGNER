using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;
using TaskFlow.Api.Data;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Controllers;

public record CreateProjectRequest(
    string? Name,
    string? Description = null,
    string? Color = null,
    string Template = "blank",
    string[]? MemberIds = null
);

[ApiController]
[Route("api/projects")]
[Authorize]
public class ProjectsController(AppDbContext db) : ControllerBase
{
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
                m.Role
            })
            .ToListAsync(ct);

        return Ok(projects);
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
        if (request.Template != "blank" || request.MemberIds is { Length: > 0 })
            return BadRequest("Bước này chỉ hỗ trợ mẫu Tự tạo, chưa thêm thành viên.");
        if (!await db.Users.AnyAsync(u => u.UserId == userId, ct))
            return Conflict("Tài khoản chưa có hồ sơ trong Users.");

        var project = new Project
        {
            ProjectName = name,
            Description = description,
            Color = color,
            StartDate = DateTime.UtcNow,
            DueDate = null
        };

        project.Members.Add(new ProjectMember
        {
            UserId = userId,
            Role = "owner"
        });

        var channel = new ProjectChannel { Name = "chung", Type = "text" };
        project.Channels.Add(channel);
        db.Projects.Add(project);
        await db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(GetById), new { id = project.ProjectId },
            new { project.ProjectId, Name = project.ProjectName, channel.ChannelId });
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