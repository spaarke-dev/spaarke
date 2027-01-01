using System.Globalization;
using System.Security.Claims;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Timeline;

namespace Sprk.Bff.Api.Services.Rules.Interactive;

/// <summary>Why an interactive call ended without an answer: the HTTP status, the stable code and a fixed detail (ADR-019; no content, ADR-015).</summary>
/// <param name="Status">The HTTP status.</param>
/// <param name="ErrorCode">The stable code (<see cref="InteractiveCodes"/>).</param>
/// <param name="Detail">A fixed sentence; never built from rule, fact or document content.</param>
/// <param name="ReasonCode">The stable code of the part that refused, when there is one.</param>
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

/// <summary>The plan of an Action that need not exist yet, as the signed-in person would see it (<see cref="InteractiveRulesService.DraftAsync"/>).</summary>
/// <param name="Plan">The plan.</param>
/// <param name="Catalog">The catalog of the release it was made with.</param>
/// <param name="Rules">The rules it was made with.</param>
/// <param name="UnavailableFacts">The names of the facts the source could not give this person and of those a rule asked for and did not have, in one list that does not tell them apart.</param>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="InteractivePreviewResponse"/>, the explained text of a plan. (2) Extension: that one is a route's
/// answer, and <see cref="TaskChoices.Check"/> needs the plan itself. (3) Cost of doing nothing: a Task a person leaves out is checked against nothing.
/// </remarks>
internal sealed record DraftedPlan(OutcomePlan Plan, CatalogSet Catalog, IReadOnlyList<CompiledRule> Rules, IReadOnlyList<string> UnavailableFacts);

/// <summary>
/// The in-request path of the docketing rules engine (spaarke-rules-engine-r1 task 408; design 8.5; FR-16, NFR-02): evaluates one Action against the applied release
/// synchronously, as the signed-in person, and writes nothing. <see cref="PreviewAsync"/> explains each intent of a recorded Action; <see cref="DraftAsync"/> gives the plan of one
/// that is about to be recorded.
/// </summary>
/// <remarks>
/// <para><b>One engine, two paths.</b> The evaluation is the job's (<see cref="Evaluator"/> over the applied release's compiled index, facts from
/// <see cref="IFactResolver"/>). Nothing here writes a row or runs a plan: the background evaluation is the only one that does.</para>
/// <para><b>Identity (U-04, recorded in notes/task-408-interactive-endpoints.md).</b> The caller's rights are asked as the caller before this
/// service is reached (the preview: the route filter, Write on the Action) and the facts are read as the caller (<see cref="FactCaller.ForUser"/>: an
/// unreadable right is not found).</para>
/// <para><b>Status facts.</b> The preview's explanation follows the caller's rights on the status columns (<see cref="RightStatusFacts"/>), and so do its
/// diagnostics.</para>
/// <para><b>Open blocks</b> (task 408b-2). <see cref="DraftAsync"/> takes only blocks from the caller's own read of the right's events (<see cref="ActualEventReader"/>), so an Action that closes or adds
/// to what an earlier one opened is drafted from the same rows the person can open. A read that fails makes no draft; one with more rows than it takes makes a draft without them, which names a fact
/// that is not known. <see cref="PreviewAsync"/> evaluates with no open blocks. Neither uses the engine's own reader of them (<c>EngineOpenBlockReaderGuardTests</c>).</para>
/// <para><b>Absent records (uac-r2).</b> A right the caller cannot read, a right that does not exist and a family that does not hold the right
/// are one answer, <see cref="InteractiveRefusal.NotFound"/>, identical to the route filter's. Logs carry ids, codes and exception type names
/// only (ADR-015, ADR-044).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EvaluateActionJobHandler"/> (the background path, which
/// records a run row and is reached by a queue). (2) Extension: the job evaluates inside a run record and cannot answer a request; the few lines of
/// evaluation (facts, index, <see cref="Evaluator"/>) are repeated here rather than pulled out of the job. (3) Cost of doing nothing: nobody sees what
/// recording an Action will bring (FR-16).</para>
/// </remarks>
internal sealed class InteractiveRulesService
{
    /// <summary>
    /// A reserved pass key (<see cref="EvaluateActionJobHandler.IsReservedPassKey"/>). No run is recorded under it: it was the key of a route that is gone. It stays reserved, so a
    /// row that has it is never taken for a run of the evaluation job.
    /// </summary>
    public const string PassKey = "interactive";

    /// <summary>The check's own list (task 405h), which holds the Action's type code and base date.</summary>
    private static readonly string[] ActionColumns = Execution.EngineRowSeal.ReadColumns;

    /// <summary>The fact a rule asks for and does not have when a block's date is not known; also named when the open blocks are more than one read takes. The one signal for both.</summary>
    internal const string BlockFact = "block.baseDate";

