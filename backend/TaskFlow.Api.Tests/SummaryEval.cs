using Microsoft.Extensions.Options;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Tests;

/// <summary>Chạy thật với Gemini, chỉ khi đặt AI_EVAL=1: in bản tóm tắt ra file AI_EVAL_OUT để người đọc đối chiếu.</summary>
public class SummaryEval
{
    [Fact]
    public async Task Tom_tat_giu_dung_y()
    {
        if (Environment.GetEnvironmentVariable("AI_EVAL") != "1") return;
        const string A = "Trưởng nhóm", B = "ducne", C = "NhanAI";
        GroupChatLine[] lines =
        [
            new(A, "cái nút tạo sự kiện để làm gì", null),
            new(A, "ủa @ducne không phải lỗi mất avt mà hình như do m chuyển dữ liệu lên azure xong nó lạc file ảnh thì phải hả", null),
            new(A, "m điều tra lại lỗi này đi", null), new(B, "m vẫn lỗi hả", null), new(A, "hết lỗi rồi", null),
            new(A, "up hình mới lên là được á", null), new(A, "@ducne @NhanAI đổi avt", null), new(A, "ngay", null),
            new(A, "t gửi avt của nhóm này trong trường hợp tụi m nhìn không ra nha", null),
            new(A, "@NhanAI  nào xong AI thì giải thích lại nha chứ m đưa 1 cục code thì t cũng không hiểu nổi đâu", null),
        ];
        var ai = new AiClient(new HttpClient { Timeout = TimeSpan.FromMinutes(3) }, Options.Create(new AiOptions { ApiKey = Environment.GetEnvironmentVariable("Ai__ApiKey") ?? "" }));
        var outs = new List<string>();
        for (var i = 0; i < 3; i++) outs.Add((await new GroupAssistant(ai).SummarizeAsync("chung", lines, default)).Text);
        await File.WriteAllTextAsync(Environment.GetEnvironmentVariable("AI_EVAL_OUT")!, string.Join("\n\n", outs));
        Assert.All(outs, o => Assert.DoesNotContain("@", o));
    }
}
