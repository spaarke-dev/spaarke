using Spaarke.Rules.Calendars;
using Spaarke.Rules.Plans;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// The seam between the evaluation job and the executor (spaarke-rules-engine-r1 task 401, FR-17). The job evaluates an Action into an
/// <see cref="OutcomePlan"/>, records the run, and hands the plan to this interface; <see cref="NullPlanExecutor"/> answers "not
/// executed" until task 402 registers the real executor (its registration replaces the null one: <c>RulesModule.Executor.cs</c> adds
/// <c>IPlanExecutor</c> after this area's <c>TryAdd</c>, and the last registration is the one resolved).
/// </summary>
/// <remarks>
/// <para><b>Called again for the same run.</b> A retried job evaluates again and calls the executor again with the same run id. The
/// executor must be safe for that (402's atomic claims: a plan applied twice creates nothing twice). The job never calls it twice for one
/// delivery.</para>
/// <para><b>A fault is a result or an exception.</b> The job turns an exception into a failed delivery that is retried (the run record
/// keeps its plan and says the execution failed); the executor's own partial state is the executor's (402).</para>
/// </remarks>
public interface IPlanExecutor
{
    /// <summary>Applies <paramref name="request"/>'s plan, or says it did not.</summary>
    Task<PlanExecutionResult> ExecuteAsync(PlanExecutionRequest request, CancellationToken ct);
}

/// <summary>What the executor is given. Ids, the release stamp and the plan; nothing the plan does not already hold.</summary>
/// <param name="RunId">The run record's id (the run key of every stamp the executor writes: design 7.3).</param>
/// <param name="ActionEventId">The source Action's <c>sprk_event</c> row.</param>
/// <param name="RightId">The right the Action is about.</param>
/// <param name="FamilyId">The family the run recorded, when it names one: a record, which decides nothing (task 405ag).</param>
/// <param name="ReleaseId">The release the plan was evaluated under (stamped on every outcome).</param>
/// <param name="SettingsVersion">The version of the docketing settings the run evaluated under.</param>
/// <param name="CorrelationId">The job's correlation id (ADR-004), for the executor's own logs and writes.</param>
/// <param name="Plan">The evaluator's plan, with its diagnostics.</param>
/// <param name="FinalDelivery">
/// True when this is the job's last delivery (<c>JobContract.IsFinalDelivery</c>: no retry follows). The executor's retry budget is the
/// job's, so only the job knows it. A handler that would otherwise throw to have the run retried (a transient fault) ends its intent as a
/// coded, counted drop instead, so the run completes with that recipient dropped rather than failing without a trace (task 407a, uac-r2
/// rulings 2026-12-13). A renewal period IP could not take is never dropped: the rest of the plan runs and the execution then fails with IP's
/// code (task 405c, uac-r2 2026-12-22). False for a caller that has no retry (the interactive commit): a fault fails the call and the person tries again.
/// </param>
/// <param name="OfficeZones">
/// Task 411-pre: the IANA zone of each calendar of the release the plan was evaluated under, by calendar id (<see cref="OfficeZonesOf"/>), from
/// which the executor stamps a rule Task's office zone (<c>PlanExecutor.OfficeZoneOf</c>). Built from that release's own calendars: by the job's
/// evaluation, by the interactive commit, and by the job's resume after reading the release BY ITS ID (never the current release in its place).
/// Null when those calendars could not be read: Tasks are then created with no zone, and the executor counts why.
/// </param>
/// <param name="RenewalInputs">
/// Task 405n: what the plan's renewal parts were made from, as the run recorded it (<see cref="RulesRunState.RenewalInputs"/>). The executor compares it
/// with the inputs as they are now before every renewal write. Null with renewal parts in the plan counts as different: those parts are not applied.
/// </param>
/// <param name="Caller">
/// Task 405n: the background run whose plan this is (<c>FactCaller.ForBackgroundRun</c>); the job passes it. Before a renewal write the executor reads the
/// facts again as this caller, never as one of its own. Null, or a signed-in user: no renewal part is written, because facts read as a user never feed an
/// engine write (uac-r2 ruling 2b). The interactive commit passes none until it evaluates with background facts (uac-r2's condition for wiring its right source).
/// </param>
/// <param name="CheckPeriod">
/// Task 405n: set for a check pass, which finishes ONE renewal period: only the intents it covers (<see cref="RenewalCheckPeriod.Covers"/>) are applied, and every
/// other one ends as "not in this pass" with nothing read or written for it. It alone shows held items whose Task it did not plan. Null: the whole plan, as for any
/// evaluation.
/// </param>
/// <param name="EarlierIntents">
/// Task 405ap: how an earlier delivery of this run left each intent, as the run stored it; null when there was none or it is not known. It says whether the raise of a
/// plan that no renewal is raised from any more was applied before.
/// </param>
public sealed record PlanExecutionRequest(
    Guid RunId,
    Guid ActionEventId,
    Guid RightId,
    Guid? FamilyId,
    string ReleaseId,
    string SettingsVersion,
    string CorrelationId,
    OutcomePlan Plan,
    bool FinalDelivery = false,
    IReadOnlyDictionary<string, string>? OfficeZones = null,
    RenewalInputs? RenewalInputs = null,
    Sprk.Bff.Api.Services.Rules.Facts.FactCaller? Caller = null,
    RenewalCheckPeriod? CheckPeriod = null,
    IReadOnlyList<IntentOutcome>? EarlierIntents = null)
{
    /// <summary>
    /// Task 411-pre: calendar id to IANA zone id for every calendar of a release (<see cref="OfficeCalendar.TimeZone"/>, which the content loader
    /// took from the calendar data, never from the server: FR-02). A release with no calendars gives an empty map, not null.
    /// </summary>
    public static IReadOnlyDictionary<string, string> OfficeZonesOf(CalendarSet? calendars) =>
        (calendars?.Calendars ?? []).ToDictionary(c => c.CalendarId, c => c.TimeZone.Id, StringComparer.Ordinal);
}

