using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// ADR-004 job handler for <see cref="JobTypeName"/> (spaarke-intake-pipeline-r1 task 013, spec FR-07, NFR-01, NFR-06,
/// NFR-08): drives one intake run (<c>sprk_processingjob</c>, job type 7) through Receive, Store, Classify, Route, Analyse,
/// Build, Persist, Approve, Return and Record, with the run row as the state machine (design §4, ADR-052 written reason).
/// </summary>
/// <remarks>
/// <para><b>Step 0, the invoice pipeline's rules copied (design §3.3; <c>InvoiceSubmissionProcessingJobHandler</c> is not
/// edited).</b> (a) the payload <c>{requestId, runId}</c>, ids only (invalid: Poisoned); (b) the re-read: a missing run is a
/// no-op Success, a row that is not this request's intake run is Poisoned without a write; (c) <b>terminal first</b>: a
/// Completed, Failed or Cancelled run is a no-op Success; (d) the <b>atomic claim</b> (<see cref="IntakeRunStore.TryClaimAsync"/>,
/// a write conditional on the row version read; never <c>IIdempotencyService</c> alone): a delivery that cannot take
/// it writes nothing and returns Failure (Poisoned on the final delivery; a refusal on the row version with no live claim, the
/// sender's own marker write, is re-read and retried once first, #3688); the holder refreshes the claim during every long
/// await (<see cref="WhileHeartbeatingAsync{T}"/>, review F1), so the same message redelivered mid AI call cannot take the
/// run over while the first delivery is alive; (e) the kill switch is read after the terminal
/// rule, before the harness is called; (f) <b>resume from stored state</b>: each stage's result is stored on the run
/// before the run advances, and a stage or harness step whose result is stored is never run again (FR-07a).</para>
/// <para><b>Write order.</b> Status In Progress ("Processing") is written at Receive, before any AI call. A marker is
/// written before every create or send another task plugs in (triage Work Item 016, approval Work Item 017, door return
/// 021/043, status email 020), with a deterministic key the step is idempotent on. The terminal status (Completed or
/// Failed) is the LAST write of a run, in the same write that releases the claim.</para>
/// <para><b>Held.</b> A run that needs an administrator (harness switched off, AI switched off, no door return, the final
/// delivery failed) keeps status In Progress, gets admin-attention text in <c>sprk_errorcode</c>/<c>sprk_errormessage</c>
/// (codes and ids only) and the job is Poisoned (dead-lettered, monitored). It is never Completed or Failed; replaying or
/// re-driving it resumes from the stored state (FR-07d, NFR-08).</para>
/// <para><b>Waiting.</b> An external harness step (engine job) and the approval are waits, not deliveries held open: the
/// run records what it waits for and the job ends Success. The engine completion (task 014) and the approval endpoint
/// (task 017) store their result and enqueue <see cref="CreateJob"/> to continue the run.</para>
/// <para><b>Logging (ADR-015, NFR-06).</b> Every log line is inside a scope carrying the job's <c>CorrelationId</c>, the run
/// and request ids; lines carry ids, stage names and codes only — never document text, classification reasoning or plan
/// content.</para>
/// <para><b>Run record.</b> When intake runs are recorded (<see cref="IntakeRunRecording"/>), the run is written to
/// <c>sprk_playbookrun</c> as Running once Receive is complete, and as ended after its terminal write. Nothing here waits for it longer
/// than its own limits, or depends on it. A hold is not an end.</para>
/// <para>§11: <i>Existing</i> - <c>InvoiceSubmissionProcessingJobHandler</c> / <c>InvoiceSubmissionRerunJobHandler</c>
/// (reuse-scan row 1). <i>Extension</i> - invoice-typed throughout and frozen until eBilling UAT; the generic framework
/// (<see cref="IJobHandler"/>, <see cref="JobContract"/>) is reused as is. <i>Cost of doing nothing</i> - Front Door,
/// Console and email requests are never processed: no stage advances and nothing reaches Awaiting approval (FR-07,
/// success criterion 4).</para>
/// </remarks>
public sealed class IntakeRunJobHandler : IJobHandler
{
    public const string JobTypeName = "IntakeRun";

    /// <summary><c>sprk_servicerequest.sprk_requesttype</c> option → routing token (the <c>intake-harness</c> Binding's consumer code).</summary>
    internal static readonly IReadOnlyDictionary<int, string> RequestTypeTokens = new Dictionary<int, string>
    {
        [100000000] = "nda",
        [100000001] = "invention-submission",
        [100000002] = "policy-question",
        [100000003] = "trademark-search",
        [100000004] = Harnesses.Docketing.DocketingIntakeHarness.HarnessKey,
    };

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    private readonly IntakeRunStore _store;
    private readonly IntakeHarnessRegistry _registry;
    private readonly IntakeSubjectClassifier _classifier;
    private readonly IEnumerable<IIntakeDoorReturn> _doors;
    private readonly IOptionsMonitor<IntakePipelineOptions> _options;
    private readonly SignalEvaluationTrigger _signals;
    private readonly TimeProvider _time;
    private readonly ILogger<IntakeRunJobHandler> _logger;
    private readonly IntakeRunRecording _record;

    /// <param name="recorder">The run record's writer, or null where it is not registered: then no run is recorded.</param>
    public IntakeRunJobHandler(
        IntakeRunStore store,
        IntakeHarnessRegistry registry,
        IntakeSubjectClassifier classifier,
        IEnumerable<IIntakeDoorReturn> doors,
        IOptionsMonitor<IntakePipelineOptions> options,
        SignalEvaluationTrigger signals,
        TimeProvider time,
        ILogger<IntakeRunJobHandler> logger,
        DurableRunRecorder? recorder = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _classifier = classifier ?? throw new ArgumentNullException(nameof(classifier));
        _doors = doors ?? throw new ArgumentNullException(nameof(doors));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _signals = signals ?? throw new ArgumentNullException(nameof(signals));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _record = new IntakeRunRecording(recorder, _store, _time, _logger);
    }

    public string JobType => JobTypeName;

