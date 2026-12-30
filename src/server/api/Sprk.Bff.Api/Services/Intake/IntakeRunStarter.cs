using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// One door's run pass: how its log lines read, the pass key that names its run (<see cref="IntakeRunStore.RunIdFor"/>), and the run state
/// marker written once the run's first job was sent.
/// </summary>
/// <param name="Label">The door as a log line names it ("Front Door", "Console"). Ids and codes follow it; never content.</param>
/// <param name="PassKey">The pass key: the run id is <see cref="IntakeRunStore.RunIdFor"/>(request, this).</param>
/// <param name="EnqueuedMarker">The run state marker written once the first job was sent (task 014's marker-after-send rule).</param>
public sealed record IntakeRunPass(string Label, string PassKey, string EnqueuedMarker)
{
    /// <summary>The deterministic key of the pass's enqueue (ADR-004): the job's idempotency key and the marker's value.</summary>
    public string EnqueueKey(Guid requestId) => IntakeRunStarter.EnqueueKey(requestId, PassKey);
}

/// <summary>What <see cref="IntakeRunStarter"/> did for one door.</summary>
public enum IntakeRunStartOutcome
{
    /// <summary>The run exists and is sent, held for an administrator, or already under way.</summary>
    Accepted,

    /// <summary>The request already has a run for this pass that is not this submission (another door's content), or is in the pipeline elsewhere.</summary>
    AlreadySubmitted,

    /// <summary>No owner team resolves for the run; nothing was created for it.</summary>
    OwnerUnresolved,

    /// <summary>A transient fault before the run was accounted for; the same submit can be retried.</summary>
    Unavailable,
}

/// <summary>The outcome of a run start and the pass's run id.</summary>
public sealed record IntakeRunStartResult(IntakeRunStartOutcome Outcome, Guid RunId)
{
    public static IntakeRunStartResult Accepted(Guid runId) => new(IntakeRunStartOutcome.Accepted, runId);

    public static IntakeRunStartResult AlreadySubmitted(Guid runId) => new(IntakeRunStartOutcome.AlreadySubmitted, runId);

    public static IntakeRunStartResult OwnerUnresolved(Guid runId) => new(IntakeRunStartOutcome.OwnerUnresolved, runId);

    public static IntakeRunStartResult Unavailable(Guid runId) => new(IntakeRunStartOutcome.Unavailable, runId);
}

/// <summary>
/// The run-start half of every door (spaarke-intake-pipeline-r1: Front Door 021, Console 022, later email 041 and Copilot 044): create the run
/// with its seed, make it the request's current run, send its first job and mark the send, hold a run whose send failed, and answer a
/// repeat. Lifted out of <c>FrontDoorIntake.SubmitAsync</c> so a door brings only its own gates, its request columns and its seed; a second
/// hand-copied sequence is the defect this class prevents.
/// </summary>
/// <remarks>
/// <para><b>Order (retry-safe).</b> The door has already opened the request (<see cref="IntakeRunStore.OpenRequestAsync"/>). Then:
/// 1. the run row (<see cref="IntakeRunStore.TryCreateRunAsync"/>, deterministic id from <see cref="IntakeRunPass.PassKey"/>);
/// 2. the run made the request's current run, best effort (a fault is logged and the send goes on: the Receive stage makes the run
/// current too); 3. the <see cref="IntakeRunJobHandler.CreateJob"/> send through the ADR-004 <see cref="JobSubmissionService"/>;
/// 4. the pass's enqueued marker.</para>
/// <para><b>A failed send holds the run</b> (main-session decision 2026-12-02): status stays Pending, the state is held at Receive with
/// <see cref="IntakeRunCodes.EnqueueFailed"/>, through the store's own claim and fenced write, so the run re-drive (task 023,
/// <c>requireHeld: true</c>) recovers it; the submit is still accepted. A hold write that fails releases the claim it took (021a review
/// finding 1) and the start answers <see cref="IntakeRunStartOutcome.Unavailable"/>, so the retry sends the run. A fault after the create
/// was attempted (a create that landed but threw, 021a finding 2) holds the run the same way.</para>
/// <para><b>Idempotent.</b> A repeat for the same submission (the door's own test, <c>isSameSubmission</c>) returns the same run, re-doing
/// only what is missing (current run, the first send of a run that awaits it); anything else is
/// <see cref="IntakeRunStartOutcome.AlreadySubmitted"/>. Two concurrent starts create one row: the one whose create found the row already
/// there applies the same test, so a different submission is refused and sends nothing.</para>
/// <para>§11: <i>Existing</i> - the code of <c>FrontDoorIntake</c> steps 7-9 and its helpers, moved here unchanged in behaviour (its
/// tests are the proof). <i>Extension</i> - this IS the extension: the Front Door class is the first caller, the Console service the
/// second. <i>Cost of doing nothing</i> - each door re-types the claim, hold and marker rules, and they drift.</para>
/// </remarks>
public class IntakeRunStarter
{
    /// <summary>How long the hold write may take after a fault (its own budget: the caller's token may be the one that ran out).</summary>
    private static readonly TimeSpan HoldBudget = TimeSpan.FromSeconds(15);

