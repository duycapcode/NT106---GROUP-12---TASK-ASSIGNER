using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

public class SummaryNuanceTests
{
    private static string Note(string text) => GroupAssistant.WithNuance([new("VT", text, null)])[0].Text;

    [Theory]
    [InlineData("không phải lỗi mất avt mà hình như do m chuyển dữ liệu lên azure", "(chỉ là phỏng đoán)")]
    [InlineData("này hơi khê chắc do cái công nghệ mình chọn", "(chỉ là phỏng đoán)")]
    public void Ghi_ro_phong_doan(string text, string note) => Assert.EndsWith(note, Note(text));

    [Theory]
    [InlineData("hết lỗi rồi")]
    [InlineData("chắc chắn mai nộp")]
    [InlineData("thì ra là vậy")]
    public void Tin_thuong_giu_nguyen(string text) => Assert.Equal(text, Note(text));

    [Theory]
    [InlineData("@NhanAI  nào xong AI thì giải thích lại nha", true)]
    [InlineData("nếu mai mưa thì nghỉ họp", true)]
    [InlineData("hết lỗi rồi", false)]
    public void Nhan_ra_loi_nho_co_dieu_kien(string text, bool yes) => Assert.Equal(yes, GroupAssistant.IsConditional(text));

    [Theory]
    [InlineData("- NhanAI cam kết sẽ đổi avatar.", 1)]
    [InlineData("- VT nhờ NhanAI đổi avatar.", 0)]
    [InlineData("- ducne xác nhận còn lỗi.", 0)]
    public void Khong_gan_loi_cho_nguoi_khong_nhan(string answer, int issues) => Assert.Equal(issues,
        GroupAssistant.SpeechByOthers(answer, [new("VT", "@ducne @NhanAI đổi avt", null), new("ducne", "vẫn lỗi hả", null)]).Count);

    [Fact]
    public void Bo_dau_a_cong_nhung_giu_email() =>
        Assert.Equal("- VT nhắn ducne và NhanAI, gửi a.b@mail.com", GroupAssistant.WithoutMentions("- @VT nhắn @ducne và @NhanAI, gửi a.b@mail.com"));
}
