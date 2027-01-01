using System.Globalization;
using System.Text.RegularExpressions;

namespace TaskFlow.Api.Services;

/// <summary>Một việc của nhóm, lấy từ DB (không lấy từ client).</summary>
public record FactTask(int Code, string Title, string Status, string Priority, DateOnly? Due,
    Guid? Assignee, Guid? Reviewer, int SubDone = 0, int SubTotal = 0);

public record FactPerson(Guid Id, string Name);

/// <summary>
/// Trả lời câu hỏi DỮ KIỆN trong kênh nhóm (hạn, ai làm, trạng thái, đếm, danh sách) bằng code, từ dữ liệu
/// trong DB: model 4B hay đếm sai, nhầm ngày, bịa người. Trả về null nếu câu cần AI (gợi ý, giải thích...).
/// Tính ở máy chủ để bot chỉ đăng điều máy chủ tự kiểm được: client không gửi được nội dung cho bot đăng.
/// Cùng cách hiểu câu hỏi với frontend: features/workspace/assistant/assistantFacts.ts (trợ lý cá nhân).
/// </summary>
public static class GroupFacts
{
    public const int SoonDays = 3;
    private const int Max = 8;

    private static readonly Dictionary<string, string> StatusLabel = new()
    {
        ["todo"] = "Cần làm", ["doing"] = "Đang làm", ["review"] = "Chờ duyệt", ["done"] = "Hoàn tất",
    };
    private static readonly Dictionary<string, string> PriorityLabel = new()
    {
        ["high"] = "Ưu tiên cao", ["medium"] = "Trung bình", ["low"] = "Thấp",
    };
    private static readonly Dictionary<string, int> PriorityRank = new() { ["high"] = 0, ["medium"] = 1, ["low"] = 2 };

    /// <summary>Câu xin gợi ý / giải thích: để AI trả lời.</summary>
    private static readonly Regex Advice = new(
        @"\b(tai sao|vi sao|lam sao|lam the nao|the nao de|cach|goi y|de xuat|ke hoach|chia nho|chia viec|phan cong|viet|soan|nhan xet|danh gia|tom tat|giai thich|nen lam the nao|co nen)\b");

    /// <summary>Câu có nói tới công việc không: "bao nhiêu", "hôm nay" đứng một mình chưa đủ ("1+1 bằng bao nhiêu", "hôm nay ăn gì").</summary>
    private static readonly Regex AboutWork = new(
        @"\b(viec|task|deadline|han|xong|hoan tat|hoan thanh|chua lam|dang lam|dang mo|con lai|qua han|bi tre|da tre|nhom|team|(?<!\b(am|duong) )lich(?! (su|am|duong)\b))\b|\b(co|lam|lo) (nhung )?gi\b|\b(can|phai) lam\b");

    /// <summary>Đếm thứ khác, không phải đếm việc: "bao nhiêu ngày nữa", "bao nhiêu thành viên".</summary>
    private static readonly Regex OtherUnit = new(
        @"\b(bao nhieu|so luong|dem) (ngay|gio|phut|tuan|thang|nam|tien|tuoi|nguoi|thanh vien|nhom|du an|tin nhan)\b");

    private static readonly Regex NotByDate = new(
        @"\b(qua han|tre han|bi tre|da tre|dang tre|nguy co|rui ro|lam gi truoc|viec nao truoc|bat dau (tu|voi)|nen lam|gap nhat|gan nhat|hoan tat|hoan thanh|da lam|tien do)\b|(?<!chua )\bxong\b(?! (truoc|trong|vao))");

    /// <summary>Chỉ gồm các chữ này thì cả câu là hỏi ngày; có chữ khác ("hạn", "họp") là hỏi chuyện khác.</summary>
    private static readonly Regex CalendarOnly = new(
        @"^(?:(?:hom|hon|bua|nay|ngay|mai|mot|qua|kia|la|thu|thang|nam|may|bao nhieu|nao|gi|va|the|vay|roi|nhi|nhe|a|oi|cho|hoi|toi|minh|ban|biet|ai|taskflow|tro ly|bay gio|duong lich)(?: |$))+$");

