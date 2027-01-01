using System.Data;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;


namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>The kind of engine run a write belongs to. <see cref="Unknown"/> is never a route: it is refused.</summary>
internal enum EngineRunKind
{
    Unknown = 0,

    /// <summary>The per-Action evaluation and executor run (tasks 401, 402).</summary>
    Evaluation = 1,

    /// <summary>A recalculation change set (task 413).</summary>
    Recalculation = 2,

    /// <summary>A docket build over imported matters (task 415).</summary>
    DocketBuild = 3,

    /// <summary>Applying a new release (task 210 onwards).</summary>
    ReleaseApply = 4,

    /// <summary>
    /// A person accepting a held field change (task 404): the run id is the held change's own event id, and the write is the person's
    /// (<see cref="EngineEventUpdate.AcceptedBy"/> is required), recorded as an override in the field's provenance.
    /// </summary>
    HeldChangeAccept = 5,

    /// <summary>
    /// A person closing a Task (task 409a, design D1): the run id is <c>ClosureRunId.For</c>(Task, outcome), or the close's own id
    /// when Tasks were left out at it (<see cref="EngineEventUpdate.CloseId"/>), and the write is the person's
    /// (<see cref="EngineEventUpdate.ClosedBy"/> is required). Only <see cref="EngineEventWriter.CloseAsync"/> takes this route;
    /// <see cref="EngineEventWriter.UpdateAsync"/> refuses it.
    /// </summary>
    Closure = 6,

    /// <summary>
    /// A person confirming a held CreateTask item into its Task (task 409b, design D2): the run id is <c>ConfirmationRunId.For</c>(item), and the
    /// write is the person's (<see cref="EngineEventConfirm.ConfirmedBy"/> is required). Only <see cref="EngineEventWriter.ConfirmAsync"/> takes
    /// this route; <see cref="EngineEventWriter.UpdateAsync"/> and <see cref="EngineEventWriter.CloseAsync"/> refuse it.
    /// </summary>
    Confirmation = 7,

    /// <summary>
    /// The miss sweep marking an open engine Task missed (task 411a, design decision 2): the run id is <c>MissRunId.For</c>(Task, due date),
    /// and the write is the application's own (the BFF's systemuser, recorded as the system actor; never a person). Only
    /// <see cref="EngineEventWriter.MarkMissedAsync"/> takes this route; <see cref="EngineEventWriter.UpdateAsync"/>,
    /// <see cref="EngineEventWriter.CloseAsync"/> and <see cref="EngineEventWriter.ConfirmAsync"/> refuse it.
    /// </summary>
    Miss = 8,

    /// <summary>
    /// A period's Task closed because the period's outcome was recorded elsewhere (task 405b part 2, ruling R4: cause Action). The run id is the
    /// completion Action's own (<c>CompletionActionKey.RunIdFor</c>), and the write is the application's own, never a person's. Only
    /// <see cref="EngineEventWriter.CloseByActionAsync"/> takes this route; every other method refuses it.
    /// </summary>
    ActionClose = 9,

    /// <summary>
    /// A notice on a right (<c>RightNotice</c>) that the engine ends itself, for its caller's reason (task 405d). The run id is the caller's, and the write is
    /// the application's own. Only <see cref="EngineEventWriter.EndNoticeAsync"/> takes this route; every other method refuses it.
    /// </summary>
    NoticeEnd = 10,

    /// <summary>
    /// The intake gate storing a docket candidate (task 500b): the run id is the candidate's own id. Only the candidate store's create in
    /// <c>Services/Rules/Execution/Intake</c> takes this route; every method of <see cref="EngineEventWriter"/> refuses it.
    /// </summary>
    Intake = 11,

    /// <summary>
    /// The mark "deleted by a person" (task 405an): the kind of a run row that no evaluation makes (<c>RunRecorder.DeletionMarkRequest</c>), written in the transaction that
    /// deletes an Action. It writes no engine event: every method of <see cref="EngineEventWriter"/> refuses it.
    /// </summary>
    ActionDeleted = 12,
}

/// <summary>
/// One miss (task 411a): the open engine Task <paramref name="EventId"/>, decided missed on its due date <paramref name="DueDate"/> (the value
/// the sweep read; the write refuses a row whose due date is no longer it), on the office-local date <paramref name="MissedOn"/>.
/// </summary>
internal sealed record EngineEventMiss(Guid EventId, EngineEventStamp Stamp, DateOnly DueDate, DateOnly MissedOn);

/// <summary>
/// One close by Action (task 405b part 2): the open renewal Task <paramref name="EventId"/> the caller read at <paramref name="RowVersion"/> and found to
/// be period work of the right it is about. The write is for that version only, so whatever the caller checked still holds.
/// </summary>
/// <param name="SourceActionId">The Action the Task was read under; its intent key must bind it to that Action and to its member key.</param>
/// <param name="Outcome">Completed, Abandoned or NotApplicable, nothing else.</param>
/// <param name="ClosedOn">The day recorded (the completed date with Completed).</param>
internal sealed record EngineEventActionClose(
    Guid EventId, EngineEventStamp Stamp, Guid SourceActionId, Spaarke.Rules.Model.ContentCompletionOutcome Outcome, DateOnly ClosedOn, long RowVersion);

/// <summary>
/// One end of a notice on a right without a person (task 405d; <see cref="EngineEventWriter.EndNoticeAsync"/>): the open notice <paramref name="EventId"/> of
/// <paramref name="Kind"/>, as the caller read it at <paramref name="RowVersion"/>.
/// </summary>
/// <param name="RightId">The right it is about; the row must name it too.</param>
/// <param name="Outcome">Completed, NotApplicable or Abandoned, nothing else.</param>
/// <param name="Reason">The caller's own stable code, for the log.</param>
/// <param name="EndedOn">The day recorded (the completed date with Completed).</param>
internal sealed record EngineEventNoticeEnd(
    Guid EventId, Outcomes.Events.RightNoticeKind Kind, Guid RightId, Spaarke.Rules.Model.ContentCompletionOutcome Outcome, string Reason, DateOnly EndedOn, long RowVersion);

/// <summary>
/// Task 405n (slice 2e): the held renewal Task <paramref name="EventId"/>, planned again by an evaluation: it stays held, and its run and rule stamps become the
/// new plan's. See <see cref="EngineEventWriter.PlanHeldItemAgainAsync"/>.
/// </summary>
/// <param name="Stamp">The rule stamp of the new plan.</param>
/// <param name="SourceActionId">The item's own source Action, as the caller verified it. The new plan may be another Action's of the same right; the item keeps this one.</param>
/// <param name="RightId">The right of the new plan; the item must be about the same one.</param>
/// <param name="MemberKey">The period member of the new plan's Task; the item must be the same one.</param>
/// <param name="ExpectedRowVersion">The item's version as the renewal guard read it under the lease.</param>
/// <param name="PlannedByRun">The run the item named when its old plan was read.</param>
/// <param name="DateLines">What a person is told about the dates (<see cref="Core.HeldItemDates"/>); none when no date changed.</param>
/// <param name="NotApplied">Whether the item's text says that an instruction was not applied to its period (<see cref="Core.NotAppliedSentence"/>).</param>
internal sealed record EngineEventHeldPlan(
    Guid EventId, EngineEventStamp Stamp, Guid SourceActionId, Guid RightId, string MemberKey, string ExpectedRowVersion, string? PlannedByRun,
    IReadOnlyList<string> DateLines, bool NotApplied);

/// <summary>
/// Task 405ap: whether the open renewal Task <paramref name="EventId"/> says that an instruction was not applied to its period, by the plan of an evaluation.
/// See <see cref="EngineEventWriter.SetNotAppliedTextAsync"/>.
/// </summary>
/// <param name="RuleKey">The Task's rule, whose plan says it.</param>
/// <param name="SourceActionId">The Task's own source Action, as the caller verified it.</param>
/// <param name="RightId">The right of the plan; the Task must be about the same one.</param>
/// <param name="MemberKey">The Task's own member, as the caller verified it.</param>
/// <param name="ExpectedRowVersion">The Task's version as the renewal guard read it under the lease.</param>
/// <param name="Applies">True: the sentence is to be there. False: it is not.</param>
internal sealed record EngineEventNotAppliedText(
    Guid EventId, string RuleKey, Guid SourceActionId, Guid RightId, string MemberKey, string ExpectedRowVersion, bool Applies);

/// <summary>
/// Task 405n (slice 2c): a recalculation decided the field (<paramref name="Column"/>) of the row (<paramref name="TargetId"/>), so the open held changes of that
/// field are settled. With <paramref name="KeptId"/>, the held change the run just raised or found already raised, that one stays; without it the run holds
/// nothing for the field (its date was written, it stands, or its own held change is closed for good) and none stays.
/// See <see cref="EngineEventWriter.ReplaceHeldChangesAsync"/>.
/// </summary>
/// <param name="Stamp">The rule stamp of the new proposal.</param>
/// <param name="SourceActionId">The Action the held changes and the row they are about come from.</param>
/// <param name="Description">The kept item's text for a person, as a new item of this proposal has it. Given exactly when there is a kept item.</param>
internal sealed record EngineEventHeldReplacement(
    EngineEventStamp Stamp, Guid SourceActionId, Guid TargetId, string Column, Guid? KeptId = null, string? Description = null);

/// <summary>
/// The engine route a write comes from: which run, of which kind. A write that cannot name both is refused (ADR-002: when the caller route
/// is unknown the write fails closed). Ids only (ADR-015).
/// </summary>
internal sealed record EngineRunRoute(EngineRunKind Kind, Guid RunId)
{
    /// <summary>True only for a defined, known kind and a run id.</summary>
    internal bool IsKnown => Kind != EngineRunKind.Unknown && Enum.IsDefined(Kind) && RunId != Guid.Empty;
}

/// <summary>
/// The provenance every engine write carries (FR-14): the rule key, rule version, release and content hash are required; the engine and
/// calendar versions are written when given.
/// </summary>
internal sealed record EngineEventStamp(string RuleKey, string RuleVersion, string ReleaseId, string ContentHash)
{
    public string? EngineVersion { get; init; }

    public string? CalendarVersion { get; init; }

    /// <summary>
    /// Task 411-pre: the IANA zone of the office calendar a rule Task was evaluated under (<c>PlanExecutor.OfficeZoneOf</c>), or null when it
    /// is not known. Written at CREATE only (<see cref="EngineEventWriter.CreateStampColumns"/>), and only when
    /// <see cref="EngineEventColumns.ZoneIdProblem"/> accepts it; an update never writes it, so a 409b confirm keeps the claim row's zone. It is
    /// never a reason to refuse a write (<see cref="Problem"/> ignores it): a Task with no zone is created, and the executor counts why.
    /// </summary>
    public string? OfficeTimeZone { get; init; }

    /// <summary>Why the stamp cannot be written, or <see langword="null"/> when it can. A missing or malformed required stamp fails.</summary>
    internal string? Problem()
    {
        if (!Fits(RuleKey, EngineEventColumns.RuleKeyMaxLength)
            || !Fits(RuleVersion, EngineEventColumns.VersionMaxLength)
            || !Fits(ReleaseId, EngineEventColumns.ReleaseIdMaxLength)
            || !Fits(ContentHash, EngineEventColumns.ContentHashMaxLength))
        {
            return "the rule key, rule version, release id and content hash are all required, within their column lengths";
        }

        if (!Spaarke.Rules.Canonical.ContentHash.IsWellFormed(ContentHash))
            return "the content hash is not a well-formed release content hash";

        return (EngineVersion is not null && !Fits(EngineVersion, EngineEventColumns.VersionMaxLength))
               || (CalendarVersion is not null && !Fits(CalendarVersion, EngineEventColumns.VersionMaxLength))
            ? "the engine and calendar versions, when given, must be non-empty and within their column lengths"
            : null;
    }

    private static bool Fits(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max;
}

/// <summary>
/// The value a caller expects a field to hold when its write is applied (<see cref="EngineEventUpdate.ExpectedCurrent"/>):
/// <paramref name="Value"/> is the date, or <see langword="null"/> when the field is expected to be empty.
/// </summary>
internal sealed record ExpectedFieldValue(DateOnly? Value);

/// <summary>
/// One engine update of an existing event. Its field members ARE the <c>sprk_event</c> part of the <c>UpdateField</c> allow-list (task 404,
/// as task 305 handed off: here, never in a second writer): <see cref="FinalDueDate"/> (Path A) and <see cref="BaseDate"/>
/// (<c>notes/block-id-and-field-writes.md</c> section 4.1, the "yes" rows), and the engine-only <see cref="DueDate"/> (task 413a-1, which no
/// rule can name). No other non-stamp column can be named, so a field not on the list cannot reach the write.
/// <c>Outcomes/Fields/FieldAllowList</c> maps a field path onto these members (<c>FindForWrite</c>).
/// </summary>
internal sealed record EngineEventUpdate(Guid EventId, EngineEventStamp Stamp)
{
    /// <summary>The statutory bar (Date Only). Null: not changed.</summary>
    public DateOnly? FinalDueDate { get; init; }

    /// <summary>The base date (Date Only; anchor-date recalculation, task 413). Null: not changed.</summary>
    public DateOnly? BaseDate { get; init; }

    /// <summary>
    /// The working due date <c>sprk_duedate</c> (Date Only; recalculation, task 413a-1, design escalation D1(a)). Null: not changed. Its one
    /// update owner is <see cref="EventStateColumns"/> (#3933): the writer builds the column, with its reschedule stamp, through
    /// <see cref="EventStateColumns.AddDueDate"/> and translates that Web API payload into SDK values. Engine-only: no rule can name it
    /// (<c>FieldAllowList.Find</c> does not return it). Ladder Human &gt; Engine &gt; Default.
    /// </summary>
    public DateOnly? DueDate { get; init; }

    /// <summary>
    /// Any route but <see cref="EngineRunKind.HeldChangeAccept"/> (refused there, <see cref="EngineEventWriter.ExpectedOnAcceptCode"/>: an
    /// acceptance has <see cref="RaisedOver"/>): the value the caller expects every field it names to hold (task 413a-1, design escalation
    /// point 3: recalculation's apply expects the before-value, its rollback the after-value). <see langword="null"/>: no expectation. A field
    /// holding neither the expected value nor already the proposal (a repeat) has changed since the caller read it: it is HELD
    /// (<see cref="EngineEventWriter.ChangedSinceCode"/>), never written, so the caller's hold path (the K3 secure check, a held change) applies;
    /// checked in the same read the conditional update is bound to.
    /// </summary>
    public ExpectedFieldValue? ExpectedCurrent { get; init; }

