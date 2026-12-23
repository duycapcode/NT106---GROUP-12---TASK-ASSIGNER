using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

/// <summary>
/// GET /api/ai/status — không cần đăng nhập: app desktop gọi để biết đúng là máy chủ TaskFlow
/// và AI đã sẵn sàng chưa. Không trả dữ liệu nào của người dùng.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/ai/status")]
public class AiStatusController(AiRuntimeState state) : ControllerBase
{
    [HttpGet]
    public IActionResult Get() =>
        Ok(new { app = "TaskFlow", ai = state.State, ready = state.State is "ready" or "external", detail = state.Detail });
}