    /// <summary>"Hôm nay là ngày bao nhiêu?", "mai thứ mấy": tính từ lịch, không để AI đoán.</summary>
    private static string? Calendar(string q, DateOnly today)
    {
        if (!CalendarOnly.IsMatch(q) || !Has(q, @"\b(ngay|thu) (bao nhieu|may|nao|gi)\b")) return null;
        var (label, offset) = Has(q, @"\b(hom|bua) kia\b") ? ("Hôm kia", -2)
            : Has(q, @"\b(hom|bua) qua\b") ? ("Hôm qua", -1)
            : Has(q, @"\bngay (kia|mot)\b") ? ("Ngày kia", 2)
            : Has(q, @"\bmai\b") ? ("Ngày mai", 1)
            : ("Hôm nay", 0);
        return $"{label} là {GroupAssistant.DayLabel(today.AddDays(offset).ToDateTime(TimeOnly.MinValue))}.";
    }

    public static string StatusText(string status) => StatusLabel.GetValueOrDefault(status, status);

    public static string? Answer(string question, IReadOnlyList<FactTask> tasks, IReadOnlyList<FactPerson> people,
        Guid me, DateOnly today)
    {
        var q = Regex.Replace(Regex.Replace(AnswerCheck.Norm(question), @"[^\p{L}\p{N}\s-]+", " "), @"\s+", " ").Trim();
        if (q.Length == 0) return null;
        if (Calendar(q, today) is { } day) return day;
        if (ActionHelp(q, question, tasks) is { } help) return help;
        var c = new Ctx(tasks, people, me, today, question);

        var code = Regex.Match(q, @"\btf-?\s?(\d+)\b");
        if (code.Success) return c.AboutTask(q, int.Parse(code.Groups[1].Value, CultureInfo.InvariantCulture));
        // "Tóm tắt tình hình các việc" là câu dữ kiện; "tóm tắt" khác (cuộc trò chuyện...) vẫn để AI
        if (Has(q, @"\b(tom tat|tinh hinh)\b") && Has(q, @"\bviec\b") && !Has(q, @"\b(goi y|nen|de xuat|cach)\b"))
            return c.Overview(q);
        if (Advice.IsMatch(q)) return null;
        if (Has(q, @"\bcho duyet\b") || Has(q, @"\bai (can |se |dang )?duyet\b")) return c.ReviewList();
        return c.ByDate(q) ?? c.Count(q) ?? c.PersonTasks(q) ?? c.Rest(q);
    }

    private static readonly Regex ActionLead = new(
        @"^(?:(?:ai taskflow|tro ly nhom|tro ly ai|ai|ban|oi|a|em|hay|nho|lam on|giup|cho|minh|toi|voi) )*(xoa|go|huy|bo|doi|sua|chuyen|giao|phan cong|tao|them|danh dau|gia han|lui|dat)\b");

