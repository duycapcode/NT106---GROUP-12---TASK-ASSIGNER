using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Services;

public sealed record ChannelSeedSpec(string Name, string Type, string Topic);
public sealed record CategorySeedSpec(string Name, ChannelSeedSpec[] Channels);

public sealed class ProjectAccessContext
{
    public required ProjectMember Member { get; init; }
    public required bool IsOwner { get; init; }
    public required List<ProjectRole> Roles { get; init; }
    public required HashSet<int> AssignedRoleIds { get; init; }
    public required int TopPosition { get; init; }
    public required bool IsAll { get; init; }
    public required HashSet<string> Permissions { get; init; }
    public required bool IsTimedOut { get; init; }

    public bool Has(string permission) => IsAll || Permissions.Contains(permission);

    public bool CanManageRole(ProjectRole targetRole)
    {
        if (!Has("MANAGE_ROLES")) return false;
        return targetRole.Position > TopPosition;
    }

    public bool CanModerate(Guid targetUserId, bool targetIsOwner, int targetTopPosition)
    {
        if (targetUserId == Member.UserId || targetIsOwner) return false;
        if (!Has("MANAGE_MEMBERS")) return false;
        return targetTopPosition > TopPosition;
    }

    public bool CanSeeChannel(bool isPrivate, IEnumerable<int> allowedRoleIds)
    {
        if (IsAll) return true;
        if (!Has("VIEW_CHANNELS")) return false;
        if (!isPrivate) return true;
        if (Has("MANAGE_CHANNELS")) return true;
        return allowedRoleIds.Any(AssignedRoleIds.Contains);
    }
}

public static class ProjectAccess
{
    public static readonly HashSet<string> ValidPermissions = new(StringComparer.Ordinal)
    {
        "VIEW_CHANNELS",
        "MANAGE_CHANNELS",
        "MANAGE_ROLES",
        "MANAGE_MEMBERS",
        "SEND_MESSAGES",
        "ATTACH_FILES",
        "MENTION_EVERYONE",
        "VIEW_TASKS",
        "EDIT_TASKS",
        "ASSIGN_TASKS",
        "DELETE_TASKS",
        "JOIN_VOICE",
        "USE_AI",
        "ADMINISTRATOR"
    };

    private static readonly string[] MemberBasePerms =
    [
        "VIEW_CHANNELS",
        "SEND_MESSAGES",
        "ATTACH_FILES",
        "VIEW_TASKS",
        "JOIN_VOICE",
        "USE_AI"
    ];

    public static readonly IReadOnlyDictionary<string, CategorySeedSpec[]> TemplateLayouts =
        new Dictionary<string, CategorySeedSpec[]>(StringComparer.Ordinal)
        {
            ["blank"] =
            [
                new("Kênh văn bản", [new("chung", "text", "Trò chuyện chung của nhóm")]),
                new("Kênh thoại", [new("Phòng chung", "voice", "")])
            ],
            ["project"] =
            [
                new("Thông tin",
                [
                    new("thông-báo", "announcement", "Thông báo quan trọng của nhóm"),
                    new("chung", "text", "Trao đổi chung về dự án")
                ]),
                new("Dự án",
                [
                    new("kế-hoạch", "text", "Mốc thời gian, phân công"),
                    new("thiết-kế", "text", "Ý tưởng, mockup và phản hồi"),
                    new("kỹ-thuật", "text", "Thảo luận triển khai")
                ]),
                new("Kênh thoại", [new("Phòng họp", "voice", "")])
            ],
            ["study"] =
            [
                new("Học tập",
                [
                    new("chung", "text", "Trao đổi chung"),
                    new("tài-liệu", "text", "Slide, giáo trình và link tham khảo"),
                    new("bài-tập", "text", "Hạn nộp và thảo luận bài tập")
                ]),
                new("Kênh thoại", [new("Học nhóm", "voice", "")])
            ],
            ["club"] =
            [
                new("Thông tin",
                [
                    new("thông-báo", "announcement", "Tin tức câu lạc bộ"),
                    new("sự-kiện", "text", "Lịch hoạt động")
                ]),
                new("Cộng đồng",
                [
                    new("chung", "text", "Giao lưu"),
                    new("hỏi-đáp", "text", "Đặt câu hỏi cho ban chủ nhiệm")
                ]),
                new("Kênh thoại", [new("Sảnh chờ", "voice", "")])
            ]
        };

