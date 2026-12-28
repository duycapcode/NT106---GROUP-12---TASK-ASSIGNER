using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

public class AiCommandRequest
{
    [Required, StringLength(1500, MinimumLength = 1)]
    public string Text { get; set; } = "";

    /// <summary>Vài câu trước đó của người dùng, để hiểu "việc đó", "nó".</summary>
    [MaxLength(4)]
    public List<string> History { get; set; } = [];

    /// <summary>Vài lượt vừa rồi của cả hai bên, để hiểu "đúng", "chủ nhật" đang trả lời câu gì.</summary>
    [MaxLength(8)]
    public List<ChatMessageDto> Dialog { get; set; } = [];

    /// <summary>Hôm nay theo giờ máy người dùng; bỏ trống = theo giờ Việt Nam.</summary>
    public DateTime? Today { get; set; }
}

/// <summary>
/// AI Function Calling: đọc câu lệnh tự do ("dời việc báo cáo sang thứ 6 rồi giao cho Huy") thành lệnh
/// tạo / sửa / giao / xoá việc đã được code soát. Chỉ trả lệnh để frontend hiện thẻ xác nhận, không ghi DB.
/// </summary>
[ApiController]
[Authorize]
[Route("api/ai/command")]
public class AiCommandController(AiCommandService commands, ILogger<AiCommandController> log) : ControllerBase
{
    private static readonly ConcurrentDictionary<Guid, byte> InFlight = new();

    [HttpPost]
    public async Task<IActionResult> Run(AiCommandRequest req, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var me)) return Unauthorized();
        if (!InFlight.TryAdd(me, 0)) return Conflict(new { error = "AI đang xử lý yêu cầu trước của bạn." });
        try
        {
            var today = req.Today is { } d ? DateOnly.FromDateTime(d) : NotificationService.ToVietnamDate(DateTime.UtcNow);
            var history = req.History.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Length > 300 ? h[..300] : h).ToList();
            var dialog = req.Dialog.Where(m => !string.IsNullOrWhiteSpace(m.Content))
                .Select(m => (m.Role == "user", m.Content.Length > 400 ? m.Content[..400] : m.Content)).ToList();
            var r = await commands.RunAsync(me, req.Text.Trim(), history, dialog, today, ct);
            log.LogInformation("AI command: tool={Tool} ok={Ok} more={More} notCommand={None}", r.Tool, r.Command is not null, r.More.Count, r.NotCommand);
            return Ok(new { command = (object?)r.Command, reply = r.Reply, tool = r.Tool, notCommand = r.NotCommand, note = r.Note,
                more = r.More.Select(m => new { command = (object?)m.Command, reply = m.Reply, note = m.Note }) });
        }
        catch (AiException ex)
        {
            return ex.ToResult();
        }
        finally
        {
            InFlight.TryRemove(me, out _);
        }
    }
}
