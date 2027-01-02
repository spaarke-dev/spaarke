using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>
/// The ONE re-evaluating scheduled job (task 031; spec FR-11, FR-15, FR-16, FR-17a; design.md §8.3). Nightly, for every
/// enabled policy of either lane, it evaluates the current version (<see cref="SignalEvaluator"/>, side-effect free), then in
/// the SAME pass creates, re-raises (episodes, D-13/D-32), reconciles and closes Signals, writing only what changed (D-61).
/// </summary>
/// <remarks>
/// <para><b>Placement (ADR-052, ADR-036).</b> An <see cref="IScheduledJob"/> in the BFF on the shared Spaarke.Scheduling host:
/// the Redis lease gives one run per schedule across instances, the run history is in the admin jobs endpoint, and no timer
/// <c>BackgroundService</c> is added. Hundreds of rows a night is not a scale problem; fewer moving parts wins.</para>
/// <para><b>One component decides both directions.</b> A hit with no open Signal is raised; an open Signal whose subject is no
/// longer a hit is closed as <c>ConditionCleared</c> (FR-16); a Resolved Signal is never closed again. Task 153 (D-145b): a DO-lane
/// Signal closed that way (its subject no longer a hit, so not a re-file) then gets ONE Routine Decision Record naming, best effort, the
/// person who changed the subject (<see cref="DecisionRecordWriter.WriteConditionClearedAsync"/>), linked to the Signal; a Decide-lane
/// ConditionCleared, a re-file and every Superseded or PolicyRetired closure stay record-free. The
/// Superseded and PolicyRetired closures are task 033's (<see cref="SignalClosureService"/>, run from this job); the planner
/// re-raises their episodes.</para>
/// <para><b>Re-raise rule (D-13, D-32, FR-03, FR-17a).</b> See <see cref="SignalEpisodePlanner"/>.</para>
/// <para><b>Scope (task 102b, D-165; DI-62).</b> A policy limited to a matter (<c>sprk_matter</c>, rule subject <c>sprk_matter</c>) is
/// evaluated within that matter by the subject-scoped evaluation of task 032; the planner sees only its Signals, so nothing is raised
/// or closed as ConditionCleared for another matter. Its Signals outside the scope that cite a superseded version close Superseded
/// (a publish that changes the scope). A tenant scope, or a matter scope on a rule about another table, is not evaluated
/// (<c>scopedNotEvaluated</c>: the run is not successful).</para>
/// <para><b>No silent failure (owner 2026-10-04).</b> A heartbeat per attempt (<see cref="OntologyWriterEvents.EvaluatorHeartbeat"/>);
/// <c>ontology.evaluator.runs</c> by outcome plus per-action counts; any refusal, unreadable policy or unparseable key makes
/// the run <c>failed</c>, never a successful run with zero Signals; the last SUCCESSFUL run time is kept in the distributed
/// cache for <see cref="SignalEvaluatorHealthCheck"/> (a diagnostic check, not liveness).</para>
/// <para>§11: <i>Existing</i> — six <see cref="IScheduledJob"/>s, none evaluates policies; <see cref="SignalWriter"/> writes one
/// Signal and decides no episode or closure. <i>Extension</i> — the job reuses the ADR-036 seam, the validator gate, the writer
/// and uac-r2's resolver rather than adding a scheduler or an ownership path. <i>Cost of doing nothing</i> — no Signal is ever
/// raised, a cleared condition is never closed, and a resolved Signal can never return (FR-11, FR-15, D-13).</para>
/// <para><b>Finance roll-up (task 232, D-230, #1767).</b> A base-derived Threshold (spend, budget or utilization of a matter or project,
/// <see cref="SignalEvaluation.DerivedThresholdField"/>) is judged from the invoice and budget rows, while the form shows the stored roll-up
/// columns. After this pass CREATES such a Signal (a first raise or a re-raise), it recalculates that one subject's stored roll-up through
/// ebilling-r1's <see cref="FinanceRollupService"/> (reused, not forked; it writes with the BFF application identity, as on its own routes,
/// and skips a write whose values are unchanged). Nothing else triggers it: an open Signal the pass leaves as it is, a closed one, a
/// dedupe-race reconcile, a skip and every other rule write nothing to the subject (D-61). A recalculation fault is logged and never undoes
/// or fails the Signal.</para>
/// </remarks>
public sealed class SignalReevaluationJob : IScheduledJob
{
    public const string JobIdConstant = "signal-reevaluation";

    /// <summary>02:30 UTC nightly (ADR-036 cron, UTC).</summary>
    internal const string DefaultCronSchedule = "30 2 * * *";

    /// <summary>The distributed-cache key holding the last successful run (ISO 8601 UTC), shared across instances.</summary>
    internal const string LastSuccessCacheKey = "sprk:ontology:evaluator:last-success";

    /// <summary>Data-onboarding task 041: the distributed-cache key holding the reason the last full run was refused
    /// (<see cref="SignalEvaluationRefusedException"/>), for <see cref="SignalEvaluatorHealthCheck"/>. Absent when it was not.</summary>
    internal const string RefusedCacheKey = "sprk:ontology:evaluator:refused";

    /// <summary>Task 224 (#2085): the distributed-cache key holding the id of the last Signal with no policy lookup that the deleted-rule
    /// redaction read in a run cut short by its bound; the next run continues after it. Absent: read from the start.</summary>
    internal const string DeletedPolicyRedactionCursorKey = "sprk:ontology:evaluator:deleted-policy-redaction-cursor";

    /// <summary>Task 224: how long an unused cursor is kept. Losing it only restarts the pass from the start (nothing is skipped).</summary>
    private static readonly TimeSpan DeletedPolicyRedactionCursorLifetime = TimeSpan.FromDays(7);

    private static readonly JsonSerializerOptions ResultJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly SignalEvaluator _evaluator;
    private readonly SignalWriter _writer;
    private readonly SignalSuppressionService _suppression;
    private readonly SignalClosureService _closure;
    private readonly DecisionRecordWriter _records;
    private readonly IGenericEntityService _entities;
    private readonly IDistributedCache _cache;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SignalReevaluationJob> _logger;

    public SignalReevaluationJob(
        SignalEvaluator evaluator,
        SignalWriter writer,
        SignalSuppressionService suppression,
        SignalClosureService closure,
        DecisionRecordWriter records,
        IGenericEntityService entities,
        IDistributedCache cache,
        IServiceScopeFactory scopes,
        TimeProvider timeProvider,
        ILogger<SignalReevaluationJob> logger)
    {
        _evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _suppression = suppression ?? throw new ArgumentNullException(nameof(suppression));
        _closure = closure ?? throw new ArgumentNullException(nameof(closure));
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobId => JobIdConstant;

    public string DisplayName => "Signal Re-evaluation";

    public string Description =>
        "Nightly re-evaluation of every enabled policy, both lanes (task 031): raises Signals whose predicate now holds " +
        "(episode-scoped keys, D-13), re-raises after resolution per the quiet-window and date-change rules, closes open " +
        "Signals whose predicate no longer holds as ConditionCleared, and writes only Signals whose result changed (D-61).";

    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _timeProvider.GetTimestamp();
        var counts = new RunCounts();
        try
        {
            var run = await _evaluator.BeginRunAsync(cancellationToken).ConfigureAwait(false);
            counts.BatchesWithoutPerson = run.BatchesWithoutPerson;
            counts.BatchesWithoutStatus = run.BatchesWithoutStatus;
            return await run.WriteAsync(token => ExecuteAsync(run, context, counts, started, token), cancellationToken).ConfigureAwait(false);
        }
        catch (SignalEvaluationRefusedException refused)
        {
            // Data-onboarding task 041: logged and metered by the evaluator. A failed run, so the job's own alert is raised too. Only a
            // failed read is worth the host's retry (ADR-036 A1 rule 4).
            counts.Refusal = refused.Reason;
            var retry = refused.CanRetry && context.Attempt < context.MaxAttempts;
            var refusedAfter = Finish(context, counts, started, success: false);
            await RecordRefusalAsync(refused.Reason, cancellationToken).ConfigureAwait(false);
            await RecordLastRunAsync(success: false, retrying: retry, cancellationToken).ConfigureAwait(false);
            if (retry)
            {
                throw new InvalidOperationException("Signal re-evaluation could not prove its reads.", refused);
            }

            return new JobRunResult(
                Success: false, ErrorMessage: counts.FailureSummary(), ProcessedItems: counts.Hits, Duration: refusedAfter,
                ResultJson: JsonSerializer.Serialize(counts.ToResult(context.Attempt), ResultJsonOptions));
        }
    }

    private async Task<JobRunResult> ExecuteAsync(
        SignalEvaluationRun run, JobRunContext context, RunCounts counts, long started, CancellationToken cancellationToken)
    {
        IReadOnlyList<PolicyRow> policies;
        try
        {
            var enabled = await ReadEnabledPoliciesAsync(cancellationToken).ConfigureAwait(false);
            policies = enabled.Policies;
            if (!enabled.IsComplete)
            {
                // #2982: a read cut short (a page fault, or past the page bound; logged at Error with the counts) is not a clean run. The policies
                // read ARE evaluated (a retry only has the rest to do) and the run is reported failed, as for any policy it could not evaluate.
                counts.PolicyFailures++;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            counts.PolicyFailures++;
            Finish(context, counts, started, success: false);
            await ClearRefusalAsync(cancellationToken).ConfigureAwait(false);
            // The host retries this attempt (ADR-036 A1 rule 4) unless it is the last (the host passes its limit in the context, so the job
            // stays host-neutral, A1 rule 7): the Console must not read a retried attempt as the outcome.
            await RecordLastRunAsync(
                success: false, retrying: context.Attempt < context.MaxAttempts, cancellationToken).ConfigureAwait(false);
            _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                "Signal re-evaluation could not read the enabled policies; nothing was evaluated this attempt (attempt={Attempt}).",
                context.Attempt);
            // ADR-036 A1 rule 4: a retry this tick can still do the whole pass.
            throw new InvalidOperationException("Signal re-evaluation could not read the enabled policies.", ex);
        }

        foreach (var policy in policies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var failuresBefore = counts.PolicyFailures + counts.InvalidPolicies;
            await EvaluatePolicyAsync(policy, run, counts, cancellationToken).ConfigureAwait(false);
            if (counts.PolicyFailures + counts.InvalidPolicies > failuresBefore)
            {
                counts.PoliciesFailedThisRun.Add(policy.Code);
            }
        }

        // Task 145 (uac-r2 review F1 on #1874): an in-force policy that stopped before its redaction (invalid rule, no current
        // version or lane, a version not in force, a partition skip, a fault, or a tenant-scoped or mis-scoped policy the nightly
        // pass does not evaluate) still has its stored evidence checked.
        await SweepStoredEvidenceAsync(
            policies.Select(p => p.Code), "is in force but was not evaluated to the end this run", counts, cancellationToken).ConfigureAwait(false);

        await ClosePoliciesNotInForceAsync(counts, cancellationToken).ConfigureAwait(false);
        var existingCodes = await CloseSignalsOfDeletedPoliciesAsync(counts, cancellationToken).ConfigureAwait(false);
        await RedactPoliciesNotInForceAsync(counts, cancellationToken).ConfigureAwait(false);
        await RedactSignalsOfDeletedPoliciesAsync(existingCodes, counts, cancellationToken).ConfigureAwait(false);

        var success = counts.IsSuccess;
        var duration = Finish(context, counts, started, success);
        if (success)
        {
            await RecordLastSuccessAsync(cancellationToken).ConfigureAwait(false);
        }

        await ClearRefusalAsync(cancellationToken).ConfigureAwait(false);
        await RecordLastRunAsync(success, retrying: false, cancellationToken).ConfigureAwait(false);

        return new JobRunResult(
            Success: success,
            ErrorMessage: success ? null : counts.FailureSummary(),
            ProcessedItems: counts.Hits,
            Duration: duration,
            ResultJson: JsonSerializer.Serialize(counts.ToResult(context.Attempt), ResultJsonOptions));
    }

