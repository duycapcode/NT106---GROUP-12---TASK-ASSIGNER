using TaskFlow.Api.Controllers;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

public class ReplySuggestionTests
{
    [Theory]
    [InlineData("Mình đã hoàn thành phần của mình và sẽ nộp sớm nhé.")]
    [InlineData("Dạ em vừa gửi rồi ạ.")]
    [InlineData("Ok, mình làm xong rồi nhé.")]
    public void Thay_cau_tu_nhan_da_lam(string reply) =>
        Assert.Equal("- Huy nhắc nộp slide\nGợi ý trả lời: Ok, mình nắm thông tin rồi nhé.",
            GroupAssistant.DropFalseClaim("- Huy nhắc nộp slide\nGợi ý trả lời: " + reply));

    [Theory]
    [InlineData("Ok, mình đã nắm thông tin nhé.")]
    [InlineData("Bạn đã gửi file chưa?")]
    [InlineData("Mình làm xong thì báo bạn nhé.")]
    public void Giu_cau_binh_thuong(string reply) =>
        Assert.Equal("Gợi ý trả lời: " + reply, GroupAssistant.DropFalseClaim("Gợi ý trả lời: " + reply));

    [Fact]
    public void Loi_dan_co_san_thu_va_ngay_de_chia_lich()
    {
        var p = AssistantController.BuildSystemPrompt("", new DateTime(2026, 12, 25), "Nhân");
        Assert.Contains("thứ Sáu 25/12 (hôm nay), thứ Bảy 26/12, Chủ nhật 27/12", p);
    }
}

public class PlanDayCheckTests
{
    private static List<string> Check(string q, string a) => AnswerCheck.Check(a, q,
        [new AnswerCheck.TaskFact(57, "19/12", "Huy", "Viết báo cáo chương một", "Đang làm")], ["Huy"], new DateTime(2026, 12, 17));

    [Fact]
    public void Ngay_dau_dong_la_ngay_lam_nhung_khong_sau_han()
    {
        Assert.Empty(Check("lên kế hoạch", "- thứ Sáu 18/12: làm TF-57"));
        Assert.Single(Check("lên kế hoạch", "- thứ Hai 21/12: làm TF-57"));
        Assert.Empty(Check("lên kế hoạch, nộp ngày 22/12", "- thứ Hai 21/12: làm TF-57"));
    }
}
