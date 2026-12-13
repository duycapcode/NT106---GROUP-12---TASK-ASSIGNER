namespace TaskFlow.Api.Models;


public class TaskMessage
{
    public int TaskMessageId { get; set; }           
    public int ProjectId { get; set; }              
    public int? TaskId { get; set; }         
    public string? Content { get; set; }
    public DateTime? SendAt { get; set; }
    public Guid? SentByUserId { get; set; }      
    public Project Project { get; set; } = default!;
    public TaskItem? Task { get; set; }
    public AppUser? SentByUser { get; set; }
}