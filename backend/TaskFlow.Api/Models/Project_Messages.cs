namespace TaskFlow.Api.Models
{
    public class Project_Messages
    {
        public int Message_Id { get; set; }
        public int Project_Id { get; set; }
        public string Content { get; set; }
        public DateTime SendAt { get; set; }
        public Guid SendedByUser { get; set; }
    }
}