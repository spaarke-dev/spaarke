using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Recalculation;

/// <summary>
/// The <c>rules.recalculate</c> payload (task 413a-4; ADR-004, ADR-015): ids only. The rule set of the release that was applied; the job finds
/// the affected Actions itself (413a decision 6). The run id is derived from it (<see cref="RecalculationJobHandler.RunIdFor"/>), never carried.
/// </summary>
/// <param name="RuleSetId">The applied release's <c>sprk_ruleset</c> row (<c>ReleaseManifestRow.RuleSetIdFor</c>).</param>
public sealed record RecalculatePayload(Guid RuleSetId);

/// <summary>
/// How the job evaluates one Action under the release <paramref name="releaseId"/> names: its plan, or the final code saying why not (task
/// 413a-4). A passing fault throws. Production: <see cref="ActionPlanEvaluator"/> (uac-r2 2026-12-12 ruling (b)); a test sets
/// <see cref="RecalculationJobHandler.Evaluator"/>.
/// </summary>
internal delegate Task<ActionPlanEvaluation> RecalculationEvaluator(Guid actionId, string releaseId, CancellationToken ct);

/// <summary>
/// The <c>rules.recalculate</c> job (spaarke-rules-engine-r1 task 413a-4; FR-04, FR-24; design 13.4; <c>notes/task-413-design-escalation.md</c>
/// decisions 4 and 6): after a release is applied, computes the recalculation change set of the Actions whose engine rows were written under
/// an earlier release, and stores it (<see cref="ChangeSetStore"/>). It computes only: nothing on a Task is written, and apply and rollback
/// have no caller (they wait for 413b's approval and the K2 run state, <c>RecalculationApplyUnreachableGuardTests</c>).
/// </summary>
/// <remarks>
/// <para><b>Run.</b> One run per applied release: the run id is derived from the rule set id, so a re-import of the same release (the release
/// handler is idempotent), a retry and a duplicate delivery all meet the same <c>sprk_rulesimulation</c> row. A run whose change set is already
/// stored does nothing. A release that is no longer the applied one ends the run with nothing written: the later release's own job covers it.</para>
/// <para><b>Affected Actions.</b> The distinct <c>sprk_sourceaction</c> of the <c>sprk_event</c> rows the engine route wrote (<c>sprk_source</c>
/// Engine) that this application created and whose release is not the applied one. The stamps are person-writable, so this only chooses which
/// Actions are recomputed; compute's own selection (<see cref="EngineTaskRow"/>) decides what is a Task. More than
/// <see cref="RecalculationChangeSet.MaxItems"/> Actions is refused <see cref="ChangeSetStoreCodes.TooLarge"/> before any evaluation.</para>
/// <para><b>Evaluation (uac-r2 2026-12-12 ruling (b), permanent for recalculation).</b> Each affected Action is evaluated by the shared
/// <see cref="ActionPlanEvaluator"/>: the right is the one on the Action's own intact evaluate run, never the <c>sprk_regardingipright</c>
/// link alone, and a link that does not agree with it (changed, cleared, or several intact runs naming different rights) is
/// <see cref="ActionEvaluationCodes.RightLinkMismatch"/>. The facts are read as the background caller, which only this job may build. An
/// Action not evaluated for a final reason (<see cref="ActionEvaluationCodes.Final"/>) is counted
/// <see cref="RecalculationCodes.ActionUnevaluated"/> (a secure one only as waiting) and never listed; this job logs the reasons as counts
/// per code with no Action id. Recalculation never starts an evaluate run: such an Action is evaluated again only through the background
/// path.</para>
/// <para><b>Passing faults store nothing (uac-r2 pass 1 F1-1).</b> A stored change set makes every later delivery a no-op, so only final
/// answers may reach it. The settings version and the release index are loaded ONCE, before any Action; settings or a release that cannot
/// be had, or a release other than the job's, is <see cref="JobOutcome.Failure"/> (retried), and so is any read that throws while an Action
/// is evaluated. A fact resolver that cannot be built in this environment is <see cref="FactsNotConfiguredCode"/>, poisoned (F1-3, as
/// <c>EvaluateActionJobHandler</c> does).</para>
/// <para><b>Owner and requester.</b> The change set is the job's: no requester (413a decision 5), and its row and report are owned by the
/// restricted-content owner team (<see cref="ChangeSetStore"/>, D6).</para>
/// <para><b>Dependencies are resolved when the job runs</b> (the <c>EvaluateActionJobHandler</c> rule): <c>ServiceBusJobProcessor</c> builds
/// every handler for every message, so the constructor takes only the service provider and the logger.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>rules.evaluate</c> (one Action, creates through the executor,
/// never diffs) and <see cref="RecalculationService"/> (compute over already-evaluated input, no trigger). (2) Extension: the evaluate job is
/// keyed on one Action and one right and writes Tasks; a release-wide compute that writes nothing is a different unit of work. (3) Cost of
/// doing nothing: a new release leaves the Tasks of existing Actions on the old dates with no change set to review (FR-04, 413a decision 6).
/// Placement (ADR-004, ADR-052): a queue consumer on the main queue.</para>
/// </remarks>
internal sealed class RecalculationJobHandler : IJobHandler
{
    /// <summary>The job type.</summary>
    public const string JobTypeName = "rules.recalculate";

