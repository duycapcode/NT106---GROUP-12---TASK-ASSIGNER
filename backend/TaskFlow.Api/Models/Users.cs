namespace TaskFlow.Api.Models;

public class AppUser
{
    public Guid UserId { get; set; }         
    public string Username { get; set; } = default!;
    public string Email { get; set; } = default!;
    public string? AvataPath { get; set; }

    public ICollection<ProjectMember> ProjectMembers { get; set; } = new List<ProjectMember>();
    public ICollection<TaskItem> CreatedTasks { get; set; } = new List<TaskItem>();
    public ICollection<TaskItem> AssignedTasks { get; set; } = new List<TaskItem>();
    public ICollection<Notification> Notifications { get; set; } = new List<Notification>();
    public ICollection<ProjectMessage> ProjectMessages { get; set; } = new List<ProjectMessage>();
    public ICollection<TaskMessage> TaskMessages { get; set; } = new List<TaskMessage>();
}