using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

/// <summary>Cùng các ca với frontend tests/unit/answerCheck.spec.ts, để hai bản luật không lệch nhau.</summary>
public class AnswerCheckTests
{
    private static readonly List<AnswerCheck.TaskFact> Facts =
    [
        new(159, "18/12", "Minh Khoa", "Vẽ sơ đồ kiến trúc hệ thống", "Chờ duyệt"),
        new(157, "19/12", "Huy Nguyễn", "Xây dựng server chat TCP", "Đang làm"),
        new(162, "21/12", "Minh Khoa", "Kiểm thử kết nối socket", "Cần làm"),
        new(158, "22/12", "Khách", "Đồng bộ dữ liệu thời gian thực", "Đang làm"),
        new(160, "23/12", "Khách", "Viết báo cáo chương 1", "Cần làm"),
        new(161, "26/12", "Anh Minh", "Kịch bản demo cuối kỳ", "Cần làm"),
        new(140, "22/12", "Khách", "Lập kế hoạch đợt làm việc", "Cần làm"),
    ];

    private static List<string> Check(string q, string a) =>
        AnswerCheck.Check(a, q, Facts, ["Minh Khoa", "Huy Nguyễn", "Anh Minh", "Khách"], new DateTime(2026, 12, 17));

    [Fact]
    public void Bat_loi_ghi_lai_tu_AI_that()
    {
        Assert.Equal(["TF-159 không phải việc của Anh Minh (người làm: Minh Khoa)"],
            Check("Anh Minh phụ trách việc gì?", "Anh Minh phụ trách TF-159 và TF-161."));
        Assert.Equal(["TF-159 không phải việc của Anh Minh (người làm: Minh Khoa)", "TF-162 không phải việc của Anh Minh (người làm: Minh Khoa)"],
            Check("Anh Minh phụ trách việc gì?", "Anh Minh phụ trách vẽ sơ đồ kiến trúc, kiểm thử kết nối socket và kịch bản demo cuối kỳ."));
        Assert.Equal(["Minh Khoa không làm TF-157 (người làm: Huy Nguyễn)"],
            Check("Gợi ý thứ tự làm việc?", "Tiếp theo là TF-157 và TF-162 do Minh Khoa đang bận."));
        Assert.Equal(["TF-159 chưa trễ hạn (hạn 18/12)"], Check("Gợi ý?", "Ưu tiên xử lý TF-159 vì đã hết hạn ngày mai."));
        Assert.Equal(["TF-158 hạn là 22/12, không phải ngày mai"],
            Check("Tóm tắt?", "Đồng bộ dữ liệu thời gian thực đang được xử lý với hạn chót là ngày mai."));
        Assert.Equal(["TF-157 đang ở trạng thái Đang làm, không phải đã xong"], Check("TF-157 sao rồi?", "TF-157 đã xong."));
        Assert.Equal(["TF-999 không có trong danh sách việc đang mở của nhóm"], Check("Gợi ý?", "Làm TF-999 trước."));
    }

    [Theory]
    [InlineData("Gợi ý?", "Nên hoàn tất TF-157 rồi gửi chờ duyệt trước 19/12.")]
    [InlineData("TF-157 xong chưa?", "TF-157 chưa xong, Huy Nguyễn đang làm.")]
    [InlineData("Gợi ý?", "TF-159 hết hạn ngày mai, nên làm TF-159 ngay hôm nay.")]
    [InlineData("Gợi ý?", "TF-159 (vẽ sơ đồ), TF-162 của Minh Khoa cần xong trước.")]
    [InlineData("Anh Minh phụ trách việc gì?", "Anh Minh làm TF-161. Gõ \"@AI TaskFlow lập kế hoạch\" để chia việc.")]
    [InlineData("Việc của mình?", "Bạn nên làm TF-158 trước, hạn 22/12.")]
    public void Cau_dung_khong_bi_bao_sai(string q, string a) => Assert.Empty(Check(q, a));

    [Fact]
    public void Viec_chua_dat_han_ma_AI_ghi_ngay_thi_bao_sai()
    {
        var facts = new List<AnswerCheck.TaskFact> { new(170, "", "Khách", "Việc chưa đặt hạn", "Cần làm") };
        Assert.Equal(["TF-170 chưa đặt hạn, không phải 20/12"],
            AnswerCheck.Check("TF-170 hạn 20/12.", "Gợi ý?", facts, ["Khách"], new DateTime(2026, 12, 17)));
    }

    private static readonly AnswerCheck.TaskFact Tf11 = new(11, "20/12", "Vị vua không ngai giữa thời loạn thế", "123", "Đang làm");
    private static readonly AnswerCheck.TaskFact Tf157 = new(157, "19/12", "Huy Nguyễn", "Xây dựng server chat TCP", "Đang làm");

    [Theory]
    [InlineData("TF-11 là việc viết truyện ngắn với đề tài \"Vị vua không ngai giữa thời loạn thế\", đang được làm.")]
    [InlineData("TF-11 «Viết báo cáo»: đang làm.")]
    [InlineData("TF-157 (“Vẽ sơ đồ kiến trúc”) còn 2 ngày.")]
    public void Ghi_sai_ten_viec_bi_bat(string answer) =>
        Assert.Contains(AnswerCheck.Check(answer, "việc đó xong chưa?", [Tf11, Tf157], [], new DateTime(2026, 12, 17)),
            i => i.Contains("ghi sai tên việc"));

    [Theory]
    [InlineData("TF-11 «123»: Đang làm.")]
    [InlineData("TF-157 là việc server chat của Huy Nguyễn, hạn 19/12.")]
    [InlineData("TF-157 là việc gấp nhất, nên làm trước.")]
    [InlineData("TF-157 là việc của Huy Nguyễn.")]
    [InlineData("Ưu tiên TF-157 (hạn 19/12) trước.")]
    [InlineData("TF-157 «Xây dựng server chat» đang làm.")]
    public void Ten_dung_hoac_khong_ghi_ten_thi_qua(string answer) =>
        Assert.DoesNotContain(AnswerCheck.Check(answer, "việc nào gấp?", [Tf11, Tf157], [], new DateTime(2026, 12, 17)),
            i => i.Contains("ghi sai tên việc"));
}