    /// <summary>The payload is not a <see cref="RecalculatePayload"/> naming a rule set: poisoned.</summary>
    internal const string PayloadInvalidCode = "rules.payload.invalid";

    /// <summary>No release is applied, or the applied one cannot be read: retried.</summary>
    internal const string ReleaseUnavailableCode = "rules.release.unavailable";

    /// <summary>A stored change set of this run cannot be read whole: poisoned (a person looks at the row).</summary>
    internal const string StoredUnreadableCode = "rules.recalc.stored_unreadable";

    /// <summary>The fact resolver cannot be built in this environment: poisoned (a configuration fault no retry clears).</summary>
    internal const string FactsNotConfiguredCode = "rules.facts.not_configured";

    private static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private readonly IServiceProvider _services;
    private readonly ILogger<RecalculationJobHandler> _logger;

    public RecalculationJobHandler(IServiceProvider services, ILogger<RecalculationJobHandler> logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// How an affected Action is evaluated. Null (production): the scope's <see cref="ActionPlanEvaluator"/> over the release it loads once,
    /// as the background caller. A test seam skips the release load.
    /// </summary>
    internal RecalculationEvaluator? Evaluator { get; init; }

    /// <inheritdoc />
    public string JobType => JobTypeName;

    /// <summary>
    /// The deterministic run id of the recalculation of the release <paramref name="ruleSetId"/> names (a name-based Guid, version 5 layout):
    /// every delivery of it, and every re-import of the release, names the same run and so the same row.
    /// </summary>
    internal static Guid RunIdFor(Guid ruleSetId)
    {
        if (ruleSetId == Guid.Empty)
            throw new ArgumentException("A recalculation names its rule set.", nameof(ruleSetId));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"rules-recalculation-run|{ruleSetId:N}"));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    /// <summary>The idempotency key of a run: derived from its id.</summary>
    internal static string KeyFor(Guid runId) => $"rules-recalc-{runId:N}";

