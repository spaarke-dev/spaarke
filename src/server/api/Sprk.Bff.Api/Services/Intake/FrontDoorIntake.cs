using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// The Front Door door's trigger (spaarke-intake-pipeline-r1 task 021a, FR-13 a/b): the FIRST document uploaded to an NDA Assessment
/// request created through the Legal Front Door starts that request's one intake run.
/// </summary>
/// <remarks>
/// <para><b>Trigger (owner decision 2026-12-02, option A).</b> The SPA creates the request first and uploads its document through a
/// separate route, so the run is started by the upload (<c>ExternalProjectDataEndpoints.UploadDocumentForParent</c>, service-request
/// parent only), never by the create. A request that never gets a document is not enqueued: it stays at intake stage Submitted with no
/// run and nothing Failed (amended criterion 2).</para>
/// <para><b>Order.</b> The run row first (<see cref="IntakeRunStore.CreateRunAsync"/>, deterministic id from
/// <see cref="PassKey"/>, the uploaded document as its content), then the <see cref="IntakeRunJobHandler.CreateJob"/> send through the
/// ADR-004 <see cref="JobSubmissionService"/>, then the <see cref="EnqueuedMarker"/> marker (<c>intake-run:{requestId}:frontdoor</c>).
/// The marker is written after the send (task 014's pattern): a crash in between costs one harmless extra job on the next upload, never
/// a lost run.</para>
/// <para><b>Once per request.</b> Nothing is enqueued unless the request is an NDA Assessment on the Front Door channel at stage Submitted
/// with no current run, and its run does not already carry the marker, a hold, a claim or a status past Pending. So a retried upload or a
/// second document enqueues nothing new.</para>
/// <para><b>A failed send holds the run</b> (main-session decision 2026-12-02): status stays Pending, the state is held at Receive with
/// <see cref="IntakeRunCodes.EnqueueFailed"/> and admin-attention text, through the store's own claim and fenced write (the hold the
/// orchestrator writes), so the run re-drive (task 023, <c>requireHeld: true</c>) recovers it. A run another delivery already claimed is
/// not held (the message did arrive).</para>
/// <para><b>Never throws.</b> Every failure is logged with ids and codes only (ADR-015) and the upload's HTTP response is unchanged.</para>
/// <para><b>Kill switch</b>: the existing <c>IntakePipeline:Doors:FrontDoor</c> (<see cref="IntakePipelineOptions.IsDoorEnabled"/>).
/// Off: no intake columns at create (<see cref="IntakeColumnsFor"/>) and no enqueue, so the create and the upload behave as before.</para>
/// <para>§11: <i>Existing</i> - <see cref="IntakeRunStore"/> (run create, claim, marker) and <see cref="IntakeApprovalService"/>'s
/// enqueue-then-mark continuation. <i>Extension</i> - the store holds no door policy (which request, which channel, when), and the approval
/// service continues a run that exists; the door's gate and its order belong to the door, as 013 left them ("doors: CreateRunAsync +
/// CreateJob; door-off check"). <i>Cost of doing nothing</i> - a Front Door NDA submission never becomes a run (FR-13, success criterion 4).</para>
/// </remarks>
public class FrontDoorIntake
{
    /// <summary>The door's name in <c>IntakePipeline:Doors</c> (the kill-switch key).</summary>
    public const string DoorName = "FrontDoor";

    /// <summary>The pass key of the Front Door run: <see cref="IntakeRunStore.RunIdFor"/>(request, this) names it.</summary>
    public const string PassKey = "frontdoor";

    /// <summary>The run state marker written once the run's first job was sent.</summary>
    public const string EnqueuedMarker = "frontdoor-enqueued";

    /// <summary><c>sprk_requesttype</c> NDA Assessment (<c>ExternalDataService.ServiceRequestTypes</c>): the only type the door starts.</summary>
    public const int NdaRequestType = 100000000;