    /// <summary>
    /// Task 033 / task 101 contract: runs the SAME single-policy pass the nightly job runs (supersede the Signals citing an older
    /// version, plan, raise the new version's episodes), for one policy, now. Task 101's publish calls this after it has stamped
    /// the old version's <c>sprk_inforceto</c> and moved <c>sprk_currentversion</c>. A policy that is Off or Retired closes its
    /// Signals through <see cref="SignalClosureService.ClosePolicyRetiredNowAsync"/> instead and is not evaluated. The result
    /// reports success exactly as the nightly run would (any refusal or invalid policy is a failure); callers MUST check it.
    /// </summary>
    /// <exception cref="SignalEvaluationRefusedException">The run's reads are not proven; nothing was written.</exception>
    public async Task<PolicyReevaluationResult> ReevaluatePolicyAsync(Guid policyId, CancellationToken cancellationToken = default)
    {
        if (policyId == Guid.Empty) throw new ArgumentException("policyId must not be Guid.Empty.", nameof(policyId));
        var row = await _entities.RetrieveAsync("sprk_policy", policyId, PolicyColumns, cancellationToken).ConfigureAwait(false);
        if (!RuleDomains.IsOntologyPolicy(row))
        {
            // ebilling-r1 task 070 (ontology-r1 review of 019): a Billing (or any non-Ontology) policy is never evaluated by a
            // Signals pass; a caller that hands one in is refused before anything is read or written.
            throw new InvalidOperationException(
                $"Policy {policyId} is not an Ontology policy (sprk_domain); the Signals pass does not evaluate it.");
        }

        var enabled = row.GetAttributeValue<bool?>("sprk_enabled") ?? false;
        var active = row.GetAttributeValue<OptionSetValue>("statecode")?.Value is null or 0;
        if (!enabled || !active)
        {
            throw new InvalidOperationException(
                $"Policy {policyId} is Off or Retired; it is not evaluated. Close its Signals with SignalClosureService.ClosePolicyRetiredNowAsync.");
        }

        var run = await _evaluator.BeginRunAsync(cancellationToken).ConfigureAwait(false);
        var counts = new RunCounts();
        await run.WriteAsync(async token =>
        {
            await EvaluatePolicyAsync(ToPolicyRow(row), run, counts, token).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        // ISS-064: for ONE policy, "could not be evaluated here" is not a success the caller can rely on (the nightly run's tolerance of it
        // is about the OTHER policies), so a publish that re-evaluates its own policy reports it failed.
        return new PolicyReevaluationResult(counts.IsSuccess && counts.Unevaluable == 0, counts.SupersededClosed, counts.Written + counts.Reraised, counts.FailureSummary(), counts.Unevaluable);
    }

    /// <summary>The one subject a matter scope is allowed on (task 102b, D-165).</summary>
    internal const string MatterScopeSubject = "sprk_matter";

    /// <summary>Task 102b fix round 2 (K4): the most Signal ids the out-of-scope closure log line names (the count is always exact).</summary>
    internal const int MaxLoggedOutOfScopeIds = 50;

    /// <summary>What every pass over one policy starts with: its version in force, and its own matter scope. Null when the policy is not
    /// evaluated; <paramref name="counts"/> and the log say why. A policy with no version or lane, and a read that fails, throw.</summary>
    private async Task<(SignalEvaluationPolicy Spec, SubjectScope? MatterScope)?> PrepareAsync(PolicyRow policy, RunCounts counts, CancellationToken ct)
    {
        if (policy.TenantScoped)
        {
            // D-165: the tenant scope stays blank (every environment is single-tenant, CommunicationRuleGate), so a policy carrying one was
            // written outside the BFF and cannot be evaluated: refused visibly, never evaluated as if it were unscoped.
            counts.ScopedNotEvaluated++;
            _logger.LogWarning(OntologyWriterEvents.EvaluatorPolicyFailed,
                "Policy {PolicyCode} carries a tenant scope; a tenant scope is not evaluated (every environment is single-tenant), so it " +
                "was NOT evaluated. Clear sprk_tenant.", policy.Code);
            return null;
        }

        if (policy.CurrentVersionId is not { } versionId)
        {
            throw new InvalidOperationException($"Policy {policy.Code} has no current version (sprk_currentversion is empty).");
        }

        if (policy.Lane is not (SignalWriter.LaneDecide or SignalWriter.LaneDo))
        {
            // Cadence and the re-raise rule both derive from the lane; never guess one.
            throw new InvalidOperationException($"Policy {policy.Code} has no valid sprk_lane ({policy.Lane?.ToString(CultureInfo.InvariantCulture) ?? "empty"}).");
        }

        var lane = policy.Lane.Value;

        var version = await _entities.RetrieveAsync(
            "sprk_policyversion", versionId, new[] { "sprk_ruletype", "sprk_rulebody", "sprk_messagetemplate", "sprk_inforceto" }, ct)
            .ConfigureAwait(false);
        if (version.GetAttributeValue<DateTime?>("sprk_inforceto") is { } inForceTo && inForceTo <= _timeProvider.GetUtcNow().UtcDateTime)
        {
            // No version is in force: the pointer is behind a publish, or the data is inconsistent. Superseding would reopen
            // the same version every night, so nothing is evaluated or closed for this policy and the run is failed (visible).
            counts.PolicyFailures++;
            _logger.LogError(OntologyWriterEvents.PolicyVersionNotInForce,
                "Policy {PolicyCode}: its current version {VersionId} ended in force at {InForceTo:o}; nothing was evaluated, " +
                "closed or raised for it. Fix sprk_currentversion or sprk_inforceto.", policy.Code, versionId, inForceTo);
            return null;
        }

        var spec = new SignalEvaluationPolicy(
            policy.Id, policy.Code, lane, versionId,
            version.GetAttributeValue<OptionSetValue>("sprk_ruletype")?.Value.ToString(CultureInfo.InvariantCulture),
            version.GetAttributeValue<string>("sprk_rulebody"),
            version.GetAttributeValue<string>("sprk_messagetemplate"));

        // Task 102b (D-165, DI-62): a matter-scoped policy is evaluated within its matter, by the same subject-scoped evaluation an
        // event trigger uses. Its rule must be about matters; one that is not (only possible when written outside the BFF) is refused
        // visibly, never evaluated as if it were unscoped.
        SubjectScope? matterScope = null;
        if (policy.MatterId is { } matterId)
        {
            if (!string.Equals(RuleSubjectEntity(spec.RuleBody), MatterScopeSubject, StringComparison.Ordinal))
            {
                counts.ScopedNotEvaluated++;
                _logger.LogWarning(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "Policy {PolicyCode} is limited to a matter but its rule is not about matters, so it was NOT evaluated. Publish a " +
                    "version about sprk_matter, or clear sprk_matter.", policy.Code);
                return null;
            }

            matterScope = new SubjectScope(MatterScopeSubject, matterId);
        }

        return (spec, matterScope);
    }

    /// <param name="run">The run's proof and batches (data-onboarding task 041). A refusal from it is not a fault of the policy: it ends the run.</param>
    /// <param name="scope">An event trigger's one subject (task 032), or null for the whole policy. A policy's OWN matter scope (task
    /// 102b) is read from <paramref name="policy"/>, never from here.</param>
    /// <param name="contextEvidence">An event trigger's context lines for its ONE subject and ONE policy (<see cref="EvaluateSubjectAsync"/>); null
    /// on every other pass, and for every other policy.</param>
    private async Task EvaluatePolicyAsync(
        PolicyRow policy, SignalEvaluationRun run, RunCounts counts, CancellationToken ct, SubjectScope? scope = null,
        IReadOnlyList<SignalEvidenceRef>? contextEvidence = null)
    {
        if (!run.IsWriting)
        {
            throw new InvalidOperationException("A policy pass writes, so it runs inside its run's writing part (SignalEvaluationRun.WriteAsync).");
        }

        try
        {
            if (await PrepareAsync(policy, counts, ct).ConfigureAwait(false) is not var (spec, matterScope))
            {
                return;
            }

            var lane = spec.Lane;
            var versionId = spec.PolicyVersionId;
            if (scope is { } trigger && matterScope is not null && trigger != matterScope)
            {
                // An event trigger on any other subject cannot hold or clear for a policy limited to this matter.
                counts.NotApplicable++;
                return;
            }

            if (scope is { } only && RuleSubjectEntity(spec.RuleBody) is { } ruleSubject
                && !string.Equals(ruleSubject, only.Entity, StringComparison.Ordinal))
            {
                // Task 032: an event trigger names ONE subject; a policy about another table cannot hold or clear for it.
                counts.NotApplicable++;
                return;
            }

            // The subject the evaluation is confined to: the trigger's, else the policy's own matter scope, else none (every subject).
            var confinedTo = scope ?? matterScope;

            counts.PoliciesEvaluated++;
            if (lane == SignalWriter.LaneDo) counts.DoLanePolicies++;
            else counts.DecideLanePolicies++;

            SignalEvaluation evaluation;
            try
            {
                evaluation = await _evaluator.EvaluateAsync(spec, confinedTo?.Id, run, ct).ConfigureAwait(false);
            }
            catch (SignalPolicyUnevaluableException unevaluable)
            {
                // ISS-064: the policy's subject or related table, or a column its rule names, is not in THIS environment's schema (the
                // stamp's solution is older or narrower than the policy), so it cannot be evaluated here. The evaluator throws this only
                // from its rule reads (the subject query, the witness queries) and only for a fault naming a table or column in the
                // rule's own read set; a fault about anything else (a catalog display column, the due-date column, a finance read, the
                // owner derivation) is an ordinary exception and still fails the run (the catch below).
                var missing = unevaluable.Reason;
                counts.PoliciesEvaluated--;
                if (lane == SignalWriter.LaneDo) counts.DoLanePolicies--;
                else counts.DecideLanePolicies--;
                if (counts.UnevaluablePolicies.TryAdd(policy.Code, missing))
                {
                    _logger.LogWarning(OntologyWriterEvents.PolicyUnevaluableInEnvironment,
                        "Policy {PolicyCode} cannot be evaluated in this environment (a table or column it names is not in the Dataverse " +
                        "schema); it was skipped, nothing was changed for it, and the run is not failed for it. Reason: {Reason}",
                        policy.Code, missing);
                }

                return;
            }

            if (!evaluation.PolicyValid)
            {
                // Logged and metered by the validator gate (50301). Nothing is closed on an unknown truth value.
                counts.InvalidPolicies++;
                return;
            }

            if (confinedTo is { } confined
                && evaluation.Hits.Any(h => !string.Equals(h.SubjectEntity, confined.Entity, StringComparison.Ordinal) || h.SubjectId != confined.Id))
            {
                // Task 102b: the scoped query cannot return another subject. If it ever does, nothing is read, closed or written for the
                // policy this pass (fail closed): a Signal outside the scope is never raised.
                counts.PolicyFailures++;
                _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "Policy {PolicyCode}: the evaluation confined to {SubjectEntity} {SubjectId} returned another subject; nothing was " +
                    "raised, closed or reconciled for it this run.", policy.Code, confined.Entity, confined.Id);
                return;
            }

            if (scope is { } subject && contextEvidence is { Count: > 0 })
            {
                // Context lines (no clause) only: appended after the witnesses, never twice for one ref. Applied after the confinement
                // check, so they can only ever join the trigger's own subject.
                evaluation = evaluation with { Hits = WithContextEvidence(evaluation.Hits, subject, contextEvidence) };
            }

            var isThreshold = RuleBodySchemaValidator.TryParseRuleType(spec.RuleType, out var ruleType) && ruleType == RuleType.Threshold;
            counts.Hits += evaluation.Hits.Count;
            // D-120 (task 025b): a subject the rule could not judge (an input absent) is neither a hit nor observed false.
            var unjudged = new HashSet<(string, Guid)>();
            foreach (var m in evaluation.MissingInputs ?? Array.Empty<SignalMissingInput>())
            {
                unjudged.Add((m.SubjectEntity, m.SubjectId));
            }

            counts.MissingInputs += unjudged.Count;
            // A trigger reads only its subject's episodes (task 032). A matter-scoped policy's own pass reads EVERY Signal of the policy
            // (the unscoped policy's read) so that the supersede below, which is version-based, also closes its Signals outside the
            // scope; the planner and everything after it see only the in-scope ones (task 102b, closure on scope change).
            var read = await ReadPolicySignalsAsync(policy.Code, counts, ct, scope).ConfigureAwait(false);
            // Data-onboarding task 041: a subject a guard term leaves out was not judged either. Asked only of the subjects this pass would
            // otherwise take for "condition false". Every read of this step comes before the pass's first write.
            var notMonitored = new HashSet<(string, Guid)>();
            var dueDates = new Dictionary<(string, Guid), DateTime?>();
            foreach (var (subjectKey, verdict, dueDate) in await LeftOutSubjectsAsync(
                run, lane, isThreshold, evaluation.Hits, unjudged, read, ct).ConfigureAwait(false))
            {
                if (verdict is SignalGuardVerdict.Flagged or SignalGuardVerdict.HistoryEvent)
                {
                    notMonitored.Add(subjectKey);
                    if (DueColumnOf(lane, subjectKey.Item1) is not null) dueDates[subjectKey] = dueDate;
                }

                if (verdict == SignalGuardVerdict.HistoryEvent) continue; // not a subject at all, so not one whose judgement is awaited
                unjudged.Add(subjectKey);
                counts.GuardLeftOut++;
            }

            // The subject itself counts, but the rows that satisfy an exists clause belong to a batch that has not ended: not judged either.
            // A failed read ends the policy's pass here, with nothing closed.
            foreach (var held in await HeldByOpenBatchesAsync(
                spec, run, lane, isThreshold, evaluation, unjudged, notMonitored, confinedTo, read, ct).ConfigureAwait(false))
            {
                unjudged.Add(held);
                counts.GuardLeftOut++;
            }

            // Before the supersede below, so a version published in between makes no difference. One whose close did not land stays as it was
            // read; the next pass reads it again.
            var baselined = await _closure.BaselineInPassAsync(policy.Code, notMonitored, dueDates, read, ct).ConfigureAwait(false);
            counts.AddBaselined(baselined.Outcome);
            read = baselined.Existing.Where(s => !baselined.NotClosed.Contains(s.Id)).ToList();
            var notBaselined = baselined.Existing.Where(s => baselined.NotClosed.Contains(s.Id)).ToList();

            // Task 102b: on the policy's own pass (not a trigger's), a Signal outside its matter scope.
            Func<ExistingSignal, bool>? outside = null;
            if (scope is null && matterScope is { } own)
            {
                outside = s => !(string.Equals(s.SubjectEntity, own.Entity, StringComparison.Ordinal) && s.SubjectId == own.Id);
            }

            // Task 033 (FR-16, D-13): Signals citing an older version close Superseded first, so the planner below re-raises
            // the subjects the current version still holds as new episodes in this same pass. Task 102b: every open Signal outside the
            // matter scope closes Superseded here too, whatever version it cites (fix round 1, uac-r2 F2): after a publish that changed
            // the scope it cites the old version (or none), and after a scope changed in Dataverse without a publish it cites the
            // current one. The policy's scope supersedes it either way, and, never reaching the planner, it is not re-raised.
            var superseded = await _closure.SupersedeInPassAsync(policy.Code, versionId, read, ct, outside).ConfigureAwait(false);
            counts.AddClosure(superseded.Outcome, retired: false);
            // Task 145 (D-123): the stored-evidence redaction only ever removes detail, so it covers every Signal read, in and out of
            // the scope, as it does for an unscoped policy (nothing else would ever redact the out-of-scope ones again).
            IReadOnlyList<ExistingSignal> inScope = superseded.Existing;
            IReadOnlyList<ExistingSignal> outOfScope = notBaselined;
            if (outside is not null)
            {
                inScope = superseded.Existing.Where(s => !outside(s)).ToList();
                outOfScope = superseded.Existing.Where(outside).Concat(notBaselined).ToList();
                var closedOutside = read.Where(s => s.IsOpen && outside(s) && !superseded.NotClosed.Contains(s.Id)).Select(s => s.Id).ToList();
                if (closedOutside.Count > 0)
                {
                    counts.OutOfScopeSuperseded += closedOutside.Count;
                    // Fix round 2 (K4): the count, and at most the first MaxLoggedOutOfScopeIds ids, so one scope change on a policy with
                    // thousands of Signals is one bounded line.
                    _logger.LogInformation(
                        "Policy {PolicyCode}: {Count} open Signal(s) outside its matter scope were closed Superseded (the policy's scope " +
                        "supersedes them): {SignalIds}{More}.", policy.Code, closedOutside.Count,
                        string.Join(",", closedOutside.Take(MaxLoggedOutOfScopeIds)),
                        closedOutside.Count > MaxLoggedOutOfScopeIds ? $" and {closedOutside.Count - MaxLoggedOutOfScopeIds} more" : string.Empty);
                }
            }
            // Task 034 (FR-17) and #1661: place every stamped or countable Signal in its secure-family partition, stamp a partition
            // found at the threshold and withdraw a stamp its partition no longer justifies, so the planner below sees the result.
            var reconciled = await _suppression.ReconcileAsync(policy.Id, policy.Code, policy.CountsTowardSuppression, inScope, ct,
                doLane: lane == SignalWriter.LaneDo).ConfigureAwait(false);
            counts.PolicyFailures += reconciled.Failures;
            if (reconciled.PartitionsUnavailable)
            {
                // #1661 round 2 F3: without the partitions no stamp can be read as a mute or as no mute, for ANY partition. Nothing is
                // planned for the policy (no create, close, reconcile or reassign), so one timeout never re-raises every suppressed subject.
                SkipForPartitions(policy, counts, reconciled.Failures,
                    "its Signals could not be placed in their secure-family partitions or counted, so no stamp was written either");
                return;
            }

            var existing = reconciled.Signals;
            // #1661 R1 (D-123): a hit's new episode belongs to the partition the writer's truth gives it NOW, never its previous
            // episode's. Asked only for hits on a record that carries a live stamp (where the answer can change the outcome).
            var now = _timeProvider.GetUtcNow();
            var stampedHits = SignalEpisodePlanner.HitsOnStampedGrains(evaluation.Hits, existing, now);
            var hitPartitions = await _suppression.PartitionsOfHitsAsync(policy.Code, stampedHits, ct).ConfigureAwait(false);
            if (hitPartitions is null)
            {
                // #1661 round 2 F2: a fault is never answered per hit (that would depend on which record carries a stamp): the whole
                // policy waits for the next pass.
                counts.PolicyFailures++;
                SkipForPartitions(policy, counts, 1,
                    "the secure-family partitions of its hits could not be read (the suppression pass before it completed and wrote only justified stamps)");
                return;
            }

            // D-145a (task 152): a Do-lane stamp mutes only the same person's (or item's) Do items, so each such hit's holder is read from
            // its subject now. A fault is answered like a partition fault: the whole policy waits for the next pass.
            IReadOnlyDictionary<(string SubjectEntity, Guid SubjectId), SuppressionHolder>? hitHolders = null;
            if (lane == SignalWriter.LaneDo)
            {
                hitHolders = await _suppression.HoldersOfHitsAsync(policy.Code, stampedHits, ct).ConfigureAwait(false);
                if (hitHolders is null)
                {
                    counts.PolicyFailures++;
                    SkipForPartitions(policy, counts, 1,
                        "whose Do items its hits are could not be read (the suppression pass before it completed and wrote only justified stamps)");
                    return;
                }
            }

            var plan = SignalEpisodePlanner.Plan(lane, evaluation.QuietWindowDays, now, evaluation.Hits, existing, hitPartitions,
                isThreshold: isThreshold,
                unjudged: unjudged, hitHolders: hitHolders);
            if (superseded.NotClosed.Count > 0)
            {
                // A supersede close that did not land (changed since read / failed) is already counted; the planner must not
                // retry the same stale row in this pass. The next pass re-reads it.
                plan.Closes.RemoveAll(c => superseded.NotClosed.Contains(c.Id));
                plan.Reconciles.RemoveAll(r => superseded.NotClosed.Contains(r.Signal.Id));
                plan.Reassigns.RemoveAll(r => superseded.NotClosed.Contains(r.Signal.Id));
                plan.ClearedMarks.RemoveAll(m => superseded.NotClosed.Contains(m.Id));
            }

            counts.Add(plan);
            LogRefusedCores(policy, plan);
            if (plan.Anomalies > 0)
            {
                _logger.LogWarning(
                    "Policy {PolicyCode}: {Anomalies} Signal(s) were left untouched because their status is unreadable or an older " +
                    "episode is still open alongside a newer one.", policy.Code, plan.Anomalies);
            }

            if (plan.NoDatedEvidence > 0)
            {
                // One line per policy per pass, never per Signal and never retried within the pass (D-119).
                _logger.LogInformation(
                    "Policy {PolicyCode}: {Count} Acted or Baselined Signal(s) still hold but their hit carries no dated evidence (or the " +
                    "resolution time is unknown), so they stay un-raised.", policy.Code, plan.NoDatedEvidence);
            }

            var closedNow = await ApplyAsync(policy, spec, plan, counts, ct, RollupSubjectOf(evaluation)).ConfigureAwait(false);
            // Last, so its conditional writes never invalidate the version this pass's own closes and reconciles were planned on.
            await RedactStoredEvidenceAsync(policy.Code, outOfScope.Count == 0 ? existing : existing.Concat(outOfScope).ToList(), counts, ct)
                .ConfigureAwait(false);
            if (scope is { } trigger2 && contextEvidence is { Count: > 0 })
            {
                await FillEmptyEvidenceAsync(policy, trigger2, evaluation.Hits, existing, counts, ct).ConfigureAwait(false);
            }

            if (lane == SignalWriter.LaneDo)
            {
                // Task 153 (D-145b): after the redaction, whose conditional writes are planned on the versions read; each link below reads
                // its Signal again first. A record that is not monitored, or is a history event, gets no record for an earlier closure either.
                await RecordConditionClearedAsync(
                    policy, evaluation.Hits, unjudged.Concat(notMonitored).ToHashSet(), existing, closedNow, now, counts, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not SignalEvaluationRefusedException && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            counts.PolicyFailures++;
            _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                "Policy {PolicyCode} could not be re-evaluated this run ({ExceptionType}); its Signals were not changed.",
                policy.Code, ex.GetType().Name);
        }
    }

    /// <summary>How many Signals a baseline pass writes before it asks again whether it may (<see cref="ISignalBaselineScope.MayWriteAsync"/>).</summary>
    internal const int BaselineWritesPerCheck = 200;

    /// <summary>
    /// Data-onboarding task 041: one policy's part of a baseline pass (<see cref="SignalBaseline"/>). Evaluates it as every pass does, asks
    /// <paramref name="scope"/> which hits are not live, and writes a Baselined Signal for each of those that <see cref="SignalEpisodePlanner"/>
    /// would raise. It closes, supersedes, stamps, reassigns and reconciles nothing, and recalculates no finance roll-up.
    /// </summary>
    /// <remarks>
    /// <para><b>No mute, no quiet window.</b> A suppression stamp or the quiet window after a dismissal only delays a raise, so the not-live
    /// hits are planned without either: what would raise later is baselined now.</para>
    /// <para><b>Repeating.</b> A subject whose latest Signal is Baselined is planned again only when the condition moved since. A witness dated
    /// after this moment stays newer than any baseline, so it is no reason to write another.</para>
    /// <para><b>A read that fails is no refusal.</b> When a hit's core record or owner could not be read, the policy fails and nothing more is
    /// written. The writer marks that case with an inner exception (<see cref="SignalHit.CoreRefusalCause"/>); an answer of "none" has none.</para>
    /// <para>§11: <i>Existing</i> - <see cref="EvaluatePolicyAsync"/> evaluates, plans and writes one policy. <i>Extension</i> - it also closes and
    /// raises, which a baseline pass must not; the two share <see cref="PrepareAsync"/>, the evaluator, the planner and the writer. <i>Cost of doing
    /// nothing</i> - releasing a batch, or clearing a record's flag, raises a Signal for every old condition.</para>
    /// </remarks>
    /// <param name="cap">The most Signals to write. When more are left the answer is <see cref="PolicyBaselineState.More"/>.</param>
    /// <param name="scope">What the pass is about. Whether it may still write is asked at the start and before every
    /// <see cref="BaselineWritesPerCheck"/> writes.</param>
    internal async Task<PolicyBaseline> BaselinePolicyAsync(
        PolicyRow policy, SignalEvaluationRun run, ISignalBaselineScope scope, int cap, CancellationToken ct)
    {
        if (!run.IsWriting)
        {
            throw new InvalidOperationException("A policy pass writes, so it runs inside its run's writing part (SignalEvaluationRun.WriteAsync).");
        }

        var baselined = 0;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!await scope.MayWriteAsync(ct).ConfigureAwait(false))
            {
                return new PolicyBaseline(PolicyBaselineState.MayNotWrite);
            }

            var counts = new RunCounts();
            if (await PrepareAsync(policy, counts, ct).ConfigureAwait(false) is not var (spec, matterScope))
            {
                return new PolicyBaseline(counts.PolicyFailures > 0 ? PolicyBaselineState.Failed : PolicyBaselineState.NotEvaluated);
            }

            // Null: every subject.
            var subjects = await scope.SubjectsAsync(spec, ct).ConfigureAwait(false);
            if (matterScope is { } own)
            {
                subjects = subjects is null || subjects.Contains(own.Id) ? [own.Id] : [];
            }

            var hits = new List<SignalHit>();
            var existing = new List<ExistingSignal>();
            foreach (var subject in subjects is null ? new Guid?[] { null } : subjects.Select(id => (Guid?)id))
            {
                var evaluation = await _evaluator.EvaluateWithWitnessesAsync(spec, subject, run, ct).ConfigureAwait(false);
                if (!evaluation.PolicyValid)
                {
                    return new PolicyBaseline(PolicyBaselineState.Failed); // logged and metered by the validator gate
                }

                if (subject is { } only && evaluation.Hits.Any(h => h.SubjectId != only))
                {
                    throw new InvalidOperationException($"Policy {policy.Code}: the evaluation of one subject returned another.");
                }

                if (evaluation.Hits.Count == 0) continue;
                hits.AddRange(evaluation.Hits);
                existing.AddRange((await ReadPolicySignalsAsync(
                        policy.Code, counts, ct, subject is { } one ? new SubjectScope(evaluation.SubjectEntity!, one) : null).ConfigureAwait(false))
                    .Select(s => s with { SuppressedUntil = null }));
            }

            if (hits.FirstOrDefault(h => h.CoreRefusalCause?.InnerException is not null) is { } unread)
            {
                throw new InvalidOperationException(
                    $"The core record or owner of {unread.SubjectEntity} {unread.SubjectId:D} could not be read.", unread.CoreRefusalCause);
            }

            var notLive = await scope.NotLiveAsync(spec, hits, ct).ConfigureAwait(false);
            var isThreshold = RuleBodySchemaValidator.TryParseRuleType(spec.RuleType, out var ruleType) && ruleType == RuleType.Threshold;
            var now = _timeProvider.GetUtcNow();
            var live = SignalEpisodePlanner.Plan(
                spec.Lane, quietWindowDays: 0, now, hits.Where(h => !notLive.Contains(h.SubjectId)).ToList(), existing, isThreshold: isThreshold);
            var plan = SignalEpisodePlanner.Plan(
                spec.Lane, quietWindowDays: 0, now, hits.Where(h => notLive.Contains(h.SubjectId)).ToList(), existing, isThreshold: isThreshold);
            LogRefusedCores(policy, plan);
            var refused = plan.RefusedHits.Count;

            // Newer than any baseline, so it raises once its rows count, baselined or not.
            bool RaisesAnyway(SignalHit hit) => spec.Lane == SignalWriter.LaneDecide && SignalEpisodePlanner.HasEvidenceAfter(hit, now.UtcDateTime);
            var latest = existing.GroupBy(s => s.SubjectId).ToDictionary(g => g.Key, g => g.MaxBy(s => s.Episode)!);
            // The planner leaves these open Signals alone; the next run replaces them, as it does one of another core record (planned above).
            var planned = live.Creates.Concat(plan.Creates).Select(c => c.Hit.SubjectId).ToHashSet();
            var superseded = hits.Count(h => h.Core is not null && !planned.Contains(h.SubjectId)
                && latest.TryGetValue(h.SubjectId, out var signal) && SignalClosureService.IsSuperseded(signal, spec.PolicyVersionId));
            // At most: every live hit that can raise now or after a mute or quiet window, and the hits that are not live but raise all the same.
            var willRaise = live.Creates.Count + live.RefusedHits.Count + superseded
                + plan.Creates.Count(c => c.ReplacesSignalId is not null || RaisesAnyway(c.Hit));

            var alreadyBaselined = latest.Values
                .Where(s => s.IsResolved && s.Resolution == SignalWriter.ResolutionBaselined).Select(s => s.SubjectId).ToHashSet();
            var creates = plan.Creates
                .Where(c => c.ReplacesSignalId is null // an open Signal of another core record is not this pass's to close
                    && !(alreadyBaselined.Contains(c.Hit.SubjectId) && RaisesAnyway(c.Hit)))
                .ToList();
            var baselinedSubjects = alreadyBaselined.Intersect(notLive)
                .Except(creates.Select(c => c.Hit.SubjectId)).Except(plan.RefusedHits.Select(h => h.SubjectId)).ToHashSet();

            // They stand as Baselined although they are live, and nothing raises them now.
            var raised = live.Creates.Select(c => c.Hit.SubjectId).ToHashSet();
            var leftovers = hits.Where(h => alreadyBaselined.Contains(h.SubjectId) && !notLive.Contains(h.SubjectId) && !raised.Contains(h.SubjectId)).ToList();
            var liveButBaselined = leftovers.Count == 0 ? [] : await scope.OfScopeAsync(leftovers, ct).ConfigureAwait(false);

            // The cap counts what is written, so refused hits never use it up. A batch is never larger than what may still be written.
            var next = 0;
            while (next < creates.Count && baselined < cap)
            {
                if (!await scope.MayWriteAsync(ct).ConfigureAwait(false))
                {
                    return new PolicyBaseline(PolicyBaselineState.MayNotWrite, baselined);
                }

                var batch = creates.GetRange(next, Math.Min(Math.Min(creates.Count - next, cap - baselined), BaselineWritesPerCheck));
                next += batch.Count;
                // Task 145 (D-123): the same filter as every other create.
                var evidence = await _suppression.EvidenceWithinPartitionAsync(policy.Code, batch.Select(c => c.Hit).ToList(), ct).ConfigureAwait(false);
                foreach (var create in batch)
                {
                    ct.ThrowIfCancellationRequested(); // the lease may be lost
                    var hit = create.Hit with { Evidence = evidence[(create.Hit.SubjectEntity, create.Hit.SubjectId)] };
                    SignalWriteResult result;
                    try
                    {
                        result = await _writer.WriteAsync(BuildRequest(policy, spec, hit, create.Episode) with { Baselined = true }, ct).ConfigureAwait(false);
                    }
                    catch (SignalWriterEscalationException ex) when (ex.RowWritten)
                    {
                        baselined++; // it is written; its owner could not be read back, or is another one
                        ct.ThrowIfCancellationRequested(); // the writer wraps a cancelled read
                        throw;
                    }
                    catch (Exception ex) when (
                        ex is SignalWriterEscalationException { InnerException: null } or SignalSentenceTemplateException or ArgumentException)
                    {
                        // The writer's own refusal of this hit, which every pass would meet now. Counted, so the caller knows of it.
                        refused++;
                        _logger.LogWarning(
                            "Policy {PolicyCode}: {SubjectEntity} {SubjectId} could not be baselined ({ExceptionType}).",
                            policy.Code, hit.SubjectEntity, hit.SubjectId, ex.GetType().Name);
                        continue;
                    }

                    if (result.IsSkipped)
                    {
                        refused++;
                    }
                    else if (result.Created)
                    {
                        baselined++;
                        baselinedSubjects.Add(hit.SubjectId);
                    }
                    else
                    {
                        return new PolicyBaseline(PolicyBaselineState.Failed, baselined); // its Signals changed since they were read
                    }
                }
            }

            return next < creates.Count
                ? new PolicyBaseline(PolicyBaselineState.More, baselined)
                : new PolicyBaseline(PolicyBaselineState.Done, baselined, willRaise, refused)
                {
                    BaselinedSubjects = baselinedSubjects,
                    LiveButBaselined = liveButBaselined,
                };
        }
        catch (Exception ex) when (scope.IsLeaseLost && ex is not SignalEvaluationRefusedException)
        {
            return new PolicyBaseline(PolicyBaselineState.Failed, baselined); // the caller asks the scope why
        }
        catch (SignalPolicyUnevaluableException unevaluable)
        {
            // As in EvaluatePolicyAsync (ISS-064): it cannot raise in this environment either.
            _logger.LogWarning(OntologyWriterEvents.PolicyUnevaluableInEnvironment,
                "Policy {PolicyCode} cannot be evaluated in this environment, so nothing was baselined for it. Reason: {Reason}",
                policy.Code, unevaluable.Reason);
            return new PolicyBaseline(PolicyBaselineState.NotEvaluated);
        }
        catch (Exception ex) when (ex is not SignalEvaluationRefusedException && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                "Policy {PolicyCode} could not be baselined ({ExceptionType}); {Baselined} Signal(s) were written before it stopped.",
                policy.Code, ex.GetType().Name, baselined);
            return new PolicyBaseline(PolicyBaselineState.Failed, baselined);
        }
    }

    /// <summary>Data-onboarding task 041: the subjects that are no hit only because an <c>exists</c> clause is satisfied by rows of an import
    /// batch that has not ended (<see cref="SignalEvaluator.HeldByRowsOfAnOpenBatchAsync"/>). Asked only of those with a Signal this pass can
    /// change (<see cref="ChangesWhenConditionIsFalse"/>). No such Signal: no query.</summary>
    private async Task<IReadOnlyList<(string, Guid)>> HeldByOpenBatchesAsync(
        SignalEvaluationPolicy spec, SignalEvaluationRun run, int lane, bool isThreshold, SignalEvaluation evaluation,
        IReadOnlySet<(string, Guid)> unjudged, IReadOnlySet<(string, Guid)> notMonitored, SubjectScope? confinedTo, IReadOnlyList<ExistingSignal> existing, CancellationToken ct)
    {
        var hits = evaluation.Hits.Select(h => (h.SubjectEntity, h.SubjectId)).ToHashSet();
        var retryFrom = _timeProvider.GetUtcNow().UtcDateTime - ConditionClearedRecordRetryWindow;
        var asked = existing
            .Where(s => ChangesWhenConditionIsFalse(s, lane, isThreshold, retryFrom)
                && s.SubjectEntity == evaluation.SubjectEntity && (confinedTo is not { } own || s.SubjectId == own.Id))
            .Select(s => (s.SubjectEntity, s.SubjectId))
            .Where(s => !hits.Contains(s) && !unjudged.Contains(s) && !notMonitored.Contains(s))
            .Select(s => s.SubjectId)
            .Distinct()
            .ToList();
        return asked.Count == 0
            ? []
            : (await _evaluator.HeldByRowsOfAnOpenBatchAsync(spec, asked, run, ct).ConfigureAwait(false))
                .Select(id => (evaluation.SubjectEntity!, id)).ToList();
    }

    /// <summary>The column of <paramref name="table"/> that a Signal of the lane is raised again by when it changes
    /// (<see cref="SignalEpisodePlanner"/>), or null.</summary>
    private static string? DueColumnOf(int lane, string table) =>
        lane == SignalWriter.LaneDo ? SignalWriter.DueDateColumnBySubject.GetValueOrDefault(table) : null;

    /// <summary>What a pass writes for a Signal when its subject's condition is false: an open one is closed; an Acted or Baselined one is marked
    /// cleared (a Decide-lane Threshold only); a ConditionCleared one may still get its record (the Do lane only, within
    /// <see cref="ConditionClearedRecordRetryWindow"/>, one that links an earlier record included).</summary>
    private static bool ChangesWhenConditionIsFalse(ExistingSignal signal, int lane, bool isThreshold, DateTime retryFrom) =>
        signal.IsOpen
        || (isThreshold && lane == SignalWriter.LaneDecide
            && signal.Resolution is SignalWriter.ResolutionActed or SignalWriter.ResolutionBaselined && !signal.ClearedObserved)
        || (lane == SignalWriter.LaneDo && IsConditionClearedClosureInWindow(signal, retryFrom));

    /// <summary>The subjects of <paramref name="existing"/> that a guard term leaves out of the run (<see cref="SignalGuardTerms"/>), which
    /// term, and their date in the Do lane. Asked only of those with a Signal this pass can change
    /// (<see cref="ChangesWhenConditionIsFalse"/>).</summary>
    private async Task<IReadOnlyList<((string, Guid) Subject, SignalGuardVerdict Verdict, DateTime? DueDate)>> LeftOutSubjectsAsync(
        SignalEvaluationRun run, int lane, bool isThreshold, IReadOnlyList<SignalHit> hits, IReadOnlySet<(string, Guid)> unjudged,
        IReadOnlyList<ExistingSignal> existing, CancellationToken ct)
    {
        var judged = hits.Select(h => (h.SubjectEntity, h.SubjectId)).ToHashSet();
        var retryFrom = _timeProvider.GetUtcNow().UtcDateTime - ConditionClearedRecordRetryWindow;
        var asked = existing
            .Where(s => ChangesWhenConditionIsFalse(s, lane, isThreshold, retryFrom))
            .Select(s => (s.SubjectEntity, s.SubjectId))
            .Where(s => !judged.Contains(s) && !unjudged.Contains(s))
            .Distinct();
        var leftOut = new List<((string, Guid), SignalGuardVerdict, DateTime?)>();
        foreach (var table in asked.GroupBy(s => s.SubjectEntity, StringComparer.Ordinal))
        {
            leftOut.AddRange((await _evaluator.LeftOutAsync(
                    run, table.Key, table.Select(s => s.SubjectId).ToList(), DueColumnOf(lane, table.Key), ct).ConfigureAwait(false))
                .Select(row => ((table.Key, row.Id), row.Verdict, row.DueDate)));
        }

        return leftOut;
    }

    /// <summary>Task 033 (FR-16, D-32): open Signals of a policy that is Off or Retired close PolicyRetired. A policy that is not
    /// in force is not evaluated, so this is the only step that touches its Signals.</summary>
    private async Task ClosePoliciesNotInForceAsync(RunCounts counts, CancellationToken ct)
    {
        try
        {
            counts.AddClosure(await _closure.ClosePoliciesNotInForceAsync(ct).ConfigureAwait(false), retired: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            counts.PolicyFailures++;
            _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                "Policies that are Off or Retired could not be read ({ExceptionType}); their open Signals were not closed this run.",
                ex.GetType().Name);
        }
    }

    /// <summary>Task 102b fix round 3: open Signals of a policy that no longer exists (a matter's delete cascades to a rule limited to it,
    /// or an administrator deleted the rule) close PolicyRetired (<see cref="SignalClosureService.CloseSignalsOfDeletedPoliciesAsync"/>). A
    /// read fault closes nothing: it is logged, the run is failed (visible) and continues; the next run retries.
    /// Fix round 4: returns the existing policy codes it read (null when that read failed), so the deleted-policy redaction
    /// (<see cref="RedactSignalsOfDeletedPoliciesAsync"/>) decides by the same list without reading it again.</summary>
    private async Task<ExistingPolicyCodes?> CloseSignalsOfDeletedPoliciesAsync(RunCounts counts, CancellationToken ct)
    {
        ExistingPolicyCodes? existing = null;
        try
        {
            existing = await _closure.ExistingPolicyCodesAsync(ct).ConfigureAwait(false);
            var sweep = await _closure.CloseSignalsOfDeletedPoliciesAsync(existing, ct).ConfigureAwait(false);
            counts.AddClosure(sweep.Outcome, retired: true);
            counts.DeletedPolicyRetired += sweep.ClosedIds.Count;
            if (sweep.ClosedIds.Count > 0)
            {
                // The K4 pattern (fix round 2): the exact count, and at most the first MaxLoggedOutOfScopeIds ids, in one bounded line.
                // Fix round 4 (K a): and the deleted policies' codes, capped the same way.
                _logger.LogInformation(
                    "{Count} open Signal(s) of a deleted policy were closed PolicyRetired (their policy no longer exists): {SignalIds}{More}; " +
                    "policy code(s) {PolicyCodes}{MoreCodes}.",
                    sweep.ClosedIds.Count, string.Join(",", sweep.ClosedIds.Take(MaxLoggedOutOfScopeIds)),
                    sweep.ClosedIds.Count > MaxLoggedOutOfScopeIds ? $" and {sweep.ClosedIds.Count - MaxLoggedOutOfScopeIds} more" : string.Empty,
                    string.Join(",", sweep.ClosedCodes.Take(MaxLoggedOutOfScopeIds)),
                    sweep.ClosedCodes.Count > MaxLoggedOutOfScopeIds ? $" and {sweep.ClosedCodes.Count - MaxLoggedOutOfScopeIds} more" : string.Empty);
            }

            if (sweep.Unparseable > 0)
            {
                // Fix round 4 (K b): at most MaxLoggedOutOfScopeIds ids, as above.
                _logger.LogWarning(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "{Count} open Signal(s) with no policy lookup have a dedupe key that is not {{code}}|{{type}}|{{id}}|{{episode}}; their policy " +
                    "cannot be named, so they were left open: {SignalIds}{More}.", sweep.Unparseable,
                    string.Join(",", sweep.UnparseableIds.Take(MaxLoggedOutOfScopeIds)),
                    sweep.UnparseableIds.Count > MaxLoggedOutOfScopeIds ? $" and {sweep.UnparseableIds.Count - MaxLoggedOutOfScopeIds} more" : string.Empty);
            }

            if (sweep.PolicyStillExists > 0)
            {
                _logger.LogInformation(
                    "{Count} open Signal(s) with no policy lookup name a policy code that still exists; they were left alone.", sweep.PolicyStillExists);
            }

            if (sweep.MoreRemain)
            {
                _logger.LogWarning(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "More open Signals with no policy lookup remain than one run reads ({MaxPages} pages); the next run continues.", SignalEvaluator.MaxPages);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            counts.PolicyFailures++;
            _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                "Open Signals of deleted policies could not be read ({ExceptionType}); none was closed this run.", ex.GetType().Name);
        }

        return existing;
    }

    /// <summary>
    /// Task 102b fix round 4 (item 1, D-123): a deleted policy's code is neither in force nor Off/Retired, so the two task 145 sweeps never
    /// reach its Signals, Resolved ones included, and a witness later filed under a Secure record would keep its detail in their stored
    /// evidence forever. This sweeps the codes <see cref="SignalClosureService.DeletedPolicyCodesWithSignalsAsync"/> finds by the same rule
    /// as the other sweeps (<see cref="SweepStoredEvidenceAsync"/>, which reads by prefix across every status and skips a code this run
    /// already attempted). Fail closed: no policy list (<paramref name="existing"/> null, already counted and logged) or a read fault
    /// redacts nothing extra; a fault fails the run (visible) and the run continues.
    /// <para>Task 224 (#2085): nothing deletes Signals, so the Signals with no policy lookup only grow. A run cut short by the read's bound
    /// records the last Signal it read (<see cref="DeletedPolicyRedactionCursorKey"/>, the distributed cache) and the next run continues after
    /// it; a run that reaches the end clears it, so the next pass starts at the start. Over successive runs every Signal is read. A cursor
    /// that is missing, unreadable or expired reads from the start: it repeats work, never skips a row. Reaching the bound is a Warning with
    /// the counts; it fails the run only when the place cannot be recorded (the next run would read the same Signals again) or a finished
    /// pass's cursor cannot be cleared (the next runs would not start at the start).</para>
    /// </summary>
    private async Task RedactSignalsOfDeletedPoliciesAsync(ExistingPolicyCodes? existing, RunCounts counts, CancellationToken ct)
    {
        if (existing is null) return;

        var after = await ReadDeletedPolicyRedactionCursorAsync(ct).ConfigureAwait(false);
        DeletedPolicyCodes deleted;
        try
        {
            deleted = await _closure.DeletedPolicyCodesWithSignalsAsync(existing, ct, after).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The cursor stays: the next run reads the same Signals again.
            counts.PolicyFailures++;
            _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                "Signals of deleted policies could not be read ({ExceptionType}); their stored evidence was not checked this run.", ex.GetType().Name);
            return;
        }

        await SweepStoredEvidenceAsync(deleted.Codes, "was deleted", counts, ct).ConfigureAwait(false);
        var from = after is { } start ? $"after Signal {start:D}" : "from the start";
        if (deleted.MoreRemain)
        {
            if (deleted.ResumeAfter is { } resumeAfter && await SaveDeletedPolicyRedactionCursorAsync(resumeAfter, ct).ConfigureAwait(false))
            {
                // Progress is recorded: the Signals beyond the bound are the next run's, so this is reported, not a failed run.
                _logger.LogWarning(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "More Signals with no policy lookup exist than one run reads ({MaxPages} pages of {PageSize}): this run read {SignalsRead} Signal(s) " +
                    "{From} and found {Codes} deleted policy code(s); the next run continues after Signal {ResumeAfter}.",
                    SignalEvaluator.MaxPages, SignalEvaluator.PageSize, deleted.SignalsRead, from, deleted.Codes.Count, resumeAfter);
            }
            else
            {
                counts.PolicyFailures++;
                _logger.LogWarning(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "More Signals with no policy lookup exist than one run reads ({MaxPages} pages of {PageSize}): this run read {SignalsRead} Signal(s) " +
                    "{From}, and where it stopped could not be recorded, so the next run reads the same Signals again; the stored evidence of the " +
                    "deleted policies beyond them was not checked this run.",
                    SignalEvaluator.MaxPages, SignalEvaluator.PageSize, deleted.SignalsRead, from);
            }
        }
        else if (after is { } finishedAfter)
        {
            if (await ClearDeletedPolicyRedactionCursorAsync(ct).ConfigureAwait(false))
            {
                _logger.LogInformation(
                    "The deleted-policy redaction reached the last Signal with no policy lookup ({SignalsRead} read {From}, {Codes} deleted policy " +
                    "code(s)); the next run starts at the start.", deleted.SignalsRead, from, deleted.Codes.Count);
            }
            else
            {
                counts.PolicyFailures++;
                _logger.LogWarning(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "The deleted-policy redaction reached the last Signal with no policy lookup, but its cursor could not be cleared, so the next " +
                    "runs read only the Signals after Signal {After} until it is cleared or expires (within {Lifetime}).",
                    finishedAfter, DeletedPolicyRedactionCursorLifetime);
            }
        }
    }

    /// <summary>Task 224: where an earlier run's deleted-policy redaction read stopped, or null (start at the start). A missing, unparseable or
    /// unreadable value is null: a lost cursor repeats work and never skips a Signal.</summary>
    private async Task<Guid?> ReadDeletedPolicyRedactionCursorAsync(CancellationToken ct)
    {
        try
        {
            var raw = await _cache.GetStringAsync(DeletedPolicyRedactionCursorKey, ct).ConfigureAwait(false);
            return Guid.TryParse(raw, out var id) && id != Guid.Empty ? id : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "The deleted-policy redaction cursor could not be read; this run starts at the start.");
            return null;
        }
    }

    /// <summary>Task 224: records the last Signal this run read; false (logged) when the cache refuses it.</summary>
    private async Task<bool> SaveDeletedPolicyRedactionCursorAsync(Guid lastRead, CancellationToken ct)
    {
        try
        {
            await _cache.SetStringAsync(DeletedPolicyRedactionCursorKey, lastRead.ToString("D", CultureInfo.InvariantCulture),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = DeletedPolicyRedactionCursorLifetime }, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "The deleted-policy redaction cursor could not be saved.");
            return false;
        }
    }

    /// <summary>Task 224: ends a pass, so the next run reads from the start; false (logged) when the cache refuses it.</summary>
    private async Task<bool> ClearDeletedPolicyRedactionCursorAsync(CancellationToken ct)
    {
        try
        {
            await _cache.RemoveAsync(DeletedPolicyRedactionCursorKey, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "The deleted-policy redaction cursor could not be cleared.");
            return false;
        }
    }

    /// <summary>#1661 round 2 F2/F3: nothing is planned for the policy this pass (its Superseded closures, which run first, aside), and it
    /// is named in the run result with its failures, not only in the log.</summary>
    private void SkipForPartitions(PolicyRow policy, RunCounts counts, int failures, string reason)
    {
        counts.PartitionSkips.Add((policy.Id, policy.Code, failures));
        _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed,
            "Policy {PolicyCode} ({PolicyId}): {Reason}; nothing was raised, closed, reconciled or reassigned for it this run. " +
            "The next run retries.", policy.Code, policy.Id, reason);
    }

    private void LogRefusedCores(PolicyRow policy, EpisodePlan plan)
    {
        foreach (var hit in plan.RefusedHits)
        {
            // D-38: a refusal, never a skip. Same EventId and metric as every writer refusal, with the writer's escalation (its
            // message and inner fault) attached. Task 143 (review F1): a no-core item's OWNER refusal or unresolved owner is
            // named as such; its core record is not the problem.
            var reason = hit.CoreRefusalReason ?? OntologyWriterFailureReason.CoreRecordUnresolved;
            if (reason is OntologyWriterFailureReason.OwnerRefused or OntologyWriterFailureReason.NoCoreOwnerUnresolved)
            {
                _logger.LogError(OntologyWriterEvents.WriteRefused, hit.CoreRefusalCause,
                    "Signal writer refused for policy {PolicyCode} (reason={Reason}): {SubjectEntity} {SubjectId} has no core record " +
                    "and the owner of its Signal cannot be resolved (D-130, D-134). Nothing was written for it.",
                    policy.Code, reason, hit.SubjectEntity, hit.SubjectId);
            }
            else
            {
                _logger.LogError(OntologyWriterEvents.WriteRefused, hit.CoreRefusalCause,
                    "Signal writer refused for policy {PolicyCode} (reason={Reason}): the core record of {SubjectEntity} {SubjectId} " +
                    "cannot be derived. Nothing was written for it.", policy.Code, reason, hit.SubjectEntity, hit.SubjectId);
            }

            OntologyWriterTelemetry.RecordFailure(reason);
        }
    }

    /// <param name="rollupSubject">Task 232: <c>sprk_matter</c> or <c>sprk_project</c> when the policy is a base-derived finance Threshold
    /// (<see cref="RollupSubjectOf"/>): each subject a create here raises gets its stored roll-up recalculated. Null for every other policy.</param>
    /// <returns>Task 153: every Signal this pass closed as ConditionCleared, with the time it was closed.</returns>
    private async Task<IReadOnlyDictionary<Guid, DateTime>> ApplyAsync(
        PolicyRow policy, SignalEvaluationPolicy spec, EpisodePlan plan, RunCounts counts, CancellationToken ct, string? rollupSubject = null)
    {
        // Task 145 (D-123, #1747 finding e): a Signal never carries the subject or sender of a witness in another (or an undetermined)
        // secure family. Every write below can create a row (a reconcile creates when its row is gone), so both take the filtered lines.
        var evidence = await _suppression.EvidenceWithinPartitionAsync(
            policy.Code, plan.Reconciles.Select(r => r.Hit).Concat(plan.Creates.Select(c => c.Hit)).ToList(), ct).ConfigureAwait(false);
        SignalHit Writable(SignalHit hit) =>
            evidence.TryGetValue((hit.SubjectEntity, hit.SubjectId), out var lines) ? hit with { Evidence = lines } : hit;

        // Ids of the Signals this pass actually closed. A re-file's new episode is created only when its predecessor closed.
        var closedIds = new HashSet<Guid>();
        // Task 232: the subjects a create below raised a finance Threshold Signal for (each recalculated once, after the creates).
        var raised = new HashSet<Guid>();
        var closedAt = new Dictionary<Guid, DateTime>();
        foreach (var signal in plan.Closes)
        {
            await GuardAsync(policy, "close", signal.SubjectId, counts, writerLogged: true, async () =>
            {
                var outcome = await _writer.CloseAsync(signal.Id, signal.RowVersion, SignalWriter.ResolutionConditionCleared, policy.Code, ct)
                    .ConfigureAwait(false);
                if (outcome == SignalCloseOutcome.Closed)
                {
                    counts.Closed++;
                    closedIds.Add(signal.Id);
                    closedAt[signal.Id] = _timeProvider.GetUtcNow().UtcDateTime;
                }
                else
                {
                    counts.ChangedSinceRead++;
                }
            }).ConfigureAwait(false);
        }

        foreach (var signal in plan.ClearedMarks)
        {
            await GuardAsync(policy, "cleared-marker", signal.SubjectId, counts, writerLogged: true, async () =>
            {
                if (await _writer.MarkClearedObservedAsync(signal.Id, signal.RowVersion, policy.Code, ct).ConfigureAwait(false)) counts.ClearedMarked++;
                else counts.ChangedSinceRead++;
            }).ConfigureAwait(false);
        }

        // Task 143 (review F2): a Signal whose re-own did not land this pass (refused, changed since read, gone, or failed: each
        // already counted once) is not also reconciled, which would only meet the old owner and report the same Signal again.
        var unsettledReowns = new HashSet<Guid>();
        foreach (var (signal, owner) in plan.Reassigns)
        {
            unsettledReowns.Add(signal.Id);
            await GuardAsync(policy, "reassign", signal.SubjectId, counts, writerLogged: true, async () =>
            {
                // Task 143: the re-own goes through uac-r2's ReownOrdinaryRowAsync (via the writer), which refuses a Secure-BU row
                // or team and a user-owned row; a refusal is already logged and metered by the writer and makes the run partial.
                switch (await _writer.ReassignNoCoreOwnerAsync(signal.Id, owner, policy.Code, ct).ConfigureAwait(false))
                {
                    case Sprk.Bff.Api.Services.Access.OrdinaryRowReownOutcome.Reowned:
                        counts.Reassigned++;
                        unsettledReowns.Remove(signal.Id);
                        break;
                    case Sprk.Bff.Api.Services.Access.OrdinaryRowReownOutcome.AlreadyOwned:
                        counts.Unchanged++;
                        unsettledReowns.Remove(signal.Id);
                        break;
                    case Sprk.Bff.Api.Services.Access.OrdinaryRowReownOutcome.NotFound
                        or Sprk.Bff.Api.Services.Access.OrdinaryRowReownOutcome.Conflict:
                        counts.ChangedSinceRead++;
                        break;
                    default:
                        counts.Refused++;
                        break;
                }
            }).ConfigureAwait(false);
        }

        foreach (var (signal, hit) in plan.Reconciles)
        {
            if (unsettledReowns.Contains(signal.Id))
            {
                _logger.LogInformation(
                    "Policy {PolicyCode}: Signal {SignalId} was not reconciled because its re-own did not land this pass; the next pass retries both.",
                    policy.Code, signal.Id);
                continue;
            }

            await GuardAsync(policy, "reconcile", hit.SubjectId, counts, writerLogged: false, async () =>
            {
                var result = await _writer.WriteAsync(BuildRequest(policy, spec, Writable(hit), signal.Episode), ct).ConfigureAwait(false);
                if (result.IsSkipped) counts.Refused++;
                else counts.Updated++;
            }).ConfigureAwait(false);
        }

        foreach (var create in plan.Creates)
        {
            if (create.ReplacesSignalId is { } replaced && !closedIds.Contains(replaced))
            {
                // A re-file's episode n+1 must not open beside a still-open n (two open Signals for one subject, the old one
                // visible to the old core's members). The close was refused (changed since read) or failed (already counted
                // and logged); the next pass re-reads the subject and retries.
                counts.CreatesDeferred++;
                _logger.LogWarning(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "Policy {PolicyCode}: episode {Episode} for {SubjectEntity} {SubjectId} was NOT created because the Signal it " +
                    "replaces ({ReplacedSignalId}) was not closed; the next pass retries.",
                    policy.Code, create.Episode, create.Hit.SubjectEntity, create.Hit.SubjectId, replaced);
                continue;
            }

            await GuardAsync(policy, "create", create.Hit.SubjectId, counts, writerLogged: false, async () =>
            {
                var result = await _writer.WriteAsync(BuildRequest(policy, spec, Writable(create.Hit), create.Episode), ct).ConfigureAwait(false);
                if (result.IsSkipped) counts.Refused++;
                else if (!result.Created) counts.Updated++;
                else if (create.Episode > 1) counts.Reraised++;
                else counts.Written++;
                // Task 232 (D-230): only a Signal this create raised. A dedupe-race reconcile (Created false) met a row another pass
                // raised, and that pass recalculated.
                if (result.Created && rollupSubject is not null) raised.Add(create.Hit.SubjectId);
            }).ConfigureAwait(false);
        }

        if (rollupSubject is not null)
        {
            await RecalculateFinanceRollupsAsync(policy, rollupSubject, raised, ct).ConfigureAwait(false);
        }

        return closedAt;
    }

    /// <summary>Task 232 (D-230): the subject table whose stored roll-up a raise of this evaluation's Signals recalculates: the matter or
    /// project of a base-derived Threshold (spend, budget or utilization), else null. The test is <see cref="FinanceSignalPolicies.IsFinanceThreshold"/>
    /// (ebilling-r1 task 201), the one definition the finance alert read also uses.</summary>
    internal static string? RollupSubjectOf(SignalEvaluation evaluation) =>
        FinanceSignalPolicies.IsFinanceThreshold(evaluation.SubjectEntity, evaluation.DerivedThresholdField)
            ? evaluation.SubjectEntity
            : null;

    /// <summary>
    /// Task 232 (D-230, #1767, #1663): recalculates the stored roll-up of each matter or project this pass raised a finance Threshold
    /// Signal for, one record at a time, through ebilling-r1's <see cref="FinanceRollupService"/> (scoped, so resolved per pass). It is
    /// targeted (only <paramref name="subjectIds"/>, never the policy's other subjects; D-61) and the service writes nothing when the
    /// stored values already agree. A fault is logged as a Warning and goes no further: the Signal stays raised and the run's outcome
    /// is unchanged (the form keeps its previous figures until the next recalculation). The caller's cancellation propagates.
    /// </summary>
    private async Task RecalculateFinanceRollupsAsync(PolicyRow policy, string subjectEntity, IReadOnlyCollection<Guid> subjectIds, CancellationToken ct)
    {
        if (subjectIds.Count == 0)
        {
            return;
        }

        await using var scope = _scopes.CreateAsyncScope();
        foreach (var subjectId in subjectIds)
        {
            try
            {
                var rollup = scope.ServiceProvider.GetRequiredService<FinanceRollupService>();
                _ = subjectEntity == FinanceBaseValues.MatterEntity
                    ? await rollup.RecalculateMatterAsync(subjectId, ct).ConfigureAwait(false)
                    : await rollup.RecalculateProjectAsync(subjectId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex,
                    "Policy {PolicyCode}: a Signal was raised on {SubjectEntity} {SubjectId}, but its stored finance roll-up could not be " +
                    "recalculated ({ExceptionType}); the Signal stands and the form keeps its previous figures until the next recalculation.",
                    policy.Code, subjectEntity, subjectId, ex.GetType().Name);
            }
        }
    }

    /// <summary>Task 153: how long after its close a Do-lane ConditionCleared Signal whose record could not be written or linked is still
    /// retried by a later pass. Past it the closure stays unrecorded (it was logged and metered on every failed attempt).</summary>
    internal static readonly TimeSpan ConditionClearedRecordRetryWindow = TimeSpan.FromDays(7);

    /// <summary>Task 153 (adversarial pass 1 F1): the cache entry that marks a closure whose record can never be written or linked (a counted
    /// skip), so a later pass does not attempt it again. Kept a day past <see cref="ConditionClearedRecordRetryWindow"/>.</summary>
    internal static string ClosureRecordSkippedCacheKey(Guid signalId, int episode) =>
        $"sprk:ontology:evaluator:cleared-dr-skipped:{signalId.ToString("D", CultureInfo.InvariantCulture)}:{episode.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Task 153 (adversarial pass 1 F2): how many linked Decision Records one read asks for (an <c>in</c> list).</summary>
    private const int LinkedRecordReadChunk = 100;

    /// <summary>
    /// Task 153 (D-145b, D-139): one Routine Decision Record per Do-lane Signal closed as ConditionCleared, written AFTER the close and never
    /// instead of it. Adversarial pass 1: a transient failure leaves the Signal closed, is logged and metered (<c>ontology.writer.failures</c>,
    /// which pages) and is retried by a later pass through the record's idempotent key, but it does NOT fail the run (F1b): the closes, raises
    /// and redactions all landed. A closure whose record can never be written (the subject no longer exists, cannot be filed or is not a
    /// filing table; the core type names no core table; the Signal names a record other than the one it named when it was closed) is a
    /// counted SKIP on <c>ontology.writer.skips</c>, marked so no later pass attempts it again (F1a).
    /// </summary>
    /// <remarks>
    /// <para><b>Which closures.</b> (1) Every Signal this pass closed whose subject is not a hit: the condition cleared. A re-file's close (its
    /// subject still a hit, a new episode opens under the new core) is not a satisfied item and gets no record. (2) Retries: a Signal of this
    /// policy that is Resolved as ConditionCleared, was closed within <see cref="ConditionClearedRecordRetryWindow"/>, is the latest episode
    /// of its subject, whose subject is neither a hit nor in <paramref name="notJudged"/> this pass, that is not marked skipped, and that links either no record or
    /// (F2) a record that existed before the close and is not this closure's own (a D-128 reminder or inquiry: one read per policy per
    /// pass tells them apart). A Signal linked to its own closure record is never touched again (D-61: a re-run writes nothing).</para>
    /// <para><b>Per Signal.</b> The core record's table (once per type per pass), D-134's assignee for a no-core To Do, the writer's entry
    /// point (lookup, attribution read, filing, owner, create), then the link (<see cref="SignalWriter.LinkConditionClearedRecordAsync"/>),
    /// which replaces exactly the record the Signal named when it was closed.</para>
    /// </remarks>
    private async Task RecordConditionClearedAsync(
        PolicyRow policy, IReadOnlyList<SignalHit> hits, IReadOnlySet<(string, Guid)> notJudged, IReadOnlyList<ExistingSignal> existing,
        IReadOnlyDictionary<Guid, DateTime> closedNow, DateTimeOffset now, RunCounts counts, CancellationToken ct)
    {
        var hitSubjects = hits.Select(h => (h.SubjectEntity, h.SubjectId)).ToHashSet();
        var latestEpisode = existing
            .GroupBy(s => (s.SubjectEntity, s.SubjectId))
            .ToDictionary(g => g.Key, g => g.Max(s => s.Episode));
        var retryFrom = now.UtcDateTime - ConditionClearedRecordRetryWindow;

        // The record each candidate's link may replace: the one its Signal named when it was closed (F2).
        var candidates = new List<(ExistingSignal Signal, DateTime ClosedOn, Guid? PriorRecordId)>();
        var unlinkedRetries = new List<ExistingSignal>();
        var linkedRetries = new List<ExistingSignal>();
        foreach (var signal in existing)
        {
            var subject = (signal.SubjectEntity, signal.SubjectId);
            if (hitSubjects.Contains(subject) || notJudged.Contains(subject))
            {
                // Adversarial pass 2: a closure from an EARLIER pass that is still unlinked, inside the retry window and still its subject's
                // latest episode, whose subject is a hit again: it leaves the retry set now (a new episode follows), so a record that was not
                // written or linked is abandoned. Said once, on the pass the subject is a hit again (the next pass sees the new episode). A
                // re-file's close is never this: its subject was a hit on the pass that closed it, so it is in closedNow, never here.
                if (hitSubjects.Contains(subject)
                    && !closedNow.ContainsKey(signal.Id)
                    && IsUnlinkedConditionClearedClosureInWindow(signal, retryFrom)
                    && latestEpisode[subject] == signal.Episode)
                {
                    _logger.LogWarning(DecisionRecordEvents.ConditionClearedSkipped,
                        "Policy {PolicyCode}: Signal {SignalId} (episode {Episode}) was closed as ConditionCleared but links no Decision Record, and its " +
                        "subject is a hit again; its closure is no longer retried, so any record not yet written or linked is abandoned.",
                        policy.Code, signal.Id, signal.Episode);
                }

                continue; // still a hit (a re-file), or not judged: the condition is not known to have cleared
            }

            if (closedNow.TryGetValue(signal.Id, out var closedOn))
            {
                candidates.Add((signal, closedOn, signal.DecisionRecordId)); // as read before this pass closed it
            }
            else if (IsConditionClearedClosureInWindow(signal, retryFrom)
                     && latestEpisode[subject] == signal.Episode)
            {
                (signal.DecisionRecordId is null ? unlinkedRetries : linkedRetries).Add(signal);
            }
        }

        int recorded = 0, failed = 0, skipped = 0;
        var retries = unlinkedRetries.Select(s => (Signal: s, PriorRecordId: (Guid?)null)).ToList();
        if (linkedRetries.Count > 0)
        {
            try
            {
                var (replacing, skippedForeign) = await RetriesReplacingAPriorLinkAsync(linkedRetries, ct).ConfigureAwait(false);
                retries.AddRange(replacing);
                skipped += skippedForeign;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Transient: which of these closures are already recorded is unknown, so none is touched; the next pass reads them again.
                failed++;
                _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                    "Policy {PolicyCode}: the Decision Records of {Count} closed Signal(s) could not be read ({ExceptionType}); their closures are not retried this pass.",
                    policy.Code, linkedRetries.Count, ex.GetType().Name);
                OntologyWriterTelemetry.RecordFailure(SignalWriter.IsDataverseAccessDenied(ex)
                    ? OntologyWriterFailureReason.DataverseAccessDenied
                    : OntologyWriterFailureReason.WriteFailed);
            }
        }

        foreach (var (signal, prior) in retries)
        {
            if (!await IsClosureRecordSkippedAsync(signal, ct).ConfigureAwait(false))
            {
                candidates.Add((signal, DateTime.SpecifyKind(signal.ResolvedOn!.Value, DateTimeKind.Utc), prior));
            }
        }

        // Task 233 (D-232, #3275): each record's privilege flag, derived from its Signal's subject and stored evidence communications through
        // the one shared rule (WorkItemPrivilege, D-212), read app-only in ONE batched read per policy pass, failing closed.
        var privilegeFlagged = await ClosurePrivilegeFlagsAsync(policy, candidates.Select(c => c.Signal).ToList(), ct).ConfigureAwait(false);

        var coreTables = new Dictionary<Guid, string?>();
        foreach (var (signal, closedOn, prior) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                DecisionRecordCore? core = null;
                if (signal.CoreTypeRefId is { } typeRef && signal.CoreRecordId is { } coreId)
                {
                    if (!coreTables.TryGetValue(typeRef, out var table))
                    {
                        table = await CoreTableOfAsync(typeRef, ct).ConfigureAwait(false);
                        coreTables[typeRef] = table;
                    }

                    if (table is null || !CoreAncestorResolver.CoreRecordEntities.Contains(table, StringComparer.Ordinal))
                    {
                        // D-34: the record copies its Signal's core; a core type that names no core table cannot be copied. Never written
                        // without it (that would file the closure as a no-core item's). Permanent: a counted skip (F1).
                        skipped++;
                        _logger.LogWarning(DecisionRecordEvents.ConditionClearedSkipped,
                            "Policy {PolicyCode}: the closure of Signal {SignalId} cannot be recorded (reason={Reason}): its core record type names no core table. The Signal stays closed; it is not retried.",
                            policy.Code, signal.Id, OntologyWriterFailureReason.ClosureRecordSkippedCoreTypeNotCataloged);
                        OntologyWriterTelemetry.RecordSkip(OntologyWriterFailureReason.ClosureRecordSkippedCoreTypeNotCataloged);
                        await MarkClosureRecordSkippedAsync(signal, ct).ConfigureAwait(false);
                        continue;
                    }

                    core = new DecisionRecordCore(table, coreId, typeRef);
                }

                var assignee = core is null && string.Equals(signal.SubjectEntity, PersonalToDoAssignee.Table, StringComparison.Ordinal)
                    ? await _writer.PersonalToDoAssigneeAsync(signal.SubjectId, ct).ConfigureAwait(false)
                    : null;
                var result = await _records.WriteConditionClearedAsync(new ConditionClearedRecordRequest(
                    signal.Id, signal.Episode, policy.Code, signal.PolicyVersionId ?? Guid.Empty,
                    new DecisionRecordRef(signal.SubjectEntity, signal.SubjectId), core, closedOn,
                    signal.LineageRow?.GetAttributeValue<DateTime?>("createdon"),
                    AssigneeSystemUserId: assignee,
                    PrivilegeFlagged: privilegeFlagged is null || privilegeFlagged.Contains(signal.Id)), ct).ConfigureAwait(false);
                if (!result.AlreadyRecorded) recorded++;

                switch (await _writer.LinkConditionClearedRecordAsync(
                            signal.Id, result.RecordId, prior, result.ConfirmedByUserId, policy.Code, ct).ConfigureAwait(false))
                {
                    case SignalRecordLinkOutcome.ChangedSinceRead:
                        counts.ChangedSinceRead++;
                        break;
                    case SignalRecordLinkOutcome.Linked:
                        counts.ClosureRecordsLinked++;
                        break;
                    case SignalRecordLinkOutcome.ForeignLink:
                        skipped++; // logged at Warning and metered by SignalWriter
                        await MarkClosureRecordSkippedAsync(signal, ct).ConfigureAwait(false);
                        break;
                    case SignalRecordLinkOutcome.NotApplicable when !result.AlreadyRecorded:
                        // Adversarial pass 2 K1: a person's decision re-closed the Signal (with its own record) after this pass closed it and
                        // before the record just written could be linked. The human decision wins; the record stays unlinked. A counted skip,
                        // never retried (the Signal is no longer a condition-cleared closure).
                        skipped++;
                        _logger.LogWarning(DecisionRecordEvents.ConditionClearedSkipped,
                            "Policy {PolicyCode}: Decision Record {RecordId} of the closure of Signal {SignalId} was written but not linked (reason={Reason}): " +
                            "a person's decision re-closed the Signal first. The record stays unlinked.",
                            policy.Code, result.RecordId, signal.Id, OntologyWriterFailureReason.ClosureRecordSkippedSignalReclosed);
                        OntologyWriterTelemetry.RecordSkip(OntologyWriterFailureReason.ClosureRecordSkippedSignalReclosed);
                        break;
                }
            }
            catch (DecisionRecordRefusedException ex) when (DecisionRecordWriter.ConditionClearedSkipTag(ex.Reason) is not null)
            {
                // F1: the record can never be written (logged at Warning and metered as a skip by the writer). Not a failure, not retried.
                skipped++;
                await MarkClosureRecordSkippedAsync(signal, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // The Signal stays closed and a later pass retries. The writer (a DecisionRecordRefusedException) and SignalWriter (its
                // escalation) have already logged and metered their own failures; anything else (the job's own core-type read, the assignee
                // read, an access denial included: K4) is logged and metered here, once.
                failed++;
                if (ex is not DecisionRecordRefusedException and not SignalWriterEscalationException)
                {
                    var reason = SignalWriter.IsDataverseAccessDenied(ex)
                        ? OntologyWriterFailureReason.DataverseAccessDenied
                        : OntologyWriterFailureReason.WriteFailed;
                    _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                        "Policy {PolicyCode}: the closure of Signal {SignalId} could not be recorded ({ExceptionType}, reason={Reason}); the Signal stays closed and the next pass retries.",
                        policy.Code, signal.Id, ex.GetType().Name, reason);
                    OntologyWriterTelemetry.RecordFailure(reason);
                }
            }
        }

        if (candidates.Count == 0 && failed == 0 && skipped == 0) return;

        counts.ClosureRecorded += recorded;
        counts.ClosureRecordFailures += failed;
        counts.ClosureRecordSkips += skipped;
        _logger.LogInformation(
            "Policy {PolicyCode}: {Recorded} condition-cleared closure(s) recorded, {Skipped} skipped (cannot be recorded), {Failed} not recorded this pass (of {Candidates}).",
            policy.Code, recorded, skipped, failed, candidates.Count);
    }

    /// <summary>
    /// Ontology task 233 (D-232, #3275, DI-177): which of these closures' Decision Records are privilege-flagged. The rule the commit route
    /// uses (D-212, task 225): a closed Signal's subject, when it is a communication, and every communication its stored
    /// <c>sprk_evidencerefs</c> names (<see cref="WorkItemPrivilege.SourcesOf"/>), judged by
    /// <see cref="WorkItemPrivilege.FlaggedAppOnlyAsync{TKey}"/> with the job's application identity (the nightly has no caller). Never
    /// <c>sprk_signal.sprk_privilegeflagged</c> (DI-64: nothing writes it). One batched read per policy pass (none when no closure names a
    /// communication). Fails closed: a Signal whose evidence was not read is undetermined, and a fault returns null (every record flagged).
    /// Record accuracy only (ADR-015): nothing branches on it, and the closure is never held back by it. Read app-only, the flag reflects the
    /// application's view of every evidence communication: false tells a reader of the record that its communications are not classified
    /// privileged. The communication ids are already in the Signal's stored evidence refs.
    /// </summary>
    private async Task<IReadOnlySet<Guid>?> ClosurePrivilegeFlagsAsync(PolicyRow policy, IReadOnlyList<ExistingSignal> signals, CancellationToken ct)
    {
        if (signals.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var sources = signals
            .DistinctBy(s => s.Id)
            .ToDictionary(s => s.Id, s => s.LineageRow is { } row
                ? WorkItemPrivilege.SourcesOf(s.SubjectEntity, s.SubjectId, row.GetAttributeValue<string>(SignalSuppressionService.EvidenceColumn))
                : WorkItemPrivilegeSources.Unknown);
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var privilege = scope.ServiceProvider.GetRequiredService<WorkItemPrivilege>();
            return await privilege.FlaggedAppOnlyAsync(_entities, sources, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // FlaggedAppOnlyAsync answers its own read faults; this is the defensive net (fail closed, D-212).
            _logger.LogWarning(
                "Policy {PolicyCode}: the privilege flag of {Count} condition-cleared closure record(s) could not be derived ({ExceptionType}); each is flagged.",
                policy.Code, signals.Count, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// Task 153 (adversarial pass 1 F2): of the closed Signals that link a Decision Record, those whose link is NOT their own closure record
    /// and that record existed before the close (a D-128 reminder or inquiry the item carried while it was open): their closure still needs
    /// its record, and the link replaces exactly that record. One read per <see cref="LinkedRecordReadChunk"/> linked records. Adversarial pass
    /// 2: the read returns only records the writer created (<see cref="WriterCreatedRecord"/>, task 223), and a record is replaced only when it took nothing but actions
    /// that leave the item open (<see cref="DecisionRecordWriter.IsNonResolvingReviewRecord"/>). A record that is this closure's own is left alone; one that was created
    /// after the close, was created by a person, is any other decision, or cannot be found is left alone, logged at Warning and metered
    /// (<see cref="OntologyWriterFailureReason.ClosureRecordSkippedUnrecognisedPriorLink"/>). A read fault (the writer's identity
    /// included) propagates (the caller does not guess).
    /// </summary>
    private async Task<(List<(ExistingSignal Signal, Guid? PriorRecordId)> Retries, int Skipped)> RetriesReplacingAPriorLinkAsync(
        IReadOnlyList<ExistingSignal> linked, CancellationToken ct)
    {
        var records = new Dictionary<Guid, Entity>();
        Guid? writerUserId = null;
        foreach (var chunk in linked.Select(s => s.DecisionRecordId!.Value).Distinct().Chunk(LinkedRecordReadChunk))
        {
            var query = new QueryExpression("sprk_decisionrecord")
            {
                ColumnSet = new ColumnSet("sprk_steps", "sprk_followons", "createdon"),
                NoLock = true,
            };
            query.Criteria.AddCondition("sprk_decisionrecordid", ConditionOperator.In, chunk.Cast<object>().ToArray());
            // Adversarial pass 2: only records the writer itself created. A record a person created is never a link this job replaces.
            // Task 223 (DI-144): the one rule, WriterCreatedRecord (createdby the writer AND createdonbehalfby empty).
            writerUserId ??= await _records.WriterUserIdAsync(ct).ConfigureAwait(false);
            WriterCreatedRecord.AddConditions(query.Criteria, writerUserId.Value);
            var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in rows?.Entities ?? Enumerable.Empty<Entity>())
            {
                records[row.Id] = row;
            }
        }

        var retries = new List<(ExistingSignal, Guid?)>();
        var skipped = 0;
        foreach (var signal in linked)
        {
            var prior = signal.DecisionRecordId!.Value;
            // The writer's own record for this closure: already recorded, nothing to retry (not a drop worth reporting).
            if (records.TryGetValue(prior, out var record)
                && DecisionRecordWriter.IsConditionClearedRecordFor(record.GetAttributeValue<string>("sprk_steps"), signal.Id, signal.Episode))
            {
                continue;
            }

            // Adversarial pass 2: and only a D-128 link: a record that took only actions leaving the item open (a reminder or an inquiry), or only
            // created Next steps (uac-r2 re-check K2: the same rule as the commit's InquirySent). Any other prior link (a person's own decision, a
            // record a person re-linked, a record not found among the writer's own) is foreign, whatever the skip marker says.
            if (record is not null
                && DecisionRecordWriter.IsNonResolvingReviewRecord(record.GetAttributeValue<string>("sprk_steps"), record.GetAttributeValue<string>("sprk_followons"))
                && record.GetAttributeValue<DateTime?>("createdon") is { } created
                && DateTime.SpecifyKind(created, DateTimeKind.Utc) < DateTime.SpecifyKind(signal.ResolvedOn!.Value, DateTimeKind.Utc))
            {
                retries.Add((signal, prior));
                continue;
            }

            // uac-r2 re-check K2: never silent. This closure's record is not retried; say so, and count it. uac-r2 re-check 2 (K): said once, like the
            // other permanent skips: the closure-skip marker is checked first (a later pass stays quiet while it holds), and set before the warning.
            if (await IsClosureRecordSkippedAsync(signal, ct).ConfigureAwait(false))
            {
                continue;
            }

            await MarkClosureRecordSkippedAsync(signal, ct).ConfigureAwait(false);
            skipped++;
            _logger.LogWarning(DecisionRecordEvents.ConditionClearedSkipped,
                "Signal {SignalId} (episode {Episode}) was closed as ConditionCleared and links Decision Record {RecordId}, which is not one of the " +
                "writer's own records that left the item open (reason={Reason}); its closure's record is not retried.",
                signal.Id, signal.Episode, prior, OntologyWriterFailureReason.ClosureRecordSkippedUnrecognisedPriorLink);
            OntologyWriterTelemetry.RecordSkip(OntologyWriterFailureReason.ClosureRecordSkippedUnrecognisedPriorLink);
        }

        return (retries, skipped);
    }

    /// <summary>Adversarial pass 2: a Signal closed as ConditionCleared within the retry window that links no Decision Record.</summary>
    private static bool IsUnlinkedConditionClearedClosureInWindow(ExistingSignal signal, DateTime retryFrom) =>
        signal.DecisionRecordId is null && IsConditionClearedClosureInWindow(signal, retryFrom);

    /// <summary>A Signal closed as ConditionCleared within the retry window, whatever it links.</summary>
    private static bool IsConditionClearedClosureInWindow(ExistingSignal signal, DateTime retryFrom) =>
        signal.IsResolved
        && signal.Resolution == SignalWriter.ResolutionConditionCleared
        && signal.ResolvedOn is { } resolvedOn
        && DateTime.SpecifyKind(resolvedOn, DateTimeKind.Utc) >= retryFrom;

    /// <summary>Task 153: the table a core record type names (<c>sprk_recordtype_ref.sprk_recordlogicalname</c>), or null when the type row
    /// names none or no longer exists (F1: a permanent condition, not a fault). Any other fault propagates.</summary>
    private async Task<string?> CoreTableOfAsync(Guid typeRef, CancellationToken ct)
    {
        try
        {
            var row = await _entities.RetrieveAsync("sprk_recordtype_ref", typeRef, new[] { "sprk_recordlogicalname" }, ct).ConfigureAwait(false);
            return row.GetAttributeValue<string>("sprk_recordlogicalname")?.Trim().ToLowerInvariant();
        }
        catch (Exception ex) when (ex is not OperationCanceledException && IsRecordNotFound(ex))
        {
            return null;
        }
    }

    /// <summary>A read that failed because the row does not exist (Dataverse <c>0x80040217</c> anywhere in the chain).</summary>
    private static bool IsRecordNotFound(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.IsRecordNotFound(e)) return true;
        }

        return false;
    }

    /// <summary>Task 153 (F1): whether an earlier pass marked this closure a permanent skip. A cache fault reads as "not marked": the closure
    /// is attempted again and, if it is still permanent, skipped and metered again (never a failure).</summary>
    private async Task<bool> IsClosureRecordSkippedAsync(ExistingSignal signal, CancellationToken ct)
    {
        try
        {
            return await _cache.GetStringAsync(ClosureRecordSkippedCacheKey(signal.Id, signal.Episode), ct).ConfigureAwait(false) is not null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Signal {SignalId}: whether its closure was marked skipped could not be read ({ExceptionType}); it is attempted again.",
                signal.Id, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Task 153 (F1): marks a closure a permanent skip so later passes do not attempt it again. A cache fault is logged, never thrown.</summary>
    private async Task MarkClosureRecordSkippedAsync(ExistingSignal signal, CancellationToken ct)
    {
        try
        {
            await _cache.SetStringAsync(ClosureRecordSkippedCacheKey(signal.Id, signal.Episode),
                _timeProvider.GetUtcNow().ToString("o", CultureInfo.InvariantCulture),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ConditionClearedRecordRetryWindow + TimeSpan.FromDays(1) },
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Signal {SignalId}: its closure could not be marked skipped ({ExceptionType}); a later pass may skip it again.",
                signal.Id, ex.GetType().Name);
        }
    }

    /// <summary>One write. A failure is counted as refused and logged at Error with the job's EventId; it is metered here only
    /// when neither the writer nor its client has already metered it.</summary>
    private async Task GuardAsync(
        PolicyRow policy, string action, Guid subjectId, RunCounts counts, bool writerLogged, Func<Task> write)
    {
        try
        {
            await write().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            counts.Refused++;
            if (SignalWriter.IsDeterministicPrivilegeRefusal(ex))
            {
                // K1 (task 143 follow-up): a privilege refusal (0x80040299 / 0x80040220) is deterministic: the same write is refused
                // the same way on a redelivery, so it is counted apart from the refusals a retry can change (SubjectEvaluationResult
                // does not retry on it). The writer already logged it at Error with the exception (and, for a create or re-own, the
                // owner team) and metered it as dataverse_access_denied, so this is a Warning without a second Error or a second metric.
                // A writer escalation that merely WRAPS a denial (a read-back or resolver fault) is not this case and stays retryable.
                // The nightly run still counts it Refused: the misconfigured team stays a failed heartbeat until its role is fixed.
                counts.AccessDenied++;
                _logger.LogWarning(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "Signal {Action} refused for policy {PolicyCode}, subject {SubjectId} (reason={Reason}); nothing was changed for it. " +
                    "A retry cannot fix a missing privilege.",
                    action, policy.Code, subjectId, OntologyWriterFailureReason.DataverseAccessDenied);
                return;
            }

            _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                "Signal {Action} failed for policy {PolicyCode}, subject {SubjectId} ({ExceptionType}); nothing was changed for it.",
                action, policy.Code, subjectId, ex.GetType().Name);
            if (!writerLogged && !SignalWriter.IsMeteredByWriter(ex))
            {
                OntologyWriterTelemetry.RecordFailure(OntologyWriterFailureReason.WriteFailed);
            }
        }
    }

    private static SignalWriteRequest BuildRequest(PolicyRow policy, SignalEvaluationPolicy spec, SignalHit hit, int episode) =>
        new(
            PolicyId: policy.Id,
            PolicyCode: policy.Code,
            PolicyVersionId: spec.PolicyVersionId,
            SubjectEntityLogicalName: hit.SubjectEntity,
            SubjectId: hit.SubjectId,
            SubjectDisplayName: hit.DisplayName,
            ShortHeadline: policy.Headline,
            Lane: spec.Lane,
            Severity: policy.Severity,
            MessageTemplate: spec.MessageTemplate ?? string.Empty,
            FactValues: hit.FactValues,
            EvidenceRefs: hit.Evidence)
        {
            Episode = episode,
            SubjectRecordNumber = hit.RecordNumber,
        };

    private TimeSpan Finish(JobRunContext context, RunCounts counts, long started, bool success)
    {
        var duration = _timeProvider.GetElapsedTime(started);
        var now = _timeProvider.GetUtcNow();
        OntologyWriterTelemetry.RecordEvaluatorRun(success, now, counts.ByAction(), counts.Unevaluable);
        // THE HEARTBEAT (ADR-036 A1 rule 5) and the run-level last-evaluated (D-61): every attempt.
        _logger.Log(success ? LogLevel.Information : LogLevel.Warning, OntologyWriterEvents.EvaluatorHeartbeat,
            "[SIGNAL-EVALUATOR] heartbeat outcome={Outcome} lastEvaluated={LastEvaluated:o} policies={Policies} hits={Hits} " +
            "written={Written} reraised={Reraised} updated={Updated} closed={Closed} supersededClosed={SupersededClosed} policyRetiredClosed={PolicyRetiredClosed} reassigned={Reassigned} refused={Refused} " +
            "unchanged={Unchanged} suppressed={Suppressed} quietWindow={QuietWindow} dateUnchanged={DateUnchanged} awaitingEvidence={AwaitingEvidence} noDatedEvidence={NoDatedEvidence} clearedMarked={ClearedMarked} missingInputs={MissingInputs} " +
            "invalidPolicies={InvalidPolicies} policyFailures={PolicyFailures} unevaluable={Unevaluable} attempt={Attempt} durationMs={DurationMs} " +
            "trigger={Trigger} runId={RunId} correlationId={CorrelationId}",
            success ? "succeeded" : "failed", now, counts.PoliciesEvaluated, counts.Hits, counts.Written, counts.Reraised,
            counts.Updated, counts.Closed, counts.SupersededClosed, counts.RetiredClosed, counts.Reassigned, counts.Refused, counts.Unchanged, counts.Suppressed,
            counts.QuietWindow, counts.DateUnchanged, counts.AwaitingEvidence, counts.NoDatedEvidence, counts.ClearedMarked, counts.MissingInputs, counts.InvalidPolicies, counts.PolicyFailures, counts.Unevaluable, context.Attempt,
            (long)duration.TotalMilliseconds, context.Trigger, context.RunId, context.CorrelationId);
        return duration;
    }

    private async Task RecordLastSuccessAsync(CancellationToken ct)
    {
        try
        {
            await _cache.SetStringAsync(LastSuccessCacheKey,
                _timeProvider.GetUtcNow().ToString("o", CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The run itself succeeded; the health check will report it stale, which is the visible symptom.
            _logger.LogWarning(ex, "Signal re-evaluation succeeded but its last-success time could not be stored.");
        }
    }

    /// <summary>Data-onboarding task 041: a refused run turns the health check Unhealthy at once; the next full run that is not refused clears it
    /// (<see cref="ClearRefusalAsync"/>).</summary>
    private async Task RecordRefusalAsync(string reason, CancellationToken ct)
    {
        try
        {
            await _cache.SetStringAsync(RefusedCacheKey, reason, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "A refused Signal re-evaluation could not be stored for the health check, which reports it stale instead.");
        }
    }

    /// <summary>Data-onboarding task 041: at the end of a full run whose reads were proven, succeeded or failed: whatever is wrong now, it is not
    /// the refusal.</summary>
    private async Task ClearRefusalAsync(CancellationToken ct)
    {
        try
        {
            await _cache.RemoveAsync(RefusedCacheKey, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "An earlier refusal of the Signal re-evaluation could not be cleared; the health check reports it until the next run.");
        }
    }

    /// <summary>
    /// The Console's on-demand check (<see cref="WorklistRefresh"/>) waits for this: the finish of every full run, any trigger, in the
    /// distributed cache, because the run history store is per instance and the poll may land on another one. Written last (after the
    /// last success), so a poll that sees it also sees the new last-evaluated time. A failed attempt that throws is recorded too, with
    /// <paramref name="retrying"/> true when the host will retry it (the check then still reads running, not failed; the retry's finish
    /// overwrites it); a store fault only leaves the check waiting until its window ends.
    /// </summary>
    private async Task RecordLastRunAsync(bool success, bool retrying, CancellationToken ct)
    {
        try
        {
            await WorklistRefresh.WriteLastRunAsync(_cache, new WorklistRefresh.LastRun(_timeProvider.GetUtcNow(), success, retrying), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Signal re-evaluation finished (success={Success}) but its finish could not be stored for the Worklist refresh.", success);
        }
    }

    /// <summary>
    /// spaarke-intake-pipeline-r1 (owner, 2026-12-11), the cheap fix for the limit "a Signal the nightly pass creates before the trigger runs
    /// carries no lines": when the trigger's subject already has an OPEN Signal of the policy whose stored evidence is EMPTY, the hit's lines
    /// (witnesses and the trigger's context lines, after the same secure-family rule a create applies) are written once, through
    /// <see cref="SignalWriter.FillEmptyEvidenceAsync"/>, conditional on the version read. Never overwrites a stored line: any non-empty
    /// (or unreadable) stored evidence is left exactly as it is. A Signal changed since the read (a lost version race) is read again, the
    /// subject's episodes only, and the fill is tried again on the new version, at most <see cref="EvidenceFillAttempts"/> times in all
    /// (GitHub #4156: otherwise that Work Item keeps "No evidence was recorded" for good, since nothing else ever fills it). Each retry
    /// re-applies every rule above to what it reads: a Signal that is no longer open, or whose evidence is no longer empty, is left alone.
    /// A race still lost after the last attempt is counted and left; a write failure, or a failed re-read, is logged and metered, warned
    /// here and never escapes or counts toward a retry of the trigger.
    /// </summary>
    private async Task FillEmptyEvidenceAsync(
        PolicyRow policy, SubjectScope subject, IReadOnlyList<SignalHit> hits, IReadOnlyList<ExistingSignal> existing, RunCounts counts, CancellationToken ct)
    {
        var hit = hits.FirstOrDefault(h => string.Equals(h.SubjectEntity, subject.Entity, StringComparison.Ordinal) && h.SubjectId == subject.Id);
        if (hit is null || hit.Evidence.Count == 0) return;

        var open = FillableSignal(policy, subject, existing);
        if (open is null) return;

        var written = await _suppression.EvidenceWithinPartitionAsync(policy.Code, [hit], ct).ConfigureAwait(false);
        var lines = written.TryGetValue((hit.SubjectEntity, hit.SubjectId), out var filtered) ? filtered : hit.Evidence;
        if (lines.Count == 0) return;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (await _writer.FillEmptyEvidenceAsync(open.Id, open.RowVersion, lines, policy.Code, ct).ConfigureAwait(false)) return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Best effort: the fill only adds evidence lines to a Signal that already exists, so a failure must never fail the trigger or
                // redeliver it (the Signal is raised either way). The writer has already logged the failure and metered it (SignalEvidenceFillFailed
                // or DataverseAccessDenied); this warning names no content.
                _logger.LogWarning(
                    "Policy {PolicyCode}: the evidence fill of Signal {SignalId} failed ({ExceptionType}); the Signal is unchanged and the trigger is not retried for it.",
                    policy.Code, open.Id, ex.GetType().Name);
                return;
            }

            // A lost version race (GitHub #4156): read the subject's episodes again and try once more on what is there now.
            if (attempt >= EvidenceFillAttempts)
            {
                counts.ChangedSinceRead++;
                _logger.LogWarning(
                    "Policy {PolicyCode}: Signal {SignalId} kept changing while its empty evidence was filled ({Attempts} attempts); it is left for the next trigger.",
                    policy.Code, open.Id, attempt);
                return;
            }

            IReadOnlyList<ExistingSignal> reread;
            try
            {
                reread = await ReadPolicySignalsAsync(policy.Code, counts, ct, subject, forRedactionSweep: true).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                counts.ChangedSinceRead++;
                _logger.LogWarning(
                    "Policy {PolicyCode}: Signal {SignalId} changed since it was read, and reading it again failed ({ExceptionType}); its evidence is not filled this time.",
                    policy.Code, open.Id, ex.GetType().Name);
                return;
            }

            open = FillableSignal(policy, subject, reread);
            if (open is null) return;
        }
    }

    /// <summary>GitHub #4156: how many times in all the trigger tries to fill an open Signal's empty evidence when the Signal keeps
    /// changing between the read and the write (each retry reads the subject's episodes again).</summary>
    internal const int EvidenceFillAttempts = 3;

    /// <summary>The subject's newest OPEN Signal when its stored evidence was read and is empty and its version was read; otherwise null
    /// (a Signal with any stored line, or unreadable evidence, is never filled).</summary>
    private ExistingSignal? FillableSignal(PolicyRow policy, SubjectScope subject, IReadOnlyList<ExistingSignal> signals)
    {
        var open = signals
            .Where(s => s.IsOpen && string.Equals(s.SubjectEntity, subject.Entity, StringComparison.Ordinal) && s.SubjectId == subject.Id)
            .OrderByDescending(s => s.Episode)
            .FirstOrDefault();
        // A Signal whose stored evidence was not read, or is anything but an empty list, is left alone.
        if (open?.LineageRow is not { } row || !IsEmptyStoredEvidence(row.GetAttributeValue<string>(SignalSuppressionService.EvidenceColumn))) return null;

        if (string.IsNullOrWhiteSpace(open.RowVersion))
        {
            _logger.LogWarning(
                "Policy {PolicyCode}: Signal {SignalId} has empty stored evidence but no version was read, so it cannot be filled conditionally.",
                policy.Code, open.Id);
            return null;
        }

        return open;
    }

    /// <summary>True for a stored evidence value that is nothing (blank) or an empty JSON list; any other value (lines, or something that
    /// is not a list) is not empty and is never replaced.</summary>
    private static bool IsEmptyStoredEvidence(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return true;
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(stored) is System.Text.Json.Nodes.JsonArray { Count: 0 };
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>Whether the trigger's context lines belong to <paramref name="policy"/>: only the policy the raiser named (a subject can hold
    /// several Decide-lane policies at once, and another policy's Signal must not read another raiser's lines). No code: none.</summary>
    internal static bool IsContextPolicy(PolicyRow policy, string? contextPolicyCode) =>
        !string.IsNullOrWhiteSpace(contextPolicyCode)
        && string.Equals(policy.Code, contextPolicyCode.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The trigger's context lines appended to <paramref name="subject"/>'s hits (a line whose ref the hit already carries is
    /// not added again). Each is a context line: its clause is cleared, so it can never read as a tested witness.</summary>
    internal static IReadOnlyList<SignalHit> WithContextEvidence(
        IReadOnlyList<SignalHit> hits, SubjectScope subject, IReadOnlyList<SignalEvidenceRef> context) =>
        hits.Select(h =>
        {
            if (!string.Equals(h.SubjectEntity, subject.Entity, StringComparison.Ordinal) || h.SubjectId != subject.Id) return h;
            var refs = new HashSet<string>(h.Evidence.Select(e => e.Ref), StringComparer.OrdinalIgnoreCase);
            var added = context.Where(c => refs.Add(c.Ref)).Select(c => c with { Clause = null }).ToList();
            return added.Count == 0 ? h : h with { Evidence = [.. h.Evidence, .. added] };
        }).ToList();

    // ── Event triggers (task 032) ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>The one subject an event trigger evaluates (task 032).</summary>
    internal readonly record struct SubjectScope(string Entity, Guid Id);

    /// <summary>
    /// Task 032 (D-12, D-48): the event-triggered pass. Evaluates every enabled <b>Decide-lane</b> policy about
    /// <paramref name="subjectEntity"/> for the ONE subject, through <see cref="EvaluatePolicyAsync"/> - the SAME evaluation,
    /// episode planner and writer path as the nightly pass (a second path is how the two come to disagree). Do-lane policies
    /// are not evaluated here (nightly only, cadence from <c>sprk_lane</c>) unless <paramref name="includeDoLane"/> (task 228). A policy limited to a matter (task 102b) is evaluated only
    /// when the trigger's subject is that matter (otherwise it is not applicable); a tenant-scoped or mis-scoped policy is skipped with
    /// the nightly Warning and does not fail the trigger. A Signal already Resolved is never closed again (FR-16), so a
    /// revision recorded through a decision leaves its Acted Signal Acted.
    /// <para>Task 228 (#1991): <paramref name="includeDoLane"/> also evaluates the Do-lane policies about the subject (the inquiry
    /// disposition trigger, whose subject is the To Do it just completed), through the same path: a Do-lane Signal closed as
    /// ConditionCleared gets D-145b's one Routine closure record, exactly as on the nightly run.</para>
    /// <para>spaarke-intake-pipeline-r1 (owner, 2026-12-11): <paramref name="contextEvidence"/>, the trigger's context lines
    /// (<see cref="SignalEvaluationTrigger.EnqueueWithContextAsync"/>), are added to the subject's hit of the ONE Decide-lane policy named by
    /// <paramref name="contextPolicyCode"/> (no other policy's hit gets them) when it holds,
    /// as context lines (no clause): they are written on a Signal this pass CREATES (the writer writes evidence on create only), and never
    /// decide a hit, a re-raise (<see cref="SignalEpisodePlanner"/> reads clause lines only) or a close. Null or empty: exactly as before.</para>
    /// </summary>
    /// <exception cref="InvalidOperationException">The enabled policies could not be read; the caller must retry.</exception>
    /// <exception cref="SignalEvaluationRefusedException">The run's reads are not proven; nothing more was written.</exception>
    internal async Task<SubjectEvaluationResult> EvaluateSubjectAsync(
        string subjectEntity, Guid subjectId, CancellationToken ct, bool includeDoLane = false,
        IReadOnlyList<SignalEvidenceRef>? contextEvidence = null, string? contextPolicyCode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subjectEntity);
        if (subjectId == Guid.Empty) throw new ArgumentException("A subject id is required.", nameof(subjectId));

        var counts = new RunCounts();
        IReadOnlyList<PolicyRow> policies;
        try
        {
            var enabled = await ReadEnabledPoliciesAsync(ct).ConfigureAwait(false);
            policies = enabled.Policies;
            // #2982: a read cut short (logged at Error with the counts) is reported in the result's PolicyFailures; the policies read are evaluated.
            if (!enabled.IsComplete) counts.PolicyFailures++;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                "A signal trigger could not read the enabled policies for {SubjectEntity} {SubjectId}.", subjectEntity, subjectId);
            throw new InvalidOperationException("Signal trigger could not read the enabled policies.", ex);
        }

        var scope = new SubjectScope(subjectEntity, subjectId);
        var triggered = policies.Where(p => p.Lane == SignalWriter.LaneDecide || (includeDoLane && p.Lane == SignalWriter.LaneDo)).ToList();
        // No policy to evaluate is no run, so there is nothing to prove.
        if (triggered.Count > 0)
        {
            var run = await _evaluator.BeginRunAsync(ct).ConfigureAwait(false);
            await run.WriteAsync(async token =>
            {
                foreach (var policy in triggered)
                {
                    token.ThrowIfCancellationRequested();
                    await EvaluatePolicyAsync(policy, run, counts, token, scope,
                        policy.Lane == SignalWriter.LaneDecide && IsContextPolicy(policy, contextPolicyCode) ? contextEvidence : null).ConfigureAwait(false);
                }

                return true;
            }, ct).ConfigureAwait(false);
        }

        return new SubjectEvaluationResult(
            counts.PoliciesEvaluated, counts.Hits, counts.Written + counts.Reraised, counts.Updated, counts.Closed,
            counts.Refused, counts.PolicyFailures, counts.InvalidPolicies, counts.ScopedNotEvaluated, counts.AccessDenied);
    }

    /// <summary>The rule body's <c>subject</c> table, or null when the body cannot be read (the evaluator's gate then logs and
    /// meters it; this is only a cheap pre-filter, never the validation).</summary>
    private static string? RuleSubjectEntity(string? ruleBody)
    {
        try
        {
            using var doc = PredicateCompiler.ParseBounded(ruleBody);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("subject", out var subject)
                   && subject.ValueKind == JsonValueKind.String
                ? subject.GetString()
                : null;
        }
        catch (Exception ex) when (ex is JsonException or PredicateCompilationException)
        {
            return null;
        }
    }

    // ── Reads ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <param name="TenantScoped">A non-blank <c>sprk_tenant</c>: never evaluated (D-165, every environment is single-tenant).</param>
    /// <param name="MatterId">Task 102b: the policy's matter scope (<c>sprk_matter</c>), evaluated within that matter; null for all.</param>
    internal sealed record PolicyRow(
        Guid Id, string Code, int? Lane, int? Severity, string Headline, Guid? CurrentVersionId, bool TenantScoped,
        bool CountsTowardSuppression = true, Guid? MatterId = null);

    /// <summary>Every enabled, active policy (the same filter as <see cref="PolicyScopeResolver"/>: <c>sprk_enabled</c> and
    /// <c>statecode</c> Active, so a disabled or Retired policy is not evaluated at all), with its lane, severity and headline.
    /// Ontology policies only (ebilling-r1 task 070): <c>sprk_domain</c> empty or Ontology, in the query and again per row
    /// (<see cref="RuleDomains"/>), so a Billing policy is neither evaluated nor counted as invalid.</summary>
    /// <remarks>
    /// <b>Complete or reported (#2982).</b> Read by the shared id-cursor reader (<see cref="SignalClosureService.ReadPolicyPagesAsync"/>): one
    /// <c>RetrieveMultipleAsync</c> is one Dataverse page (5,000 rows), so the unpaged read evaluated only the first 5,000 enabled policies and
    /// reported success. A read that faults or runs past <paramref name="maxPages"/> pages comes back incomplete, with the policies read so far
    /// (logged at Error with the counts); the callers count a policy failure. The result is sorted by policy code in memory, ordinal and
    /// case-insensitive (<see cref="StringComparer.OrdinalIgnoreCase"/>; task 204), because the cursor reads in id order. That is not Dataverse's
    /// collation, so codes with punctuation can come out in a different order than before; nothing depends on the order.
    /// ebilling-r1 task 201 (ontology-r1 answer 2): the query is <see cref="FinanceSignalPolicies.ReadEnabledPoliciesAsync"/>, the one copy
    /// the finance alert read also uses; this job's logger logs it, as before.
    /// </remarks>
    /// <param name="pageSize">Policies per read; a test lowers it. Production uses <see cref="SignalClosureService.NotInForcePageSize"/> (5,000).</param>
    /// <param name="maxPages">Pages before the read is reported truncated; a test lowers it.</param>
    internal Task<EnabledPolicies> ReadEnabledPoliciesAsync(
        CancellationToken ct, int pageSize = SignalClosureService.NotInForcePageSize, int maxPages = SignalEvaluator.MaxPages) =>
        FinanceSignalPolicies.ReadEnabledPoliciesAsync(_entities, _logger, ct, pageSize, maxPages);

    /// <summary>The enabled policies read, and whether the read reached the end (false: a page faulted or the page bound was hit).</summary>
    internal sealed record EnabledPolicies(IReadOnlyList<PolicyRow> Policies, bool IsComplete);

    private static readonly string[] PolicyColumns =
    {
        "sprk_policycode", "sprk_lane", "sprk_severity", "sprk_shortname", "sprk_name", "sprk_currentversion", "sprk_tenant",
        "sprk_matter", "sprk_enabled", "statecode", "sprk_countstowardsuppression", RuleDomains.PolicyDomainColumn,
    };

    internal static PolicyRow ToPolicyRow(Entity row)
    {
        var code = row.GetAttributeValue<string>("sprk_policycode") ?? string.Empty;
        var headline = row.GetAttributeValue<string>("sprk_shortname") is { Length: > 0 } s ? s
            : row.GetAttributeValue<string>("sprk_name") is { Length: > 0 } n ? n : code;
        var version = row.GetAttributeValue<EntityReference>("sprk_currentversion");
        return new PolicyRow(
            row.Id,
            code,
            row.GetAttributeValue<OptionSetValue>("sprk_lane")?.Value,
            row.GetAttributeValue<OptionSetValue>("sprk_severity")?.Value,
            headline.Length > 200 ? headline[..200] : headline,
            version is { Id: var id } && id != Guid.Empty ? id : null,
            !string.IsNullOrWhiteSpace(row.GetAttributeValue<string>("sprk_tenant")),
            row.GetAttributeValue<bool?>("sprk_countstowardsuppression") ?? true,
            row.GetAttributeValue<EntityReference>("sprk_matter") is { Id: var m } && m != Guid.Empty ? m : null);
    }

    /// <summary>Every Signal of the policy, by the begins-with query D-13 names, keyed exactly by the parsed key. A key that
    /// does not parse is an Error and fails the run (its subject's episode cannot be known).</summary>
    /// <summary>
    /// Ontology task 145, review F1 (D-123; main session 2026-10-14, option A): every Signal of the policy read this pass, open AND
    /// resolved, loses the stored evidence detail that is no longer within its secure family
    /// (<see cref="SignalSuppressionService.StoredEvidenceToRedactAsync"/>), through <see cref="SignalWriter.RedactEvidenceAsync"/>,
    /// conditional on the version read. Monotonic (detail is removed, never added). A Signal changed since the read is counted
    /// <c>changedSinceRead</c> and retried next pass; when the families cannot be read nothing is written (a policy failure, retried
    /// next pass); a write failure is a refusal. Evidence is not a stamp, so task 144's report-only tables do not apply.
    /// </summary>
    private async Task RedactStoredEvidenceAsync(string policyCode, IReadOnlyList<ExistingSignal> signals, RunCounts counts, CancellationToken ct)
    {
        // Once per policy per run: the sweeps after the policy loop skip a policy already attempted here (whatever the outcome).
        counts.EvidenceRedactionAttempted.Add(policyCode);
        var redactions = await _suppression.StoredEvidenceToRedactAsync(policyCode, signals, ct).ConfigureAwait(false);
        if (redactions is null)
        {
            counts.PolicyFailures++;
            return;
        }

        foreach (var signal in signals)
        {
            if (!redactions.TryGetValue(signal.Id, out var redacted)) continue;
            if (string.IsNullOrWhiteSpace(signal.RowVersion))
            {
                counts.Refused++;
                _logger.LogWarning(
                    "Policy {PolicyCode}: Signal {SignalId} has stored evidence to clear but no version was read, so it cannot be written conditionally; the next pass retries.",
                    policyCode, signal.Id);
                continue;
            }

            try
            {
                if (await _writer.RedactEvidenceAsync(signal.Id, signal.RowVersion, redacted, policyCode, ct).ConfigureAwait(false)) counts.EvidenceRedacted++;
                else counts.ChangedSinceRead++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                counts.Refused++; // logged and metered by the writer
            }
        }
    }

    /// <summary>
    /// Task 145 (review F1): a policy that is Off or Retired is never evaluated, so its Signals (closed PolicyRetired, or resolved
    /// before) would never pass through <see cref="RedactStoredEvidenceAsync"/> again. The nightly pass reads them, after the Off/Retired
    /// close, and redacts them by the same rule. A policy whose Signals cannot be read is a policy failure, retried next pass.
    /// </summary>
    private async Task RedactPoliciesNotInForceAsync(RunCounts counts, CancellationToken ct)
    {
        IReadOnlyDictionary<Guid, string> policies;
        try
        {
            policies = await _closure.PoliciesNotInForceAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            counts.PolicyFailures++;
            _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                "Policies that are Off or Retired could not be read ({ExceptionType}); their Signals' stored evidence was not checked this run.",
                ex.GetType().Name);
            return;
        }

        // Task 217 (#3091, DI-172): only the policies that still have a Signal whose stored evidence may carry detail are read, so the sweep's
        // Signal reads grow with what is left to redact, not with every Off or Retired policy (a Signal whose detail is gone never changes
        // again). The policies are swept in the same order, by the same per-policy read and rule. When that read is incomplete (logged), every
        // policy is swept, as before, so a fault or the bound never leaves evidence unredacted.
        var withDetail = await _closure.PoliciesNotInForceWithStoredDetailAsync(policies, ct).ConfigureAwait(false);
        var codes = withDetail.IsComplete ? policies.Values.Where(withDetail.Codes.Contains) : policies.Values;
        await SweepStoredEvidenceAsync(codes, "is not in force", counts, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Task 145: reads the Signals of each policy in <paramref name="policyCodes"/> that this run has not yet sent through
    /// <see cref="RedactStoredEvidenceAsync"/> (<see cref="RunCounts.EvidenceRedactionAttempted"/>), and redacts their stored
    /// evidence. Never twice per policy per run. A policy whose Signals cannot be read is a policy failure (logged, nothing
    /// written, the run fails visibly, the next pass retries) unless the policy already failed this run, which is not counted
    /// again; a family-read fault is handled by <see cref="RedactStoredEvidenceAsync"/> the same way. The sweep reads in
    /// <c>forRedactionSweep</c> mode (uac-r2 re-check F1): an unparseable dedupe key is skipped without being counted, logged or
    /// metered again, and the policy's parseable Signals are still redacted.
    /// </summary>
    private async Task SweepStoredEvidenceAsync(IEnumerable<string> policyCodes, string why, RunCounts counts, CancellationToken ct)
    {
        foreach (var code in policyCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.Ordinal).ToList())
        {
            ct.ThrowIfCancellationRequested();
            if (counts.EvidenceRedactionAttempted.Contains(code)) continue;
            try
            {
                var signals = await ReadPolicySignalsAsync(code, counts, ct, forRedactionSweep: true).ConfigureAwait(false);
                await RedactStoredEvidenceAsync(code, signals, counts, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                counts.EvidenceRedactionAttempted.Add(code);
                // One failure per policy per run: a policy that already failed the run is logged here but not counted twice.
                if (counts.PoliciesFailedThisRun.Add(code)) counts.PolicyFailures++;
                _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                    "Policy {PolicyCode} {Why}, and its Signals could not be read ({ExceptionType}); their stored evidence was not checked this run.",
                    code, why, ex.GetType().Name);
            }
        }
    }

    private async Task<IReadOnlyList<ExistingSignal>> ReadPolicySignalsAsync(
        string policyCode, RunCounts counts, CancellationToken ct, SubjectScope? scope = null, bool forRedactionSweep = false)
    {
        // A scoped (event-trigger) pass reads only the one subject's episodes: the planner closes every open Signal whose
        // subject is not a hit, so handing it the policy's other subjects would close them (task 032).
        var prefix = scope is { } only
            ? SignalWriter.DedupeKeySubjectPrefix(policyCode, only.Entity, only.Id.ToString("D", CultureInfo.InvariantCulture))
            : SignalWriter.DedupeKeyPolicyPrefix(policyCode);
        var query = new QueryExpression("sprk_signal")
        {
            // #1661: the lineage lookups too, so the suppression pass can place each Signal in its secure-family partition.
            ColumnSet = new ColumnSet(new[]
            {
                "sprk_dedupekey", "sprk_signalstatus", "sprk_resolutiontype", "sprk_resolvedon",
                "sprk_suppresseduntil", "sprk_duedate", "sprk_corerecordtype", "sprk_corerecordid", "ownerid", "versionnumber",
                "sprk_policyversion", "sprk_lastevaluated", "sprk_decisionrecord",
                // Task 153: when the Signal was raised (the attribution window). Task 233 (D-232): sprk_privilegeflagged is not read (DI-64:
                // nothing writes it); the closure record's flag is derived from the stored evidence below (ClosurePrivilegeFlagsAsync).
                "createdon",
                // Task 145 (review F1): the stored evidence, for the redaction pass (RedactStoredEvidenceAsync) and (task 233) the closure
                // record's privilege flag.
                SignalSuppressionService.EvidenceColumn,
            }.Concat(SignalSuppressionService.SignalLineageColumns).Distinct(StringComparer.Ordinal).ToArray()),
            PageInfo = new PagingInfo { Count = SignalEvaluator.PageSize, PageNumber = 1 },
        };
        query.Criteria.AddCondition("sprk_dedupekey", ConditionOperator.BeginsWith, prefix);
        query.AddOrder("sprk_signalid", OrderType.Ascending);

        var signals = new List<ExistingSignal>();
        var unparseable = 0;
        for (var page = 1; ; page++)
        {
            if (page > SignalEvaluator.MaxPages)
            {
                throw new InvalidOperationException($"Policy {policyCode} has more than {SignalEvaluator.MaxPages} pages of Signals.");
            }

            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in result.Entities)
            {
                var key = row.GetAttributeValue<string>("sprk_dedupekey");
                if (key is null || !key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue; // BeginsWith is a LIKE: '_' or '%' in a code can match another policy's keys
                }

                if (SignalWriter.TryParseDedupeKey(key, out var parsedCode, out _, out _, out _)
                    && !string.Equals(parsedCode, policyCode, StringComparison.Ordinal))
                {
                    continue; // another policy's key under the same prefix (a code containing '|', e.g. POL vs POL|ODD)
                }

                if (!SignalWriter.TryParseDedupeKey(key, out var code, out var subjectEntity, out var subjectId, out var episode))
                {
                    if (forRedactionSweep)
                    {
                        // Task 145 (uac-r2 re-check F1): counting, logging and metering an unparseable key (and failing the run)
                        // is the evaluation pass's job; the sweep only redacts, and a row with no readable subject cannot be placed.
                        continue;
                    }

                    counts.UnparseableKeys++;
                    unparseable++;
                    _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed,
                        "Signal {SignalId} under policy {PolicyCode} has a dedupe key that is not {{code}}|{{type}}|{{id}}|{{episode}} " +
                        "(reason={Reason}); its subject is not re-raised or closed this run.",
                        row.Id, policyCode, OntologyWriterFailureReason.DedupeKeyUnparseable);
                    OntologyWriterTelemetry.RecordFailure(OntologyWriterFailureReason.DedupeKeyUnparseable);
                    continue;
                }

                signals.Add(new ExistingSignal(
                    Id: row.Id,
                    RowVersion: row.RowVersion ?? (row.GetAttributeValue<long?>("versionnumber") is { } v ? v.ToString(CultureInfo.InvariantCulture) : null),
                    SubjectEntity: subjectEntity,
                    SubjectId: subjectId,
                    Episode: episode,
                    Status: row.GetAttributeValue<OptionSetValue>("sprk_signalstatus")?.Value,
                    Resolution: row.GetAttributeValue<OptionSetValue>("sprk_resolutiontype")?.Value,
                    ResolvedOn: row.GetAttributeValue<DateTime?>("sprk_resolvedon"),
                    SuppressedUntil: row.GetAttributeValue<DateTime?>("sprk_suppresseduntil"),
                    DueDate: row.GetAttributeValue<DateTime?>("sprk_duedate")?.Date,
                    CoreTypeRefId: row.GetAttributeValue<EntityReference>("sprk_corerecordtype")?.Id,
                    CoreRecordId: Guid.TryParse(row.GetAttributeValue<string>("sprk_corerecordid")?.Trim(), out var coreId) ? coreId : null,
                    Owner: row.GetAttributeValue<EntityReference>("ownerid"),
                    PolicyVersionId: row.GetAttributeValue<EntityReference>("sprk_policyversion")?.Id,
                    LastEvaluated: row.GetAttributeValue<DateTime?>("sprk_lastevaluated"),
                    DecisionRecordId: row.GetAttributeValue<EntityReference>("sprk_decisionrecord")?.Id,
                    LineageRow: row));
            }

            if (!result.MoreRecords)
            {
                if (unparseable > 0)
                {
                    // A key whose subject and episode cannot be read could be re-raised as a duplicate episode 1, or never
                    // closed. Nothing is written for this policy until it is fixed.
                    throw new InvalidOperationException(
                        $"Policy {policyCode} has {unparseable} Signal(s) whose dedupe key is not episode-scoped; its Signals were not changed.");
                }

                return signals;
            }

            query.PageInfo.PageNumber = page + 1;
            query.PageInfo.PagingCookie = result.PagingCookie;
        }
    }

    // ── Run counts ────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class RunCounts
    {
        public int PoliciesEvaluated, DecideLanePolicies, DoLanePolicies, InvalidPolicies, PolicyFailures, ScopedNotEvaluated;
        public int Hits, Written, Reraised, Updated, Closed, Reassigned, Refused, ChangedSinceRead;

        /// <summary>Data-onboarding task 041: why the run was refused (<see cref="SignalEvaluationRefusedException.Reason"/>); null when it was not.</summary>
        public string? Refusal;

        /// <summary>Data-onboarding task 041: subjects of a Signal whose condition a guard term kept from being judged this pass, so it did not
        /// read as false.</summary>
        public int GuardLeftOut;

        /// <summary>Data-onboarding task 041: open Signals closed Baselined because their subject is not monitored or is a history event.</summary>
        public int BaselinedClosed;

        /// <summary>Data-onboarding task 041: batches whose status is an end but that name no person for it.</summary>
        public int BatchesWithoutPerson;

        /// <summary>Data-onboarding task 041: batches read without a status.</summary>
        public int BatchesWithoutStatus;

        /// <summary>ISS-064: policies whose subject table or a named column is not in this environment's schema (policy code to the
        /// Dataverse fault's capped message). Not a failure: they are excluded from <see cref="IsSuccess"/> and kept visible in the
        /// log (50319), the result JSON and <c>ontology.evaluator.policies_unevaluable</c>.</summary>
        public Dictionary<string, string> UnevaluablePolicies { get; } = new(StringComparer.Ordinal);

        public int Unevaluable => UnevaluablePolicies.Count;

        /// <summary>K1: the part of <see cref="Refused"/> that is a Dataverse privilege refusal (deterministic, so not retried by a trigger).</summary>
        public int AccessDenied;
        public int SupersededClosed, RetiredClosed;
        /// <summary>Task 102b (fix round 1, uac-r2 F2): the part of <see cref="SupersededClosed"/> that is an open Signal outside its policy's
        /// matter scope, closed because the scope supersedes it.</summary>
        public int OutOfScopeSuperseded;
        /// <summary>Task 102b fix round 3: the part of <see cref="RetiredClosed"/> that is an open Signal of a deleted policy.</summary>
        public int DeletedPolicyRetired;
        /// <summary>Task 145 (review F1): Signals whose stored evidence lost detail outside their secure family this pass.</summary>
        public int EvidenceRedacted;

        /// <summary>Task 153 (D-145b): condition-cleared Decision Records written this pass, Signals linked to one, closures whose record
        /// could not be written or linked this pass (metered on ontology.writer.failures and retried by a later pass; adversarial pass 1 F1b:
        /// they do NOT fail the run), and closures whose record can never be written or linked (counted skips, not retried).</summary>
        public int ClosureRecorded, ClosureRecordsLinked, ClosureRecordFailures, ClosureRecordSkips;

        /// <summary>Task 145 (uac-r2 F1 on #1874): the policies whose stored evidence this run already checked (or tried to), so the
        /// sweeps after the policy loop reach every other policy exactly once.</summary>
        public HashSet<string> EvidenceRedactionAttempted { get; } = new(StringComparer.Ordinal);

        /// <summary>Task 145 (uac-r2 re-check F1): the policies that already failed this run (a policy failure or an invalid rule),
        /// so a sweep's own read failure for one of them is logged but not counted a second time.</summary>
        public HashSet<string> PoliciesFailedThisRun { get; } = new(StringComparer.Ordinal);
        public int ClearedMarked, Unchanged, Suppressed, QuietWindow, DateUnchanged, AwaitingEvidence, NoDatedEvidence, UnparseableKeys, Anomalies, CreatesDeferred, NotApplicable, MissingInputs;

        /// <summary>#1661 round 2 F3: policies planned NOTHING this pass because their secure-family partitions could not be read (each is
        /// also a policy failure).</summary>
        public List<(Guid PolicyId, string PolicyCode, int Failures)> PartitionSkips { get; } = new();

        /// <summary>A policy whose scope cannot be evaluated (a tenant scope, or a matter scope on a rule not about matters: task 102b),
        /// a Signal left untouched as an anomaly, or a policy skipped because its secure-family partitions are unknown (#1661, counted in
        /// <see cref="PolicyFailures"/>), is not a healthy run. A matter-scoped matter rule is evaluated and does not count here.</summary>
        public bool IsSuccess =>
            Refusal is null && Refused == 0 && InvalidPolicies == 0 && PolicyFailures == 0 && UnparseableKeys == 0 && Anomalies == 0 && ScopedNotEvaluated == 0
            && PartitionSkips.Count == 0;

        /// <summary>Task 033: a system closure by the closure service. A failed close is a refusal (the run fails); a Signal a
        /// person resolved after the read is the same benign skip as the job's own closes.</summary>
        public void AddClosure(SignalClosureOutcome outcome, bool retired)
        {
            Closed += outcome.Closed;
            if (retired) RetiredClosed += outcome.Closed; else SupersededClosed += outcome.Closed;
            ChangedSinceRead += outcome.ChangedSinceRead;
            Refused += outcome.Failed;
            AccessDenied += outcome.AccessDenied;
            PolicyFailures += outcome.PolicyFailures;
        }

        public void AddBaselined(SignalClosureOutcome outcome)
        {
            BaselinedClosed += outcome.Closed;
            Closed += outcome.Closed;
            ChangedSinceRead += outcome.ChangedSinceRead;
            Refused += outcome.Failed;
            AccessDenied += outcome.AccessDenied;
        }

        public void Add(EpisodePlan plan)
        {
            Unchanged += plan.Unchanged;
            Suppressed += plan.Suppressed;
            QuietWindow += plan.QuietWindow;
            DateUnchanged += plan.DateUnchanged;
            AwaitingEvidence += plan.AwaitingEvidence;
            NoDatedEvidence += plan.NoDatedEvidence;
            Refused += plan.RefusedHits.Count;
            Anomalies += plan.Anomalies;
        }

        public string FailureSummary() =>
            (Refusal is null ? string.Empty : $"{SignalEvaluationRefusedException.Code} ({Refusal}), ") +
            $"refused={Refused}, invalidPolicies={InvalidPolicies}, policyFailures={PolicyFailures}, unparseableKeys={UnparseableKeys}, " +
            $"anomalies={Anomalies}, scopedNotEvaluated={ScopedNotEvaluated}, partitionSkippedPolicies={PartitionSkips.Count}, unevaluable={Unevaluable}";

        public IReadOnlyDictionary<string, long> ByAction() => new Dictionary<string, long>(StringComparer.Ordinal)
        {
            [EvaluatorSignalAction.Written] = Written,
            [EvaluatorSignalAction.Updated] = Updated,
            [EvaluatorSignalAction.Closed] = Closed,
            [EvaluatorSignalAction.Reraised] = Reraised,
            [EvaluatorSignalAction.Refused] = Refused,
            [EvaluatorSignalAction.Reassigned] = Reassigned,
        };

        public object ToResult(int attempt) => new
        {
            outcome = IsSuccess ? "succeeded" : "failed",
            refusal = Refusal is null ? null : new { code = SignalEvaluationRefusedException.Code, reason = Refusal },
            policiesEvaluated = PoliciesEvaluated,
            decideLanePolicies = DecideLanePolicies,
            doLanePolicies = DoLanePolicies,
            invalidPolicies = InvalidPolicies,
            policyFailures = PolicyFailures,
            unevaluable = Unevaluable,
            unevaluablePolicies = UnevaluablePolicies
                .OrderBy(u => u.Key, StringComparer.Ordinal)
                .Select(u => new { policyCode = u.Key, reason = u.Value })
                .ToArray(),
            scopedNotEvaluated = ScopedNotEvaluated,
            hits = Hits,
            written = Written,
            reraised = Reraised,
            updated = Updated,
            closed = Closed,
            supersededClosed = SupersededClosed,
            outOfScopeSuperseded = OutOfScopeSuperseded,
            policyRetiredClosed = RetiredClosed,
            deletedPolicyRetired = DeletedPolicyRetired,
            reassigned = Reassigned,
            refused = Refused,
            accessDenied = AccessDenied,
            changedSinceRead = ChangedSinceRead,
            unchanged = Unchanged,
            suppressed = Suppressed,
            quietWindow = QuietWindow,
            dateUnchanged = DateUnchanged,
            awaitingEvidence = AwaitingEvidence,
            noDatedEvidence = NoDatedEvidence,
            clearedMarked = ClearedMarked,
            evidenceRedacted = EvidenceRedacted,
            closureRecorded = ClosureRecorded,
            closureRecordsLinked = ClosureRecordsLinked,
            closureRecordFailures = ClosureRecordFailures,
            closureRecordSkips = ClosureRecordSkips,
            missingInputs = MissingInputs,
            guardLeftOut = GuardLeftOut,
            baselinedClosed = BaselinedClosed,
            batchesWithoutPerson = BatchesWithoutPerson,
            batchesWithoutStatus = BatchesWithoutStatus,
            unparseableKeys = UnparseableKeys,
            anomalies = Anomalies,
            createsDeferred = CreatesDeferred,
            partitionSkippedPolicies = PartitionSkips
                .Select(s => new { policyId = s.PolicyId, policyCode = s.PolicyCode, failures = s.Failures })
                .ToArray(),
            attempt,
        };
    }
}

