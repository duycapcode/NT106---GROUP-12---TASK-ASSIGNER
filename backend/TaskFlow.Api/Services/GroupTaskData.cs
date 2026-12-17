using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;

namespace TaskFlow.Api.Services;

/// <summary>
/// Việc và thành viên của một nhóm, đọc thẳng từ DB cho Trợ lý AI trong kênh nhóm: câu trả lời dữ kiện,
/// danh sách việc đưa cho AI và dữ liệu để soát câu trả lời đều không dựa vào những gì client gửi lên.
/// </summary>
public sealed record GroupTaskData(List<FactTask> Tasks, List<FactPerson> People, DateOnly Today)
{
    /// <summary>Số việc chưa xong đưa vào ngữ cảnh AI (gấp nhất trước), như frontend trước đây.</summary>
    public const int ContextTasks = 30;

    private static readonly TimeZoneInfo Zone = DailyScanner.ResolveZone("Asia/Ho_Chi_Minh");

    public static DateOnly LocalDay(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone));

    public static async Task<GroupTaskData> LoadAsync(AppDbContext db, int projectId, CancellationToken ct)
    {
        var tasks = await db.Tasks.AsNoTracking()
            .Where(t => t.ProjectId == projectId)
            .Select(t => new
            {
                t.TaskId, t.Title, t.Status, t.Priority, t.DueDate, t.AssignedToUserId, t.ReviewerUserId,
                SubDone = t.Subtasks.Count(s => s.IsDone), SubTotal = t.Subtasks.Count(),
            })
            .ToListAsync(ct);
        var people = await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId)
            .Select(m => new { m.UserId, m.Nickname, m.User.Username })
            .ToListAsync(ct);

        return new GroupTaskData(
            tasks.Select(t => new FactTask(t.TaskId, string.IsNullOrWhiteSpace(t.Title) ? "(chưa đặt tên)" : t.Title.Trim(),
                    t.Status ?? "todo", t.Priority, t.DueDate is DateTime d ? LocalDay(d) : null,
                    t.AssignedToUserId, t.ReviewerUserId, t.SubDone, t.SubTotal))
                .ToList(),
            people.Select(p => new FactPerson(p.UserId, string.IsNullOrWhiteSpace(p.Nickname) ? p.Username : p.Nickname.Trim()))
                .ToList(),
            LocalDay(DateTime.UtcNow));
    }

    public string NameOf(Guid? id) =>
        id is Guid g ? People.FirstOrDefault(p => p.Id == g)?.Name ?? "thành viên đã rời nhóm" : "chưa giao";

    /// <summary>Danh sách việc chưa xong cho AI, cùng định dạng AnswerCheck.ParseTasks đọc được.</summary>
    public string Context() => string.Join('\n', Open().Select(t =>
    {
        var d = t.Due is DateOnly x ? x.DayNumber - Today.DayNumber : (int?)null;
        var when = d is null ? "chưa đặt hạn" : d < 0 ? $"ĐÃ TRỄ {-d} ngày" : d == 0 ? "HẠN HÔM NAY" : $"còn {d} ngày";
        var title = t.Title.Length > 120 ? t.Title[..120] : t.Title;
        return $"- TF-{t.Code} | {title} | {GroupFacts.StatusText(t.Status)} | {when} (hạn {Short(t.Due)}) | {NameOf(t.Assignee)}";
    }));

    /// <summary>Dữ liệu để soát câu trả lời của AI: đúng những việc đã đưa cho AI.</summary>
    public List<AnswerCheck.TaskFact> CheckFacts() => Open()
        .Select(t => new AnswerCheck.TaskFact(t.Code, t.Due is DateOnly d ? d.ToString("dd/MM", CultureInfo.InvariantCulture) : "",
            t.Assignee is null ? null : NameOf(t.Assignee), t.Title, GroupFacts.StatusText(t.Status)))
        .ToList();

    private IEnumerable<FactTask> Open() => Tasks.Where(t => t.Status != "done")
        .OrderBy(t => t.Due ?? DateOnly.MaxValue).ThenBy(t => t.Code).Take(ContextTasks);

    private static string Short(DateOnly? d) =>
        d is DateOnly x ? x.ToString("dd/MM", CultureInfo.InvariantCulture) : "chưa đặt";
}
