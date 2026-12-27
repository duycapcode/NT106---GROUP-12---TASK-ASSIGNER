using System.Text;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;

namespace TaskFlow.Api.Services;

/// <summary>
/// Đọc câu lệnh tự do bằng AI Function Calling (xem AiTaskTools): dựng dữ liệu người dùng được thấy,
/// gửi cho model kèm schema công cụ, rồi code soát lời gọi công cụ. Không ghi gì vào DB.
/// </summary>
public class AiCommandService(AppDbContext db, AiClient ai)
{
    /// <summary>Số việc gần nhất đưa cho model (model nhỏ đọc prompt dài rất chậm).</summary>
    public const int MaxTasksInPrompt = 60;

    public async Task<AiCommandResult> RunAsync(Guid me, string text, IReadOnlyList<string> history, DateOnly today, CancellationToken ct)
    {
        var ctx = await LoadContextAsync(me, text, history, today, ct);
        if (ctx.Projects.Count == 0)
            return AiCommandResult.Ask("Bạn chưa ở nhóm nào trên máy chủ nên mình chưa tạo hay sửa việc được.");

        var messages = new List<(string Role, string Content)>
        {
            ("system", AiTaskTools.SystemPrompt),
            ("user", BuildPrompt(ctx, text, history)),
        };
        var reply = await ai.ChatToolsAsync(messages, AiTaskTools.Schema, ct);
        return AiTaskTools.WarnMissing(AiTaskTools.Validate(reply.Calls, ctx, reply.Text), text);
    }

    /// <summary>Nhóm người dùng được xem việc (cùng thành viên) và các việc gần nhất của các nhóm đó.</summary>
    public async Task<CmdContext> LoadContextAsync(Guid me, string text, IReadOnlyList<string> history, DateOnly today, CancellationToken ct)
    {
        var access = await ProjectAccess.LoadAllContextsAsync(db, me, ct);
        var projectIds = access.Where(kv => kv.Value.Has("VIEW_TASKS")).Select(kv => kv.Key).ToArray();

        var projects = await db.Projects.AsNoTracking()
            .Where(p => projectIds.Contains(p.ProjectId))
            .Select(p => new { p.ProjectId, p.ProjectName })
            .ToListAsync(ct);
        var members = await db.ProjectMembers.AsNoTracking()
            .Where(m => projectIds.Contains(m.ProjectId))
            .Select(m => new { m.ProjectId, m.UserId, Name = m.Nickname ?? m.User.Username, m.User.Username })
            .ToListAsync(ct);
        var tasks = await db.Tasks.AsNoTracking()
            .Where(t => projectIds.Contains(t.ProjectId) && t.Title != null)
            .OrderByDescending(t => t.Status != "done").ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.TaskId)
            .Take(300)
            .Select(t => new { t.TaskId, t.Title, t.ProjectId, t.AssignedToUserId, t.Status, t.DueDate })
            .ToListAsync(ct);

        return new CmdContext(
            me, today,
            string.Join("\n", history.TakeLast(4).Append(text)),
            projects.Select(p => new CmdProject(p.ProjectId, p.ProjectName ?? $"Nhóm {p.ProjectId}",
                members.Where(m => m.ProjectId == p.ProjectId).Select(m => new CmdPerson(m.UserId, m.Name, m.Username)).ToList())).ToList(),
            tasks.Select(t => new CmdTask(t.TaskId, t.Title!, t.ProjectId, t.AssignedToUserId, t.Status ?? "todo",
                t.DueDate is { } d ? NotificationService.ToVietnamDate(d) : null)).ToList());
    }

    public static string BuildPrompt(CmdContext ctx, string text, IReadOnlyList<string> history)
    {
        var name = (Guid id) => ctx.Projects.SelectMany(p => p.Members).FirstOrDefault(m => m.Id == id)?.Name ?? "?";
        var group = (int id) => ctx.Projects.FirstOrDefault(p => p.Id == id)?.Name ?? "?";
        var sb = new StringBuilder()
            .Append("Hôm nay: ").Append(GroupAssistant.DayLabel(ctx.Today.ToDateTime(TimeOnly.MinValue))).Append('\n')
            .Append("Người dùng: ").Append(name(ctx.Me)).Append('\n')
            .Append("DỮ LIỆU\nNhóm: ").Append(string.Join("; ", ctx.Projects.Select(p => p.Name))).Append('\n')
            .Append("Thành viên: ").Append(string.Join(", ", ctx.Projects.SelectMany(p => p.Members).Select(m => m.Name).Distinct())).Append('\n')
            .Append("Công việc (mã | tên | nhóm | người làm | trạng thái):\n");
        foreach (var t in ctx.Tasks.Where(t => t.Status != "done").Take(MaxTasksInPrompt))
            sb.Append("TF-").Append(t.Id).Append(" | ").Append(t.Title).Append(" | ").Append(group(t.ProjectId))
              .Append(" | ").Append(t.AssigneeId is { } a ? name(a) : "chưa giao").Append(" | ").Append(t.Status).Append('\n');
        if (history.Count > 0)
            sb.Append("Các câu trước của người dùng (để hiểu \"việc đó\", \"nó\"):\n")
              .Append(string.Join("\n", history.TakeLast(4).Select(h => "- " + h))).Append('\n');
        sb.Append("YÊU CẦU: ").Append(text);
        if (AiTaskTools.CountCreates(text) is > 1 and var n)
            sb.Append("\n(Câu này nhờ tạo ").Append(n).Append(" việc: gọi create_task ").Append(n).Append(" lần, mỗi việc một tên; hạn nói chung thì ghi due cho cả ").Append(n).Append(" lần.)");
        return sb.ToString();
    }
}