    /// <summary>
    /// Nhờ tạo, sửa, xoá ngay trong kênh: trợ lý nhóm chỉ đọc và trả lời, nên chỉ luôn chỗ làm được. Để AI trả lời thì nó
    /// hay hỏi lại lòng vòng; để phần dữ kiện bên dưới đọc thì "xoá tin nhắn của Lan" thành câu hỏi về việc của Lan.
    /// </summary>
    private static string? ActionHelp(string q, string question, IReadOnlyList<FactTask> tasks)
    {
        var lead = ActionLead.Match(q);
        // Bỏ tên việc trước khi soát: "Viết báo cáo", "Chia việc" có chữ của câu xin gợi ý
        var bare = tasks.Select(t => AnswerCheck.Norm(t.Title)).Where(t => t.Contains(' ')).Aggregate(q, (s, t) => s.Replace(t, "_"));
        if (!lead.Success || Advice.IsMatch(bare) || Has(bare, @"\b(nen|hop ly|danh sach|cac viec|nhung viec)\b|\b(khong|chua|gi|nao|may|ai|sao)$")) return null;
        var verb = lead.Groups[1].Value;
        if (Has(q, @"\btin nhan\b") && verb is ("xoa" or "go" or "huy" or "bo" or "sua"))
            return "Mình không xoá hay sửa tin nhắn giúp được. Bạn rê chuột vào tin đó rồi bấm nút Xoá: tin của chính bạn, hoặc tin của người khác nếu bạn quản lý kênh.";
        var aboutWork = Has(q, @"\b(viec|task|han|deadline|nguoi lam|nguoi duyet|uu tien|trang thai)\b")
            || Has(q, @"\b(tao|them|xoa|doi ten) (nhom|kenh|su kien|lich hop)\b")
            || tasks.Select(t => AnswerCheck.Norm(t.Title)).Any(t => t.Contains(' ') && q.IndexOf(t, StringComparison.Ordinal) > lead.Groups[1].Index);
        if (!aboutWork) return null;
        var said = GroupTaskData.StripMention(question).Trim().Trim('"');
        return "Trong kênh này mình chỉ đọc và trả lời, không tự sửa dữ liệu của nhóm. Bạn bấm vào robot Trợ lý cá nhân ở góc màn hình rồi nhắn: \""
            + (said.Length <= 200 ? said : said[..199] + "…") + "\", xem lại thẻ và xác nhận là xong.";
    }

    private static bool Has(string q, string pattern) => Regex.IsMatch(q, pattern);

    private sealed class Ctx(IReadOnlyList<FactTask> tasks, IReadOnlyList<FactPerson> people, Guid me, DateOnly today, string raw)
    {
        private string NameOf(Guid? id) =>
            id is Guid g ? people.FirstOrDefault(p => p.Id == g)?.Name ?? "thành viên đã rời nhóm" : "chưa giao";

        private string MeName => NameOf(me);

        private int Days(FactTask t) => t.Due is DateOnly d ? d.DayNumber - today.DayNumber : int.MaxValue;
        private static bool Open(FactTask t) => t.Status != "done";
        private bool Overdue(FactTask t) => Open(t) && Days(t) < 0;
        private bool DueWithin(FactTask t, int n) => Open(t) && Days(t) >= 0 && Days(t) <= n;

        private List<FactTask> ByDue(IEnumerable<FactTask> list) =>
            list.OrderBy(t => t.Due ?? DateOnly.MaxValue).ThenBy(t => PriorityRank.GetValueOrDefault(t.Priority, 1))
                .ThenBy(t => t.Code).ToList();

        private static string Short(DateOnly? d) =>
            d is DateOnly x ? x.ToString("dd/MM", CultureInfo.InvariantCulture) : "chưa đặt hạn";

        private string DueText(FactTask t)
        {
            if (t.Due is null) return "chưa đặt hạn";
            var d = Days(t);
            var when = d < 0 ? $"đã trễ {-d} ngày" : d == 0 ? "hạn hôm nay" : $"còn {d} ngày";
            return $"hạn {Short(t.Due)} ({when})";
        }

        private string Line(FactTask t) =>
            $"- TF-{t.Code} {t.Title} ({(t.Due is null ? "chưa đặt hạn" : $"hạn {Short(t.Due)}")})" + (t.Assignee is null ? "" : $" – {NameOf(t.Assignee)}");

        private string List(string head, List<FactTask> items, string empty)
        {
            if (items.Count == 0) return empty;
            var more = items.Count > Max ? $" Mình hiện {Max} việc gấp nhất." : "";
            return string.Join('\n', new[] { head + more }.Concat(items.Take(Max).Select(Line)));
        }

        /// <summary>Người hỏi tự nói về mình ("tôi", "của mình"): xét có dấu, để "mình" không thành "Minh".</summary>
        private bool MineOnly => Regex.IsMatch(OurGroup.Replace(raw.ToLowerInvariant(), "nhóm"), @"(^|[^\p{L}])(tôi|mình|tớ|em)([^\p{L}]|$)");

