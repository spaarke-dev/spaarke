namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// Runs one long await of a delivery (an AI call, a harness step, a persist) while the delivery's claim is refreshed every interval
/// (task 063b; design <c>notes/task-063-design.md</c> §1 "Fenced write"; review F1). Extracted from <c>IntakeRunJobHandler</c>'s
/// <c>WhileHeartbeatingAsync</c>, with the same rules:
/// <list type="bullet">
/// <item>A live holder's claim never reaches <see cref="DurableRunClaims.OwnerTakeoverAge"/>, so a redelivery of the same message takes the
/// run over only after the holder stopped heartbeating.</item>
/// <item>The heartbeat is stopped and awaited before the call returns, so a delivery never writes its run twice at once.</item>
/// <item>When a beat finds the claim taken over, the work's token is cancelled and the call ends as claim lost (the caller's
/// exception), whatever the work then does; a beat that fails for any other reason is retried at the next beat.</item>
/// </list>
/// The core logs nothing: the caller's callbacks write its own log lines (<see cref="DurableRunHeartbeatCallbacks"/>).
/// </summary>
public sealed class DurableRunHeartbeat
{
    private readonly TimeProvider _time;

    public DurableRunHeartbeat(TimeProvider time) => _time = time ?? throw new ArgumentNullException(nameof(time));

    /// <summary>
    /// Runs <paramref name="work"/> with a token that is cancelled by <paramref name="ct"/> or by a beat that found the claim taken
    /// over; <paramref name="refresh"/> runs every <paramref name="interval"/> meanwhile.
    /// </summary>
    /// <param name="interval">The beat (<see cref="DurableRunClaims.Heartbeat"/>).</param>
    /// <param name="refresh">One fenced claim refresh: false (or an exception <see cref="DurableRunHeartbeatCallbacks.IsClaimLost"/> accepts)
    /// when the claim was taken over.</param>
    /// <param name="work">The long await.</param>
    /// <param name="callbacks">The caller's claim-lost exception and log hooks.</param>
    /// <param name="ct">The delivery's token.</param>
    /// <exception cref="Exception">The exception <see cref="DurableRunHeartbeatCallbacks.ClaimLost"/> builds, when the claim was taken over.</exception>
    public async Task<T> WhileHeartbeatingAsync<T>(
        TimeSpan interval,
        Func<CancellationToken, Task<bool>> refresh,
        Func<CancellationToken, Task<T>> work,
        DurableRunHeartbeatCallbacks callbacks,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(callbacks);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);

        using var step = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var stop = new CancellationTokenSource();
        var beats = BeatAsync(interval, refresh, callbacks, step, stop.Token);

        // The step's token is cancelled by the caller's token or by a beat that found the claim taken over: the latter is "lost".
        bool Lost() => step.IsCancellationRequested && !ct.IsCancellationRequested;
        try
        {
            var result = await work(step.Token).ConfigureAwait(false);
            return Lost() ? throw callbacks.ClaimLost() : result;
        }
        catch (Exception ex) when (!callbacks.IsClaimLost(ex) && Lost())
        {
            throw callbacks.ClaimLost();
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await beats.ConfigureAwait(false);
        }
    }

    /// <summary><see cref="WhileHeartbeatingAsync{T}"/> for work with no result.</summary>
    public Task WhileHeartbeatingAsync(
        TimeSpan interval,
        Func<CancellationToken, Task<bool>> refresh,
        Func<CancellationToken, Task> work,
        DurableRunHeartbeatCallbacks callbacks,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        return WhileHeartbeatingAsync(interval, refresh, async t =>
        {
            await work(t).ConfigureAwait(false);
            return true;
        }, callbacks, ct);
    }

    private async Task BeatAsync(
        TimeSpan interval,
        Func<CancellationToken, Task<bool>> refresh,
        DurableRunHeartbeatCallbacks callbacks,
        CancellationTokenSource step,
        CancellationToken stop)
    {
        using var timer = new PeriodicTimer(interval, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
            {
                bool held;
                try
                {
                    held = await refresh(stop).ConfigureAwait(false);
                }
                catch (Exception ex) when (callbacks.IsClaimLost(ex))
                {
                    held = false;
                }
                catch (Exception ex) when (!stop.IsCancellationRequested)
                {
                    // Transient (Dataverse busy, throttled): the claim stays this delivery's; the next beat retries.
                    callbacks.OnBeatFailed?.Invoke(ex);
                    continue;
                }

                if (!held)
                {
                    callbacks.OnTakenOver?.Invoke();
                    await step.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            // Stopped: the step finished. A beat cut short by the stop writes nothing the next run write does not re-read.
        }
    }
}

/// <summary>The caller's side of a <see cref="DurableRunHeartbeat"/>: its claim-lost exception and its log lines.</summary>
/// <param name="ClaimLost">Builds the exception the call ends with when the claim was taken over (intake: <c>IntakeClaimLostException</c>).</param>
/// <param name="IsClaimLost">Whether an exception already is that claim-lost exception (rethrown as it is).</param>
/// <param name="OnTakenOver">Called once when a beat finds the claim taken over, before the work is cancelled.</param>
/// <param name="OnBeatFailed">Called when a beat fails for another reason (it is retried at the next beat).</param>
public sealed record DurableRunHeartbeatCallbacks(
    Func<Exception> ClaimLost,
    Func<Exception, bool> IsClaimLost,
    Action? OnTakenOver = null,
    Action<Exception>? OnBeatFailed = null);