/// <summary>What <see cref="SignalReevaluationJob.ReevaluatePolicyAsync"/> did for one policy (task 033 / 101 contract).</summary>
/// <param name="Success">False when anything was refused, the policy was invalid or unreadable, or no version is in force.
/// Callers MUST check it: the publish is not "done" while Signals are unreconciled.</param>
/// <param name="SupersededClosed">Open Signals of older versions closed Superseded.</param>
/// <param name="Raised">New Signals raised (first episodes and re-raised episodes, including those citing the new version).</param>
/// <param name="Unevaluable">ISS-064: 1 when the policy's subject or related table, or a column its rule names, is not in this
/// environment's schema (also makes <paramref name="Success"/> false: nothing was evaluated); no retry fixes it.</param>
public sealed record PolicyReevaluationResult(bool Success, int SupersededClosed, int Raised, string FailureSummary, int Unevaluable = 0);

/// <summary>Data-onboarding task 041: what a baseline pass is about, asked by <see cref="SignalReevaluationJob.BaselinePolicyAsync"/>.</summary>
internal interface ISignalBaselineScope
{
    /// <summary>The subjects to evaluate the policy for; null: every one.</summary>
    Task<IReadOnlyList<Guid>?> SubjectsAsync(SignalEvaluationPolicy policy, CancellationToken ct);