        /// <summary>"nhóm mình", "nhóm của tụi em": nói về cả nhóm, không phải việc riêng của người hỏi.</summary>
        private static readonly Regex OurGroup = new(@"nhóm\s+(của\s+)?((tụi|bọn|chúng)\s+)?(mình|tôi|tớ|em|ta)(?!\p{L})");

        /// <summary>Hỏi về cả nhóm ("hôm nay nhóm có gì"): xét việc của mọi người, không chỉ của người hỏi.</summary>
        private bool WholeTeam(string q) => !MineOnly && Has(q, @"\b(nhom|moi nguoi|team|thanh vien|ca doi)\b");

        /// <summary>Số ngày từ hôm nay tới Chủ nhật tuần này.</summary>
        private int ToSunday => (7 - (int)today.DayOfWeek) % 7;

        /// <summary>Người được nhắc tên trong câu hỏi (không tính người hỏi).</summary>
        private FactPerson? Person()
        {
            var others = people.Where(p => p.Id != me && p.Name.Trim().Length > 0).ToList();
            var hit = AnswerCheck.PeopleIn(raw, others.Select(p => p.Name).ToList());
            return hit.Count == 1 ? others.FirstOrDefault(p => p.Name == hit[0]) : null;
        }

        public string? AboutTask(string q, int code)
        {
            var t = tasks.FirstOrDefault(x => x.Code == code);
            if (t is null) return $"Nhóm không có công việc nào mã TF-{code}. Bạn kiểm tra lại mã giúp mình nhé.";
            var who = t.Assignee is null ? "chưa giao cho ai" : NameOf(t.Assignee);
            var subs = t.SubTotal > 0 ? $", việc con xong {t.SubDone}/{t.SubTotal}" : "";
            var dueText = t.Status == "done" ? $"đã hoàn tất (hạn {Short(t.Due)})" : DueText(t);
            var parts = new List<string>();
            if (Has(q, @"\b(han|deadline|khi nao|bao gio|ngay nao|may gio|tre|qua han)\b")) parts.Add(dueText);
            if (Has(q, @"\bthu (may|nao)\b") && t.Due is DateOnly due) parts.Add($"rơi vào {GroupAssistant.DayLabel(due.ToDateTime(TimeOnly.MinValue))}");
            if (Has(q, @"\b(ai|nguoi|phu trach|duoc giao|giao cho|cua ai)\b")) parts.Add($"người phụ trách: {who}");
            if (Has(q, @"\b(duyet)\b")) parts.Add($"người duyệt: {(t.Reviewer is null ? "chưa chỉ định" : NameOf(t.Reviewer))}");
            if (Has(q, @"\b(trang thai|tinh trang|tien do|xong chua|den dau|dang o)\b")) parts.Add(StatusText(t.Status) + subs);
            if (Has(q, @"\b(uu tien)\b")) parts.Add(PriorityLabel.GetValueOrDefault(t.Priority, t.Priority));
            if (parts.Count == 0)
            {
                // Hỏi chung về việc đó ("TF-157 là gì?"): thông tin cơ bản; còn hỏi cách làm thì để AI
                if (Advice.IsMatch(q)) return null;
                parts.AddRange([StatusText(t.Status) + subs, t.Status == "done" ? $"hạn {Short(t.Due)}" : DueText(t),
                    $"người phụ trách: {who}", PriorityLabel.GetValueOrDefault(t.Priority, t.Priority)]);
            }
            return $"TF-{t.Code} «{t.Title}»: {string.Join("; ", parts)}.";
        }

