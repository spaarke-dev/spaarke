namespace Sprk.Bff.Api.Services.Jobs;

/// <summary>
/// Service for tracking processed events to ensure idempotency.
/// Implements ADR-004 requirement for event deduplication.
/// </summary>
public interface IIdempotencyService
{
    /// <summary>
    /// Checks if an event has already been processed.
    /// </summary>
    Task<bool> IsEventProcessedAsync(string eventId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks an event as processed.
    /// </summary>
    Task MarkEventAsProcessedAsync(string eventId, TimeSpan? expiration = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets a processed marker, so a later delivery of the same event is handled again. Answers <see langword="true"/> only when the marker was read
    /// back as gone; <see langword="false"/> when it could not be removed or read.
    /// </summary>
    /// <remarks>
    /// ebilling-r1 task 132: a job that wrote its at-most-once marker BEFORE a send forgets it when the send provably did not go out, so the retry sends.
    /// A default method that answers <see langword="false"/>: an implementer that cannot remove a marker leaves it, and the caller treats that as "not forgotten".
    /// </remarks>
    Task<bool> ClearEventProcessedAsync(string eventId, CancellationToken cancellationToken = default) => Task.FromResult(false);

    /// <summary>
    /// Attempts to acquire the processing lock for an event on behalf of <paramref name="ownerId"/>. The lock is held
    /// by its owner, so the same owner may take over a lock it took or renewed a minute or more ago: a redelivery
    /// carries the same job, and that is how it gets past a dead attempt. Returns false while a DIFFERENT owner holds
    /// the lock, or the same owner took or renewed it more recently (a duplicate delivery still running).
    /// </summary>
    /// <exception cref="ProcessingLockUnavailableException">The lock's store gave no answer (#4300, #984): the lock is neither taken nor known to
    /// be another's. The caller must not go on as if it held the lock, and must not drop the work as another's.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled before the lock was asked for.</exception>
    /// <remarks>
    /// Task 068 (#1086). A caller whose owner id is shared by several deliveries (a job id) and whose work can last a minute must renew the
    /// lock while it works (<see cref="ProcessingLockHeartbeat"/>, #4300); otherwise its own second delivery takes the lock while the first
    /// still runs. An owner id made for one call or delivery alone is never taken over.
    /// </remarks>
    Task<bool> TryAcquireProcessingLockAsync(
        string eventId,
        string ownerId,
        TimeSpan? lockDuration = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads whether a processing lock on <paramref name="eventId"/> is held, by any owner, WITHOUT taking, renewing or releasing it.
    /// <see langword="true"/> held; <see langword="false"/> not held; <see langword="null"/> when the store could not be read (never a guess).
    /// </summary>
    /// <remarks>
    /// ebilling-r1 task 196 (ISS-074, ontology-r1 point C). A default method that answers <see langword="null"/>: an implementer that cannot
    /// read a lock never claims to know. Component Justification (CLAUDE.md §11): (1) Existing — <see cref="TryAcquireProcessingLockAsync(string, string, TimeSpan?, CancellationToken)"/>
    /// answers "held" only by taking the lock; <see cref="RenewProcessingLockAsync"/> reads only its own owner's lock and rewrites it.
    /// (2) Extension — neither can be extended to a read: the acquire's contract is to take the lock. (3) Cost of doing nothing — <c>GET /api/finance/procedures/{id}</c> could tell the
    /// page whether drafting is running only by taking the version's drafting locks, which would make a concurrent <c>/draft</c> or publish
    /// refuse 409; and publish would have to take the pending key to look at it.
    /// </remarks>
    Task<bool?> IsProcessingLockHeldAsync(string eventId, CancellationToken cancellationToken = default) => Task.FromResult<bool?>(null);

    /// <summary>
    /// Extends the processing lock <paramref name="ownerId"/> holds on <paramref name="eventId"/> to
    /// <paramref name="lockDuration"/> from now (a heartbeat for work that can outlive one lock duration). Returns
    /// <see langword="true"/> only when the lock was read back as THIS owner's and extended; <see langword="false"/> when
    /// it is gone, another owner's, or could not be read or written — the caller must then treat the lock as
    /// LOST and stop before its next destructive step (fail closed).
    /// </summary>
    /// <remarks>
    /// unified-access-control-r2 task 166 (owner round 54 item 2): a document relocation replays a file's whole version
    /// history, so it can outlive a fixed lock. A default method that answers <see langword="false"/>: an implementer
    /// that cannot renew can never confirm a lock, so a caller that needs one stops rather than running unlocked.
    /// </remarks>
    Task<bool> RenewProcessingLockAsync(
        string eventId,
        string ownerId,
        TimeSpan lockDuration,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    /// <summary>
    /// Releases the processing lock on <paramref name="eventId"/> only while <paramref name="ownerId"/> still holds it. A
    /// holder that LOST its lock (it expired and another owner took it) must not remove the new owner's lock.
    /// </summary>
    /// <remarks>Task 166 (owner round 54 item 2).</remarks>
    Task ReleaseProcessingLockAsync(string eventId, string ownerId, CancellationToken cancellationToken = default);
}
