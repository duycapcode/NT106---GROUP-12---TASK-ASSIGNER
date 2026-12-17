using Microsoft.Extensions.Options;

namespace TaskFlow.Api.Services;

/// <summary>
/// Chạy nền: cứ 15 phút xem giờ một lần, từ DailyScan:Hour giờ sáng trở đi thì quét, mỗi ngày một lần.
/// Backend khởi động sau giờ đó vẫn quét bù trong ngày. Nhiều máy cùng chạy backend cũng không gửi trùng,
/// vì mỗi người chỉ có một thông báo "Nhắc việc ngày ..." mỗi ngày (DailyScanner kiểm tra trong DB).
/// </summary>
public class DailyScanService : BackgroundService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(15);

    /// <summary>Chờ một chút sau khi khởi động, để không tranh tài nguyên lúc app vừa lên.</summary>
    private static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly DailyScanOptions _opt;
    private readonly ILogger<DailyScanService> _log;

    public DailyScanService(IServiceScopeFactory scopes, IOptions<DailyScanOptions> opt, ILogger<DailyScanService> log)
    {
        _scopes = scopes;
        _opt = opt.Value;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!_opt.Enabled)
        {
            _log.LogInformation("Quét buổi sáng đang tắt (DailyScan:Enabled = false)");
            return;
        }

        var zone = DailyScanner.ResolveZone(_opt.TimeZone);
        DateOnly? lastRun = null;

        try
        {
            await Task.Delay(StartDelay, stop);
            using var timer = new PeriodicTimer(CheckEvery);
            do
            {
                var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone);
                var today = DateOnly.FromDateTime(now);
                if (now.Hour >= _opt.Hour && lastRun != today && await TryScanAsync(stop))
                    lastRun = today;
            }
            while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // backend đang tắt
        }
    }

    /// <summary>true khi quét xong. Lỗi (DB không kết nối được...) thì ghi log và thử lại ở lần kiểm tra sau,
    /// không để lỗi làm sập cả backend.</summary>
    private async Task<bool> TryScanAsync(CancellationToken stop)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var scanner = scope.ServiceProvider.GetRequiredService<DailyScanner>();
            await scanner.RunAsync(new ScanRun(), stop);
            return true;
        }
        catch (ScanBusyException)
        {
            return false;   // đang có người bấm quét tay, lần sau xem lại
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stop.IsCancellationRequested)
        {
            _log.LogError(ex, "Quét buổi sáng bị lỗi, sẽ thử lại sau {Minutes} phút", CheckEvery.TotalMinutes);
            return false;
        }
    }
}