/// <summary>The one renewal period a check pass is for (task 405n): the period, and the rule keys of its slot.</summary>
/// <param name="Period">The period's own member key, <c>period:3</c>. Never a period at or below the skip limit of the right's reinstatements: whoever asks for a
/// check pass leaves such a period out, and the executor refuses it (task 405d).</param>
/// <param name="RuleKeys">The rule keys of the period's slot. The same period of a rule that is not among them is another slot's.</param>
/// <remarks>
/// Component justification (CLAUDE.md section 11). (1) Existing: <see cref="RenewalPeriodInput"/> names a rule, a slot and a period, with a fingerprint.
/// (2) Extension: it is what a run recorded, one per rule; this is what a run is asked to do, for all the rules of a slot. (3) Cost of doing nothing: a pass
/// for one period would create the Tasks of every other period and rule of its plan as well.
/// </remarks>
public sealed record RenewalCheckPeriod(string Period, IReadOnlyCollection<string> RuleKeys)
{
    /// <summary>Whether <paramref name="intent"/> belongs to the pass: a rule of the slot, and the period's own member key or one under it (<c>period:3/due</c>, not <c>period:30</c>).</summary>
    public bool Covers(PlanIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return CoversRule(intent.Rule.RuleKey) && CoversMember(intent.MemberKey);
    }

    /// <summary>Whether <paramref name="ruleKey"/> is a rule of the slot.</summary>
    internal bool CoversRule(string? ruleKey) => ruleKey is not null && RuleKeys.Contains(ruleKey, StringComparer.Ordinal);

    /// <summary>Whether <paramref name="memberKey"/> is the period's own, or one under it.</summary>
    internal bool CoversMember(string? memberKey) =>
        memberKey is not null && memberKey.StartsWith(Period, StringComparison.Ordinal) && (memberKey.Length == Period.Length || memberKey[Period.Length] == '/');
}

/// <summary>How an execution ended. Closed.</summary>
public enum PlanExecutionState
{
    /// <summary>Nothing was applied: no executor is registered (<see cref="NullPlanExecutor"/>). The plan stands in the run record.</summary>
    NotExecuted,

    /// <summary>The plan's intents were applied or held as the executor's gates decided; the executor keeps its own partial state.</summary>
    Executed,

    /// <summary>The executor could not finish, or finished with an intent still owed on the final delivery (task 405c); the job retries the delivery, or fails the run when none is left.</summary>
    Failed,
}

/// <summary>The outcome of one execution.</summary>
/// <param name="State">How it ended.</param>
/// <param name="Code">A stable code (<c>rules.exec.none</c>), never text built from rule, fact or document content (ADR-015). Null when there is nothing to say.</param>
/// <param name="Intents">Task 402: what happened to each intent, in the plan's order (the run's partial state). Null when nothing ran.</param>
/// <param name="Reviews">Task 405n: the renewal periods this execution shows to a person, for the run's diagnostics (<c>RunDiagnostics.WithExecution</c>). Null when there are none.</param>
public sealed record PlanExecutionResult(
    PlanExecutionState State, string? Code = null, IReadOnlyList<IntentOutcome>? Intents = null, IReadOnlyList<RunDiagnostic>? Reviews = null);

/// <summary>
/// Task 402: what the executor did with one intent: ids, kind and gate names and a stable code, never rule or document text (ADR-015).
/// </summary>
/// <param name="IntentId">The intent id (the claim key).</param>
/// <param name="Kind">The intent kind name.</param>
/// <param name="Gate">The effective gate name (the rule's, tightened by settings or the caller; never loosened).</param>
/// <param name="State">The intent state name (<c>Applied</c>, <c>AlreadyApplied</c>, <c>AwaitingConfirmation</c>, <c>Drafted</c>,
/// <c>ReviewItem</c>, <c>HeldNoHandler</c>, <c>Refused</c>, <c>Failed</c>, <c>NotReached</c>, <c>NotChosen</c>).</param>
/// <param name="Code">The stable code for a held, refused, failed or not chosen intent.</param>
/// <param name="EventId">The <c>sprk_event</c> row that holds the intent's claim, when there is one; for a renewal Task the period already has under
/// another key, that Task (task 405n); for a renewal Task whose held item was left, that item; for an intent whose key is held for another right, the row that holds
/// it (task 405ag).</param>
/// <param name="LookalikeEventId">Task 405n: a row that looks like the renewal period's Task and is not the engine's own, shown beside the Task that was
/// created; or, when nothing was created, an engine Task that cannot be verified as the period's, or that is the same rule's for the member with another Task
/// type (<see cref="Execution.Core.ExecutorCodes.PeriodTaskOtherType"/>), or whose Action has no right any more
/// (<see cref="Execution.Core.ExecutorCodes.ActionWithoutRight"/>), or (task 405ap) the open work, or the closed held item, of a period that stands abandoned and gets neither side
/// (<see cref="Execution.Core.ExecutorCodes.PeriodOpenSideKept"/>). <paramref name="Code"/> says which.</param>
public sealed record IntentOutcome(
    string IntentId, string Kind, string Gate, string State, string? Code = null, Guid? EventId = null, Guid? LookalikeEventId = null);
