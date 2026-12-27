using System.Collections.Concurrent;
using Microsoft.AspNetCore.Mvc;

namespace TaskFlow.Api.Services;

/// <summary>
/// Giữ lượt gọi AI: cả máy chủ dùng chung một API key nên một người hỏi dồn sẽ làm cả nhóm hết lượt.
/// Đếm số lần hỏi trong một phút của từng người, và nhớ model nào đang hết lượt hoặc đang chậm để khỏi gọi vô ích.
/// Chỉ nằm trong bộ nhớ: khởi động lại máy chủ là đếm lại từ đầu.
/// </summary>
public sealed class AiLimits
{
    private readonly Dictionary<string, Queue<DateTime>> _asks = [];
    private readonly ConcurrentDictionary<string, (DateTime Until, AiException Error)> _outOfQuota = new();
    private readonly ConcurrentDictionary<string, DateTime> _slow = new();

    /// <summary>Ghi nhận một lần hỏi. Trả về số giây phải chờ nếu người này đã hỏi đủ số lần trong phút, 0 nếu được hỏi.</summary>
    public int Ask(string user, int perMinute, DateTime now)
    {
        if (perMinute <= 0) return 0;
        lock (_asks)
        {
            // Dọn người đã lâu không hỏi để bộ nhớ không phình ra
            if (_asks.Count > 1000)
                foreach (var old in _asks.Where(a => a.Value.Count == 0 || now - a.Value.Last() > TimeSpan.FromMinutes(1)).Select(a => a.Key).ToList())
                    _asks.Remove(old);
            if (!_asks.TryGetValue(user, out var times)) _asks[user] = times = new();
            while (times.Count > 0 && now - times.Peek() >= TimeSpan.FromMinutes(1)) times.Dequeue();
            if (times.Count >= perMinute) return Math.Max(1, (int)Math.Ceiling(60 - (now - times.Peek()).TotalSeconds));
            times.Enqueue(now);
            return 0;
        }
    }

    public void OutOfQuota(string model, AiException error, DateTime now) =>
        _outOfQuota[model] = (now.AddSeconds(error.RetryAfter ?? 30), error);

    /// <summary>Model đang hết lượt: lỗi kèm số giây còn phải chờ; null nếu gọi được.</summary>
    public AiException? QuotaError(string model, DateTime now) =>
        _outOfQuota.TryGetValue(model, out var b) && b.Until > now
            ? AiException.OutOfQuota((int)Math.Ceiling((b.Until - now).TotalSeconds), b.Error.Daily)
            : null;

    /// <summary>Model vừa quá tải hoặc quá chậm: trong một phút tới thử model kia trước.</summary>
    public void Slow(string model, DateTime now) => _slow[model] = now.AddMinutes(1);
    public bool IsSlow(string model, DateTime now) => _slow.TryGetValue(model, out var until) && until > now;
}

public static class AiErrors
{
    /// <summary>Lỗi AI thành phản hồi HTTP: mã lỗi, câu báo cho người dùng và số giây nên chờ (nếu biết).</summary>
    public static ObjectResult ToResult(this AiException ex) =>
        new(new { error = ex.Message, message = ex.Message, retryAfter = ex.RetryAfter }) { StatusCode = ex.StatusCode };
}