    public static List<ProjectRole> CreateDefaultRoles() =>
    [
        new()
        {
            Name = "Quản trị viên",
            Color = "#fbbe69",
            Permissions = ["ADMINISTRATOR"],
            Hoist = true,
            Mentionable = true,
            IsDefault = false,
            IsManaged = false,
            Position = 0
        },
        new()
        {
            Name = "Thành viên",
            Color = "#6ea8ff",
            Permissions = [.. MemberBasePerms, "EDIT_TASKS"],
            Hoist = true,
            Mentionable = true,
            IsDefault = false,
            IsManaged = false,
            Position = 1
        },
        new()
        {
            Name = "@everyone",
            Color = "#94a4bf",
            Permissions = [.. MemberBasePerms],
            Hoist = false,
            Mentionable = false,
            IsDefault = true,
            IsManaged = false,
            Position = 2
        }
    ];

    public static string[]? NormalizePermissions(IEnumerable<string>? raw)
    {
        if (raw is null) return [];
        var list = new List<string>();
        foreach (var item in raw)
        {
            if (item is null || !ValidPermissions.Contains(item)) return null;
            if (!list.Contains(item, StringComparer.Ordinal)) list.Add(item);
        }
        return [.. list];
    }

    public static string NormalizeChannelName(string? name, string type)
    {
        var trimmed = Regex.Replace((name ?? "").Trim().Normalize(NormalizationForm.FormC), @"\s+", " ");
        if (type == "voice")
            return trimmed.Length <= 40 ? trimmed : trimmed[..40];

        var vi = new CultureInfo("vi-VN");
        var lower = trimmed.ToLower(vi);
        lower = Regex.Replace(lower, @"^#+", "");
        lower = Regex.Replace(lower, @"\s", "-");
        lower = Regex.Replace(lower, @"[^\p{L}\p{Nd}_-]", "");
        lower = Regex.Replace(lower, @"-{2,}", "-");
        return lower.Length <= 40 ? lower : lower[..40];
    }

    public static int ComputeMemberTopPosition(
        bool isOwner,
        IEnumerable<int> memberRoleIds,
        IReadOnlyDictionary<int, ProjectRole> rolesById,
        int defaultPosition)
    {
        if (isOwner) return -1;
        var min = int.MaxValue;
        foreach (var roleId in memberRoleIds)
        {
            if (rolesById.TryGetValue(roleId, out var role) && role.Position < min)
                min = role.Position;
        }
        return min == int.MaxValue ? defaultPosition : min;
    }

    public static async Task<ProjectAccessContext?> LoadContextAsync(
        AppDbContext db,
        int projectId,
        Guid userId,
        bool lockMemberForShare,
        CancellationToken ct)
    {
        var memberQuery = lockMemberForShare
            ? db.ProjectMembers.FromSql($"""
                SELECT *
                FROM public."ProjectMembers"
                WHERE "Project_Id" = {projectId} AND "User_Id" = {userId}
                FOR SHARE
                """)
            : db.ProjectMembers.Where(m => m.ProjectId == projectId && m.UserId == userId);

        var member = await memberQuery.AsNoTracking().SingleOrDefaultAsync(ct);
        if (member is null) return null;

        if (await db.ProjectBans.AnyAsync(b => b.ProjectId == projectId && b.UserId == userId, ct))
            return null;

        var roles = await db.ProjectRoles
            .AsNoTracking()
            .Where(r => r.ProjectId == projectId)
            .OrderBy(r => r.Position)
            .ThenBy(r => r.RoleId)
            .ToListAsync(ct);

        var assignedIds = await db.ProjectMemberRoles
            .AsNoTracking()
            .Where(mr => mr.ProjectId == projectId && mr.UserId == userId)
            .Select(mr => mr.RoleId)
            .ToListAsync(ct);

        var assignedSet = assignedIds.ToHashSet();
        return BuildContext(member, roles, assignedSet);
    }

    public static async Task<Dictionary<int, ProjectAccessContext>> LoadAllContextsAsync(
        AppDbContext db,
        Guid userId,
        CancellationToken ct)
    {
        var members = await db.ProjectMembers
            .AsNoTracking()
            .Where(m => m.UserId == userId &&
                !db.ProjectBans.Any(b => b.ProjectId == m.ProjectId && b.UserId == userId))
            .ToListAsync(ct);

        if (members.Count == 0)
            return new Dictionary<int, ProjectAccessContext>();

        var projectIds = members.Select(m => m.ProjectId).Distinct().ToArray();

        var roles = await db.ProjectRoles
            .AsNoTracking()
            .Where(r => projectIds.Contains(r.ProjectId))
            .OrderBy(r => r.Position)
            .ThenBy(r => r.RoleId)
            .ToListAsync(ct);

        var assignedPairs = await db.ProjectMemberRoles
            .AsNoTracking()
            .Where(mr => projectIds.Contains(mr.ProjectId) && mr.UserId == userId)
            .Select(mr => new { mr.ProjectId, mr.RoleId })
            .ToListAsync(ct);

        var rolesByProject = roles.GroupBy(r => r.ProjectId).ToDictionary(g => g.Key, g => g.ToList());
        var assignedByProject = assignedPairs
            .GroupBy(x => x.ProjectId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.RoleId).ToHashSet());

