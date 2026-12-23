using System.Text.Json;

namespace TaskFlow.Api.Services;

/// <param name="AutoAnalyze">AI tự phân tích việc của nhóm lúc rảnh (có thể điền giờ ước lượng còn trống).</param>
/// <param name="DeadlineDigest">Bot đăng tin nhắc hạn mỗi sáng vào kênh đã bật AI.</param>
public record AiGroupSetting(bool AutoAnalyze = false, bool DeadlineDigest = false);

/// <summary>
/// Phần AI chạy nền của từng nhóm, mặc định TẮT: nhóm nào muốn thì tự bật ở Cài đặt nhóm → Kênh &amp; tích hợp AI.
/// Lưu trong một file trên máy chủ chạy AI (App_Data/ai-groups.json), không đổi cấu trúc database chung.
/// </summary>
public sealed class AiGroupSettings
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<int, AiGroupSetting> _all;

    public AiGroupSettings(IHostEnvironment env, ILogger<AiGroupSettings> log)
        : this(Path.Combine(env.ContentRootPath, "App_Data", "ai-groups.json"), log) { }

    public AiGroupSettings(string path, ILogger? log = null)
    {
        _path = path;
        _all = [];
        if (!File.Exists(path)) return;
        try
        {
            _all = JsonSerializer.Deserialize<Dictionary<int, AiGroupSetting>>(File.ReadAllText(path), Json) ?? [];
        }
        catch (JsonException ex)
        {
            // File hỏng: coi như chưa nhóm nào bật (an toàn hơn là chạy cho mọi nhóm), giữ lại bản hỏng để xem
            log?.LogWarning(ex, "Không đọc được {Path}, coi như chưa nhóm nào bật AI chạy nền", path);
            File.Copy(path, path + ".bad", overwrite: true);
        }
    }

    public AiGroupSetting Get(int projectId)
    {
        lock (_gate) return _all.GetValueOrDefault(projectId) ?? new AiGroupSetting();
    }

    public void Set(int projectId, AiGroupSetting value)
    {
        lock (_gate)
        {
            var next = new Dictionary<int, AiGroupSetting>(_all) { [projectId] = value };
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(next, Json));
            File.Move(tmp, _path, overwrite: true);
            _all = next;   // chỉ đổi trong bộ nhớ khi đã ghi xong
        }
    }

    public int[] AutoAnalyzeProjects() => Where(s => s.AutoAnalyze);
    public int[] DigestProjects() => Where(s => s.DeadlineDigest);

    private int[] Where(Func<AiGroupSetting, bool> on)
    {
        lock (_gate) return _all.Where(kv => on(kv.Value)).Select(kv => kv.Key).ToArray();
    }
}
