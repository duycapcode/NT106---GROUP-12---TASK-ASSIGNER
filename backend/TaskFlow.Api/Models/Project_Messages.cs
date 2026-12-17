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
    public int? ReplyToMessageId { get; set; }
    public int? ThreadParentId { get; set; }
    public bool IsPinned { get; set; }
    public DateTime? EditedAt { get; set; }
    public string? EmbedJson { get; set; }

    public Project Project { get; set; } = default!;
    public ProjectChannel Channel { get; set; } = default!;
    public AppUser SentByUser { get; set; } = default!;
    public ProjectMessage? ReplyToMessage { get; set; }
    public ProjectMessage? ThreadParent { get; set; }
    public ICollection<ProjectMessageReaction> Reactions { get; set; } = new List<ProjectMessageReaction>();
    public ICollection<ProjectMessageAttachment> Attachments { get; set; } = new List<ProjectMessageAttachment>();
}
