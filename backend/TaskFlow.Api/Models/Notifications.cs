namespace TaskFlow.Api.Models
{
    public class Notifications
    {
        public int Noti_Id { get; set; }
        public Guid UserReceive { get; set; }
        public string Title { get; set; }
        public string Content { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}