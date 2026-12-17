using System.Text.RegularExpressions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskFlow.Api.Data;
using TaskFlow.Api.Hubs;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Services;

public sealed record NotificationDto(
    int Id,
    string Kind,
    string Title,
    string Body,
    bool Read,
    DateTime CreatedAt,
    DateTime? ReadAt,
    int? ProjectId,
    string? ProjectName,
    int? ChannelId,
    int? MessageId,
    int? TaskId,
    int? EventId,
    string? EventDate,
    Guid? ActorUserId,
    string? ActorUsername
);

public static class NotificationService
{
    public static readonly TimeZoneInfo VietnamTimeZone = ResolveVietnamTimeZone();

    private static TimeZoneInfo ResolveVietnamTimeZone()
    {
        foreach (var id in new[] { "Asia/Ho_Chi_Minh", "SE Asia Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }
        return TimeZoneInfo.CreateCustomTimeZone("UTC+7", TimeSpan.FromHours(7), "Vietnam", "Vietnam");
    }

    public static DateTime ToVietnamTime(DateTime dt)
    {
        var utc = dt.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
            : dt.ToUniversalTime();
        return TimeZoneInfo.ConvertTimeFromUtc(utc, VietnamTimeZone);
    }

    public static DateOnly ToVietnamDate(DateTime dt) =>
        DateOnly.FromDateTime(ToVietnamTime(dt));

    public static bool IsMentioned(string content, string token)
    {
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(token))
            return false;
        var pattern = $@"@{Regex.Escape(token.Trim())}(?![\p{{L}}\p{{N}}])";
        return Regex.IsMatch(content, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static string Snippet(string? content, int maxLength = 120)
    {
        var clean = Regex.Replace((content ?? "").Trim(), @"\s+", " ");
        if (clean.Length <= maxLength) return clean;
        return clean[..(maxLength - 1)] + "…";
    }

    public static async Task<List<NotificationDto>> HydrateAsync(
        AppDbContext db,
        IReadOnlyList<Notification> items,
        CancellationToken ct)
    {
        if (items.Count == 0) return [];

        var actorIds = items
            .Where(n => n.ActorUserId.HasValue)
            .Select(n => n.ActorUserId!.Value)
            .Distinct()
            .ToArray();

        var projectIds = items
            .Where(n => n.ProjectId.HasValue)
            .Select(n => n.ProjectId!.Value)
            .Distinct()
            .ToArray();

        var eventIds = items
            .Where(n => n.EventId.HasValue)
            .Select(n => n.EventId!.Value)
            .Distinct()
            .ToArray();

        var actors = actorIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await db.Users.AsNoTracking()
                .Where(u => actorIds.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => u.Username, ct);

        var projects = projectIds.Length == 0
            ? new Dictionary<int, string>()
            : await db.Projects.AsNoTracking()
                .Where(p => projectIds.Contains(p.ProjectId))
                .ToDictionaryAsync(p => p.ProjectId, p => p.ProjectName, ct);

        var events = eventIds.Length == 0
            ? new Dictionary<int, DateTime>()
            : await db.CalendarEvents.AsNoTracking()
                .Where(ev => eventIds.Contains(ev.EventId))
                .ToDictionaryAsync(ev => ev.EventId, ev => ev.StartAt, ct);

        return items.Select(n =>
        {
            string? eventDate = null;
            if (n.EventId is int eid && events.TryGetValue(eid, out var startAt))
                eventDate = ToVietnamDate(startAt).ToString("yyyy-MM-dd");

            return new NotificationDto(
                n.NotiId,
                string.IsNullOrWhiteSpace(n.Kind) ? "task" : n.Kind,
                n.Title ?? "",
                n.Content ?? "",
                n.IsRead,
                n.CreatedAt ?? DateTime.UtcNow,
                n.ReadAt,
                n.ProjectId,
                n.ProjectId is int pid ? projects.GetValueOrDefault(pid) : null,
                n.ChannelId,
                n.MessageId,
                n.TaskId,
                n.EventId,
                eventDate,
                n.ActorUserId,
                n.ActorUserId is Guid aid ? actors.GetValueOrDefault(aid) : null
            );
        }).ToList();
    }

    public static async Task BroadcastAsync(
        AppDbContext db,
        IHubContext<ChatHub> hub,
        IReadOnlyList<Notification> created,
        CancellationToken ct)
    {
        if (created.Count == 0) return;

        var dtos = await HydrateAsync(db, created, ct);
        for (var i = 0; i < created.Count; i++)
        {
            if (created[i].UserReceiveId is Guid recipientId)
                await ChatHub.BroadcastNotificationAsync(hub, recipientId, dtos[i], ct);
        }
    }

    public static async Task EnsureDueRemindersForUserAsync(
        AppDbContext db,
        Guid userId,
        CancellationToken ct)
    {
        var user = await db.Users
            .AsNoTracking()
            .Where(u => u.UserId == userId)
            .Select(u => new { u.NotifyTaskReminders })
            .SingleOrDefaultAsync(ct);

        if (user is null || !user.NotifyTaskReminders)
            return;

        var contexts = await ProjectAccess.LoadAllContextsAsync(db, userId, ct);
        var taskProjectIds = contexts
            .Where(kv => kv.Value.Has("VIEW_TASKS"))
            .Select(kv => kv.Key)
            .ToArray();

        var nowUtc = DateTime.UtcNow;
        var today = ToVietnamDate(nowUtc);
        var tomorrow = today.AddDays(1);
        var candidates = new List<Notification>();

        if (taskProjectIds.Length > 0)
        {
            var tasks = await db.Tasks
                .AsNoTracking()
                .Where(t => taskProjectIds.Contains(t.ProjectId)
                    && t.Status != "done"
                    && t.DueDate != null
                    && (t.AssignedToUserId == userId || (t.ReviewerUserId == userId && t.Status == "review")))
                .Select(t => new { t.TaskId, t.ProjectId, t.Title, t.DueDate, t.DueTime })
                .ToListAsync(ct);

            foreach (var t in tasks)
            {
                var dueDay = ToVietnamDate(t.DueDate!.Value);
                if (dueDay < today)
                {
                    candidates.Add(new Notification
                    {
                        UserReceiveId = userId,
                        Kind = "due_reminder",
                        TaskId = t.TaskId,
                        ProjectId = t.ProjectId,
                        Title = $"Công việc quá hạn · TF-{t.TaskId}",
                        Content = $"{t.Title} (hạn {dueDay:dd/MM/yyyy})",
                        IsRead = false,
                        CreatedAt = nowUtc,
                        DedupeKey = $"due:task:{t.TaskId}:overdue:{today:yyyy-MM-dd}"
                    });
                }
                else if (dueDay == today)
                {
                    var body = string.IsNullOrWhiteSpace(t.DueTime)
                        ? (t.Title ?? "")
                        : $"{t.Title} lúc {t.DueTime}";
                    candidates.Add(new Notification
                    {
                        UserReceiveId = userId,
                        Kind = "due_reminder",
                        TaskId = t.TaskId,
                        ProjectId = t.ProjectId,
                        Title = $"Đến hạn hôm nay · TF-{t.TaskId}",
                        Content = body,
                        IsRead = false,
                        CreatedAt = nowUtc,
                        DedupeKey = $"due:task:{t.TaskId}:today:{today:yyyy-MM-dd}"
                    });
                }
                else if (dueDay == tomorrow)
                {
                    candidates.Add(new Notification
                    {
                        UserReceiveId = userId,
                        Kind = "due_reminder",
                        TaskId = t.TaskId,
                        ProjectId = t.ProjectId,
                        Title = $"Sắp đến hạn · TF-{t.TaskId}",
                        Content = $"{t.Title} (ngày mai {dueDay:dd/MM})",
                        IsRead = false,
                        CreatedAt = nowUtc,
                        DedupeKey = $"due:task:{t.TaskId}:soon:{dueDay:yyyy-MM-dd}"
                    });
                }
            }
        }

        var upcomingWindow = nowUtc.AddHours(24);
        var events = await db.CalendarEvents
            .AsNoTracking()
            .Where(ev => ev.StartAt > nowUtc && ev.StartAt <= upcomingWindow
                && (ev.CreatedByUserId == userId || ev.Members.Any(m => m.UserId == userId)))
            .Select(ev => new { ev.EventId, ev.Title, ev.StartAt, ev.ProjectId })
            .ToListAsync(ct);

        foreach (var ev in events)
        {
            var localStart = ToVietnamTime(ev.StartAt);
            candidates.Add(new Notification
            {
                UserReceiveId = userId,
                Kind = "calendar",
                EventId = ev.EventId,
                ProjectId = ev.ProjectId is int pid && contexts.ContainsKey(pid) ? pid : null,
                Title = "Sự kiện sắp diễn ra",
                Content = $"{ev.Title} · {localStart:HH:mm dd/MM}",
                IsRead = false,
                CreatedAt = nowUtc,
                DedupeKey = $"due:event:{ev.EventId}:{localStart:yyyy-MM-dd}"
            });
        }

        if (candidates.Count == 0) return;

        var keys = candidates.Select(c => c.DedupeKey!).Distinct().ToArray();
        var existing = await db.Notifications
            .AsNoTracking()
            .Where(n => n.UserReceiveId == userId && n.DedupeKey != null && keys.Contains(n.DedupeKey))
            .Select(n => n.DedupeKey!)
            .ToListAsync(ct);
        var existingSet = existing.ToHashSet(StringComparer.Ordinal);

        var toInsert = candidates
            .Where(c => !existingSet.Contains(c.DedupeKey!))
            .GroupBy(c => c.DedupeKey!, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();

        if (toInsert.Count == 0) return;

        db.Notifications.AddRange(toInsert);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg &&
                                           pg.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            foreach (var entry in db.ChangeTracker.Entries<Notification>()
                .Where(e => e.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    public static async Task<List<Notification>> CreateChatMentionNotificationsAsync(
        AppDbContext db,
        int projectId,
        int channelId,
        string channelName,
        bool isPrivate,
        IReadOnlyCollection<int> allowedRoleIds,
        int messageId,
        Guid senderId,
        string senderName,
        string content,
        DateTime now,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(content) || !content.Contains('@'))
            return [];

        var visibleIds = await ChatHub.ComputeChannelRecipientsAsync(
            db, projectId, isPrivate, allowedRoleIds, ct);
        var candidateIds = visibleIds.Where(id => id != senderId).Distinct().ToArray();
        if (candidateIds.Length == 0)
            return [];

        var members = await db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.ProjectId == projectId && candidateIds.Contains(m.UserId))
            .Select(m => new
            {
                m.UserId,
                m.Nickname,
                m.IsMuted,
                Username = m.User.Username,
                NotifyMentions = m.User.NotifyMentions,
                RoleIds = m.MemberRoles.Select(mr => mr.RoleId).ToList()
            })
            .ToListAsync(ct);

        var mentionableRoles = await db.ProjectRoles
            .AsNoTracking()
            .Where(r => r.ProjectId == projectId && !r.IsDefault && r.Mentionable)
            .Select(r => new { r.RoleId, r.Name })
            .ToDictionaryAsync(r => r.RoleId, r => r.Name, ct);

        var mentionEveryone = IsMentioned(content, "everyone");
        var dedupeKey = $"mention:msg:{messageId}";
        var snippet = Snippet(content, 120);
        var title = $"{senderName} đã nhắc đến bạn trong #{channelName}";

        var created = new List<Notification>();
        foreach (var m in members)
        {
            if (!m.NotifyMentions || m.IsMuted) continue;

            var hit = mentionEveryone
                || IsMentioned(content, m.Username)
                || (!string.IsNullOrWhiteSpace(m.Nickname) && IsMentioned(content, m.Nickname))
                || m.RoleIds.Any(rid => mentionableRoles.TryGetValue(rid, out var rName) && IsMentioned(content, rName));

            if (!hit) continue;

            var item = new Notification
            {
                UserReceiveId = m.UserId,
                Kind = "mention",
                Title = title,
                Content = snippet,
                IsRead = false,
                CreatedAt = now,
                ProjectId = projectId,
                ChannelId = channelId,
                MessageId = messageId,
                ActorUserId = senderId,
                DedupeKey = dedupeKey
            };
            db.Notifications.Add(item);
            created.Add(item);
        }

        return created;
    }

    public static async Task<HashSet<Guid>> FindMentionedTaskMembersAsync(
        AppDbContext db,
        int projectId,
        Guid actorId,
        string content,
        CancellationToken ct)
    {
        var result = new HashSet<Guid>();
        if (string.IsNullOrWhiteSpace(content) || !content.Contains('@'))
            return result;

        var roles = await db.ProjectRoles
            .AsNoTracking()
            .Where(r => r.ProjectId == projectId)
            .Select(r => new { r.RoleId, r.IsDefault, r.Mentionable, r.Name, r.Permissions })
            .ToListAsync(ct);

        var roleMap = roles.ToDictionary(r => r.RoleId);
        var defaultViewTasks = roles.Any(r => r.IsDefault &&
            (r.Permissions.Contains("VIEW_TASKS") || r.Permissions.Contains("ADMINISTRATOR")));

        var members = await db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.UserId != actorId
                && !db.ProjectBans.Any(b => b.ProjectId == projectId && b.UserId == m.UserId))
            .Select(m => new
            {
                m.UserId,
                m.Role,
                m.Nickname,
                Username = m.User.Username,
                NotifyMentions = m.User.NotifyMentions,
                RoleIds = m.MemberRoles.Select(mr => mr.RoleId).ToList()
            })
            .ToListAsync(ct);

        foreach (var m in members)
        {
            if (!m.NotifyMentions) continue;

            var canViewTasks = m.Role == "owner";
            if (!canViewTasks)
            {
                var assigned = m.RoleIds
                    .Select(rid => roleMap.TryGetValue(rid, out var r) && !r.IsDefault ? r : null)
                    .Where(r => r is not null)
                    .ToList();
                canViewTasks = assigned.Count > 0
                    ? assigned.Any(r => r!.Permissions.Contains("VIEW_TASKS") || r.Permissions.Contains("ADMINISTRATOR"))
                    : defaultViewTasks;
            }
            if (!canViewTasks) continue;

            var hit = IsMentioned(content, m.Username)
                || (!string.IsNullOrWhiteSpace(m.Nickname) && IsMentioned(content, m.Nickname))
                || m.RoleIds.Any(rid => roleMap.TryGetValue(rid, out var r) && !r.IsDefault && r.Mentionable && IsMentioned(content, r.Name));

            if (hit) result.Add(m.UserId);
        }

        return result;
    }
}
