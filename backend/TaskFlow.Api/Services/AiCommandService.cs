using System.Text;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;

namespace TaskFlow.Api.Services;

/// <summary>
/// Đọc câu lệnh tự do (công việc, việc con, nhóm, kênh, tin nhắn, lịch) bằng AI Function Calling (xem AiTaskTools): dựng dữ liệu người dùng được thấy,
/// gửi cho model kèm schema công cụ, rồi code soát lời gọi công cụ. Không ghi gì vào DB.
/// </summary>
public class AiCommandService(AppDbContext db, AiClient ai)
{
    /// <summary>Số việc gần nhất đưa cho model (model nhỏ đọc prompt dài rất chậm).</summary>
    public const int MaxTasksInPrompt = 60;

    public async Task<AiCommandResult> RunAsync(Guid me, string text, IReadOnlyList<string> history,
        IReadOnlyList<(bool User, string Text)> dialog, DateOnly today, CancellationToken ct) =>
        await ReadAsync(ai, await LoadContextAsync(me, text, history, today, ct), text, history, dialog, ct);

    /// <summary>Phần gọi model và soát, không cần DB.</summary>
    public static async Task<AiCommandResult> ReadAsync(AiClient ai, CmdContext ctx, string text, IReadOnlyList<string> history,
        IReadOnlyList<(bool User, string Text)> dialog, CancellationToken ct)
    {
        // "đúng" là đồng ý với điều trợ lý vừa nêu: lời đó thành một phần yêu cầu. Câu của người dùng vẫn là dòng cuối
        if (AiTaskTools.IsYes(text) && dialog.LastOrDefault(d => !d.User).Text is { } offered)
            ctx = ctx with { Text = ctx.Text[..^text.Length] + offered.Replace('\n', ' ') + "\n" + text };
        var messages = new List<(string Role, string Content)>
        {
            ("system", AiTaskTools.SystemPrompt),
            ("user", BuildPrompt(ctx, text, history, dialog)),
        };
        var reply = await ai.ChatToolsAsync(messages, AiTaskTools.Schema, ct);
        if (AiTaskTools.NeedlessAsk(reply.Calls, ctx.Text))
        {
            messages.Add(("user", "Không hỏi lại nhóm, hạn, người làm hay ưu tiên: người dùng tự chọn trên thẻ xác nhận. Gọi create_task ngay, ý nào chưa biết thì bỏ trống."));
            var again = await ai.ChatToolsAsync(messages, AiTaskTools.Schema, ct);
            if (again.Calls.Count > 0) reply = again;
        }
        return AiTaskTools.WarnMissing(AiTaskTools.Validate(reply.Calls, ctx, reply.Text), text);
    }

    /// <summary>Nhóm người dùng được xem việc (cùng thành viên) và các việc gần nhất của các nhóm đó.</summary>
    public async Task<CmdContext> LoadContextAsync(Guid me, string text, IReadOnlyList<string> history, DateOnly today, CancellationToken ct)
    {
        var access = await ProjectAccess.LoadAllContextsAsync(db, me, ct);
        var projectIds = access.Keys.ToArray();
        var taskProjectIds = access.Where(kv => kv.Value.Has("VIEW_TASKS")).Select(kv => kv.Key).ToArray();

        var projects = await db.Projects.AsNoTracking()
            .Where(p => projectIds.Contains(p.ProjectId))
            .Select(p => new { p.ProjectId, p.ProjectName })
            .ToListAsync(ct);
        var members = await db.ProjectMembers.AsNoTracking()
            .Where(m => projectIds.Contains(m.ProjectId))
            .Select(m => new { m.ProjectId, m.UserId, Name = m.Nickname ?? m.User.Username, m.User.Username })
            .ToListAsync(ct);
        var tasks = await db.Tasks.AsNoTracking()
            .Where(t => taskProjectIds.Contains(t.ProjectId) && t.Title != null)
            .OrderByDescending(t => t.Status != "done").ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.TaskId)
            .Take(300)
            .Select(t => new { t.TaskId, t.Title, t.ProjectId, t.AssignedToUserId, t.Status, t.DueDate, t.Description })
            .ToListAsync(ct);
        var taskIds = tasks.Select(t => t.TaskId).ToArray();
        var subtasks = (await db.TaskSubtasks.AsNoTracking()
                .Where(s => taskIds.Contains(s.TaskId))
                .OrderBy(s => s.Position).ThenBy(s => s.SubtaskId)
                .Select(s => new { s.TaskId, s.SubtaskId, s.Title, s.IsDone })
                .ToListAsync(ct))
            .ToLookup(s => s.TaskId, s => new CmdSubtask(s.SubtaskId, s.Title, s.IsDone));
        var channels = (await db.Channels.AsNoTracking()
                .Where(c => projectIds.Contains(c.ProjectId) && c.Type != "voice")
                .OrderBy(c => c.Position).ThenBy(c => c.ChannelId)
                .Select(c => new { c.ProjectId, c.ChannelId, c.Name, c.Type, c.IsPrivate, Roles = c.AllowedRoles.Select(r => r.RoleId).ToList() })
                .ToListAsync(ct))
            .Where(c => access[c.ProjectId].CanSeeChannel(c.IsPrivate, c.Roles))
            .ToLookup(c => c.ProjectId, c => new CmdChannel(c.ChannelId, c.Name, c.Type));
        // Danh bạ như GET /api/users: để mời người chưa chung nhóm, chỉ dùng khi soát, không gửi cho model
        var directory = await db.Users.AsNoTracking()
            .Where(u => u.UserId != me)
            .OrderBy(u => u.Username).Take(1000)
            .Select(u => new CmdPerson(u.UserId, u.Username, null))
            .ToListAsync(ct);

