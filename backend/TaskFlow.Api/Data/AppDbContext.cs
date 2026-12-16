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
    public DbSet<TaskHistoryEntry> TaskHistory => Set<TaskHistoryEntry>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<ProjectMessage> ProjectMessages => Set<ProjectMessage>();
    public DbSet<TaskMessage> TaskMessages => Set<TaskMessage>();
    public DbSet<FileItem> Files => Set<FileItem>();
    public DbSet<ProjectChannel> Channels => Set<ProjectChannel>();
    public DbSet<ChannelCategory> ChannelCategories => Set<ChannelCategory>();
    public DbSet<ProjectRole> ProjectRoles => Set<ProjectRole>();
    public DbSet<ProjectMemberRole> ProjectMemberRoles => Set<ProjectMemberRole>();
    public DbSet<ChannelAllowedRole> ChannelAllowedRoles => Set<ChannelAllowedRole>();
    public DbSet<ProjectAuditLog> ProjectAuditLogs => Set<ProjectAuditLog>();
    public DbSet<ProjectInvite> ProjectInvites => Set<ProjectInvite>();
    public DbSet<ProjectBan> ProjectBans => Set<ProjectBan>();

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
            e.Property(x => x.Color).HasMaxLength(7);
            e.Property(x => x.IsPublic).HasColumnName("IsPublic").HasDefaultValue(false);
            e.Property(x => x.AutomodEnabled).HasColumnName("AutomodEnabled").HasDefaultValue(false);
            e.Property(x => x.AutomodBlockLinks).HasColumnName("AutomodBlockLinks").HasDefaultValue(false);
            e.Property(x => x.AutomodMaxMentions).HasColumnName("AutomodMaxMentions").HasDefaultValue(5);
            e.Property(x => x.AutomodBlockedWords).HasColumnName("AutomodBlockedWords")
                .HasColumnType("text[]")
                .HasDefaultValueSql("'{}'::text[]");
            e.HasIndex(x => x.ProjectId)
                .HasDatabaseName("Projects_Public_Project_Id_idx")
                .HasFilter("\"IsPublic\" = true");
            e.Property(x => x.Description).HasColumnName("Description");
            e.Property(x => x.Status).HasColumnName("Status");
            e.Property(x => x.StartDate).HasColumnName("StartDate");
            e.Property(x => x.DueDate).HasColumnName("DueDate");
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasDefaultValueSql("now()");
            e.Property(x => x.FinishedAt).HasColumnName("FinishedAt");
        });
        b.Entity<ChannelCategory>(e =>
        {
            e.ToTable("ChannelCategories", "public");
            e.HasKey(c => c.CategoryId);
            e.Property(c => c.CategoryId).HasColumnName("Category_Id").UseIdentityByDefaultColumn();
            e.Property(c => c.ProjectId).HasColumnName("Project_Id");
            e.Property(c => c.Name).HasColumnName("Name").HasMaxLength(30);
            e.Property(c => c.Position).HasColumnName("Position").HasDefaultValue(0);
            e.HasIndex(c => new { c.ProjectId, c.Position, c.CategoryId })
                .HasDatabaseName("ChannelCategories_Project_Position_idx");
            e.HasOne(c => c.Project).WithMany(p => p.Categories)
                .HasForeignKey(c => c.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<ProjectChannel>(e =>
        {
            e.ToTable("Channels", "public");
            e.HasKey(c => c.ChannelId);
            e.Property(c => c.ChannelId).HasColumnName("Channel_Id").ValueGeneratedOnAdd();
            e.Property(c => c.ProjectId).HasColumnName("Project_Id");
            e.Property(c => c.CategoryId).HasColumnName("Category_Id");
            e.Property(c => c.Name).HasMaxLength(40);
            e.Property(c => c.Type).HasMaxLength(20);
            e.Property(c => c.Topic).HasColumnName("Topic").HasMaxLength(120).HasDefaultValue("");
            e.Property(c => c.IsPrivate).HasColumnName("IsPrivate").HasDefaultValue(false);
            e.Property(c => c.AiAccess).HasColumnName("AiAccess").HasDefaultValue(false);
            e.Property(c => c.Position).HasColumnName("Position").HasDefaultValue(0);
            e.HasIndex(c => c.CategoryId).HasDatabaseName("Channels_Category_Id_idx");
            e.HasIndex(c => new { c.ProjectId, c.Name }).IsUnique();
            e.HasOne(c => c.Project).WithMany(p => p.Channels)
                .HasForeignKey(c => c.ProjectId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(c => c.Category).WithMany(cat => cat.Channels)
                .HasForeignKey(c => c.CategoryId).OnDelete(DeleteBehavior.SetNull);
        });
        b.Entity<ProjectRole>(e =>
        {
            e.ToTable("ProjectRoles", "public");
            e.HasKey(r => r.RoleId);
            e.Property(r => r.RoleId).HasColumnName("Role_Id").UseIdentityByDefaultColumn();
            e.Property(r => r.ProjectId).HasColumnName("Project_Id");
            e.Property(r => r.Name).HasColumnName("Name").HasMaxLength(32);
            e.Property(r => r.Color).HasColumnName("Color").HasMaxLength(7).HasDefaultValue("#94a4bf");
            e.Property(r => r.Permissions).HasColumnName("Permissions")
                .HasColumnType("text[]")
                .HasDefaultValueSql("'{}'::text[]");
            e.Property(r => r.Hoist).HasColumnName("Hoist").HasDefaultValue(false);
            e.Property(r => r.Mentionable).HasColumnName("Mentionable").HasDefaultValue(true);
            e.Property(r => r.IsDefault).HasColumnName("IsDefault").HasDefaultValue(false);
            e.Property(r => r.IsManaged).HasColumnName("IsManaged").HasDefaultValue(false);
            e.Property(r => r.Position).HasColumnName("Position").HasDefaultValue(0);
            e.HasIndex(r => r.ProjectId)
                .IsUnique()
                .HasDatabaseName("ProjectRoles_Default_Project_Id_key")
                .HasFilter("\"IsDefault\" = true");
            e.HasIndex(r => new { r.ProjectId, r.Position, r.RoleId })
                .HasDatabaseName("ProjectRoles_Project_Position_idx");
            e.HasOne(r => r.Project).WithMany(p => p.Roles)
                .HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<ProjectMemberRole>(e =>
        {
            e.ToTable("ProjectMemberRoles", "public");
            e.HasKey(x => new { x.ProjectId, x.UserId, x.RoleId });
            e.Property(x => x.ProjectId).HasColumnName("Project_Id");
            e.Property(x => x.UserId).HasColumnName("User_Id");
            e.Property(x => x.RoleId).HasColumnName("Role_Id");
            e.HasIndex(x => x.RoleId).HasDatabaseName("ProjectMemberRoles_Role_Id_idx");
            e.HasOne(x => x.Member).WithMany(m => m.MemberRoles)
                .HasForeignKey(x => new { x.UserId, x.ProjectId }).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Role).WithMany(r => r.MemberRoles)
                .HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<ChannelAllowedRole>(e =>
        {
            e.ToTable("ChannelAllowedRoles", "public");
            e.HasKey(x => new { x.ChannelId, x.RoleId });
            e.Property(x => x.ChannelId).HasColumnName("Channel_Id");
            e.Property(x => x.RoleId).HasColumnName("Role_Id");
            e.HasIndex(x => x.RoleId).HasDatabaseName("ChannelAllowedRoles_Role_Id_idx");
            e.HasOne(x => x.Channel).WithMany(c => c.AllowedRoles)
                .HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Role).WithMany(r => r.ChannelAllowedRoles)
                .HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<ProjectAuditLog>(e =>
        {
            e.ToTable("ProjectAuditLogs", "public");
            e.HasKey(a => a.AuditId);
            e.Property(a => a.AuditId).HasColumnName("Audit_Id").UseIdentityByDefaultColumn();
            e.Property(a => a.ProjectId).HasColumnName("Project_Id");
            e.Property(a => a.ActorUserId).HasColumnName("ActorUser");
            e.Property(a => a.Action).HasColumnName("Action").HasMaxLength(120);
            e.Property(a => a.Target).HasColumnName("Target").HasMaxLength(120);
            e.Property(a => a.Icon).HasColumnName("Icon").HasMaxLength(32).HasDefaultValue("clipboard");
            e.Property(a => a.CreatedAt).HasColumnName("CreatedAt").HasDefaultValueSql("now()");
            e.HasIndex(a => new { a.ProjectId, a.AuditId })
                .HasDatabaseName("ProjectAuditLogs_Project_Audit_Id_idx");
            e.HasOne(a => a.Project).WithMany(p => p.AuditLogs)
                .HasForeignKey(a => a.ProjectId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(a => a.ActorUser).WithMany()
                .HasForeignKey(a => a.ActorUserId).OnDelete(DeleteBehavior.SetNull);
        });
                b.Entity<ProjectInvite>(e =>
        {
            e.ToTable("ProjectInvites", "public");
            e.HasKey(i => i.InviteId);
            e.Property(i => i.InviteId).HasColumnName("Invite_Id").UseIdentityAlwaysColumn();
            e.Property(i => i.ProjectId).HasColumnName("Project_Id");
            e.Property(i => i.Code).HasDefaultValueSql("gen_random_uuid()");
            e.Property(i => i.CreatedAt).HasDefaultValueSql("now()");
            e.Property(i => i.Uses).HasDefaultValue(0);
            e.HasIndex(i => i.Code).IsUnique().HasDatabaseName("ProjectInvites_Code_key");
            e.HasIndex(i => i.ProjectId).HasDatabaseName("ProjectInvites_Project_Id_idx");
            e.HasOne<Project>().WithMany().HasForeignKey(i => i.ProjectId);
            e.HasOne<AppUser>().WithMany().HasForeignKey(i => i.CreatedBy)
                .OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<ProjectBan>(e =>
        {
            e.ToTable("ProjectBans", "public");
            e.HasKey(x => new { x.ProjectId, x.UserId });
            e.Property(x => x.ProjectId).HasColumnName("Project_Id");
            e.Property(x => x.UserId).HasColumnName("User_Id");
            e.Property(x => x.BannedAt).HasDefaultValueSql("now()");
            e.Property(x => x.Reason).HasDefaultValue("");
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.BannedBy)
                .OnDelete(DeleteBehavior.SetNull);
        });
        b.Entity<ProjectMember>(e =>
        {
            e.ToTable("ProjectMembers", "public");
            e.HasKey(x => new { x.UserId, x.ProjectId });
            e.Property(x => x.UserId).HasColumnName("User_Id");
            e.Property(x => x.ProjectId).HasColumnName("Project_Id");
            e.Property(x => x.Role).HasColumnName("Role").HasDefaultValueSql("'member'");
            e.Property(x => x.JoinedAt).HasColumnName("JoinedAt").HasDefaultValueSql("now()");
            e.Property(x => x.JoinedVia).HasColumnName("JoinedVia").HasMaxLength(20).HasDefaultValue("added");
            e.Property(x => x.Nickname).HasColumnName("Nickname").HasMaxLength(32);
            e.Property(x => x.TimeoutUntil).HasColumnName("TimeoutUntil");
            e.HasOne(x => x.User).WithMany(u => u.ProjectMembers).HasForeignKey(x => x.UserId);
            e.HasOne(x => x.Project).WithMany(p => p.Members).HasForeignKey(x => x.ProjectId);
        });

        b.Entity<TaskItem>(e =>
        {
            e.ToTable("Tasks", "public", t =>
                t.HasCheckConstraint("Tasks_Version_check", "\"Version\" > 0"));
            e.HasKey(x => x.TaskId);
            e.Property(x => x.TaskId).HasColumnName("Task_Id").UseIdentityByDefaultColumn();
            e.Property(x => x.ProjectId).HasColumnName("Project_Id").ValueGeneratedNever();
            e.Property(x => x.Version).HasDefaultValue(1).IsConcurrencyToken();
            e.HasIndex(x => new { x.ProjectId, x.TaskId })
                .HasDatabaseName("Tasks_Project_Id_Task_Id_idx");
            e.Property(x => x.Title).HasColumnName("Title");
            e.Property(x => x.Description).HasColumnName("Description");
            e.Property(x => x.Status).HasColumnName("Status");
            e.Property(x => x.StartDate).HasColumnName("StartDate");
            e.Property(x => x.DueDate).HasColumnName("DueDate");
            e.Property(x => x.CreatedByUserId).HasColumnName("CreatedByUser");
            e.Property(x => x.AssignedToUserId).HasColumnName("AssignedToUser");
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt");
            e.Property(x => x.FinishedAt).HasColumnName("FinishedAt");

            e.HasOne(x => x.Project).WithMany(p => p.Tasks)
                .HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.CreatedByUser).WithMany(u => u.CreatedTasks).HasForeignKey(x => x.CreatedByUserId);
            e.HasOne(x => x.AssignedToUser).WithMany(u => u.AssignedTasks).HasForeignKey(x => x.AssignedToUserId);
        });
    
        b.Entity<TaskHistoryEntry>(e =>
        {
            e.ToTable("TaskHistory", "public", t =>
                t.HasCheckConstraint("TaskHistory_Version_check", "\"Version\" > 0"));
            e.HasKey(x => x.HistoryId);
            e.Property(x => x.HistoryId).HasColumnName("History_Id").UseIdentityByDefaultColumn();
            e.Property(x => x.TaskId).HasColumnName("Task_Id");
            e.Property(x => x.ActorUserId).HasColumnName("ActorUser");
            e.Property(x => x.Kind).HasMaxLength(32);
            e.Property(x => x.OldStatus).HasColumnType("character varying");
            e.Property(x => x.NewStatus).HasColumnType("character varying");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasAlternateKey(x => new { x.TaskId, x.Version })
                .HasName("TaskHistory_Task_Version_key");

            e.HasOne(x => x.Task).WithMany()
                .HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<AppUser>().WithMany()
                .HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.NoAction);
        });

        b.Entity<Notification>(e =>
        {
            e.ToTable("Notifications", "public");
            e.HasKey(x => x.NotiId);
            e.Property(x => x.NotiId).HasColumnName("Noti_Id").ValueGeneratedOnAdd();
            e.Property(x => x.UserReceiveId).HasColumnName("UserReceive");
            e.Property(x => x.TaskId).HasColumnName("Task_Id");
            e.HasOne(x => x.Task).WithMany()
                .HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.SetNull);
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
            e.Property(x => x.Content).HasColumnName("Content").HasMaxLength(2000);
            e.Property(x => x.SendAt).HasColumnName("SendAt").HasDefaultValueSql("now()").ValueGeneratedOnAdd();
            e.Property(x => x.ProjectId).HasColumnName("Project_Id");
            e.Property(x => x.ChannelId).HasColumnName("Channel_Id");
            e.Property(x => x.SentByUserId).HasColumnName("SendedByUser");
            e.Property(x => x.ClientRequestId).HasColumnName("ClientRequestId");

            e.HasIndex(x => new { x.ChannelId, x.SendAt, x.MessageId })
                .HasDatabaseName("Project_Messages_Channel_Id_SendAt_Message_Id_idx");
            e.HasIndex(x => new { x.ChannelId, x.SentByUserId, x.ClientRequestId })
                .IsUnique()
                .HasDatabaseName("Project_Messages_Dedup_idx")
                .HasFilter("\"ClientRequestId\" IS NOT NULL");

            e.HasOne(x => x.Project).WithMany(p => p.Messages).HasForeignKey(x => x.ProjectId);
            e.HasOne(x => x.Channel).WithMany(c => c.Messages).HasForeignKey(x => x.ChannelId);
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