        var result = new Dictionary<int, ProjectAccessContext>(members.Count);
        foreach (var member in members)
        {
            var projRoles = rolesByProject.GetValueOrDefault(member.ProjectId) ?? [];
            var assignedSet = assignedByProject.GetValueOrDefault(member.ProjectId) ?? [];
            result[member.ProjectId] = BuildContext(member, projRoles, assignedSet);
        }

        return result;
    }

    private static ProjectAccessContext BuildContext(
        ProjectMember member,
        List<ProjectRole> roles,
        HashSet<int> assignedSet)
    {
        var rolesById = roles.ToDictionary(r => r.RoleId);
        var defaultRole = roles.FirstOrDefault(r => r.IsDefault);
        var defaultPos = defaultRole?.Position ?? int.MaxValue;
        var isOwner = member.Role == "owner";

        var perms = new HashSet<string>(StringComparer.Ordinal);
        var hasAssigned = roles.Any(r => !r.IsDefault && assignedSet.Contains(r.RoleId));
        foreach (var role in roles)
        {
            if (hasAssigned ? (role.IsDefault || !assignedSet.Contains(role.RoleId)) : !role.IsDefault)
                continue;
            foreach (var p in role.Permissions) perms.Add(p);
        }

        var isAll = isOwner || perms.Contains("ADMINISTRATOR");
        var topPosition = ComputeMemberTopPosition(isOwner, assignedSet, rolesById, defaultPos);
        var isTimedOut = member.TimeoutUntil is DateTime t && t > DateTime.UtcNow;

        return new ProjectAccessContext
        {
            Member = member,
            IsOwner = isOwner,
            Roles = roles,
            AssignedRoleIds = assignedSet,
            TopPosition = topPosition,
            IsAll = isAll,
            Permissions = perms,
            IsTimedOut = isTimedOut
        };
    }

    public static void AddAudit(
        AppDbContext db,
        int projectId,
        Guid? actorUserId,
        string action,
        string target,
        string icon)
    {
        var safeAction = action.Trim();
        var safeTarget = target.Trim();
        db.ProjectAuditLogs.Add(new ProjectAuditLog
        {
            ProjectId = projectId,
            ActorUserId = actorUserId,
            Action = safeAction.Length <= 120 ? safeAction : safeAction[..120],
            Target = safeTarget.Length <= 120 ? safeTarget : safeTarget[..120],
            Icon = string.IsNullOrWhiteSpace(icon) ? "clipboard" : (icon.Length <= 32 ? icon : icon[..32]),
            CreatedAt = DateTime.UtcNow
        });
    }

    public static async Task AssignDefaultMemberRoleAsync(
        AppDbContext db,
        int projectId,
        Guid targetUserId,
        CancellationToken ct)
    {
        // Chỉ gán vai trò Thành viên chuẩn không mang quyền quản trị viên.
        var memberRoleId = await db.ProjectRoles
            .AsNoTracking()
            .Where(r => r.ProjectId == projectId && !r.IsDefault && !r.IsManaged && r.Name == "Thành viên")
            .OrderBy(r => r.Position)
            .ThenBy(r => r.RoleId)
            .Select(r => new { r.RoleId, r.Permissions })
            .FirstOrDefaultAsync(ct);

        if (memberRoleId is null || memberRoleId.Permissions.Contains("ADMINISTRATOR", StringComparer.Ordinal))
            return;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public."ProjectMemberRoles" ("Project_Id", "User_Id", "Role_Id")
            VALUES ({projectId}, {targetUserId}, {memberRoleId.RoleId})
            ON CONFLICT ("Project_Id", "User_Id", "Role_Id") DO NOTHING
            """, ct);
    }

    public static Task AcquireMembershipLockAsync(AppDbContext db, int projectId, Guid userId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({projectId}, hashtext({userId.ToString()}))", ct);

    public static string SafeTargetName(string? username, Guid userId) =>
        !string.IsNullOrWhiteSpace(username) ? username : userId.ToString()[..8];
}
