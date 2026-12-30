using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// One delivery of a run's job (task 063d; design <c>notes/task-063-design.md</c> §1 and §2.1): what happens before and after the run's own
/// steps, extracted from <c>IntakeRunJobHandler.ProcessAsync</c> with the same rules, in the same order:
/// <list type="number">
/// <item><b>Re-read.</b> A run that no longer exists is done, not failed. A row that is not this job's run is refused without a write.</item>
/// <item><b>Terminal first.</b> A terminal status is written last, so it means the run is finished: nothing to do.</item>
/// <item><b>The atomic claim</b>, with one re-read and at most one retry after a refusal on the row version alone (#3688). A delivery that
/// does not get it writes nothing (<see cref="DurableRunDeliverySteps{TRun,TState}.Busy"/>).</item>
/// <item><b>The steps.</b> A claim lost during them ends the delivery as busy. Any other fault is a failure that is tried again; on the
/// final delivery of a claimed run it is a hold, and when the hold cannot be written the job is dead-lettered. Never terminal.</item>
/// <item><b>The release</b> of the claim, whatever the outcome, unless another delivery took it over.</item>
/// </list>
/// The core logs nothing and builds no outcome: the caller's steps do (<see cref="DurableRunDeliverySteps{TRun,TState}"/>).
/// </summary>
public static class DurableRunDelivery
{
    /// <summary>Why a delivery did not get the claim: fixed phrases, never content.</summary>
    public static class NotClaimed
    {
        public const string LiveClaim = "a live claim holds it";
        public const string NoRowVersion = "no row version was read";
        public const string Changed = "the row changed since it was read";
        public const string LiveClaimOnReread = "a live claim holds it (seen on the re-read)";
        public const string ChangedOnReread = "the row changed again on the re-read";
        public const string TakenOver = "the claim was taken over during the run";
    }

    /// <summary>
    /// Claims <paramref name="run"/>; after a refusal, one re-read and at most one retry against the fresh row, never a loop (#3688: the
    /// usual writer in between is the job's own sender).
    /// </summary>
    /// <param name="run">The run as read.</param>
    /// <param name="tryClaim">The conditional claim write: null when it was refused.</param>
    /// <param name="mayReread">Whether a refusal of the first claim is worth the re-read.</param>
    /// <param name="reread">Reads the run again: null when it no longer exists.</param>
    /// <param name="stillEligible">Whether the fresh row may still be claimed; called once.</param>
    public static async Task<DurableRunClaimResult<TRun, TState>> ClaimWithOneRetryAsync<TRun, TState>(
        TRun run,
        Func<TRun, Task<TState?>> tryClaim,
        bool mayReread,
        Func<Task<TRun?>> reread,
        Func<TRun, bool> stillEligible)
        where TRun : class
        where TState : class
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(tryClaim);
        ArgumentNullException.ThrowIfNull(reread);
        ArgumentNullException.ThrowIfNull(stillEligible);

        var state = await tryClaim(run).ConfigureAwait(false);
        if (state is not null || !mayReread)
        {
            return new(state, Reread: false, Fresh: null);
        }

        var fresh = await reread().ConfigureAwait(false);
        if (fresh is not null && stillEligible(fresh))
        {
            state = await tryClaim(fresh).ConfigureAwait(false);
        }

