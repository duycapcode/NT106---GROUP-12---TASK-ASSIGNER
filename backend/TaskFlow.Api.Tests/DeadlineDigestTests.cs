using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

public class DeadlineDigestTests
{
    private static readonly DateOnly Today = new(2026, 12, 23);
    private static readonly Guid Huy = Guid.NewGuid(), An = Guid.NewGuid(), Linh = Guid.NewGuid();
    private static readonly Dictionary<Guid, string> Members = new() { [Huy] = "Huy", [An] = "An", [Linh] = "Linh" };

    [Fact]
    public void Khong_co_viec_gap_thi_khong_dang()
    {
        var tasks = new List<DigestTask> { new(1, "Việc xa", Huy, Today.AddDays(5)) };
        Assert.Null(DeadlineDigest.Build(Today, tasks, new Dictionary<Guid, int>(), Members));
    }

    [Fact]
    public void Chia_muc_qua_han_hom_nay_ngay_mai()
    {
        var text = DeadlineDigest.Build(Today, [
            new(1, "Nộp báo cáo", Huy, Today.AddDays(-2)),
            new(2, "Họp nhóm", An, Today),
            new(3, "Sửa giao diện", An, Today.AddDays(1)),
            new(4, "Việc xa", An, Today.AddDays(9)),
        ], new Dictionary<Guid, int> { [Huy] = 1, [An] = 3 }, Members)!;

        Assert.StartsWith("⏰ Nhắc hạn ngày 23/12", text);
        Assert.Contains("Quá hạn (1):\n- TF-1 «Nộp báo cáo» · Huy · trễ 2 ngày", text);
        Assert.Contains("Đến hạn hôm nay (1):\n- TF-2 «Họp nhóm» · An", text);
        Assert.Contains("Ngày mai (1):\n- TF-3 «Sửa giao diện» · An", text);
        Assert.DoesNotContain("TF-4", text);
    }

    [Fact]
    public void Goi_y_nguoi_it_viec_nhan_bot_khi_mot_nguoi_don_viec()
    {
        var text = DeadlineDigest.Build(Today, [
            new(1, "A", Huy, Today),
            new(2, "B", Huy, Today.AddDays(1)),
        ], new Dictionary<Guid, int> { [Huy] = 5, [An] = 2, [Linh] = 0 }, Members)!;
        Assert.Contains("Huy đang dồn 2 việc gấp; Linh đang ít việc nhất (0 việc chưa xong), có thể nhận bớt.", text);
    }

    [Fact]
    public void Goi_y_giao_viec_gap_chua_co_nguoi()
    {
        var text = DeadlineDigest.Build(Today, [new(7, "Chuẩn bị demo", null, Today.AddDays(1))],
            new Dictionary<Guid, int>(), Members)!;
        Assert.Contains("TF-7 «Chuẩn bị demo» · chưa giao ai", text);
        Assert.Contains("TF-7 sắp/đã tới hạn mà chưa có người làm, nên giao ngay.", text);
    }

    [Fact]
    public void Nhieu_viec_thi_rut_gon_va_khong_qua_dai()
    {
        var tasks = Enumerable.Range(1, 40).Select(i => new DigestTask(i, new string('x', 80), Huy, Today.AddDays(-1))).ToList();
        var text = DeadlineDigest.Build(Today, tasks, new Dictionary<Guid, int> { [Huy] = 40 }, Members)!;
        Assert.Contains("… và 32 việc khác", text);
        Assert.True(text.Length <= 2000);
    }
}
