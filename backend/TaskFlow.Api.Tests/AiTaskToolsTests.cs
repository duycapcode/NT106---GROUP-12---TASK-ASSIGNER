using System.Text.Json;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

/// <summary>
/// Kiểm thử AI Function Calling với lời gọi công cụ đúng, mơ hồ và lỗi: code phải chặn mọi tham số model
/// điền sai (mã việc bịa, người không có, ngày sai/đã qua, công cụ lạ, JSON hỏng) trước khi tới thẻ xác nhận.
/// </summary>
public class AiTaskToolsTests
{
    // Thứ Tư, 23/12/2026
    private static readonly DateOnly Today = new(2026, 12, 23);
    private static readonly Guid Me = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Huy = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid HuyTran = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid An = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly CmdProject TestPublic = new(12, "test public", [new(Me, "NhanAI"), new(Huy, "Huy Nguyễn"), new(An, "An")]);
    private static readonly CmdProject DoAn = new(13, "Đồ án mạng", [new(Me, "NhanAI"), new(HuyTran, "Huy Trần")]);

    private static CmdContext Ctx(string text, params CmdProject[] projects) => new(
        Me, Today, text, projects.Length > 0 ? projects : [TestPublic],
        [
            new(9, "cong viec test", 12, null, "doing", new DateOnly(2026, 12, 20)),
            new(11, "Viết báo cáo tuần", 12, Huy, "todo", null),
            new(12, "Viết báo cáo tháng", 12, null, "todo", null),
            new(20, "Thiết kế CSDL", 13, HuyTran, "todo", null),
        ]);

    private static AiCommandResult Run(string text, string tool, object args, params CmdProject[] projects) =>
        AiTaskTools.Validate([new AiToolCall(tool, JsonSerializer.Serialize(args))], Ctx(text, projects));

    /* ---------- Model không gọi công cụ / gọi sai ---------- */

    [Fact]
    public void Khong_goi_cong_cu_la_cau_hoi_thuong() =>
        Assert.True(AiTaskTools.Validate([], Ctx("TF-9 tới đâu rồi")).NotCommand);

    [Fact]
    public void Khong_goi_cong_cu_ma_tra_loi_bang_chu_thi_hoi_lai_bang_cau_co_dinh()
    {
        Assert.True(AiTaskTools.Validate([], Ctx("x"), "KHÔNG_PHẢI_LỆNH").NotCommand);
        var r = AiTaskTools.Validate([], Ctx("dời hạn đi"), "Đã xoá TF-9 cho bạn.");
        Assert.False(r.NotCommand);
        Assert.DoesNotContain("Đã xoá", r.Reply);
    }

    [Fact]
    public void Cong_cu_la_thi_bao_khong_lam_duoc()
    {
        var r = Run("gửi mail cho thầy", "send_email", new { to = "thay" });
        Assert.Null(r.Command);
        Assert.Equal(AiTaskTools.CanDo, r.Reply);
    }

    [Fact]
    public void Tham_so_JSON_hong_thi_hoi_lai()
    {
        var r = AiTaskTools.Validate([new AiToolCall("create_task", "{title: thiếu ngoặc")], Ctx("tạo việc"));
        Assert.Null(r.Command);
        Assert.NotNull(r.Reply);
    }

    [Fact]
    public void Model_hoi_lai_thi_chuyen_cau_hoi_cho_nguoi_dung()
    {
        var r = Run("sửa cái việc kia", "ask_user", new { question = "Bạn muốn sửa việc nào: TF-11 hay TF-12?" });
        Assert.Equal("Bạn muốn sửa việc nào: TF-11 hay TF-12?", r.Reply);
        Assert.Equal("ask_user", r.Tool);
    }

    [Fact]
    public void Nhieu_loi_goi_thi_moi_lenh_mot_the()
    {
        var r = AiTaskTools.Validate(
            [new("delete_task", """{"tasks":["TF-9"]}"""), new("delete_task", """{"tasks":["TF-11"]}""")],
            Ctx("xoá TF-9 rồi xoá TF-11"));
        Assert.Equal(["9"], Assert.IsType<DeleteTaskCommand>(r.Command).TaskIds);
        Assert.Equal(["11"], Assert.IsType<DeleteTaskCommand>(Assert.Single(r.More).Command).TaskIds);
    }

    /* ---------- Tạo việc ---------- */

    [Fact]
    public void Tao_viec_day_du()
    {
        var r = Run("tạo việc chuẩn bị slide demo hạn thứ 6 giao cho Huy ưu tiên cao", "create_task",
            new { title = "Chuẩn bị slide demo", due = "thứ 6", assignee = "Huy", priority = "high" });
        var c = Assert.IsType<CreateTaskCommand>(r.Command);
        Assert.Equal(("Chuẩn bị slide demo", "12", "2026-12-25", "high", Huy.ToString()), (c.Title, c.ProjectId, c.Due, c.Priority, c.AssigneeId));
    }

