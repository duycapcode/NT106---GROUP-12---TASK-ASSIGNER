using System.Globalization;
using System.Text.RegularExpressions;

namespace TaskFlow.Api.Services;

/// <summary>So kế hoạch AI vừa lập với việc nhóm đang có, bằng code: bước nào trùng việc cũ, việc cũ nào liên quan.</summary>
public static class PlanTasks
{
    private static readonly Regex Deadline = new(@"\b(han|deadline|truoc|den) (thu|ngay|chu nhat|tuan|mai|hom|\d).*$");
    private static readonly Regex Filler = new(@"\b(noi dung|do an|cong viec|va|cho|cac|cua|lai|lam|viec|phan|nhung|mot|hoan thanh)\b");

    /// <summary>Các chữ mang nghĩa của tên việc: "Viết nội dung báo cáo đồ án" → viet, bao, cao.</summary>
    private static HashSet<string> Core(string text)
    {
        var plain = Regex.Replace(AnswerCheck.Norm(text), @"[^\p{L}\p{N}/]+", " ");
        plain = Filler.Replace(Deadline.Replace(plain, " "), " ");
        return plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    }

    private static string Numbers(HashSet<string> words) =>
        string.Join(' ', words.Where(w => w.Any(char.IsDigit)).Order(StringComparer.Ordinal));

    /// <summary>Hai tên chỉ cùng một việc. Khác số ("chương 1" / "chương 2") hoặc thêm ý cụ thể thì không phải.</summary>
    public static bool SameWork(string a, string b)
    {
        if (AnswerCheck.Norm(a) == AnswerCheck.Norm(b)) return true;
        var (x, y) = (Core(a), Core(b));
        if (x.Count < 2 || y.Count < 2 || Numbers(x) != Numbers(y)) return false;
        var both = x.Intersect(y).Count();
        return (double)both / (x.Count + y.Count - both) >= 0.75;
    }

    /// <summary>Việc chưa xong có liên quan tới mục tiêu: trùng từ 2 chữ trở lên và ít nhất nửa tên việc.</summary>
    public static List<FactTask> Related(string goal, IEnumerable<FactTask> tasks, int max = 3)
    {
        var words = Core(goal);
        return tasks.Where(t => t.Status != "done")
            .Select(t => (Task: t, Core: Core(t.Title)))
            .Select(t => (t.Task, Both: t.Core.Intersect(words).Count(), t.Core.Count))
            .Where(t => t.Both >= 2 && t.Both * 2 >= t.Count)
            .OrderByDescending(t => (double)t.Both / t.Count).ThenBy(t => t.Task.Due ?? DateOnly.MaxValue)
            .Take(max).Select(t => t.Task).ToList();
    }

    /// <summary>Ghi mã việc cũ vào bước trùng với nó, để giao diện không tạo lại.</summary>
    public static List<GroupPlanItem> MarkExisting(IEnumerable<GroupPlanItem> items, IReadOnlyList<FactTask> tasks) =>
        items.Select(i => tasks.FirstOrDefault(t => t.Status != "done" && SameWork(i.Title, t.Title)) is { } t
            ? i with { Existing = $"TF-{t.Code}" } : i).ToList();

    public static string Describe(FactTask t, Func<Guid?, string> nameOf) =>
        $"TF-{t.Code} «{t.Title}» ({nameOf(t.Assignee)}, " +
        (t.Due is { } d ? $"hạn {d.ToString("dd/MM", CultureInfo.InvariantCulture)})" : "chưa đặt hạn)");
}
