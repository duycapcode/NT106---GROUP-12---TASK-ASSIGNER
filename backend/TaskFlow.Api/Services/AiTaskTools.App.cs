using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TaskFlow.Api.Services;

/* =============================================================
 * Các công cụ ngoài việc lớn: việc con, bình luận, nhóm, kênh chat, tin nhắn, lịch.
 * Cùng nguyên tắc với AiTaskTools.cs: model chỉ chọn công cụ và chép tên, code soát với dữ liệu thật,
 * người dùng bấm Xác nhận trên thẻ rồi frontend mới gọi API (máy chủ kiểm tra quyền như khi làm tay).
 * ============================================================= */

public record CmdSubtask(int Id, string Title, bool Done);
public record CmdChannel(int Id, string Name, string Type);

/// <summary>Người trên thẻ: kèm tên vì có thể chưa chung nhóm nào với người dùng.</summary>
public record PersonRef(string Id, string Name);

public record AddSubtasksCommand(string TaskId, IReadOnlyList<string> Items) : TaskCommandDto("subtasks");
public record UpdateSubtasksCommand(string TaskId, IReadOnlyList<string> SubtaskIds, bool? Done, string? Title) : TaskCommandDto("subtask-update");
public record DeleteSubtasksCommand(string TaskId, IReadOnlyList<string> SubtaskIds) : TaskCommandDto("subtask-delete");
public record CommentCommand(string TaskId, string Text) : TaskCommandDto("comment");
public record CreateGroupCommand(string Name, IReadOnlyList<PersonRef> Members) : TaskCommandDto("group-create");
public record RenameGroupCommand(string? GroupId, string Name) : TaskCommandDto("group-rename");
public record AddMembersCommand(string? GroupId, IReadOnlyList<PersonRef> Members) : TaskCommandDto("group-add");
public record InviteCommand(string? GroupId) : TaskCommandDto("group-invite");
public record CreateChannelCommand(string? GroupId, string Name, string ChannelType) : TaskCommandDto("channel-create");
public record RenameChannelCommand(string GroupId, string ChannelId, string Name) : TaskCommandDto("channel-rename");
public record DeleteChannelCommand(string GroupId, string ChannelId) : TaskCommandDto("channel-delete");
public record SendMessageCommand(string? GroupId, string? ChannelId, string Text) : TaskCommandDto("message");
public record CreateEventCommand(string Title, string Date, string Start, string End, string Location, IReadOnlyList<PersonRef> Members) : TaskCommandDto("event");

public static partial class AiTaskTools
{
    /// <summary>Một công việc có tối đa 30 việc con (giống TaskController).</summary>
    public const int MaxSubtasks = 30;

    private static object List(string item, string description) => new { type = "array", items = Str(item), description };

