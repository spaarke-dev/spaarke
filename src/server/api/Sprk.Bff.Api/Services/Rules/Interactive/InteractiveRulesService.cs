using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Interactive;

/// <summary>Why an interactive call ended without an answer: the HTTP status, the stable code and a fixed detail (ADR-019; no content, ADR-015).</summary>
/// <param name="Status">The HTTP status.</param>
/// <param name="ErrorCode">The stable code (<see cref="InteractiveCodes"/>).</param>
/// <param name="Detail">A fixed sentence; never built from rule, fact or document content.</param>
/// <param name="ReasonCode">The executor's stable code for a commit that did not finish, when there is one.</param>
/// <param name="UniformNotFound">True when the answer is the uniform "not found" (an absent record and one the caller may not read are one answer).</param>
internal sealed record InteractiveRefusal(int Status, string ErrorCode, string Detail, string? ReasonCode = null, bool UniformNotFound = false)
{
    /// <summary>The uniform not-found: the same answer for an absent right and a right the caller may not read (no existence signal).</summary>
    public static InteractiveRefusal NotFound { get; } = new(StatusCodes.Status404NotFound, "rules.interactive.not_found", "The requested record was not found.", UniformNotFound: true);
}

/// <summary>What the server knows about the right an Action is about, against the right a commit names (review F1).</summary>
internal enum ActionRightCheck
{
    /// <summary>The server cannot derive the Action's right (no Action-to-right link exists yet): a commit is refused.</summary>
    Unavailable,

    /// <summary>The Action's own right is the one the commit names.</summary>
    Matches,

    /// <summary>The Action's own right is another right: the uniform not-found (no signal about either right).</summary>
    Mismatch,
}

/// <summary>
/// The server's source for the right an Action is about (review F1). Today there is none (<see cref="InteractiveRulesService.NoActionRightSource"/>);
/// option 1 (the Action's right read from IP's regarding-right link, IP 050) replaces only this source.
/// </summary>
internal delegate Task<ActionRightCheck> ActionRightSource(Guid actionId, Guid requestedRightId, CancellationToken ct);

/// <summary>An interactive answer: the value, or the refusal. Exactly one is set.</summary>
internal sealed record InteractiveResult<T>(T? Value, InteractiveRefusal? Refusal) where T : class
{
    public static InteractiveResult<T> Ok(T value) => new(value, null);

    public static InteractiveResult<T> Refused(InteractiveRefusal refusal) => new(null, refusal);
}

/// <summary>
/// The in-request path of the docketing rules engine (spaarke-rules-engine-r1 task 408; design 8.5; FR-16, NFR-02): <b>preview</b> evaluates
/// one Action against the applied release synchronously and explains each intent, writing nothing; <b>commit</b> evaluates again and executes
/// the plan only if it is the plan the user previewed (keyed by its hash), through the one executor the background job uses (task 402).
/// </summary>
/// <remarks>
/// <para><b>One engine, two paths.</b> The evaluation is the job's (<see cref="Evaluator"/> over the applied release's compiled index, facts from
/// <see cref="IFactResolver"/>), and the effects are <see cref="IPlanExecutor"/>'s: atomic claims keyed by intent id, the gates, the handlers
/// (U-01). Nothing here writes a row. A plan is never taken from a request: the commit re-evaluates, and a plan that no longer hashes to the
/// previewed hash (a fact, a rule release, a calendar or the date changed) is <see cref="InteractiveCodes.StalePreview"/>, so a person only
/// ever confirms what they saw.</para>
/// <para><b>Double commit.</b> The run id is deterministic (<see cref="RunRecorder.RunIdFor"/> over the Action, the right and the pass key
/// <see cref="PassKey"/>), so a second commit of the same plan finds every claim held by this run, calls the idempotent handlers again and
/// creates nothing new (task 402 D4). A background run that already applied the same intents (a different run id) leaves them
/// <c>AlreadyApplied</c>.</para>
/// <para><b>Identity (U-04, recorded in notes/task-408-interactive-endpoints.md).</b> The caller's rights are asked as the caller before this
/// service is reached (the route filter: Write on the Action) and the facts are read as the caller (<see cref="FactCaller.ForUser"/>: an
/// unreadable right is not found). The rows are written by the executor as the system principal on the engine route (uac-r2 C3: the
/// engine's stamps and atomic claim exist only on that route), exactly as the background path writes them.</para>
/// <para><b>Status facts.</b> The preview's explanation follows the caller's rights on the status columns (<see cref="RightStatusFacts"/>), and so do its
/// diagnostics.</para>
/// <para><b>Renewal parts (task 405n).</b> A commit reads its facts as the signed-in person, and a renewal part is applied only from facts a background
/// run read (uac-r2 ruling 2b). So a plan with a renewal part is refused whole (<see cref="InteractiveCodes.RenewalNotCommitted"/>), before anything is
/// recorded and whichever way the renewal switch stands; the preview still shows it, and the background evaluation applies it.</para>
/// <para><b>Absent records (uac-r2).</b> A right the caller cannot read, a right that does not exist and a family that does not hold the right
/// are one answer, <see cref="InteractiveRefusal.NotFound"/>, identical to the route filter's. Logs carry ids, codes and exception type names
/// only (ADR-015, ADR-044).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EvaluateActionJobHandler"/> (the background path, which
/// records a run row and is reached by a queue), <c>EventDueAssigneeWrite</c> (one field, as the caller). (2) Extension: the job evaluates inside
/// a run record and cannot answer a request, and nothing before this evaluated without writing; the few lines of evaluation (facts, index,
/// <see cref="Evaluator"/>) are repeated here rather than pulled out of the job (401's file, in review by another session); the executor is reused
/// whole. (3) Cost of doing nothing: users wait on a background job for the Tasks of an Action they just recorded (FR-16).</para>
/// </remarks>
internal sealed class InteractiveRulesService
{
    /// <summary>The pass key of an interactive evaluation of an Action (the run id of a commit).</summary>
    public const string PassKey = "interactive";