        return new(state, Reread: true, fresh);
    }

    /// <summary>Runs one delivery (the class remarks give the order).</summary>
    /// <param name="steps">The caller's reads, writes, log lines and outcomes.</param>
    /// <param name="isFinalDelivery">The job is not delivered again after this one.</param>
    /// <param name="ct">The delivery's token: its cancellation is rethrown, never turned into an outcome.</param>
    public static async Task<JobOutcome> ProcessAsync<TRun, TState>(
        DurableRunDeliverySteps<TRun, TState> steps, bool isFinalDelivery, CancellationToken ct)
        where TRun : class
        where TState : class
    {
        ArgumentNullException.ThrowIfNull(steps);
        var claimed = false;
        try
        {
            var run = await steps.Read(ct).ConfigureAwait(false);
            if (run is null)
            {
                return steps.Gone();
            }

            if (steps.RefuseRow(run) is { } refused)
            {
                return refused;
            }

            if (steps.IsTerminal(run))
            {
                return steps.AlreadyTerminal(run);
            }

            // Decided before the claim: the claim write may stamp this delivery's claim on the run it was given.
            var claimedByAnother = steps.IsClaimedByAnother(run);
            var hasRowVersion = steps.HasRowVersion(run);
            var freshIsTerminal = false;
            var freshClaimedByAnother = false;
            var claim = await ClaimWithOneRetryAsync(
                run,
                r => steps.TryClaim(r, ct),
                mayReread: hasRowVersion && !claimedByAnother,
                () => steps.Read(ct),
                fresh => !(freshIsTerminal = steps.IsTerminal(fresh)) && !(freshClaimedByAnother = steps.IsClaimedByAnother(fresh))).ConfigureAwait(false);

            if (claim.State is not { } state)
            {
                if (!claim.Reread)
                {
                    return steps.Busy(claimedByAnother ? NotClaimed.LiveClaim : hasRowVersion ? NotClaimed.Changed : NotClaimed.NoRowVersion);
                }

                return claim.Fresh is not { } fresh ? steps.Gone()
                    : freshIsTerminal ? steps.AlreadyTerminal(fresh)
                    : steps.Busy(freshClaimedByAnother ? NotClaimed.LiveClaimOnReread : NotClaimed.ChangedOnReread);
            }

            if (claim.Reread)
            {
                steps.ClaimedOnReread();
            }

            claimed = true;
            return await steps.Run(state, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (steps.IsClaimLost(ex))
        {
            // Another delivery took the run over: write nothing more.
            claimed = false;
            return steps.Busy(NotClaimed.TakenOver);
        }
        catch (Exception ex)
        {
            var code = steps.FaultCode(ex);
            if (!claimed || !isFinalDelivery)
            {
                return steps.TryAgain(code);
            }

            try
            {
                return await steps.Hold(code, ct).ConfigureAwait(false);
            }
            catch (Exception writeFault) when (writeFault is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return steps.HoldNotWritten(writeFault);
            }
        }
        finally
        {
            if (claimed)
            {
                try
                {
                    // A no-op when the delivery's last write already released it.
                    await steps.Release().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    steps.ReleaseFailed(ex);
                }
            }
        }
    }
}

/// <summary>How <see cref="DurableRunDelivery.ClaimWithOneRetryAsync"/> ended.</summary>
/// <param name="State">The claimed run's state; null when the run was not claimed.</param>
/// <param name="Reread">The first claim was refused and the run was read again.</param>
/// <param name="Fresh">The run as read again; null when it was not, or no longer exists.</param>
public readonly record struct DurableRunClaimResult<TRun, TState>(TState? State, bool Reread, TRun? Fresh)
    where TRun : class
    where TState : class;

/// <summary>A caller's side of one <see cref="DurableRunDelivery"/>: its store calls, its log lines and its outcomes.</summary>
public sealed record DurableRunDeliverySteps<TRun, TState>
    where TRun : class
    where TState : class
{
    /// <summary>Reads the run; null when it does not exist.</summary>
    public required Func<CancellationToken, Task<TRun?>> Read { get; init; }

    /// <summary>The outcome that refuses a row that is not this job's run; null when it is. Nothing is written to a refused row.</summary>
    public required Func<TRun, JobOutcome?> RefuseRow { get; init; }

    public required Func<TRun, bool> IsTerminal { get; init; }

    /// <summary>A row version was read; without one there is nothing to claim against, and a re-read is not tried.</summary>
    public required Func<TRun, bool> HasRowVersion { get; init; }

    public required Func<TRun, bool> IsClaimedByAnother { get; init; }

    /// <summary>The conditional claim write; null when it was refused.</summary>
    public required Func<TRun, CancellationToken, Task<TState?>> TryClaim { get; init; }

    /// <summary>The run's own steps, on the claimed state.</summary>
    public required Func<TState, CancellationToken, Task<JobOutcome>> Run { get; init; }

    /// <summary>Releases the claim. Best effort: a claim that stays expires.</summary>
    public required Func<Task> Release { get; init; }

    public required Func<Exception, bool> IsClaimLost { get; init; }

    /// <summary>Logs a fault of the delivery and gives its closed code.</summary>
    public required Func<Exception, string> FaultCode { get; init; }

    /// <summary>Holds the run for an administrator with this fault code.</summary>
    public required Func<string, CancellationToken, Task<JobOutcome>> Hold { get; init; }

    /// <summary>The outcome when the run does not exist.</summary>
    public required Func<JobOutcome> Gone { get; init; }

    /// <summary>The outcome when the run is finished.</summary>
    public required Func<TRun, JobOutcome> AlreadyTerminal { get; init; }

    /// <summary>The outcome when this delivery has no claim; the argument is one of <see cref="DurableRunDelivery.NotClaimed"/>.</summary>
    public required Func<string, JobOutcome> Busy { get; init; }

    /// <summary>The outcome of a fault that is tried again.</summary>
    public required Func<string, JobOutcome> TryAgain { get; init; }

    /// <summary>The outcome when the hold itself could not be written.</summary>
    public required Func<Exception, JobOutcome> HoldNotWritten { get; init; }

    /// <summary>Called when the claim was taken on the re-read.</summary>
    public required Action ClaimedOnReread { get; init; }

    public required Action<Exception> ReleaseFailed { get; init; }
}