    // Thuộc tính (không phải trường static): Schema ở file kia dùng tới lúc khởi tạo, thứ tự giữa hai file không chắc chắn
    private static IReadOnlyList<object> AppSchema =>
    [
        Fn("add_subtasks", "Thêm việc con (việc nhỏ, bước, đầu mục checklist) vào một công việc có sẵn, hoặc chia nhỏ một công việc thành các bước.", new
        {
            task = Str("Tên hoặc mã công việc lớn đúng như người dùng nói"),
            items = List("Tên một việc con, ngắn gọn", "Các việc con người dùng nêu. Nếu họ chỉ nhờ chia nhỏ mà không nêu bước nào thì tự đề xuất 3-6 bước cụ thể, đúng nội dung việc đó, theo thứ tự làm (hoặc đúng số bước họ yêu cầu)"),
        }, ["task", "items"]),
        Fn("update_subtask", "Đánh dấu xong / chưa xong, hoặc đổi tên việc con có sẵn.", new
        {
            task = Str("Tên công việc lớn chứa việc con, bỏ trống nếu người dùng không nói"),
            subtasks = List("Tên việc con đúng như người dùng nói", "Các việc con; ghi 'tất cả' nếu là mọi việc con"),
            done = new { type = "boolean", description = "true = xong, false = chưa xong; bỏ trống nếu chỉ đổi tên" },
            new_title = Str("Tên mới, chỉ khi đổi tên một việc con"),
        }, ["subtasks"]),
        Fn("delete_subtask", "Xoá việc con. Chỉ dùng khi người dùng nói rõ muốn xoá việc con.", new
        {
            task = Str("Tên công việc lớn chứa việc con, bỏ trống nếu không nói"),
            subtasks = List("Tên việc con đúng như người dùng nói", "Các việc con cần xoá; 'tất cả' nếu là mọi việc con"),
        }, ["subtasks"]),
        Fn("add_comment", "Viết bình luận vào một công việc.", new
        {
            task = Str("Tên hoặc mã công việc"),
            content = Str("Nội dung bình luận đúng ý người dùng"),
        }, ["task", "content"]),
        Fn("create_group", "Tạo nhóm mới (nhóm chat, nhóm làm việc). Mỗi nhóm có sẵn kênh chat và bảng công việc.", new
        {
            name = Str("Tên nhóm người dùng đặt; bỏ trống nếu họ chưa nói tên, không tự nghĩ ra"),
            members = List("Tên một người", "Những người được mời vào nhóm, không gồm chính người dùng"),
        }, []),
        Fn("rename_group", "Đổi tên một nhóm.", new { group = Str("Tên nhóm hiện tại"), new_name = Str("Tên mới") }, ["new_name"]),
        Fn("add_members", "Thêm người vào một nhóm đã có.", new
        {
            group = Str("Tên nhóm"),
            members = List("Tên một người", "Những người cần thêm"),
        }, ["members"]),
        Fn("create_invite", "Tạo mã mời / link mời vào nhóm.", new { group = Str("Tên nhóm") }, []),
        Fn("create_channel", "Tạo kênh chat mới bên trong một nhóm đã có.", new
        {
            group = Str("Tên nhóm chứa kênh, bỏ trống nếu không nói"),
            name = Str("Tên kênh"),
            type = new { type = "string", @enum = new[] { "text", "announcement" }, description = "announcement = kênh thông báo, chỉ quản lý được đăng; mặc định text" },
        }, ["name"]),
        Fn("rename_channel", "Đổi tên một kênh chat.", new { group = Str("Tên nhóm"), channel = Str("Tên kênh hiện tại"), new_name = Str("Tên mới") }, ["channel", "new_name"]),
        Fn("delete_channel", "Xoá một kênh chat. Chỉ dùng khi người dùng nói rõ muốn xoá kênh.", new { group = Str("Tên nhóm"), channel = Str("Tên kênh") }, ["channel"]),
        Fn("send_message", "Gửi một tin nhắn vào kênh chat của nhóm.", new
        {
            group = Str("Tên nhóm, bỏ trống nếu không nói"),
            channel = Str("Tên kênh, bỏ trống nếu không nói"),
            content = Str("Nội dung tin nhắn đúng ý người dùng, viết như chính họ nhắn"),
        }, ["content"]),
        Fn("create_event", "Tạo sự kiện trong Lịch: cuộc họp, buổi gặp, lịch hẹn có ngày giờ.", new
        {
            title = Str("Tên sự kiện"),
            date = Str("Chép NGUYÊN cụm chữ về ngày, vd. 'thứ 6', 'mai', '5/1'"),
            start = Str("Chép NGUYÊN giờ bắt đầu, vd. '9h', '14:30', '3h chiều'"),
            end = Str("Giờ kết thúc nếu có"),
            location = Str("Địa điểm nếu có"),
            group = Str("Tên nhóm, nếu mời cả nhóm"),
            members = List("Tên một người", "Những người được mời"),
        }, ["title"]),
        Fn("group_settings", "Dùng khi người dùng nhờ xoá nhóm, rời nhóm, đuổi / cấm / khoá chat thành viên, đổi vai trò hay quyền: trợ lý không làm thay các việc này.", new { }, []),
    ];

