namespace TaskFlow.Api.Models
{
    public class Task_Messages
    {
        public int Project_Id { get; set; }
        public int TaskMessage_Id { get; set; }
        public int Task_Id { get; set; }
        public string Content { get; set; }
        public Guid SendedByUser { get; set; }
        public DateTime SendAt { get; set; }
    }
}