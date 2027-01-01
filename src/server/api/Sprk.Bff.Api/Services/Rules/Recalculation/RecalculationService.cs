using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;

namespace Sprk.Bff.Api.Services.Rules.Recalculation;

/// <summary>The stable codes of recalculation's compute, apply and rollback (ADR-015: codes and ids only). Each fits 50 characters.</summary>
internal static class RecalculationCodes
{
    /// <summary>
    /// Task 405ad: an engine Action whose source Action was deleted, and whose own right is proven (<see cref="Execution.SourceDeletedAction"/>) and ordinary. It is not
    /// calculated, and no date of its Tasks is written. A change set counts it (<see cref="NotCalculatedActions"/>) apart from those whose right cannot be told.
    /// </summary>
    internal const string SourceActionDeleted = "rules.recalc.source_action_deleted";

    /// <summary>Rollback of an item whose before-value was empty: the writer cannot clear a date, so the item is reported, counted and left.</summary>
    internal const string RollbackEmptyBefore = "rules.recalc.rollback_empty_before";

    /// <summary>A check of the claim-row create faulted: the apply is retried (every write it made is a repeat on the retry).</summary>
    internal const string ClaimUnavailable = "rules.recalc.claim_unavailable";

    /// <summary>The row kept changing under the write: the item was not written after <see cref="RecalculationService.MaxWriteAttempts"/>.</summary>
    internal const string StillChanging = "rules.recalc.still_changing";

    /// <summary>
    /// uac-r2 pass 1 F1-3: rollback of an item whose Task was last written by another run than the change set's (a later run took the row, or
    /// the set was never applied to it): nothing is written.
    /// </summary>
    internal const string RollbackSuperseded = "rules.recalc.rollback_superseded";

    /// <summary>
    /// uac-r2 K3 ruling: a typed engine row under the Action that is not a plan's Task this application created (its intent key is not the
    /// Action's CreateTask key, or a person created it). Never selected or written; counted in the error count and
    /// <see cref="RecalculationChangeSet.NotSelectedCount"/>.
    /// </summary>
    internal const string RowNotSelected = "rules.recalc.row_not_selected";

    /// <summary>
    /// Rollback of an item whose column the change set's apply HELD (a held change that run raised for the Task and column, proposing the
    /// item's after-value): the run never wrote it, so there is nothing to roll back. Nothing is written.
    /// </summary>
    internal const string RollbackNotApplied = "rules.recalc.rollback_not_applied";

    /// <summary>
    /// Task 413a-4: an Action the job could not evaluate (no server-held right for it yet, or its facts or plan could not be had). Counted in
    /// the error count (a secure one only as waiting, the F4-1 rule) and listed nowhere.
    /// </summary>
    internal const string ActionUnevaluated = "rules.recalc.action_unevaluated";

    /// <summary>
    /// Task 411c R3 (uac-r2 ruling C): the matched Task is an engine row this application created for nobody (K3) but has no
    /// <c>sprk_engineright</c>, so apply and rollback write nothing to it and create nothing for it (no held change, no claim row). Never stamped
    /// from another lookup. A Task failing K3 itself is refused with the writer's code for the rule it fails,
    /// <see cref="EngineEventWriter.NotEngineEventCode"/> (unstamped) or <see cref="EngineEventWriter.NotEngineTaskCode"/> (not created by the app for nobody).
    /// </summary>
    internal const string TaskEngineRightUntrusted = "rules.recalc.task_engine_right_untrusted";

    /// <summary>
    /// Task 411c R3: a claim-only item's Task is gone since compute, so its engine right cannot be read and no claim row is created for it
    /// (its field items read <see cref="RecalculationItemState.NotFound"/>, as the writer answers).
    /// </summary>
    internal const string TaskNotFound = "rules.recalc.task_not_found";

    /// <summary>
    /// Task 411c S2 (uac-r2 pass 1 F2 of ruling C): a matched Task's own K3-checked <c>sprk_engineright</c> is not the right of its source Action's
    /// trusted evaluate run (a person changed it natively from R to X). Compute leaves the Task out of every item and counts it in the error
    /// count; apply and rollback write nothing to it and create nothing for it (no held change, no claim row), also for a change set that carries
    /// no Action right. Logged with ids only.
    /// </summary>
    internal const string TaskEngineRightMismatch = "rules.recalc.task_engine_right_mismatch";

    /// <summary>
    /// Task 405n: rollback of a renewal date while the release it came from is not the one in force. Nothing is written; the item can be rolled back once that
    /// release is in force again.
    /// </summary>
    internal const string RollbackReleaseInForce = "rules.recalc.rollback_release_in_force";

    /// <summary>
    /// Task 405n: rollback of a renewal date of a change set made for a corrected date, or of one that does not say what it was made for. Nothing is written.
    /// Its text for a person is <see cref="RollbackCorrectedDateText"/>.
    /// </summary>
    internal const string RollbackCorrectedDate = "rules.recalc.rollback_corrected_date";

    /// <summary>
    /// Task 405n (slice 2g): an apply or a rollback of a change set that is not valid (<see cref="RecalculationChangeSet.Problem"/>, or a stored one that cannot be
    /// read whole), for example one that still holds a claim-only item for a renewal period's Task. Refused whole, nothing written. What to do: calculate the
    /// change set again. Its text for a person is <see cref="CalculateAgainText"/>.
    /// </summary>
    internal const string CalculateAgain = "rules.recalc.calculate_again";

    /// <summary>Two or more Tasks under one matching key: nothing is decided for the key. Counted in the error count, never written.</summary>
    internal const string DuplicateTasks = "rules.recalc.duplicate_tasks";

    /// <summary>
    /// Task 405n (slice 2g): a renewal period's Task whose Task type is not the plan's. The engine gives a Task its type once, so the Task is not moved and gets
    /// no second one beside it. Counted in the error count, never written.
    /// </summary>
    internal const string TaskOtherType = "rules.recalc.task_other_type";

    /// <summary>
    /// Task 405n (slices 2h and 2i): a Task that a later version of the rule made than the version the plan holds, renewal or not. The plan's dates are not the
    /// Task's to take, so a person looks. Counted in the error count, and the Task is never written. For a Task that is not a renewal period's the plan's intent id
    /// is claimed too (a claim-only item, which moves no date), so an evaluation of the plan's version makes no second Task; a renewal period's Task has no item.
    /// </summary>
    internal const string TaskOfLaterVersion = "rules.recalc.task_of_later_version";

    /// <summary>A matched Task whose stamps, or the plan's, cannot be written down in an item of a change set. Counted in the error count, never written.</summary>
    internal const string TaskStampsUnusable = "rules.recalc.task_stamps_unusable";

    /// <summary>
    /// Task 405ad: the next period's Task of a corrected completion Action, for which the plan of the Action that answers instead has no Task of the same rule and
    /// member. It is neither superseded nor made again: a person looks. Counted in the error count, never written.
    /// </summary>
    internal const string AnsweringPlanDiffers = "rules.recalc.answering_plan_differs";

    /// <summary>
    /// Task 405ad: the Action a renewal date was planned by does not answer for its Task any more (or not yet: the Task's source Action was corrected since). The date
    /// is left as it is, by an apply and a rollback alike.
    /// </summary>
    internal const string AnsweringActionChanged = "rules.recalc.answering_action_changed";

    /// <summary>
    /// Task 408b-2: it could not be read which Tasks a person left out when recording an Action. The recalculation is not made and is tried again; never taken for "none".
    /// </summary>
    /// <remarks>Also a rollback that could not read or store the date of such a Task: it is tried again.</remarks>
    internal const string TaskChoiceUnavailable = "rules.recalc.task_choice_unavailable";

    /// <summary>Task 408b-2: rollback of the date of a left-out Task that the stored, trusted choice of its Action does not have (any more). Nothing is written.</summary>
    internal const string TaskChoiceNotFound = "rules.recalc.task_choice_not_found";

    /// <summary>
    /// Task 408b-2: rollback of the date of a left-out Task of a change set that does not say which run had given the date before (one stored before that was kept). The date stays.
    /// </summary>
    internal const string RollbackBeforeNotKnown = "rules.recalc.rollback_before_not_known";

    /// <summary>What a person reads beside a change set, and beside its result, when it leaves Actions out (<see cref="RecalculationChangeSet.Omitted"/>).</summary>
    internal const string IncompleteText =
        "This recalculation is incomplete: for some renewal periods it could not be checked which outcome holds, so their Tasks are not in it.";

    /// <summary>What a person reads for <see cref="CalculateAgain"/>.</summary>
    internal const string CalculateAgainText = "This recalculation cannot be used any more, so nothing was changed. Calculate it again.";

    /// <summary>What a person reads for <see cref="RollbackCorrectedDate"/>.</summary>
    internal const string RollbackCorrectedDateText = "This renewal date follows a corrected date. To change it back, correct that date again.";

    internal static readonly IReadOnlyList<string> All =
        [RollbackEmptyBefore, ClaimUnavailable, StillChanging, RollbackSuperseded, RowNotSelected, RollbackNotApplied, ActionUnevaluated,
            TaskEngineRightUntrusted, TaskNotFound, TaskEngineRightMismatch, RollbackReleaseInForce, RollbackCorrectedDate, CalculateAgain,
            DuplicateTasks, TaskOtherType, TaskOfLaterVersion, TaskStampsUnusable, AnsweringPlanDiffers, AnsweringActionChanged, TaskChoiceUnavailable,
            TaskChoiceNotFound, RollbackBeforeNotKnown];
}

/// <summary>One Action's already-evaluated input to <see cref="RecalculationService.ComputeAsync"/> (D-413 compute seam: 413a-4's job evaluates).</summary>
/// <param name="ActionId">The source Action whose Tasks are recalculated.</param>
/// <param name="Plan">Its plan under the current release and facts (anchor change) or the new release (release change).</param>
/// <param name="ReleaseId">The release the plan was evaluated under; one release per change set.</param>
/// <param name="ActionRightId">The right of the Action's own trusted evaluate run (<c>ActionTrustedRight.RightId</c>): the only right its Tasks may
/// carry as their <c>sprk_engineright</c> (task 411c S2, uac-r2 F2 of ruling C).</param>
internal sealed record RecalculationInput(Guid ActionId, OutcomePlan Plan, string ReleaseId, Guid ActionRightId)
{
    /// <summary>Task 405n: what the plan's renewal parts were made from; null when it has none or they are not known.</summary>
    public ActionRenewalInputs? Renewal { get; init; }
}

/// <summary>Where one change-set item ended in an apply or a rollback.</summary>
internal enum RecalculationItemState
{
    /// <summary>Written (or already the value: a repeat).</summary>
    Written,

    /// <summary>Held: a manual value or a value changed since compute; a held change awaits a person.</summary>
    Held,

    /// <summary>Held on a secure or Restricted target: no held change is raised (uac-r2 K3); it waits for 413c.</summary>
    HeldSecureWaiting,

    /// <summary>Rollback only: the before-value was empty and the writer cannot clear a date (<see cref="RecalculationCodes.RollbackEmptyBefore"/>).</summary>
    EmptyBefore,

    /// <summary>The Task no longer exists.</summary>
    NotFound,

    /// <summary>Refused for good, nothing written.</summary>
    Refused,

    /// <summary>The row kept changing under the write (<see cref="RecalculationCodes.StillChanging"/>).</summary>
    Conflict,

    /// <summary>Task 405n: a renewal date that cannot be decided now (the right's lease, or a read). Nothing written to it; the apply or rollback is tried again
    /// (<see cref="RecalculationWriteResult.RetryCode"/>).</summary>
    Unavailable,

