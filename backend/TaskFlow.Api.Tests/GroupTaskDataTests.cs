using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

public class GroupTaskDataTests
{
    [Fact]
    public void Han_luu_UTC_doi_sang_ngay_Viet_Nam()
    {
        // Frontend lưu hạn 18/12 (nửa đêm giờ VN) thành 17/12 17:00 UTC
        Assert.Equal(new DateOnly(2026, 12, 18), GroupTaskData.LocalDay(new DateTime(2026, 12, 17, 17, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void Gio_tin_nhan_doi_sang_gio_Viet_Nam() =>
        Assert.Equal(new DateTime(2026, 12, 17, 9, 28, 0), GroupTaskData.LocalTime(new DateTime(2026, 12, 17, 2, 28, 0, DateTimeKind.Utc)));

    [Fact]
    public void Danh_sach_cho_AI_doc_lai_duoc_va_khop_du_lieu_soat()
    {
        var data = new GroupTaskData(Sample.Tasks, Sample.People, Sample.Today);
        var context = data.Context();
        Assert.StartsWith("- TF-159 | Vẽ sơ đồ kiến trúc hệ thống | Chờ duyệt | còn 1 ngày, trong tuần này (hạn 18/12) | Minh Khoa", context);
        Assert.DoesNotContain("TF-150", context);
        var parsed = AnswerCheck.ParseTasks(context);
        Assert.Equal(data.CheckFacts().Select(f => (f.Code, f.Due, f.Assignee, f.Status)),
            parsed.Select(f => (f.Code, f.Due, f.Assignee, f.Status)));
    }
}
