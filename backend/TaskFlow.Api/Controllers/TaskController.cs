using System.Text.Json;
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
public record SubtaskSeedInput(string? Title, bool Done = false, Guid? AssigneeId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CreateProjectTaskRequest(
    string? Title,
    Guid? AssigneeId = null,
    string? Description = null,
    DateTimeOffset? DueDate = null,
    string? Status = null,
    string? Priority = null,
    Guid? ReviewerId = null,
    string[]? Labels = null,
    string? DueTime = null,
    List<SubtaskSeedInput>? Subtasks = null,
    DateTimeOffset? StartDate = null
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateTaskStatusRequest(string? Status, int Version);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record TaskVersionRequest(int Version);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateProjectTaskRequest(
    int Version,
    string? Title = null,
    string? Description = null,
    string? Status = null,
    string? Priority = null,
    bool HasDueDate = false,
    DateTimeOffset? DueDate = null,
    bool HasDueTime = false,
    string? DueTime = null,
    string[]? Labels = null,
    bool HasAssigneeId = false,
    Guid? AssigneeId = null,
    bool HasReviewerId = false,
    Guid? ReviewerId = null,
    int? TargetProjectId = null,
    int? BeforeTaskId = null,
    bool MoveToEnd = false,
    bool HasStartDate = false,
    DateTimeOffset? StartDate = null
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record BulkTaskActionRequest(
    string? Action,
    int[]? TaskIds,
    string? Status = null,
    string? Priority = null,
    DateTimeOffset? DueDate = null,
    string? DueTime = null,
    Guid? AssigneeId = null,
    bool HasAssigneeId = false,
    int? TargetProjectId = null
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CreateSubtaskRequest(string? Title, Guid? AssigneeId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateSubtaskRequest(bool? Done = null, string? Title = null, Guid? AssigneeId = null, bool HasAssigneeId = false);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CreateTaskCommentRequest(string? Content);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ShareTaskRequest(int? ChannelId = null, string? Note = null);

public record TaskSubtaskDto(int Id, string Title, bool Done, Guid? AssigneeId);
public record TaskCommentDto(int Id, Guid AuthorId, string AuthorUsername, DateTime At, string Text);
public record TaskActivityDto(int Id, Guid ActorId, string ActorUsername, DateTime At, string Kind, string? Value);

public record ProjectTaskDto(
    int TaskId,
    int ProjectId,
    string? Title,
    string? Description,
    string? Status,
    string Priority,
    Guid? CreatedByUserId,
    Guid? AssigneeId,
    Guid? ReviewerId,
    string[] Labels,
    DateTime? StartDate,
    DateTime? DueDate,
    string? DueTime,
    DateTime? CreatedAt,
    DateTime? FinishedAt,
    int Order,
    int Version,
    TaskSubtaskDto[] Subtasks,
    TaskCommentDto[] Comments,
    TaskActivityDto[] Activity
);

[ApiController]
[Authorize]
[Route("api/projects/{projectId:int}/tasks")]
public class TasksController(AppDbContext db, IHubContext<ChatHub> hub) : ControllerBase
{
    private const string StartAfterDueText = "Ngày bắt đầu phải trước hoặc trùng hạn chót.";
    public static bool StartsAfterDue(DateTime? start, DateTime? due) => start is { } s && due is { } d && s > d;

    private static readonly Regex TimePattern = new(@"^([01]\d|2[0-3]):[0-5]\d$", RegexOptions.Compiled);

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
            .OrderBy(t => t.SortOrder)
            .ThenBy(t => t.TaskId)
            .ToListAsync(ct);

        return Ok(await HydrateAsync(tasks, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        int projectId, CreateProjectTaskRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();

        var title = request.Title?.Trim();
        var description = request.Description?.Trim() ?? "";
        var status = request.Status ?? "todo";
        var priority = request.Priority ?? "medium";
        var dueTime = string.IsNullOrWhiteSpace(request.DueTime) ? null : request.DueTime.Trim();
        var labels = CleanLabels(request.Labels);

        if (string.IsNullOrEmpty(title) || title.Length > 200)
            return BadRequest("Tên công việc cần từ 1 đến 200 ký tự.");
        if (description.Length > 4000)
            return BadRequest("Mô tả tối đa 4000 ký tự.");
        if (!IsValidStatus(status))
            return BadRequest("Trạng thái không hợp lệ.");
        if (!IsValidPriority(priority))
            return BadRequest("Mức ưu tiên không hợp lệ.");
        if (dueTime is not null && !TimePattern.IsMatch(dueTime))
            return BadRequest("Giờ hạn chót cần có dạng HH:mm.");
        if (StartsAfterDue(request.StartDate?.UtcDateTime, request.DueDate?.UtcDateTime))
            return BadRequest(StartAfterDueText);
        if (request.Subtasks is { Count: > 30 })
            return BadRequest("Tối đa 30 việc con.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();
        if (!access.Has("VIEW_TASKS")) return Forbid();
        if (!access.Has("EDIT_TASKS") && !access.Has("ASSIGN_TASKS")) return Forbid();

        if (request.AssigneeId is Guid assignee && assignee != actorId)
        {
            if (!access.Has("ASSIGN_TASKS")) return Forbid();
            if (!await ActiveMember(projectId, assignee, true).AnyAsync(ct))
                return BadRequest("Người nhận phải là thành viên đang hoạt động trong nhóm.");
        }
        if (request.ReviewerId is Guid reviewer)
        {
            if (!await ActiveMember(projectId, reviewer, true).AnyAsync(ct))
                return BadRequest("Người duyệt phải là thành viên đang hoạt động trong nhóm.");
        }

        var maxOrder = await db.Tasks
            .Where(t => t.ProjectId == projectId && t.Status == status)
            .Select(t => (int?)t.SortOrder)
            .MaxAsync(ct) ?? -1;

        var now = DateTime.UtcNow;
        var task = new TaskItem
        {
            ProjectId = projectId,
            Title = title,
            Description = description,
            Status = status,
            Priority = priority,
            SortOrder = maxOrder + 1,
            Labels = labels,
            DueTime = dueTime,
            CreatedByUserId = actorId,
            AssignedToUserId = request.AssigneeId,
            ReviewerUserId = request.ReviewerId,
            StartDate = request.StartDate?.UtcDateTime ?? (status == "todo" ? null : now),
            DueDate = request.DueDate?.UtcDateTime,
            CreatedAt = now,
            FinishedAt = status == "done" ? now : null,
            Version = 1
        };

        if (request.Subtasks is { Count: > 0 } seedSubs)
        {
            var pos = 0;
            foreach (var sub in seedSubs)
            {
                var stitle = sub.Title?.Trim();
                if (string.IsNullOrEmpty(stitle)) continue;
                task.Subtasks.Add(new TaskSubtask
                {
                    Title = stitle.Length > 200 ? stitle[..200] : stitle,
                    IsDone = sub.Done,
                    AssigneeUserId = sub.AssigneeId,
                    Position = pos++,
                    CreatedAt = now
                });
            }
        }

        db.Tasks.Add(task);
        RecordChange(task, actorId, "created", null, status, null, request.AssigneeId, now);
        var addedNotis = CaptureAddedNotifications();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await NotificationService.BroadcastAsync(db, hub, addedNotis, ct);
        await ChatHub.BroadcastTasksUpdatedAsync(hub, projectId, ct);
        return StatusCode(StatusCodes.Status201Created, (await HydrateAsync([task], ct))[0]);
    }

    [HttpPut("{taskId:int}")]
    public async Task<IActionResult> Update(
        int projectId, int taskId, UpdateProjectTaskRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();
        if (request.Version < 1)
            return BadRequest("Phiên bản công việc không hợp lệ.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();
        if (!access.Has("VIEW_TASKS")) return Forbid();

        var task = await db.Tasks.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.TaskId == taskId, ct);
        if (task is null) return NotFound();

        var canEditAny = access.IsAll || access.Has("EDIT_TASKS") || access.Has("ASSIGN_TASKS");
        var isOwnTask = task.AssignedToUserId == actorId || task.CreatedByUserId == actorId;
        if (!canEditAny && !isOwnTask) return Forbid();

        if (task.Version != request.Version) return StaleVersion();

        var targetProjectId = request.TargetProjectId ?? projectId;
        if (targetProjectId != projectId)
        {
            if (!access.IsAll && !access.Has("EDIT_TASKS")) return Forbid();
            var destAccess = await ProjectAccess.LoadContextAsync(db, targetProjectId, actorId, lockMemberForShare: true, ct);
            if (destAccess is null) return NotFound("Không tìm thấy nhóm đích.");
            if (!destAccess.Has("VIEW_TASKS") || (!destAccess.IsAll && !destAccess.Has("EDIT_TASKS") && !destAccess.Has("ASSIGN_TASKS")))
                return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền chuyển việc sang nhóm đích.");
        }

        var now = DateTime.UtcNow;
        var changed = false;

        if (request.Title is not null)
        {
            var title = request.Title.Trim();
            if (string.IsNullOrEmpty(title) || title.Length > 200)
                return BadRequest("Tên công việc cần từ 1 đến 200 ký tự.");
            if (!string.Equals(task.Title, title, StringComparison.Ordinal))
            {
                task.Title = title;
                RecordChange(task, actorId, "title", null, task.Status ?? "todo", title, null, now);
                changed = true;
            }
        }

        if (request.Description is not null)
        {
            var desc = request.Description.Trim();
            if (desc.Length > 4000) return BadRequest("Mô tả tối đa 4000 ký tự.");
            if (!string.Equals(task.Description ?? "", desc, StringComparison.Ordinal))
            {
                task.Description = desc;
                changed = true;
            }
        }

        if (request.Priority is not null)
        {
            if (!IsValidPriority(request.Priority)) return BadRequest("Mức ưu tiên không hợp lệ.");
            if (!string.Equals(task.Priority, request.Priority, StringComparison.Ordinal))
            {
                task.Priority = request.Priority;
                RecordChange(task, actorId, "priority", null, task.Status ?? "todo", request.Priority, null, now);
                changed = true;
            }
        }

        if (request.Labels is not null)
        {
            var clean = CleanLabels(request.Labels);
            if (!task.Labels.SequenceEqual(clean, StringComparer.Ordinal))
            {
                task.Labels = clean;
                changed = true;
            }
        }

        if (request.HasDueTime)
        {
            var dt = string.IsNullOrWhiteSpace(request.DueTime) ? null : request.DueTime.Trim();
            if (dt is not null && !TimePattern.IsMatch(dt))
                return BadRequest("Giờ hạn chót cần có dạng HH:mm.");
            if (!string.Equals(task.DueTime, dt, StringComparison.Ordinal))
            {
                task.DueTime = dt;
                changed = true;
            }
        }

        if (request.HasDueDate)
        {
            var nextDue = request.DueDate?.UtcDateTime;
            var oldDay = task.DueDate?.ToUniversalTime().ToString("yyyy-MM-dd");
            var newDay = nextDue?.ToUniversalTime().ToString("yyyy-MM-dd");
            if (!string.Equals(oldDay, newDay, StringComparison.Ordinal))
            {
                task.DueDate = nextDue;
                RecordChange(task, actorId, "due", null, task.Status ?? "todo", newDay ?? "", null, now);
                changed = true;
            }
        }

        if (request.HasStartDate)
        {
            var nextStart = request.StartDate?.UtcDateTime;
            if (StartsAfterDue(nextStart, task.DueDate)) return BadRequest(StartAfterDueText);
            if (task.StartDate != nextStart)
            {
                task.StartDate = nextStart;
                changed = true;
            }
        }

        if (request.HasAssigneeId)
        {
            if (request.AssigneeId != task.AssignedToUserId)
            {
                if (request.AssigneeId is Guid nextAssignee && nextAssignee != actorId)
                {
                    if (!access.IsAll && !access.Has("ASSIGN_TASKS")) return Forbid();
                    if (!await ActiveMember(targetProjectId, nextAssignee, true).AnyAsync(ct))
                        return BadRequest("Người phụ trách phải là thành viên đang hoạt động trong nhóm.");
                }
                task.AssignedToUserId = request.AssigneeId;
                RecordChange(
                    task, actorId, "assignee", null, task.Status ?? "todo",
                    request.AssigneeId?.ToString() ?? "", request.AssigneeId, now);
                changed = true;
            }
        }

        if (request.HasReviewerId)
        {
            if (request.ReviewerId != task.ReviewerUserId)
            {
                if (!canEditAny) return Forbid();
                if (request.ReviewerId is Guid nextReviewer &&
                    !await ActiveMember(targetProjectId, nextReviewer, true).AnyAsync(ct))
                    return BadRequest("Người duyệt phải là thành viên đang hoạt động trong nhóm.");
                task.ReviewerUserId = request.ReviewerId;
                RecordChange(
                    task, actorId, "reviewer", null, task.Status ?? "todo",
                    request.ReviewerId?.ToString() ?? "", request.ReviewerId, now);
                changed = true;
            }
        }

        if (targetProjectId != projectId)
        {
            if (task.AssignedToUserId is Guid curAssignee &&
                !await ActiveMember(targetProjectId, curAssignee, true).AnyAsync(ct))
                task.AssignedToUserId = null;
            if (task.ReviewerUserId is Guid curReviewer &&
                !await ActiveMember(targetProjectId, curReviewer, true).AnyAsync(ct))
                task.ReviewerUserId = null;
            task.ProjectId = targetProjectId;
            RecordChange(task, actorId, "project", null, task.Status ?? "todo", targetProjectId.ToString(), null, now);
            changed = true;
        }

        var nextStatus = request.Status ?? task.Status ?? "todo";
        if (!IsValidStatus(nextStatus)) return BadRequest("Trạng thái không hợp lệ.");
        var statusChanged = !string.Equals(task.Status, nextStatus, StringComparison.Ordinal);
        if (statusChanged)
        {
            var oldStatus = task.Status;
            task.Status = nextStatus;
            if (nextStatus != "todo") task.StartDate ??= now;
            task.FinishedAt = nextStatus == "done" ? now : null;
            var recipient = ResolveStatusRecipient(task, actorId);
            if (recipient is Guid other && !await ActiveMember(targetProjectId, other, true).AnyAsync(ct))
                recipient = null;
            RecordChange(task, actorId, "status", oldStatus, nextStatus, nextStatus, recipient, now);
            changed = true;
        }

        if (statusChanged || request.BeforeTaskId.HasValue || request.MoveToEnd || targetProjectId != projectId)
        {
            await ReorderColumnAsync(targetProjectId, nextStatus, task, request.BeforeTaskId, ct);
            changed = true;
        }

        if (!changed)
            return Ok((await HydrateAsync([task], ct))[0]);

        task.Version++;
        var addedNotis = CaptureAddedNotifications();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return StaleVersion();
        }

        await tx.CommitAsync(ct);
        await NotificationService.BroadcastAsync(db, hub, addedNotis, ct);
        await ChatHub.BroadcastTasksUpdatedAsync(hub, projectId, ct);
        if (targetProjectId != projectId)
            await ChatHub.BroadcastTasksUpdatedAsync(hub, targetProjectId, ct);
        return Ok((await HydrateAsync([task], ct))[0]);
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
        if (!access.Has("VIEW_TASKS")) return Forbid();

        var task = await db.Tasks.SingleOrDefaultAsync(
            t => t.ProjectId == projectId && t.TaskId == taskId, ct);
        if (task is null) return NotFound();

        var canEditAny = access.IsAll || access.Has("EDIT_TASKS") || access.Has("ASSIGN_TASKS");
        var isOwnTask = task.AssignedToUserId == actorId || task.CreatedByUserId == actorId;
        if (!canEditAny && !isOwnTask)
            return Forbid();

        if (task.Version != request.Version) return StaleVersion();
        if (task.Status == status) return Ok((await HydrateAsync([task], ct))[0]);

        var oldStatus = task.Status;
        var now = DateTime.UtcNow;
        task.Status = status;
        task.Version++;
        if (status != "todo") task.StartDate ??= now;
        task.FinishedAt = status == "done" ? now : null;
        await ReorderColumnAsync(projectId, status, task, null, ct);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return StaleVersion();
        }

        var recipient = ResolveStatusRecipient(task, actorId);
        if (recipient is Guid other && other != actorId &&
            !await ActiveMember(projectId, other, true).AnyAsync(ct))
            recipient = null;

        RecordChange(task, actorId, "status", oldStatus, status, status, recipient, now);
        var addedNotis = CaptureAddedNotifications();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await NotificationService.BroadcastAsync(db, hub, addedNotis, ct);
        await ChatHub.BroadcastTasksUpdatedAsync(hub, projectId, ct);
        return Ok((await HydrateAsync([task], ct))[0]);
    }

    [HttpPost("{taskId:int}/approve")]
    public Task<IActionResult> Approve(int projectId, int taskId, TaskVersionRequest request, CancellationToken ct) =>
        ReviewDecisionAsync(projectId, taskId, request.Version, "done", "approved", ct);

    [HttpPost("{taskId:int}/request-changes")]
    public Task<IActionResult> RequestChanges(int projectId, int taskId, TaskVersionRequest request, CancellationToken ct) =>
        ReviewDecisionAsync(projectId, taskId, request.Version, "doing", "changes", ct);

    private async Task<IActionResult> ReviewDecisionAsync(
        int projectId, int taskId, int version, string targetStatus, string historyKind, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();
        if (version < 1) return BadRequest("Phiên bản không hợp lệ.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();
        if (!access.Has("VIEW_TASKS")) return Forbid();

        var task = await db.Tasks.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.TaskId == taskId, ct);
        if (task is null) return NotFound();
        if (task.Version != version) return StaleVersion();
        if (task.Status != "review")
            return BadRequest("Chỉ thao tác được với công việc đang chờ duyệt.");

        var isAllowedReviewer = task.ReviewerUserId == actorId ||
            (task.ReviewerUserId is null && (access.IsAll || access.Has("EDIT_TASKS") || access.Has("ASSIGN_TASKS")));
        if (!isAllowedReviewer)
            return StatusCode(StatusCodes.Status403Forbidden, "Chỉ người duyệt mới thực hiện được thao tác này.");

        var oldStatus = task.Status;
        var now = DateTime.UtcNow;
        task.Status = targetStatus;
        task.FinishedAt = targetStatus == "done" ? now : null;
        task.Version++;
        await ReorderColumnAsync(projectId, targetStatus, task, null, ct);

        var recipient = ResolveStatusRecipient(task, actorId);
        if (recipient is Guid other && !await ActiveMember(projectId, other, true).AnyAsync(ct))
            recipient = null;
        RecordChange(task, actorId, historyKind, oldStatus, targetStatus, targetStatus, recipient, now);
        var addedNotis = CaptureAddedNotifications();

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return StaleVersion();
        }

        await tx.CommitAsync(ct);
        await NotificationService.BroadcastAsync(db, hub, addedNotis, ct);
        await ChatHub.BroadcastTasksUpdatedAsync(hub, projectId, ct);
        return Ok((await HydrateAsync([task], ct))[0]);
    }

    [HttpPost("{taskId:int}/duplicate")]
    public async Task<IActionResult> Duplicate(int projectId, int taskId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();
        if (!access.Has("VIEW_TASKS")) return Forbid();
        if (!access.Has("EDIT_TASKS") && !access.Has("ASSIGN_TASKS")) return Forbid();

        var source = await db.Tasks
            .AsNoTracking()
            .Include(t => t.Subtasks)
            .SingleOrDefaultAsync(t => t.ProjectId == projectId && t.TaskId == taskId, ct);
        if (source is null) return NotFound();

        var assignee = source.AssignedToUserId is Guid a && await ActiveMember(projectId, a, true).AnyAsync(ct) ? a : (Guid?)null;
        var reviewer = source.ReviewerUserId is Guid r && await ActiveMember(projectId, r, true).AnyAsync(ct) ? r : (Guid?)null;

        var copyTitle = $"{source.Title} (bản sao)".Trim();
        if (copyTitle.Length > 200) copyTitle = copyTitle[..200];

        var maxOrder = await db.Tasks
            .Where(t => t.ProjectId == projectId && t.Status == "todo")
            .Select(t => (int?)t.SortOrder)
            .MaxAsync(ct) ?? -1;

        var now = DateTime.UtcNow;
        var copy = new TaskItem
        {
            ProjectId = projectId,
            Title = copyTitle,
            Description = source.Description,
            Status = "todo",
            Priority = IsValidPriority(source.Priority) ? source.Priority : "medium",
            SortOrder = maxOrder + 1,
            Labels = [.. source.Labels],
            DueDate = source.DueDate,
            DueTime = source.DueTime,
            CreatedByUserId = actorId,
            AssignedToUserId = assignee,
            ReviewerUserId = reviewer,
            CreatedAt = now,
            Version = 1
        };

        var pos = 0;
        foreach (var s in source.Subtasks.OrderBy(x => x.Position).ThenBy(x => x.SubtaskId))
        {
            copy.Subtasks.Add(new TaskSubtask
            {
                Title = s.Title,
                IsDone = false,
                AssigneeUserId = s.AssigneeUserId,
                Position = pos++,
                CreatedAt = now
            });
        }

        db.Tasks.Add(copy);
        RecordChange(copy, actorId, "created", null, "todo", null, null, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastTasksUpdatedAsync(hub, projectId, ct);
        return StatusCode(StatusCodes.Status201Created, (await HydrateAsync([copy], ct))[0]);
    }

    [HttpDelete("{taskId:int}")]
    public async Task<IActionResult> Delete(int projectId, int taskId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();
        if (!access.Has("VIEW_TASKS")) return Forbid();

        var task = await db.Tasks.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.TaskId == taskId, ct);
        if (task is null) return NotFound();

        var canDelete = access.IsAll || access.Has("DELETE_TASKS") ||
            (task.CreatedByUserId == actorId && access.Has("EDIT_TASKS"));
        if (!canDelete) return Forbid();

        await DeleteTaskRecordsAsync([task.TaskId], ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastTasksUpdatedAsync(hub, projectId, ct);
        return NoContent();
    }

    [HttpPost("bulk")]
    public async Task<IActionResult> Bulk(int projectId, BulkTaskActionRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();

        var ids = (request.TaskIds ?? []).Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return BadRequest("Chưa chọn công việc nào.");
        if (ids.Length > 100) return BadRequest("Chỉ thao tác tối đa 100 công việc mỗi lần.");

        var action = request.Action?.Trim().ToLowerInvariant();
        if (action is not ("status" or "priority" or "due" or "assignee" or "project" or "delete"))
            return BadRequest("Hành động hàng loạt không hợp lệ.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();
        if (!access.Has("VIEW_TASKS")) return Forbid();

        var tasks = await db.Tasks
            .Where(t => t.ProjectId == projectId && ids.Contains(t.TaskId))
            .OrderBy(t => t.SortOrder)
            .ThenBy(t => t.TaskId)
            .ToListAsync(ct);
        if (tasks.Count == 0) return NotFound("Không tìm thấy công việc nào.");

        var now = DateTime.UtcNow;
        if (action == "delete")
        {
            if (!access.IsAll && !access.Has("DELETE_TASKS")) return Forbid();
            var deleteIds = tasks.Select(t => t.TaskId).ToArray();
            await DeleteTaskRecordsAsync(deleteIds, ct);
            await tx.CommitAsync(ct);
            await ChatHub.BroadcastTasksUpdatedAsync(hub, projectId, ct);
            return Ok(new { tasks = Array.Empty<ProjectTaskDto>(), deletedIds = deleteIds });
        }

        if (!access.IsAll && !access.Has("EDIT_TASKS") && !(action == "assignee" && access.Has("ASSIGN_TASKS")))
            return Forbid();

        if (action == "status")
        {
            if (request.Status is null || !IsValidStatus(request.Status))
                return BadRequest("Trạng thái không hợp lệ.");
            var nextOrder = (await db.Tasks
                .Where(t => t.ProjectId == projectId && t.Status == request.Status)
                .Select(t => (int?)t.SortOrder).MaxAsync(ct) ?? -1) + 1;
            foreach (var t in tasks)
            {
                if (t.Status == request.Status) continue;
                var oldStatus = t.Status;
                t.Status = request.Status;
                t.SortOrder = nextOrder++;
                if (request.Status != "todo") t.StartDate ??= now;
                t.FinishedAt = request.Status == "done" ? now : null;
                t.Version++;
                RecordChange(t, actorId, "status", oldStatus, request.Status, request.Status, null, now);
            }
        }
        else if (action == "priority")
        {
            if (request.Priority is null || !IsValidPriority(request.Priority))
                return BadRequest("Mức ưu tiên không hợp lệ.");
            foreach (var t in tasks)
            {
                if (t.Priority == request.Priority) continue;
                t.Priority = request.Priority;
                t.Version++;
                RecordChange(t, actorId, "priority", null, t.Status ?? "todo", request.Priority, null, now);
            }
        }
        else if (action == "due")
        {
            if (request.DueDate is null) return BadRequest("Vui lòng chọn ngày hạn.");
            var due = request.DueDate.Value.UtcDateTime;
            var day = due.ToString("yyyy-MM-dd");
            var dueTime = string.IsNullOrWhiteSpace(request.DueTime) ? null : request.DueTime.Trim();
            if (dueTime is not null && !TimePattern.IsMatch(dueTime))
                return BadRequest("Giờ hạn chót cần có dạng HH:mm.");
            foreach (var t in tasks)
            {
                t.DueDate = due;
                if (dueTime is not null) t.DueTime = dueTime;
                t.Version++;
                RecordChange(t, actorId, "due", null, t.Status ?? "todo", day, null, now);
            }
        }
        else if (action == "assignee")
        {
            if (request.AssigneeId is Guid nextAssignee && nextAssignee != actorId)
            {
                if (!access.IsAll && !access.Has("ASSIGN_TASKS")) return Forbid();
                if (!await ActiveMember(projectId, nextAssignee, true).AnyAsync(ct))
                    return BadRequest("Người phụ trách phải là thành viên đang hoạt động trong nhóm.");
            }
            foreach (var t in tasks)
            {
                if (t.AssignedToUserId == request.AssigneeId) continue;
                t.AssignedToUserId = request.AssigneeId;
                t.Version++;
                RecordChange(
                    t, actorId, "assignee", null, t.Status ?? "todo",
                    request.AssigneeId?.ToString() ?? "", request.AssigneeId, now);
            }
        }
        else if (action == "project")
        {
            if (request.TargetProjectId is not int destId || destId <= 0)
                return BadRequest("Vui lòng chọn nhóm đích.");
            if (destId != projectId)
            {
                var destAccess = await ProjectAccess.LoadContextAsync(db, destId, actorId, lockMemberForShare: true, ct);
                if (destAccess is null) return NotFound("Không tìm thấy nhóm đích.");
                if (!destAccess.Has("VIEW_TASKS") || (!destAccess.IsAll && !destAccess.Has("EDIT_TASKS")))
                    return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền chuyển việc sang nhóm đích.");
                foreach (var t in tasks)
                {
                    if (t.AssignedToUserId is Guid curA && !await ActiveMember(destId, curA, true).AnyAsync(ct))
                        t.AssignedToUserId = null;
                    if (t.ReviewerUserId is Guid curR && !await ActiveMember(destId, curR, true).AnyAsync(ct))
                        t.ReviewerUserId = null;
                    t.ProjectId = destId;
                    t.Version++;
                    RecordChange(t, actorId, "project", null, t.Status ?? "todo", destId.ToString(), null, now);
                }
            }
        }

        var addedNotis = CaptureAddedNotifications();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await NotificationService.BroadcastAsync(db, hub, addedNotis, ct);
        await ChatHub.BroadcastTasksUpdatedAsync(hub, projectId, ct);
        if (action == "project" && request.TargetProjectId is int movedProjectId && movedProjectId != projectId)
            await ChatHub.BroadcastTasksUpdatedAsync(hub, movedProjectId, ct);
        return Ok(new { tasks = await HydrateAsync(tasks, ct), deletedIds = Array.Empty<int>() });
    }

    [HttpPost("{taskId:int}/subtasks")]
    public async Task<IActionResult> AddSubtask(
        int projectId, int taskId, CreateSubtaskRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();

        var title = request.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > 200)
            return BadRequest("Tên việc con cần từ 1 đến 200 ký tự.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();
        if (!access.Has("VIEW_TASKS")) return Forbid();

        var task = await db.Tasks.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.TaskId == taskId, ct);
        if (task is null) return NotFound();

        var canEditAny = access.IsAll || access.Has("EDIT_TASKS") || access.Has("ASSIGN_TASKS");
        var isOwnTask = task.AssignedToUserId == actorId || task.CreatedByUserId == actorId;
        if (!canEditAny && !isOwnTask) return Forbid();

        var existingCount = await db.TaskSubtasks.CountAsync(s => s.TaskId == taskId, ct);
        if (existingCount >= 30) return BadRequest("Tối đa 30 việc con.");

        if (request.AssigneeId is Guid a && !await ActiveMember(projectId, a, true).AnyAsync(ct))
            return BadRequest("Người phụ trách việc con phải thuộc nhóm.");

        var maxPos = await db.TaskSubtasks
            .Where(s => s.TaskId == taskId)
            .Select(s => (int?)s.Position).MaxAsync(ct) ?? -1;

        var now = DateTime.UtcNow;
        db.TaskSubtasks.Add(new TaskSubtask
        {
            TaskId = taskId,
            Title = title,
            IsDone = false,
            AssigneeUserId = request.AssigneeId,
            Position = maxPos + 1,
            CreatedAt = now
        });

        task.Version++;
        RecordChange(task, actorId, "subtask-add", null, task.Status ?? "todo", title, null, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastTasksUpdatedAsync(hub, projectId, ct);
        return StatusCode(StatusCodes.Status201Created, (await HydrateAsync([task], ct))[0]);
    }

    [HttpPatch("{taskId:int}/subtasks/{subtaskId:int}")]
    public async Task<IActionResult> UpdateSubtask(
        int projectId, int taskId, int subtaskId, UpdateSubtaskRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();
        if (!access.Has("VIEW_TASKS")) return Forbid();

        var task = await db.Tasks.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.TaskId == taskId, ct);
        if (task is null) return NotFound();

        var canEditAny = access.IsAll || access.Has("EDIT_TASKS") || access.Has("ASSIGN_TASKS");
        var isOwnTask = task.AssignedToUserId == actorId || task.CreatedByUserId == actorId;
        if (!canEditAny && !isOwnTask) return Forbid();

        var sub = await db.TaskSubtasks.SingleOrDefaultAsync(s => s.TaskId == taskId && s.SubtaskId == subtaskId, ct);
        if (sub is null) return NotFound("Không tìm thấy việc con.");

        var now = DateTime.UtcNow;
        if (request.Title is not null)
        {
            var title = request.Title.Trim();
            if (string.IsNullOrEmpty(title) || title.Length > 200)
                return BadRequest("Tên việc con cần từ 1 đến 200 ký tự.");
            sub.Title = title;
        }
        if (request.Done is bool done && sub.IsDone != done)
        {
            sub.IsDone = done;
            if (done) RecordChange(task, actorId, "subtask-done", null, task.Status ?? "todo", sub.Title, null, now);
        }
        if (request.HasAssigneeId)
        {
            if (request.AssigneeId is Guid a && !await ActiveMember(projectId, a, true).AnyAsync(ct))
                return BadRequest("Người phụ trách việc con phải thuộc nhóm.");
            sub.AssigneeUserId = request.AssigneeId;
        }

        task.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastTasksUpdatedAsync(hub, projectId, ct);
        return Ok((await HydrateAsync([task], ct))[0]);
    }

    [HttpDelete("{taskId:int}/subtasks/{subtaskId:int}")]
    public async Task<IActionResult> DeleteSubtask(
        int projectId, int taskId, int subtaskId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();
        if (!access.Has("VIEW_TASKS")) return Forbid();

        var task = await db.Tasks.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.TaskId == taskId, ct);
        if (task is null) return NotFound();

        var canEditAny = access.IsAll || access.Has("EDIT_TASKS") || access.Has("ASSIGN_TASKS");
        var isOwnTask = task.AssignedToUserId == actorId || task.CreatedByUserId == actorId;
        if (!canEditAny && !isOwnTask) return Forbid();

        var deleted = await db.TaskSubtasks
            .Where(s => s.TaskId == taskId && s.SubtaskId == subtaskId)
            .ExecuteDeleteAsync(ct);
        if (deleted == 0) return NotFound("Không tìm thấy việc con.");

        task.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ChatHub.BroadcastTasksUpdatedAsync(hub, projectId, ct);
        return Ok((await HydrateAsync([task], ct))[0]);
    }

    [HttpPost("{taskId:int}/comments")]
    public async Task<IActionResult> AddComment(
        int projectId, int taskId, CreateTaskCommentRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();

        var content = request.Content?.Trim();
        if (string.IsNullOrEmpty(content) || content.Length > 2000)
            return BadRequest("Bình luận cần từ 1 đến 2000 ký tự.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();
        if (!access.Has("VIEW_TASKS")) return Forbid();
        if (access.IsTimedOut)
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn đang bị tạm khoá chat trong nhóm này.");

        var task = await db.Tasks.SingleOrDefaultAsync(t => t.ProjectId == projectId && t.TaskId == taskId, ct);
        if (task is null) return NotFound();

        var now = DateTime.UtcNow;
        db.TaskComments.Add(new TaskComment
        {
            TaskId = taskId,
            AuthorUserId = actorId,
            Content = content,
            CreatedAt = now
        });

        var snippet = NotificationService.Snippet(content, 120);
        var mentionedUsers = await NotificationService.FindMentionedTaskMembersAsync(db, projectId, actorId, content, ct);
        foreach (var mid in mentionedUsers)
        {
            db.Notifications.Add(new Notification
            {
                Kind = "mention",
                TaskId = taskId,
                ProjectId = projectId,
                ActorUserId = actorId,
                UserReceiveId = mid,
                Title = $"Bạn được nhắc tên ở «{NotificationService.Snippet(task.Title ?? "", 60)}»",
                Content = snippet,
                IsRead = false,
                CreatedAt = now
            });
        }

        var recipients = new[] { task.AssignedToUserId, task.ReviewerUserId, task.CreatedByUserId }
            .Where(x => x.HasValue && x.Value != actorId && !mentionedUsers.Contains(x.Value))
            .Select(x => x!.Value)
            .Distinct();
        foreach (var rid in recipients)
        {
            db.Notifications.Add(new Notification
            {
                Kind = "comment",
                TaskId = taskId,
                ProjectId = projectId,
                ActorUserId = actorId,
                UserReceiveId = rid,
                Title = $"Bình luận mới ở «{NotificationService.Snippet(task.Title ?? "", 60)}»",
                Content = snippet,
                IsRead = false,
                CreatedAt = now
            });
        }

        task.Version++;
        var addedNotis = CaptureAddedNotifications();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await NotificationService.BroadcastAsync(db, hub, addedNotis, ct);
        await ChatHub.BroadcastTasksUpdatedAsync(hub, projectId, ct);
        return StatusCode(StatusCodes.Status201Created, (await HydrateAsync([task], ct))[0]);
    }

    [HttpPost("{taskId:int}/share")]
    public async Task<IActionResult> ShareToChat(
        int projectId, int taskId, ShareTaskRequest? request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var access = await ProjectAccess.LoadContextAsync(db, projectId, actorId, lockMemberForShare: true, ct);
        if (access is null) return NotFound();
        if (!access.Has("VIEW_TASKS")) return Forbid();
        if (access.IsTimedOut)
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn đang bị tạm khoá chat trong nhóm này.");
        if (!access.Has("SEND_MESSAGES"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền gửi tin nhắn.");

        var task = await db.Tasks.AsNoTracking()
            .SingleOrDefaultAsync(t => t.ProjectId == projectId && t.TaskId == taskId, ct);
        if (task is null) return NotFound();

        var channels = await db.Channels
            .AsNoTracking()
            .Where(c => c.ProjectId == projectId && c.Type != "voice")
            .Select(c => new
            {
                c.ChannelId,
                c.Name,
                c.Type,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .OrderBy(c => c.ChannelId)
            .ToListAsync(ct);

        var targetChannel = request?.ChannelId is int requestedCid
            ? channels.FirstOrDefault(c => c.ChannelId == requestedCid)
            : channels.FirstOrDefault(c => c.Type == "text" && c.Name == "chung") ??
              channels.FirstOrDefault(c => c.Type == "text" && access.CanSeeChannel(c.IsPrivate, c.AllowedRoleIds));

        if (targetChannel is null)
            return BadRequest("Nhóm không có kênh văn bản phù hợp.");
        if (!access.CanSeeChannel(targetChannel.IsPrivate, targetChannel.AllowedRoleIds))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền xem kênh này.");
        if (targetChannel.Type == "announcement" && !access.Has("MANAGE_CHANNELS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Chỉ người quản lý kênh mới đăng được thông báo.");

        var statusLabel = task.Status switch
        {
            "doing" => "Đang làm",
            "review" => "Chờ duyệt",
            "done" => "Hoàn tất",
            _ => "Cần làm"
        };
        var dueText = task.DueDate.HasValue
            ? task.DueDate.Value.ToLocalTime().ToString("dd/MM/yyyy")
            : "Chưa đặt hạn";
        var embedJson = JsonSerializer.Serialize(new
        {
            type = "task",
            title = task.Title,
            status = statusLabel,
            due = dueText
        });
        var content = string.IsNullOrWhiteSpace(request?.Note)
            ? "Mình chia sẻ công việc này với nhóm:"
            : request.Note.Trim();
        if (content.Length > 2000) content = content[..2000];

        var message = new ProjectMessage
        {
            ProjectId = projectId,
            ChannelId = targetChannel.ChannelId,
            SentByUserId = actorId,
            Content = content,
            EmbedJson = embedJson
        };
        db.ProjectMessages.Add(message);
        await db.SaveChangesAsync(ct);

        await ChannelMessagesController.UpsertChannelReadAsync(
            db, actorId, projectId, targetChannel.ChannelId, message.SendAt, ct);
        await tx.CommitAsync(ct);

        var username = await db.Users.AsNoTracking()
            .Where(u => u.UserId == actorId)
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
            null,
            null,
            null,
            false,
            false,
            null,
            [],
            [],
            ChannelMessagesController.ParseEmbed(embedJson)
        );

        await ChatHub.BroadcastChannelEventAsync(
            hub, db, projectId, targetChannel.IsPrivate, targetChannel.AllowedRoleIds, "MessageCreated", dto, ct);

        return Ok(new { channelId = targetChannel.ChannelId, channelName = targetChannel.Name, message = dto });
    }

    private async Task<List<ProjectTaskDto>> HydrateAsync(List<TaskItem> tasks, CancellationToken ct)
    {
        if (tasks.Count == 0) return [];
        var taskIds = tasks.Select(t => t.TaskId).ToArray();

        var subtasks = await db.TaskSubtasks
            .AsNoTracking()
            .Where(s => taskIds.Contains(s.TaskId))
            .OrderBy(s => s.Position)
            .ThenBy(s => s.SubtaskId)
            .ToListAsync(ct);

        var comments = await db.TaskComments
            .AsNoTracking()
            .Where(c => taskIds.Contains(c.TaskId))
            .OrderBy(c => c.CreatedAt)
            .ThenBy(c => c.CommentId)
            .ToListAsync(ct);

        var history = await db.TaskHistory
            .AsNoTracking()
            .Where(h => taskIds.Contains(h.TaskId))
            .OrderByDescending(h => h.CreatedAt)
            .ThenByDescending(h => h.HistoryId)
            .ToListAsync(ct);

        var userIds = comments.Select(c => c.AuthorUserId)
            .Concat(history.Select(h => h.ActorUserId))
            .Distinct()
            .ToArray();

        var usernames = userIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await db.Users.AsNoTracking()
                .Where(u => userIds.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => u.Username, ct);

        var subMap = subtasks.GroupBy(s => s.TaskId)
            .ToDictionary(g => g.Key, g => g.Select(s => new TaskSubtaskDto(s.SubtaskId, s.Title, s.IsDone, s.AssigneeUserId)).ToArray());

        var commentMap = comments.GroupBy(c => c.TaskId)
            .ToDictionary(g => g.Key, g => g.Select(c => new TaskCommentDto(
                c.CommentId, c.AuthorUserId, usernames.GetValueOrDefault(c.AuthorUserId, "user"), c.CreatedAt, c.Content)).ToArray());

        var historyMap = history.GroupBy(h => h.TaskId)
            .ToDictionary(g => g.Key, g => g.Take(60).Select(h => new TaskActivityDto(
                h.HistoryId,
                h.ActorUserId,
                usernames.GetValueOrDefault(h.ActorUserId, "user"),
                h.CreatedAt,
                h.Kind,
                h.Value ?? h.NewStatus)).ToArray());

        return tasks.Select(t => new ProjectTaskDto(
            t.TaskId,
            t.ProjectId,
            t.Title,
            t.Description,
            t.Status,
            IsValidPriority(t.Priority) ? t.Priority : "medium",
            t.CreatedByUserId,
            t.AssignedToUserId,
            t.ReviewerUserId,
            t.Labels ?? [],
            t.StartDate,
            t.DueDate,
            t.DueTime,
            t.CreatedAt,
            t.FinishedAt,
            t.SortOrder,
            t.Version,
            subMap.GetValueOrDefault(t.TaskId, []),
            commentMap.GetValueOrDefault(t.TaskId, []),
            historyMap.GetValueOrDefault(t.TaskId, [])
        )).ToList();
    }

    private async Task ReorderColumnAsync(
        int projectId, string status, TaskItem target, int? beforeTaskId, CancellationToken ct)
    {
        var siblings = await db.Tasks
            .Where(t => t.ProjectId == projectId && t.Status == status && t.TaskId != target.TaskId)
            .OrderBy(t => t.SortOrder)
            .ThenBy(t => t.TaskId)
            .ToListAsync(ct);

        var index = siblings.Count;
        if (beforeTaskId is int bid)
        {
            var found = siblings.FindIndex(t => t.TaskId == bid);
            if (found >= 0) index = found;
        }

        siblings.Insert(index, target);
        for (var i = 0; i < siblings.Count; i++)
            siblings[i].SortOrder = i;
    }

    private async Task DeleteTaskRecordsAsync(int[] taskIds, CancellationToken ct)
    {
        await db.TaskSubtasks.Where(s => taskIds.Contains(s.TaskId)).ExecuteDeleteAsync(ct);
        await db.TaskComments.Where(c => taskIds.Contains(c.TaskId)).ExecuteDeleteAsync(ct);
        await db.TaskHistory.Where(h => taskIds.Contains(h.TaskId)).ExecuteDeleteAsync(ct);
        await db.TaskMessages.Where(m => m.TaskId != null && taskIds.Contains(m.TaskId.Value)).ExecuteDeleteAsync(ct);
        await db.Notifications
            .Where(n => n.TaskId != null && taskIds.Contains(n.TaskId.Value))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.TaskId, (int?)null), ct);
        await db.Tasks.Where(t => taskIds.Contains(t.TaskId)).ExecuteDeleteAsync(ct);
    }

    private static Guid? ResolveStatusRecipient(TaskItem task, Guid actorId) =>
        task.AssignedToUserId is Guid assigned && assigned != actorId
            ? assigned
            : task.CreatedByUserId is Guid created && created != actorId
                ? created
                : task.ReviewerUserId is Guid reviewer && reviewer != actorId
                    ? reviewer
                    : null;

    private IQueryable<ProjectMember> ActiveMember(int projectId, Guid userId, bool forWrite)
    {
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

    private void RecordChange(
        TaskItem task,
        Guid actorId,
        string kind,
        string? oldStatus,
        string newStatus,
        string? value,
        Guid? recipient,
        DateTime now)
    {
        db.TaskHistory.Add(new TaskHistoryEntry
        {
            Task = task,
            ActorUserId = actorId,
            Kind = kind,
            OldStatus = oldStatus,
            NewStatus = newStatus,
            Value = value,
            Version = task.Version,
            CreatedAt = now
        });

        if (recipient is null || recipient == actorId) return;
        if (kind is not ("created" or "status" or "approved" or "changes" or "assignee" or "reviewer")) return;

        var label = newStatus switch
        {
            "todo" => "Cần làm",
            "doing" => "Đang làm",
            "review" => "Chờ duyệt",
            _ => "Hoàn tất"
        };
        var title = kind switch
        {
            "created" or "assignee" => "Bạn được giao công việc mới",
            "reviewer" => "Bạn được chọn làm người duyệt",
            "approved" => "Công việc đã được duyệt",
            "changes" => "Công việc được yêu cầu sửa",
            _ => "Công việc đổi trạng thái"
        };
        db.Notifications.Add(new Notification
        {
            Kind = "task",
            Task = task,
            ProjectId = task.ProjectId,
            ActorUserId = actorId,
            UserReceiveId = recipient,
            Title = title,
            Content = $"{task.Title} — {label}",
            IsRead = false,
            CreatedAt = now
        });
    }

    private List<Notification> CaptureAddedNotifications() =>
        db.ChangeTracker.Entries<Notification>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity)
            .ToList();

    private static string[] CleanLabels(string[]? raw)
    {
        if (raw is null || raw.Length == 0) return [];
        var list = new List<string>(6);
        foreach (var item in raw)
        {
            var clean = Regex.Replace(item?.Trim() ?? "", @"\s+", " ");
            if (clean.Length > 24) clean = clean[..24];
            if (clean.Length > 0 && !list.Any(x => string.Equals(x, clean, StringComparison.OrdinalIgnoreCase)))
                list.Add(clean);
            if (list.Count == 6) break;
        }
        return [.. list];
    }

    private ConflictObjectResult StaleVersion() =>
        Conflict("Công việc đã thay đổi. Tải lại danh sách rồi thử lại.");

    private static bool IsValidStatus(string status) =>
        status is "todo" or "doing" or "review" or "done";

    private static bool IsValidPriority(string priority) =>
        priority is "high" or "medium" or "low";
}
