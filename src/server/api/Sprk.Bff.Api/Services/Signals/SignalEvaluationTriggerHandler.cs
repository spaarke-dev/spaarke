using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>What raised an event-triggered Signal evaluation (task 032; D-12, D-48).</summary>
public enum SignalTriggerKind
{
    /// <summary>A communication was classified (the triage category is persisted): a fee or scope email may now hold.</summary>
    Classification,

    /// <summary>A <c>sprk_budgetrevision</c> was created: the <c>notExists</c> half of Path B may now be false.</summary>
    BudgetRevision,

    /// <summary>A communication was filed to a core record (association confirmed, D-48).</summary>
    AssociationConfirmed,

    /// <summary>Task 228 (#1991, DI-101): an inquiry's disposition was recorded and its "Record the outcome" To Do completed. The
    /// subject is that To Do; its open Do-lane Signal no longer holds. The one kind that evaluates the Do lane
    /// (<see cref="SignalEvaluationTrigger.IncludesDoLane"/>).</summary>
    InquiryDisposition,

    /// <summary>spaarke-intake-pipeline-r1 task 017 (ontology-r1 condition (a)3): an intake run reached its Approve stage and moved its
    /// request (<c>sprk_servicerequest</c>, the subject) to Awaiting approval. The intake approval policy may now hold; the source is the
    /// run (<c>sprk_processingjob</c>). Decide lane only (<see cref="SignalEvaluationTrigger.IncludesDoLane"/> is false).</summary>
    IntakeAwaitingApproval,

    /// <summary>spaarke-intake-pipeline-r1 task 016: an intake request's Needs triage stage changed. Raised by the run when it moves the
    /// request (<c>sprk_servicerequest</c>, the subject) to Needs triage (the source is the run), so the intake triage policy raises its
    /// Work Item; and by the <c>complete-triage</c> commit follow-up after the request moved on to In review (the source is the request
    /// itself: the follow-up knows the landed write, not the Signal), so the item closes ConditionCleared. Decide lane only (<see cref="SignalEvaluationTrigger.IncludesDoLane"/> is false).</summary>
    IntakeNeedsTriage,
}

/// <summary>Stable <see cref="EventId"/>s for the event triggers (task 032). Kept beside the trigger, not in
/// <see cref="OntologyWriterEvents"/>, so a parallel task adding an id there cannot collide with these.</summary>
public static class SignalTriggerEvents
{
    /// <summary>Error: the trigger could not be queued. The event is NOT lost - the nightly pass is the backstop - but it is no
    /// longer live, so it is logged with the exception (App Insights <c>exceptions</c>), never swallowed quietly.</summary>
    public static readonly EventId EnqueueFailed = new(50340, nameof(EnqueueFailed));

    /// <summary>Error: a queued trigger could not finish; the message is abandoned and redelivered, and dead-lettered after
    /// the last delivery (never dropped).</summary>
    public static readonly EventId HandlerFailed = new(50341, nameof(HandlerFailed));

    /// <summary>Information: one trigger finished. Counts only; no fact values, no sentence.</summary>
    public static readonly EventId HandlerCompleted = new(50342, nameof(HandlerCompleted));

    /// <summary>Warning: an enqueue exceeded <see cref="SignalEvaluationTrigger.EnqueueTimeout"/> and was abandoned (the nightly pass covers it).</summary>
    public static readonly EventId EnqueueTimedOut = new(50343, nameof(EnqueueTimedOut));

    /// <summary>Warning: the filing path could not read the communication it just filed (a fault or the
    /// <c>FiledCommunicationSignalTrigger.ReadTimeout</c>), so no Signal trigger was queued for it (D-48, #1659); the nightly
    /// pass covers it.</summary>
    public static readonly EventId FilingReadFailed = new(50344, nameof(FilingReadFailed));

    /// <summary>Warning: a trigger finished, but Dataverse refused one or more Signal writes for want of a privilege (0x80040299 /
    /// 0x80040220). Deterministic, so the message is completed, not redelivered (K1); the writer's Error names the owner team.</summary>
    public static readonly EventId HandlerAccessDenied = new(50345, nameof(HandlerAccessDenied));
}