    /// <summary>The check's own list (task 405h), which holds the Action's type code and base date.</summary>
    private static readonly string[] ActionColumns = Execution.EngineRowSeal.ReadColumns;

    /// <summary>
    /// The only right source today (review F1, option 2): every commit is refused (<see cref="InteractiveCodes.CommitUnavailable"/>). The
    /// <c>sprk_event</c> Action row now carries a right link (<c>sprk_regardingipright</c>), but a person can write it, so it never decides alone;
    /// the Action's own right is the one its intact evaluate run recorded (<c>ActionPlanEvaluator.CheckRightAsync</c>), wired only under the
    /// preconditions <c>RightSourceWiringGuardTests</c> lists.
    /// </summary>
    internal static ActionRightSource NoActionRightSource { get; } = (_, _, _) => Task.FromResult(ActionRightCheck.Unavailable);

    /// <summary>
    /// The source <see cref="CommitAsync"/> asks before it reads or writes anything. Production never sets it (not wired until the preconditions in <c>RightSourceWiringGuardTests</c> are met);
    /// the tests set it to drive the executor and run-record path, which option 1 enables in production by replacing this source.
    /// </summary>
    internal ActionRightSource RightSource { get; init; } = NoActionRightSource;

    private readonly IGenericEntityService _entities;
    private readonly IFactResolver _facts;
    private readonly RuleStore _store;
    private readonly IPlanExecutor _executor;
    private readonly RunRecorder _runs;
    private readonly TimeProvider _time;
    private readonly ILogger<InteractiveRulesService> _logger;
    private readonly DocketingRunSettingsLoader? _settings;
    private readonly UpdateFieldHandler? _fields;
    private readonly ICallerSystemUserResolver? _callers;

