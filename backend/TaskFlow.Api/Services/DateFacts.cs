using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TaskFlow.Api.Services;

/// <summary>
/// Tính sẵn mọi ngày được nhắc trong câu hỏi (thứ, còn mấy ngày, âm lịch, ngày lễ, khoảng cách, tuần, tháng) để đưa cho AI:
/// thử thật thì model tự tính hay sai (rằm tháng Giêng, giỗ Tổ, thứ của ngày cũ). AI chỉ việc đọc số và viết câu trả lời.
/// </summary>
public static class DateFacts
{
    /// <summary>Luật đi kèm khối số liệu trong lời dẫn cho AI.</summary>
    public const string Rule =
        "Câu hỏi về ngày tháng (thứ mấy, ngày mấy, còn bao lâu, âm lịch, ngày lễ, bao nhiêu ngày): đọc trong SỐ LIỆU NGÀY THÁNG, " +
        "đó là kết quả máy đã tính đúng, chép lại và KHÔNG tự tính lại; trả lời thẳng điều được hỏi trong 1-2 câu, không nhắc tới công việc. " +
        "Ngày không ghi năm thì hiểu là lần gần nhất hợp với câu hỏi. ";

    /// <summary>Một ngày đọc được trong câu. InYear khác null: ngày không ghi năm, cho biết ngày đó rơi vào đâu trong từng năm.</summary>
    private sealed record Point(int At, int End, string Label, DateOnly Date, Func<int, DateOnly?>? InYear = null);

    private sealed record Span(string Label, DateOnly From, DateOnly To);

    private static readonly (string Pattern, string Name, bool Lunar, int Day, int Month)[] Holidays =
    {
        (@"(tet|nam moi) (duong( lich)?|tay)", "Tết Dương lịch", false, 1, 1),
        ("thanh lap dang", "Ngày thành lập Đảng Cộng sản Việt Nam", false, 3, 2),
        ("valentine|le tinh nhan", "Valentine", false, 14, 2),
        ("thay thuoc", "Ngày Thầy thuốc Việt Nam", false, 27, 2),
        ("quoc te phu nu", "Quốc tế Phụ nữ", false, 8, 3),
        ("thanh lap doan", "Ngày thành lập Đoàn TNCS Hồ Chí Minh", false, 26, 3),
        ("ca thang tu", "Cá tháng Tư", false, 1, 4),
        ("giai phong mien nam|thong nhat dat nuoc", "Giải phóng miền Nam, thống nhất đất nước", false, 30, 4),
        ("quoc te lao dong", "Quốc tế Lao động", false, 1, 5),
        ("dien bien phu", "Chiến thắng Điện Biên Phủ", false, 7, 5),
        ("sinh nhat bac", "Ngày sinh Chủ tịch Hồ Chí Minh", false, 19, 5),
        ("thieu nhi", "Quốc tế Thiếu nhi", false, 1, 6),
        ("thuong binh", "Ngày Thương binh Liệt sĩ", false, 27, 7),
        ("cach mang thang (tam|8)", "Cách mạng tháng Tám", false, 19, 8),
        ("quoc khanh", "Quốc khánh", false, 2, 9),
        ("giai phong thu do", "Giải phóng Thủ đô", false, 10, 10),
        ("doanh nhan", "Ngày Doanh nhân Việt Nam", false, 13, 10),
        ("phu nu viet nam", "Ngày Phụ nữ Việt Nam", false, 20, 10),
        ("halloween", "Halloween", false, 31, 10),
        ("phap luat viet nam", "Ngày Pháp luật Việt Nam", false, 9, 11),
        ("nha giao|hien chuong", "Ngày Nhà giáo Việt Nam", false, 20, 11),
        ("van hoa viet nam", "Ngày Văn hóa Việt Nam", false, 24, 11),
        ("quan doi nhan dan", "Ngày thành lập Quân đội nhân dân Việt Nam", false, 22, 12),
        ("noel|giang sinh", "Giáng sinh (Noel)", false, 25, 12),
        ("giao thua|tat nien", "Giao thừa Tết Nguyên đán", true, 0, 1),
        (@"ong (cong|tao)", "Ông Công ông Táo", true, 23, 12),
        (@"tet( nguyen dan| am( lich)?| ta| co truyen)?(?! (duong|tay|trung thu|doan|thieu|nguyen tieu))|nguyen dan", "Mùng 1 Tết Nguyên đán", true, 1, 1),
        ("nguyen tieu", "Rằm tháng Giêng (Nguyên tiêu)", true, 15, 1),
        ("han thuc", "Tết Hàn thực", true, 3, 3),
        ("gio to|hung vuong", "Giỗ Tổ Hùng Vương", true, 10, 3),
        ("phat dan", "Lễ Phật đản", true, 15, 4),
        ("doan ngo", "Tết Đoan ngọ", true, 5, 5),
        ("that tich", "Thất tịch", true, 7, 7),
        ("vu lan|xa toi vong nhan", "Lễ Vu lan", true, 15, 7),
        ("trung thu", "Tết Trung thu", true, 15, 8),
    };

