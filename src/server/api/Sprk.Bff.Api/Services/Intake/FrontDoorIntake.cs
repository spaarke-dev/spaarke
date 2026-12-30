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

    /// <summary>The door's run pass (task 022: the run-start code is <see cref="IntakeRunStarter"/>'s, shared with the Console door).</summary>
    private static readonly IntakeRunPass Pass = new("Front Door", PassKey, EnqueuedMarker);

    private readonly IntakeRunStore _store;
    private readonly IntakeRunStarter _starter;
    private readonly IntakeSubjectClassifier _classifier;
    private readonly ILogger<FrontDoorIntake> _logger;

    public FrontDoorIntake(
        IntakeRunStore store, JobSubmissionService jobs, IntakeSubjectClassifier classifier, TimeProvider time, ILogger<FrontDoorIntake> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _classifier = classifier ?? throw new ArgumentNullException(nameof(classifier));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _starter = new IntakeRunStarter(store, jobs, time, logger);
    }

    /// <summary>The deterministic key of the door's enqueue (ADR-004): the job's idempotency key and the marker's value.</summary>
    public static string EnqueueKey(Guid requestId) => IntakeRunStarter.EnqueueKey(requestId, PassKey);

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
            var started = await _starter.CreateAndSendAsync(
                Pass, requestId, [.. subjectIds, .. listed], seed, initiatedBy: null, run => SameSubjects(run, subjectIds), correlation, ct)
                .ConfigureAwait(false);
            if (started.Outcome == IntakeRunStartOutcome.Accepted)
            {
                _logger.LogInformation(
                    "Front Door submit: request {RequestId} run {RunId} started with {SubjectCount} subjects, {ListedCount} listed, {CachedCount} classified, {AssertedCount} asserted, {NoteCount} notes",
                    requestId, runId, subjectIds.Count, listed.Count, classifications.Count, asserted.Count, reasons.Count);
            }

            return FromStart(started);
        }
        catch (Exception ex)
        {
            // Ids and the exception type only (ADR-015). A fault before the run's create was attempted holds nothing (the starter holds a
            // run whose create was attempted, 021a finding 2).
            _logger.LogWarning("Front Door submit: request {RequestId} run {RunId}: the submit faulted ({ExceptionType})",
                requestId, runId, ex.GetType().Name);
            return FrontDoorSubmitResult.Unavailable(runId);
        }
    }

    /// <summary>
    /// The same request submitted again: the same subject set returns the same run (the starter makes it current and sends it if it still
    /// awaits its first send); any other set is refused.
    /// </summary>
    private async Task<FrontDoorSubmitResult> ResubmitAsync(
        Guid requestId, Guid runId, IntakeRunSnapshot existing, IReadOnlyList<Guid> subjectIds, string correlation, CancellationToken ct) =>
        FromStart(await _starter.ResubmitAsync(Pass, requestId, runId, existing, run => SameSubjects(run, subjectIds), correlation, ct).ConfigureAwait(false));

    /// <summary>True when the run was started with exactly this subject set (order-insensitive).</summary>
    private static bool SameSubjects(IntakeRunSnapshot run, IReadOnlyList<Guid> subjectIds) =>
        run.State.SubjectDocumentIds is { } stored && stored.ToHashSet().SetEquals(subjectIds);

    private static FrontDoorSubmitResult FromStart(IntakeRunStartResult started) =>
        started.Outcome switch
        {
            IntakeRunStartOutcome.Accepted => FrontDoorSubmitResult.Accepted(started.RunId),
            IntakeRunStartOutcome.AlreadySubmitted => FrontDoorSubmitResult.AlreadySubmitted(started.RunId),
            IntakeRunStartOutcome.OwnerUnresolved => FrontDoorSubmitResult.OwnerUnresolved(started.RunId),
            _ => FrontDoorSubmitResult.Unavailable(started.RunId),
        };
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