    public InteractiveRulesService(
        IGenericEntityService entities,
        IFactResolver facts,
        RuleStore store,
        IPlanExecutor executor,
        RunRecorder runs,
        TimeProvider time,
        ILogger<InteractiveRulesService> logger,
        DocketingRunSettingsLoader? settings = null,
        UpdateFieldHandler? fields = null,
        ICallerSystemUserResolver? callers = null)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _facts = facts ?? throw new ArgumentNullException(nameof(facts));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _settings = settings;
        _fields = fields;
        _callers = callers;
    }

    /// <summary>Evaluates the Action and explains every intent. Writes nothing.</summary>
    public async Task<InteractiveResult<InteractivePreviewResponse>> PreviewAsync(
        Guid actionId, InteractivePreviewRequest? request, ClaimsPrincipal user, CancellationToken ct)
    {
        var evaluated = await EvaluateAsync(actionId, request?.RightId, request?.FamilyId, request?.AsOfDate, user, ct).ConfigureAwait(false);
        if (evaluated.Refusal is { } refusal)
            return InteractiveResult<InteractivePreviewResponse>.Refused(refusal);

        var plan = evaluated.Value!.Plan;
        var notShown = await MayReadStatusAsync(request!.RightId, user, ct).ConfigureAwait(false) ? null : RightStatusFacts.Names;
        var views = new List<InteractiveIntentView>(plan.Intents.Count);
        try
        {
            foreach (var intent in plan.Intents)
            {
                views.Add(new InteractiveIntentView(
                    intent.IntentId,
                    intent.Kind.ToString(),
                    intent.Gate.ToString(),
                    intent.Rule.RuleKey,
                    intent.Rule.Version,
                    (intent as CreateTaskIntent)?.TypeCode,
                    string.IsNullOrEmpty(intent.MemberKey) ? null : intent.MemberKey,
                    RuleExplainer.ExplainIntent(intent, intent.Rule.Assurance, plan.Release, notShown),
                    IsoDate(DueDateOf(intent)),
                    IsoDate((intent as CreateTaskIntent)?.FinalDueDate),
                    (intent as CreateTaskIntent)?.Alternative?.ToString()));
            }
        }
        catch (ExplanationException)
        {
            // An intent is never shown or applied without its explanation and tier: refuse the whole preview (fail closed).
            _logger.LogWarning("[RULES-INTERACTIVE] action {ActionId}: a rule of the plan has no assurance tier, so it cannot be explained.", actionId);
            return InteractiveResult<InteractivePreviewResponse>.Refused(Refusal(
                StatusCodes.Status422UnprocessableEntity, InteractiveCodes.ExplanationUnavailable, "The plan cannot be explained, so it is not shown."));
        }

        // The constant notice comes first on EVERY preview, whatever the caller can see (uac-r2 pre-master route pass): never conditional.
        var diagnostics = new List<InteractiveDiagnosticView> { InteractiveDiagnosticView.CallerScopedFacts };
        foreach (var d in plan.Diagnostics)
        {
            var missing = notShown is null ? d.MissingFacts : [.. d.MissingFacts.Where(fact => !notShown.Contains(fact))];
            var aboutStatus = d.Kind == PlanDiagnosticKind.NotStarted || missing.Count < d.MissingFacts.Count && missing.Count == 0;
            if (notShown is null || !aboutStatus)
                diagnostics.Add(new InteractiveDiagnosticView(d.Kind.ToString(), d.RuleKey, d.MemberKey, missing));
        }

        return InteractiveResult<InteractivePreviewResponse>.Ok(new InteractivePreviewResponse(
            evaluated.Value.Hash, evaluated.Value.AsOfText, plan.Release, plan.EngineVersion, views, diagnostics));
    }

    /// <summary>
    /// Whether <paramref name="user"/> may read the status columns of a right: the preview's explanation follows the caller's rights on them. Asked once
    /// for a preview, whatever the plan holds. False too when it cannot be told who they are or what they may read.
    /// </summary>
    private async Task<bool> MayReadStatusAsync(Guid rightId, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            var caller = _callers is null ? null : await _callers.ResolveAsync(user, ct).ConfigureAwait(false);
            if (caller is { IsResolved: true } && Guid.TryParse(caller.SystemUserId, out var person))
                return await RightStatusFacts.MayReadAsync(_entities, person, rightId, _logger, ct).ConfigureAwait(false) == true;
            _logger.LogWarning("[RULES-INTERACTIVE] right {RightId}: the caller of the preview is not known ({Reason}).", rightId, caller?.UnresolvedReason ?? "no_resolver");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-INTERACTIVE] right {RightId}: the caller of the preview could not be looked up ({ExceptionType}).", rightId, ex.GetType().Name);
        }

        return false;
    }

    /// <summary>Executes the plan the user previewed (the same hash), or refuses it as stale.</summary>
    public async Task<InteractiveResult<InteractiveCommitResponse>> CommitAsync(
        Guid actionId, InteractiveCommitRequest? request, ClaimsPrincipal user, string correlationId, CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.PlanHash) || !PlanHashShape(request.PlanHash))
        {
            return InteractiveResult<InteractiveCommitResponse>.Refused(Refusal(
                StatusCodes.Status400BadRequest, InteractiveCodes.InvalidRequest, "The request needs a rightId and the planHash of the preview."));
        }

        if (!RequestShape(actionId, request.RightId, request.FamilyId))
        {
            return InteractiveResult<InteractiveCommitResponse>.Refused(Refusal(
                StatusCodes.Status400BadRequest, InteractiveCodes.InvalidRequest, "The request needs a rightId (and, if given, a familyId)."));
        }

        // Task 405h: the rows this commit meets and does not use, counted in its run.
        using var refusals = EngineSealRefusals.Begin((row, token) =>
            (_fields ?? throw new InvalidOperationException("No field-write path is registered here.")).HeldSecureAsync(row, token));

        // Review F1: the right named in the body drives the facts read and the run id, so it must be the Action's own right. Asked before anything
        // is read, evaluated or written; the route filter (the caller's Write on the Action) has already answered 403 or the uniform 404.
        if (await CheckActionRightAsync(actionId, request.RightId, ct).ConfigureAwait(false) is { } rightRefusal)
            return InteractiveResult<InteractiveCommitResponse>.Refused(rightRefusal);

        var evaluated = await EvaluateAsync(actionId, request.RightId, request.FamilyId, request.AsOfDate, user, ct).ConfigureAwait(false);
        if (evaluated.Refusal is { } refusal)
            return InteractiveResult<InteractiveCommitResponse>.Refused(refusal);

        var current = evaluated.Value!;

        // uac-r2 pre-master ruling (2026-12-13): a plan evaluated over the development-only synthetic portfolio is never applied by a person's commit.
        // Asked before the run is recorded or anything is executed (RecordAndExecuteAsync is the only writer); the preview still shows it.
        if (current.SyntheticFacts)
        {
            _logger.LogWarning("[RULES-INTERACTIVE] action {ActionId}: the facts are synthetic; nothing was committed.", actionId);
            return InteractiveResult<InteractiveCommitResponse>.Refused(Refusal(
                StatusCodes.Status422UnprocessableEntity, InteractiveCodes.SyntheticFacts,
                "The plan was evaluated over synthetic facts, so it is not applied."));
        }

        if (!string.Equals(current.Hash, request.PlanHash, StringComparison.Ordinal))
        {
            // The plan changed since the preview: nothing is executed. The new hash is not returned (preview again).
            _logger.LogInformation("[RULES-INTERACTIVE] action {ActionId}: the previewed plan is stale; nothing was committed.", actionId);
            return InteractiveResult<InteractiveCommitResponse>.Refused(Refusal(
                StatusCodes.Status409Conflict, InteractiveCodes.StalePreview, "The plan has changed since it was previewed. Preview again."));
        }

        var plan = current.Plan;
        if (plan.Intents.Count == 0)
            return InteractiveResult<InteractiveCommitResponse>.Ok(new InteractiveCommitResponse(current.Hash, []));

        // Task 405n (uac-r2 ruling 2b): refused whole and before the run is recorded, so no part of the plan is left half applied.
        if (RenewalInputsReader.HasRenewalPart(plan))
        {
            _logger.LogInformation("[RULES-INTERACTIVE] action {ActionId}: the plan has a renewal part; nothing was committed.", actionId);
            return InteractiveResult<InteractiveCommitResponse>.Refused(Refusal(
                StatusCodes.Status422UnprocessableEntity, InteractiveCodes.RenewalNotCommitted,
                "This plan has a renewal part, which only the background evaluation can apply. Nothing was applied."));
        }

        var executed = await RecordAndExecuteAsync(actionId, request, current, correlationId, ct).ConfigureAwait(false);
        if (executed.Refusal is { } runRefusal)
            return InteractiveResult<InteractiveCommitResponse>.Refused(runRefusal);

        var execution = executed.Value!;
        if (execution.State != PlanExecutionState.Executed)
        {
            // Failed (the executor keeps its own partial state; every claim is idempotent, so committing again finishes it) or not executed.
            _logger.LogWarning("[RULES-INTERACTIVE] action {ActionId}: the commit did not finish ({Code}).", actionId, execution.Code);
            return InteractiveResult<InteractiveCommitResponse>.Refused(new InteractiveRefusal(
                StatusCodes.Status503ServiceUnavailable, InteractiveCodes.CommitIncomplete, "The plan was not fully applied. Commit again to finish it.", execution.Code));
        }

        var intents = (execution.Intents ?? [])
            .Select(i => new InteractiveCommittedIntent(i.IntentId, i.Kind, i.Gate, i.State, i.Code, i.EventId))
            .ToList();
        return InteractiveResult<InteractiveCommitResponse>.Ok(new InteractiveCommitResponse(current.Hash, intents));
    }

    /// <summary>
    /// Review F1: null when the server confirms the right the commit names is the Action's own; otherwise the refusal. Unavailable (today, always)
    /// is <see cref="InteractiveCodes.CommitUnavailable"/>; a mismatch is the uniform not-found. Nothing is executed, recorded or written.
    /// </summary>
    private async Task<InteractiveRefusal?> CheckActionRightAsync(Guid actionId, Guid rightId, CancellationToken ct)
    {
        switch (await RightSource(actionId, rightId, ct).ConfigureAwait(false))
        {
            case ActionRightCheck.Matches:
                return null;
            case ActionRightCheck.Mismatch:
                _logger.LogWarning("[RULES-INTERACTIVE] action {ActionId}: the commit names a right that is not the Action's; nothing was committed.", actionId);
                return InteractiveRefusal.NotFound;
            default:
                _logger.LogInformation("[RULES-INTERACTIVE] action {ActionId}: the Action's right cannot be derived on the server; the commit is refused.", actionId);
                return new InteractiveRefusal(StatusCodes.Status503ServiceUnavailable, InteractiveCodes.CommitUnavailable,
                    "Committing from a preview is not available yet: the Action's right cannot be confirmed. The background evaluation applies the plan.");
        }
    }

    /// <summary>The ids a request must carry: an Action, a right, and no empty family.</summary>
    private static bool RequestShape(Guid actionId, Guid? rightId, Guid? familyId) =>
        actionId != Guid.Empty && rightId is { } right && right != Guid.Empty && familyId != Guid.Empty;

    private sealed record Evaluated(
        OutcomePlan Plan, string Hash, string AsOfText, string ReleaseId, string ReleaseContentHash, string TypeCode, Instant EvaluatedAt,
        Sprk.Bff.Api.Services.Rules.Facts.FactSnapshot Facts, bool SyntheticFacts, IReadOnlyDictionary<string, string> OfficeZones);

    /// <summary>
    /// Review F4 (NFR-07): records the interactive run through the one run recorder, exactly as the background job does
    /// (<see cref="EvaluateActionJobHandler"/>: the run row is created InProgress and owned over the Action, the plan, its hash, the release, the
    /// settings version and the execution-started marker are written BEFORE any effect, then the terminal status), and hands the plan to the
    /// executor under that run's id, so every row the commit writes is stamped with the id of a run row that records the plan that wrote it.
    /// </summary>
    /// <remarks>
    /// <para><b>One plan per run.</b> The run id is deterministic over the Action, the right and <see cref="PassKey"/> (no as-of, no hash), so the run
    /// records one plan. A commit of the plan already recorded executes it again (the claims are idempotent: nothing new is created) and leaves a
    /// complete run as it is. A commit of ANOTHER plan once the recorded one began executing, a commit for another as-of date, a run row that is not
    /// this application's own (marked tampered, as the job marks it) and a run another commit is writing are all
    /// <see cref="InteractiveCodes.RunConflict"/>: nothing is executed.</para>
    /// <para><b>A commit that does not finish</b> (the executor failed, or did not execute) leaves the run InProgress with its code, so the next commit
    /// takes it up and finishes the same plan (the job's retry shape). A run write that faults propagates (a 500); the run stays InProgress and the
    /// next commit of the same plan finishes it.</para>
    /// </remarks>
    private async Task<(PlanExecutionResult? Value, InteractiveRefusal? Refusal)> RecordAndExecuteAsync(
        Guid actionId, InteractiveCommitRequest request, Evaluated current, string correlationId, CancellationToken ct)
    {
        var right = request.RightId;
        var runId = RunRecorder.RunIdFor(actionId, right, PassKey);

        // The settings version in force is recorded on the run, as the job records it (uac-r2 pass 1, 418b); "none" only when no settings
        // service is registered. Settings that cannot be read stop the commit before the run is written. The gates of that version are not
        // applied on this path yet: the executor was resolved with the service (known limit K1, a precondition of enabling commit).
        string settingsVersion;
        try
        {
            settingsVersion = _settings is null
                ? EvaluateActionJobHandler.UnversionedSettings
                : await _settings.CurrentVersionAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-INTERACTIVE] action {ActionId}: the docketing settings could not be read ({ExceptionType}); nothing was committed.",
                actionId, ex.GetType().Name);
            return (null, new InteractiveRefusal(StatusCodes.Status503ServiceUnavailable, InteractiveCodes.RunUnavailable,
                "The docketing settings cannot be read now. Try again.", EvaluateActionJobHandler.SettingsUnavailableCode));
        }

        var seed = new RulesRunState
        {
            RunId = runId,
            ActionEventId = actionId,
            RightId = right,
            FamilyId = request.FamilyId,
            PassKey = PassKey,
            ActionTypeCode = current.TypeCode,
            AsOf = current.AsOfText,
            EvaluatedAt = RulesRunState.FormatInstant(current.EvaluatedAt),
        };

        RunStart start;
        try
        {
            // asOfFromJob: the commit names its as-of (the preview's), so a run recorded for another date is refused, never reused.
            start = await _runs.StartAsync(seed, correlationId, asOfFromJob: true, ct).ConfigureAwait(false);
        }
        catch (RulesRunOwnerRefusedException refused)
        {
            _logger.LogWarning("[RULES-INTERACTIVE] action {ActionId}: run {RunId} has no owner ({ReasonCode}); nothing was committed.", actionId, runId, refused.RefusalCode);
            return (null, new InteractiveRefusal(StatusCodes.Status503ServiceUnavailable, InteractiveCodes.RunUnavailable, "The run cannot be recorded now. Try again.", refused.RefusalCode));
        }
        catch (RulesRunRefusedException refused)
        {
            return (null, await RunRefusedAsync(actionId, seed, refused, ct).ConfigureAwait(false));
        }

        var state = start.State;
        var recordedAnother = state.Execution is not null && !string.Equals(state.PlanHash, current.Hash, StringComparison.Ordinal);
        if (recordedAnother)
        {
            _logger.LogWarning("[RULES-INTERACTIVE] action {ActionId}: run {RunId} already recorded another plan; nothing was committed.", actionId, runId);
            return (null, RunConflict());
        }

        // A run that began executing keeps the version it recorded; a new one records the version in force now.
        var runSettingsVersion = state.Execution is not null && !string.IsNullOrEmpty(state.SettingsVersion) ? state.SettingsVersion : settingsVersion;
        var request0 = new PlanExecutionRequest(
            runId, actionId, right, request.FamilyId, current.ReleaseId, runSettingsVersion, correlationId, current.Plan,
            OfficeZones: current.OfficeZones, // task 411-pre: the calendars of the release this plan was evaluated under
            Caller: null); // task 405n: this plan's facts were read as the user, so the executor writes no renewal part from it (uac-r2 ruling 2b)

        if (RunRecorder.IsComplete(start.PriorStatus))
        {
            // The recorded plan, committed again: the claims find every row this run holds and create nothing new. The run is left as it is.
            return (await ExecuteAsync(request0, ct).ConfigureAwait(false), null);
        }

        // #4382: a commit that took up a run whose execution began resumes that stored plan (its hash is this plan's: checked above).
        var resumesStoredPlan = RunRecorder.ExecutionBegan(state);
        try
        {
            if (state.Execution is null)
            {
                // A new run, or one whose earlier commit stopped before execution: this commit's result, never an earlier one's.
                state.ResetForAttempt();
                state.ActionTypeCode = current.TypeCode;
                state.FactSource = current.Facts.Source.ToString();
                state.FactContractVersion = current.Facts.ContractVersion;
                state.UnknownFacts = current.Facts.UnknownFacts.ToList() is { Count: > 0 } unknown ? unknown : null;
                state.SettingsVersion = runSettingsVersion;
                state.ReleaseId = current.ReleaseId;
                state.ReleaseContentHash = current.ReleaseContentHash;
                state.EngineVersion = EvaluateActionJobHandler.EngineVersion;
                state.PlanHash = current.Hash;
                state.PlanStored = true;
                using (var planDocument = JsonDocument.Parse(PlanJson.Canonical(current.Plan)))
                {
                    state.Plan = planDocument.RootElement.Clone();
                }

                // The development-only synthetic portfolio says so, first and as a review item (the job's diagnostic, the same cap).
                var diagnostics = RunDiagnostics.From(current.Plan);
                if (current.SyntheticFacts)
                    diagnostics = [RunDiagnostics.SyntheticFacts(), .. diagnostics];
                state.Diagnostics = RunDiagnostics.Capped(diagnostics, out var truncated);
                state.DiagnosticsTruncated = truncated;
            }

            state.ErrorCode = null;
            state.Execution = new RunExecution(EvaluateActionJobHandler.ExecutionStarted);
            await EngineSealRefusals.CountAsync(state, _logger, ct).ConfigureAwait(false);
            _ = state.Serialize();
            if (!state.PlanStored)
            {
                state.Execution = null;
                state.Status = RulesRunStatus.Failed;
                state.ErrorCode = EvaluateActionJobHandler.PlanTooLargeCode;
                await _runs.FinishAsync(state, ct).ConfigureAwait(false);
                _logger.LogError("[RULES-INTERACTIVE] action {ActionId}: the plan does not fit run {RunId}; it is not executed.", actionId, runId);
                return (null, Refusal(StatusCodes.Status422UnprocessableEntity, InteractiveCodes.PlanTooLarge, "The plan is too large to record, so it is not applied."));
            }

            // Written before any effect (the job's order). A run another commit completed, failed or (#4382) began executing meanwhile is not
            // executed by this one.
            if (await _runs.NoteExecutionStartedAsync(state, resumesStoredPlan, ct).ConfigureAwait(false) == RunWriteOutcome.Superseded)
                return (null, RunConflict());

            var result = await ExecuteAsync(request0, ct).ConfigureAwait(false);
            state.Execution = new RunExecution(result.State.ToString(), result.Code, result.Intents);
            state.Diagnostics = RunDiagnostics.WithExecution(state.Diagnostics, result.Intents, state.RenewalInputs, result.Reviews, out var leftOut);
            state.DiagnosticsTruncated |= leftOut;
            if (result.State == PlanExecutionState.Executed)
            {
                state.Status = RunDiagnostics.StatusOf(state.Diagnostics ?? []);
                state.ErrorCode = null;
                await _runs.FinishAsync(state, ct).ConfigureAwait(false);
            }
            else
            {
                // Left open with the code: the next commit of this plan takes the run up and finishes it.
                await _runs.NoteAttemptFailureAsync(state, result.Code ?? "rules.exec.not_executed", ct).ConfigureAwait(false);
            }

            return (result, null);
        }
        catch (RulesRunRefusedException refused)
        {
            return (null, await RunRefusedAsync(actionId, seed, refused, ct).ConfigureAwait(false));
        }
    }

    /// <summary>The executor, as the job calls it: an exception is a failed execution with a stable code, never an escape (cancellation aside).</summary>
    private async Task<PlanExecutionResult> ExecuteAsync(PlanExecutionRequest request, CancellationToken ct)
    {
        try
        {
            return await _executor.ExecuteAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-INTERACTIVE] run {RunId}: the executor faulted ({ExceptionType}).", request.RunId, ex.GetType().Name);
            return new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.fault");
        }
    }

    /// <summary>A run row the recorder refused (uac-r2 access review F1): marked tampered when it is to be (as the job marks it); nothing executed.</summary>
    private async Task<InteractiveRefusal> RunRefusedAsync(Guid actionId, RulesRunState seed, RulesRunRefusedException refused, CancellationToken ct)
    {
        _logger.LogWarning("[RULES-INTERACTIVE] action {ActionId}: run {RunId} refused ({Code}, {Reason}); nothing was committed.", actionId, refused.RunId, refused.Code, refused.Reason);
        if (refused.MarkFailed)
        {
            try
            {
                await _runs.MarkTamperedAsync(seed, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("[RULES-INTERACTIVE] run {RunId}: the refusal could not be written ({ExceptionType}).", refused.RunId, ex.GetType().Name);
            }
        }

        return new InteractiveRefusal(StatusCodes.Status409Conflict, InteractiveCodes.RunConflict, "The Action's run record cannot take this commit.", refused.Code);
    }

    private static InteractiveRefusal RunConflict() =>
        Refusal(StatusCodes.Status409Conflict, InteractiveCodes.RunConflict, "The Action's run record cannot take this commit. Preview again.");

    private async Task<(Evaluated? Value, InteractiveRefusal? Refusal)> EvaluateAsync(
        Guid actionId, Guid? rightId, Guid? familyId, string? asOfDate, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!RequestShape(actionId, rightId, familyId) || rightId is not { } right)
        {
            return (null, Refusal(StatusCodes.Status400BadRequest, InteractiveCodes.InvalidRequest, "The request needs a rightId (and, if given, a familyId)."));
        }

        var now = _time.GetUtcNow();
        LocalDate asOf;
        if (asOfDate is null)
        {
            asOf = Instant.FromDateTimeOffset(now).InUtc().Date;
        }
        else
        {
            var parsed = LocalDatePattern.Iso.Parse(asOfDate);
            if (!parsed.Success || asOfDate.Length != 10)
                return (null, Refusal(StatusCodes.Status400BadRequest, InteractiveCodes.InvalidRequest, "The asOfDate must be yyyy-MM-dd."));
            asOf = parsed.Value;
        }

        // 1. The Action's type and base date. The route filter already established the caller's Write on it; the columns are read app-only. Task 405h:
        // an engine Action is evaluated only when it is verified.
        LocalDate? baseDate = null;
        string? typeCode = null;
        try
        {
            var row = await _entities.RetrieveAsync(RunRecorder.ActionEntity, actionId, ActionColumns, ct).ConfigureAwait(false);
            if (await EvaluateActionJobHandler.EngineActionRefusalAsync(_entities, row, _logger, "interactive evaluation", ct).ConfigureAwait(false) is { } unverified)
            {
                return (null, Refusal(StatusCodes.Status422UnprocessableEntity, unverified, "The Action's rules marking could not be verified, so it cannot be evaluated here."));
            }

            typeCode = row.GetAttributeValue<string>("sprk_eventtypecode")?.Trim();
            var date = row.GetAttributeValue<DateTime?>("sprk_basedate");

            // A date-only column: its calendar date as stored, never converted through a time zone.
            baseDate = date is { } d ? new LocalDate(d.Year, d.Month, d.Day) : null;
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return (null, InteractiveRefusal.NotFound); // deleted between the filter and here: the uniform answer
        }

        if (string.IsNullOrWhiteSpace(typeCode) || baseDate is not { } base0)
        {
            return (null, Refusal(StatusCodes.Status422UnprocessableEntity, InteractiveCodes.ActionIncomplete, "The Action has no type or base date to evaluate."));
        }

        // 2. The facts, as the caller: a right they cannot read is not found (the same answer as one that does not exist).
        var evaluatedAt = Instant.FromDateTimeOffset(now);
        FactResolution facts;
        try
        {
            facts = await _facts.ResolveAsync(new FactRequest
            {
                RightId = right,
                AsOf = evaluatedAt,
                Caller = FactCaller.ForUser(user),
                FamilyId = familyId,
                ActionId = actionId.ToString("D", CultureInfo.InvariantCulture),
            }, ct).ConfigureAwait(false);
        }
        catch (FactContractVersionException)
        {
            return (null, new InteractiveRefusal(StatusCodes.Status503ServiceUnavailable, InteractiveCodes.FactsContractVersion, "The fact source cannot be read by this build."));
        }
        catch (IpFamilyUnreadException)
        {
            // Only for a caller who may read the right and its family; anyone else was answered "not found" before the family was read.
            return (null, new InteractiveRefusal(StatusCodes.Status503ServiceUnavailable, InteractiveCodes.FamilyUnreadable, "The right's family cannot be read now. Try again."));
        }

        if (facts.Snapshot is not { } snapshot)
            return (null, InteractiveRefusal.NotFound);

        // 3. The compiled index of the applied release (cached by the store).
        var load = await _store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, ct).ConfigureAwait(false);
        if (load.State != RuleStoreLoadState.Loaded || load.Index is not { } index)
        {
            return (null, new InteractiveRefusal(StatusCodes.Status503ServiceUnavailable, InteractiveCodes.ReleaseUnavailable, "No rules release is available.",
                load.State switch
                {
                    RuleStoreLoadState.NoRelease => "rules.release.none",
                    RuleStoreLoadState.Pending => "rules.release.pending",
                    _ => load.ErrorCode ?? "rules.release.unavailable",
                }));
        }

        // 4. Evaluate with the rules this Action can reach (the same plan as with every rule), as the job does.
        var content = index.Content;
        OutcomePlan plan;
        try
        {
            plan = Evaluator.Evaluate(new EvaluationContext
            {
                Action = new EvaluationAction { ActionId = actionId.ToString("D", CultureInfo.InvariantCulture), TypeCode = typeCode!, BaseDate = base0 },
                Facts = snapshot.Facts,
                Rules = index.RulesForAction(typeCode!, []),
                Calendars = content.Calendars,
                Parameters = content.Parameters,
                Catalog = content.Catalog,
                Settings = new EvaluationSettings { EngineVersion = EvaluateActionJobHandler.EngineVersion, Release = content.ReleaseId },
                AsOf = asOf,
                CalendarKnownAt = evaluatedAt,
                // Task 411c R3 (uac-r2 ruling 1, revised to (c), 2026-12-15): preview and commit both evaluate with no open blocks. This is the
                // person's path, so it never reads the engine's app-only open blocks; closes and remedies of earlier blocks are left to the
                // background evaluate job. Pinned by EngineOpenBlockReaderGuardTests; any change here goes back to uac-r2.
                OpenBlocks = [],
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-INTERACTIVE] action {ActionId}: the evaluator faulted ({ExceptionType}).", actionId, ex.GetType().Name);
            return (null, Refusal(StatusCodes.Status500InternalServerError, InteractiveCodes.EngineFault, "The plan could not be evaluated."));
        }

        var synthetic = _facts is FactResolverSelector { Source: FactSource.Synthetic } || snapshot.Source == FactSource.Synthetic;
        return (new Evaluated(plan, PlanJson.Hash(plan), LocalDatePattern.Iso.Format(asOf), content.ReleaseId, index.Key.ContentHash, typeCode!, evaluatedAt,
            snapshot, synthetic, PlanExecutionRequest.OfficeZonesOf(content.Calendars)), null);
    }

    private static InteractiveRefusal Refusal(int status, string code, string detail) => new(status, code, detail);

    /// <summary>The due date an intent plans: a CreateTask's due date, or a renewal period's; null for any other intent.</summary>
    private static LocalDate? DueDateOf(PlanIntent intent) => intent switch
    {
        CreateTaskIntent task => task.DueDate,
        RaiseRenewalIntent renewal => renewal.DueDate,
        _ => null,
    };

    /// <summary>A calendar date in canonical ISO form (<c>yyyy-MM-dd</c>, invariant); null when there is none.</summary>
    private static string? IsoDate(LocalDate? date) => date is { } d ? LocalDatePattern.Iso.Format(d) : null;

    /// <summary>The shape of a plan hash: <c>sha256:</c> and 64 lowercase hex digits. A malformed one is a 400, not a stale preview.</summary>
    private static bool PlanHashShape(string hash) =>
        hash.Length == 71 && hash.StartsWith("sha256:", StringComparison.Ordinal)
        && hash.AsSpan(7).IndexOfAnyExcept("0123456789abcdef") < 0;
}
