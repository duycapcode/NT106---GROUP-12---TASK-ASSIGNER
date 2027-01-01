using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

/// <summary>Dữ liệu mẫu giống lần đo AI thật (hôm nay 17/12/2026).</summary>
internal static class Sample
{
    public static readonly DateOnly Today = new(2026, 12, 17);
    public static readonly Guid Khoa = Guid.Parse("00000000-0000-0000-0000-000000000001");
    public static readonly Guid Huy = Guid.Parse("00000000-0000-0000-0000-000000000002");
    public static readonly Guid AnhMinh = Guid.Parse("00000000-0000-0000-0000-000000000003");
    public static readonly Guid Me = Guid.Parse("00000000-0000-0000-0000-000000000004");

    public static readonly List<FactPerson> People =
        [new(Khoa, "Minh Khoa"), new(Huy, "Huy Nguyễn"), new(AnhMinh, "Anh Minh"), new(Me, "Khách")];

    public static readonly List<FactTask> Tasks =
    [
        new(159, "Vẽ sơ đồ kiến trúc hệ thống", "review", "high", Today.AddDays(1), Khoa, Huy),
        new(157, "Xây dựng server chat TCP", "doing", "high", Today.AddDays(2), Huy, null, 1, 4),
        new(162, "Kiểm thử kết nối socket", "todo", "medium", Today.AddDays(4), Khoa, null),
        new(158, "Đồng bộ dữ liệu thời gian thực", "doing", "medium", Today.AddDays(5), Me, null),
        new(160, "Viết báo cáo chương 1", "todo", "low", Today.AddDays(6), Me, null),
        new(161, "Kịch bản demo cuối kỳ", "todo", "medium", Today.AddDays(9), AnhMinh, Huy),
        new(150, "Đặc tả API", "done", "medium", Today.AddDays(-3), Huy, null),
    ];

    public static string? Ask(string q) => GroupFacts.Answer(q, Tasks, People, Me, Today);
}

public class GroupFactsTests
{
    [Fact]
    public void Dem_viec_chua_xong_va_liet_ke_du()
    {
        var a = Sample.Ask("@AI TaskFlow nhóm còn bao nhiêu việc chưa xong?")!;
        Assert.StartsWith("Có 6 việc chưa xong:", a);
        foreach (var code in new[] { 157, 158, 159, 160, 161, 162 }) Assert.Contains($"TF-{code} ", a);
        Assert.DoesNotContain("TF-150", a);
    }

    [Fact]
    public void Hoi_theo_ma_viec()
    {
        Assert.Contains("người phụ trách: Huy Nguyễn", Sample.Ask("Ai đang làm TF-157?"));
        Assert.Contains("hạn 18/12 (còn 1 ngày)", Sample.Ask("Hạn của TF-159 là ngày nào?"));
        Assert.Contains("người duyệt: Huy Nguyễn", Sample.Ask("Ai duyệt TF-161?"));
        Assert.Contains("Nhóm không có công việc nào mã TF-999", Sample.Ask("TF-999 xong chưa?"));
    }

    [Fact]
    public void Hoi_viec_cua_mot_nguoi_khong_lan_nguoi_khac()
    {
        var a = Sample.Ask("Anh Minh phụ trách việc gì?")!;
        Assert.StartsWith("Anh Minh đang phụ trách 1 việc chưa xong:", a);
        Assert.Contains("TF-161", a);
        Assert.DoesNotContain("TF-159", a);
        Assert.StartsWith("Có 2 việc của Minh Khoa chưa xong:", Sample.Ask("Minh Khoa còn bao nhiêu việc?"));
    }

    [Fact]
    public void Minh_la_nguoi_hoi_khong_phai_Anh_Minh()
    {
        var a = Sample.Ask("Việc của mình sắp đến hạn là gì?")!;
        Assert.DoesNotContain("Anh Minh", a);
        Assert.DoesNotContain("TF-161", a);
    }

    [Fact]
    public void Tom_tat_va_cho_duyet_tra_loi_bang_du_lieu()
    {
        Assert.StartsWith("Còn 6 việc chưa xong: 2 đang làm, 1 chờ duyệt, 3 cần làm.", Sample.Ask("Tóm tắt tình hình các việc"));
        Assert.StartsWith("Có 1 việc chờ duyệt. Người duyệt: TF-159: Huy Nguyễn.", Sample.Ask("Việc nào đang chờ duyệt và ai cần duyệt?"));
    }

    [Theory]
    [InlineData("Gợi ý thứ tự làm các việc của nhóm tuần này")]
    [InlineData("Tóm tắt cuộc trò chuyện")]
    [InlineData("TF-157 nên làm thế nào?")]
    [InlineData("chào bạn")]
    public void Cau_can_AI_thi_tra_null(string q) => Assert.Null(Sample.Ask(q));

    [Fact]
    public void Viec_khong_co_han_khong_lam_hong_danh_sach()
    {
        var tasks = Sample.Tasks.Append(new FactTask(170, "Việc chưa đặt hạn", "todo", "low", null, Sample.Me, null)).ToList();
        var a = GroupFacts.Answer("Việc nào hạn gần nhất?", tasks, Sample.People, Sample.Me, Sample.Today)!;
        Assert.Contains("hạn 18/12", a);
        Assert.Contains("TF-170 Việc chưa đặt hạn (chưa đặt hạn)", GroupFacts.Answer("Khách còn bao nhiêu việc chưa xong?", tasks, Sample.People, Sample.Huy, Sample.Today));
    }

