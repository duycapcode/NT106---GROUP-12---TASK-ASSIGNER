namespace TaskFlow.Api.Models;

public class CalendarEvent
{
    public int EventId { get; set; }
    public string Title { get; set; } = default!;
    public DateTime StartAt { get; set; }
    public DateTime EndAt { get; set; }
    public string Timezone { get; set; } = "Asia/Ho_Chi_Minh";
    public string Color { get; set; } = "#7060fa";
    public string Description { get; set; } = "";
    public string Location { get; set; } = "";
    public Guid CreatedByUserId { get; set; }
    public int? ProjectId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public AppUser CreatedByUser { get; set; } = default!;
    public Project? Project { get; set; }
    public ICollection<CalendarEventMember> Members { get; set; } = new List<CalendarEventMember>();
}

public class CalendarEventMember
{
    public int EventId { get; set; }
    public Guid UserId { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;

    public CalendarEvent Event { get; set; } = default!;
    public AppUser User { get; set; } = default!;
}
