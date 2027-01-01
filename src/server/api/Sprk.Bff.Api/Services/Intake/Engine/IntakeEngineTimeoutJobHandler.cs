using System.Diagnostics;
using System.Text.Json;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Intake.Engine;

/// <summary>
/// The hard timeout of an engine dispatch (spaarke-intake-pipeline-r1 task 014, FR-09, NFR-05; ADR-052: a scheduled Service Bus
/// message handled by an <see cref="IJobHandler"/>, no timer service). The dispatcher schedules one per request, before it sends the
/// request; when it fires and the run is STILL awaiting that exact dispatch, the run is HELD with <see cref="IntakeEngineCodes.Timeout"/>
/// ("engine timeout") and admin-attention text, and its request stage is left as it was (spec NFR-05: held, not Failed; an
/// administrator re-drives the run, which dispatches the step again under a new attempt). A REPAIR step
/// (<see cref="IntakeEngineOperations.IsRepairStep"/>, task 015b) is the exception: a repair of a first pass that already stands never
/// holds the run, so its timeout records <see cref="IntakeEngineResultKinds.RepairSkipped"/> (<c>repair_skipped:timeout</c>) and continues it.
/// </summary>
/// <remarks>
/// <para><b>Only a waiting run times out.</b> A completion that was handled first cleared the wait, so the timeout of a dispatch that
/// finished, was superseded by a later attempt or operation, or belongs to a run that is already terminal or held changes nothing:
/// <see cref="IntakeRunStore.StopAwaitedStepAsync"/> applies only while the run awaits the dispatch named by the message and is not
/// already held. The reverse race (a completion arriving after the timeout) finds a run that no longer awaits the dispatch and is a
/// no-op in the completion handler.</para>
/// <para>Registered as an <see cref="IJobHandler"/> on the BFF jobs queue (<c>sdap-jobs</c>): the timeout is the BFF's own message.
/// A run a live delivery holds is retried by the normal back-off; the message never writes under another delivery's claim.</para>
/// <para>ADR-015: ids and closed codes only; the stored message is "engine timeout".</para>
/// </remarks>
public sealed class IntakeEngineTimeoutJobHandler : IJobHandler
{
    private const string TimeoutMessage = "engine timeout";

    private static readonly JsonSerializerOptions PayloadJson = IntakeEngineJson.Options;

    private readonly IntakeRunStore _store;
    private readonly JobSubmissionService _jobs;
    private readonly ILogger<IntakeEngineTimeoutJobHandler> _logger;

