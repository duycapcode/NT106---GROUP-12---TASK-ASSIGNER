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
    public DbSet<TaskSubtask> TaskSubtasks => Set<TaskSubtask>();
    public DbSet<TaskComment> TaskComments => Set<TaskComment>();
    public DbSet<TaskHistoryEntry> TaskHistory => Set<TaskHistoryEntry>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<ProjectMessage> ProjectMessages => Set<ProjectMessage>();
    public DbSet<ProjectMessageReaction> ProjectMessageReactions => Set<ProjectMessageReaction>();
    public DbSet<ProjectMessageAttachment> ProjectMessageAttachments => Set<ProjectMessageAttachment>();
    public DbSet<ChannelReadState> ChannelReadStates => Set<ChannelReadState>();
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
    public DbSet<CalendarEvent> CalendarEvents => Set<CalendarEvent>();
    public DbSet<CalendarEventMember> CalendarEventMembers => Set<CalendarEventMember>();
    public DbSet<TaskAiAnalysis> TaskAiAnalyses => Set<TaskAiAnalysis>();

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
            e.Property(x => x.JobTitle).HasColumnName("JobTitle").HasMaxLength(80).HasDefaultValue("");
            e.Property(x => x.Theme).HasColumnName("Theme").HasMaxLength(16).HasDefaultValue("dark");
            e.Property(x => x.Accent).HasColumnName("Accent").HasMaxLength(7).HasDefaultValue("#7468f8");
            e.Property(x => x.NotifyTaskReminders).HasColumnName("NotifyTaskReminders").HasDefaultValue(true);
            e.Property(x => x.NotifyMentions).HasColumnName("NotifyMentions").HasDefaultValue(true);
            e.Property(x => x.UpdatedAt).HasColumnName("UpdatedAt").HasDefaultValueSql("now()");
        });

        b.Entity<Project>(e =>
        {
            e.ToTable("Projects", "public");
            e.HasKey(x => x.ProjectId);
            e.Property(x => x.ProjectId).HasColumnName("Project_Id").ValueGeneratedOnAdd();
            e.Property(x => x.ProjectName).HasColumnName("ProjectName");
            e.Property(x => x.Color).HasMaxLength(7);
            e.Property(x => x.AvatarPath).HasColumnName("AvatarPath");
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
            e.Property(x => x.IsMuted).HasColumnName("IsMuted").HasDefaultValue(false);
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
            e.Property(x => x.Priority).HasColumnName("Priority").HasMaxLength(16).HasDefaultValue("medium");
            e.Property(x => x.StartDate).HasColumnName("StartDate");
            e.Property(x => x.DueDate).HasColumnName("DueDate");
            e.Property(x => x.DueTime).HasColumnName("DueTime").HasMaxLength(5);
            e.Property(x => x.Labels).HasColumnName("Labels").HasColumnType("text[]");
            e.Property(x => x.SortOrder).HasColumnName("SortOrder").HasDefaultValue(0);
            e.Property(x => x.CreatedByUserId).HasColumnName("CreatedByUser");
            e.Property(x => x.AssignedToUserId).HasColumnName("AssignedToUser");
            e.Property(x => x.ReviewerUserId).HasColumnName("ReviewerUser");
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt");
            e.Property(x => x.FinishedAt).HasColumnName("FinishedAt");
            e.Property(x => x.EstimatedHours).HasColumnName("EstimatedHours");

            e.HasOne(x => x.Project).WithMany(p => p.Tasks)
                .HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.CreatedByUser).WithMany(u => u.CreatedTasks).HasForeignKey(x => x.CreatedByUserId);
            e.HasOne(x => x.AssignedToUser).WithMany(u => u.AssignedTasks).HasForeignKey(x => x.AssignedToUserId);
            e.HasOne(x => x.ReviewerUser).WithMany().HasForeignKey(x => x.ReviewerUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<TaskSubtask>(e =>
        {
            e.ToTable("TaskSubtasks", "public");
            e.HasKey(x => x.SubtaskId);
            e.Property(x => x.SubtaskId).HasColumnName("Subtask_Id").UseIdentityByDefaultColumn();
            e.Property(x => x.TaskId).HasColumnName("Task_Id");
            e.Property(x => x.Title).HasColumnName("Title").HasMaxLength(200);
            e.Property(x => x.IsDone).HasColumnName("IsDone").HasDefaultValue(false);
            e.Property(x => x.AssigneeUserId).HasColumnName("AssigneeUser");
            e.Property(x => x.Position).HasColumnName("Position").HasDefaultValue(0);
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasDefaultValueSql("now()");
            e.HasIndex(x => new { x.TaskId, x.Position, x.SubtaskId }).HasDatabaseName("TaskSubtasks_Task_Pos_idx");
            e.HasOne(x => x.Task).WithMany(t => t.Subtasks).HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.AssigneeUser).WithMany().HasForeignKey(x => x.AssigneeUserId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<TaskComment>(e =>
        {
            e.ToTable("TaskComments", "public");
            e.HasKey(x => x.CommentId);
            e.Property(x => x.CommentId).HasColumnName("Comment_Id").UseIdentityByDefaultColumn();
            e.Property(x => x.TaskId).HasColumnName("Task_Id");
            e.Property(x => x.AuthorUserId).HasColumnName("AuthorUser");
            e.Property(x => x.Content).HasColumnName("Content").HasMaxLength(2000);
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasDefaultValueSql("now()");
            e.HasIndex(x => new { x.TaskId, x.CreatedAt, x.CommentId }).HasDatabaseName("TaskComments_Task_Created_idx");
            e.HasOne(x => x.Task).WithMany(t => t.Comments).HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.AuthorUser).WithMany().HasForeignKey(x => x.AuthorUserId).OnDelete(DeleteBehavior.Cascade);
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
            e.Property(x => x.Value).HasColumnName("Value").HasColumnType("character varying");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => new { x.TaskId, x.CreatedAt, x.HistoryId }).HasDatabaseName("TaskHistory_Task_Created_idx");

            e.HasOne(x => x.Task).WithMany(t => t.History)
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
            e.Property(x => x.Kind).HasColumnName("Kind").HasMaxLength(32).HasDefaultValue("task");
            e.Property(x => x.IsRead).HasColumnName("IsRead").HasDefaultValue(false);
            e.Property(x => x.ReadAt).HasColumnName("ReadAt");
            e.Property(x => x.TaskId).HasColumnName("Task_Id");
            e.Property(x => x.ProjectId).HasColumnName("Project_Id");
            e.Property(x => x.ChannelId).HasColumnName("Channel_Id");
            e.Property(x => x.MessageId).HasColumnName("Message_Id");
            e.Property(x => x.EventId).HasColumnName("Event_Id");
            e.Property(x => x.ActorUserId).HasColumnName("ActorUser");
            e.Property(x => x.DedupeKey).HasColumnName("DedupeKey").HasMaxLength(120);
            e.Property(x => x.Title).HasColumnName("Title");
            e.Property(x => x.Content).HasColumnName("Content");
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt");

            e.HasIndex(x => new { x.UserReceiveId, x.IsRead, x.CreatedAt, x.NotiId })
                .HasDatabaseName("Notifications_User_Created_idx");
            e.HasIndex(x => new { x.UserReceiveId, x.DedupeKey })
                .IsUnique()
                .HasDatabaseName("Notifications_User_Dedupe_idx")
                .HasFilter("\"DedupeKey\" IS NOT NULL");

            e.HasOne(x => x.Task).WithMany()
                .HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Project).WithMany()
                .HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Channel).WithMany()
                .HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Message).WithMany()
                .HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Event).WithMany()
                .HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.ActorUser).WithMany()
                .HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.SetNull);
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
            e.Property(x => x.ReplyToMessageId).HasColumnName("ReplyToMessageId");
            e.Property(x => x.ThreadParentId).HasColumnName("ThreadParentId");
            e.Property(x => x.IsPinned).HasColumnName("IsPinned").HasDefaultValue(false);
            e.Property(x => x.EditedAt).HasColumnName("EditedAt");
            e.Property(x => x.EmbedJson).HasColumnName("EmbedJson").HasColumnType("text");

            e.HasIndex(x => new { x.ChannelId, x.SendAt, x.MessageId })
                .HasDatabaseName("Project_Messages_Channel_Id_SendAt_Message_Id_idx");
            e.HasIndex(x => new { x.ChannelId, x.SentByUserId, x.ClientRequestId })
                .IsUnique()
                .HasDatabaseName("Project_Messages_Dedup_idx")
                .HasFilter("\"ClientRequestId\" IS NOT NULL");
            e.HasIndex(x => new { x.ThreadParentId, x.SendAt, x.MessageId })
                .HasDatabaseName("Project_Messages_ThreadParent_idx")
                .HasFilter("\"ThreadParentId\" IS NOT NULL");
            e.HasIndex(x => new { x.ChannelId, x.MessageId })
                .HasDatabaseName("Project_Messages_Pinned_idx")
                .HasFilter("\"IsPinned\" = true");

            e.HasOne(x => x.Project).WithMany(p => p.Messages).HasForeignKey(x => x.ProjectId);
            e.HasOne(x => x.Channel).WithMany(c => c.Messages).HasForeignKey(x => x.ChannelId);
            e.HasOne(x => x.SentByUser).WithMany(u => u.ProjectMessages).HasForeignKey(x => x.SentByUserId);
            e.HasOne(x => x.ReplyToMessage).WithMany()
                .HasForeignKey(x => x.ReplyToMessageId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.ThreadParent).WithMany()
                .HasForeignKey(x => x.ThreadParentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ProjectMessageReaction>(e =>
        {
            e.ToTable("ProjectMessageReactions", "public");
            e.HasKey(x => new { x.MessageId, x.UserId, x.Emoji });
            e.Property(x => x.MessageId).HasColumnName("Message_Id");
            e.Property(x => x.UserId).HasColumnName("User_Id");
            e.Property(x => x.Emoji).HasColumnName("Emoji").HasMaxLength(16);
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasDefaultValueSql("now()");
            e.HasIndex(x => x.UserId).HasDatabaseName("ProjectMessageReactions_User_idx");
            e.HasOne(x => x.Message).WithMany(m => m.Reactions)
                .HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany()
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ProjectMessageAttachment>(e =>
        {
            e.ToTable("ProjectMessageAttachments", "public");
            e.HasKey(x => x.AttachmentId);
            e.Property(x => x.AttachmentId).HasColumnName("Attachment_Id").UseIdentityByDefaultColumn();
            e.Property(x => x.MessageId).HasColumnName("Message_Id");
            e.Property(x => x.FileName).HasColumnName("FileName").HasMaxLength(255);
            e.Property(x => x.ContentType).HasColumnName("ContentType").HasMaxLength(120)
                .HasDefaultValue("application/octet-stream");
            e.Property(x => x.Size).HasColumnName("Size");
            e.Property(x => x.Kind).HasColumnName("Kind").HasMaxLength(16);
            e.Property(x => x.StoragePath).HasColumnName("StoragePath").HasMaxLength(500);
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasDefaultValueSql("now()");
            e.HasIndex(x => x.MessageId).HasDatabaseName("ProjectMessageAttachments_Message_Id_idx");
            e.HasOne(x => x.Message).WithMany(m => m.Attachments)
                .HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ChannelReadState>(e =>
        {
            e.ToTable("ChannelReadStates", "public");
            e.HasKey(x => new { x.UserId, x.ChannelId });
            e.Property(x => x.UserId).HasColumnName("User_Id");
            e.Property(x => x.ChannelId).HasColumnName("Channel_Id");
            e.Property(x => x.ProjectId).HasColumnName("Project_Id");
            e.Property(x => x.LastReadAt).HasColumnName("LastReadAt").HasDefaultValueSql("now()");
            e.HasIndex(x => new { x.ProjectId, x.UserId }).HasDatabaseName("ChannelReadStates_Project_User_idx");
            e.HasOne(x => x.User).WithMany()
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Channel).WithMany()
                .HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Project).WithMany()
                .HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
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

        b.Entity<TaskAiAnalysis>(e =>
        {
            e.ToTable("Task_AiAnalyses", "public");
            e.HasKey(x => x.AnalysisId);
            e.Property(x => x.AnalysisId).HasColumnName("Analysis_Id").ValueGeneratedOnAdd();
            e.Property(x => x.TaskId).HasColumnName("Task_Id");
            e.Property(x => x.EstimatedHours).HasColumnName("EstimatedHours");
            e.Property(x => x.Feasibility).HasColumnName("Feasibility");
            e.Property(x => x.Reason).HasColumnName("Reason");
            e.Property(x => x.StepsJson).HasColumnName("StepsJson");
            e.Property(x => x.Model).HasColumnName("Model");
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasDefaultValueSql("now()");
            e.HasOne(x => x.Task).WithMany(t => t.AiAnalyses).HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<FileItem>(e =>
        {
            e.ToTable("File", "public");
            e.HasKey(x => x.FileId);
            e.Property(x => x.FileId).HasColumnName("File_Id").ValueGeneratedOnAdd();
            e.Property(x => x.FileName).HasColumnName("FileName");
            e.Property(x => x.FilePath).HasColumnName("FilePath");
        });

        b.Entity<CalendarEvent>(e =>
        {
            e.ToTable("CalendarEvents", "public", t =>
                t.HasCheckConstraint("CalendarEvents_EndAfterStart_check", "\"EndAt\" > \"StartAt\""));
            e.HasKey(x => x.EventId);
            e.Property(x => x.EventId).HasColumnName("Event_Id").UseIdentityByDefaultColumn();
            e.Property(x => x.Title).HasColumnName("Title").HasMaxLength(120);
            e.Property(x => x.StartAt).HasColumnName("StartAt");
            e.Property(x => x.EndAt).HasColumnName("EndAt");
            e.Property(x => x.Timezone).HasColumnName("Timezone").HasMaxLength(64).HasDefaultValue("Asia/Ho_Chi_Minh");
            e.Property(x => x.Color).HasColumnName("Color").HasMaxLength(7).HasDefaultValue("#7060fa");
            e.Property(x => x.Description).HasColumnName("Description").HasMaxLength(500).HasDefaultValue("");
            e.Property(x => x.Location).HasColumnName("Location").HasMaxLength(120).HasDefaultValue("");
            e.Property(x => x.CreatedByUserId).HasColumnName("CreatedByUser");
            e.Property(x => x.ProjectId).HasColumnName("Project_Id");
            e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasDefaultValueSql("now()");
            e.Property(x => x.UpdatedAt).HasColumnName("UpdatedAt").HasDefaultValueSql("now()");

            e.HasIndex(x => new { x.CreatedByUserId, x.StartAt, x.EventId })
                .HasDatabaseName("CalendarEvents_CreatedBy_StartAt_idx");
            e.HasIndex(x => new { x.ProjectId, x.StartAt })
                .HasDatabaseName("CalendarEvents_Project_StartAt_idx")
                .HasFilter("\"Project_Id\" IS NOT NULL");

            e.HasOne(x => x.CreatedByUser).WithMany()
                .HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Project).WithMany()
                .HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<CalendarEventMember>(e =>
        {
            e.ToTable("CalendarEventMembers", "public");
            e.HasKey(x => new { x.EventId, x.UserId });
            e.Property(x => x.EventId).HasColumnName("Event_Id");
            e.Property(x => x.UserId).HasColumnName("User_Id");
            e.Property(x => x.AddedAt).HasColumnName("AddedAt").HasDefaultValueSql("now()");

            e.HasIndex(x => new { x.UserId, x.EventId })
                .HasDatabaseName("CalendarEventMembers_User_Event_idx");

            e.HasOne(x => x.Event).WithMany(ev => ev.Members)
                .HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany()
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
