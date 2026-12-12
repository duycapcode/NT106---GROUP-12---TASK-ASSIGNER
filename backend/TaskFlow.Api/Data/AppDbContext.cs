using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Data
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }
      
        public DbSet<Users> Users => Set<Users>();
        public DbSet<Project> Projects => Set<Project>();
        public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
        public DbSet<TaskItem> Tasks => Set<TaskItem>();
        public DbSet<Notification> Notifications => Set<Notification>();
        public DbSet<ProjectMessage> ProjectMessages => Set<ProjectMessage>();
        public DbSet<TaskMessage> TaskMessages => Set<TaskMessage>();
        public DbSet<FileItem> Files => Set<FileItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Users>(entity =>
            {
                entity.ToTable("Users");
                entity.HasKey(x => x.Users_Id);
                entity.Property(x => x.Users_Id).HasColumnName("Users_Id");
                entity.Property(x => x.Username).HasColumnName("Username").IsRequired();
                entity.Property(x => x.Email).HasColumnName("Email").IsUnique();
                entity.Property(x => x.AvataPath).HasColumnName("AvataPath");
            });

            modelBuilder.Entity<Projects>(entity =>
            {
                entity.ToTable("Projects");
                entity.HasKey(x => x.Project_Id);
                entity.Property(x => x.Project_Id).HasColumnName("Project_Id");
                entity.Property(x => x.ProjectName).HasColumnName("ProjectName").IsRequired();
                entity.Property(x => x.Description).HasColumnName("Description");
                entity.Property(x => x.Status).HasColumnName("Status");
                entity.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasDefaultValueSql("NOW()");
                entity.Property(x => x.FinishedAt).HasColumnName("FinishedAt");
                entity.Property(x => x.StartDate).HasColumnName("StartDate").IsRequired();
                entity.Property(x => x.DueDate).HasColumnName("DueDate").IsRequired();
            });

            modelBuilder.Entity<ProjectMembers>(entity =>
            {
                entity.ToTable("ProjectMembers");
                entity.HasKey(x => new { x.UserId, x.ProjectId });
                entity.Property(x => x.UserId).HasColumnName("User_Id");
                entity.Property(x => x.ProjectId).HasColumnName("Project_Id");
                entity.Property(x => x.Role).HasColumnName("Role").HasDefaultValue("member");
                entity.HasOne(x => x.User).WithMany(u => u.ProjectMembers).HasForeignKey(x => x.UserId);
                entity.HasOne(x => x.Project).WithMany(p => p.Members).HasForeignKey(x => x.ProjectId);
            });

            modelBuilder.Entity<TaskItem>(entity =>
            {
                entity.ToTable("Tasks");
                entity.HasKey(x => x.TaskId);
                entity.Property(x => x.TaskId).HasColumnName("Task_Id").UseIdentityAlwaysColumn();
                entity.Property(x => x.ProjectId).HasColumnName("Project_Id");
                entity.Property(x => x.Title).HasColumnName("Title");
                entity.Property(x => x.Description).HasColumnName("Description");
                entity.Property(x => x.Status).HasColumnName("Status");
                entity.Property(x => x.StartDate).HasColumnName("StartDate");
                entity.Property(x => x.DueDate).HasColumnName("DueDate");
                entity.Property(x => x.CreatedByUserId).HasColumnName("CreatedByUser");
                entity.Property(x => x.AssignedToUserId).HasColumnName("AssignedToUser");
                entity.Property(x => x.CreatedAt).HasColumnName("CreatedAt");
                entity.Property(x => x.FinishedAt).HasColumnName("FinishedAt");
                entity.HasOne(x => x.Project).WithMany(p => p.Tasks).HasForeignKey(x => x.ProjectId);
                entity.HasOne(x => x.CreatedByUser).WithMany(u => u.CreatedTasks).HasForeignKey(x => x.CreatedByUserId);
                entity.HasOne(x => x.AssignedToUser).WithMany(u => u.AssignedTasks).HasForeignKey(x => x.AssignedToUserId);
            });

            modelBuilder.Entity<Notification>(entity =>
            {
                entity.ToTable("Notifications");
                entity.HasKey(x => x.NotiId);
                entity.Property(x => x.NotiId).HasColumnName("Noti_Id").UseIdentityAlwaysColumn();
                entity.Property(x => x.UserReceiveId).HasColumnName("UserReceive");
                entity.Property(x => x.Title).HasColumnName("Title");
                entity.Property(x => x.Content).HasColumnName("Content");
                entity.Property(x => x.CreatedAt).HasColumnName("CreatedAt");
                entity.HasOne(x => x.UserReceive).WithMany(u => u.Notifications).HasForeignKey(x => x.UserReceiveId);
            });

            modelBuilder.Entity<TaskMessage>(entity =>
            {
                entity.ToTable("Task_Messages");
                entity.HasKey(x => x.TaskMessageId);
                entity.Property(x => x.TaskMessageId).HasColumnName("TaskMessage_Id").UseIdentityAlwaysColumn();
                entity.Property(x => x.ProjectId).HasColumnName("Project_Id");
                entity.Property(x => x.TaskId).HasColumnName("Task_Id");
                entity.Property(x => x.Content).HasColumnName("Content");
                entity.Property(x => x.SendAt).HasColumnName("SendAt");
                entity.Property(x => x.SentByUserId).HasColumnName("SendedByUser");
                entity.HasOne(x => x.Project).WithMany(p => p.TaskMessages).HasForeignKey(x => x.ProjectId);
                entity.HasOne(x => x.Task).WithMany(t => t.Messages).HasForeignKey(x => x.TaskId);
                entity.HasOne(x => x.SentByUser).WithMany(u => u.TaskMessages).HasForeignKey(x => x.SentByUserId);
            });

            modelBuilder.Entity<FileItem>(entity =>
            {
                entity.ToTable("File");
                entity.HasKey(x => x.FileId);
                entity.Property(x => x.FileId).HasColumnName("File_Id").UseIdentityAlwaysColumn();
                entity.Property(x => x.FileName).HasColumnName("FileName");
                entity.Property(x => x.FilePath).HasColumnName("FilePath");
            });

            modelBuilder.Entity<ProjectMessage>(entity =>
            {
                entity.ToTable("Project_Messages");
                entity.HasKey(x => x.MessageId);
                entity.Property(x => x.MessageId).HasColumnName("Message_Id").UseIdentityAlwaysColumn();
                entity.Property(x => x.Content).HasColumnName("Content");
                entity.Property(x => x.SendAt).HasColumnName("SendAt");
                entity.Property(x => x.ProjectId).HasColumnName("Project_Id");
                entity.Property(x => x.SentByUserId).HasColumnName("SendedByUser");
                entity.HasOne(x => x.Project).WithMany(p => p.Messages).HasForeignKey(x => x.ProjectId);
                entity.HasOne(x => x.SentByUser).WithMany(u => u.ProjectMessages).HasForeignKey(x => x.SentByUserId);
            });
        }
    }
}
                