    /// <summary>Task 405n, a rollback's preview only: the rollback would write it (or it already is the value).</summary>
    WouldBeWritten,

    /// <summary>
    /// Task 405n, an apply only: the plan leaves this renewal date as it is, and it still is that date. The older held changes of it are closed, except when
    /// <see cref="RecalculationItemOutcome.Note"/> says the facts could not be read.
    /// </summary>
    Unchanged,

    /// <summary>
    /// Task 405n: not written and not held: the held change of exactly this proposal is there already and is closed. It stays closed.
    /// <see cref="RecalculationItemOutcome.Code"/> says how it was closed (<see cref="HeldChangeSettled"/>) and <see cref="RecalculationItemOutcome.HeldChangeId"/> which it is.
    /// </summary>
    HeldChangeClosed,
}

/// <summary>
/// One item's outcome: ids, the column name, the state and a code. The only values are the two dates of a held change that is there already and not used
/// (<see cref="DateNow"/>, <see cref="DatePlanned"/>), for the person who started the recalculation. Never logged whole: logs carry ids and codes (ADR-015).
/// </summary>
internal sealed record RecalculationItemOutcome(Guid TaskId, string Column, RecalculationItemState State, string? Code = null, Guid? HeldChangeId = null)
{
    /// <summary>
    /// Task 405n: the comparison's answer beside the outcome, as a code, when the renewal switch is off and the answer was not "the same". It held nothing back.
    /// </summary>
    public string? Note { get; init; }

    /// <summary>The text a person reads for <see cref="Code"/>, for the code that has one.</summary>
    public string? Text => Code == RecalculationCodes.RollbackCorrectedDate ? RecalculationCodes.RollbackCorrectedDateText : HeldChangeSettled.TextOf(Code);

    /// <summary>Task 405n: the Task's date now, beside a <see cref="Text"/> that speaks of it; null when the Task has none, and on every other outcome.</summary>
    public DateOnly? DateNow { get; init; }

    /// <summary>Task 405n: the date the plan gives, beside a <see cref="Text"/> that speaks of it; null on every other outcome.</summary>
    public DateOnly? DatePlanned { get; init; }
}

/// <summary>
/// A rollback only (task 408b-2): where the date of one left-out Task ended. <see cref="RecalculationItemState.Written"/> is put back, or as it was before the set already; every
/// other state says with its code why the date was not put back. It is no item and in no count. An output that shows it asks <c>LeftOutTaskVisibility</c> first.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RecalculationItemOutcome"/>, whose states and codes are used here. (2) Extension: it names a Task
/// row and a column, and a left-out Task has neither. (3) Cost of doing nothing: a rollback ends as finished and does not say that such a date was not put back.
/// </remarks>
internal sealed record LeftOutDateOutcome(LeftOutTaskDate Task, RecalculationItemState State, string? Code = null);

/// <summary>The new-version claim apply wrote for a matched Task (D7): the create outcome and the row holding the claim.</summary>
internal sealed record RecalculationClaimOutcome(Guid TaskId, EngineEventCreateOutcome Outcome, Guid? ClaimEventId, string? Code = null);

/// <summary>
/// Task 411c R3: a matched Task's engine right (<see cref="RecalculationService.TaskEngineRightAsync"/>): the right, or the state every item of
/// the Task ends in when there is none to trust (with its code). Exactly one of a non-empty <paramref name="RightId"/> and
/// <paramref name="Unwritten"/> is set.
/// </summary>
internal sealed record TaskEngineRight(Guid RightId, RecalculationItemState? Unwritten, string? Code);

/// <summary>An apply or a rollback: refused whole (<see cref="RefusedCode"/>), or each item's outcome and, for an apply, each claim.</summary>
internal sealed record RecalculationWriteResult(
    string? RefusedCode, IReadOnlyList<RecalculationItemOutcome> Items, IReadOnlyList<RecalculationClaimOutcome> Claims)
{
    internal static RecalculationWriteResult Refused(string code) => new(code, [], []);

    /// <summary>Task 405ad: the Actions the change set left out (<see cref="RecalculationChangeSet.Omitted"/>). This result says nothing about them: they stay open.</summary>
    internal IReadOnlyList<OmittedAction> Omitted { get; init; } = [];

    /// <summary>The text a person reads when the change set left Actions out; null when it did not.</summary>
    internal string? IncompleteText => Omitted.Count > 0 ? RecalculationCodes.IncompleteText : null;

    /// <summary>Task 405ad: the Actions the change set did not calculate, by reason (<see cref="RecalculationChangeSet.NotCalculated"/>). Nothing was written for them.</summary>
    internal IReadOnlyList<NotCalculatedActions> NotCalculated { get; init; } = [];

    /// <summary>The text a person reads for <see cref="NotCalculated"/>; null when there are none.</summary>
    internal string? NotCalculatedText => NotCalculatedActions.TextOf(NotCalculated);

    /// <summary>The text a person reads for <see cref="RefusedCode"/>, for the code that has one.</summary>
    internal string? RefusedText => RefusedCode == RecalculationCodes.CalculateAgain ? RecalculationCodes.CalculateAgainText : null;

    /// <summary>
    /// A rollback only: the held changes the change set's apply raised that are still open (uac-r2 ruling on F1-4). The rollback leaves them
    /// open; the accept path must refuse them (see <c>RollbackService</c>). Their number is <c>OpenHeldChangeIds.Count</c>.
    /// </summary>
    internal IReadOnlyList<Guid> OpenHeldChangeIds { get; init; } = [];

    /// <summary>
    /// Task 405n: the code of the first item that could not be decided now, or <see langword="null"/>. The caller tries the whole apply or rollback again: every
    /// write it made is a repeat then.
    /// </summary>
    internal string? RetryCode => Items.FirstOrDefault(i => i.State == RecalculationItemState.Unavailable)?.Code
                                  ?? LeftOutDates.FirstOrDefault(l => l.State == RecalculationItemState.Unavailable)?.Code;

    /// <summary>
    /// A rollback only (task 408b-2): every left-out Task the change set gave another date, and whether that was put back. Empty while an item is still to be tried again: the
    /// dates come last.
    /// </summary>
    internal IReadOnlyList<LeftOutDateOutcome> LeftOutDates { get; init; } = [];

    internal int Count(RecalculationItemState state) => Items.Count(i => i.State == state);
}

/// <summary>
/// Recalculation of non-secure <c>sprk_event</c> Tasks (spaarke-rules-engine-r1 task 413a-3; FR-04, FR-17, FR-24; design 13.4;
/// <c>notes/task-413-design-escalation.md</c>): computes a change set from already-evaluated plans and applies it through the engine
/// field-write path. Rollback is <see cref="RollbackService"/>.
/// </summary>
/// <remarks>
/// <para><b>Compute (<see cref="ComputeAsync"/>).</b> For each Action, its engine Tasks are read app-only (<c>sprk_sourceaction</c> = the
/// Action) and matched to the plan's CreateTask intents on (source Action, rule key, member key) (413a decision 1). Only a row whose
/// <c>sprk_intentkey</c> is the CreateTask intent id of its own stamped rule version is a Task the matching sees, so an UpdateField claim
/// row, a held-change Task and the D7 claim-only row (no member key) are never matched. A matched open Task whose dates differ gives one
/// Changed item per moved column (decision 2: dates only), with the new stamp (rule version, hash, and the engine and calendar versions
/// current at compute: D11) and the Task's earlier stamp (D8); one whose dates do not move but whose new-version intent id is not yet claimed
/// under the Action gives a ClaimOnly item (D10); an intent
/// with no Task is listed Created, and an open Task the plan no longer has is listed Superseded (neither is applied). A Task that is closed or
/// still awaiting confirmation is matched but never moved; under a new version its intent id is still claimed (D12: a ClaimOnly item). A renewal period's Task
/// never gets a ClaimOnly item (see Renewal claims). A Task that a later version of the rule made than the plan's is an error for a person
/// (<see cref="RecalculationCodes.TaskOfLaterVersion"/>) and no date of it moves; when the plan has an intent for it whose id is not claimed yet, it also has a
/// ClaimOnly item, for the reason of D10 (slice 2i). <b>Secure:</b> the Action, then each matched Task, is asked the uac-r2 K3 check
/// (<see cref="UpdateFieldHandler.HeldSecureAsync"/>, reused, not copied); anything secure, Restricted or undecidable is left out of the
/// items and the counts and only counted in <see cref="SecureWaiting"/>, a Task with an error once, whatever items it has (one partition per
/// distinct secure root, or per source Action when there is no root). <b>Deterministic:</b> the items are sorted, so the same input under the same run id gives the same report bytes.</para>
/// <para><b>Apply (<see cref="ApplyAsync"/>).</b> Each Changed item is written through <see cref="UpdateFieldHandler.WriteFieldAsync"/> under
/// the run's Recalculation route and the new stamp, expecting the before-value (413a decision 3); a mismatch or a manual value is held through
/// the same path (the K3 secure check, then a held change filed under the Task's own source Action). When every item of a Task was written or
/// held, and for each ClaimOnly item (D10), the executor claim for the new-version intent id is written as a claim-only row
/// (<see cref="ClaimOnlyRow"/>, D7: a name, not a Task, unassigned, no member key, block id or dates, filed under the source Action), so a later
/// <c>rules.evaluate</c> of the Action is AlreadyApplied, never a duplicate.</para>
/// <para><b>Renewal claims (task 405n, slice 2g; uac-r2 2026-12-24).</b> D7, D10 and D12 are not for a renewal period's Task
/// (<see cref="ChangeSetItem.IsGuardedPeriodTask"/>: instruction, due, grace, do-not-pay record). The executor looks for that Task before every create, under any
/// key and in any state, so no claim is needed against a second one; and a claim that stays after the Task was deleted would keep the period without a Task.
/// Compute counts such a Task as unchanged when none of its dates moves, and apply claims nothing for it. Two of them compute cannot leave to that look-up, and
/// reports as an error for a person: one that names no engine right, because the look-up reads by right, and one whose Task type is not the plan's.</para>
/// <para><b>Renewal dates (task 405n).</b> A Changed item of a renewal period's Task is written only with a pass through the renewal guard for each try and
/// each column (<see cref="RenewalTaskWrites"/>): the right's lease, the Task's version, and the facts of now against those the change set was made from
/// (<see cref="RecalculationChangeSet.Renewals"/>). Other facts: Refused with the comparison's code, nothing written, and no claim for that Task. Not to be told
/// now: <see cref="RecalculationItemState.Unavailable"/>, and the other items go on. An apply that decided such a date and holds nothing for it (it wrote the date,
/// the date stands, or the proposal's own held change is closed) closes the open held changes of that date, under the same lease; one that did not decide it closes
/// none. For a date that stands compute lists an Unchanged item when a held change of it is open. Nothing here creates a Task or writes a renewal row.</para>
/// <para><b>Corrected completion Actions (task 405ad, <see cref="RecalculationCorrections"/>).</b> Such an Action is not evaluated. The renewal Tasks it made for later
/// periods take their dates from the plan of the Action that answers for its period now (<see cref="ChangeSetItem.AnsweringActionId"/>), by rule, member and Task type,
/// and that Action's own diff does not list them as Tasks to come. The Task keeps its source Action, key and seal. A plan without the Task is an error for a person
/// (<see cref="RecalculationCodes.AnsweringPlanDiffers"/>), and the Action's other Tasks are counted as not evaluated. The secure check asks both Actions, at compute
/// and at each write, and each write asks again whether the same Action answers (<see cref="AnsweringPair"/>). Actions it cannot be told for are left out with their
/// period (<see cref="RecalculationChangeSet.Omitted"/>). A right with a record that is not trusted and does not say its period has no renewal date, Task to come or
/// superseded Task in the set, whichever Actions it is calculated for; those Actions are named among the omitted ones, and their other Tasks go on.</para>
/// <para><b>Tasks a person left out when recording an Action (task 408b-2).</b> A Task the plan would create, and that the Action's own trusted choice leaves out
/// (<see cref="TaskChoices.Apply"/>), is no Created item and in no count: it is one of <see cref="RecalculationChangeSet.LeftOutByPerson"/>. A choice that is not trusted leaves out
/// nothing (the read logs it); one that cannot be read ends the calculation (<see cref="RecalculationCodes.TaskChoiceUnavailable"/>, tried again, nothing stored). An apply that
/// has decided every item then stores the new dates with the choices (<see cref="RunRecorder.RefreshTaskChoiceAsync"/>). A row changed in between is read again, as for the
/// items; after that, and after a fault, the apply stands as it is and the next recalculation of the Action finds the date again.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the evaluation job and the interactive commit (they create through
/// the executor, never move an existing Task), <see cref="UpdateFieldHandler.WriteFieldAsync"/> (the field write, reused as-is),
/// <see cref="ChangeSetStore"/> (storage). (2) Extension: the executor only claims and creates; moving a stamped Task's dates with an expected
/// value and holding the rest is the field-write path's, and the diff of a plan against the docket exists nowhere. (3) Cost of doing nothing:
/// a corrected anchor date or a new release leaves wrong deadlines in place (FR-04). No DI registration here (413a-4).</para>
/// </remarks>
internal sealed class RecalculationService
{
    /// <summary>How often a write that met a row changed between its read and its update is tried (the writer's Conflict: re-read and retry).</summary>
    internal const int MaxWriteAttempts = 3;

