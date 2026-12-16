using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

/// <summary>Công cụ cho demo và lúc phát triển. Chỉ có khi chạy môi trường Development.</summary>
[ApiController]
[Authorize]
[Route("api/admin")]
public class AdminController : ControllerBase
{
    private readonly DailyScanner _scanner;
    private readonly IWebHostEnvironment _env;

    public AdminController(DailyScanner scanner, IWebHostEnvironment env)
    {
        _scanner = scanner;
        _env = env;
    }

    /// <summary>
    /// Chạy quét buổi sáng ngay, không chờ đến giờ. Mỗi người chỉ có một thông báo mỗi ngày:
    /// người đã có thì bỏ qua, trừ khi force=true (viết lại nội dung). dryRun=true chỉ tính và trả về, không ghi DB.
    /// useAi=false để bỏ AI cho nhanh. Với AI chạy CPU, mỗi người mất khoảng 10–20 giây.
    /// </summary>
    [HttpPost("scan-now")]
    public async Task<IActionResult> ScanNow(
        [FromQuery] bool force = false, [FromQuery] bool? useAi = null, [FromQuery] bool dryRun = false,
        CancellationToken ct = default)
    {
        if (!_env.IsDevelopment()) return NotFound();

        try
        {
            return Ok(await _scanner.RunAsync(new ScanRun(force, useAi, dryRun), ct));
        }
        catch (ScanBusyException)
        {
            return Conflict(new { error = "Đang có một lượt quét khác chạy, chờ xong rồi thử lại." });
        }
    }
}
