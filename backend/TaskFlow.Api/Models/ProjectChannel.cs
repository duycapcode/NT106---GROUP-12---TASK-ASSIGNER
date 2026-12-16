namespace TaskFlow.Api.Models;

public class ProjectChannel
{
    public int ChannelId { get; set; }
    public int ProjectId { get; set; }
    public int? CategoryId { get; set; }
    public string Name { get; set; } = default!;
    public string Type { get; set; } = "text";
    public string Topic { get; set; } = "";
    public bool IsPrivate { get; set; }
    public bool AiAccess { get; set; }
    public int Position { get; set; }
    public Project Project { get; set; } = default!;
    public ChannelCategory? Category { get; set; }
    public ICollection<ProjectMessage> Messages { get; set; } = new List<ProjectMessage>();
    public ICollection<ChannelAllowedRole> AllowedRoles { get; set; } = new List<ChannelAllowedRole>();
}