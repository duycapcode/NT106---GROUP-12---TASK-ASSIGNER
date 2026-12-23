using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskFlow.Api.Data;
using TaskFlow.Api.Services;

namespace TaskFlow.Api.Controllers;

public class GroupAiMessageDto
{
    [Required, StringLength(80)] public string Author { get; set; } = "";
    [Required, StringLength(2000)] public string Text { get; set; } = "";
    public DateTime? At { get; set; }
}

public class GroupAiRequest
{
    /// <summary>summary | plan | ask | message</summary>
    [Required] public string Mode { get; set; } = "";
    /// <summary>true: trả về từng dòng JSON (NDJSON) báo tiến độ và chữ AI đang viết, dòng cuối là kết quả.
    /// Chỉ người hỏi nhận được bản nháp; cả nhóm chỉ thấy câu trả lời cuối đã soát.</summary>
    public bool Stream { get; set; }

    /// <summary>Tin nhắn người dùng vừa gửi (đã bỏ phần "@Trợ lý AI"); với mode = message là câu hỏi thêm, có thể để trống.</summary>
    [StringLength(1500)] public string Question { get; set; } = "";

    /// <summary>Tin nhắn cần phân tích (mode = message). Messages là các tin trước nó.</summary>
    public GroupAiMessageDto? Target { get; set; }

    /// <summary>Chủ đề kế hoạch (mode = plan).</summary>
    [StringLength(200)] public string? Topic { get; set; }

    [StringLength(80)] public string? ChannelName { get; set; }

    /// <summary>Các tin gần nhất trong kênh, cũ trước mới sau.</summary>
    [MaxLength(60)] public List<GroupAiMessageDto> Messages { get; set; } = new();

    /// <summary>Id tin người dùng vừa gửi (mode = ask, nhóm trên máy chủ): để đọc chuỗi hỏi–đáp với bot
    /// và để câu bot hỏi lại trả lời đúng vào tin đó.</summary>
    public int? AskedId { get; set; }

    /// <summary>Danh sách công việc do frontend dựng (mode = ask), CHỈ dùng cho nhóm cục bộ (không có ProjectId):
    /// nhóm trên máy chủ thì máy chủ tự đọc việc từ DB, bỏ qua trường này.</summary>
    [StringLength(8000)] public string? Tasks { get; set; }

    /// <summary>Hôm nay theo giờ máy người dùng.</summary>
    public DateTime? Today { get; set; }

    /// <summary>Nhóm và kênh trên máy chủ. Có cả hai (và đã cấu hình bot) thì câu trả lời được lưu vào kênh
    /// dưới tên bot "AI TaskFlow" cho cả nhóm thấy.</summary>
    public int? ProjectId { get; set; }
    public int? ChannelId { get; set; }

    /// <summary>Tin bot trả lời vào (mode = message: tin được hỏi) và luồng chứa câu hỏi, nếu có.</summary>
    public int? ReplyToId { get; set; }
    public int? ThreadParentId { get; set; }
}

/// <param name="Saved">Tin của bot đã lưu vào kênh; null nếu không lưu (nhóm cục bộ hoặc chưa cấu hình bot).</param>
public record GroupAiResponse(string Text, IReadOnlyList<GroupPlanItem>? Plan, string Model, ChannelMessageDto? Saved = null);

/// <summary>
/// Trợ lý AI trong kênh chat nhóm. Chỉ ghi vào DB một việc: lưu câu trả lời vào kênh dưới tên bot
/// (khi gửi kèm ProjectId/ChannelId, xem AiChannelBot), sau khi kiểm tra quyền của người hỏi.
/// </summary>
[ApiController]
[Authorize]
[Route("api/ai")]
public class GroupAssistantController : ControllerBase
{
    /// <summary>Mỗi người một yêu cầu cùng lúc, tránh làm nghẽn model chạy trên CPU.</summary>
    private static readonly ConcurrentDictionary<string, byte> InFlight = new();

    private readonly GroupAssistant _assistant;
    private readonly AiClient _ai;
    private readonly AiChannelBot _bot;
    private readonly ILogger<GroupAssistantController> _log;
    private readonly AppDbContext _db;

