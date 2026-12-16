using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Data;

/// <summary>
/// Phần mô hình dữ liệu của tính năng AI, tách khỏi AppDbContext để code của nhóm chỉ cần một dòng
/// <c>b.ConfigureAi();</c>. Bảng và cột tạo bằng Data/sql/001_ai_analysis.sql.
/// </summary>
public static class AiModel
{
    /// <summary>Cột "EstimatedHours" của Tasks: thuộc tính ẩn (shadow), không cần sửa lớp TaskItem.
    /// Đọc/ghi bằng <c>db.Entry(task).Property&lt;decimal?&gt;(AiModel.EstimatedHours)</c>.</summary>
    public const string EstimatedHours = "EstimatedHours";

    public static void ConfigureAi(this ModelBuilder b)
    {
        b.Entity<TaskItem>().Property<decimal?>(EstimatedHours).HasColumnName("EstimatedHours");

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
            e.HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
