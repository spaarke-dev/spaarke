namespace Sprk.Bff.Api.Services.Jobs;

/// <summary>
/// <see cref="IProcessingLockStore"/> that is exclusive within this process only. Used when Redis is switched off (single-instance
/// development), as <c>ProcessLocalScheduledJobLease</c> is for the scheduler; never as a fallback for a Redis fault.
/// </summary>
public sealed class InProcessProcessingLockStore : IProcessingLockStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (string Value, DateTimeOffset ExpiresAt)> _locks = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;

    /// <param name="time">Clock for the expiry; the system clock when omitted.</param>
    public InProcessProcessingLockStore(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public Task<string?> ReadAsync(string key)
    {
        lock (_gate)
        {
            return Task.FromResult(Live(key));
        }
    }

    /// <inheritdoc />
    public Task<bool> TakeAsync(string key, string value, TimeSpan duration)
    {
        lock (_gate)
        {
            DropExpired();
            return Task.FromResult(_locks.TryAdd(key, (value, _time.GetUtcNow() + duration)));
        }
    }

    /// <inheritdoc />
    public Task<bool> ReplaceAsync(string key, string expected, string value, TimeSpan duration)
    {
        lock (_gate)
        {
            if (!string.Equals(Live(key), expected, StringComparison.Ordinal))
            {
                return Task.FromResult(false);
            }

            _locks[key] = (value, _time.GetUtcNow() + duration);
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<bool> RemoveAsync(string key, string expected)
    {
        lock (_gate)
        {
            return Task.FromResult(string.Equals(Live(key), expected, StringComparison.Ordinal) && _locks.Remove(key));
        }
    }

    private string? Live(string key) =>
        _locks.TryGetValue(key, out var entry) && entry.ExpiresAt > _time.GetUtcNow() ? entry.Value : null;

    /// <summary>Forgets every expired lock, so one that was never released does not stay in memory.</summary>
    private void DropExpired()
    {
        var now = _time.GetUtcNow();
        foreach (var key in _locks.Where(l => l.Value.ExpiresAt <= now).Select(l => l.Key).ToList())
        {
            _locks.Remove(key);
        }
    }
}
