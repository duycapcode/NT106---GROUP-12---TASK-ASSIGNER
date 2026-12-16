namespace TaskFlow.Api.Models;


public class Notification
{
    public int NotiId { get; set; }                  
    public Guid? UserReceiveId { get; set; }        
    public string? Title { get; set; }
    public string? Content { get; set; }
    public DateTime? CreatedAt { get; set; }
    public int? TaskId { get; set; }
    public TaskItem? Task { get; set; }

    public AppUser? UserReceive { get; set; }
}