    /// <summary>The subjects of <paramref name="hits"/> that are not live. A fact that cannot be determined throws, and nothing is planned.</summary>
    Task<IReadOnlySet<Guid>> NotLiveAsync(SignalEvaluationPolicy policy, IReadOnlyList<SignalHit> hits, CancellationToken ct);

    /// <summary>Those of <paramref name="hits"/> whose subject or a witness belongs to what the pass is about.</summary>
    Task<IReadOnlyList<SignalHit>> OfScopeAsync(IReadOnlyList<SignalHit> hits, CancellationToken ct);

    /// <summary>Whether what the pass is about still is as it was when the call began. False: nothing more is written. A read that fails
    /// throws.</summary>
    Task<bool> MayWriteAsync(CancellationToken ct);

    /// <summary>True once the pass no longer holds its lease; its token is cancelled then, so nothing more is written.</summary>
    bool IsLeaseLost { get; }
}

/// <summary>How one policy's part of a baseline pass ended.</summary>
internal enum PolicyBaselineState
{
    /// <summary>Every hit that is not live is baselined or refused.</summary>
    Done,

    /// <summary>The cap was reached; the policy is evaluated again to go on.</summary>
    More,

    /// <summary>No pass evaluates the policy (its scope, or this environment's schema), so it raises nothing.</summary>
    NotEvaluated,

