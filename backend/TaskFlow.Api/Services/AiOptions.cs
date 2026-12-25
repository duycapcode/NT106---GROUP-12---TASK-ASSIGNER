namespace TaskFlow.Api.Services;

/// <summary>Cấu hình AI, đọc từ mục "Ai" trong appsettings.json.</summary>
public class AiOptions
{
    /// <summary>Địa chỉ API kiểu OpenAI. Gemini: https://generativelanguage.googleapis.com/v1beta/openai</summary>
    public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta/openai";

    public string Model { get; set; } = "gemini-3.5-flash-lite";

    /// <summary>Model dùng thay khi model chính đang quá tải hoặc hết lượt (mỗi model có lượt riêng). Trống = không dùng.</summary>
    public string FallbackModel { get; set; } = "gemini-helium";

    /// <summary>Mức suy nghĩ trước khi trả lời; "minimal" cho nhanh. Để trống nếu model không hỗ trợ tham số này.</summary>
    public string ReasoningEffort { get; set; } = "minimal";

    /// <summary>API tính cả phần model suy nghĩ vào max_tokens, nên cộng thêm chừng này để câu trả lời không bị cụt.</summary>
    public int ThinkingTokens { get; set; } = 1024;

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

    /// <summary>API key. Đặt bằng user-secrets (dotnet user-secrets set "Ai:ApiKey" ...) hoặc biến môi trường Ai__ApiKey,
    /// tuyệt đối không ghi vào file cấu hình vì kho code công khai.</summary>
    public string ApiKey { get; set; } = "";

    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>Số token tối đa cho một câu trả lời chat.</summary>
    public int ChatMaxTokens { get; set; } = 600;

    /// <summary>User_Id của bot "AI TaskFlow" (tạo bằng Data/sql/002_ai_bot_user.sql). Câu trả lời của Trợ lý AI
    /// được lưu vào kênh nhóm dưới tên bot cho cả nhóm thấy; để trống thì chỉ người hỏi thấy.</summary>
    public string BotUserId { get; set; } = "00000000-0000-4000-a000-00000000a1a1";
}