    private static readonly Dictionary<string, int> Words = new()
    {
        ["mot"] = 1, ["hai"] = 2, ["ba"] = 3, ["bon"] = 4, ["nam"] = 5, ["sau"] = 6, ["bay"] = 7, ["tam"] = 8, ["chin"] = 9, ["muoi"] = 10,
    };
    private static readonly string[] Weekdays = { "Chủ nhật", "thứ Hai", "thứ Ba", "thứ Tư", "thứ Năm", "thứ Sáu", "thứ Bảy" };
    private const string Weekday = @"(?:thu ?(hai|ba|tu|nam|sau|bay|[2-7])|(chu nhat|cn))\b";

    /* ---------------- Dùng chung ---------------- */

    /// <summary>Số liệu cho AI: hai dòng đầu luôn có (hôm nay, Tết), sau đó là các ngày được nhắc trong câu hỏi.</summary>
    public static string For(string question, DateOnly today)
    {
        var sb = new StringBuilder()
            .Append($"Hôm nay: {Full(today)}, {Lunar(today)}; tuần này {WeekText(today)}.\n")
            .Append(GroupAssistant.TetNote(today.ToDateTime(TimeOnly.MinValue)));
        // Câu quá dài (dán cả đoạn văn): chỉ đọc phần cuối, nơi có câu hỏi
        var q = Clean(question.Length > 600 ? question[^600..] : question);
        if (q.Length == 0) return sb.ToString();
        var lines = new List<string>();
        try
        {
            var points = Points(q, today, lines);
            lines.AddRange(points.Take(6).Select(p => Line(p, q, today)));
            for (var i = 0; i + 1 < Math.Min(points.Count, 5); i++) lines.Add(Between(points[i], points[i + 1]));
            lines.AddRange(Spans(q, today).Select(s => $"{s.Label}: {RangeText(s)}"));
            lines.AddRange(Months(q, today));
            lines.AddRange(Years(q, today));
            if (Regex.IsMatch(q, @"\b(ngay|nghi|ky|dip|lich) le\b|\ble (gi|nao|gan)\b|\bngay nghi\b|\bduoc nghi\b|\blich nghi\b")) lines.Add(HolidayList(q, today));
        }
        catch (ArgumentOutOfRangeException)
        {
            // Ngày vượt khỏi lịch (năm 9999, 99999 ngày nữa): bỏ phần tính sẵn, AI tự nói là không tính được
        }
        foreach (var l in lines.Distinct()) sb.Append("\n- ").Append(l);
        return sb.ToString();
    }

