using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// The payload of one <see cref="EvaluateActionJobHandler"/> job: ids, and two short tokens. Nothing else travels in the queue (ADR-004,
/// ADR-015, the project's job-payload rule): the Action's type and date are read from its <c>sprk_event</c> row, the facts from the fact
/// resolver, the rules from the applied release.
/// </summary>
/// <param name="ActionEventId">The source Action's <c>sprk_event</c> row.</param>
/// <param name="RightId">The right the Action is about.</param>
/// <param name="FamilyId">The family the Action names, when it names one: a record of the run, which decides nothing. The right's family is the one in its facts.</param>
/// <param name="PassKey">What distinguishes this evaluation of the Action from another of the same Action (a recalculation id, a docket-build id); 1 to 48 of letters, digits and <c>_ . : -</c>. Null: <see cref="EvaluateActionJobHandler.DefaultPassKey"/>.</param>
/// <param name="AsOfDate">The run's as-of date, <c>yyyy-MM-dd</c> (a docket build evaluates as of its cutover). Null: the UTC date the first delivery ran.</param>
public sealed record EvaluateActionPayload(Guid ActionEventId, Guid RightId, Guid? FamilyId = null, string? PassKey = null, string? AsOfDate = null);

/// <summary>Event ids of <see cref="EvaluateActionJobHandler"/> and <see cref="RunRecorder"/> (the rules evaluation range is 50500-50519).</summary>
public static class RulesEvaluationEvents
{
    /// <summary>Information: a run finished (its status, release and plan hash).</summary>
    public static readonly EventId RunFinished = new(50500, nameof(RunFinished));

    /// <summary>Information: the run was already complete; nothing was done.</summary>
    public static readonly EventId RunAlreadyDone = new(50501, nameof(RunAlreadyDone));

    /// <summary>Warning: a delivery did not finish and will be retried (the code says why).</summary>
    public static readonly EventId RunRetry = new(50502, nameof(RunRetry));

    /// <summary>Error: the run failed and no retry will be made (the code says why).</summary>
    public static readonly EventId RunFailed = new(50503, nameof(RunFailed));

    /// <summary>Error: the payload is unreadable or the Action no longer exists; no run was written.</summary>
    public static readonly EventId RunSkipped = new(50504, nameof(RunSkipped));

    /// <summary>Warning: no owner could be resolved for the run, so it was not created.</summary>
    public static readonly EventId RunOwnerRefused = new(50505, nameof(RunOwnerRefused));

    /// <summary>Information: a retried run evaluated to a different plan than an earlier delivery stored.</summary>
    public static readonly EventId PlanChangedOnRetry = new(50506, nameof(PlanChangedOnRetry));

    /// <summary>Information: another delivery already took the run past this write; nothing was written and nothing is redone.</summary>
    public static readonly EventId RunSuperseded = new(50507, nameof(RunSuperseded));

    /// <summary>Error: the run row was not written by this application alone, or disagrees with the job; the run is refused (uac-r2 access review F1).</summary>
    public static readonly EventId RunRefused = new(50508, nameof(RunRefused));

    /// <summary>Warning: a redelivery found no run row (it was deleted, or never created) and created it anew.</summary>
    public static readonly EventId RunRecreated = new(50509, nameof(RunRecreated));

    /// <summary>Information: a redelivery executes the plan an earlier delivery began executing (it is not evaluated again).</summary>
    public static readonly EventId PlanResumed = new(50510, nameof(PlanResumed));

    /// <summary>
    /// Warning (counted; task 411-pre): the executor created a rule Task, or a held Task item, with no office time zone. The code says why
    /// (<c>PlanExecutor.OfficeZoneOf</c>); the miss sweep (task 411) skips such a Task with its own counted code. Ids only.
    /// </summary>
    public static readonly EventId OfficeZoneNotStamped = new(50511, nameof(OfficeZoneNotStamped));

    /// <summary>
    /// Warning (task 411-pre): a resumed delivery could not read the calendars of the release its plan was evaluated under (read by its id), so
    /// the Tasks it creates carry no office zone. The current release is never used in its place.
    /// </summary>
    public static readonly EventId OfficeZonesUnavailable = new(50512, nameof(OfficeZonesUnavailable));

    /// <summary>
    /// Error (task 411c R3, uac-r2 ruling A): the Action's own right could not be trusted, or the payload names another right; nothing was
    /// evaluated or written and no run row was created. The code says why; ids only.
    /// </summary>
    public static readonly EventId ActionRightRefused = new(50513, nameof(ActionRightRefused));

    /// <summary>
    /// Warning (uac-r2 IP 062 pass 2 F2): IP's creating Action is not evaluated: its code is not its right's mapped creating code or its base
    /// date is not the right's own (a person's edit), or an engine row carries an IP code. The run is failed, never retried. Ids and the code only.
    /// </summary>
    public static readonly EventId BaseDateRefused = new(50514, nameof(BaseDateRefused));

    /// <summary>Warning (uac-r2 IP 062 pass 2 F2): the base-date check could not read what it needs (the fault's type name only). The delivery is retried.</summary>
    public static readonly EventId BaseDateUnavailable = new(50515, nameof(BaseDateUnavailable));

    /// <summary>Warning (#4382, uac-r2 pass 1 K-1): an intact run row's stored result does not read as a run; the write that needed it was not applied (ids and code only).</summary>
    public static readonly EventId RunStateUnreadable = new(50516, nameof(RunStateUnreadable));

    /// <summary>
    /// Warning (counted; H-4, uac-r2 pass 1 F2): a completion Action's completed Task could not be named from trusted data (a Task-side code,
    /// <c>CompletionRegardingCodes.TaskSide</c>). The Action is evaluated with no regarding, as before H-4, so only its <c>on: outcome</c> remedies
    /// are lost; every other rule its code triggers (a next period, a close) is still planned. Ids and the code only.
    /// </summary>
    public static readonly EventId CompletionRegardingDropped = new(50517, nameof(CompletionRegardingDropped));

    /// <summary>
    /// Information (task 405a, owner decision Q-IP-4043): the run's right is Closed, so the run was Skipped
    /// (<see cref="EvaluateActionJobHandler.SubjectInactiveCode"/>): nothing was evaluated or executed. Ids and the code only.
    /// </summary>
    public static readonly EventId SubjectInactive = new(50518, nameof(SubjectInactive));

    /// <summary>
    /// Warning (task 405a, Q-IP-4043): the right's lifecycle could not be read (the fault's type name only), so the run is not evaluated as
    /// active: the delivery is retried (<see cref="EvaluateActionJobHandler.SubjectStateUnavailableCode"/>).
    /// </summary>
    public static readonly EventId SubjectStateUnavailable = new(50519, nameof(SubjectStateUnavailable));
}

/// <summary>
/// <c>rules.evaluate</c> (spaarke-rules-engine-r1 task 401, FR-17): the ADR-004 <see cref="IJobHandler"/> that evaluates one Action of
/// one right with the applied release and records the run. Facts (task 400), the compiled index (task 210), the evaluation
/// (<see cref="Evaluator"/>, the one entry point), the run record (<see cref="RunRecorder"/>), then the plan goes to
/// <see cref="IPlanExecutor"/> (the null executor until task 402).
/// </summary>
/// <remarks>
/// <para><b>Once per run.</b> The run's id is deterministic (<see cref="RunRecorder.RunIdFor"/>), so a retry, a duplicate delivery and a
/// re-drive find the same row and never make a second. A Completed run is left as it is (no second evaluation, no second hand-off); a row
/// left InProgress or Failed is taken up again with the as-of date and instant its first delivery stored, so the retry evaluates what the
/// first delivery would have. The effects of the plan are the executor's to make once (task 402's atomic claims, keyed on the plan's
/// intent ids); this job never relies on the run record for that.</para>
/// <para><b>One plan per run once execution began.</b> Before the executor is called, the run row is written with the plan, its hash, the
/// release, the settings version and the marker <see cref="ExecutionStarted"/> (<see cref="RunRecorder.NoteExecutionStartedAsync"/>). A
/// later delivery of a run whose earlier delivery began executing (the marker, or any stored execution result) does not evaluate again: it
/// hands the stored plan to the executor with the original release and settings version, so the claims an earlier delivery made are found,
/// not duplicated under a new release's intent ids. A plan that would not fit the row is not executed (<see cref="PlanTooLargeCode"/>), and
/// a run that began executing whose stored plan is gone or does not match its hash fails closed (<see cref="PlanLostCode"/>); neither is
/// retried. A run whose earlier deliveries never reached execution is evaluated again on the release applied now.</para>
/// <para><b>Outcomes.</b> Success: a run finished as Completed or CompletedWithDiagnostics (missing facts, a conflict, a content defect, a
/// right whose facts cannot be read: all are diagnostics, stored, never an exception), or an already complete run. Failure (redelivered
/// 1/2/4/8 minutes, five deliveries, <see cref="JobContract.MaxDeliveryCount"/>, then dead-lettered): no release applied or readable yet,
/// an owner not resolved, a fault of Dataverse or the facts source, an executor that failed. Poisoned: an unreadable payload, an Action
/// that does not exist or has no type or date, an evaluator fault (a retry cannot change it), a fact source of an unsupported contract
/// version, or a fact resolver that cannot be built here. Nothing escapes except cancellation. Faults are logged by exception type and
/// stable code, never the message (it can carry content).</para>
/// <para><b>Identity.</b> Background: the facts are read as <see cref="FactCaller.ForBackgroundRun"/> (the BFF managed identity; a
/// walled right is readable and its result goes only into this run's own row, owned over the Action) and the rows are written app-only
/// (uac-r2 engine identity conditions). No person is recorded. The Action's declared facts (<c>action.receivedDate</c>, a family's member
/// list) are not supplied yet: a rule that reads one reports it missing (never defaulted). The right's open blocks are (task 411c R3 S4):
/// read app-only by the engine's own stamp (<see cref="EngineOpenBlockReader"/>), and a read that cannot answer fails the run.</para>
/// <para><b>The job is trusted, the row is not (uac-r2 access review F1).</b> The run id, Action, right and pass key come from the payload, and
/// so does the as-of when it names one; a stored run is used only when this application alone wrote it and it agrees with the payload
/// (<see cref="RunRecorder.Verify"/>). A run row a person created or changed is written Failed <see cref="RunRecorder.TamperedCode"/> and the
/// delivery is Poisoned: it is never completed and never taken up again. A genuine run whose as-of differs from the payload's is left as it
/// is and the delivery is Poisoned (<see cref="RunRecorder.PayloadConflictCode"/>). A run row deleted between deliveries is created anew by
/// the next one (logged, 50509); one deleted during a delivery is a fault of that delivery and its plan is not executed.</para>
/// <para><b>Dependencies are resolved when a job runs, not when the handler is built.</b> <c>ServiceBusJobProcessor</c> builds every
/// registered <see cref="IJobHandler"/> for every message of every job type. A handler that took the store, the file service and the
/// fact selector in its constructor would add them to every job's scope, and the selector refuses to be built outside Development and
/// Testing while the IP fact source (IP task 061) is not wired (<c>FactResolverSelector</c>): that would dead-letter every job of the BFF,
/// not only this one. So the constructor takes only the service provider, the clock and the logger.</para>
/// <para>Placement (ADR-004, ADR-052): a queue consumer on the main queue, no workload of its own. §11: no existing handler evaluates
/// an Action; without it Actions are never evaluated (FR-17).</para>
/// </remarks>
public sealed partial class EvaluateActionJobHandler : IJobHandler
{
    /// <summary>The job type.</summary>
    public const string JobTypeName = "rules.evaluate";