        public string Overview(string q)
        {
            var whose = MineOnly ? $" của {MeName}" : "";
            var open = ByDue(tasks.Where(t => Open(t) && (!MineOnly || t.Assignee == me)));
            List<FactTask> Of(string s) => open.Where(t => t.Status == s).ToList();
            if (Has(q, @"\bdang lam\b"))
            {
                var doing = Of("doing");
                return List($"Có {doing.Count} việc{whose} đang làm:", doing, $"Không có việc{whose} nào đang làm.");
            }
            var late = open.Count(t => Days(t) < 0);
            var head = $"Còn {open.Count} việc{whose} chưa xong: {Of("doing").Count} đang làm, {Of("review").Count} chờ duyệt, " +
                       $"{Of("todo").Count} cần làm{(late > 0 ? $"; {late} việc đã trễ hạn" : "")}.";
            return List(head, open, $"Không còn việc{whose} nào chưa xong.");
        }

        public string ReviewList()
        {
            var pool = ByDue(tasks.Where(t => t.Status == "review"));
            var who = string.Join("; ", pool.Select(t => $"TF-{t.Code}: {(t.Reviewer is null ? "chưa chỉ định" : NameOf(t.Reviewer))}"));
            return List($"Có {pool.Count} việc chờ duyệt. Người duyệt: {who}.", pool, "Không có việc nào đang chờ duyệt.");
        }

        /// <summary>Việc theo ngày được hỏi: "mai có việc gì", "7 ngày tới", "việc hạn trước 5/1", "tháng sau có bao nhiêu việc".</summary>
        public string? ByDate(string q)
        {
            // Hỏi việc trễ, việc đã xong, nên làm gì trước, còn bao nhiêu ngày: không phải lọc việc theo ngày hạn
            if (!AboutWork.IsMatch(q) || OtherUnit.IsMatch(q) || NotByDate.IsMatch(q)) return null;
            if (DateFacts.Window(raw, today) is not var (from, to, label) || from == today && to == today && Has(q, @"\bhom nay\b")) return null;
            var person = Person();
            var pool = ByDue(tasks.Where(t => Open(t) && t.Due is not null && (person is not null ? t.Assignee == person.Id : !MineOnly || t.Assignee == me)
                && (!Has(q, @"\buu tien cao\b") || t.Priority == "high") && (!Has(q, @"\bdang lam\b") || t.Status == "doing")));
            var whose = person is not null ? $" của {person.Name}" : MineOnly ? $" của {MeName}" : "";
            var hit = pool.Where(t => t.Due >= from && t.Due <= to).ToList();
            var next = pool.FirstOrDefault(t => t.Due >= today);
            return List($"Có {hit.Count} việc{whose} đến hạn {label}:", hit, $"Không có việc{whose} nào đến hạn {label}." +
                (next is null ? "" : $"\nViệc{whose} gần hạn nhất:\n{Line(next)}"));
        }

        public string? Count(string q)
        {
            if (!Has(q, @"\b(bao nhieu|may viec|may cong viec|so viec|so luong|dem)\b")) return null;
            if (OtherUnit.IsMatch(q) || !(AboutWork.IsMatch(q) || Has(q, @"\bcon bao nhieu( nua)?$"))) return null;
            var person = Person();
            var pool = person is not null ? tasks.Where(t => t.Assignee == person.Id).ToList()
                : MineOnly ? tasks.Where(t => t.Assignee == me).ToList() : tasks.ToList();
            var whose = person is not null ? $" của {person.Name}" : MineOnly ? $" của {MeName}" : "";
            if (Has(q, @"\b(qua han|tre han|bi tre|da tre)\b"))
            {
                var late = ByDue(pool.Where(Overdue));
                return List($"Có {late.Count} việc{whose} đã quá hạn.", late, $"Không có việc{whose} nào quá hạn.");
            }
            if (Has(q, @"\b(xong|hoan tat|hoan thanh|da lam)\b") && !Has(q, @"\b(chua xong|chua hoan)\b"))
                return $"Đã hoàn tất {pool.Count(t => t.Status == "done")}/{pool.Count} việc{whose}.";
            if (Has(q, @"\b(den han|sap den han|sap het han)\b"))
            {
                var soon = ByDue(pool.Where(t => DueWithin(t, SoonDays)));
                return List($"Có {soon.Count} việc{whose} đến hạn trong {SoonDays} ngày tới.", soon,
                    $"Không có việc{whose} nào đến hạn trong {SoonDays} ngày tới.");
            }
            var open = ByDue(pool.Where(Open));
            if (Has(q, @"\b(chua xong|dang mo|con lai|con|chua lam|dang lam)\b") || person is not null || MineOnly)
            {
                var doingOnly = Has(q, @"\bdang lam\b");
                var list = doingOnly ? open.Where(t => t.Status == "doing").ToList() : open;
                var label = doingOnly ? "đang làm" : "chưa xong";
                return List($"Có {list.Count} việc{whose} {label}:", list, $"Không còn việc{whose} nào {label}.");
            }
            return Progress();
        }

