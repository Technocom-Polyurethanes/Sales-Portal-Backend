using System.Collections.Concurrent;

namespace sales_portal.core.Chat;

/// <summary>
/// In-memory presence. It assumes a single API instance; a scaled-out deployment would need a
/// shared backplane. Nothing is persisted: there is no last seen by design.
/// </summary>
public sealed class ChatPresenceTracker : IChatPresenceTracker, IDisposable
{
    public static readonly TimeSpan DefaultGracePeriod = TimeSpan.FromSeconds(15);

    private readonly TimeSpan _grace;
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
    private readonly object _gate = new();

    public ChatPresenceTracker() : this(DefaultGracePeriod)
    {
    }

    /// <summary><paramref name="grace"/> is exposed so tests can use a short period.</summary>
    public ChatPresenceTracker(TimeSpan grace)
    {
        _grace = grace;
    }

    private sealed class Entry
    {
        public int Count;

        /// <summary>The presence everyone else sees; stays true during the offline grace period.</summary>
        public bool Online;

        public CancellationTokenSource? Grace;
    }

    public event Action<Guid, bool>? PresenceChanged;

    public bool IsOnline(Guid userId) =>
        _entries.TryGetValue(userId, out var entry) && Volatile.Read(ref entry.Online);

    public IReadOnlyCollection<Guid> OnlineUserIds =>
        _entries.Where(pair => Volatile.Read(ref pair.Value.Online))
            .Select(pair => pair.Key)
            .ToArray();

    public int ConnectionCount =>
        _entries.Sum(pair => Volatile.Read(ref pair.Value.Count));

    public void Connected(Guid userId)
    {
        var becameOnline = false;
        lock (_gate)
        {
            var entry = _entries.GetOrAdd(userId, _ => new Entry());
            entry.Grace?.Cancel();
            entry.Grace?.Dispose();
            entry.Grace = null;
            entry.Count++;
            if (!entry.Online)
            {
                entry.Online = true;
                becameOnline = true;
            }
        }

        if (becameOnline) PresenceChanged?.Invoke(userId, true);
    }

    public void Disconnected(Guid userId)
    {
        CancellationTokenSource? grace = null;
        lock (_gate)
        {
            if (!_entries.TryGetValue(userId, out var entry) || entry.Count == 0) return;
            entry.Count--;
            if (entry.Count > 0) return;

            grace = new CancellationTokenSource();
            entry.Grace = grace;
        }

        _ = ExpireAsync(userId, grace.Token);
    }

    private async Task ExpireAsync(Guid userId, CancellationToken token)
    {
        try
        {
            await Task.Delay(_grace, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var wentOffline = false;
        lock (_gate)
        {
            if (!_entries.TryGetValue(userId, out var entry) || entry.Count > 0) return;
            entry.Online = false;
            entry.Grace?.Dispose();
            entry.Grace = null;
            _entries.TryRemove(userId, out _);
            wentOffline = true;

            // Inside the lock: a reconnect cannot announce "online" before this "offline".
            if (wentOffline) PresenceChanged?.Invoke(userId, false);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var entry in _entries.Values)
            {
                entry.Grace?.Cancel();
                entry.Grace?.Dispose();
            }

            _entries.Clear();
        }
    }
}
