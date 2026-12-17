using System.Security.Cryptography;
using System.Text;

namespace EndPointBlank;

/// <summary>
/// The in-process cache of successful authorizations, capped at 1000 entries.
/// </summary>
/// <remarks>
/// <para>
/// Each entry records when it was written and its own expiry (from the <c>CacheTtl</c> then in effect).
/// Every read re-checks it against the <c>CacheTtl</c> configured now: lowering it shortens entries already
/// cached, raising it never extends one past the expiry it was written with.
/// </para>
/// <para>
/// A <c>CacheTtl</c> of 0 disables the cache. Whenever a read (<see cref="Retrieve"/>, <see cref="Exists"/>)
/// or a <see cref="Store"/> observes it disabled, the ENTIRE cache is cleared, and a store inserts nothing.
/// A disable followed by a re-enable with no cache call in between flushes nothing. The cache is per
/// process (per runtime): each worker process holds its own.
/// </para>
/// <para>Keys are hashed (SHA-256) so the caller's raw <c>Authorization</c> header is not held in memory.</para>
/// </remarks>
public sealed class AuthenticationCache
{
    internal const int MaxSize = 1000;

    private readonly Func<EndPointBlankOptions> _options;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _order = new();

    internal AuthenticationCache(Func<EndPointBlankOptions> options, TimeProvider time)
    {
        _options = options;
        _time = time;
    }

    /// <summary>The number of entries held (including ones no longer valid that nothing has read since).</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _cache.Count;
            }
        }
    }

    /// <summary>Stores <paramref name="value"/> under <paramref name="key"/> when non-null and the cache is enabled.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The cached value.</param>
    public void Store(string key, object? value)
    {
        if (value is null)
        {
            return;
        }

        lock (_lock)
        {
            if (CurrentTtlOrClear() is not { } ttl)
            {
                return;
            }

            var now = _time.GetUtcNow();
            foreach (var stale in _cache.Where(e => !IsValid(e.Value, now, ttl)).Select(e => e.Key).ToList())
            {
                RemoveLocked(stale);
            }

            var hashed = Hash(key);
            RemoveLocked(hashed);
            while (_cache.Count >= MaxSize && _order.First is { } oldest)
            {
                RemoveLocked(oldest.Value);
            }

            _cache[hashed] = new Entry(value, now, now.AddSeconds(ttl), _order.AddLast(hashed));
        }
    }

    /// <summary>The value cached under <paramref name="key"/> if still valid, else <c>null</c> (and an invalid entry is deleted).</summary>
    /// <param name="key">The key.</param>
    /// <returns>The value, or <c>null</c>.</returns>
    public object? Retrieve(string key)
    {
        lock (_lock)
        {
            if (CurrentTtlOrClear() is not { } ttl)
            {
                return null;
            }

            var hashed = Hash(key);
            if (!_cache.TryGetValue(hashed, out var entry))
            {
                return null;
            }

            if (IsValid(entry, _time.GetUtcNow(), ttl))
            {
                return entry.Value;
            }

            RemoveLocked(hashed);
            return null;
        }
    }

    /// <summary>Whether a valid entry exists for <paramref name="key"/>; observes a disabled cache like <see cref="Retrieve"/>.</summary>
    /// <param name="key">The key.</param>
    /// <returns><c>true</c> when one does.</returns>
    public bool Exists(string key) => Retrieve(key) is not null;

    /// <summary>Removes the entry for <paramref name="key"/>.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The removed value, or <c>null</c>.</returns>
    public object? Remove(string key)
    {
        lock (_lock)
        {
            var hashed = Hash(key);
            if (!_cache.TryGetValue(hashed, out var entry))
            {
                return null;
            }

            RemoveLocked(hashed);
            return entry.Value;
        }
    }

    /// <summary>Clears every entry.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _cache.Clear();
            _order.Clear();
        }
    }

    private int? CurrentTtlOrClear()
    {
        var ttl = _options().CacheTtl;
        if (ttl <= 0)
        {
            _cache.Clear();
            _order.Clear();
            return null;
        }

        return ttl;
    }

    private static bool IsValid(Entry entry, DateTimeOffset now, int ttl) =>
        now < entry.ExpiresAt && now - entry.WrittenAt < TimeSpan.FromSeconds(ttl);

    private void RemoveLocked(string hashed)
    {
        // The entry holds its own node in the insertion order, so removal is O(1), not a list scan.
        if (_cache.Remove(hashed, out var entry))
        {
            _order.Remove(entry.Node);
        }
    }

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private sealed record Entry(object Value, DateTimeOffset WrittenAt, DateTimeOffset ExpiresAt, LinkedListNode<string> Node);
}