    // Câu không hỏi về công việc từng bị trả lời bằng bảng tổng kết, chỉ vì có chữ "bao nhiêu" hay "hôm nay"
    [Theory]
    [InlineData("nay là ngày bao nhiêu", "Hôm nay là thứ Năm, 17/12/2026.")]
    [InlineData("@AI TaskFlow hôm nay là ngày bao nhiêu?", "Hôm nay là thứ Năm, 17/12/2026.")]
    [InlineData("hôm nay thứ mấy", "Hôm nay là thứ Năm, 17/12/2026.")]
    [InlineData("mai là thứ mấy", "Ngày mai là thứ Sáu, 18/12/2026.")]
    [InlineData("hôm qua là ngày mấy", "Hôm qua là thứ Tư, 16/12/2026.")]
    public void Hoi_ngay_thu_tra_loi_dung_ngay(string q, string expected) => Assert.Equal(expected, Sample.Ask(q));

    [Theory]
    [InlineData("1+1 bằng bao nhiêu")]
    [InlineData("giá vàng bao nhiêu")]
    [InlineData("còn bao nhiêu ngày nữa đến Tết")]
    [InlineData("nhóm có bao nhiêu thành viên")]
    [InlineData("hôm nay thời tiết thế nào")]
    [InlineData("hôm nay ăn gì")]
    [InlineData("tuần này là tuần mấy")]
    [InlineData("3 ngày tới trời có mưa không")]
    public void Cau_ngoai_cong_viec_de_AI_tra_loi(string q) => Assert.Null(Sample.Ask(q));

    [Theory]
    [InlineData("có bao nhiêu việc", "Tổng 7 việc")]
    [InlineData("còn bao nhiêu", "Có 6 việc chưa xong")]
    [InlineData("hôm nay nhóm có gì", "Hôm nay nhóm có")]
    [InlineData("hôm nay tôi cần làm gì", "Hôm nay Khách nên lo 1 việc")]
    [InlineData("tuần này có gì", "Có 2 việc đến hạn trong tuần này")]
    [InlineData("3 ngày tới có gì", "Có 2 việc đến hạn trong 3 ngày tới")]
    public void Cau_ve_cong_viec_van_tinh_bang_du_lieu(string q, string start) => Assert.StartsWith(start, Sample.Ask(q));

    // Hôm nay thứ Năm 17/12/2026
    [Theory]
    [InlineData("có bao nhiêu việc hạn ngày mai", "đến hạn ngày mai (thứ Sáu, 18/12)")]
    [InlineData("mai có việc gì", "đến hạn ngày mai (thứ Sáu, 18/12)")]
    [InlineData("7 ngày tới có việc gì", "đến hạn trong 7 ngày tới (tính cả hôm nay)")]
    [InlineData("tuần sau có việc gì", "đến hạn trong tuần sau (21/12 – 27/12)")]
    [InlineData("tháng sau có bao nhiêu việc", "đến hạn trong tháng sau (01/01 – 31/01)")]
    [InlineData("tháng 1 có việc gì", "đến hạn trong tháng 01/2027")]
    [InlineData("cuối tuần có việc gì", "đến hạn trong cuối tuần này (19/12 – 20/12)")]
    [InlineData("việc nào hạn 18/12", "đến hạn thứ Sáu, 18/12")]
    [InlineData("việc hạn trước 20/12", "đến hạn trước Chủ nhật, 20/12")]
    [InlineData("từ 18/12 đến 5/1 có việc gì", "đến hạn từ 18/12 đến 05/01")]
    [InlineData("tuần này có bao nhiêu việc", "đến hạn trong tuần này (tới Chủ nhật 20/12)")]
    [InlineData("thứ 2 tuần sau có việc gì", "đến hạn thứ Hai, 21/12")]
    public void Viec_theo_ngay_duoc_hoi(string q, string label) => Assert.Contains(label, Sample.Ask(q));

    [Theory]
    [InlineData("hôm nay âm lịch là ngày mấy")]
    [InlineData("thứ 6 tuần sau là ngày mấy")]
    [InlineData("còn bao nhiêu ngày nữa đến hạn 30/12")]
    [InlineData("tuần sau có ngày lễ gì")]
    [InlineData("nếu bắt đầu từ 4/1 và làm trong 10 ngày làm việc thì xong ngày nào")]
    public void Cau_hoi_ve_lich_de_AI_tra_loi(string q) => Assert.Null(Sample.Ask(q));

    [Theory]
    [InlineData(2026, 12, 27, "thứ Bảy, 06/02/2027 (còn 41 ngày)")]
    [InlineData(2026, 2, 17, "thứ Ba, 17/02/2026 (hôm nay)")]
    [InlineData(2026, 2, 18, "thứ Bảy, 06/02/2027 (còn 353 ngày)")]
    public void Ngay_Tet_tinh_theo_lich_am(int y, int m, int d, string expected) =>
        Assert.Equal($"Mùng 1 Tết Nguyên đán sắp tới: {expected}.", GroupAssistant.TetNote(new DateTime(y, m, d)));
}