    /// <summary>The pass key of a payload that names none.</summary>
    public const string DefaultPassKey = "evaluate";

    /// <summary>The tenant key of the compiled index: one BFF serves one Dataverse environment, so one key names its one index.</summary>
    public const string TenantKey = "environment";

    /// <summary>
    /// The settings version a run records when no docketing settings exist yet (no <c>DK-SETTINGS</c> policy; task 418,
    /// <see cref="SettingsVersionOfAsync"/>). Equal to <see cref="CompiledIndexCache.UnversionedSettings"/>.
    /// </summary>
    public const string UnversionedSettings = CompiledIndexCache.UnversionedSettings;

    /// <summary>The run error code when the docketing settings cannot be read or used (task 418; retried).</summary>
    internal const string SettingsUnavailableCode = "rules.settings.unavailable";

    /// <summary>The delivery faulted outside of what has a code of its own; retried.</summary>
    internal const string RunFaultCode = "rules.run.fault";

    /// <summary>The Action has no type code or no base date: final.</summary>
    internal const string ActionIncompleteCode = "rules.action.incomplete";

    /// <summary>No source of facts is set up: final.</summary>
    internal const string FactsNotConfiguredCode = "rules.facts.not_configured";

    /// <summary>The facts are of a contract version this build does not know: final.</summary>
    internal const string FactsContractVersionCode = "rules.facts.contract_version";

    /// <summary>The facts could not be read; retried.</summary>
    internal const string FactsFaultCode = "rules.facts.fault";

    /// <summary>No rules release is in force; retried.</summary>
    internal const string ReleaseNoneCode = "rules.release.none";

    /// <summary>The rules release is being activated; retried.</summary>
    internal const string ReleasePendingCode = "rules.release.pending";

    /// <summary>The rules release could not be loaded, for a reason without a code of its own; retried.</summary>
    internal const string ReleaseUnavailableCode = "rules.release.unavailable";

    /// <summary>The evaluation itself faulted, which the same inputs do again: final.</summary>
    internal const string EngineFaultCode = "rules.engine.fault";

    /// <summary>The executor faulted; retried.</summary>
    internal const string ExecutorFaultCode = "rules.exec.fault";

    /// <summary>The executor ended Failed without a code; retried.</summary>
    internal const string ExecutorFailedCode = "rules.exec.failed";

    /// <summary>
    /// Task 405ag: the right names a family that cannot be read now. Retried; the last delivery leaves the run Failed with it. The one code of it for every run:
    /// an evaluation, the comparison before a renewal write and a recalculation. Never "no family", and never "facts unavailable".
    /// </summary>
    internal const string FamilyUnreadableCode = "rules.facts.family_unreadable";

    /// <summary>What <see cref="FamilyUnreadableCode"/> says to a person.</summary>
    internal const string FamilyUnreadableText = "The right's family could not be read. Run the check again.";

    /// <summary>
    /// The final code of a job whose pass key is reserved (issue #4402): <see cref="InteractiveRulesService.PassKey"/>
    /// is no evaluation's, and a row that has it is never taken up by a job. <see cref="RunRecorder.TaskChoicePassKey"/> (task 408b-2) is the key of the row that keeps what a person left out, which no run may take up, and so are those of <see cref="RunRecorder.CloseChoicePassKeyPrefix"/>.
    /// Poisoned: a retry cannot change the payload. Task 405o: and a key that starts as one of the renewal check and is none.
    /// </summary>
    internal const string PassKeyReservedCode = "rules.payload.pass_key_reserved";

    private const int PassKeyMaxLength = 48;

    /// <summary>Whether <paramref name="passKey"/> is reserved (ordinal; issue #4402): no evaluation's (task 408b-2), or one of the renewal check (task 405o).</summary>
    internal static bool IsReservedPassKey(string? passKey) =>
        string.Equals(passKey, Interactive.InteractiveRulesService.PassKey, StringComparison.Ordinal) || string.Equals(passKey, RunRecorder.TaskChoicePassKey, StringComparison.Ordinal)
        || passKey?.StartsWith(RunRecorder.CloseChoicePassKeyPrefix, StringComparison.Ordinal) == true
        || Sweeps.RenewalCheck.RenewalCheckPassKey.IsClaimedBy(passKey);

    /// <summary>Whether a delivered job may not carry <paramref name="passKey"/>: a reserved one, but for a readable key of a check pass.</summary>
    private static bool IsRefusedPassKey(string passKey) => IsReservedPassKey(passKey) && Sweeps.RenewalCheck.RenewalCheckPassKey.TryParse(passKey) is null;

    /// <summary>
    /// Task 411c R3 (uac-r2 ruling A): the Action claims to be an engine Action (origin Engine, an engine stamp, or an engine right) and is not
    /// one this application created for nobody (uac-r2 K3), so its right is not trusted. Poisoned; no run row.
    /// </summary>
    internal const string EngineActionUntrustedCode = "rules.evaluate.engine_action_untrusted";

    /// <summary>Task 411c R3: a trusted engine Action with no <c>sprk_engineright</c> (never another lookup in its place). Poisoned; no run row.</summary>
    internal const string EngineRightMissingCode = "rules.evaluate.engine_right_missing";

    /// <summary>Task 411c R3: a person's Action with no <c>sprk_regardingipright</c>: it is about no right. Poisoned; no run row.</summary>
    internal const string RightAbsentCode = "rules.evaluate.right_absent";

    /// <summary>
    /// Task 411c R3: the payload names another right than the Action's own (the payload's right is a cross-check only). Poisoned; no run row.
    /// </summary>
    internal const string RightMismatchCode = "rules.evaluate.right_mismatch";

    /// <summary>
    /// uac-r2 IP 062 pass 2 F2: IP's creating Action carries a base date that is not its right's date for its code (a person's edit of
    /// <c>sprk_basedate</c> between the raise and the run, or the right's date changed or cleared). Failed, never retried; nothing evaluated.
    /// </summary>
    internal const string BaseDateMismatchCode = "rules.evaluate.base_date_mismatch";

    /// <summary>uac-r2 IP 062 pass 2 F2: the right's date (or the application's identity) could not be read for the check. Retried.</summary>
    internal const string BaseDateUnavailableCode = "rules.evaluate.base_date_unavailable";

    /// <summary>The base-date codes (uac-r2 IP 062 pass 2 F2), for the length test (each fits <c>sprk_errorcode</c>, 50).</summary>
    internal static readonly IReadOnlyList<string> BaseDateCodes = [BaseDateMismatchCode, BaseDateUnavailableCode];

    /// <summary>The right-source codes (task 411c R3), for the length test (each fits <c>sprk_errorcode</c>, 50).</summary>
    internal static readonly IReadOnlyList<string> RightCodes = [EngineActionUntrustedCode, EngineRightMissingCode, RightAbsentCode, RightMismatchCode];

