namespace TaskFlow.Api.Services;

/// <summary>Một bước tiến độ của AI: stage = reading | writing | checking | retrying; Text = phần đã viết (nếu có).</summary>
public sealed record AiDraft(string Stage, string? Text = null);

/// <summary>
/// Tiến độ của lần gọi AI đang chạy, để người hỏi thấy AI đang làm gì thay vì chỉ "Đang trả lời…".
/// Đặt theo luồng async (AsyncLocal): controller bật <see cref="Listen"/>, còn AiClient / GroupAssistant
/// chỉ cần gọi <see cref="Report"/>, không phải truyền tham số qua từng hàm. Không ai nghe thì không làm gì.
/// </summary>
public static class AiProgress
{
    private static readonly AsyncLocal<Action<AiDraft>?> Sink = new();

    public static IDisposable Listen(Action<AiDraft> sink)
    {
        var previous = Sink.Value;
        Sink.Value = sink;
        return new Restore(previous);
    }

    public static void Report(string stage, string? text = null) => Sink.Value?.Invoke(new AiDraft(stage, text));

    private sealed class Restore(Action<AiDraft>? previous) : IDisposable
    {
        public void Dispose() => Sink.Value = previous;
    }
}
