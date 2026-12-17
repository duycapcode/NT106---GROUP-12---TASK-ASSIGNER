using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TaskFlow.Api.Services;

/// <summary>
/// Soát câu trả lời của AI trong kênh nhóm trước khi bot lưu vào kênh (model 4B hay bịa):
/// mã TF-… không có trong danh sách việc đã gửi; hỏi về một người mà kể việc của người khác;
/// một câu nói về đúng một việc mà ghi ngày khác hạn thật hoặc gắn tên người không làm việc đó.
/// Cùng quy tắc với frontend: features/workspace/assistant/answerCheck.ts.
/// </summary>
public static class AnswerCheck
{
    public record TaskFact(int Code, string Due, string? Assignee, string? Title = null);

    // Dòng việc do frontend dựng (groupAiService.tasksContext): "- TF-159 | tên | trạng thái | còn 1 ngày (hạn 18/12) | Minh Khoa"
    private static readonly Regex TaskLine = new(@"^\s*-\s*TF-(\d+)\s*\|\s*([^|]+?)\s*\|.*\(hạn (\d{1,2}/\d{1,2})\)\s*\|\s*([^|]+?)\s*$", RegexOptions.Multiline);
    private static readonly Regex Code = new(@"\bTF-?\s?(\d+)\b", RegexOptions.IgnoreCase);
    private static readonly Regex Date = new(@"\b(\d{1,2})/(\d{1,2})(?:/\d{2,4})?\b");
    private static readonly Regex ClauseSplit = new(@"\n|(?<=[.;!?])\s+");
    private static readonly HashSet<string> Pronouns = new() { "bạn", "tôi", "mình", "anh", "chị", "em", "ai", "khách", "nhóm" };

    public static List<TaskFact> ParseTasks(string? tasks)
    {
        if (string.IsNullOrWhiteSpace(tasks)) return new();
        return TaskLine.Matches(tasks)
            .Select(m => new TaskFact(int.Parse(m.Groups[1].Value), Dd(m.Groups[3].Value),
                m.Groups[4].Value is "chưa giao" ? null : m.Groups[4].Value.Trim(), m.Groups[2].Value.Trim()))
            .ToList();
    }

    /// <summary>Danh sách lỗi đối chiếu được; rỗng = không thấy gì sai.</summary>
    public static List<string> Check(string answer, string question, IReadOnlyList<TaskFact> tasks,
        IEnumerable<string> people, DateTime today)
    {
        var issues = new List<string>();
        var byCode = tasks.GroupBy(t => t.Code).ToDictionary(g => g.Key, g => g.First());
        var names = people.Concat(tasks.Select(t => t.Assignee)).OfType<string>()
            .Select(p => p.Trim()).Where(p => p.Length > 0 && !Pronouns.Contains(p.ToLowerInvariant()))
            .Distinct().ToList();
        var todayDd = today.ToString("dd/MM", CultureInfo.InvariantCulture);
        bool Same(string? a, string b) => a is not null && Norm(a) == Norm(b);
        var questionCodes = Codes(question);
        // Việc được nhắc tới: theo mã TF-…, hoặc theo đầu tên việc (AI hay nhắc tên thay vì mã)
        var keys = tasks.Where(t => t.Title is not null).GroupBy(t => TitleKey(t.Title!))
            .Where(g => g.Count() == 1 && (g.Key.Split(' ').Length >= 3 || g.Key.Length >= 12))
            .ToDictionary(g => g.Key, g => g.First().Code);
        List<int> Mentioned(string text)
        {
            var plain = " " + Regex.Replace(Norm(text), @"[^\p{L}\p{N}]+", " ") + " ";
            return Codes(text).Concat(keys.Where(k => plain.Contains(" " + k.Key + " ")).Select(k => k.Value)).Distinct().ToList();
        }

        foreach (var c in Codes(answer))
            if (!byCode.ContainsKey(c) && !questionCodes.Contains(c))
                issues.Add($"TF-{c} không có trong danh sách việc đang mở của nhóm");

        var asked = questionCodes.Count > 0 ? new List<string>() : PeopleIn(question, names);
        if (asked.Count == 1)
            foreach (var c in Mentioned(answer))
                if (byCode.TryGetValue(c, out var t) && !Same(t.Assignee, asked[0]))
                    issues.Add($"TF-{c} không phải việc của {asked[0]} (người làm: {t.Assignee ?? "chưa giao"})");

        foreach (var clause in ClauseSplit.Split(answer))
        {
            var codes = Mentioned(clause);
            if (codes.Count != 1 || !byCode.TryGetValue(codes[0], out var t)) continue;
            foreach (Match d in Date.Matches(clause))
            {
                var dd = Dd($"{d.Groups[1].Value}/{d.Groups[2].Value}");
                if (dd != t.Due && dd != todayDd) issues.Add($"hạn của TF-{t.Code} là {t.Due}, không phải {dd}");
            }
            if (asked.Count != 1)
                foreach (var p in PeopleIn(clause, names))
                    if (!Same(t.Assignee, p))
                        issues.Add($"{p} không làm TF-{t.Code} (người làm: {t.Assignee ?? "chưa giao"})");
        }
        return issues.Distinct().ToList();
    }

