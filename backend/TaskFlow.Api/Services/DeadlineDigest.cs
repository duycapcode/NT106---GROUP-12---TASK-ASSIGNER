using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaskFlow.Api.Data;

namespace TaskFlow.Api.Services;

public record DigestTask(int Id, string Title, Guid? AssigneeId, DateOnly Due);

/// <summary>
/// AI nhắc deadline chủ động: mỗi ngày (từ Ai:DeadlineDigestHour giờ VN), bot AI TaskFlow đăng một tin tổng hợp
/// vào kênh đã bật Trợ lý AI của mỗi nhóm đã tự bật (<see cref="AiGroupSettings"/>): việc quá hạn, đến hạn hôm nay, ngày mai, kèm gợi ý chia lại việc
/// khi một người dồn nhiều việc gấp. Khác thông báo nhắc hạn sẵn có (NotificationService, gửi riêng từng người):
/// tin này cho cả nhóm cùng thấy để phân công lại. Số liệu do code tính từ DB, không để AI đoán ngày.
/// Mỗi kênh một tin mỗi ngày (kiểm tra tin của bot trong ngày). Tắt bằng Ai:DeadlineDigest = false.
/// </summary>
public sealed class DeadlineDigest(IServiceScopeFactory scopes, IOptions<AiOptions> options, AiGroupSettings groups, ILogger<DeadlineDigest> log) : BackgroundService
{
    public const string Marker = "⏰ Nhắc hạn";
    /// <summary>Số việc tối đa liệt kê mỗi mục (tin chat tối đa 2000 ký tự).</summary>
    public const int MaxPerSection = 8;

