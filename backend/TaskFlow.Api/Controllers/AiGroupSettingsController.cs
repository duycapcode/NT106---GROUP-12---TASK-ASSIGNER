using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TaskFlow.Api.Data;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

/// <summary>Bật / tắt AI chạy nền cho một nhóm. Thành viên xem được, người có MANAGE_CHANNELS mới đổi được.</summary>
[ApiController]
[Authorize]
[Route("api/projects/{projectId:int}/ai-settings")]
public class AiGroupSettingsController(AppDbContext db, AiGroupSettings settings, IOptions<AiOptions> options) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(int projectId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var me)) return Unauthorized();
        var access = await ProjectAccess.LoadContextAsync(db, projectId, me, lockMemberForShare: false, ct);
        return access is null ? NotFound() : Ok(View(settings.Get(projectId)));
    }

    [HttpPut]
    public async Task<IActionResult> Put(int projectId, AiGroupSetting value, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var me)) return Unauthorized();
        var access = await ProjectAccess.LoadContextAsync(db, projectId, me, lockMemberForShare: false, ct);
        if (access is null) return NotFound();
        if (!access.Has("MANAGE_CHANNELS")) return StatusCode(StatusCodes.Status403Forbidden, new { error = "Bạn cần quyền quản lý kênh để đổi cài đặt này." });
        settings.Set(projectId, value);
        return Ok(View(value));
    }

    private object View(AiGroupSetting s) =>
        new { s.AutoAnalyze, s.DeadlineDigest, digestHour = options.Value.DeadlineDigestHour };
}
