using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// The Front Door door (spaarke-intake-pipeline-r1 tasks 021a and 021c-5, FR-13 a/b): the requester's Submit, with the documents they
/// ticked in the subject picker, starts the request's one intake run.
/// </summary>
/// <remarks>
/// <para><b>Trigger (task 021c-5, design 021c §2).</b> The SPA creates the request and uploads its files through the existing routes,
/// which no longer start anything; the submit route (<c>POST /api/v1/external/servicerequests/{id}/submit</c>) calls
/// <see cref="SubmitAsync"/> after its gates (record gate, door, selection, requester-content gate on every id). The route owns those
/// gates; this class owns the run.</para>
/// <para><b>Order (retry-safe).</b> 1. The request's intake columns (<see cref="IntakeRunStore.OpenRequestAsync"/>: stage Submitted,
/// channel Front Door, the channel's "send email updates" default). 2. The run row (<see cref="IntakeRunStore.CreateRunAsync"/>,
/// deterministic id from <see cref="PassKey"/>): content = the ticked documents then the requester's other documents (listed only, at most
/// <see cref="MaxListedDocuments"/>), subjects = the ticked documents in tick order, the picker's cached classifications, the ticked
/// documents the server's own cached classification does not rate as the request type (asserted), and the requester's bounded notes.
/// 3. The run made the request's current run (<see cref="IntakeRunStore.MakeCurrentRunAsync"/>), so "already submitted" holds from here
/// on, before the job's first stage; best effort (a fault is logged and the send goes on: the Receive stage makes the run current too).
/// 4. The <see cref="IntakeRunJobHandler.CreateJob"/> send through the ADR-004
/// <see cref="JobSubmissionService"/>. 5. The <see cref="EnqueuedMarker"/> marker (task 014's marker-after-send rule).</para>
/// <para><b>Idempotent.</b> A repeat with the same subject set (order-insensitive) returns the same run, re-doing only what is missing
/// (current run, the first send of a run that awaits it); a different set, or a request that is already another run's, is
/// <see cref="FrontDoorSubmitOutcome.AlreadySubmitted"/>. Two concurrent submits create one row: the one whose create found the row
/// already there compares the sets the same way, so a different set is refused and sends nothing.</para>
/// <para><b>A failed send holds the run</b> (main-session decision 2026-12-02): status stays Pending, the state is held at Receive with
/// <see cref="IntakeRunCodes.EnqueueFailed"/>, through the store's own claim and fenced write, so the run re-drive (task 023,
/// <c>requireHeld: true</c>) recovers it; the submit is still accepted. A hold write that fails releases the claim it took (021a review
/// finding 1) and the submit answers <see cref="FrontDoorSubmitOutcome.Unavailable"/>, so the requester's retry sends the run. A fault
/// after the create was attempted (a create that landed but threw, 021a finding 2) holds the run the same way.</para>
/// <para><b>Logs</b> carry ids, counts and codes only (ADR-015): never document text, never a requester's note.</para>
/// <para>§11: <i>Existing</i> - <see cref="IntakeRunStore"/> (run create, claim, marker) and <see cref="IntakeApprovalService"/>'s
/// enqueue-then-mark continuation. <i>Extension</i> - the store holds no door policy (which request, which documents, when), and the
/// approval service continues a run that exists; the door's order belongs to the door, as 013 left it. <i>Cost of doing nothing</i> - a
/// Front Door submission never becomes a run (FR-13, success criterion 4).</para>
/// </remarks>
public class FrontDoorIntake
{
    /// <summary>The door's name in <c>IntakePipeline:Doors</c> (the kill-switch key).</summary>
    public const string DoorName = "FrontDoor";

    /// <summary>The pass key of the Front Door run: <see cref="IntakeRunStore.RunIdFor"/>(request, this) names it.</summary>
    public const string PassKey = "frontdoor";

    /// <summary>The run state marker written once the run's first job was sent.</summary>
    public const string EnqueuedMarker = "frontdoor-enqueued";

    /// <summary><c>sprk_requesttype</c> NDA Assessment (<c>ExternalDataService.ServiceRequestTypes</c>).</summary>
    public const int NdaRequestType = 100000000;

    /// <summary>
    /// The most of the requester's other documents the run lists (never reviews): with the subject cap, what the three-subject state-size
    /// test counts (design 021c §3, "State size").
    /// </summary>
    public const int MaxListedDocuments = 3;