    /// <summary>Khoảng ngày câu hỏi nhắm tới ("mai", "tuần sau", "7 ngày tới", "trước 5/1", "từ 29/12 đến 5/1"); null nếu câu không nói ngày nào.</summary>
    public static (DateOnly From, DateOnly To, string Label)? Window(string question, DateOnly today)
    {
        var q = Clean(question);
        try
        {
            if (Regex.Match(q, @"(?<!sau |hon )\b(\d{1,3}|mot|hai|ba|bon|nam|sau|bay|tam|chin|muoi) (ngay|tuan) toi\b|\btrong (?:vong )?(\d{1,3}) (ngay|tuan)( nua)?\b") is { Success: true } n)
            {
                var (count, unit) = n.Groups[1].Success ? (n.Groups[1].Value, n.Groups[2].Value) : (n.Groups[3].Value, n.Groups[4].Value);
                var c = Number(count);
                return (today, today.AddDays(c * (unit == "tuan" ? 7 : 1)), $"trong {c} {(unit == "tuan" ? "tuần" : "ngày")} tới (tính cả hôm nay)");
            }
            var points = Points(q, today, []);
            if (points.Count >= 2 && Regex.IsMatch(q, @"\btu\b.*\b(den|toi)\b"))
            {
                var (a, b) = Order(points[0], points[1]);
                return (a, b, $"từ {Short(a)} đến {Short(b)}");
            }
            if (points.Count > 0)
            {
                var p = points[0];
                var before = q[..p.At].TrimEnd();
                var date = $"{Full(p.Date)[..^5]}";
                if (Regex.IsMatch(before, @"\btruoc( ngay)?$")) return (DateOnly.MinValue, p.Date.AddDays(-1), $"trước {date}");
                if (Regex.IsMatch(before, @"\bsau( ngay)?$")) return (p.Date.AddDays(1), DateOnly.MaxValue, $"sau {date}");
                if (Regex.IsMatch(before, @"\b(den|toi)( het)?( ngay)?$")) return (today, p.Date, $"từ hôm nay đến {date}");
                return (p.Date, p.Date, p.Label is "Ngày mai" or "Ngày kia" or "Hôm qua" or "Hôm kia" or "Hôm nay"
                    ? $"{p.Label.ToLowerInvariant()} ({date})" : date);
            }
            if (Spans(q, today).FirstOrDefault() is { } s)
                return s.Label == "Tuần này" ? (today, s.To, $"trong tuần này (tới Chủ nhật {Short(s.To)})")
                    : (s.From, s.To, $"trong {s.Label.ToLowerInvariant()} ({Short(s.From)} – {Short(s.To)})");
            if (Regex.Match(q, @"\bthang (\d{1,2})\b") is { Success: true } m && int.Parse(m.Groups[1].Value) is >= 1 and <= 12 and var month)
            {
                var first = new DateOnly(month < today.Month ? today.Year + 1 : today.Year, month, 1);
                return (first, first.AddMonths(1).AddDays(-1), $"trong tháng {first:MM/yyyy}");
            }
        }
        catch (ArgumentOutOfRangeException) { }
        return null;
    }

    /* ---------------- Đọc câu ---------------- */

    private static string Clean(string s) =>
        Regex.Replace(Regex.Replace(AnswerCheck.Norm(s), @"[^\p{L}\p{N}/.-]+|\.(?!\d)", " "), @"\s+", " ").Trim();

    private static int Number(string s) => Words.TryGetValue(s, out var n) ? n : int.Parse(s, CultureInfo.InvariantCulture);

    private static int WeekdayOf(Group name) => !name.Success ? 7 : name.Value switch
    {
        "hai" or "2" => 1, "ba" or "3" => 2, "tu" or "4" => 3, "nam" or "5" => 4, "sau" or "6" => 5, _ => 6,
    };