    /// <summary>How long the hold write may take after a failed send (its own budget: the send's token may be the one that ran out).</summary>
    private static readonly TimeSpan HoldBudget = TimeSpan.FromSeconds(15);

    private readonly IntakeRunStore _store;
    private readonly JobSubmissionService _jobs;
    private readonly IOptionsMonitor<IntakePipelineOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<FrontDoorIntake> _logger;

    public FrontDoorIntake(
        IntakeRunStore store, JobSubmissionService jobs, IOptionsMonitor<IntakePipelineOptions> options, TimeProvider time,
        ILogger<FrontDoorIntake> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The deterministic key of the door's enqueue (ADR-004): the job's idempotency key and the marker's value.</summary>
    public static string EnqueueKey(Guid requestId) => $"intake-run:{requestId:N}:{PassKey}";

    /// <summary>
    /// The intake columns the Front Door create writes: stage Submitted, channel Front Door and the channel's "send email updates"
    /// default, for an NDA Assessment while the door is on; null otherwise (the create is then exactly as before).
    /// </summary>
    public static ExternalDataService.ServiceRequestIntakeColumns? IntakeColumnsFor(int requestType, IntakePipelineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return requestType == NdaRequestType && options.IsDoorEnabled(DoorName)
            ? new ExternalDataService.ServiceRequestIntakeColumns(
                IntakeRequestStages.Submitted, IntakeChannels.FrontDoor, IntakeChannels.DefaultSendEmailUpdates(IntakeChannels.FrontDoor))
            : null;
    }

    /// <summary>
    /// Called after a document was created (and its indexing queued) on a service request. Starts the request's Front Door run when
    /// this is its first content; otherwise does nothing. Never throws.
    /// </summary>
    public virtual async Task OnDocumentUploadedAsync(Guid requestId, Guid documentId, string? correlationId, CancellationToken ct)
    {
        try
        {
            await StartRunOnceAsync(requestId, documentId, correlationId, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Defensive: every step below handles its own failure. Ids and the exception type only (ADR-015).
            _logger.LogWarning("Front Door intake: request {RequestId} document {DocumentId}: the trigger failed ({ExceptionType}); the upload stands",
                requestId, documentId, ex.GetType().Name);
        }
    }

    private async Task StartRunOnceAsync(Guid requestId, Guid documentId, string? correlationId, CancellationToken ct)
    {
        if (!_options.CurrentValue.IsDoorEnabled(DoorName))
        {
            _logger.LogInformation("Front Door intake: the door is switched off; request {RequestId} is not enqueued", requestId);
            return;
        }

        var request = await _store.ReadRequestAsync(requestId, ct).ConfigureAwait(false);
        if (request is null
            || request.RequestType != NdaRequestType
            || request.Channel != IntakeChannels.FrontDoor
            || request.IntakeStage != IntakeRequestStages.Submitted
            || request.CurrentRunId is not null)
        {
            // Not a Front Door NDA request waiting for its first run (another type, another door, the door was off at create, or the
            // run already started): nothing to do.
            return;
        }

        var runId = IntakeRunStore.RunIdFor(requestId, PassKey);
        var key = EnqueueKey(requestId);
        var existing = await _store.ReadRunAsync(runId, ct).ConfigureAwait(false);
        if (existing is not null && !AwaitsItsFirstSend(existing, requestId))
        {
            _logger.LogInformation("Front Door intake: request {RequestId} run {RunId} was already enqueued; nothing new is sent", requestId, runId);
            return;
        }

        var correlation = string.IsNullOrWhiteSpace(correlationId) ? runId.ToString("D") : correlationId;
        if (existing is null)
        {
            try
            {
                await _store.CreateRunAsync(requestId, PassKey, [documentId], correlation, initiatedBy: null, ct).ConfigureAwait(false);
            }
            catch (IntakeRunOwnerRefusedException ex)
            {
                // Nothing was written: the request stays Submitted with no run (an administrator sees it in the request list).
                _logger.LogWarning("Front Door intake: request {RequestId} run {RunId} not created: no owner resolved ({ReasonCode})",
                    requestId, runId, ex.RefusalCode);
                return;
            }
        }

        var job = IntakeRunJobHandler.CreateJob(requestId, runId, correlation);
        job.IdempotencyKey = key;
        try
        {
            await _jobs.SubmitJobAsync(job, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Front Door intake: request {RequestId} run {RunId}: the job could not be sent ({ExceptionType}); holding the run ({ReasonCode})",
                requestId, runId, ex.GetType().Name, IntakeRunCodes.EnqueueFailed);
            await HoldUnsentRunAsync(requestId, runId).ConfigureAwait(false);
            return;
        }

        try
        {
            await _store.MarkContinuationEnqueuedAsync(runId, EnqueuedMarker, key, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The job was sent: a missing marker costs at most one harmless extra job on a later upload (the run is idempotent).
            _logger.LogWarning("Front Door intake: request {RequestId} run {RunId}: enqueued, but the marker was not written ({ExceptionType})",
                requestId, runId, ex.GetType().Name);
            return;
        }

        _logger.LogInformation("Front Door intake: request {RequestId} run {RunId} enqueued", requestId, runId);
    }

    /// <summary>
    /// True when the existing run is this request's intake run and no job of it is known to have been sent or worked on: Pending, no
    /// stage completed, not held, not claimed, no marker. Only such a run is sent (again).
    /// </summary>
    private static bool AwaitsItsFirstSend(IntakeRunSnapshot run, Guid requestId) =>
        run.RequestId == requestId
        && run.JobType == (int)ProcessingJobType.IntakeRun
        && run.Status == (int)ProcessingJobStatus.Pending
        && run.State.Completed.Count == 0
        && run.State.Held is null
        && run.State.Claim is null
        && !run.State.Markers.ContainsKey(EnqueuedMarker);

    /// <summary>
    /// The failed send's hold: through the store's own claim and fenced write, as the orchestrator holds a run. Skipped when the run is no
    /// longer waiting for its first send (a delivery arrived after all). A failure here is logged; the run then stays Pending and the next
    /// upload to the request sends it.
    /// </summary>
    private async Task HoldUnsentRunAsync(Guid requestId, Guid runId)
    {
        using var budget = new CancellationTokenSource(HoldBudget);
        try
        {
            var run = await _store.ReadRunAsync(runId, budget.Token).ConfigureAwait(false);
            if (run is null || !AwaitsItsFirstSend(run, requestId))
            {
                return;
            }

            var owner = IntakeRunStore.ClaimOwner(Guid.NewGuid());
            if (await _store.TryClaimAsync(run, owner, budget.Token).ConfigureAwait(false) is null)
            {
                _logger.LogInformation("Front Door intake: run {RunId} was claimed by a delivery; not held", runId);
                return;
            }

            await _store.WriteRunAsync(
                runId,
                owner,
                s => s.Held = new IntakeRunHold(IntakeRunStage.Receive.ToString(), IntakeRunCodes.EnqueueFailed, _time.GetUtcNow()),
                new Dictionary<string, object>
                {
                    [IntakeRunStore.RunCurrentStage] = IntakeRunStage.Receive.ToString(),
                    [IntakeRunStore.RunErrorCode] = IntakeRunCodes.EnqueueFailed,
                    [IntakeRunStore.RunErrorMessage] = IntakeRunJobHandler.AttentionText(runId, IntakeRunStage.Receive, IntakeRunCodes.EnqueueFailed, null),
                },
                release: true,
                budget.Token).ConfigureAwait(false);
            _logger.LogWarning("Front Door intake: run {RunId} held at {Stage} ({ReasonCode})", runId, IntakeRunStage.Receive, IntakeRunCodes.EnqueueFailed);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Front Door intake: run {RunId}: the hold after a failed send was not written ({ExceptionType})", runId, ex.GetType().Name);
        }
    }
}
