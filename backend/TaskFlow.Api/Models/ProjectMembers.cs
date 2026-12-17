namespace TaskFlow.Api.Models;

public class ProjectMember
{
    public Guid UserId { get; set; }
    public int ProjectId { get; set; }
    public string? Role { get; set; }
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
    public string JoinedVia { get; set; } = "added";
    public string? Nickname { get; set; }
    public DateTime? TimeoutUntil { get; set; }
    public bool IsMuted { get; set; }

    public AppUser User { get; set; } = default!;
    public Project Project { get; set; } = default!;
    public ICollection<ProjectMemberRole> MemberRoles { get; set; } = new List<ProjectMemberRole>();
}