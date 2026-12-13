using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<TaskItem> Tasks => Set<TaskItem>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<ProjectMessage> ProjectMessages => Set<ProjectMessage>();
    public DbSet<TaskMessage> TaskMessages => Set<TaskMessage>();
    public DbSet<FileItem> Files => Set<FileItem>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<AppUser>(e =>
        {
            e.ToTable("Users", "public");
            e.HasKey(x => x.UserId);
            e.Property(x => x.UserId).HasColumnName("User_Id");
            e.Property(x => x.Username).HasColumnName("Username");
            e.Property(x => x.Email).HasColumnName("Email");
            e.Property(x => x.AvataPath).HasColumnName("AvataPath");
        });

        b.Entity<Project>(e =>
        {
            e.ToTable("Projects", "public");
            e.HasKey(x => x.ProjectId);
            e.Property(x => x.ProjectId).HasColumnName("Project_Id").ValueGeneratedOnAdd();
            e.Property(x => x.ProjectName).HasColumnName("ProjectName");
            e.Property(x => x.Description).HasColumnName("Description");
            e.Property(x => x.Status).HasColumnName("Status");
            e.Property(x => x.StartDate).HasColumnName("StartDate");
            e.Property(x => x.DueDate).HasColumnName("DueDate");
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasDefaultValueSql("now()");
            e.Property(x => x.FinishedAt).HasColumnName("FinishedAt");
        });

        b.Entity<ProjectMember>(e =>
        {
            e.ToTable("ProjectMembers", "public");
            e.HasKey(x => new { x.UserId, x.ProjectId });
            e.Property(x => x.UserId).HasColumnName("User_Id");
            e.Property(x => x.ProjectId).HasColumnName("Project_Id");
            e.Property(x => x.Role).HasColumnName("Role").HasDefaultValueSql("'member'");
            e.HasOne(x => x.User).WithMany(u => u.ProjectMembers).HasForeignKey(x => x.UserId);
            e.HasOne(x => x.Project).WithMany(p => p.Members).HasForeignKey(x => x.ProjectId);
        });

        b.Entity<TaskItem>(e =>
        {
            e.ToTable("Tasks", "public");
            e.HasKey(x => x.TaskId);
            e.Property(x => x.TaskId).HasColumnName("Task_Id").ValueGeneratedOnAdd();
            e.Property(x => x.ProjectId).HasColumnName("Project_Id");
            e.Property(x => x.Title).HasColumnName("Title");
            e.Property(x => x.Description).HasColumnName("Description");
            e.Property(x => x.Status).HasColumnName("Status");
            e.Property(x => x.StartDate).HasColumnName("StartDate");
            e.Property(x => x.DueDate).HasColumnName("DueDate");
            e.Property(x => x.CreatedByUserId).HasColumnName("CreatedByUser");
            e.Property(x => x.AssignedToUserId).HasColumnName("AssignedToUser");
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt");
            e.Property(x => x.FinishedAt).HasColumnName("FinishedAt");

            e.HasOne(x => x.Project).WithMany(p => p.Tasks).HasForeignKey(x => x.ProjectId);
            e.HasOne(x => x.CreatedByUser).WithMany(u => u.CreatedTasks).HasForeignKey(x => x.CreatedByUserId);
            e.HasOne(x => x.AssignedToUser).WithMany(u => u.AssignedTasks).HasForeignKey(x => x.AssignedToUserId);
        });

        b.Entity<Notification>(e =>
        {
            e.ToTable("Notifications", "public");
            e.HasKey(x => x.NotiId);
            e.Property(x => x.NotiId).HasColumnName("Noti_Id").ValueGeneratedOnAdd();
            e.Property(x => x.UserReceiveId).HasColumnName("UserReceive");
            e.Property(x => x.Title).HasColumnName("Title");
            e.Property(x => x.Content).HasColumnName("Content");
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt");
            e.HasOne(x => x.UserReceive).WithMany(u => u.Notifications).HasForeignKey(x => x.UserReceiveId);
        });

        b.Entity<ProjectMessage>(e =>
        {
            e.ToTable("Project_Messages", "public");
            e.HasKey(x => x.MessageId);
            e.Property(x => x.MessageId).HasColumnName("Message_Id").ValueGeneratedOnAdd();
            e.Property(x => x.Content).HasColumnName("Content");
            e.Property(x => x.SendAt).HasColumnName("SendAt");
            e.Property(x => x.ProjectId).HasColumnName("Project_Id");
            e.Property(x => x.SentByUserId).HasColumnName("SendedByUser");
            e.HasOne(x => x.Project).WithMany(p => p.Messages).HasForeignKey(x => x.ProjectId);
            e.HasOne(x => x.SentByUser).WithMany(u => u.ProjectMessages).HasForeignKey(x => x.SentByUserId);
        });

        b.Entity<TaskMessage>(e =>
        {
            e.ToTable("Task_Messages", "public");
            e.HasKey(x => x.TaskMessageId);
            e.Property(x => x.TaskMessageId).HasColumnName("TaskMessage_Id").ValueGeneratedOnAdd();
            e.Property(x => x.ProjectId).HasColumnName("Project_Id");
            e.Property(x => x.TaskId).HasColumnName("Task_Id");
            e.Property(x => x.Content).HasColumnName("Content");
            e.Property(x => x.SendAt).HasColumnName("SendAt");
            e.Property(x => x.SentByUserId).HasColumnName("SendedByUser");
            e.HasOne(x => x.Project).WithMany(p => p.TaskMessages).HasForeignKey(x => x.ProjectId);
            e.HasOne(x => x.Task).WithMany(t => t.Messages).HasForeignKey(x => x.TaskId);
            e.HasOne(x => x.SentByUser).WithMany(u => u.TaskMessages).HasForeignKey(x => x.SentByUserId);
        });

        b.Entity<FileItem>(e =>
        {
            e.ToTable("File", "public");
            e.HasKey(x => x.FileId);
            e.Property(x => x.FileId).HasColumnName("File_Id").ValueGeneratedOnAdd();
            e.Property(x => x.FileName).HasColumnName("FileName");
            e.Property(x => x.FilePath).HasColumnName("FilePath");
        });
    }
}
