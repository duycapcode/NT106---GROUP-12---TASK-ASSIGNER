using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

public class PlanTasksTests
{
    private static FactTask T(int code, string title, string status = "todo") => new(code, title, status, "medium", new(2027, 1, 3), null, null);
    private static readonly List<FactTask> Tasks =
        [T(30, "Sửa lỗi"), T(32, "Viết báo cáo"), T(35, "Làm slide báo cáo"), T(38, "Fix lỗi"), T(40, "Viết báo cáo", "done")];

    [Theory]
    [InlineData("Viết nội dung báo cáo đồ án", "Viết báo cáo", true)]
    [InlineData("Viết báo cáo", "viết báo cáo đồ án hạn thứ 6", true)]
    [InlineData("Viết phần giới thiệu của báo cáo", "Viết báo cáo", false)]
    [InlineData("Kiểm tra và chỉnh sửa lại báo cáo", "Làm slide báo cáo", false)]
    [InlineData("Viết báo cáo chương 1", "Viết báo cáo chương 2", false)]
    public void Cung_mot_viec(string a, string b, bool same) => Assert.Equal(same, PlanTasks.SameWork(a, b));

    [Fact]
    public void Viec_lien_quan_khong_gom_viec_da_xong_hay_khac_chu_de() =>
        Assert.Equal([32, 35], PlanTasks.Related("viết báo cáo đồ án hạn thứ 6", Tasks).Select(t => t.Code));

    [Fact]
    public void Danh_dau_buoc_da_co()
    {
        var items = PlanTasks.MarkExisting([new("Viết nội dung báo cáo", "2026-12-24", "high"), new("Lập dàn ý báo cáo", "2026-12-23", "high")], Tasks);
        Assert.Equal(["TF-32", null], items.Select(i => i.Existing));
        Assert.Contains("\"existing\":\"TF-32\"", AiChannelBot.PlanEmbed("x", items));
    }
}
