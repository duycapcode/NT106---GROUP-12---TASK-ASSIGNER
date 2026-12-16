namespace TaskFlow.Api.Models;

public class TaskItem
{
    public int TaskId { get; set; }
    public int ProjectId { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Status { get; set; }
    public string Priority { get; set; } = "medium";
    public int Version { get; set; } = 1;
    public DateTime? StartDate { get; set; }
    public DateTime? DueDate { get; set; }
    public string? DueTime { get; set; }
    public string[] Labels { get; set; } = [];
    public int SortOrder { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public Guid? AssignedToUserId { get; set; }
    public Guid? ReviewerUserId { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public decimal? EstimatedHours { get; set; }    // giờ ước lượng (AI hoặc người nhập)
    public Project Project { get; set; } = default!;
    public AppUser? CreatedByUser { get; set; }
    public AppUser? AssignedToUser { get; set; }
    public AppUser? ReviewerUser { get; set; }
    public ICollection<TaskSubtask> Subtasks { get; set; } = new List<TaskSubtask>();
    public ICollection<TaskComment> Comments { get; set; } = new List<TaskComment>();
    public ICollection<TaskHistoryEntry> History { get; set; } = new List<TaskHistoryEntry>();
    public ICollection<TaskMessage> Messages { get; set; } = new List<TaskMessage>();
    public ICollection<TaskAiAnalysis> AiAnalyses { get; set; } = new List<TaskAiAnalysis>();
}

public class TaskSubtask
{
    public int SubtaskId { get; set; }
    public int TaskId { get; set; }
    public string Title { get; set; } = default!;
    public bool IsDone { get; set; }
    public Guid? AssigneeUserId { get; set; }
    public int Position { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public TaskItem Task { get; set; } = default!;
    public AppUser? AssigneeUser { get; set; }
}

public class TaskComment
{
    public int CommentId { get; set; }
    public int TaskId { get; set; }
    public Guid AuthorUserId { get; set; }
    public string Content { get; set; } = default!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public TaskItem Task { get; set; } = default!;
    public AppUser AuthorUser { get; set; } = default!;
}

public class TaskHistoryEntry
{
    public int HistoryId { get; set; }
    public int TaskId { get; set; }
    public Guid ActorUserId { get; set; }
    public required string Kind { get; set; }
    public string? OldStatus { get; set; }
    public required string NewStatus { get; set; }
    public string? Value { get; set; }
    public required int Version { get; set; }
    public DateTime CreatedAt { get; set; }

    public TaskItem Task { get; set; } = default!;
}