    private static DateOnly Monday(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    /// <summary>Tuần/tháng/năm "này, sau, tới, trước…" cách hiện tại mấy đơn vị; chữ trống là này.</summary>
    private static int Shift(string word) => word.Trim() switch { "sau" or "toi" or "ke" => 1, "truoc" or "qua" or "ngoai" or "roi" => -1, _ => 0 };

    private static DateOnly? Solar(int day, int month, int year) =>
        year is >= 1 and <= 9998 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new DateOnly(year, month, day) : null;

    private static DateOnly? LunarDate(int day, int month, int year) =>
        year is < 1800 or > 2199 ? null : day == 0 ? VietLunar.ToSolar(1, 1, year)?.AddDays(-1) : VietLunar.ToSolar(day, month, year);

    /// <summary>Năm nói rõ trong câu ("năm 2028", "năm sau"); null nếu không nói.</summary>
    private static int? Year(string q, DateOnly today)
    {
        if (Regex.Match(q, @"\bnam (\d{4})\b|(?<![\d/])((?:19|20)\d{2})\b") is { Success: true } y)
            return int.Parse(y.Groups[1].Success ? y.Groups[1].Value : y.Groups[2].Value);
        return Regex.Match(q, @"(?<!\d |thu )\bnam (nay|sau|toi|ngoai|truoc)\b") is { Success: true } r ? today.Year + Shift(r.Groups[1].Value) : null;
    }

    private static List<Point> Points(string q, DateOnly today, List<string> notes)
    {
        var found = new List<Point>();
        var year = Year(q, today);
        bool Free(int at, int end) => found.All(p => end <= p.At || at >= p.End);
        void Add(Match m, string label, DateOnly date, Func<int, DateOnly?>? inYear = null)
        {
            if (Free(m.Index, m.Index + m.Length)) found.Add(new Point(m.Index, m.Index + m.Length, label, date, inYear));
        }
        // Ngày không ghi năm: theo năm nói trong câu, không nói thì lần sắp tới
        void AddYearly(Match m, string label, Func<int, DateOnly?> inYear, int? own = null)
        {
            if ((own ?? year) is int y) { if (inYear(y) is { } fixedDate) Add(m, label, fixedDate); return; }
            if (Next(inYear, today) is { } next) Add(m, label, next, inYear);
        }
        void Each(string pattern, Action<Match> read) { foreach (Match m in Regex.Matches(q, pattern)) read(m); }

        var lunarAsked = Regex.IsMatch(q, @"\bam( lich)?\b");
        void DayMonth(Match m, int d, int mo, string yearText, bool lunar)
        {
            int? own = yearText.Length == 0 ? null : int.Parse(yearText) is var y && yearText.Length == 2 ? 2000 + y : y;
            var text = $"{d}/{mo}{(own is int o ? $"/{o}" : "")}";
            if (!lunar && Enumerable.Range(2000, 4).All(any => Solar(d, mo, any) is null)) { notes.Add($"Ngày {text} không có trong lịch dương."); if (!lunarAsked) return; }
            if (!lunar) AddYearly(m, text, y2 => Solar(d, mo, y2), own);
            // "20/1 âm lịch là ngày mấy": đọc theo cả hai lịch, AI chọn theo câu hỏi
            if (lunar) AddYearly(m, $"{text} âm lịch", y2 => LunarDate(d, mo, y2), own);
            else if (lunarAsked && Next(y2 => LunarDate(d, mo, own ?? year ?? y2), own is null && year is null ? today : DateOnly.MinValue) is { } solar)
                notes.Add($"Nếu {text} là ngày âm lịch: {Full(solar)} dương lịch, {Relative(solar, today, false)}.");
        }

        Each(@"(?<![\d/.])(\d{1,2}) ?([/.-]) ?(\d{1,2})(?: ?[/.-] ?(\d{4}|\d{2}))?(?![\d/])( am\b)?", m =>
        {
            // "3-5 ngày", "2.5 giờ" không phải ngày tháng
            if (m.Groups[2].Value != "/" && !m.Groups[4].Success && !Regex.IsMatch(q[..m.Index], @"\bngay $")) return;
            DayMonth(m, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[3].Value), m.Groups[4].Value, m.Groups[5].Success);
        });
        Each(@"\b(mung |mong )?(\d{1,2}) thang (\d{1,2}|gieng|chap)\b(?! (?:nua|toi|sau|truoc))(?: nam (\d{4}))?( am\b)?", m =>
        {
            var mo = m.Groups[3].Value switch { "gieng" => 1, "chap" => 12, var x => int.Parse(x) };
            DayMonth(m, int.Parse(m.Groups[2].Value), mo, m.Groups[4].Value, m.Groups[1].Success || m.Groups[5].Success || !char.IsDigit(m.Groups[3].Value[0]));
        });
        Each(@"\bram thang (\d{1,2}|gieng|chap)\b", m =>
        {
            var mo = m.Groups[1].Value switch { "gieng" => 1, "chap" => 12, var x => int.Parse(x) };
            AddYearly(m, $"Rằm tháng {(mo == 1 ? "Giêng" : mo == 12 ? "Chạp" : mo)}", y => LunarDate(15, mo, y));
        });
        Each(@"\b(?:mung|mong) (\d{1,2}) tet\b", m => AddYearly(m, $"Mùng {m.Groups[1].Value} Tết", y => LunarDate(int.Parse(m.Groups[1].Value), 1, y)));
        Each(@"\bram\b", m => { for (var d = today; ; d = d.AddDays(1)) if (VietLunar.FromSolar(d).Day == 15) { Add(m, "Ngày rằm sắp tới", d); return; } });
        foreach (var h in Holidays)
            Each($@"\b(?:{h.Pattern})\b", m => AddYearly(m, h.Name, y => h.Lunar ? LunarDate(h.Day, h.Month, y) : Solar(h.Day, h.Month, y)));

        Each(@"\bhom nay\b|(?<=\b(?:den|toi) )(?:nay|gio|bay gio)\b", m => Add(m, "Hôm nay", today));
        Each(@"\b(?:hom|bua) qua\b", m => Add(m, "Hôm qua", today.AddDays(-1)));
        Each(@"\b(?:hom|bua) kia\b", m => Add(m, "Hôm kia", today.AddDays(-2)));
        Each(@"\bngay (?:kia|mot)\b", m => Add(m, "Ngày kia", today.AddDays(2)));
        Each(@"\b(?:ngay )?mai\b", m => Add(m, "Ngày mai", today.AddDays(1)));
        Each(Weekday + @"(?: (?:cua )?(tuan )?(nay|sau|toi|truoc|qua|roi)\b(?! \d))?", m =>
        {
            var want = WeekdayOf(m.Groups[1]);
            var word = m.Groups[4].Value;
            var date = Monday(today).AddDays(want - 1 + (m.Groups[3].Success ? 7 * Shift(word) : 0));
            if (!m.Groups[3].Success && date < today && Shift(word) >= 0) date = date.AddDays(7);
            if (!m.Groups[3].Success && date >= today && Shift(word) < 0) date = date.AddDays(-7);
            var week = m.Groups[3].Success ? word switch { "nay" => " tuần này", "sau" or "toi" => " tuần sau", _ => " tuần trước" } : "";
            Add(m, Weekdays[want % 7] + week, date);
        });
        Each(@"\b(dau|giua|cuoi) (thang|nam)(?! \d)(?: (nay|sau|toi|truoc|ngoai))?\b", m =>
        {
            var shift = Shift(m.Groups[3].Value);
            var isYear = m.Groups[2].Value == "nam";
            var first = isYear ? new DateOnly(today.Year + shift, 1, 1) : new DateOnly(today.Year, today.Month, 1).AddMonths(shift);
            var last = (isYear ? first.AddYears(1) : first.AddMonths(1)).AddDays(-1);
            var (label, date) = m.Groups[1].Value switch { "dau" => ("Đầu", first), "cuoi" => ("Cuối", last), _ => ("Giữa", isYear ? first.AddMonths(6) : first.AddDays(14)) };
            Add(m, $"{label} {(isYear ? $"năm {first.Year}" : $"tháng {first:MM/yyyy}")}", date);
        });
        Each(@"\bngay (\d{1,2})\b(?: thang (nay|sau|toi|truoc))?(?! ?[/.-] ?\d| (?:thang|ngay|gio|tuan) ?\d?)", m =>
        {
            var d = int.Parse(m.Groups[1].Value);
            if (d is < 1 or > 31) return;
            var month = new DateOnly(today.Year, today.Month, 1).AddMonths(Shift(m.Groups[2].Value));
            while (Solar(d, month.Month, month.Year) is not { } date || !m.Groups[2].Success && date < today) month = month.AddMonths(1);
            Add(m, $"Ngày {d}", Solar(d, month.Month, month.Year)!.Value);
        });

        // "10 ngày nữa", "3 ngày trước Tết", "20/1 cộng 2 tuần", "sau 5/1 10 ngày"
        var derived = new List<Point>();
        Each(@"\b(\d{1,5}|mot|hai|ba|bon|nam|sau|bay|tam|chin|muoi|nua) (ngay|hom|tuan|thang|nam)( lam viec)?(?: (nua|toi|sau|truoc|qua|ke tu|tinh tu|tu))?\b", m =>
        {
            if (!Free(m.Index, m.Index + m.Length)) return;
            var unit = m.Groups[2].Value;
            var half = m.Groups[1].Value == "nua";
            if (half && unit != "thang" && unit != "nam") return;
            var n = half ? unit == "thang" ? 15 : 6 : Number(m.Groups[1].Value);
            if (half) unit = unit == "thang" ? "ngay" : "thang";
            var word = m.Groups[4].Value;
            var end = m.Index + m.Length;
            var next = word is "sau" or "truoc" or "ke tu" or "tinh tu" or "tu"
                ? found.Where(p => p.At >= end && Regex.IsMatch(q[end..p.At], @"^ (ngay |khi |tu |ke tu |cua )?$")).MinBy(p => p.At) : null;
            var prev = word.Length > 0 ? null : found.Where(p => p.End <= m.Index).MaxBy(p => p.End);
            int sign;
            // "bắt đầu từ 4/1 và làm trong 10 ngày": kể từ mốc đó
            var lasting = false;
            if (prev is not null)
            {
                var gap = q[prev.End..m.Index].Trim();
                var lead = q[..prev.At];
                lasting = Regex.IsMatch(gap, @"^((va|thi|roi|ma|lam|hoc|keo dai|mat|can|trong|het|trong vong) ?)+$");
                sign = lasting || gap is "cong" or "them" or "cong them" ? 1 : gap is "tru" or "lui" ? -1
                    : gap.Length > 0 ? 0 : Regex.IsMatch(lead, @"\bsau (ngay )?$") ? 1 : Regex.IsMatch(lead, @"\btruoc (ngay )?$") ? -1 : 0;
            }
            else sign = word is "truoc" or "qua" ? -1 : word.Length > 0 ? 1
                : Regex.IsMatch(q[..m.Index], @"\bsau $") ? 1 : Regex.IsMatch(q[..m.Index], @"\btruoc $") ? -1 : 0;
            if (sign == 0 || word is "ke tu" or "tinh tu" or "tu" && next is null) return;
            var from = next ?? prev;
            var start = from?.Date ?? today;
            var work = m.Groups[3].Success && unit is "ngay" or "hom" && m.Groups[3].Success;
            var date = work ? AddWorkdays(start, sign * Math.Min(n, 5000))
                : unit switch { "tuan" => start.AddDays(7 * sign * n), "thang" => start.AddMonths(sign * n), "nam" => start.AddYears(sign * n), _ => start.AddDays(sign * n) };
            var name = unit switch { "tuan" => "tuần", "thang" => "tháng", "nam" => "năm", _ => "ngày" };
            if (lasting)
            {
                // Ngày bắt đầu là ngày thứ nhất: làm 10 ngày làm việc từ thứ Hai 4/1 thì xong thứ Sáu 15/1
                derived.Add(new Point(m.Index, end, $"Kéo dài {n} {name}{(work ? " làm việc (thứ Hai–thứ Sáu)" : "")} từ {from!.Label} ({from.Date:dd/MM/yyyy}), ngày bắt đầu là ngày thứ nhất, thì ngày cuối là",
                    work ? AddWorkdays(start.AddDays(-1), n) : date.AddDays(-1)));
                return;
            }
            derived.Add(new Point(m.Index, end, $"{n} {name}{(work ? " làm việc (thứ Hai–thứ Sáu)" : "")} {(sign > 0 ? "sau" : "trước")} {(from is null ? "hôm nay" : $"{from.Label} ({from.Date:dd/MM/yyyy})")}", date));
        });
        // Mốc đã dùng để cộng trừ thì không cần dòng riêng nữa, trừ khi đó là ngày duy nhất
        if (derived.Count > 0) found = found.Where(p => p.Label == "Hôm nay" || !derived.Any(d => d.Label.Contains($"{p.Label} (", StringComparison.Ordinal))).ToList();
        found.AddRange(derived);
        // Chỉ có "hôm nay" thì dòng đầu đã đủ
        if (found.All(p => p.Label == "Hôm nay")) found.Clear();
        return found.OrderBy(p => p.At).ToList();
    }

