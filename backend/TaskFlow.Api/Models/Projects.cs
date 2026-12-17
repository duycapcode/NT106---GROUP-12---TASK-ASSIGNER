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
    public string? AvatarPath { get; set; }
    public bool IsPublic { get; set; }
    public bool AutomodEnabled { get; set; } = true;
    public bool AutomodBlockLinks { get; set; }
    public int AutomodMaxMentions { get; set; } = 5;
    public string[] AutomodBlockedWords { get; set; } = [];
    public ICollection<ProjectChannel> Channels { get; set; } = new List<ProjectChannel>();
    public ICollection<ChannelCategory> Categories { get; set; } = new List<ChannelCategory>();
    public ICollection<ProjectRole> Roles { get; set; } = new List<ProjectRole>();
    public ICollection<ProjectAuditLog> AuditLogs { get; set; } = new List<ProjectAuditLog>();
    public DateTime? CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    public ICollection<ProjectMember> Members { get; set; } = new List<ProjectMember>();
    public ICollection<TaskItem> Tasks { get; set; } = new List<TaskItem>();
    public ICollection<ProjectMessage> Messages { get; set; } = new List<ProjectMessage>();
    public ICollection<TaskMessage> TaskMessages { get; set; } = new List<TaskMessage>();
}