    /// <summary>
    /// The job that starts or continues a run: ids only, the request's correlation id carried end to end (NFR-06). Used by
    /// the doors, the engine completion (014) and the approval endpoint (017). Each enqueue is a new job (a new claim
    /// owner); the run, not the message, is what is idempotent.
    /// </summary>
    public static JobContract CreateJob(Guid requestId, Guid runId, string correlationId) => new()
    {
        JobType = JobTypeName,
        SubjectId = runId.ToString("D"),
        CorrelationId = correlationId,
        IdempotencyKey = $"intake-run-{runId:N}",
        Payload = JsonSerializer.SerializeToDocument(new IntakeRunJobPayload(requestId, runId), PayloadJson),
    };

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var payload = ParsePayload(job.Payload);
        using var scope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = job.CorrelationId,
            ["JobId"] = job.JobId,
            ["RunId"] = payload?.RunId,
            ["RequestId"] = payload?.RequestId,
        });

        if (payload is null)
        {
            _logger.LogError("Intake run job {JobId}: the payload is missing or has no requestId/runId", job.JobId);
            return JobOutcome.Poisoned(job.JobId, JobType, "Invalid job payload: requestId and runId are required", job.Attempt, stopwatch.Elapsed);
        }

        // The claim owner is THIS delivery, not the job: a redelivery of the same message (lock lost while this delivery
        // still runs) must not pass this delivery's fence. IntakeRunStore.ClaimOwner keeps the job id for the takeover rule.
        var delivery = new Delivery(job, payload.RequestId, payload.RunId, IntakeRunStore.ClaimOwner(job.JobId), stopwatch);

        // Step 0 and the way out are the runner core's (task 063d); every read, write, log line and outcome is intake's.
        return await DurableRunDelivery.ProcessAsync(
            new DurableRunDeliverySteps<IntakeRunSnapshot, IntakeRunState>
            {
                Read = token => _store.ReadRunAsync(payload.RunId, token),
                RefuseRow = run =>
                {
                    if (run.JobType == (int)ProcessingJobType.IntakeRun && run.RequestId == payload.RequestId)
                    {
                        return null;
                    }

                    // Never touch a row that is not this request's intake run (FR-06b: Office rows share the table).
                    _logger.LogError("Intake run job {JobId}: row {RunId} is not an intake run of request {RequestId}", job.JobId, payload.RunId, payload.RequestId);
                    return JobOutcome.Poisoned(job.JobId, JobType, "the run is not an intake run of the request", job.Attempt, stopwatch.Elapsed);
                },
                IsTerminal = run => IntakeRunStore.IsTerminalStatus(run.Status),
                HasRowVersion = run => run.RowVersion is not null,
                IsClaimedByAnother = run => _store.IsClaimedByAnother(run, delivery.Owner),
                TryClaim = (run, token) => _store.TryClaimAsync(run, delivery.Owner, token),
                Run = (state, token) => RunStagesAsync(delivery, state, token),
                Release = () => _store.ReleaseClaimAsync(payload.RunId, delivery.Owner, CancellationToken.None),
                IsClaimLost = ex => ex is IntakeClaimLostException,
                FaultCode = ex =>
                {
                    var code = ex switch
                    {
                        AgreementAiException ai => ai.ReasonCode,
                        IntakeTriageTriggerNotQueuedException => IntakeRunCodes.TriageTriggerNotQueued,
                        IntakeApprovalTriggerNotQueuedException => IntakeRunCodes.ApprovalTriggerNotQueued,
                        IntakeStatusEmailNotSentException => IntakeRunCodes.StatusEmailUnavailable,
                        _ => IntakeRunCodes.ProcessingFailed,
                    };
                    _logger.LogError("Intake run {RunId} failed at a transient step ({ExceptionType}, {ReasonCode})", payload.RunId, ex.GetType().Name, code);
                    return code;
                },

                // The final delivery: hold with admin-attention text and dead-letter; never Completed, never Failed (FR-07d).
                Hold = async (code, token) =>
                    await HoldAsync(delivery, StageOf(await _store.ReadRunAsync(payload.RunId, token).ConfigureAwait(false)), IntakeRunCodes.Exhausted, code, token)
                        .ConfigureAwait(false),
                Gone = () =>
                {
                    _logger.LogInformation("Intake run {RunId} no longer exists; nothing to do", payload.RunId);
                    return Done(delivery);
                },
                AlreadyTerminal = run =>
                {
                    _logger.LogInformation("Intake run {RunId} is already terminal ({Status}); nothing to do", payload.RunId, run.Status);
                    return Done(delivery);
                },
                Busy = reason => Busy(delivery, reason),
                TryAgain = code => JobOutcome.Failure(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed),
                HoldNotWritten = writeFault =>
                {
                    _logger.LogError("Intake run {RunId}: the hold could not be recorded ({ExceptionType})", payload.RunId, writeFault.GetType().Name);
                    return JobOutcome.Poisoned(job.JobId, JobType, IntakeRunCodes.Exhausted, job.Attempt, stopwatch.Elapsed);
                },
                ClaimedOnReread = () =>
                    _logger.LogInformation("Intake run {RunId}: written since it was read, with no live claim; claimed on the re-read", payload.RunId),
                ReleaseFailed = ex =>
                    _logger.LogWarning("Intake run {RunId}: the claim could not be released ({ExceptionType}); it expires on its own", payload.RunId, ex.GetType().Name),
            },
            job.IsFinalDelivery,
            ct).ConfigureAwait(false);
    }

    private async Task<JobOutcome> RunStagesAsync(Delivery d, IntakeRunState state, CancellationToken ct)
    {
        var request = await _store.ReadRequestAsync(d.RequestId, ct).ConfigureAwait(false);
        if (request?.IntakeStage is null)
        {
            // Not an intake request (missing, or an ontology outbound row with no stage): never processed.
            return await FailAsync(d, IntakeRunStage.Receive, IntakeRunCodes.NotAnIntakeRequest, ct).ConfigureAwait(false);
        }

        // 1. Receive: "Processing" before any AI call, then the request points at this run.
        if (!state.IsCompleted(IntakeRunStage.Receive))
        {
            var startedAt = _time.GetUtcNow();
            await WriteAsync(d, IntakeRunStage.Receive, null, ct, new Dictionary<string, object>
            {
                [IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.InProgress),
                [IntakeRunStore.RunStarted] = startedAt.UtcDateTime,
                [IntakeRunStore.RunStages] = StagesJson,
            }).ConfigureAwait(false);
            await _store.WriteRequestStageAsync(d.RequestId, d.RunId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, ct).ConfigureAwait(false);
            if (request.IntakeStage == IntakeRequestStages.NeedsTriage)
            {
                // An earlier run's triage item is out of date now: it is judged again (and closes) before this run can raise its own, whose
                // lines an open item would not take over. Best effort: the nightly pass closes it too.
                await _signals.EnqueueAsync(SignalTriggerKind.IntakeNeedsTriage, IntakeRunStore.RequestEntity, d.RequestId, d.RequestId, d.Job.CorrelationId, ct)
                    .ConfigureAwait(false);
            }

            state = await WriteAsync(d, IntakeRunStage.Receive, s => s.MarkCompleted(IntakeRunStage.Receive), ct).ConfigureAwait(false);

            // Every document the run can read: Classify picks the subjects from these.
            await _record.RecordStartAsync(
                d.RequestId, d.RunId, startedAt, request.RequestType,
                state.ContentDocumentIds.Concat(FixedSubjects(state) ?? []).Distinct().ToList()).ConfigureAwait(false);
        }

        // 2. Store: the door filed the content and named it on the run; every id must be a live document of THIS request. Task 021c-1:
        // when the door fixed the subjects, those are what the run reads, so they are what is verified; the rest are only listed.
        if (!state.IsCompleted(IntakeRunStage.Store))
        {
            foreach (var documentId in FixedSubjects(state) ?? state.ContentDocumentIds)
            {
                if (!await _store.IsRequestContentAsync(d.RequestId, documentId, ct).ConfigureAwait(false))
                {
                    // Deleted, deactivated or re-filed since the door named it: a person decides (FR-10), the request is not
                    // left In review behind a Failed run.
                    _logger.LogWarning("Intake run {RunId}: content {DocumentId} is not a live document of the request", d.RunId, documentId);
                    return await TriageAsync(d, state, IntakeRunCodes.ContentInvalid, ct).ConfigureAwait(false);
                }
            }

            state = await WriteAsync(d, IntakeRunStage.Store, s => s.MarkCompleted(IntakeRunStage.Store), ct).ConfigureAwait(false);
        }

        // 3. Classify (AI). Stored before Route; a stored classification is never computed again (FR-07a). Task 021c-1: per document, one
        // write each (the last document's result goes in the write that completes the stage), and the subjects are settled here: the
        // door's fixed subjects are kept whatever the classifier says (owner Q1: the requester's tick wins, and a subject the classifier
        // does not rate as the request type's document is recorded as asserted); otherwise the classifier selects them (design §4).
        if (!state.IsCompleted(IntakeRunStage.Classify))
        {
            var fixedSubjects = FixedSubjects(state);
            var toClassify = (fixedSubjects ?? state.ContentDocumentIds).Distinct().ToList();
            var classifications = new Dictionary<Guid, IntakeClassification?>(state.Classifications ?? new Dictionary<Guid, IntakeClassification?>());
            if (toClassify.Count > 0)
            {
                await WriteAsync(d, IntakeRunStage.Classify, null, ct).ConfigureAwait(false);
            }

            // Owner decision 2026-12-10: an UNTYPED request (no sprk_requesttype; an unknown option is not untyped) has every document
            // classified by the agreement classifier, and its request type is inferred from subject 0 below.
            var untyped = request.RequestType is null;
            var requestType = RequestTypeToken(request);
            var pending = toClassify.Where(id => !classifications.ContainsKey(id)).ToList();
            var aiOff = false;
            for (var i = 0; i < pending.Count; i++)
            {
                var documentId = pending[i];
                IntakeClassification? classification;
                try
                {
                    classification = await ClassifyDocumentAsync(d, untyped, requestType, documentId, ct).ConfigureAwait(false);
                }
                catch (FeatureDisabledException) when (untyped)
                {
                    // An untyped request was promised no AI review: with agreement AI off a person decides (triage, stored below so a
                    // resumed run routes the same way); a typed request is held until AI is back.
                    aiOff = true;
                    break;
                }
                catch (FeatureDisabledException)
                {
                    return await HoldAsync(d, IntakeRunStage.Classify, IntakeRunCodes.AiDisabled, null, ct).ConfigureAwait(false);
                }

                classifications[documentId] = classification;
                if (i < pending.Count - 1)
                {
                    state = await WriteAsync(d, IntakeRunStage.Classify, s => (s.Classifications ??= new Dictionary<Guid, IntakeClassification?>())[documentId] = classification, ct)
                        .ConfigureAwait(false);
                }
            }

            // Owner decision 2026-12-10: subject 0 (the first fixed subject, else the first content document) names an untyped request's
            // type; the other subjects are then matched against it exactly as for a typed request (asserted when they are not of it).
            // With no inferred type, the triage code is decided HERE, at the threshold the inference used, and stored with the stage, so
            // Route never re-reads a threshold that may have changed. A subject 0 the inferred type's harness cannot review (NDA: .docx
            // only) is not inferred: it is never routed to a harness, a person decides (no_harness).
            string? inferredRequestType = null;
            string? untypedTriageCode = null;
            double? inferenceThreshold = null;
            if (untyped && aiOff)
            {
                untypedTriageCode = IntakeRunCodes.TriageNoHarness;
                _logger.LogInformation("Intake run {RunId}: untyped request; agreement AI is switched off, so no request type is inferred", d.RunId);
            }
            else if (untyped)
            {
                var inferFrom = fixedSubjects is { Count: > 0 } ? fixedSubjects[0] : state.ContentDocumentIds.Count > 0 ? state.ContentDocumentIds[0] : (Guid?)null;
                var inferClassification = inferFrom is { } inferId ? classifications.GetValueOrDefault(inferId) : null;
                var inference = await WhileHeartbeatingAsync(d, t => _classifier.InferRequestTypeAsync(inferClassification, t), ct).ConfigureAwait(false);
                inferenceThreshold = inference.Threshold;
                inferredRequestType = inference.RequestType;
                var notReviewable = false;
                if (inferredRequestType is { } inferredToken && inferFrom is { } reviewId
                    && !await WhileHeartbeatingAsync(d, t => _classifier.IsReviewableAsync(inferredToken, reviewId, t), ct).ConfigureAwait(false))
                {
                    _logger.LogInformation("Intake run {RunId}: untyped request; subject 0 is not a format the {InferredRequestType} harness can review",
                        d.RunId, inferredToken);
                    inferredRequestType = null;
                    notReviewable = true;
                }

                if (inferredRequestType is null)
                {
                    untypedTriageCode = notReviewable
                        ? IntakeRunCodes.TriageNoHarness
                        : ClassificationTriage(state.ContentDocumentIds, inferClassification, inference.Threshold) ?? IntakeRunCodes.TriageNoHarness;
                }

                requestType = inferredRequestType;
                _logger.LogInformation("Intake run {RunId}: untyped request; inferred request type {InferredRequestType}", d.RunId, inferredRequestType ?? "(none)");
            }

            // Task 021c-4: the request type's own threshold (its registry row's, else the global one), the one the picker used. An untyped
            // request's inferred type uses the threshold its inference was decided at.
            var subDomain = IntakeSubjectClassifier.SubDomainOf(requestType);
            var threshold = subDomain is null
                ? _options.CurrentValue.EffectiveTriageConfidenceThreshold()
                : inferenceThreshold is { } inferredAt && inferredRequestType is not null
                    ? inferredAt
                    : await WhileHeartbeatingAsync(d, t => _classifier.ThresholdAsync(requestType, t), ct).ConfigureAwait(false);
            bool IsRequestTypeDocument(Guid id) =>
                subDomain is not null
                && classifications.TryGetValue(id, out var c)
                && c is { IsAgreement: true, SubDomain: { } documentType }
                && string.Equals(documentType, subDomain, StringComparison.OrdinalIgnoreCase)
                && c.Confidence >= threshold;

            // In filing order (the order the door named the content in). More than the cap is decided at Route (triage).
            IReadOnlyList<Guid> subjects = fixedSubjects ?? state.ContentDocumentIds.Distinct().Where(IsRequestTypeDocument).ToList();
            // Every subject of an untyped request goes to the inferred type's harness, so each must be a format it can review, not only
            // subject 0 (a later .pdf classified as the same type would otherwise be held by the harness). One that is not: no inference,
            // a person decides (no_harness), and the request keeps no subjects beyond the door's own.
            if (untyped && inferredRequestType is { } subjectsToken)
            {
                foreach (var subjectId in subjects)
                {
                    if (await WhileHeartbeatingAsync(d, t => _classifier.IsReviewableAsync(subjectsToken, subjectId, t), ct).ConfigureAwait(false))
                    {
                        continue;
                    }

                    _logger.LogInformation("Intake run {RunId}: untyped request; a subject is not a format the {InferredRequestType} harness can review",
                        d.RunId, subjectsToken);
                    inferredRequestType = null;
                    requestType = null;
                    untypedTriageCode = IntakeRunCodes.TriageNoHarness;
                    subjects = fixedSubjects ?? (IReadOnlyList<Guid>)Array.Empty<Guid>();
                    break;
                }
            }

            // An untyped request with no inferred type asserted no type, so none of its subjects is recorded as asserted (it goes to triage).
            var asserted = untyped && inferredRequestType is null ? null : fixedSubjects?.Where(id => !IsRequestTypeDocument(id)).ToList();
            var first = subjects.Count > 0 ? subjects[0] : state.ContentDocumentIds.Count > 0 ? state.ContentDocumentIds[0] : (Guid?)null;
            var subjectZero = first is { } id0 ? classifications.GetValueOrDefault(id0) : null;
            if (asserted is { Count: > 0 } && untyped)
            {
                // The requester chose no type, so nothing was asserted by them: the other subjects are only not of the type subject 0 named.
                _logger.LogInformation("Intake run {RunId}: {AssertedCount} of {SubjectCount} fixed subjects are not classified as the inferred type",
                    d.RunId, asserted.Count, subjects.Count);
            }
            else if (asserted is { Count: > 0 })
            {
                _logger.LogInformation("Intake run {RunId}: {AssertedCount} of {SubjectCount} fixed subjects are requester-asserted (not classified as the request type)",
                    d.RunId, asserted.Count, subjects.Count);
            }

            state = await WriteAsync(d, IntakeRunStage.Classify, s =>
            {
                s.Classifications = classifications.Count > 0 ? new Dictionary<Guid, IntakeClassification?>(classifications) : null;
                s.SubjectDocumentIds = subjects.ToList();
                s.AssertedSubjectIds = asserted is { Count: > 0 } ? asserted.ToList() : null;
                s.Classification = subjectZero;
                s.InferredRequestType = inferredRequestType;
                s.UntypedTriageCode = untypedTriageCode;
                s.MarkCompleted(IntakeRunStage.Classify);
            }, ct).ConfigureAwait(false);
        }

        // 4. Route: request type + classified document type → harness, or manual triage (FR-08c, FR-10). Never re-routed.
        if (!state.IsCompleted(IntakeRunStage.Route))
        {
            var decision = await RouteAsync(request, state, ct).ConfigureAwait(false);
            var fields = decision.HarnessKey is { } key ? new Dictionary<string, object> { [IntakeRunStore.RunHarnessKey] = key } : null;
            state = await WriteAsync(d, IntakeRunStage.Route, s =>
            {
                s.Route = decision;
                s.MarkCompleted(IntakeRunStage.Route);
            }, ct, fields).ConfigureAwait(false);
        }

        // Owner decision 2026-12-10: the type an untyped request was inferred to be is written onto the request while its type is still
        // empty (never over a type the requester chose). Outside the Route block, so a delivery that crashed before this write retries it;
        // once written, the re-read request has a type and this is skipped.
        if (request.RequestType is null && state.InferredRequestType is { } inferred
            && RequestTypeTokens.FirstOrDefault(p => p.Value == inferred) is { Value: not null } option)
        {
            var written = await _store.WriteInferredRequestTypeAsync(d.RequestId, d.RunId, option.Key, ct).ConfigureAwait(false);
            _logger.LogInformation("Intake run {RunId}: inferred request type {InferredRequestType} written on the request: {Written}", d.RunId, inferred, written);
        }

        if (state.Route is not { HarnessKey: { } harnessKey } route)
        {
            return await TriageAsync(d, state, state.Route?.TriageCode ?? IntakeRunCodes.TriageNoHarness, ct).ConfigureAwait(false);
        }

        var harnessRoute = new IntakeHarnessRoute(route.RequestType ?? string.Empty, route.DocumentType);
        var harness = _registry.Resolve(harnessKey, harnessRoute).Harness;
        if (harness is null || !HasValidSteps(harness))
        {
            return await HoldAsync(d, IntakeRunStage.Route, IntakeRunCodes.HarnessContract, harnessKey, ct).ConfigureAwait(false);
        }

        // Task 021c-1: the run's subjects, subject 0 first. A state stored before subjects existed has one subject whose content is all the
        // run's content, as then. Each subject's calls see that subject only: Content = [subject k], IntakeHarnessRequest.Subject = k, and
        // the completed steps of subject k by step name (the "@k" suffix stripped).
        var subjectCount = SubjectCount(state);
        IntakeHarnessRequest RequestFor(int subject) => new()
        {
            RequestId = d.RequestId,
            RunId = d.RunId,
            Route = harnessRoute,
            Content = (state.SubjectDocumentIds is { Count: > 0 } subjects ? [subjects[subject]] : state.ContentDocumentIds)
                .Select(id => new IntakeContentReference { DocumentId = id }).ToList(),
            CorrelationId = d.Job.CorrelationId,
            IsFinalDelivery = d.Job.IsFinalDelivery,
            Subject = subject,
        };

        // A step finished outside this loop (an engine completion, IntakeRunStore.RecordExternalStepResultAsync) stores its result but
        // cannot mark its stage: the stage's steps are the harness's. Every stage whose steps are all stored is marked before they are
        // skipped below, so a stage whose last step is external (the NDA harness's Build) is recorded as completed.
        var reconciled = UnmarkedCompletedStages(state, harness, subjectCount);
        if (reconciled.Count > 0)
        {
            state = await WriteAsync(d, reconciled[^1], s => MarkCompletedStages(s, harness, subjectCount), ct).ConfigureAwait(false);
        }

        // 5–6. Analyse and Build, step-major: for each harness step, for each subject; each result is stored (under the step's key for
        // that subject) before the next one runs. One wait at a time: an external step of one subject holds the run until it completes.
        foreach (var step in harness.Steps)
        {
            for (var subject = 0; subject < subjectCount; subject++)
            {
                var key = IntakeSubjectKeys.Scope(step.Name, subject);
                if (state.Steps.ContainsKey(key))
                {
                    continue;
                }

                var stage = (IntakeRunStage)(int)step.Stage;
                if (state.Awaiting is { Dispatched: true } awaiting && awaiting.Step == key)
                {
                    // The engine job is running; its completion continues the run (a duplicate delivery does not re-dispatch).
                    _logger.LogInformation("Intake run {RunId}: waiting for step {Step}", d.RunId, key);
                    await WriteAsync(d, stage, null, ct, release: true).ConfigureAwait(false);
                    return Done(d);
                }

                if (!_options.CurrentValue.IsHarnessEnabled(harness.Key))
                {
                    return await HoldAsync(d, stage, IntakeRunCodes.HarnessDisabled, harness.Key, ct).ConfigureAwait(false);
                }

                // The stage is shown before the step runs; an external step is marked awaiting BEFORE it is sent, with the dispatch
                // attempt it is sent under (#3353: a start after a hold takes a new attempt, a repeat of an unrecorded send keeps it).
                state = await WriteAsync(d, stage, s =>
                {
                    // The engine completion may have recorded this step's result since the claim read: never mark it again.
                    if (step.External && !s.Steps.ContainsKey(key))
                    {
                        s.BeginExternalStep(key, _time.GetUtcNow());
                    }

                    MarkCompletedStages(s, harness, subjectCount); // a result recorded meanwhile may have completed its stage
                }, ct).ConfigureAwait(false);
                if (state.Steps.ContainsKey(key))
                {
                    continue; // recorded meanwhile (state is the stored state just written): never dispatched or run again
                }

                var completedSteps = IntakeSubjectKeys.OfSubject(state.Steps, subject);
                var subjectRequest = RequestFor(subject);
                var stepRequest = step.External && state.DispatchAttempts.TryGetValue(key, out var dispatchAttempt)
                    ? subjectRequest with { DispatchAttempt = dispatchAttempt }
                    : subjectRequest;
                var outcome = await WhileHeartbeatingAsync(d, t => harness.RunStepAsync(step, stepRequest, completedSteps, t), ct).ConfigureAwait(false);
                switch (outcome.Kind)
                {
                    case IntakeHarnessStepOutcomeKind.Completed when outcome.Result is not null:
                        state = await WriteAsync(d, stage, s =>
                        {
                            s.Steps[key] = outcome.Result;
                            s.Awaiting = null;
                            MarkCompletedStages(s, harness, subjectCount);
                        }, ct).ConfigureAwait(false);
                        break;

                    case IntakeHarnessStepOutcomeKind.Dispatched when step.External:
                        var fields = outcome.ExecutionId is { Length: > 0 } execution
                            ? new Dictionary<string, object> { [IntakeRunStore.RunEngineExecution] = execution }
                            : null;
                        await WriteAsync(d, stage, s =>
                        {
                            // The completion may already have recorded the result: keep it.
                            if (!s.Steps.ContainsKey(key))
                            {
                                s.Awaiting = new IntakeAwaitingStep(key, s.Awaiting?.Since ?? _time.GetUtcNow(), Dispatched: true);
                            }
                        }, ct, fields, release: true).ConfigureAwait(false);
                        _logger.LogInformation("Intake run {RunId}: step {Step} dispatched; the run waits for its completion", d.RunId, key);
                        return Done(d);

                    case IntakeHarnessStepOutcomeKind.Held:
                        return await HoldAsync(d, stage, outcome.HoldCode ?? IntakeRunCodes.HarnessContract, harness.Key, ct).ConfigureAwait(false);

                    default:
                        // A result without its reference, or Dispatched from a step not declared external: a harness bug.
                        return await HoldAsync(d, stage, IntakeRunCodes.HarnessContract, harness.Key, ct).ConfigureAwait(false);
                }
            }
        }

        // 7. Persist: the harness files each subject's outputs in one idempotent step (deterministic ids: a repeat after a crash creates
        // nothing new); the merged ids are stored before Approve. Task 021c-1: subject k's roles and kinds are stored under
        // IntakeSubjectKeys.Scope(name, k), so subject 0 keeps today's keys; the output document shown on the run is subject 0's.
        if (!state.IsCompleted(IntakeRunStage.Persist))
        {
            if (!_options.CurrentValue.IsHarnessEnabled(harness.Key))
            {
                return await HoldAsync(d, IntakeRunStage.Persist, IntakeRunCodes.HarnessDisabled, harness.Key, ct).ConfigureAwait(false);
            }

            await WriteAsync(d, IntakeRunStage.Persist, null, ct).ConfigureAwait(false);
            var persistedBySubject = new List<IntakeHarnessPersistResult>(subjectCount);
            for (var subject = 0; subject < subjectCount; subject++)
            {
                var stepsToPersist = IntakeSubjectKeys.OfSubject(state.Steps, subject);
                var subjectRequest = RequestFor(subject);
                persistedBySubject.Add(await WhileHeartbeatingAsync(d, t => harness.PersistAsync(subjectRequest, stepsToPersist, t), ct).ConfigureAwait(false));
            }

            // Before the outcome is stored: a run held here calls the harness again on its re-drive, so a corrected harness repairs it.
            if (PersistContractFault(persistedBySubject) is { } fault)
            {
                return await HoldAsync(d, IntakeRunStage.Persist, IntakeRunCodes.HarnessContract, fault, ct).ConfigureAwait(false);
            }

            var outputs = MergeOutputs(persistedBySubject);
            var fields = outputs.OutputDocumentId is { } output && output != Guid.Empty
                ? new Dictionary<string, object> { [IntakeRunStore.RunOutputDocument] = new EntityReference(IntakeRunStore.DocumentEntity, output) }
                : null;
            state = await WriteAsync(d, IntakeRunStage.Persist, s =>
            {
                s.Outputs = outputs;
                s.MarkCompleted(IntakeRunStage.Persist);
            }, ct, fields).ConfigureAwait(false);
        }

        // 7b. The harness left items for a person: read from the stored outcome, so a delivery after the Persist write ends the same way.
        if (state.Outputs?.UnplacedCounts is { Count: > 0 })
        {
            return await TriageAsync(d, state, IntakeRunCodes.TriageUnplacedItems, ct, IntakeRunStage.Persist, IntakeTriageEvidence.Of(state)).ConfigureAwait(false);
        }

        // 8. Approve: a wait as a status. AI output never leaves without approval unless the harness says so (FR-11).
        if (!state.IsCompleted(IntakeRunStage.Approve))
        {
            if (state.Outputs?.ApprovalRequired != false && state.ApprovedOn is null)
            {
                return await AwaitApprovalAsync(d, state, ct).ConfigureAwait(false);
            }

            state = await WriteAsync(d, IntakeRunStage.Approve, s => s.MarkCompleted(IntakeRunStage.Approve), ct).ConfigureAwait(false);
        }

        // 9. Return through the door the request came in by; the marker is written BEFORE the door is called.
        if (!state.IsCompleted(IntakeRunStage.Return))
        {
            var door = _doors.FirstOrDefault(x => x.Channel == request.Channel);
            if (door is null)
            {
                return await HoldAsync(d, IntakeRunStage.Return, IntakeRunCodes.ReturnUnavailable, null, ct).ConfigureAwait(false);
            }

            var returnKey = MarkerKey("return", d.RunId);
            state = await WriteAsync(d, IntakeRunStage.Return, s => s.Markers["return"] = returnKey, ct).ConfigureAwait(false);
            var returnContext = new IntakeReturnContext
            {
                RequestId = d.RequestId,
                RunId = d.RunId,
                IdempotencyKey = returnKey,
                DocumentIdsByRole = state.Outputs?.DocumentIdsByRole ?? new Dictionary<string, Guid>(),
                ReturnDocumentRoles = state.Outputs?.ReturnDocumentRoles ?? Array.Empty<string>(),
                SubjectCount = SubjectCount(state),
                SubjectDocumentIds = state.SubjectDocumentIds is { Count: > 0 } reviewed ? reviewed : state.ContentDocumentIds,
                WithoutDocuments = state.WithoutDocuments is not null,
                NothingToReturn = state.Outputs?.NothingToReturn == true,
                CorrelationId = d.Job.CorrelationId,
                // Task 021b: the approved versions and the markers, and the door's own marker write through this delivery's fenced write.
                ApprovedVersions = state.ApprovedVersions ?? new Dictionary<Guid, string>(),
                ApprovedByContactId = state.ApprovedByContactId,
                ApprovedFiles = state.ApprovedFiles,
                ApprovedRecipient = state.ApprovedRecipient,
                Markers = new Dictionary<string, string>(state.Markers, StringComparer.Ordinal),
                WriteMarkerAsync = (name, key, t) => WriteAsync(d, IntakeRunStage.Return, s =>
                {
                    if (key is null)
                    {
                        s.Markers.Remove(name);
                    }
                    else
                    {
                        s.Markers[name] = key;
                    }
                }, t),
            };
            var returned = await WhileHeartbeatingAsync(d, t => door.ReturnAsync(returnContext, t), ct).ConfigureAwait(false);
            if (returned.HoldCode is { } held)
            {
                // Task 021b: the door could not return (nothing reported as returned that was not); a re-drive calls it again.
                return await HoldAsync(d, IntakeRunStage.Return, held, returned.Detail, ct, returned.Marker).ConfigureAwait(false);
            }

            state = await WriteAsync(d, IntakeRunStage.Return, s => s.MarkCompleted(IntakeRunStage.Return), ct).ConfigureAwait(false);
        }

        // 10. Record. The requester's status email is sent by the store after the Returned stage write (task 020). The approval's
        // Decision Record is written by the approval endpoint (task 017). The terminal status is the LAST write.
        await WriteAsync(d, IntakeRunStage.Record, s => s.Markers["record"] = MarkerKey("record", d.RunId), ct).ConfigureAwait(false);
        if (state.Outputs?.NothingToReturn == true)
        {
            return await RecordNothingToReturnAsync(d, state, ct).ConfigureAwait(false);
        }

        var cycle = state.WithoutDocuments is null ? IntakeStatusCycles.Return : IntakeStatusCycles.ReturnWithoutDocuments;
        await _store.WriteRequestStageAsync(d.RequestId, d.RunId, IntakeRequestStages.Returned, makeCurrentRun: false, cycle, ct).ConfigureAwait(false);
        return await CompleteAsync(d, IntakeRunStage.Record, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Stage 4, once per run. Task 021c-1: a run with subjects routes on the request type and ITS document type (the subjects are the
    /// request type's documents, or the requester said they are), never on what the classifier made of them; more subjects than
    /// <see cref="IntakePipelineOptions.EffectiveMaxSubjectsPerRun"/> is triage. A run with no subject goes to triage with the code its
    /// first document's classification gives (today's codes). A state stored before subjects existed routes as it did then.
    /// </summary>
    private async Task<IntakeRouteDecision> RouteAsync(IntakeRequestSnapshot request, IntakeRunState state, CancellationToken ct)
    {
        // Owner decision 2026-12-10: an untyped request routes on the type Classify inferred, exactly as a typed request of that type. A
        // request with a type option (even one the pipeline has no token for) never routes on an inferred type.
        var requestType = request.RequestType is null ? state.InferredRequestType : RequestTypeToken(request);
        if (state.SubjectDocumentIds is not { } subjects)
        {
            return await RouteOnClassificationAsync(request, requestType, state, ct).ConfigureAwait(false);
        }

        if (request.RequestType is null && requestType is null)
        {
            // Untyped, and no type was inferred: the code Classify decided at the threshold it used (stored with the stage; a confident
            // agreement no request type maps to, a file the inferred type cannot review, or AI off: no_harness). No threshold is re-read.
            var untypedCode = state.UntypedTriageCode ?? IntakeRunCodes.TriageNoHarness;
            _logger.LogInformation("Intake request {RequestId}: untyped, no request type inferred ({ReasonCode})", request.RequestId, untypedCode);
            return new IntakeRouteDecision(RequestType: null, state.Classification?.SubDomain, HarnessKey: null, untypedCode);
        }

        var documentType = IntakeSubjectClassifier.SubDomainOf(requestType);
        if (subjects.Count == 0)
        {
            // Task 021c-4: a request type with no classifier never had its documents classified, so no classification code applies;
            // otherwise today's codes, at the request type's own threshold (the one Classify selected at).
            var noSubject = documentType is null
                ? IntakeRunCodes.TriageNoHarness
                : ClassificationTriage(state, await _classifier.ThresholdAsync(requestType, ct).ConfigureAwait(false)) ?? IntakeRunCodes.TriageNoHarness;
            return new IntakeRouteDecision(requestType, state.Classification?.SubDomain, HarnessKey: null, noSubject);
        }

        if (subjects.Count > _options.CurrentValue.EffectiveMaxSubjectsPerRun())
        {
            _logger.LogInformation("Intake request {RequestId}: {SubjectCount} subjects exceed the cap", request.RequestId, subjects.Count);
            return new IntakeRouteDecision(requestType, documentType, HarnessKey: null, IntakeRunCodes.TriageTooManySubjects);
        }

        var resolution = await _registry.ResolveAsync(requestType, documentType, ct).ConfigureAwait(false);
        _logger.LogInformation("Intake request {RequestId}: routing outcome {Outcome}, harness {HarnessKey}, {SubjectCount} subjects",
            request.RequestId, resolution.Outcome, resolution.HarnessKey, subjects.Count);
        return resolution.HasHarness
            ? new IntakeRouteDecision(requestType, documentType, resolution.Harness!.Key, TriageCode: null)
            : new IntakeRouteDecision(requestType, documentType, HarnessKey: null, IntakeRunCodes.TriageNoHarness);
    }

    /// <summary>Today's triage codes from the stored classification (FR-10), or null when it is a confident agreement.</summary>
    private static string? ClassificationTriage(IntakeRunState state, double threshold) =>
        ClassificationTriage(state.ContentDocumentIds, state.Classification, threshold);

    /// <summary>The same codes for a classification not yet stored (Classify decides an untyped request's code before its completing write).</summary>
    private static string? ClassificationTriage(IReadOnlyCollection<Guid> contentDocumentIds, IntakeClassification? classification, double threshold)
    {
        if (contentDocumentIds.Count == 0)
        {
            return IntakeRunCodes.TriageNoContent;
        }

        if (classification is null)
        {
            return IntakeRunCodes.TriageUnreadable;
        }

        if (!classification.IsAgreement || classification.SubDomain is null)
        {
            return IntakeRunCodes.TriageNotAgreement;
        }

        return classification.Confidence < threshold ? IntakeRunCodes.TriageLowConfidence : null;
    }

    /// <summary>The route of a state stored before subjects existed (its Classify completed with no <c>SubjectDocumentIds</c>): unchanged.</summary>
    private async Task<IntakeRouteDecision> RouteOnClassificationAsync(IntakeRequestSnapshot request, string? requestType, IntakeRunState state, CancellationToken ct)
    {
        var classification = state.Classification;
        var triage = ClassificationTriage(state, _options.CurrentValue.EffectiveTriageConfidenceThreshold());
        if (triage is not null)
        {
            return new IntakeRouteDecision(requestType, classification?.SubDomain, HarnessKey: null, triage);
        }

        var resolution = await _registry.ResolveAsync(requestType, classification!.SubDomain, ct).ConfigureAwait(false);
        _logger.LogInformation("Intake request {RequestId}: routing outcome {Outcome}, harness {HarnessKey}", request.RequestId, resolution.Outcome, resolution.HarnessKey);
        return resolution.HasHarness
            ? new IntakeRouteDecision(requestType, classification.SubDomain, resolution.Harness!.Key, TriageCode: null)
            : new IntakeRouteDecision(requestType, classification.SubDomain, HarnessKey: null, IntakeRunCodes.TriageNoHarness);
    }

    /// <summary>
    /// The triage slot (FR-10): the request moves to Needs triage, no AI output and no reply, and the run ends Completed
    /// (a no-op, never Failed). Task 016 (owner decision 2026-11-28): the team's Work Item is a Decide-lane Signal raised by the
    /// ontology's evaluate-plan-write path (policy <c>POL-INTAKE-TRIAGE</c>), exactly as the approval's (task 017): this step writes
    /// the <c>triage</c> marker ONCE, the stage, then ONE <see cref="SignalTriggerKind.IntakeNeedsTriage"/> trigger about the request
    /// (key <c>signal-eval-intake-needs-triage-{request}-{run}</c>), and the terminal Completed write LAST. No Signal is written here,
    /// and nothing calls an AI, an Action or a mailbox.
    /// </summary>
    /// <remarks>
    /// <para><b>A trigger that was not queued is a retryable failure, never a Completed run.</b> <see cref="SignalEvaluationTrigger.EnqueueAsync"/>
    /// never throws and answers false; that false is turned into <see cref="IntakeTriageTriggerNotQueuedException"/>, so the delivery is retried
    /// and, on the final delivery, the run is held with admin-attention text (In Progress, dead-lettered), never Completed: a re-drive resumes here.</para>
    /// <para><b>Redelivery.</b> A delivery after the Completed write is a no-op (terminal first). A retry before it (the Completed write
    /// faulted) finds the marker, rewrites nothing, and re-sends the same trigger key (Service Bus duplicate detection is off): the evaluation
    /// finds the open Signal by its dedupe key and raises no second one (<c>SignalReevaluationJobTests.IntakeTriage</c>). The Completed write
    /// is this step's post-send marker; a separate one would close no window.</para>
    /// <para><b>ADR-015.</b> The log carries the run id and the reason code only.</para>
    /// <para><paramref name="stage"/> is the stage that decided it and the run ends at: Route, or Persist when the harness left items it could
    /// not place, which <paramref name="evidence"/> then names on the Work Item.</para>
    /// </remarks>
    private async Task<JobOutcome> TriageAsync(
        Delivery d, IntakeRunState state, string reasonCode, CancellationToken ct,
        IntakeRunStage stage = IntakeRunStage.Route, IReadOnlyList<SignalEvidenceRef>? evidence = null)
    {
        _logger.LogInformation("Intake run {RunId}: manual triage ({ReasonCode})", d.RunId, reasonCode);
        if (!state.Markers.ContainsKey("triage"))
        {
            await WriteAsync(d, stage, s => s.Markers["triage"] = MarkerKey("triage", d.RunId), ct).ConfigureAwait(false);
        }

        if (!await _store.RaiseNeedsTriageAsync(d.RequestId, d.RunId, d.Job.CorrelationId, ct, evidence).ConfigureAwait(false))
        {
            throw new IntakeTriageTriggerNotQueuedException(d.RunId);
        }

        return await CompleteAsync(d, stage, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The approval slot (stage 8): the request moves to Awaiting approval and the run waits (status In Progress, stage
    /// Approve). Task 017: the run then enqueues an <see cref="SignalTriggerKind.IntakeAwaitingApproval"/> Signal trigger about the
    /// request, so the intake approval policy raises the team's ONE Decide-lane Signal through the ontology's evaluate-plan-write
    /// (no Signal is written here). The decision (<c>approve-intake</c> / <c>reject-intake</c>, IntakeApprovalService) sets
    /// <see cref="IntakeRunState.ApprovedOn"/> and enqueues <see cref="CreateJob"/>, which continues at Return, or ends the run.
    /// A redelivery while waiting writes nothing new; its repeated trigger is harmless (the evaluation writes only what changed).
    /// <para><b>A trigger that was not queued is a retryable failure (task 016 follow-up), the triage step's rule.</b>
    /// <see cref="SignalEvaluationTrigger.EnqueueAsync"/> never throws and answers false; that false becomes
    /// <see cref="IntakeApprovalTriggerNotQueuedException"/>, so the delivery is retried and the final delivery holds the run (In Progress,
    /// dead-lettered, attention text naming <see cref="IntakeRunCodes.ApprovalTriggerNotQueued"/>); a re-drive resumes here. The
    /// <c>approve</c> marker is written ONLY after the trigger was queued, in the same write that releases the claim, so a run whose item
    /// was never raised is never marked as waiting. A retry rewrites nothing it already wrote: one marker, the same key; the repeated
    /// trigger is the same key and harmless.</para>
    /// </summary>
    private async Task<JobOutcome> AwaitApprovalAsync(Delivery d, IntakeRunState state, CancellationToken ct)
    {
        await _store.WriteRequestStageAsync(d.RequestId, d.RunId, IntakeRequestStages.AwaitingApproval, makeCurrentRun: false, IntakeStatusCycles.Approve, ct).ConfigureAwait(false);
        // Owner 2026-12-11: the trigger carries the review the attorney approves (the run's output documents and its submitted documents) as
        // context evidence lines for the Work Item. They never gate it: a run with no outputs raises it the same way, with fewer lines.
        if (!await _signals.EnqueueWithContextAsync(SignalTriggerKind.IntakeAwaitingApproval, IntakeRunStore.RequestEntity, d.RequestId, d.RunId,
                ApprovalEvidence(state), ApprovalPolicyCode, d.Job.CorrelationId, ct)
                .ConfigureAwait(false))
        {
            throw new IntakeApprovalTriggerNotQueuedException(d.RunId);
        }

        var needsMarker = !state.Markers.ContainsKey("approve");
        await WriteAsync(
            d, IntakeRunStage.Approve, needsMarker ? s => s.Markers["approve"] = MarkerKey("approve", d.RunId) : null, ct, release: true).ConfigureAwait(false);
        _logger.LogInformation("Intake run {RunId}: awaiting approval", d.RunId);
        return Done(d);
    }

    // =================================================================================================================================
    // Owner decision 2026-12-11 (task 029 sitting): the approval Work Item shows the review being approved.
    //
    // COMPONENT JUSTIFICATION (CLAUDE.md section 11).
    //   Existing: IntakePersistedOutputs holds the output documents by role and the state the subject documents; the evaluator writes
    //     evidence only from a policy's exists clauses, and POL-INTAKE-APPROVAL has none (gating it on one could stop the item being raised).
    //   Extension: this reads the run state the step already holds and hands the lines to the existing trigger
    //     (SignalEvaluationTrigger.EnqueueWithContextAsync), which carries them onto the Signal as context lines. No read, no write, no DI.
    //   Cost of doing nothing: the Decision wizard says "No evidence was recorded for this item" and the attorney cannot open the redline,
    //     clean copy or submitted document they are approving.
    // =================================================================================================================================

    /// <summary>The seeded intake approval policy (<c>config/intake-approval.policies.json</c>): the one policy the trigger's evidence lines
    /// belong to. A second Decide-lane policy on the same request never reads them.</summary>
    internal const string ApprovalPolicyCode = "POL-INTAKE-APPROVAL";

    /// <summary>Readable labels of the output roles the harnesses file (the NDA harness's three today); another role reads as its name.</summary>
    private static readonly IReadOnlyList<(string Role, string Label)> ApprovalOutputLabels =
    [
        (Harnesses.Nda.NdaIntakeHarness.ExternalRole, "External Redline"),
        (Harnesses.Nda.NdaIntakeHarness.CleanRole, "Clean copy"),
        (Harnesses.Nda.NdaIntakeHarness.RedlineRole, "Internal Redline"),
    ];

    /// <summary>
    /// The approval Work Item's evidence (owner 2026-12-11): one line per output document the run persisted
    /// (<see cref="IntakePersistedOutputs.DocumentIdsByRole"/>, by subject then in <see cref="ApprovalOutputLabels"/> order), one "Clause table"
    /// per subject (the run's <c>sprk_analysis</c> row, <c>sprk_analysis:{id}</c>, result kind "analysis"), then one per submitted document
    /// (<see cref="IntakeRunState.SubjectDocumentIds"/>). Each names the row (<c>sprk_document:{id}</c>, the shape a client opens), with a label only: no file name, no content (ADR-015). A run with several subjects numbers them. A run
    /// with no outputs and no subjects has none: the Work Item is raised the same way.
    /// </summary>
    internal static IReadOnlyList<SignalEvidenceRef> ApprovalEvidence(IntakeRunState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var subjects = state.SubjectDocumentIds ?? [];
        var several = subjects.Count > 1
            || (state.Outputs?.DocumentIdsByRole.Keys.Any(k => IntakeSubjectKeys.Split(k).Subject > 0) ?? false)
            || (state.Outputs?.ResultIdsByKind.Keys.Any(k => IntakeSubjectKeys.Split(k).Subject > 0) ?? false);
        string Numbered(string label, int subject) => several ? $"{label} (document {subject + 1})" : label;

        var lines = new List<SignalEvidenceRef>();
        var seen = new HashSet<Guid>();
        void Add(Guid id, string label, string kind = "document", string entity = IntakeRunStore.DocumentEntity)
        {
            if (id != Guid.Empty && seen.Add(id))
            {
                lines.Add(new SignalEvidenceRef(kind, $"{entity}:{id:D}", "Fact") { Text = label });
            }
        }

        var outputs = (state.Outputs?.DocumentIdsByRole ?? new Dictionary<string, Guid>())
            .Select(kv => (Key: IntakeSubjectKeys.Split(kv.Key), Id: kv.Value))
            .OrderBy(o => o.Key.Subject)
            .ThenBy(o => RoleRank(o.Key.Name))
            .ThenBy(o => o.Key.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, id) in outputs)
        {
            var label = ApprovalOutputLabels.FirstOrDefault(l => string.Equals(l.Role, key.Name, StringComparison.OrdinalIgnoreCase)).Label ?? key.Name;
            Add(id, Numbered(label, key.Subject));
        }

        // K4 (review): the run's clause table (the sprk_analysis row the NDA harness files, result kind "analysis"), per subject, before the
        // submitted documents.
        var tables = (state.Outputs?.ResultIdsByKind ?? new Dictionary<string, Guid>())
            .Select(kv => (Key: IntakeSubjectKeys.Split(kv.Key), Id: kv.Value))
            .Where(r => string.Equals(r.Key.Name, Harnesses.Nda.NdaIntakeHarness.AnalysisKind, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Key.Subject);
        foreach (var (key, id) in tables)
        {
            Add(id, Numbered("Clause table", key.Subject), "analysis", Harnesses.Nda.NdaIntakeHarness.AnalysisEntity);
        }

        for (var i = 0; i < subjects.Count; i++)
        {
            Add(subjects[i], several ? $"Submitted document {i + 1}" : "Submitted document");
        }

        return lines;

        static int RoleRank(string role)
        {
            for (var i = 0; i < ApprovalOutputLabels.Count; i++)
            {
                if (string.Equals(ApprovalOutputLabels[i].Role, role, StringComparison.OrdinalIgnoreCase)) return i;
            }

            return ApprovalOutputLabels.Count;
        }
    }

    /// <summary>The run marker of <see cref="RecordNothingToReturnAsync"/>: when this run first showed its request as Returned (round-trip format).</summary>
    internal const string ReturnedOnMarker = "returned-on";

    /// <summary>
    /// Record for a run with nothing to return (issue 5139). Its email is the only answer the requester gets, so a fault before the send is
    /// tried again and, on the final delivery, holds the run; a re-drive sends the email. Nothing is returned twice: Return is stored.
    /// <list type="bullet">
    /// <item>The marker is written between the stage and the email, so a later try only confirms Returned
    /// (<see cref="IntakeRunStore.ReturnNothingAsync"/>). A request that shows something else owes no email, and the run completes.</item>
    /// <item>An email whose marker is already claimed is not sent again, and this try cannot tell whether it went out: the run completes with
    /// <see cref="IntakeRunCodes.StatusEmailUnconfirmed"/>. So does a try after the email's own marker may have expired.</item>
    /// </list>
    /// </summary>
    private async Task<JobOutcome> RecordNothingToReturnAsync(Delivery d, IntakeRunState state, CancellationToken ct)
    {
        var returnedBefore = state.Markers.TryGetValue(ReturnedOnMarker, out var returnedOn);
        if (!await _store.ReturnNothingAsync(d.RequestId, d.RunId, returnedBefore, ct).ConfigureAwait(false))
        {
            return await CompleteAsync(d, IntakeRunStage.Record, ct).ConfigureAwait(false);
        }

        if (!returnedBefore)
        {
            var now = _time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
            await WriteAsync(d, IntakeRunStage.Record, s => s.Markers[ReturnedOnMarker] = now, ct).ConfigureAwait(false);
        }
        else if (!DateTimeOffset.TryParse(returnedOn, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var first)
            || _time.GetUtcNow() - first >= IntakeRunStore.StatusEmailRetryWindow)
        {
            return await CompleteAsync(d, IntakeRunStage.Record, ct, EmailUnconfirmed).ConfigureAwait(false);
        }

        var (outcome, failure) = await _store.EmailNothingToReturnAsync(d.RequestId, d.RunId, ct).ConfigureAwait(false);
        return outcome switch
        {
            IntakeStatusEmailOutcome.FailedBeforeSend => throw new IntakeStatusEmailNotSentException(d.RunId),
            IntakeStatusEmailOutcome.AlreadySent => await CompleteAsync(d, IntakeRunStage.Record, ct, EmailUnconfirmed).ConfigureAwait(false),
            IntakeStatusEmailOutcome.Sent => await CompleteAsync(d, IntakeRunStage.Record, ct, EmailSent).ConfigureAwait(false),
            _ => await CompleteAsync(d, IntakeRunStage.Record, ct, s => EmailFailed(s, failure)).ConfigureAwait(false),
        };
    }

    private static readonly string ReturnedEmailFailure = IntakeRunStore.StatusEmailFailureKey(IntakeRequestStages.Returned);

    /// <summary>An earlier try's failure is settled by the email that went out.</summary>
    private static void EmailSent(IntakeRunState state) => state.StatusEmailFailures?.Remove(ReturnedEmailFailure);

    /// <summary>The failure of this try, stored with the run's last write; null when nothing was to be sent, and an earlier failure stays.</summary>
    private static void EmailFailed(IntakeRunState state, string? code)
    {
        if (code is not null)
        {
            (state.StatusEmailFailures ??= new Dictionary<string, string>(StringComparer.Ordinal))[ReturnedEmailFailure] = code;
        }
    }

    /// <summary>A failure that says more (the send itself failed) is kept.</summary>
    private static void EmailUnconfirmed(IntakeRunState state)
    {
        state.StatusEmailFailures ??= new Dictionary<string, string>(StringComparer.Ordinal);
        if (state.StatusEmailFailures.GetValueOrDefault(ReturnedEmailFailure) is null or IntakeRunCodes.StatusEmailUnavailable)
        {
            state.StatusEmailFailures[ReturnedEmailFailure] = IntakeRunCodes.StatusEmailUnconfirmed;
        }
    }

    /// <summary>The terminal Completed write: the LAST write of the run, in the same write that releases the claim. The run record follows it.</summary>
    private async Task<JobOutcome> CompleteAsync(Delivery d, IntakeRunStage stage, CancellationToken ct, Action<IntakeRunState>? alsoWrite = null)
    {
        var endedAt = _time.GetUtcNow();
        var written = await WriteAsync(d, stage, s =>
        {
            alsoWrite?.Invoke(s);
            s.MarkCompleted(stage);
            s.Held = null;
        }, ct, new Dictionary<string, object>
        {
            [IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Completed),
            [IntakeRunStore.RunCompleted] = endedAt.UtcDateTime,
            [IntakeRunStore.RunErrorCode] = DBNull.Value,
            [IntakeRunStore.RunErrorMessage] = DBNull.Value,
        }, release: true).ConfigureAwait(false);
        _logger.LogInformation("Intake run {RunId} completed at {Stage}", d.RunId, stage);
        await _record.RecordEndAsync(d.RequestId, d.RunId, PlaybookRunState.Completed, endedAt, written).ConfigureAwait(false);
        return Done(d);
    }

    /// <summary>A permanent failure (the run can never succeed): terminal Failed with the code, written last; Poisoned. A run that has a run
    /// record (it passed Receive in an earlier delivery) gets its end there; one that has none gets no record, and the log line says how it ended.</summary>
    private async Task<JobOutcome> FailAsync(Delivery d, IntakeRunStage stage, string code, CancellationToken ct)
    {
        var endedAt = _time.GetUtcNow();
        var written = await WriteAsync(d, stage, null, ct, new Dictionary<string, object>
        {
            [IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Failed),
            [IntakeRunStore.RunCompleted] = endedAt.UtcDateTime,
            [IntakeRunStore.RunErrorCode] = code,
            [IntakeRunStore.RunErrorMessage] = AttentionText(d.RunId, stage, code, null),
        }, release: true).ConfigureAwait(false);
        _logger.LogError("Intake run {RunId} failed at {Stage} ({ReasonCode})", d.RunId, stage, code);
        await _record.RecordEndAsync(d.RequestId, d.RunId, PlaybookRunState.Failed, endedAt, written, code, onlyWhenRecorded: true).ConfigureAwait(false);
        return JobOutcome.Poisoned(d.Job.JobId, JobType, code, d.Job.Attempt, d.Stopwatch.Elapsed);
    }

    /// <summary>
    /// Held for an administrator: status stays In Progress, admin-attention text is written, the claim is released in the
    /// same write, and the job is Poisoned (dead-lettered). Not terminal: a replay or re-drive resumes from stored state.
    /// <paramref name="marker"/>, a run marker the hold sets, is in the same write too: neither is ever stored without the other.
    /// A hold of <see cref="IntakeDoorReturnBase.DecisionHolds"/> waits for an administrator's decision. A decision to finish without
    /// documents ends with the hold that finds an output already open.
    /// </summary>
    private async Task<JobOutcome> HoldAsync(
        Delivery d, IntakeRunStage stage, string code, string? detail, CancellationToken ct, (string Name, string Value)? marker = null)
    {
        await WriteAsync(d, stage, s =>
        {
            s.Held = new IntakeRunHold(stage.ToString(), code, _time.GetUtcNow(),
                AwaitsDecision: stage == IntakeRunStage.Return && detail is not null && IntakeDoorReturnBase.DecisionHolds.Contains(detail));
            if (detail == CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned)
            {
                s.WithoutDocuments = null;
            }

            if (marker is { } set)
            {
                s.Markers[set.Name] = set.Value;
            }
        }, ct, new Dictionary<string, object>
        {
            [IntakeRunStore.RunErrorCode] = code,
            [IntakeRunStore.RunErrorMessage] = AttentionText(d.RunId, stage, code, detail),
        }, release: true).ConfigureAwait(false);
        _logger.LogWarning("Intake run {RunId} held at {Stage} ({ReasonCode})", d.RunId, stage, code);
        return JobOutcome.Poisoned(d.Job.JobId, JobType, code, d.Job.Attempt, d.Stopwatch.Elapsed);
    }

    private Task<IntakeRunState> WriteAsync(
        Delivery d,
        IntakeRunStage stage,
        Action<IntakeRunState>? mutate,
        CancellationToken ct,
        Dictionary<string, object>? fields = null,
        bool release = false)
    {
        fields ??= new Dictionary<string, object>();
        fields[IntakeRunStore.RunCurrentStage] = stage.ToString();
        return _store.WriteRunAsync(d.RunId, d.Owner, mutate, fields, release, ct);
    }

    /// <summary>
    /// Runs one long await (the content read, the AI call, a harness step, the persist, the door return) while this delivery's
    /// claim is refreshed every <see cref="IntakeRunStore.ClaimHeartbeat"/> through the same fenced, row-version-conditional
    /// write (<see cref="IntakeRunStore.RefreshClaimAsync"/>, review F1). A live holder's claim therefore never reaches
    /// <see cref="IntakeRunStore.OwnerTakeoverAge"/>, and a redelivery of the same message takes the run over only after the
    /// holder stopped heartbeating. The heartbeat is stopped and awaited before the next run write, so a delivery never writes
    /// its run twice at once. When a beat finds the claim taken over, the step is cancelled and the delivery ends as claim
    /// lost (it writes nothing more); a beat that fails for any other reason is retried at the next beat.
    /// </summary>
    private Task<T> WhileHeartbeatingAsync<T>(Delivery d, Func<CancellationToken, Task<T>> work, CancellationToken ct) =>
        new DurableRunHeartbeat(_time).WhileHeartbeatingAsync(
            IntakeRunStore.ClaimHeartbeat(_options.CurrentValue.ClaimHeartbeatSeconds),
            async stop =>
            {
                await _store.RefreshClaimAsync(d.RunId, d.Owner, stop).ConfigureAwait(false);
                return true;
            },
            work,
            new DurableRunHeartbeatCallbacks(
                ClaimLost: () => new IntakeClaimLostException(d.RunId),
                IsClaimLost: ex => ex is IntakeClaimLostException,
                OnTakenOver: () =>
                    _logger.LogWarning("Intake run {RunId}: the claim was taken over during a long step; the step is cancelled", d.RunId),
                OnBeatFailed: ex =>
                    _logger.LogWarning("Intake run {RunId}: a claim heartbeat failed ({ExceptionType}); retried at the next beat", d.RunId, ex.GetType().Name)),
            ct);

    private Task WhileHeartbeatingAsync(Delivery d, Func<CancellationToken, Task> work, CancellationToken ct) =>
        WhileHeartbeatingAsync(d, async t =>
        {
            await work(t).ConfigureAwait(false);
            return true;
        }, ct);

    /// <summary>The run was not claimed by this delivery (a live claim, or its row changed): write nothing, retry later (Poisoned on the final
    /// delivery, as the invoice lock). <paramref name="reason"/> is a fixed phrase, never content.</summary>
    private JobOutcome Busy(Delivery d, string reason)
    {
        _logger.LogWarning("Intake run job {JobId}: run {RunId} was not claimed ({Reason}); retried later", d.Job.JobId, d.RunId, reason);
        return d.Job.IsFinalDelivery
            ? JobOutcome.Poisoned(d.Job.JobId, JobType, "another delivery is processing this run", d.Job.Attempt, d.Stopwatch.Elapsed)
            : JobOutcome.Failure(d.Job.JobId, JobType, "another delivery is processing this run", d.Job.Attempt, d.Stopwatch.Elapsed);
    }

    private JobOutcome Done(Delivery d) => JobOutcome.Success(d.Job.JobId, JobType, d.Stopwatch.Elapsed);

    /// <summary>Admin-attention text: ids, the stage, closed codes and a harness key; never content. A re-drive does not send an email whose
    /// outcome is unknown, so that hold says what to check first. A hold that the documents' Access Permission causes says so, and what the
    /// administrator can decide.</summary>
    internal static string AttentionText(Guid runId, IntakeRunStage stage, string code, string? detail) =>
        $"Intake run {runId:D} stopped at {stage} ({code}{(detail is null ? string.Empty : $": {detail}")}). "
        + detail switch
        {
            IntakeRunCodes.StatusEmailUnavailable =>
                "The request is returned; only the requester's email is missing. Re-drive the run to send it.",
            EmailReturn.Holds.OutcomeUnknown =>
                "The email may have been sent: check the mailbox's Sent Items first. A re-drive closes the run without sending an email.",
            CoreAncestorResolver.ReturnReleaseHoldCodes.LooserThanSubject or CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned =>
                "The Access Permission of the documents is the reason: a result is already open on the request. "
                + "Set the right Access Permission, then re-drive the run.",
            not null when IntakeDoorReturnBase.DecisionHolds.Contains(detail) =>
                "The run waits for an administrator's decision: the Access Permission of the documents keeps the result from being returned. "
                + "Re-drive the run after an Access Permission was changed, or re-drive it with withoutDocuments=true to finish it without documents.",
            _ => "Fix the cause, then re-drive the run; it resumes from its stored state.",
        };

    internal static string MarkerKey(string marker, Guid runId) => $"intake-{marker}:{runId:N}";

    private static IntakeRunStage StageOf(IntakeRunSnapshot? run) =>
        run?.CurrentStage is { } name && Enum.TryParse<IntakeRunStage>(name, out var stage) ? stage : IntakeRunStage.Receive;

    /// <summary>
    /// The harness stages, in step order, whose steps all have a stored result but which are not yet marked completed. A step's result
    /// can be stored by an engine completion (<see cref="IntakeRunStore.RecordExternalStepResultAsync"/>), which does not know the stage.
    /// </summary>
    /// <remarks>Task 021c-1: a stage is complete only when every subject's key of every one of its steps is stored.</remarks>
    private static List<IntakeRunStage> UnmarkedCompletedStages(IntakeRunState state, IIntakeHarness harness, int subjectCount) =>
        harness.Steps
            .Select(x => x.Stage)
            .Distinct()
            .Where(stage => harness.Steps.Where(x => x.Stage == stage)
                .All(x => Enumerable.Range(0, subjectCount).All(k => state.Steps.ContainsKey(IntakeSubjectKeys.Scope(x.Name, k)))))
            .Select(stage => (IntakeRunStage)(int)stage)
            .Where(stage => !state.IsCompleted(stage))
            .ToList();

    /// <summary>Marks every stage of <see cref="UnmarkedCompletedStages"/> completed, in step order.</summary>
    private static void MarkCompletedStages(IntakeRunState state, IIntakeHarness harness, int subjectCount)
    {
        foreach (var stage in UnmarkedCompletedStages(state, harness, subjectCount))
        {
            state.MarkCompleted(stage);
        }
    }

    /// <summary>The subjects the door fixed (the requester ticked them), before Classify settles the run's subjects; otherwise null.</summary>
    private static List<Guid>? FixedSubjects(IntakeRunState state) =>
        !state.IsCompleted(IntakeRunStage.Classify) && state.SubjectDocumentIds is { Count: > 0 } subjects ? subjects.Distinct().ToList() : null;

    /// <summary>How many subjects the harness runs for: the stored subjects, or 1 for a state stored before subjects existed.</summary>
    private static int SubjectCount(IntakeRunState state) => state.SubjectDocumentIds is { Count: > 0 } subjects ? subjects.Count : 1;

    private static string? RequestTypeToken(IntakeRequestSnapshot request) =>
        request.RequestType is { } option && RequestTypeTokens.TryGetValue(option, out var token) ? token : null;

    /// <summary>
    /// The one place the run classifies a document (task 021c-1), through the shared <see cref="IntakeSubjectClassifier"/> and its cache
    /// (task 021c-4), so the run and the external picker cannot disagree. Null when the document has no readable text, or when the request
    /// type has no classifier (its documents are never sent to the agreement classifier). An untyped request's documents always go to the
    /// agreement classifier (owner decision 2026-12-10). <see cref="FeatureDisabledException"/> reaches the caller: a typed request's run
    /// is held; an untyped request's run goes to triage.
    /// </summary>
    private async Task<IntakeClassification?> ClassifyDocumentAsync(Delivery d, bool untyped, string? requestType, Guid documentId, CancellationToken ct)
    {
        var result = await WhileHeartbeatingAsync(d, t => untyped
            ? _classifier.ClassifyUntypedAsync(documentId, d.RunId, t)
            : _classifier.ClassifyAsync(requestType, documentId, d.RunId, t), ct).ConfigureAwait(false);
        return result.Classification;
    }

    /// <summary>
    /// Task 021c-1: one <see cref="IntakePersistedOutputs"/> from each subject's persist, in subject order. Roles and kinds are keyed
    /// <see cref="IntakeSubjectKeys.Scope"/>(name, k); the output document, standard and return roles are subject 0's first; approval is
    /// required when any subject requires it; refused edits are counted exactly and stored up to the cap, each naming its subject when
    /// there is more than one (task 021c-2), the cap shared fairly between the subjects that have any (<see cref="FairShare{T}"/>, task
    /// 021c-3). One subject: today's value.
    /// </summary>
    private static IntakePersistedOutputs MergeOutputs(IReadOnlyList<IntakeHarnessPersistResult> bySubject)
    {
        var documents = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var results = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var returnRoles = new List<string>();
        for (var subject = 0; subject < bySubject.Count; subject++)
        {
            foreach (var (role, id) in bySubject[subject].DocumentIdsByRole)
            {
                documents[IntakeSubjectKeys.Scope(role, subject)] = id;
            }

            foreach (var (kind, id) in bySubject[subject].ResultIdsByKind)
            {
                results[IntakeSubjectKeys.Scope(kind, subject)] = id;
            }

            var roles = bySubject[subject].ReturnPayload.DocumentRoles;
            returnRoles.AddRange(subject == 0 ? roles : roles.Where(role => !returnRoles.Contains(role, StringComparer.OrdinalIgnoreCase)));
        }

        // Task 021c-2: with more than one subject every stored edit names its subject (0 included), so the approval view can say which
        // document it is in; with one subject the edits stay as the harness gave them (no subject: the stored state is unchanged).
        var refused = bySubject.Count == 1
            ? [bySubject[0].RefusedEdits.ToList()]
            : bySubject.Select((x, subject) => x.RefusedEdits.Select(edit => edit with { Subject = subject }).ToList()).ToList();
        return new IntakePersistedOutputs(
            documents,
            results,
            bySubject[0].OutputDocumentId,
            bySubject.Any(x => x.ApprovalRequired),
            returnRoles,
            bySubject.Select(x => x.SourceStandard).FirstOrDefault(x => x is not null),
            refused.Sum(x => x.Count),
            FairShare(refused, IntakePersistedOutputs.MaxStoredRefusedEdits),
            bySubject.All(x => x.NothingToReturn) && bySubject.All(x => x.UnplacedItems.Count == 0),
            bySubject.Any(x => x.UnplacedItems.Count > 0) ? bySubject.Select(x => x.UnplacedItems.Count).ToList() : null,
            bySubject.Any(x => x.UnplacedItems.Count > 0) ? StoredUnplacedItems(bySubject) : null);
    }

    /// <summary>The unplaced items the run stores, by document: "not read to the end" of every document, and the others as far as
    /// <see cref="IntakePersistedOutputs.MaxStoredUnplacedItems"/> allows. An item names its document when the run has several.</summary>
    private static List<IntakeUnplacedItem> StoredUnplacedItems(IReadOnlyList<IntakeHarnessPersistResult> bySubject)
    {
        var items = bySubject
            .Select((x, subject) => x.UnplacedItems.Select(item => item with { Subject = bySubject.Count == 1 ? null : subject }).ToList())
            .ToList();
        var notReadWhole = items.SelectMany(x => x).Where(x => x.Code == IntakeUnplacedReasons.NotReadWhole).ToList();
        var numbered = items.Select(x => x.Where(item => item.Code != IntakeUnplacedReasons.NotReadWhole).ToList()).ToList();
        return FairShare(numbered, Math.Max(0, IntakePersistedOutputs.MaxStoredUnplacedItems - notReadWhole.Count))
            .Concat(notReadWhole)
            .OrderBy(item => item.Subject ?? 0) // stable: each document keeps its own order, "not read to the end" last
            .ToList();
    }

    /// <summary>
    /// Why the harness's results do not fit together, as a closed code for the hold's text; null when they do. A run ends one way for all its
    /// documents: a document that needs approval or goes back must not disappear behind a triage, or behind "nothing to return".
    /// </summary>
    private static string? PersistContractFault(IReadOnlyList<IntakeHarnessPersistResult> bySubject)
    {
        foreach (var result in bySubject)
        {
            if (result.ApprovalRequired && (result.NothingToReturn || result.UnplacedItems.Count > 0))
            {
                return "outcome_needs_approval";
            }

            if (result.NothingToReturn && HasDocuments(result))
            {
                return "nothing_to_return_with_documents";
            }

            var numbers = new HashSet<int>();
            for (var i = 0; i < result.UnplacedItems.Count; i++)
            {
                var (number, code, _) = result.UnplacedItems[i];
                if (number < 1 || !numbers.Add(number) || !IntakeUnplacedReasons.IsKnown(code)
                    || (code == IntakeUnplacedReasons.NotReadWhole && i != result.UnplacedItems.Count - 1))
                {
                    return "unplaced_item_invalid";
                }
            }
        }

        if (bySubject.Any(x => x.UnplacedItems.Count > 0))
        {
            return bySubject.Any(x => x.ApprovalRequired || HasDocuments(x)) ? "unplaced_items_beside_a_return"
                : bySubject.Any(x => x.UnplacedItems.Count == 0 && !x.NothingToReturn) ? "document_without_outcome"
                : null;
        }

        return bySubject.Any(x => x.NothingToReturn) && !bySubject.All(x => x.NothingToReturn) ? "nothing_to_return_not_every_document" : null;

        // Output documents and refused edits are for an attorney and the requester; neither of these endings shows them to anyone.
        static bool HasDocuments(IntakeHarnessPersistResult x) =>
            x.ReturnPayload.DocumentRoles.Count > 0 || x.DocumentIdsByRole.Count > 0 || x.OutputDocumentId is not null || x.RefusedEdits.Count > 0;
    }

    /// <summary>
    /// Task 021c-3: at most <paramref name="cap"/> entries of <paramref name="bySubject"/>, the slots dealt one at a time to each subject
    /// that still has an entry left (round robin), so no subject takes every slot; each subject keeps its own order and the result is in
    /// subject order. One list: its first <paramref name="cap"/> entries.
    /// </summary>
    private static List<T> FairShare<T>(IReadOnlyList<IReadOnlyList<T>> bySubject, int cap)
    {
        var quota = new int[bySubject.Count];
        for (var left = Math.Min(cap, bySubject.Sum(x => x.Count)); left > 0;)
        {
            for (var subject = 0; subject < bySubject.Count && left > 0; subject++)
            {
                if (quota[subject] < bySubject[subject].Count)
                {
                    quota[subject]++;
                    left--;
                }
            }
        }

        return bySubject.SelectMany((x, subject) => x.Take(quota[subject])).ToList();
    }

    private static bool HasValidSteps(IIntakeHarness harness)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in harness.Steps)
        {
            // Task 021c-1: a step name may not carry the subject separator, or one subject's step would be another subject's key.
            if (string.IsNullOrWhiteSpace(step.Name) || step.Name.Contains(IntakeSubjectKeys.Separator) || !names.Add(step.Name) || !Enum.IsDefined(step.Stage))
            {
                return false;
            }
        }

        return true;
    }

    private static readonly string StagesJson = JsonSerializer.Serialize(Enum.GetNames<IntakeRunStage>());

    private static IntakeRunJobPayload? ParsePayload(JsonDocument? payload)
    {
        if (payload is null)
        {
            return null;
        }

        try
        {
            var parsed = payload.Deserialize<IntakeRunJobPayload>(PayloadJson);
            return parsed is { RequestId: var r, RunId: var run } && r != Guid.Empty && run != Guid.Empty ? parsed : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Delivery(JobContract Job, Guid RequestId, Guid RunId, string Owner, Stopwatch Stopwatch);
}

/// <summary>
/// Task 016: the triage step's evaluation trigger was not queued (<see cref="SignalEvaluationTrigger.EnqueueAsync"/> answered false). A
/// transient failure: the delivery is retried, and the final delivery holds the run (<see cref="IntakeRunCodes.TriageTriggerNotQueued"/>);
/// the run is never Completed without its trigger.
/// </summary>
public sealed class IntakeTriageTriggerNotQueuedException(Guid runId)
    : Exception($"Intake run {runId}: the triage Signal trigger was not queued.")
{
    public Guid RunId { get; } = runId;
}

/// <summary>
/// Task 016 follow-up: the approval step's evaluation trigger was not queued (<see cref="SignalEvaluationTrigger.EnqueueAsync"/> answered
/// false). A transient failure, the triage step's rule: the delivery is retried, and the final delivery holds the run
/// (<see cref="IntakeRunCodes.ApprovalTriggerNotQueued"/>); the run is never marked as waiting without its trigger.
/// </summary>
public sealed class IntakeApprovalTriggerNotQueuedException(Guid runId)
    : Exception($"Intake run {runId}: the approval Signal trigger was not queued.")
{
    public Guid RunId { get; } = runId;
}

/// <summary>
/// The email of a run with nothing to return failed before the send (issue 5139). A transient failure: the delivery is retried, and the final
/// delivery holds the run (<see cref="IntakeRunCodes.StatusEmailUnavailable"/>).
/// </summary>
public sealed class IntakeStatusEmailNotSentException(Guid runId)
    : Exception($"Intake run {runId}: the requester's status email was not sent.")
{
    public Guid RunId { get; } = runId;
}
