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

/// <summary>Yêu cầu tạo sự kiện lịch mới.</summary>
public sealed record CreateCalendarEventRequest(
    string? Title,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    string? Timezone = "Asia/Ho_Chi_Minh",
    string? Color = "#7060fa",
    string? Description = null,
    string? Location = null,
    string[]? MemberIds = null,
    bool CreateGroup = false
);

/// <summary>Yêu cầu cập nhật sự kiện lịch.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateCalendarEventRequest(
    string? Title,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    string? Timezone = "Asia/Ho_Chi_Minh",
    string? Color = "#7060fa",
    string? Description = null,
    string? Location = null,
    string[]? MemberIds = null
);

/// <summary>Yêu cầu chia sẻ thẻ sự kiện vào kênh chat của nhóm liên kết.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShareCalendarEventRequest(
    int? ChannelId = null,
    string? Note = null
);

/// <summary>Thành viên tham gia sự kiện lịch.</summary>
public sealed record CalendarEventMemberDto(Guid UserId, string Username);

/// <summary>Thông tin sự kiện lịch trả về cho client.</summary>
public sealed record CalendarEventDto(
    int EventId,
    string Title,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    string Timezone,
    string Color,
    string Description,
    string Location,
    Guid CreatedByUserId,
    string CreatedByUsername,
    int? ProjectId,
    bool HasLinkedProject,
    bool CanEdit,
    CalendarEventMemberDto[] Members,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt
);

/// <summary>Kết quả tạo hoặc cập nhật sự kiện lịch.</summary>
public sealed record CalendarEventMutationResponse(
    CalendarEventDto Event,
    int AddedToGroup = 0,
    int SkippedBanned = 0,
    string? GroupSyncMessage = null
);

/// <summary>Kết quả tạo nhóm liên kết cho sự kiện.</summary>
public sealed record CreateEventGroupResponse(
    CalendarEventDto Event,
    int ProjectId,
    int ChannelId
);