/// <summary>
/// The enqueue side of the event triggers (task 032; spec FR-13, FR-14a; D-12, D-48): ONE place that turns "this happened to
/// this record" into an ADR-004 job for <see cref="SignalEvaluationTriggerHandler"/>. The classification path, the budget-revision
/// create and the association-confirmed filing path all call this; none of them evaluates anything.
/// </summary>
/// <remarks>
/// <para><b>Never throws.</b> The callers sit on paths that must not fail because a Signal could not be refreshed live (enrichment,
/// a decision that has already written a revision). A failed enqueue is logged at Error with the exception and returns false;
/// the nightly pass re-evaluates the subject within a day, which is why a failure here is a delay, not a lost event.</para>
/// <para><b>Idempotency key (ADR-004).</b> <c>signal-eval-{kind}-{subjectId}-{sourceId}</c>, deterministic from the event.
/// The handler is idempotent by construction (it writes only what changed, D-61), so a redelivered or repeated trigger is safe
/// and is NOT marked processed: a second classification of the same communication must evaluate again.</para>
/// <para>§11: <i>Existing</i> - <see cref="JobSubmissionService"/> queues jobs; nothing queues a Signal evaluation.
/// <i>Extension</i> - it is reused as is; this class only fixes the payload shape for three callers. <i>Cost of doing nothing</i> - each caller would hand-roll the payload and
/// the failure handling, and the three would drift.</para>
/// </remarks>
public class SignalEvaluationTrigger
{
    /// <summary>The job type the main queue routes to <see cref="SignalEvaluationTriggerHandler"/>.</summary>
    public const string JobTypeName = "SignalEvaluationTrigger";

    /// <summary>The longest an enqueue may hold its caller. A degraded Service Bus must not stall a request (the classification
    /// path, the decision commit route); on timeout the enqueue is logged at Warning and abandoned, and the nightly pass covers it.</summary>
    public static readonly TimeSpan EnqueueTimeout = TimeSpan.FromSeconds(5);

    private readonly JobSubmissionService _jobs;
    private readonly ILogger<SignalEvaluationTrigger> _logger;

