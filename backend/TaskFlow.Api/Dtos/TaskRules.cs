namespace TaskFlow.Api.Dtos;

/// <summary>Quy ước dùng chung cho công việc (trạng thái, độ ưu tiên, ngày giờ UTC).</summary>
public static class TaskRules
{
    public const string Todo = "todo";
    public const string Done = "done";

    public static readonly string[] Statuses = { "todo", "doing", "review", "done" };
    public static readonly string[] Priorities = { "high", "medium", "low" };

    /// <summary>Cột ngày trong DB là timestamptz nên Npgsql chỉ nhận DateTime kiểu UTC.</summary>
    public static DateTime? ToUtc(DateTime? d) => d switch
    {
        null => null,
        { Kind: DateTimeKind.Utc } v => v,
        { Kind: DateTimeKind.Local } v => v.ToUniversalTime(),
        var v => DateTime.SpecifyKind(v.Value, DateTimeKind.Utc)   // "2026-12-18" không có múi giờ → coi là UTC
    };
}