    /// <summary>
    /// Task 405n: the row version the caller decided on, from its <c>RenewalWriteProof</c>. The write is then conditional on THIS version instead of the one
    /// the writer reads: another version is <see cref="EngineEventWriteOutcome.Conflict"/> with <see cref="EngineEventWriter.RowChangedCode"/>, nothing is
    /// written and nothing is tried again. <see langword="null"/>: conditional on the version the writer reads, as before.
    /// </summary>
    public string? ExpectedRowVersion { get; init; }

    /// <summary>
    /// Task 405n: a preview. Every check of the write is made, in its order, and nothing is written: a write that would be made is
    /// <see cref="EngineEventWriteOutcome.WouldWrite"/>, any other answer is the write's own.
    /// </summary>
    public bool LookOnly { get; init; }

    /// <summary>
    /// The person (system user id) accepting a held change. Required when the route is <see cref="EngineRunKind.HeldChangeAccept"/>, and
    /// refused on any other route: only an acceptance writes as a person.
    /// </summary>
    public Guid? AcceptedBy { get; init; }

    /// <summary>
    /// <see cref="EngineRunKind.HeldChangeAccept"/> only (ignored on any other route): the value the held change was raised over
    /// (<see langword="null"/>: the field was empty). The acceptance is refused as stale
    /// (<see cref="Outcomes.Fields.AcceptHeldChangeService.HeldChangeStaleCode"/>) unless every field still holds it in the row this write
    /// reads, the same read the conditional update is bound to, so a newer value is never overwritten by an older proposal (task 404 review F1).
    /// </summary>
    public DateOnly? RaisedOver { get; init; }

    /// <summary>
    /// <see cref="EngineRunKind.Closure"/> only (task 409a, D1): the <c>sprk_completionoutcome</c> choice value the close records
    /// (<c>CompletionOutcomeChoice</c>). Refused on any other route.
    /// </summary>
    public int? CompletionOutcome { get; init; }

    /// <summary>
    /// <see cref="EngineRunKind.Closure"/> only: the status the close moves the row to, which must be
    /// <see cref="EngineEventWriter.ClosureStatusFor"/> of <see cref="CompletionOutcome"/> (Completed, or Closed for every other outcome). Built
    /// by its one owner, <see cref="EventStateColumns.AddStatus"/>, with its statecode. Refused on any other route.
    /// </summary>
    public int? StatusCode { get; init; }

    /// <summary><see cref="EngineRunKind.Closure"/> only: the completion date, given exactly when <see cref="StatusCode"/> is Completed.</summary>
    public DateOnly? CompletedDate { get; init; }

    /// <summary>
    /// <see cref="EngineRunKind.Closure"/> only, and required there: the person (system user id) closing the Task, recorded in the outcome's
    /// field provenance (no closed-by column, D1).
    /// </summary>
    public Guid? ClosedBy { get; init; }

    /// <summary>
    /// <see cref="EngineRunKind.Closure"/> only, and required there: the date of the close for every outcome (uac-r2 409a pass 2 F1), recorded in the
    /// outcome's field provenance so a repeat close reads it back. With Completed it equals <see cref="CompletedDate"/>.
    /// </summary>
    public DateOnly? ClosedOn { get; init; }

    /// <summary>
    /// <see cref="EngineRunKind.Closure"/> only, and only the Task a person closed with a list of Tasks to leave out (task 408b-2): the id of that close, recorded in the outcome's field
    /// provenance. It is then the close's run id too, and the close record is in the same transaction; anything else is a malformed close.
    /// </summary>
    public Guid? CloseId { get; init; }

    /// <summary>Whether this update names any closure member (those are <see cref="EngineEventWriter.CloseAsync"/>'s alone).</summary>
    internal bool NamesClosure =>
        CompletionOutcome is not null || StatusCode is not null || CompletedDate is not null || ClosedBy is not null || ClosedOn is not null || CloseId is not null
        || ExpectedSourceActionId is not null || ExpectedRightId is not null;

    /// <summary>
    /// Task 413a-3 (uac-r2 pass 1 F1-1): the row must still be open work (<see cref="EngineTaskRow.IsOpenWork"/>, the rule recalculation's
    /// compute moves by) in the row this write reads, the same read the conditional update is bound to. A row that is not (completed, closed,
    /// cancelled, Pending, or its status not read) is refused <see cref="EngineEventWriter.NotOpenWorkCode"/>: nothing is written.
    /// </summary>
    public bool RequireOpenWork { get; init; }

    /// <summary>
    /// Task 413a-3 (uac-r2 pass 1 F1-2): the source Action (<c>sprk_sourceaction</c>) and member key (<c>sprk_memberkey</c>) the caller matched
    /// the row on. <see langword="null"/>: not checked. A row that no longer carries both is refused <see cref="EngineEventWriter.MatchKeyChangedCode"/>,
    /// checked in the same read the conditional update is bound to.
    /// </summary>
    public (Guid SourceActionId, string MemberKey)? ExpectedMatch { get; init; }

    /// <summary>
    /// Task 413a-3 (uac-r2 pass 1 F1-3): the run that must have last written the row (<c>sprk_runid</c>). <see langword="null"/>: not checked.
    /// The route's own run id is accepted too (a repeat, or the next column of the same row in the same run). Any other run, or none, is
    /// refused <see cref="EngineEventWriter.RunSupersededCode"/>: a later run has taken the row, so nothing is written.
    /// </summary>
    public Guid? ExpectedRunId { get; init; }

    /// <summary>
    /// Task 409c, a close only: the source Action (<c>sprk_sourceaction</c>) the caller was checked on. Required on a close (<see langword="null"/> is a malformed one). A row
    /// that names another one in the read the write is bound to is refused <see cref="EngineEventWriter.MatchKeyChangedCode"/>.
    /// </summary>
    public Guid? ExpectedSourceActionId { get; init; }

    /// <summary>
    /// Task 408b B1, a close only: the right the close confirmed the row is about. Required on a close (<see langword="null"/> is a malformed one). A row that is not trusted to be about
    /// it (<see cref="EngineEventColumns.StillNames"/>) in the read the write is bound to is refused <see cref="EngineEventWriter.MatchKeyChangedCode"/>.
    /// </summary>
    public Guid? ExpectedRightId { get; init; }

    /// <summary>The allow-listed fields this update asks to change, in a fixed order (column, proposed value).</summary>
    internal IEnumerable<(string Column, DateOnly Value)> Fields()
    {
        if (FinalDueDate is { } finalDue)
            yield return (EngineEventColumns.FinalDueDate, finalDue);
        if (BaseDate is { } baseDate)
            yield return (EngineEventColumns.BaseDate, baseDate);
        if (DueDate is { } dueDate)
            yield return (EventStateColumns.DueDate, dueDate);
    }
}

/// <summary>
/// One person's confirmation of a held CreateTask item (task 409b, design D2): the item (an engine row held at the Confirm gate, Pending and
/// Yellow, carrying only its name) becomes the Task the plan's intent describes, in ONE conditional write. The values are the intent's own
/// (<see cref="Outcomes.Events.CreateTaskHandler.EffectOf"/>); the person is recorded in the confirmation state's field provenance (no
/// confirmed-by column).
/// </summary>
/// <param name="EventId">The held item.</param>
/// <param name="Stamp">The item's own stamp (its rule key must be the row's: identity stamps never change).</param>
/// <param name="SourceActionId">The Action the item is filed under; a Task's assignee is decided from it, once (task 404), as at create.</param>
/// <param name="Effect">What the intent makes of the row.</param>
/// <param name="ConfirmedBy">The person (system user id) confirming. Required.</param>
internal sealed record EngineEventConfirm(Guid EventId, EngineEventStamp Stamp, Guid SourceActionId, Outcomes.Events.TaskEffect Effect, Guid ConfirmedBy)
{
    /// <summary>
    /// Task 408b B1: the right the confirmation confirmed the item is about, checked as <see cref="EngineEventUpdate.ExpectedRightId"/> is. Required, so
    /// leaving it out does not compile.
    /// </summary>
    public required Guid ExpectedRightId { get; init; }

    /// <summary>
    /// Task 405n (slice 2c): the row version the person looked at, or null when the request names none. The write is then for that version only: another one is
    /// <see cref="EngineEventWriteOutcome.Conflict"/> with <see cref="EngineEventWriter.RowChangedCode"/>, and nothing is written.
    /// </summary>
    public string? ExpectedRowVersion { get; init; }

    /// <summary>
    /// Task 421 K3 (the hand-off to 409b): the role CODE named for each assignee slot, as the create would have applied it
    /// (<see cref="TaskAssigneeRoles.Effective"/> over the intent's map and the run's own settings version); null when nothing maps a slot (then
    /// only task 404's rule decides <c>sprk_assignedto</c>). Codes only, never a column or a person: the writer reads each role's contact from the
    /// record the Task is about (<see cref="EngineEventCreator.DecideAssigneesAsync"/>).
    /// </summary>
    public TaskAssigneeCodes? AssigneeRoles { get; init; }

    /// <summary>
    /// Task 421 K3: set (a short code, never row content) when the run's settings version could not be read, so the map that applies is unknown.
    /// Then no slot is filled (each blank slot is logged with this code), never one decided from a map the run did not use.
    /// </summary>
    public string? AssigneesUnavailable { get; init; }
}

/// <summary>How an engine write ended.</summary>
internal enum EngineEventWriteOutcome
{
    /// <summary>The row was written (the stamps, and every field not held).</summary>
    Written,

    /// <summary>Every field the update asked for was held by the manual-value guard: nothing was written.</summary>
    Held,

    /// <summary>An invariant refused the write: nothing was written (<see cref="EngineEventWriteResult.ReasonCode"/>).</summary>
    Refused,

    /// <summary>The event does not exist (or the engine identity cannot read it): nothing was written.</summary>
    NotFound,

    /// <summary>The row changed between the read and the write: nothing was written; the caller re-reads and retries.</summary>
    Conflict,

    /// <summary>Task 405n: every check passed and nothing was written, because the caller asked only to look (<see cref="EngineEventUpdate.LookOnly"/>).</summary>
    WouldWrite,
}

/// <summary>The result: outcome, reason code (refusals and conflicts), the columns written and the fields held.</summary>
internal sealed record EngineEventWriteResult(
    EngineEventWriteOutcome Outcome,
    string? ReasonCode,
    IReadOnlyList<string> Written,
    IReadOnlyList<EngineHeldField> Held)
{
    private static readonly IReadOnlyDictionary<string, object?> NoValues = new Dictionary<string, object?>();

    /// <summary>
    /// Task 404: the stored value of each held field as read (null when empty), so the caller's held change can show the old value beside the
    /// new one. Client data: written only into the held change's own Dataverse row, never logged (ADR-015).
    /// </summary>
    public IReadOnlyDictionary<string, object?> HeldCurrentValues { get; init; } = NoValues;

    /// <summary>
    /// Task 421 K3 (uac-r2 pass 1 F2): on a <see cref="EngineEventWriteOutcome.Written"/> confirmation, why blank assignee slots were NOT filled, when a
    /// fault decided it (<see cref="EngineEventConfirm.AssigneesUnavailable"/>, <see cref="EngineEventCreator.RoleReadFailedCode"/>,
    /// <see cref="EngineEventCreator.ContactStateReadFailedCode"/>); null otherwise. A code, never a value.
    /// </summary>
    public string? AssigneesNotFilled { get; init; }

    internal static EngineEventWriteResult Refused(string code) => new(EngineEventWriteOutcome.Refused, code, [], []);
}

/// <summary>A field the guard held, with its reason code.</summary>
internal sealed record EngineHeldField(string Column, string? ReasonCode);

/// <summary>
/// THE engine route for writes to an existing <c>sprk_event</c> (spaarke-rules-engine-r1 task 305; FR-14, FR-17; ontology D-27 / D-63 Path A):
/// the single owner of the engine stamps after create and of the engine's write of <c>sprk_finalduedate</c>. Every generic writer refuses the
/// stamp columns (<see cref="EngineEventColumns.WriterOnly"/> registered as <c>RecordTableRule.WriterOnlyColumns</c>), and the user due-date
/// route (<c>EventDueAssigneeWrite</c>) and the Do-lane executors never name the final due date. This class is the only BFF path that
/// changes a stamp on an existing row, and the only ENGINE path that writes the final due date. The generic person writers (the chat update
/// tool, the child-record update, a confirmed proposal) can still write <c>sprk_finalduedate</c> as a manual value (FR-17: manual values win;
/// the guard then holds every later engine write over it); whether they must refuse it on an engine Task is owner question Q-305-2 (task 305 notes).
/// </summary>
/// <remarks>
/// <para><b>Order of checks (each fails closed; nothing is written on a refusal).</b> (1) the route names a known run kind and a run id,
/// else <see cref="RouteUnknownCode"/>; an acceptance route names its person and no other route does, else
/// <see cref="AcceptWithoutPersonCode"/> (task 404); (2) the stamp carries the four required values, well formed, else <see cref="StampIncompleteCode"/>;
/// (3) the row is read app-only with its row version; absent is <see cref="EngineEventWriteOutcome.NotFound"/>; (4) the row is an engine Task
/// (<see cref="EngineEventColumns.IsEngineStamped"/>), else <see cref="NotEngineEventCode"/>: the final due date of a person's Task is never
/// the engine's; task 405h: and it is verified (<see cref="EngineRowSeal.Verify"/>), else <see cref="NotEngineTaskCode"/> or
/// <see cref="Core.ExecutorCodes.SealRefused"/>; (5) the stamp names the row's own rule key (identity stamps never change), else <see cref="RuleKeyMismatchCode"/>; (5a) task
/// 413a-3: when the caller asks, the row is still open work (<see cref="NotOpenWorkCode"/>), still carries the source Action and member key it
/// was matched on (<see cref="MatchKeyChangedCode"/>), and was last written by the expected run or this one (<see cref="RunSupersededCode"/>); (6) on an
/// acceptance, each field still holds the value its held change was raised over (<see cref="EngineEventUpdate.RaisedOver"/>), else refused
/// stale (task 404); on any other route, a field that no longer holds the caller's expected value (<see cref="EngineEventUpdate.ExpectedCurrent"/>)
/// is held <see cref="ChangedSinceCode"/> (task 413a-1); then the manual-value guard decides each field (a hold is reported, never
/// overwritten); (7) one conditional update of the
/// stamps (an acceptance stamps only its run id), the admitted
/// fields (the working due date, task 413a-1, only when it changes, with its reschedule stamp through <see cref="EventStateColumns.AddDueDate"/>)
/// and their provenance (<c>sprk_fieldprovenance</c>, task 404: only for a value that changes), applied only while the row version is the one read, so a person's edit in between is a <see cref="EngineEventWriteOutcome.Conflict"/>,
/// never overwritten, and a row deleted in between (Dataverse <c>0x80040217</c>) is <see cref="EngineEventWriteOutcome.NotFound"/> (task 404).</para>
/// <para><b>The seal (task 405h).</b> Every write here verifies the row in the read its conditional write is bound to, and writes nothing to one that is
/// not verified. The two that change a sealed value (<see cref="UpdateAsync"/>, <see cref="ConfirmAsync"/>) put the new seal in that same write, computed
/// from the values just verified and the values the write stores (<see cref="EngineRowSeal.Reseal"/>): a field held back keeps its stored value in the
/// seal, and a row that changed in between gets neither. A close and a miss change no sealed value and write no seal. This class is the only one that
/// reseals a stored row.</para>
/// <para><b>Creates.</b> The engine create (task 403) takes its stamp columns from <see cref="CreateStampColumns"/>, so the create and the
/// update stamp one way. <b>DI.</b> Not registered by task 305 (it owns no <c>RulesModule</c> area); the executor area registers it with
/// task 404's guard, or with <see cref="FailClosedManualValueGuard"/> until then.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>EventDueAssigneeWrite</c> (the user's due date and assignee,
/// as the caller), <c>UpdateRecordActionCore</c> (generic, refuses these columns by design), the complete core. (2) Extension: the user route
/// must keep refusing the final due date (Path A) and the generic writers must keep refusing the stamps, so neither can be widened; one
/// engine-only writer is the narrow fit. (3) Cost of doing nothing: the engine could not set the statutory bar or re-stamp a recalculated Task
/// (FR-14), or would do it through a generic path that a playbook could also use.</para>
/// </remarks>
internal sealed class EngineEventWriter
{
    internal const string RouteUnknownCode = "engine_write.route_unknown";
    internal const string StampIncompleteCode = "engine_write.stamp_incomplete";
    internal const string NotEngineEventCode = "engine_write.not_engine_event";
    internal const string RuleKeyMismatchCode = "engine_write.rule_key_mismatch";
    internal const string RowVersionUnknownCode = "engine_write.row_version_unknown";
    internal const string RowChangedCode = "engine_write.row_changed";
    internal const string InvalidEventCode = "engine_write.invalid_event";
    internal const string AcceptWithoutPersonCode = "engine_write.accept_without_person";