        public string? PersonTasks(string q)
        {
            var p = Person();
            if (p is null) return null;
            var own = ByDue(tasks.Where(t => t.Assignee == p.Id && Open(t)));
            if (Has(q, @"\b(qua han|tre)\b"))
            {
                var late = own.Where(t => Days(t) < 0).ToList();
                return List($"{p.Name} có {late.Count} việc đã quá hạn:", late, $"{p.Name} không có việc nào quá hạn.");
            }
            if (Has(q, @"\b(sap den han|den han|sap toi han|gan han|han)\b"))
            {
                var soon = own.Where(t => Days(t) <= SoonDays).ToList();
                return List($"{p.Name} có {soon.Count} việc đến hạn trong {SoonDays} ngày tới (tính cả việc đã trễ):", soon,
                    $"{p.Name} không có việc nào đến hạn trong {SoonDays} ngày tới.");
            }
            if (Has(q, @"\bdang lam\b") && !Has(q, @"\b(nhung viec|viec gi|lam gi)\b"))
            {
                var doing = own.Where(t => t.Status == "doing").ToList();
                return List($"{p.Name} đang làm {doing.Count} việc:", doing, $"{p.Name} chưa có việc nào ở trạng thái Đang làm.");
            }
            return List($"{p.Name} đang phụ trách {own.Count} việc chưa xong:", own, $"{p.Name} không có việc nào chưa xong.");
        }