    /// <summary>The job for <paramref name="payload"/>: keyed on its run, carrying the producer's correlation id.</summary>
    internal static JobContract CreateJob(RecalculatePayload payload, string correlationId)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var runId = RunIdFor(payload.RuleSetId);
        return new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = JobTypeName,
            SubjectId = payload.RuleSetId.ToString("D", CultureInfo.InvariantCulture),
            CorrelationId = correlationId,
            IdempotencyKey = KeyFor(runId),
            Attempt = 1,
            MaxAttempts = JobContract.MaxDeliveryCount,
            CreatedAt = DateTimeOffset.UtcNow,
            Payload = JsonSerializer.SerializeToDocument(payload, PayloadOptions),
        };
    }

    /// <inheritdoc />
    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var stopwatch = Stopwatch.StartNew();
        if (ReadPayload(job) is not { } payload)
        {
            _logger.LogError("[RULES-RECALC] job {JobId} has an unreadable payload ({Code}); poisoned.", job.JobId, PayloadInvalidCode);
            return JobOutcome.Poisoned(job.JobId, JobType, PayloadInvalidCode, job.Attempt, stopwatch.Elapsed);
        }

        var runId = RunIdFor(payload.RuleSetId);
        try
        {
            return await RunAsync(job, payload, runId, stopwatch, ct).ConfigureAwait(false);
        }
        catch (RenewalGuardUnavailableException ex)
        {
            _logger.LogWarning("[RULES-RECALC] run {RunId}: what the calculation needs could not be read ({Code}); retried, nothing stored.", runId, ex.Code);
            return JobOutcome.Failure(job.JobId, JobType, ex.Code, job.Attempt, stopwatch.Elapsed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-RECALC] run {RunId}: the delivery faulted ({ExceptionType}); retried.", runId, ex.GetType().Name);
            return JobOutcome.Failure(job.JobId, JobType, "rules.recalc.fault", job.Attempt, stopwatch.Elapsed);
        }
    }

    private async Task<JobOutcome> RunAsync(JobContract job, RecalculatePayload payload, Guid runId, Stopwatch stopwatch, CancellationToken ct)
    {
        // 1. A run whose change set is stored is done: nothing is recomputed (ADR-004, a retry reuses its run).
        var store = _services.GetRequiredService<ChangeSetStore>();
        var stored = await store.LoadAsync(runId, ct).ConfigureAwait(false);
        switch (stored.Outcome)
        {
            case ChangeSetLoadOutcome.Found:
                _logger.LogInformation("[RULES-RECALC] run {RunId}: the change set is already stored; nothing to do.", runId);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            case ChangeSetLoadOutcome.ReportPending:
                return JobOutcome.Failure(job.JobId, JobType, "rules.recalc.report_pending", job.Attempt, stopwatch.Elapsed);
            case ChangeSetLoadOutcome.ReportUnavailable or ChangeSetLoadOutcome.Invalid:
                _logger.LogError("[RULES-RECALC] run {RunId}: its stored change set cannot be read ({Code}); poisoned.", runId, StoredUnreadableCode);
                return JobOutcome.Poisoned(job.JobId, JobType, StoredUnreadableCode, job.Attempt, stopwatch.Elapsed);
        }

        // 2. The release must still be the applied one.
        var applied = await _services.GetRequiredService<RuleStore>().ReadAppliedReleaseAsync(ct).ConfigureAwait(false);
        if (applied.State != AppliedReleaseState.Found || applied.Release is not { ReleaseId: { Length: > 0 } releaseId } release)
        {
            _logger.LogWarning("[RULES-RECALC] run {RunId}: no applied release can be read ({Code}); retried.", runId, ReleaseUnavailableCode);
            return JobOutcome.Failure(job.JobId, JobType, ReleaseUnavailableCode, job.Attempt, stopwatch.Elapsed);
        }

        if (release.RuleSetId != payload.RuleSetId)
        {
            _logger.LogInformation("[RULES-RECALC] run {RunId}: rule set {RuleSetId} is no longer the applied release; nothing to do.", runId, payload.RuleSetId);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        // 3. The affected Actions.
        var actions = await AffectedActionsAsync(releaseId, ct).ConfigureAwait(false);
        if (actions.Count > RecalculationChangeSet.MaxItems)
        {
            _logger.LogWarning("[RULES-RECALC] run {RunId}: more than {Max} Actions are affected ({Code}); nothing is computed.",
                runId, RecalculationChangeSet.MaxItems, ChangeSetStoreCodes.TooLarge);
            return JobOutcome.Poisoned(job.JobId, JobType, ChangeSetStoreCodes.TooLarge, job.Attempt, stopwatch.Elapsed);
        }

        if (actions.Count == 0)
        {
            _logger.LogInformation("[RULES-RECALC] run {RunId}: no Action has engine rows under an earlier release; nothing to compute.", runId);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        // 4. The evaluator, and the release loaded ONCE (F1-1, F1-3): a passing fault ends the delivery with nothing stored.
        RecalculationEvaluator evaluate;
        CandidateReader? candidates = null; // read at 4c, before the first evaluation
        if (Evaluator is { } seam)
        {
            evaluate = seam;
        }
        else
        {
            IFactResolver facts;
            try
            {
                facts = _services.GetRequiredService<IFactResolver>();
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError("[RULES-RECALC] run {RunId}: the fact resolver cannot be built here ({ExceptionType}, {Code}); poisoned.",
                    runId, ex.GetType().Name, FactsNotConfiguredCode);
                return JobOutcome.Poisoned(job.JobId, JobType, FactsNotConfiguredCode, job.Attempt, stopwatch.Elapsed);
            }

            var evaluator = _services.GetRequiredService<ActionPlanEvaluator>();
            var load = await evaluator.LoadReleaseAsync(ct).ConfigureAwait(false);
            if (load.Index is not { } index || !string.Equals(load.ReleaseId, releaseId, StringComparison.Ordinal))
            {
                var loadCode = load.Code ?? ActionEvaluationCodes.ReleaseChanged;
                _logger.LogWarning("[RULES-RECALC] run {RunId}: the release cannot be evaluated against now ({Code}); retried, nothing stored.", runId, loadCode);
                return JobOutcome.Failure(job.JobId, JobType, loadCode, job.Attempt, stopwatch.Elapsed);
            }

            evaluate = (actionId, _, token) => evaluator.EvaluateAsync(actionId, facts, FactCaller.ForBackgroundRun(), index, token, candidates);
        }

        // 4b. Task 405ad: which of them are corrected completion Actions, and which Action answers instead. A read that faults ends every delivery as a Failure, the
        //     last one too: a stored set is never calculated again, so nothing is left out for a fault.
        var corrections = await RecalculationCorrections.ReadAsync(
            _services.GetRequiredService<IGenericEntityService>(), _services.GetRequiredService<CorrectedCompletionActions>, actions, ct).ConfigureAwait(false);
        if (corrections is null)
        {
            _logger.LogWarning("[RULES-RECALC] run {RunId}: whether an Action was corrected could not be read ({Code}); retried, nothing stored.", runId, ActionCorrectionCodes.NotRead);
            return JobOutcome.Failure(job.JobId, JobType, ActionCorrectionCodes.NotRead, job.Attempt, stopwatch.Elapsed);
        }

        // 4c. Task 500b: the docket candidates of those that are a candidate's Action, read once for the whole run. A fault is the evaluation's passing code.
        var toEvaluate = corrections.ToEvaluate(actions);
        if (Evaluator is null)
            candidates = await CandidateActionCheck.ReadAllAsync(_services.GetRequiredService<IGenericEntityService>(), _logger, toEvaluate, ct).ConfigureAwait(false);

        // 5. Evaluate each Action. A final reason is counted, never listed; a read that throws propagates (ProcessAsync: Failure, nothing stored).
        var inputs = new List<RecalculationInput>();
        var unevaluated = new List<UnevaluatedAction>();
        var reasons = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var actionId in toEvaluate)
        {
            var evaluation = await evaluate(actionId, releaseId, ct).ConfigureAwait(false);
            if (evaluation.Plan is { } plan && evaluation.RightId is { } actionRight)
            {
                if (!string.Equals(evaluation.ReleaseId, releaseId, StringComparison.Ordinal))
                    return JobOutcome.Failure(job.JobId, JobType, ActionEvaluationCodes.ReleaseChanged, job.Attempt, stopwatch.Elapsed);
                inputs.Add(new RecalculationInput(actionId, plan, releaseId, actionRight) { Renewal = evaluation.Renewal });
                continue;
            }

            if (evaluation.Code is not { } reason || !ActionEvaluationCodes.Final.Contains(reason))
            {
                var passing = evaluation.Code ?? ActionEvaluationCodes.EvaluationFault;
                _logger.LogWarning("[RULES-RECALC] run {RunId}: an evaluation answered a passing code ({Code}); retried, nothing stored.", runId, passing);
                return JobOutcome.Failure(job.JobId, JobType, passing, job.Attempt, stopwatch.Elapsed);
            }

            reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
            unevaluated.Add(new UnevaluatedAction(actionId, reason));
        }

        if (reasons.Count > 0)
        {
            _logger.LogWarning("[RULES-RECALC] run {RunId}: Actions not evaluated, by reason: {Reasons}.",
                runId, string.Join(", ", reasons.Select(r => $"{r.Key}={r.Value.ToString(CultureInfo.InvariantCulture)}")));
        }

        // 6. Compute (writes nothing) and store.
        var changeSet = await _services.GetRequiredService<RecalculationService>()
            .ComputeAsync(runId, releaseId, ChangeSetOrigin.Release, inputs, unevaluated, ct, corrections).ConfigureAwait(false);
        var saved = await store.SaveAsync(changeSet, requestedBy: null, ct).ConfigureAwait(false);
        if (saved.IsStored)
        {
            _logger.LogInformation("[RULES-RECALC] run {RunId}: change set {Outcome} ({Items} item(s), {Errors} error(s)).",
                runId, saved.Outcome, changeSet.Items.Count, changeSet.ErrorCount);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        // The size, shape and conflict refusals repeat on a retry; an owner or report refusal may not (the team or the file store comes back).
        var code = saved.Code ?? ChangeSetStoreCodes.Invalid;
        _logger.LogWarning("[RULES-RECALC] run {RunId}: the change set was not stored ({Code}).", runId, code);
        return code is ChangeSetStoreCodes.OwnerUnresolved or ChangeSetStoreCodes.ReportRefused
            ? JobOutcome.Failure(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed)
            : JobOutcome.Poisoned(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);
    }

    /// <summary>
    /// The distinct source Actions of the engine rows this application created under a release other than <paramref name="releaseId"/>, in id
    /// order, at most <see cref="RecalculationChangeSet.MaxItems"/> + 1 (one more tells the caller the set is too large).
    /// </summary>
    private async Task<IReadOnlyList<Guid>> AffectedActionsAsync(string releaseId, CancellationToken ct)
    {
        var dataverse = _services.GetRequiredService<IGenericEntityService>();
        var app = await dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineEventColumns.SourceAction),
            Distinct = true,
            TopCount = RecalculationChangeSet.MaxItems + 1,
        };
        query.Criteria.AddCondition(EngineEventColumns.Source, ConditionOperator.Equal, EngineEventColumns.EngineSourceValue);
        query.Criteria.AddCondition(EngineEventColumns.ReleaseId, ConditionOperator.NotEqual, releaseId);
        query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.NotNull);
        query.Criteria.AddCondition(Evaluation.RunRecorder.CreatedByColumn, ConditionOperator.Equal, app);
        query.AddOrder(EngineEventColumns.SourceAction, OrderType.Ascending);

        var rows = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return rows.Entities
            .Select(r => r.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id ?? Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Order()
            .ToList();
    }

    private static RecalculatePayload? ReadPayload(JobContract job)
    {
        if (job.Payload is null)
            return null;

        try
        {
            var payload = JsonSerializer.Deserialize<RecalculatePayload>(job.Payload.RootElement, PayloadOptions);
            return payload is { RuleSetId: var ruleSet } && ruleSet != Guid.Empty ? payload : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Learns that a rules release was applied (the task 210 seam) and enqueues its recalculation (413a decision 6): the rule set id only. Idempotent
/// as the seam requires: a re-import enqueues a job for the same run, which finds its change set stored and does nothing.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11). (1) Existing: <c>EventTypeCatalogSync</c>, the seam's other handler (catalog only).
/// (2) Extension: the seam exists for this; the importer stays unaware of recalculation. (3) Cost of doing nothing: no recalculation is ever
/// computed after a release (413a decision 6).</remarks>
internal sealed class RecalculationReleaseHandler : IReleaseImportedHandler
{
    private readonly JobSubmissionService _jobs;
    private readonly ILogger<RecalculationReleaseHandler> _logger;

    public RecalculationReleaseHandler(JobSubmissionService jobs, ILogger<RecalculationReleaseHandler> logger)
    {
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task HandleAsync(ReleaseImportedContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var correlationId = Activity.Current?.Id is { Length: > 0 } activity ? activity : Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture);
        var job = RecalculationJobHandler.CreateJob(new RecalculatePayload(context.RuleSetId), correlationId);
        await _jobs.SubmitJobAsync(job, ct).ConfigureAwait(false);
        _logger.LogInformation("[RULES-RECALC] release rule set {RuleSetId}: recalculation run {RunId} enqueued.",
            context.RuleSetId, RecalculationJobHandler.RunIdFor(context.RuleSetId));
    }
}
