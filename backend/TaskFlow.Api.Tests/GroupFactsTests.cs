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
}
