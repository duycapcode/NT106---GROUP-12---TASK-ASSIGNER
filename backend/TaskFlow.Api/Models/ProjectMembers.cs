namespace TaskFlow.Api.Models;

public class ProjectMember
{
    public Guid UserId { get; set; }                 
    public int ProjectId { get; set; }              
    public string? Role { get; set; }            

    public AppUser User { get; set; } = default!;
    public Project Project { get; set; } = default!;
}