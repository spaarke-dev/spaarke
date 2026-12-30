using System.Text;
using Microsoft.Extensions.Caching.Distributed;

namespace Sprk.Bff.Api.Services.Jobs;

/// <summary>
/// Distributed cache-based idempotency service.
/// Ensures events are processed exactly once, satisfying ADR-004 requirements.
/// </summary>
/// <remarks>
/// The processed marker lives in the shared cache and its read fails open: a fault answers "not processed". The processing lock lives in
/// <see cref="IProcessingLockStore"/> and never fails open: a take is one atomic store operation, and a fault is a
/// <see cref="ProcessingLockUnavailableException"/> (issues #4300, #984).
/// </remarks>
public class IdempotencyService : IIdempotencyService
{
    private readonly IDistributedCache _cache;
    private readonly IProcessingLockStore _locks;
    private readonly ILogger<IdempotencyService> _logger;
    private readonly TimeProvider _time;
    private static readonly TimeSpan DefaultExpiration = TimeSpan.FromHours(24);
    private static readonly TimeSpan DefaultLockDuration = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How old a lock under the SAME owner must be before that owner may take it over (task 068, #1086). The age is counted from the last
    /// take or renewal and says nothing about whether the first holder still runs: a second delivery of the same job that was refused comes
    /// back after <see cref="JobContract.RetryDelay"/>, which starts at one minute too. So an owner that two deliveries share (a job id) must
    /// renew its lock while it works, or finish well within this age (#4300: <see cref="ProcessingLockHeartbeat"/>); then only a dead
    /// attempt's lock gets this old.
    /// </summary>
    internal static readonly TimeSpan OwnerTakeoverAge = TimeSpan.FromMinutes(1);

    /// <summary>How long the one try to take back a lock whose take faulted may last.</summary>
    internal static readonly TimeSpan FaultedTakeCleanupTimeout = TimeSpan.FromSeconds(2);

    /// <summary>How often an operation that compares the lock's value is repeated because the value changed in between. The only writers of an
    /// owner's own lock are that owner's renewals, so a few tries are enough.</summary>
    private const int MaxCompareAttempts = 5;

    /// <param name="cache">The shared cache (Redis in every non-test host): the processed markers.</param>
    /// <param name="locks">The store of the processing locks. Required: a default would be a lock no other instance sees.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="time">Clock for the owner takeover age. Optional so existing constructions keep compiling; DI
    /// supplies the registered <see cref="TimeProvider"/>.</param>
    public IdempotencyService(
        IDistributedCache cache, IProcessingLockStore locks, ILogger<IdempotencyService> logger, TimeProvider? time = null)
    {
        _cache = cache;
        _locks = locks ?? throw new ArgumentNullException(nameof(locks));
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public async Task<bool> IsEventProcessedAsync(string eventId, CancellationToken cancellationToken = default)
    {
        try
        {
            var key = GetProcessedKey(eventId);
            // SYSTEM-LEVEL EXCEPTION (NFR-08): idempotency event IDs are cross-tenant system identifiers (Service Bus message IDs); tenant-scoping would break the exactly-once invariant.
            var value = await _cache.GetAsync(key, cancellationToken);
            var processed = value != null;

            if (processed)
            {
                _logger.LogInformation("Event {EventId} has already been processed (idempotency check)", eventId);
            }

            return processed;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check if event {EventId} was processed", eventId);
            // On cache failure, allow processing to proceed (fail open)
            return false;
        }
    }

    public async Task MarkEventAsProcessedAsync(string eventId, TimeSpan? expiration = null, CancellationToken cancellationToken = default)
    {
        try
        {
            var key = GetProcessedKey(eventId);
            var options = new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = expiration ?? DefaultExpiration
            };

            // SYSTEM-LEVEL EXCEPTION (NFR-08): idempotency event IDs are cross-tenant system identifiers (Service Bus message IDs); tenant-scoping would break the exactly-once invariant.
            await _cache.SetAsync(key, Encoding.UTF8.GetBytes("processed"), options, cancellationToken);
            _logger.LogDebug("Marked event {EventId} as processed", eventId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to mark event {EventId} as processed", eventId);
            // Don't throw - this is not critical for operation
        }
    }

    public async Task<bool> ClearEventProcessedAsync(string eventId, CancellationToken cancellationToken = default)
    {
        try
        {
            var key = GetProcessedKey(eventId);
            await _cache.RemoveAsync(key, cancellationToken);
            return await _cache.GetAsync(key, cancellationToken) is null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to clear the processed marker of event {EventId}", eventId);
            return false;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>The take is one atomic store operation, so of two callers at the same moment exactly one gets the lock (#4300). The lock's value is
    /// the owner, when it took the lock, and a token of this call. A lock the same owner left behind (a crash) is taken over once it is at
    /// least <see cref="OwnerTakeoverAge"/> old, instead of being reported as another instance's; a younger one may be a duplicate delivery
    /// still running, and is refused (task 068, #1086). The takeover replaces exactly the value that was read.</para>
    /// <para>A take that faulted may have landed. One short try then removes exactly the value this call wrote, so a redelivery does not find
    /// this call's own lock.</para>
    /// </remarks>
    public async Task<bool> TryAcquireProcessingLockAsync(
        string eventId,
        string ownerId,
        TimeSpan? lockDuration = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        cancellationToken.ThrowIfCancellationRequested();

        // SYSTEM-LEVEL EXCEPTION (NFR-08): job-processing lock key is system-level (Service Bus message ID); cross-instance lock semantics must be tenant-agnostic.
        var key = GetLockKey(eventId);
        var value = NewLockValue(ownerId);
        var duration = lockDuration ?? DefaultLockDuration;

        try
        {
            if (await _locks.TakeAsync(key, value, duration))
            {
                _logger.LogDebug("Acquired processing lock for event {EventId}", eventId);
                return true;
            }

            // The store said the lock is held. When it then cannot say by whom, "held" stays the answer: never an exception, which would let a
            // caller that goes on without the lock run beside its holder.
            var (read, existingValue) = await TryReadAsync(eventId, key);
            if (read && existingValue is null)
            {
                // It expired or was released between the two calls: free, so ask once more.
                if (await _locks.TakeAsync(key, value, duration))
                {
                    _logger.LogDebug("Acquired processing lock for event {EventId}", eventId);
                    return true;
                }
            }
            else if (existingValue is not null && IsStaleLockOf(existingValue, ownerId, _time.GetUtcNow())
                && await _locks.ReplaceAsync(key, existingValue, value, duration))
            {
                _logger.LogWarning(
                    "Event {EventId}: took over a processing lock left by an earlier attempt of the same job {OwnerId}",
                    eventId, ownerId);
                return true;
            }

            _logger.LogWarning("Event {EventId} is already being processed by another instance", eventId);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to acquire processing lock for event {EventId}", eventId);
            await RemoveFaultedTakeAsync(eventId, key, value);
            throw;
        }
    }

    private async Task<(bool Read, string? Value)> TryReadAsync(string eventId, string key)
    {
        try
        {
            return (true, await _locks.ReadAsync(key));
        }
        catch (ProcessingLockUnavailableException ex)
        {
            _logger.LogWarning(ex, "Event {EventId}: the processing lock is held, but its holder could not be read", eventId);
            return (false, null);
        }
    }

    /// <summary>One short try to remove exactly <paramref name="value"/>. Never throws: when it fails too, the lock expires, and its owner may
    /// take it over after <see cref="OwnerTakeoverAge"/>.</summary>
    private async Task RemoveFaultedTakeAsync(string eventId, string key, string value)
    {
        try
        {
            var removal = _locks.RemoveAsync(key, value);
            // A removal that faults after the wait gave up is observed here, not as an unobserved task exception.
            _ = removal.ContinueWith(
                static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            if (await removal.WaitAsync(FaultedTakeCleanupTimeout))
            {
                _logger.LogWarning("Event {EventId}: the faulted take of the processing lock had landed and was taken back", eventId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Event {EventId}: could not check whether the faulted take of the processing lock landed", eventId);
        }
    }

    /// <inheritdoc />
    /// <remarks>One read of the lock's key; nothing is written. A fault answers <see langword="null"/> (fail closed: the caller decides).</remarks>
    public async Task<bool?> IsProcessingLockHeldAsync(string eventId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // SYSTEM-LEVEL EXCEPTION (NFR-08): job-processing lock key is system-level; the read mirrors the acquire path.
            return await _locks.ReadAsync(GetLockKey(eventId)) is not null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read the processing lock for event {EventId}", eventId);
            return null;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Reads the lock and replaces exactly the value it read (with a fresh timestamp and <paramref name="lockDuration"/>), only when it is this
    /// owner's. When the value changed in between, it is read again: another renewal of the same owner may have written it (a heartbeat beside a
    /// checkpoint), and then the lock is still this owner's. A fault answers <see langword="false"/> (task 166, owner round 54 item 2).
    /// </remarks>
    public async Task<bool> RenewProcessingLockAsync(
        string eventId,
        string ownerId,
        TimeSpan lockDuration,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // SYSTEM-LEVEL EXCEPTION (NFR-08): job-processing lock key is system-level; renewal mirrors the acquire path.
            var key = GetLockKey(eventId);
            for (var attempt = 0; attempt < MaxCompareAttempts; attempt++)
            {
                var existingValue = await _locks.ReadAsync(key);
                if (existingValue is null || !IsLockOf(existingValue, ownerId))
                {
                    break;
                }

                if (await _locks.ReplaceAsync(key, existingValue, NewLockValue(ownerId), lockDuration))
                {
                    _logger.LogDebug("Renewed processing lock for event {EventId}", eventId);
                    return true;
                }
            }

            _logger.LogWarning("Processing lock for event {EventId} is no longer held by {OwnerId}", eventId, ownerId);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to renew processing lock for event {EventId}; it is treated as lost", eventId);
            return false;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// The release never honours <paramref name="cancellationToken"/>. Handlers release in a <c>finally</c> with the job's token, which a
    /// graceful stop has already cancelled; a release that honoured it left the lock behind, and the job's redelivery was dropped (task 068,
    /// #1086). A release must always be attempted. It removes exactly the value it read, and reads again when a renewal of the same owner
    /// changed it in between.
    /// </remarks>
    public async Task ReleaseProcessingLockAsync(string eventId, string ownerId, CancellationToken cancellationToken = default)
    {
        try
        {
            // SYSTEM-LEVEL EXCEPTION (NFR-08): job-processing lock key is system-level; release path mirrors acquire path.
            var key = GetLockKey(eventId);
            for (var attempt = 0; attempt < MaxCompareAttempts; attempt++)
            {
                var existingValue = await _locks.ReadAsync(key);
                if (existingValue is null || !IsLockOf(existingValue, ownerId))
                {
                    break;
                }

                if (await _locks.RemoveAsync(key, existingValue))
                {
                    _logger.LogDebug("Released processing lock for event {EventId} held by {OwnerId}", eventId, ownerId);
                    return;
                }
            }

            _logger.LogWarning(
                "Processing lock for event {EventId} is not held by {OwnerId}; it is left to its holder", eventId, ownerId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to release processing lock for event {EventId}", eventId);
            // Don't throw - lock will expire automatically
        }
    }

    /// <summary>The value of a new take or renewal: <c>{owner}|{unix ms}|{token}</c>. The token makes it this write's alone, so a compare can
    /// never mistake another write of the same owner in the same millisecond for it.</summary>
    private string NewLockValue(string ownerId) => $"{ownerId}|{_time.GetUtcNow().ToUnixTimeMilliseconds()}|{Guid.NewGuid():N}";

    /// <summary>The owner and the time of <paramref name="lockValue"/>; false for a value this class did not write.</summary>
    private static bool TryParseLock(string lockValue, out string ownerId, out long takenMs)
    {
        ownerId = string.Empty;
        takenMs = 0;
        var token = lockValue.LastIndexOf('|');
        var time = token > 0 ? lockValue.LastIndexOf('|', token - 1) : -1;
        if (time <= 0 || !long.TryParse(lockValue.AsSpan(time + 1, token - time - 1), out takenMs))
        {
            return false;
        }

        ownerId = lockValue[..time];
        return true;
    }

    /// <summary>True when <paramref name="lockValue"/> was written by <paramref name="ownerId"/>.</summary>
    private static bool IsLockOf(string lockValue, string ownerId) =>
        TryParseLock(lockValue, out var owner, out _) && string.Equals(owner, ownerId, StringComparison.Ordinal);

    /// <summary>
    /// True when <paramref name="lockValue"/> was written by <paramref name="ownerId"/> at least <see cref="OwnerTakeoverAge"/> ago. Another
    /// owner's value, or an unreadable one, is never stale to this owner.
    /// </summary>
    private static bool IsStaleLockOf(string lockValue, string ownerId, DateTimeOffset now) =>
        TryParseLock(lockValue, out var owner, out var takenMs)
        && string.Equals(owner, ownerId, StringComparison.Ordinal)
        && now - DateTimeOffset.FromUnixTimeMilliseconds(takenMs) >= OwnerTakeoverAge;

    private static string GetProcessedKey(string eventId) => $"idempotency:processed:{eventId}";

    /// <summary>Not <c>idempotency:lock:</c>, which earlier builds wrote through the cache as a Redis hash: a string command on it is a type error.</summary>
    private static string GetLockKey(string eventId) => $"idempotency:processing-lock:{eventId}";
}
