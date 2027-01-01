using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

public class AiLimitsTests
{
    private sealed class Net(Func<string, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public List<string> Models = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var m = JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct)).RootElement.GetProperty("model").GetString()!;
            Models.Add(m);
            return await reply(m, ct);
        }
    }
    private static HttpResponseMessage Say(int code, string body) => new((HttpStatusCode)code) { Content = new StringContent(body) };
    private const string Ok = """{"choices":[{"message":{"content":"ok"}}]}""";
    private static AiClient Make(Net net, AiLimits limits, IHttpContextAccessor? who = null, int perMinute = 8) =>
        new(new HttpClient(net), Options.Create(new AiOptions { ApiKey = "k", Model = "a", FallbackModel = "b", FailoverSeconds = 1, UserPerMinute = perMinute }), null, limits, who);

    [Fact]
    public async Task Het_luot_ca_hai_model_thi_bao_so_giay_va_khong_goi_nua()
    {
        var net = new Net((m, _) => Task.FromResult(Say(429, m == "a" ? "\"retryDelay\": \"41s\"" : "Please retry in 20.3s")));
        var ai = Make(net, new AiLimits());
        for (var i = 0; i < 2; i++)
        {
            var ex = await Assert.ThrowsAsync<AiException>(() => ai.ChatJsonAsync("s", "u", default));
            Assert.Equal(429, ex.StatusCode);
            Assert.InRange(ex.RetryAfter!.Value, 19, 21);
            Assert.Contains("giây", ex.Message);
        }
        Assert.Equal(["a", "b"], net.Models);
    }

    [Fact]
    public async Task Het_luot_trong_ngay_thi_noi_ro()
    {
        var ai = Make(new Net((_, _) => Task.FromResult(Say(429, "GenerateRequestsPerDayPerProjectPerModel-FreeTier retry in 3s"))), new AiLimits());
        Assert.Contains("hôm nay", (await Assert.ThrowsAsync<AiException>(() => ai.ChatJsonAsync("s", "u", default))).Message);
    }

    [Fact]
    public async Task Model_chinh_dung_im_thi_chuyen_som_va_lan_sau_goi_model_kia_truoc()
    {
        var net = new Net(async (m, ct) => { if (m == "a") await Task.Delay(30_000, ct); return Say(200, Ok); });
        var ai = Make(net, new AiLimits());
        Assert.Equal("ok", await ai.ChatJsonAsync("s", "u", default));
        Assert.Equal("ok", await ai.ChatJsonAsync("s", "u", default));
        Assert.Equal(["a", "b", "b"], net.Models);
    }

    [Fact]
    public async Task Nguoi_dung_tu_huy_thi_khong_chuyen_model()
    {
        var net = new Net(async (_, ct) => { await Task.Delay(30_000, ct); return Say(200, Ok); });
        using var stop = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Make(net, new AiLimits()).ChatJsonAsync("s", "u", stop.Token));
        Assert.Equal(["a"], net.Models);
    }

    [Fact]
    public async Task Moi_nguoi_co_gioi_han_rieng_va_mot_yeu_cau_chi_tinh_mot_lan()
    {
        var limits = new AiLimits();
        var net = new Net((_, _) => Task.FromResult(Say(200, Ok)));
        AiClient As(string user) => Make(net, limits, new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = new(new ClaimsIdentity([new Claim("sub", user)])) } }, 2);
        var one = As("an");
        for (var i = 0; i < 5; i++) await one.ChatJsonAsync("s", "u", default);   // cùng một yêu cầu
        await As("an").ChatJsonAsync("s", "u", default);
        var ex = await Assert.ThrowsAsync<AiException>(() => As("an").ChatJsonAsync("s", "u", default));
        Assert.StartsWith("Bạn hỏi AI hơi nhanh", ex.Message);
        await As("huy").ChatJsonAsync("s", "u", default);
    }

    [Fact]
    public void Qua_mot_phut_thi_hoi_tiep_duoc()
    {
        var l = new AiLimits(); var t = new DateTime(2026, 12, 25);
        Assert.Equal(0, l.Ask("an", 1, t));
        Assert.Equal(50, l.Ask("an", 1, t.AddSeconds(10)));
        Assert.Equal(0, l.Ask("an", 1, t.AddSeconds(60)));
    }

    [Theory]
    [InlineData("đầu tháng sau", "2027-01-01")]
    [InlineData("cuối tháng", "2026-12-31")]
    [InlineData("cuối tháng sau", "2027-01-31")]
    [InlineData("giữa tháng sau", "2027-01-15")]
    [InlineData("đầu tuần sau", "2026-12-28")]
    [InlineData("2 tuần nữa", "2027-01-08")]
    [InlineData("thứ 6", "2026-12-25")]
    [InlineData("tuần sau", "2027-01-01")]
    public void Doc_ngay_tuong_doi(string text, string want) =>
        Assert.Equal(want, AiTaskTools.ParseDue(text, new(2026, 12, 25))?.ToString("yyyy-MM-dd"));

    [Theory]
    [InlineData("lùi hạn TF-15 thêm 3 ngày", "thêm 3 ngày", "2026-12-31")]
    [InlineData("gia hạn TF-15 1 tuần", "1 tuần", "2027-01-04")]
    [InlineData("dời TF-15 sớm hơn 2 ngày", "sớm hơn 2 ngày", "2026-12-26")]
    [InlineData("dời TF-15 sang 3 ngày nữa", "3 ngày nữa", "2026-12-28")]
    public void Doi_them_ngay_tinh_tu_han_cu(string text, string due, string want)
    {
        var ctx = new CmdContext(Guid.NewGuid(), new(2026, 12, 25), text, [new(1, "n", [])], [new(15, "Thiết kế CSDL", 1, null, "todo", new DateOnly(2026, 12, 28))]);
        var r = AiTaskTools.Validate([new("update_task", JsonSerializer.Serialize(new { task = "TF-15", due }))], ctx);
        Assert.Equal(want, Assert.IsType<UpdateTaskCommand>(r.Command).Changes["due"]);
    }
}
