namespace TaskFlow.Api.Models;

public class ProjectChannel
{
    public int ChannelId { get; set; }
    public int ProjectId { get; set; }
    public string Name { get; set; } = default!;
    public string Type { get; set; } = "text";
    public Project Project { get; set; } = default!;
    public ICollection<ProjectMessage> Messages { get; set; } = new List<ProjectMessage>();
}