    /// <summary>What the pass is about changed (<see cref="ISignalBaselineScope.MayWriteAsync"/>); what was written before it stands.</summary>
    MayNotWrite,

    /// <summary>Something failed; what was written before it stands.</summary>
    Failed,
}

/// <param name="Baselined">The Signals written, whatever the state.</param>
/// <param name="WillRaise">At most how many of the hits raise a Signal once the rows count; known only when
/// <see cref="PolicyBaselineState.Done"/>.</param>
/// <param name="Refused">Hits that are not live and that the writer refused to write a Signal for (no core record or owner, a sentence that
/// cannot be rendered); known only when <see cref="PolicyBaselineState.Done"/>. They raise as soon as the writer accepts them.</param>
internal sealed record PolicyBaseline(PolicyBaselineState State, int Baselined = 0, int WillRaise = 0, int Refused = 0)
{
    /// <summary>The hits that are not live whose latest Signal is Baselined now, written by this pass or before it; filled only when
    /// <see cref="PolicyBaselineState.Done"/>.</summary>
    public IReadOnlySet<Guid> BaselinedSubjects { get; init; } = new HashSet<Guid>();

    /// <summary>The live hits of the scope whose latest Signal is Baselined and which the planner does not raise; filled only when
    /// <see cref="PolicyBaselineState.Done"/>.</summary>
    public IReadOnlyList<SignalHit> LiveButBaselined { get; init; } = [];
}

