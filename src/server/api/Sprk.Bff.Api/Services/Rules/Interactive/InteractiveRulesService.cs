using System.Globalization;
using System.Security.Claims;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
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

    private static readonly string[] ActionColumns = ["sprk_eventtypecode", "sprk_basedate"];

    private readonly IGenericEntityService _entities;
    private readonly IFactResolver _facts;
    private readonly RuleStore _store;
    private readonly IPlanExecutor _executor;
    private readonly TimeProvider _time;
    private readonly ILogger<InteractiveRulesService> _logger;

    public InteractiveRulesService(
        IGenericEntityService entities,
        IFactResolver facts,
        RuleStore store,
        IPlanExecutor executor,
        TimeProvider time,
        ILogger<InteractiveRulesService> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _facts = facts ?? throw new ArgumentNullException(nameof(facts));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Evaluates the Action and explains every intent. Writes nothing.</summary>
    public async Task<InteractiveResult<InteractivePreviewResponse>> PreviewAsync(
        Guid actionId, InteractivePreviewRequest? request, ClaimsPrincipal user, CancellationToken ct)
    {
        var evaluated = await EvaluateAsync(actionId, request?.RightId, request?.FamilyId, request?.AsOfDate, user, ct).ConfigureAwait(false);
        if (evaluated.Refusal is { } refusal)
            return InteractiveResult<InteractivePreviewResponse>.Refused(refusal);

        var plan = evaluated.Value!.Plan;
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
                    RuleExplainer.ExplainIntent(intent, intent.Rule.Assurance, plan.Release)));
            }
        }
        catch (ExplanationException)
        {
            // An intent is never shown or applied without its explanation and tier: refuse the whole preview (fail closed).
            _logger.LogWarning("[RULES-INTERACTIVE] action {ActionId}: a rule of the plan has no assurance tier, so it cannot be explained.", actionId);
            return InteractiveResult<InteractivePreviewResponse>.Refused(Refusal(
                StatusCodes.Status422UnprocessableEntity, InteractiveCodes.ExplanationUnavailable, "The plan cannot be explained, so it is not shown."));
        }

        var diagnostics = plan.Diagnostics
            .Select(d => new InteractiveDiagnosticView(d.Kind.ToString(), d.RuleKey, d.MemberKey, d.MissingFacts))
            .ToList();

        return InteractiveResult<InteractivePreviewResponse>.Ok(new InteractivePreviewResponse(
            evaluated.Value.Hash, evaluated.Value.AsOfText, plan.Release, plan.EngineVersion, views, diagnostics));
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

        var evaluated = await EvaluateAsync(actionId, request.RightId, request.FamilyId, request.AsOfDate, user, ct).ConfigureAwait(false);
        if (evaluated.Refusal is { } refusal)
            return InteractiveResult<InteractiveCommitResponse>.Refused(refusal);

        var current = evaluated.Value!;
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

        var execution = await _executor.ExecuteAsync(new PlanExecutionRequest(
            RunRecorder.RunIdFor(actionId, request.RightId, PassKey),
            actionId,
            request.RightId,
            request.FamilyId,
            current.ReleaseId,
            EvaluateActionJobHandler.UnversionedSettings,
            correlationId,
            plan), ct).ConfigureAwait(false);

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

    private sealed record Evaluated(OutcomePlan Plan, string Hash, string AsOfText, string ReleaseId);

    private async Task<(Evaluated? Value, InteractiveRefusal? Refusal)> EvaluateAsync(
        Guid actionId, Guid? rightId, Guid? familyId, string? asOfDate, ClaimsPrincipal user, CancellationToken ct)
    {
        if (actionId == Guid.Empty || rightId is not { } right || right == Guid.Empty || familyId == Guid.Empty)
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

        // 1. The Action's type and base date. The route filter already established the caller's Write on it; the two columns are read app-only.
        LocalDate? baseDate = null;
        string? typeCode = null;
        try
        {
            var row = await _entities.RetrieveAsync(RunRecorder.ActionEntity, actionId, ActionColumns, ct).ConfigureAwait(false);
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
                    _ => "rules.release.unavailable",
                }));
        }

        // 4. Evaluate: every rule of the release goes in (the evaluator selects versions and applies scope itself), as the job does.
        var content = index.Content;
        OutcomePlan plan;
        try
        {
            plan = Evaluator.Evaluate(new EvaluationContext
            {
                Action = new EvaluationAction { ActionId = actionId.ToString("D", CultureInfo.InvariantCulture), TypeCode = typeCode!, BaseDate = base0 },
                Facts = snapshot.Facts,
                Rules = content.Rules,
                Calendars = content.Calendars,
                Parameters = content.Parameters,
                Catalog = content.Catalog,
                Settings = new EvaluationSettings { EngineVersion = EvaluateActionJobHandler.EngineVersion, Release = content.ReleaseId },
                AsOf = asOf,
                CalendarKnownAt = evaluatedAt,
                OpenBlocks = [],
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-INTERACTIVE] action {ActionId}: the evaluator faulted ({ExceptionType}).", actionId, ex.GetType().Name);
            return (null, Refusal(StatusCodes.Status500InternalServerError, InteractiveCodes.EngineFault, "The plan could not be evaluated."));
        }

        return (new Evaluated(plan, PlanJson.Hash(plan), LocalDatePattern.Iso.Format(asOf), content.ReleaseId), null);
    }

    private static InteractiveRefusal Refusal(int status, string code, string detail) => new(status, code, detail);

    /// <summary>The shape of a plan hash: <c>sha256:</c> and 64 lowercase hex digits. A malformed one is a 400, not a stale preview.</summary>
    private static bool PlanHashShape(string hash) =>
        hash.Length == 71 && hash.StartsWith("sha256:", StringComparison.Ordinal)
        && hash.AsSpan(7).IndexOfAnyExcept("0123456789abcdef") < 0;
}
