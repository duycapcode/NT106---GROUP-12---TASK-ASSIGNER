using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaskFlow.Api.Data;
using TaskFlow.Api.Dtos;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Services;

/// <summary>
/// AI tự phân tích công việc: việc chưa xong mà chưa được phân tích, hoặc đã đổi tên/mô tả sau lần phân tích trước,
/// được phân tích lần lượt từng việc (ước lượng giờ, các bước, khó khăn và giải pháp) rồi lưu lại, để mở việc ra
/// là thấy ngay. Chỉ chạy khi AI đang rảnh (không ai hỏi trong <see cref="AiOptions.AutoAnalyzeIdleSeconds"/> giây)
/// để không làm chậm câu hỏi của người dùng, và chỉ cho nhóm đã tự bật (<see cref="AiGroupSettings"/>). Tắt bằng Ai:AutoAnalyze = false.
/// </summary>
public sealed class AutoTaskAnalyzer(
    IServiceScopeFactory scopes,
    IOptions<AiOptions> options,
    AiRuntimeState runtime,
    AiGroupSettings groups,
    ILogger<AutoTaskAnalyzer> log) : BackgroundService
{
    /// <summary>Việc phân tích lỗi: chờ 1 giờ mới thử lại, tránh gọi AI mãi cho một việc hỏng.</summary>
    private readonly ConcurrentDictionary<int, DateTime> _failedAt = new();

    /// <summary>Hết lượt gọi API thì việc nền nghỉ 1 giờ, nhường lượt cho người dùng.</summary>
    private DateTime _pausedUntil = DateTime.MinValue;

    /// <summary>Chỉ xét các việc tạo gần đây nhất, đủ cho nhóm sinh viên và giữ câu truy vấn nhẹ.</summary>
    public const int Window = 200;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var opt = options.Value;
        if (!opt.AutoAnalyze) return;
        await Task.Delay(TimeSpan.FromSeconds(20), stop);   // chờ kiểm tra xong API key

        while (!stop.IsCancellationRequested)
        {
            var worked = false;
            try
            {
                var idle = DateTime.UtcNow - AiClient.LastInteractiveUtc > TimeSpan.FromSeconds(opt.AutoAnalyzeIdleSeconds);
                if (runtime.State == "ready" && idle && DateTime.UtcNow >= _pausedUntil) worked = await AnalyzeNextAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Tự phân tích công việc bị lỗi");
            }
            // Còn việc thì làm tiếp ngay (vẫn kiểm tra AI rảnh); hết việc thì nghỉ lâu hơn
            await Task.Delay(TimeSpan.FromSeconds(worked ? 15 : 30), stop);
        }
    }

    private async Task<bool> AnalyzeNextAsync(CancellationToken ct)
    {
        var enabled = groups.AutoAnalyzeProjects();
        if (enabled.Length == 0) return false;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var open = await db.Tasks.AsNoTracking()
            .Where(t => enabled.Contains(t.ProjectId) && t.Status != TaskRules.Done && t.Title != null)
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.TaskId)
            .Take(Window)
            .Select(t => new { t.TaskId, t.Title, t.Description })
            .ToListAsync(ct);
        var ids = open.Select(t => t.TaskId).ToList();
        var latest = (await db.Set<TaskAiAnalysis>().AsNoTracking()
                .Where(a => ids.Contains(a.TaskId))
                .Select(a => new { a.TaskId, a.AnalysisId, a.StepsJson })
                .ToListAsync(ct))
            .GroupBy(a => a.TaskId)
            .ToDictionary(g => g.Key, g => g.MaxBy(a => a.AnalysisId)!.StepsJson);

        var next = open.FirstOrDefault(t =>
            !TaskAnalyzer.IsTooVague(t.Title!, t.Description)
            && !TaskAnalyzer.Busy.ContainsKey(t.TaskId)
            && !(_failedAt.TryGetValue(t.TaskId, out var at) && DateTime.UtcNow - at < TimeSpan.FromHours(1))
            && NeedsAnalysis(latest.GetValueOrDefault(t.TaskId), t.Title, t.Description, latest.ContainsKey(t.TaskId)));
        if (next is null) return false;

        if (!TaskAnalyzer.Busy.TryAdd(next.TaskId, 0)) return false;
        try
        {
            var task = await db.Tasks.FirstOrDefaultAsync(t => t.TaskId == next.TaskId, ct);
            if (task is null) return true;
            var service = scope.ServiceProvider.GetRequiredService<TaskAnalysisService>();
            using (AiClient.AsBackground())
                await service.AnalyzeAndSaveAsync(task, ct);
            log.LogInformation("AI đã tự phân tích TF-{TaskId}", next.TaskId);
        }
        catch (AiException ex)
        {
            _failedAt[next.TaskId] = DateTime.UtcNow;
            if (ex.Failure == AiFailure.RateLimited) _pausedUntil = DateTime.UtcNow.AddHours(1);
            log.LogInformation("Tự phân tích TF-{TaskId} chưa được: {Error}", next.TaskId, ex.Message);
        }
        finally
        {
            TaskAnalyzer.Busy.TryRemove(next.TaskId, out _);
        }
        return true;
    }

    /// <summary>Chưa phân tích, tên/mô tả đã đổi sau lần phân tích gần nhất, hoặc bản lưu kiểu cũ (chưa có giải pháp).</summary>
    public static bool NeedsAnalysis(string? stepsJson, string? title, string? description, bool analyzed) =>
        !analyzed || AnalysisStore.Read(stepsJson).Source != TaskAnalyzer.SourceHash(title, description);
}
