using sales_portal.domain.Enums;
using sales_portal.domain.Interfaces;

namespace SalesPortal.Tests.TestSupport;

/// <summary>In-memory stand-in for EF InMemory tests. One counter and one freed list per (kind, year).</summary>
public sealed class InMemoryDocumentSequenceStore : IDocumentSequenceStore, IDocumentSequenceReleaser
{
    private readonly object _gate = new();
    private readonly Dictionary<(DocumentKind Kind, int Year), int> _counters = new();
    private readonly Dictionary<(DocumentKind Kind, int Year), SortedSet<int>> _freed = new();

    public Task<int> AllocateAsync(DocumentKind kind, int year, int? floor, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var key = (kind, year);
            EnsureSeed(key, floor);

            if (_freed.TryGetValue(key, out var freed) && freed.Count > 0)
            {
                var number = freed.Min;
                freed.Remove(number);
                return Task.FromResult(number);
            }

            _counters.TryGetValue(key, out var last);
            var next = last + 1;
            _counters[key] = next;
            return Task.FromResult(next);
        }
    }

    public Task<int> PeekAsync(DocumentKind kind, int year, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var key = (kind, year);
            if (_freed.TryGetValue(key, out var freed) && freed.Count > 0)
                return Task.FromResult(freed.Min);

            _counters.TryGetValue(key, out var last);
            return Task.FromResult(last + 1);
        }
    }

    public Task<bool> HasCounterAsync(DocumentKind kind, CancellationToken cancellationToken = default)
        => Task.FromResult(HasAny(kind));

    public Task SyncAsync(CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public void Release(DocumentKind kind, int year, int number)
    {
        lock (_gate)
        {
            var key = (kind, year);
            if (!_freed.TryGetValue(key, out var freed))
            {
                freed = new SortedSet<int>();
                _freed[key] = freed;
            }
            freed.Add(number);
        }
    }

    public Task ReleaseAsync(DocumentKind kind, int year, int number, CancellationToken cancellationToken = default)
    {
        Release(kind, year, number);
        return Task.CompletedTask;
    }

    public void Seed(DocumentKind kind, int year, int lastValue)
    {
        lock (_gate)
        {
            var key = (kind, year);
            if (!_counters.TryGetValue(key, out var current) || lastValue > current)
                _counters[key] = lastValue;
        }
    }

    public bool HasAny(DocumentKind kind)
    {
        lock (_gate)
        {
            return HasAnyLocked(kind);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _counters.Clear();
            _freed.Clear();
        }
    }

    private bool HasAnyLocked(DocumentKind kind)
        => _counters.Keys.Any(k => k.Kind == kind)
            || _freed.Any(kv => kv.Key.Kind == kind && kv.Value.Count > 0);

    private void EnsureSeed((DocumentKind Kind, int Year) key, int? floor)
    {
        if (floor.HasValue && floor.Value > 1 && !HasAnyLocked(key.Kind))
        {
            _counters[key] = floor.Value - 1;
            return;
        }

        if (!_counters.ContainsKey(key))
            _counters[key] = 0;
    }
}