    [Fact]
    public void Model_tu_tinh_sai_ngay_thi_doc_lai_tu_cau_nguoi_dung()
    {
        // Model đổi "thứ 6" thành 26/12 (thứ Bảy): code đọc lại câu người dùng
        var r = Run("thêm việc in tài liệu hạn thứ 6", "create_task", new { title = "In tài liệu", due = "2026-12-26" });
        Assert.Equal("2026-12-25", Assert.IsType<CreateTaskCommand>(r.Command).Due);
    }

    [Fact]
    public void Han_da_qua_thi_hoi_lai()
    {
        var r = Run("tạo việc nộp bài hạn 20/12/2026", "create_task", new { title = "Nộp bài", due = "20/12/2026" });
        Assert.Null(r.Command);
        Assert.Contains("đã qua", r.Reply);
    }

    [Fact]
    public void Han_khong_doc_duoc_thi_hoi_lai()
    {
        var r = Run("tạo việc nộp bài hạn khi nào rảnh", "create_task", new { title = "Nộp bài", due = "khi nào rảnh" });
        Assert.Null(r.Command);
        Assert.Contains("chưa hiểu hạn", r.Reply);
    }

    [Fact]
    public void Thieu_ten_viec_thi_hoi_ten()
    {
        var r = Run("tạo việc mới đi", "create_task", new { title = "" });
        Assert.Equal("Bạn muốn tạo việc tên là gì?", r.Reply);
    }

    [Fact]
    public void Nguoi_nhan_model_tu_them_thi_bo_qua_giao_cho_minh()
    {
        // Người dùng không nhắc ai, model tự điền "An": không tin, giao cho chính người dùng
        var r = Run("tạo việc dọn dữ liệu mẫu", "create_task", new { title = "Dọn dữ liệu mẫu", assignee = "An" });
        Assert.Equal(Me.ToString(), Assert.IsType<CreateTaskCommand>(r.Command).AssigneeId);
    }

    [Fact]
    public void Nguoi_khong_co_trong_nhom_thi_bao()
    {
        var r = Run("tạo việc vẽ sơ đồ giao cho Minh", "create_task", new { title = "Vẽ sơ đồ", assignee = "Minh" });
        Assert.Null(r.Command);
        Assert.Contains("không có thành viên", r.Reply);
    }

    [Fact]
    public void Ten_trung_nhieu_nguoi_thi_hoi_lai()
    {
        var r = Run("tạo việc kiểm thử giao cho Huy", "create_task", new { title = "Kiểm thử", assignee = "Huy" }, TestPublic, DoAn);
        Assert.Null(r.Command);
        Assert.Contains("Huy Nguyễn", r.Reply);
        Assert.Contains("Huy Trần", r.Reply);
    }

    [Fact]
    public void Nhom_khong_co_thi_van_ra_the_va_bao_chon_nhom()
    {
        var r = Run("tạo việc viết kịch bản trong nhóm marketing", "create_task", new { title = "Viết kịch bản", group = "marketing" }, TestPublic, DoAn);
        Assert.Null(Assert.IsType<CreateTaskCommand>(r.Command).ProjectId);
        Assert.Contains("không thấy nhóm nào", r.Note);
    }

    [Fact]
    public void Nhieu_nhom_khong_noi_nhom_thi_de_the_hoi()
    {
        var r = Run("tạo việc ôn thi", "create_task", new { title = "Ôn thi" }, TestPublic, DoAn);
        Assert.Null(Assert.IsType<CreateTaskCommand>(r.Command).ProjectId);
    }

    /* ---------- Sửa, giao việc ---------- */

    [Fact]
    public void Ma_viec_model_tu_dien_thi_khong_nhan()
    {
        // Người dùng nói "cái việc test", model tự điền TF-11: hỏi lại thay vì sửa nhầm việc
        var r = Run("đổi hạn cái việc kia sang mai", "update_task", new { task = "TF-11", due = "mai" });
        Assert.Null(r.Command);
        Assert.Contains("\"Viết báo cáo tuần\"", r.Reply);
        Assert.DoesNotContain("TF-", r.Reply);
    }

    [Fact]
    public void Ma_viec_khong_ton_tai_thi_bao()
    {
        var r = Run("đổi hạn TF-999 sang mai", "update_task", new { task = "TF-999", due = "mai" });
        Assert.Contains("Không có công việc TF-999", r.Reply);
    }

