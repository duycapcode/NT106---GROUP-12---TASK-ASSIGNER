using System.Text.Json;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

public class AiSeveralTests
{
    private static readonly Guid Me = Guid.NewGuid(), An = Guid.NewGuid();
    private static CmdContext Ctx(string text) => new(Me, new(2026, 12, 25), text, [new(12, "nhóm", [new(Me, "Nhân"), new(An, "An")])],
        [new(9, "Kiểm thử app", 12, null, "doing", null), new(12, "Viết báo cáo", 12, null, "todo", null)]);
    private static AiToolCall Call(string tool, object args) => new(tool, JsonSerializer.Serialize(args));

    [Fact]
    public void Hai_viec_moi_moi_viec_mot_the_va_khong_lay_nham_han()
    {
        var r = AiTaskTools.Validate([Call("create_task", new { title = "mua nước", due = "mai" }), Call("create_task", new { title = "in poster" })],
            Ctx("tạo việc mua nước hạn mai và việc in poster"));
        Assert.Equal("2026-12-26", Assert.IsType<CreateTaskCommand>(r.Command).Due);
        Assert.Equal(("in poster", ""), (((CreateTaskCommand)r.More[0].Command!).Title, ((CreateTaskCommand)r.More[0].Command!).Due));
    }

    [Fact]
    public void Lenh_sau_chua_ro_thi_hoi_lai_chu_khong_bo_qua()
    {
        var r = AiTaskTools.Validate([Call("update_task", new { task = "TF-9", status = "done" }), Call("assign_task", new { task = "TF-12", assignee = "Minh" })],
            Ctx("đánh dấu xong TF-9 rồi giao TF-12 cho Minh"));
        Assert.IsType<UpdateTaskCommand>(r.Command);
        Assert.Contains("Minh", Assert.Single(r.More).Reply);
    }

    [Fact]
    public void Sua_cung_mot_viec_thi_gop_vao_mot_the()
    {
        var r = AiTaskTools.Validate([Call("update_task", new { task = "TF-9", status = "done" }), Call("assign_task", new { task = "TF-9", assignee = "An" })],
            Ctx("TF-9 xong rồi, giao cho An"));
        Assert.Empty(r.More);
        Assert.Equal(["status", "assigneeId"], Assert.IsType<UpdateTaskCommand>(r.Command).Changes.Keys);
    }

    [Theory]
    [InlineData("tạo việc mua nước và việc in poster, hạn mai", 2)]
    [InlineData("tạo việc A, tạo việc B rồi thêm việc C", 3)]
    [InlineData("tạo việc mua bánh và nước hạn mai", 1)]
    [InlineData("tạo việc họp nhóm, việc này gấp", 1)]
    [InlineData("tạo việc \"dọn dẹp và việc nhà\"", 1)]
    [InlineData("giao TF-9 cho An", 1)]
    public void Dem_so_viec_can_tao(string text, int want) => Assert.Equal(want, AiTaskTools.CountCreates(text));

    [Fact]
    public void Doc_thieu_viec_thi_bao()
    {
        const string q = "tạo việc mua nước và việc in poster";
        var r = AiTaskTools.WarnMissing(AiTaskTools.Validate([Call("create_task", new { title = "mua nước" })], Ctx(q)), q);
        Assert.Contains("2 việc", Assert.Single(r.More).Reply);
    }
}