    public SignalEvaluationTrigger(JobSubmissionService jobs, ILogger<SignalEvaluationTrigger> logger)
    {
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Queues an evaluation of the Decide-lane policies for one subject (<paramref name="subjectEntity"/>,
    /// <paramref name="subjectId"/>); for <see cref="SignalTriggerKind.InquiryDisposition"/> (task 228) the Do-lane policies too, so the
    /// completed inquiry To Do's Signal closes now (<see cref="IncludesDoLane"/>). <paramref name="sourceId"/> is the record that raised
    /// it (the communication, the revision or the inquiry) and only names the job. Returns whether the job was queued.</summary>
    public virtual Task<bool> EnqueueAsync(
        SignalTriggerKind kind, string subjectEntity, Guid subjectId, Guid sourceId, string? correlationId = null, CancellationToken ct = default) =>
        EnqueueCoreAsync(kind, subjectEntity, subjectId, sourceId, context: null, contextPolicyCode: null, correlationId, ct);

    /// <summary>
    /// spaarke-intake-pipeline-r1 (owner, 2026-12-11): <see cref="EnqueueAsync"/> with CONTEXT evidence lines the raiser already knows (the
    /// intake approval's review outputs and submitted documents). The evaluation adds them to the subject's hit as context lines (no
    /// clause: "context, not tested"), so they are written on the Signal it creates and NEVER decide whether the policy holds, re-raises or
    /// closes (<see cref="SignalReevaluationJob.EvaluateSubjectAsync"/>). Lines a payload cannot carry are dropped, never failing the trigger.
    /// </summary>
    /// <remarks>§11: <i>Existing</i> - <see cref="EnqueueAsync"/> queues the same job; the evaluator's witness lines come only from
    /// <c>exists</c> clauses. <i>Extension</i> - the payload record gains one optional member and the handler forwards it; a separate
    /// method (not an optional parameter) keeps every existing caller and test double of <see cref="EnqueueAsync"/> unchanged.
    /// <i>Cost of doing nothing</i> - the intake approval Work Item says "No evidence was recorded" and the attorney cannot open the review
    /// they are approving.</remarks>
    public virtual Task<bool> EnqueueWithContextAsync(
        SignalTriggerKind kind, string subjectEntity, Guid subjectId, Guid sourceId, IReadOnlyList<SignalEvidenceRef> context,
        string contextPolicyCode, string? correlationId = null, CancellationToken ct = default) =>
        EnqueueCoreAsync(kind, subjectEntity, subjectId, sourceId, context, contextPolicyCode, correlationId, ct);

    private async Task<bool> EnqueueCoreAsync(
        SignalTriggerKind kind, string subjectEntity, Guid subjectId, Guid sourceId, IReadOnlyList<SignalEvidenceRef>? context,
        string? contextPolicyCode, string? correlationId, CancellationToken ct)
    {
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(subjectEntity);
            if (subjectId == Guid.Empty) throw new ArgumentException("A subject id is required.", nameof(subjectId));

            var kindName = KindName(kind);
            var job = new JobContract
            {
                JobId = Guid.NewGuid(),
                JobType = JobTypeName,
                SubjectId = subjectId.ToString("D", CultureInfo.InvariantCulture),
                CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? Guid.NewGuid().ToString("D") : correlationId,
                IdempotencyKey = $"signal-eval-{kindName}-{subjectId:D}-{sourceId:D}",
                Payload = JsonSerializer.SerializeToDocument(new TriggerPayload(
                    kindName, subjectEntity, subjectId, sourceId,
                    context is { Count: > 0 } && !string.IsNullOrWhiteSpace(contextPolicyCode) ? context : null,
                    context is { Count: > 0 } && !string.IsNullOrWhiteSpace(contextPolicyCode) ? contextPolicyCode.Trim() : null)),
            };

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(EnqueueTimeout);
            try
            {
                await _jobs.SubmitJobAsync(job, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                _logger.LogWarning(SignalTriggerEvents.EnqueueTimedOut,
                    "[SIGNAL-TRIGGER] queuing the {Kind} trigger for {SubjectEntity} {SubjectId} (source {SourceId}) took longer than " +
                    "{TimeoutSeconds} s and was abandoned; the nightly pass will pick it up.",
                    kindName, subjectEntity, subjectId, sourceId, EnqueueTimeout.TotalSeconds);
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Swallowed on purpose (the caller must not fail), so it is logged with the exception: App Insights `exceptions`.
            _logger.LogError(SignalTriggerEvents.EnqueueFailed, ex,
                "[SIGNAL-TRIGGER] could not queue the {Kind} trigger for {SubjectEntity} {SubjectId} (source {SourceId}); " +
                "the nightly pass will pick it up ({ExceptionType}).",
                KindName(kind), subjectEntity, subjectId, sourceId, ex.GetType().Name);
            return false;
        }
    }

    internal static string KindName(SignalTriggerKind kind) => kind switch
    {
        SignalTriggerKind.Classification => "classification",
        SignalTriggerKind.BudgetRevision => "budget-revision",
        SignalTriggerKind.AssociationConfirmed => "association-confirmed",
        SignalTriggerKind.InquiryDisposition => "inquiry-disposition",
        SignalTriggerKind.IntakeAwaitingApproval => "intake-awaiting-approval",
        SignalTriggerKind.IntakeNeedsTriage => "intake-needs-triage",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown trigger kind."),
    };

    /// <summary>
    /// Task 228 (#1991): whether a trigger of <paramref name="kindName"/> also evaluates the Do-lane policies about its subject. Only
    /// <see cref="SignalTriggerKind.InquiryDisposition"/>: its subject is a To Do just completed by the disposition route, and its Do-lane
    /// Signal is what must close (D-12's cadence is otherwise unchanged: every other trigger evaluates the Decide lane only).
    /// </summary>
    internal static bool IncludesDoLane(string kindName) =>
        string.Equals(kindName, KindName(SignalTriggerKind.InquiryDisposition), StringComparison.Ordinal);

    /// <param name="Context">The raiser's context evidence lines (<see cref="EnqueueWithContextAsync"/>); null, and not serialized, when none.</param>
    /// <param name="ContextPolicyCode">The ONE policy the context lines belong to (a subject can hold several Decide-lane policies at once);
    /// null, and not serialized, when there are no lines. Lines with no policy code are not applied to any policy.</param>
    internal sealed record TriggerPayload(
        string Kind, string SubjectEntity, Guid SubjectId, Guid SourceId,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyList<SignalEvidenceRef>? Context = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? ContextPolicyCode = null);
}

/// <summary>
/// The ADR-004 <see cref="IJobHandler"/> behind the event triggers (task 032; D-12, D-48; task 228's inquiry disposition, which also
/// evaluates the Do lane, <see cref="SignalEvaluationTrigger.IncludesDoLane"/>). It evaluates the Decide-lane
/// policies for ONE subject by calling <see cref="SignalReevaluationJob.EvaluateSubjectAsync"/> - the nightly job's own
/// evaluate, plan and write path, so the episode-scoped key, the re-raise rule, secure-child ownership (D-33) and the
/// "never close a Resolved Signal" rule apply exactly as nightly. It contains no evaluation logic of its own.
/// </summary>
/// <remarks>
/// <para><b>No silent failure.</b> A payload that cannot be read, or a run refused for an answer a retry does not change, is Poisoned and logged at Error. A
/// pass that could not read or write something is a Failure: the message is abandoned and redelivered, then dead-lettered after
/// the last delivery by <c>ServiceBusJobProcessor</c>. Every such path logs with <see cref="SignalTriggerEvents.HandlerFailed"/>.</para>
/// <para><b>Placement (ADR-004, ADR-052).</b> A queue consumer on the existing main-queue seam; the evaluator is not called from
/// the classification path, so enrichment latency is not coupled to evaluation.</para>
/// <para>§11: <i>Existing</i> - the 58 other handlers are unrelated domains. <i>Extension</i> - the seam and the evaluator are
/// reused; only the glue is new. <i>Cost of doing nothing</i> - a fee-change email surfaces the next morning, and a Work Item keeps
/// asserting "no budget revision" after one was recorded.</para>
/// </remarks>
public sealed class SignalEvaluationTriggerHandler : IJobHandler
{
    private readonly SignalReevaluationJob _job;
    private readonly ILogger<SignalEvaluationTriggerHandler> _logger;

    public SignalEvaluationTriggerHandler(SignalReevaluationJob job, ILogger<SignalEvaluationTriggerHandler> logger)
    {
        _job = job ?? throw new ArgumentNullException(nameof(job));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobType => SignalEvaluationTrigger.JobTypeName;

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var stopwatch = Stopwatch.StartNew();

        if (!TryReadPayload(job, out var kind, out var subjectEntity, out var subjectId))
        {
            _logger.LogError(SignalTriggerEvents.HandlerFailed,
                "[SIGNAL-TRIGGER] job {JobId} has an unreadable payload; it is poisoned (a retry cannot fix it).", job.JobId);
            return JobOutcome.Poisoned(job.JobId, JobType, "Invalid signal trigger payload", job.Attempt, stopwatch.Elapsed);
        }

        try
        {
            var context = ReadContext(job, kind);
            var result = await _job.EvaluateSubjectAsync(
                subjectEntity, subjectId, ct, includeDoLane: SignalEvaluationTrigger.IncludesDoLane(kind),
                contextEvidence: context?.Lines, contextPolicyCode: context?.PolicyCode).ConfigureAwait(false);
            if (result.NeedsRetry)
            {
                _logger.LogError(SignalTriggerEvents.HandlerFailed,
                    "[SIGNAL-TRIGGER] {Kind} trigger for {SubjectEntity} {SubjectId} did not finish (policyFailures={PolicyFailures}, " +
                    "refused={Refused}); it will be redelivered (attempt {Attempt}, delivery {Delivery}).",
                    kind, subjectEntity, subjectId, result.PolicyFailures, result.Refused, job.Attempt, job.DeliveryCount);
                return JobOutcome.Failure(job.JobId, JobType,
                    $"policyFailures={result.PolicyFailures}, refused={result.Refused}", job.Attempt, stopwatch.Elapsed);
            }

            if (result.AccessDenied > 0)
            {
                // K1: a privilege refusal is a defined outcome, not a fault. Completing the message is the only honest answer: a
                // redelivery is refused the same way until an administrator fixes the privilege, and would only repeat the Error.
                // The writer's WriteRefused Error (once) carries the reason, the exception and, for a create or re-own, the owner team;
                // the nightly pass writes the Signal once the privilege is fixed.
                _logger.LogWarning(SignalTriggerEvents.HandlerAccessDenied,
                    "[SIGNAL-TRIGGER] {Kind} trigger for {SubjectEntity} {SubjectId} completed WITHOUT {AccessDenied} Signal write(s): " +
                    "Dataverse refused them (reason={Reason}). Not retried: a redelivery is refused the same way. See the preceding " +
                    "WriteRefused log for the record and team; the nightly pass picks the subject up once the privilege is fixed.",
                    kind, subjectEntity, subjectId, result.AccessDenied, OntologyWriterFailureReason.DataverseAccessDenied);
            }

            _logger.LogInformation(SignalTriggerEvents.HandlerCompleted,
                "[SIGNAL-TRIGGER] {Kind} trigger for {SubjectEntity} {SubjectId} done: policies={Policies} hits={Hits} " +
                "created={Created} updated={Updated} closed={Closed} invalidPolicies={Invalid} scopedNotEvaluated={Scoped} " +
                "durationMs={DurationMs} correlationId={CorrelationId}",
                kind, subjectEntity, subjectId, result.PoliciesEvaluated, result.Hits, result.Created, result.Updated,
                result.Closed, result.InvalidPolicies, result.ScopedNotEvaluated, (long)stopwatch.Elapsed.TotalMilliseconds,
                job.CorrelationId);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }
        catch (SignalEvaluationRefusedException refused) when (!refused.CanRetry)
        {
            // Data-onboarding task 041: the answer was no, so a redelivery gets the same one. The nightly pass evaluates the subject once the
            // reads are proven again.
            _logger.LogError(SignalTriggerEvents.HandlerFailed, refused,
                "[SIGNAL-TRIGGER] {Kind} trigger for {SubjectEntity} {SubjectId} was refused ({Code}, {Reason}); it is poisoned (a retry cannot fix it).",
                kind, subjectEntity, subjectId, SignalEvaluationRefusedException.Code, refused.Reason);
            return JobOutcome.Poisoned(job.JobId, JobType, $"{SignalEvaluationRefusedException.Code}: {refused.Reason}", job.Attempt, stopwatch.Elapsed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(SignalTriggerEvents.HandlerFailed, ex,
                "[SIGNAL-TRIGGER] {Kind} trigger for {SubjectEntity} {SubjectId} threw ({ExceptionType}); it will be redelivered " +
                "(attempt {Attempt}, delivery {Delivery}).",
                kind, subjectEntity, subjectId, ex.GetType().Name, job.Attempt, job.DeliveryCount);
            return JobOutcome.Failure(job.JobId, JobType, ex.GetType().Name, job.Attempt, stopwatch.Elapsed);
        }
    }

    private static bool TryReadPayload(JobContract job, out string kind, out string subjectEntity, out Guid subjectId)
    {
        kind = string.Empty;
        subjectEntity = string.Empty;
        subjectId = Guid.Empty;
        if (job.Payload?.RootElement is not { ValueKind: JsonValueKind.Object } root) return false;

        kind = Read(root, "kind") ?? string.Empty;
        subjectEntity = Read(root, "subjectEntity") ?? string.Empty;
        return IsKnownKind(kind)
               && subjectEntity.Length > 0
               && Guid.TryParse(Read(root, "subjectId"), out subjectId)
               && subjectId != Guid.Empty;
    }

    /// <summary>The most context lines one trigger carries onto a Signal (a run has a handful of documents; a bound, not a target).</summary>
    internal const int MaxContextLines = 50;

    /// <summary>The context lines of one trigger and the code of the one policy they belong to.</summary>
    private sealed record TriggerContext(string PolicyCode, IReadOnlyList<SignalEvidenceRef> Lines);

    private static readonly JsonSerializerOptions ContextJson = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// The payload's context evidence lines (<see cref="SignalEvaluationTrigger.EnqueueWithContextAsync"/>), or null when it carries none.
    /// Each line is forced to a CONTEXT line (no clause, so it can never count as a tested witness) and a line without a kind, a ref or a
    /// tier is dropped. A member that cannot be read is logged and ignored: missing evidence never fails or delays the evaluation.
    /// </summary>
    private TriggerContext? ReadContext(JobContract job, string kind)
    {
        if (job.Payload?.RootElement is not { ValueKind: JsonValueKind.Object } root) return null;
        // Lines belong to ONE policy (the payload's contextPolicyCode): with no code they are applied to no policy.
        if (Read(root, "contextPolicyCode") is not { } policyCode || string.IsNullOrWhiteSpace(policyCode)) return null;
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, "context", StringComparison.OrdinalIgnoreCase) || property.Value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            try
            {
                var lines = property.Value.Deserialize<List<SignalEvidenceRef?>>(ContextJson) ?? [];
                var kept = lines
                    .Where(l => l is not null && !string.IsNullOrWhiteSpace(l.Kind) && !string.IsNullOrWhiteSpace(l.Ref) && !string.IsNullOrWhiteSpace(l.Tier))
                    .Take(MaxContextLines)
                    .Select(l => l! with { Clause = null })
                    .ToList();
                return kept.Count == 0 ? null : new TriggerContext(policyCode.Trim(), kept);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            {
                _logger.LogWarning(
                    "[SIGNAL-TRIGGER] job {JobId} ({Kind}) carries context evidence that cannot be read ({ExceptionType}); it is evaluated without it.",
                    job.JobId, kind, ex.GetType().Name);
                return null;
            }
        }

        return null;
    }

    private static string? Read(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
            {
                return property.Value.GetString();
            }
        }

        return null;
    }

    private static bool IsKnownKind(string kind) =>
        Enum.GetValues<SignalTriggerKind>().Any(k => string.Equals(SignalEvaluationTrigger.KindName(k), kind, StringComparison.Ordinal));
}
