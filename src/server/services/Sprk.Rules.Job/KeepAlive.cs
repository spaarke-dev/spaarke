namespace Sprk.Rules.Job;

/// <summary>
/// Keeps one hold (the message lock, or the run's lease) alive while work runs, and cancels the work before the hold can lapse. Without that, a run that
/// lost its lock would go on beside the execution that took over.
/// </summary>
internal sealed record KeepAlive(TimeSpan Interval, TimeSpan CallTimeout, TimeSpan Limit)
{
    /// <summary>For a 60-second lease: the work is cancelled at most 55 seconds after the last good renewal.</summary>
    public static readonly KeepAlive Lease = new(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(55));

    /// <summary>For the 5-minute message lock (<c>rules-job.bicep</c>). Separate, so a short Service Bus fault does not stop a long run.</summary>
    public static readonly KeepAlive MessageLock = new(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(285));

    public async Task RunAsync(Func<CancellationToken, Task> renew, Func<CancellationToken, Task> work, TimeProvider time, CancellationToken ct)
    {
        using var stopWork = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var stopRenewing = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var renewing = RenewUntilStoppedAsync(renew, stopWork, time, stopRenewing.Token);
        try
        {
            await work(stopWork.Token).ConfigureAwait(false);
        }
        finally
        {
            await stopRenewing.CancelAsync().ConfigureAwait(false);
            await renewing.ConfigureAwait(false);
        }
    }

    private async Task RenewUntilStoppedAsync(Func<CancellationToken, Task> renew, CancellationTokenSource stopWork, TimeProvider time, CancellationToken stop)
    {
        var lastGood = time.GetTimestamp();
        while (true)
        {
            try
            {
                await Task.Delay(Interval, time, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            var startedAt = time.GetTimestamp();
            try
            {
                using var timeout = new CancellationTokenSource(CallTimeout, time);
                using var call = CancellationTokenSource.CreateLinkedTokenSource(stop, timeout.Token);

                // WaitAsync, because the Service Bus lock renewal ignores the token while a try is running.
                await renew(call.Token).WaitAsync(call.Token).ConfigureAwait(false);
                lastGood = startedAt;
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                JsonLog.Write("warning", "RenewFailed", JsonLog.Describe(ex));

                // Stop now if one more try could end after the limit.
                if (time.GetElapsedTime(lastGood) + Interval + CallTimeout > Limit)
                {
                    await stopWork.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
    }
}