    private static DateOnly? Next(Func<int, DateOnly?> inYear, DateOnly today) =>
        Enumerable.Range(Math.Max(today.Year, 2) - 1, 11).Select(inYear).FirstOrDefault(d => d >= today);

    private static DateOnly? Previous(Func<int, DateOnly?> inYear, DateOnly before) =>
        Enumerable.Range(0, 11).Select(i => inYear(before.Year + 1 - i)).FirstOrDefault(d => d < before);

    /// <summary>Hai mốc theo thứ tự thời gian: "từ 1/12 đến nay" thì 1/12 là ngày đã qua, "từ 20/12 đến 5/1" thì 5/1 là năm sau đó.</summary>
    private static (DateOnly A, DateOnly B) Order(Point a, Point b)
    {
        if (b.Date >= a.Date) return (a.Date, b.Date);
        if (b.InYear is not null && Next(b.InYear, a.Date) is { } later) return (a.Date, later);
        if (a.InYear is not null && Previous(a.InYear, b.Date) is { } earlier) return (earlier, b.Date);
        return (b.Date, a.Date);
    }

    private static IEnumerable<Span> Spans(string q, DateOnly today)
    {
        foreach (Match m in Regex.Matches(q, @"\b(cuoi )?tuan (nay|sau|toi|truoc|qua|roi)\b|\bcuoi tuan\b"))
        {
            // "thứ 6 tuần sau", "2 tuần sau" đã tính thành một ngày
            if (Regex.IsMatch(q[..m.Index], $@"(\b(?:{Weekday})|\b\d+)( cua)? $")) continue;
            var shift = Shift(m.Groups[2].Value);
            var monday = Monday(today).AddDays(7 * shift);
            var name = shift > 0 ? "tuần sau" : shift < 0 ? "tuần trước" : "tuần này";
            if (m.Value.StartsWith("cuoi", StringComparison.Ordinal)) yield return new Span($"Cuối {name}", monday.AddDays(5), monday.AddDays(6));
            else yield return new Span(char.ToUpperInvariant(name[0]) + name[1..], monday, monday.AddDays(6));
        }
        foreach (Match m in Regex.Matches(q, @"(?<!\b(?:\d+|dau|giua|cuoi|mot|hai|ba) )\bthang (nay|sau|toi|truoc|qua|roi)\b"))
        {
            var shift = Shift(m.Groups[1].Value);
            var first = new DateOnly(today.Year, today.Month, 1).AddMonths(shift);
            yield return new Span(shift > 0 ? "Tháng sau" : shift < 0 ? "Tháng trước" : "Tháng này", first, first.AddMonths(1).AddDays(-1));
        }
    }