    private readonly HashSet<(int Project, DateOnly Day)> _done = [];

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var opt = options.Value;
        if (!opt.DeadlineDigest) return;
        await Task.Delay(TimeSpan.FromSeconds(30), stop);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var now = NotificationService.ToVietnamTime(DateTime.UtcNow);
                if (now.Hour >= opt.DeadlineDigestHour) await RunOnceAsync(DateOnly.FromDateTime(now), stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogWarning(ex, "Nhắc hạn hằng ngày bị lỗi"); }
            await Task.Delay(TimeSpan.FromMinutes(10), stop);
        }
    }

    /// <summary>Đăng tin nhắc hạn hôm nay cho các nhóm chưa có. Trả về số tin đã đăng.</summary>
    public async Task<int> RunOnceAsync(DateOnly today, CancellationToken ct)
    {
        var enabled = groups.DigestProjects();
        if (enabled.Length == 0) return 0;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var bot = scope.ServiceProvider.GetRequiredService<AiChannelBot>();
        if (await bot.BotIdAsync(ct) is not { } botId) return 0;

        var only = options.Value.DeadlineDigestProjects
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var n) ? n : 0).Where(n => n > 0).ToHashSet();

        // Kênh đầu tiên đã bật AI của mỗi nhóm (kênh chữ, công khai): nhóm tự chọn nhận tin của bot
        var channels = (await db.Channels.AsNoTracking()
                .Where(c => enabled.Contains(c.ProjectId) && c.AiAccess && c.Type == "text" && !c.IsPrivate)
                .OrderBy(c => c.Position).ThenBy(c => c.ChannelId)
                .Select(c => new { c.ProjectId, c.ChannelId })
                .ToListAsync(ct))
            .Where(c => only.Count == 0 || only.Contains(c.ProjectId))
            .GroupBy(c => c.ProjectId).Select(g => g.First()).ToList();

        var start = TimeZoneInfo.ConvertTimeToUtc(today.ToDateTime(TimeOnly.MinValue), NotificationService.VietnamTimeZone);
        var posted = 0;
        foreach (var ch in channels)
        {
            if (_done.Contains((ch.ProjectId, today))) continue;
            var already = await db.ProjectMessages.AsNoTracking().AnyAsync(m =>
                m.ChannelId == ch.ChannelId && m.SentByUserId == botId && m.SendAt >= start && m.Content.StartsWith(Marker), ct);
            if (already) { _done.Add((ch.ProjectId, today)); continue; }

            var open = await db.Tasks.AsNoTracking()
                .Where(t => t.ProjectId == ch.ProjectId && t.Status != "done" && t.Title != null)
                .Select(t => new { t.TaskId, t.Title, t.AssignedToUserId, t.DueDate })
                .ToListAsync(ct);
            var due = open.Where(t => t.DueDate != null)
                .Select(t => new DigestTask(t.TaskId, t.Title!, t.AssignedToUserId, NotificationService.ToVietnamDate(t.DueDate!.Value)))
                .ToList();
            var load = open.Where(t => t.AssignedToUserId != null).GroupBy(t => t.AssignedToUserId!.Value)
                .ToDictionary(g => g.Key, g => g.Count());
            var members = await db.ProjectMembers.AsNoTracking()
                .Where(m => m.ProjectId == ch.ProjectId && m.UserId != botId)
                .Select(m => new { m.UserId, Name = m.Nickname ?? m.User.Username })
                .ToListAsync(ct);

            var text = Build(today, due, load, members.ToDictionary(m => m.UserId, m => m.Name));
            _done.Add((ch.ProjectId, today));
            if (text is null) continue;   // không có việc gấp: không làm phiền nhóm
            await bot.PostAsync(botId, ch.ProjectId, ch.ChannelId, text, null, null, null, ct);
            posted++;
            log.LogInformation("Đã nhắc hạn cho nhóm {ProjectId} ở kênh {ChannelId}", ch.ProjectId, ch.ChannelId);
        }
        return posted;
    }

    /// <summary>
    /// Nội dung tin nhắc hạn, null nếu không có việc quá hạn / hôm nay / ngày mai.
    /// load: số việc chưa xong của từng người; members: thành viên (không gồm bot) và tên.
    /// </summary>
    public static string? Build(DateOnly today, IReadOnlyList<DigestTask> tasks,
        IReadOnlyDictionary<Guid, int> load, IReadOnlyDictionary<Guid, string> members)
    {
        var overdue = tasks.Where(t => t.Due < today).OrderBy(t => t.Due).ToList();
        var dueToday = tasks.Where(t => t.Due == today).ToList();
        var tomorrow = tasks.Where(t => t.Due == today.AddDays(1)).ToList();
        if (overdue.Count + dueToday.Count + tomorrow.Count == 0) return null;

        string Who(DigestTask t) => t.AssigneeId is { } a && members.TryGetValue(a, out var n) ? n : "chưa giao ai";
        var sb = new StringBuilder($"{Marker} ngày {today.ToString("dd/MM", CultureInfo.InvariantCulture)}\n");
        void Section(string title, List<DigestTask> list, Func<DigestTask, string> extra)
        {
            if (list.Count == 0) return;
            sb.Append(title).Append(" (").Append(list.Count).Append("):\n");
            foreach (var t in list.Take(MaxPerSection))
                sb.Append("- TF-").Append(t.Id).Append(" «").Append(Short(t.Title)).Append("» · ").Append(Who(t)).Append(extra(t)).Append('\n');
            if (list.Count > MaxPerSection) sb.Append("- … và ").Append(list.Count - MaxPerSection).Append(" việc khác\n");
        }
        Section("Quá hạn", overdue, t => $" · trễ {today.DayNumber - t.Due.DayNumber} ngày");
        Section("Đến hạn hôm nay", dueToday, _ => "");
        Section("Ngày mai", tomorrow, _ => "");

        // Gợi ý: việc gấp chưa có người làm; người dồn từ 2 việc gấp trở lên → người ít việc nhất có thể phụ
        var urgent = overdue.Concat(dueToday).Concat(tomorrow).ToList();
        var tips = new List<string>();
        var unassigned = urgent.Where(t => t.AssigneeId is null || !members.ContainsKey(t.AssigneeId.Value)).ToList();
        if (unassigned.Count > 0)
            tips.Add($"{string.Join(", ", unassigned.Take(3).Select(t => $"TF-{t.Id}"))} sắp/đã tới hạn mà chưa có người làm, nên giao ngay.");
        foreach (var g in urgent.Where(t => t.AssigneeId is { } a && members.ContainsKey(a))
                     .GroupBy(t => t.AssigneeId!.Value).Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()).Take(2))
        {
            var helper = members.Keys.Where(id => id != g.Key)
                .Select(id => (Id: id, Open: load.GetValueOrDefault(id)))
                .OrderBy(x => x.Open).ThenBy(x => members[x.Id], StringComparer.Ordinal).FirstOrDefault();
            var tip = $"{members[g.Key]} đang dồn {g.Count()} việc gấp";
            tips.Add(helper.Id != Guid.Empty && helper.Open < load.GetValueOrDefault(g.Key)
                ? $"{tip}; {members[helper.Id]} đang ít việc nhất ({helper.Open} việc chưa xong), có thể nhận bớt."
                : $"{tip}; nên ưu tiên việc trễ hạn trước hoặc xin dời hạn sớm.");
        }
        if (overdue.Count > 0 && tips.Count == 0)
            tips.Add("Việc quá hạn nên được xử lý trước, hoặc báo nhóm để thống nhất hạn mới.");
        if (tips.Count > 0) sb.Append("Gợi ý: ").Append(string.Join(" ", tips));

        var text = sb.ToString().TrimEnd();
        return text.Length <= 1990 ? text : text[..1989] + "…";
    }

    private static string Short(string s) => s.Length <= 60 ? s : s[..59].TrimEnd() + "…";
}
