using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>Event ids of the plan executor (task 405a: the rules execution range is 50530-50539; the evaluation range 50500-50519 is full).</summary>
internal static class RulesExecutionEvents
{
    /// <summary>A claim holder that is not verified like a run row was refused (counted; ids and code only).</summary>
    public static readonly EventId ClaimHolderUnverified = new(50530, nameof(ClaimHolderUnverified));
}

/// <summary>The stable codes of the executor (ADR-015). Each fits <c>sprk_processingjob.sprk_errorcode</c> (50 characters).</summary>
internal static class ExecutorCodes
{
    /// <summary>The intent's kind has no handler yet (tasks 403 to 407): held, nothing written.</summary>
    internal const string HandlerNotAvailable = "rules.exec.handler_not_available";

    /// <summary>The intent's kind is not in the closed set: the run fails.</summary>
    internal const string UnknownKind = "rules.exec.unknown_kind";

    /// <summary>Taking the claim faulted (a Dataverse fault): the run is retried.</summary>
    internal const string ClaimFault = "rules.exec.claim_fault";

    /// <summary>The handler faulted after the claim: compensated, the run is retried.</summary>
    internal const string HandlerFault = "rules.exec.handler_fault";

    /// <summary>Compensation itself faulted: the run is retried and the claim row may remain (reported).</summary>
    internal const string CompensationFault = "rules.exec.compensation_fault";

    /// <summary>The one server create refused the claim row for good.</summary>
    internal const string ClaimRefused = "rules.exec.claim_refused";

    /// <summary>Every executor code, for the length test.</summary>
    /// <summary>
    /// Task 405a (uac-r2 pass 1): the row holding an intent's claim is not verified like a run row (origin Engine, created and last modified by
    /// this application, <c>RunRecorder.IntegrityOf</c>). Refused: never counted as applied.
    /// </summary>
    internal const string ClaimHolderUnverified = "rules.exec.claim_holder_unverified";

    /// <summary>
    /// Task 405c: a Task that is planned already closed (<see cref="CreateTaskIntent.ClosedOutcome"/>) under a gate stricter than Auto (a
    /// customer setting, or a cycle rule authored with one; the released cycle rules are all Auto). Nothing is written: a held item is open work, and a person's confirmation would make an open Task of it.
    /// </summary>
    internal const string ClosedRecordHeld = "rules.exec.closed_record_held";

    internal static readonly IReadOnlyList<string> All = [HandlerNotAvailable, UnknownKind, ClaimFault, HandlerFault, CompensationFault, ClaimRefused, ClaimHolderUnverified, ClosedRecordHeld];
}

/// <summary>Where one intent ended in a run (the partial state, <see cref="IntentOutcome.State"/>).</summary>
internal enum IntentState
{
    /// <summary>This delivery claimed and applied it (Auto).</summary>
    Applied,

    /// <summary>Another delivery or run already holds its claim: nothing done again.</summary>
    AlreadyApplied,

    /// <summary>Claimed as a Pending row awaiting a person's confirmation (Confirm, or Draft on a kind with no draft form).</summary>
    AwaitingConfirmation,

    /// <summary>Claimed and drafted for a person to send (Draft).</summary>
    Drafted,

    /// <summary>Claimed as a review item a person does (Manual).</summary>
    ReviewItem,

    /// <summary>Its kind has no handler yet: held, nothing written.</summary>
    HeldNoHandler,

    /// <summary>Refused for good: recorded, the plan went on.</summary>
    Refused,

    /// <summary>Faulted: compensated, the run is retried from here.</summary>
    Failed,

    /// <summary>After a failed intent: not tried in this delivery.</summary>
    NotReached,
}