[ApiController]
[Authorize]
[Route("api/calendar/events")]
public class CalendarController(
    AppDbContext db,
    IHubContext<ChatHub> hub) : ControllerBase
{
    private const int MaxMembersPerEvent = 50;
    private static readonly Regex HexColorPattern = new(@"\A#[0-9a-fA-F]{6}\z", RegexOptions.Compiled);

    private sealed record ValidatedEventInput(
        string Title,
        DateTime StartUtc,
        DateTime EndUtc,
        string Timezone,
        TimeZoneInfo TzInfo,
        string Color,
        string Description,
        string Location,
        List<Guid> MemberIds
    );

    private sealed record LinkedGroupBroadcast(
        int ProjectId,
        int ChannelId,
        ChannelMessageDto Message,
        bool ChannelIsPrivate,
        List<int> AllowedRoleIds,
        List<Guid> NotifyUserIds
    );

    private bool TryGetActorId(out Guid actorId) =>
        Guid.TryParse(User.FindFirst("sub")?.Value, out actorId);

    private static (ValidatedEventInput? Input, string? Error) ValidateInput(
        string? rawTitle,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        string? rawTimezone,
        string? rawColor,
        string? rawDescription,
        string? rawLocation,
        string[]? rawMemberIds,
        Guid actorId)
    {
        var title = rawTitle?.Trim() ?? "";
        if (title.Length is < 1 or > 60)
            return (null, "Tên sự kiện cần từ 1 đến 60 ký tự.");

        var description = rawDescription?.Trim() ?? "";
        if (description.Length > 300)
            return (null, "Ghi chú tối đa 300 ký tự.");

        var location = rawLocation?.Trim() ?? "";
        if (location.Length > 60)
            return (null, "Địa điểm tối đa 60 ký tự.");

        var color = string.IsNullOrWhiteSpace(rawColor) ? "#7060fa" : rawColor.Trim();
        if (!HexColorPattern.IsMatch(color))
            return (null, "Màu cần có dạng #7060fa.");

        var startUtc = startAt.UtcDateTime;
        var endUtc = endAt.UtcDateTime;
        if (endUtc <= startUtc)
            return (null, "Giờ kết thúc phải sau giờ bắt đầu.");
        if (endUtc - startUtc > TimeSpan.FromDays(31))
            return (null, "Sự kiện không thể kéo dài quá 31 ngày.");

        var timezone = string.IsNullOrWhiteSpace(rawTimezone) ? "Asia/Ho_Chi_Minh" : rawTimezone.Trim();
        if (timezone.Length > 64 || !TimeZoneInfo.TryFindSystemTimeZoneById(timezone, out var tzInfo))
            return (null, "Múi giờ không hợp lệ.");

        var memberIds = new List<Guid>();
        foreach (var item in rawMemberIds ?? [])
        {
            if (!Guid.TryParse(item, out var id))
                return (null, "Danh sách thành viên có ID không hợp lệ.");
            if (id != actorId && !memberIds.Contains(id))
                memberIds.Add(id);
        }
        if (memberIds.Count > MaxMembersPerEvent)
            return (null, $"Chỉ chọn tối đa {MaxMembersPerEvent} thành viên.");

        return (new ValidatedEventInput(
            title, startUtc, endUtc, timezone, tzInfo, color, description, location, memberIds), null);
    }

    private Task<HashSet<int>> GetActiveProjectIdsAsync(Guid userId, CancellationToken ct) =>
        db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.UserId == userId &&
                !db.ProjectBans.Any(b => b.ProjectId == m.ProjectId && b.UserId == userId))
            .Select(m => m.ProjectId)
            .ToHashSetAsync(ct);

    private static DateTime EnsureUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

    private static string BuildEventEmbedJson(CalendarEvent ev, TimeZoneInfo tz)
    {
        var startUtc = EnsureUtc(ev.StartAt);
        var endUtc = EnsureUtc(ev.EndAt);
        var startLocal = TimeZoneInfo.ConvertTimeFromUtc(startUtc, tz);
        var endLocal = TimeZoneInfo.ConvertTimeFromUtc(endUtc, tz);

        return JsonSerializer.Serialize(new
        {
            type = "event",
            eventId = ev.EventId.ToString(),
            title = ev.Title,
            date = startLocal.ToString("yyyy-MM-dd"),
            start = startLocal.ToString("HH:mm"),
            end = endLocal.ToString("HH:mm"),
            startAt = new DateTimeOffset(startUtc, TimeSpan.Zero).ToString("O"),
            endAt = new DateTimeOffset(endUtc, TimeSpan.Zero).ToString("O"),
            timezone = ev.Timezone
        });
    }

    private async Task<List<CalendarEventDto>> HydrateDtosAsync(
        List<CalendarEvent> events,
        Guid viewerId,
        HashSet<int> activeProjectIds,
        CancellationToken ct)
    {
        if (events.Count == 0) return [];

        var eventIds = events.Select(e => e.EventId).ToArray();
        var memberRows = await db.CalendarEventMembers
            .AsNoTracking()
            .Where(m => eventIds.Contains(m.EventId))
            .OrderBy(m => m.AddedAt)
            .ThenBy(m => m.UserId)
            .ToListAsync(ct);

        var userIds = events.Select(e => e.CreatedByUserId)
            .Concat(memberRows.Select(m => m.UserId))
            .Distinct()
            .ToArray();

        var usernames = userIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await db.Users
                .AsNoTracking()
                .Where(u => userIds.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => u.Username, ct);

        var membersByEvent = memberRows
            .GroupBy(m => m.EventId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(m => new CalendarEventMemberDto(
                    m.UserId,
                    usernames.GetValueOrDefault(m.UserId, "user"))).ToArray());

        return events.Select(e =>
        {
            var visibleProjectId = e.ProjectId is int pid && activeProjectIds.Contains(pid) ? pid : (int?)null;
            return new CalendarEventDto(
                e.EventId,
                e.Title,
                new DateTimeOffset(EnsureUtc(e.StartAt), TimeSpan.Zero),
                new DateTimeOffset(EnsureUtc(e.EndAt), TimeSpan.Zero),
                e.Timezone,
                e.Color,
                e.Description,
                e.Location,
                e.CreatedByUserId,
                usernames.GetValueOrDefault(e.CreatedByUserId, "user"),
                visibleProjectId,
                e.ProjectId.HasValue,
                e.CreatedByUserId == viewerId,
                membersByEvent.GetValueOrDefault(e.EventId, []),
                new DateTimeOffset(EnsureUtc(e.CreatedAt), TimeSpan.Zero),
                new DateTimeOffset(EnsureUtc(e.UpdatedAt), TimeSpan.Zero)
            );
        }).ToList();
    }

    private async Task<LinkedGroupBroadcast> CreateLinkedProjectAndPostCardAsync(
        CalendarEvent ev,
        TimeZoneInfo tz,
        Guid actorId,
        string actorUsername,
        List<Guid> memberIds,
        IReadOnlyDictionary<Guid, string> memberNames,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var localStart = TimeZoneInfo.ConvertTimeFromUtc(EnsureUtc(ev.StartAt), tz);
        var defaultDescription = $"Nhóm cho sự kiện ngày {localStart:dd/MM/yyyy}.";
        var description = string.IsNullOrWhiteSpace(ev.Description)
            ? defaultDescription
            : (ev.Description.Length <= 160 ? ev.Description : ev.Description[..160]);

        var project = new Project
        {
            ProjectName = ev.Title,
            Description = description,
            Color = ev.Color,
            IsPublic = false,
            AutomodEnabled = true,
            AutomodBlockLinks = false,
            AutomodMaxMentions = 5,
            AutomodBlockedWords = [],
            StartDate = now,
            DueDate = null
        };

        project.Members.Add(new ProjectMember
        {
            UserId = actorId,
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
                JoinedVia = "calendar"
            });
        }

        var defaultRoles = ProjectAccess.CreateDefaultRoles();
        foreach (var role in defaultRoles)
            project.Roles.Add(role);

        var layout = ProjectAccess.TemplateLayouts["project"];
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
            UserId = actorId,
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

        ProjectAccess.AddAudit(db, project.ProjectId, actorId, "đã tạo nhóm từ sự kiện", ev.Title, "sparkles");
        foreach (var memberId in memberIds)
        {
            ProjectAccess.AddAudit(
                db,
                project.ProjectId,
                actorId,
                "đã thêm thành viên qua lịch",
                ProjectAccess.SafeTargetName(memberNames.GetValueOrDefault(memberId), memberId),
                "user-plus");
        }

        ev.ProjectId = project.ProjectId;
        ev.UpdatedAt = now;

        var targetChannel = project.Channels.FirstOrDefault(c => c.Type == "text" && c.Name == "chung")
            ?? project.Channels.First(c => c.Type != "voice");

        var embedJson = BuildEventEmbedJson(ev, tz);
        var message = new ProjectMessage
        {
            ProjectId = project.ProjectId,
            ChannelId = targetChannel.ChannelId,
            SentByUserId = actorId,
            Content = "Sự kiện mới đã được thêm vào Lịch của nhóm:",
            EmbedJson = embedJson
        };
        db.ProjectMessages.Add(message);
        await db.SaveChangesAsync(ct);

        await ChannelMessagesController.UpsertChannelReadAsync(
            db, actorId, project.ProjectId, targetChannel.ChannelId, message.SendAt, ct);

        var dto = new ChannelMessageDto(
            message.MessageId,
            message.ProjectId,
            message.ChannelId,
            message.SentByUserId,
            actorUsername,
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

        var notifyUsers = new List<Guid>(memberIds.Count + 1) { actorId };
        notifyUsers.AddRange(memberIds);

        return new LinkedGroupBroadcast(
            project.ProjectId,
            targetChannel.ChannelId,
            dto,
            targetChannel.IsPrivate,
            [],
            notifyUsers);
    }

    private async Task BroadcastLinkedGroupAsync(LinkedGroupBroadcast info, CancellationToken ct)
    {
        await ChatHub.BroadcastProjectUpdatedToUsersAsync(hub, info.ProjectId, info.NotifyUserIds, ct);
        await ChatHub.BroadcastChannelEventAsync(
            hub, db, info.ProjectId, info.ChannelIsPrivate, info.AllowedRoleIds, "MessageCreated", info.Message, ct);
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken ct)
    {
        if (!TryGetActorId(out var actorId))
            return Unauthorized();

        var activeProjectIds = await GetActiveProjectIdsAsync(actorId, ct);

        var query = db.CalendarEvents
            .AsNoTracking()
            .Where(e =>
                e.CreatedByUserId == actorId ||
                e.Members.Any(m => m.UserId == actorId) ||
                (e.ProjectId.HasValue && activeProjectIds.Contains(e.ProjectId.Value)));

        if (from is DateTimeOffset fromDto)
        {
            var fromUtc = fromDto.UtcDateTime;
            query = query.Where(e => e.EndAt >= fromUtc);
        }
        if (to is DateTimeOffset toDto)
        {
            var toUtc = toDto.UtcDateTime;
            query = query.Where(e => e.StartAt <= toUtc);
        }

        var rows = await query
            .OrderBy(e => e.StartAt)
            .ThenBy(e => e.EventId)
            .ToListAsync(ct);

        var dtos = await HydrateDtosAsync(rows, actorId, activeProjectIds, ct);
        return Ok(dtos);
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateCalendarEventRequest request, CancellationToken ct)
    {
        if (!TryGetActorId(out var actorId))
            return Unauthorized();

        var (input, error) = ValidateInput(
            request.Title,
            request.StartAt,
            request.EndAt,
            request.Timezone,
            request.Color,
            request.Description,
            request.Location,
            request.MemberIds,
            actorId);
        if (input is null)
            return BadRequest(error);

        var actorUsername = await db.Users
            .AsNoTracking()
            .Where(u => u.UserId == actorId)
            .Select(u => u.Username)
            .SingleOrDefaultAsync(ct);
        if (actorUsername is null)
            return Conflict("Tài khoản chưa có hồ sơ trong Users.");

        var memberNames = input.MemberIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Users
                .AsNoTracking()
                .Where(u => input.MemberIds.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => u.Username, ct);

        if (memberNames.Count != input.MemberIds.Count)
            return BadRequest("Có người dùng không tồn tại trong danh bạ.");

        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var ev = new CalendarEvent
        {
            Title = input.Title,
            StartAt = input.StartUtc,
            EndAt = input.EndUtc,
            Timezone = input.Timezone,
            Color = input.Color,
            Description = input.Description,
            Location = input.Location,
            CreatedByUserId = actorId,
            ProjectId = null,
            CreatedAt = now,
            UpdatedAt = now
        };

        foreach (var memberId in input.MemberIds)
        {
            ev.Members.Add(new CalendarEventMember
            {
                UserId = memberId,
                AddedAt = now
            });
        }

        db.CalendarEvents.Add(ev);
        await db.SaveChangesAsync(ct);

        LinkedGroupBroadcast? groupBroadcast = null;
        if (request.CreateGroup && input.MemberIds.Count > 0)
        {
            groupBroadcast = await CreateLinkedProjectAndPostCardAsync(
                ev, input.TzInfo, actorId, actorUsername, input.MemberIds, memberNames, ct);
        }

        await tx.CommitAsync(ct);

        var activeProjectIds = await GetActiveProjectIdsAsync(actorId, ct);
        var dto = (await HydrateDtosAsync([ev], actorId, activeProjectIds, ct))[0];

        var calendarRecipients = new List<Guid>(input.MemberIds.Count + 1) { actorId };
        calendarRecipients.AddRange(input.MemberIds);
        await ChatHub.BroadcastCalendarUpdatedAsync(hub, ev.EventId, calendarRecipients, ct);

        if (groupBroadcast is not null)
            await BroadcastLinkedGroupAsync(groupBroadcast, ct);

        return CreatedAtAction(
            nameof(List),
            new CalendarEventMutationResponse(dto, AddedToGroup: groupBroadcast is null ? 0 : input.MemberIds.Count));
    }

    [HttpPut("{eventId:int}")]
    public async Task<IActionResult> Update(
        int eventId, UpdateCalendarEventRequest request, CancellationToken ct)
    {
        if (!TryGetActorId(out var actorId))
            return Unauthorized();

        var (input, error) = ValidateInput(
            request.Title,
            request.StartAt,
            request.EndAt,
            request.Timezone,
            request.Color,
            request.Description,
            request.Location,
            request.MemberIds,
            actorId);
        if (input is null)
            return BadRequest(error);

        var memberNames = input.MemberIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Users
                .AsNoTracking()
                .Where(u => input.MemberIds.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => u.Username, ct);

        if (memberNames.Count != input.MemberIds.Count)
            return BadRequest("Có người dùng không tồn tại trong danh bạ.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var ev = await db.CalendarEvents
            .FromSql($"""
                SELECT *
                FROM public."CalendarEvents"
                WHERE "Event_Id" = {eventId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(ct);

        if (ev is null)
            return NotFound();

        var activeProjectIds = await GetActiveProjectIdsAsync(actorId, ct);
        var existingMemberIds = await db.CalendarEventMembers
            .Where(m => m.EventId == eventId)
            .Select(m => m.UserId)
            .ToListAsync(ct);

        var canSee = ev.CreatedByUserId == actorId ||
            existingMemberIds.Contains(actorId) ||
            (ev.ProjectId is int visiblePid && activeProjectIds.Contains(visiblePid));

        if (!canSee)
            return NotFound();
        if (ev.CreatedByUserId != actorId)
            return StatusCode(StatusCodes.Status403Forbidden, "Chỉ người tạo sự kiện mới được chỉnh sửa.");

        var now = DateTime.UtcNow;
        ev.Title = input.Title;
        ev.StartAt = input.StartUtc;
        ev.EndAt = input.EndUtc;
        ev.Timezone = input.Timezone;
        ev.Color = input.Color;
        ev.Description = input.Description;
        ev.Location = input.Location;
        ev.UpdatedAt = now;

        var existingSet = existingMemberIds.ToHashSet();
        var nextSet = input.MemberIds.ToHashSet();
        var removedIds = existingMemberIds.Where(id => !nextSet.Contains(id)).ToArray();
        var addedIds = input.MemberIds.Where(id => !existingSet.Contains(id)).ToList();

        if (removedIds.Length > 0)
        {
            await db.CalendarEventMembers
                .Where(m => m.EventId == eventId && removedIds.Contains(m.UserId))
                .ExecuteDeleteAsync(ct);
        }

        foreach (var addedId in addedIds)
        {
            db.CalendarEventMembers.Add(new CalendarEventMember
            {
                EventId = eventId,
                UserId = addedId,
                AddedAt = now
            });
        }

        var addedToGroup = 0;
        var skippedBanned = 0;
        string? groupSyncMessage = null;
        var addedGroupUserIds = new List<Guid>();

        if (ev.ProjectId is int pid && addedIds.Count > 0)
        {
            // Nguyên tắc bảo mật: cập nhật lịch không tự cấp quyền nhóm nếu không có MANAGE_MEMBERS.
            var access = await ProjectAccess.LoadContextAsync(db, pid, actorId, lockMemberForShare: true, ct);
            if (access is null || !access.Has("MANAGE_MEMBERS"))
            {
                groupSyncMessage = "Đã lưu sự kiện. Bạn không có quyền thêm thành viên vào nhóm liên kết.";
            }
            else
            {
                foreach (var targetId in addedIds.OrderBy(x => x))
                {
                    await ProjectAccess.AcquireMembershipLockAsync(db, pid, targetId, ct);
                    if (await db.ProjectBans.AnyAsync(b => b.ProjectId == pid && b.UserId == targetId, ct))
                    {
                        skippedBanned++;
                        continue;
                    }

                    var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO public."ProjectMembers" ("User_Id", "Project_Id", "Role", "JoinedAt", "JoinedVia")
                        VALUES ({targetId}, {pid}, 'member', clock_timestamp(), 'calendar')
                        ON CONFLICT ("User_Id", "Project_Id") DO NOTHING
                        """, ct);

                    if (inserted > 0)
                    {
                        addedToGroup++;
                        addedGroupUserIds.Add(targetId);
                        await ProjectAccess.AssignDefaultMemberRoleAsync(db, pid, targetId, ct);
                        ProjectAccess.AddAudit(
                            db,
                            pid,
                            actorId,
                            "đã thêm thành viên qua lịch",
                            ProjectAccess.SafeTargetName(memberNames.GetValueOrDefault(targetId), targetId),
                            "user-plus");
                    }
                }

                if (skippedBanned > 0)
                {
                    groupSyncMessage = $"Đã bỏ qua {skippedBanned} người đang bị cấm khỏi nhóm liên kết.";
                }
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var dto = (await HydrateDtosAsync([ev], actorId, activeProjectIds, ct))[0];

        var calendarRecipients = new List<Guid>(existingMemberIds.Count + input.MemberIds.Count + 1) { actorId };
        calendarRecipients.AddRange(existingMemberIds);
        calendarRecipients.AddRange(input.MemberIds);
        await ChatHub.BroadcastCalendarUpdatedAsync(hub, ev.EventId, calendarRecipients, ct);

        if (addedToGroup > 0 && ev.ProjectId is int syncedPid)
        {
            await ChatHub.BroadcastProjectUpdatedToUsersAsync(hub, syncedPid, addedGroupUserIds, ct);
        }

        return Ok(new CalendarEventMutationResponse(dto, addedToGroup, skippedBanned, groupSyncMessage));
    }

    [HttpPost("{eventId:int}/group")]
    public async Task<IActionResult> CreateGroup(int eventId, CancellationToken ct)
    {
        if (!TryGetActorId(out var actorId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var ev = await db.CalendarEvents
            .FromSql($"""
                SELECT *
                FROM public."CalendarEvents"
                WHERE "Event_Id" = {eventId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(ct);

        if (ev is null)
            return NotFound();

        var memberIds = await db.CalendarEventMembers
            .AsNoTracking()
            .Where(m => m.EventId == eventId)
            .OrderBy(m => m.AddedAt)
            .ThenBy(m => m.UserId)
            .Select(m => m.UserId)
            .ToListAsync(ct);

        var activeProjectIds = await GetActiveProjectIdsAsync(actorId, ct);
        var canSee = ev.CreatedByUserId == actorId ||
            memberIds.Contains(actorId) ||
            (ev.ProjectId is int visiblePid && activeProjectIds.Contains(visiblePid));

        if (!canSee)
            return NotFound();
        if (ev.CreatedByUserId != actorId)
            return StatusCode(StatusCodes.Status403Forbidden, "Chỉ người tạo sự kiện mới tạo được nhóm liên kết.");

        if (ev.ProjectId is int existingPid &&
            await db.Projects.AnyAsync(p => p.ProjectId == existingPid, ct))
        {
            return Conflict("Sự kiện đã có nhóm liên kết.");
        }

        if (!TimeZoneInfo.TryFindSystemTimeZoneById(ev.Timezone, out var tzInfo))
            tzInfo = TimeZoneInfo.Utc;

        var actorUsername = await db.Users
            .AsNoTracking()
            .Where(u => u.UserId == actorId)
            .Select(u => u.Username)
            .SingleOrDefaultAsync(ct);
        if (actorUsername is null)
            return Conflict("Tài khoản chưa có hồ sơ trong Users.");

        var memberNames = memberIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Users
                .AsNoTracking()
                .Where(u => memberIds.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => u.Username, ct);

        var broadcast = await CreateLinkedProjectAndPostCardAsync(
            ev, tzInfo, actorId, actorUsername, memberIds, memberNames, ct);

        await tx.CommitAsync(ct);

        activeProjectIds.Add(broadcast.ProjectId);
        var dto = (await HydrateDtosAsync([ev], actorId, activeProjectIds, ct))[0];

        await BroadcastLinkedGroupAsync(broadcast, ct);
        await ChatHub.BroadcastCalendarUpdatedAsync(hub, ev.EventId, broadcast.NotifyUserIds, ct);

        return Ok(new CreateEventGroupResponse(dto, broadcast.ProjectId, broadcast.ChannelId));
    }

    [HttpPost("{eventId:int}/share")]
    public async Task<IActionResult> ShareToChat(
        int eventId,
        [FromBody] ShareCalendarEventRequest? request,
        CancellationToken ct)
    {
        if (!TryGetActorId(out var actorId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var ev = await db.CalendarEvents
            .AsNoTracking()
            .SingleOrDefaultAsync(e => e.EventId == eventId, ct);

        if (ev is null)
            return NotFound();

        if (ev.ProjectId is not int pid)
            return BadRequest("Sự kiện chưa liên kết với nhóm nào.");

        var access = await ProjectAccess.LoadContextAsync(db, pid, actorId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (access.IsTimedOut)
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn đang bị tạm khoá chat trong nhóm này.");
        if (!access.Has("SEND_MESSAGES"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền gửi tin nhắn.");

        var channels = await db.Channels
            .AsNoTracking()
            .Where(c => c.ProjectId == pid && c.Type != "voice")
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

        if (!TimeZoneInfo.TryFindSystemTimeZoneById(ev.Timezone, out var tzInfo))
            tzInfo = TimeZoneInfo.Utc;

        var embedJson = BuildEventEmbedJson(ev, tzInfo);
        var content = string.IsNullOrWhiteSpace(request?.Note)
            ? "Mình chia sẻ sự kiện này với nhóm:"
            : request.Note.Trim();
        if (content.Length > 2000) content = content[..2000];

        var message = new ProjectMessage
        {
            ProjectId = pid,
            ChannelId = targetChannel.ChannelId,
            SentByUserId = actorId,
            Content = content,
            EmbedJson = embedJson
        };
        db.ProjectMessages.Add(message);
        await db.SaveChangesAsync(ct);

        await ChannelMessagesController.UpsertChannelReadAsync(
            db, actorId, pid, targetChannel.ChannelId, message.SendAt, ct);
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
            hub, db, pid, targetChannel.IsPrivate, targetChannel.AllowedRoleIds, "MessageCreated", dto, ct);

        return Ok(new { channelId = targetChannel.ChannelId, channelName = targetChannel.Name, message = dto });
    }

    [HttpDelete("{eventId:int}")]
    public async Task<IActionResult> Delete(int eventId, CancellationToken ct)
    {
        if (!TryGetActorId(out var actorId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var ev = await db.CalendarEvents
            .FromSql($"""
                SELECT *
                FROM public."CalendarEvents"
                WHERE "Event_Id" = {eventId}
                FOR UPDATE
                """)
            .AsNoTracking()
            .SingleOrDefaultAsync(ct);

        if (ev is null)
            return NotFound();

        var memberIds = await db.CalendarEventMembers
            .AsNoTracking()
            .Where(m => m.EventId == eventId)
            .Select(m => m.UserId)
            .ToListAsync(ct);

        var activeProjectIds = await GetActiveProjectIdsAsync(actorId, ct);
        var canSee = ev.CreatedByUserId == actorId ||
            memberIds.Contains(actorId) ||
            (ev.ProjectId is int visiblePid && activeProjectIds.Contains(visiblePid));

        if (!canSee)
            return NotFound();
        if (ev.CreatedByUserId != actorId)
            return StatusCode(StatusCodes.Status403Forbidden, "Chỉ người tạo sự kiện mới được xoá.");

        await db.CalendarEventMembers.Where(m => m.EventId == eventId).ExecuteDeleteAsync(ct);
        await db.CalendarEvents.Where(e => e.EventId == eventId).ExecuteDeleteAsync(ct);

        await tx.CommitAsync(ct);

        var recipients = new List<Guid>(memberIds.Count + 1) { actorId };
        recipients.AddRange(memberIds);
        await ChatHub.BroadcastCalendarUpdatedAsync(hub, eventId, recipients, ct);

        return NoContent();
    }
}
