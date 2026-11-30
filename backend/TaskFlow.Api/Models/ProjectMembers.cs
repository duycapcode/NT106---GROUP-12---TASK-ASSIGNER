namespace TaskFlow.Api.Models
{
    public class ProjectMembers
    {
        public int Project_Id { get; set; }
        public Guid User_Id { get; set; }
        public string Role { get; set; }
    }
}