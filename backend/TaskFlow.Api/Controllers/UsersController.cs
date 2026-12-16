using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskFlow.Api.Data;

namespace TaskFlow.Api.Controllers;

[ApiController]
[Route("api/users")]
[Authorize]
public class UsersController(AppDbContext db) : ControllerBase
{
    /// <summary>Danh bạ người dùng thật. Chỉ trả ID và tên người dùng, không lộ email.</summary>
    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] string? q, [FromQuery] int? limit, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var id))
            return Unauthorized();

        var take = Math.Clamp(limit ?? 50, 1, 100);
        var query = db.Users.AsNoTracking().Where(u => u.UserId != id);

        var keyword = q?.Trim();
        if (!string.IsNullOrEmpty(keyword))
        {
            if (keyword.Length > 60)
                return BadRequest("Từ khoá tối đa 60 ký tự.");
            var lower = keyword.ToLower();
            query = query.Where(u => u.Username.ToLower().Contains(lower));
        }

        var users = await query
            .OrderBy(u => u.Username)
            .ThenBy(u => u.UserId)
            .Take(take)
            .Select(u => new { u.UserId, u.Username })
            .ToListAsync(ct);

        return Ok(users);
    }

    [HttpGet("me")]
    public async Task<IActionResult> GetMe(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var id))
            return Unauthorized();

        var profile = await db.Users
            .Where(u => u.UserId == id)
            .Select(u => new { u.UserId, u.Username })
            .SingleOrDefaultAsync(ct);

        if (profile is null)
            return NotFound("Chưa có hồ sơ trong bảng Users.");

        return Ok(profile);
    }
}