    private const string AppPrompt =
        " Ngoài công việc, bạn còn làm được: việc con (add_subtasks, update_subtask, delete_subtask), bình luận (add_comment), " +
        "nhóm (create_group, rename_group, add_members, create_invite), kênh chat (create_channel, rename_channel, delete_channel), " +
        "nhắn tin vào kênh (send_message), lịch họp (create_event). " +
        "'Việc nhỏ', 'việc con', 'bước', 'checklist' của một công việc là việc con: dùng add_subtasks, KHÔNG dùng create_task; đánh dấu xong hay xoá việc con thì KHÔNG đụng tới công việc lớn. " +
        "'Tạo nhóm', 'tạo nhóm chat' là create_group; 'tạo kênh' trong nhóm có sẵn là create_channel. " +
        "Tạo việc mới kèm luôn các việc con thì gọi create_task một lần với tham số subtasks. " +
        "Thiếu tên nhóm khi tạo nhóm thì vẫn gọi create_group và bỏ trống name. " +
        "Người dùng nhờ chia nhỏ một việc thì gọi add_subtasks với các bước bạn đề xuất, không hỏi lại. " +
        "Nói đến mọi việc con ('tất cả', 'hết') thì ghi 'tất cả' vào subtasks.";

    private static AiCommandResult? ValidateApp(string tool, JsonElement a, CmdContext ctx) => tool switch
    {
        "add_subtasks" => ValidateAddSubtasks(a, ctx),
        "update_subtask" => ValidateUpdateSubtask(a, ctx),
        "delete_subtask" => ValidateDeleteSubtask(a, ctx),
        "add_comment" => ValidateComment(a, ctx),
        "create_group" => ValidateCreateGroup(a, ctx),
        "rename_group" => ValidateRenameGroup(a, ctx),
        "add_members" => ValidateAddMembers(a, ctx),
        "create_invite" => ResolveGroup(Arg(a, "group"), ctx) is var (g, p) && p is not null
            ? AiCommandResult.Ask(p) : Do(new InviteCommand(g?.Id.ToString())),
        "create_channel" => ValidateCreateChannel(a, ctx),
        "rename_channel" => ValidateRenameChannel(a, ctx),
        "delete_channel" => ValidateDeleteChannel(a, ctx),
        "send_message" => ValidateMessage(a, ctx),
        "create_event" => ValidateEvent(a, ctx),
        "group_settings" => AiCommandResult.Ask("Xoá nhóm, rời nhóm, đuổi hay cấm thành viên, đổi vai trò thì bạn tự làm trong Cài đặt nhóm nhé, mình không làm thay để tránh nhầm."),
        _ => null,
    };

    private static AiCommandResult Do(TaskCommandDto c, string? note = null) => new(c, null, null, Note: note);

    /* ---------------- Việc con ---------------- */

