namespace TaskFlow.Api.Models;

public class ProjectMessage
{
    public int MessageId { get; set; }        
    public string Content { get; set; } = default!;
    public DateTime? SendAt { get; set; }
    public int? ProjectId { get; set; }              
    public Guid? SentByUserId { get; set; }          
    public Project? Project { get; set; }
    public AppUser? SentByUser { get; set; }
}