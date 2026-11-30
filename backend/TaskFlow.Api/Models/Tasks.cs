namespace TaskFlow.Api.Models
{
	public class Tasks
	{
		public int Task_Id { get; set; }
		public int Project_Id { get; set; }
		public string Title { get; set; }
		public string Description { get; set; }
		public string Status { get; set; }
		public DateTime StartDate { get; set; }
		public DateTime DueDate { get; set; }
		public DateTime CreatedAt { get; set; }
		public DateTime FinishedAt { get; set; }
		public Guid AssignedToUser { get; set; }
		public Guid CreatedByUser { get; set; }
	}
}