    private readonly IGenericEntityService _dataverse;
    private readonly UpdateFieldHandler _fields;
    private readonly IEngineEventCreator _claims;
    private readonly RenewalRightGuard _renewals;
    private readonly CorrectedCompletionActions _corrected;
    private readonly AnsweringPair _pair;
    private readonly RunRecorder _runs;
    private readonly ILogger<RecalculationService> _logger;

    public RecalculationService(
        IGenericEntityService dataverse, UpdateFieldHandler fields, IEngineEventCreator claims, RenewalRightGuard renewals, CorrectedCompletionActions corrected,
        RunRecorder runs, ILogger<RecalculationService> logger)
    {
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _corrected = corrected ?? throw new ArgumentNullException(nameof(corrected));
        _pair = new AnsweringPair(dataverse, corrected);
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _fields = fields ?? throw new ArgumentNullException(nameof(fields));
        _claims = claims ?? throw new ArgumentNullException(nameof(claims));
        _renewals = renewals ?? throw new ArgumentNullException(nameof(renewals));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The change set of <paramref name="runId"/> under <paramref name="release"/> (see the class remarks): <paramref name="inputs"/>, plus the Actions the
    /// job could not evaluate (<paramref name="unevaluated"/>, task 413a-4), each K3-checked: a secure one is counted only as waiting, any
    /// other in the error count under <see cref="RecalculationCodes.ActionUnevaluated"/>. Either list may be empty, not both.
    /// <paramref name="origin"/> says why it is computed; the set keeps it. Writes nothing.
    /// Task 405ad: <paramref name="corrections"/> says which Actions were corrected or left out; neither are inputs, and the Actions that answer are.
    /// Every Action, listed or counted, is asked about with the right it is about (<see cref="UpdateFieldHandler.HeldSecureActionAsync"/>): an engine Action whose
    /// right cannot be told, that names two, or whose source Action was deleted, is counted apart, by its code (<see cref="RecalculationChangeSet.NotCalculated"/>).
    /// </summary>
    internal async Task<RecalculationChangeSet> ComputeAsync(
        Guid runId, string release, ChangeSetOrigin origin, IReadOnlyList<RecalculationInput> inputs, IReadOnlyList<UnevaluatedAction> unevaluated, CancellationToken ct,
        RecalculationCorrections? corrections = null)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(unevaluated);
        if (runId == Guid.Empty)
            throw new ArgumentException("A change set names its run.", nameof(runId));
        corrections ??= RecalculationCorrections.None;
        if ((inputs.Count == 0 && unevaluated.Count == 0 && corrections.Omitted.Count == 0 && corrections.Corrected.Count == 0)
            || inputs.Any(i => i is null || i.ActionId == Guid.Empty || i.Plan is null || i.ActionRightId == Guid.Empty))
            throw new ArgumentException("Each input names its Action, its plan and the right of its trusted run.", nameof(inputs));
        var actionIds = inputs.Select(i => i.ActionId).Concat(unevaluated.Select(u => u.ActionId)).Concat(corrections.Omitted.Select(o => o.ActionId))
            .Concat(corrections.Corrected.Select(c => c.ActionId)).ToList();
        if (actionIds.Contains(Guid.Empty) || actionIds.Distinct().Count() != actionIds.Count)
            throw new ArgumentException("An Action is recalculated once per change set.", nameof(inputs));
        if (string.IsNullOrWhiteSpace(release) || inputs.Any(i => !string.Equals(i.ReleaseId, release, StringComparison.Ordinal)))
            throw new ArgumentException("A change set is computed under one release.", nameof(inputs));
        if (inputs.Any(i => !Guid.TryParse(i.Plan.Source.ActionId, out var source) || source != i.ActionId))
            throw new ArgumentException("Each plan is the evaluation of its own Action.", nameof(inputs));

        var items = new List<ChangeSetItem>();
        var unchanged = 0;
        var errors = 0;
        var secureItems = 0;
        var notSelected = 0;
        var notCalculated = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var countedActions = new HashSet<Guid>();

        // Task 405ad: an Action is counted once and by its own code, however often the set asks about it.
        void NotCalculated(Guid action, string code)
        {
            if (countedActions.Add(action))
                notCalculated[code] = notCalculated.GetValueOrDefault(code) + 1;
        }

        var partitions = new HashSet<(string Table, Guid Id)>();
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var rows = new Dictionary<Guid, IReadOnlyList<Entity>>();
        foreach (var id in inputs.Select(i => i.ActionId).Concat(corrections.Corrected.Select(c => c.ActionId)))
            rows[id] = await ReadTasksAsync(id, ct).ConfigureAwait(false);

        // Task 405ad: for every Action whose plan or Tasks have to do with a renewal period, also when none of them is a completion Action.
        corrections = await corrections.WithoutRightsAsync(_corrected, inputs.Where(i => HasRenewalPeriod(i, rows[i.ActionId], app))
            .Select(i => (i.ActionId, i.ActionRightId)).ToList(), ct).ConfigureAwait(false);
        var rights = inputs.ToDictionary(i => i.ActionId, i => (Guid?)i.ActionRightId);
        var leftOut = new List<LeftOutTaskDate>();
        foreach (var (actionId, asked, action) in Diffs(inputs, rows, corrections, app))
        {
            var leftOutHere = await TakeLeftOutAsync(inputs.FirstOrDefault(i => i.ActionId == actionId), action, ct).ConfigureAwait(false);
            if (action.Items.Count == 0 && action.Unchanged.Count == 0 && action.Errors == 0 && action.ErrorTasks.Count == 0 && action.Unselected.Count == 0
                && action.RightMismatch.Count == 0 && leftOutHere.Count == 0)
                continue;

            // uac-r2 D2 / K3 / U-22: a secure Action's Tasks are left out of every item and count; only counted as waiting. Task 405ad: so are those whose dates
            // another Action's plan gives, when either Action is secure.
            var secureAction = false;
            var notVerified = new List<(Guid ActionId, string Code)>();
            var count = action.Items.Count(action.Waits) + action.ErrorTasks.Count + action.Unselected.Count + action.RightMismatch.Count;
            var right = asked.Select(a => rights.GetValueOrDefault(a)).FirstOrDefault(r => r is not null); // a corrected Action and the one that answers for it have one right
            foreach (var one in asked)
            {
                var actionAnswer = await _fields.HeldSecureActionAsync(one, right, ct).ConfigureAwait(false);
                if (actionAnswer.Reason is null)
                    continue;
                if (actionAnswer.RightCode is { } cannotTell)
                {
                    notVerified.Add((one, cannotTell));
                    continue;
                }

                secureAction = true;
                if (count > 0)
                    AddPartitions(partitions, actionAnswer, one);
            }

            if (secureAction)
            {
                secureItems += count;
                continue;
            }

            if (notVerified.Count > 0)
            {
                foreach (var (id, code) in notVerified)
                    NotCalculated(id, code);
                continue;
            }

            errors += action.Errors;
            leftOut.AddRange(leftOutHere);

            // uac-r2 pass 1 F4-1: an error about a Task is K3-checked too; one about a secure Task is counted only as waiting, never in the
            // stored error count (which would tell a reader a secure Task exists under the Action). The log names the code and the Tasks only after
            // that answer, and only when none of them is secure (task 405n, slice 2h).
            foreach (var errored in action.ErrorTasks)
            {
                var secure = false;
                foreach (var task in errored.Tasks)
                {
                    var answer = await _fields.HeldSecureAsync(task, ct).ConfigureAwait(false);
                    if (answer.Reason is not null)
                    {
                        secure = true;
                        AddPartitions(partitions, answer, actionId);
                    }
                }

                if (secure)
                {
                    secureItems++;
                    continue;
                }

                errors++;
                _logger.LogWarning("[RULES-RECALC] run {RunId}: Action {ActionId}: Task(s) {TaskIds} need a person ({Code}); counted, never written.",
                    runId, actionId, string.Join(", ", errored.Tasks.Order()), errored.Code);
            }

            // uac-r2 K3 ruling: a row that is not selected is counted under rules.recalc.row_not_selected (in the stored error count, with the
            // same F4-1 rule: a secure one only as waiting) and never written.
            var unselectedHere = 0;
            foreach (var (row, sealReason) in action.Unselected)
            {
                var answer = await _fields.HeldSecureAsync(row, ct).ConfigureAwait(false);
                if (answer.Reason is not null)
                {
                    secureItems++;
                    AddPartitions(partitions, answer, actionId);
                    continue;
                }

                // Task 405h: the event of a refused row, only after that answer.
                if (sealReason is not null)
                    EngineRowSeal.LogRefused(_logger, row, sealReason, "recalculation");
                errors++;
                notSelected++;
                unselectedHere++;
            }

            if (unselectedHere > 0)
            {
                _logger.LogWarning("[RULES-RECALC] run {RunId}: Action {ActionId} has engine Task rows that are not selected ({Code}); counted, never written.",
                    runId, actionId, RecalculationCodes.RowNotSelected);
            }

            // Task 411c S2 (uac-r2 F2 of ruling C): a Task whose own engine right is not its Action's trusted run right is counted in the error count
            // (same F4-1 rule: a secure one only as waiting) and never written; it is in no item, so apply and rollback never see it.
            var mismatchedHere = 0;
            foreach (var row in action.RightMismatch)
            {
                var answer = await _fields.HeldSecureAsync(row, ct).ConfigureAwait(false);
                if (answer.Reason is not null)
                {
                    secureItems++;
                    AddPartitions(partitions, answer, actionId);
                    continue;
                }

                errors++;
                mismatchedHere++;
            }

            if (mismatchedHere > 0)
            {
                _logger.LogWarning("[RULES-RECALC] run {RunId}: Action {ActionId} has {Count} Task(s) whose engine right is not the Action's ({Code}); counted, never written.",
                    runId, actionId, mismatchedHere, RecalculationCodes.TaskEngineRightMismatch);
            }

            items.AddRange(action.Items.Where(i => i.Kind == ChangeSetItemKind.Created));
            foreach (var task in action.Items.Where(i => i.TaskId is not null).Select(i => i.TaskId!.Value).Concat(action.Unchanged).Distinct().Order())
            {
                var answer = await _fields.HeldSecureAsync(task, ct).ConfigureAwait(false);
                var mine = action.Items.Where(i => i.TaskId == task).ToList();
                if (answer.Reason is not null)
                {
                    if (mine.Any(action.Waits))
                    {
                        secureItems += mine.Count(action.Waits);
                        AddPartitions(partitions, answer, actionId);
                    }

                    continue;
                }

                items.AddRange(mine);
                if (action.Unchanged.Contains(task))
                    unchanged++;
            }
        }

        // Task 413a-4: an Action that could not be evaluated is counted, never listed; a secure one only as waiting (F4-1: the stored error
        // count must not tell a reader a secure Action exists).
        var unevaluatedCount = 0;
        foreach (var (actionId, code) in unevaluated.OrderBy(u => u.ActionId))
        {
            var answer = await _fields.HeldSecureActionAsync(actionId, recordedRight: null, ct).ConfigureAwait(false);

            // Task 405ad: an engine Action whose right cannot be told, or that names two, is no error and does not wait.
            var rightCode = answer.RightCode ?? (answer is { Reason: null, OfEngineAction: true } && code == ActionEvaluationCodes.RightLinkMismatch ? code : null);
            if (rightCode is not null)
            {
                NotCalculated(actionId, rightCode);
                continue;
            }

            if (answer.Reason is not null)
            {
                secureItems++;
                AddPartitions(partitions, answer, actionId);
                continue;
            }

            errors++;
            unevaluatedCount++;
        }

        if (unevaluatedCount > 0)
        {
            _logger.LogWarning("[RULES-RECALC] run {RunId}: {Count} Action(s) could not be evaluated ({Code}); counted, never listed.",
                runId, unevaluatedCount, RecalculationCodes.ActionUnevaluated);
        }

        // Task 405ad: an Action left out is listed with its code, in the error count; a secure one is counted as waiting only (F4-1 again).
        var omitted = new List<OmittedAction>();
        foreach (var left in corrections.Omitted.OrderBy(o => o.ActionId))
        {
            var answer = await _fields.HeldSecureActionAsync(left.ActionId, rights.GetValueOrDefault(left.ActionId), ct).ConfigureAwait(false);
            if (answer.RightCode is { } rightCode)
            {
                NotCalculated(left.ActionId, rightCode); // and not named: its right is not known
                continue;
            }

            if (answer.Reason is not null)
            {
                secureItems++;
                AddPartitions(partitions, answer, left.ActionId);
                continue;
            }

            errors++;
            omitted.Add(left);
            _logger.LogWarning("[RULES-RECALC] run {RunId}: Action {ActionId} and its renewal period are left out ({Code}).", runId, left.ActionId, left.Code);
        }

        var ordered = items
            .OrderBy(i => i.Kind)
            .ThenBy(i => i.Key.SourceActionId)
            .ThenBy(i => i.Key.RuleKey, StringComparer.Ordinal)
            .ThenBy(i => i.Key.MemberKey, StringComparer.Ordinal)
            .ThenBy(i => i.Column, StringComparer.Ordinal)
            .ToList();
        var changeSet = new RecalculationChangeSet(runId, ordered)
        {
            ReleaseId = release,
            UnchangedCount = unchanged,
            ErrorCount = errors,
            NotSelectedCount = notSelected,
            SecureWaiting = secureItems == 0 ? SecureWaiting.None : new SecureWaiting(partitions.Count, secureItems),
            Origin = origin,
            Renewals = RenewalsOf(ordered, inputs),
            Omitted = omitted,
            NotCalculated = notCalculated.Select(n => new NotCalculatedActions(n.Key, n.Value)).ToList(),
            LeftOutByPerson = leftOut,
        };

        if (notCalculated.Count > 0)
        {
            _logger.LogWarning("[RULES-RECALC] run {RunId}: engine Actions not calculated, by reason: {Reasons}. Somebody has to look at them, except for {SourceDeleted}.",
                runId, string.Join(", ", notCalculated.Select(n => $"{n.Key}={n.Value.ToString(CultureInfo.InvariantCulture)}")), RecalculationCodes.SourceActionDeleted);
        }

        _logger.LogInformation(
            "[RULES-RECALC] run {RunId}: computed {Items} item(s) over {Actions} Action(s); {Unchanged} unchanged, {Errors} error(s), {Waiting} secure item(s) waiting.",
            runId, ordered.Count, inputs.Count, unchanged, errors, secureItems);
        return changeSet;
    }

