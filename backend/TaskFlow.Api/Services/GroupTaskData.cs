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

    public static DateOnly LocalDay(DateTime utc) => DateOnly.FromDateTime(LocalTime(utc));

    /// <summary>Giờ Việt Nam của một thời điểm lưu UTC trong DB.</summary>
    public static DateTime LocalTime(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(
        utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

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

    /// <summary>Số tin gần nhất đưa cho AI (như frontend: CONTEXT_MESSAGES).</summary>
    public const int ContextMessages = 40;

    private static readonly System.Text.RegularExpressions.Regex Mention =
        new(@"@(trợ lý nhóm|ai taskflow|trợ lý ai|ai)(?![\p{L}\p{N}])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Tin nhắn của kênh đọc từ DB (tên người gửi thật, client không khai được), cũ trước mới sau.
    /// Bỏ tin của bot, các câu gọi bot và tin trả lời bot. <paramref name="before"/>: chỉ lấy tin trước tin này (mode = message).
    /// <paramref name="question"/>: bỏ tin vừa gửi chứa đúng câu hỏi (kênh AI không cần gắn @AI).
    /// </summary>
    public async Task<List<GroupChatLine>> LoadChatAsync(AppDbContext db, int projectId, int channelId, Guid? botId,
        int? before, string? question, int take, CancellationToken ct)
    {
        var q = db.ProjectMessages.AsNoTracking().Where(m => m.ProjectId == projectId && m.ChannelId == channelId);
        if (before is int b) q = q.Where(m => m.MessageId < b);
        var rows = await q.OrderByDescending(m => m.SendAt).ThenByDescending(m => m.MessageId)
            .Take(take + 10)
            .Select(m => new { m.SentByUserId, m.Content, m.SendAt, Username = m.SentByUser.Username,
                ToBot = m.ReplyToMessage != null && m.ReplyToMessage.SentByUserId == botId })
            .ToListAsync(ct);
        var asked = question is null ? null : AnswerCheck.Norm(Mention.Replace(question, " "));
        return rows
            // Tin trả lời bot cũng là nói chuyện với bot ("sai rồi", "giờ vn"), không phải chuyện của nhóm
            .Where(m => m.SentByUserId != botId && !m.ToBot && !string.IsNullOrWhiteSpace(m.Content) && !Mention.IsMatch(m.Content))
            .Where(m => asked is null || AnswerCheck.Norm(m.Content) != asked)
            .Take(take)
            .Reverse()
            .Select(m => new GroupChatLine(People.FirstOrDefault(p => p.Id == m.SentByUserId)?.Name ?? m.Username, m.Content, LocalTime(m.SendAt)))
            .ToList();
    }

    /// <summary>Bỏ phần gọi bot ("@AI TaskFlow") khỏi tin.</summary>
    public static string StripMention(string text) => Mention.Replace(text, " ").Trim();

    /// <summary>Số tin tối đa đọc ngược trong một chuỗi hỏi–đáp với bot.</summary>
    public const int MaxThread = 9;

    /// <summary>
    /// Chuỗi hỏi–đáp giữa người hỏi và bot, đọc ngược theo "trả lời" (Reply) từ tin <paramref name="startId"/>:
    /// tin người hỏi → tin bot nó trả lời → tin người hỏi mà bot trả lời → … Dừng khi gặp tin của người khác.
    /// Cũ trước mới sau, tin cuối là <paramref name="startId"/>. null nếu tin đầu không phải của người hỏi.
    /// </summary>
    public async Task<List<(GroupChatLine Line, bool Bot)>?> LoadThreadAsync(AppDbContext db, int projectId, int channelId,
        Guid? botId, Guid askerId, int startId, CancellationToken ct)
    {
        var chain = new List<(GroupChatLine Line, bool Bot)>();
        int? id = startId;
        var wantBot = false;
        while (id is int cur && chain.Count < MaxThread)
        {
            var m = await LoadMessageAsync(db, projectId, channelId, cur, ct);
            if (m is null) break;
            var isBot = botId is not null && m.Value.Author == botId;
            if (chain.Count > 0 ? isBot != wantBot || (!isBot && m.Value.Author != askerId) : m.Value.Author != askerId)
                break;
            var line = isBot ? m.Value.Line with { Author = GroupAssistant.BotName }
                             : m.Value.Line with { Text = StripMention(m.Value.Line.Text) };
            chain.Insert(0, (line, isBot));
            wantBot = !isBot;
            id = m.Value.ReplyTo;
        }
        return chain.Count == 0 ? null : chain;
    }

    /// <summary>Một tin theo id trong đúng kênh: (người gửi, nội dung, thời điểm, tin nó trả lời).</summary>
    public async Task<(GroupChatLine Line, Guid Author, int? ReplyTo)?> LoadMessageAsync(
        AppDbContext db, int projectId, int channelId, int messageId, CancellationToken ct)
    {
        var m = await db.ProjectMessages.AsNoTracking()
            .Where(x => x.MessageId == messageId && x.ProjectId == projectId && x.ChannelId == channelId)
            .Select(x => new { x.SentByUserId, x.Content, x.SendAt, x.ReplyToMessageId, Username = x.SentByUser.Username })
            .SingleOrDefaultAsync(ct);
        if (m is null) return null;
        var name = People.FirstOrDefault(p => p.Id == m.SentByUserId)?.Name ?? m.Username;
        return (new GroupChatLine(name, m.Content, LocalTime(m.SendAt)), m.SentByUserId, m.ReplyToMessageId);
    }

    public string NameOf(Guid? id) =>
        id is Guid g ? People.FirstOrDefault(p => p.Id == g)?.Name ?? "thành viên đã rời nhóm" : "chưa giao";

    /// <summary>Danh sách việc chưa xong cho AI, cùng định dạng AnswerCheck.ParseTasks đọc được.</summary>
    public string Context() => string.Join('\n', Open().Select(t =>
    {
        var d = t.Due is DateOnly x ? x.DayNumber - Today.DayNumber : (int?)null;
        var when = d is null ? "chưa đặt hạn" : d < 0 ? $"ĐÃ TRỄ {-d} ngày" : d == 0 ? "HẠN HÔM NAY" : $"còn {d} ngày{WeekNote(d.Value, Today)}";
        var title = t.Title.Length > 120 ? t.Title[..120] : t.Title;
        return $"- TF-{t.Code} | {title} | {GroupFacts.StatusText(t.Status)} | {when} (hạn {Short(t.Due)}) | {NameOf(t.Assignee)}";
    }));

    /// <summary>", trong tuần này" / ", tuần sau": ghi sẵn vì model nhỏ hay tính sai tuần.</summary>
    public static string WeekNote(int daysLeft, DateOnly today)
    {
        var toSunday = (7 - (int)today.DayOfWeek) % 7;
        return daysLeft <= toSunday ? ", trong tuần này" : daysLeft <= toSunday + 7 ? ", tuần sau" : "";
    }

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