    public IntakeEngineTimeoutJobHandler(IntakeRunStore store, JobSubmissionService jobs, ILogger<IntakeEngineTimeoutJobHandler> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobType => IntakeEngineJobTypes.Timeout;

    /// <summary>The scheduled message of one dispatch: ids only, the run's correlation id carried end to end (NFR-06).</summary>
    public static JobContract CreateJob(IntakeEngineDispatchId id, string correlationId, DateTimeOffset createdAt) => new()
    {
        JobId = id.JobIdFor(IntakeEngineJobTypes.Timeout),
        JobType = IntakeEngineJobTypes.Timeout,
        SubjectId = id.RunId.ToString("D"),
        CorrelationId = correlationId,
        IdempotencyKey = id.TimeoutKey,
        CreatedAt = createdAt,
        Payload = JsonSerializer.SerializeToDocument(new IntakeEngineTimeoutPayload(id.Operation, id.RunId, id.DispatchAttempt), PayloadJson),
    };

    /// <summary>
    /// The scheduled message of one dispatch under another timeout job type (specialist-legal-agents-contracts-r2 task 014: the contract
    /// agents' <see cref="ContractEngineJobTypes.Timeout"/>, handled by their own handler). Same payload and shape as the three-argument
    /// overload, which stays the intake path unchanged; the job id and the idempotency key carry the job type.
    /// </summary>
    internal static JobContract CreateJob(IntakeEngineDispatchId id, string correlationId, DateTimeOffset createdAt, string jobType) =>
        jobType == IntakeEngineJobTypes.Timeout
            ? CreateJob(id, correlationId, createdAt)
            : new()
            {
                JobId = id.JobIdFor(jobType),
                JobType = jobType,
                SubjectId = id.RunId.ToString("D"),
                CorrelationId = correlationId,
                IdempotencyKey = id.TimeoutKeyFor(jobType),
                CreatedAt = createdAt,
                Payload = JsonSerializer.SerializeToDocument(new IntakeEngineTimeoutPayload(id.Operation, id.RunId, id.DispatchAttempt), PayloadJson),
            };

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var id = ParsePayload(job.Payload);
        if (id is null)
        {
            _logger.LogError("Engine timeout job {JobId}: the payload is not a valid dispatch", job.JobId);
            return JobOutcome.Poisoned(job.JobId, JobType, "Invalid job payload: a dispatch (operation, runId, dispatchAttempt) is required", job.Attempt, stopwatch.Elapsed);
        }

        var dispatch = id.Value;

        // Defence in depth: the envelope accepts the whole operation union, but this handler's timeouts are intake's. Another kind of run's
        // timeout is refused before any run is read (poisoned with a closed code, as an invalid payload is).
        if (!IntakeEngineOperations.IsKnown(dispatch.Operation))
        {
            _logger.LogError("Engine timeout job {JobId}: the operation is not an intake operation ({Code})", job.JobId, IntakeEngineCodes.NotAnIntakeOperation);
            return JobOutcome.Poisoned(job.JobId, JobType, IntakeEngineCodes.NotAnIntakeOperation, job.Attempt, stopwatch.Elapsed);
        }

        using var scope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = job.CorrelationId,
            ["JobId"] = job.JobId,
            ["RunId"] = dispatch.RunId,
            ["Operation"] = dispatch.Operation,
            ["DispatchAttempt"] = dispatch.DispatchAttempt,
        });

        var run = await _store.ReadRunAsync(dispatch.RunId, ct).ConfigureAwait(false);
        if (run is null || run.JobType != (int)ProcessingJobType.IntakeRun
            || IntakeRunStore.IsWorkflowRun(run.RequestId, run.HarnessKey))
        {
            _logger.LogInformation("Intake run {RunId}: not an existing intake run; the engine timeout changes nothing", dispatch.RunId);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        // The awaited step that runs this dispatch (task 015b-3a); the store checks it again on its own read. No such step: not this wait.
        var awaitedStep = run.State.AwaitedStepFor(dispatch);
        if (awaitedStep is null)
        {
            // An earlier delivery recorded this repair's skip and died before the continuation was sent: finish it.
            if (!IntakeRunStore.IsTerminalStatus(run.Status) && !run.State.Markers.ContainsKey(dispatch.ContinuationMarker)
                && run.State.Steps.Any(r => r.Value.Kind == IntakeEngineResultKinds.RepairSkipped && run.State.StepRunsDispatch(r.Key, dispatch)
                    && r.Value.Reference == IntakeEngineRepairSkips.TokenFor(IntakeEngineCodes.Timeout)))
            {
                await IntakeEngineCompletionJobHandler.ContinueAsync(_store, _jobs, run, dispatch, ct).ConfigureAwait(false);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }

            _logger.LogInformation(
                "Intake run {RunId}: not awaiting {Operation} attempt {DispatchAttempt}; the engine timeout changes nothing",
                dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        if (IntakeEngineOperations.IsRepairStep(awaitedStep))
        {
            // Task 015b: a repair of a first pass that already stands never holds the run: the skip is recorded and the run continues.
            var skip = new IntakeHarnessResultReference
            {
                Kind = IntakeEngineResultKinds.RepairSkipped,
                Reference = IntakeEngineRepairSkips.TokenFor(IntakeEngineCodes.Timeout),
            };
            if (!await _store.RecordExternalStepResultAsync(dispatch.RunId, awaitedStep, skip, ct, expectedExecutionId: dispatch.Key, acceptUnrecordedExecution: true).ConfigureAwait(false))
            {
                // Changed since the read (a completion recorded, a hold, another delivery): decide again on the stored state.
                _logger.LogInformation("Intake run {RunId}: the run changed while the repair's timeout was recorded; it is decided again", dispatch.RunId);
                return JobOutcome.Failure(job.JobId, JobType, "the run changed while the repair timeout was recorded", job.Attempt, stopwatch.Elapsed);
            }

            _logger.LogWarning(
                "Intake run {RunId}: no completion for the repair {Operation} attempt {DispatchAttempt} within the hard timeout; the repair is skipped ({Token}) and the first pass stands",
                dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, skip.Reference);
            await IntakeEngineCompletionJobHandler.ContinueAsync(_store, _jobs, run, dispatch, ct).ConfigureAwait(false);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        var stop = new IntakeExternalStop(
            IntakeExternalStopKind.Hold, IntakeEngineOperations.StageOf(dispatch.Operation), IntakeEngineCodes.Timeout, TimeoutMessage);
        var result = await _store.StopAwaitedStepAsync(dispatch.RunId, awaitedStep, dispatch.Key, acceptUnrecordedExecution: true, stop, ct).ConfigureAwait(false);
        switch (result)
        {
            case IntakeExternalWriteResult.Written:
                _logger.LogWarning(
                    "Intake run {RunId}: no completion for {Operation} attempt {DispatchAttempt} within the hard timeout; the run is held for an administrator ({Code})",
                    dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, IntakeEngineCodes.Timeout);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);

            case IntakeExternalWriteResult.Busy:
                // Another delivery holds the run (the orchestrator is mid-step): the normal back-off tries again.
                _logger.LogInformation("Intake run {RunId}: held by a live delivery; the engine timeout is retried", dispatch.RunId);
                return JobOutcome.Failure(job.JobId, JobType, "the run is held by another delivery", job.Attempt, stopwatch.Elapsed);

            default:
                _logger.LogInformation(
                    "Intake run {RunId}: not awaiting {Operation} attempt {DispatchAttempt}; the engine timeout changes nothing",
                    dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }
    }

    private static IntakeEngineDispatchId? ParsePayload(JsonDocument? payload)
    {
        if (payload is null || payload.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            var parsed = payload.RootElement.Deserialize<IntakeEngineTimeoutPayload>(PayloadJson);
            if (parsed is null || parsed.Operation is null)
            {
                return null;
            }

            var id = new IntakeEngineDispatchId(parsed.RunId, parsed.Operation, parsed.DispatchAttempt);
            return id.IsValid ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
