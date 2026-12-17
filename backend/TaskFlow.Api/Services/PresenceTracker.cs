using System.Collections.Concurrent;

namespace TaskFlow.Api.Services;

public sealed class PresenceTracker
{
    private readonly ConcurrentDictionary<Guid, HashSet<string>> _online = new();

    public bool UserConnected(Guid userId, string connectionId)
    {
        var becameOnline = false;
        var set = _online.GetOrAdd(userId, _ => new HashSet<string>(StringComparer.Ordinal));
        lock (set)
        {
            if (set.Count == 0) becameOnline = true;
            set.Add(connectionId);
        }
        return becameOnline;
    }

    public bool UserDisconnected(Guid userId, string connectionId)
    {
        if (!_online.TryGetValue(userId, out var set)) return false;
        var wentOffline = false;
        lock (set)
        {
            set.Remove(connectionId);
            if (set.Count == 0)
            {
                _online.TryRemove(new KeyValuePair<Guid, HashSet<string>>(userId, set));
                wentOffline = true;
            }
        }
        return wentOffline;
    }

    public bool IsOnline(Guid userId) =>
        _online.TryGetValue(userId, out var set) && set.Count > 0;

    public Guid[] GetOnlineUserIds() =>
        _online.Where(kv => kv.Value.Count > 0).Select(kv => kv.Key).ToArray();
}