        public string? Rest(string q)
        {
            var whose = MineOnly ? $" của {MeName}" : "";
            if (Has(q, @"\buu tien cao\b"))
            {
                var pool = ByDue(tasks.Where(t => Open(t) && t.Priority == "high" && (!MineOnly || t.Assignee == me)));
                return List($"Có {pool.Count} việc{whose} ưu tiên cao chưa xong:", pool, $"Không có việc{whose} ưu tiên cao nào chưa xong.");
            }
            if (Has(q, @"\bhom nay\b") && Has(q, @"\b(den han|het han|han)\b") && !Has(q, @"\b(nen|lam gi truoc)\b"))
            {
                var due = ByDue(tasks.Where(t => Open(t) && Days(t) == 0 && (!MineOnly || t.Assignee == me)));
                return List($"Có {due.Count} việc{whose} hạn hôm nay:", due, $"Không có việc{whose} nào hạn hôm nay.");
            }
            var openPool = ByDue(tasks.Where(t => Open(t) && (!MineOnly || t.Assignee == me)));
            if (Has(q, @"\b(han gan nhat|sap toi nhat|gap nhat)\b"))
            {
                var first = openPool.FirstOrDefault(t => t.Due is not null);
                if (first is null) return $"Không có việc{whose} nào chưa xong có đặt hạn.";
                return List($"Việc{whose} hạn gần nhất: {DueText(first)}.", openPool.Where(t => t.Due == first.Due).ToList(), "");
            }
            if (Has(q, @"\b(viec nao|nhung viec|viec gi)\b") && Has(q, @"\bdang lam\b"))
            {
                var doing = openPool.Where(t => t.Status == "doing").ToList();
                return List($"Có {doing.Count} việc{whose} đang làm:", doing, $"Không có việc{whose} nào đang làm.");
            }
            if (Has(q, @"\b(nguy co|rui ro)\b")) return Risk(WholeTeam(q));
            if (Has(q, @"\b(qua han|tre han|bi tre|da tre|dang tre)\b"))
            {
                var late = ByDue(tasks.Where(t => Overdue(t) && (!MineOnly || t.Assignee == me)));
                var own = late.Count(t => t.Assignee == me);
                return List($"Có {late.Count} việc{whose} đã quá hạn{(own > 0 && !MineOnly ? $", trong đó {own} việc của {MeName}" : "")}:", late,
                    $"Không có việc{whose} nào quá hạn. Tốt lắm! 🎉");
            }
            if (Has(q, @"\b(lam gi truoc|bat dau (tu|voi)(?= (dau|viec|cong viec|task|cai|gi|nao)\b|$)|nen lam gi|uu tien lam|lam viec nao truoc|viec nao truoc)\b"))
                return First(WholeTeam(q));
            if (Has(q, "^tuan nay$"))
            {
                // Tuần này = tới hết Chủ nhật, không phải 3 ngày tới
                var sunday = Short(today.AddDays(ToSunday));
                var week = ByDue(tasks.Where(t => DueWithin(t, ToSunday) && (!MineOnly || t.Assignee == me)));
                return List($"Có {week.Count} việc{whose} đến hạn trong tuần này (tới Chủ nhật {sunday}):", week,
                    $"Không có việc{whose} nào đến hạn trong tuần này (tới Chủ nhật {sunday}).");
            }
            if (Has(q, @"\b(sap den han|sap het han|sap toi han)\b"))
            {
                var soon = ByDue(tasks.Where(t => DueWithin(t, SoonDays) && (!MineOnly || t.Assignee == me)));
                return List($"Có {soon.Count} việc{whose} đến hạn trong {SoonDays} ngày tới (tính cả hôm nay):", soon,
                    $"Không có việc{whose} nào đến hạn trong {SoonDays} ngày tới.");
            }
            if (Has(q, "^hom nay$") || Has(q, @"\bhom nay\b") && AboutWork.IsMatch(q)) return Today(WholeTeam(q));
            if (Has(q, @"\btien do\b")) return Progress();
            return null;
        }

        /// <summary>Việc người hỏi phải lo: được giao cho họ, hoặc đang chờ họ duyệt; gấp nhất trước.</summary>
        private List<FactTask> MyQueue() =>
            ByDue(tasks.Where(t => Open(t) && (t.Assignee == me || (t.Reviewer == me && t.Status == "review"))));

        private string First(bool team)
        {
            var queue = team ? ByDue(tasks.Where(Open)) : MyQueue();
            var who = team ? "Nhóm" : MeName;
            if (queue.Count == 0) return $"{who} không có việc nào đang mở hay chờ duyệt.";
            var top = queue[0];
            var d = Days(top);
            var due = top.Due is null ? "chưa đặt hạn" : d < 0 ? $"đã trễ {-d} ngày" : d == 0 ? "hạn hôm nay" : d == 1 ? "hạn ngày mai" : $"còn {d} ngày";
            return List($"{who} nên bắt đầu với TF-{top.Code} ({due}). Thứ tự gấp nhất trước:", queue.Take(5).ToList(), "");
        }

        private string Risk(bool team)
        {
            string Reason(FactTask t)
            {
                var d = Days(t);
                if (t.Due is null) return "";
                if (d < 0) return "cần xử lý ngay";
                if (d == 0) return "hạn hôm nay, chưa xong";
                if (d > SoonDays) return "";
                if (t.Status == "todo") return $"còn {d} ngày mà chưa bắt đầu";
                if (t.SubTotal > 0 && (double)t.SubDone / t.SubTotal < 0.5) return $"còn {d} ngày, việc con mới xong {t.SubDone}/{t.SubTotal}";
                if (d == 1 && t.Status != "review") return "hạn ngày mai, vẫn đang làm";
                return "";
            }
            var whose = team ? "của nhóm" : $"của {MeName}";
            var atRisk = (team ? ByDue(tasks.Where(Open)) : MyQueue()).Select(t => (t, why: Reason(t))).Where(x => x.why.Length > 0).ToList();
            var teamLate = team ? 0 : tasks.Count(t => Open(t) && t.Assignee != me && Days(t) <= 0);
            var others = teamLate > 0 ? $"\nTrong nhóm còn {teamLate} việc của người khác đã trễ hoặc hạn hôm nay." : "";
            if (atRisk.Count == 0) return $"Không có việc nào {whose} có nguy cơ trễ hạn trong {SoonDays} ngày tới.{others}";
            var lines = atRisk.Take(Max).Select(x => $"{Line(x.t)} · {x.why}");
            return string.Join('\n', new[] { $"Có {atRisk.Count} việc {whose} có nguy cơ trễ hạn:" }.Concat(lines)) + others;
        }

