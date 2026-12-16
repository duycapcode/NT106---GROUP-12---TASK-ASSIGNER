namespace TaskFlow.Api.Models;

public class Project
{
    public int ProjectId { get; set; }           
    public string ProjectName { get; set; } = default!;
    public string? Description { get; set; }
    public string? Status { get; set; }
    public DateTime StartDate { get; set; }      
    public DateTime? DueDate { get; set; }
    public string Color { get; set; } = "#7060fa";
    public bool IsPublic { get; set; }
    public ICollection<ProjectChannel> Channels { get; set; } = new List<ProjectChannel>();
    public DateTime? CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    public ICollection<ProjectMember> Members { get; set; } = new List<ProjectMember>();
    public ICollection<TaskItem> Tasks { get; set; } = new List<TaskItem>();
    public ICollection<ProjectMessage> Messages { get; set; } = new List<ProjectMessage>();
    public ICollection<TaskMessage> TaskMessages { get; set; } = new List<TaskMessage>();
}