    /* ---------------- Viết ra số liệu ---------------- */

    private static string Full(DateOnly d) => GroupAssistant.DayLabel(d.ToDateTime(TimeOnly.MinValue));
    private static string Short(DateOnly d) => d.ToString("dd/MM", CultureInfo.InvariantCulture);
    private static string DayShort(DateOnly d) => $"{Weekdays[(int)d.DayOfWeek]} {d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}";

    private static string Lunar(DateOnly d)
    {
        if (d.Year is < 1800 or > 2199) return "không tính được âm lịch";
        var (day, month, year, leap) = VietLunar.FromSolar(d);
        return $"âm lịch {day}/{month}{(leap ? " nhuận" : "")} năm {VietLunar.YearName(year)}";
    }

    private static string WeekText(DateOnly d)
    {
        var monday = Monday(d);
        var noon = monday.ToDateTime(TimeOnly.MinValue);
        return $"{DayShort(monday)} – {DayShort(monday.AddDays(6))} (tuần {ISOWeek.GetWeekOfYear(noon)} của năm {ISOWeek.GetYear(noon)})";
    }

    private static string RangeText(Span s) =>
        s.Label.EndsWith("tuần này", StringComparison.OrdinalIgnoreCase) && s.From.DayOfWeek == DayOfWeek.Monday || s.Label is "Tuần sau" or "Tuần trước"
            ? WeekText(s.From) : $"{DayShort(s.From)} – {DayShort(s.To)} ({s.To.DayNumber - s.From.DayNumber + 1} ngày)";