    private readonly IGenericEntityService _entities;
    private readonly IFactResolver _facts;
    private readonly RuleStore _store;
    private readonly TimeProvider _time;
    private readonly ILogger<InteractiveRulesService> _logger;
    private readonly ICallerSystemUserResolver? _callers;
    private readonly ActualEventReader? _events;

    public InteractiveRulesService(
        IGenericEntityService entities,
        IFactResolver facts,
        RuleStore store,
        TimeProvider time,
        ILogger<InteractiveRulesService> logger,
        ICallerSystemUserResolver? callers = null,
        ActualEventReader? events = null)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _facts = facts ?? throw new ArgumentNullException(nameof(facts));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _callers = callers;
        _events = events;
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

    /// <summary>The ids a request must carry: an Action, a right, and no empty family.</summary>
    private static bool RequestShape(Guid actionId, Guid? rightId, Guid? familyId) =>
        actionId != Guid.Empty && rightId is { } right && right != Guid.Empty && familyId != Guid.Empty;

    /// <summary>
    /// The plan <paramref name="action"/> would have for <paramref name="rightId"/>, as <paramref name="user"/> would see it: the preview's own evaluation, of an Action that need not
    /// be recorded, with the open blocks the person can read. Nothing is read of the Action and nothing is written. The caller of this method has decided already that the person may record the Action.
    /// </summary>
    /// <param name="action">The Action: its id (<c>"D"</c>), type and base date, and for the closing of a Task what it is about.</param>
    /// <param name="rightId">The right it is about. One the person cannot read is <see cref="InteractiveRefusal.NotFound"/>.</param>
    /// <param name="user">The signed-in person.</param>
    /// <param name="ct">The cancellation token.</param>
    internal async Task<InteractiveResult<DraftedPlan>> DraftAsync(EvaluationAction action, Guid rightId, ClaimsPrincipal user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(user);
        if (!Guid.TryParseExact(action.ActionId, "D", out var actionId) || !RequestShape(actionId, rightId, null))
            throw new ArgumentException("A draft names its Action and its right by their ids.");

        var now = Instant.FromDateTimeOffset(_time.GetUtcNow());
        var (drafted, refusal) = await EvaluateAsCallerAsync(action, actionId, rightId, null, now.InUtc().Date, now, user, withOpenBlocks: true, ct).ConfigureAwait(false);
        return refusal is not null
            ? InteractiveResult<DraftedPlan>.Refused(refusal)
            : InteractiveResult<DraftedPlan>.Ok(drafted!);
    }

    private sealed record Evaluated(OutcomePlan Plan, string Hash, string AsOfText);

    /// <summary>The recorded Action's plan: the request's shape, the Action's own row, then <see cref="EvaluateAsCallerAsync"/>.</summary>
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