    /// <summary>Tên đầy đủ (bỏ dấu cũng nhận) hoặc tên gọi nếu chỉ một người trùng; tên một chữ phải đúng dấu
    /// ("mình" bỏ dấu thành "minh", trùng tên gọi của "Anh Minh").</summary>
    public static List<string> PeopleIn(string text, IReadOnlyList<string> people)
    {
        var lower = text.ToLowerInvariant().Normalize(NormalizationForm.FormC);
        var plain = Norm(text);
        var full = people.Where(p => Norm(p).Contains(' ')
            ? Has(plain, Norm(p))
            : Has(lower, p.ToLowerInvariant().Normalize(NormalizationForm.FormC))).ToList();
        if (full.Count > 0) return full;
        var byGiven = people.Where(p => p.Trim().Contains(' ')
            && Has(lower, p.ToLowerInvariant().Normalize(NormalizationForm.FormC).Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1])).ToList();
        return byGiven.Count == 1 ? byGiven : new List<string>();
    }

    public static string RetryNote(IEnumerable<string> issues) =>
        "LƯU Ý: câu trả lời trước của bạn có chỗ không khớp dữ liệu: " + string.Join("; ", issues) +
        ". Hãy trả lời lại, chỉ dùng đúng mã việc, tên người và ngày có trong CÔNG VIỆC CỦA NHÓM.";

    public static string UnsureText(IReadOnlyList<string> issues) =>
        "Mình chưa trả lời chắc chắn được câu này (AI nhắc tới thông tin không khớp dữ liệu: " +
        string.Join("; ", issues.Take(2)) + "). Bạn thử hỏi cụ thể hơn, ví dụ \"@AI TaskFlow hạn của TF-… là ngày nào?\" " +
        "hoặc \"@AI TaskFlow Huy đang làm những việc gì?\", mình sẽ trả lời từ dữ liệu thật.";

    /// <summary>Đầu tên việc: 4 chữ đầu nếu tên từ 5 chữ, không thì 3 chữ ("lập kế hoạch" quá chung).</summary>
    private static string TitleKey(string title)
    {
        var words = Norm(title).Split(' ');
        return string.Join(' ', words.Take(words.Length >= 5 ? 4 : 3));
    }

    private static List<int> Codes(string s) =>
        Code.Matches(s).Select(m => int.Parse(m.Groups[1].Value)).Distinct().ToList();

    private static string Dd(string d)
    {
        var parts = d.Split('/');
        return $"{parts[0].PadLeft(2, '0')}/{parts[1].PadLeft(2, '0')}";
    }

    private static bool Has(string hay, string words) =>
        words.Length >= 2 && Regex.IsMatch(hay, $@"(^|[^\p{{L}}\p{{N}}]){Regex.Escape(words)}([^\p{{L}}\p{{N}}]|$)");

    /// <summary>Bỏ dấu, chữ thường, gộp khoảng trắng (giống normalizeText ở frontend).</summary>
    private static string Norm(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return Regex.Replace(sb.ToString().Replace('đ', 'd').Replace('Đ', 'd').ToLowerInvariant(), @"\s+", " ").Trim();
    }
}