/// <summary>One existing <c>sprk_signal</c> of a policy, as the planner needs it (task 031). <c>Partition</c> (#1661, D-123): the Signal's
/// secure-family partition, set by <see cref="SignalSuppressionService.ReconcileAsync"/> for every Signal of a record that carries a live
/// stamp (null: not placed, read as ordinary by the pure planner), so the planner reads a stamp only within the partition it was written
/// for. <c>LineageRow</c>: the row as read, with its lineage lookups (the partition's input). <c>Holder</c> (D-145a, task 152): whose Do
/// item the Signal is, set with <c>Partition</c> for a Do-lane policy (<see cref="SuppressionHolder.Everyone"/> in the Decide lane; null:
/// not placed, read as everyone), so the planner reads a Do-lane stamp only within the same person's (or item's) Do items.</summary>
internal sealed record ExistingSignal(
    Guid Id,
    string? RowVersion,
    string SubjectEntity,
    Guid SubjectId,
    int Episode,
    int? Status,
    int? Resolution,
    DateTime? ResolvedOn,
    DateTime? SuppressedUntil,
    DateTime? DueDate,
    Guid? CoreTypeRefId,
    Guid? CoreRecordId,
    EntityReference? Owner,
    Guid? PolicyVersionId = null,
    DateTime? LastEvaluated = null,
    Guid? DecisionRecordId = null,
    SuppressionPartition? Partition = null,
    Entity? LineageRow = null,
    SuppressionHolder? Holder = null)
{
    /// <summary>D-120: how much later than <c>sprk_resolvedon</c> <c>sprk_lastevaluated</c> must be to read as "the job observed the
    /// condition cleared after the resolution" (a person's commit may stamp both within moments of each other).</summary>
    internal static readonly TimeSpan ClearedMarkerTolerance = TimeSpan.FromMinutes(1);

    /// <summary>D-120: a resolved Signal carries the cleared-observed marker when it was last evaluated after it was resolved.</summary>
    public bool ClearedObserved => ResolvedOn is { } resolved && LastEvaluated is { } evaluated && evaluated > resolved + ClearedMarkerTolerance;

    public bool IsOpen => Status is SignalWriter.SignalStatusOpen or SignalWriter.SignalStatusAcknowledged;

    public bool IsResolved => Status == SignalWriter.SignalStatusResolved;
}

