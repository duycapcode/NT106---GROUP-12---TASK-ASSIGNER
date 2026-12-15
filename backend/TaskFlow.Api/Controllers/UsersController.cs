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