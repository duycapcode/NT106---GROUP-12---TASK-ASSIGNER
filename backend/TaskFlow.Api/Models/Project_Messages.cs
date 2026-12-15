namespace TaskFlow.Api.Models;

public class ProjectMessage
{
    public int MessageId { get; set; }
    public string Content { get; set; } = default!;
    public DateTime SendAt { get; set; }
    public int ProjectId { get; set; }
    public int ChannelId { get; set; }
    public Guid SentByUserId { get; set; }
    public Guid? ClientRequestId { get; set; }

    public Project Project { get; set; } = default!;
    public ProjectChannel Channel { get; set; } = default!;
    public AppUser SentByUser { get; set; } = default!;
}