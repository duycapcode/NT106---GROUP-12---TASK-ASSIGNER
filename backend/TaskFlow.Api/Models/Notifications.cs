namespace TaskFlow.Api.Models;


public class Notification
{
    public int NotiId { get; set; }
    public Guid? UserReceiveId { get; set; }
    public string Kind { get; set; } = "task";
    public string? Title { get; set; }
    public string? Content { get; set; }
    public bool IsRead { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }
    public int? TaskId { get; set; }
    public int? ProjectId { get; set; }
    public int? ChannelId { get; set; }
    public int? MessageId { get; set; }
    public int? EventId { get; set; }
    public Guid? ActorUserId { get; set; }
    public string? DedupeKey { get; set; }

    public TaskItem? Task { get; set; }
    public Project? Project { get; set; }
    public ProjectChannel? Channel { get; set; }
    public ProjectMessage? Message { get; set; }
    public CalendarEvent? Event { get; set; }
    public AppUser? ActorUser { get; set; }
    public AppUser? UserReceive { get; set; }
}
