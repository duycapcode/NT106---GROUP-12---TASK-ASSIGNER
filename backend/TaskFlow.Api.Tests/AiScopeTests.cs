using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Controllers;
using TaskFlow.Api.Data;
using TaskFlow.Api.Models;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

/// <summary>Hỏi về cả nhóm / của tôi / tuần này; nhóm tự bật nhắc hạn.</summary>
public class AiScopeTests
{
    // Thứ Tư 23/12/2026, đúng dữ liệu nhóm "test public" khi phát hiện lỗi
    private static readonly DateOnly Wed = new(2026, 12, 23);
    private static readonly Guid Me = Guid.NewGuid(), Vua = Guid.NewGuid();
    private static readonly List<FactPerson> People = [new(Me, "NhanAI"), new(Vua, "Vị vua")];
    private static readonly List<FactTask> Tasks =
    [
        new(30, "Sửa lỗi", "todo", "medium", new(2026, 12, 27), Me, null),
        new(32, "Viết báo cáo", "todo", "medium", new(2027, 1, 3), Vua, null),
        new(38, "Fix lỗi", "todo", "medium", new(2026, 12, 24), Me, null),
        new(40, "Họp", "todo", "medium", new(2026, 12, 25), Vua, null),
    ];
    private static string Ask(string q) => GroupFacts.Answer(q, Tasks, People, Me, Wed)!;

    [Theory]
    [InlineData("hôm nay nhóm có gì")]
    [InlineData("hôm nay nhóm mình có gì")]
    [InlineData("nhóm nên làm gì trước")]
    public void Hoi_ve_nhom_thi_co_viec_cua_moi_nguoi(string q)
    {
        Assert.Contains("TF-40", Ask(q));
        Assert.Contains("TF-38", Ask(q));
    }

    [Fact]
    public void Hom_nay_nhom_khong_giau_viec_sap_han_khi_co_viec_dang_lam()
    {
        List<FactTask> tasks = [.. Tasks.Select(t => t.Code == 30 ? t with { Status = "doing" } : t)];
        var a = GroupFacts.Answer("hôm nay nhóm có gì", tasks, People, Me, Wed)!;
        Assert.StartsWith("Hôm nay nhóm có 1 việc đang làm, 2 việc đến hạn trong 3 ngày tới (còn 1 việc khác hạn xa hơn):", a);
        foreach (var c in new[] { 30, 38, 40 }) Assert.Contains($"TF-{c} ", a);
    }

    [Theory]
    [InlineData("hôm nay tôi có gì")]
    [InlineData("hôm nay tôi có gì trong nhóm")]
    [InlineData("việc của tôi sắp đến hạn")]
    [InlineData("tuần này tôi có gì")]
    public void Hoi_ve_minh_thi_khong_co_viec_nguoi_khac(string q)
    {
        Assert.Contains("TF-38", Ask(q));
        Assert.DoesNotContain("TF-40", Ask(q));
        Assert.DoesNotContain("TF-32", Ask(q));
    }

    [Fact]
    public void Tuan_nay_tinh_toi_het_chu_nhat()
    {
        var a = Ask("tuần này nhóm có gì");
        Assert.Contains("TF-30", a);
        Assert.DoesNotContain("TF-32", a);
    }

    [Theory]
    [InlineData("Sau đó mới làm TF-30 vào tuần tới.", true)]
    [InlineData("Làm TF-30 trong tuần này, đừng để sang tuần sau.", false)]
    [InlineData("Làm TF-32 vào tuần sau.", false)]
    public void Bat_cau_xep_viec_tuan_nay_sang_tuan_sau(string answer, bool wrong)
    {
        var facts = new List<AnswerCheck.TaskFact> { new(30, "27/12", "NhanAI"), new(32, "03/01", "Vị vua") };
        var issues = AnswerCheck.Check(answer, "Lên kế hoạch tuần này", facts, [], Wed.ToDateTime(TimeOnly.MinValue));
        Assert.Equal(wrong, issues.Count > 0);
    }

    [Fact]
    public void Loc_nhom_da_bat_dich_duoc_sang_sql()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost;Database=x").Options;
        using var db = new AppDbContext(options);
        int[] enabled = [12];
        Assert.Contains("Project_Id", db.Tasks.Where(t => enabled.Contains(t.ProjectId) && t.Title != null).Select(t => t.TaskId).ToQueryString());
        Assert.Contains("WHERE", db.Channels.Where(c => enabled.Contains(c.ProjectId) && c.AiAccess).Select(c => c.ProjectId).ToQueryString());
    }

    [Fact]
    public void Nhac_han_mac_dinh_tat_va_nho_nhom_da_bat()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ai-groups-{Guid.NewGuid():N}", "ai-groups.json");
        try
        {
            var s = new AiGroupSettings(path);
            Assert.Empty(s.DigestProjects());
            s.Set(13, new(DeadlineDigest: true));
            var again = new AiGroupSettings(path);   // như khởi động lại máy chủ
            Assert.Equal([13], again.DigestProjects());

            File.WriteAllText(path, "{hỏng");
            Assert.Empty(new AiGroupSettings(path).DigestProjects());
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }
}
