namespace TaskFlow.Api.Models;

public class ChannelCategory
{
    public int CategoryId { get; set; }
    public int ProjectId { get; set; }
    public string Name { get; set; } = default!;
    public int Position { get; set; }

    public Project Project { get; set; } = default!;
    public ICollection<ProjectChannel> Channels { get; set; } = new List<ProjectChannel>();
}

public class ProjectRole
{
    public int RoleId { get; set; }
    public int ProjectId { get; set; }
    public string Name { get; set; } = default!;
    public string Color { get; set; } = "#94a4bf";
    public string[] Permissions { get; set; } = [];
    public bool Hoist { get; set; }
    public bool Mentionable { get; set; } = true;
    public bool IsDefault { get; set; }
    public bool IsManaged { get; set; }
    public int Position { get; set; }

    public Project Project { get; set; } = default!;
    public ICollection<ProjectMemberRole> MemberRoles { get; set; } = new List<ProjectMemberRole>();
    public ICollection<ChannelAllowedRole> ChannelAllowedRoles { get; set; } = new List<ChannelAllowedRole>();
}

public class ProjectMemberRole
{
    public int ProjectId { get; set; }
    public Guid UserId { get; set; }
    public int RoleId { get; set; }

    public ProjectMember Member { get; set; } = default!;
    public ProjectRole Role { get; set; } = default!;
}

public class ChannelAllowedRole
{
    public int ChannelId { get; set; }
    public int RoleId { get; set; }

    public ProjectChannel Channel { get; set; } = default!;
    public ProjectRole Role { get; set; } = default!;
}

public class ProjectAuditLog
{
    public int AuditId { get; set; }
    public int ProjectId { get; set; }
    public Guid? ActorUserId { get; set; }
    public string Action { get; set; } = default!;
    public string Target { get; set; } = default!;
    public string Icon { get; set; } = "clipboard";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Project Project { get; set; } = default!;
    public AppUser? ActorUser { get; set; }
}
