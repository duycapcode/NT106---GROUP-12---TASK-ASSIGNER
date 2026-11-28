using Microsoft.AspNetCore.Mvc;
using TaskFlow.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace TaskFlow.Api.Controllers;

[ApiController]
[Route("api/testuser")]
public class TestController : ControllerBase
{
    private readonly AppDbContext _context;

    public TestController(AppDbContext context)
    {
        _context = context;
    }

    [HttpGet]
    public async Task<IActionResult> TestDatabase()
    {
        var count = await _context.Users.CountAsync();

        return Ok(new
        {
            message = "ket noi database roi nhe, hjhj",
        });
    }
}