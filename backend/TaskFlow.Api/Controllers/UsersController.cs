using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskFlow.Api.Data;
using TaskFlow.Api.Hubs;
using TaskFlow.Api.Models;

namespace TaskFlow.Api.Controllers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateMyProfileRequest(string? Username, string? JobTitle = "");

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateNotificationPrefsRequest(bool TaskReminders = true, bool Mentions = true);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateMyPreferencesRequest(
    string? Theme,
    string? Accent,
    UpdateNotificationPrefsRequest? Notifications = null
);

[ApiController]
[Route("api/users")]
[Authorize]
public class UsersController(
    AppDbContext db,
    IHubContext<ChatHub> hub,
    IWebHostEnvironment env) : ControllerBase
{
    private const long MaxAvatarBytes = 5L * 1024 * 1024;
    private static readonly Regex AccentPattern = new(@"\A#[0-9a-fA-F]{6}\z", RegexOptions.Compiled);
    private static readonly Regex AvatarFileNamePattern = new(
        @"\A[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}_[0-9a-fA-F]{16}\.(jpg|png)\z",
        RegexOptions.Compiled);

    private string AvatarsRoot => Path.GetFullPath(Path.Combine(env.ContentRootPath, "App_Data", "uploads", "avatars"));

    public static string? ToAvatarUrl(string? avatarPath)
    {
        if (string.IsNullOrWhiteSpace(avatarPath)) return null;
        var trimmed = avatarPath.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }
        return $"/api/users/avatars/{trimmed}";
    }

    private static object ToProfileDto(AppUser u) => new
    {
        u.UserId,
        u.Username,
        u.Email,
        u.JobTitle,
        AvatarUrl = ToAvatarUrl(u.AvataPath),
        Preferences = new
        {
            u.Theme,
            u.Accent,
            Notifications = new
            {
                TaskReminders = u.NotifyTaskReminders,
                Mentions = u.NotifyMentions
            }
        },
        u.UpdatedAt
    };

    private string? ExtractUsernameFromClaims(string email)
    {
        var rawMeta = User.FindFirst("user_metadata")?.Value;
        if (!string.IsNullOrWhiteSpace(rawMeta))
        {
            try
            {
                using var doc = JsonDocument.Parse(rawMeta);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("username", out var prop) &&
                    prop.ValueKind == JsonValueKind.String)
                {
                    var name = prop.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(name))
                        return name.Length > 60 ? name[..60] : name;
                }
            }
            catch
            {
                // Bỏ qua nếu claim user_metadata không phải JSON hợp lệ
            }
        }

        var at = email.IndexOf('@');
        var fallback = (at > 0 ? email[..at] : email).Trim();
        if (string.IsNullOrEmpty(fallback)) fallback = "user";
        return fallback.Length > 60 ? fallback[..60] : fallback;
    }

    private async Task<AppUser?> EnsureCurrentUserAsync(Guid id, CancellationToken ct)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.UserId == id, ct);
        if (user is not null) return user;

        var email = User.FindFirst("email")?.Value?.Trim();
        if (string.IsNullOrWhiteSpace(email)) return null;

        var username = ExtractUsernameFromClaims(email) ?? "user";
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public."Users" ("User_Id", "Username", "Email")
                VALUES ({id}, {username}, {email})
                ON CONFLICT ("User_Id") DO NOTHING
                """, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return null;
        }

        return await db.Users.SingleOrDefaultAsync(u => u.UserId == id, ct);
    }

    private void DeleteAvatarFileIfOwned(string? avatarPath)
    {
        if (string.IsNullOrWhiteSpace(avatarPath)) return;
        var trimmed = avatarPath.Trim();
        if (!AvatarFileNamePattern.IsMatch(trimmed)) return;

        var fullPath = Path.GetFullPath(Path.Combine(AvatarsRoot, trimmed));
        if (!fullPath.StartsWith(AvatarsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return;

        if (System.IO.File.Exists(fullPath))
        {
            try
            {
                System.IO.File.Delete(fullPath);
            }
            catch
            {
                // Không làm hỏng thao tác cập nhật DB nếu xoá file cũ không thành công
            }
        }
    }

    internal static string? DetectAvatarExtension(byte[] header, int read)
    {
        if (read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            return "jpg";
        if (read >= 8 &&
            header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
            header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
        {
            return "png";
        }
        return null;
    }

    /// <summary>Danh bạ người dùng thật. Chỉ trả ID, tên, chức danh và ảnh, không lộ email.</summary>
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
            .Select(u => new
            {
                u.UserId,
                u.Username,
                u.JobTitle,
                AvatarUrl = ToAvatarUrl(u.AvataPath)
            })
            .ToListAsync(ct);

        return Ok(users);
    }

    [HttpGet("me")]
    public async Task<IActionResult> GetMe(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var id))
            return Unauthorized();

        var user = await EnsureCurrentUserAsync(id, ct);
        if (user is null)
            return NotFound("Chưa có hồ sơ trong bảng Users.");

        return Ok(ToProfileDto(user));
    }

    [HttpPut("me")]
    public async Task<IActionResult> UpdateMe(UpdateMyProfileRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var id))
            return Unauthorized();

        var username = request.Username?.Trim();
        var jobTitle = request.JobTitle?.Trim() ?? "";

        if (string.IsNullOrWhiteSpace(username) || username.Length > 60)
            return BadRequest("Họ và tên cần từ 1 đến 60 ký tự.");
        if (jobTitle.Length > 80)
            return BadRequest("Chức danh tối đa 80 ký tự.");

        var user = await EnsureCurrentUserAsync(id, ct);
        if (user is null)
            return NotFound("Chưa có hồ sơ trong bảng Users.");

        user.Username = username;
        user.JobTitle = jobTitle;
        user.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);

        await ChatHub.BroadcastUserProfileUpdatedAsync(
            hub,
            db,
            id,
            new
            {
                userId = user.UserId,
                username = user.Username,
                jobTitle = user.JobTitle,
                avatarUrl = ToAvatarUrl(user.AvataPath)
            },
            ct);

        return Ok(ToProfileDto(user));
    }

    [HttpPut("me/preferences")]
    public async Task<IActionResult> UpdateMyPreferences(UpdateMyPreferencesRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var id))
            return Unauthorized();

        var theme = request.Theme?.Trim().ToLowerInvariant();
        var accent = request.Accent?.Trim();

        if (theme is not ("dark" or "light"))
            return BadRequest("Giao diện chỉ hỗ trợ 'dark' hoặc 'light'.");
        if (string.IsNullOrWhiteSpace(accent) || !AccentPattern.IsMatch(accent))
            return BadRequest("Màu chủ đạo cần có dạng #7468f8.");

        var user = await EnsureCurrentUserAsync(id, ct);
        if (user is null)
            return NotFound("Chưa có hồ sơ trong bảng Users.");

        user.Theme = theme;
        user.Accent = accent;
        if (request.Notifications is not null)
        {
            user.NotifyTaskReminders = request.Notifications.TaskReminders;
            user.NotifyMentions = request.Notifications.Mentions;
        }
        user.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);

        await ChatHub.BroadcastUserPreferencesUpdatedAsync(
            hub,
            id,
            new
            {
                theme = user.Theme,
                accent = user.Accent,
                notifications = new
                {
                    taskReminders = user.NotifyTaskReminders,
                    mentions = user.NotifyMentions
                }
            },
            ct);

        return Ok(ToProfileDto(user));
    }

    [HttpPost("me/avatar")]
    [RequestSizeLimit(6_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 6_000_000)]
    public async Task<IActionResult> UploadAvatar(IFormFile? file, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var id))
            return Unauthorized();

        if (file is null || file.Length == 0)
            return BadRequest("Vui lòng chọn tệp ảnh JPG hoặc PNG.");
        if (file.Length > MaxAvatarBytes)
            return BadRequest("Ảnh đại diện tối đa 5 MB.");

        var header = new byte[8];
        int read;
        await using (var peek = file.OpenReadStream())
        {
            read = await peek.ReadAsync(header, ct);
        }

        var ext = DetectAvatarExtension(header, read);
        if (ext is null)
            return BadRequest("Chỉ nhận tệp ảnh JPG hoặc PNG hợp lệ.");

        var user = await EnsureCurrentUserAsync(id, ct);
        if (user is null)
            return NotFound("Chưa có hồ sơ trong bảng Users.");

        Directory.CreateDirectory(AvatarsRoot);
        var randomHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var fileName = $"{id:D}_{randomHex}.{ext}";
        var fullPath = Path.GetFullPath(Path.Combine(AvatarsRoot, fileName));
        if (!fullPath.StartsWith(AvatarsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return BadRequest("Đường dẫn tệp không hợp lệ.");

        var oldAvatar = user.AvataPath;

        await using (var fs = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await file.CopyToAsync(fs, ct);
        }

        try
        {
            user.AvataPath = fileName;
            user.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            if (System.IO.File.Exists(fullPath))
                System.IO.File.Delete(fullPath);
            throw;
        }

        if (!string.Equals(oldAvatar, fileName, StringComparison.Ordinal))
            DeleteAvatarFileIfOwned(oldAvatar);

        await ChatHub.BroadcastUserProfileUpdatedAsync(
            hub,
            db,
            id,
            new
            {
                userId = user.UserId,
                username = user.Username,
                jobTitle = user.JobTitle,
                avatarUrl = ToAvatarUrl(user.AvataPath)
            },
            ct);

        return Ok(ToProfileDto(user));
    }

    [HttpDelete("me/avatar")]
    public async Task<IActionResult> DeleteAvatar(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var id))
            return Unauthorized();

        var user = await EnsureCurrentUserAsync(id, ct);
        if (user is null)
            return NotFound("Chưa có hồ sơ trong bảng Users.");

        var oldAvatar = user.AvataPath;
        user.AvataPath = null;
        user.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        DeleteAvatarFileIfOwned(oldAvatar);

        await ChatHub.BroadcastUserProfileUpdatedAsync(
            hub,
            db,
            id,
            new
            {
                userId = user.UserId,
                username = user.Username,
                jobTitle = user.JobTitle,
                avatarUrl = (string?)null
            },
            ct);

        return Ok(ToProfileDto(user));
    }

    [HttpGet("avatars/{fileName}")]
    [AllowAnonymous]
    public IActionResult GetAvatar(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || !AvatarFileNamePattern.IsMatch(fileName))
            return NotFound();

        var fullPath = Path.GetFullPath(Path.Combine(AvatarsRoot, fileName));
        if (!fullPath.StartsWith(AvatarsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return NotFound();

        if (!System.IO.File.Exists(fullPath))
            return NotFound();

        var contentType = fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? "image/png"
            : "image/jpeg";

        Response.Headers.CacheControl = "public, max-age=86400";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return PhysicalFile(fullPath, contentType);
    }
}
