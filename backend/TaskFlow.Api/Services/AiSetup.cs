using Microsoft.Extensions.Options;

namespace TaskFlow.Api.Services;

/// <summary>
/// Đăng ký toàn bộ phần AI, để Program.cs của nhóm chỉ cần một dòng <c>builder.AddTaskFlowAi();</c>.
/// </summary>
public static class AiSetup
{
    public static WebApplicationBuilder AddTaskFlowAi(this WebApplicationBuilder builder)
    {
        var services = builder.Services;

        // AI (Ollama local hoặc API OpenAI-compatible, đổi trong mục "Ai" của cấu hình)
        services.Configure<AiOptions>(builder.Configuration.GetSection("Ai"));
        services.AddHttpClient<AiClient>((sp, http) =>
        {
            var ai = sp.GetRequiredService<IOptions<AiOptions>>().Value;
            http.Timeout = TimeSpan.FromSeconds(ai.TimeoutSeconds);
        });
        services.AddScoped<TaskAnalyzer>();
        services.AddScoped<TaskAnalysisService>();
        services.AddScoped<AiCommandService>();   // AI Function Calling: câu lệnh tự do → lệnh công việc đã soát
        services.AddScoped<GroupAssistant>();
        services.AddScoped<AiChannelBot>();

        // Bật backend là có AI: tự chạy Ollama, tự tải model lần đầu (Services/OllamaStarter.cs)
        services.AddHttpClient();
        services.AddSingleton<AiRuntimeState>();
        services.AddHostedService<OllamaStarter>();
        services.AddSingleton<AiGroupSettings>();        // nhóm nào tự bật hai phần chạy nền dưới đây
        services.AddHostedService<AutoTaskAnalyzer>();   // AI tự phân tích việc lúc rảnh
        services.AddHostedService<DeadlineDigest>();     // bot nhắc hạn hằng ngày trong kênh đã bật AI

        // Quét buổi sáng: nhắc việc trễ hạn / sắp hạn / quá tải (mục "DailyScan" của cấu hình)
        services.Configure<DailyScanOptions>(builder.Configuration.GetSection("DailyScan"));
        services.AddScoped<DailyScanner>();
        services.AddHostedService<DailyScanService>();

        return builder;
    }
}
