namespace TaskFlow.Api.Services;

/// <summary>Cấu hình AI, đọc từ mục "Ai" trong appsettings.json.</summary>
public class AiOptions
{
    /// <summary>"ollama": gọi API gốc của Ollama (/api/chat, tắt được chế độ suy nghĩ).
    /// "openai": gọi chuẩn OpenAI-compatible (/chat/completions) cho OpenRouter, Alibaba, v.v.</summary>
    public string Provider { get; set; } = "ollama";

    /// <summary>Ollama: http://localhost:11434 — OpenRouter: https://openrouter.ai/api/v1</summary>
    public string BaseUrl { get; set; } = "http://localhost:11434";

    public string Model { get; set; } = "qwen3.5:4b";

    /// <summary>Ollama trên chính máy này: tự chạy "ollama serve" và tự tải model nếu thiếu khi backend khởi động.</summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>AI tự phân tích việc chưa xong (chưa phân tích hoặc đã đổi nội dung) lúc rảnh, chỉ cho nhóm đã tự bật
    /// (AiGroupSettings). false = tắt trên cả máy chủ. Xem AutoTaskAnalyzer.</summary>
    public bool AutoAnalyze { get; set; } = true;

    /// <summary>Chỉ tự phân tích khi không ai hỏi AI trong ngần này giây, để không làm chậm câu hỏi của người dùng.</summary>
    public int AutoAnalyzeIdleSeconds { get; set; } = 45;

    /// <summary>Bot đăng tin nhắc hạn hằng ngày vào kênh đã bật AI, chỉ cho nhóm đã tự bật (AiGroupSettings).
    /// false = tắt trên cả máy chủ. Xem DeadlineDigest.</summary>
    public bool DeadlineDigest { get; set; } = true;

    /// <summary>Giờ (giờ Việt Nam) bắt đầu đăng tin nhắc hạn trong ngày.</summary>
    public int DeadlineDigestHour { get; set; } = 8;

    /// <summary>Chỉ nhắc cho các nhóm này (Project_Id, cách nhau dấu phẩy); trống = mọi nhóm đã tự bật. Dùng khi thử.</summary>
    public string DeadlineDigestProjects { get; set; } = "";

    /// <summary>Chỉ cần với provider "openai". Đặt bằng user-secrets, đừng ghi vào file cấu hình.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>Model nhỏ chạy CPU có thể mất 25–60 giây, nên timeout để rộng.</summary>
    public int TimeoutSeconds { get; set; } = 180;

    /// <summary>Ollama giữ model trong RAM bao lâu sau lần gọi cuối. Nạp lại mất khoảng 20 giây trên CPU.</summary>
    public string KeepAlive { get; set; } = "30m";

    /// <summary>Số token tối đa cho một câu trả lời chat (CPU viết khoảng 10 token/giây).</summary>
    public int ChatMaxTokens { get; set; } = 320;

    /// <summary>Cửa sổ ngữ cảnh (token) cho Ollama. Mặc định của Ollama là 4096, có thể cắt mất dữ liệu công việc
    /// gửi kèm câu hỏi. Mọi lời gọi phải dùng cùng một số, nếu không Ollama sẽ nạp lại model (mất khoảng 20 giây).</summary>
    public int NumCtx { get; set; } = 8192;

    /// <summary>User_Id của bot "AI TaskFlow" (tạo bằng Data/sql/002_ai_bot_user.sql). Câu trả lời của Trợ lý AI
    /// được lưu vào kênh nhóm dưới tên bot cho cả nhóm thấy; để trống thì chỉ người hỏi thấy.</summary>
    public string BotUserId { get; set; } = "00000000-0000-4000-a000-00000000a1a1";
}