    [Fact]
    public void Doi_han_va_trang_thai_bang_ma()
    {
        var r = Run("dời TF-9 sang thứ 2 tuần sau và chuyển qua chờ duyệt", "update_task",
            new { task = "TF-9", due = "thứ 2 tuần sau", status = "review" });
        var c = Assert.IsType<UpdateTaskCommand>(r.Command);
        Assert.Equal("9", c.TaskId);
        Assert.Equal("2026-12-28", c.Changes["due"]);
        Assert.Equal("review", c.Changes["status"]);
    }

    [Fact]
    public void Ten_viec_khop_nhieu_viec_thi_hoi_chon()
    {
        var r = Run("đổi ưu tiên viết báo cáo lên cao", "update_task", new { task = "viết báo cáo", priority = "high" });
        Assert.Null(r.Command);
        Assert.Contains("\"Viết báo cáo tuần\"", r.Reply);
        Assert.DoesNotContain("TF-", r.Reply);
        Assert.Contains("\"Viết báo cáo tháng\"", r.Reply);
    }

    [Fact]
    public void Ten_viec_khop_mot_viec()
    {
        var r = Run("đánh dấu viết báo cáo tháng là xong", "update_task", new { task = "viết báo cáo tháng", status = "done" });
        Assert.Equal("12", Assert.IsType<UpdateTaskCommand>(r.Command).TaskId);
    }

    [Fact]
    public void Khong_doi_gi_thi_hoi_doi_gi()
    {
        var r = Run("sửa TF-9", "update_task", new { task = "TF-9" });
        Assert.Contains("muốn đổi gì", r.Reply);
    }

    [Fact]
    public void Giao_viec_cho_nguoi_trong_nhom()
    {
        var r = Run("phân công TF-9 cho An", "assign_task", new { task = "TF-9", assignee = "An" });
        Assert.Equal(An.ToString(), Assert.IsType<UpdateTaskCommand>(r.Command).Changes["assigneeId"]);
    }

    [Fact]
    public void Giao_cho_nguoi_nhom_khac_thi_bao()
    {
        // TF-9 thuộc nhóm test public, Huy Trần chỉ ở nhóm Đồ án mạng
        var r = Run("giao TF-9 cho Huy Trần", "assign_task", new { task = "TF-9", assignee = "Huy Trần" }, TestPublic, DoAn);
        Assert.Contains("không có thành viên", r.Reply);
    }

    [Fact]
    public void Bo_giao_va_giao_trung_nguoi_cu()
    {
        var clear = Run("bỏ giao TF-11, để không ai làm", "assign_task", new { task = "TF-11", assignee = "không ai" });
        Assert.Null(Assert.IsType<UpdateTaskCommand>(clear.Command).Changes["assigneeId"]);

        var same = Run("giao TF-11 cho Huy", "assign_task", new { task = "TF-11", assignee = "Huy" });
        Assert.Contains("đã giao cho Huy Nguyễn", same.Reply);
    }

    [Fact]
    public void Nguoi_nhan_khong_co_trong_cau_thi_hoi_giao_cho_ai()
    {
        var r = Run("giao TF-9 đi", "assign_task", new { task = "TF-9", assignee = "An" });
        Assert.Contains("cho ai", r.Reply);
    }

    /* ---------- Xoá việc ---------- */

    [Fact]
    public void Model_goi_xoa_ma_nguoi_dung_khong_noi_xoa_thi_chan()
    {
        var ctx = Ctx("việc gỡ bỏ tính năng thừa giao lại cho An nhé");
        ctx = ctx with { Tasks = [.. ctx.Tasks, new(39, "gỡ bỏ tính năng thừa", 12, Me, "todo", null)] };
        var r = AiTaskTools.Validate([new("delete_task", """{"tasks":["TF-39"]}""")], ctx);
        Assert.Null(r.Command);
        Assert.Contains("ghi rõ", r.Reply);
    }

    [Fact]
    public void Xoa_nhieu_viec()
    {
        var r = Run("xoá TF-9 với TF-12", "delete_task", new { tasks = new[] { "TF-9", "TF-12" } });
        Assert.Equal(["9", "12"], Assert.IsType<DeleteTaskCommand>(r.Command).TaskIds);
    }

    [Fact]
    public void Xoa_co_mot_ma_sai_thi_khong_xoa_gi()
    {
        var r = Run("xoá TF-9 và TF-77", "delete_task", new { tasks = new[] { "TF-9", "TF-77" } });
        Assert.Null(r.Command);
        Assert.Contains("TF-77", r.Reply);
    }

    [Fact]
    public void Xoa_ma_khong_noi_viec_nao_thi_hoi()
    {
        var r = Run("xoá hết đi", "delete_task", new { tasks = new[] { "TF-9", "TF-11" } });
        Assert.Null(r.Command);
        Assert.Contains("xoá những việc nào", r.Reply);
    }