    /// <summary>
    /// The longest note the submit route accepts (design §8): the stored bound, <see cref="IntakeRunState.MaxStoredAssertionReasonLength"/>,
    /// measured as <see cref="IntakeRunState.StoredReasonLength"/> (the note's JSON form without its quotes). A note over it is refused,
    /// never cut, so an accepted note is stored whole; <see cref="IntakeRunState.BoundReason"/> stays as the bound for any other caller.
    /// </summary>
    public const int MaxAssertionReasonLength = IntakeRunState.MaxStoredAssertionReasonLength;

    /// <summary>How long the hold write may take after a fault (its own budget: the caller's token may be the one that ran out).</summary>
    private static readonly TimeSpan HoldBudget = TimeSpan.FromSeconds(15);

    private readonly IntakeRunStore _store;
    private readonly JobSubmissionService _jobs;
    private readonly IntakeSubjectClassifier _classifier;
    private readonly TimeProvider _time;
    private readonly ILogger<FrontDoorIntake> _logger;

    public FrontDoorIntake(
        IntakeRunStore store, JobSubmissionService jobs, IntakeSubjectClassifier classifier, TimeProvider time, ILogger<FrontDoorIntake> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _classifier = classifier ?? throw new ArgumentNullException(nameof(classifier));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The deterministic key of the door's enqueue (ADR-004): the job's idempotency key and the marker's value.</summary>
    public static string EnqueueKey(Guid requestId) => $"intake-run:{requestId:N}:{PassKey}";

    /// <summary>
    /// Starts (or, for the same subject set, confirms) the request's Front Door run with <paramref name="subjectIds"/> as its subjects.
    /// The caller has already checked the selection and that every id is <paramref name="caller"/>'s own active upload to the request,
    /// readable to them. <paramref name="mayUseListed"/> asks the same of each of the requester's other uploads the run would list as
    /// content: true lists it, false leaves it out, null (not decidable) ends the submit as <see cref="FrontDoorSubmitOutcome.Unavailable"/>
    /// before any run is created. Never throws: every fault, the caller's cancellation included, is an outcome.
    /// </summary>
    public virtual async Task<FrontDoorSubmitResult> SubmitAsync(
        Guid requestId,
        CallerPrincipal caller,
        IReadOnlyList<Guid> subjectIds,
        IReadOnlyList<FrontDoorSubjectAssertion> assertions,
        string? correlationId,
        Func<Guid, CancellationToken, Task<bool?>> mayUseListed,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(subjectIds);
        ArgumentNullException.ThrowIfNull(assertions);
        ArgumentNullException.ThrowIfNull(mayUseListed);

        var runId = IntakeRunStore.RunIdFor(requestId, PassKey);
        var correlation = string.IsNullOrWhiteSpace(correlationId) ? runId.ToString("D") : correlationId;
        var createAttempted = false;
        try
        {
            var existing = await _store.ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                return await ResubmitAsync(requestId, runId, existing, subjectIds, correlation, ct).ConfigureAwait(false);
            }

            var request = await _store.ReadRequestAsync(requestId, ct).ConfigureAwait(false);
            if (request is null)
            {
                return FrontDoorSubmitResult.Unavailable(runId);
            }

            if (request.CurrentRunId is not null)
            {
                _logger.LogInformation("Front Door submit: request {RequestId} already has run {CurrentRunId}", requestId, request.CurrentRunId);
                return FrontDoorSubmitResult.AlreadySubmitted(runId);
            }

            // 1. The intake columns (Q3: written at Submit, not at create).
            switch (await _store.OpenRequestAsync(requestId, IntakeChannels.FrontDoor, ct).ConfigureAwait(false))
            {
                case IntakeRequestOpenOutcome.Missing:
                    return FrontDoorSubmitResult.Unavailable(runId);
                case IntakeRequestOpenOutcome.Elsewhere:
                    _logger.LogInformation("Front Door submit: request {RequestId} is already in the intake pipeline elsewhere", requestId);
                    return FrontDoorSubmitResult.AlreadySubmitted(runId);
            }

            // 2. The run, with what the server already knows. The match is re-derived here from the server's own cache, never from the client.
            var requestType = IntakeSubjectClassifier.RequestTypeToken(request.RequestType);
            var classifications = new Dictionary<Guid, IntakeClassification?>();
            var asserted = new List<Guid>();
            foreach (var documentId in subjectIds)
            {
                if (await _classifier.CachedAsync(requestType, documentId, ct).ConfigureAwait(false) is { Classification: { } classification } cached)
                {
                    classifications[documentId] = classification;
                    if (!cached.MatchesRequestType)
                    {
                        asserted.Add(documentId);
                    }
                }
            }

            var candidates = (await _store.ListRequesterContentAsync(requestId, caller, MaxListedDocuments + subjectIds.Count, ct).ConfigureAwait(false))
                .Where(id => !subjectIds.Contains(id))
                .ToList();
            var usable = new List<Guid>(candidates.Count);
            foreach (var candidate in candidates)
            {
                switch (await mayUseListed(candidate, ct).ConfigureAwait(false))
                {
                    case true:
                        usable.Add(candidate);
                        break;
                    case null:
                        // Not decidable: no run is made (createAttempted is still false); the same submit can be retried.
                        _logger.LogWarning("Front Door submit: request {RequestId}: a listed document could not be checked; no run created", requestId);
                        return FrontDoorSubmitResult.Unavailable(runId);
                }
            }

            if (usable.Count != candidates.Count)
            {
                _logger.LogInformation("Front Door submit: request {RequestId}: {DroppedCount} listed documents left out as not readable to the requester",
                    requestId, candidates.Count - usable.Count);
            }

            var listed = usable.Take(MaxListedDocuments).ToList();
            var reasons = new Dictionary<Guid, string>();
            foreach (var assertion in assertions)
            {
                if (subjectIds.Contains(assertion.DocumentId) && IntakeRunState.BoundReason(assertion.Reason) is { } reason)
                {
                    reasons[assertion.DocumentId] = reason;
                }
            }

            var seed = new IntakeRunSeed(subjectIds.ToList(), classifications, asserted, reasons);
            createAttempted = true;
            IntakeRunCreation creation;
            try
            {
                creation = await _store.TryCreateRunAsync(requestId, PassKey, [.. subjectIds, .. listed], correlation, initiatedBy: null, ct, seed)
                    .ConfigureAwait(false);
            }
            catch (IntakeRunOwnerRefusedException ex)
            {
                // Nothing was written for the run: the request stays Submitted with no run (an administrator sees it in the request list).
                _logger.LogWarning("Front Door submit: request {RequestId} run {RunId} not created: no owner resolved ({ReasonCode})",
                    requestId, runId, ex.RefusalCode);
                return FrontDoorSubmitResult.OwnerUnresolved(runId);
            }

            if (!creation.Created)
            {
                // Task 021 review: a concurrent submit created the run first. It holds THAT submit's subjects, so it is this submit's run only
                // when the sets match (the same rule as a resubmit); otherwise nothing is sent for this one.
                _logger.LogInformation("Front Door submit: request {RequestId} run {RunId} was created by a concurrent submit", requestId, runId);
                var created = await _store.ReadRunAsync(runId, ct).ConfigureAwait(false);
                if (created is null)
                {
                    return FrontDoorSubmitResult.Unavailable(runId);
                }

                createAttempted = false;
                return await ResubmitAsync(requestId, runId, created, subjectIds, correlation, ct).ConfigureAwait(false);
            }

            _logger.LogInformation(
                "Front Door submit: request {RequestId} run {RunId} created with {SubjectCount} subjects, {ListedCount} listed, {CachedCount} classified, {AssertedCount} asserted, {NoteCount} notes",
                requestId, runId, subjectIds.Count, listed.Count, classifications.Count, asserted.Count, reasons.Count);

            // 3. Current from the create on, best effort (task 021 review): a fault here must not hold a run whose send can still go. The
            // Receive stage makes the run current anyway; until it does, the classify route can still classify (no write but its cache)
            // and a repeated submit makes it current.
            await MakeCurrentAfterCreateAsync(requestId, runId, ct).ConfigureAwait(false);

            // 4–5. Send, then mark.
            return await SendAsync(requestId, runId, correlation, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Ids and the exception type only (ADR-015). 021a finding 2: a create that landed and then threw (the budget ran out after
            // Dataverse committed it) must not leave a Pending run nobody sends and nobody can re-drive: hold it.
            _logger.LogWarning("Front Door submit: request {RequestId} run {RunId}: the submit faulted ({ExceptionType})",
                requestId, runId, ex.GetType().Name);
            if (createAttempted && await HoldUnsentRunAsync(requestId, runId).ConfigureAwait(false))
            {
                await MakeCurrentAfterFaultAsync(requestId, runId).ConfigureAwait(false);
                return FrontDoorSubmitResult.Accepted(runId);
            }

            return FrontDoorSubmitResult.Unavailable(runId);
        }
    }

    /// <summary>
    /// The same request submitted again: the same subject set returns the same run (making it current and sending it if it still awaits its
    /// first send); any other set is refused.
    /// </summary>
    private async Task<FrontDoorSubmitResult> ResubmitAsync(
        Guid requestId, Guid runId, IntakeRunSnapshot existing, IReadOnlyList<Guid> subjectIds, string correlation, CancellationToken ct)
    {
        if (existing.RequestId != requestId || existing.JobType != (int)ProcessingJobType.IntakeRun)
        {
            _logger.LogWarning("Front Door submit: run {RunId} exists but is not request {RequestId}'s intake run", runId, requestId);
            return FrontDoorSubmitResult.Unavailable(runId);
        }

        if (existing.State.SubjectDocumentIds is not { } stored || !stored.ToHashSet().SetEquals(subjectIds))
        {
            _logger.LogInformation("Front Door submit: request {RequestId} run {RunId} was submitted with other documents", requestId, runId);
            return FrontDoorSubmitResult.AlreadySubmitted(runId);
        }

        await MakeCurrentAsync(requestId, runId, ct).ConfigureAwait(false);
        if (!AwaitsItsFirstSend(existing, requestId))
        {
            _logger.LogInformation("Front Door submit: request {RequestId} run {RunId} was already submitted; nothing new is sent", requestId, runId);
            return FrontDoorSubmitResult.Accepted(runId);
        }

        return await SendAsync(requestId, runId, correlation, ct).ConfigureAwait(false);
    }

    private async Task MakeCurrentAsync(Guid requestId, Guid runId, CancellationToken ct)
    {
        if (!await _store.MakeCurrentRunAsync(requestId, runId, ct).ConfigureAwait(false))
        {
            _logger.LogWarning("Front Door submit: run {RunId} could not become request {RequestId}'s current run", runId, requestId);
        }
    }

    /// <summary>
    /// Right after the create, best effort (task 021 review): a fault is logged (ids and the exception type) and the submit goes on to send.
    /// The caller's own cancellation still propagates.
    /// </summary>
    private async Task MakeCurrentAfterCreateAsync(Guid requestId, Guid runId, CancellationToken ct)
    {
        try
        {
            await MakeCurrentAsync(requestId, runId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Front Door submit: run {RunId} of request {RequestId} not made current after its create ({ExceptionType}); sending it anyway",
                runId, requestId, ex.GetType().Name);
        }
    }

    /// <summary>After a fault, best effort and under its own budget: the held run becomes current, so the request reads as submitted.</summary>
    private async Task MakeCurrentAfterFaultAsync(Guid requestId, Guid runId)
    {
        using var budget = new CancellationTokenSource(HoldBudget);
        try
        {
            await _store.MakeCurrentRunAsync(requestId, runId, budget.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Front Door submit: run {RunId}: not made current after a fault ({ExceptionType})", runId, ex.GetType().Name);
        }
    }

    private async Task<FrontDoorSubmitResult> SendAsync(Guid requestId, Guid runId, string correlation, CancellationToken ct)
    {
        var key = EnqueueKey(requestId);
        var job = IntakeRunJobHandler.CreateJob(requestId, runId, correlation);
        job.IdempotencyKey = key;
        try
        {
            await _jobs.SubmitJobAsync(job, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Front Door submit: request {RequestId} run {RunId}: the job could not be sent ({ExceptionType}); holding the run ({ReasonCode})",
                requestId, runId, ex.GetType().Name, IntakeRunCodes.EnqueueFailed);
            return await HoldUnsentRunAsync(requestId, runId).ConfigureAwait(false)
                ? FrontDoorSubmitResult.Accepted(runId)
                : FrontDoorSubmitResult.Unavailable(runId);
        }

        try
        {
            await _store.MarkContinuationEnqueuedAsync(runId, EnqueuedMarker, key, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The job was sent: a missing marker costs at most one harmless extra job on a repeated submit (the run is idempotent).
            _logger.LogWarning("Front Door submit: request {RequestId} run {RunId}: enqueued, but the marker was not written ({ExceptionType})",
                requestId, runId, ex.GetType().Name);
            return FrontDoorSubmitResult.Accepted(runId);
        }

        _logger.LogInformation("Front Door submit: request {RequestId} run {RunId} enqueued", requestId, runId);
        return FrontDoorSubmitResult.Accepted(runId);
    }

    /// <summary>
    /// True when the existing run is this request's intake run and no job of it is known to have been sent or worked on: Pending, no
    /// stage completed, not held, no live claim, no marker. Only such a run is sent (again). A claim older than
    /// <see cref="IntakeRunStore.ClaimLease"/> counts as absent (task 021 review): it is the claim of a hold whose write and release both
    /// failed (or of a delivery that died), and <see cref="IntakeRunStore.TryClaimAsync"/> takes such a claim over too.
    /// </summary>
    private bool AwaitsItsFirstSend(IntakeRunSnapshot run, Guid requestId) =>
        run.RequestId == requestId
        && run.JobType == (int)ProcessingJobType.IntakeRun
        && run.Status == (int)ProcessingJobStatus.Pending
        && run.State.Completed.Count == 0
        && run.State.Held is null
        && (run.State.Claim is null || _time.GetUtcNow() - run.State.Claim.At >= IntakeRunStore.ClaimLease)
        && !run.State.Markers.ContainsKey(EnqueuedMarker);

    /// <summary>
    /// The hold of a run whose first send failed or is unknown: through the store's own claim and fenced write, as the orchestrator holds a
    /// run. Never throws.
    /// </summary>
    /// <returns>
    /// True when the run is accounted for: held now, or no longer waiting for its first send (a delivery claimed it or worked on it). False
    /// when there is no run, or the hold was not written; the run then stays Pending and unclaimed, and a repeated submit sends it.
    /// </returns>
    private async Task<bool> HoldUnsentRunAsync(Guid requestId, Guid runId)
    {
        using var budget = new CancellationTokenSource(HoldBudget);
        string? owner = null;
        try
        {
            var run = await _store.ReadRunAsync(runId, budget.Token).ConfigureAwait(false);
            if (run is null)
            {
                return false;
            }

            if (!AwaitsItsFirstSend(run, requestId))
            {
                return true;
            }

            var claimOwner = IntakeRunStore.ClaimOwner(Guid.NewGuid());
            if (await _store.TryClaimAsync(run, claimOwner, budget.Token).ConfigureAwait(false) is null)
            {
                _logger.LogInformation("Front Door submit: run {RunId} was claimed by a delivery; not held", runId);
                return true;
            }

            owner = claimOwner;
            await _store.WriteRunAsync(
                runId,
                claimOwner,
                s => s.Held = new IntakeRunHold(IntakeRunStage.Receive.ToString(), IntakeRunCodes.EnqueueFailed, _time.GetUtcNow()),
                new Dictionary<string, object>
                {
                    [IntakeRunStore.RunCurrentStage] = IntakeRunStage.Receive.ToString(),
                    [IntakeRunStore.RunErrorCode] = IntakeRunCodes.EnqueueFailed,
                    [IntakeRunStore.RunErrorMessage] = IntakeRunJobHandler.AttentionText(runId, IntakeRunStage.Receive, IntakeRunCodes.EnqueueFailed, null),
                },
                release: true,
                budget.Token).ConfigureAwait(false);
            _logger.LogWarning("Front Door submit: run {RunId} held at {Stage} ({ReasonCode})", runId, IntakeRunStage.Receive, IntakeRunCodes.EnqueueFailed);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Front Door submit: run {RunId}: the hold after a failed send was not written ({ExceptionType})", runId, ex.GetType().Name);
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
                    _logger.LogWarning("Front Door submit: run {RunId}: the hold's claim was not released ({ExceptionType})", runId, release.GetType().Name);
                }
            }

            return false;
        }
    }
}

/// <summary>The requester's note on one ticked document (design §8). The reason is data: never logged, never shown, never prompted with.</summary>
public sealed record FrontDoorSubjectAssertion(Guid DocumentId, string? Reason);

/// <summary>What <see cref="FrontDoorIntake.SubmitAsync"/> did.</summary>
public enum FrontDoorSubmitOutcome
{
    /// <summary>The run exists and is sent, held for an administrator, or already under way.</summary>
    Accepted,

    /// <summary>The request already has a run with other documents, or is in the pipeline elsewhere. Nothing was written.</summary>
    AlreadySubmitted,

    /// <summary>No owner team resolves for the run; nothing was created for it.</summary>
    OwnerUnresolved,

    /// <summary>A transient fault before the run was accounted for; the same submit can be retried.</summary>
    Unavailable,
}

/// <summary>The outcome of a submit and the request's Front Door run id.</summary>
public sealed record FrontDoorSubmitResult(FrontDoorSubmitOutcome Outcome, Guid RunId)
{
    public static FrontDoorSubmitResult Accepted(Guid runId) => new(FrontDoorSubmitOutcome.Accepted, runId);

    public static FrontDoorSubmitResult AlreadySubmitted(Guid runId) => new(FrontDoorSubmitOutcome.AlreadySubmitted, runId);

    public static FrontDoorSubmitResult OwnerUnresolved(Guid runId) => new(FrontDoorSubmitOutcome.OwnerUnresolved, runId);

    public static FrontDoorSubmitResult Unavailable(Guid runId) => new(FrontDoorSubmitOutcome.Unavailable, runId);
}
