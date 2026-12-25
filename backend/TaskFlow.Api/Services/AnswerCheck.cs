using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TaskFlow.Api.Services;

/// <summary>
/// Soát câu trả lời của AI trong kênh nhóm trước khi bot lưu vào kênh (model 4B hay bịa):
/// mã TF-… không có trong danh sách việc đã gửi; hỏi về một người mà kể việc của người khác;
/// một câu nói về đúng một việc mà ghi ngày khác hạn thật hoặc gắn tên người không làm việc đó;
/// ghi tên việc ngay sau mã ("TF-11 «…»", "TF-11 là việc …") mà không khớp tên thật.
/// Cùng quy tắc với frontend: features/workspace/assistant/answerCheck.ts.
/// </summary>
public static class AnswerCheck
{
    public record TaskFact(int Code, string Due, string? Assignee, string? Title = null, string? Status = null);

    // Dòng việc do frontend dựng (groupAiService.tasksContext): "- TF-159 | tên | trạng thái | còn 1 ngày (hạn 18/12) | Minh Khoa"
    private static readonly Regex TaskLine = new(@"^\s*-\s*TF-(\d+)\s*\|\s*([^|]+?)\s*\|\s*([^|]+?)\s*\|.*\(hạn (\d{1,2}/\d{1,2})\)\s*\|\s*([^|]+?)\s*$", RegexOptions.Multiline);
    private static readonly Regex Code = new(@"\bTF-?\s?(\d+)\b", RegexOptions.IgnoreCase);
    private static readonly Regex Date = new(@"\b(\d{1,2})/(\d{1,2})(?:/\d{2,4})?\b");
    /// <summary>Đầu dòng kế hoạch "- thứ Bảy 26/12: …": là ngày làm, không phải hạn của việc.</summary>
    private static readonly Regex PlanDay = new(
        @"^[\s\-•*]*(?:(?:hôm nay|ngày mai|ngày|thứ\s+\p{L}+|chủ nhật|t[2-7]|cn)[\s,(]*)*(\d{1,2})/(\d{1,2})(?:/\d{2,4})?\)?\**\s*(?:\([^)\d]*\)\s*)?[:–-]", RegexOptions.IgnoreCase);
    private static readonly Regex ClauseSplit = new(@"\n|(?<=[.;!?])\s+");
    private const string CodeItem = @"TF-?\s?\d+(?:\s*\([^)]*\))?";
    // Cụm mã việc (có thể kèm tên trong ngoặc) rồi "do/của/giao cho" + tên người
    private static readonly Regex Owned = new($@"((?:{CodeItem}\s*(?:,|và)\s*)+{CodeItem})\s+(?:đều\s+)?(?:do|của|thuộc về|giao cho)\s+([^.,;:!?\n]+)", RegexOptions.IgnoreCase);
    private static readonly HashSet<string> Pronouns = new() { "bạn", "tôi", "mình", "anh", "chị", "em", "ai", "khách", "nhóm" };

