namespace Sprk.Bff.Api.Services.Jobs;

/// <summary>
/// Renews a processing lock while the work it guards runs (#4300). Dispose it BEFORE the lock is released: disposing stops the beats and waits
/// for one in flight, so no renewal comes after the release.
/// </summary>
/// <remarks>
/// <para><b>Why a job needs it.</b> A job's lock is held under the job's id, and the same job may take over a lock that is
/// <see cref="IdempotencyService.OwnerTakeoverAge"/> old, because that is how a redelivery gets past a dead attempt. A delivery that is refused
/// the lock comes back after <see cref="JobContract.RetryDelay"/>, which starts at the same one minute, so without renewals it would take the
/// lock of a first copy that is still working.</para>
/// <para><b>Known limits.</b> When no renewal lands for the takeover age (a store outage), a second copy of the job can still take the lock. The
/// work is not stopped for it, and neither copy can see the other: both hold the lock under the same job id. And the beats go on for as long as
/// the handler runs, so a handler that hangs keeps its lock.</para>
/// <para>§11: <i>Existing</i> - the heartbeat inside <c>DocumentContainerRelocator</c>'s lease, extracted here and still used by it;
/// <c>DurableRunHeartbeat</c> renews a claim on a Dataverse row. <i>Extension</i> - the lease is private to one document's relocation and stops
/// it when the lock is lost; <c>DurableRunHeartbeat</c> cancels the work for a lost claim, and is an AI-internal type that
/// <c>Services/Jobs/Insights</c> may not reference. <i>Cost of doing nothing</i> - two deliveries of one job index, profile, pre-fill or ingest
/// the same document at the same time.</para>
/// </remarks>
internal sealed class ProcessingLockHeartbeat : IAsyncDisposable
{
    /// <summary>How often a job renews its lock: a third of the takeover age, so one missed renewal leaves the lock too young to take over.</summary>
    internal static readonly TimeSpan JobRenewInterval = IdempotencyService.OwnerTakeoverAge / 3;

    private readonly CancellationTokenSource _stop;
    private readonly Task _beats;

    private ProcessingLockHeartbeat(TimeSpan interval, Func<Task<bool>> beat, TimeProvider time, CancellationToken ct)
    {
        _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _beats = BeatAsync(interval, beat, time, _stop.Token);
    }

    /// <summary>Calls <paramref name="beat"/> every <paramref name="interval"/> until it answers <see langword="false"/>, this is disposed, or
    /// <paramref name="ct"/> is cancelled. <paramref name="beat"/> must not throw.</summary>
    public static ProcessingLockHeartbeat Start(
        TimeSpan interval, Func<Task<bool>> beat, TimeProvider time, CancellationToken ct = default) => new(interval, beat, time, ct);

    /// <summary>
    /// Renews the lock a job holds on <paramref name="eventId"/> every <see cref="JobRenewInterval"/>. A renewal that fails is logged and tried
    /// again at the next beat; it never reaches the handler.
    /// </summary>
    /// <param name="locks">The service the lock was taken from.</param>
    /// <param name="eventId">The event the lock was taken for.</param>
    /// <param name="ownerId">The owner it was taken under.</param>
    /// <param name="lockDuration">How long the lock lasts from each renewal: the duration it was taken for.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The handler's logger.</param>
    /// <param name="ct">The job's token.</param>
    public static ProcessingLockHeartbeat StartForJob(
        IIdempotencyService locks,
        string eventId,
        string ownerId,
        TimeSpan lockDuration,
        TimeProvider time,
        ILogger logger,
        CancellationToken ct)
    {
        return Start(JobRenewInterval, RenewAsync, time, ct);

        async Task<bool> RenewAsync()
        {
            try
            {
                // Not with a token: a renewal that was sent is waited for, so it cannot land after the release.
                if (!await locks.RenewProcessingLockAsync(eventId, ownerId, lockDuration, CancellationToken.None).ConfigureAwait(false))
                {
                    logger.LogWarning(
                        "The processing lock for event {EventId} of job {OwnerId} was not renewed; the work goes on and the next beat tries again",
                        eventId, ownerId);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Renewing the processing lock for event {EventId} of job {OwnerId} failed; the work goes on and the next beat tries again",
                    eventId, ownerId);
            }

            return true;
        }
    }

    private static async Task BeatAsync(TimeSpan interval, Func<Task<bool>> beat, TimeProvider time, CancellationToken stop)
    {
        try
        {
            do
            {
                await Task.Delay(interval, time, stop).ConfigureAwait(false);
            }
            while (await beat().ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Stopped.
        }
    }

    /// <summary>Stops the beats and waits for one in flight. May be called more than once.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!_stop.IsCancellationRequested)
        {
            await _stop.CancelAsync().ConfigureAwait(false);
        }

        await _beats.ConfigureAwait(false);
        _stop.Dispose();
    }
}