/// <summary>
/// The rules executor (spaarke-rules-engine-r1 task 402; design 8.2; FR-17, FR-28, FR-36, NFR-06): applies a plan's intents in their
/// declared order, each behind an atomic claim, each at its effective gate.
/// </summary>
/// <remarks>
/// <para><b>Claim.</b> Every intent with a handler is claimed by creating one <c>sprk_event</c> row whose <c>sprk_intentkey</c> is the intent
/// id (alternate key <c>sprk_event_intentkey</c>), through <see cref="IEngineEventCreator"/>. Two deliveries racing for one intent: exactly one
/// create succeeds; the other is told the claim is held. A claim held by THIS run (a delivery that died after its claim) is resumed: the handler
/// is called again (handlers are idempotent on the intent id) but never compensated or released by the resuming delivery. A claim held by
/// another run is already applied.</para>
/// <para><b>Gates.</b> Auto: claimed Auto-created / Green and applied. Draft: claimed Pending / Yellow and drafted when the handler can draft,
/// else held for confirmation. Confirm: claimed Pending / Yellow as a confirmation item (<see cref="HeldItemColumns"/>: never the handler's Task,
/// ADR-041), nothing applied (task 408/409's confirmation applies it). Manual: claimed Pending / Red as a review item. The gate is <see cref="GatePolicy.Effective"/>: settings and callers only tighten.</para>
/// <para><b>A Task planned closed (task 405c).</b> <see cref="CreateTaskIntent.ClosedOutcome"/> names a Task that records a decision nobody has to
/// act on: its claim row is created closed in the same write (<see cref="EngineEventCreate.Closed"/>), so it is never open work. It has no held
/// form: under a gate stricter than Auto it is refused (<see cref="ExecutorCodes.ClosedRecordHeld"/>) and nothing is written.</para>
/// <para><b>Partial state and compensation.</b> A permanent refusal is recorded and the loop goes on. A fault stops the loop: the failing
/// intent's own effect is compensated and its claim (if this delivery took it) released, so the retry claims it again; intents applied before
/// it keep their claims (the retry finds them held by this run and calls the idempotent handler again). A check that faulted in the one
/// server create is a fault, never a refusal. Each intent's state is returned in <see cref="PlanExecutionResult.Intents"/> and
/// recorded on the run.</para>
/// <para><b>A rule's tier (task 213).</b> A rule whose tier is a draft (migrated, Helios, authored) is applied with its warning
/// (<see cref="AssuranceText.For"/>) on the row's description, so the Task shows it.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="NullPlanExecutor"/>, the seam task 401 left for this.
/// (2) Extension: this is that seam's implementation; nothing else applies plans. (3) Cost of doing nothing: no plan is ever applied (FR-17).</para>
/// </remarks>
internal sealed class PlanExecutor : IPlanExecutor
{
    /// <summary>The <c>sprk_event</c> description column (Multiline, 2000).</summary>
    internal const string DescriptionColumn = "sprk_description";

    private const int DescriptionMaxLength = 2000;

    private readonly OutcomeHandlerRegistry _handlers;
    private readonly IEngineEventCreator _creator;
    private readonly GateSettings _settings;
    private readonly ILogger<PlanExecutor> _logger;