    /// <summary>
    /// Task 413a-1: a field no longer holds the value the caller expected (<see cref="EngineEventUpdate.ExpectedCurrent"/>): it changed since the
    /// caller read it, so the field is held, not written.
    /// </summary>
    internal const string ChangedSinceCode = "engine_write.changed_since";

    /// <summary>Task 413a-1: an acceptance named an expected value; it has its raised-over value instead. Refused, nothing written.</summary>
    internal const string ExpectedOnAcceptCode = "engine_write.expected_on_accept";

    /// <summary>Task 409a: a close reached <see cref="UpdateAsync"/>, or a field update reached <see cref="CloseAsync"/>. Refused, nothing written.</summary>
    internal const string CloseRouteCode = "engine_write.close_route";

    /// <summary>Task 409a: a close is malformed (no person, no outcome, a status that is not the outcome's, a date with a non-Completed status, a repeated row). Refused, nothing written.</summary>
    internal const string CloseShapeCode = "engine_write.close_shape";

    /// <summary>Task 409a: a row the close names is not open work (<see cref="EventStatusCode.IsOpenWork"/>) in the read the write is bound to. Refused, nothing written.</summary>
    internal const string NotOpenCode = "engine_write.not_open";

    /// <summary>Task 409a (uac-r2 pass 2 F1): the form of <see cref="Outcomes.Fields.FieldProvenanceEntry.ClosedOn"/>.</summary>
    internal const string ClosedOnFormat = "yyyy-MM-dd";

    /// <summary>Task 409b: a confirmation reached <see cref="UpdateAsync"/> or <see cref="CloseAsync"/>, or another route reached <see cref="ConfirmAsync"/>. Refused, nothing written.</summary>
    internal const string ConfirmRouteCode = "engine_write.confirm_route";

    /// <summary>Task 409b: a confirmation is malformed (no person, no Task type, a Task with no due date, a system Action with no base date). Refused, nothing written.</summary>
    internal const string ConfirmShapeCode = "engine_write.confirm_shape";

    /// <summary>
    /// Task 409b: the row is not a held item awaiting confirmation in the read the write is bound to (not Pending, not the Confirm gate's Yellow
    /// band, not open, or already carrying what the confirmation would write). Refused, nothing written.
    /// </summary>
    internal const string NotHeldItemCode = "engine_write.not_held_item";

    /// <summary>Task 413a-3 F1-1: <see cref="EngineEventUpdate.RequireOpenWork"/> and the row is not open work. Refused, nothing written.</summary>
    internal const string NotOpenWorkCode = "engine_write.not_open_work";

    /// <summary>Task 413a-3 F1-2: the row's source Action or member key is no longer <see cref="EngineEventUpdate.ExpectedMatch"/>. Refused.</summary>
    internal const string MatchKeyChangedCode = "engine_write.match_key_changed";

    /// <summary>Task 413a-3 F1-3: the row was last written by another run than <see cref="EngineEventUpdate.ExpectedRunId"/>. Refused.</summary>
    internal const string RunSupersededCode = "engine_write.run_superseded";

    /// <summary>
    /// uac-r2 K3 ruling (413a-3): with <see cref="EngineEventUpdate.ExpectedMatch"/>, the row is not a plan's Task of that Action
    /// (<see cref="EngineTaskRow.IsCreateTaskRowOf"/>) created by this application (<see cref="EngineTaskRow.IsAppCreated"/>). Refused, nothing written.
    /// </summary>
    internal const string NotEngineTaskCode = "engine_write.not_engine_task";

    /// <summary>Task 411a: a miss reached another route method, or another route reached <see cref="MarkMissedAsync"/>. Refused, nothing written.</summary>
    internal const string MissRouteCode = "engine_write.miss_route";

    /// <summary>Task 411a: the application's own systemuser (the miss's actor) could not be read. Refused, nothing written.</summary>
    internal const string MissActorUnknownCode = "engine_write.miss_actor_unknown";

    /// <summary>Task 411a: the row's due date is no longer the one the miss was decided on (moved, or cleared). Refused, nothing written.</summary>
    internal const string MissDueDateChangedCode = "engine_write.miss_due_date_changed";

    /// <summary>Task 411a: the row is a watch item (member key <see cref="WatchMemberKey"/>): a watch lapses, it is never missed (task 108). Refused.</summary>
    internal const string MissWatchItemCode = "engine_write.miss_watch_item";

    /// <summary>Task 405b: another route reached <see cref="CloseByActionAsync"/>. Refused, nothing written.</summary>
    internal const string ActionCloseRouteCode = "engine_write.action_close_route";

    /// <summary>Task 405b: the application's own systemuser is unknown, so the system actor cannot be recorded. Nothing written.</summary>
    internal const string ActionCloseActorUnknownCode = "engine_write.action_close_actor_unknown";

    /// <summary>Task 405d: another route reached <see cref="EndNoticeAsync"/>. Refused, nothing written.</summary>
    internal const string NoticeEndRouteCode = "engine_write.notice_end_route";

    /// <summary>Task 405d: the application's own systemuser is unknown, so the system actor cannot be recorded. Nothing written.</summary>
    internal const string NoticeEndActorUnknownCode = "engine_write.notice_end_actor_unknown";

    /// <summary>Task 405d: the row is not a notice of the kind named (<see cref="Outcomes.Events.RightNoticeKinds.KindOf"/>). Nothing written.</summary>
    internal const string NotNoticeCode = "engine_write.not_right_notice";

    /// <summary>Task 405d: a notice on a right is never marked as one whose date passed: it stays open. Refused, nothing written.</summary>
    internal const string MissNoticeCode = "engine_write.miss_right_notice";

    /// <summary>Task 405n: another route than a recalculation reached <see cref="ReplaceHeldChangesAsync"/>. Refused, nothing written.</summary>
    internal const string ReplaceRouteCode = "engine_write.replace_route";

    /// <summary>Task 405n: another route than an evaluation reached <see cref="PlanHeldItemAgainAsync"/>. Refused, nothing written.</summary>
    internal const string HeldPlanRouteCode = "engine_write.held_plan_route";

    /// <summary>
    /// Task 405n: the description has no room for the lines about a held item's new dates (<see cref="PlanHeldItemAgainAsync"/>), or for the sentence about an instruction that was not applied,
    /// which an item and an open Task get (task 405ap; <see cref="SetNotAppliedTextAsync"/>), and none of it is cut. Refused, nothing written.
    /// </summary>
    internal const string DescriptionFullCode = "engine_write.description_full";

    /// <summary>Task 405b: the row is not one of a renewal period's Tasks (<see cref="RenewalTaskMember.TaskPeriodOf"/>). Nothing written.</summary>
    internal const string ActionCloseNotRenewalTaskCode = "engine_write.action_close_not_renewal_task";

    /// <summary>
    /// The member key of a watch item (<c>Spaarke.Rules.Evaluation.RuleTypes.WatchEvaluator.MemberKey</c>, internal to the core; a test pins the
    /// two equal). A watch item past its date is a lapse, not a missed deadline (task 108; owner decides the watch rule in task 411c).
    /// </summary>
    internal const string WatchMemberKey = "watch";

    internal const string VersionNumberColumn = "versionnumber";

    private readonly IGenericEntityService _dataverse;
    private readonly IEngineManualValueGuard _manualValues;
    private readonly ILogger<EngineEventWriter> _logger;

    public EngineEventWriter(IGenericEntityService dataverse, IEngineManualValueGuard manualValues, ILogger<EngineEventWriter> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _manualValues = manualValues ?? throw new ArgumentNullException(nameof(manualValues));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The stamp columns of an engine CREATE, origin Engine included (SDK attribute values). Throws when the route or the stamp is not
    /// writable: an engine create without its stamps must fail (FR-14), never be written bare.
    /// </summary>
    internal static IReadOnlyDictionary<string, object> CreateStampColumns(EngineRunRoute route, EngineEventStamp stamp)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(stamp);
        if (!route.IsKnown)
            throw new InvalidOperationException($"{RouteUnknownCode}: an engine create must name a known run kind and a run id.");
        if (stamp.Problem() is { } problem)
            throw new InvalidOperationException($"{StampIncompleteCode}: {problem}.");

        var columns = StampColumns(route, stamp);
        columns[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);

        // Task 411-pre: the office zone, beside the calendar version, only when it is an exact pinned-TZDB id. A zone that fails the check is
        // left out (never UTC, never the server's zone, never a refusal); the executor decided it with the same check and counted any miss.
        if (stamp.OfficeTimeZone is { } zone && EngineEventColumns.ZoneIdProblem(zone) is null)
            columns[EngineEventColumns.OfficeTimeZone] = zone;
        return columns;
    }

    /// <summary>Applies one engine update to an existing event (see the class remarks for the order of checks).</summary>
    internal async Task<EngineEventWriteResult> UpdateAsync(EngineRunRoute route, EngineEventUpdate update, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (route is null || !route.IsKnown)
        {
            _logger.LogWarning("[RULES-WRITE] Refused an engine event write with no known route: event {EventId}.", update.EventId);
            return EngineEventWriteResult.Refused(RouteUnknownCode);
        }

        if (update.EventId == Guid.Empty)
            return EngineEventWriteResult.Refused(InvalidEventCode);

        // Task 409a: a close is CloseAsync's alone (one all-or-nothing write of the target and its siblings); never a field update. Task 411a:
        // a miss is MarkMissedAsync's alone, a close by Action CloseByActionAsync's, the end of a notice EndNoticeAsync's. Task 500b and 405an: no method takes an intake run or a mark.
        if (route.Kind is EngineRunKind.Closure or EngineRunKind.Miss or EngineRunKind.ActionClose or EngineRunKind.NoticeEnd or EngineRunKind.Intake
            or EngineRunKind.ActionDeleted || update.NamesClosure)
            return EngineEventWriteResult.Refused(CloseRouteCode);

        // Task 409b: a confirmation is ConfirmAsync's alone.
        if (route.Kind == EngineRunKind.Confirmation)
            return EngineEventWriteResult.Refused(ConfirmRouteCode);

        // Task 404: only an acceptance writes as a person, and it must name that person.
        if ((route.Kind == EngineRunKind.HeldChangeAccept) != (update.AcceptedBy is { } person && person != Guid.Empty))
        {
            _logger.LogWarning("[RULES-WRITE] Refused an engine event write whose person does not match its route: event {EventId}, run {RunId}.",
                update.EventId, route.RunId);
            return EngineEventWriteResult.Refused(AcceptWithoutPersonCode);
        }

        // Task 413a-1: an acceptance is checked against its raised-over value; an expected value on it is a caller's mistake, fail closed.
        if (route.Kind == EngineRunKind.HeldChangeAccept && update.ExpectedCurrent is not null)
            return EngineEventWriteResult.Refused(ExpectedOnAcceptCode);

        if (update.Stamp is null || update.Stamp.Problem() is not null)
        {
            _logger.LogWarning("[RULES-WRITE] Refused an engine event write with an incomplete stamp: event {EventId}, run {RunId}.",
                update.EventId, route.RunId);
            return EngineEventWriteResult.Refused(StampIncompleteCode);
        }

        var row = await ReadAsync(update.EventId, ct).ConfigureAwait(false);
        if (row is null)
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);

        // Task 405h: the row is verified in THIS read, the one the conditional update below is bound to, before anything of it is used; a row that is not
        // is written nothing and is never resealed.
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var (verified, problem) = Verify(row, app, route, update.Stamp.RuleKey, update.ExpectedMatch?.SourceActionId, right: null, update.ExpectedMatch?.MemberKey);
        if (verified is null)
            return EngineEventWriteResult.Refused(problem!);

        // Task 413a-3 (uac-r2 pass 1 F1-1..F1-3): what the caller decided on at compute must still hold in the same read; otherwise nothing is written.
        if (RefusalOfCallerExpectations(route, update, verified) is { } refusal)
        {
            _logger.LogInformation("[RULES-WRITE] Refused an engine write: the event is no longer what the caller decided on ({Code}): event {EventId}, run {RunId}.",
                refusal, update.EventId, route.RunId);
            return EngineEventWriteResult.Refused(refusal);
        }

        if (VersionOf(row) is not { } version)
            return EngineEventWriteResult.Refused(RowVersionUnknownCode);