    /// <summary>
    /// Task 405n: what the changed renewal dates of <paramref name="items"/>, and the unchanged ones it lists, were made from: per Action, the inputs its evaluation recorded, with the periods of
    /// those dates only (a period that is only waiting, or has no changed date, is not named in the set).
    /// </summary>
    private static List<ActionRenewalInputs> RenewalsOf(IReadOnlyList<ChangeSetItem> items, IReadOnlyList<RecalculationInput> inputs)
    {
        var periods = items.Where(i => i.Kind is ChangeSetItemKind.Changed or ChangeSetItemKind.Unchanged && RenewalTaskMember.AnyPeriodOf(i.Key.MemberKey) is not null)
            .Select(i => (i.PlannedByActionId, i.Key.RuleKey, Period: RenewalTaskMember.AnyPeriodOf(i.Key.MemberKey)!.Value)).ToHashSet();
        return inputs.OrderBy(i => i.ActionId).Select(i => i.Renewal).OfType<ActionRenewalInputs>()
            .Select(r => r with { Inputs = r.Inputs with { Periods = r.Inputs.Periods.Where(p => periods.Contains((r.ActionId, p.RuleKey, p.Period))).ToList() } })
            .Where(r => r.Inputs.Periods.Count > 0).ToList();
    }

    /// <summary>
    /// Task 408b-2: takes the Tasks out of <paramref name="diff"/>'s Created items that a person left out when recording the Action, and answers them. Asked only when the plan has
    /// a Task to create: one that is there is matched, whatever the choice says.
    /// </summary>
    private async Task<IReadOnlyList<LeftOutTaskDate>> TakeLeftOutAsync(RecalculationInput? input, ActionDiff diff, CancellationToken ct)
    {
        if (input is null || !diff.Items.Exists(i => i.Kind == ChangeSetItemKind.Created))
            return [];

        var answer = await _runs.ReadTaskChoiceAsync(input.ActionId, input.ActionRightId, ct).ConfigureAwait(false);
        if (answer.Outcome == TaskChoiceReadOutcome.Unavailable)
            throw new RenewalGuardUnavailableException(RecalculationCodes.TaskChoiceUnavailable);
        if (answer.Found is not { } found)
            return [];

        var taken = new List<LeftOutTaskDate>();
        foreach (var (task, entry) in TaskChoices.Apply(input.Plan, found.ToChoice(), input.ActionRightId.ToString("D", CultureInfo.InvariantCulture), firstRun: false).LeftOut)
        {
            if (diff.Items.Find(i => i.Kind == ChangeSetItemKind.Created && string.Equals(i.NewIntentId, task.IntentId, StringComparison.Ordinal)) is not { } created)
                continue;
            diff.Items.Remove(created);
            var stored = found.TaskOf(entry);
            taken.Add(new LeftOutTaskDate(created.Key, input.ActionRightId, stored.DueDate.ToDateOnly(), task.DueDate!.Value.ToDateOnly())
            {
                BeforeIsSeenDate = stored.NewerDueDateRunId is null,
                BeforeRunId = stored.NewerDueDateRunId,
            });
        }

        return taken;
    }

    /// <summary>Task 408b-2: stores the dates that moved with the choices of their Actions (see the class remarks). Never fails the apply.</summary>
    private async Task RefreshLeftOutAsync(RecalculationChangeSet changeSet, CancellationToken ct)
    {
        foreach (var action in changeSet.LeftOutByPerson.Where(l => l.After != l.Before).GroupBy(l => (l.Key.SourceActionId, l.RightId)))
        {
            var dates = action.Select(l => new TaskChoiceDate(l.RightId, l.Key.RuleKey, l.Key.MemberKey, LocalDate.FromDateOnly(l.Before), LocalDate.FromDateOnly(l.After))).ToList();
            var outcome = TaskChoiceRefreshOutcome.Conflict;
            for (var attempt = 1; outcome == TaskChoiceRefreshOutcome.Conflict && attempt <= MaxWriteAttempts; attempt++)
                outcome = await _runs.RefreshTaskChoiceAsync(action.Key.SourceActionId, action.Key.RightId, changeSet.RunId, dates, ct).ConfigureAwait(false);

            if (outcome is not (TaskChoiceRefreshOutcome.Written or TaskChoiceRefreshOutcome.NothingToWrite))
            {
                _logger.LogWarning("[RULES-RECALC] run {RunId}: Action {ActionId}: a date of a Task that is not created was not stored ({Outcome}); the next recalculation finds it again.",
                    changeSet.RunId, action.Key.SourceActionId, outcome);
            }
        }
    }

    /// <summary>Applies <paramref name="changeSet"/>'s date changes and writes the new-version claims (see the class remarks).</summary>
    /// <param name="changeSet">The stored change set.</param>
    /// <param name="caller">The background run the facts of a renewal date are read as (task 405n), from the job that applies the set.</param>
    /// <param name="correlationId">The correlation id of the run.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal async Task<RecalculationWriteResult> ApplyAsync(RecalculationChangeSet changeSet, FactCaller caller, string? correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        ArgumentNullException.ThrowIfNull(caller);
        if (changeSet.Problem() is not null)
            return RecalculationWriteResult.Refused(RecalculationCodes.CalculateAgain);
        if (changeSet.IsTooLarge)
            return RecalculationWriteResult.Refused(ChangeSetStoreCodes.TooLarge);