    public static List<TaskFact> ParseTasks(string? tasks)
    {
        if (string.IsNullOrWhiteSpace(tasks)) return new();
        return TaskLine.Matches(tasks)
            .Select(m => new TaskFact(int.Parse(m.Groups[1].Value), Dd(m.Groups[4].Value),
                m.Groups[5].Value is "chưa giao" ? null : m.Groups[5].Value.Trim(), m.Groups[2].Value.Trim(), m.Groups[3].Value.Trim()))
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
        // Không trích lại tên AI ghi: lỗi này có thể hiện cho cả nhóm (UnsureText), mà tên đó có thể lấy từ tin nhắn lạ
        foreach (var t in byCode.Values)
            if (t.Title is { Length: > 0 } title && WrongTitle(answer, t.Code, title))
                issues.Add($"TF-{t.Code} tên là «{title}», AI ghi sai tên việc");

        var asked = questionCodes.Count > 0 ? new List<string>() : PeopleIn(question, names);
        if (asked.Count == 1)
            foreach (var c in Mentioned(answer))
                if (byCode.TryGetValue(c, out var t) && !Same(t.Assignee, asked[0]))
                    issues.Add($"TF-{c} không phải việc của {asked[0]} (người làm: {t.Assignee ?? "chưa giao"})");

        foreach (var clause in ClauseSplit.Split(answer))
        {
            var codes = Mentioned(clause);
            if (codes.Count != 1 || !byCode.TryGetValue(codes[0], out var t)) continue;
            var plan = PlanDay.Match(clause);
            if (plan.Success && t.Due.Length > 0)
            {
                var day = Dd($"{plan.Groups[1].Value}/{plan.Groups[2].Value}");
                // Người dùng tự nêu ngày xa hơn ("thi ngày 02/01") thì được xếp tới ngày đó
                var askedLater = Date.Matches(question).Any(m => DaysLeft(day, Dd($"{m.Groups[1].Value}/{m.Groups[2].Value}")) >= 0);
                if (!askedLater && DaysLeft(todayDd, t.Due) >= 0 && DaysLeft(t.Due, day) > 0) issues.Add($"TF-{t.Code} hạn {t.Due}, không xếp sang {day}");
            }
            foreach (Match d in Date.Matches(plan.Success ? clause[plan.Length..] : clause))
            {
                var dd = Dd($"{d.Groups[1].Value}/{d.Groups[2].Value}");
                if (t.Due.Length == 0) { if (dd != todayDd) issues.Add($"TF-{t.Code} chưa đặt hạn, không phải {dd}"); }
                else if (dd != t.Due && dd != todayDd) issues.Add($"hạn của TF-{t.Code} là {t.Due}, không phải {dd}");
            }
            if (t.Status is not null && StatusClaim(clause, t.Status) is { } claim)
                issues.Add($"TF-{t.Code} đang ở trạng thái {t.Status}, không phải {claim}");
            if (t.Due.Length > 0 && TimeClaim(clause, t.Due, todayDd, (7 - (int)today.DayOfWeek) % 7) is { } time)
                issues.Add($"TF-{t.Code} {time}");
            if (asked.Count != 1)
                foreach (var p in PeopleIn(clause, names))
                    if (!Same(t.Assignee, p))
                        issues.Add($"{p} không làm TF-{t.Code} (người làm: {t.Assignee ?? "chưa giao"})");
        }
        // "TF-157 và TF-162 do Minh Khoa…": mọi mã trong cụm phải là việc của người đó
        if (asked.Count != 1)
            foreach (Match m in Owned.Matches(answer))
            {
                var owner = m.Groups[2].Value.ToLowerInvariant();
                var who = PeopleIn(m.Groups[2].Value, names).FirstOrDefault(p =>
                    new[] { p, p.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1] }
                        .Any(w => owner.StartsWith(w.ToLowerInvariant())));
                if (who is null) continue;
                foreach (var c in Codes(m.Groups[1].Value))
                    if (byCode.TryGetValue(c, out var t) && !Same(t.Assignee, who))
                        issues.Add($"{who} không làm TF-{c} (người làm: {t.Assignee ?? "chưa giao"})");
            }
        return issues.Distinct().ToList();
    }

    // Tên việc AI gắn ngay sau mã: "TF-11 «123»", "TF-11 (“123”)", "TF-11 là việc viết truyện ngắn…"
    private static Regex QuotedTitle(int code) =>
        new($@"\bTF-?\s?{code}\b\s*\(?\s*[«""“]([^»""”\n]{{1,80}})[»""”]", RegexOptions.IgnoreCase);
    private static Regex NamedTitle(int code) =>
        new($@"\bTF-?\s?{code}\b\s*(?:là|:|–|-)\s*(?:(?:một|1)\s+)?(?:việc|công việc|nhiệm vụ|task)\s+([^,.;:!?\n(]+)", RegexOptions.IgnoreCase);
    // "TF-157 là việc gấp nhất / của Huy / cần làm ngay": nói về việc, không phải tên việc
    private static readonly Regex Describes = new(
        @"^(gap|quan trong|can|nen|dang|da|uu tien|co|duy nhat|cua|do|chua|sap|con|cuoi|dau|tiep|kho|de|lon|nho|moi|cu|tre|het|qua|it|nhieu|" +
        @"lien quan|chinh|phu|nay|kia|ban|minh|toi|nhom|duoc|bi|phai|se|cung|rat|hon|nhat|hien|vua|kem|thu|ma|ve|trong|cho|duoi|tren)\b");

    // Phần sau tên việc: "server chat của Huy Nguyễn", "báo cáo hạn 23/12"
    private static readonly Regex TitleTail = new(@"\s(?:của|do|thuộc|giao cho|hạn|đang|đã|còn|vì|nên|cần)\s", RegexOptions.IgnoreCase);

    /// <summary>Câu trả lời ghi tên việc ngay sau mã TF-<paramref name="code"/> mà không khớp tên thật.</summary>
    public static bool WrongTitle(string answer, int code, string title)
    {
        var claims = QuotedTitle(code).Matches(answer).Select(m => m.Groups[1].Value)
            .Concat(NamedTitle(code).Matches(answer).Select(m => TitleTail.Split(m.Groups[1].Value)[0])
                .Where(c => !Describes.IsMatch(Norm(c))));
        return claims.Any(c => !TitleMatches(c, title));
    }

    /// <summary>Hai tên chỉ cùng một việc: chứa nhau, hoặc ít nhất nửa số từ (của tên ngắn hơn) trùng nhau.</summary>
    public static bool TitleMatches(string claim, string title)
    {
        static string Clean(string x) => Regex.Replace(Norm(x), @"[^\p{L}\p{N}]+", " ").Trim();
        static HashSet<string> Words(string x) => x.Split(' ').Where(w => w.Length >= 2 || w.All(char.IsDigit)).ToHashSet();
        var (c, t) = (Clean(claim), Clean(title));
        if (c.Length == 0 || t.Length == 0 || c.Contains(t) || t.Contains(c)) return true;
        var (cw, tw) = (Words(c), Words(t));
        if (cw.Count == 0 || tw.Count == 0) return true;
        return (double)cw.Intersect(tw).Count() / Math.Min(cw.Count, tw.Count) >= 0.5;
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

    /// <summary>Câu khẳng định trạng thái trái với dữ liệu (đã xong / chờ duyệt / chưa bắt đầu); bỏ qua "đang làm"
    /// vì "Huy đang làm TF-157" thường chỉ có nghĩa là phụ trách.</summary>
    public static string? StatusClaim(string clause, string status)
    {
        var s = Norm(status);
        // Bỏ phủ định và lời khuyên ("chưa xong", "gửi chờ duyệt", "chuyển sang chờ duyệt")
        var t = " " + Regex.Replace(Norm(clause), @"[^\p{L}\p{N}]+", " ") + " ";
        t = Regex.Replace(t, " chua (xong|hoan tat|hoan thanh) ", " ");
        t = Regex.Replace(t, " (gui|nop|chuyen sang|de|roi) cho duyet ", " ");
        if (Regex.IsMatch(t, " (da xong|xong roi|da hoan tat|da hoan thanh|trang thai hoan tat) ") && s != "hoan tat") return "đã xong";
        if (Regex.IsMatch(t, " cho (duyet|ban duyet|toi duyet) ") && s != "cho duyet") return "chờ duyệt";
        if (t.Contains(" chua bat dau ") && s != "can lam") return "chưa bắt đầu";
        return null;
    }

    /// <summary>Câu nói về thời hạn trái với dữ liệu: "đã hết hạn" khi chưa trễ, "hạn hôm nay/ngày mai" khi không phải.</summary>
    /// <param name="toSunday">Số ngày từ hôm nay tới Chủ nhật tuần này, để bắt câu xếp việc hạn tuần này sang tuần sau.</param>
    public static string? TimeClaim(string clause, string due, string today, int? toSunday = null)
    {
        var t = " " + Regex.Replace(Norm(clause), @"[^\p{L}\p{N}]+", " ") + " ";
        var left = DaysLeft(today, due);
        const string dueWord = "(han|han chot|het han|den han|chot)( la| vao)?";
        if (Regex.IsMatch(t, " (da het han|da qua han|da tre han|bi tre han|dang tre han|da bi tre) ") && left >= 0)
            return $"chưa trễ hạn (hạn {due})";
        if (Regex.IsMatch(t, $" {dueWord} hom nay ") && left != 0) return $"hạn là {due}, không phải hôm nay";
        if (Regex.IsMatch(t, $" {dueWord} ngay mai ") && left != 1) return $"hạn là {due}, không phải ngày mai";
        // "làm TF-30 vào tuần tới" khi hạn ngay tuần này; bỏ qua lời dặn "đừng để sang tuần sau"
        if (toSunday is int s && left >= 0 && left <= s && Regex.IsMatch(t, " tuan (toi|sau) ")
            && !Regex.IsMatch(t, " (dung|khong|tranh|truoc) "))
            return $"có hạn {due} ngay trong tuần này, không để sang tuần sau";
        return null;
    }

    /// <summary>Số ngày từ hôm nay tới hạn, cả hai dạng dd/mm (qua năm mới vẫn đúng).</summary>
    private static int DaysLeft(string today, string due)
    {
        static int Day(string dm) { var p = dm.Split('/'); return new DateTime(2001, int.Parse(p[1]), int.Parse(p[0])).DayOfYear; }
        var n = Day(due) - Day(today);
        return n > 182 ? n - 365 : n < -182 ? n + 365 : n;
    }

    public static string RetryNote(IEnumerable<string> issues) =>
        "LƯU Ý: câu trả lời trước của bạn có chỗ không khớp dữ liệu: " + string.Join("; ", issues) +
        ". Hãy trả lời lại, chỉ dùng đúng mã việc, tên người và ngày có trong CÔNG VIỆC CỦA NHÓM.";

    public static string UnsureText() =>
        "Mình chưa trả lời chắc chắn được câu này vì có chỗ không khớp dữ liệu công việc. Bạn thử hỏi cụ thể hơn, ví dụ \"@AI TaskFlow việc nào sắp đến hạn?\" " +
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
    public static string Norm(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return Regex.Replace(sb.ToString().Replace('đ', 'd').Replace('Đ', 'd').ToLowerInvariant(), @"\s+", " ").Trim();
    }
}