        // Task 405n: the caller decided on a version it read before; the values below were then read from another row state, so none of them is written.
        if (update.ExpectedRowVersion is { } expectedVersion && !string.Equals(expectedVersion, version, StringComparison.Ordinal))
        {
            _logger.LogInformation("[RULES-WRITE] The event is not at the version the caller decided on; nothing written: event {EventId}, run {RunId}.",
                update.EventId, route.RunId);
            return new EngineEventWriteResult(EngineEventWriteOutcome.Conflict, RowChangedCode, [], []);
        }

        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        var held = new List<EngineHeldField>();
        var heldValues = new Dictionary<string, object?>(StringComparer.Ordinal);
        var changed = new List<(string Column, DateOnly Value)>();
        foreach (var (column, proposed) in update.Fields())
        {
            var current = row.GetAttributeValue<DateTime?>(column) is { } stored ? DateOnly.FromDateTime(stored) : (DateOnly?)null;

            // Task 404 review F1: an acceptance applies only over the value its held change was raised over (or is a repeat that finds its
            // own value already written). Anything else is a newer value the proposal never saw: refused, nothing written.
            if (route.Kind == EngineRunKind.HeldChangeAccept && current != update.RaisedOver && current != proposed)
            {
                _logger.LogInformation("[RULES-WRITE] Refused a stale held-change acceptance: the value changed since it was raised: event {EventId}, run {RunId}.",
                    update.EventId, route.RunId);
                return EngineEventWriteResult.Refused(Outcomes.Fields.AcceptHeldChangeService.HeldChangeStaleCode);
            }

            // Task 413a-1 (design escalation point 3, modelled on RaisedOver): the caller expected the field to hold a value it no longer holds
            // (nor already the proposal: a repeat), so it changed since the caller read it. Held, never written: the caller's hold path decides
            // (the K3 secure check, then a held change). Same read as the conditional update below.
            if (update.ExpectedCurrent is { } expected && current != expected.Value && current != proposed)
            {
                held.Add(new EngineHeldField(column, ChangedSinceCode));
                heldValues[column] = current;
                continue;
            }

            var decision = await _manualValues.DecideAsync(
                new EngineFieldWrite(update.EventId, column, current, proposed, row, route), ct).ConfigureAwait(false);
            if (decision.Kind == EngineFieldDecisionKind.Write)
            {
                if (column == EventStateColumns.DueDate)
                {
                    // Task 413a-1: the working due date is EventStateColumns' (#3933), with its reschedule stamp; an unchanged due date is not
                    // rescheduled, so nothing of it is written.
                    if (current != proposed)
                        AddDueDate(fields, proposed);
                }
                else
                {
                    fields[column] = AsCalendarDate(proposed);
                }

                // Task 404: an unchanged value keeps its provenance (re-stamping it would turn a person's value into the engine's).
                if (current != proposed)
                    changed.Add((column, proposed));
            }
            else
            {
                held.Add(new EngineHeldField(column, decision.ReasonCode));
                heldValues[column] = current;
            }
        }

        if (fields.Count == 0 && held.Count > 0)
            return new EngineEventWriteResult(EngineEventWriteOutcome.Held, null, [], held) { HeldCurrentValues = heldValues };

        if (update.LookOnly)
            return new EngineEventWriteResult(EngineEventWriteOutcome.WouldWrite, null, [], held) { HeldCurrentValues = heldValues };

        // Task 404: the provenance of every changed field (FR-17): who wrote it (the engine, or a person accepting a held change, recorded as
        // an override), the value's hash, the run and the time. Written in the same conditional update as the values, so the two cannot drift.
        if (changed.Count > 0)
        {
            fields[EngineEventColumns.FieldProvenance] = Outcomes.Fields.FieldProvenance.With(
                row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance),
                changed.Select(c => (c.Column, ProvenanceEntry(route, update, c.Value))));
        }

        foreach (var (column, value) in StampColumns(route, update.Stamp))
        {
            // The identity stamps were checked above (the rule key) or are the create's alone: an update never rewrites them. An acceptance
            // (task 404 review K4) is a person's write, not a rule's: it stamps only its run id, so the row keeps the rule version, release and
            // content hash of the engine write that produced it (the held change's stamp may be older).
            if (!EngineEventColumns.IdentityStamps.Contains(column)
                && (route.Kind != EngineRunKind.HeldChangeAccept || column == EngineEventColumns.RunId))
            {
                fields[column] = value;
            }
        }

        // Task 405h: last, over the values just verified and the ones this write stores (a held field is not among them).
        fields[EngineEventColumns.EngineSeal] = EngineRowSeal.Reseal(verified, fields);