    public GroupAssistantController(GroupAssistant assistant, AiClient ai, AiChannelBot bot, ILogger<GroupAssistantController> log, AppDbContext db)
    {
        _assistant = assistant;
        _ai = ai;
        _bot = bot;
        _log = log;
        _db = db;
    }

    /// <summary>Hỏi AI rồi soát câu trả lời với danh sách việc đã gửi (AnswerCheck): sai thì hỏi lại một lần
    /// kèm chỉ chỗ sai; vẫn sai thì trả câu báo "chưa chắc" thay vì để bot đăng câu bịa cho cả nhóm.</summary>
    private async Task<GroupAiResult> AskCheckedAsync(string channel, string question, List<GroupChatLine> lines,
        string? tasks, List<AnswerCheck.TaskFact> facts, List<string> people, DateTime today, CancellationToken ct,
        List<GroupChatLine>? thread = null, int clarified = 0)
    {
        var result = await _assistant.AskAsync(channel, question, lines, tasks, today, ct, thread, clarified);
        if (result.Clarify) return result;
        // Soát theo cả chuỗi: "của Huy" ở câu bổ sung là phần của câu hỏi ban đầu
        var asked = string.Join("\n", (thread ?? []).Where(t => t.Author != GroupAssistant.BotName).Select(t => t.Text).Append(question));
        var issues = AnswerCheck.Check(result.Text, asked, facts, people, today);
        if (issues.Count == 0) return result;

        _log.LogInformation("Câu trả lời AI không khớp dữ liệu, hỏi lại: {Issues}", string.Join("; ", issues));
        AiProgress.Report("retrying");
        var retry = await _assistant.AskAsync(channel, question + "\n" + AnswerCheck.RetryNote(issues), lines, tasks, today, ct,
            thread, GroupAssistant.MaxClarify);
        var again = AnswerCheck.Check(retry.Text, asked, facts, people, today);
        if (again.Count == 0) return retry;
        _log.LogInformation("Hỏi lại vẫn sai, không đăng câu trả lời của AI: {Issues}", string.Join("; ", again));
        return new GroupAiResult(AnswerCheck.UnsureText(again), null);
    }

    /// <summary>Thông tin bot cho frontend (để nhận ra tin của bot khi tải lịch sử kênh).</summary>
    [HttpGet("bot")]
    public async Task<IActionResult> Bot(CancellationToken ct) =>
        Ok(new { userId = await _bot.BotIdAsync(ct), name = GroupAssistant.BotName });

