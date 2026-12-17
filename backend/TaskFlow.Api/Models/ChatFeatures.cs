namespace TaskFlow.Api.Models;

public class ProjectMessageReaction
{
    public int MessageId { get; set; }
    public Guid UserId { get; set; }
    public string Emoji { get; set; } = default!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ProjectMessage Message { get; set; } = default!;
    public AppUser User { get; set; } = default!;
}

public class ProjectMessageAttachment
{
    public int AttachmentId { get; set; }
    public int MessageId { get; set; }
    public string FileName { get; set; } = default!;
    public string ContentType { get; set; } = "application/octet-stream";
    public long Size { get; set; }
    public string Kind { get; set; } = "file";
    public string StoragePath { get; set; } = default!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ProjectMessage Message { get; set; } = default!;
}

public class ChannelReadState
{
    public Guid UserId { get; set; }
    public int ChannelId { get; set; }
    public int ProjectId { get; set; }
    public DateTime LastReadAt { get; set; } = DateTime.UtcNow;

    public AppUser User { get; set; } = default!;
    public ProjectChannel Channel { get; set; } = default!;
    public Project Project { get; set; } = default!;
}