/// <summary>A Signal to create: episode 1 for a first detection, n+1 for a re-raise.</summary>
/// <param name="ReplacesSignalId">The open Signal this episode replaces (a re-file to another core record): the create runs only
/// when that Signal's close returned <see cref="SignalCloseOutcome.Closed"/>.</param>
internal sealed record PlannedCreate(SignalHit Hit, int Episode, Guid? ReplacesSignalId = null);

/// <summary>What one policy's pass will write, and what it counted without writing (task 031).</summary>
internal sealed class EpisodePlan
{
    public List<PlannedCreate> Creates { get; } = new();
    public List<(ExistingSignal Signal, SignalHit Hit)> Reconciles { get; } = new();
    public List<(ExistingSignal Signal, EntityReference Owner)> Reassigns { get; } = new();
    public List<ExistingSignal> Closes { get; } = new();
    public List<SignalHit> RefusedHits { get; } = new();
    public int Unchanged { get; set; }
    public int Suppressed { get; set; }
    public int QuietWindow { get; set; }
    public int DateUnchanged { get; set; }

    /// <summary>D-119: Decide-lane Acted (or Baselined) Signals whose predicate still holds but whose evidence is all older than the resolution.</summary>
    public int AwaitingEvidence { get; set; }

    /// <summary>D-119: Decide-lane Acted (or Baselined) Signals held un-raised because the hit carries no dated evidence (or the resolution time is unknown).</summary>
    public int NoDatedEvidence { get; set; }
    public int Anomalies { get; set; }

