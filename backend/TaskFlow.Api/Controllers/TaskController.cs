using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Models;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CreateProjectTaskRequest(
    string? Title,
    Guid? AssigneeId = null,
    string? Description = null,
    DateTimeOffset? DueDate = null,
    string? Status = null
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateTaskStatusRequest(string? Status, int Version);

public record ProjectTaskDto(
    int TaskId, int ProjectId, string? Title, string? Description, string? Status,
    Guid? CreatedByUserId, Guid? AssigneeId, DateTime? StartDate, DateTime? DueDate,
    DateTime? CreatedAt, DateTime? FinishedAt, int Version
);

[ApiController]
[Authorize]
[Route("api/projects/{projectId:int}/tasks")]
public class TasksController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(int projectId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();

        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: false, ct);
        if (access is null) return NotFound();
        if (!access.Has("VIEW_TASKS")) return Forbid();

        var tasks = await db.Tasks
            .AsNoTracking()
            .Where(t => t.ProjectId == projectId)
            .OrderBy(t => t.TaskId)
            .ToListAsync(ct);

        return Ok(tasks.Select(ToDto).ToList());
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        int projectId, CreateProjectTaskRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();

        var title = request.Title?.Trim();
        var description = request.Description?.Trim();
        var status = request.Status ?? "todo";
        if (string.IsNullOrEmpty(title) || title.Length > 200)
            return BadRequest("Tên công việc cần từ 1 đến 200 ký tự.");
        if (description?.Length > 4000)
            return BadRequest("Mô tả tối đa 4000 ký tự.");
        if (!IsValidStatus(status))
            return BadRequest("Trạng thái không hợp lệ.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();
        if (!access.Has("EDIT_TASKS") && !access.Has("ASSIGN_TASKS")) return Forbid();

        if (request.AssigneeId is Guid assignee && assignee != actorId)
        {
            if (!access.Has("ASSIGN_TASKS")) return Forbid();
            if (!await ActiveMember(projectId, assignee, true).AnyAsync(ct))
                return BadRequest("Người nhận phải là thành viên đang hoạt động trong nhóm.");
        }

        var now = DateTime.UtcNow;
        var task = new TaskItem
        {
            ProjectId = projectId,
            Title = title,
            Description = description,
            Status = status,
            CreatedByUserId = actorId,
            AssignedToUserId = request.AssigneeId,
            StartDate = status == "todo" ? null : now,
            DueDate = request.DueDate?.UtcDateTime,
            CreatedAt = now,
            FinishedAt = status == "done" ? now : null,
            Version = 1
        };

        db.Tasks.Add(task);
        RecordChange(task, actorId, "created", null, status, request.AssigneeId, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return StatusCode(StatusCodes.Status201Created, ToDto(task));
    }

    [HttpPatch("{taskId:int}/status")]
    public async Task<IActionResult> UpdateStatus(
        int projectId, int taskId, UpdateTaskStatusRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();

        var status = request.Status;
        if (status is null || !IsValidStatus(status) || request.Version < 1)
            return BadRequest("Trạng thái hoặc phiên bản không hợp lệ.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();

        var task = await db.Tasks.SingleOrDefaultAsync(
            t => t.ProjectId == projectId && t.TaskId == taskId, ct);
        if (task is null) return NotFound();

        var canEditAny = access.IsAll || access.Has("EDIT_TASKS") || access.Has("ASSIGN_TASKS");
        var isOwnTask = access.Has("VIEW_TASKS") && (task.AssignedToUserId == actorId || task.CreatedByUserId == actorId);
        if (!canEditAny && !isOwnTask)
            return Forbid();

        if (task.Version != request.Version) return StaleVersion();
        if (task.Status == status) return Ok(ToDto(task));

        var oldStatus = task.Status;
        var now = DateTime.UtcNow;
        task.Status = status;
        task.Version++;
        if (status != "todo") task.StartDate ??= now;
        task.FinishedAt = status == "done" ? now : null;

        // Kiểm tra Version gốc trước khi thêm lịch sử cho phiên bản mới.
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return StaleVersion();
        }

        var recipient = task.AssignedToUserId is Guid assigned && assigned != actorId
            ? assigned : task.CreatedByUserId;
        if (recipient is Guid other && other != actorId &&
            !await ActiveMember(projectId, other, true).AnyAsync(ct))
            recipient = null;

        RecordChange(task, actorId, "status", oldStatus, status, recipient, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(ToDto(task));
    }

    private IQueryable<ProjectMember> ActiveMember(int projectId, Guid userId, bool forWrite)
    {
        // Giữ vai trò và tư cách thành viên ổn định trong giao dịch ghi.
        var member = forWrite
            ? db.ProjectMembers.FromSql($"""
                SELECT *
                FROM public."ProjectMembers"
                WHERE "Project_Id" = {projectId} AND "User_Id" = {userId}
                FOR SHARE
                """)
            : db.ProjectMembers.Where(m => m.ProjectId == projectId && m.UserId == userId);

        return member.AsNoTracking().Where(m => !db.ProjectBans.Any(
            b => b.ProjectId == m.ProjectId && b.UserId == m.UserId));
    }

    private void RecordChange(TaskItem task, Guid actorId, string kind, string? oldStatus,
        string newStatus, Guid? recipient, DateTime now)
    {
        db.TaskHistory.Add(new TaskHistoryEntry
        {
            Task = task,
            ActorUserId = actorId,
            Kind = kind,
            OldStatus = oldStatus,
            NewStatus = newStatus,
            Version = task.Version,
            CreatedAt = now
        });

        if (recipient is null || recipient == actorId) return;
        var label = newStatus switch
        {
            "todo" => "Cần làm",
            "doing" => "Đang làm",
            "review" => "Chờ duyệt",
            _ => "Hoàn tất"
        };
        db.Notifications.Add(new Notification
        {
            Task = task,
            UserReceiveId = recipient,
            Title = kind == "created" ? "Bạn được giao công việc mới" : "Công việc đổi trạng thái",
            Content = $"{task.Title} — {label}",
            CreatedAt = now
        });
    }

    private ConflictObjectResult StaleVersion() =>
        Conflict("Công việc đã thay đổi. Tải lại danh sách rồi thử lại.");

    private static bool IsValidStatus(string status) =>
        status is "todo" or "doing" or "review" or "done";

    private static ProjectTaskDto ToDto(TaskItem t) => new(
        t.TaskId, t.ProjectId, t.Title, t.Description, t.Status, t.CreatedByUserId,
        t.AssignedToUserId, t.StartDate, t.DueDate, t.CreatedAt, t.FinishedAt, t.Version);
}
