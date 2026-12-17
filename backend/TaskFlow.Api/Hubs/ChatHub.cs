using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Hubs;

[Authorize]
public class ChatHub(AppDbContext db, PresenceTracker presence) : Hub
{
    public static string ProjectGroup(int projectId) => $"project:{projectId}";
    public static string UserGroup(Guid userId) => $"user:{userId}";

    private Guid? CurrentUserId() =>
        Guid.TryParse(Context.User?.FindFirst("sub")?.Value, out var id) ? id : null;

    public override async Task OnConnectedAsync()
    {
        if (CurrentUserId() is not Guid userId)
        {
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId));

        var projectIds = await db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.UserId == userId &&
                !db.ProjectBans.Any(b => b.ProjectId == m.ProjectId && b.UserId == userId))
            .Select(m => m.ProjectId)
            .ToListAsync();

        foreach (var pid in projectIds)
            await Groups.AddToGroupAsync(Context.ConnectionId, ProjectGroup(pid));

        var becameOnline = presence.UserConnected(userId, Context.ConnectionId);

        await Clients.Caller.SendAsync("OnlineUsersSnapshot", presence.GetOnlineUserIds());

        if (becameOnline && projectIds.Count > 0)
        {
            var payload = new { userId, status = "online" };
            foreach (var pid in projectIds)
                await Clients.GroupExcept(ProjectGroup(pid), Context.ConnectionId).SendAsync("PresenceChanged", payload);
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (CurrentUserId() is Guid userId)
        {
            var wentOffline = presence.UserDisconnected(userId, Context.ConnectionId);
            if (wentOffline)
            {
                var projectIds = await db.ProjectMembers
                    .AsNoTracking()
                    .Where(m => m.UserId == userId)
                    .Select(m => m.ProjectId)
                    .ToListAsync();

                var payload = new { userId, status = "offline" };
                foreach (var pid in projectIds)
                    await Clients.Group(ProjectGroup(pid)).SendAsync("PresenceChanged", payload);
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    public async Task JoinProject(int projectId)
    {
        if (CurrentUserId() is not Guid userId) return;
        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: false, Context.ConnectionAborted);
        if (access is null) return;
        await Groups.AddToGroupAsync(Context.ConnectionId, ProjectGroup(projectId));
    }

    public Task LeaveProject(int projectId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, ProjectGroup(projectId));

    public async Task SetTyping(int projectId, int channelId, bool isTyping)
    {
        if (CurrentUserId() is not Guid userId) return;
        var ct = Context.ConnectionAborted;

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: false, ct);
        if (access is null || access.IsTimedOut || !access.Has("SEND_MESSAGES")) return;

        var channel = await db.Channels
            .AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new
            {
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (channel is null || !access.CanSeeChannel(channel.IsPrivate, channel.AllowedRoleIds))
            return;

        var payload = new { projectId, channelId, userId, isTyping };
        var recipients = await ComputeChannelRecipientsAsync(
            db, projectId, channel.IsPrivate, channel.AllowedRoleIds, ct);
        foreach (var recipientId in recipients)
        {
            if (recipientId == userId) continue;
            await Clients.Group(UserGroup(recipientId)).SendAsync("TypingChanged", payload, ct);
        }
    }

    public static async Task BroadcastChannelEventAsync(
        IHubContext<ChatHub> hub,
        AppDbContext db,
        int projectId,
        bool isPrivate,
        IReadOnlyCollection<int> allowedRoleIds,
        string method,
        object payload,
        CancellationToken ct)
    {
        var recipients = await ComputeChannelRecipientsAsync(db, projectId, isPrivate, allowedRoleIds, ct);
        foreach (var recipientId in recipients)
            await hub.Clients.Group(UserGroup(recipientId)).SendAsync(method, payload, ct);
    }

    public static async Task BroadcastProjectUpdatedAsync(
        IHubContext<ChatHub> hub,
        int projectId,
        CancellationToken ct,
        Guid? extraUserId = null)
    {
        var payload = new { projectId };
        await hub.Clients.Group(ProjectGroup(projectId)).SendAsync("ProjectUpdated", payload, ct);
        if (extraUserId is Guid uid)
            await hub.Clients.Group(UserGroup(uid)).SendAsync("ProjectUpdated", payload, ct);
    }

    public static async Task BroadcastProjectUpdatedToUsersAsync(
        IHubContext<ChatHub> hub,
        int projectId,
        IEnumerable<Guid> userIds,
        CancellationToken ct)
    {
        var payload = new { projectId };
        await hub.Clients.Group(ProjectGroup(projectId)).SendAsync("ProjectUpdated", payload, ct);
        foreach (var uid in userIds.Distinct())
            await hub.Clients.Group(UserGroup(uid)).SendAsync("ProjectUpdated", payload, ct);
    }

    public static async Task BroadcastCalendarUpdatedAsync(
        IHubContext<ChatHub> hub,
        int eventId,
        IEnumerable<Guid> userIds,
        CancellationToken ct)
    {
        var payload = new { eventId };
        foreach (var uid in userIds.Distinct())
            await hub.Clients.Group(UserGroup(uid)).SendAsync("CalendarUpdated", payload, ct);
    }

    public static async Task BroadcastUserProfileUpdatedAsync(
        IHubContext<ChatHub> hub,
        AppDbContext db,
        Guid userId,
        object payload,
        CancellationToken ct)
    {
        await hub.Clients.Group(UserGroup(userId)).SendAsync("UserProfileUpdated", payload, ct);

        var projectIds = await db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.UserId == userId &&
                !db.ProjectBans.Any(b => b.ProjectId == m.ProjectId && b.UserId == userId))
            .Select(m => m.ProjectId)
            .ToListAsync(ct);

        foreach (var pid in projectIds)
            await hub.Clients.Group(ProjectGroup(pid)).SendAsync("UserProfileUpdated", payload, ct);
    }

    public static Task BroadcastUserPreferencesUpdatedAsync(
        IHubContext<ChatHub> hub,
        Guid userId,
        object payload,
        CancellationToken ct) =>
        hub.Clients.Group(UserGroup(userId)).SendAsync("UserPreferencesUpdated", payload, ct);

    public static Task BroadcastNotificationAsync(
        IHubContext<ChatHub> hub,
        Guid userId,
        object payload,
        CancellationToken ct) =>
        hub.Clients.Group(UserGroup(userId)).SendAsync("NotificationCreated", payload, ct);

    public static Task BroadcastNotificationsReadAsync(
        IHubContext<ChatHub> hub,
        Guid userId,
        object payload,
        CancellationToken ct) =>
        hub.Clients.Group(UserGroup(userId)).SendAsync("NotificationsRead", payload, ct);

    public static Task BroadcastTasksUpdatedAsync(
        IHubContext<ChatHub> hub,
        int projectId,
        CancellationToken ct) =>
        hub.Clients.Group(ProjectGroup(projectId)).SendAsync("TasksUpdated", new { projectId }, ct);

    public static async Task<List<Guid>> ComputeChannelRecipientsAsync(
        AppDbContext db,
        int projectId,
        bool isPrivate,
        IReadOnlyCollection<int> allowedRoleIds,
        CancellationToken ct)
    {
        var allowedSet = allowedRoleIds.ToHashSet();

        var roles = await db.ProjectRoles
            .AsNoTracking()
            .Where(r => r.ProjectId == projectId)
            .Select(r => new { r.RoleId, r.IsDefault, r.Permissions })
            .ToListAsync(ct);

        var defaultView = roles.Any(r => r.IsDefault &&
            (r.Permissions.Contains("VIEW_CHANNELS") || r.Permissions.Contains("ADMINISTRATOR")));
        var defaultAdmin = roles.Any(r => r.IsDefault && r.Permissions.Contains("ADMINISTRATOR"));
        var defaultManageChannels = roles.Any(r => r.IsDefault && r.Permissions.Contains("MANAGE_CHANNELS"));

        var members = await db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.ProjectId == projectId &&
                !db.ProjectBans.Any(b => b.ProjectId == projectId && b.UserId == m.UserId))
            .Select(m => new
            {
                m.UserId,
                m.Role,
                RoleIds = m.MemberRoles.Select(mr => mr.RoleId).ToList()
            })
            .ToListAsync(ct);

        var roleMap = roles.ToDictionary(r => r.RoleId);
        var result = new List<Guid>();

        foreach (var m in members)
        {
            if (m.Role == "owner")
            {
                result.Add(m.UserId);
                continue;
            }

            var assignedRoles = m.RoleIds
                .Select(rid => roleMap.TryGetValue(rid, out var r) && !r.IsDefault ? r : null)
                .Where(r => r is not null)
                .ToList();

            var hasAdmin = false;
            var hasManageChannels = false;
            var hasView = false;

            if (assignedRoles.Count > 0)
            {
                foreach (var r in assignedRoles)
                {
                    if (r!.Permissions.Contains("ADMINISTRATOR")) hasAdmin = true;
                    if (r.Permissions.Contains("MANAGE_CHANNELS")) hasManageChannels = true;
                    if (r.Permissions.Contains("VIEW_CHANNELS")) hasView = true;
                }
            }
            else
            {
                hasAdmin = defaultAdmin;
                hasManageChannels = defaultManageChannels;
                hasView = defaultView;
            }

            if (hasAdmin || (hasView && (!isPrivate || hasManageChannels || m.RoleIds.Any(allowedSet.Contains))))
                result.Add(m.UserId);
        }

        return result;
    }
}
