using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

public class AiClientTests
{
    private sealed class Fake(int status, string body) : HttpMessageHandler
    {
        public string Sent = "", Auth = "", Url = "";
        public List<string> Models = [];
        public string? FailModel;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Sent = await r.Content!.ReadAsStringAsync(ct); Auth = r.Headers.Authorization?.ToString() ?? ""; Url = r.RequestUri!.ToString();
            var model = JsonDocument.Parse(Sent).RootElement.GetProperty("model").GetString()!; Models.Add(model);
            if (model == FailModel) return new((HttpStatusCode)503) { Content = new StringContent("busy") };
            return new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8) };
        }
    }

    private static (AiClient, Fake) Make(int status, string body, string key = "k-test")
    {
        var f = new Fake(status, body);
        return (new AiClient(new HttpClient(f), Options.Create(new AiOptions { ApiKey = key })), f);
    }

    [Fact]
    public async Task Goi_dung_dia_chi_va_doc_chu_dan()
    {
        var (ai, f) = Make(200, "data: {\"choices\":[{\"delta\":{\"content\":\"Xin \"}}]}\n\ndata: {\"choices\":[{\"delta\":{}}]}\n\ndata: hỏng\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"chào\"}}]}\n\ndata: [DONE]\n\n");
        Assert.Equal("Xin chào", await ai.ChatTextAsync("s", "u", 100, default));
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", f.Url);
        Assert.Equal("Bearer k-test", f.Auth);
        var sent = JsonDocument.Parse(f.Sent).RootElement;
        Assert.Equal("gemini-3.5-flash-lite", sent.GetProperty("model").GetString());
        Assert.Equal("minimal", sent.GetProperty("reasoning_effort").GetString());
        Assert.True(sent.GetProperty("max_tokens").GetInt32() > 100);
    }

    [Theory]
    [InlineData(429, "quota", AiFailure.RateLimited, 429)]
    [InlineData(400, "API key not valid", AiFailure.Unavailable, 503)]
    [InlineData(403, "The free tier is not available", AiFailure.Unavailable, 503)]
    [InlineData(500, "chi tiết nội bộ", AiFailure.Unavailable, 503)]
    public async Task Loi_ro_rang_va_khong_lo_phan_hoi_goc(int status, string body, AiFailure want, int http)
    {
        var (ai, _) = Make(status, body);
        var ex = await Assert.ThrowsAsync<AiException>(() => ai.ChatJsonAsync("s", "u", default));
        Assert.Equal((want, http), (ex.Failure, ex.StatusCode));
        Assert.DoesNotContain(body, ex.Message);
    }

    [Fact]
    public async Task Model_chinh_qua_tai_thi_chuyen_model_du_phong()
    {
        var (ai, f) = Make(200, """{"choices":[{"message":{"content":"ok"}}]}""");
        f.FailModel = "gemini-3.5-flash-lite";
        Assert.Equal("ok", await ai.ChatJsonAsync("s", "u", default));
        Assert.Equal(["gemini-3.5-flash-lite", "gemini-helium"], f.Models);

        var (bad, g) = Make(400, "API key not valid");
        await Assert.ThrowsAsync<AiException>(() => bad.ChatJsonAsync("s", "u", default));
        Assert.Single(g.Models);
    }

    [Fact]
    public async Task Thieu_key_thi_khong_gui_gi_ra_ngoai()
    {
        var (ai, f) = Make(200, "{}", key: "");
        var ex = await Assert.ThrowsAsync<AiException>(() => ai.ChatJsonAsync("s", "u", default));
        Assert.Equal(AiFailure.Unavailable, ex.Failure);
        Assert.Equal("", f.Url);
    }
}
