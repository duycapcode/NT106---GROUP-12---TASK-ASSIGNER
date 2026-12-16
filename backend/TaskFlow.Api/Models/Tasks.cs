namespace TaskFlow.Api.Models;

public class TaskItem
{
    public int TaskId { get; set; }                 
    public int ProjectId { get; set; }               
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Status { get; set; }
    public int Version { get; set; } = 1;
    public DateTime? StartDate { get; set; }
    public DateTime? DueDate { get; set; }
    public Guid? CreatedByUserId { get; set; }      
    public Guid? AssignedToUserId { get; set; }     
    public DateTime? CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public Project Project { get; set; } = default!;
    public AppUser? CreatedByUser { get; set; }
    public AppUser? AssignedToUser { get; set; }
    public ICollection<TaskMessage> Messages { get; set; } = new List<TaskMessage>();
    
}
public class TaskHistoryEntry
{
    public int HistoryId { get; set; }
    public int TaskId { get; set; }
    public Guid ActorUserId { get; set; }
    public required string Kind { get; set; }
    public string? OldStatus { get; set; }
    public required string NewStatus { get; set; }
    public required int Version { get; set; }
    public DateTime CreatedAt { get; set; }

    public TaskItem Task { get; set; } = default!;
}