    /// <summary>D-120: Acted-resolved or Baselined Threshold Signals whose subject is NOT a hit and that carry no cleared-observed marker yet;
    /// the pass stamps each once.</summary>
    public List<ExistingSignal> ClearedMarks { get; } = new();
}

/// <summary>
/// The pure episode rules (task 031): given one policy's hits and its existing Signals, decides every write. No I/O.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Grain (FR-17 as amended, D-34/D-36/D-39).</b> Suppression is read per (policy, core-record type, core-record id),
/// from the generic <c>sprk_corerecordtype</c> + <c>sprk_corerecordid</c> pair, for EVERY core type alike; an item with no core
/// record is its own grain (policy, item). A Signal of the pair with <c>sprk_suppresseduntil</c> in the future suppresses
/// the pair: no first Signal and no re-raise. <b>#1661 (D-123, audit F6):</b> only within its secure-family partition: a stamp
/// mutes a hit only when the hit's NEW episode is in the stamped row's partition, decided from the current truth
/// (<see cref="SignalSuppressionService.PartitionsOfHitsAsync"/>), never from a previous episode. A hit whose partition is undetermined
/// is live: the undetermined bucket never mutes and is never muted, so its outcome does not depend on another family's stamp (round 2 F2).
/// When the partitions cannot be read at all the job plans nothing for the policy.</item>
/// <item><b>No Signal yet</b>: episode 1, unless suppressed.</item>
/// <item><b>Latest Open or Acknowledged</b>: the same episode. Its core record re-derived and different (re-filed), it is
/// closed as ConditionCleared and episode n+1 opens under the new core (unless suppressed); a no-core Signal whose item has
/// a new owner is reassigned (D-35); a changed date is reconciled. Otherwise NOTHING is written (D-61).</item>
/// <item><b>Latest Resolved</b>: never closed again (FR-16). Re-raised as n+1 when not suppressed and: Superseded or
/// PolicyRetired (FR-16, D-32) always; Do lane only when the subject's date differs from the resolved Signal's
/// <c>sprk_duedate</c>; Decide lane unless it was Dismissed less than the quiet window ago (FR-17a). <b>D-119:</b> a Decide-lane
/// <b>Acted</b> Signal re-raises only when at least one witness line is dated after its <c>sprk_resolvedon</c>; a predicate that
/// merely still holds does not re-raise it, and a hit with no dated evidence stays un-raised.</item>
/// <item><b>Latest Baselined</b> (data-onboarding task 041): as Acted in the Decide lane, and only on a changed date in the Do lane. Another
/// core record alone does not re-raise it.</item>
/// <item><b>Unjudged (D-120, task 025b)</b>: a subject the rule could not judge for want of an input, or that a guard term leaves out
/// (<see cref="SignalGuardTerms"/>), is neither a hit nor
/// observed false: its open Signal is NOT closed and its Acted or Baselined Signal is NOT stamped cleared.</item>
/// <item><b>Not a hit</b>: every other open Signal is closed as ConditionCleared. A hit whose core record the writer refused is
/// still a hit: its Signal is neither written nor closed.</item>
/// </list>
/// </remarks>
internal static class SignalEpisodePlanner
{
    private readonly record struct Grain(Guid? CoreTypeRefId, Guid CoreId, string? SubjectEntity, Guid SubjectId);

    /// <param name="hitPartitions">#1661 R1: each hit's partition from the truth (<see cref="SignalSuppressionService.PartitionsOfHitsAsync"/>);
    /// a hit that is absent or undetermined is live (round 2 F2). Null only for callers with no partition truth at all (the pure rule
    /// tests): every hit and every unplaced Signal is then ordinary.</param>
    /// <param name="hitHolders">D-145a (task 152): each Do-lane hit's holder (<see cref="SignalSuppressionService.HoldersOfHitsAsync"/>);
    /// a stamp mutes a hit only when it sits on a row of the same holder. Null (the Decide lane, and the pure rule tests): every hit and
    /// every row with no holder is <see cref="SuppressionHolder.Everyone"/>.</param>
    public static EpisodePlan Plan(
        int lane, int quietWindowDays, DateTimeOffset nowUtc, IReadOnlyList<SignalHit> hits, IReadOnlyList<ExistingSignal> existing,
        IReadOnlyDictionary<(string SubjectEntity, Guid SubjectId), SuppressionPartition>? hitPartitions = null,
        bool isThreshold = false, IReadOnlySet<(string, Guid)>? unjudged = null,
        IReadOnlyDictionary<(string SubjectEntity, Guid SubjectId), SuppressionHolder>? hitHolders = null)
    {
        var plan = new EpisodePlan();
        var now = nowUtc.UtcDateTime;
        var bySubject = existing
            .GroupBy(s => (s.SubjectEntity, s.SubjectId))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.Episode).ToList());
        var hitSubjects = new HashSet<(string, Guid)>();

        // #1661 (D-123, audit F6): a stamp mutes only its own secure-family partition, and a hit's partition is the one its NEW episode
        // will have: the writer decides the new Signal's owner from the current truth, so the previous episode's partition is not the
        // hit's (a subject that left a secure family must not be muted by that family's stamp, nor the reverse). The truth comes in
        // hitPartitions. Round 2 F2: an undetermined (or unplaced) hit is live, exactly as it would be with no stamp on the record: the
        // undetermined bucket never mutes and is never muted, so whether it is raised says nothing about any family's dismissals.
        bool Suppressed(SignalHit hit, Grain grain)
        {
            var stamped = StampedPartitions(existing, grain, now);
            if (stamped.Count == 0) return false;
            var partition = hitPartitions is null
                ? SuppressionPartition.Ordinary
                : hitPartitions.GetValueOrDefault((hit.SubjectEntity, hit.SubjectId), SuppressionPartition.Undetermined);
            // D-145a: and only within the hit's own holder (a hit not placed is everyone, which no Do-lane row is: it is live).
            var holder = hitHolders is not null && hitHolders.TryGetValue((hit.SubjectEntity, hit.SubjectId), out var placed)
                ? placed
                : SuppressionHolder.Everyone;
            return stamped.Contains((partition, holder)); // StampedPartitions never holds the undetermined bucket
        }

        void RaiseOnChangedDate(SignalHit hit, ExistingSignal latest)
        {
            if (latest.DueDate?.Date != hit.DueDate?.Date) plan.Creates.Add(new PlannedCreate(hit, latest.Episode + 1));
            else plan.DateUnchanged++;
        }

        // D-119: an Acted decision is not undone by the predicate still holding. Only evidence newer than it re-raises.
        void RaiseOnNewEvidence(SignalHit hit, ExistingSignal latest)
        {
            if (isThreshold)
            {
                // D-120: a Threshold hit has no dated witness. It re-raises after a RE-CROSSING: the job observed the
                // condition false after the resolution (the marker), and it holds again now. Never cleared: silent.
                if (latest.ClearedObserved) plan.Creates.Add(new PlannedCreate(hit, latest.Episode + 1));
                else if (latest.ResolvedOn is null) plan.NoDatedEvidence++;
                else plan.AwaitingEvidence++;
                return;
            }

            switch (EvidenceAfter(hit, latest.ResolvedOn))
            {
                case EvidenceVerdict.Newer: plan.Creates.Add(new PlannedCreate(hit, latest.Episode + 1)); break;
                case EvidenceVerdict.Older: plan.AwaitingEvidence++; break;
                default: plan.NoDatedEvidence++; break;
            }
        }

        foreach (var hit in hits)
        {
            hitSubjects.Add((hit.SubjectEntity, hit.SubjectId));
            if (hit.Core is not { } core)
            {
                plan.RefusedHits.Add(hit);
                continue;
            }

            var grain = GrainOf(hit, core);
            var suppressed = Suppressed(hit, grain);
            if (!bySubject.TryGetValue((hit.SubjectEntity, hit.SubjectId), out var episodes))
            {
                if (suppressed) plan.Suppressed++;
                else plan.Creates.Add(new PlannedCreate(hit, 1));
                continue;
            }

            var latest = episodes[0];
            plan.Anomalies += episodes.Skip(1).Count(s => s.IsOpen);

            if (latest.IsOpen)
            {
                if (CoreChanged(latest, core))
                {
                    plan.Closes.Add(latest);
                    if (suppressed) plan.Suppressed++;
                    else plan.Creates.Add(new PlannedCreate(hit, latest.Episode + 1, latest.Id));
                    continue;
                }

                var changed = false;
                if (core.NoCoreOwner is { } owner
                    && (latest.Owner is null || latest.Owner.Id != owner.Id
                        || !string.Equals(latest.Owner.LogicalName, owner.LogicalName, StringComparison.Ordinal)))
                {
                    plan.Reassigns.Add((latest, owner));
                    changed = true;
                }

                if (latest.DueDate?.Date != hit.DueDate?.Date)
                {
                    plan.Reconciles.Add((latest, hit));
                    changed = true;
                }

                if (!changed) plan.Unchanged++;
                continue;
            }

            if (!latest.IsResolved)
            {
                plan.Anomalies++;
                continue;
            }

            if (suppressed)
            {
                plan.Suppressed++;
            }
            else if (latest.Resolution is SignalWriter.ResolutionSuperseded or SignalWriter.ResolutionPolicyRetired)
            {
                plan.Creates.Add(new PlannedCreate(hit, latest.Episode + 1));
            }
            else if (latest.Resolution == SignalWriter.ResolutionBaselined)
            {
                if (lane == SignalWriter.LaneDo) RaiseOnChangedDate(hit, latest);
                else RaiseOnNewEvidence(hit, latest);
            }
            else if (CoreChanged(latest, core) && !InDecideQuietWindow(lane, latest, quietWindowDays, now))
            {
                // The latest episode belongs to a different core record: a re-file whose old episode was closed here (so a
                // failed n+1 create left the subject with no open Signal), or a Signal resolved by the old core's members.
                // The new core's members have never seen it, so the Do-lane date rule does not apply (D-13, D-34).
                plan.Creates.Add(new PlannedCreate(hit, latest.Episode + 1));
            }
            else if (lane == SignalWriter.LaneDo)
            {
                RaiseOnChangedDate(hit, latest);
            }
            else if (InDecideQuietWindow(lane, latest, quietWindowDays, now))
            {
                plan.QuietWindow++;
            }
            else if (lane == SignalWriter.LaneDecide && latest.Resolution == SignalWriter.ResolutionActed)
            {
                RaiseOnNewEvidence(hit, latest);
            }
            else
            {
                plan.Creates.Add(new PlannedCreate(hit, latest.Episode + 1));
            }
        }

        foreach (var signal in existing)
        {
            if (signal.IsOpen && !hitSubjects.Contains((signal.SubjectEntity, signal.SubjectId))
                && unjudged?.Contains((signal.SubjectEntity, signal.SubjectId)) != true)
            {
                plan.Closes.Add(signal);
            }
        }

        if (isThreshold && lane == SignalWriter.LaneDecide)
        {
            // D-120: the latest episode of a subject that is not a hit, resolved Acted or Baselined, is stamped ONCE (D-61: never an unchanged row
            // nightly). A subject whose latest episode is open or otherwise resolved is not this case.
            foreach (var (subject, episodes) in bySubject)
            {
                var latest = episodes[0];
                if (!hitSubjects.Contains(subject) && unjudged?.Contains(subject) != true && latest.IsResolved
                    && latest.Resolution is SignalWriter.ResolutionActed or SignalWriter.ResolutionBaselined
                    && !latest.ClearedObserved)
                {
                    // Stamp only when the stamp WILL register as a marker (later than resolvedon + tolerance): an unknown resolution
                    // time can never be compared (counted with the other "no dated evidence" cases), and a pass within the tolerance
                    // would write a stamp that is not a marker and be stamped again next pass (D-61).
                    if (latest.ResolvedOn is not { } resolvedOn) plan.NoDatedEvidence++;
                    else if (now > resolvedOn + ExistingSignal.ClearedMarkerTolerance) plan.ClearedMarks.Add(latest);
                }
            }
        }

        return plan;
    }

    private enum EvidenceVerdict { Newer, Older, Undated }

    /// <summary>The (partition, holder) pairs that carry a live stamp on <paramref name="grain"/> (an unplaced Signal reads as ordinary
    /// and everyone; the undetermined bucket never mutes). A holder splits only Do-lane rows (D-145a).</summary>
    private static HashSet<(SuppressionPartition Partition, SuppressionHolder Holder)> StampedPartitions(
        IReadOnlyList<ExistingSignal> existing, Grain grain, DateTime now) =>
        existing
            .Where(s => GrainOf(s) == grain && s.SuppressedUntil is { } until && until > now)
            .Select(s => (Partition: s.Partition ?? SuppressionPartition.Ordinary, Holder: s.Holder ?? SuppressionHolder.Everyone))
            .Where(p => !p.Partition.IsUndetermined)
            .ToHashSet();

    /// <summary>#1661 R1: the hits whose partition can change the outcome, those on a record (or item) that carries a live stamp. Only
    /// these are placed (<see cref="SignalSuppressionService.PartitionsOfHitsAsync"/>); every other hit is not suppressed whatever its
    /// partition.</summary>
    public static IReadOnlyList<SignalHit> HitsOnStampedGrains(IReadOnlyList<SignalHit> hits, IReadOnlyList<ExistingSignal> existing, DateTimeOffset nowUtc)
    {
        var now = nowUtc.UtcDateTime;
        return hits.Where(h => h.Core is { } core && StampedPartitions(existing, GrainOf(h, core), now).Count > 0).ToList();
    }

    /// <summary>Whether a witness line of <paramref name="hit"/> is dated after <paramref name="moment"/>.</summary>
    internal static bool HasEvidenceAfter(SignalHit hit, DateTime moment) => EvidenceAfter(hit, moment) == EvidenceVerdict.Newer;

    /// <summary>D-119 (generic, no policy knowledge): the hit's witness lines (the rows the Existence clauses matched, each carrying
    /// its clause date as <c>AsOf</c>) against the resolution time. <see cref="EvidenceVerdict.Newer"/> when at least one is dated
    /// strictly after it; <see cref="EvidenceVerdict.Undated"/> when the resolution time is unknown or no witness has a readable
    /// date (the Signal then stays un-raised, never re-raised on a guess). Context lines (no clause) are not evidence of the test.</summary>
    private static EvidenceVerdict EvidenceAfter(SignalHit hit, DateTime? resolvedOn)
    {
        if (resolvedOn is not { } resolved) return EvidenceVerdict.Undated;
        var dated = false;
        foreach (var line in hit.Evidence)
        {
            if (line.Clause is null
                || !DateTimeOffset.TryParse(line.AsOf, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var asOf))
            {
                continue;
            }

            dated = true;
            if (asOf.UtcDateTime > DateTime.SpecifyKind(resolved, DateTimeKind.Utc)) return EvidenceVerdict.Newer;
        }

        return dated ? EvidenceVerdict.Older : EvidenceVerdict.Undated;
    }

    private static bool InDecideQuietWindow(int lane, ExistingSignal latest, int quietWindowDays, DateTime now) =>
        lane == SignalWriter.LaneDecide
        && latest.Resolution == SignalWriter.ResolutionDismissed
        && (latest.ResolvedOn is not { } resolvedOn || resolvedOn.AddDays(quietWindowDays) > now);

    private static Grain GrainOf(SignalHit hit, SignalCoreRecord core) =>
        core.IsNoCore ? new Grain(null, Guid.Empty, hit.SubjectEntity, hit.SubjectId) : new Grain(core.TypeRefId, core.Id, null, Guid.Empty);

    private static Grain GrainOf(ExistingSignal signal) =>
        signal.CoreRecordId is { } coreId
            ? new Grain(signal.CoreTypeRefId, coreId, null, Guid.Empty)
            : new Grain(null, Guid.Empty, signal.SubjectEntity, signal.SubjectId);

    private static bool CoreChanged(ExistingSignal latest, SignalCoreRecord core) =>
        core.IsNoCore
            ? latest.CoreRecordId is not null
            : latest.CoreRecordId != core.Id || (latest.CoreTypeRefId is { } typeRef && typeRef != core.TypeRefId);
}

/// <summary>What one event-triggered pass did (task 032). <see cref="PolicyFailures"/> (a read or write that threw) and
/// <see cref="Refused"/> (a write the writer refused) are the outcomes a retry can change; the rest were already logged by the
/// code that found them. <see cref="AccessDenied"/> is the part of <see cref="Refused"/> that is a Dataverse privilege refusal
/// (0x80040299 / 0x80040220): deterministic, so a redelivery would be refused the same way and does not count toward a retry.</summary>
internal sealed record SubjectEvaluationResult(
    int PoliciesEvaluated, int Hits, int Created, int Updated, int Closed, int Refused, int PolicyFailures, int InvalidPolicies,
    int ScopedNotEvaluated, int AccessDenied = 0)
{
    public bool NeedsRetry => PolicyFailures > 0 || Refused > AccessDenied;
}
