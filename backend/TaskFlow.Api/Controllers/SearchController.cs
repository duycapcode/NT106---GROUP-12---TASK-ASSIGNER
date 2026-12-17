using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

[ApiController]
[Route("api/search")]
[Authorize]
public class SearchController(AppDbContext db) : ControllerBase
{
    private static readonly Regex TaskCodeRegex = new(@"^(?:tf[- ]?)?(\d+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [HttpGet]
    public async Task<IActionResult> Search(
        [FromQuery] string? q = "",
        [FromQuery] int limit = 5,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var clean = q?.Trim() ?? "";
        if (clean.Length == 0)
        {
            return Ok(new
            {
                query = "",
                projects = Array.Empty<object>(),
                tasks = Array.Empty<object>(),
                members = Array.Empty<object>(),
                messages = Array.Empty<object>(),
                events = Array.Empty<object>()
            });
        }

        var perGroup = Math.Clamp(limit, 1, 10);
        var escaped = clean.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        var pattern = $"%{escaped}%";

        var contexts = await ProjectAccess.LoadAllContextsAsync(db, userId, ct);
        var memberProjectIds = contexts.Keys.ToArray();

        // 1. Nhóm
        var projects = memberProjectIds.Length == 0
            ? []
            : await db.Projects
                .AsNoTracking()
                .Where(p => memberProjectIds.Contains(p.ProjectId) &&
                    (EF.Functions.ILike(p.ProjectName, pattern, "\\") ||
                     (p.Description != null && EF.Functions.ILike(p.Description, pattern, "\\"))))
                .OrderBy(p => p.ProjectName)
                .Take(perGroup)
                .Select(p => new
                {
                    projectId = p.ProjectId,
                    name = p.ProjectName,
                    color = p.Color
                })
                .ToListAsync(ct);

        // 2. Công việc (chỉ trong nhóm có VIEW_TASKS)
        var taskProjectIds = contexts
            .Where(kv => kv.Value.Has("VIEW_TASKS"))
            .Select(kv => kv.Key)
            .ToArray();

        int? matchedTaskId = null;
        var codeMatch = TaskCodeRegex.Match(clean);
        if (codeMatch.Success && int.TryParse(codeMatch.Groups[1].Value, out var parsedId) && parsedId > 0)
            matchedTaskId = parsedId;

        var tasks = taskProjectIds.Length == 0
            ? []
            : await db.Tasks
                .AsNoTracking()
                .Where(t => taskProjectIds.Contains(t.ProjectId) &&
                    ((matchedTaskId.HasValue && t.TaskId == matchedTaskId.Value) ||
                     (t.Title != null && EF.Functions.ILike(t.Title, pattern, "\\")) ||
                     (t.Description != null && EF.Functions.ILike(t.Description, pattern, "\\"))))
                .OrderByDescending(t => matchedTaskId.HasValue && t.TaskId == matchedTaskId.Value)
                .ThenByDescending(t => t.CreatedAt)
                .Take(perGroup)
                .Select(t => new
                {
                    taskId = t.TaskId,
                    projectId = t.ProjectId,
                    projectName = t.Project.ProjectName,
                    title = t.Title ?? "",
                    status = t.Status ?? "todo",
                    priority = t.Priority,
                    dueDate = t.DueDate
                })
                .ToListAsync(ct);

        // 3. Thành viên cùng nhóm (không trả email)
        var rawMembers = memberProjectIds.Length == 0
            ? []
            : await db.ProjectMembers
                .AsNoTracking()
                .Where(m => memberProjectIds.Contains(m.ProjectId) &&
                    !db.ProjectBans.Any(b => b.ProjectId == m.ProjectId && b.UserId == m.UserId) &&
                    (EF.Functions.ILike(m.User.Username, pattern, "\\") ||
                     (m.Nickname != null && EF.Functions.ILike(m.Nickname, pattern, "\\")) ||
                     EF.Functions.ILike(m.User.JobTitle, pattern, "\\")))
                .OrderBy(m => m.User.Username)
                .Select(m => new
                {
                    userId = m.UserId,
                    username = m.User.Username,
                    nickname = m.Nickname,
                    jobTitle = m.User.JobTitle,
                    avatarPath = m.User.AvataPath,
                    projectId = m.ProjectId,
                    projectName = m.Project.ProjectName
                })
                .Take(perGroup * 3)
                .ToListAsync(ct);

        var members = rawMembers
            .DistinctBy(m => m.userId)
            .Take(perGroup)
            .Select(m => new
            {
                m.userId,
                m.username,
                m.nickname,
                m.jobTitle,
                avatarUrl = UsersController.ToAvatarUrl(m.avatarPath),
                m.projectId,
                m.projectName
            })
            .ToList();

        // 4. Tin nhắn trong kênh được phép xem
        var channelProjectIds = contexts
            .Where(kv => kv.Value.Has("VIEW_CHANNELS"))
            .Select(kv => kv.Key)
            .ToArray();

        var visibleChannelIds = Array.Empty<int>();
        if (channelProjectIds.Length > 0)
        {
            var channels = await db.Channels
                .AsNoTracking()
                .Where(c => channelProjectIds.Contains(c.ProjectId) && c.Type != "voice")
                .Select(c => new
                {
                    c.ChannelId,
                    c.ProjectId,
                    c.IsPrivate,
                    AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
                })
                .ToListAsync(ct);

            visibleChannelIds = channels
                .Where(c => contexts.TryGetValue(c.ProjectId, out var ctx) &&
                    ctx.CanSeeChannel(c.IsPrivate, c.AllowedRoleIds))
                .Select(c => c.ChannelId)
                .ToArray();
        }

        var rawMessages = visibleChannelIds.Length == 0
            ? []
            : await db.ProjectMessages
                .AsNoTracking()
                .Where(m => visibleChannelIds.Contains(m.ChannelId) &&
                    EF.Functions.ILike(m.Content, pattern, "\\"))
                .OrderByDescending(m => m.SendAt)
                .ThenByDescending(m => m.MessageId)
                .Take(perGroup)
                .Select(m => new
                {
                    messageId = m.MessageId,
                    projectId = m.ProjectId,
                    projectName = m.Project.ProjectName,
                    channelId = m.ChannelId,
                    channelName = m.Channel.Name,
                    authorName = m.SentByUser.Username,
                    content = m.Content,
                    sendAt = m.SendAt
                })
                .ToListAsync(ct);

        var messages = rawMessages.Select(m => new
        {
            m.messageId,
            m.projectId,
            m.projectName,
            m.channelId,
            m.channelName,
            m.authorName,
            snippet = NotificationService.Snippet(m.content, 100),
            m.sendAt
        }).ToList();

        // 5. Sự kiện lịch
        var rawEvents = await db.CalendarEvents
            .AsNoTracking()
            .Where(ev => (ev.CreatedByUserId == userId || ev.Members.Any(m => m.UserId == userId)) &&
                (EF.Functions.ILike(ev.Title, pattern, "\\") ||
                 EF.Functions.ILike(ev.Description, pattern, "\\") ||
                 EF.Functions.ILike(ev.Location, pattern, "\\")))
            .OrderByDescending(ev => ev.StartAt)
            .Take(perGroup)
            .Select(ev => new
            {
                ev.EventId,
                ev.Title,
                ev.StartAt,
                ev.Color,
                ev.Location
            })
            .ToListAsync(ct);

        var events = rawEvents.Select(ev => new
        {
            eventId = ev.EventId,
            title = ev.Title,
            startAt = ev.StartAt,
            date = NotificationService.ToVietnamDate(ev.StartAt).ToString("yyyy-MM-dd"),
            color = ev.Color,
            location = ev.Location
        }).ToList();

        return Ok(new
        {
            query = clean,
            projects,
            tasks,
            members,
            messages,
            events
        });
    }
}