        /// <summary>Hôm nay của cả nhóm: việc trễ / hạn hôm nay, đang làm, sắp đến hạn; nói rõ còn bao nhiêu việc hạn xa hơn.</summary>
        private string TeamToday()
        {
            var open = ByDue(tasks.Where(Open));
            if (open.Count == 0) return "Nhóm không có việc nào đang mở.";
            var urgent = open.Where(t => Days(t) <= 0).ToList();
            var doing = open.Except(urgent).Where(t => t.Status == "doing").ToList();
            var soon = open.Except(urgent).Except(doing).Where(t => DueWithin(t, SoonDays)).ToList();
            List<FactTask> shown = [.. urgent, .. doing, .. soon];
            if (shown.Count == 0)
                return List("Hôm nay nhóm không có việc nào gấp. Các việc gần hạn nhất:", open.Take(5).ToList(), "");
            var parts = new List<string>();
            if (urgent.Count > 0) parts.Add($"{urgent.Count} việc trễ hạn hoặc đến hạn hôm nay");
            if (doing.Count > 0) parts.Add($"{doing.Count} việc đang làm");
            if (soon.Count > 0) parts.Add($"{soon.Count} việc đến hạn trong {SoonDays} ngày tới");
            var rest = open.Count - shown.Count;
            return List($"Hôm nay nhóm có {string.Join(", ", parts)}{(rest > 0 ? $" (còn {rest} việc khác hạn xa hơn)" : "")}:", shown, "");
        }

        private string Today(bool team)
        {
            if (team) return TeamToday();
            var own = tasks.Where(t => t.Assignee == me && Open(t)).ToList();
            if (own.Count == 0) return $"{MeName} chưa được giao việc nào đang mở.";
            var urgent = ByDue(own.Where(t => Days(t) <= 0));
            var doing = ByDue(own.Where(t => Days(t) > 0 && t.Status == "doing"));
            if (urgent.Count + doing.Count == 0)
                return List($"Hôm nay {MeName} không có việc nào gấp. Các việc gần hạn nhất:", ByDue(own).Take(3).ToList(), "");
            var parts = new[] {
                urgent.Count > 0 ? $"{urgent.Count} việc trễ hạn hoặc đến hạn hôm nay" : "",
                doing.Count > 0 ? $"{doing.Count} việc đang làm" : "" }.Where(s => s.Length > 0);
            return List($"Hôm nay {MeName} nên lo {string.Join(" và ", parts)}:", urgent.Concat(doing).ToList(), "");
        }

        private string Progress()
        {
            if (tasks.Count == 0) return "Nhóm chưa có công việc nào.";
            var done = tasks.Count(t => t.Status == "done");
            int Count(string s) => tasks.Count(t => t.Status == s);
            var pct = (int)Math.Round(100.0 * done / tasks.Count);
            return $"Tổng {tasks.Count} việc, đã xong {done} ({pct}%).\n" +
                   $"• Cần làm: {Count("todo")} · Đang làm: {Count("doing")} · Chờ duyệt: {Count("review")}\n" +
                   $"• Quá hạn: {tasks.Count(Overdue)}\n" +
                   $"• Việc của {MeName} đang mở: {tasks.Count(t => t.Assignee == me && Open(t))}";
        }
    }
}