    private static List<string> Items(JsonElement a, string name)
    {
        if (!a.TryGetProperty(name, out var v)) return [];
        var raw = v.ValueKind switch
        {
            JsonValueKind.Array => v.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : e.ValueKind == JsonValueKind.Number ? e.GetRawText() : ""),
            JsonValueKind.String => v.GetString()!.Split(['\n', ';', ',']),
            _ => [],
        };
        return raw.Select(CleanTitle).Where(s => s.Length > 0).DistinctBy(Plain).Select(s => s.Length > 200 ? s[..200].TrimEnd() : s).Take(MaxSubtasks).ToList();
    }

    private static AiCommandResult ValidateAddSubtasks(JsonElement a, CmdContext ctx)
    {
        var (task, problem) = ResolveTask(Arg(a, "task"), ctx);
        if (task is null) return AiCommandResult.Ask(problem!);
        var asked = Items(a, "items");
        if (asked.Count == 0) return AiCommandResult.Ask($"Bạn muốn thêm việc con nào vào \"{task.Title}\"?");
        var items = asked.Where(i => !task.Subtasks.Any(s => Plain(s.Title) == Plain(i))).ToList();
        if (items.Count == 0) return AiCommandResult.Ask($"\"{task.Title}\" đã có sẵn các việc con đó rồi.");
        var room = MaxSubtasks - task.Subtasks.Count;
        if (room <= 0) return AiCommandResult.Ask($"\"{task.Title}\" đã đủ {MaxSubtasks} việc con, không thêm được nữa.");
        var note = items.Any(i => !Grounded(i, ctx.Text)) ? "Các bước này do mình gợi ý, bạn sửa hoặc bỏ bớt trên thẻ rồi xác nhận nhé." : null;
        return Do(new AddSubtasksCommand(task.Id.ToString(), items.Take(room).ToList()), note);
    }

    private static readonly HashSet<string> AllWords = ["tat ca", "tat ca viec con", "tat ca cac viec con", "het", "all", "moi viec con"];

    /// <summary>Tìm việc con theo tên; các việc con phải cùng nằm trong một công việc.</summary>
    private static (CmdTask? Task, List<CmdSubtask> Subs, string? Problem) ResolveSubtasks(JsonElement a, CmdContext ctx)
    {
        var refs = Items(a, "subtasks");
        if (refs.Count == 0) return (null, [], "Bạn nói việc con nào? Ghi tên việc con giúp mình.");
        var taskRef = Arg(a, "task");
        var (task, taskProblem) = taskRef.Length > 0 ? ResolveTask(taskRef, ctx) : (null, null);

        if (refs.Any(r => AllWords.Contains(Plain(r))))
        {
            if (task is null) return (null, [], taskProblem ?? "Bạn muốn làm với mọi việc con của công việc nào?");
            return task.Subtasks.Count == 0 ? (null, [], $"\"{task.Title}\" chưa có việc con nào.") : (task, [.. task.Subtasks], null);
        }

        var ungrounded = refs.FirstOrDefault(r => !Grounded(r, ctx.Text));
        if (ungrounded is not null) return (null, [], "Bạn nói việc con nào? Ghi đúng tên việc con giúp mình.");

        IReadOnlyList<CmdTask> scope = task is null ? ctx.Tasks : [task];
        var found = new List<(CmdTask Task, CmdSubtask Sub)>();
        foreach (var r in refs)
        {
            var p = Plain(r);
            var all = scope.SelectMany(t => t.Subtasks.Select(s => (Task: t, Sub: s))).ToList();
            var hits = all.Where(x => Plain(x.Sub.Title) == p).ToList();
            if (hits.Count == 0) hits = all.Where(x => Plain(x.Sub.Title).Contains(p)).ToList();
            if (hits.Count == 0)
                return (null, [], task is null ? taskProblem ?? $"Mình không tìm thấy việc con nào tên \"{r}\"."
                    : $"\"{task.Title}\" không có việc con nào tên \"{r}\"." + (task.Subtasks.Count > 0 ? $" Đang có: {string.Join(", ", task.Subtasks.Take(8).Select(s => s.Title))}." : ""));
            if (hits.Count > 1)
                return (null, [], $"Có {hits.Count} việc con giống \"{r}\": {string.Join(", ", hits.Take(4).Select(h => $"\"{h.Sub.Title}\" (trong \"{h.Task.Title}\")"))}. Bạn nói rõ việc nào giúp mình.");
            found.Add(hits[0]);
        }
        return found.Select(f => f.Task.Id).Distinct().Count() > 1
            ? (null, [], "Các việc con này nằm ở nhiều công việc khác nhau, bạn nhờ mình từng công việc một nhé.")
            : (found[0].Task, found.Select(f => f.Sub).DistinctBy(s => s.Id).ToList(), null);
    }

    private static AiCommandResult ValidateUpdateSubtask(JsonElement a, CmdContext ctx)
    {
        var (task, subs, problem) = ResolveSubtasks(a, ctx);
        if (task is null) return AiCommandResult.Ask(problem!);
        var title = CleanTitle(Arg(a, "new_title"));
        if (title.Length > 0 && subs.Count == 1 && Plain(title) != Plain(subs[0].Title))
            return Do(new UpdateSubtasksCommand(task.Id.ToString(), [subs[0].Id.ToString()], null, title.Length > 200 ? title[..200].TrimEnd() : title));
        bool? done = a.TryGetProperty("done", out var d)
            ? d.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String when bool.TryParse(d.GetString(), out var b) => b,
                _ => null,
            }
            : null;
        if (done is null) return AiCommandResult.Ask("Bạn muốn đánh dấu xong hay đổi tên việc con này?");
        var todo = subs.Where(s => s.Done != done).ToList();
        if (todo.Count == 0) return AiCommandResult.Ask(done.Value ? "Việc con này đã đánh dấu xong rồi." : "Việc con này đang ở trạng thái chưa xong rồi.");
        return Do(new UpdateSubtasksCommand(task.Id.ToString(), todo.Select(s => s.Id.ToString()).ToList(), done, null));
    }

    private static AiCommandResult ValidateDeleteSubtask(JsonElement a, CmdContext ctx)
    {
        if (!SaidDelete(ctx)) return AiCommandResult.Ask("Bạn muốn xoá việc con à? Nếu đúng, ghi rõ \"xoá việc con\" kèm tên giúp mình.");
        var (task, subs, problem) = ResolveSubtasks(a, ctx);
        return task is null ? AiCommandResult.Ask(problem!)
            : Do(new DeleteSubtasksCommand(task.Id.ToString(), subs.Select(s => s.Id.ToString()).ToList()));
    }

    private static AiCommandResult ValidateComment(JsonElement a, CmdContext ctx)
    {
        var (task, problem) = ResolveTask(Arg(a, "task"), ctx);
        if (task is null) return AiCommandResult.Ask(problem!);
        var text = Arg(a, "content");
        return text.Length == 0 ? AiCommandResult.Ask($"Bạn muốn bình luận gì vào \"{task.Title}\"?")
            : Do(new CommentCommand(task.Id.ToString(), text.Length > 2000 ? text[..2000] : text));
    }

    /* ---------------- Nhóm ---------------- */

    /// <summary>Nhóm theo tên người dùng nói. Không nói mà chỉ có một nhóm thì lấy nhóm đó; nhiều nhóm thì để trống, chọn trên thẻ.</summary>
    private static (CmdProject? Group, string? Problem) ResolveGroup(string name, CmdContext ctx)
    {
        if (ctx.Projects.Count == 0) return (null, "Bạn chưa ở nhóm nào. Nhờ mình tạo nhóm trước nhé, ví dụ: tạo nhóm Đồ án mạng.");
        var g = Regex.Replace(Plain(name), @"^(nhom|group)\s+", "");
        if (g.Length > 0 && Grounded(g, ctx.Text))
        {
            static string Bare(string s) => Regex.Replace(Plain(s), @"^(nhom|group)\s+", "");
            var hits = ctx.Projects.Where(p => Bare(p.Name) == g).ToList();
            if (hits.Count == 0) hits = ctx.Projects.Where(p => Bare(p.Name).Contains(g) || g.Contains(Bare(p.Name))).ToList();
            if (hits.Count == 1) return (hits[0], null);
            if (hits.Count == 0 && g is not ("nay" or "do" or "chat" or "cua toi" or "cua minh"))
                return (null, $"Bạn không ở nhóm nào tên \"{name}\". Các nhóm của bạn: {string.Join(", ", ctx.Projects.Select(p => p.Name))}.");
        }
        return (ctx.Projects.Count == 1 ? ctx.Projects[0] : null, null);
    }

    /// <summary>Những người được nhắc tên: tìm trong các nhóm của người dùng trước, rồi tới danh bạ chung (GET /api/users).</summary>
    private static (List<PersonRef> People, string? Problem) ResolvePeople(List<string> names, CmdContext ctx)
    {
        var known = ctx.Projects.SelectMany(p => p.Members).DistinctBy(m => m.Id).ToList();
        var people = new List<PersonRef>();
        foreach (var name in names.Where(n => GroundedName(n, ctx.Text)))
        {
            if (IsMe(name, known)) continue;
            var (person, _, problem) = ResolvePerson(name, known, ctx);
            // Không ai trong nhóm mình tên như vậy: tìm ở danh bạ. Có nhiều người trùng thì hỏi luôn
            if (person is null && problem?.StartsWith("Có ") != true)
                (person, _, problem) = ResolvePerson(name, ctx.Directory, ctx);
            if (person is null)
                return ([], problem?.StartsWith("Có ") == true ? problem.Replace("muốn giao cho ai", "chọn ai") : $"Mình không tìm thấy ai tên \"{name}\" trên TaskFlow. Bạn xem lại tên giúp mình.");
            if (person.Id != ctx.Me && people.All(p => p.Id != person.Id.ToString())) people.Add(new PersonRef(person.Id.ToString(), person.Name));
        }
        return (people, null);
    }

    private static readonly Regex GenericGroupName = new(@"^(nhom|group|gr|chat|moi|mot|cai|nay|chung|toi|minh|\s)+$");

    private static AiCommandResult ValidateCreateGroup(JsonElement a, CmdContext ctx)
    {
        var name = CleanTitle(Arg(a, "name"));
        // Model hay tự nghĩ tên: tên phải có trong câu của người dùng
        if (name.Length == 0 || GenericGroupName.IsMatch(Plain(name)) || !Grounded(name, ctx.Text))
            return AiCommandResult.Ask("Bạn muốn đặt tên nhóm là gì?");
        if (name.Length > 60) return AiCommandResult.Ask("Tên nhóm tối đa 60 ký tự, bạn đặt tên ngắn hơn giúp mình.");
        var (people, problem) = ResolvePeople(Items(a, "members"), ctx);
        if (problem is not null) return AiCommandResult.Ask(problem);
        var twin = ctx.Projects.Any(p => Plain(p.Name) == Plain(name));
        return Do(new CreateGroupCommand(name, people), twin ? "Bạn đang có một nhóm trùng tên này rồi." : null);
    }

    private static AiCommandResult ValidateRenameGroup(JsonElement a, CmdContext ctx)
    {
        var (group, problem) = ResolveGroup(Arg(a, "group"), ctx);
        if (problem is not null) return AiCommandResult.Ask(problem);
        var name = CleanTitle(Arg(a, "new_name"));
        return name.Length is 0 or > 60 ? AiCommandResult.Ask("Bạn muốn đổi tên nhóm thành gì? (tối đa 60 ký tự)")
            : Do(new RenameGroupCommand(group?.Id.ToString(), name));
    }

    private static AiCommandResult ValidateAddMembers(JsonElement a, CmdContext ctx)
    {
        var (group, problem) = ResolveGroup(Arg(a, "group"), ctx);
        if (problem is not null) return AiCommandResult.Ask(problem);
        var (people, who) = ResolvePeople(Items(a, "members"), ctx);
        if (who is not null) return AiCommandResult.Ask(who);
        if (people.Count == 0) return AiCommandResult.Ask("Bạn muốn thêm ai vào nhóm?");
        var fresh = group is null ? people : people.Where(p => group.Members.All(m => m.Id.ToString() != p.Id)).ToList();
        return fresh.Count == 0 ? AiCommandResult.Ask($"{string.Join(", ", people.Select(p => p.Name))} đã ở trong nhóm {group!.Name} rồi.")
            : Do(new AddMembersCommand(group?.Id.ToString(), fresh));
    }

    /* ---------------- Kênh và tin nhắn ---------------- */

    private static string ChannelKey(string s) => Regex.Replace(Plain(s.Replace('-', ' ').Replace("#", " ")), @"^(kenh|channel)\s+", "");

    private static (CmdProject? Group, CmdChannel? Channel, string? Problem) ResolveChannel(string groupName, string name, CmdContext ctx)
    {
        var (group, problem) = ResolveGroup(groupName, ctx);
        if (problem is not null) return (null, null, problem);
        var key = ChannelKey(name);
        if (key.Length == 0 || !Grounded(key, ctx.Text.Replace('-', ' '))) return (group, null, null);
        var all = (group is null ? ctx.Projects : [group]).SelectMany(p => p.Channels.Select(c => (Group: p, Channel: c))).ToList();
        var hits = all.Where(x => ChannelKey(x.Channel.Name) == key).ToList();
        if (hits.Count == 0) hits = all.Where(x => ChannelKey(x.Channel.Name).Contains(key)).ToList();
        return hits.Count switch
        {
            1 => (hits[0].Group, hits[0].Channel, null),
            0 => (null, null, $"Mình không thấy kênh nào tên \"{name}\"" + (group is null ? "." : $" trong nhóm {group.Name}. Đang có: {string.Join(", ", group.Channels.Select(c => c.Name))}.")),
            _ => (null, null, $"Có {hits.Count} kênh giống \"{name}\": {string.Join(", ", hits.Take(5).Select(h => $"{h.Channel.Name} (nhóm {h.Group.Name})"))}. Bạn nói rõ kênh nào giúp mình."),
        };
    }

    private static AiCommandResult ValidateCreateChannel(JsonElement a, CmdContext ctx)
    {
        var (group, problem) = ResolveGroup(Arg(a, "group"), ctx);
        if (problem is not null) return AiCommandResult.Ask(problem);
        var name = CleanTitle(Arg(a, "name"));
        if (ChannelKey(name).Length == 0 || ChannelKey(name) is "chat" or "moi" || !Grounded(ChannelKey(name), ctx.Text.Replace('-', ' ')))
            return AiCommandResult.Ask("Bạn muốn đặt tên kênh là gì?");
        if (group?.Channels.Any(c => ChannelKey(c.Name) == ChannelKey(name)) == true)
            return AiCommandResult.Ask($"Nhóm {group.Name} đã có kênh \"{name}\" rồi. Bạn đặt tên khác giúp mình nhé.");
        return Do(new CreateChannelCommand(group?.Id.ToString(), name.Length > 40 ? name[..40].TrimEnd() : name, Arg(a, "type") == "announcement" ? "announcement" : "text"));
    }

    private static AiCommandResult ValidateRenameChannel(JsonElement a, CmdContext ctx)
    {
        var (group, channel, problem) = ResolveChannel(Arg(a, "group"), Arg(a, "channel"), ctx);
        if (problem is not null) return AiCommandResult.Ask(problem);
        if (channel is null) return AiCommandResult.Ask("Bạn muốn đổi tên kênh nào?");
        var name = CleanTitle(Arg(a, "new_name"));
        return ChannelKey(name).Length == 0 ? AiCommandResult.Ask($"Bạn muốn đổi tên kênh {channel.Name} thành gì?")
            : Do(new RenameChannelCommand(group!.Id.ToString(), channel.Id.ToString(), name.Length > 40 ? name[..40].TrimEnd() : name));
    }

    private static AiCommandResult ValidateDeleteChannel(JsonElement a, CmdContext ctx)
    {
        if (!SaidDelete(ctx)) return AiCommandResult.Ask("Bạn muốn xoá kênh à? Nếu đúng, ghi rõ \"xoá kênh\" kèm tên kênh giúp mình.");
        var (group, channel, problem) = ResolveChannel(Arg(a, "group"), Arg(a, "channel"), ctx);
        return problem is not null ? AiCommandResult.Ask(problem)
            : channel is null ? AiCommandResult.Ask("Bạn muốn xoá kênh nào?")
            : Do(new DeleteChannelCommand(group!.Id.ToString(), channel.Id.ToString()));
    }

    private static AiCommandResult ValidateMessage(JsonElement a, CmdContext ctx)
    {
        var text = Arg(a, "content");
        if (text.Length == 0) return AiCommandResult.Ask("Bạn muốn nhắn nội dung gì?");
        var (group, channel, problem) = ResolveChannel(Arg(a, "group"), Arg(a, "channel"), ctx);
        if (problem is not null) return AiCommandResult.Ask(problem);
        // Không nói kênh: kênh chữ đầu tiên của nhóm, đổi được trên thẻ
        channel ??= group?.Channels.FirstOrDefault(c => c.Type == "text");
        return Do(new SendMessageCommand(group?.Id.ToString(), channel?.Id.ToString(), text.Length > 2000 ? text[..2000] : text));
    }

    /* ---------------- Lịch ---------------- */

    private static readonly Regex Clock = new(@"\b(\d{1,2})\s*(?:h|gio|g|:)\s*(\d{2}|ruoi)?(?:\s*(?:phut|p))?\s*(sang|trua|chieu|toi|dem)?\b");

    /// <summary>"9h", "14:30", "3h chiều", "8 giờ rưỡi tối" → HH:mm.</summary>
    public static TimeOnly? ParseTime(string text)
    {
        var m = Clock.Match(Plain(text));
        if (!m.Success) return null;
        var h = int.Parse(m.Groups[1].Value);
        var min = m.Groups[2].Value switch { "" => 0, "ruoi" => 30, var v => int.Parse(v) };
        if (h < 12 && (m.Groups[3].Value is "chieu" or "toi" or "dem" || m.Groups[3].Value == "trua" && h < 4)) h += 12;
        return h > 23 || min > 59 ? null : new TimeOnly(h, min);
    }

    private static AiCommandResult ValidateEvent(JsonElement a, CmdContext ctx)
    {
        var title = CleanTitle(Arg(a, "title"));
        if (title.Length < 2) return AiCommandResult.Ask("Sự kiện tên là gì?");
        if (title.Length > 60) title = title[..60].TrimEnd();

        var date = "";
        var phrase = Arg(a, "date");
        if (phrase.Length > 0 || !ctx.Several && HasDuePhrase(ctx.Text))
        {
            var (d, problem) = ReadDue(phrase, ctx);
            if (problem is not null) return AiCommandResult.Ask(problem.Replace("hạn", "ngày").Replace("Hạn", "Ngày").Replace("đặt ngày ngày nào", "đặt ngày nào"));
            date = d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        }
        var start = ParseTime(Arg(a, "start")) ?? (ctx.Several ? null : ParseTime(LastLine(ctx.Text)));
        var end = ParseTime(Arg(a, "end"));
        // "từ 2h đến 4h chiều": giờ đầu cũng là buổi chiều
        if (start is { } s0 && end is { } e0 && e0.Hour >= 12 && s0.Hour < 12 && s0.AddHours(12) < e0 && !Regex.IsMatch(Plain(ctx.Text), @"\bsang\b")) start = s0.AddHours(12);
        if (start is { } s && (end is null || end <= s)) end = s.Hour >= 23 ? new TimeOnly(23, 59) : s.AddHours(1);

        var (group, groupProblem) = Arg(a, "group").Length > 0 ? ResolveGroup(Arg(a, "group"), ctx) : (null, null);
        if (groupProblem is not null) return AiCommandResult.Ask(groupProblem);
        // "cả nhóm" là mọi thành viên, dù model chỉ kể vài tên
        var everyone = Regex.IsMatch(Plain(LastLine(ctx.Text)), @"\b(ca nhom|moi nguoi|toan nhom)\b");
        if (group is null && ctx.Projects.Count == 1 && everyone) group = ctx.Projects[0];
        var (people, who) = ResolvePeople(Items(a, "members").Where(n => !Regex.IsMatch(Plain(n), @"\b(nhom|moi nguoi)\b")).ToList(), ctx);
        if (who is not null) return AiCommandResult.Ask(who);
        if (group is not null && (people.Count == 0 || everyone))
            people = group.Members.Where(m => m.Id != ctx.Me).Select(m => new PersonRef(m.Id.ToString(), m.Name)).ToList();

        var missing = new[] { date == "" ? "ngày" : null, start is null ? "giờ" : null }.Where(x => x is not null).ToList();
        return Do(new CreateEventCommand(title, date, start?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "", end?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "",
                Arg(a, "location") is { Length: > 0 } loc && Grounded(loc, ctx.Text) ? loc : "", people),
            missing.Count > 0 ? $"Bạn chọn {string.Join(" và ", missing)} trên thẻ giúp mình nhé." : null);
    }
}