    /// <summary>
    /// The four reasons why it cannot be told which right an engine Action is about, each with what a person reads before the number of such Actions
    /// (task 405ad). The one list: recalculation keeps them as final and counts each apart.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> RightNotToldReasons = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [EngineActionUntrustedCode] = "not recorded by the rules engine's own account",
        [ExecutorCodes.SealRefused] = "changed after the rules engine recorded it, or its source Action cannot be confirmed",
        [EngineRightMissingCode] = "no right recorded",
        [ActionEvaluationCodes.RightLinkMismatch] = "different rights recorded",
    };

    private static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.Web);

    /// <summary>The Action's own type code.</summary>
    internal const string TypeCodeColumn = "sprk_eventtypecode";

    /// <summary>
    /// The Action columns the job reads: the check's own list (task 405h: <see cref="Execution.EngineRowSeal.With"/>), which holds its type
    /// code, its base date and its right links.
    /// </summary>
    /// <remarks>
    /// Task 411c-3 (H-1, H-4): the list also holds what names a TaskMissed Action's missed Task and a completion Action's completed Task (the intent key,
    /// the source Action, the base date). Task 405h: and the row's provenance, where a renewal period's completion Action keeps its source Action's id.
    /// </remarks>
    private static readonly string[] ActionColumns = Execution.EngineRowSeal.With(Execution.EngineEventColumns.FieldProvenance);

    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger<EvaluateActionJobHandler> _logger;

    /// <summary>Creates the handler (see the remarks: only the cheap, always-buildable dependencies).</summary>
    public EvaluateActionJobHandler(IServiceProvider services, TimeProvider time, ILogger<EvaluateActionJobHandler> logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string JobType => JobTypeName;

    /// <summary>The job for <paramref name="payload"/>: keyed on the run, carrying the producer's correlation id, five attempts.</summary>
    public static JobContract CreateJob(EvaluateActionPayload payload, string correlationId)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (IsReservedPassKey(payload.PassKey))
        {
            throw new ArgumentException($"The pass key '{payload.PassKey}' is reserved: no evaluate job made here may carry it (issue #4402, task 405o).", nameof(payload));
        }

        return JobOf(payload, correlationId);
    }

    private static JobContract JobOf(EvaluateActionPayload payload, string correlationId)
    {
        var runId = RunRecorder.RunIdFor(payload.ActionEventId, payload.RightId, payload.PassKey ?? DefaultPassKey);
        return new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = JobTypeName,
            SubjectId = payload.ActionEventId.ToString("D", CultureInfo.InvariantCulture),
            CorrelationId = correlationId,
            IdempotencyKey = RunRecorder.KeyFor(runId),
            Attempt = 1,
            MaxAttempts = JobContract.MaxDeliveryCount,
            CreatedAt = DateTimeOffset.UtcNow,
            Payload = JsonSerializer.SerializeToDocument(payload, PayloadOptions),
        };
    }

    /// <summary>One delivery. The end of the run is reported by its caller, <see cref="ProcessAsync"/> (EvaluateActionJobHandler.RunEnded.cs).</summary>
    private async Task<JobOutcome> ProcessDeliveryAsync(JobContract job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var stopwatch = Stopwatch.StartNew();

        if (!TryReadPayload(job, out var payload, out var passKey, out var asOfDate))
        {
            _logger.LogError(RulesEvaluationEvents.RunSkipped,
                "[RULES-EVAL] job {JobId} has an unreadable payload; it is poisoned (a retry cannot fix it).", job.JobId);
            return JobOutcome.Poisoned(job.JobId, JobType, "rules.payload.invalid", job.Attempt, stopwatch.Elapsed);
        }

        if (IsRefusedPassKey(passKey))
        {
            _logger.LogError(RulesEvaluationEvents.RunSkipped,
                "[RULES-EVAL] job {JobId} carries a pass key that is reserved; it is poisoned ({Code}).", job.JobId, PassKeyReservedCode);
            return JobOutcome.Poisoned(job.JobId, JobType, PassKeyReservedCode, job.Attempt, stopwatch.Elapsed);
        }

        var runId = RunRecorder.RunIdFor(payload.ActionEventId, payload.RightId, passKey);
        var scope = new RunScope();
        using var refusals = EngineSealRefusals.Begin((row, token) => _services.GetRequiredService<UpdateFieldHandler>().HeldSecureAsync(row, token));
        try
        {
            return await RunAsync(job, payload, passKey, asOfDate, runId, scope, stopwatch, ct).ConfigureAwait(false);
        }
        catch (RulesRunRefusedException refused)
        {
            return await RefusedAsync(job, payload, passKey, asOfDate, refused, stopwatch, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsCancellationOf(ex, ct))
        {
            throw;
        }
        catch (Exception ex)
        {
            // Nothing else escapes (a store or Dataverse fault, an unresolvable service, an HTTP timeout whose own token was not the job's).
            // The type is logged, never the message (it can name a column value or a fact). Once the run row exists it is not left open: the
            // fault ends this delivery as a retryable failure, and the final delivery writes the run Failed (best effort: FailAsync never
            // throws for a failed write; a row found not trusted while writing the failure is refused as tampered).
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId} (job {JobId}) faulted ({ExceptionType}); the delivery will be retried.", runId, job.JobId, ex.GetType().Name);
            try
            {
                return scope is { Recorder: { } recorder, State: { } state }
                    ? await FailAsync(job, recorder, state, RunFaultCode, retryable: true, stopwatch, ct).ConfigureAwait(false)
                    : JobOutcome.Failure(job.JobId, JobType, RunFaultCode, job.Attempt, stopwatch.Elapsed);
            }
            catch (RulesRunRefusedException refused)
            {
                return await RefusedAsync(job, payload, passKey, asOfDate, refused, stopwatch, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The run row is refused (uac-r2 access review F1). When it is to be marked, it is written Failed <see cref="RunRecorder.TamperedCode"/>
    /// with a state built from the payload, never the stored one, and the delivery is Poisoned (no retry changes who wrote the row). When the
    /// mark cannot be written the delivery fails retryably, so the next one finds the row and marks it. Never throws except for cancellation.
    /// </summary>
    private async Task<JobOutcome> RefusedAsync(
        JobContract job, EvaluateActionPayload payload, string passKey, LocalDate? asOfDate, RulesRunRefusedException refused, Stopwatch stopwatch, CancellationToken ct)
    {
        _logger.LogError(RulesEvaluationEvents.RunRefused,
            "[RULES-EVAL] run {RunId} (job {JobId}) refused ({Code}, {Reason}); it is not taken up or completed.", refused.RunId, job.JobId, refused.Code, refused.Reason);
        if (refused.MarkFailed)
        {
            try
            {
                var recorder = _services.GetRequiredService<RunRecorder>();
                await recorder.MarkTamperedAsync(SeedOf(payload, passKey, asOfDate, refused.RunId), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!IsCancellationOf(ex, ct))
            {
                _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                    "[RULES-EVAL] run {RunId}: the refusal ({Code}) could not be written ({ExceptionType}); the delivery will be retried.", refused.RunId, refused.Code, ex.GetType().Name);
                return JobOutcome.Failure(job.JobId, JobType, refused.Code, job.Attempt, stopwatch.Elapsed);
            }
        }

        return JobOutcome.Poisoned(job.JobId, JobType, refused.Code, job.Attempt, stopwatch.Elapsed);
    }

    /// <summary>The run's identity as the payload names it (and its as-of when the payload names one): what a refused row is written with.</summary>
    private static RulesRunState SeedOf(EvaluateActionPayload payload, string passKey, LocalDate? asOfDate, Guid runId) => new()
    {
        RunId = runId,
        ActionEventId = payload.ActionEventId,
        RightId = payload.RightId,
        FamilyId = payload.FamilyId,
        PassKey = passKey,
        AsOf = asOfDate is { } date ? RulesRunState.FormatDate(date) : null,
    };

    /// <summary>A new run of the payload, as of now unless the payload names its as-of. Its right is the payload's, which the Action's own is compared with.</summary>
    private RulesRunState NewRun(EvaluateActionPayload payload, string passKey, LocalDate? asOfDate, Guid runId, string? actionTypeCode)
    {
        var instant = Instant.FromDateTimeOffset(_time.GetUtcNow());
        return new RulesRunState
        {
            RunId = runId,
            ActionEventId = payload.ActionEventId,
            RightId = payload.RightId,
            FamilyId = payload.FamilyId,
            PassKey = passKey,
            ActionTypeCode = actionTypeCode,
            AsOf = RulesRunState.FormatDate(asOfDate ?? instant.InUtc().Date),
            EvaluatedAt = RulesRunState.FormatInstant(instant),
        };
    }

    /// <summary>What a delivery has built so far, so a fault anywhere after the run row exists can still be written on it.</summary>
    private sealed class RunScope
    {
        public RunRecorder? Recorder { get; set; }

        public RulesRunState? State { get; set; }
    }

    /// <summary>True only when the JOB's own token was cancelled (the host is stopping): any other cancellation (an HTTP timeout) is a fault of that call.</summary>
    private static bool IsCancellationOf(Exception ex, CancellationToken ct) => ex is OperationCanceledException && ct.IsCancellationRequested;

    private async Task<JobOutcome> RunAsync(
        JobContract job, EvaluateActionPayload payload, string passKey, LocalDate? asOfDate, Guid runId, RunScope scope, Stopwatch stopwatch, CancellationToken ct)
    {
        var recorder = _services.GetRequiredService<RunRecorder>();
        var entities = _services.GetRequiredService<IGenericEntityService>();

        // 1. The Action (type code and base date). One that is gone cannot be evaluated and no retry brings it back.
        var action = await ReadActionAsync(entities, payload.ActionEventId, ct).ConfigureAwait(false);
        if (action is null)
        {
            return await EndDeletedByPersonAsync(job, recorder, entities, payload, passKey, asOfDate, runId, stopwatch, ct).ConfigureAwait(false)
                   ?? await ActionGoneAsync(job, recorder, payload, passKey, asOfDate, runId, stopwatch, ct).ConfigureAwait(false);
        }

        // 1b. Task 411c R3 (uac-r2 ruling A): the right is the Action's own, never the queue's. Refused before this delivery creates or
        //     resumes a run, so a refused payload starts nothing. A run an earlier delivery left open (the Action's right changed or was
        //     cleared in between) is written Failed with the refusal code, as when the Action is gone: a run is never left open.
        //     Task 405h: a completion Action whose source Action was deleted has its own answer (EvaluateActionJobHandler.SourceDeleted.cs).
        var correlationId = string.IsNullOrWhiteSpace(job.CorrelationId) ? job.JobId.ToString("N", CultureInfo.InvariantCulture) : job.CorrelationId;
        var (right, sourceDeleted) = await ActionRightInRunAsync(entities, action.Row, payload.RightId, ct).ConfigureAwait(false);
        if (right.SealReason is { } sealReason && sourceDeleted?.Reason != SourceDeletedAction.Unreadable) // a read that faulted is retried, and refuses nothing yet
            EngineRowSeal.LogRefused(_logger, payload.ActionEventId, sealReason, "evaluated Action");
        if (sourceDeleted is { Action: null })
        {
            return await SourceDeletedRefusedAsync(
                job, recorder, NewRun(payload, passKey, asOfDate, runId, action.TypeCode), sourceDeleted, asOfDate is not null, correlationId, stopwatch, ct).ConfigureAwait(false);
        }

        var refusal = right.Code ?? (right.RightId != payload.RightId ? RightMismatchCode : null);
        if (refusal is not null)
        {
            if (await FailOpenRunAsync(job, recorder, payload, passKey, asOfDate, runId, refusal, stopwatch, ct).ConfigureAwait(false) is { } done)
                return done;

            _logger.LogError(RulesEvaluationEvents.ActionRightRefused,
                "[RULES-EVAL] job {JobId}: Action {ActionEventId}, payload right {RightId}: refused ({Code}); nothing was evaluated; the run (if any) is failed.",
                job.JobId, payload.ActionEventId, payload.RightId, refusal);
            return JobOutcome.Poisoned(job.JobId, JobType, refusal, job.Attempt, stopwatch.Elapsed);
        }

        var rightId = right.RightId!.Value;

        // 2. The run: found, or created and owned over the Action. The as-of and the instant are fixed by the first delivery.
        if (sourceDeleted is not null)
        {
            _logger.LogInformation(RulesExecutionEvents.SourceActionDeleted,
                "[RULES-EVAL] run {RunId}: completion Action {ActionEventId} is verified and its source Action was deleted; evaluated for right {RightId}.",
                runId, payload.ActionEventId, rightId);
        }

        var seed = NewRun(payload, passKey, asOfDate, runId, action.TypeCode);
        RunStart start;
        try
        {
            // The stored run is taken up only when this application wrote it and it is the payload's run (RulesRunRefusedException otherwise).
            start = await recorder.StartAsync(seed, correlationId, asOfFromJob: asOfDate is not null, ct).ConfigureAwait(false);
        }
        catch (RulesRunOwnerRefusedException refused)
        {
            // No row exists to write the failure on: the run id is the discoverable state.
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId} (job {JobId}) has no owner ({ReasonCode}); the delivery will be retried.", runId, job.JobId, refused.RefusalCode);
            return JobOutcome.Failure(job.JobId, JobType, "rules.run.owner_refused", job.Attempt, stopwatch.Elapsed);
        }

        if (start.Created && job.DeliveryCount > 1)
        {
            // A redelivery with no row: deleted since an earlier delivery, or never created by it. The run is evaluated anew, never passed.
            _logger.LogWarning(RulesEvaluationEvents.RunRecreated,
                "[RULES-EVAL] run {RunId} (job {JobId}, delivery {DeliveryCount}) had no row; it was created anew.", runId, job.JobId, job.DeliveryCount);
        }

        if (start.PriorStatus is RulesRunStatus.Completed or RulesRunStatus.CompletedWithDiagnostics)
        {
            _logger.LogInformation(RulesEvaluationEvents.RunAlreadyDone,
                "[RULES-EVAL] job {JobId}: run {RunId} was already complete ({Status}); nothing was done.", job.JobId, runId, start.PriorStatus);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        var state = start.State;

        // Task 405h: this delivery has the Action verified, so an earlier delivery's item that it was not is no longer true.
        state.Diagnostics = state.Diagnostics?.Where(d => d.Kind != RunDiagnostics.CompletionActionUnprovenKind).ToList() is { Count: > 0 } others ? others : null;
        state.RefusedRows = state.RefusedRows?.Without(payload.ActionEventId);
        scope.Recorder = recorder;
        scope.State = state;

        // An earlier delivery began executing its plan: its effects may exist, so this delivery executes that plan and no other (never
        // evaluated again on the release applied now). Decided before the reset, which clears the stored plan.
        if (RunRecorder.ExecutionBegan(state))
        {
            return await ResumeStoredPlanAsync(job, recorder, state, entities, payload, action.Row, rightId, correlationId, stopwatch, ct).ConfigureAwait(false);
        }

        var earlierPlanHash = state.PlanHash;
        state.ResetForAttempt();
        state.ActionTypeCode = action.TypeCode;
        if (string.IsNullOrWhiteSpace(action.TypeCode) || action.BaseDate is not { } baseDate)
        {
            return await FailAsync(job, recorder, state, ActionIncompleteCode, retryable: false, stopwatch, ct).ConfigureAwait(false);
        }

        // 2a0. Task 405a (owner decision Q-IP-4043): a Closed right triggers no rule. Its lifecycle is read app-only now, before anything is
        //      read or evaluated: Closed ends the run Skipped (rules.subject.inactive), a read that faults is retried (never evaluated as active).
        //      A resumed plan (above) is checked the same way in ResumeStoredPlanAsync (EvaluateActionJobHandler.SubjectState.cs).
        if (await SkipInactiveSubjectAsync(job, recorder, state, entities, rightId, resumesStoredPlan: false, stopwatch, ct).ConfigureAwait(false) is { } skipped)
        {
            return skipped;
        }

        // 2a. uac-r2 IP 062 pass 2 F2: IP's creating Action is evaluated only on its right's filing type's creating code and the right's own
        //     date. People hold Write on sprk_event, so the code and date IpActionEntry checked at the raise may have been edited since; they
        //     are checked again here, on the values this delivery evaluates. Scoped by identity, never by code (review F1): every app-created
        //     Action that is not the engine's is IP's (IpActionEntry.CheckBaseDateAsync). A resumed plan (above) was checked when evaluated.
        //     Task 500b: but for a confirmed docket candidate's, which is compared with its candidate (EvaluateActionJobHandler.CandidateAction.cs).
        var baseDateCheck = await IpActionEntry.CheckBaseDateAsync(entities, payload.ActionEventId, action.Row, action.TypeCode, rightId, baseDate, ct,
                ActionColumns, Execution.Intake.CandidateActionCheck.ReaderOver(entities, _logger))
            .ConfigureAwait(false);
        if (baseDateCheck.Candidate is not null)
            return await CandidateActionRefusedAsync(job, recorder, state, action.Row, baseDateCheck, stopwatch, ct).ConfigureAwait(false);

        if (baseDateCheck.Check == IpBaseDateCheck.Mismatch)
        {
            _logger.LogWarning(RulesEvaluationEvents.BaseDateRefused,
                "[RULES-EVAL] run {RunId}: Action {ActionEventId}: its code or base date is not its right's own ({Code}); nothing evaluated; not retried.",
                runId, payload.ActionEventId, BaseDateMismatchCode);
            return await FailAsync(job, recorder, state, BaseDateMismatchCode, retryable: false, stopwatch, ct).ConfigureAwait(false);
        }

        if (baseDateCheck.Check == IpBaseDateCheck.Unavailable)
        {
            _logger.LogWarning(RulesEvaluationEvents.BaseDateUnavailable,
                "[RULES-EVAL] run {RunId}: Action {ActionEventId}: its base date could not be checked ({ExceptionType}, {Code}); nothing evaluated; retried.",
                runId, payload.ActionEventId, baseDateCheck.FaultType, BaseDateUnavailableCode);
            return await FailAsync(job, recorder, state, BaseDateUnavailableCode, retryable: true, stopwatch, ct).ConfigureAwait(false);
        }

        // The payload's as-of when it names one (StartAsync refused a run that holds another); else the first delivery's, from a verified row.
        var asOf = asOfDate ?? LocalDatePattern.Iso.Parse(state.AsOf!).Value;
        var evaluatedAt = InstantPattern.ExtendedIso.Parse(state.EvaluatedAt!).Value;

        // 2b. Task 411c-3 (H-1): a TaskMissed Action is about one block member, named from trusted engine data only (TaskMissedRegarding; its
        //     block and member from the open-block read below), so its on-missed remedies and a watch lapse can fire. A missed Task that cannot
        //     be named fails the run with its code (retried only for a read fault): never evaluated without its member, nothing planned from
        //     untrusted data.
        Execution.Outcomes.Events.TaskMissedRegardingRead? missed = null;
        if (string.Equals(action.TypeCode, Execution.Outcomes.Events.TaskMissedAction.TypeCode, StringComparison.Ordinal))
        {
            missed = await Execution.Outcomes.Events.TaskMissedRegarding.ResolveAsync(entities, action.Row, rightId, evaluatedAt, _logger, ct).ConfigureAwait(false);
            if (missed.Code is { } missedCode)
                return await RefuseMissedAsync(missedCode).ConfigureAwait(false);
        }

        async Task<JobOutcome> RefuseMissedAsync(string code)
        {
            _logger.LogWarning(
                "[RULES-EVAL] run {RunId}: TaskMissed Action {ActionEventId}: its missed Task is not named from trusted data ({Code}); nothing evaluated.",
                runId, payload.ActionEventId, code);
            return await FailAsync(job, recorder, state, code, retryable: code == Execution.Outcomes.Events.TaskMissedRegardingCodes.Unavailable,
                stopwatch, ct).ConfigureAwait(false);
        }

        // 3. The facts. Resolved when the job runs (see the remarks); a resolver that cannot be built here is a configuration fault.
        IFactResolver resolver;
        try
        {
            resolver = _services.GetRequiredService<IFactResolver>();
        }
        catch (Exception ex) when (!IsCancellationOf(ex, ct))
        {
            _logger.LogError(RulesEvaluationEvents.RunFailed,
                "[RULES-EVAL] run {RunId}: the fact resolver cannot be built here ({ExceptionType}).", runId, ex.GetType().Name);
            return await FailAsync(job, recorder, state, FactsNotConfiguredCode, retryable: false, stopwatch, ct).ConfigureAwait(false);
        }

        // The development-only synthetic portfolio (Rules:Facts:SyntheticPortfolio): every run it answers says so, first and as a review
        // item, so the output is never taken for real data (the diagnostics cap and the size trim keep review items first, in order). Set
        // before the read, so a run that fails reading the portfolio says which source failed.
        var syntheticSource = resolver is FactResolverSelector { Source: FactSource.Synthetic };
        if (syntheticSource)
        {
            state.Diagnostics = [RunDiagnostics.SyntheticFacts()];
        }

        // Task 405ag: for the right alone. The payload's family is a record; the right's family is the one in its facts.
        FactResolution facts;
        try
        {
            facts = await resolver.ResolveAsync(new FactRequest
            {
                RightId = rightId,
                AsOf = evaluatedAt,
                Caller = FactCaller.ForBackgroundRun(),
                ActionId = payload.ActionEventId.ToString("D", CultureInfo.InvariantCulture),
            }, ct).ConfigureAwait(false);
        }
        catch (FactContractVersionException)
        {
            return await FailAsync(job, recorder, state, FactsContractVersionCode, retryable: false, stopwatch, ct).ConfigureAwait(false);
        }
        catch (IpFamilyUnreadException)
        {
            return await FailAsync(job, recorder, state, FamilyUnreadableCode, retryable: true, stopwatch, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCancellationOf(ex, ct))
        {
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId}: the facts read faulted ({ExceptionType}).", runId, ex.GetType().Name);
            return await FailAsync(job, recorder, state, FactsFaultCode, retryable: true, stopwatch, ct).ConfigureAwait(false);
        }

        var synthetic = syntheticSource || facts.Snapshot?.Source == FactSource.Synthetic;
        if (facts.Snapshot is null)
        {
            // Not found and not readable are one answer (no existence signal): the run says its facts were unavailable and decides nothing.
            state.Diagnostics = synthetic
                ? [RunDiagnostics.SyntheticFacts(), RunDiagnostics.FactsUnavailable()]
                : [RunDiagnostics.FactsUnavailable()];
            state.Status = RulesRunStatus.CompletedWithDiagnostics;
            if (await recorder.FinishAsync(state, ct).ConfigureAwait(false) == RunWriteOutcome.Written)
            {
                _logger.LogInformation(RulesEvaluationEvents.RunFinished,
                    "[RULES-EVAL] run {RunId} finished {Status}: the facts of right {RightId} were unavailable.", runId, state.Status, payload.RightId);
            }

            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        var snapshot = facts.Snapshot;
        state.FactSource = snapshot.Source.ToString();
        state.FactContractVersion = snapshot.ContractVersion;
        state.UnknownFacts = snapshot.UnknownFacts.ToList() is { Count: > 0 } unknown ? unknown : null;
        if (synthetic)
        {
            // Stored on a later failure of this delivery too: a run that failed after reading synthetic facts still read them.
            state.Diagnostics = [RunDiagnostics.SyntheticFacts()];
        }

        // 4. The compiled index of the applied release.
        if (await SettingsVersionOfAsync(ct).ConfigureAwait(false) is not { } settingsVersion)
        {
            return await FailAsync(job, recorder, state, SettingsUnavailableCode, retryable: true, stopwatch, ct).ConfigureAwait(false);
        }

        state.SettingsVersion = settingsVersion;
        var store = _services.GetRequiredService<RuleStore>();
        var load = await store.LoadCurrentAsync(TenantKey, settingsVersion, ct).ConfigureAwait(false);
        if (load.State != RuleStoreLoadState.Loaded || load.Index is not { } index)
        {
            var code = load.State switch
            {
                RuleStoreLoadState.NoRelease => ReleaseNoneCode,
                RuleStoreLoadState.Pending => ReleasePendingCode,
                _ => load.ErrorCode ?? ReleaseUnavailableCode,
            };
            return await FailAsync(job, recorder, state, code, retryable: true, stopwatch, ct).ConfigureAwait(false);
        }

        var content = index.Content;
        state.ReleaseId = content.ReleaseId;
        state.ReleaseContentHash = index.Key.ContentHash;
        state.EngineVersion = EngineVersion;

        // 4a. H-4: a completion Action (an engine Action, K3-trusted above, whose type code is a completion Action code of this release's catalog)
        //     is about the Task a person completed, named from trusted engine data only (CompletionRegarding; its block and member from the
        //     open-block read below), so the release's on-outcome remedies fire. Nothing is regarded from untrusted data. uac-r2 pass 1 F2: a
        //     completed Task that cannot be named (a Task-side code: deleted, re-opened, re-pointed, edited) is evaluated with NO regarding, as
        //     before H-4 (counted Warning), so only its on-outcome remedies are lost, never the other rules its code triggers (FR-07's next
        //     period). An untrusted Action still fails the run; a read fault is retried.
        Execution.Outcomes.Events.CompletionRegardingRead? completed = null;
        if (missed is null && ClaimsEngine(action.Row) && Execution.Outcomes.Events.CompletionRegarding.IsCompletionCode(content.Catalog, action.TypeCode))
        {
            completed = await Execution.Outcomes.Events.CompletionRegarding.ResolveAsync(entities, action.Row, action.TypeCode!, rightId, _logger, ct, sourceDeleted?.Action)
                .ConfigureAwait(false);
            if (completed.Code is { } completedCode)
            {
                if (!Execution.Outcomes.Events.CompletionRegardingCodes.TaskSide.Contains(completedCode))
                    return await RefuseCompletedAsync(completedCode).ConfigureAwait(false);

                DropCompletedRegarding(completedCode);
                completed = null;
            }
        }

        void DropCompletedRegarding(string code) =>
            _logger.LogWarning(RulesEvaluationEvents.CompletionRegardingDropped,
                "[RULES-EVAL] run {RunId}: completion Action {ActionEventId}: its completed Task is not named from trusted data ({Code}); evaluated with no regarding (no on-outcome remedy).",
                runId, payload.ActionEventId, code);

        async Task<JobOutcome> RefuseCompletedAsync(string code)
        {
            _logger.LogWarning(
                "[RULES-EVAL] run {RunId}: completion Action {ActionEventId}: its completed Task is not named from trusted data ({Code}); nothing evaluated.",
                runId, payload.ActionEventId, code);
            return await FailAsync(job, recorder, state, code, retryable: code == Execution.Outcomes.Events.CompletionRegardingCodes.Unavailable,
                stopwatch, ct).ConfigureAwait(false);
        }

        // 4b. Task 411c R3 S4 (the task 403 hand-off): the right's open blocks, read app-only by the engine's own stamp (EngineOpenBlockReader; a
        //     decision, never shown). A read that cannot answer fails the run with its code, retried when it faulted and final when the right has
        //     too many engine rows: it is never evaluated as "no open blocks" (uac-r2 condition 4).
        //     The registered reader; otherwise the same reader over the same app-only service.
        var openBlockReader = _services.GetService<EngineOpenBlockReader>()
                              ?? new EngineOpenBlockReader(entities, Microsoft.Extensions.Logging.Abstractions.NullLogger<EngineOpenBlockReader>.Instance);
        //     Task 411c-3: the missed Task's block is open for its TaskMissed Action even though the sweep closed the Task as missed; H-4: so is the
        //     completed Task's for its completion Action, though the person closed it.
        var openBlocks = await openBlockReader.ReadAsync([rightId], payload.ActionEventId, createdBefore: null, missed?.TaskEventId ?? completed?.TaskEventId, ct)
            .ConfigureAwait(false);
        if (openBlocks.RefusalCode is { } openBlocksCode)
        {
            return await FailAsync(job, recorder, state, openBlocksCode, retryable: openBlocks.Outcome == EngineOpenBlocksOutcome.Unavailable, stopwatch, ct)
                .ConfigureAwait(false);
        }

        //     Task 408b-2: the Tasks people left out when recording earlier Actions of the same right. A read that cannot answer ends the run as one of the open blocks does.
        var leftOutReader = _services.GetService<EngineLeftOutTaskReader>()
                            ?? new EngineLeftOutTaskReader(recorder, openBlockReader, entities, Microsoft.Extensions.Logging.Abstractions.NullLogger<EngineLeftOutTaskReader>.Instance);
        var leftOut = await leftOutReader.ReadAsync([rightId], payload.ActionEventId, createdBefore: null, content.Rules, ct).ConfigureAwait(false);
        if (leftOut.RefusalCode is { } leftOutCode)
        {
            return await FailAsync(job, recorder, state, leftOutCode, retryable: leftOut.Outcome == EngineOpenBlocksOutcome.Unavailable, stopwatch, ct)
                .ConfigureAwait(false);
        }

        //     Task 411c-3: the missed Task's block and member as the read classified it (its identity checks, asked once); left out: refused.
        ActionRegarding? regarding = null;
        if (missed is not null)
        {
            (regarding, var identityCode) = missed.RegardingOf(openBlocks.Regarded);
            if (identityCode is not null)
                return await RefuseMissedAsync(identityCode).ConfigureAwait(false);
        }
        else if (completed is not null)
        {
            //  H-4: the completed Task's block and member as the read classified it, with the outcome its Action's key binds; left out: no
            //  regarding (a Task-side code, uac-r2 pass 1 F2). The read had no member to force open, so its blocks are what master lists.
            (regarding, var identityCode) = completed.RegardingOf(openBlocks.Regarded);
            if (identityCode is not null)
                DropCompletedRegarding(identityCode);
        }

        // 4c. Task 405o: a check pass is for one period and one set of inputs. Whether they are still the right's, before anything is evaluated.
        CheckPass? check = null;
        if (Sweeps.RenewalCheck.RenewalCheckPassKey.TryParse(passKey) is { } checkKey)
        {
            (var isCurrent, check) = await CheckPassNowAsync(
                checkKey, _services.GetRequiredService<RenewalInputsReader>(), index, snapshot, action.TypeCode!, baseDate, rightId, ct).ConfigureAwait(false);
            if (isCurrent is null)
                return await FailAsync(job, recorder, state, ExecutorCodes.RenewalInputsUnavailable, retryable: true, stopwatch, ct).ConfigureAwait(false);
            if (isCurrent is false)
                return await CheckPassNotCurrentAsync(job, recorder, state, stopwatch, ct).ConfigureAwait(false);
            state.CheckPass = check!.Applies;
        }

        // 5. Evaluate with every rule this Action and these open blocks can reach: the same plan as with the whole release (issue #4435).
        OutcomePlan plan;
        try
        {
            plan = Evaluator.Evaluate(new EvaluationContext
            {
                Action = new EvaluationAction
                {
                    ActionId = payload.ActionEventId.ToString("D", CultureInfo.InvariantCulture),
                    TypeCode = action.TypeCode!,
                    BaseDate = baseDate,
                    Regarding = regarding,
                },
                Facts = check?.Facts ?? snapshot.Facts,
                Rules = index.RulesForAction(action.TypeCode!, openBlocks.Blocks, leftOut.Blocks),
                Calendars = content.Calendars,
                Parameters = content.Parameters,

                // Without the catalog Evaluate skips the milestone overlay (a renewal filed in the same evaluation would plan from the old expiry).
                Catalog = content.Catalog,
                Settings = new EvaluationSettings { EngineVersion = EngineVersion, Release = content.ReleaseId },
                AsOf = asOf,
                CalendarKnownAt = evaluatedAt,
                OpenBlocks = openBlocks.Blocks,
                LeftOut = leftOut.Blocks,
            });
        }
        catch (Exception ex) when (!IsCancellationOf(ex, ct))
        {
            // An evaluator that throws is an engine or content defect: the same inputs throw again, so no retry.
            _logger.LogError(RulesEvaluationEvents.RunFailed,
                "[RULES-EVAL] run {RunId}: the evaluator faulted ({ExceptionType}).", runId, ex.GetType().Name);
            return await FailAsync(job, recorder, state, EngineFaultCode, retryable: false, stopwatch, ct).ConfigureAwait(false);
        }

        var canonical = PlanJson.Canonical(plan);
        var hash = PlanJson.Hash(plan);
        if (earlierPlanHash is { } earlier && !string.Equals(earlier, hash, StringComparison.Ordinal))
        {
            _logger.LogInformation(RulesEvaluationEvents.PlanChangedOnRetry,
                "[RULES-EVAL] run {RunId}: this delivery's plan differs from the one an earlier delivery stored ({Earlier} then {Current}).", runId, earlier, hash);
        }

        var diagnostics = RunDiagnostics.From(plan);
        if (synthetic)
        {
            diagnostics = [RunDiagnostics.SyntheticFacts(), .. diagnostics];
        }
        state.PlanHash = hash;
        state.PlanStored = true;
        using (var planDocument = JsonDocument.Parse(canonical))
        {
            state.Plan = planDocument.RootElement.Clone();
        }

        // The status is decided on every diagnostic; what is stored is capped review-first, so the cap never drops a review item for a note.
        state.Diagnostics = RunDiagnostics.Capped(diagnostics, out var truncated);
        state.DiagnosticsTruncated = truncated;

        // 5b. Task 405n: what the plan's renewal parts were made from, on the run before anything is written. Not known now: retried, never executed
        // without. While the renewal switch is off the comparison decides nothing: the plan is executed, and the run says that its inputs are not recorded.
        // Task 405o: recorded with the facts as they were read. A check pass is never executed without them, nor with others than its key is made for.
        if (RenewalInputsReader.HasRenewalPart(plan))
        {
            var inputs = _services.GetRequiredService<RenewalInputsReader>();
            state.RenewalInputs = await inputs.RecordAsync(
                plan, content, index.Key.ContentHash, snapshot, action.TypeCode!, baseDate, rightId, ct).ConfigureAwait(false);
            if ((state.RenewalInputs is null && (check is not null || inputs.Decides(FactCaller.ForBackgroundRun()))) || RecordedOtherInputs(state))
            {
                return await FailAsync(job, recorder, state, ExecutorCodes.RenewalInputsUnavailable, retryable: true, stopwatch, ct).ConfigureAwait(false);
            }
        }

        // 6. Hand the plan on. A plan with no intent has nothing to execute, but for a check pass: the executor shows what is there of its period.
        if (plan.Intents.Count == 0 && check is null)
        {
            state.Execution = new RunExecution(NothingToExecute);
        }
        else if (await ExecuteAsync(job, recorder, state, payload, action.Row, rightId, plan, content.ReleaseId, settingsVersion, correlationId, stopwatch, ct,
                     PlanExecutionRequest.OfficeZonesOf(content.Calendars), resumesStoredPlan: false).ConfigureAwait(false) is { } ended)
        {
            return ended;
        }

        return await CompleteAsync(job, recorder, state, stopwatch, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A redelivery of a run whose earlier delivery began executing: the stored plan goes to the executor again with the release and settings
    /// version it was evaluated under (the executor finds the claims already made). Nothing is read or evaluated again. A stored plan that is
    /// missing, unreadable or not the one its hash names fails the run closed, never retried (<see cref="PlanLostCode"/>): executing another
    /// plan would duplicate or contradict the effects already written. Task 405a (405a review F1, Q-IP-4043): first, a Closed right completes the
    /// run without executing the plan again, keeping its stored execution state; a lifecycle read that faults is retried.
    /// </summary>
    private async Task<JobOutcome> ResumeStoredPlanAsync(
        JobContract job, RunRecorder recorder, RulesRunState state, IGenericEntityService entities, EvaluateActionPayload payload, Entity action, Guid rightId,
        string correlationId, Stopwatch stopwatch, CancellationToken ct)
    {
        state.ErrorCode = null;
        if (await SkipInactiveSubjectAsync(job, recorder, state, entities, rightId, resumesStoredPlan: true, stopwatch, ct).ConfigureAwait(false) is { } skipped)
        {
            return skipped;
        }

        if (StoredPlanOf(state) is not { } plan || state.ReleaseId is not { } releaseId || state.SettingsVersion is not { } settingsVersion)
        {
            // The stored execution state stays as it is, so a re-drive of this run fails the same way and never evaluates again.
            _logger.LogError(RulesEvaluationEvents.RunFailed,
                "[RULES-EVAL] run {RunId} (job {JobId}): an earlier delivery began executing and its plan is not on the run ({Code}); it is not evaluated again.",
                state.RunId, job.JobId, PlanLostCode);
            return await FailAsync(job, recorder, state, PlanLostCode, retryable: false, stopwatch, ct).ConfigureAwait(false);
        }

        _logger.LogInformation(RulesEvaluationEvents.PlanResumed,
            "[RULES-EVAL] run {RunId} (job {JobId}, delivery {DeliveryCount}) executes the stored plan {PlanHash} of release {ReleaseId}.",
            state.RunId, job.JobId, job.DeliveryCount, state.PlanHash, releaseId);

        var officeZones = await OfficeZonesOfReleaseAsync(state.RunId, releaseId, state.ReleaseContentHash, ct).ConfigureAwait(false);
        if (await ExecuteAsync(job, recorder, state, payload, action, rightId, plan, releaseId, settingsVersion, correlationId, stopwatch, ct, officeZones,
                resumesStoredPlan: true).ConfigureAwait(false) is { } ended)
        {
            return ended;
        }

        return await CompleteAsync(job, recorder, state, stopwatch, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Task 411-pre (main-session decision 2026-12-14): the office zones of the release a resumed plan was evaluated under, read BY ITS ID (the
    /// release row <see cref="ReleaseManifestRow.RuleSetIdFor"/> names, then its verified bundle, as the provenance read does), never from the
    /// release applied now. A release id that names no row, a run that recorded no content hash, a row with another content hash than the run
    /// recorded, a bundle that is not verifiable, a store that is not registered or a read that faults all give null: the plan is still executed, its Tasks carry no zone, and
    /// the executor counts each (<see cref="RulesEvaluationEvents.OfficeZoneNotStamped"/>). Ids only in the log.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>?> OfficeZonesOfReleaseAsync(Guid runId, string releaseId, string? contentHash, CancellationToken ct)
    {
        string reason;
        try
        {
            var store = _services.GetService<RuleStore>();
            var release = store is null
                ? null
                : await store.ReadReleaseRowAsync(ReleaseManifestRow.RuleSetIdFor(Sprk.Bff.Api.Services.Signals.RuleDomains.PolicyDomainDocketing, releaseId), ct).ConfigureAwait(false);
            if (store is null || release is null || !string.Equals(release.ReleaseId, releaseId, StringComparison.Ordinal))
            {
                reason = "release-missing";
            }
            else if (contentHash is null)
            {
                reason = "content-hash-missing"; // uac-r2 pass 1 K-b: a run that recorded no content cannot say the row is its release
            }
            else if (!string.Equals(release.ContentHash, contentHash, StringComparison.Ordinal))
            {
                reason = "content-hash-changed";
            }
            else
            {
                var verified = await store.ReadVerifiedBundleAsync(release, ct).ConfigureAwait(false);
                if (verified.Outcome == VerifiedBundleOutcome.Ok && verified.Content is { } content)
                    return PlanExecutionRequest.OfficeZonesOf(content.Calendars);
                reason = verified.Outcome.ToString();
            }
        }
        catch (ArgumentException)
        {
            reason = "release-id-unusable"; // RuleSetIdFor: a release id that cannot name a release row
        }
        catch (Exception ex) when (!IsCancellationOf(ex, ct))
        {
            reason = ex.GetType().Name;
        }

        _logger.LogWarning(RulesEvaluationEvents.OfficeZonesUnavailable,
            "[RULES-EVAL] run {RunId}: the calendars of release {ReleaseId} could not be read ({Reason}); the Tasks this delivery creates carry no office time zone.",
            runId, releaseId, reason);
        return null;
    }

    /// <summary>
    /// The plan stored on the run when it is there, reads as a plan and hashes to the stored <see cref="RulesRunState.PlanHash"/>; otherwise null.
    /// Internal for the closure's block check (uac-r2 409a K3), which reads the same plan the same way.
    /// </summary>
    internal static OutcomePlan? StoredPlanOf(RulesRunState state)
    {
        if (!state.PlanStored || state.Plan is not { } stored || state.PlanHash is not { } storedHash
            || !PlanJson.TryParse(stored.GetRawText(), out var plan, out _) || plan is null)
        {
            return null;
        }

        return string.Equals(PlanJson.Hash(plan), storedHash, StringComparison.Ordinal) ? plan : null;
    }

    /// <summary>
    /// Records that execution begins, with the plan, then hands the plan to the executor. Null when the executor applied (or held) the plan and
    /// the run is to be completed; otherwise the delivery's outcome. A plan that would not fit the run row is not executed
    /// (<see cref="PlanTooLargeCode"/>, never retried): a later delivery could not find it and would have to evaluate again.
    /// <paramref name="resumesStoredPlan"/>: the plan is the one an earlier delivery began executing (<see cref="ResumeStoredPlanAsync"/>); a
    /// freshly evaluated plan is never written over a run whose execution began (#4382, <see cref="RunRecorder.NoteExecutionStartedAsync"/>).
    /// The one period of a check pass (task 405o) is the run's own (<see cref="CheckPeriodOf"/>).
    /// </summary>
    private async Task<JobOutcome?> ExecuteAsync(
        JobContract job, RunRecorder recorder, RulesRunState state, EvaluateActionPayload payload, Entity action, Guid rightId, OutcomePlan plan, string releaseId, string settingsVersion,
        string correlationId, Stopwatch stopwatch, CancellationToken ct, IReadOnlyDictionary<string, string>? officeZones, bool resumesStoredPlan)
    {
        var runId = state.RunId;

        // Task 418: the gates of the settings version the run recorded, before anything is written (a redelivery executes under the version
        // its first delivery recorded, never the one in force now). Not readable: nothing is executed and the delivery is retried.
        if (!await LoadGatesAsync(settingsVersion, ct).ConfigureAwait(false))
        {
            return await FailAsync(job, recorder, state, SettingsUnavailableCode, retryable: true, stopwatch, ct).ConfigureAwait(false);
        }

        var earlier = state.Execution?.Intents; // Task 405ap: read before the next line replaces it.
        state.Execution = new RunExecution(ExecutionStarted);

        // Serialize drops the plan (PlanStored false) when the document does not fit the column: such a plan is not executed. Task 405h: with what is written.
        await EngineSealRefusals.CountAsync(state, _logger, ct).ConfigureAwait(false);
        _ = state.Serialize();
        if (!state.PlanStored)
        {
            state.Execution = null;
            _logger.LogError(RulesEvaluationEvents.RunFailed,
                "[RULES-EVAL] run {RunId} (job {JobId}): the plan does not fit the run record ({Code}); it is not executed.", runId, job.JobId, PlanTooLargeCode);
            return await FailAsync(job, recorder, state, PlanTooLargeCode, retryable: false, stopwatch, ct).ConfigureAwait(false);
        }

        // Written before any effect. The write is guarded: a row that is gone is a fault of this delivery (the next one creates it anew), one a
        // person created or changed is refused, and a run another delivery completed, failed or (#4382) began executing is not executed by this
        // one (that delivery, or its redelivery, owns the run's plan).
        if (await recorder.NoteExecutionStartedAsync(state, resumesStoredPlan, ct).ConfigureAwait(false) == RunWriteOutcome.Superseded)
        {
            _logger.LogInformation(RulesEvaluationEvents.RunSuperseded,
                "[RULES-EVAL] run {RunId} is no longer open, or another delivery began executing it; this one does not execute.", runId);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        var executor = _services.GetRequiredService<IPlanExecutor>();
        PlanExecutionResult result;
        try
        {
            result = await executor.ExecuteAsync(new PlanExecutionRequest(
                // Task 411c R3 (uac-r2 ruling C): the job-verified right (the Action's own), which the executor stamps on every row it creates.
                runId, payload.ActionEventId, rightId, payload.FamilyId, releaseId, settingsVersion, correlationId, plan,
                FinalDelivery: job.IsFinalDelivery, OfficeZones: officeZones, RenewalInputs: state.RenewalInputs,
                Caller: FactCaller.ForBackgroundRun(), CheckPeriod: CheckPeriodOf(state), EarlierIntents: earlier), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCancellationOf(ex, ct))
        {
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId}: the executor faulted ({ExceptionType}).", runId, ex.GetType().Name);
            result = new PlanExecutionResult(PlanExecutionState.Failed, ExecutorFaultCode);
        }

        // Task 402: the partial state. Set before the run's status is decided, so a run is never written Failed without every intent's outcome
        // (one guarded write holds both), and a re-drive of it takes up the stored plan (task 405c).
        state.Execution = new RunExecution(result.State.ToString(), result.Code, result.Intents);
        state.Diagnostics = RunDiagnostics.WithExecution(state.Diagnostics, result.Intents, state.RenewalInputs, result.Reviews, out var leftOut);
        state.DiagnosticsTruncated |= leftOut;

        // Task 408b-2: a confirmed candidate's choice that is not trusted is on the administrators' list too. Written again by a retry, with the same words.
        var listed = result.Reviews?.Any(r => r.Kind == RunDiagnostics.TaskChoiceNotTrustedKind) != true
                     || await RecordChoiceNotTrustedAsync(recorder, state, action, ct).ConfigureAwait(false);
        return result.State == PlanExecutionState.Failed ? await FailAsync(job, recorder, state, result.Code ?? ExecutorFailedCode, retryable: true, stopwatch, ct).ConfigureAwait(false)
            : !listed ? await FailAsync(job, recorder, state, CandidateUnavailableCode, retryable: true, stopwatch, ct).ConfigureAwait(false)
            : null;
    }

    /// <summary>
    /// Writes the run's terminal status and ends the delivery as a success. The status is the stored diagnostics': they are capped review-first, so they
    /// hold every review item and decide it as the full list would.
    /// </summary>
    private async Task<JobOutcome> CompleteAsync(JobContract job, RunRecorder recorder, RulesRunState state, Stopwatch stopwatch, CancellationToken ct)
    {
        state.Status = RunDiagnostics.StatusOf(state.Diagnostics ?? []);
        state.ErrorCode = null;
        if (await recorder.FinishAsync(state, ct).ConfigureAwait(false) == RunWriteOutcome.Written)
        {
            _logger.LogInformation(RulesEvaluationEvents.RunFinished,
                "[RULES-EVAL] run {RunId} finished {Status} (release {ReleaseId}, plan {PlanHash}).", state.RunId, state.Status, state.ReleaseId, state.PlanHash);
        }

        return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
    }

    /// <summary>
    /// Ends a delivery that did not finish. A retryable failure that is not the final delivery leaves the run InProgress with the code and
    /// the state so far (the next delivery takes it up); a final delivery, or a failure no retry can fix, writes the run Failed. Never throws
    /// for a failed write: the outcome still says what happened.
    /// </summary>
    private async Task<JobOutcome> FailAsync(
        JobContract job, RunRecorder recorder, RulesRunState state, string code, bool retryable, Stopwatch stopwatch, CancellationToken ct)
    {
        var terminal = !retryable || job.IsFinalDelivery;
        try
        {
            var written = terminal
                ? await FinishFailedAsync(recorder, state, code, ct).ConfigureAwait(false)
                : await recorder.NoteAttemptFailureAsync(state, code, ct).ConfigureAwait(false);
            if (written == RunWriteOutcome.Superseded)
            {
                // Another delivery completed the run, or (#4382) began executing it, while this one failed: the run is that delivery's now (or
                // done), so this delivery is done too (never retried, never dead-lettered; the executing delivery or its redelivery owns the run).
                _logger.LogInformation(RulesEvaluationEvents.RunSuperseded,
                    "[RULES-EVAL] run {RunId}: the failure ({Code}) was not written; another delivery completed the run or began executing it.", state.RunId, code);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }
        }
        catch (Exception ex) when (ex is not RulesRunRefusedException && !IsCancellationOf(ex, ct))
        {
            // A row found not trusted is not a failed write: RulesRunRefusedException goes to the caller, which refuses the run.
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId}: the failure ({Code}) could not be written ({ExceptionType}).", state.RunId, code, ex.GetType().Name);
            return JobOutcome.Failure(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);
        }

        if (!terminal)
        {
            // A run that ended is logged by ProcessAsync.
            _logger.LogWarning(RulesEvaluationEvents.RunRetry, "[RULES-EVAL] run {RunId} did not finish ({Code}); the delivery will be retried.", state.RunId, code);
        }

        return retryable
            ? JobOutcome.Failure(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed)
            : JobOutcome.Poisoned(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);
    }

    private static Task<RunWriteOutcome> FinishFailedAsync(RunRecorder recorder, RulesRunState state, string code, CancellationToken ct)
    {
        state.Status = RulesRunStatus.Failed;
        state.ErrorCode = code;
        return recorder.FinishAsync(state, ct);
    }

    /// <summary>
    /// The Action is gone. No run row: nothing to write, the job is poisoned. A run row from an earlier delivery that is not complete is
    /// written Failed, so it is never left open; one that is already complete is left alone and the delivery is done. A row that is not
    /// trusted or not the payload's run is refused first (<see cref="RefusedAsync"/>).
    /// </summary>
    private async Task<JobOutcome> ActionGoneAsync(
        JobContract job, RunRecorder recorder, EvaluateActionPayload payload, string passKey, LocalDate? asOfDate, Guid runId, Stopwatch stopwatch, CancellationToken ct)
    {
        const string Code = ActionNotFoundCode;
        if (await FailOpenRunAsync(job, recorder, payload, passKey, asOfDate, runId, Code, stopwatch, ct).ConfigureAwait(false) is { } done)
            return done;

        _logger.LogError(RulesEvaluationEvents.RunSkipped,
            "[RULES-EVAL] job {JobId}: Action {ActionEventId} does not exist; the run (if any) is failed.", job.JobId, payload.ActionEventId);
        return JobOutcome.Poisoned(job.JobId, JobType, Code, job.Attempt, stopwatch.Elapsed);
    }

    /// <summary>
    /// A delivery that cannot evaluate (the Action is gone, or its right is refused, task 411c R3) closes the run an earlier delivery left
    /// open: written Failed with <paramref name="code"/>. Returns the delivery's outcome when it is decided here (the run was already
    /// complete, or another delivery completed it first: done; the stored row is not trusted or not the payload's run:
    /// <see cref="RefusedAsync"/>; the Failed mark could not be written: a retryable failure, so the next delivery writes it and a run is
    /// never left open), else <see langword="null"/> and the caller poisons the job with its own code.
    /// </summary>
    private async Task<JobOutcome?> FailOpenRunAsync(
        JobContract job, RunRecorder recorder, EvaluateActionPayload payload, string passKey, LocalDate? asOfDate, Guid runId, string code, Stopwatch stopwatch, CancellationToken ct)
    {
        try
        {
            if (await recorder.ReadAsync(runId, ct).ConfigureAwait(false) is { } stored)
            {
                RunRecorder.Verify(runId, stored, SeedOf(payload, passKey, asOfDate, runId), asOfFromJob: asOfDate is not null);
                if (RunRecorder.IsComplete(stored.Status))
                {
                    _logger.LogInformation(RulesEvaluationEvents.RunAlreadyDone,
                        "[RULES-EVAL] job {JobId}: run {RunId} was already complete; Action {ActionEventId} cannot be evaluated now ({Code}); nothing was done.",
                        job.JobId, runId, payload.ActionEventId, code);
                    return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
                }

                var state = stored.State ?? new RulesRunState { RunId = runId, ActionEventId = payload.ActionEventId, RightId = payload.RightId, FamilyId = payload.FamilyId, PassKey = passKey };
                if (await FinishFailedAsync(recorder, state, code, ct).ConfigureAwait(false) == RunWriteOutcome.Superseded)
                {
                    _logger.LogInformation(RulesEvaluationEvents.RunSuperseded,
                        "[RULES-EVAL] run {RunId}: the failure ({Code}) was not written; another delivery completed the run or began executing it.", runId, code);
                    return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
                }
            }
        }
        catch (RulesRunRefusedException refused)
        {
            return await RefusedAsync(job, payload, passKey, asOfDate, refused, stopwatch, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCancellationOf(ex, ct))
        {
            // The open run must not stay open: the delivery fails retryably, and the next one refuses again and writes the mark (as RefusedAsync).
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId}: Action {ActionEventId} cannot be evaluated ({Code}) and the run could not be marked failed ({ExceptionType}); the delivery will be retried.",
                runId, payload.ActionEventId, code, ex.GetType().Name);
            return JobOutcome.Failure(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);
        }

        return null;
    }

    /// <summary>
    /// The settings version a run evaluates under (task 418): the <c>DK-SETTINGS</c> version in force, read once per delivery through the
    /// scope's <see cref="DocketingRunSettingsLoader"/>, which also keeps that version's gate snapshot for the executor resolved later in the
    /// scope. No settings policy yet is <see cref="UnversionedSettings"/>, as before 418; so is a host that registers no settings service
    /// (the evaluation unit rigs). Null when the settings rows exist but cannot be used or read: the run is not evaluated (fail closed, retried).
    /// </summary>
    private async Task<string?> SettingsVersionOfAsync(CancellationToken ct)
    {
        if (_services.GetService<DocketingRunSettingsLoader>() is not { } settings)
        {
            return UnversionedSettings;
        }

        try
        {
            return await settings.CurrentVersionAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCancellationOf(ex, ct))
        {
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] the docketing settings could not be read ({ExceptionType}); the run is not evaluated.", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// Keeps the gate snapshot of <paramref name="settingsVersion"/> for the executor this scope resolves next (task 418): the version the
    /// delivery just read, or, on a redelivery, the version the first delivery recorded. False when that version cannot be read or used.
    /// </summary>
    private async Task<bool> LoadGatesAsync(string settingsVersion, CancellationToken ct)
    {
        if (_services.GetService<DocketingRunSettingsLoader>() is not { } settings)
        {
            return true;
        }

        try
        {
            await settings.LoadGatesForAsync(settingsVersion, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (!IsCancellationOf(ex, ct))
        {
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] the gates of docketing settings version {SettingsVersion} could not be read ({ExceptionType}); the plan is not executed.",
                settingsVersion, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>The <c>Spaarke.Rules</c> assembly's informational version without its build metadata: the engine version a plan is stamped with.</summary>
    internal static string EngineVersion { get; } = EngineVersionOf(typeof(Evaluator).Assembly);

    private static string EngineVersionOf(Assembly assembly)
    {
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString() ?? "0.0.0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? version : version[..plus];
    }

    /// <summary>The run's execution state when its plan has no intent.</summary>
    internal const string NothingToExecute = "NothingToExecute";

    /// <summary>The run's execution state from just before its plan goes to the executor until the executor answers: effects may exist.</summary>
    internal const string ExecutionStarted = "Started";

    /// <summary>A delivery began executing the run's plan and the plan is not on the run (dropped, unreadable, or not the hashed one): failed, never retried.</summary>
    public const string PlanLostCode = "rules.run.plan_lost";

    /// <summary>The plan does not fit the run record, so a later delivery could not find it: it is not executed and the run fails, never retried.</summary>
    public const string PlanTooLargeCode = "rules.run.plan_too_large";

    internal sealed record ActionRow(string? TypeCode, LocalDate? BaseDate, Entity Row);

    /// <summary>
    /// The Action's own right (task 411c R3), or the code of why it has none to trust. Exactly one is set. <paramref name="SealReason"/> is the check's reason,
    /// with <see cref="Execution.Core.ExecutorCodes.SealRefused"/> only: the caller that refuses the Action logs it (task 405h).
    /// </summary>
    internal sealed record ActionRight(Guid? RightId, string? Code, string? SealReason = null);

    /// <summary>
    /// Task 411c R3 (uac-r2 ruling A, 2026-12-15): the right <paramref name="action"/> is about, from the Action itself, never the queue.
    /// <list type="bullet">
    /// <item>An Action that claims to be the engine's (<see cref="ClaimsEngine"/>: origin Engine, an engine stamp, an engine right, or a seal) is read
    /// only through <see cref="Execution.EngineEventColumns.ReadEngineRight"/>: its own <c>sprk_engineright</c>, trusted only on an
    /// engine-stamped row this application created for nobody (K3). Failing K3 is <see cref="EngineActionUntrustedCode"/>; a seal that is
    /// missing or different is <see cref="Execution.Core.ExecutorCodes.SealRefused"/> (task 405h); a trusted one with no
    /// stamp is <see cref="EngineRightMissingCode"/>. Never its <c>sprk_regardingipright</c> (the engine never writes it on its own rows).</item>
    /// <item>Any other Action is a person's: its <c>sprk_regardingipright</c>, which a person sets through the BFF's checked writers as today
    /// (and which the regarding lock keeps off engine rows). None is <see cref="RightAbsentCode"/>.</item>
    /// </list>
    /// The caller compares the payload's right with this one (<see cref="RightMismatchCode"/>). The application's identity is read only for an
    /// Action that claims to be the engine's.
    /// </summary>
    internal static async Task<ActionRight> ActionRightOfAsync(IGenericEntityService entities, Entity action, CancellationToken ct)
    {
        if (!ClaimsEngine(action))
        {
            return action.GetAttributeValue<EntityReference>(Execution.EngineEventRegardingLock.RightColumn) is { } linked && linked.Id != Guid.Empty
                ? new ActionRight(linked.Id, null)
                : new ActionRight(null, RightAbsentCode);
        }

        var app = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var read = Execution.EngineEventColumns.ReadEngineRight(action, app);
        return read.RightId is { } right
            ? new ActionRight(right, null)
            : new ActionRight(null, read.ReasonCode switch
            {
                Execution.EngineEventColumns.EngineRightMissingCode => EngineRightMissingCode,
                Execution.Core.ExecutorCodes.SealRefused => Execution.Core.ExecutorCodes.SealRefused,
                _ => EngineActionUntrustedCode,
            }, read.SealReason);
    }

    /// <summary>The most rows one read of <see cref="VerifiedRightsAsync"/> names.</summary>
    internal const int RowsPerRightRead = 200;

    /// <summary>
    /// Task 405ad: which of <paramref name="eventIds"/> are verified engine rows, each with its sealed right (null: a verified row with none). Read as the
    /// application, because only the application can read the seal; so the caller passes only ids that a read as the signed-in person returned, and gets
    /// back nothing but the ids and the rights. A row that is not verified, or not there, is not in the answer. Throws when a read faults or is not whole.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<Guid, Guid?>> VerifiedRightsAsync(IGenericEntityService entities, IReadOnlyCollection<Guid> eventIds, CancellationToken ct)
    {
        var rights = new Dictionary<Guid, Guid?>();
        if (eventIds.Count == 0)
            return rights;

        var app = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        foreach (var ids in eventIds.Distinct().Chunk(RowsPerRightRead))
        {
            var query = new QueryExpression(RunRecorder.ActionEntity) { ColumnSet = new ColumnSet(ActionColumns) };
            query.Criteria.AddCondition("sprk_eventid", ConditionOperator.In, ids.Cast<object>().ToArray());
            var result = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            if (result is null || result.MoreRecords)
                throw new InvalidOperationException("The engine rows could not be read whole.");

            foreach (var row in result.Entities.Where(r => ids.Contains(r.Id)))
            {
                var read = Execution.EngineEventColumns.ReadEngineRight(row, app);
                if (read.RightId is not null || read.ReasonCode == Execution.EngineEventColumns.EngineRightMissingCode)
                    rights[row.Id] = read.RightId;
            }
        }

        return rights;
    }

    /// <summary>
    /// Task 405h: why an Action read with the check's columns may not be evaluated, for a reader that takes its right from elsewhere: it claims to be the
    /// engine's (<see cref="ClaimsEngine"/>) and is not verified (<see cref="Execution.EngineRowSeal.Verify"/>). Null for a verified one and for a
    /// person's or IP's Action, which carries no stamps.
    /// </summary>
    internal static async Task<string?> EngineActionRefusalAsync(IGenericEntityService entities, Entity action, ILogger logger, string path, CancellationToken ct)
    {
        if (!ClaimsEngine(action))
            return null;

        var app = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var verdict = Execution.EngineRowSeal.VerifyAndLog(action, app, logger, path);
        return verdict.Verified is not null ? null : verdict.IsSealReason ? Execution.Core.ExecutorCodes.SealRefused : EngineActionUntrustedCode;
    }

    /// <summary>
    /// Task 411c R3: whether a stored Action claims to be an engine row: origin Engine, any of the required stamps, an engine right, or (task 405h) a
    /// seal. Such a row is trusted only through the K3 check; a person's row that carries any of them (a native write) is refused, never read as a person's.
    /// </summary>
    internal static bool ClaimsEngine(Entity action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action.GetAttributeValue<OptionSetValue>(Execution.EngineEventColumns.Source)?.Value == Execution.EngineEventColumns.EngineSourceValue
               || Execution.EngineEventColumns.RequiredStamps.Any(c => !string.IsNullOrWhiteSpace(action.GetAttributeValue<string>(c)))
               || action.GetAttributeValue<EntityReference>(Execution.EngineEventColumns.EngineRight) is not null
               || Execution.EngineRowSeal.HasSeal(action);
    }

    /// <summary>
    /// Task 412 (uac-r2 pass 1, item 4): the Action columns <see cref="ClaimsEngine"/> and the K3 check read (the origin, the required stamps,
    /// the engine's own right and the creator columns), for a reader outside the engine's reviewed naming files (<c>IpActionEntry</c>) that must
    /// select them to refuse an engine row without naming the engine's right column itself. A copy: a caller cannot change the engine's set.
    /// </summary>
    internal static string[] ClaimsEngineReadColumns => [.. Execution.EngineEventColumns.EngineRightReadColumns];

    /// <summary>
    /// The Action as the run reads it, as the application; null when it is gone. Task 405n's guard reads it again through here before a renewal write.
    /// </summary>
    internal static async Task<ActionRow?> ReadActionAsync(IGenericEntityService entities, Guid actionEventId, CancellationToken ct)
    {
        Entity row;
        try
        {
            row = await entities.RetrieveAsync(RunRecorder.ActionEntity, actionEventId, ActionColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }

        // A date-only column: its calendar date as stored, never converted through a time zone.
        var date = row.GetAttributeValue<DateTime?>("sprk_basedate");
        return new ActionRow(
            row.GetAttributeValue<string>(TypeCodeColumn)?.Trim(),
            date is { } d ? new LocalDate(d.Year, d.Month, d.Day) : null,
            row);
    }

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,48}$")]
    private static partial Regex PassKeyPattern();

    private static bool TryReadPayload(JobContract job, out EvaluateActionPayload payload, out string passKey, out LocalDate? asOfDate)
    {
        payload = null!;
        passKey = DefaultPassKey;
        asOfDate = null;
        if (job.Payload is null)
        {
            return false;
        }

        try
        {
            var read = JsonSerializer.Deserialize<EvaluateActionPayload>(job.Payload.RootElement, PayloadOptions);
            if (read is null || read.ActionEventId == Guid.Empty || read.RightId == Guid.Empty || read.FamilyId == Guid.Empty)
            {
                return false;
            }

            if (read.PassKey is { } key)
            {
                // Task 405o: a key that starts as the renewal check's is judged as one, whatever else is in it.
                if (!Sweeps.RenewalCheck.RenewalCheckPassKey.IsClaimedBy(key) && (key.Length > PassKeyMaxLength || !PassKeyPattern().IsMatch(key)))
                {
                    return false;
                }

                passKey = key;
            }

            if (read.AsOfDate is { } text)
            {
                var parsed = LocalDatePattern.Iso.Parse(text);
                if (!parsed.Success || text.Length != 10)
                {
                    return false;
                }

                asOfDate = parsed.Value;
            }

            payload = read;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