        return new CmdContext(
            me, today,
            string.Join("\n", history.TakeLast(4).Append(text)),
            projects.Select(p => new CmdProject(p.ProjectId, p.ProjectName ?? $"Nhóm {p.ProjectId}",
                members.Where(m => m.ProjectId == p.ProjectId).Select(m => new CmdPerson(m.UserId, m.Name, m.Username)).ToList()) { Channels = channels[p.ProjectId].ToList() }).ToList(),
            tasks.Select(t => new CmdTask(t.TaskId, t.Title!, t.ProjectId, t.AssignedToUserId, t.Status ?? "todo",
                t.DueDate is { } d ? NotificationService.ToVietnamDate(d) : null)
                { Description = t.Description ?? "", Subtasks = subtasks[t.TaskId].ToList() }).ToList()) { Directory = directory };
    }

    public static string BuildPrompt(CmdContext ctx, string text, IReadOnlyList<string> history, IReadOnlyList<(bool User, string Text)>? dialog = null)
    {
        var name = (Guid id) => ctx.Projects.SelectMany(p => p.Members).FirstOrDefault(m => m.Id == id)?.Name ?? "?";
        var group = (int id) => ctx.Projects.FirstOrDefault(p => p.Id == id)?.Name ?? "?";
        var sb = new StringBuilder()
            .Append("Hôm nay: ").Append(GroupAssistant.DayLabel(ctx.Today.ToDateTime(TimeOnly.MinValue))).Append('\n')
            .Append("Người dùng: ").Append(name(ctx.Me)).Append('\n')
            .Append("DỮ LIỆU\nNhóm: ").Append(ctx.Projects.Count == 0 ? "(chưa có nhóm nào)" : string.Join("; ", ctx.Projects.Select(p =>
                p.Name + (p.Channels.Count > 0 ? $" (kênh: {string.Join(", ", p.Channels.Take(15).Select(c => c.Name))})" : "")))).Append('\n')
            .Append("Thành viên: ").Append(string.Join(", ", ctx.Projects.SelectMany(p => p.Members).Select(m => m.Name).Distinct())).Append('\n')
            .Append("Công việc (mã | tên | nhóm | người làm | trạng thái):\n");
        foreach (var t in ctx.Tasks.Where(t => t.Status != "done").Take(MaxTasksInPrompt))
            sb.Append("TF-").Append(t.Id).Append(" | ").Append(t.Title).Append(" | ").Append(group(t.ProjectId))
              .Append(" | ").Append(t.AssigneeId is { } a ? name(a) : "chưa giao").Append(" | ").Append(t.Status).Append('\n');
        // Việc được nhắc tới: kèm mô tả và việc con đang có, để chia bước sát nội dung và không trùng
        var said = AiTaskTools.Plain(ctx.Text);
        foreach (var t in ctx.Tasks.Where(t => said.Contains(AiTaskTools.Plain(t.Title)) || System.Text.RegularExpressions.Regex.IsMatch(said, $@"\btf\s*-?\s*{t.Id}\b")).Take(3))
        {
            if (t.Description.Length > 0)
                sb.Append("Mô tả của \"").Append(t.Title).Append("\": ").Append((t.Description.Length > 600 ? t.Description[..600] : t.Description).Replace('\n', ' ')).Append('\n');
            if (t.Subtasks.Count > 0)
                sb.Append("Việc con của \"").Append(t.Title).Append("\": ").Append(string.Join("; ", t.Subtasks.Select(s => s.Title + (s.Done ? " (xong)" : "")))).Append('\n');
        }
        if (dialog is { Count: > 0 })
            sb.Append("HỘI THOẠI vừa rồi (lời trợ lý chỉ là lời nói, CHƯA có gì được tạo hay sửa):\n")
              .Append(string.Join("\n", dialog.Select(d => (d.User ? "Người dùng: " : "Trợ lý: ") + d.Text.Replace('\n', ' ')))).Append('\n');
        else if (history.Count > 0)
            sb.Append("Các câu trước của người dùng (để hiểu \"việc đó\", \"nó\"):\n")
              .Append(string.Join("\n", history.TakeLast(4).Select(h => "- " + h))).Append('\n');
        sb.Append("YÊU CẦU: ").Append(text);
        if (AiTaskTools.CountCreates(text) is > 1 and var n)
            sb.Append("\n(Câu này nhờ tạo ").Append(n).Append(" việc: gọi create_task ").Append(n).Append(" lần, mỗi việc một tên; hạn nói chung thì ghi due cho cả ").Append(n).Append(" lần.)");
        return sb.ToString();
    }
}
