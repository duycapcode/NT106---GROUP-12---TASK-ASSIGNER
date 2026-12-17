using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;
using TaskFlow.Api.Hubs;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

[ApiController]
[Route("api/notifications")]
[Authorize]
public class NotificationsController(AppDbContext db, IHubContext<ChatHub> hub) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int limit = 40,
        [FromQuery] bool unreadOnly = false,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await NotificationService.EnsureDueRemindersForUserAsync(db, userId, ct);

        var clampedLimit = Math.Clamp(limit, 1, 100);
        var query = db.Notifications
            .AsNoTracking()
            .Where(n => n.UserReceiveId == userId);

        if (unreadOnly)
            query = query.Where(n => !n.IsRead);

        var rows = await query
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.NotiId)
            .Take(clampedLimit)
            .ToListAsync(ct);

        var unreadCount = await db.Notifications
            .AsNoTracking()
            .CountAsync(n => n.UserReceiveId == userId && !n.IsRead, ct);

        var items = await NotificationService.HydrateAsync(db, rows, ct);
        return Ok(new { items, unreadCount });
    }

    [HttpPatch("{id:int}/read")]
    public async Task<IActionResult> MarkRead(int id, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var item = await db.Notifications
            .SingleOrDefaultAsync(n => n.NotiId == id && n.UserReceiveId == userId, ct);

        if (item is null)
            return NotFound();

        if (!item.IsRead)
        {
            item.IsRead = true;
            item.ReadAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await ChatHub.BroadcastNotificationsReadAsync(
                hub, userId, new { notificationId = id, all = false }, ct);
        }

        var unreadCount = await db.Notifications
            .AsNoTracking()
            .CountAsync(n => n.UserReceiveId == userId && !n.IsRead, ct);

        return Ok(new { id, read = true, unreadCount });
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var now = DateTime.UtcNow;
        var updated = await db.Notifications
            .Where(n => n.UserReceiveId == userId && !n.IsRead)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.IsRead, true)
                .SetProperty(n => n.ReadAt, now), ct);

        if (updated > 0)
        {
            await ChatHub.BroadcastNotificationsReadAsync(
                hub, userId, new { all = true }, ct);
        }

        return Ok(new { updated, unreadCount = 0 });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var deleted = await db.Notifications
            .Where(n => n.NotiId == id && n.UserReceiveId == userId)
            .ExecuteDeleteAsync(ct);

        if (deleted == 0)
            return NotFound();

        var unreadCount = await db.Notifications
            .AsNoTracking()
            .CountAsync(n => n.UserReceiveId == userId && !n.IsRead, ct);

        return Ok(new { unreadCount });
    }
}