    [Fact]
    public void Model_dien_ten_day_du_khi_nguoi_dung_noi_mot_chu()
    {
        var r = Run("cho Huy làm luôn TF-12", "assign_task", new { task = "TF-12", assignee = "Huy Nguyễn" });
        Assert.Equal(Huy.ToString(), Assert.IsType<UpdateTaskCommand>(r.Command).Changes["assigneeId"]);
    }

    [Fact]
    public void Viec_duoc_nhac_o_cau_truoc_van_nhan()
    {
        // "xoá nó đi" sau khi vừa hỏi về TF-9: câu trước nằm trong Text
        var r = AiTaskTools.Validate([new("delete_task", """{"tasks":["TF-9"]}""")], Ctx("TF-9 còn cần không?\nxoá nó đi"));
        Assert.Equal(["9"], Assert.IsType<DeleteTaskCommand>(r.Command).TaskIds);
    }

    /* ---------- Ngày và định dạng phản hồi ---------- */

    [Theory]
    [InlineData("2026-12-30", "2026-12-30")]
    [InlineData("hôm nay", "2026-12-23")]
    [InlineData("mai", "2026-12-24")]
    [InlineData("ngày kia", "2026-12-25")]
    [InlineData("thứ 6", "2026-12-25")]
    [InlineData("thứ hai tuần sau", "2026-12-28")]
    [InlineData("cuối tuần", "2026-12-27")]
    [InlineData("3 ngày nữa", "2026-12-26")]
    [InlineData("5/1", "2027-01-05")]
    [InlineData("10/01/2027", "2027-01-10")]
    public void Doc_han(string text, string expected) =>
        Assert.Equal(expected, AiTaskTools.ParseDue(text, Today)?.ToString("yyyy-MM-dd"));

    [Theory]
    [InlineData("khi nào rảnh")]
    [InlineData("31/2")]
    [InlineData("Mai Anh")]
    public void Khong_doc_bua_han(string text) => Assert.Null(AiTaskTools.ParseDue(text, Today));

    [Fact]
    public void Doc_tool_calls()
    {
        var call = AiClient.ParseToolReply(
            """{"choices":[{"message":{"content":null,"tool_calls":[{"id":"1","type":"function","function":{"name":"create_task","arguments":"{\"title\":\"A\"}"}}]}}]}""");
        Assert.Equal("""{"title":"A"}""", Assert.Single(call.Calls).ArgumentsJson);
        var none = AiClient.ParseToolReply("""{"choices":[{"message":{"content":"KHÔNG_PHẢI_LỆNH"}}]}""");
        Assert.Empty(none.Calls);
        Assert.Equal("KHÔNG_PHẢI_LỆNH", none.Text);
        Assert.Equal(AiFailure.BadOutput, Assert.Throws<AiException>(() => AiClient.ParseToolReply("""{"choices":[]}""")).Failure);
    }

    [Fact]
    public void Schema_co_du_cong_cu_va_tham_so_bat_buoc()
    {
        var json = JsonSerializer.Serialize(AiTaskTools.Schema);
        foreach (var name in new[] { "create_task", "update_task", "assign_task", "delete_task", "ask_user" })
            Assert.Contains($"\"name\":\"{name}\"", json);
        Assert.Contains("\"required\":[\"title\"]", json);
        Assert.Contains("\"required\":[\"task\",\"assignee\"]", json);
    }

    [Theory]
    [InlineData("testAI")]
    [InlineData("testA")]
    [InlineData("NhanAI")]
    public void Nhan_ten_tai_khoan_lan_biet_danh(string who)
    {
        var g = new CmdProject(12, "test public", [new(Me, "NhanAI", "testAI"), new(Huy, "Huy Nguyễn", "huy.ng")]);
        var r = Run($"tạo việc Ôn thi, hạn Chủ nhật 27/12, giao cho {who}", "create_task", new { title = "Ôn thi", due = "Chủ nhật 27/12", assignee = who }, g);
        var c = Assert.IsType<CreateTaskCommand>(r.Command);
        Assert.Equal((Me.ToString(), "2026-12-27"), (c.AssigneeId, c.Due));
    }

    [Theory]
    [InlineData("tới hết t7", "2026-12-26")]
    [InlineData("CN", "2026-12-27")]
    [InlineData("thứ 6 25/12", "2026-12-25")]
    [InlineData("Chủ nhật 3/1", "2027-01-03")]
    public void Doc_thu_viet_tat_va_ngay_ghi_ro(string text, string expected) =>
        Assert.Equal(expected, AiTaskTools.ParseDue(text, Today)?.ToString("yyyy-MM-dd"));
}