        var route = new EngineRunRoute(EngineRunKind.Recalculation, changeSet.RunId);
        var derivation = $"Recalculation run {changeSet.RunId:D}";
        var outcomes = new List<RecalculationItemOutcome>();
        var claims = new List<RecalculationClaimOutcome>();
        var secureActions = await SecureSourceActionsAsync(_fields, changeSet.Items, ct).ConfigureAwait(false);
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        foreach (var task in changeSet.Items.Where(i => i.Kind is ChangeSetItemKind.Changed or ChangeSetItemKind.Unchanged).GroupBy(i => i.TaskId!.Value))
        {
            // uac-r2 pass 2 K1: an Action that became secure since compute (compute asks the Action, so apply asks it again): its Tasks are
            // written nothing and claimed nothing, every item waiting for 413c.
            if (secureActions.Waits(task.First()))
            {
                outcomes.AddRange(Waiting(task));
                continue;
            }

            // uac-r2 pass 1 F1-2: a Task that became secure or Restricted since compute is written nothing and gets no claim (as compute treats a
            // secure Task): every item of it waits for 413c.
            if (await HeldSecureNowAsync(_fields, task, ct).ConfigureAwait(false) is { } waiting)
            {
                outcomes.AddRange(waiting);
                continue;
            }

            // Task 405ad: one of the two Actions is not verified now, or its source Action was deleted since compute: nothing is written and nothing claimed for any
            // Task of it, of a renewal period or not, and the code says why.
            if (secureActions.RefusalOf(task.First()) is { } notVerified)
            {
                outcomes.AddRange(OfAnActionNotVerified(task, notVerified));
                continue;
            }

            // Task 411c R3 (uac-r2 ruling C): the Task's own engine right, K3-checked, stamps its held change and its claim row. None trusted:
            // nothing is written to it and nothing created for it (never another lookup).
            var right = await TaskEngineRightAsync(_dataverse, route, task.Key, task.First().ActionRightId, app, _logger, ct).ConfigureAwait(false);
            if (right.Unwritten is not null)
            {
                outcomes.AddRange(Unwritten(task, right));
                continue;
            }

            await using var renewal = RenewalTaskWrites.Begin(_renewals, _pair, changeSet, route, task.First(), right.RightId, caller, correlationId, rollback: null, _logger);
            var mine = new List<RecalculationItemOutcome>();
            foreach (var item in task.OrderBy(i => i.Kind))
            {
                // uac-r2 pass 2 K1: once the Task is found secure mid-way (a conflict retry or the hold path), nothing more is written to it.
                if (mine.Any(o => o.State == RecalculationItemState.HeldSecureWaiting))
                {
                    mine.Add(new RecalculationItemOutcome(task.Key, item.Column!, RecalculationItemState.HeldSecureWaiting, UpdateFieldHandler.HeldSecureWaitingCode));
                    continue;
                }

                mine.Add(await WriteAsync(_fields, route, item, value: item.After!.Value, expected: item.Before, item.NewStamp(changeSet.ReleaseId),
                    derivation, correlationId, expectedRunId: null, right.RightId, renewal, lookOnly: false, ct).ConfigureAwait(false));
            }

            outcomes.AddRange(mine);
            // D7, and D12 at write time (coordinator 2026-12-11): a Task that stopped being open work since compute is not moved, but its
            // new-version intent is still claimed, as compute claims a completed, closed or Pending Task; otherwise the next evaluate re-creates
            // it. Never for a Task refused for its key or as not an engine Task, and never for a secure one (it returned above).
            // Only the dates that move decide it (task 405n): a Task whose dates all stand has its claim, or a claim-only item for it. Slice 2g: a renewal
            // period's Task gets none, whatever became of its dates (see Renewal claims).
            var moved = task.Where(i => i.Kind == ChangeSetItemKind.Changed).ToList();
            if (moved.Count > 0 && !moved[0].IsGuardedPeriodTask()
                && mine.Take(moved.Count).All(o => o.State is RecalculationItemState.Written or RecalculationItemState.Held or RecalculationItemState.HeldSecureWaiting
                                                       or RecalculationItemState.HeldChangeClosed
                                                   || (o.State == RecalculationItemState.Refused && o.Code == EngineEventWriter.NotOpenWorkCode)))
                claims.Add(await ClaimAsync(route, moved[0], right.RightId, changeSet.ReleaseId, correlationId, ct).ConfigureAwait(false));
        }

        // D10: a Task whose dates do not move under the new version gets its new-version claim only (task 411c: stamped with that Task's own
        // engine right, K3-checked; none trusted, no claim).
        foreach (var item in changeSet.Items.Where(i => i.Kind == ChangeSetItemKind.ClaimOnly && !secureActions.Waiting.Contains(i.Key.SourceActionId)))
        {
            if (secureActions.RefusalOf(item) is { } notVerified)
            {
                claims.Add(new RecalculationClaimOutcome(item.TaskId!.Value, EngineEventCreateOutcome.Refused, null, notVerified));
                continue;
            }

            var right = await TaskEngineRightAsync(_dataverse, route, item.TaskId!.Value, item.ActionRightId, app, _logger, ct).ConfigureAwait(false);
            claims.Add(right.Unwritten is null
                ? await ClaimAsync(route, item, right.RightId, changeSet.ReleaseId, correlationId, ct).ConfigureAwait(false)
                : new RecalculationClaimOutcome(item.TaskId!.Value, EngineEventCreateOutcome.Refused, null, right.Code ?? RecalculationCodes.TaskNotFound));
        }

        _logger.LogInformation(
            "[RULES-RECALC] run {RunId}: applied {Written} written, {Held} held, {Waiting} held secure, {Unchanged} unchanged, {Closed} with a closed held change, {Other} not written; {Claims} claim(s).",
            changeSet.RunId, outcomes.Count(o => o.State == RecalculationItemState.Written), outcomes.Count(o => o.State == RecalculationItemState.Held),
            outcomes.Count(o => o.State == RecalculationItemState.HeldSecureWaiting), outcomes.Count(o => o.State == RecalculationItemState.Unchanged),
            outcomes.Count(o => o.State == RecalculationItemState.HeldChangeClosed),
            outcomes.Count(o => o.State is RecalculationItemState.NotFound or RecalculationItemState.Refused or RecalculationItemState.Conflict or RecalculationItemState.Unavailable),
            claims.Count);
        var result = new RecalculationWriteResult(null, outcomes, claims) { Omitted = changeSet.Omitted, NotCalculated = changeSet.NotCalculated };
        if (result.RetryCode is null)
            await RefreshLeftOutAsync(changeSet, ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// uac-r2 pass 1 F1-2, shared by apply and rollback: the K3 check (<see cref="UpdateFieldHandler.HeldSecureAsync"/>, reused) of a Task
    /// before its first write. When it gives a reason, every item of the Task is <see cref="RecalculationItemState.HeldSecureWaiting"/> and the
    /// caller writes nothing to it; <see langword="null"/> when the Task is ordinary. Nothing about the Task is logged here.
    /// </summary>
    internal static async Task<IReadOnlyList<RecalculationItemOutcome>?> HeldSecureNowAsync(
        UpdateFieldHandler fields, IGrouping<Guid, ChangeSetItem> task, CancellationToken ct)
    {
        if ((await fields.HeldSecureAsync(task.Key, ct).ConfigureAwait(false)).Reason is null)
            return null;
        return Waiting(task);
    }

    /// <summary>
    /// Task 411c R3 (uac-r2 ruling C), shared by apply and rollback: the Task's own engine right, read app-only by its id and K3-checked
    /// (<see cref="EngineEventColumns.ReadEngineRight"/>). <see cref="TaskEngineRight.Unwritten"/> is null when it is trusted; otherwise every
    /// item of the Task ends in that state (NotFound for a Task that is gone, as the writer would answer; Refused with the writer's K3 code for
    /// a Task failing K3, or <see cref="RecalculationCodes.TaskEngineRightUntrusted"/> for a trusted Task with no engine right; logged with the
    /// read's code, ids only) and
    /// nothing is written or created for it. Never another lookup in its place. A read that throws propagates (the run is retried).
    /// Task 411c S2 (uac-r2 F2 of ruling C): a trusted right that is not <paramref name="actionRightId"/>, the right of the Task's source Action's
    /// trusted run the change set carried, is Refused with <see cref="RecalculationCodes.TaskEngineRightMismatch"/> (so is a change set that carried
    /// none): the right a held change or claim row is stamped with is the Action's, never one a person wrote.
    /// </summary>
    internal static async Task<TaskEngineRight> TaskEngineRightAsync(
        IGenericEntityService dataverse, EngineRunRoute route, Guid taskId, Guid? actionRightId, Guid app, ILogger logger, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(EngineEventColumns.EngineRightReadColumns), TopCount = 1 };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, taskId);
        var row = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        if (row is null)
            return new TaskEngineRight(Guid.Empty, RecalculationItemState.NotFound, null);

        var read = EngineEventColumns.ReadEngineRight(row, app);
        if (read.RightId is { } right)
        {
            if (actionRightId == right)
                return new TaskEngineRight(right, null, null);

            logger.LogWarning("[RULES-RECALC] run {RunId}: Task {TaskId}'s engine right is not its Action's ({Code}); nothing is written or created for it.",
                route.RunId, taskId, RecalculationCodes.TaskEngineRightMismatch);
            return new TaskEngineRight(Guid.Empty, RecalculationItemState.Refused, RecalculationCodes.TaskEngineRightMismatch);
        }

        // A row failing K3 is refused with the writer's own code for the rule it fails (an unstamped row NotEngineEventCode, a row the app did
        // not create for nobody NotEngineTaskCode, and one whose seal is missing or different SealRefused: task 405h), so the item reads the same whichever check meets it first; a trusted Task with no engine
        // right is TaskEngineRightUntrusted.
        var code = read.ReasonCode == ExecutorCodes.SealRefused ? ExecutorCodes.SealRefused
            : read.ReasonCode != EngineEventColumns.EngineRightNotEngineRowCode ? RecalculationCodes.TaskEngineRightUntrusted
            : !EngineEventColumns.IsEngineStamped(row) ? EngineEventWriter.NotEngineEventCode
            : EngineEventWriter.NotEngineTaskCode;
        if (read.SealReason is { } sealReason)
        {
            EngineRowSeal.LogRefused(logger, taskId, sealReason, "recalculation, a write");
        }
        else
        {
            logger.LogWarning("[RULES-RECALC] run {RunId}: Task {TaskId} has no trusted engine right ({Code}: {Reason}); nothing is written or created for it.",
                route.RunId, taskId, code, read.ReasonCode);
        }