    public PlanExecutor(OutcomeHandlerRegistry handlers, IEngineEventCreator creator, GateSettings settings, ILogger<PlanExecutor> logger)
    {
        _handlers = handlers ?? throw new ArgumentNullException(nameof(handlers));
        _creator = creator ?? throw new ArgumentNullException(nameof(creator));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<PlanExecutionResult> ExecuteAsync(PlanExecutionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var route = new EngineRunRoute(EngineRunKind.Evaluation, request.RunId);
        var intents = request.Plan.Intents;
        var outcomes = new List<IntentOutcome>(intents.Count);

        // Review K5: a kind outside the closed set fails the run BEFORE anything is applied (never part way through the plan).
        for (var index = 0; index < intents.Count; index++)
        {
            if (_handlers.Resolve(intents[index].Kind).Status != OutcomeHandlerStatus.Unknown)
                continue;
            for (var each = 0; each < intents.Count; each++)
            {
                var intent = intents[each];
                outcomes.Add(Outcome(intent, GatePolicy.Effective(intent, _settings),
                    each == index ? IntentState.Failed : IntentState.NotReached, each == index ? ExecutorCodes.UnknownKind : null));
            }

            return new PlanExecutionResult(PlanExecutionState.Failed, ExecutorCodes.UnknownKind, outcomes);
        }

        // Task 405a (uac-r2 pass 2 F1): a renewal period IP refused for good takes its own Tasks with it. The CycleSchedule evaluator emits a
        // period's RaiseRenewal intent before its Tasks (member keys "{period}/instruction", "/due", "/grace"); each later intent of the same
        // rule under that period is refused with the period's code and never claimed or created.
        List<(string RuleKey, string Prefix, string Code)>? refusedPeriods = null;
        for (var index = 0; index < intents.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var intent = intents[index];
            var (_, handler) = _handlers.Resolve(intent.Kind);
            var gate = GatePolicy.Effective(intent, _settings);

            if (refusedPeriods?.FirstOrDefault(p => string.Equals(p.RuleKey, intent.Rule.RuleKey, StringComparison.Ordinal)
                                                     && intent.MemberKey.StartsWith(p.Prefix, StringComparison.Ordinal)) is { Code: { } periodCode })
            {
                outcomes.Add(Outcome(intent, gate, IntentState.Refused, periodCode));
                continue;
            }

            if (handler is null)
            {
                outcomes.Add(Outcome(intent, gate, IntentState.HeldNoHandler, ExecutorCodes.HandlerNotAvailable));
                continue;
            }

            var (failed, outcome) = await RunIntentAsync(request, route, intent, gate, handler, ct).ConfigureAwait(false);
            outcomes.Add(outcome);
            if (intent is RaiseRenewalIntent && outcome.State == nameof(IntentState.Refused))
                (refusedPeriods ??= []).Add((intent.Rule.RuleKey, intent.MemberKey + "/", outcome.Code ?? ExecutorCodes.ClaimRefused));
            if (failed)
                return Stop(intents, index, outcomes, outcome.Code ?? ExecutorCodes.HandlerFault);
        }

        _logger.LogInformation("[RULES-EXEC] run {RunId}: {Count} intents executed.", request.RunId, intents.Count);
        return new PlanExecutionResult(PlanExecutionState.Executed, null, outcomes);
    }

    /// <summary>One intent: claim, then apply at its gate. Returns whether the run must stop (a fault) and the intent's outcome.</summary>
    private async Task<(bool Failed, IntentOutcome Outcome)> RunIntentAsync(
        PlanExecutionRequest request, EngineRunRoute route, PlanIntent intent, ContentGate gate, IOutcomeHandler handler, CancellationToken ct)
    {
        var mode = ModeOf(gate, handler);
        if (mode != OutcomeApplyMode.Apply && intent is CreateTaskIntent { ClosedOutcome: not null })
        {
            // Task 405c: never an open row for a Task the plan creates closed (a held item is open work, and confirming it makes an open Task).
            _logger.LogWarning("[RULES-EXEC] run {RunId}: intent {IntentId} is planned closed, and its gate {Gate} holds it for a person ({Code}); nothing written.",
                request.RunId, intent.IntentId, gate, ExecutorCodes.ClosedRecordHeld);
            return (false, Outcome(intent, gate, IntentState.Refused, ExecutorCodes.ClosedRecordHeld));
        }

        var context = new OutcomeContext(request, intent, gate, route);

        EngineEventCreateResult claim;
        EngineClaimHolder? holder = null;
        try
        {
            // Review F4-1 (ADR-041): a held gate's row is a confirmation or review item built here, never the handler's Task.
            var columns = mode is null ? HeldItemColumns(intent, gate) : handler.ClaimColumns(context);
            var create = ClaimOf(request, intent, gate, mode, columns, _settings);
            claim = await _creator.CreateAsync(route, create, request.CorrelationId, ct).ConfigureAwait(false);
            if (claim.Outcome == EngineEventCreateOutcome.ClaimHeld)
                holder = await _creator.FindClaimAsync(intent.IntentId, ct).ConfigureAwait(false); // review F1-3: inside the try
            else if (claim.Outcome == EngineEventCreateOutcome.Created && intent is CreateTaskIntent { EventKind: PlanEventKind.Task } task
                     && create.Stamp.OfficeTimeZone is null)
            {
                // Task 411-pre: a Task (or held Task item) created with no office zone is never silent: counted once, by the delivery that created it.
                _logger.LogWarning(RulesEvaluationEvents.OfficeZoneNotStamped,
                    "[RULES-EXEC] run {RunId}: Task {EventId} (intent {IntentId}) was created with no office time zone ({Code}).",
                    request.RunId, claim.EventId, intent.IntentId, OfficeZoneOf(request, task).Code);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: claiming an intent faulted ({ExceptionType}).", request.RunId, ex.GetType().Name);
            return (true, Outcome(intent, gate, IntentState.Failed, ExecutorCodes.ClaimFault));
        }

        switch (claim.Outcome)
        {
            case EngineEventCreateOutcome.Unavailable:
                // Review F1-2: a check that faulted is not a refusal; the run is retried.
                return (true, Outcome(intent, gate, IntentState.Failed, ExecutorCodes.ClaimFault));

            case EngineEventCreateOutcome.Refused:
                return (false, Outcome(intent, gate, IntentState.Refused, claim.Code ?? ExecutorCodes.ClaimRefused));

            case EngineEventCreateOutcome.ClaimHeld when holder is { Verified: false }:
                // Task 405a (uac-r2 pass 1): claim holders are verified like run rows. One that is not is refused, logged and counted.
                _logger.LogWarning(RulesExecutionEvents.ClaimHolderUnverified,
                    "[RULES-EXEC] run {RunId}: intent {IntentId}: claim holder {EventId} is not verified ({Code}); nothing applied.",
                    request.RunId, intent.IntentId, holder.EventId, ExecutorCodes.ClaimHolderUnverified);
                return (false, Outcome(intent, gate, IntentState.Refused, ExecutorCodes.ClaimHolderUnverified));

            case EngineEventCreateOutcome.ClaimHeld:
                var ours = holder?.RunId is { } runId && string.Equals(runId, request.RunId.ToString("D"), StringComparison.OrdinalIgnoreCase);

                // Task 405a (uac-r2 ruling on modifiedby): this run's holder, changed by a person since (an engine Task whose due date was
                // moved), is AlreadyApplied: never resumed, its id never reused, its content never read.
                if (ours && holder is { Resumable: false })
                    return (false, Outcome(intent, gate, IntentState.AlreadyApplied, null, holder.EventId));

                if (!ours || mode is null)
                    return (false, Outcome(intent, gate, ours ? HeldState(gate, mode) : IntentState.AlreadyApplied, null, holder?.EventId ?? claim.EventId));

                // Another delivery of THIS run holds the claim (every delivery of a run has the same run id): an earlier delivery that
                // stopped, or a concurrent duplicate. Apply again (handlers are idempotent on the intent id), but never compensate or
                // release: the claim and its effect are the other delivery's (review F1-1).
                return await ApplyAsync(request, route, context with { ClaimEventId = holder!.EventId }, handler, mode.Value, ownsClaim: false, ct).ConfigureAwait(false);

            default:
                if (mode is null)
                    return (false, Outcome(intent, gate, HeldState(gate, mode), null, claim.EventId));
                return await ApplyAsync(request, route, context with { ClaimEventId = claim.EventId }, handler, mode.Value, ownsClaim: true, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Applies the intent. Only a delivery that created the claim (<paramref name="ownsClaim"/>) compensates and releases it; a resuming delivery
    /// reports a fault or refusal and leaves the claim and any effect as they are (the retry, or the delivery that owns it, finishes it).
    /// </summary>
    private async Task<(bool Failed, IntentOutcome Outcome)> ApplyAsync(
        PlanExecutionRequest request, EngineRunRoute route, OutcomeContext context, IOutcomeHandler handler, OutcomeApplyMode mode, bool ownsClaim,
        CancellationToken ct)
    {
        var applied = mode == OutcomeApplyMode.Draft ? IntentState.Drafted : IntentState.Applied;
        try
        {
            var result = await handler.ApplyAsync(context, mode, ct).ConfigureAwait(false);
            if (result.Applied)
                return (false, Outcome(context.Intent, context.Gate, applied, null, context.ClaimEventId));

            var code = result.Code ?? ExecutorCodes.ClaimRefused;
            if (!ownsClaim)
                return (false, Outcome(context.Intent, context.Gate, IntentState.Refused, code, context.ClaimEventId));

            // Refused for good: undo this intent's claim so no Task stands without its effect; the plan goes on.
            return await CompensateAsync(request, route, context, handler, ct).ConfigureAwait(false)
                ? (false, Outcome(context.Intent, context.Gate, IntentState.Refused, code))
                : (true, Outcome(context.Intent, context.Gate, IntentState.Failed, ExecutorCodes.CompensationFault, context.ClaimEventId));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: an outcome handler faulted ({ExceptionType}).", request.RunId, ex.GetType().Name);
            if (!ownsClaim)
                return (true, Outcome(context.Intent, context.Gate, IntentState.Failed, ExecutorCodes.HandlerFault, context.ClaimEventId));

            var compensated = await CompensateAsync(request, route, context, handler, ct).ConfigureAwait(false);
            return (true, compensated
                ? Outcome(context.Intent, context.Gate, IntentState.Failed, ExecutorCodes.HandlerFault)
                : Outcome(context.Intent, context.Gate, IntentState.Failed, ExecutorCodes.CompensationFault, context.ClaimEventId));
        }
    }

    /// <summary>
    /// Undoes this intent's effect and releases the claim this delivery created. False when compensation faulted or the claim could not be
    /// released (review K3): the claim row may remain, and the run is retried.
    /// </summary>
    private async Task<bool> CompensateAsync(PlanExecutionRequest request, EngineRunRoute route, OutcomeContext context, IOutcomeHandler handler, CancellationToken ct)
    {
        try
        {
            await handler.CompensateAsync(context, ct).ConfigureAwait(false);
            return context.ClaimEventId is not { } eventId
                   || await _creator.ReleaseClaimAsync(route, eventId, context.Intent.IntentId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-EXEC] run {RunId}: compensation faulted ({ExceptionType}); the claim row may remain.", request.RunId, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>The <c>sprk_event</c> name column.</summary>
    internal const string NameColumn = "sprk_eventname";

    /// <summary>
    /// The row of an intent held for a person (Confirm, Manual, or Draft on a kind with no draft form): a confirmation or review item that
    /// names what awaits the person, never the handler's Task columns (no event type, no due date), so no Task exists until it is confirmed
    /// (ADR-041). Tasks 408 and 409 turn a confirmed item into its effect from the plan.
    /// </summary>
    internal static IReadOnlyDictionary<string, object?> HeldItemColumns(PlanIntent intent, ContentGate gate)
    {
        var what = intent is CreateTaskIntent task ? task.TypeCode : intent.Kind.ToString();
        var verb = gate == ContentGate.Manual ? "Review" : "Confirm";
        return new Dictionary<string, object?>(StringComparer.Ordinal) { [NameColumn] = $"{verb}: {what} ({intent.Rule.RuleKey})" };
    }

    /// <summary>The handler mode at a gate, or <see langword="null"/> when nothing is applied until a person acts.</summary>
    internal static OutcomeApplyMode? ModeOf(ContentGate gate, IOutcomeHandler handler) => gate switch
    {
        ContentGate.Auto => OutcomeApplyMode.Apply,
        ContentGate.Draft when handler.CanDraft => OutcomeApplyMode.Draft,
        _ => null,
    };

    private static IntentState HeldState(ContentGate gate, OutcomeApplyMode? mode) => (gate, mode) switch
    {
        (ContentGate.Auto, _) => IntentState.Applied,
        (ContentGate.Draft, OutcomeApplyMode.Draft) => IntentState.Drafted,
        (ContentGate.Manual, _) => IntentState.ReviewItem,
        _ => IntentState.AwaitingConfirmation,
    };

    /// <summary>
    /// The claim row of an intent at its gate: the handler's columns, the rule tier's warning, the gate state and the stamps. Task 421: a Task
    /// also carries the assignee role map that applies to it (<paramref name="settings"/>' override by Task type or rule key, else the
    /// rule's), which only the creator turns into people. <paramref name="settings"/> is required: a caller that left it out would drop a
    /// customer override silently (the 409b confirmation path must pass the run's settings).
    /// </summary>
    internal static EngineEventCreate ClaimOf(
        PlanExecutionRequest request, PlanIntent intent, ContentGate gate, OutcomeApplyMode? mode, IReadOnlyDictionary<string, object?> handlerColumns,
        GateSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var columns = new Dictionary<string, object?>(handlerColumns, StringComparer.Ordinal);
        if (intent.Rule.Assurance is { } tier)
        {
            var warning = AssuranceText.For(tier);
            var existing = columns.TryGetValue(DescriptionColumn, out var value) ? value as string : null;
            var text = string.IsNullOrWhiteSpace(existing) ? warning : warning + Environment.NewLine + existing;
            columns[DescriptionColumn] = text.Length > DescriptionMaxLength ? text[..DescriptionMaxLength] : text;
        }

        var (confirmation, band) = (gate, mode) switch
        {
            (ContentGate.Auto, _) => (EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green),
            (ContentGate.Manual, _) => (EngineConfirmationState.Pending, EngineConfidenceBand.Red),
            _ => (EngineConfirmationState.Pending, EngineConfidenceBand.Yellow),
        };

        var plan = request.Plan;
        var isTask = mode is not null && intent is CreateTaskIntent { EventKind: PlanEventKind.Task };

        // Task 405c: a Task planned closed is written closed, on the plan's own date. A caller that would hold it must not come here (RunIntentAsync).
        var closed = (intent as CreateTaskIntent)?.ClosedOutcome is { } outcome ? new EngineEventClosed(outcome, plan.AsOf.ToDateOnly()) : null;
        if (closed is not null && mode != OutcomeApplyMode.Apply)
            throw new InvalidOperationException("A Task planned closed has no held form.");
        return new EngineEventCreate(
            request.ActionEventId,
            // Task 411c R3 (uac-r2 ruling C): the job-verified right (EvaluateActionJobHandler checked the payload's right against the Action's own).
            request.RightId,
            intent.IntentId,
            new EngineEventStamp(intent.Rule.RuleKey, intent.Rule.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), request.ReleaseId, intent.Rule.ContentHash)
            {
                EngineVersion = plan.EngineVersion,
                CalendarVersion = CalendarStampOf(plan.CalendarVersions),
                // Task 411-pre: every rule Task's claim row, a held one included (whatever the gate or mode), so a 409b confirm keeps it.
                OfficeTimeZone = intent is CreateTaskIntent { EventKind: PlanEventKind.Task } ruleTask ? OfficeZoneOf(request, ruleTask).ZoneId : null,
            },
            confirmation,
            band)
        {
            Columns = columns,
            MemberKey = intent.MemberKey,
            BlockId = (intent as CreateTaskIntent)?.BlockId,
            ClosureGroup = (intent as CreateTaskIntent)?.ClosureGroup,
            // Task 404 (owner 2026-12-10: Tasks follow Assigned To): only a rule Task the CreateTask handler applies is a Task. A SystemAction,
            // another kind's claim row and a held item (no Task exists until it is confirmed) stay unassigned.
            IsTask = isTask,
            // Task 421: only such a Task carries a role map; a SystemAction, another kind's claim row and a held item carry none.
            // Task 405c: a Task created closed is nobody's work, so a customer's assignee override does not reach it either.
            AssigneeRoles = isTask && closed is null && intent is CreateTaskIntent task
                ? TaskAssigneeRoles.Effective(task.TypeCode, task.Rule.RuleKey, task.Assignees, settings.Assignees)
                : null,
            Closed = closed,
        };
    }

    /// <summary>
    /// The calendar stamp: the plan's calendar versions joined, when they fit the column; otherwise none (the run record keeps the plan,
    /// which lists them all). Never a value that makes the stamp unwritable.
    /// </summary>
    internal static string? CalendarStampOf(IReadOnlyList<string> calendars)
    {
        if (calendars.Count == 0)
            return null;
        var joined = string.Join(";", calendars);
        return joined.Length <= EngineEventColumns.VersionMaxLength ? joined : null;
    }

    /// <summary>Task 411-pre: no calendars were given for the run's release (<see cref="PlanExecutionRequest.OfficeZones"/> is null).</summary>
    internal const string OfficeZoneCalendarsUnavailableCode = "office_zone.calendars_unavailable";

    /// <summary>Task 411-pre: the Task's date was not rolled on a calendar and the plan used none.</summary>
    internal const string OfficeZoneNoCalendarCode = "office_zone.no_calendar";

    /// <summary>Task 411-pre: a calendar the Task's date (or the plan) used is not a calendar of the release.</summary>
    internal const string OfficeZoneCalendarUnknownCode = "office_zone.calendar_unknown";

    /// <summary>Task 411-pre: the calendars that apply name more than one zone, so none is the Task's.</summary>
    internal const string OfficeZoneAmbiguousCode = "office_zone.ambiguous";

    /// <summary>
    /// Task 411-pre (main-session decision 2026-12-14; uac-r2 condition 2026-12-11): the office zone of a rule Task, from the calendars of the
    /// release it was evaluated under (<see cref="PlanExecutionRequest.OfficeZones"/>). The calendars of the Task's own rolls decide it (each
    /// <c>TraceStep.Roll.CalendarId</c> of its trace). The evaluator traces a roll only when it MOVED the date (or left coverage), so a Task whose
    /// date no roll moved takes the plan's calendars (<see cref="OutcomePlan.CalendarVersions"/>, <c>ID VERSION</c>): in a plan of two zones it
    /// gets none (uac-r2 K1-a, fails closed and counted). Exactly one zone id among them is the Task's; none, an unknown calendar or two zone
    /// ids (an alias and its canonical id count as two: K-c) give no zone, and so does an id <see cref="EngineEventColumns.ZoneIdProblem"/> refuses. It NEVER gives UTC or the server's zone,
    /// and never refuses the create: the code says why the zone is empty, for the count. Pure: the plan model is not changed (no plan hash change).
    /// Task 405a (review F2): any intent's trace, so the RaiseRenewal handler resolves a renewal period's zone here too (its trace is its
    /// <c>/due</c> Task's), never with a copy; the executor still stamps only rule Tasks.
    /// </summary>
    internal static OfficeZoneDecision OfficeZoneOf(PlanExecutionRequest request, PlanIntent intent)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(intent);
        if (request.OfficeZones is not { } zones)
            return new OfficeZoneDecision(null, OfficeZoneCalendarsUnavailableCode);

        var rolled = intent.Trace.Steps.Select(step => step.Roll?.CalendarId).OfType<string>().Where(id => id.Length > 0)
            .Distinct(StringComparer.Ordinal).ToList();
        var calendars = rolled.Count > 0
            ? rolled
            : request.Plan.CalendarVersions.Select(CalendarIdOf).Distinct(StringComparer.Ordinal).ToList();
        if (calendars.Count == 0)
            return new OfficeZoneDecision(null, OfficeZoneNoCalendarCode);

        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var calendar in calendars)
        {
            if (!zones.TryGetValue(calendar, out var zone))
                return new OfficeZoneDecision(null, OfficeZoneCalendarUnknownCode);
            found.Add(zone);
        }

        if (found.Count != 1)
            return new OfficeZoneDecision(null, OfficeZoneAmbiguousCode);
        var id = found.Single();
        return EngineEventColumns.ZoneIdProblem(id) is { } problem ? new OfficeZoneDecision(null, problem) : new OfficeZoneDecision(id, null);
    }

    /// <summary>The calendar id of a plan calendar entry (<c>USPTO 2027.1</c>: the text before the first space; the whole entry when there is none).</summary>
    private static string CalendarIdOf(string entry)
    {
        var space = entry.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? entry : entry[..space];
    }

    private PlanExecutionResult Stop(IReadOnlyList<PlanIntent> intents, int index, List<IntentOutcome> outcomes, string code)
    {
        for (var rest = index + 1; rest < intents.Count; rest++)
            outcomes.Add(Outcome(intents[rest], GatePolicy.Effective(intents[rest], _settings), IntentState.NotReached, null));
        return new PlanExecutionResult(PlanExecutionState.Failed, code, outcomes);
    }

    private static IntentOutcome Outcome(PlanIntent intent, ContentGate gate, IntentState state, string? code, Guid? eventId = null) =>
        new(intent.IntentId, intent.Kind.ToString(), gate.ToString(), state.ToString(), code, eventId);
}

/// <summary>
/// Task 411-pre: a rule Task's office zone (<see cref="PlanExecutor.OfficeZoneOf"/>). Exactly one of <paramref name="ZoneId"/> (an exact
/// pinned-TZDB id) and <paramref name="Code"/> (why there is none) is set.
/// </summary>
internal sealed record OfficeZoneDecision(string? ZoneId, string? Code);
