using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

public class ClarifyTests
{
    [Theory]
    [InlineData("HỎI LẠI: Bạn đang hỏi việc nào, TF-157 hay TF-159?", "Bạn đang hỏi việc nào, TF-157 hay TF-159?")]
    [InlineData("hỏi lại: bạn cần giúp phần nào", "bạn cần giúp phần nào?")]
    [InlineData("- HỎI LẠI: \"Bạn ấy là ai?\"", "Bạn ấy là ai?")]
    [InlineData("HỎI LẠI: Bạn muốn sửa việc nào? (TF-159, TF-162 hay việc khác?)", "Bạn muốn sửa việc nào? (TF-159, TF-162 hay việc khác?)")]
    // Thử thật: model lập luận trước rồi mới hỏi lại ở cuối đoạn; chỉ đăng câu hỏi, bỏ phần lập luận
    [InlineData("Theo danh sách công việc, TF-9 và TF-11 đều còn 2 ngày đến hạn nên cần ưu tiên. Tuy nhiên, tin nhắn không xác định rõ việc nào, nên cần hỏi lại để tránh đoán sai. HỎI LẠI: Bạn muốn ưu tiên việc nào trong số TF-9 hay TF-11?", "Bạn muốn ưu tiên việc nào trong số TF-9 hay TF-11?")]
    public void Doc_cau_hoi_lai(string answer, string question) => Assert.Equal(question, GroupAssistant.ClarifyQuestion(answer));

    [Theory]
    [InlineData("Ưu tiên TF-159 vì hạn 18/12.")]
    [InlineData("TF-9 xong rồi. Nếu cần bạn có thể hỏi lại sau.")]
    [InlineData("Bạn có thể hỏi lại Huy về việc này.")]
    [InlineData("HỎI LẠI:")]
    public void Cau_tra_loi_thuong_khong_phai_hoi_lai(string answer) => Assert.Null(GroupAssistant.ClarifyQuestion(answer));

    [Theory]
    [InlineData("Câu hỏi \"việc đó\" không rõ chỉ việc nào trong danh sách công việc của nhóm. Vui lòng xác định rõ bạn đang hỏi về TF-159, TF-157 hay một nhiệm vụ khác để mình hỗ trợ.",
        "Vui lòng xác định rõ bạn đang hỏi về TF-159, TF-157 hay một nhiệm vụ khác để mình hỗ trợ.")]
    [InlineData("Không rõ \"bạn ấy\" là ai hoặc việc gì. Vui lòng chỉ rõ tên người và công việc cụ thể để mình kiểm tra lịch trình.",
        "Không rõ \"bạn ấy\" là ai hoặc việc gì. Vui lòng chỉ rõ tên người và công việc cụ thể để mình kiểm tra lịch trình.")]
    [InlineData("Câu hỏi \"cái đó\" chưa rõ chỉ về công việc nào. Bạn muốn hỏi TF-159 hay TF-160?", "Bạn muốn hỏi TF-159 hay TF-160?")]
    [InlineData("Bạn ấy là ai và đang làm việc gì? Bạn muốn hỏi về Minh Khoa hay Huy?", "Bạn ấy là ai và đang làm việc gì? Bạn muốn hỏi về Minh Khoa hay Huy?")]
    [InlineData("Việc đó là gì? Bạn đang hỏi TF-9, TF-11 hay việc tạo luồng báo lỗi lag vừa được nhắc đến?",
        "Việc đó là gì? Bạn đang hỏi TF-9, TF-11 hay việc tạo luồng báo lỗi lag vừa được nhắc đến?")]
    public void Nhan_ra_hoi_lai_khong_dung_dang(string answer, string question) =>
        Assert.Equal(question, GroupAssistant.ClarifyQuestion(answer));

    [Theory]
    [InlineData("TF-157 đang do Huy Nguyễn làm và chưa có thông tin chi tiết về nội dung cần phân chia. Bạn có thể gõ \"@AI TaskFlow lập kế hoạch\" để yêu cầu tôi gợi ý cách chia.")]
    [InlineData("Theo danh sách công việc, việc cần làm trước nhất là TF-162 vì hạn gần nhất. Tin nhắn chưa rõ ai lo phần demo.")]
    [InlineData("Minh Khoa cần nộp sơ đồ kiến trúc trước hạn 18/12.")]
    [InlineData("TF-161 cần làm ngay vì còn 9 ngày. Bạn muốn tập trung vào việc nào trước: TF-157 hay TF-158?")]
    public void Cau_tra_loi_co_noi_chua_ro_van_la_tra_loi(string answer) => Assert.Null(GroupAssistant.ClarifyQuestion(answer));

    [Fact]
    public void Bo_goi_bot_khoi_tin() => Assert.Equal("việc đó xong chưa?", GroupTaskData.StripMention("@AI TaskFlow việc đó xong chưa?"));
}