        return new TaskEngineRight(Guid.Empty, RecalculationItemState.Refused, code);
    }

    /// <summary>Every item of <paramref name="task"/> in the state <paramref name="right"/> gives it (nothing written to it).</summary>
    internal static IReadOnlyList<RecalculationItemOutcome> Unwritten(IGrouping<Guid, ChangeSetItem> task, TaskEngineRight right) =>
        task.Select(i => new RecalculationItemOutcome(task.Key, i.Column!, right.Unwritten!.Value, right.Code)).ToList();

    /// <summary>Every item of <paramref name="task"/> as <see cref="RecalculationItemState.HeldSecureWaiting"/> (nothing written to it).</summary>
    internal static IReadOnlyList<RecalculationItemOutcome> Waiting(IGrouping<Guid, ChangeSetItem> task) =>
        task.Select(i => new RecalculationItemOutcome(task.Key, i.Column!, RecalculationItemState.HeldSecureWaiting, UpdateFieldHandler.HeldSecureWaitingCode))
            .ToList();

    /// <summary>Task 405ad: every item of <paramref name="task"/> refused by <paramref name="code"/>, because an Action it depends on is not verified now (nothing written to it).</summary>
    internal static IReadOnlyList<RecalculationItemOutcome> OfAnActionNotVerified(IGrouping<Guid, ChangeSetItem> task, string code) =>
        task.Select(i => new RecalculationItemOutcome(task.Key, i.Column!, RecalculationItemState.Refused, code)).ToList();

    /// <summary>
    /// uac-r2 pass 2 K1, shared by apply and rollback: the source Actions of <paramref name="items"/>, and the Actions that answer for them (task 405ad), that the K3 check
    /// (<see cref="UpdateFieldHandler.HeldSecureActionAsync"/>) now finds secure, Restricted or undecidable, asked once per Action, as compute asks it, with the right
    /// the change set has for it. That right only says whether the Action waits: an engine Action that is not verified now, or whose source Action was deleted, is refused by
    /// its own code (<see cref="HeldSecureAnswer.IsRefused"/>); any other reason waits.
    /// </summary>
    internal static async Task<HeldSourceActions> SecureSourceActionsAsync(UpdateFieldHandler fields, IEnumerable<ChangeSetItem> items, CancellationToken ct)
    {
        var waiting = new HashSet<Guid>();
        var refused = new Dictionary<Guid, string>();
        foreach (var action in items.SelectMany(i => new[] { (Id: i.Key.SourceActionId, i.ActionRightId), (Id: i.PlannedByActionId, i.ActionRightId) }).GroupBy(a => a.Id))
        {
            var right = action.Select(a => a.ActionRightId).FirstOrDefault(r => r is not null);
            var answer = await fields.HeldSecureActionAsync(action.Key, right, ct).ConfigureAwait(false);
            if (answer.IsRefused)
                refused[action.Key] = answer.RightCode!;
            else if (answer.Reason is not null)
                waiting.Add(action.Key);
        }

        return new HeldSourceActions(waiting, refused);
    }

    /// <summary>The Actions of a change set for whose Tasks nothing is written now: those that wait, and those that are refused, each by its code (task 405ad).</summary>
    internal sealed record HeldSourceActions(IReadOnlySet<Guid> Waiting, IReadOnlyDictionary<Guid, string> Refused)
    {
        /// <summary>Whether the source Action of <paramref name="item"/>, or the Action whose plan gives its date, waits.</summary>
        internal bool Waits(ChangeSetItem item) => Waiting.Contains(item.Key.SourceActionId) || Waiting.Contains(item.PlannedByActionId);

        /// <summary>
        /// The code by which one of those two is refused, the source Action's first; null for neither. Asked after <see cref="Waits"/> and after the Task's own secure
        /// check: waiting goes first.
        /// </summary>
        internal string? RefusalOf(ChangeSetItem item) => Refused.GetValueOrDefault(item.Key.SourceActionId) ?? Refused.GetValueOrDefault(item.PlannedByActionId);
    }

    /// <summary>
    /// One field write through the engine field-write path, retried while the row changed between its read and its update. Shared by apply
    /// and rollback (<see cref="RollbackService"/>). The writer re-checks, in the read its conditional update is bound to, that the Task is
    /// still open work (F1-1), still carries the item's source Action and member key (F1-2) and, for a rollback, was last written by
    /// <paramref name="expectedRunId"/> (F1-3); otherwise nothing is written and the item is Refused with the writer's code. Task 411c R3:
    /// <paramref name="engineRightId"/> is the Task's own trusted engine right (<see cref="TaskEngineRightAsync"/>), the stamp of a held change.
    /// Task 405n: with <paramref name="renewal"/> (a renewal period's Task) each try first takes a turn there and writes only to the row version it gives, so a
    /// Task that changed in between goes back through the guard. An apply that decides the date then settles the held changes there are for it (slice 2c). An
    /// <see cref="ChangeSetItemKind.Unchanged"/> item takes the same turn and the same checks and writes nothing to the Task. With <paramref name="lookOnly"/> (a rollback's preview) the same checks are made once and
    /// nothing is written.
    /// </summary>
    internal static async Task<RecalculationItemOutcome> WriteAsync(
        UpdateFieldHandler fields, EngineRunRoute route, ChangeSetItem item, DateOnly value, DateOnly? expected, EngineEventStamp stamp,
        string derivation, string? correlationId, Guid? expectedRunId, Guid engineRightId, RenewalTaskWrites? renewal, bool lookOnly, CancellationToken ct)
    {
        var taskId = item.TaskId!.Value;
        var column = item.Column!;
        var stands = item.Kind == ChangeSetItemKind.Unchanged;
        var request = new FieldWriteRequest(route, taskId, column, stamp)
        {
            Date = value,
            ExpectedCurrent = new ExpectedFieldValue(expected),
            RequireOpenWork = true,
            ExpectedMatch = (item.Key.SourceActionId, item.Key.MemberKey),
            ExpectedRunId = expectedRunId,
            SourceActionId = item.Key.SourceActionId,
            EngineRightId = engineRightId,
            RaisesNoHeldChange = stands || renewal is { IsRollback: true },
            ReplacesHeldChanges = renewal is { IsRollback: false },
            DateStands = stands,
            LookOnly = lookOnly,
            Derivation = derivation,
            CorrelationId = correlationId,
        };

        for (var attempt = 1; ; attempt++)
        {
            string? note = null;
            if (renewal is not null)
            {
                var turn = await renewal.NextAsync(item, ct).ConfigureAwait(false);
                if (turn.Left is { } left)
                    return left;
                (request, note) = (request with { ExpectedRowVersion = turn.RowVersion }, turn.Note);

                // A date that stands is a decision only on facts that could be read. While the renewal switch is off the comparison is a note, so it is asked here.
                if (stands)
                    request = request with { ReplacesHeldChanges = note != ExecutorCodes.RenewalInputsUnavailable };
            }

            var result = await fields.WriteFieldAsync(request, ct).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case FieldWriteOutcome.Written:
                    return new RecalculationItemOutcome(taskId, column, RecalculationItemState.Written) { Note = note };
                case FieldWriteOutcome.WouldWrite:
                    return new RecalculationItemOutcome(taskId, column, RecalculationItemState.WouldBeWritten) { Note = note };
                case FieldWriteOutcome.Held:
                    return new RecalculationItemOutcome(taskId, column, RecalculationItemState.Held, result.Code, result.HeldChangeId) { Note = note };
                case FieldWriteOutcome.Stands:
                    return new RecalculationItemOutcome(taskId, column, RecalculationItemState.Unchanged) { Note = note };
                case FieldWriteOutcome.HeldChangeClosed:
                    return new RecalculationItemOutcome(taskId, column, RecalculationItemState.HeldChangeClosed, result.Code, result.HeldChangeId)
                    {
                        Note = note,
                        DateNow = result.DateNow,
                        DatePlanned = result.DatePlanned,
                    };
                case FieldWriteOutcome.NotFound:
                    return new RecalculationItemOutcome(taskId, column, RecalculationItemState.NotFound);
                case FieldWriteOutcome.Refused when result.Code == UpdateFieldHandler.HeldSecureWaitingCode:
                    return new RecalculationItemOutcome(taskId, column, RecalculationItemState.HeldSecureWaiting, result.Code);
                case FieldWriteOutcome.Refused:
                    return new RecalculationItemOutcome(taskId, column, RecalculationItemState.Refused, result.Code)
                    {
                        DateNow = result.DateNow,
                        DatePlanned = result.DatePlanned,
                    };
                case FieldWriteOutcome.Conflict when attempt < MaxWriteAttempts:
                    // uac-r2 pass 2 K1: the row changed under the write; it may have become secure, so the K3 check is asked again first.
                    if ((await fields.HeldSecureAsync(taskId, ct).ConfigureAwait(false)).Reason is not null)
                        return new RecalculationItemOutcome(taskId, column, RecalculationItemState.HeldSecureWaiting, UpdateFieldHandler.HeldSecureWaitingCode);
                    continue;
                default:
                    return new RecalculationItemOutcome(taskId, column, RecalculationItemState.Conflict, RecalculationCodes.StillChanging);
            }
        }
    }

    /// <summary>
    /// D7: the claim for the new-version intent id, as a claim-only row filed under the Task's source Action. A claim already held (the Task
    /// itself when the version did not change, or an earlier delivery) is fine; a refusal is reported; a faulted check throws, so the run is
    /// retried.
    /// </summary>
    private async Task<RecalculationClaimOutcome> ClaimAsync(
        EngineRunRoute route, ChangeSetItem item, Guid engineRightId, string releaseId, string? correlationId, CancellationToken ct)
    {
        // The shape is ClaimOnlyRow's, which undo also recognises (D9), so the create and the undo exclusion cannot drift apart. Task 411c R3:
        // stamped with the matched Task's own trusted engine right.
        var create = ClaimOnlyRow.Create(item.Key.SourceActionId, engineRightId, item.NewIntentId!, item.NewStamp(releaseId));
        var created = await _claims.CreateAsync(route, create, correlationId, ct).ConfigureAwait(false);
        if (created.Outcome == EngineEventCreateOutcome.Unavailable)
        {
            _logger.LogWarning("[RULES-RECALC] run {RunId}: the claim for Task {TaskId} could not be decided ({Code}).",
                route.RunId, item.TaskId, RecalculationCodes.ClaimUnavailable);
            throw new InvalidOperationException($"{RecalculationCodes.ClaimUnavailable}: the claim-row create could not be decided; retry.");
        }

        // Task 405a (uac-r2): claim holders are verified like run rows (the creator only: the matched Task itself, which a person may have edited,
        // still holds it). One that is not is refused with the code, never reported as held.
        if (created.Outcome == EngineEventCreateOutcome.ClaimHeld
            && await _claims.FindClaimAsync(item.NewIntentId!, ct).ConfigureAwait(false) is { Verified: false } holder)
        {
            _logger.LogWarning(RulesExecutionEvents.ClaimHolderUnverified,
                "[RULES-RECALC] run {RunId}: the claim for Task {TaskId} is held by row {HolderId}, which is not verified ({Code}).",
                route.RunId, item.TaskId, holder.EventId, ExecutorCodes.ClaimHolderUnverified);
            return new RecalculationClaimOutcome(item.TaskId!.Value, EngineEventCreateOutcome.Refused, null, ExecutorCodes.ClaimHolderUnverified);
        }

        return new RecalculationClaimOutcome(item.TaskId!.Value, created.Outcome, created.EventId, created.Code);
    }

    private static void AddPartitions(HashSet<(string Table, Guid Id)> partitions, HeldSecureAnswer answer, Guid sourceActionId)
    {
        if (answer.Roots.Count == 0)
        {
            partitions.Add(("sourceaction", sourceActionId));
            return;
        }

        foreach (var root in answer.Roots)
            partitions.Add(root);
    }

    /// <summary>
    /// One Action's items, its matched unchanged Tasks and its errors, before the secure check. <see cref="Errors"/> names no Task (the Action's
    /// read, the plan); each entry of <see cref="ErrorTasks"/> is one error, with its code, about the Tasks it names, K3-checked by the caller (F4-1).
    /// </summary>
    /// <remarks><see cref="Unselected"/>: typed engine rows under the Action that are not a plan's Task this application created (uac-r2 K3 ruling),
    /// each with the check's reason when its seal is why (task 405h).</remarks>
    private sealed record ActionDiff(
        List<ChangeSetItem> Items, HashSet<Guid> Unchanged, int Errors, List<TaskError> ErrorTasks, List<(Guid Row, string? SealReason)> Unselected, List<Guid> RightMismatch)
    {
        /// <summary>
        /// Whether a secure Task's <paramref name="item"/> is counted as waiting: a date that stands waits for nothing, and a Task that is in
        /// <see cref="ErrorTasks"/> is counted there, once.
        /// </summary>
        public bool Waits(ChangeSetItem item) =>
            item.Kind != ChangeSetItemKind.Unchanged && !(item.TaskId is { } task && ErrorTasks.Exists(e => e.Tasks.Contains(task)));
    }

    /// <summary>One error about the Tasks it names. <see cref="Code"/> is one of <see cref="RecalculationCodes"/>.</summary>
    private readonly record struct TaskError(IReadOnlyList<Guid> Tasks, string Code);

    /// <summary>
    /// What one diff is of (task 405ad): the source Action whose rows are looked at, and what the corrections say of it. For a corrected Action the plan is the
    /// answering Action's, and it is asked about the Tasks of later periods only.
    /// </summary>
    /// <param name="ActionId">The source Action.</param>
    /// <param name="Rows">Its rows.</param>
    /// <param name="Corrected">Set for a corrected Action.</param>
    /// <param name="Corrections">What is left out.</param>
    /// <param name="AnsweredElsewhere">The renewal Tasks a corrected Action made and this one answers for, each by its own rule and member: THE one place that keeps this
    /// Action's own diff from listing them as Tasks to come. Another Task of the same period that no Action has made is one to come.</param>
    /// <param name="Duplicates">The keys for which more than one of the Actions concerned has a Task.</param>
    private sealed record DiffScope(
        Guid ActionId, IReadOnlyList<Entity> Rows, CorrectedSource? Corrected, RecalculationCorrections Corrections, IReadOnlySet<(string RuleKey, string MemberKey)> AnsweredElsewhere,
        IReadOnlySet<(string RuleKey, string MemberKey)> Duplicates);

    /// <summary>The diff of every input and of every corrected Action, in the order of the source Actions, with the Actions its secure check asks about.</summary>
    private IReadOnlyList<(Guid ActionId, IReadOnlyList<Guid> Asked, ActionDiff Diff)> Diffs(
        IReadOnlyList<RecalculationInput> inputs, IReadOnlyDictionary<Guid, IReadOnlyList<Entity>> rows, RecalculationCorrections corrections, Guid app)
    {
        var plans = inputs.ToDictionary(i => i.ActionId);

        // What each answering Action answers for under other Actions, and where two Actions have the same member.
        var answered = new Dictionary<Guid, HashSet<(string RuleKey, string MemberKey)>>();
        var keys = new Dictionary<Guid, List<(string RuleKey, string MemberKey)>>();
        foreach (var source in corrections.Corrected.Where(c => c.AnsweringActionId is { } a && plans.ContainsKey(a)))
        {
            var answering = source.AnsweringActionId!.Value;
            var members = PeriodMembersOf(source.ActionId, rows[source.ActionId], app).Where(m => m.Period > source.Period).Select(m => m.Key).Distinct().ToList();
            (answered.TryGetValue(answering, out var others) ? others : answered[answering] = []).UnionWith(members);
            (keys.TryGetValue(answering, out var ofAnswering) ? ofAnswering : keys[answering] = [.. PeriodMembersOf(answering, rows[answering], app).Select(m => m.Key).Distinct()])
                .AddRange(members);
        }

        var duplicates = keys.ToDictionary(k => k.Key, k => k.Value.GroupBy(m => m).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet());
        var diffs = new List<(Guid, IReadOnlyList<Guid>, ActionDiff)>();
        foreach (var id in rows.Keys.Order())
        {
            var source = corrections.Corrected.FirstOrDefault(c => c.ActionId == id);
            var planned = source is null ? plans[id] : source.AnsweringActionId is { } a ? plans.GetValueOrDefault(a) : null;
            var scope = new DiffScope(id, rows[id], source, corrections, answered.GetValueOrDefault(id) ?? [],
                planned is null ? new HashSet<(string, string)>() : duplicates.GetValueOrDefault(planned.ActionId) ?? []);
            if (source is not null && planned is null)
            {
                _logger.LogInformation("[RULES-RECALC] a corrected Action of period {Period} has no plan that answers for it now ({Code}); its next period's Tasks are left as they are.",
                    source.Period, ActionCorrectionCodes.NoAnswer);
            }

            diffs.Add((id, planned is null || planned.ActionId == id ? [id] : [id, planned.ActionId], ComputeAction(planned, scope, app)));
        }

        return diffs;
    }

    /// <summary>Whether <paramref name="input"/>'s plan, or a Task its Action made, is about a renewal period.</summary>
    private static bool HasRenewalPeriod(RecalculationInput input, IReadOnlyList<Entity> rows, Guid app) =>
        input.Plan.Intents.OfType<CreateTaskIntent>().Any(i => RenewalTaskMember.AnyPeriodOf(i.MemberKey) is not null)
        || PeriodMembersOf(input.ActionId, rows, app).Any();

    /// <summary>The renewal Tasks' members that <paramref name="rows"/> name as <paramref name="actionId"/>'s own, a row not verified included (its columns only leave out).</summary>
    private static IEnumerable<((string RuleKey, string MemberKey) Key, int Period)> PeriodMembersOf(Guid actionId, IReadOnlyList<Entity> rows, Guid app)
    {
        foreach (var row in rows)
        {
            var verdict = EngineRowSeal.Verify(row, app);
            var key = verdict.Verified is { } own ? EngineTaskRow.IsCreateTaskRowOf(own, actionId) ? (own.RuleKey, own.MemberKey!) : null
                : verdict.IsSealReason ? NamedMemberOf(row, actionId) : ((string, string)?)null;
            if (key is { } named && RenewalTaskMember.GuardedTaskPeriodOf(named.Item2) is { } period)
                yield return (named, period);
        }
    }

    /// <summary>One source Action's diff against <paramref name="input"/>'s plan: its own, or the answering Action's (null: no plan answers).</summary>
    private static ActionDiff ComputeAction(RecalculationInput? input, DiffScope scope, Guid app)
    {
        var diff = new ActionDiff([], [], 0, [], [], []);
        var errors = 0;
        var (sourceId, rows) = (scope.ActionId, scope.Rows);
        if (rows.Count > RecalculationChangeSet.MaxItems)
            return diff with { Errors = 1 };

        // Task 405h: only verified rows are matched, counted as claims or moved.
        var verdicts = rows.Select(r => (Row: r, Verdict: EngineRowSeal.Verify(r, app))).ToList();
        var verified = verdicts.Select(v => v.Verdict.Verified).OfType<VerifiedEngineRow>().ToList();

        // The intent ids already claimed under the Action (a Task's own key, an earlier D7 claim-only row): D10 claims only what is not.
        var claimed = verified.Select(r => r.IntentKey).OfType<string>().ToHashSet(StringComparer.Ordinal);

        // Task 405n: the dates a held change is open for (by its status alone: it waits for a person). An unchanged one of a renewal Task is listed, so apply
        // closes the held changes it no longer needs.
        var heldOpen = verified.Where(r => r.Row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode) is { } status && EventStatusCode.IsOpenWork(status.Value)).Select(r => HeldFieldChange.TryParseKey(r.IntentKey)).OfType<HeldFieldChangeKey>()
            .Select(k => (k.TargetId, k.Column)).ToHashSet();
        var (engineVersion, calendarVersion) = input is null ? (null, null) : (input.Plan.EngineVersion, PlanExecutor.CalendarStampOf(input.Plan.CalendarVersions));

        // D10 / D12: whether a matched Task whose dates are left alone needs the plan's intent id claimed, or the next evaluate creates a duplicate; and the
        // ClaimOnly item for it. False: the plan's stamps cannot be carried in an item. Dates and status are never touched.
        bool NeedsClaim(CreateTaskIntent intent) => RenewalTaskMember.PeriodOf(intent) is null && !claimed.Contains(intent.IntentId);
        bool ListClaim(VerifiedEngineRow row, ChangeSetMatchKey key, CreateTaskIntent intent)
        {
            var claim = ChangeSetItem.ClaimOnly(row.EventId, key, intent.IntentId, Version(intent), intent.Rule.ContentHash, engineVersion, calendarVersion, input!.ActionRightId);
            if (claim.Problem() is not null)
                return false;
            diff.Items.Add(claim);
            return true;
        }

        // uac-r2 K3 ruling: the stamp columns are writer-only on BFF paths only, so a row is a plan's Task only when its intent key is this
        // Action's CreateTask key AND this application created it. A typed engine row with a member key that fails either (a Task re-pointed
        // here through sprk_sourceaction, a person's row with copied stamps) is never selected or written, and is counted, never dropped silently.
        // Task 405h: a row whose seal is missing or different is never selected either, and is always counted.
        // Task 405d: a notice on a right comes from code, not from the plan, so it is neither the plan's nor counted here.
        bool Selected(VerifiedEngineRow r) => EngineTaskRow.IsCreateTaskRowOf(r, sourceId) && !RightNoticeKinds.IsNotice(r);
        diff.Unselected.AddRange(verdicts
            .Where(v => v.Verdict.IsSealReason || IsTypedEngineRow(v.Row) && !(v.Verdict.Verified is { } own && (Selected(own) || RightNoticeKinds.IsNotice(own))))
            .Select(v => (v.Row.Id, v.Verdict.IsSealReason ? v.Verdict.Reason : null)));
        var matched = verified.Where(Selected).GroupBy(r => (r.RuleKey, MemberKey: r.MemberKey!)).ToDictionary(g => g.Key, g => g.ToList());

        // Task 405ad: of the answering Action's plan a corrected Action's Tasks are given the renewal Tasks of later periods, and nothing else.
        var planned = (input?.Plan.Intents ?? []).OfType<CreateTaskIntent>().Where(i => i.Kind == IntentKind.CreateTask)
            .Where(i => scope.Corrected is not { } corrected || RenewalTaskMember.PeriodOf(i) > corrected.Period).ToList();
        var byKey = new Dictionary<(string RuleKey, string MemberKey), CreateTaskIntent>();
        foreach (var intent in planned)
        {
            if (!byKey.TryAdd((intent.Rule.RuleKey, intent.MemberKey), intent))
                errors++;
        }

        var planVersions = planned.GroupBy(i => i.Rule.RuleKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Max(i => i.Rule.Version), StringComparer.Ordinal);
        foreach (var (key, group) in matched.OrderBy(m => m.Key.RuleKey, StringComparer.Ordinal).ThenBy(m => m.Key.MemberKey, StringComparer.Ordinal))
        {
            if (input is not null && scope.Corrections.LeavesOut(input.ActionRightId, key.MemberKey))
                continue;

            // Task 405ad: a corrected Action's other Tasks have no plan: neither superseded nor unchanged, but counted as not evaluated. Its next period's Tasks
            // are left as they are while no plan answers for them.
            if (scope.Corrected is { } source)
            {
                if (RenewalTaskMember.GuardedTaskPeriodOf(key.MemberKey) is not { } period || period <= source.Period)
                {
                    diff.ErrorTasks.AddRange(group.Where(r => IsMovable(r, sourceId)).Select(r => new TaskError([r.EventId], RecalculationCodes.ActionUnevaluated)));
                    continue;
                }

                if (input is null)
                    continue;
            }

            var matchKey = new ChangeSetMatchKey(sourceId, key.RuleKey, key.MemberKey);
            if (group.Count > 1 || scope.Duplicates.Contains(key))
            {
                // Two Tasks under one matching key: the docket is not what the engine made, so nothing is decided for the key.
                diff.ErrorTasks.Add(new TaskError(group.Select(r => r.EventId).ToList(), RecalculationCodes.DuplicateTasks));
                byKey.Remove(key);
                continue;
            }

            var row = group[0];

            // Task 411c S2 (uac-r2 F2 of ruling C): the Task's own K3-checked engine right must be the right of its Action's trusted run. A
            // Task with another (a person changed it natively) is left out of every item, and its intent is not planned Created under it either.
            // A Task with no trusted right is not decided here: apply refuses it with its own code (TaskEngineRightUntrusted).
            if (row.RightId is { } taskRight && taskRight != input!.ActionRightId)
            {
                diff.RightMismatch.Add(row.EventId);
                byKey.Remove(key);
                continue;
            }

            // Slice 2g: a renewal period's Task with no engine right. The executor finds the period's Task by right, so it cannot find this one, and no claim
            // stands for it: a person looks. Never unchanged, and nothing is planned for its member here.
            if (row.RightId is null && RenewalTaskMember.GuardedTaskPeriodOf(key.MemberKey) is not null)
            {
                diff.ErrorTasks.Add(new TaskError([row.EventId], RecalculationCodes.TaskEngineRightUntrusted));
                byKey.Remove(key);
                continue;
            }

            // Slice 2h: a later version of the rule made the Task than the one this plan holds (an earlier release is in force again). The version is the one its
            // intent key binds, not its stamp: a recalculation writes the stamp, never the key. For every Task; its intent is not planned Created either. Slice 2i: the
            // intent id is claimed as for a Task whose dates stand. A claim that cannot be carried adds no second error for the Task.
            if (planVersions.TryGetValue(key.RuleKey, out var planVersion) && EngineTaskRow.CreatingVersionOf(row, sourceId) > planVersion)
            {
                diff.ErrorTasks.Add(new TaskError([row.EventId], RecalculationCodes.TaskOfLaterVersion));
                if (byKey.Remove(key, out var unclaimed) && NeedsClaim(unclaimed))
                    ListClaim(row, matchKey, unclaimed);
                continue;
            }

            if (!byKey.Remove(key, out var intent))
            {
                if (!IsMovable(row, sourceId))
                    continue;
                if (scope.Corrected is null)
                    diff.Items.Add(ChangeSetItem.Superseded(row.EventId, matchKey));
                else
                    diff.ErrorTasks.Add(new TaskError([row.EventId], RecalculationCodes.AnsweringPlanDiffers));
                continue;
            }

            // Slice 2g: the rule's Task type was changed. The engine gives a Task its type once, so the Task is neither the plan's nor to be moved, and the executor
            // makes no second one beside it (ExecutorCodes.PeriodTaskOtherType): a person looks.
            if (RenewalTaskMember.PeriodOf(intent) is not null && !string.Equals(row.TypeCode, intent.TypeCode, StringComparison.Ordinal))
            {
                diff.ErrorTasks.Add(new TaskError([row.EventId], RecalculationCodes.TaskOtherType));
                continue;
            }

            // D12: a closed, completed or Pending Task is never moved, but its new-version intent id is still claimed, so a rule version change
            // never brings back an obligation already completed, closed or awaiting confirmation.
            Guid? answeredBy = scope.Corrected is null ? null : input!.ActionId;
            var changes = IsMovable(row, sourceId) ? Changes(row, intent, matchKey, engineVersion, calendarVersion, input!.ActionRightId, answeredBy) : [];
            if (changes is null)
            {
                diff.ErrorTasks.Add(new TaskError([row.EventId], RecalculationCodes.TaskStampsUnusable));
            }
            else if (changes.Count > 0)
            {
                diff.Items.AddRange(changes);
            }
            else if (NeedsClaim(intent))
            {
                // D10 / D12: a new version that moves no date (or may not move one) still claims its intent id.
                if (!ListClaim(row, matchKey, intent))
                    diff.ErrorTasks.Add(new TaskError([row.EventId], RecalculationCodes.TaskStampsUnusable));
            }
            else
            {
                diff.Unchanged.Add(row.EventId);
            }

            if (changes is not null && IsMovable(row, sourceId) && RenewalTaskMember.AnyPeriodOf(key.MemberKey) is not null)
            {
                diff.Items.AddRange(PlannedDates(intent)
                    .Where(d => heldOpen.Contains((row.EventId, d.Column)) && DateOf(row, d.Column) == d.Date)
                    .Select(d => ChangeSetItem.Unchanged(
                        row.EventId, d.Column, d.Date, matchKey, Version(intent), intent.Rule.ContentHash, engineVersion, calendarVersion, input!.ActionRightId)
                        .AnsweredBy(answeredBy))
                    .Where(i => i.Problem() is null));
            }
        }

        // What the answering Action plans and no Task has is its own diff's to list, and so are its errors.
        if (input is null || scope.Corrected is not null)
            return diff;

        // Task 405h: nothing is decided for the member of a refused row that still has this Action's key for it: it is counted, and its intent is not
        // listed as a Task the plan would create. The row's own columns are used only to leave an item out.
        foreach (var (row, verdict) in verdicts)
        {
            if (verdict.IsSealReason && NamedMemberOf(row, sourceId) is { } named)
                byKey.Remove(named);
        }

        // Task 405ad: a member that a corrected Action's Task has is that Task's. So is the same part of the period under another key while the plan has none for
        // the Task under its own: the Task is then listed for a person, and the plan's is not one to come beside it.
        var plannedKeys = planned.Select(i => (i.Rule.RuleKey, i.MemberKey)).ToHashSet();
        bool AnsweredElsewhere(string rule, string member) => scope.AnsweredElsewhere.Contains((rule, member))
            || scope.AnsweredElsewhere.Any(t => RenewalTaskMember.IsSamePart(t.MemberKey, member) && !plannedKeys.Contains(t));

        foreach (var ((ruleKey, memberKey), intent) in byKey)
        {
            if (scope.Corrections.LeavesOut(input.ActionRightId, memberKey) || AnsweredElsewhere(ruleKey, memberKey))
                continue;

            // Task 405c: a do-not-renew period plans two alternatives and a run creates one. Once a Task of one side exists, the other side is not
            // a Task that is missing. With neither, both possibilities are listed (apply creates none of them).
            if (intent.Alternative is { } side && planned.Any(o => o.Alternative is { } other && other != side
                    && string.Equals(o.Rule.RuleKey, ruleKey, StringComparison.Ordinal) && PlanExecutor.SamePeriod(o.MemberKey, memberKey)
                    && (matched.ContainsKey((ruleKey, o.MemberKey)) || scope.AnsweredElsewhere.Contains((ruleKey, o.MemberKey)))))
            {
                continue;
            }

            var key = new ChangeSetMatchKey(sourceId, ruleKey, memberKey);
            if (key.Problem() is not null || !Spaarke.Rules.Canonical.ContentHash.IsWellFormed(intent.IntentId))
            {
                errors++;
                continue;
            }

            diff.Items.Add(ChangeSetItem.Created(key, intent.IntentId, intent.DueDate?.ToDateOnly()));
        }

        return diff with { Errors = errors };
    }

    /// <summary>The rule and member a row not verified names, when its intent key is this Action's CreateTask key for them; else null.</summary>
    private static (string RuleKey, string MemberKey)? NamedMemberOf(Entity row, Guid actionId) =>
        row.GetAttributeValue<string>(EngineEventColumns.RuleKey) is { Length: > 0 } rule
        && row.GetAttributeValue<string>(EngineEventColumns.MemberKey) is { Length: > 0 } member
        && int.TryParse(row.GetAttributeValue<string>(EngineEventColumns.RuleVersion), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
        && EngineTaskRow.CreatingVersionOf(row.GetAttributeValue<string>(EngineEventColumns.IntentKey), actionId, rule, version, member) is not null
            ? (rule, member)
            : null;

    /// <summary>An engine-stamped row with a member key and a type code: a Task by its columns, whoever it belongs to. It is only counted.</summary>
    private static bool IsTypedEngineRow(Entity row) =>
        EngineEventColumns.IsEngineStamped(row)
        && !string.IsNullOrWhiteSpace(row.GetAttributeValue<string>(EngineEventColumns.MemberKey))
        && !string.IsNullOrWhiteSpace(row.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn));

    /// <summary>The Changed items of a matched Task (one per moved column), or <see langword="null"/> when its stamps cannot be carried.</summary>
    private static List<ChangeSetItem>? Changes(
        VerifiedEngineRow row, CreateTaskIntent intent, ChangeSetMatchKey key, string? engineVersion, string? calendarVersion, Guid actionRightId, Guid? answeredBy)
    {
        var before = new ChangeSetStamp(row.RuleVersion, row.ReleaseId, row.ContentHash)
        {
            EngineVersion = NonBlank(row.Row.GetAttributeValue<string>(EngineEventColumns.EngineVersion)),
            CalendarVersion = NonBlank(row.Row.GetAttributeValue<string>(EngineEventColumns.CalendarVersion)),
        };
        var newVersion = Version(intent);
        var items = new List<ChangeSetItem>();
        foreach (var (column, after) in PlannedDates(intent))
        {
            var current = DateOf(row, column);
            if (current == after)
                continue;

            var item = ChangeSetItem.Changed(
                row.EventId, column, current, after, key, intent.IntentId, newVersion, intent.Rule.ContentHash, before, engineVersion, calendarVersion, actionRightId).AnsweredBy(answeredBy);
            if (item.Problem() is not null)
                return null;
            items.Add(item);
        }

        return items;
    }

    /// <summary>The dates the plan gives a Task, by column. One it does not give is never cleared (the writer cannot clear one): left as it is.</summary>
    private static IEnumerable<(string Column, DateOnly Date)> PlannedDates(CreateTaskIntent intent)
    {
        IEnumerable<(string Column, LocalDate? Desired)> columns = intent.EventKind == PlanEventKind.Task
            ? [(EventStateColumns.DueDate, intent.DueDate), (EngineEventColumns.FinalDueDate, intent.FinalDueDate)]
            : [(EngineEventColumns.BaseDate, intent.BaseDate)];
        return columns.Where(c => c.Desired is not null).Select(c => (c.Column, c.Desired!.Value.ToDateOnly()));
    }

    private static string Version(CreateTaskIntent intent) => intent.Rule.Version.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// A Task that is open work and not awaiting a person's confirmation: the only kind a recalculation moves or supersedes. Open work is
    /// <see cref="EventStatusCode.IsOpenWork"/> (THE definition: Draft, Open, On Hold, Reassigned); Completed and Closed are Active but
    /// finished, so they are never moved (D12: they are only claimed). A status that was not read is not open work (fail closed).
    /// </summary>
    /// <remarks>
    /// One rule with apply's and rollback's write-time re-check (<see cref="EngineEventUpdate.RequireOpenWork"/>, uac-r2 pass 1 F1-1). Task 405c: a
    /// do-not-pay record Task (<see cref="EngineTaskRow.IsDoNotPayRecord"/>) is treated as closed even when a person reopened it: it is a record,
    /// not a deadline, so it is never moved or superseded (narrower than the write-time check, which never sees an item for it).
    /// </remarks>
    private static bool IsMovable(VerifiedEngineRow row, Guid actionId) =>
        EngineTaskRow.IsOpenWork(row.Row) && !EngineTaskRow.IsDoNotPayRecord(row, actionId);

    private static DateOnly? DateOf(VerifiedEngineRow row, string column) =>
        column == EngineEventColumns.BaseDate ? row.BaseDate
        : row.Row.GetAttributeValue<DateTime?>(column) is { } stored ? DateOnly.FromDateTime(stored) : null;

    private static string? NonBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    /// <summary>The engine rows filed by <paramref name="actionId"/> (its provenance stamp), app-only, with what the matching and the diff read.</summary>
    private async Task<IReadOnlyList<Entity>> ReadTasksAsync(Guid actionId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineRowSeal.With(
                EngineEventColumns.EngineVersion, EngineEventColumns.CalendarVersion, EngineEventColumns.ConfirmationState,
                EventStateColumns.StateCode, EventStateColumns.StatusCode, EventStateColumns.DueDate, EngineEventColumns.FinalDueDate)),
            TopCount = RecalculationChangeSet.MaxItems + 1,
        };
        query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.Equal, actionId);
        query.Criteria.AddCondition(EngineEventColumns.Source, ConditionOperator.Equal, EngineEventColumns.EngineSourceValue);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.ToList();
    }
}