        var action = new EvaluationAction { ActionId = actionId.ToString("D", CultureInfo.InvariantCulture), TypeCode = typeCode!, BaseDate = base0 };
        var (evaluated, refusal) = await EvaluateAsCallerAsync(action, actionId, right, familyId, asOf, Instant.FromDateTimeOffset(now), user, withOpenBlocks: false, ct).ConfigureAwait(false);
        return evaluated is { } made
            ? (new Evaluated(made.Plan, PlanJson.Hash(made.Plan), LocalDatePattern.Iso.Format(asOf)), null)
            : (null, refusal);
    }

    /// <summary>
    /// What is open on the right, from the events the person can read: null blocks when it cannot be told now. <c>Whole</c> false: they are more than one read takes, and none is used.
    /// </summary>
    private async Task<(IReadOnlyList<OpenBlock>? Blocks, bool Whole)> OpenBlocksAsync(Guid right, Guid actionId, CancellationToken ct)
    {
        var read = _events is null ? null : await _events.ReadAsync([right], ct).ConfigureAwait(false);
        switch (read?.Outcome)
        {
            case ActualEventsOutcome.Ok:
                return (OpenBlocksOf(read.Events, actionId), true);
            case ActualEventsOutcome.TooLarge:
                return ([], false);
            default:
                _logger.LogWarning("[RULES-INTERACTIVE] right {RightId}: what is open on it could not be read ({Outcome}); no plan.", right, read?.Outcome.ToString() ?? "no_reader");
                return (null, false);
        }
    }

    /// <summary>
    /// The open blocks among <paramref name="events"/>, for a draft of <paramref name="actionId"/>. Only Tasks the application verified as the engine's of that right count, grouped as the timeline
    /// groups them. A block's date is that of the Action that created it, when the person can read that Action; a Task that was added to a block later has another Action and gives no date. What the
    /// drafted Action has created itself is not there, as in its evaluation.
    /// </summary>
    internal static IReadOnlyList<OpenBlock> OpenBlocksOf(IReadOnlyList<ActualEvent> events, Guid actionId)
    {
        ArgumentNullException.ThrowIfNull(events);
        static bool AddedLater(OpenBlockRow row) => row.MemberKey.StartsWith(row.BlockId + "/", StringComparison.Ordinal);

        var rows = events.Where(e => e.Verified == true).Select(TimelineService.BlockRowOf).OfType<OpenBlockRow>().ToList();
        var ofTheAction = rows.Where(r => r.CreatingActionId == actionId).ToList();
        var created = ofTheAction.Where(r => !AddedLater(r)).Select(r => r.BlockId).ToHashSet(StringComparer.Ordinal);
        var added = ofTheAction.Where(AddedLater).Select(r => r.MemberKey).ToHashSet(StringComparer.Ordinal);
        var dates = events.Where(e => e.Verified != false).ToDictionary(e => e.EventId, e => e.BaseDate);
        return
        [
            .. OpenBlockGrouping.Group(rows.Where(r => !created.Contains(r.BlockId)).Select(r => AddedLater(r) ? r with { CreatingActionId = null } : r), id => dates.GetValueOrDefault(id))
                .Select(block => new OpenBlock
                {
                    BlockId = block.BlockId,
                    RuleKey = block.RuleKey,
                    RuleVersion = block.RuleVersion,
                    BaseDate = block.BaseDate,
                    Members = [.. block.Members.Where(m => !added.Contains(m.MemberKey))],
                }),
        ];
    }

    /// <summary>
    /// The one evaluation of this service: the facts as the person, the applied release, the open blocks when <paramref name="withOpenBlocks"/>, the plan. Exactly one of the two answers is set.
    /// Writes nothing.
    /// </summary>
    private async Task<(DraftedPlan? Value, InteractiveRefusal? Refusal)> EvaluateAsCallerAsync(
        EvaluationAction action, Guid actionId, Guid right, Guid? familyId, LocalDate asOf, Instant evaluatedAt, ClaimsPrincipal user, bool withOpenBlocks,
        CancellationToken ct)
    {
        // 2. The facts, as the caller: a right they cannot read is not found (the same answer as one that does not exist).
        FactResolution facts;
        try
        {
            facts = await _facts.ResolveAsync(new FactRequest
            {
                RightId = right,
                AsOf = evaluatedAt,
                Caller = FactCaller.ForUser(user),
                FamilyId = familyId,
                ActionId = action.ActionId,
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

        // 4. What is open on the right, as the caller. A read that fails is never "nothing is open".
        var (openBlocks, whole) = withOpenBlocks ? await OpenBlocksAsync(right, actionId, ct).ConfigureAwait(false) : ([], true);
        if (openBlocks is null)
        {
            return (null, new InteractiveRefusal(StatusCodes.Status503ServiceUnavailable, InteractiveCodes.OpenBlocksUnavailable, "What is open on the right cannot be read now. Try again."));
        }

        // 5. Evaluate with the rules this Action can reach (the same plan as with every rule), as the job does.
        var content = index.Content;
        var rules = index.RulesForAction(action.TypeCode, openBlocks, []);
        OutcomePlan plan;
        try
        {
            plan = Evaluator.Evaluate(new EvaluationContext
            {
                Action = action,
                Facts = snapshot.Facts,
                Rules = rules,
                Calendars = content.Calendars,
                Parameters = content.Parameters,
                Catalog = content.Catalog,
                Settings = new EvaluationSettings { EngineVersion = EvaluateActionJobHandler.EngineVersion, Release = content.ReleaseId },
                AsOf = asOf,
                CalendarKnownAt = evaluatedAt,
                // Task 411c R3, changed by task 408b-2 (2026-12-30): this is the person's path, so it never uses the engine's app-only open blocks.
                // The person's draft uses only blocks from the caller's own read. Pinned by EngineOpenBlockReaderGuardTests; any change here goes back to uac-r2.
                OpenBlocks = openBlocks,
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-INTERACTIVE] action {ActionId}: the evaluator faulted ({ExceptionType}).", actionId, ex.GetType().Name);
            return (null, Refusal(StatusCodes.Status500InternalServerError, InteractiveCodes.EngineFault, "The plan could not be evaluated."));
        }

        // The source names a fact inside its document; the engine names the same fact under "asset".
        var unavailable = RenewalInputsRead.UnavailableIn(snapshot.Facts).Select(name => "asset." + name).Concat(plan.Diagnostics.SelectMany(d => d.MissingFacts))
            .Concat(whole ? [] : [BlockFact]);
        return (new DraftedPlan(plan, content.Catalog, rules, [.. unavailable.Distinct(StringComparer.Ordinal)]), null);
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
}
