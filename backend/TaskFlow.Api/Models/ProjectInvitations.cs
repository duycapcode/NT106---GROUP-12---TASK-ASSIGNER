namespace TaskFlow.Api.Models;

public class ProjectInvite
{
    public int InviteId { get; set; }
    public int ProjectId { get; set; }
    public Guid Code { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public int? MaxUses { get; set; }
    public int Uses { get; set; }
}

public class ProjectBan
{
    public int ProjectId { get; set; }
    public Guid UserId { get; set; }
    public Guid? BannedBy { get; set; }
    public DateTime BannedAt { get; set; }
    public string Reason { get; set; } = "";
}