        try
        {
            await _dataverse.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, update.EventId, version, fields, ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            _logger.LogInformation("[RULES-WRITE] The event changed between the read and the engine write; nothing written: event {EventId}, run {RunId}.",
                update.EventId, route.RunId);
            return new EngineEventWriteResult(EngineEventWriteOutcome.Conflict, RowChangedCode, [], held) { HeldCurrentValues = heldValues };
        }
        catch (Exception ex) when (ex is not OperationCanceledException && DataverseServiceClientImpl.IsRecordNotFound(ex))
        {
            // Task 404 (task 305 review known limit): the row was deleted between the read and the write. Nothing was written; the
            // event is gone, so the answer is NotFound, as for a row absent at the read, never a fault the job retries.
            _logger.LogInformation("[RULES-WRITE] The event was deleted between the read and the engine write; nothing written: event {EventId}, run {RunId}.",
                update.EventId, route.RunId);
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], held) { HeldCurrentValues = heldValues };
        }

        _logger.LogInformation("[RULES-WRITE] Engine write applied: event {EventId}, run {RunId}, {Count} column(s), {Held} held.",
            update.EventId, route.RunId, fields.Count, held.Count);
        return new EngineEventWriteResult(EngineEventWriteOutcome.Written, null, fields.Keys.Order(StringComparer.Ordinal).ToList(), held)
        {
            HeldCurrentValues = heldValues,
        };
    }

    /// <summary>
    /// Task 409a (D1 status mapping): the status a close with <paramref name="completionOutcomeChoice"/> moves the row to. Completed is
    /// <see cref="EventStatusCode.Completed"/> (with <c>sprk_completeddate</c>); every other outcome, Closed by block included, is
    /// <see cref="EventStatusCode.Closed"/> with no completed date: the precise outcome stays in <c>sprk_completionoutcome</c>.
    /// </summary>
    internal static int ClosureStatusFor(int completionOutcomeChoice) =>
        completionOutcomeChoice == Outcomes.Events.CompletionOutcomeChoice.Of(Spaarke.Rules.Model.ContentCompletionOutcome.Completed)
            ? EventStatusCode.Completed
            : EventStatusCode.Closed;

    /// <summary>Every <c>sprk_completionoutcome</c> value a close may write: the catalog outcomes and Closed by block.</summary>
    private static readonly IReadOnlySet<int> CloseOutcomeChoices = Enum.GetValues<Spaarke.Rules.Model.ContentCompletionOutcome>()
        .Select(Outcomes.Events.CompletionOutcomeChoice.Of)
        .Append(Outcomes.Events.CompletionOutcomeChoice.ClosedByBlock)
        .ToHashSet();

    /// <summary>
    /// Task 409a (design D1, decision 3): closes <paramref name="closes"/> (the person's Task first, then the <c>firstCompletes</c> siblings it
    /// closes by block) in ONE all-or-nothing conditional write (<see cref="IGenericEntityService.BulkUpdateIfRowVersionsMatchAsync"/>). Each row
    /// gets its outcome (<c>sprk_completionoutcome</c>), its status triple built by the owner (<see cref="EventStateColumns.AddStatus"/>,
    /// translated into SDK values; #3933's owner unchanged), the close's run id (<c>sprk_runid</c> only: no rule stamp, as an acceptance) and the
    /// closing person in the outcome's field provenance.
    /// </summary>
    /// <remarks>
    /// <para><b>Order of checks (each fails closed; nothing is written on a refusal).</b> (1) the route is a known <see cref="EngineRunKind.Closure"/>
    /// route, else <see cref="RouteUnknownCode"/>; (2) every close names one distinct row, a person, a valid outcome and the outcome's own status
    /// (<see cref="ClosureStatusFor"/>), a completed date exactly with Completed, and no field member, else <see cref="CloseShapeCode"/>; (3) each
    /// stamp is complete, else <see cref="StampIncompleteCode"/>; (4) each row is read app-only with its row version: absent is
    /// <see cref="EngineEventWriteOutcome.NotFound"/>, not an engine Task is <see cref="NotEngineEventCode"/>, another rule key is
    /// <see cref="RuleKeyMismatchCode"/>, another source Action or right than expected is <see cref="MatchKeyChangedCode"/>, not verified is
    /// <see cref="NotEngineTaskCode"/> or <see cref="Core.ExecutorCodes.SealRefused"/> (task 405h), not open work is <see cref="NotOpenCode"/>; (5) one conditional write of every row, applied only while
    /// every row is at the version read: a change in between is <see cref="EngineEventWriteOutcome.Conflict"/>, a row deleted in between is
    /// <see cref="EngineEventWriteOutcome.NotFound"/>, and either way NO row is written.</para>
    /// </remarks>
    internal Task<EngineEventWriteResult> CloseAsync(EngineRunRoute route, IReadOnlyList<EngineEventUpdate> closes, CancellationToken ct) =>
        CloseAsync(route, closes, closureRecord: null, ct);

    /// <summary>
    /// <see cref="CloseAsync(EngineRunRoute, IReadOnlyList{EngineEventUpdate}, CancellationToken)"/> with the Task's closure record in the same transaction
    /// (task 405b, uac-r2 item 2): <paramref name="closureRecord"/> is the record's own version-conditional update
    /// (<see cref="Evaluation.RunRecorder.ClosureCompletion"/>). The rows and the record are written together or not at all: a record another close has
    /// changed is a <see cref="EngineEventWriteOutcome.Conflict"/>. Anything but a conditional update of a run row is <see cref="CloseShapeCode"/>. Null:
    /// the rows alone, as before.
    /// </summary>
    internal async Task<EngineEventWriteResult> CloseAsync(
        EngineRunRoute route, IReadOnlyList<EngineEventUpdate> closes, UpdateRequest? closureRecord, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(closes);

        if (route is null || !route.IsKnown || route.Kind != EngineRunKind.Closure)
        {
            _logger.LogWarning("[RULES-WRITE] Refused a close with no known closure route.");
            return EngineEventWriteResult.Refused(route is { IsKnown: true } ? CloseRouteCode : RouteUnknownCode);
        }

        if (closes.Count == 0 || closes.Any(c => c is null || !IsCloseShape(c)) || closes.Select(c => c.EventId).Distinct().Count() != closes.Count
            || closureRecord is not null && !Evaluation.RunRecorder.IsClosureCompletion(closureRecord)
            || !AreCloseIds(route, closes, closureRecord))
        {
            _logger.LogWarning("[RULES-WRITE] Refused a malformed close: run {RunId}.", route.RunId);
            return EngineEventWriteResult.Refused(CloseShapeCode);
        }

        if (closes.Any(c => c.Stamp is null || c.Stamp.Problem() is not null))
            return EngineEventWriteResult.Refused(StampIncompleteCode);

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var updates = new List<(Guid id, Dictionary<string, object> fields, long rowVersion)>(closes.Count);
        foreach (var close in closes)
        {
            var row = await ReadForCloseAsync(close.EventId, ct).ConfigureAwait(false);
            if (row is null)
                return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);

            // Task 409c and 408b B1: also the source Action and the right the closing person was checked on, in the read the write is bound to.
            var (verified, refusal) = Verify(row, app, route, close.Stamp.RuleKey, close.ExpectedSourceActionId, close.ExpectedRightId, member: null);
            if (verified is null)
                return EngineEventWriteResult.Refused(refusal!);

            if (row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value is not { } status || !EventStatusCode.IsOpenWork(status))
            {
                _logger.LogInformation("[RULES-WRITE] Refused a close of an event that is not open work: event {EventId}, run {RunId}.", close.EventId, route.RunId);
                return EngineEventWriteResult.Refused(NotOpenCode);
            }

            if (!TryRowVersion(row, out var version))
                return EngineEventWriteResult.Refused(RowVersionUnknownCode);

            updates.Add((close.EventId, CloseFields(row, route, close, Outcomes.Fields.FieldValueSource.Human), version));
        }

        return await WriteClosesAsync(route, updates, closureRecord, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Task 411a (design decision 2): marks the open engine Task <see cref="EngineEventMiss.EventId"/> missed through the close's own write
    /// (<see cref="CloseFields"/>, <see cref="WriteClosesAsync"/>): statuscode Closed (659490003) built by the status owner, outcome Missed
    /// (100000004), the miss's run id, and in the outcome's provenance the application's own systemuser as the closer, source
    /// <see cref="Outcomes.Fields.FieldValueSource.Engine"/> (the system actor; never a person). Only the miss sweep calls it
    /// (<c>EngineEventWriterCallerGuardTests</c>).
    /// </summary>
    /// <remarks>
    /// <para><b>Order of checks (each fails closed; nothing is written on a refusal).</b> (1) the route is a known <see cref="EngineRunKind.Miss"/>
    /// route, else <see cref="RouteUnknownCode"/> / <see cref="MissRouteCode"/>; (2) the miss names a row and a complete stamp, else
    /// <see cref="InvalidEventCode"/> / <see cref="StampIncompleteCode"/>; (3) the application's systemuser is read, else <see cref="MissActorUnknownCode"/>;
    /// (4) the row is read app-only with its row version: absent is <see cref="EngineEventWriteOutcome.NotFound"/>; not engine-stamped is
    /// <see cref="NotEngineEventCode"/>; not created by this application for nobody (<see cref="EngineTaskRow.IsAppCreated"/>, the K3 trust rule
    /// <c>ReadOfficeTimeZone</c> asks) is <see cref="NotEngineTaskCode"/>; not verified (task 405h) is <see cref="Core.ExecutorCodes.SealRefused"/>; another rule key is <see cref="RuleKeyMismatchCode"/>; not open work
    /// (<see cref="EngineTaskRow.IsOpenWork"/>: Active, an open status, not Pending) is <see cref="NotOpenCode"/>; a watch item is
    /// <see cref="MissWatchItemCode"/>; a notice on a right (task 405d) is <see cref="MissNoticeCode"/>; a due date other than <see cref="EngineEventMiss.DueDate"/> is <see cref="MissDueDateChangedCode"/>;
    /// (5) one conditional write bound to the version read: a change in between is a <see cref="EngineEventWriteOutcome.Conflict"/>.</para>
    /// <para><b>Idempotent.</b> A repeat finds the row Closed (not open work) and writes nothing; the run id is deterministic over (Task, due date).</para>
    /// </remarks>
    internal async Task<EngineEventWriteResult> MarkMissedAsync(EngineRunRoute route, EngineEventMiss miss, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(miss);

        if (route is null || !route.IsKnown || route.Kind != EngineRunKind.Miss)
        {
            _logger.LogWarning("[RULES-WRITE] Refused a miss with no known miss route: event {EventId}.", miss.EventId);
            return EngineEventWriteResult.Refused(route is { IsKnown: true } ? MissRouteCode : RouteUnknownCode);
        }

        if (miss.EventId == Guid.Empty)
            return EngineEventWriteResult.Refused(InvalidEventCode);
        if (miss.Stamp is null || miss.Stamp.Problem() is not null)
            return EngineEventWriteResult.Refused(StampIncompleteCode);

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            return EngineEventWriteResult.Refused(MissActorUnknownCode);

        var row = await ReadForCloseAsync(miss.EventId, ct).ConfigureAwait(false);
        if (row is null)
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);

        var (verified, refusal) = Verify(row, app, route, miss.Stamp.RuleKey, action: null, right: null, member: null);
        var problem = verified is null ? refusal
            : !EngineTaskRow.IsOpenWork(row) ? NotOpenCode
            : string.Equals(verified.MemberKey, WatchMemberKey, StringComparison.Ordinal) ? MissWatchItemCode
            : Outcomes.Events.RightNoticeKinds.IsNotice(verified) ? MissNoticeCode
            : (row.GetAttributeValue<DateTime?>(EventStateColumns.DueDate) is { } due ? DateOnly.FromDateTime(due) : (DateOnly?)null) != miss.DueDate ? MissDueDateChangedCode
            : !TryRowVersion(row, out _) ? RowVersionUnknownCode
            : null;
        if (problem is not null)
        {
            _logger.LogInformation("[RULES-WRITE] Refused a miss ({Code}): event {EventId}, run {RunId}.", problem, miss.EventId, route.RunId);
            return EngineEventWriteResult.Refused(problem);
        }

        TryRowVersion(row, out var version);
        var missed = Outcomes.Events.CompletionOutcomeChoice.Of(Spaarke.Rules.Model.ContentCompletionOutcome.Missed);
        var close = new EngineEventUpdate(miss.EventId, miss.Stamp)
        {
            CompletionOutcome = missed,
            StatusCode = ClosureStatusFor(missed),
            ClosedBy = app,
            ClosedOn = miss.MissedOn,
        };
        return await WriteClosesAsync(
                route, [(miss.EventId, CloseFields(row, route, close, Outcomes.Fields.FieldValueSource.Engine), version)], closureRecord: null, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Task 405b part 2 (ruling R4): closes the open renewal Task <see cref="EngineEventActionClose.EventId"/> because its period's outcome is recorded by
    /// an Action, through the close's own write (<see cref="CloseFields"/>, <see cref="WriteClosesAsync"/>): Completed, Abandoned or
    /// (a period closed as Not payable, task 405ad) NotApplicable, the completion Action's run id, and the application's own systemuser as the closer,
    /// source <see cref="Outcomes.Fields.FieldValueSource.Engine"/>. Never a person,
    /// never a delete. Only the renewal completion intake calls it (<c>EngineEventWriterCallerGuardTests</c>).
    /// </summary>
    /// <remarks>
    /// <para><b>Order of checks (each fails closed; nothing is written on a refusal).</b> (1) the route is a known <see cref="EngineRunKind.ActionClose"/>
    /// route, else <see cref="RouteUnknownCode"/> / <see cref="ActionCloseRouteCode"/>; (2) the close names a row, an Action, a day and Completed,
    /// Abandoned or NotApplicable, else <see cref="CloseShapeCode"/>, with a complete stamp, else <see cref="StampIncompleteCode"/>; (3) the application's systemuser is
    /// read, else <see cref="ActionCloseActorUnknownCode"/>; (4) the row is read app-only: absent is <see cref="EngineEventWriteOutcome.NotFound"/>, and a
    /// version other than the caller's is a <see cref="EngineEventWriteOutcome.Conflict"/>; then the engine's stamps, creator and seal
    /// (<see cref="NotEngineEventCode"/>, <see cref="NotEngineTaskCode"/>, <see cref="Core.ExecutorCodes.SealRefused"/>), the rule key, open work (<see cref="NotOpenCode"/>), a renewal period's
    /// member key (<see cref="ActionCloseNotRenewalTaskCode"/>) and the intent key's own Action and member (<see cref="MatchKeyChangedCode"/>); (5) one
    /// conditional write bound to that version.</para>
    /// <para><b>Idempotent.</b> A repeat finds the row closed (<see cref="NotOpenCode"/>, or another version) and writes nothing.</para>
    /// </remarks>
    internal async Task<EngineEventWriteResult> CloseByActionAsync(EngineRunRoute route, EngineEventActionClose close, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(close);

        if (route is null || !route.IsKnown || route.Kind != EngineRunKind.ActionClose)
        {
            _logger.LogWarning("[RULES-WRITE] Refused a close by Action with no known route: event {EventId}.", close.EventId);
            return EngineEventWriteResult.Refused(route is { IsKnown: true } ? ActionCloseRouteCode : RouteUnknownCode);
        }

        if (close.EventId == Guid.Empty || close.SourceActionId == Guid.Empty || close.ClosedOn == default
            || close.Outcome is not (Spaarke.Rules.Model.ContentCompletionOutcome.Completed or Spaarke.Rules.Model.ContentCompletionOutcome.Abandoned
                or Spaarke.Rules.Model.ContentCompletionOutcome.NotApplicable))
        {
            return EngineEventWriteResult.Refused(CloseShapeCode);
        }

        if (close.Stamp is null || close.Stamp.Problem() is not null)
            return EngineEventWriteResult.Refused(StampIncompleteCode);

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            return EngineEventWriteResult.Refused(ActionCloseActorUnknownCode);

        var row = await ReadForCloseAsync(close.EventId, ct).ConfigureAwait(false);
        if (row is null)
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);
        if (!TryRowVersion(row, out var version) || version != close.RowVersion)
            return new EngineEventWriteResult(EngineEventWriteOutcome.Conflict, RowChangedCode, [], []);

        var (verified, refusal) = Verify(row, app, route, close.Stamp.RuleKey, close.SourceActionId, right: null, member: null);
        var problem = verified is null ? refusal
            : !EngineTaskRow.IsOpenWork(row) ? NotOpenCode
            : RenewalTaskMember.TaskPeriodOf(verified.MemberKey) is null ? ActionCloseNotRenewalTaskCode
            : !Outcomes.Events.EngineTaskOrigin.IsCreateTaskRowOf(verified, close.SourceActionId) ? MatchKeyChangedCode
            : null;
        if (problem is not null)
        {
            _logger.LogInformation("[RULES-WRITE] Refused a close by Action ({Code}): event {EventId}, run {RunId}.", problem, close.EventId, route.RunId);
            return EngineEventWriteResult.Refused(problem);
        }

        var outcome = Outcomes.Events.CompletionOutcomeChoice.Of(close.Outcome);
        var status = ClosureStatusFor(outcome);
        var update = new EngineEventUpdate(close.EventId, close.Stamp)
        {
            CompletionOutcome = outcome,
            StatusCode = status,
            CompletedDate = status == EventStatusCode.Completed ? close.ClosedOn : null,
            ClosedBy = app,
            ClosedOn = close.ClosedOn,
        };
        return await WriteClosesAsync(
                route, [(close.EventId, CloseFields(row, route, update, Outcomes.Fields.FieldValueSource.Engine), version)], closureRecord: null, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Task 405d: ends an open notice on a right as the engine, through the close's own write (<see cref="CloseFields"/>, <see cref="WriteClosesAsync"/>): the
    /// outcome with its status, the caller's run id, and the application's own systemuser as the closer, source
    /// <see cref="Outcomes.Fields.FieldValueSource.Engine"/>. Never a person, never a delete, and no completion Action. Only <c>RightNotice</c> calls it
    /// (<c>RightNoticeGuardTests</c>).
    /// </summary>
    /// <remarks>
    /// <b>Order of checks (each fails closed; nothing is written on a refusal).</b> (1) the route is a known <see cref="EngineRunKind.NoticeEnd"/> route, else
    /// <see cref="RouteUnknownCode"/> / <see cref="NoticeEndRouteCode"/>; (2) the end names a row, a right, a day, a reason in the form of a code and Completed,
    /// Abandoned or NotApplicable, else <see cref="CloseShapeCode"/>; (3) the application's systemuser is read, else <see cref="NoticeEndActorUnknownCode"/>;
    /// (4) the row is read app-only: absent is <see cref="EngineEventWriteOutcome.NotFound"/>, and a version other than the caller's is a
    /// <see cref="EngineEventWriteOutcome.Conflict"/>; then the engine's stamps, creator, seal, rule key and right, that it is a notice of exactly this kind
    /// (<see cref="NotNoticeCode"/>), open work (<see cref="NotOpenCode"/>) and the intent key's own Action and member (<see cref="MatchKeyChangedCode"/>);
    /// (5) one conditional write bound to that version.
    /// </remarks>
    internal async Task<EngineEventWriteResult> EndNoticeAsync(
        EngineRunRoute route, EngineEventNoticeEnd end, Outcomes.Events.RightNoticeKinds kinds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(end);
        ArgumentNullException.ThrowIfNull(kinds);

        if (route is null || !route.IsKnown || route.Kind != EngineRunKind.NoticeEnd)
        {
            _logger.LogWarning("[RULES-WRITE] Refused the end of a notice with no known route: event {EventId}.", end.EventId);
            return EngineEventWriteResult.Refused(route is { IsKnown: true } ? NoticeEndRouteCode : RouteUnknownCode);
        }

        if (end.EventId == Guid.Empty || end.RightId == Guid.Empty || end.Kind is null || end.EndedOn == default || !IsReasonCode(end.Reason)
            || end.Outcome is not (Spaarke.Rules.Model.ContentCompletionOutcome.Completed or Spaarke.Rules.Model.ContentCompletionOutcome.Abandoned
                or Spaarke.Rules.Model.ContentCompletionOutcome.NotApplicable))
        {
            return EngineEventWriteResult.Refused(CloseShapeCode);
        }

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            return EngineEventWriteResult.Refused(NoticeEndActorUnknownCode);

        var row = await ReadForCloseAsync(end.EventId, ct).ConfigureAwait(false);
        if (row is null)
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);
        if (!TryRowVersion(row, out var version) || version != end.RowVersion)
            return new EngineEventWriteResult(EngineEventWriteOutcome.Conflict, RowChangedCode, [], []);

        var (verified, refusal) = Verify(row, app, route, end.Kind.RuleKey, action: null, end.RightId, member: null);
        var problem = verified is null ? refusal
            : kinds.KindOf(verified) != end.Kind ? NotNoticeCode
            : !EngineTaskRow.IsOpenWork(row) ? NotOpenCode
            : !Outcomes.Events.EngineTaskOrigin.IsCreateTaskRowOf(verified, verified.SourceActionId ?? Guid.Empty) ? MatchKeyChangedCode
            : null;
        if (problem is not null)
        {
            _logger.LogInformation("[RULES-WRITE] Refused the end of a notice ({Code}): event {EventId}, run {RunId}.", problem, end.EventId, route.RunId);
            return EngineEventWriteResult.Refused(problem);
        }

        var outcome = Outcomes.Events.CompletionOutcomeChoice.Of(end.Outcome);
        var status = ClosureStatusFor(outcome);
        var update = new EngineEventUpdate(end.EventId, verified!.Stamp)
        {
            CompletionOutcome = outcome,
            StatusCode = status,
            CompletedDate = status == EventStatusCode.Completed ? end.EndedOn : null,
            ClosedBy = app,
            ClosedOn = end.EndedOn,
        };
        var written = await WriteClosesAsync(
                route, [(end.EventId, CloseFields(row, route, update, Outcomes.Fields.FieldValueSource.Engine), version)], closureRecord: null, ct)
            .ConfigureAwait(false);
        _logger.LogInformation("[RULES-WRITE] The end of a notice as {CompletionOutcome} for {Reason}: {Outcome}; event {EventId}, run {RunId}.",
            end.Outcome, end.Reason, written.Outcome, end.EventId, route.RunId);
        return written;
    }

    /// <summary>Whether <paramref name="reason"/> has the form of a stable code: lower-case words, dots, underscores and digits.</summary>
    private static bool IsReasonCode(string? reason) =>
        reason is { Length: > 0 and <= 100 } && reason.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_');

    /// <summary>
    /// Task 405n (slice 2c; uac-r2 2026-12-24): a new recalculation's held date change REPLACES the ones held before it for the same field of the same row, so a
    /// person has one item to settle. In ONE all-or-nothing conditional write: the item of the new proposal, when it was there already, takes this run's id, rule
    /// stamps and text (and is open again when it was closed by an earlier replacement), and every other open one is closed as not applicable, by the application.
    /// A recalculation that decided the field and holds nothing for it names no kept item, and then every open one is closed the same way.
    /// </summary>
    /// <remarks>
    /// <para>For held date changes only ReplaceHeldChangesAsync closes them, from its one caller, never a held Task, and never a row that a person changed or
    /// closed.</para>
    /// Only a verified held change whose last writer was this application is written (<see cref="Evaluation.RunRecorder.IntegrityOf"/>, as the acceptance asks
    /// it): one a person changed or closed stays as it is, and so does one that is not verified. Nothing to do is
    /// <see cref="EngineEventWriteOutcome.Written"/> with no column. A repeat finds nothing to do. A read that faults is thrown.
    /// </remarks>
    internal async Task<EngineEventWriteResult> ReplaceHeldChangesAsync(EngineRunRoute route, EngineEventHeldReplacement replacement, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        if (route is null || !route.IsKnown || route.Kind != EngineRunKind.Recalculation)
            return EngineEventWriteResult.Refused(route is { IsKnown: true } ? ReplaceRouteCode : RouteUnknownCode);
        if (replacement.Stamp.Problem() is not null)
            return EngineEventWriteResult.Refused(StampIncompleteCode);
        if (replacement.KeptId == Guid.Empty || replacement.SourceActionId == Guid.Empty || replacement.KeptId is null != replacement.Description is null)
            return EngineEventWriteResult.Refused(InvalidEventCode);

        // Active and inactive rows alike; open is the status's own meaning.
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineRowSeal.With(
                EngineEventColumns.RunId, EngineEventColumns.FieldProvenance, EngineEventColumns.CompletionOutcome, EventStateColumns.StatusCode,
                Evaluation.RunRecorder.ModifiedByColumn, Evaluation.RunRecorder.ModifiedOnBehalfByColumn, VersionNumberColumn)),
            NoLock = false,
        };
        query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.Equal, replacement.SourceActionId);
        query.Criteria.AddCondition(Outcomes.Events.CreateTaskHandler.TypeCodeColumn, ConditionOperator.Equal, Outcomes.Fields.HeldFieldChange.TypeCode);
        var found = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        if (found.MoreRecords)
            throw new InvalidOperationException("The Action has more held changes than one read returns.");

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var updates = new List<(Guid id, Dictionary<string, object> fields, long rowVersion)>();
        foreach (var row in found.Entities.OrderBy(r => r.Id))
        {
            if (EngineRowSeal.VerifyAndLog(row, app, _logger, "replace a held change").Verified is not { } own
                || Outcomes.Fields.HeldFieldChange.TryParseKey(own.IntentKey) is not { } key
                || key.TargetId != replacement.TargetId || !string.Equals(key.Column, replacement.Column, StringComparison.Ordinal)
                || Evaluation.RunRecorder.IntegrityOf(row, app) != Evaluation.RunIntegrity.Intact)
            {
                continue;
            }

            var isOpen = row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode) is { } status && EventStatusCode.IsOpenWork(status.Value);
            var fields = row.Id != replacement.KeptId
                ? isOpen ? HeldChangeClosed(row, route, replacement, app) : null
                : isOpen || WasReplaced(row, app) ? HeldChangeRefreshed(row, own, route, replacement, isOpen) : null;
            if (fields is null)
                continue;
            if (!TryRowVersion(row, out var version))
                return EngineEventWriteResult.Refused(RowVersionUnknownCode);
            updates.Add((row.Id, fields, version));
        }

        return updates.Count == 0
            ? new EngineEventWriteResult(EngineEventWriteOutcome.Written, null, [], [])
            : await WriteClosesAsync(route, updates, closureRecord: null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Task 405n (slice 2e; uac-r2): an evaluation planned a held renewal Task again from other facts. In ONE conditional write, for the version the renewal guard
    /// read under the lease, the item takes the run's id, its plan's rule stamps and the text that says which dates changed, and is resealed. It stays held.
    /// </summary>
    /// <remarks>
    /// <para><b>Who wrote the item last is not asked</b> (uac-r2, 2026-12-24): a person may have assigned it or added a note. The write holds the run id, the rule
    /// stamps, the seal and, when a date changed or the sentence about an instruction that was not applied is added or taken out (task 405ap), the description, and no other column, so everything
    /// else stays as the person left it.</para>
    /// <para>What the item is never changes: its key, right, Action, member and rule are identity stamps, and a plan that differs in one of them is refused.</para>
    /// <para><b>Order of checks; nothing is written on any of them.</b> (1) An evaluation's route, a whole stamp and a whole request. (2) The row: gone is
    /// <see cref="EngineEventWriteOutcome.NotFound"/>; at another version, or of another run than the caller read its plan from, is
    /// <see cref="EngineEventWriteOutcome.Conflict"/>. (3) Verified as it is, its seal included, and the same rule, Action, right and member. (4) Still waiting for a
    /// person by its own status, with nothing a confirmation writes on it (<see cref="NotHeldItemCode"/>). (5) Room for the lines above the text that is there
    /// (<see cref="DescriptionFullCode"/>), and for the sentence about an instruction that was not applied (task 405ap).</para>
    /// </remarks>
    internal async Task<EngineEventWriteResult> PlanHeldItemAgainAsync(EngineRunRoute route, EngineEventHeldPlan again, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(again);
        if (route is null || !route.IsKnown || route.Kind != EngineRunKind.Evaluation)
            return EngineEventWriteResult.Refused(route is { IsKnown: true } ? HeldPlanRouteCode : RouteUnknownCode);
        if (again.Stamp?.Problem() is not null || again.Stamp is null)
            return EngineEventWriteResult.Refused(StampIncompleteCode);
        if (again.EventId == Guid.Empty || again.SourceActionId == Guid.Empty || again.RightId == Guid.Empty
            || string.IsNullOrWhiteSpace(again.MemberKey) || string.IsNullOrWhiteSpace(again.ExpectedRowVersion))
        {
            return EngineEventWriteResult.Refused(InvalidEventCode);
        }

        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineRowSeal.With(
                EngineEventColumns.RunId, EngineEventColumns.ConfirmationState, EventStateColumns.StatusCode, EventStateColumns.DueDate, EngineEventColumns.FinalDueDate,
                Core.PlanExecutor.DescriptionColumn, VersionNumberColumn)),
            TopCount = 1,
            NoLock = false,
        };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, again.EventId);
        var row = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        if (row is null)
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);
        if (!string.Equals(VersionOf(row), again.ExpectedRowVersion, StringComparison.Ordinal)
            || !string.Equals(row.GetAttributeValue<string>(EngineEventColumns.RunId), again.PlannedByRun, StringComparison.Ordinal))
        {
            _logger.LogInformation("[RULES-WRITE] A held item changed before it was planned again; nothing written: event {EventId}, run {RunId}.", again.EventId, route.RunId);
            return new EngineEventWriteResult(EngineEventWriteOutcome.Conflict, RowChangedCode, [], []);
        }

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var (verified, refusal) = Verify(row, app, route, again.Stamp.RuleKey, again.SourceActionId, again.RightId, again.MemberKey);
        if (verified is null)
            return EngineEventWriteResult.Refused(refusal!);
        var stored = row.GetAttributeValue<string>(Core.PlanExecutor.DescriptionColumn);
        var said = Core.NotAppliedSentence.TextOf(stored, again.NotApplied);
        var description = again.DateLines.Count > 0 ? Core.HeldItemDates.Above(said, again.DateLines, Core.PlanExecutor.DescriptionMaxLength)
            : said is { Length: > Core.PlanExecutor.DescriptionMaxLength } ? null : said ?? string.Empty;
        if ((!Outcomes.Events.EngineTaskOrigin.AwaitsAPerson(row) ? NotHeldItemCode : description is null ? DescriptionFullCode : null) is { } problem)
        {
            _logger.LogInformation("[RULES-WRITE] Refused to plan a held item again ({Code}): event {EventId}, run {RunId}.", problem, again.EventId, route.RunId);
            return EngineEventWriteResult.Refused(problem);
        }

        var fields = StampColumns(route, again.Stamp).Where(c => !EngineEventColumns.IdentityStamps.Contains(c.Key))
            .ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        if (!string.Equals(description, stored ?? string.Empty, StringComparison.Ordinal))
            fields[Core.PlanExecutor.DescriptionColumn] = description!.Length == 0 ? DBNull.Value : description;

        fields[EngineEventColumns.EngineSeal] = EngineRowSeal.Reseal(verified, fields); // last, as in every other write
        try
        {
            await _dataverse.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, again.EventId, again.ExpectedRowVersion, fields, ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            _logger.LogInformation("[RULES-WRITE] A held item changed while it was planned again; nothing written: event {EventId}, run {RunId}.", again.EventId, route.RunId);
            return new EngineEventWriteResult(EngineEventWriteOutcome.Conflict, RowChangedCode, [], []);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && DataverseServiceClientImpl.IsRecordNotFound(ex))
        {
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);
        }

        _logger.LogInformation("[RULES-WRITE] A held item was planned again: event {EventId}, run {RunId}, {Count} column(s).", again.EventId, route.RunId, fields.Count);
        return new EngineEventWriteResult(EngineEventWriteOutcome.Written, null, fields.Keys.Order(StringComparer.Ordinal).ToList(), []);
    }

    /// <summary>
    /// Task 405ap: an open renewal Task that is there already gets the sentence that an instruction was not applied to its period, or loses it, as the plan of now says
    /// (<see cref="Core.NotAppliedSentence"/>). One conditional write of the description and of no other column, for the version the renewal guard read under the lease.
    /// </summary>
    /// <remarks>
    /// <para><b>No stamp and no run.</b> The Task stays the one of the run that made it, and the description is not a sealed value, so the seal verifies as before and is not written. As after
    /// every write of the engine, the application is the row's last writer.</para>
    /// <para><b>Order of checks; nothing is written on any of them.</b> (1) An evaluation's route and a whole request, for a Task of a renewal period's open side: a do-not-pay record never
    /// says it. (2) The row: gone is <see cref="EngineEventWriteOutcome.NotFound"/>; at another version is <see cref="EngineEventWriteOutcome.Conflict"/>. (3) Verified as it is, its seal
    /// included, and the same rule, Action, right and member. (4) Open work (<see cref="NotOpenWorkCode"/>). (5) Room for the whole text (<see cref="DescriptionFullCode"/>). A text that
    /// says it already, or never did, needs no write: <see cref="EngineEventWriteOutcome.Written"/> with no column.</para>
    /// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="PlanHeldItemAgainAsync"/> writes the same sentence to a held item. (2) Extension: that write gives an item
    /// the stamps, run and seal of another plan and refuses a confirmed Task; an open Task keeps all three. (3) Cost of doing nothing: the open Tasks a period already has would not say that nobody
    /// has decided it, or would go on saying so after somebody has.</para>
    /// </remarks>
    internal async Task<EngineEventWriteResult> SetNotAppliedTextAsync(EngineRunRoute route, EngineEventNotAppliedText change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (route is null || !route.IsKnown || route.Kind != EngineRunKind.Evaluation)
            return EngineEventWriteResult.Refused(route is { IsKnown: true } ? HeldPlanRouteCode : RouteUnknownCode);
        if (change.EventId == Guid.Empty || change.SourceActionId == Guid.Empty || change.RightId == Guid.Empty || string.IsNullOrWhiteSpace(change.RuleKey)
            || string.IsNullOrWhiteSpace(change.ExpectedRowVersion) || RenewalTaskMember.TaskPeriodOf(change.MemberKey) is null)
        {
            return EngineEventWriteResult.Refused(InvalidEventCode);
        }

        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineRowSeal.With(
                EngineEventColumns.ConfirmationState, EventStateColumns.StateCode, EventStateColumns.StatusCode, Core.PlanExecutor.DescriptionColumn, VersionNumberColumn)),
            TopCount = 1,
            NoLock = false,
        };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, change.EventId);
        var row = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        if (row is null)
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);
        if (!string.Equals(VersionOf(row), change.ExpectedRowVersion, StringComparison.Ordinal))
            return NotAppliedTextConflict(route, change);

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var (verified, refusal) = Verify(row, app, route, change.RuleKey, change.SourceActionId, change.RightId, change.MemberKey);
        if (verified is null)
            return EngineEventWriteResult.Refused(refusal!);
        var stored = row.GetAttributeValue<string>(Core.PlanExecutor.DescriptionColumn);
        var text = Core.NotAppliedSentence.TextOf(stored, change.Applies);
        var same = string.Equals(text, stored, StringComparison.Ordinal);
        if ((!EngineTaskRow.IsOpenWork(row) ? NotOpenWorkCode : !same && text is { Length: > Core.PlanExecutor.DescriptionMaxLength } ? DescriptionFullCode : null) is { } problem)
        {
            _logger.LogInformation("[RULES-WRITE] Refused to change the text of a renewal Task ({Code}): event {EventId}, run {RunId}.", problem, change.EventId, route.RunId);
            return EngineEventWriteResult.Refused(problem);
        }

        if (same)
            return new EngineEventWriteResult(EngineEventWriteOutcome.Written, null, [], []);

        try
        {
            await _dataverse.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, change.EventId, change.ExpectedRowVersion,
                new Dictionary<string, object>(StringComparer.Ordinal) { [Core.PlanExecutor.DescriptionColumn] = string.IsNullOrEmpty(text) ? DBNull.Value : text }, ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            return NotAppliedTextConflict(route, change);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && DataverseServiceClientImpl.IsRecordNotFound(ex))
        {
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);
        }

        _logger.LogInformation("[RULES-WRITE] A renewal Task says whether an instruction was not applied ({Applies}): event {EventId}, run {RunId}.", change.Applies, change.EventId, route.RunId);
        return new EngineEventWriteResult(EngineEventWriteOutcome.Written, null, [Core.PlanExecutor.DescriptionColumn], []);
    }

    private EngineEventWriteResult NotAppliedTextConflict(EngineRunRoute route, EngineEventNotAppliedText change)
    {
        _logger.LogInformation("[RULES-WRITE] A renewal Task changed before its text was written; nothing written: event {EventId}, run {RunId}.", change.EventId, route.RunId);
        return new EngineEventWriteResult(EngineEventWriteOutcome.Conflict, RowChangedCode, [], []);
    }

    private static Dictionary<string, object> HeldChangeClosed(Entity row, EngineRunRoute route, EngineEventHeldReplacement replacement, Guid app) =>
        CloseFields(row, route, new EngineEventUpdate(row.Id, replacement.Stamp)
        {
            CompletionOutcome = ReplacedOutcome,
            StatusCode = ClosureStatusFor(ReplacedOutcome),
            ClosedBy = app,
            ClosedOn = DateOnly.FromDateTime(DateTime.UtcNow),
        }, Outcomes.Fields.FieldValueSource.Engine);

    /// <summary>The item of the new proposal under this run, or null when it is already.</summary>
    private static Dictionary<string, object>? HeldChangeRefreshed(
        Entity row, VerifiedEngineRow own, EngineRunRoute route, EngineEventHeldReplacement replacement, bool isOpen)
    {
        if (isOpen && string.Equals(row.GetAttributeValue<string>(EngineEventColumns.RunId), route.RunId.ToString("D"), StringComparison.OrdinalIgnoreCase))
            return null;
        var fields = StampColumns(route, replacement.Stamp).Where(c => !EngineEventColumns.IdentityStamps.Contains(c.Key))
            .ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        fields[Core.PlanExecutor.DescriptionColumn] = replacement.Description!;
        if (!isOpen)
        {
            AddStatus(fields, EventStatusCode.Open, completedDate: null);
            fields[EngineEventColumns.CompletionOutcome] = DBNull.Value;
        }

        fields[EngineEventColumns.EngineSeal] = EngineRowSeal.Reseal(own, fields); // last, as in every other write
        return fields;
    }

    /// <summary>The outcome of a held change that a newer one replaced.</summary>
    internal static readonly int ReplacedOutcome =
        Outcomes.Events.CompletionOutcomeChoice.Of(Spaarke.Rules.Model.ContentCompletionOutcome.NotApplicable);

    /// <summary>Whether <paramref name="row"/> was closed by <see cref="ReplaceHeldChangesAsync"/> and by nobody else: its outcome, and the application as its closer.</summary>
    internal static bool WasReplaced(Entity row, Guid app) =>
        row.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value == ReplacedOutcome
        && Outcomes.Fields.FieldProvenance.Read(row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance)) is { } entries
        && entries.TryGetValue(EngineEventColumns.CompletionOutcome, out var closed)
        && string.Equals(closed.ClosedBy, app.ToString("D"), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The columns of one close (task 409a; task 411a reuses it for a miss): the owner-built status triple, the outcome, the run id, and the
    /// outcome's provenance entry naming the closer as <paramref name="source"/> (a person's close: Human; a miss: Engine).
    /// </summary>
    private static Dictionary<string, object> CloseFields(Entity row, EngineRunRoute route, EngineEventUpdate close, Outcomes.Fields.FieldValueSource source)
    {
        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        AddStatus(fields, close.StatusCode!.Value, close.CompletedDate);
        var outcome = close.CompletionOutcome!.Value;
        fields[EngineEventColumns.CompletionOutcome] = new OptionSetValue(outcome);
        fields[EngineEventColumns.RunId] = route.RunId.ToString("D");
        fields[EngineEventColumns.FieldProvenance] = Outcomes.Fields.FieldProvenance.With(
            row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance),
            [(EngineEventColumns.CompletionOutcome,
              Outcomes.Fields.FieldProvenanceEntry.For(source, outcome, route.RunId) with
              {
                  ClosedBy = close.ClosedBy!.Value.ToString("D"),
                  ClosedOn = close.ClosedOn!.Value.ToString(ClosedOnFormat, System.Globalization.CultureInfo.InvariantCulture),
                  CloseId = close.CloseId?.ToString("D"),
              })]);
        return fields;
    }

    /// <summary>
    /// The close's one all-or-nothing conditional write (task 409a; task 411a's miss takes it too). With <paramref name="closureRecord"/> (task 405b) the same
    /// row updates and the record's go in one <c>ExecuteTransaction</c>, the record last; each is conditional on its own row version.
    /// </summary>
    private async Task<EngineEventWriteResult> WriteClosesAsync(
        EngineRunRoute route, List<(Guid id, Dictionary<string, object> fields, long rowVersion)> updates, UpdateRequest? closureRecord, CancellationToken ct)
    {
        try
        {
            if (closureRecord is null)
            {
                await _dataverse.BulkUpdateIfRowVersionsMatchAsync(EngineEventColumns.Table, updates, ct).ConfigureAwait(false);
            }
            else
            {
                var rows = DataverseServiceClientImpl.BuildBulkUpdateTransaction(
                    EngineEventColumns.Table, updates.Select(u => (u.id, u.fields)).ToList(), updates.Select(u => (long?)u.rowVersion).ToList()).Requests;
                await _dataverse.ExecuteTransactionAsync([.. rows, closureRecord], ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is DBConcurrencyException
                                   || closureRecord is not null && (DataverseConcurrencyFault.IsVersionMismatch(ex) || IsMissingRecord(ex, updates.Count)))
        {
            _logger.LogInformation("[RULES-WRITE] A row changed between the read and the close; nothing written: run {RunId}, {Count} row(s).", route.RunId, updates.Count);
            return new EngineEventWriteResult(EngineEventWriteOutcome.Conflict, RowChangedCode, [], []);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && DataverseServiceClientImpl.IsRecordNotFound(ex))
        {
            _logger.LogInformation("[RULES-WRITE] A row was deleted between the read and the close; nothing written: run {RunId}.", route.RunId);
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);
        }

        _logger.LogInformation("[RULES-WRITE] Close applied: run {RunId}, {Count} row(s).", route.RunId, updates.Count);
        return new EngineEventWriteResult(EngineEventWriteOutcome.Written, null, updates[0].fields.Keys.Order(StringComparer.Ordinal).ToList(), []);
    }

    /// <summary>
    /// Task 405b: the transaction failed because the closure record, its last request, is gone. A change under the close, not an answer about the Task.
    /// </summary>
    private static bool IsMissingRecord(Exception ex, int recordIndex) =>
        ex is DataverseTransactionException { FailedRequestIndex: { } index } && index == recordIndex && DataverseServiceClientImpl.IsRecordNotFound(ex);

    /// <summary>
    /// Task 409b (design D2): turns the held item <see cref="EngineEventConfirm.EventId"/> into the Task its plan's intent describes, in ONE
    /// conditional write (<see cref="IGenericEntityService.BulkUpdateIfRowVersionsMatchAsync"/> of one row, the close's own primitive): its name and
    /// Task type, its dates, its assignee slots (tasks 404 and 421 K3: decided as at create, with the run's role map, and only for a slot still
    /// blank, never over an assignee already there; <see cref="AddConfirmAssigneesAsync"/>), and
    /// <c>sprk_confirmationstate</c> Confirmed. The row keeps its run id and every stamp (an update never rewrites the identity stamps, and the run id is
    /// what a later close reads its block plan by); the dates are recorded in the field provenance as the engine's, and the confirming person in the
    /// confirmation state's entry.
    /// </summary>
    /// <remarks>
    /// <para><b>Order of checks (each fails closed; nothing is written on a refusal).</b> (1) the route is a known <see cref="EngineRunKind.Confirmation"/>
    /// route, else <see cref="RouteUnknownCode"/> / <see cref="ConfirmRouteCode"/>; (2) the confirmation names a person, a Task type, and the dates its
    /// kind needs, else <see cref="ConfirmShapeCode"/>; (3) the stamp is complete, else <see cref="StampIncompleteCode"/>; (4) the row is read app-only
    /// with its row version: absent is <see cref="EngineEventWriteOutcome.NotFound"/>, not an engine row is <see cref="NotEngineEventCode"/>, another
    /// rule key is <see cref="RuleKeyMismatchCode"/>, another source Action or right is <see cref="MatchKeyChangedCode"/>, not verified is
    /// <see cref="NotEngineTaskCode"/> or <see cref="Core.ExecutorCodes.SealRefused"/> (task 405h); (5) the row is still a held item in this read, the one the write is bound to
    /// (<see cref="NotHeldItemCode"/>): Pending, the Confirm gate's Yellow band, open work, and carrying none of the columns the confirmation writes
    /// (a value a person entered is never overwritten, FR-17); (6) one conditional write, applied only while the row is at the version read: a change in
    /// between is <see cref="EngineEventWriteOutcome.Conflict"/>, a deletion <see cref="EngineEventWriteOutcome.NotFound"/>.</para>
    /// </remarks>
    internal async Task<EngineEventWriteResult> ConfirmAsync(EngineRunRoute route, EngineEventConfirm confirm, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(confirm);

        if (route is null || !route.IsKnown || route.Kind != EngineRunKind.Confirmation)
        {
            _logger.LogWarning("[RULES-WRITE] Refused a confirmation with no known confirmation route.");
            return EngineEventWriteResult.Refused(route is { IsKnown: true } ? ConfirmRouteCode : RouteUnknownCode);
        }

        if (!IsConfirmShape(confirm))
        {
            _logger.LogWarning("[RULES-WRITE] Refused a malformed confirmation: event {EventId}, run {RunId}.", confirm.EventId, route.RunId);
            return EngineEventWriteResult.Refused(ConfirmShapeCode);
        }

        if (confirm.Stamp is null || confirm.Stamp.Problem() is not null)
            return EngineEventWriteResult.Refused(StampIncompleteCode);

        var row = await ReadForConfirmAsync(confirm.EventId, ct).ConfigureAwait(false);
        if (row is null)
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);

        // Task 409c and 408b B1: also the source Action and the right the confirming person was checked on, in the read the write is bound to.
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var (verified, refusal) = Verify(row, app, route, confirm.Stamp.RuleKey, confirm.SourceActionId, confirm.ExpectedRightId, member: null);
        if (verified is null)
            return EngineEventWriteResult.Refused(refusal!);

        if (!Outcomes.Events.EngineTaskOrigin.IsHeldItem(row))
        {
            _logger.LogInformation("[RULES-WRITE] Refused a confirmation: the event is not a held item awaiting one: event {EventId}, run {RunId}.", confirm.EventId, route.RunId);
            return EngineEventWriteResult.Refused(NotHeldItemCode);
        }

        if (!TryRowVersion(row, out var version))
            return EngineEventWriteResult.Refused(RowVersionUnknownCode);

        // Task 405n: the person decided on a version; what is on the row now was not what they saw.
        if (confirm.ExpectedRowVersion is { } expected && !string.Equals(expected, VersionOf(row), StringComparison.Ordinal))
        {
            _logger.LogInformation("[RULES-WRITE] The event is not at the version the person confirmed; nothing written: event {EventId}, run {RunId}.", confirm.EventId, route.RunId);
            return new EngineEventWriteResult(EngineEventWriteOutcome.Conflict, RowChangedCode, [], []);
        }

        var effect = confirm.Effect;
        var fields = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [Outcomes.Events.CreateTaskHandler.NameColumn] = effect.Name,
            [Outcomes.Events.CreateTaskHandler.TypeCodeColumn] = effect.TypeCode,
            [EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Confirmed),
        };
        var dates = new List<(string Column, DateOnly Value)>();
        if (effect.BaseDate is { } baseDate)
        {
            fields[EngineEventColumns.BaseDate] = AsCalendarDate(baseDate);
            dates.Add((EngineEventColumns.BaseDate, baseDate));
        }

        if (effect.DueDate is { } due)
        {
            // A new Task's first due date: the owner builds it, and no reschedule stamp is kept (a never-scheduled Task is not rescheduled).
            AddDueDate(fields, due, initial: true);
            dates.Add((EventStateColumns.DueDate, due));
        }

        if (effect.FinalDueDate is { } bar)
        {
            fields[EngineEventColumns.FinalDueDate] = AsCalendarDate(bar);
            dates.Add((EngineEventColumns.FinalDueDate, bar));
        }

        // Task 404 (owner 2026-12-10): a Task follows Assigned To, decided once from the source Action, as at create. Task 421 K3: with the role map
        // the create would have applied. A held item is made unassigned, so a Task confirmed from one is assigned here, slot by slot, only where a
        // person has not already assigned the item while it waited (never overwritten).
        var assigneesNotFilled = effect.IsTask ? await AddConfirmAssigneesAsync(fields, row, confirm, ct).ConfigureAwait(false) : null;

        var entries = dates.Select(d => (d.Column, Outcomes.Fields.FieldProvenanceEntry.For(Outcomes.Fields.FieldValueSource.Engine, d.Value, route.RunId))).ToList();
        entries.Add((EngineEventColumns.ConfirmationState,
            Outcomes.Fields.FieldProvenanceEntry.For(Outcomes.Fields.FieldValueSource.Human, (int)EngineConfirmationState.Confirmed, route.RunId) with
            {
                ConfirmedBy = confirm.ConfirmedBy.ToString("D"),
            }));
        fields[EngineEventColumns.FieldProvenance] = Outcomes.Fields.FieldProvenance.With(row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance), entries);

        // Task 405h: last, over the values just verified and the type and base date this write gives the row.
        fields[EngineEventColumns.EngineSeal] = EngineRowSeal.Reseal(verified, fields);

        try
        {
            await _dataverse.BulkUpdateIfRowVersionsMatchAsync(EngineEventColumns.Table, [(confirm.EventId, fields, version)], ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            _logger.LogInformation("[RULES-WRITE] The event changed between the read and the confirmation; nothing written: event {EventId}, run {RunId}.", confirm.EventId, route.RunId);
            return new EngineEventWriteResult(EngineEventWriteOutcome.Conflict, RowChangedCode, [], []);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && DataverseServiceClientImpl.IsRecordNotFound(ex))
        {
            _logger.LogInformation("[RULES-WRITE] The event was deleted between the read and the confirmation; nothing written: event {EventId}, run {RunId}.", confirm.EventId, route.RunId);
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);
        }

        _logger.LogInformation("[RULES-WRITE] Confirmation applied: event {EventId}, run {RunId}, {Count} column(s).", confirm.EventId, route.RunId, fields.Count);
        return new EngineEventWriteResult(EngineEventWriteOutcome.Written, null, fields.Keys.Order(StringComparer.Ordinal).ToList(), [])
        {
            AssigneesNotFilled = assigneesNotFilled,
        };
    }

    /// <summary>Task 409b: a confirmation names a person, a Task type, and what its kind needs (a Task its due date, a system Action its base date).</summary>
    private static bool IsConfirmShape(EngineEventConfirm confirm) =>
        confirm.EventId != Guid.Empty && confirm.SourceActionId != Guid.Empty && confirm.ConfirmedBy != Guid.Empty
        && confirm.Effect is { } effect
        && !string.IsNullOrWhiteSpace(effect.Name) && effect.Name.Length <= Outcomes.Events.CreateTaskHandler.NameMaxLength
        && !string.IsNullOrWhiteSpace(effect.TypeCode)
        && (effect.IsTask
            ? effect.DueDate is not null && effect.BaseDate is null
            : effect.BaseDate is not null && effect.DueDate is null && effect.FinalDueDate is null);

    /// <summary>
    /// Task 421 K3 (binding hand-off to 409b; notes/task-421-task-assignment.md 2.7 and 3.3): the assignee slots a confirmed Task gets, added to
    /// <paramref name="fields"/>. Only a slot that is blank in <paramref name="row"/> (the read the conditional write is bound to) is asked for or
    /// written: a person may have assigned the held item while it waited, and that is never overwritten (FR-17; a change after the read is a
    /// conflict). The decision is the create's own (<see cref="EngineEventCreator.DecideAssigneesAsync"/>: the closed role map, the record the
    /// Task is about, active contacts whose external access was not removed, task 404's fallback for <c>sprk_assignedto</c>), so create and
    /// confirm cannot drift. A failed read leaves its slots blank with a coded warning (421 K2), and so does a run whose settings could not be
    /// read (<see cref="EngineEventConfirm.AssigneesUnavailable"/>); the confirmation itself goes on. Returns the code of such a fault (uac-r2 pass 1
    /// F2: carried out to the confirm's answer), or null when the decision ran (a slot may still be blank for a per-slot reason, logged).
    /// </summary>
    private async Task<string?> AddConfirmAssigneesAsync(Dictionary<string, object> fields, Entity row, EngineEventConfirm confirm, CancellationToken ct)
    {
        var blank = TaskAssigneeRoles.Slots.Where(s => row.GetAttributeValue<EntityReference>(s.Column) is null).ToList();
        if (blank.Count == 0)
            return null;

        if (confirm.AssigneesUnavailable is { } reason)
        {
            foreach (var (slot, _, _) in blank)
            {
                _logger.LogWarning("task_assignee_blank: item={EventId} sourceAction={ActionId} slot={Slot} reason={Reason}",
                    confirm.EventId, confirm.SourceActionId, slot, reason);
            }

            return reason;
        }

        // The map, for the blank slots only: a slot a person filled is not read for. With Assigned To filled and no blank slot mapped, nothing is decided.
        string? CodeIfBlank(TaskAssigneeSlot slot) => blank.Any(b => b.Slot == slot) ? confirm.AssigneeRoles?.CodeOf(slot) : null;
        var roles = new TaskAssigneeCodes(CodeIfBlank(TaskAssigneeSlot.AssignedTo), CodeIfBlank(TaskAssigneeSlot.AssignedTo1), CodeIfBlank(TaskAssigneeSlot.AssignedTo2));
        var mapsABlankSlot = TaskAssigneeRoles.Slots.Any(s => roles.CodeOf(s.Slot) is not null);
        if (!mapsABlankSlot && blank.All(b => b.Slot != TaskAssigneeSlot.AssignedTo))
            return null;

        // A filled Assigned To is not decided at all (uac-r2 pass 1 F1, 421 K3-b): no fallback is computed for it, its contact id is not in the state
        // query, and no blank warning names it.
        var decided = await EngineEventCreator.DecideAssigneesReportingAsync(_dataverse, confirm.SourceActionId, mapsABlankSlot ? roles : null, _logger, ct,
                assignedToTaken: blank.All(b => b.Slot != TaskAssigneeSlot.AssignedTo))
            .ConfigureAwait(false);
        foreach (var (slot, column, _) in blank)
        {
            if (decided.Assignees.TryGetValue(slot, out var contact))
                fields[column] = new EntityReference("contact", contact);
        }

        return decided.NotFilled;
    }

    /// <summary>
    /// Task 405h: the verified row of <paramref name="row"/>, the read a write is bound to, or the code that refuses the write. Two questions, one answer:
    /// is the row the one the caller was checked on (its rule key, and the source Action, right and member key the caller names; tasks 409c, 408b B1,
    /// 413a-3), and are its stamps the engine's (<see cref="EngineRowSeal.Verify"/>). Both must hold. When both fail, the code names the first: the caller
    /// must check its person again on the row as it is now.
    /// </summary>
    private (VerifiedEngineRow? Verified, string? Refusal) Verify(
        Entity row, Guid app, EngineRunRoute route, string ruleKey, Guid? action, Guid? right, string? member)
    {
        var verdict = EngineRowSeal.VerifyAndLog(row, app, _logger, "engine write");
        var refusal = verdict.Reason == EngineRowSeal.NotEngine ? NotEngineEventCode
            : !string.Equals(row.GetAttributeValue<string>(EngineEventColumns.RuleKey), ruleKey, StringComparison.Ordinal) ? RuleKeyMismatchCode
            : !EngineEventColumns.StillNames(row, action, right)
              || member is not null && !string.Equals(row.GetAttributeValue<string>(EngineEventColumns.MemberKey), member, StringComparison.Ordinal) ? MatchKeyChangedCode
            : verdict.Reason == EngineRowSeal.NotAppCreated ? right is null ? NotEngineTaskCode : MatchKeyChangedCode
            : verdict.Verified is null ? Core.ExecutorCodes.SealRefused
            : null;
        if (refusal is null)
            return (verdict.Verified, null);

        if (refusal != Core.ExecutorCodes.SealRefused)
            _logger.LogWarning("[RULES-WRITE] Refused an engine write ({Code}): event {EventId}, run {RunId}.", refusal, row.Id, route.RunId);
        return (null, refusal);
    }

    /// <summary>The row a confirmation checks, with its gate state and the columns it would write; <see langword="null"/> when it does not exist.</summary>
    private async Task<Entity?> ReadForConfirmAsync(Guid eventId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineRowSeal.With(
            [
                EngineEventColumns.FieldProvenance, EngineEventColumns.ConfirmationState, EngineEventColumns.ConfidenceBand,
                EventStateColumns.StatusCode, EventStateColumns.StateCode, EventStateColumns.DueDate, EngineEventColumns.FinalDueDate, VersionNumberColumn,
                // The three assignee slots (task 421 K3): an unread slot would look blank and be overwritten.
                .. TaskAssigneeRoles.Slots.Select(s => s.Column),
            ])),
            TopCount = 1,
            NoLock = false,
        };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, eventId);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }

    /// <summary>
    /// Task 409a: a close names a person, a valid outcome with its own status, a date exactly with Completed, and no field member. Task 408b B1: and the source
    /// Action and the right it was checked on, so a caller cannot leave out what the write is checked against.
    /// </summary>
    private static bool IsCloseShape(EngineEventUpdate close) =>
        close.EventId != Guid.Empty
        && close.ClosedBy is { } person && person != Guid.Empty
        && close.ExpectedSourceActionId is { } action && action != Guid.Empty
        && close.ExpectedRightId is { } right && right != Guid.Empty
        && close.CompletionOutcome is { } outcome && CloseOutcomeChoices.Contains(outcome)
        && close.StatusCode == ClosureStatusFor(outcome)
        && (close.CompletedDate is not null) == (close.StatusCode == EventStatusCode.Completed)
        && close.ClosedOn is { } closedOn && (close.CompletedDate is null || close.CompletedDate == closedOn)
        && close.FinalDueDate is null && close.BaseDate is null && close.DueDate is null
        && close.ExpectedCurrent is null && close.AcceptedBy is null && close.RaisedOver is null;

    /// <summary>
    /// Task 408b-2: only the first close (the person's own Task) may have a close id, and then it is the run's id and the close record goes in the same transaction: a Task never names a close
    /// that no record holds.
    /// </summary>
    private static bool AreCloseIds(EngineRunRoute route, IReadOnlyList<EngineEventUpdate> closes, UpdateRequest? closureRecord) =>
        closes.Skip(1).All(c => c.CloseId is null) && (closes[0].CloseId is not { } id || id == route.RunId && closureRecord is not null);

    /// <summary>The row version as text, from the SDK row version or <c>versionnumber</c>; null when the row carries neither.</summary>
    internal static string? VersionOf(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var version = row.RowVersion
            ?? (row.GetAttributeValue<long?>(VersionNumberColumn) is { } number
                ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : null);
        return string.IsNullOrWhiteSpace(version) ? null : version;
    }

    /// <summary>The row version as a number (the bulk conditional write's form), from the SDK row version or <c>versionnumber</c>.</summary>
    internal static bool TryRowVersion(Entity row, out long version)
    {
        if (row.RowVersion is { } text && long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out version))
            return true;
        if (row.GetAttributeValue<long?>(VersionNumberColumn) is { } number)
        {
            version = number;
            return true;
        }

        version = 0;
        return false;
    }

    /// <summary>The row a close checks, with its status and provenance; <see langword="null"/> when it does not exist.</summary>
    private async Task<Entity?> ReadForCloseAsync(Guid eventId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineRowSeal.With(
                EngineEventColumns.FieldProvenance, EngineEventColumns.CompletionOutcome, EventStateColumns.StatusCode, EventStateColumns.StateCode, VersionNumberColumn,
                // Task 411a: what a miss also checks in this read (Pending, the decided due date).
                EngineEventColumns.ConfirmationState, EventStateColumns.DueDate)),
            TopCount = 1,
            NoLock = false,
        };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, eventId);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }

    /// <summary>
    /// Task 409a (D1, Q-404-2's "SDK form of AddStatus"): the status triple, built by its one owner (<see cref="EventStateColumns.AddStatus"/>,
    /// #3933) and translated from its Web API shapes into the SDK values this conditional write sends: the status and state as option values,
    /// the completed date's <c>yyyy-MM-dd</c> into a calendar date. A column the owner adds that is not translated here fails the close (fail
    /// closed). This translation is a reviewed baseline site of the #3933 guard in this file (<c>EventStateWriteOwnerGuardTests</c>).
    /// </summary>
    private static void AddStatus(Dictionary<string, object> fields, int statusCode, DateOnly? completedDate)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal);
        EventStateColumns.AddStatus(body, statusCode, completedDate);
        foreach (var (column, value) in body)
        {
            switch (column)
            {
                case EventStateColumns.StatusCode when value is int status:
                    fields[EventStateColumns.StatusCode] = new OptionSetValue(status);
                    break;
                case EventStateColumns.StateCode when value is int state:
                    fields[EventStateColumns.StateCode] = new OptionSetValue(state);
                    break;
                case EventStateColumns.CompletedDate when value is string text:
                    fields[EventStateColumns.CompletedDate] = AsCalendarDate(DataverseDateOnly.Parse(text));
                    break;
                default:
                    throw new InvalidOperationException($"engine_write.status_shape: the status owner built {column}, which the engine writer does not translate.");
            }
        }
    }

    /// <summary>
    /// Task 404: the provenance column of an engine CREATE, for the allow-listed fields the create sets (<c>sprk_finalduedate</c>,
    /// <c>sprk_basedate</c> and, task 413a-1, the engine-only working due date <c>sprk_duedate</c>, as <c>yyyy-MM-dd</c> text): each is recorded
    /// as the engine's, so a later engine write may change its own value and a person's edit after it reads as manual (the hash no longer
    /// matches). Empty when the create sets none of them.
    /// </summary>
    internal static IReadOnlyDictionary<string, object> CreateProvenanceColumns(EngineRunRoute route, IReadOnlyDictionary<string, object?> columns)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(columns);
        var entries = new List<(string Column, Outcomes.Fields.FieldProvenanceEntry Entry)>();
        foreach (var column in (string[])[EngineEventColumns.FinalDueDate, EngineEventColumns.BaseDate, EventStateColumns.DueDate])
        {
            if (columns.TryGetValue(column, out var value) && value is string text
                && DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
            {
                entries.Add((column, Outcomes.Fields.FieldProvenanceEntry.For(Outcomes.Fields.FieldValueSource.Engine, date, route.RunId)));
            }
        }

        return entries.Count == 0
            ? new Dictionary<string, object>(StringComparer.Ordinal)
            : new Dictionary<string, object>(StringComparer.Ordinal) { [EngineEventColumns.FieldProvenance] = Outcomes.Fields.FieldProvenance.With(null, entries) };
    }

    /// <summary>The provenance of one field this update changes: the engine's, or a person's accepted override.</summary>
    private static Outcomes.Fields.FieldProvenanceEntry ProvenanceEntry(EngineRunRoute route, EngineEventUpdate update, DateOnly value) =>
        route.Kind == EngineRunKind.HeldChangeAccept
            ? Outcomes.Fields.FieldProvenanceEntry.For(Outcomes.Fields.FieldValueSource.Human, value, route.RunId) with
            {
                Override = true,
                HeldChange = route.RunId.ToString("D"),
                AcceptedBy = update.AcceptedBy?.ToString("D"),
            }
            : Outcomes.Fields.FieldProvenanceEntry.For(Outcomes.Fields.FieldValueSource.Engine, value, route.RunId);

    /// <summary>The stamp columns both writes carry (no origin: an update never changes it).</summary>
    private static Dictionary<string, object> StampColumns(EngineRunRoute route, EngineEventStamp stamp)
    {
        var columns = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [EngineEventColumns.RuleKey] = stamp.RuleKey,
            [EngineEventColumns.RuleVersion] = stamp.RuleVersion,
            [EngineEventColumns.ReleaseId] = stamp.ReleaseId,
            [EngineEventColumns.ContentHash] = stamp.ContentHash,
            [EngineEventColumns.RunId] = route.RunId.ToString("D"),
        };
        if (stamp.EngineVersion is { } engineVersion)
            columns[EngineEventColumns.EngineVersion] = engineVersion;
        if (stamp.CalendarVersion is { } calendarVersion)
            columns[EngineEventColumns.CalendarVersion] = calendarVersion;
        return columns;
    }

    /// <summary>The refusal code when the row no longer meets what the caller decided on (task 413a-3 F1-1..F1-3), or <see langword="null"/>.</summary>
    /// <remarks>
    /// Order (uac-r2 pass 2 F1): the row's identity first (matching key, then engine Task), open work after. Recalculation claims a Task refused
    /// only as not open work, so a row that is BOTH re-pointed and completed must be refused for its key, never claimed for an Action it no
    /// longer belongs to.
    /// </remarks>
    private static string? RefusalOfCallerExpectations(EngineRunRoute route, EngineEventUpdate update, VerifiedEngineRow verified)
    {
        // The source Action and member key the row was matched on are compared where it is verified (Verify). uac-r2 K3 ruling: the row must still be a
        // plan's Task of that Action (its intent key).
        var row = verified.Row;
        if (update.ExpectedMatch is { } selected && !EngineTaskRow.IsCreateTaskRowOf(verified, selected.SourceActionId))
            return NotEngineTaskCode;

        if (update.RequireOpenWork && !EngineTaskRow.IsOpenWork(row))
            return NotOpenWorkCode;

        if (update.ExpectedRunId is { } expectedRun)
        {
            var lastRun = Guid.TryParse(row.GetAttributeValue<string>(EngineEventColumns.RunId), out var run) ? run : Guid.Empty;
            if (lastRun == Guid.Empty || (lastRun != expectedRun && lastRun != route.RunId))
                return RunSupersededCode;
        }

        return null;
    }

    /// <summary>The row with the columns the checks read and its version; <see langword="null"/> when it does not exist.</summary>
    private async Task<Entity?> ReadAsync(Guid eventId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            // Task 405h: the check's own columns (the stamps, the seal, who created the row) in the same row-versioned read.
            ColumnSet = new ColumnSet(EngineRowSeal.With(
                EngineEventColumns.FieldProvenance, EngineEventColumns.FinalDueDate, EventStateColumns.DueDate, VersionNumberColumn,
                "modifiedby", "modifiedon",
                // Task 413a-3 F1-1..F1-3: the caller's expectations.
                EventStateColumns.StateCode, EventStateColumns.StatusCode, EngineEventColumns.ConfirmationState, EngineEventColumns.RunId)),
            TopCount = 1,
            NoLock = false,
        };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, eventId);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }

    /// <summary>
    /// Task 413a-1 (design escalation D1(a), point 7): the working due date and its reschedule stamp, built by their one owner
    /// (<see cref="EventStateColumns.AddDueDate"/>, #3933) and translated from its Web API shapes into the SDK values this conditional update
    /// writes: the due date's <c>yyyy-MM-dd</c> into a calendar date, the reschedule time's UTC text into a UTC <see cref="DateTime"/>. No
    /// reschedule contact: the engine is no contact, and a person accepting a held change is a system user, recorded in the field's provenance.
    /// This translation is the #3933 guard's reviewed baseline site in this file (<c>EventStateWriteOwnerGuardTests</c>). A column the owner adds
    /// that is not translated here fails the write (fail closed), never goes out in the wrong shape.
    /// </summary>
    /// <remarks>
    /// Task 409b: <paramref name="initial"/> is a new Task's FIRST due date (a held item confirmed into its Task): the owner still builds the value,
    /// and its reschedule stamp is left out, because a Task that never had a due date is not rescheduled.
    /// </remarks>
    private static void AddDueDate(Dictionary<string, object> fields, DateOnly due, bool initial = false)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal);
        EventStateColumns.AddDueDate(body, due, rescheduledByContactId: null, DateTimeOffset.UtcNow);
        if (initial)
        {
            body.Remove(EventStateColumns.RescheduledDate);
            body.Remove(EventStateColumns.RescheduledByBind);
        }

        foreach (var (column, value) in body)
        {
            switch (column)
            {
                case EventStateColumns.DueDate when value is string text:
                    fields[EventStateColumns.DueDate] = AsCalendarDate(DataverseDateOnly.Parse(text));
                    break;
                case EventStateColumns.RescheduledDate when value is string text:
                    fields[EventStateColumns.RescheduledDate] = DateTime.ParseExact(text, "yyyy-MM-ddTHH:mm:ssZ",
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
                    break;
                default:
                    throw new InvalidOperationException($"engine_write.due_date_shape: the due-date owner built {column}, which the engine writer does not translate.");
            }
        }
    }

    /// <summary>A Date Only value as the SDK stores it: midnight, Unspecified (task 098: a Local value would shift the date).</summary>
    private static DateTime AsCalendarDate(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
}