    [HttpPost("group")]
    public async Task<IActionResult> Ask([FromBody] GroupAiRequest req, CancellationToken ct)
    {
        var user = User.FindFirst("sub")?.Value;
        if (string.IsNullOrEmpty(user)) return Unauthorized();

        var mode = req.Mode.Trim().ToLowerInvariant();
        // Không có mode nào cho client gửi sẵn nội dung để bot đăng: bot chỉ đăng thứ máy chủ tự tạo ra
        if (mode is not ("summary" or "plan" or "ask" or "message"))
            return BadRequest(new { error = "Mode phải là summary, plan, ask hoặc message." });
        if (mode == "plan" && string.IsNullOrWhiteSpace(req.Topic))
            return BadRequest(new { error = "Hãy cho biết cần lập kế hoạch cho việc gì." });
        if (mode == "ask" && string.IsNullOrWhiteSpace(req.Question))
            return BadRequest(new { error = "Câu hỏi đang trống." });
        if (mode == "message" && string.IsNullOrWhiteSpace(req.Target?.Text))
            return BadRequest(new { error = "Thiếu tin nhắn cần phân tích." });

        if (req.ProjectId.HasValue != req.ChannelId.HasValue)
            return BadRequest(new { error = "Cần gửi cả ProjectId và ChannelId." });
        if ((req.ReplyToId ?? req.ThreadParentId) is not null && req.ChannelId is null)
            return BadRequest(new { error = "ReplyToId/ThreadParentId cần đi kèm ProjectId và ChannelId." });
        if (!Guid.TryParse(user, out var userId)) return Unauthorized();

        // Kiểm tra quyền trước khi gọi AI (AI chạy CPU mất vài chục giây)
        Guid? botId = null;
        if (req.ProjectId is int pid && req.ChannelId is int cid)
        {
            if (await _bot.CheckAsync(userId, pid, cid, req.ReplyToId, req.ThreadParentId, ct) is { } denied)
                return StatusCode(denied.Status, new { error = denied.Error });
            botId = await _bot.BotIdAsync(ct);
        }

        if (!InFlight.TryAdd(user, 0))
            return Conflict(new { error = "Trợ lý đang trả lời yêu cầu trước của bạn, vui lòng chờ." });

        if (!req.Stream) return await AnswerAsync();
        await StreamAsync(AnswerAsync, ct);
        return new EmptyResult();

        async Task<IActionResult> AnswerAsync()
        {
        try
        {
            var channel = string.IsNullOrWhiteSpace(req.ChannelName) ? "kênh" : req.ChannelName.Trim().TrimStart('#');
            var lines = req.Messages
                .Where(m => !string.IsNullOrWhiteSpace(m.Text))
                .Select(m => new GroupChatLine(m.Author.Trim(), m.Text, m.At))
                .ToList();
            var target = req.Target is null ? null : new GroupChatLine(req.Target.Author.Trim(), req.Target.Text, req.Target.At);
            // Nhóm trên máy chủ: việc, thành viên và ngày hôm nay lấy từ DB/máy chủ, không tin dữ liệu client gửi
            var data = req.ProjectId is int dataProject ? await GroupTaskData.LoadAsync(_db, dataProject, ct) : null;
            var today = data?.Today.ToDateTime(TimeOnly.MinValue) ?? req.Today ?? DateTime.UtcNow;
            List<GroupChatLine>? thread = null;
            var clarified = 0;
            int? askedId = null;
            if (data is not null && req.ProjectId is int chatProject && req.ChannelId is int chatChannel)
            {
                // Tin nhắn cũng đọc từ DB: tên người gửi và nội dung là thật, client không chèn hay sửa được
                if (mode == "message" && req.ReplyToId is int targetId)
                {
                    var t = await data.LoadMessageAsync(_db, chatProject, chatChannel, targetId, ct);
                    if (t is null) return BadRequest(new { error = "Không tìm thấy tin nhắn cần phân tích." });
                    if (t.Value.Author == botId) return BadRequest(new { error = "Không phân tích tin của bot." });
                    target = t.Value.Line;
                    lines = await data.LoadChatAsync(_db, chatProject, chatChannel, botId, targetId, null, 15, ct);
                }
                else
                {
                    lines = await data.LoadChatAsync(_db, chatProject, chatChannel, botId, null,
                        mode == "ask" ? req.Question : null, GroupTaskData.ContextMessages, ct);
                    // Chuỗi hỏi–đáp với bot (câu hỏi ban đầu, câu bot hỏi lại, câu người dùng bổ sung…), đọc từ DB
                    if ((req.AskedId ?? req.ReplyToId) is int sentId
                        && await data.LoadThreadAsync(_db, chatProject, chatChannel, botId, userId, sentId, ct) is { } chain)
                    {
                        askedId = sentId;
                        thread = chain.Take(chain.Count - 1).Select(c => c.Line).ToList();
                        clarified = chain.Count(c => c.Bot && c.Line.Text.StartsWith(GroupAssistant.ClarifyHead, StringComparison.Ordinal));
                    }
                    else if (req.ReplyToId is not null)
                        return BadRequest(new { error = "Không tìm thấy tin nhắn đang trả lời." });
                }
            }
            var question = req.Question.Trim();
            // Câu hỏi dữ kiện trả lời bằng code từ DB (trừ khi đang nói tiếp với AI: câu hỏi dựa vào câu trước)
            // Vừa bổ sung cho câu bot hỏi lại ("việc đó xong chưa?" → "TF-11"): ghép thành một câu hỏi rồi thử tính bằng code,
            // vì model nhỏ hay đoán sai nội dung việc (thử thật: lấy biệt danh người làm làm tên việc)
            var answeringClarify = thread is { Count: > 0 } && thread[^1].Author == GroupAssistant.BotName
                && thread[^1].Text.StartsWith(GroupAssistant.ClarifyHead, StringComparison.Ordinal);
            var factQuestion = answeringClarify
                ? string.Join("\n", thread!.Where(t => t.Author != GroupAssistant.BotName).Select(t => t.Text).Append(question))
                : question;
            var fact = mode == "ask" && data is not null && (answeringClarify || req.ReplyToId is null && thread is not { Count: > 0 })
                ? GroupFacts.Answer(factQuestion, data.Tasks, data.People, userId, data.Today)
                : null;

            var result = mode switch
            {
                _ when fact is not null => new GroupAiResult(fact, null),
                "summary" => await _assistant.SummarizeAsync(channel, lines, ct),
                "plan" => await _assistant.PlanAsync(req.Topic!.Trim(), lines, today, ct, data),
                "message" => await _assistant.ExplainMessageAsync(channel, target!, req.Question, lines, today, ct),
                _ => data is not null
                    ? await AskCheckedAsync(channel, question, lines, data.Context(), data.CheckFacts(),
                        data.People.Select(p => p.Name).ToList(), today, ct, thread, clarified)
                    : await AskCheckedAsync(channel, question, lines, req.Tasks, AnswerCheck.ParseTasks(req.Tasks),
                        lines.Select(l => l.Author).Distinct().ToList(), today, ct),
            };
            ChannelMessageDto? saved = null;
            if (botId is Guid bot && req.ProjectId is int projectId && req.ChannelId is int channelId)
            {
                // Trả lời đúng vào tin được hỏi thì không cần trích lại; kế hoạch thành thẻ "plan"
                var content = GroupAssistant.ForChannel(mode, result, target?.Author,
                    req.ReplyToId is null ? target?.Text : null, req.Topic, planAsText: false);
                // Không dùng token của người dùng (có thể đã huỷ) để khỏi mất câu trả lời đã tạo xong
                // Câu hỏi lại luôn trả lời vào đúng tin được hỏi để người dùng bấm Trả lời và bot đọc được cả chuỗi
                var replyTo = req.ReplyToId ?? (result.Clarify ? askedId : null);
                saved = await _bot.PostAsync(bot, projectId, channelId, content,
                    AiChannelBot.PlanEmbed(req.Topic, result.Plan), replyTo, req.ThreadParentId, CancellationToken.None);
            }
            return Ok(new GroupAiResponse(result.Text, result.Plan, _ai.ModelName, saved));
        }
        catch (AiException ex) when (ex.Failure == AiFailure.Unavailable)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = ex.Message });
        }
        catch (AiException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = ex.Message });
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "AI bị ngắt giữa chừng, hãy thử lại." });
        }
        finally
        {
            InFlight.TryRemove(user, out _);
        }
        }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Chạy <paramref name="work"/> và trong lúc chờ, cứ ~300 ms gửi một dòng {"stage","text"} cho người hỏi
    /// (AI đang đọc dữ liệu / đang viết / đang soát). Dòng cuối: {"status", "body"} giống câu trả lời thường.
    /// </summary>
    private async Task StreamAsync(Func<Task<IActionResult>> work, CancellationToken ct)
    {
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "application/x-ndjson; charset=utf-8";
        Response.Headers.CacheControl = "no-cache";
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        var gate = new object();
        AiDraft? latest = new("reading");
        async Task Send(object line)
        {
            try
            {
                await Response.WriteAsync(JsonSerializer.Serialize(line, Json) + "\n", ct);
                await Response.Body.FlushAsync(ct);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                // người hỏi đã đóng trang: AI vẫn chạy xong và bot vẫn đăng câu trả lời
            }
        }

        Task<IActionResult> running;
        using (AiProgress.Listen(d => { lock (gate) latest = d; }))
            running = work();
        while (!running.IsCompleted)
        {
            await Task.WhenAny(running, Task.Delay(300, CancellationToken.None));
            AiDraft? next;
            lock (gate) { next = latest; latest = null; }
            if (next is not null && !ct.IsCancellationRequested) await Send(new { stage = next.Stage, text = next.Text });
        }

        var result = await running;
        var (status, body) = result switch
        {
            ObjectResult o => (o.StatusCode ?? StatusCodes.Status200OK, o.Value),
            StatusCodeResult c => (c.StatusCode, null),
            _ => (StatusCodes.Status200OK, (object?)null),
        };
        if (!ct.IsCancellationRequested) await Send(new { status, body });
    }
}
