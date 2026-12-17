using System.Globalization;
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
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

public record CreateChannelMessageRequest(
    string? Content,
    Guid? ClientRequestId = null,
    int? ReplyToId = null,
    int? ThreadParentId = null
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateChannelMessageRequest(string? Content);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record SetMessagePinRequest(bool Pinned);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ToggleReactionRequest(string? Emoji);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record MarkChannelReadRequest(DateTime? ReadAt = null);

public record MessageReactionDto(string Emoji, Guid[] UserIds);

public record MessageAttachmentDto(
    int AttachmentId,
    string Name,
    long Size,
    string Kind,
    string ContentType
);

public record ChannelMessageDto(
    int MessageId,
    int ProjectId,
    int ChannelId,
    Guid AuthorId,
    string AuthorUsername,
    string Content,
    DateTime SendAt,
    Guid? ClientRequestId,
    int? ReplyToId,
    int? ThreadParentId,
    bool Pinned,
    bool Edited,
    DateTime? EditedAt,
    MessageReactionDto[] Reactions,
    MessageAttachmentDto[] Attachments,
    JsonElement? Embed = null
);

[ApiController]
[Authorize]
[Route("api/projects/{projectId:int}/channels/{channelId:int}")]
public class ChannelMessagesController(
    AppDbContext db,
    IHubContext<ChatHub> hub,
    IWebHostEnvironment env) : ControllerBase
{
    private const int MaxFilesPerMessage = 5;
    private const long MaxFileBytes = 25L * 1024 * 1024;
    private static readonly Regex LinkPattern = new(@"(https?://|www\.)\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MentionPattern = new(@"@\S", RegexOptions.Compiled);

    private string UploadsRoot => Path.GetFullPath(Path.Combine(env.ContentRootPath, "App_Data", "uploads"));

    private async Task<IActionResult?> ValidateAutomodAndPermsAsync(
        int projectId,
        ProjectAccessContext access,
        string content,
        CancellationToken ct)
    {
        if (content.Contains("@everyone", StringComparison.Ordinal) && !access.Has("MENTION_EVERYONE"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền nhắc @everyone.");

        var automod = await db.Projects
            .AsNoTracking()
            .Where(p => p.ProjectId == projectId)
            .Select(p => new
            {
                p.AutomodEnabled,
                p.AutomodBlockedWords,
                p.AutomodBlockLinks,
                p.AutomodMaxMentions
            })
            .SingleOrDefaultAsync(ct);

        if (automod is { AutomodEnabled: true } && !string.IsNullOrEmpty(content))
        {
            var vi = new CultureInfo("vi-VN");
            var lower = content.ToLower(vi);
            var blockedWord = automod.AutomodBlockedWords
                .FirstOrDefault(w => !string.IsNullOrWhiteSpace(w) && lower.Contains(w.ToLower(vi), StringComparison.Ordinal));
            if (blockedWord is not null)
                return BadRequest($"Tin nhắn bị chặn bởi bộ lọc: chứa từ “{blockedWord}”.");
            if (automod.AutomodBlockLinks && LinkPattern.IsMatch(content))
                return BadRequest("Nhóm này không cho phép gửi liên kết.");
            if (MentionPattern.Matches(content).Count > automod.AutomodMaxMentions)
                return BadRequest($"Tối đa {automod.AutomodMaxMentions} lượt nhắc trong một tin.");
        }

        return null;
    }

    private async Task<IActionResult?> ValidateReplyAndThreadAsync(
        int projectId,
        int channelId,
        int? replyToId,
        int? threadParentId,
        CancellationToken ct)
    {
        if (replyToId is int rid)
        {
            var replyOk = await db.ProjectMessages.AnyAsync(
                m => m.MessageId == rid && m.ProjectId == projectId && m.ChannelId == channelId, ct);
            if (!replyOk)
                return BadRequest("Tin nhắn được trả lời không tồn tại trong kênh này.");
        }

        if (threadParentId is int tid)
        {
            var parent = await db.ProjectMessages
                .AsNoTracking()
                .Where(m => m.MessageId == tid && m.ProjectId == projectId && m.ChannelId == channelId)
                .Select(m => new { m.MessageId, m.ThreadParentId })
                .SingleOrDefaultAsync(ct);
            if (parent is null)
                return BadRequest("Tin nhắn gốc của luồng không tồn tại trong kênh này.");
            if (parent.ThreadParentId is not null)
                return BadRequest("Không thể tạo luồng lồng bên trong luồng khác.");
        }

        return null;
    }

    private async Task<List<ChannelMessageDto>> HydrateDtosAsync(
        List<ProjectMessage> messages,
        CancellationToken ct)
    {
        if (messages.Count == 0) return [];

        var messageIds = messages.Select(m => m.MessageId).ToArray();
        var userIds = messages.Select(m => m.SentByUserId).Distinct().ToArray();

        var usernames = await db.Users
            .AsNoTracking()
            .Where(u => userIds.Contains(u.UserId))
            .ToDictionaryAsync(u => u.UserId, u => u.Username, ct);

        var reactionRows = await db.ProjectMessageReactions
            .AsNoTracking()
            .Where(r => messageIds.Contains(r.MessageId))
            .OrderBy(r => r.CreatedAt)
            .ToListAsync(ct);

        var reactionsByMsg = reactionRows
            .GroupBy(r => r.MessageId)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(r => r.Emoji)
                    .Select(eg => new MessageReactionDto(eg.Key, eg.Select(x => x.UserId).ToArray()))
                    .ToArray());

        var attachmentRows = await db.ProjectMessageAttachments
            .AsNoTracking()
            .Where(a => messageIds.Contains(a.MessageId))
            .OrderBy(a => a.AttachmentId)
            .ToListAsync(ct);

        var attachmentsByMsg = attachmentRows
            .GroupBy(a => a.MessageId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(a => new MessageAttachmentDto(
                    a.AttachmentId, a.FileName, a.Size, a.Kind, a.ContentType)).ToArray());

        return messages.Select(m => new ChannelMessageDto(
            m.MessageId,
            m.ProjectId,
            m.ChannelId,
            m.SentByUserId,
            usernames.GetValueOrDefault(m.SentByUserId, "user"),
            m.Content,
            m.SendAt,
            m.ClientRequestId,
            m.ReplyToMessageId,
            m.ThreadParentId,
            m.IsPinned,
            m.EditedAt is not null,
            m.EditedAt,
            reactionsByMsg.GetValueOrDefault(m.MessageId, []),
            attachmentsByMsg.GetValueOrDefault(m.MessageId, []),
            ParseEmbed(m.EmbedJson)
        )).ToList();
    }

    public static JsonElement? ParseEmbed(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    public static async Task<DateTime> UpsertChannelReadAsync(
        AppDbContext db, Guid userId, int projectId, int channelId, DateTime readAt, CancellationToken ct)
    {
        var utc = readAt.Kind == DateTimeKind.Utc ? readAt : readAt.ToUniversalTime();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public."ChannelReadStates" ("User_Id", "Channel_Id", "Project_Id", "LastReadAt")
            VALUES ({userId}, {channelId}, {projectId}, {utc})
            ON CONFLICT ("User_Id", "Channel_Id") DO UPDATE
            SET "LastReadAt" = GREATEST(public."ChannelReadStates"."LastReadAt", EXCLUDED."LastReadAt")
            """, ct);

        return await db.ChannelReadStates
            .AsNoTracking()
            .Where(r => r.UserId == userId && r.ChannelId == channelId)
            .Select(r => r.LastReadAt)
            .SingleAsync(ct);
    }

    private async Task<MessageReactionDto[]> LoadMessageReactionsAsync(int messageId, CancellationToken ct)
    {
        var rows = await db.ProjectMessageReactions
            .AsNoTracking()
            .Where(r => r.MessageId == messageId)
            .OrderBy(r => r.CreatedAt)
            .ToListAsync(ct);

        return rows
            .GroupBy(r => r.Emoji)
            .Select(g => new MessageReactionDto(g.Key, g.Select(x => x.UserId).ToArray()))
            .ToArray();
    }

    private Task<DateTime> UpsertReadStateAsync(
        Guid userId, int projectId, int channelId, DateTime readAt, CancellationToken ct) =>
        UpsertChannelReadAsync(db, userId, projectId, channelId, readAt, ct);

    [HttpGet("messages")]
    public async Task<IActionResult> List(
        int projectId,
        int channelId,
        [FromQuery] int? limit,
        [FromQuery] string? q,
        [FromQuery] bool pinnedOnly = false,
        [FromQuery] int? threadParentId = null,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: false, ct);
        if (access is null)
            return NotFound();

        var channel = await db.Channels
            .AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new
            {
                c.ChannelId,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (channel is null)
            return NotFound("Không tìm thấy kênh.");
        if (!access.CanSeeChannel(channel.IsPrivate, channel.AllowedRoleIds))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền xem kênh này.");

        var take = Math.Clamp(limit ?? 100, 1, 200);
        var keyword = q?.Trim();

        List<ProjectMessage> rawMessages;
        if (!string.IsNullOrEmpty(keyword))
        {
            var lower = keyword.ToLower();
            rawMessages = await db.ProjectMessages
                .AsNoTracking()
                .Where(m => m.ProjectId == projectId && m.ChannelId == channelId &&
                    m.Content.ToLower().Contains(lower))
                .OrderByDescending(m => m.SendAt)
                .ThenByDescending(m => m.MessageId)
                .Take(take)
                .ToListAsync(ct);
            rawMessages.Reverse();
        }
        else if (pinnedOnly)
        {
            rawMessages = await db.ProjectMessages
                .AsNoTracking()
                .Where(m => m.ProjectId == projectId && m.ChannelId == channelId && m.IsPinned)
                .OrderBy(m => m.SendAt)
                .ThenBy(m => m.MessageId)
                .ToListAsync(ct);
        }
        else if (threadParentId is int tid)
        {
            rawMessages = await db.ProjectMessages
                .AsNoTracking()
                .Where(m => m.ProjectId == projectId && m.ChannelId == channelId && m.ThreadParentId == tid)
                .OrderBy(m => m.SendAt)
                .ThenBy(m => m.MessageId)
                .Take(take)
                .ToListAsync(ct);
        }
        else
        {
            var topLevel = await db.ProjectMessages
                .AsNoTracking()
                .Where(m => m.ProjectId == projectId && m.ChannelId == channelId && m.ThreadParentId == null)
                .OrderByDescending(m => m.SendAt)
                .ThenByDescending(m => m.MessageId)
                .Take(take)
                .ToListAsync(ct);

            var topIds = topLevel.Select(m => m.MessageId).ToHashSet();

            var pinnedOlder = await db.ProjectMessages
                .AsNoTracking()
                .Where(m => m.ProjectId == projectId && m.ChannelId == channelId && m.IsPinned &&
                    !topIds.Contains(m.MessageId))
                .ToListAsync(ct);

            var parentIds = topIds.Concat(pinnedOlder.Select(m => m.MessageId)).ToArray();

            var threadReplies = parentIds.Length == 0
                ? []
                : await db.ProjectMessages
                    .AsNoTracking()
                    .Where(m => m.ProjectId == projectId && m.ChannelId == channelId &&
                        m.ThreadParentId != null && parentIds.Contains(m.ThreadParentId.Value))
                    .OrderBy(m => m.SendAt)
                    .ThenBy(m => m.MessageId)
                    .ToListAsync(ct);

            rawMessages = topLevel
                .Concat(pinnedOlder)
                .Concat(threadReplies)
                .GroupBy(m => m.MessageId)
                .Select(g => g.First())
                .OrderBy(m => m.SendAt)
                .ThenBy(m => m.MessageId)
                .ToList();
        }

        return Ok(await HydrateDtosAsync(rawMessages, ct));
    }

    [HttpPost("messages")]
    public async Task<IActionResult> Create(
        int projectId,
        int channelId,
        CreateChannelMessageRequest request,
        CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (access.IsTimedOut)
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn đang bị tạm khoá chat trong nhóm này.");

        var channel = await db.Channels
            .AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new
            {
                c.ChannelId,
                c.Name,
                c.Type,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (channel is null)
            return NotFound("Không tìm thấy kênh.");
        if (!access.CanSeeChannel(channel.IsPrivate, channel.AllowedRoleIds))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền xem kênh này.");
        if (channel.Type == "voice")
            return BadRequest("Không thể gửi tin nhắn vào kênh thoại.");
        if (!access.Has("SEND_MESSAGES"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền gửi tin nhắn.");
        if (channel.Type == "announcement" && !access.Has("MANAGE_CHANNELS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Chỉ người quản lý kênh mới đăng được thông báo.");

        var content = request.Content?.Trim();
        if (string.IsNullOrEmpty(content))
            return BadRequest("Tin nhắn không được để trống.");
        if (content.Length > 2000)
            return BadRequest("Tin nhắn tối đa 2000 ký tự.");
        if (request.ClientRequestId == Guid.Empty)
            return BadRequest("ClientRequestId không hợp lệ.");

        if (await ValidateAutomodAndPermsAsync(projectId, access, content, ct) is IActionResult modDenied)
            return modDenied;
        if (await ValidateReplyAndThreadAsync(projectId, channelId, request.ReplyToId, request.ThreadParentId, ct) is IActionResult refBad)
            return refBad;

        if (request.ClientRequestId is Guid reqId)
        {
            var existing = await FindByRequestAsync(projectId, channelId, userId, reqId, ct);
            if (existing is not null)
                return Ok(existing);
        }

        var message = new ProjectMessage
        {
            ProjectId = projectId,
            ChannelId = channelId,
            SentByUserId = userId,
            Content = content,
            ClientRequestId = request.ClientRequestId,
            ReplyToMessageId = request.ReplyToId,
            ThreadParentId = request.ThreadParentId
        };

        db.ProjectMessages.Add(message);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (
            request.ClientRequestId is Guid dupReqId &&
            ex.InnerException is PostgresException pg &&
            pg.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            db.Entry(message).State = EntityState.Detached;
            var existing = await FindByRequestAsync(projectId, channelId, userId, dupReqId, ct);
            if (existing is not null)
                return Ok(existing);
            throw;
        }

        await UpsertReadStateAsync(userId, projectId, channelId, message.SendAt, ct);
        List<Notification> mentionNotis = [];
        if (content.Contains('@'))
        {
            var senderName = await db.Users.AsNoTracking()
                .Where(u => u.UserId == userId)
                .Select(u => u.Username)
                .SingleOrDefaultAsync(ct) ?? "Thành viên";
            mentionNotis = await NotificationService.CreateChatMentionNotificationsAsync(
                db, projectId, channelId, channel.Name, channel.IsPrivate, channel.AllowedRoleIds,
                message.MessageId, userId, senderName, content, message.SendAt, ct);
            if (mentionNotis.Count > 0)
                await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);

        var dto = (await HydrateDtosAsync([message], ct))[0];
        await ChatHub.BroadcastChannelEventAsync(
            hub, db, projectId, channel.IsPrivate, channel.AllowedRoleIds, "MessageCreated", dto, ct);
        await NotificationService.BroadcastAsync(db, hub, mentionNotis, ct);

        return StatusCode(StatusCodes.Status201Created, dto);
    }

    [HttpPost("messages/with-files")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(130_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 130_000_000)]
    public async Task<IActionResult> CreateWithFiles(
        int projectId,
        int channelId,
        [FromForm] string? content,
        [FromForm] Guid? clientRequestId,
        [FromForm] int? replyToId,
        [FromForm] int? threadParentId,
        [FromForm] List<IFormFile>? files,
        CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var uploadFiles = files ?? [];
        if (uploadFiles.Count == 0)
            return BadRequest("Vui lòng chọn ít nhất một tệp.");
        if (uploadFiles.Count > MaxFilesPerMessage)
            return BadRequest($"Chỉ đính kèm tối đa {MaxFilesPerMessage} tệp mỗi tin nhắn.");
        if (uploadFiles.Any(f => f.Length <= 0 || f.Length > MaxFileBytes))
            return BadRequest("Mỗi tệp cần có dung lượng từ 1 byte đến 25 MB.");

        var cleanContent = content?.Trim() ?? "";
        if (cleanContent.Length > 2000)
            return BadRequest("Tin nhắn tối đa 2000 ký tự.");
        if (clientRequestId == Guid.Empty)
            return BadRequest("ClientRequestId không hợp lệ.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (access.IsTimedOut)
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn đang bị tạm khoá chat trong nhóm này.");

        var channel = await db.Channels
            .AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new
            {
                c.ChannelId,
                c.Name,
                c.Type,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (channel is null)
            return NotFound("Không tìm thấy kênh.");
        if (!access.CanSeeChannel(channel.IsPrivate, channel.AllowedRoleIds))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền xem kênh này.");
        if (channel.Type == "voice")
            return BadRequest("Không thể gửi tin nhắn vào kênh thoại.");
        if (!access.Has("SEND_MESSAGES"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền gửi tin nhắn.");
        if (!access.Has("ATTACH_FILES"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền đính kèm tệp.");
        if (channel.Type == "announcement" && !access.Has("MANAGE_CHANNELS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Chỉ người quản lý kênh mới đăng được thông báo.");

        if (await ValidateAutomodAndPermsAsync(projectId, access, cleanContent, ct) is IActionResult modDenied)
            return modDenied;
        if (await ValidateReplyAndThreadAsync(projectId, channelId, replyToId, threadParentId, ct) is IActionResult refBad)
            return refBad;

        if (clientRequestId is Guid reqId)
        {
            var existing = await FindByRequestAsync(projectId, channelId, userId, reqId, ct);
            if (existing is not null)
                return Ok(existing);
        }

        var dir = Path.Combine(UploadsRoot, projectId.ToString());
        Directory.CreateDirectory(dir);

        var writtenPaths = new List<string>();
        var attachments = new List<ProjectMessageAttachment>();

        try
        {
            foreach (var formFile in uploadFiles)
            {
                var safeName = Path.GetFileName(formFile.FileName);
                if (string.IsNullOrWhiteSpace(safeName)) safeName = "file";
                if (safeName.Length > 255) safeName = safeName[^255..];

                var rawExt = Path.GetExtension(safeName);
                var ext = Regex.IsMatch(rawExt, @"\A\.[A-Za-z0-9]{1,12}\z") ? rawExt.ToLowerInvariant() : "";
                var storedName = $"{Guid.NewGuid():N}{ext}";
                var fullPath = Path.Combine(dir, storedName);
                writtenPaths.Add(fullPath);

                await using (var stream = System.IO.File.Create(fullPath))
                    await formFile.CopyToAsync(stream, ct);

                var contentType = ResolveContentType(formFile.ContentType, ext);
                var kind = contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? "image" : "file";

                attachments.Add(new ProjectMessageAttachment
                {
                    FileName = safeName,
                    ContentType = contentType,
                    Size = formFile.Length,
                    Kind = kind,
                    StoragePath = $"{projectId}/{storedName}"
                });
            }

            var message = new ProjectMessage
            {
                ProjectId = projectId,
                ChannelId = channelId,
                SentByUserId = userId,
                Content = cleanContent,
                ClientRequestId = clientRequestId,
                ReplyToMessageId = replyToId,
                ThreadParentId = threadParentId,
                Attachments = attachments
            };

            db.ProjectMessages.Add(message);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (
                clientRequestId is Guid dupReqId &&
                ex.InnerException is PostgresException pg &&
                pg.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                db.Entry(message).State = EntityState.Detached;
                DeleteFilesSafe(writtenPaths);
                var existing = await FindByRequestAsync(projectId, channelId, userId, dupReqId, ct);
                if (existing is not null)
                    return Ok(existing);
                throw;
            }

            await UpsertReadStateAsync(userId, projectId, channelId, message.SendAt, ct);
            List<Notification> mentionNotis = [];
            if (cleanContent.Contains('@'))
            {
                var senderName = await db.Users.AsNoTracking()
                    .Where(u => u.UserId == userId)
                    .Select(u => u.Username)
                    .SingleOrDefaultAsync(ct) ?? "Thành viên";
                mentionNotis = await NotificationService.CreateChatMentionNotificationsAsync(
                    db, projectId, channelId, channel.Name, channel.IsPrivate, channel.AllowedRoleIds,
                    message.MessageId, userId, senderName, cleanContent, message.SendAt, ct);
                if (mentionNotis.Count > 0)
                    await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);

            var dto = (await HydrateDtosAsync([message], ct))[0];
            await ChatHub.BroadcastChannelEventAsync(
                hub, db, projectId, channel.IsPrivate, channel.AllowedRoleIds, "MessageCreated", dto, ct);
            await NotificationService.BroadcastAsync(db, hub, mentionNotis, ct);

            return StatusCode(StatusCodes.Status201Created, dto);
        }
        catch
        {
            DeleteFilesSafe(writtenPaths);
            throw;
        }
    }

    [HttpGet("attachments/{attachmentId:int}")]
    public async Task<IActionResult> DownloadAttachment(
        int projectId, int channelId, int attachmentId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: false, ct);
        if (access is null)
            return NotFound();

        var channel = await db.Channels
            .AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new
            {
                c.ChannelId,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (channel is null)
            return NotFound("Không tìm thấy kênh.");
        if (!access.CanSeeChannel(channel.IsPrivate, channel.AllowedRoleIds))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền tải tệp trong kênh này.");

        var attachment = await db.ProjectMessageAttachments
            .AsNoTracking()
            .Where(a => a.AttachmentId == attachmentId &&
                a.Message.ProjectId == projectId &&
                a.Message.ChannelId == channelId)
            .Select(a => new { a.FileName, a.ContentType, a.StoragePath })
            .SingleOrDefaultAsync(ct);

        if (attachment is null)
            return NotFound("Không tìm thấy tệp đính kèm.");

        var root = UploadsRoot + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(UploadsRoot, attachment.StoragePath));
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(fullPath))
            return NotFound("Tệp không còn tồn tại trên máy chủ.");

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return PhysicalFile(fullPath, attachment.ContentType, attachment.FileName, enableRangeProcessing: true);
    }

    [HttpPut("messages/{messageId:int}")]
    public async Task<IActionResult> Update(
        int projectId,
        int channelId,
        int messageId,
        UpdateChannelMessageRequest request,
        CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();
        if (access.IsTimedOut)
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn đang bị tạm khoá chat trong nhóm này.");

        var channel = await db.Channels
            .AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new
            {
                c.ChannelId,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (channel is null)
            return NotFound("Không tìm thấy kênh.");
        if (!access.CanSeeChannel(channel.IsPrivate, channel.AllowedRoleIds))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền truy cập kênh này.");

        var message = await db.ProjectMessages
            .SingleOrDefaultAsync(m => m.MessageId == messageId && m.ProjectId == projectId && m.ChannelId == channelId, ct);
        if (message is null)
            return NotFound("Không tìm thấy tin nhắn.");
        if (message.SentByUserId != userId)
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn chỉ sửa được tin nhắn của mình.");

        var content = request.Content?.Trim() ?? "";
        var hasAttachments = await db.ProjectMessageAttachments.AnyAsync(a => a.MessageId == messageId, ct);
        if (string.IsNullOrEmpty(content) && !hasAttachments)
            return BadRequest("Tin nhắn không được để trống.");
        if (content.Length > 2000)
            return BadRequest("Tin nhắn tối đa 2000 ký tự.");

        if (await ValidateAutomodAndPermsAsync(projectId, access, content, ct) is IActionResult modDenied)
            return modDenied;

        message.Content = content;
        message.EditedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var dto = (await HydrateDtosAsync([message], ct))[0];
        await ChatHub.BroadcastChannelEventAsync(
            hub, db, projectId, channel.IsPrivate, channel.AllowedRoleIds, "MessageUpdated", dto, ct);

        return Ok(dto);
    }

    [HttpDelete("messages/{messageId:int}")]
    public async Task<IActionResult> Delete(
        int projectId, int channelId, int messageId, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();

        var channel = await db.Channels
            .AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new
            {
                c.ChannelId,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (channel is null)
            return NotFound("Không tìm thấy kênh.");
        if (!access.CanSeeChannel(channel.IsPrivate, channel.AllowedRoleIds))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền truy cập kênh này.");

        var message = await db.ProjectMessages
            .AsNoTracking()
            .Where(m => m.MessageId == messageId && m.ProjectId == projectId && m.ChannelId == channelId)
            .Select(m => new { m.MessageId, m.SentByUserId })
            .SingleOrDefaultAsync(ct);

        if (message is null)
            return NotFound("Không tìm thấy tin nhắn.");
        if (message.SentByUserId != userId && !access.Has("MANAGE_CHANNELS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền xoá tin nhắn này.");

        var storagePaths = await db.ProjectMessageAttachments
            .AsNoTracking()
            .Where(a => a.MessageId == messageId || a.Message.ThreadParentId == messageId)
            .Select(a => a.StoragePath)
            .ToListAsync(ct);

        await db.ProjectMessages
            .Where(m => m.ThreadParentId == messageId && m.ChannelId == channelId)
            .ExecuteDeleteAsync(ct);
        await db.ProjectMessages
            .Where(m => m.MessageId == messageId && m.ChannelId == channelId)
            .ExecuteDeleteAsync(ct);

        await tx.CommitAsync(ct);

        DeleteFilesSafe(storagePaths.Select(p => Path.Combine(UploadsRoot, p)));

        await ChatHub.BroadcastChannelEventAsync(
            hub, db, projectId, channel.IsPrivate, channel.AllowedRoleIds,
            "MessageDeleted", new { projectId, channelId, messageId }, ct);

        return NoContent();
    }

    [HttpPut("messages/{messageId:int}/pin")]
    public async Task<IActionResult> SetPin(
        int projectId, int channelId, int messageId, SetMessagePinRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();

        var channel = await db.Channels
            .AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new
            {
                c.ChannelId,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (channel is null)
            return NotFound("Không tìm thấy kênh.");
        if (!access.CanSeeChannel(channel.IsPrivate, channel.AllowedRoleIds))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền truy cập kênh này.");

        var message = await db.ProjectMessages
            .SingleOrDefaultAsync(m => m.MessageId == messageId && m.ProjectId == projectId && m.ChannelId == channelId, ct);
        if (message is null)
            return NotFound("Không tìm thấy tin nhắn.");
        if (message.SentByUserId != userId && !access.Has("MANAGE_CHANNELS"))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền ghim tin nhắn này.");

        message.IsPinned = request.Pinned;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var payload = new { projectId, channelId, messageId, pinned = message.IsPinned };
        await ChatHub.BroadcastChannelEventAsync(
            hub, db, projectId, channel.IsPrivate, channel.AllowedRoleIds, "MessagePinned", payload, ct);

        return Ok(new { messageId, pinned = message.IsPinned });
    }

    [HttpPut("messages/{messageId:int}/reactions")]
    public async Task<IActionResult> ToggleReaction(
        int projectId, int channelId, int messageId, ToggleReactionRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var emoji = request.Emoji?.Trim();
        if (string.IsNullOrEmpty(emoji) || emoji.Length > 16)
            return BadRequest("Biểu cảm không hợp lệ.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: true, ct);
        if (access is null)
            return NotFound();

        var channel = await db.Channels
            .AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new
            {
                c.ChannelId,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (channel is null)
            return NotFound("Không tìm thấy kênh.");
        if (!access.CanSeeChannel(channel.IsPrivate, channel.AllowedRoleIds))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền truy cập kênh này.");

        if (!await db.ProjectMessages.AnyAsync(
            m => m.MessageId == messageId && m.ProjectId == projectId && m.ChannelId == channelId, ct))
        {
            return NotFound("Không tìm thấy tin nhắn.");
        }

        var deleted = await db.ProjectMessageReactions
            .Where(r => r.MessageId == messageId && r.UserId == userId && r.Emoji == emoji)
            .ExecuteDeleteAsync(ct);

        if (deleted == 0)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public."ProjectMessageReactions" ("Message_Id", "User_Id", "Emoji", "CreatedAt")
                VALUES ({messageId}, {userId}, {emoji}, clock_timestamp())
                ON CONFLICT ("Message_Id", "User_Id", "Emoji") DO NOTHING
                """, ct);
        }

        var reactions = await LoadMessageReactionsAsync(messageId, ct);
        await tx.CommitAsync(ct);

        var payload = new { projectId, channelId, messageId, reactions };
        await ChatHub.BroadcastChannelEventAsync(
            hub, db, projectId, channel.IsPrivate, channel.AllowedRoleIds, "MessageReactionsUpdated", payload, ct);

        return Ok(new { messageId, reactions });
    }

    [HttpPut("read")]
    public async Task<IActionResult> MarkRead(
        int projectId, int channelId, [FromBody] MarkChannelReadRequest? request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var userId))
            return Unauthorized();

        var access = await ProjectAccess.LoadContextAsync(db, projectId, userId, lockMemberForShare: false, ct);
        if (access is null)
            return NotFound();

        var channel = await db.Channels
            .AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.ProjectId == projectId)
            .Select(c => new
            {
                c.ChannelId,
                c.IsPrivate,
                AllowedRoleIds = c.AllowedRoles.Select(ar => ar.RoleId).ToList()
            })
            .SingleOrDefaultAsync(ct);

        if (channel is null)
            return NotFound("Không tìm thấy kênh.");
        if (!access.CanSeeChannel(channel.IsPrivate, channel.AllowedRoleIds))
            return StatusCode(StatusCodes.Status403Forbidden, "Bạn không có quyền xem kênh này.");

        var readAt = request?.ReadAt ?? DateTime.UtcNow;
        var lastReadAt = await UpsertReadStateAsync(userId, projectId, channelId, readAt, ct);

        await hub.Clients.Group(ChatHub.UserGroup(userId))
            .SendAsync("ReadStateUpdated", new { projectId, channelId, lastReadAt }, ct);

        return Ok(new { channelId, lastReadAt });
    }

    private async Task<ChannelMessageDto?> FindByRequestAsync(
        int projectId,
        int channelId,
        Guid userId,
        Guid clientRequestId,
        CancellationToken ct)
    {
        var msg = await db.ProjectMessages
            .AsNoTracking()
            .Where(m =>
                m.ProjectId == projectId &&
                m.ChannelId == channelId &&
                m.SentByUserId == userId &&
                m.ClientRequestId == clientRequestId)
            .SingleOrDefaultAsync(ct);

        if (msg is null) return null;
        return (await HydrateDtosAsync([msg], ct))[0];
    }

    private static string ResolveContentType(string? rawType, string ext)
    {
        var clean = string.IsNullOrWhiteSpace(rawType) ? "" : rawType.Trim();
        if (!string.IsNullOrEmpty(clean) && !clean.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return clean.Length <= 120 ? clean : clean[..120];
        return ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".avif" => "image/avif",
            _ => "application/octet-stream"
        };
    }

    private static void DeleteFilesSafe(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            try
            {
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            }
            catch
            {
                // Bỏ qua lỗi dọn tệp phụ trợ.
            }
        }
    }
}