    private readonly IntakeRunStore _store;
    private readonly JobSubmissionService _jobs;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public IntakeRunStarter(IntakeRunStore store, JobSubmissionService jobs, TimeProvider time, ILogger logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The deterministic key of a pass's enqueue (ADR-004): <c>intake-run:{requestId:N}:{passKey}</c>.</summary>
    public static string EnqueueKey(Guid requestId, string passKey) => $"intake-run:{requestId:N}:{passKey}";

    /// <summary>
    /// Creates the run and sends it (steps 1-4 above). Never throws: every fault, the caller's cancellation included, is an outcome.
    /// </summary>
    /// <param name="content">The run's content document ids (subjects first, then any listed content).</param>
    /// <param name="seed">What the door decided before the run starts; null when it decided nothing (the run selects its subjects).</param>
    /// <param name="initiatedBy">The systemuser the run records as its initiator; null for a door with no internal person.</param>
    /// <param name="isSameSubmission">The door's test of an existing run: true when it is this submission's own run (a retry or a concurrent twin).</param>
    /// <param name="holdUnlessCurrent">Task 040, a reply: the run is sent only once it IS the request's current run. When another live run is
    /// current (two replies at the same moment), or the request has ended, it is held with this code instead: a run that is not current can
    /// never be approved.</param>
    public virtual async Task<IntakeRunStartResult> CreateAndSendAsync(
        IntakeRunPass pass,
        Guid requestId,
        IReadOnlyList<Guid> content,
        IntakeRunSeed? seed,
        Guid? initiatedBy,
        Func<IntakeRunSnapshot, bool> isSameSubmission,
        string correlation,
        CancellationToken ct,
        string? holdUnlessCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(pass);
        ArgumentNullException.ThrowIfNull(isSameSubmission);

        var runId = IntakeRunStore.RunIdFor(requestId, pass.PassKey);
        var createAttempted = false;
        try
        {
            createAttempted = true;
            IntakeRunCreation creation;
            try
            {
                creation = await _store.TryCreateRunAsync(requestId, pass.PassKey, content, correlation, initiatedBy, ct, seed).ConfigureAwait(false);
            }
            catch (IntakeRunOwnerRefusedException ex)
            {
                // Nothing was written for the run: the request stays Submitted with no run (an administrator sees it in the request list).
                _logger.LogWarning("{Door} submit: request {RequestId} run {RunId} not created: no owner resolved ({ReasonCode})",
                    pass.Label, requestId, runId, ex.RefusalCode);
                return IntakeRunStartResult.OwnerUnresolved(runId);
            }

            if (!creation.Created)
            {
                // Task 021 review: a concurrent submit created the run first. It holds THAT submit's content, so it is this submit's run only
                // when the door says so (the same rule as a resubmit); otherwise nothing is sent for this one.
                _logger.LogInformation("{Door} submit: request {RequestId} run {RunId} was created by a concurrent submit", pass.Label, requestId, runId);
                var created = await _store.ReadRunAsync(runId, ct).ConfigureAwait(false);
                if (created is null)
                {
                    return IntakeRunStartResult.Unavailable(runId);
                }

                createAttempted = false;
                return await ResubmitAsync(pass, requestId, runId, created, isSameSubmission, correlation, ct, holdUnlessCurrent).ConfigureAwait(false);
            }

            if (holdUnlessCurrent is not null)
            {
                // The conditional write decides. A fault leaves the run unsent (Unavailable), and the door's retry asks again.
                createAttempted = false;
                return await MakeCurrentAsync(pass, requestId, runId, ct, refuseEnded: true).ConfigureAwait(false)
                    ? await SendAsync(pass, requestId, runId, correlation, ct).ConfigureAwait(false)
                    : await HoldAsync(pass, requestId, runId, holdUnlessCurrent).ConfigureAwait(false);
            }

            // Current from the create on, best effort (task 021 review): a fault here must not hold a run whose send can still go. The
            // Receive stage makes the run current anyway; until it does, a repeated submit makes it current.
            await MakeCurrentAfterCreateAsync(pass, requestId, runId, ct).ConfigureAwait(false);

            // Send, then mark.
            return await SendAsync(pass, requestId, runId, correlation, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Ids and the exception type only (ADR-015). 021a finding 2: a create that landed and then threw (the budget ran out after
            // Dataverse committed it) must not leave a Pending run nobody sends and nobody can re-drive: hold it.
            _logger.LogWarning("{Door} submit: request {RequestId} run {RunId}: the submit faulted ({ExceptionType})",
                pass.Label, requestId, runId, ex.GetType().Name);
            if (createAttempted && await HoldUnsentRunAsync(pass, requestId, runId, isSameSubmission).ConfigureAwait(false))
            {
                await MakeCurrentAfterFaultAsync(pass, requestId, runId, refuseEnded: holdUnlessCurrent is not null).ConfigureAwait(false);
                return IntakeRunStartResult.Accepted(runId);
            }

            return IntakeRunStartResult.Unavailable(runId);
        }
    }

    /// <summary>
    /// Task 040: creates the run and HOLDS it at Receive with <paramref name="code"/> instead of sending it, for a run that must wait for another
    /// run of its request. It is not made the request's current run. A repeat finds it held (or re-driven) and changes nothing. Faults propagate.
    /// </summary>
    public virtual async Task<IntakeRunStartResult> CreateHeldAsync(
        IntakeRunPass pass, Guid requestId, IReadOnlyList<Guid> content, IntakeRunSeed? seed, string code, string correlation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pass);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        var runId = IntakeRunStore.RunIdFor(requestId, pass.PassKey);
        try
        {
            await _store.TryCreateRunAsync(requestId, pass.PassKey, content, correlation, initiatedBy: null, ct, seed).ConfigureAwait(false);
        }
        catch (IntakeRunOwnerRefusedException ex)
        {
            _logger.LogWarning("{Door} submit: request {RequestId} run {RunId} not created: no owner resolved ({ReasonCode})",
                pass.Label, requestId, runId, ex.RefusalCode);
            return IntakeRunStartResult.OwnerUnresolved(runId);
        }

        return await HoldAsync(pass, requestId, runId, code).ConfigureAwait(false);
    }

    /// <summary>
    /// Task 040: holds the pass's run with <paramref name="code"/> when it still awaits its first send and will not get it. Never throws.
    /// False when the hold was not written: ask again.
    /// </summary>
    public virtual Task<bool> TryHoldUnsentAsync(IntakeRunPass pass, Guid requestId, string code)
    {
        ArgumentNullException.ThrowIfNull(pass);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return HoldUnsentRunAsync(pass, requestId, IntakeRunStore.RunIdFor(requestId, pass.PassKey), code: code);
    }

    private async Task<IntakeRunStartResult> HoldAsync(IntakeRunPass pass, Guid requestId, Guid runId, string code) =>
        await HoldUnsentRunAsync(pass, requestId, runId, code: code).ConfigureAwait(false)
            ? IntakeRunStartResult.Accepted(runId)
            : IntakeRunStartResult.Unavailable(runId);

    /// <summary>
    /// The same submission again: <paramref name="isSameSubmission"/> true returns the same run (making it current and sending it if it
    /// still awaits its first send); false is refused. <paramref name="holdUnlessCurrent"/> as in <see cref="CreateAndSendAsync"/>. Faults
    /// propagate (the caller's own catch answers them).
    /// </summary>
    public virtual async Task<IntakeRunStartResult> ResubmitAsync(
        IntakeRunPass pass, Guid requestId, Guid runId, IntakeRunSnapshot existing, Func<IntakeRunSnapshot, bool> isSameSubmission,
        string correlation, CancellationToken ct, string? holdUnlessCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(pass);
        ArgumentNullException.ThrowIfNull(isSameSubmission);

        if (!IsThisRequestsRun(existing, requestId))
        {
            _logger.LogWarning("{Door} submit: run {RunId} exists but is not request {RequestId}'s intake run", pass.Label, runId, requestId);
            return IntakeRunStartResult.Unavailable(runId);
        }

        if (!isSameSubmission(existing))
        {
            _logger.LogInformation("{Door} submit: request {RequestId} run {RunId} was submitted with other documents", pass.Label, requestId, runId);
            return IntakeRunStartResult.AlreadySubmitted(runId);
        }

        // A run that ended was current when it had to be; a late repeat of it must not replace a newer run that ended too.
        var isCurrent = !IntakeRunStore.IsTerminalStatus(existing.Status)
            && await MakeCurrentAsync(pass, requestId, runId, ct, refuseEnded: holdUnlessCurrent is not null).ConfigureAwait(false);

        if (!AwaitsItsFirstSend(pass, existing, requestId))
        {
            _logger.LogInformation("{Door} submit: request {RequestId} run {RunId} was already submitted; nothing new is sent", pass.Label, requestId, runId);
            return IntakeRunStartResult.Accepted(runId);
        }

        return isCurrent || holdUnlessCurrent is null
            ? await SendAsync(pass, requestId, runId, correlation, ct).ConfigureAwait(false)
            : await HoldAsync(pass, requestId, runId, holdUnlessCurrent).ConfigureAwait(false);
    }

    private async Task<bool> MakeCurrentAsync(IntakeRunPass pass, Guid requestId, Guid runId, CancellationToken ct, bool refuseEnded = false)
    {
        if (await _store.MakeCurrentRunAsync(requestId, runId, ct, refuseEnded).ConfigureAwait(false))
        {
            return true;
        }

        _logger.LogWarning("{Door} submit: run {RunId} could not become request {RequestId}'s current run", pass.Label, runId, requestId);
        return false;
    }

    /// <summary>
    /// Right after the create, best effort (task 021 review): a fault is logged (ids and the exception type) and the submit goes on to send.
    /// The caller's own cancellation still propagates.
    /// </summary>
    private async Task MakeCurrentAfterCreateAsync(IntakeRunPass pass, Guid requestId, Guid runId, CancellationToken ct)
    {
        try
        {
            await MakeCurrentAsync(pass, requestId, runId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("{Door} submit: run {RunId} of request {RequestId} not made current after its create ({ExceptionType}); sending it anyway",
                pass.Label, runId, requestId, ex.GetType().Name);
        }
    }

    /// <summary>After a fault, best effort and under its own budget: the held run becomes current, so the request reads as submitted.</summary>
    private async Task MakeCurrentAfterFaultAsync(IntakeRunPass pass, Guid requestId, Guid runId, bool refuseEnded)
    {
        using var budget = new CancellationTokenSource(HoldBudget);
        try
        {
            await _store.MakeCurrentRunAsync(requestId, runId, budget.Token, refuseEnded).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("{Door} submit: run {RunId}: not made current after a fault ({ExceptionType})", pass.Label, runId, ex.GetType().Name);
        }
    }

    private async Task<IntakeRunStartResult> SendAsync(IntakeRunPass pass, Guid requestId, Guid runId, string correlation, CancellationToken ct)
    {
        var key = pass.EnqueueKey(requestId);
        var job = IntakeRunJobHandler.CreateJob(requestId, runId, correlation);
        job.IdempotencyKey = key;
        try
        {
            await _jobs.SubmitJobAsync(job, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("{Door} submit: request {RequestId} run {RunId}: the job could not be sent ({ExceptionType}); holding the run ({ReasonCode})",
                pass.Label, requestId, runId, ex.GetType().Name, IntakeRunCodes.EnqueueFailed);
            return await HoldUnsentRunAsync(pass, requestId, runId).ConfigureAwait(false)
                ? IntakeRunStartResult.Accepted(runId)
                : IntakeRunStartResult.Unavailable(runId);
        }

        try
        {
            await _store.MarkContinuationEnqueuedAsync(runId, pass.EnqueuedMarker, key, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The job was sent: a missing marker costs at most one harmless extra job on a repeated submit (the run is idempotent).
            _logger.LogWarning("{Door} submit: request {RequestId} run {RunId}: enqueued, but the marker was not written ({ExceptionType})",
                pass.Label, requestId, runId, ex.GetType().Name);
            return IntakeRunStartResult.Accepted(runId);
        }

        _logger.LogInformation("{Door} submit: request {RequestId} run {RunId} enqueued", pass.Label, requestId, runId);
        return IntakeRunStartResult.Accepted(runId);
    }

    /// <summary>
    /// True when the existing run is this request's intake run and no job of it is known to have been sent or worked on: Pending, no
    /// stage completed, not held, no live claim, no marker. Only such a run is sent (again). A claim older than
    /// <see cref="IntakeRunStore.ClaimLease"/> counts as absent (task 021 review): it is the claim of a hold whose write and release both
    /// failed (or of a delivery that died), and <see cref="IntakeRunStore.TryClaimAsync"/> takes such a claim over too.
    /// </summary>
    public bool AwaitsItsFirstSend(IntakeRunPass pass, IntakeRunSnapshot run, Guid requestId) =>
        ShowsNoSend(pass, run, requestId) && !HasLiveClaim(run);

    /// <summary>
    /// Task 040: only a live claim keeps the run from awaiting its first send. The claim is a delivery's that has just begun, or that of a hold
    /// that broke off (its write and release failed, or the process stopped). A door that is a job must not take such a run for sent, because
    /// nobody submits again after it: it retries until the delivery's progress shows or the claim is older than <see cref="IntakeRunStore.ClaimLease"/>.
    /// </summary>
    public bool IsUnsentButClaimed(IntakeRunPass pass, IntakeRunSnapshot run, Guid requestId) =>
        ShowsNoSend(pass, run, requestId) && HasLiveClaim(run);

    private static bool ShowsNoSend(IntakeRunPass pass, IntakeRunSnapshot run, Guid requestId) =>
        ShowsNoWork(pass, run, requestId) && run.State.Held is null;

    /// <summary>
    /// Task 041: no job of the run is known to have been sent or worked on, whether it is held for that or not. With its request ended, such a
    /// run never did anything.
    /// </summary>
    public bool WasNeverSent(IntakeRunPass pass, IntakeRunSnapshot run, Guid requestId) =>
        ShowsNoWork(pass, run, requestId) && !HasLiveClaim(run);

    private static bool ShowsNoWork(IntakeRunPass pass, IntakeRunSnapshot run, Guid requestId) =>
        IsThisRequestsRun(run, requestId)
        && run.Status == (int)ProcessingJobStatus.Pending
        && run.State.Completed.Count == 0
        && !run.State.Markers.ContainsKey(pass.EnqueuedMarker);

    private bool HasLiveClaim(IntakeRunSnapshot run) =>
        run.State.Claim is { } claim && _time.GetUtcNow() - claim.At < IntakeRunStore.ClaimLease;

    /// <summary>The row is an intake run, and this request's.</summary>
    private static bool IsThisRequestsRun(IntakeRunSnapshot run, Guid requestId) =>
        run.RequestId == requestId && run.JobType == (int)ProcessingJobType.IntakeRun;

    /// <summary>
    /// The hold of a run whose first send failed or is unknown: through the store's own claim and fenced write, as the orchestrator holds a
    /// run. Never throws.
    /// </summary>
    /// <returns>
    /// True when the run is accounted for: held now, or no longer waiting for its first send (a delivery claimed it or worked on it). False
    /// when there is no run, the run is not this submit's (another row, or a concurrent submit's other content, #4546), or the hold was
    /// not written; the run then stays Pending and unclaimed, and a repeated submit sends it.
    /// </returns>
    /// <param name="isSameSubmission">The door's test, where the run may be a concurrent submit's; null when the run is known to be this submit's.</param>
    /// <param name="code">Why the run is held (<see cref="IntakeRunCodes"/>).</param>
    private async Task<bool> HoldUnsentRunAsync(
        IntakeRunPass pass, Guid requestId, Guid runId, Func<IntakeRunSnapshot, bool>? isSameSubmission = null,
        string code = IntakeRunCodes.EnqueueFailed)
    {
        bool IsThisSubmits(IntakeRunSnapshot run) => IsThisRequestsRun(run, requestId) && (isSameSubmission is null || isSameSubmission(run));

        using var budget = new CancellationTokenSource(HoldBudget);
        string? owner = null;
        try
        {
            var run = await _store.ReadRunAsync(runId, budget.Token).ConfigureAwait(false);
            if (run is null)
            {
                return false;
            }

            if (!IsThisSubmits(run))
            {
                // Nothing of this submit exists, so it must not be answered as accepted, nor another submit's run held (#4546).
                _logger.LogWarning("{Door} submit: run {RunId} exists but is not this submit's run of request {RequestId}", pass.Label, runId, requestId);
                return false;
            }

            if (!AwaitsItsFirstSend(pass, run, requestId))
            {
                return true;
            }

            var claimOwner = IntakeRunStore.ClaimOwner(Guid.NewGuid());
            var claimed = await _store.TryClaimAsync(run, claimOwner, budget.Token).ConfigureAwait(false);
            if (claimed is null)
            {
                // As the orchestrator does after a refused claim (#3688): a refusal on the row version alone is not proof that a delivery
                // took the run (a concurrent submit's hold may have claimed it, failed its write and released). One re-read and at most one
                // retry, never a loop; a run that no longer awaits its first send, or that a live claim holds, is accounted for.
                var fresh = await _store.ReadRunAsync(runId, budget.Token).ConfigureAwait(false);
                if (fresh is null || !IsThisSubmits(fresh))
                {
                    return false;
                }

                if (AwaitsItsFirstSend(pass, fresh, requestId) && !_store.IsClaimedByAnother(fresh, claimOwner))
                {
                    claimed = await _store.TryClaimAsync(fresh, claimOwner, budget.Token).ConfigureAwait(false);
                }
            }

            if (claimed is null)
            {
                _logger.LogInformation("{Door} submit: run {RunId} was not claimed for the hold (a delivery or another submit holds it, or it changed); not held", pass.Label, runId);
                return true;
            }

            owner = claimOwner;
            await _store.WriteRunAsync(
                runId,
                claimOwner,
                s => s.Held = new IntakeRunHold(IntakeRunStage.Receive.ToString(), code, _time.GetUtcNow()),
                new Dictionary<string, object>
                {
                    [IntakeRunStore.RunCurrentStage] = IntakeRunStage.Receive.ToString(),
                    [IntakeRunStore.RunErrorCode] = code,
                    [IntakeRunStore.RunErrorMessage] = IntakeRunJobHandler.AttentionText(runId, IntakeRunStage.Receive, code, null),
                },
                release: true,
                budget.Token).ConfigureAwait(false);
            _logger.LogWarning("{Door} submit: run {RunId} held at {Stage} ({ReasonCode})", pass.Label, runId, IntakeRunStage.Receive, code);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("{Door} submit: run {RunId}: the hold ({ReasonCode}) was not written ({ExceptionType})", pass.Label, runId, code, ex.GetType().Name);
            if (owner is not null)
            {
                // 021a finding 1: the hold took the claim and its write failed. Left in place, the claim keeps every later submit from
                // sending the run, and the re-drive answers NOT_HELD, until IntakeRunStore.ClaimLease has passed. Best effort: if this release
                // fails too, the first submit after the lease sends the run (AwaitsItsFirstSend treats an older claim as absent).
                try
                {
                    await _store.ReleaseClaimAsync(runId, owner, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception release)
                {
                    _logger.LogWarning("{Door} submit: run {RunId}: the hold's claim was not released ({ExceptionType})", pass.Label, runId, release.GetType().Name);
                }
            }

            return false;
        }
    }
}