    /// <summary>Số ngày thứ Hai–thứ Sáu trong đoạn, tính cả hai đầu.</summary>
    private static int Workdays(DateOnly from, DateOnly to)
    {
        var total = to.DayNumber - from.DayNumber + 1;
        var count = total / 7 * 5;
        for (var d = from.AddDays(total / 7 * 7); d <= to; d = d.AddDays(1)) if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) count++;
        return count;
    }

    private static DateOnly AddWorkdays(DateOnly d, int n)
    {
        for (var left = Math.Abs(n); left > 0;)
        {
            d = d.AddDays(Math.Sign(n));
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) left--;
        }
        return d;
    }

    /// <summary>"11 tuần 0 ngày; 2 tháng 15 ngày": cách nói khác của cùng một khoảng.</summary>
    private static string Units(DateOnly from, DateOnly to)
    {
        var days = to.DayNumber - from.DayNumber;
        var months = (to.Year - from.Year) * 12 + to.Month - from.Month;
        if (from.AddMonths(months) > to) months--;
        var rest = to.DayNumber - from.AddMonths(months).DayNumber;
        var parts = new List<string>();
        if (days >= 7) parts.Add($"{days / 7} tuần {days % 7} ngày");
        if (months > 0) parts.Add(months >= 12 ? $"{months / 12} năm {months % 12} tháng {rest} ngày" : $"{months} tháng {rest} ngày");
        return string.Join("; ", parts);
    }

    private static string Relative(DateOnly d, DateOnly today, bool work)
    {
        if (d == today) return "là hôm nay";
        var (from, to) = d > today ? (today, d) : (d, today);
        var extra = new List<string> { Units(from, to) };
        if (work && d > today) extra.Add($"{Workdays(today.AddDays(1), d)} ngày làm việc thứ Hai–thứ Sáu, không tính hôm nay");
        extra.RemoveAll(x => x.Length == 0);
        return $"{(d > today ? "còn" : "đã qua")} {to.DayNumber - from.DayNumber} ngày{(extra.Count > 0 ? $" ({string.Join("; ", extra)})" : "")}";
    }

    private static string Line(Point p, string q, DateOnly today)
    {
        var work = q.Contains("lam viec", StringComparison.Ordinal);
        var names = p.Date.Year is < 1800 or > 2199 ? [] : Holidays.Where(h => h.Name != p.Label &&
            p.Date == (h.Lunar ? LunarDate(h.Day, h.Month, p.Date.Year) ?? LunarDate(h.Day, h.Month, p.Date.Year - 1) : Solar(h.Day, h.Month, p.Date.Year))).Select(h => h.Name).ToList();
        var line = $"{p.Label}: {Full(p.Date)}, {Relative(p.Date, today, work)}, {Lunar(p.Date)}{(names.Count > 0 ? $", là {string.Join(", ", names)}" : "")}";
        if (p.InYear is not null && Previous(p.InYear, today) is { } last) line += $". Lần trước: {Full(last)}, {Relative(last, today, false)}";
        return line;
    }

    private static string Between(Point p1, Point p2)
    {
        var (a, b) = Order(p1, p2);
        var days = b.DayNumber - a.DayNumber;
        var units = Units(a, b);
        return $"Từ {DayShort(a)} đến {DayShort(b)}: {days} ngày (tính cả ngày đầu và ngày cuối: {days + 1} ngày, trong đó {Workdays(a, b)} ngày làm việc thứ Hai–thứ Sáu){(units.Length > 0 ? $" = {units}" : "")}";
    }

    private static IEnumerable<string> Months(string q, DateOnly today)
    {
        foreach (Match m in Regex.Matches(q, @"(?<![\d/])(?:thang )?(\d{1,2}) ?/ ?(\d{4})\b|(?<!\d )\bthang (?:(\d{1,2})\b(?! ?/)|(nay|sau|toi|truoc))"))
        {
            DateOnly first;
            if (m.Groups[4].Success) first = new DateOnly(today.Year, today.Month, 1).AddMonths(Shift(m.Groups[4].Value));
            else
            {
                var month = int.Parse(m.Groups[m.Groups[1].Success ? 1 : 3].Value);
                var year = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : Year(q, today) ?? (month < today.Month ? today.Year + 1 : today.Year);
                if (Solar(1, month, year) is not { } start) continue;
                first = start;
            }
            var days = DateTime.DaysInMonth(first.Year, first.Month);
            var all = Enumerable.Range(0, days).Select(first.AddDays).ToList();
            var line = $"Tháng {first:MM/yyyy}: {days} ngày, từ {DayShort(first)} đến {DayShort(all[^1])}, {Workdays(first, all[^1])} ngày làm việc thứ Hai–thứ Sáu";
            foreach (Match w in Regex.Matches(q, Weekday))
            {
                var hit = all.Where(d => (int)d.DayOfWeek == WeekdayOf(w.Groups[1]) % 7).ToList();
                line += $"; {hit.Count} {Weekdays[(int)hit[0].DayOfWeek]}: {string.Join(", ", hit.Select(Short))}";
            }
            yield return line;
        }
    }

    private static IEnumerable<string> Years(string q, DateOnly today)
    {
        if (Year(q, today) is not (int y and >= 1800 and <= 2199)) yield break;
        yield return $"Năm {y}: năm {(DateTime.IsLeapYear(y) ? "nhuận, 366" : "thường, 365")} ngày, âm lịch là năm {VietLunar.YearName(y)} (con {VietLunar.Animal(y)}) bắt đầu từ mùng 1 Tết {Full(LunarDate(1, 1, y)!.Value)}";
    }

    private static string HolidayList(string q, DateOnly today)
    {
        var (from, to) = Year(q, today) is int y and >= 1800 and <= 2199 && y != today.Year ? (new DateOnly(y, 1, 1), new DateOnly(y, 12, 31)) : (today, today.AddDays(365));
        var list = Holidays.SelectMany(h => new[] { from.Year - 1, from.Year, to.Year }.Distinct()
                .Select(yy => (h.Name, Date: h.Lunar ? LunarDate(h.Day, h.Month, yy) : Solar(h.Day, h.Month, yy))))
            .Where(x => x.Date >= from && x.Date <= to).OrderBy(x => x.Date)
            .Select(x => $"{x.Date:dd/MM/yyyy} ({Weekdays[(int)x.Date!.Value.DayOfWeek]}) {x.Name}");
        return $"Ngày lễ, ngày kỷ niệm từ {from:dd/MM/yyyy} đến {to:dd/MM/yyyy}: {string.Join("; ", list)}. " + DaysOffNote;
    }

    private const string DaysOffNote =
        "Ngày lễ người lao động được nghỉ: Tết Dương lịch 1 ngày, Tết Nguyên đán 5 ngày, giỗ Tổ 1 ngày, 30/4 1 ngày, 1/5 1 ngày, Quốc khánh 2 ngày, Ngày Văn hóa Việt Nam 24/11 1 ngày; " +
        "lịch nghỉ cụ thể và nghỉ bù theo thông báo hằng năm";
}
