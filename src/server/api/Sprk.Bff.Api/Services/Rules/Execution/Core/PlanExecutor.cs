using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>Event ids of the plan executor (task 405a: the rules execution range is 50530-50539; the evaluation range 50500-50519 is full).</summary>
internal static class RulesExecutionEvents
{
    /// <summary>A claim holder that is not verified like a run row was refused (counted; ids and code only).</summary>
    public static readonly EventId ClaimHolderUnverified = new(50530, nameof(ClaimHolderUnverified));

    /// <summary>
    /// Which of a do-not-renew period's two alternatives a delivery chose, and why (task 405c; counted by its code; ids and codes only). Warning
    /// when the client's instruction did not end in the closed record because IP did not confirm it, IP was not asked (the switch) or the period
    /// is settled; Information otherwise.
    /// </summary>
    public static readonly EventId RenewalPeriodAlternative = new(50531, nameof(RenewalPeriodAlternative));

    /// <summary>
    /// Information (counted; task 405n): a renewal part of a plan was not applied, because the plan was made from other inputs than the ones of now, its
    /// run recorded none, or the two cannot be compared. The daily check decides about the period. Ids, the rule key and the period only.
    /// </summary>
    public static readonly EventId RenewalPlanSuperseded = new(50532, nameof(RenewalPlanSuperseded));

    /// <summary>Warning (counted; task 405n): a row names a renewal period's Task and is not the engine's own; the Task was created. Ids only.</summary>
    public static readonly EventId PeriodTaskLookalike = new(50533, nameof(PeriodTaskLookalike));

    /// <summary>
    /// Task 405h: an engine row whose seal is missing or different, or which is not the engine's own, was refused where its stamps are relied on
    /// (<see cref="ExecutorCodes.SealRefused"/>; the row's id and the reason only, never a stamp or a seal).
    /// </summary>
    public static readonly EventId EngineSealRefused = new(50534, nameof(EngineSealRefused));

    /// <summary>
    /// Information (counted; task 405h): a renewal period's completion Action was evaluated although its source Action was deleted
    /// (<see cref="SourceDeletedAction"/>). Ids only.
    /// </summary>
    public static readonly EventId SourceActionDeleted = new(50535, nameof(SourceActionDeleted));

    /// <summary>
    /// Warning (counted; task 405ag): the right, family or type of a person's Action was changed, and an engine row names the Action after the write although
    /// none did before it (<see cref="EngineEventRegardingLock.SignalAfterWrite"/>). The Action's id only.
    /// </summary>
    public static readonly EventId ActionChangedWithEngineRow = new(50536, nameof(ActionChangedWithEngineRow));

    /// <summary>
    /// Warning (counted; task 405ap): a renewal period has no standing decision because a level of its instruction has a source the planner does not know, or a from-period
    /// below 1 (<see cref="ExecutorCodes.InstructionLevelUnusable"/>). The ids of the right and of the period's row, the rule key and the period only.
    /// </summary>
    public static readonly EventId InstructionLevelUnusable = new(50537, nameof(InstructionLevelUnusable));
}

/// <summary>The stable codes of the executor (ADR-015). Each fits <c>sprk_processingjob.sprk_errorcode</c> (50 characters).</summary>
internal static class ExecutorCodes
{
    /// <summary>The intent's kind has no handler yet (tasks 403 to 407): held, nothing written.</summary>
    internal const string HandlerNotAvailable = "rules.exec.handler_not_available";

    /// <summary>The intent's kind is not in the closed set: the run fails.</summary>
    internal const string UnknownKind = "rules.exec.unknown_kind";

    /// <summary>
    /// Taking the claim faulted (a Dataverse fault), or it was held and no row holds it any more (task 405c): the run is retried.
    /// </summary>
    internal const string ClaimFault = "rules.exec.claim_fault";

    /// <summary>The handler faulted after the claim: compensated, the run is retried.</summary>
    internal const string HandlerFault = "rules.exec.handler_fault";

    /// <summary>Compensation itself faulted: the run is retried and the claim row may remain (reported).</summary>
    internal const string CompensationFault = "rules.exec.compensation_fault";

    /// <summary>The one server create refused the claim row for good.</summary>
    internal const string ClaimRefused = "rules.exec.claim_refused";

    /// <summary>
    /// Task 405a (uac-r2 pass 1): the row holding an intent's claim is not verified like a run row (origin Engine, created and last modified by
    /// this application, <c>RunRecorder.IntegrityOf</c>). Refused: never counted as applied.
    /// </summary>
    internal const string ClaimHolderUnverified = "rules.exec.claim_holder_unverified";

    /// <summary>
    /// Task 405c: a Task that is planned already closed (<see cref="CreateTaskIntent.ClosedOutcome"/>) under a gate stricter than Auto (a
    /// customer setting, or a cycle rule authored with one; the released cycle rules are all Auto). Nothing is written: a held item is open work, and a person's confirmation would make an open Task of it.
    /// Never for a period that has its record already (task 405ap).
    /// </summary>
    internal const string ClosedRecordHeld = "rules.exec.closed_record_held";

    /// <summary>Task 405ap: the text of the review item that a refused do-not-pay record has beside its code: once in a run, with its rule and period and no row.</summary>
    internal const string ClosedRecordHeldText =
        "The 'do not pay' record of this period was not made, because this rule's Tasks wait for a person's confirmation.";

    /// <summary>Task 405c: the plan holds one side of a renewal period's two alternatives without the other. The plan is refused before anything is applied.</summary>
    internal const string AlternativeMissing = "rules.exec.alternative_missing";

    /// <summary>Task 405c: IP did not confirm, at this delivery, that the period stands abandoned: the open Tasks are created, not the record. For an abandoned row in a check
    /// pass: <see cref="PeriodNotAsked"/> when IP gave no standing; when IP reads the period as open, the open Tasks, and this is also the code of a review item, with the rule and the period, when
    /// the period has no open work after the pass and the pass shows nothing else (task 405ap).</summary>
    internal const string PeriodNotConfirmed = "rules.exec.period_not_confirmed";

    /// <summary>Task 405c: IP was not asked, because the RaiseRenewal handler is switched off or absent: the open Tasks are created, not the record. Of an abandoned row in a
    /// check pass also the code of a review item, as <see cref="PeriodNotConfirmed"/> (task 405ap).</summary>
    internal const string PeriodHeldBySwitch = "rules.exec.period_held_by_switch";

    /// <summary>
    /// Tasks 405c and 405n: the period is finished (IP's answer, or its own row: paid, not payable, a person's abandonment, lapsed): no Task of it is
    /// created, and Tasks that exist are left as they are. What to do: nothing. A Task of the period that is still open is shown by the daily check. A
    /// cancelled period is <see cref="PeriodOutcomeUnknown"/>, never this.
    /// </summary>
    internal const string PeriodSettled = "rules.exec.period_settled";

    /// <summary>Task 405c: IP confirmed the abandonment: the record is created, not the open Tasks.</summary>
    internal const string PeriodAbandoned = "rules.exec.period_abandoned";

    /// <summary>
    /// Task 405c: IP confirmed the abandonment, but a Task of the plan's own open side already exists: the open side is finished, never the record. Task 405ap: also when the period
    /// has other open work (an older rule version's, another Action's, or an item that is still held): then neither side is made, and each open row is shown. What to do with
    /// a row that is shown: a person decides whether it is needed. A held item with the plan's own key has <see cref="HeldItemKeepsKey"/> instead, unless a Task of the plan's own open
    /// side is there too. In a check pass such a Task keeps the open side only while it is open work, and one whose status this build does not know is shown with this code (uac-r2, 2026-12-29).
    /// </summary>
    internal const string PeriodOpenSideKept = "rules.exec.period_open_side_kept";

    internal const string PeriodOpenSideKeptText = "This open work keeps the period's 'do not pay' record from being made.";

    /// <summary>
    /// Task 405h: the row is not verified (<see cref="EngineRowSeal.Verify"/>), so nothing is done with it. The log carries the reason.
    /// </summary>
    internal const string SealRefused = "rules.exec.seal_refused";

    /// <summary>
    /// Task 405n (G4): the renewal parts of the plan were made from other inputs than the ones of now (a fact, the Action or the release in force), or the
    /// run recorded none. Nothing of the period is written; every other intent runs. What to do: usually nothing. The change starts an evaluation of its own, or
    /// the daily check finds the period; look at the right only when the period still has no Task after that.
    /// </summary>
    internal const string RenewalSuperseded = "rules.exec.renewal_superseded";

    /// <summary>
    /// Task 405n (uac-r2 2026-12-22): an ordinary plan, with no do-not-pay record, for a period that stands abandoned under the client's standing instruction: the
    /// period counts as finished and no Task is created. What to do: nothing while the instruction stands. If the client has changed it, decide the period in
    /// IP; the daily check shows the period.
    /// </summary>
    internal const string PeriodStandingAbandoned = "rules.exec.period_standing_abandoned";

    /// <summary>
    /// Task 405n (uac-r2 2026-12-22): the row at the period's id is not IP's own row of this right and period, so it says neither finished nor open: no Task is
    /// created. What to do: open the renewal period and correct who created it or which right it is about; the next evaluation then creates what is due.
    /// </summary>
    internal const string PeriodRowUntrusted = "rules.exec.period_row_untrusted";

    /// <summary>
    /// Task 405n (uac-r2 2026-12-22): the period's row holds an outcome this version does not know or that has no agreed meaning (Cancelled), so it does not say
    /// what to do next: nothing of the period is written. What to do: open the renewal period and check its outcome; report the value when it is a right one.
    /// </summary>
    internal const string PeriodOutcomeUnknown = "rules.exec.period_outcome_unknown";

    /// <summary>
    /// Tasks 405n and 405h (uac-r2 2026-12-23): this application created a Task of this right for this member, and it is not verified
    /// (<see cref="EngineRowSeal.Verify"/>) or its link to the source Action is empty, so nobody can say whether it is the period's Task: no second one is
    /// created, and its id is in the outcome. The row may be a Task or an item that still waits for a person, also one whose own source Action was deleted. It never
    /// counts as applied. What to do: <see cref="PeriodTaskUnprovenText"/>.
    /// </summary>
    internal const string PeriodTaskUnproven = "rules.exec.period_task_unproven";

    internal const string PeriodTaskUnprovenText =
        "This renewal period has an item or a Task whose rules marking could not be verified, so nothing was made beside it. Ask an administrator to check it.";

    /// <summary>
    /// Task 405n (uac-r2 2026-12-24): the period has the engine's own Task of the same rule and member with another Task type than the plan gives now, so the
    /// rule's Task type was changed since that Task was made. No second Task is created, the Task stays as it is, and its id is in the outcome. What to do: open
    /// that Task and decide which type is right. If the Task may stay, nothing more is needed; if the period needs the new type, delete the Task, and the next
    /// evaluation creates the period's Task.
    /// </summary>
    internal const string PeriodTaskOtherType = "rules.exec.period_task_other_type";

    /// <summary>
    /// Task 405n (uac-r2 2026-12-23): the run stored what its plan was made from in a form this version does not compare, so nobody can say whether it still
    /// holds: nothing of the period is written, and Tasks the run already made stay. What to do: open the right and compare its renewal period with its Tasks.
    /// </summary>
    internal const string RenewalInputsNotComparable = "rules.exec.renewal_inputs_not_comparable";

    /// <summary>
    /// Task 405n (uac-r2 2026-12-23): a rule of the period's slot reads a fact the inputs fingerprint does not count, so nobody could tell when that fact
    /// changes: nothing of the period is written, and the run is not retried. The review item names the rule and the fact. What to do: report both; the period
    /// is planned once a build counts the fact, or a release no longer reads it.
    /// </summary>
    internal const string RenewalFactNotCounted = "rules.exec.renewal_fact_not_counted";

    /// <summary>
    /// Task 405n (uac-r2 2026-12-23): another renewal period of the right holds an outcome this version does not know, so the right's history cannot be compared:
    /// nothing of the period is written, and the run is not retried. The review item holds the ids of the rows. What to do: open those rows and check their
    /// outcome; report the value when it is a right one. The period is planned once the outcome is known.
    /// The same code and review item when an earlier period is cancelled and nothing at or after it is settled (a cancelled period has no agreed meaning for
    /// the next one), in both positions of the renewal switch: open the rows and correct the cancelled one; the period is planned once it is corrected, or a
    /// later period is settled.
    /// </summary>
    internal const string NeighbourOutcomeUnknown = "rules.exec.neighbour_outcome_unknown";

    /// <summary>Task 405n (G1): the period already has this member's Task, under another Action or rule version. Its id is on the outcome.</summary>
    internal const string PeriodTaskExists = "rules.exec.period_task_exists";

    /// <summary>Task 405n (G1): the Task was created, and a row that names the same member and is not the engine's own is shown beside it.</summary>
    internal const string PeriodTaskLookalike = "rules.exec.period_task_lookalike";

    /// <summary>Task 405n (G1): the period's Tasks could not be read before a create: nothing is created, the run is retried.</summary>
    internal const string PeriodTasksUnread = "rules.exec.period_tasks_unread";

    /// <summary>Task 405n (G2): the right's renewal lease is held by another run, was lost, or its store cannot be reached: the run is retried.</summary>
    internal const string RenewalLeaseUnavailable = "rules.exec.renewal_lease_unavailable";

    /// <summary>Task 405n (G4): the inputs could not be read or computed before a renewal write: the run is retried, never taken for equal.</summary>
    internal const string RenewalInputsUnavailable = "rules.exec.renewal_inputs_unavailable";

    /// <summary>
    /// Task 405n: the pass is for one renewal period (<see cref="PlanExecutionRequest.CheckPeriod"/>) and the intent is not of it: nothing was read or written for
    /// it. What to do: nothing. The run the intent belongs to applies it.
    /// </summary>
    internal const string NotInThisPass = "rules.exec.not_in_this_pass";

    /// <summary>Task 405n: the period's held item was planned again from other facts and updated in place. It is still held. What to do: confirm it.</summary>
    internal const string HeldItemUpdated = "rules.exec.held_item_updated";

    /// <summary>
    /// Task 405n: the period has a held item that was planned from other facts and that the engine does not update: it is another rule's or of another
    /// Task type, its own plan cannot be read or believed, this run's plan is another planner's, it is not at the version read for the write, or it is another Action's
    /// and no longer what that Action's evaluation would plan now (task 405ae). Nothing is written and no second item is made. What to do: check the
    /// item. Closing it brings no Task: a closed item keeps its key, and when that is the plan's own, no Task can be made for it
    /// (<see cref="PeriodBlockedByClosedItem"/>).
    /// </summary>
    internal const string HeldItemNotUpdated = "rules.exec.held_item_not_updated";

    internal const string HeldItemNotUpdatedText =
        "This item may be out of date and was not updated. Check it.";

    /// <summary>
    /// Task 405ae (uac-r2, 2026-12-24): the period's held item was made from another Action of the right, both it and this run's plan are of now, and the plan gives
    /// another date, or its Action or Task is of another type. The item keeps its dates and no second one is made. What to do: compare the two Actions, the item's source Action
    /// and the run's own, then confirm or delete the item. What a person is shown is <see cref="OtherActionShown"/>'s to say.
    /// </summary>
    internal const string HeldItemOtherAction = "rules.exec.held_item_other_action";

    internal const string HeldItemOtherActionText =
        "Another Action of this right records a different date, or is of another type, so this item was not changed. Compare the two Actions and correct the one that is wrong. Then confirm this item, or delete it to have it made again.";

    /// <summary>
    /// The code and the words of <see cref="HeldItemOtherAction"/> for one reader. <paramref name="mayReadBoth"/>: the reader may read the item's source Action and the
    /// Action of the run that shows the item. Without that they are those of any item that was not updated: no date, and nothing about an Action. An earlier due date
    /// of the other Action is said, with both dates.
    /// </summary>
    /// <param name="mayReadBoth">Whether the reader may read both Actions. Not known is false.</param>
    /// <param name="itemDue">The item's due date, from the plan of the run it names.</param>
    /// <param name="otherDue">The due date the other Action's plan gives.</param>
    internal static (string Code, string Text) OtherActionShown(bool mayReadBoth, DateOnly? itemDue, DateOnly? otherDue) =>
        !mayReadBoth ? (HeldItemNotUpdated, HeldItemNotUpdatedText)
        : otherDue is { } other && itemDue is { } own && other < own
            ? (HeldItemOtherAction, $"Another Action of this right gives an earlier due date: {HeldItemDates.Text(other)}. This item is due on {HeldItemDates.Text(own)}. {HeldItemOtherActionText}")
            : (HeldItemOtherAction, HeldItemOtherActionText);

    /// <summary>
    /// Task 405ae (uac-r2, 2026-12-24): the Action a held item was made from is about another right now. The item is not updated and its confirmation is refused; the
    /// Actions of the item's right make the period's own item. Shown in every run that reads the item. What a person is shown, and what to do, is
    /// <see cref="ActionMovedShown"/>'s to say.
    /// </summary>
    internal const string HeldItemActionMoved = "rules.exec.held_item_action_moved";

    /// <summary>
    /// Task 405ag (uac-r2, 2026-12-25): the Action the period's Task was made from is about another right now. The Task is the period's all the same: no second one is
    /// made, and nothing is moved, closed, deleted or given a new date. Shown in every run that reads the Task. What a person is shown, and what to do, is
    /// <see cref="ActionMovedShown"/>'s to say.
    /// </summary>
    internal const string PeriodTaskActionMoved = "rules.exec.period_task_action_moved";

    private const string HeldItemActionMovedFirst =
        "The Action this item was made from is now about another right, so this item was not updated and can't be confirmed.";

    private const string PeriodTaskActionMovedFirst = "The Action this Task was made from is about another right now.";

    private const string NewActionText = " Move the Action back, and record a new Action on the right it belongs to.";

    /// <summary>What a reader of the Action is shown for an item of a person's Action.</summary>
    internal const string HeldItemActionMovedText = HeldItemActionMovedFirst + NewActionText;

    /// <summary>What a reader of the Action is shown for a Task of a person's Action, open or closed.</summary>
    internal const string PeriodTaskActionMovedText = PeriodTaskActionMovedFirst + NewActionText;

    /// <summary>
    /// THE one source of the code and the words for a Task or a held item whose own source Action is about another right now, for one reader: a run's review entry, the
    /// close and the confirmation (task 405ag). They name no Task, no right and no id, and no delete: a run that is complete for a right is not made again for it.
    /// </summary>
    /// <param name="item">Whether the row is a held item (<see cref="HeldItemActionMoved"/>), and not a Task (<see cref="PeriodTaskActionMoved"/>).</param>
    /// <param name="ipAction">
    /// Whether the Action is one of IP's own (<see cref="SourceActionNow.IsIpAction"/>). Then, and when that cannot be told (null), the move back is all that is said.
    /// </param>
    /// <param name="mayReadAction">
    /// Whether the reader may read the Action. Not known is false. Without that the words are those of any such row, with no word about an Action.
    /// </param>
    internal static (string Code, string Text) ActionMovedShown(bool item, bool? ipAction, bool mayReadAction)
    {
        if (!mayReadAction)
            return NeutralShown(item);
        var (code, first, whole) = item
            ? (HeldItemActionMoved, HeldItemActionMovedFirst, HeldItemActionMovedText)
            : (PeriodTaskActionMoved, PeriodTaskActionMovedFirst, PeriodTaskActionMovedText);
        return (code, ipAction is not false ? first + " Move the Action back." : whole);
    }

    /// <summary>
    /// Task 405ag (uac-r2, 2026-12-25): the Action a Task or a held item was made from has no right any more: the right was deleted, or the value was emptied. Nothing
    /// is made beside the row and it stays as it is. When the run has read the Action, this comes before any judgement of the row. Shown in every run that reads the row,
    /// until the Action has a right again or the row is gone. What a person is shown is <see cref="ActionWithoutRightShown"/>'s to say.
    /// </summary>
    internal const string ActionWithoutRight = "rules.exec.action_without_right";

    internal const string ActionWithoutRightText = "This Action has no right any more. Its Tasks were left as they are. Check whether they are still needed.";

    /// <summary>
    /// The one source of the code and the words of <see cref="ActionWithoutRight"/> for one reader, as <see cref="ActionMovedShown"/> for a move. The same for IP's own
    /// Actions and for a row that is closed: a move back is not named, and no delete.
    /// </summary>
    internal static (string Code, string Text) ActionWithoutRightShown(bool item, bool mayReadAction) =>
        mayReadAction ? (ActionWithoutRight, ActionWithoutRightText) : NeutralShown(item);

    /// <summary>
    /// Task 405ag (uac-r2, 2026-12-25): the key of the intent is held by a verified row that was made for another right than the run's: an intent id names the Action, not
    /// the right. Nothing is made under this key or another one, and the intent never counts as applied. For every kind of intent, and also when the row is closed. Shown
    /// in every run that finds it. What a person is shown, and what to do, is <see cref="ClaimOfAnotherRightShown"/>'s to say.
    /// </summary>
    internal const string ClaimOfAnotherRight = "rules.exec.claim_of_another_right";

    private const string ClaimOfAnotherRightFirst =
        "This Action already has a Task or an item that was made for another right, so none was made for this one.";

    private const string NewActionHereText = " Move the Action back, and record a new Action on this right.";

    /// <summary>What a reader of the Action is shown when the Action is a person's.</summary>
    internal const string ClaimOfAnotherRightText = ClaimOfAnotherRightFirst + NewActionHereText;

    /// <summary>
    /// The one source of the code and the words of <see cref="ClaimOfAnotherRight"/> for one reader, as <see cref="ActionMovedShown"/> for a move, with the same
    /// parameters: they are about the row that holds the key and about its source Action. They name no Task, no right and no id.
    /// </summary>
    internal static (string Code, string Text) ClaimOfAnotherRightShown(bool item, bool? ipAction, bool mayReadAction) =>
        !mayReadAction ? NeutralShown(item)
        : (ClaimOfAnotherRight, ipAction is not false ? ClaimOfAnotherRightFirst + " Move the Action back." : ClaimOfAnotherRightText);

    /// <summary>What a reader who may not read the row's source Action is shown: what any such row has.</summary>
    private static (string Code, string Text) NeutralShown(bool item) =>
        item ? (HeldItemNotUpdated, HeldItemNotUpdatedText) : (PeriodTaskExists, RenewalItemCodes.PeriodTaskExistsText);

    /// <summary>
    /// Task 405n (uac-r2, 2026-12-24): the period's held item is out of date, and its description has no room for the text about what changed. Nothing of it is cut,
    /// so nothing is written. What to do: shorten the description; the next evaluation updates the item.
    /// </summary>
    internal const string HeldItemTextFull = "rules.exec.held_item_text_full";

    internal const string HeldItemTextFullText =
        "This item is out of date and was not updated, because its description has no room for what changed. Shorten the description; the item is updated the next time the renewal period is planned.";

    /// <summary>
    /// Task 405ap: an open Task of the period is to say that an instruction was not applied (<see cref="InstructionWalk.NotAppliedText"/>), and its description has no room for it.
    /// Nothing of it is cut, so nothing is written. What to do: shorten the description; the next plan of the period adds the sentence.
    /// </summary>
    internal const string PeriodTaskTextFull = "rules.exec.period_task_text_full";

    internal const string PeriodTaskTextFullText =
        "An instruction from a related record was not applied to this Task's renewal period, and the Task's description has no room to say so. Please decide for this period if nobody has. Shorten the description; the note is added the next time the renewal period is planned.";

    /// <summary>
    /// Task 405n (uac-r2, 2026-12-24): the period is planned and has no Task, because the held item that has the Task's key was closed without being confirmed. The key
    /// cannot be used twice, so nothing is made, and the plan's Task never counts as applied. What to do: check the period's dates, and
    /// create a Task by hand when it still needs one; a run that is complete is not made again. The review item beside the text names the closed item (<see cref="Evaluation.RunDiagnostic.RowIds"/>) and the period
    /// (<see cref="Evaluation.RunDiagnostic.MemberKey"/>).
    /// </summary>
    internal const string PeriodBlockedByClosedItem = "rules.exec.period_blocked_by_closed_item";

    internal const string PeriodBlockedByClosedItemText =
        "This renewal period is planned again, and its Task was closed without being confirmed, so the period has no Task. Check the period's dates; if it still needs a Task, create one yourself.";

    /// <summary>
    /// Task 405n: the period's held item is of a later version of its rule than the one in force, so it is not updated and no second item is made. What to do: put
    /// the later release in force again, or delete the item, and the next evaluation plans the period under the version in force.
    /// </summary>
    internal const string HeldItemNewerVersion = "rules.exec.held_item_newer_version";

    internal const string HeldItemNewerVersionText =
        "This item was planned by a later version of its rule than the one in use, so it was not updated. To replace it, delete it, or have a rules administrator plan the renewal period again once that is available.";

    /// <summary>
    /// Task 405ap (uac-r2, 2026-12-28): the period stands abandoned, and all that there is of the plan's own open side are held items, open or closed: neither side is made. Also for an open
    /// due or grace item of such a period when the plan holds no Task of its member; an open item of the instruction has <see cref="PeriodOpenSideKept"/>, because closing it is enough. No run
    /// gives either code when the period has its do-not-pay record already: an open item, or an open Task, is not needed any more then (<see cref="RenewalItemCodes.NotNeeded"/>), and a closed
    /// item is not shown. A code of a run's review item. What to do: delete the item when it is not needed. Closing it is not enough: a closed item keeps its key.
    /// </summary>
    internal const string HeldItemKeepsKey = "rules.exec.held_item_keeps_key";

    internal const string HeldItemKeepsKeyText =
        "This item keeps the period's 'do not pay' record from being made. If it isn't needed, delete it; closing it is not enough. If you can't delete it, ask someone who can.";

    /// <summary>
    /// Task 405ap (uac-r2): the plan is of a planner before <see cref="RenewalInputsFingerprint.InstructionSourcePlanner"/>, which did not ask where an instruction comes from, so no
    /// renewal is raised from it, W3 is not asked, and nothing of the period is written; Tasks the run already made stay. When the period's raise was applied before (<see cref="PlanExecutionRequest.EarlierIntents"/>,
    /// or the period's row beside the run's claim) and the plan has no two alternatives, the run is finished on its own plan instead. The review item names the rule and the period. What to do:
    /// open the right and compare its renewal period with its Tasks.
    /// </summary>
    internal const string RenewalPlannerTooOld = "rules.exec.renewal_planner_too_old";

    /// <summary>
    /// Task 405ap: a level of the right's standing instruction has a source the planner does not know, or a from-period below 1, so nothing decides the period and its ordinary open Tasks are
    /// made. In the log only, once for each raise of a run. What to do: correct the instruction's source or from-period on the record it is from.
    /// </summary>
    internal const string InstructionLevelUnusable = "rules.exec.instruction_level_unusable";

    /// <summary>
    /// Task 405ap: a check pass could not ask IP about its period, because the row that holds the period's raise was changed by somebody or still waits for a person. The period
    /// stays as it is stored. When its own row stands abandoned, neither of the period's two alternatives is made, and their intents have this code too (uac-r2, 2026-12-29); the next check pass
    /// asks again. A code of the run's review item, with the rule and the period, once in a run. What to do: open the right and compare its renewal period with its Tasks.
    /// </summary>
    internal const string PeriodNotAsked = "rules.exec.period_not_asked";

    /// <summary>
    /// Task 405ap: IP confirmed the abandonment of the period, and did not say when it was decided. Without that moment there is no closing day for the period's do-not-pay record, and none is
    /// guessed: neither side of the period is made and the run is retried. IP's own answer always has the moment, so nobody has to do anything about it.
    /// </summary>
    internal const string PeriodDecisionMomentMissing = "rules.exec.period_decision_moment_missing";

    /// <summary>
    /// Task 405ap (uac-r2, 2026-12-29): the period stands abandoned, and the do-not-pay record it has is of an earlier decision, one that was taken back since. No second record is made and the
    /// one that is there stays as it is. The code of the plan's record, which names that row, and of a review item in every run that finds it.
    /// </summary>
    internal const string PeriodRecordEarlier = "rules.exec.period_record_of_earlier_decision";

    internal const string PeriodRecordEarlierText =
        "This 'do not pay' record is of an earlier decision. That decision was taken back, and 'do not pay' was decided again later. No second record is made. Open the renewal period to see the decision that applies now. If it is not right, tell an IP administrator.";

    /// <summary>
    /// Task 405ap (uac-r2, 2026-12-29): the period stands abandoned, and it can't be told whether the do-not-pay record it has is of this decision: the record doesn't say when it was decided, or
    /// it says a later moment than the period does. It is never taken for the current one. Otherwise as <see cref="PeriodRecordEarlier"/>.
    /// </summary>
    internal const string PeriodRecordUndated = "rules.exec.period_record_decision_unknown";

    internal const string PeriodRecordUndatedText =
        "It can't be told which decision this 'do not pay' record is of. No second record is made. Open the renewal period to see the decision that applies now. If it is not right, tell an IP administrator.";

    /// <summary>
    /// Task 405ap: a check pass found its period abandoned under a standing instruction, and by what applies now it would not be: the instruction was changed or removed, or the scope of the right was
    /// changed. The plan of today does not hold the period's two alternatives. IP keeps such a decision, so no Task and no record is made. The code of a review item, when the pass shows nothing
    /// else about the period, so that a person hears of it. The text names an administrator, because no screen changes the decision of a period yet.
    /// </summary>
    internal const string PeriodAbandonmentKept = "rules.exec.period_abandonment_kept";

    internal const string PeriodAbandonmentKeptText =
        "This renewal period is still set to 'do not pay', but by the instructions and settings that apply now it would not be. No new Task was made. If the period is to be paid, tell an IP administrator.";

    /// <summary>
    /// Task 405ap (uac-r2, 2026-12-29): a check pass made the do-not-pay record of a period whose own Task was completed. The Task stays as it is. The code of a review item that names the Task,
    /// once: in the run that made the record, its later deliveries among it. A Task that was closed another way is not shown.
    /// </summary>
    internal const string PeriodTaskCompleted = "rules.exec.period_task_completed";

    internal const string PeriodTaskCompletedText =
        "This Task was completed, but its renewal period is set to 'do not pay'. If the fee was paid, tell an IP administrator.";

    /// <summary>
    /// Task 408b-2: a person left this Task out when recording the Action (<see cref="Spaarke.Rules.Evaluation.TaskChoices.Apply"/>). Nothing is created for it, and it is finished: not
    /// owed, not retried, no error. For the run row only: nothing shows this code to anybody.
    /// </summary>
    internal const string TaskLeftOut = "rules.exec.task_left_out";

    /// <summary>
    /// Task 408b-2: which Tasks were left out could not be read, or that one of them has to be created could not be stored first. Nothing of the plan is created and the run is retried, so a
    /// person has to do something only when the run ends with it: see that the run's row can be read and written, then run it again.
    /// </summary>
    internal const string TaskChoiceUnavailable = "rules.exec.task_choice_unavailable";

    /// <summary>
    /// Task 408b-2: what is stored about the Tasks left out is not as this application wrote it, so every Task of the plan is created. The code of the run's review item, with the Action's
    /// id. What to do: open the Action and delete the Tasks that are not needed.
    /// </summary>
    internal const string TaskChoiceNotTrusted = "rules.exec.task_choice_not_trusted";

    /// <summary>Every executor code, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All =
    [
        HandlerNotAvailable, UnknownKind, ClaimFault, HandlerFault, CompensationFault, ClaimRefused, ClaimHolderUnverified, ClosedRecordHeld,
        AlternativeMissing, PeriodNotConfirmed, PeriodHeldBySwitch, PeriodSettled, PeriodAbandoned, PeriodOpenSideKept,
        SealRefused,
        PeriodStandingAbandoned, PeriodRowUntrusted, PeriodOutcomeUnknown, PeriodTaskUnproven, PeriodTaskOtherType,
        RenewalSuperseded, RenewalInputsNotComparable, RenewalFactNotCounted, NeighbourOutcomeUnknown, PeriodTaskExists, PeriodTaskLookalike, PeriodTasksUnread, RenewalLeaseUnavailable, RenewalInputsUnavailable,
        NotInThisPass, HeldItemUpdated, HeldItemNotUpdated, HeldItemOtherAction, HeldItemActionMoved, PeriodTaskActionMoved, ActionWithoutRight, ClaimOfAnotherRight, HeldItemTextFull, PeriodBlockedByClosedItem, HeldItemNewerVersion, HeldItemKeepsKey,
        RenewalPlannerTooOld, InstructionLevelUnusable, PeriodNotAsked, PeriodTaskTextFull, PeriodDecisionMomentMissing, PeriodRecordEarlier, PeriodRecordUndated,
        PeriodAbandonmentKept, PeriodTaskCompleted, TaskLeftOut, TaskChoiceUnavailable, TaskChoiceNotTrusted,
    ];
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

    /// <summary>
    /// Faulted, or still owed after the final delivery (task 405c): compensated, the run is retried or re-driven from here. Task 405ag: also still owed on any delivery,
    /// because the run's Action is not about the run's right just before the write; nothing was written, and the code says which.
    /// </summary>
    Failed,

    /// <summary>
    /// Not tried in this delivery: it comes after a failed intent, or is a Task of a period that is still owed (then with that period's code). After an intent that is
    /// owed because of the run's Action (task 405ag) every later one is owed too, with the same code.
    /// </summary>
    NotReached,

    /// <summary>
    /// Task 405c: the other alternative of its renewal period applies, or neither does; nothing created. Task 405n: also a part of a period that is
    /// finished, or of a plan whose inputs have changed, and every intent that is not of the period a check pass is for. Task 405ag: also an intent whose key is
    /// held for another right. Task 408b-2: also a Task that a person left out when recording the Action. The code says why.
    /// </summary>
    NotChosen,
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
/// another run is already applied; one that is held for another right than the run's is not (task 405ag, <see cref="ExecutorCodes.ClaimOfAnotherRight"/>). A claim that was held and whose row is gone when it is read (a person may delete a Task at any moment) is
/// neither: a claim fault, so the retry claims it, and still owed on the final delivery (task 405c).</para>
/// <para><b>The Action's right, just before each write (task 405ag; uac-r2, 2026-12-25).</b> Before each claim the run's Action is read again: another right than the
/// run's, or none, writes nothing, with the evaluation's own code (<see cref="EvaluateActionJobHandler.RightMismatchCode"/>,
/// <see cref="EvaluateActionJobHandler.RightAbsentCode"/>). The answer is the same for every later write of the run, so the plan stops there, on the final delivery too:
/// the intent and all after it are still owed, the Action is shown once, and the execution fails with that code (<see cref="ActionNotAboutTheRight"/>). A run that failed
/// is never complete, so it is taken up again from its stored plan once the Action is back. An Action that cannot be read is a retry.
/// A part of a renewal period has that answer from its pass through <see cref="RenewalRightGuard"/>, in both positions of the renewal switch; every other intent asks just before its create (<see cref="RunIntentAsync"/>).</para>
/// <para><b>Gates.</b> Auto: claimed Auto-created / Green and applied. Draft: claimed Pending / Yellow and drafted when the handler can draft,
/// else held for confirmation. Confirm: claimed Pending / Yellow as a confirmation item (<see cref="HeldItemColumns"/>: never the handler's Task,
/// ADR-041), nothing applied (task 408/409's confirmation applies it). Manual: claimed Pending / Red as a review item. The gate is <see cref="GatePolicy.Effective"/>: settings and callers only tighten.</para>
/// <para><b>A Task planned closed (task 405c).</b> <see cref="CreateTaskIntent.ClosedOutcome"/> names a Task that records a decision nobody has to
/// act on: its claim row is created closed in the same write (<see cref="EngineEventCreate.Closed"/>), so it is never open work. It has no held
/// form: under a gate stricter than Auto it is refused (<see cref="ExecutorCodes.ClosedRecordHeld"/>), listed once in the run, and nothing is written.
/// A record that the period has already is answered as under any other gate (task 405ap, <see cref="EndOfExistingRecordAsync"/>).</para>
/// <para><b>Two alternatives for one renewal period (task 405c; uac-r2 2026-12-22).</b> A do-not-renew period carries the closed record and the
/// ordinary open Tasks (<see cref="CreateTaskIntent.Alternative"/>). The plan never says which: IP does, at this delivery, in the RaiseRenewal
/// handler's answer (<see cref="OutcomeApplyResult.PeriodStanding"/>). Abandoned gives the record; settled gives neither; anything else (not
/// confirmed, held for a person, switched off) gives the open Tasks, so a renewal that may need paying always has one. The open side wins
/// across deliveries: once one of its Tasks exists, verified as the engine's own and made for the run's right, the record is never created (<see cref="ChooseSideAsync"/>).
/// In a check pass (task 405ap; uac-r2, 2026-12-29) only an open one of these Tasks does that, and a period whose own row stands abandoned gets neither side when IP was to be asked and gives no standing.
/// Neither side is created, and each row is shown, when the period has other open work: under another key, a row with the plan's own key that is not verified, or held items with the
/// plan's own key, open or closed (task 405ap). A period that has its record already, and no open Task of the plan's own open side, keeps the record whatever is beside it.
/// When another run holds the RaiseRenewal claim, the handler is asked again for the standing (<see cref="RunIntentAsync"/>), never for a
/// held or person-changed claim.</para>
/// <para><b>The guards of a renewal period (task 405n; uac-r2 2026-12-22).</b> Every part of one (<see cref="RenewalTaskMember.PeriodOf"/>) passes
/// <see cref="RenewalRightGuard"/> before its claim: one writer per right, and the plan's inputs compared with the ones of now. Other inputs: the part and
/// the rest of its period are <see cref="IntentState.NotChosen"/> with <see cref="ExecutorCodes.RenewalSuperseded"/>
/// (<see cref="ExecutorCodes.RenewalInputsNotComparable"/>, <see cref="ExecutorCodes.RenewalFactNotCounted"/> or
/// <see cref="ExecutorCodes.NeighbourOutcomeUnknown"/> when they cannot be compared), and every other intent runs. While the renewal switch is off the
/// comparison holds nothing back (<see cref="RenewalInputsReader.Decides"/>): the Tasks are created and the answer is one of <see cref="PlanExecutionResult.Reviews"/>.
/// One answer holds back in both positions: an earlier period is cancelled and nothing settles the right at or after it
/// (<see cref="ExecutorCodes.NeighbourOutcomeUnknown"/>). A
/// finished period (IP's answer, or its row at that read) gets no Task (<see cref="ExecutorCodes.PeriodSettled"/>); one that is open already stays. Then,
/// just before a Task's create, <see cref="RenewalPeriodTaskGuard"/> looks for the Task the period already has, the proof renews the lease, and the period's
/// own row is read once more (<see cref="NoTaskCodeOf"/> says what it means). A lease or
/// read that is not available stops the plan as a fault; on the final delivery the period is still owed (below). A plan with no renewal part reads nothing more and takes no lease.</para>
/// <para><b>A check pass (task 405n; <see cref="PlanExecutionRequest.CheckPeriod"/>).</b> It is for one period: every intent that is not of it is
/// <see cref="IntentState.NotChosen"/> with <see cref="ExecutorCodes.NotInThisPass"/>, before anything is read for it. A period that the right's reinstatements leave
/// behind is refused as a whole, also when the plan holds nothing of it (task 405d; <see cref="RenewalRightGuard.Session.CheckPassRefusalAsync"/>, asked once before
/// the intents): nothing of it is read, written or shown, and the code is on its intents or, without one, in the run's diagnostics. The period's claim may be another run's and
/// stand without the period's row, so IP is asked again before any Task of the period (<see cref="AsksStandingAgain"/>). A held Task the
/// period no longer needs is shown (<see cref="ShowItemsNotNeededAsync"/>).</para>
/// <para><b>A Task of a period that is still held for a person (task 405n).</b> Every evaluation plans it again in place, when its plan is the one of now, and never
/// makes it twice; a period whose Task cannot be made because a person closed its item is shown (<see cref="HeldItemAsync"/>).</para>
/// <para><b>Partial state and compensation.</b> A permanent refusal is recorded and the loop goes on. A fault stops the loop: the failing
/// intent's own effect is compensated and its claim (if this delivery took it) released, so the retry claims it again; intents applied before
/// it keep their claims (the retry finds them held by this run and calls the idempotent handler again). A check that faulted in the one
/// server create is a fault, never a refusal. <b>A period still owed</b> (task 405c, uac-r2 2026-12-22;
/// <see cref="OutcomeApplyResult.StillOwed"/>: IP or a record could not answer on the final delivery) does not stop the loop: its claim is released, its own
/// Tasks are not reached, every other intent runs, and the execution then fails with IP's code. Each intent's state is returned in <see cref="PlanExecutionResult.Intents"/> and
/// recorded on the run.</para>
/// <para><b>A rule's tier (task 213).</b> A rule whose tier is a draft (migrated, Helios, authored) is applied with its warning
/// (<see cref="AssuranceText.For"/>) on the row's description, so the Task shows it.</para>
/// <para><b>A plan of an earlier planner (task 405ap; uac-r2).</b> While the renewal switch is on, no renewal is raised from a plan of a planner before
/// <see cref="RenewalInputsFingerprint.InstructionSourcePlanner"/>: the period is held back with <see cref="ExecutorCodes.RenewalPlannerTooOld"/> and shown, without a call to W3. A period that was
/// raised before (<see cref="RaisedBeforeAsync"/>) is finished on its own plan; with the two alternatives it gets neither side, because IP is not asked.</para>
/// <para><b>Tasks a person left out (task 408b-2).</b> A plan with a Task that can be left out has the Action's own choice read once, before anything is created
/// (<see cref="ReadLeftOutAsync"/>). A left-out Task is <see cref="IntentState.NotChosen"/> with <see cref="ExecutorCodes.TaskLeftOut"/>, before its claim; every other intent runs as without a
/// choice.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="NullPlanExecutor"/>, the seam task 401 left for this.
/// (2) Extension: this is that seam's implementation; nothing else applies plans. (3) Cost of doing nothing: no plan is ever applied (FR-17).</para>
/// </remarks>
internal sealed partial class PlanExecutor : IPlanExecutor
{
    /// <summary>The <c>sprk_event</c> description column (Multiline, 2000).</summary>
    internal const string DescriptionColumn = "sprk_description";

    internal const int DescriptionMaxLength = 2000;

    private readonly OutcomeHandlerRegistry _handlers;
    private readonly IEngineEventCreator _creator;
    private readonly GateSettings _settings;
    private readonly RenewalRightGuard _renewals;
    private readonly RenewalPeriodTaskGuard _periodTasks;
    private readonly EngineEventWriter _writer;
    private readonly RunRecorder _runs;
    private readonly ILogger<PlanExecutor> _logger;

    public PlanExecutor(
        OutcomeHandlerRegistry handlers, IEngineEventCreator creator, GateSettings settings, RenewalRightGuard renewals, RenewalPeriodTaskGuard periodTasks,
        EngineEventWriter writer, RunRecorder runs, ILogger<PlanExecutor> logger)
    {
        _handlers = handlers ?? throw new ArgumentNullException(nameof(handlers));
        _creator = creator ?? throw new ArgumentNullException(nameof(creator));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _renewals = renewals ?? throw new ArgumentNullException(nameof(renewals));
        _periodTasks = periodTasks ?? throw new ArgumentNullException(nameof(periodTasks));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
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

        // Task 405c: a do-not-pay record with no open alternative (or the reverse) leaves nobody to choose for: refused before anything is applied.
        if (AlternativeMissing(intents) is { } lone)
        {
            _logger.LogError("[RULES-EXEC] run {RunId}: intent {IntentId} is one side of a renewal period whose other side is not in the plan ({Code}); nothing applied.",
                request.RunId, intents[lone].IntentId, ExecutorCodes.AlternativeMissing);
            for (var each = 0; each < intents.Count; each++)
            {
                outcomes.Add(Outcome(intents[each], GatePolicy.Effective(intents[each], _settings),
                    each == lone ? IntentState.Failed : IntentState.NotReached, each == lone ? ExecutorCodes.AlternativeMissing : null));
            }

            return new PlanExecutionResult(PlanExecutionState.Failed, ExecutorCodes.AlternativeMissing, outcomes);
        }

        // Task 408b-2: which Tasks a person left out, once for the whole plan and before anything is created. Not known: nothing is.
        if (await ReadLeftOutAsync(request, ct).ConfigureAwait(false) is not { } leftOut)
        {
            var first = true;
            foreach (var intent in intents)
            {
                var asks = first && MayBeLeftOut(request, intent);
                outcomes.Add(Outcome(intent, GatePolicy.Effective(intent, _settings), asks ? IntentState.Failed : IntentState.NotReached, asks ? ExecutorCodes.TaskChoiceUnavailable : null));
                first &= !asks;
            }

            return new PlanExecutionResult(PlanExecutionState.Failed, ExecutorCodes.TaskChoiceUnavailable, outcomes);
        }

        // Task 405a (uac-r2 pass 2 F1): a renewal period IP refused for good takes its own Tasks with it. The CycleSchedule evaluator emits a
        // period's RaiseRenewal intent before its Tasks (member keys "{period}/instruction", "/due", "/grace"); each later intent of the same
        // rule under that period is refused with the period's code and never claimed or created. Task 405c: a period still owed after the final
        // delivery holds its Tasks back the same way (NotReached), whichever of its alternatives they are.
        List<(string RuleKey, string Prefix, string Code, IntentState State)>? blockedPeriods = null;

        // Task 405c: the code of the first intent still owed. The loop goes on, and the execution then fails with it.
        string? owedCode = null;

        // Task 405c: what IP said at this delivery about each period, and the side chosen from it (once per period and delivery).
        var answers = new Dictionary<(string RuleKey, string Period), PeriodAnswer>();
        var choices = new Dictionary<(string RuleKey, string Period), PeriodChoice>();

        // Task 405n: the renewal periods a person is shown, once each per reason. Task 408b-2: and a choice that is not trusted.
        List<RunDiagnostic>? reviews = leftOut.Review is { } notTrusted ? [notTrusted] : null;

        // Task 405n: one use of the renewal guard for the whole plan; it holds the right's lease from the first renewal part to the end.
        await using var renewals = _renewals.Begin(request);

        // A read for a renewal period faulted. Before the last delivery the plan stops and the delivery is tried again (the result). On the last one the
        // period is still owed: the rest of the plan runs, then the execution fails (task 405c's rule); the caller goes on with the next intent (null).
        PlanExecutionResult? Unread(int index, PlanIntent intent, ContentGate gate, string periodKey, string code)
        {
            outcomes.Add(Outcome(intent, gate, IntentState.Failed, code));
            if (!request.FinalDelivery)
                return Stop(intents, index, outcomes, owedCode ?? code, reviews);
            owedCode ??= code;
            (blockedPeriods ??= []).Add((intent.Rule.RuleKey, periodKey + "/", code, IntentState.NotReached));
            return null;
        }

        // Task 405ap: whether some rule of the period's slot has IP's answer about it.
        bool IsAnswered(string period) => answers.Any(a => a.Key.Period == period && a.Value.Standing is not null);

        // Task 405d: asked once, for the check pass's own period, whether or not the plan holds an intent of it. The period's last term is known from the plan
        // only; without its RaiseRenewal intent the period itself is asked for.
        string? checkRefusal = null, checkUnread = null;
        if (request.CheckPeriod is { } asked && RenewalTaskMember.AnyPeriodOf(asked.Period) is { } checkedPeriod)
        {
            try
            {
                checkRefusal = await renewals.CheckPassRefusalAsync(
                    checkedPeriod, intents.OfType<RaiseRenewalIntent>().FirstOrDefault(asked.Covers)?.ThroughPeriodNumber ?? checkedPeriod, ct).ConfigureAwait(false);
            }
            catch (RenewalGuardUnavailableException unavailable)
            {
                checkUnread = unavailable.Code;
            }

            if (checkRefusal is not null && !intents.Any(asked.Covers))
            {
                // No intent carries the code, so the run says it of the period. As for an intent, only a period that cannot be told asks for a person.
                reviews = [new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind,
                    checkRefusal == ExecutorCodes.PeriodOutcomeUnknown ? RunDiagnosticSeverity.Review : RunDiagnosticSeverity.Info, MemberKey: asked.Period, Code: checkRefusal)];
            }
        }

        for (var index = 0; index < intents.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var intent = intents[index];
            var (_, handler) = _handlers.Resolve(intent.Kind);
            var gate = GatePolicy.Effective(intent, _settings);

            // Task 405n: a check pass is for one period. Before anything that reads or writes.
            if (request.CheckPeriod is { } only && !only.Covers(intent))
            {
                outcomes.Add(Outcome(intent, gate, IntentState.NotChosen, ExecutorCodes.NotInThisPass));
                continue;
            }

            // Task 405d: and never for a period the right's reinstatements leave behind. Nothing of it is read, written or shown.
            if (checkUnread is not null)
            {
                outcomes.Add(Outcome(intent, gate, IntentState.Failed, checkUnread));
                return Stop(intents, index, outcomes, checkUnread, reviews);
            }

            if (checkRefusal is not null)
            {
                outcomes.Add(Outcome(intent, gate, IntentState.Refused, checkRefusal));
                continue;
            }

            if (blockedPeriods?.FirstOrDefault(p => string.Equals(p.RuleKey, intent.Rule.RuleKey, StringComparison.Ordinal)
                                                     && intent.MemberKey.StartsWith(p.Prefix, StringComparison.Ordinal)) is { Code: { } periodCode, State: var periodState })
            {
                outcomes.Add(Outcome(intent, gate, periodState, periodCode));
                continue;
            }

            if (intent is RaiseRenewalIntent walked && InstructionWalk.EndedAtUnusableLevel(walked))
            {
                _logger.LogWarning(RulesExecutionEvents.InstructionLevelUnusable,
                    "[RULES-EXEC] run {RunId}: right {RightId}, rule {RuleKey}, period {Period}, row {RenewalId}: a level of the standing instruction cannot be used ({Code}); nothing decides the period.",
                    request.RunId, request.RightId, walked.Rule.RuleKey, walked.PeriodNumber,
                    IpRenewalRowId.RowIdOf(request.RightId, designItemId: null, walked.PeriodNumber), ExecutorCodes.InstructionLevelUnusable);
            }

            if (SideOf(intent) is { } side)
            {
                var period = (intent.Rule.RuleKey, PeriodOf(intent.MemberKey)!);
                if (!choices.TryGetValue(period, out var choice))
                {
                    PeriodChoice? chosen;
                    try
                    {
                        chosen = await ChooseSideAsync(request, renewals, period, answers.GetValueOrDefault(period), reviews ??= [], ct).ConfigureAwait(false);
                    }
                    catch (RenewalGuardUnavailableException unavailable)
                    {
                        if (Unread(index, intent, gate, period.Item2, unavailable.Code) is { } stopped)
                            return stopped;
                        continue;
                    }

                    if (chosen is null)
                    {
                        outcomes.Add(Outcome(intent, gate, IntentState.Failed, ExecutorCodes.ClaimFault));
                        return Stop(intents, index, outcomes, owedCode ?? ExecutorCodes.ClaimFault, reviews);
                    }

                    choices[period] = choice = chosen;
                    if (chosen is { Side: null, Code: ExecutorCodes.PeriodNotAsked } && !IsAnswered(period.Item2) && !reviews.Exists(r => r.RuleKey == period.RuleKey && r.MemberKey == period.Item2))
                        reviews.Add(new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, period.RuleKey, period.Item2, Code: ExecutorCodes.PeriodNotAsked));
                }

                if (choice.Side != side)
                {
                    outcomes.Add(Outcome(intent, gate, IntentState.NotChosen, choice.Code) with { LookalikeEventId = choice.OpenId });
                    continue;
                }
            }

            if (handler is null)
            {
                if (intent is RaiseRenewalIntent)
                    answers[(intent.Rule.RuleKey, intent.MemberKey)] = new PeriodAnswer(null, SwitchedOff: true);
                outcomes.Add(Outcome(intent, gate, IntentState.HeldNoHandler, ExecutorCodes.HandlerNotAvailable));
                continue;
            }

            RenewalWriteProof? proof = null;
            IntentRun? held = null;
            if (RenewalTaskMember.PeriodOf(intent) is { } renewalPeriod)
            {
                var isTask = intent is not RaiseRenewalIntent;
                var periodKey = isTask ? PeriodOf(intent.MemberKey)! : intent.MemberKey;
                RenewalPass pass;
                (bool Applied, Guid? ClaimId) raised = default;
                try
                {
                    // A period IP says is settled gets no Task, whatever kind of plan it is. Its row says only whether it is cancelled.
                    pass = isTask && answers.GetValueOrDefault((intent.Rule.RuleKey, periodKey)) is { Standing: IpRenewalPeriodStanding.Settled }
                        ? new RenewalPass(null, new RenewalInputsNow(await SettledRowAsync(renewals, renewalPeriod, ct).ConfigureAwait(false), RenewalInputsAnswer.Equal))
                        : await renewals.PassAsync(intent.Rule.RuleKey, renewalPeriod, [], raises: !isTask, ct).ConfigureAwait(false);

                    // Task 405ap: what an earlier delivery raised from a plan that no renewal is raised from any more stays raised, without a call to W3. The rest of the period
                    // is finished on that plan, compared like any other.
                    if (!isTask && pass.Inputs == RenewalInputsAnswer.PlannerTooOld)
                        raised = await RaisedBeforeAsync(request, intent, pass.Row, ct).ConfigureAwait(false);
                    if (raised.Applied && !CarriesAlternatives(request.Plan, intent.Rule.RuleKey, periodKey))
                        pass = await renewals.PassAsync(intent.Rule.RuleKey, renewalPeriod, [], raises: false, ct).ConfigureAwait(false);
                }
                catch (RenewalGuardUnavailableException unavailable)
                {
                    if (Unread(index, intent, gate, periodKey, unavailable.Code) is { } stopped)
                        return stopped;
                    continue;
                }

                if (isTask && NoTaskCodeOf(request, intent, pass.Row) is { } noTask)
                {
                    outcomes.Add(Outcome(intent, gate, IntentState.NotChosen, noTask));
                    continue;
                }

                if (ReviewOf(pass, intent.Rule.RuleKey, periodKey) is { } review && reviews?.Exists(r => r.RuleKey == review.RuleKey && r.MemberKey == review.MemberKey && r.Code == review.Code) != true)
                    (reviews ??= []).Add(review);

                if (pass.Now.ActionCode is { } notOfTheRight)
                {
                    held = ActionNotAboutTheRight(request, intent, gate, notOfTheRight, reviews ??= []);
                }
                else if (pass.Proof is null)
                {
                    // The row answers where it says that a person must look; else the comparison of the inputs does.
                    var why = pass.Row is IpRenewalPeriodRowState.UnknownOutcome or IpRenewalPeriodRowState.Cancelled
                        ? ExecutorCodes.PeriodOutcomeUnknown : CodeOf(pass.Inputs);
                    outcomes.Add(raised.Applied && why == ExecutorCodes.RenewalPlannerTooOld
                        ? Outcome(intent, gate, IntentState.AlreadyApplied, null, raised.ClaimId) // Task 405ap: its two alternatives need IP's answer at this delivery, so it gets neither side.
                        : Outcome(intent, gate, IntentState.NotChosen, why));
                    (blockedPeriods ??= []).Add((intent.Rule.RuleKey, periodKey + "/", why, IntentState.NotChosen));
                    continue;
                }

                if (raised.Applied && held is null)
                {
                    outcomes.Add(Outcome(intent, gate, IntentState.AlreadyApplied, null, raised.ClaimId));
                    continue;
                }

                proof = pass.Proof;

                // Task 405n: the period's Task may still be held for a person. Asked now, under the lease that pass took.
                if (held is null && intent is CreateTaskIntent { ClosedOutcome: null } planned)
                    held = await HeldItemAsync(request, route, planned, gate, renewals, renewalPeriod, pass.Now,
                        choices.GetValueOrDefault((planned.Rule.RuleKey, periodKey)), reviews ??= [], ct).ConfigureAwait(false);
            }

            // Task 405ap: a check pass makes no Task of a period that IP confirmed as abandoned: beside an open Task of the plan's own, only what is there stays.
            var makesNone = request.CheckPeriod is not null && intent is CreateTaskIntent { ClosedOutcome: null }
                            && choices.GetValueOrDefault((intent.Rule.RuleKey, PeriodOf(intent.MemberKey) ?? string.Empty)) is { Code: ExecutorCodes.PeriodOpenSideKept };
            var decidedOn = intent is CreateTaskIntent { ClosedOutcome: not null } ? answers.GetValueOrDefault((intent.Rule.RuleKey, PeriodOf(intent.MemberKey)!))?.DecidedOn : null;
            var run = held ?? await RunIntentAsync(request, route, intent, gate, handler, proof, decidedOn, makesNone, leftOut.TaskIds, reviews ??= [], ct).ConfigureAwait(false);
            if (decidedOn is not null && choices.GetValueOrDefault((intent.Rule.RuleKey, PeriodOf(intent.MemberKey)!))?.Completed is { } completed)
                run = await ShowCompletedAsync(request, (CreateTaskIntent)intent, gate, run, completed, reviews ??= [], ct).ConfigureAwait(false);
            var (failed, outcome, standing, owed) = run;
            outcomes.Add(outcome);
            if (run.ChosenAgain is { } again)
                choices[(intent.Rule.RuleKey, PeriodOf(intent.MemberKey)!)] = again;
            if (intent is RaiseRenewalIntent)
            {
                answers[(intent.Rule.RuleKey, intent.MemberKey)] = new PeriodAnswer(standing, SwitchedOff: false, run.DecidedOn);
                if (NotAnswered(request, outcome, standing) is { } unanswered
                    && !IsAnswered(intent.MemberKey) // another rule of the slot got the period's answer
                    && reviews?.Exists(r => r.RuleKey == intent.Rule.RuleKey && r.MemberKey == intent.MemberKey && r.Code == unanswered) != true)
                {
                    (reviews ??= []).Add(new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, intent.Rule.RuleKey, intent.MemberKey, Code: unanswered));
                }
            }

            if (proof is not null && owed is not null)
                (blockedPeriods ??= []).Add((intent.Rule.RuleKey, (intent is RaiseRenewalIntent ? intent.MemberKey : PeriodOf(intent.MemberKey)) + "/", owed, IntentState.NotReached));
            else if (intent is RaiseRenewalIntent && outcome.State == nameof(IntentState.Refused))
                (blockedPeriods ??= []).Add((intent.Rule.RuleKey, intent.MemberKey + "/", outcome.Code ?? ExecutorCodes.ClaimRefused, IntentState.Refused));
            owedCode ??= owed;
            if (failed)
                return Stop(intents, index, outcomes, owed ?? owedCode ?? outcome.Code ?? ExecutorCodes.HandlerFault, reviews, theRest: owed);
        }

        owedCode ??= checkUnread;
        if (request.CheckPeriod is not null && checkRefusal is null && owedCode is null)
            owedCode = await ShowItemsNotNeededAsync(request, renewals, choices, outcomes, reviews ??= [], ct).ConfigureAwait(false);
        if (checkRefusal is null && owedCode is null)
        {
            owedCode = await TellOpenTasksAsync(request, route, renewals, choices, raise =>
                answers.GetValueOrDefault((raise.Rule.RuleKey, raise.MemberKey)) is { Standing: IpRenewalPeriodStanding.Settled or IpRenewalPeriodStanding.StandingAbandoned }
                || choices.GetValueOrDefault((raise.Rule.RuleKey, raise.MemberKey)) is { Side: null, Code: ExecutorCodes.PeriodNotAsked }
                || blockedPeriods?.Exists(p => p.RuleKey == raise.Rule.RuleKey && p.Prefix == raise.MemberKey + "/") == true, reviews ??= [], ct).ConfigureAwait(false);
        }

        if (request.CheckPeriod is not null && owedCode is null && reviews is not { Count: > 0 })
        {
            // Task 405ap: nothing else shows the period. IP confirmed the abandonment and a Task of the plan's own open side is open: a closed item with such a key is shown, because it keeps its key.
            foreach (var item in choices.Values.SelectMany(c => c.ClosedItems ?? []))
                AddOnce(reviews ??= [], Shown(item, ExecutorCodes.HeldItemKeepsKey));

            // Or the open side was chosen although the row stands abandoned, and the period has no open work now, because its Tasks were closed: the period is shown.
            foreach (var ((ruleKey, period), chosen) in choices.Where(c => c.Value.StandsAbandoned))
            {
                if (!await HasOpenWorkAsync(request, ruleKey, period, ct).ConfigureAwait(false))
                    (reviews ??= []).Add(new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, ruleKey, period, Code: chosen.Code));
            }

            // Or the row stands abandoned, and the plan of today does not hold the period's two alternatives: a person is told, once for the rule's period.
            foreach (var kept in intents.Where(i => outcomes.Exists(o => o.IntentId == i.IntentId && o.Code == ExecutorCodes.PeriodStandingAbandoned)).Select(i => (i.Rule.RuleKey, Period: PeriodOf(i.MemberKey)!))
                         .Distinct().Where(p => !CarriesAlternatives(request.Plan, p.RuleKey, p.Period)))
                (reviews ??= []).Add(new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, kept.RuleKey, kept.Period, Code: ExecutorCodes.PeriodAbandonmentKept));
        }

        if (reviews is { Count: 0 })
            reviews = null;
        if (owedCode is not null)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: {Count} intents executed and at least one is still owed ({Code}); the execution fails.",
                request.RunId, intents.Count, owedCode);
            return new PlanExecutionResult(PlanExecutionState.Failed, owedCode, outcomes, reviews);
        }

        _logger.LogInformation("[RULES-EXEC] run {RunId}: {Count} intents executed.", request.RunId, intents.Count);
        return new PlanExecutionResult(PlanExecutionState.Executed, null, outcomes, reviews);
    }

    /// <summary>What IP said about a period at this delivery: its standing (null: no answer) and, for one that stands abandoned, the moment of that decision (task 405ap; never logged), or that
    /// nobody asked because the handler is off.</summary>
    private sealed record PeriodAnswer(IpRenewalPeriodStanding? Standing, bool SwitchedOff, DateTime? DecidedOn = null);

    /// <summary>The side of a period this delivery creates (null: neither) and the code that says why.</summary>
    /// <param name="Side">The side.</param>
    /// <param name="Code">Why.</param>
    /// <param name="Open">Task 405ap: the rows that are why neither side is made: the period's open work under any key, a row with the plan's own key that is not verified among it, and
    /// the held items with the plan's own key, also closed ones.</param>
    private sealed record PeriodChoice(PlanAlternative? Side, string Code, IReadOnlyList<PeriodOpenRow>? Open = null)
    {
        /// <summary>The first of those rows that gives <see cref="Code"/>.</summary>
        public Guid? OpenId => Open?.First(r => r.IntentCode == Code).Id;

        /// <summary>Task 405ap: beside a Task that keeps the open side, the held items with a key of the plan's own open side that a person closed without confirming them; null when there is none,
        /// and when the period has its do-not-pay record.</summary>
        public IReadOnlyList<VerifiedEngineRow>? ClosedItems { get; init; }

        /// <summary>Task 405ap: for the do-not-pay record of a check pass, the completed Tasks of the plan's own open side (<see cref="ExecutorCodes.PeriodTaskCompleted"/>).</summary>
        public IReadOnlyList<VerifiedEngineRow>? Completed { get; init; }

        /// <summary>Task 405ap: in a check pass, the open side of a period whose own trusted row stands abandoned: IP reads it as open, or was not asked.</summary>
        public bool StandsAbandoned { get; init; }
    }

    /// <summary>
    /// How one intent ended: whether the run must stop (a fault), its outcome, for a RaiseRenewal intent IP's answer about its period, and the
    /// code when the intent is still owed (<see cref="OutcomeApplyResult.StillOwed"/>, or a claim whose row is gone on the final delivery: the
    /// loop goes on, then the execution fails). Both, stopped and owed: every later intent of the plan is owed with that code too
    /// (<see cref="ActionNotAboutTheRight"/>), and it is the code of the execution, whatever was owed before.
    /// </summary>
    private readonly record struct IntentRun(bool Failed, IntentOutcome Outcome, IpRenewalPeriodStanding? Standing, string? OwedCode)
    {
        /// <summary>Task 405ap: the period's side as it was chosen again just before its do-not-pay record's create, when that is not the record any more.</summary>
        public PeriodChoice? ChosenAgain { get; init; }

        /// <summary>Task 405ap: for a RaiseRenewal intent, the moment of the decision IP answered with (<see cref="OutcomeApplyResult.DecidedOn"/>).</summary>
        public DateTime? DecidedOn { get; init; }

        public static implicit operator IntentRun((bool Failed, IntentOutcome Outcome) run) => new(run.Failed, run.Outcome, null, null);
    }

    /// <summary>
    /// The side an intent is on, or null when it is no alternative. A Task planned closed is the record side whatever its mark says, so a plan
    /// that lost the mark cannot slip past <see cref="AlternativeMissing"/>.
    /// </summary>
    internal static PlanAlternative? SideOf(PlanIntent intent) => intent is not CreateTaskIntent task
        ? null
        : task.ClosedOutcome is not null ? PlanAlternative.DoNotPayRecord : task.Alternative;

    /// <summary>The period a cycle Task's member key names (<c>period:3</c> of <c>period:3/due</c>), its RaiseRenewal intent's own member key; null when it names none.</summary>
    internal static string? PeriodOf(string memberKey) => memberKey.LastIndexOf('/') is var slash and > 0 ? memberKey[..slash] : null;

    /// <summary>Whether two member keys are Tasks of one renewal period (task 405c; recalculation asks it too).</summary>
    internal static bool SamePeriod(string a, string b) => PeriodOf(a) is { } period && string.Equals(period, PeriodOf(b), StringComparison.Ordinal);

    /// <summary>The first intent that is one side of a period whose other side the plan does not hold, or null.</summary>
    private static int? AlternativeMissing(IReadOnlyList<PlanIntent> intents)
    {
        for (var index = 0; index < intents.Count; index++)
        {
            var intent = intents[index];
            if (SideOf(intent) is { } side
                && !intents.Any(other => SideOf(other) is { } otherSide && otherSide != side
                                         && string.Equals(other.Rule.RuleKey, intent.Rule.RuleKey, StringComparison.Ordinal)
                                         && SamePeriod(other.MemberKey, intent.MemberKey)))
            {
                return index;
            }
        }

        return null;
    }

    /// <summary>The code of an answer about the plan's inputs that is not "equal".</summary>
    internal static string CodeOf(RenewalInputsAnswer inputs) => inputs switch
    {
        RenewalInputsAnswer.NotComparable => ExecutorCodes.RenewalInputsNotComparable,
        RenewalInputsAnswer.NotComputable => ExecutorCodes.RenewalInputsUnavailable,
        RenewalInputsAnswer.FactNotCounted => ExecutorCodes.RenewalFactNotCounted,
        RenewalInputsAnswer.NeighbourUnknown or RenewalInputsAnswer.CancelledBefore => ExecutorCodes.NeighbourOutcomeUnknown,
        RenewalInputsAnswer.PlannerTooOld => ExecutorCodes.RenewalPlannerTooOld,
        _ => ExecutorCodes.RenewalSuperseded,
    };

    /// <summary>
    /// What a person is shown of one pass, with the rule, the fact's name and the ids of the rows where there are any: every answer but "equal" for a write that goes
    /// on without the comparison (the renewal switch is off), and the answers whose rule, fact or rows a person must know. Null: nothing beyond the intent's code.
    /// </summary>
    private static RunDiagnostic? ReviewOf(RenewalPass pass, string ruleKey, string period)
    {
        var (_, inputs, fact, rows, _) = pass.Now;
        if (inputs == RenewalInputsAnswer.Equal
            || (pass.Proof is null && inputs is not (RenewalInputsAnswer.FactNotCounted or RenewalInputsAnswer.NeighbourUnknown or RenewalInputsAnswer.CancelledBefore or RenewalInputsAnswer.PlannerTooOld)))
            return null;
        return new RunDiagnostic(pass.Proof is null ? RunDiagnostics.RenewalPeriodReviewKind : RunDiagnostics.RenewalInputsReviewKind, RunDiagnosticSeverity.Review,
            fact?.RuleKey ?? ruleKey, period, fact is null ? null : [fact.Fact], Code: CodeOf(inputs), RowIds: rows);
    }

    /// <summary>
    /// Whether the period of <paramref name="raise"/> was raised before from this plan (task 405ap), with the id of its claim: the run stored that it applied the intent, or the period has its
    /// row (<paramref name="row"/>) and the run's Action has the claim, verified, applied by the engine and for this right. The claim alone never says so, nor does a stored
    /// "already applied", which an earlier version may have said from the claim.
    /// </summary>
    /// <exception cref="RenewalGuardUnavailableException">The claim could not be read.</exception>
    private async Task<(bool Applied, Guid? ClaimId)> RaisedBeforeAsync(PlanExecutionRequest request, PlanIntent raise, IpRenewalPeriodRowState row, CancellationToken ct)
    {
        if (request.EarlierIntents?.FirstOrDefault(i => string.Equals(i.IntentId, raise.IntentId, StringComparison.Ordinal)) is { State: nameof(IntentState.Applied) } stored)
            return (true, stored.EventId);
        if (row is not (IpRenewalPeriodRowState.Open or IpRenewalPeriodRowState.StandingAbandoned or IpRenewalPeriodRowState.Finished))
            return (false, null);

        EngineClaimHolder? holder;
        try
        {
            holder = await _creator.FindClaimAsync(raise.IntentId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: the claim of intent {IntentId} could not be read ({ExceptionType}); nothing written.",
                request.RunId, raise.IntentId, ex.GetType().Name);
            throw new RenewalGuardUnavailableException(ExecutorCodes.ClaimFault);
        }

        return holder is { Verified: true, ConfirmationState: (int)EngineConfirmationState.AutoCreated, RightId: { } claimed } && claimed == request.RightId
            ? (true, holder.EventId)
            : (false, null);
    }

    /// <summary>
    /// THE one place that says whether what the period's own row holds (<paramref name="row"/>) keeps a Task of the period from being created, and with which
    /// code; null: it does not (uac-r2 2026-12-22). Only a trusted row says "finished"; an untrusted one, or an outcome this build does not know, is neither
    /// finished nor open. A standing abandonment counts as finished for an ordinary plan. For a plan that carries the period's two alternatives it does not:
    /// <see cref="ChooseSideAsync"/> has then chosen the side from IP's answer at this delivery, the record only when IP confirmed the abandonment and W5's
    /// record of it, and the open Tasks when it did not (the instruction was withdrawn, the scope is Monitor only, or there is no intact Decision Record).
    /// </summary>
    private static string? NoTaskCodeOf(PlanExecutionRequest request, PlanIntent task, IpRenewalPeriodRowState row) => row switch
    {
        IpRenewalPeriodRowState.StandingAbandoned when CarriesAlternatives(request.Plan, task.Rule.RuleKey, PeriodOf(task.MemberKey)!) => null,
        _ => CodeOf(row),
    };

    /// <summary>
    /// The code of a period whose own row does not say it is still open (<paramref name="row"/>): finished, abandoned, or not to be told; null when it has no row
    /// or an open one. A recalculation's rollback restores no date of such a period (task 405n, slice 2b).
    /// </summary>
    internal static string? CodeOf(IpRenewalPeriodRowState row) => row switch
    {
        IpRenewalPeriodRowState.NoRow or IpRenewalPeriodRowState.Open => null,
        IpRenewalPeriodRowState.StandingAbandoned => ExecutorCodes.PeriodStandingAbandoned,
        IpRenewalPeriodRowState.Untrusted => ExecutorCodes.PeriodRowUntrusted,
        IpRenewalPeriodRowState.UnknownOutcome or IpRenewalPeriodRowState.Cancelled => ExecutorCodes.PeriodOutcomeUnknown,
        _ => ExecutorCodes.PeriodSettled,
    };

    /// <summary>
    /// Whether the plan holds the two alternatives of a rule's <paramref name="period"/> (one side alone is refused before anything runs). The confirmation of a
    /// held item asks it of the item's own plan (<see cref="HeldRenewalItem"/>).
    /// </summary>
    internal static bool CarriesAlternatives(OutcomePlan plan, string ruleKey, string period) => plan.Intents.Any(i =>
        SideOf(i) is not null && string.Equals(i.Rule.RuleKey, ruleKey, StringComparison.Ordinal) && string.Equals(PeriodOf(i.MemberKey), period, StringComparison.Ordinal));

    /// <summary>
    /// The side of a period this delivery creates (uac-r2's table; see the class remarks). Null when a claim of the open side could not be read:
    /// the run is retried and neither side is created. The open side is looked up only when IP confirmed the abandonment, the one answer it can
    /// overrule. A verified Task of the plan's own open side decides, in any state; one that was made for another right than the run's does not (task 405ag): an intent id
    /// names the Action, not the right, and another right's open Task says nothing about this right's period. Without one, the period's open work under any key does, and so do held items
    /// with the plan's own key, open or closed (task 405ap; <see cref="FindForRecordAsync"/>): neither side is made, and each of these rows is added to <paramref name="reviews"/>. When the
    /// period has its do-not-pay record already, only an open Task of the plan's own open side goes before it (<see cref="InsteadOfTheRecord"/>). The same is asked again just before the
    /// record's create (<see cref="BeforePeriodTaskAsync"/>). In a check pass a Task of the plan's own open side decides only while it is open work, and without IP's standing a
    /// period whose own trusted row stands abandoned gets neither side (uac-r2, 2026-12-29).
    /// </summary>
    /// <exception cref="RenewalGuardUnavailableException">The period's open work, its row or the right's reinstatements could not be read.</exception>
    private async Task<PeriodChoice?> ChooseSideAsync(
        PlanExecutionRequest request, RenewalRightGuard.Session renewals, (string RuleKey, string Period) period, PeriodAnswer? answer, List<RunDiagnostic> reviews, CancellationToken ct)
    {
        PeriodChoice choice;
        // Task 405ap: asked in a check pass, when IP does not settle or confirm the period: whether its own trusted row stands abandoned all the same.
        var standsAbandoned = request.CheckPeriod is not null && answer?.Standing is (null or IpRenewalPeriodStanding.Open) && RenewalTaskMember.AnyPeriodOf(period.Period) is { } own
                              && await renewals.ReadPeriodRowAsync(own, ct).ConfigureAwait(false) == IpRenewalPeriodRowState.StandingAbandoned;
        if (standsAbandoned && answer is { SwitchedOff: false, Standing: null })
        {
            // uac-r2, 2026-12-29: IP gave no standing: neither side, and the next check pass asks again.
            choice = new PeriodChoice(null, ExecutorCodes.PeriodNotAsked);
        }
        else if (answer is { SwitchedOff: true })
        {
            choice = new PeriodChoice(PlanAlternative.OpenTasks, ExecutorCodes.PeriodHeldBySwitch) { StandsAbandoned = standsAbandoned };
        }
        else if (answer is { Standing: IpRenewalPeriodStanding.Settled })
        {
            var cancelled = RenewalTaskMember.AnyPeriodOf(period.Period) is { } number
                && await SettledRowAsync(renewals, number, ct).ConfigureAwait(false) == IpRenewalPeriodRowState.Cancelled;
            choice = new PeriodChoice(null, cancelled ? ExecutorCodes.PeriodOutcomeUnknown : ExecutorCodes.PeriodSettled);
        }
        else if (answer is { Standing: IpRenewalPeriodStanding.StandingAbandoned })
        {
            if (answer.DecidedOn is not { Kind: DateTimeKind.Utc } decidedOn)
            {
                _logger.LogWarning("[RULES-EXEC] run {RunId}: {MemberKey} stands abandoned and its answer has no moment of the decision ({Code}); neither side is created.",
                    request.RunId, period.Period, ExecutorCodes.PeriodDecisionMomentMissing);
                throw new RenewalGuardUnavailableException(ExecutorCodes.PeriodDecisionMomentMissing);
            }

            bool openExists;
            try
            {
                openExists = await OwnOpenTaskExistsAsync(request, period.RuleKey, period.Period, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("[RULES-EXEC] run {RunId}: the open Tasks of {MemberKey} could not be read ({ExceptionType}); neither side is created.",
                    request.RunId, period.Period, ex.GetType().Name);
                return null;
            }

            PeriodTaskLookup found;
            try
            {
                var record = (CreateTaskIntent)request.Plan.Intents.First(i => SideOf(i) == PlanAlternative.DoNotPayRecord && IsOfPeriod(i, period.RuleKey, period.Period));
                found = await FindForRecordAsync(request, record, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("[RULES-EXEC] run {RunId}: the open work of {MemberKey} could not be read ({ExceptionType}); neither side is created.",
                    request.RunId, period.Period, ex.GetType().Name);
                throw new RenewalGuardUnavailableException(ExecutorCodes.PeriodTasksUnread);
            }

            ShowOtherRecords(found, decidedOn, reviews);
            if (InsteadOfTheRecord(request, found, openExists) is { } instead)
            {
                choice = instead with { ClosedItems = instead.Side is null || found.RecordId is not null ? null : found.Open?.Where(r => r.IsClosed).Select(r => r.Own!).ToList() };
                ShowOpenWork(request, period, choice.Open, hasRecord: false, reviews);
            }
            else
            {
                choice = new PeriodChoice(PlanAlternative.DoNotPayRecord, ExecutorCodes.PeriodAbandoned) { Completed = request.CheckPeriod is null ? null : found.OwnCompleted };
                ShowOpenWork(request, period, found.Open, hasRecord: true, reviews); // Without the record, open work would have been chosen instead.
            }
        }
        else
        {
            choice = new PeriodChoice(PlanAlternative.OpenTasks, ExecutorCodes.PeriodNotConfirmed) { StandsAbandoned = standsAbandoned };
        }

        _logger.Log(answer is { SwitchedOff: false, Standing: IpRenewalPeriodStanding.StandingAbandoned } ? LogLevel.Information : LogLevel.Warning,
            RulesExecutionEvents.RenewalPeriodAlternative,
            "[RULES-EXEC] run {RunId}: right {RightId}, rule {RuleKey}, {MemberKey}: side {Side} ({Code}).",
            request.RunId, request.RightId, period.RuleKey, period.Period, choice.Side?.ToString() ?? "None", choice.Code);
        return choice;
    }

    /// <summary>
    /// Whether a Task of the plan's own open side of the period exists, in any state: a verified claim that was made for the run's right. One that waits for a person, or that a person closed
    /// without confirming it, is left to <see cref="FindForRecordAsync"/>, which says whether it is a Task. A check pass is told by that look-up alone, because there the Task's state counts: false.
    /// </summary>
    private async Task<bool> OwnOpenTaskExistsAsync(PlanExecutionRequest request, string ruleKey, string period, CancellationToken ct)
    {
        if (request.CheckPeriod is not null)
            return false;
        var exists = false;
        foreach (var open in request.Plan.Intents.Where(i => SideOf(i) == PlanAlternative.OpenTasks && IsOfPeriod(i, ruleKey, period)))
            exists |= await _creator.FindClaimAsync(open.IntentId, ct).ConfigureAwait(false) is { Verified: true, RightId: { } claimed, ConfirmationState: not (int)EngineConfirmationState.Pending }
                      && claimed == request.RightId;
        return exists;
    }

    private static bool IsOfPeriod(PlanIntent intent, string ruleKey, string period) =>
        string.Equals(intent.Rule.RuleKey, ruleKey, StringComparison.Ordinal) && string.Equals(PeriodOf(intent.MemberKey), period, StringComparison.Ordinal);

    /// <summary>
    /// <see cref="RenewalPeriodTaskGuard.FindAsync"/> for a do-not-pay record, with the open work that counts (task 405ap; uac-r2, 2026-12-28). A row whose rule is in another slot of
    /// the content in force does not. One whose rule is in no slot of it does, whatever its part and Task type: whose it is cannot be told. The content is read only when there is a row
    /// whose rule is not known to be one of the slot's. A read that faults is thrown.
    /// </summary>
    private async Task<PeriodTaskLookup> FindForRecordAsync(PlanExecutionRequest request, CreateTaskIntent record, CancellationToken ct)
    {
        var found = await _periodTasks.FindAsync(request, record, null, ct).ConfigureAwait(false);
        if (KeepsTheOpenSide(request, found) || found.Open is not { } open || open.All(r => r.OfTheSlot))
            return found;

        var slots = await _renewals.ReadRuleSlotsAsync(ct).ConfigureAwait(false);
        var ours = slots[record.Rule.RuleKey].Concat(request.RenewalInputs?.Periods.Where(p => string.Equals(p.RuleKey, record.Rule.RuleKey, StringComparison.Ordinal)).Select(p => p.Slot) ?? [])
            .ToHashSet(StringComparer.Ordinal);
        var counted = open.Where(r => r.OfTheSlot || ours.Count == 0 || !slots[r.Own!.RuleKey!].Any() || slots[r.Own.RuleKey!].Any(ours.Contains)).ToList();
        return found with { Open = counted.Count == 0 ? null : counted };
    }

    /// <summary>Whether the period has open work now: a Task, or an item that waits for a person (task 405ap). When it can't be read, it is answered as none, so that a person looks at the period.</summary>
    private async Task<bool> HasOpenWorkAsync(PlanExecutionRequest request, string ruleKey, string period, CancellationToken ct)
    {
        try
        {
            var record = (CreateTaskIntent)request.Plan.Intents.First(i => SideOf(i) == PlanAlternative.DoNotPayRecord && IsOfPeriod(i, ruleKey, period));
            var found = await FindForRecordAsync(request, record, ct).ConfigureAwait(false);
            return found.OwnTaskOpen || found.Open?.Any(r => !r.IsClosed) == true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: the open work of {MemberKey} could not be read ({ExceptionType}); the period is shown.", request.RunId, period, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// Whether a Task of the plan's own open side keeps the period's do-not-pay record from being made (task 405ap): an open one always does; a closed one when the period has no record, and not in a
    /// check pass (uac-r2, 2026-12-29).
    /// </summary>
    private static bool KeepsTheOpenSide(PlanExecutionRequest request, PeriodTaskLookup found) =>
        found.OwnTaskOpen || (found.OwnTask && found.RecordId is null && request.CheckPeriod is null);

    /// <summary>
    /// What is made instead of the period's do-not-pay record (task 405ap); null: the record is, or the period has it already and no Task of the plan's own open side is open. The open side, when
    /// the plan's own open side has a Task (<paramref name="ownTask"/>, or the look-up says so; <see cref="KeepsTheOpenSide"/>). Neither side, when it has none and the period has other open work, or a held item with the
    /// plan's own key. With rows of several codes that choice has the first of: an open Task or item, a row that is not verified, a Task of
    /// another type. Each row is shown with its own.
    /// </summary>
    private static PeriodChoice? InsteadOfTheRecord(PlanExecutionRequest request, PeriodTaskLookup found, bool ownTask) =>
        found is { RecordId: not null, OwnTaskOpen: false } ? null
        : ownTask || KeepsTheOpenSide(request, found) ? new PeriodChoice(PlanAlternative.OpenTasks, ExecutorCodes.PeriodOpenSideKept)
        : found.Open is not { } open ? null
        : new PeriodChoice(null, new[] { ExecutorCodes.PeriodOpenSideKept, ExecutorCodes.PeriodTaskUnproven, ExecutorCodes.PeriodTaskOtherType }.First(code => open.Any(r => r.IntentCode == code)), open);

    /// <summary>
    /// Shows the rows that are why neither side of a period is made, or the open ones beside its do-not-pay record (<paramref name="hasRecord"/>), each once in a run (task 405ap). Beside the
    /// record no code says that a row keeps it from being made: such a row is not needed any more. A Task whose own Action is about another right now, or about none, is shown with
    /// that code too, and an item with that code alone. An open item that a check pass reads after the plan is left to <see cref="ShowItemsNotNeededAsync"/>, which gives it one code.
    /// </summary>
    private static void ShowOpenWork(PlanExecutionRequest request, (string RuleKey, string Period) period, IReadOnlyList<PeriodOpenRow>? open, bool hasRecord, List<RunDiagnostic> reviews)
    {
        foreach (var row in (open ?? []).Where(r => !hasRecord || !r.IsClosed))
        {
            if (row.Own is not { } own)
            {
                AddOnce(reviews, new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, period.RuleKey, period.Period, Code: row.Code, RowIds: [row.Id]));
                continue;
            }

            if (row is { IsHeldItem: true, IsClosed: false } && request.CheckPeriod is { } check && check.CoversRule(own.RuleKey) && check.CoversMember(own.MemberKey))
                continue;
            var elsewhere = row.Action switch
            {
                SourceActionRight.NoRight => ExecutorCodes.ActionWithoutRight,
                SourceActionRight.AnotherRight => row.IsHeldItem ? ExecutorCodes.HeldItemActionMoved : ExecutorCodes.PeriodTaskActionMoved,
                _ => null,
            };
            if (elsewhere is not null)
                AddOnce(reviews, Shown(own, elsewhere));
            if (elsewhere is null || !row.IsHeldItem)
                AddOnce(reviews, Shown(own, hasRecord && row.Code is ExecutorCodes.HeldItemKeepsKey or ExecutorCodes.PeriodOpenSideKept ? RenewalItemCodes.NotNeeded : row.Code));
        }
    }

    /// <summary>
    /// The code of a do-not-pay record that the period has, beside a decision of <paramref name="decidedOn"/> (task 405ap); null: it is the record of that decision. The moments are compared,
    /// not their days, at the stored second.
    /// </summary>
    private static string? CodeOf(PeriodRecord record, DateTime decidedOn) =>
        record.DecidedOn is not { } of || of > ToSecond(decidedOn) ? ExecutorCodes.PeriodRecordUndated
        : of < ToSecond(decidedOn) ? ExecutorCodes.PeriodRecordEarlier
        : null;

    private static DateTime ToSecond(DateTime moment) => new(moment.Ticks - (moment.Ticks % TimeSpan.TicksPerSecond), moment.Kind);

    /// <summary>Shows each do-not-pay record of the period that is not known to be of the decision of <paramref name="decidedOn"/>, once in a run (task 405ap).</summary>
    private static void ShowOtherRecords(PeriodTaskLookup found, DateTime decidedOn, List<RunDiagnostic> reviews)
    {
        foreach (var record in found.Records ?? [])
        {
            if (CodeOf(record, decidedOn) is { } code)
                AddOnce(reviews, Shown(record.Own, code));
        }
    }

    /// <summary>
    /// Shows the completed Tasks of a period whose do-not-pay record this run has made, in this delivery or an earlier one (task 405ap). A record of another run says that they were shown before.
    /// The record's claim names its run; when it can't be read, the record is tried again, so that the Tasks are shown then.
    /// </summary>
    private async Task<IntentRun> ShowCompletedAsync(
        PlanExecutionRequest request, CreateTaskIntent record, ContentGate gate, IntentRun run, IReadOnlyList<VerifiedEngineRow> completed, List<RunDiagnostic> reviews, CancellationToken ct)
    {
        var ofThisRun = run.Outcome.State == nameof(IntentState.Applied);
        if (!ofThisRun && run.Outcome is { State: nameof(IntentState.AlreadyApplied), EventId: { } made })
        {
            try
            {
                ofThisRun = await _creator.FindClaimAsync(record.IntentId, ct).ConfigureAwait(false) is { Verified: true } holder && holder.EventId == made
                            && string.Equals(holder.RunId, request.RunId.ToString("D"), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("[RULES-EXEC] run {RunId}: the run of the record of intent {IntentId} could not be read ({ExceptionType}).", request.RunId, record.IntentId, ex.GetType().Name);
                return NotNow(request, record, gate, ExecutorCodes.ClaimFault);
            }
        }

        if (ofThisRun)
        {
            foreach (var task in completed)
                AddOnce(reviews, Shown(task, ExecutorCodes.PeriodTaskCompleted));
        }

        return run;
    }

    /// <summary>Adds a review item about one row, unless the run has one with its code and its row.</summary>
    private static void AddOnce(List<RunDiagnostic> reviews, RunDiagnostic shown)
    {
        if (!reviews.Exists(r => r.Code == shown.Code && r.RowIds?.Contains(shown.RowIds![0]) == true))
            reviews.Add(shown);
    }

    /// <summary>
    /// What a period that IP answered settled is: cancelled, when its own row says so, else finished. IP's answer does not tell the two apart, and only a
    /// cancelled one needs a person.
    /// </summary>
    /// <exception cref="RenewalGuardUnavailableException">The row, or the right's reinstatements, could not be read.</exception>
    private static async Task<IpRenewalPeriodRowState> SettledRowAsync(RenewalRightGuard.Session renewals, int period, CancellationToken ct) =>
        await renewals.ReadPeriodRowAsync(period, ct).ConfigureAwait(false) == IpRenewalPeriodRowState.Cancelled
            ? IpRenewalPeriodRowState.Cancelled
            : IpRenewalPeriodRowState.Finished;

    /// <summary>
    /// The code a check pass shows its period with when IP gave no standing for it (task 405ap): IP's own code when it refused the period, else <see cref="ExecutorCodes.PeriodNotAsked"/>.
    /// Null when there is a standing, when the raise of this run waits for a person or is tried again, and for every other run. A check pass was started because something about the period
    /// does not agree, so one that settles nothing is always shown.
    /// </summary>
    private static string? NotAnswered(PlanExecutionRequest request, IntentOutcome raised, IpRenewalPeriodStanding? standing) =>
        request.CheckPeriod is null || standing is not null ? null
        : raised.State == nameof(IntentState.Refused) ? raised.Code ?? ExecutorCodes.ClaimRefused
        : raised.State == nameof(IntentState.AlreadyApplied) ? ExecutorCodes.PeriodNotAsked
        : null;

    /// <summary>
    /// Whether <paramref name="raise"/>'s period carries alternatives, or is the one a check pass is for (task 405n, G3: the claim may stand without the period's
    /// row), and its claim, held by another run, is one this delivery may ask IP under
    /// again: applied by the engine (a held item's effect never happened), changed by nobody since (task 405a: such a claim is never resumed) and
    /// about this run's right (uac-r2 2026-12-22: an intent id names the Action, not the right, so the claim's own right is compared).
    /// </summary>
    private static bool AsksStandingAgain(PlanExecutionRequest request, PlanIntent raise, EngineClaimHolder? holder) =>
        raise is RaiseRenewalIntent
        && holder is { Resumable: true, ConfirmationState: (int)EngineConfirmationState.AutoCreated, RightId: { } claimed }
        && claimed == request.RightId
        && (request.CheckPeriod is not null || CarriesAlternatives(request.Plan, raise.Rule.RuleKey, raise.MemberKey));

    /// <summary>
    /// One intent: claim, then apply at its gate. Returns whether the run must stop (a fault), the intent's outcome and IP's answer about its period.
    /// <paramref name="proof"/> is the renewal guard's, for a part of a renewal period: used by the Task's create here, or by the raise. What a person has to look at is
    /// added to <paramref name="reviews"/>. <paramref name="decidedOn"/>: for a do-not-pay record, the moment of the decision it is of (task 405ap). <paramref name="makesNone"/>: the intent has
    /// the answer of the row that holds its claim, and without one nothing is made. <paramref name="leftOut"/>: the ids of the Tasks that a person left out (task 408b-2).
    /// </summary>
    private async Task<IntentRun> RunIntentAsync(
        PlanExecutionRequest request, EngineRunRoute route, PlanIntent intent, ContentGate gate, IOutcomeHandler handler, RenewalWriteProof? proof,
        DateTime? decidedOn, bool makesNone, IReadOnlySet<string> leftOut, List<RunDiagnostic> reviews, CancellationToken ct)
    {
        var mode = ModeOf(gate, handler);
        if (mode != OutcomeApplyMode.Apply && intent is CreateTaskIntent { ClosedOutcome: not null } record)
        {
            // Task 405ap: the period may have its record from a time when the gate did not hold it. Then nothing is refused, and nothing is listed as not made.
            if (await EndOfExistingRecordAsync(request, record, gate, decidedOn, reviews, ct).ConfigureAwait(false) is { } exists)
                return exists;

            // Task 405c: never an open row for a Task the plan creates closed (a held item is open work, and confirming it makes an open Task).
            _logger.LogWarning("[RULES-EXEC] run {RunId}: intent {IntentId} is planned closed, and its gate {Gate} holds it for a person ({Code}); nothing written.",
                request.RunId, intent.IntentId, gate, ExecutorCodes.ClosedRecordHeld);
            reviews.Add(new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, intent.Rule.RuleKey, PeriodOf(intent.MemberKey), Code: ExecutorCodes.ClosedRecordHeld));
            return (false, Outcome(intent, gate, IntentState.Refused, ExecutorCodes.ClosedRecordHeld));
        }

        var context = new OutcomeContext(request, intent, gate, route);

        // Task 408b-2: before the lease, the guard of a period and the claim. Nothing is read or written for it.
        if (leftOut.Contains(intent.IntentId))
            return (false, Outcome(intent, gate, IntentState.NotChosen, ExecutorCodes.TaskLeftOut));

        Guid? lookalike = null;
        if (intent is CreateTaskIntent renewalTask && RenewalTaskMember.PeriodOf(intent) is { } period)
        {
            // Task 405n, in this order just before the create: the Task the period already has, the lease, renewed by using the proof, then the period's row.
            var before = await BeforePeriodTaskAsync(request, renewalTask, period, held: null, proof, ct).ConfigureAwait(false);
            if (EndOf(request, renewalTask, gate, before, decidedOn, reviews) is { } ended)
                return ended;
            lookalike = before.Found.LookalikeId;
        }

        EngineEventCreateResult claim;
        EngineClaimHolder? holder = null;
        try
        {
            // Review F4-1 (ADR-041): a held gate's row is a confirmation or review item built here, never the handler's Task.
            var columns = mode is null ? HeldItemColumns(intent, gate) : handler.ClaimColumns(context);
            var create = ClaimOf(request, intent, gate, mode, columns, _settings, decidedOn);

            // Task 405ag: the Action's right, read again just before the write. A part of a renewal period has the answer of its own pass (the proof).
            if (proof is null && (await _renewals.ReadRunActionAsync(request, ct).ConfigureAwait(false)).Code is { } notOfTheRight)
            {
                return ActionNotAboutTheRight(request, intent, gate, notOfTheRight, reviews);
            }

            if (makesNone)
            {
                holder = await _creator.FindClaimAsync(intent.IntentId, ct).ConfigureAwait(false);
                if (holder is null)
                    return (false, Outcome(intent, gate, IntentState.NotChosen, ExecutorCodes.PeriodStandingAbandoned));
            }

            claim = holder is not null ? new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, holder.EventId)
                : await _creator.CreateAsync(route, create, request.CorrelationId, ct).ConfigureAwait(false);
            if (claim.Outcome == EngineEventCreateOutcome.ClaimHeld && holder is null)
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

            case EngineEventCreateOutcome.ClaimHeld when holder is null:
                // Task 405c: no row holds the claim any more (a person deleted it after the create's answer), so the intent is not done: retried
                // like any claim fault; on the final delivery still owed (the plan goes on, then the execution fails).
                _logger.LogWarning("[RULES-EXEC] run {RunId}: intent {IntentId}: its claim was held and its row is gone ({Code}); nothing applied.",
                    request.RunId, intent.IntentId, ExecutorCodes.ClaimFault);
                return new IntentRun(!request.FinalDelivery, Outcome(intent, gate, IntentState.Failed, ExecutorCodes.ClaimFault), null,
                    request.FinalDelivery ? ExecutorCodes.ClaimFault : null);

            case EngineEventCreateOutcome.ClaimHeld when holder is { Verified: false }:
                // Task 405a (uac-r2 pass 1): claim holders are verified like run rows. One that is not is refused, logged and counted.
                _logger.LogWarning(RulesExecutionEvents.ClaimHolderUnverified,
                    "[RULES-EXEC] run {RunId}: intent {IntentId}: claim holder {EventId} is not verified ({Code}); nothing applied.",
                    request.RunId, intent.IntentId, holder.EventId, ExecutorCodes.ClaimHolderUnverified);
                return (false, Outcome(intent, gate, IntentState.Refused, ExecutorCodes.ClaimHolderUnverified));

            case EngineEventCreateOutcome.ClaimHeld when holder!.RightId is { } claimed && claimed != request.RightId:
                // Task 405ag (uac-r2, 2026-12-25): the row was made for another right, so the run's right has nothing of this intent: never "already applied". No other
                // key is made. For every kind of intent; an open row and a closed one alike.
                _logger.LogWarning("[RULES-EXEC] run {RunId}: intent {IntentId}: claim holder {EventId} was made for another right ({Code}); nothing applied.",
                    request.RunId, intent.IntentId, holder.EventId, ExecutorCodes.ClaimOfAnotherRight);
                reviews.Add(new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, intent.Rule.RuleKey, intent.MemberKey,
                    Code: ExecutorCodes.ClaimOfAnotherRight, RowIds: [holder.EventId]));
                return (false, Outcome(intent, gate, IntentState.NotChosen, ExecutorCodes.ClaimOfAnotherRight, holder.EventId));

            case EngineEventCreateOutcome.ClaimHeld:
                var ours = holder!.RunId is { } runId && string.Equals(runId, request.RunId.ToString("D"), StringComparison.OrdinalIgnoreCase);

                // Task 405a (uac-r2 ruling on modifiedby): this run's holder, changed by a person since (an engine Task whose due date was
                // moved), is AlreadyApplied: never resumed, its id never reused, its content never read.
                if (ours && !holder.Resumable)
                    return (false, Outcome(intent, gate, IntentState.AlreadyApplied, null, holder.EventId));

                // Task 405c: another run raised this do-not-renew period, so this delivery has no answer of its own about it, and the record needs
                // one read now. Task 405n (G3): and a check pass, before any Task of its period. W3 is asked again through its one handler (idempotent on the
                // period), with this pass's own proof; the claim stays the other run's.
                if (!ours && mode == OutcomeApplyMode.Apply && AsksStandingAgain(request, intent, holder))
                {
                    var asked = await ApplyAsync(request, route, context with { ClaimEventId = holder.EventId }, handler, mode.Value, proof, ownsClaim: false, ct).ConfigureAwait(false);
                    return asked.Outcome.State == nameof(IntentState.Applied)
                        ? asked with { Outcome = Outcome(intent, gate, IntentState.AlreadyApplied, null, holder.EventId) }
                        : asked;
                }

                if (!ours || mode is null)
                    return (false, Outcome(intent, gate, ours ? HeldState(gate, mode) : IntentState.AlreadyApplied, null, holder.EventId));

                // Another delivery of THIS run holds the claim (every delivery of a run has the same run id): an earlier delivery that
                // stopped, or a concurrent duplicate. Apply again (handlers are idempotent on the intent id), but never compensate or
                // release: the claim and its effect are the other delivery's (review F1-1).
                return await ApplyAsync(request, route, context with { ClaimEventId = holder.EventId }, handler, mode.Value, proof, ownsClaim: false, ct).ConfigureAwait(false);

            default:
                var created = mode is null
                    ? (false, Outcome(intent, gate, HeldState(gate, mode), null, claim.EventId))
                    : await ApplyAsync(request, route, context with { ClaimEventId = claim.EventId }, handler, mode.Value, proof, ownsClaim: true, ct).ConfigureAwait(false);
                return lookalike is not null && !created.Failed && created.Outcome is { Code: null } made
                    ? created with { Outcome = made with { Code = ExecutorCodes.PeriodTaskLookalike, LookalikeEventId = lookalike } }
                    : created;
        }
    }

    /// <summary>
    /// How a do-not-pay record whose gate holds it ends when the period has one already, in any state (task 405ap): as it does under a gate that does not hold it, by the same two look-ups,
    /// <see cref="RenewalPeriodTaskGuard.FindAsync"/> for one under another key and the claim for one under its own. Null: the period has none. A row that is not verified, or that was made
    /// for another right, is none. When it cannot be read, the run is retried and nothing is said about the record.
    /// </summary>
    private async Task<IntentRun?> EndOfExistingRecordAsync(PlanExecutionRequest request, CreateTaskIntent record, ContentGate gate, DateTime? decidedOn, List<RunDiagnostic> reviews, CancellationToken ct)
    {
        PeriodTaskLookup found;
        EngineClaimHolder? holder;
        try
        {
            found = await _periodTasks.FindAsync(request, record, null, ct).ConfigureAwait(false);
            holder = await _creator.FindClaimAsync(record.IntentId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: it could not be read whether the period has the record of intent {IntentId} ({ExceptionType}); nothing written.",
                request.RunId, record.IntentId, ex.GetType().Name);
            return NotNow(request, record, gate, ExecutorCodes.PeriodTasksUnread);
        }

        if (EndOf(request, record, gate, (null, null, found with { UnprovenId = null, Open = null, OwnTask = false }, null), decidedOn, reviews) is { } ended)
            return ended;
        return holder is { Verified: true, RightId: { } claimed } && claimed == request.RightId
            ? (false, Outcome(record, gate, IntentState.AlreadyApplied, null, holder.EventId))
            : null;
    }

    /// <summary>
    /// How <paramref name="task"/> ends when <see cref="BeforePeriodTaskAsync"/> says that it is not written now; null: it is written. Every Task whose source Action is about
    /// another right now, or about none, is added to <paramref name="reviews"/>, once in a run (task 405ag). "No right any more" is said before the row is judged by its
    /// type, and before a row that is not verified. A do-not-pay record that is there already and is not known to be of the decision of <paramref name="decidedOn"/> is never "already applied": no
    /// second one is made, and the intent names it with the code it is shown with (task 405ap).
    /// </summary>
    private IntentRun? EndOf(
        PlanExecutionRequest request, CreateTaskIntent task, ContentGate gate, (string? Code, string? NotCreated, PeriodTaskLookup Found, PeriodChoice? ChosenAgain) before,
        DateTime? decidedOn, List<RunDiagnostic> reviews)
    {
        if (before.Code is { } code)
            return NotNow(request, task, gate, code);
        if (before.ChosenAgain is { } again)
        {
            ShowOpenWork(request, (task.Rule.RuleKey, PeriodOf(task.MemberKey)!), again.Open, hasRecord: false, reviews);
            return new IntentRun(false, Outcome(task, gate, IntentState.NotChosen, again.Code) with { LookalikeEventId = again.OpenId }, null, null) { ChosenAgain = again };
        }

        if (before.NotCreated is { } notCreated)
            return (false, Outcome(task, gate, IntentState.NotChosen, notCreated));
        if (before.Found.RecordBesideWork is not null)
            ShowOpenWork(request, (task.Rule.RuleKey, PeriodOf(task.MemberKey)!), before.Found.Open, hasRecord: true, reviews);
        var toShow = before.Found.ToShow ?? [];
        foreach (var row in toShow)
            ShowOnce(request, row.Own, row.Code, reviews);
        if (before.Found.ExistingId is null && toShow.FirstOrDefault(r => r.Code == ExecutorCodes.ActionWithoutRight) is { Own: { } withoutRight })
            return (false, Outcome(task, gate, IntentState.NotChosen, ExecutorCodes.ActionWithoutRight) with { LookalikeEventId = withoutRight.EventId });
        if (decidedOn is { } decided && before.Found.Records is { } records)
        {
            ShowOtherRecords(before.Found, decided, reviews);
            if (records.All(r => CodeOf(r, decided) is not null))
                return (false, Outcome(task, gate, IntentState.NotChosen, CodeOf(records[0], decided)) with { LookalikeEventId = records[0].Own.EventId });
        }

        if (before.Found.UnprovenId is { } unproven)
            return (false, Outcome(task, gate, IntentState.NotChosen, ExecutorCodes.PeriodTaskUnproven) with { LookalikeEventId = unproven });
        if (before.Found.OtherTypeId is { } otherType)
            return (false, Outcome(task, gate, IntentState.NotChosen, ExecutorCodes.PeriodTaskOtherType) with { LookalikeEventId = otherType });
        if (before.Found.ExistingId is { } existing)
            return (false, Outcome(task, gate, IntentState.AlreadyApplied, toShow.FirstOrDefault(r => r.Own.EventId == existing).Code ?? ExecutorCodes.PeriodTaskExists, existing));
        if (before.Found.RecordBesideWork is { } own) // The record with the plan's own key, answered as its claim would be.
            return (false, Outcome(task, gate, IntentState.AlreadyApplied, null, own));
        return null;
    }

    /// <summary>A Task that cannot be decided now: the run is retried, and on the final delivery the Task is still owed while the rest of the plan runs.</summary>
    private static IntentRun NotNow(PlanExecutionRequest request, PlanIntent intent, ContentGate gate, string code, Guid? eventId = null) =>
        new(!request.FinalDelivery, Outcome(intent, gate, IntentState.Failed, code, eventId), null, request.FinalDelivery ? code : null);

    /// <summary>
    /// Task 405n: what comes just before a renewal Task's create, or before its held item (<paramref name="held"/>) is planned again. The Task the period already has
    /// (<see cref="RenewalPeriodTaskGuard"/>), read again every time, then the proof, which renews the lease, then the period's own row, last. <c>Code</c>: one of them could
    /// not be said now, and nothing is created. <c>NotCreated</c>: the row says why this Task is not created (<see cref="NoTaskCodeOf"/>), or the item not updated
    /// (<see cref="EndedForHeldItem"/>). <c>ChosenAgain</c> (task 405ap): for a do-not-pay record, the period has open work now, so its side is another one than was chosen before; what
    /// <see cref="ChooseSideAsync"/> found is not relied on.
    /// </summary>
    private async Task<(string? Code, string? NotCreated, PeriodTaskLookup Found, PeriodChoice? ChosenAgain)> BeforePeriodTaskAsync(
        PlanExecutionRequest request, CreateTaskIntent task, int period, HeldUpdate? held, RenewalWriteProof? proof, CancellationToken ct)
    {
        PeriodTaskLookup found = default;
        PeriodChoice? again = null;
        try
        {
            if (task.ClosedOutcome is null)
            {
                found = await _periodTasks.FindAsync(request, task, held?.ItemId, ct).ConfigureAwait(false);
            }
            else
            {
                var ownTask = await OwnOpenTaskExistsAsync(request, task.Rule.RuleKey, PeriodOf(task.MemberKey)!, ct).ConfigureAwait(false);
                found = await FindForRecordAsync(request, task, ct).ConfigureAwait(false);
                again = InsteadOfTheRecord(request, found, ownTask);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: the period's Tasks could not be read before intent {IntentId} ({ExceptionType}); nothing created.",
                request.RunId, task.IntentId, ex.GetType().Name);
            return (ExecutorCodes.PeriodTasksUnread, null, default, null);
        }

        if (again is not null)
        {
            _logger.LogInformation("[RULES-EXEC] run {RunId}: intent {IntentId}: the period has open work just before the record's create ({Code}); nothing created.",
                request.RunId, task.IntentId, again.Code);
            return (null, null, default, again);
        }

        if (found.ExistingId is not null)
        {
            _logger.LogInformation("[RULES-EXEC] run {RunId}: intent {IntentId}: the period has this Task already, {EventId} ({Code}).",
                request.RunId, task.IntentId, found.ExistingId, ExecutorCodes.PeriodTaskExists);
            return (null, null, found, null);
        }

        if (found.UnprovenId is not null)
        {
            _logger.LogWarning(
                "[RULES-EXEC] run {RunId}: intent {IntentId}: Task {EventId} is of the same member and cannot be confirmed as the period's ({Code}); nothing created.",
                request.RunId, task.IntentId, found.UnprovenId, ExecutorCodes.PeriodTaskUnproven);
            return (null, null, found, null);
        }

        if (found.OtherTypeId is not null)
        {
            _logger.LogWarning(
                "[RULES-EXEC] run {RunId}: intent {IntentId}: Task {EventId} is the same rule's for the same member and has another Task type ({Code}); nothing created.",
                request.RunId, task.IntentId, found.OtherTypeId, ExecutorCodes.PeriodTaskOtherType);
            return (null, null, found, null);
        }

        if (found.RecordBesideWork is not null)
        {
            _logger.LogInformation("[RULES-EXEC] run {RunId}: intent {IntentId}: the period has this record already, {EventId}, beside other work.",
                request.RunId, task.IntentId, found.RecordBesideWork);
            return (null, null, found, null);
        }

        try
        {
            _ = await (proof ?? throw new InvalidOperationException("A renewal Task is created only with the guard's proof."))
                .SpendAsync(request.RightId, request.RunId, task.Rule.RuleKey, period, ct).ConfigureAwait(false);
            var row = await proof.ReadPeriodRowAsync(ct).ConfigureAwait(false);
            if ((held is { } item ? EndedForHeldItem(request, task.Rule.RuleKey, PeriodOf(task.MemberKey)!, item.Choice, row) : NoTaskCodeOf(request, task, row)) is { } noTask)
            {
                _logger.LogInformation("[RULES-EXEC] run {RunId}: intent {IntentId}: the period's row keeps this Task from being created ({Code}).",
                    request.RunId, task.IntentId, noTask);
                return (null, noTask, default, null);
            }
        }
        catch (RenewalGuardUnavailableException unavailable)
        {
            return (unavailable.Code, null, default, null);
        }

        if (found.LookalikeId is not null)
        {
            _logger.LogWarning(RulesExecutionEvents.PeriodTaskLookalike,
                "[RULES-EXEC] run {RunId}: intent {IntentId}: row {EventId} names the same member and is not the engine's own Task for it ({Code}); the Task is created.",
                request.RunId, task.IntentId, found.LookalikeId, ExecutorCodes.PeriodTaskLookalike);
        }

        return (null, null, found, null);
    }

    /// <summary>
    /// Applies the intent. Only a delivery that created the claim (<paramref name="ownsClaim"/>) compensates and releases it; a resuming delivery
    /// reports a fault or refusal and leaves the claim and any effect as they are (the retry, or the delivery that owns it, finishes it).
    /// </summary>
    private async Task<IntentRun> ApplyAsync(
        PlanExecutionRequest request, EngineRunRoute route, OutcomeContext context, IOutcomeHandler handler, OutcomeApplyMode mode, RenewalWriteProof? proof,
        bool ownsClaim, CancellationToken ct)
    {
        var applied = mode == OutcomeApplyMode.Draft ? IntentState.Drafted : IntentState.Applied;
        try
        {
            // Task 405n: a renewal is raised only with the guard's proof; the handler's ApplyAsync faults for it.
            var result = handler is IRenewalOutcomeHandler raise && proof is not null
                ? await raise.RaiseAsync(context, proof, ct).ConfigureAwait(false)
                : await handler.ApplyAsync(context, mode, ct).ConfigureAwait(false);
            if (result.Applied)
                return new IntentRun(false, Outcome(context.Intent, context.Gate, applied, null, context.ClaimEventId), result.PeriodStanding, null) { DecidedOn = result.DecidedOn };

            var code = result.Code ?? ExecutorCodes.ClaimRefused;
            if (result.FailsRun)
            {
                // Task 405c: still owed after the final delivery. Released like a fault, so a re-drive claims it again, but the loop goes on, also
                // when the claim could not be released: the re-drive finds it held by this run and applies it.
                var released = ownsClaim && await CompensateAsync(request, route, context, handler, ct).ConfigureAwait(false);
                return new IntentRun(false, Outcome(context.Intent, context.Gate, IntentState.Failed,
                    ownsClaim && !released ? ExecutorCodes.CompensationFault : code, released ? null : context.ClaimEventId), null, code);
            }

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
            var fault = ex is RenewalGuardUnavailableException unavailable ? unavailable.Code : ExecutorCodes.HandlerFault;

            // Task 405n: the guard could not confirm the lease on the final delivery: the period is still owed, and the rest of the plan runs.
            var owed = ex is RenewalGuardUnavailableException && request.FinalDelivery ? fault : null;
            if (!ownsClaim)
                return new IntentRun(owed is null, Outcome(context.Intent, context.Gate, IntentState.Failed, fault, context.ClaimEventId), null, owed);

            var compensated = await CompensateAsync(request, route, context, handler, ct).ConfigureAwait(false);
            return new IntentRun(owed is null, compensated
                ? Outcome(context.Intent, context.Gate, IntentState.Failed, fault)
                : Outcome(context.Intent, context.Gate, IntentState.Failed, ExecutorCodes.CompensationFault, context.ClaimEventId), null, owed);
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
    /// customer override silently (the 409b confirmation path must pass the run's settings). Task 405ap: an open Task of a renewal period whose instruction was not
    /// applied, because it is a parent's or a family's from a later period, says so (<see cref="NotAppliedTextOf"/>), and a period's do-not-pay record says what was decided
    /// (<see cref="DecidedTextOf"/>).
    /// </summary>
    /// <param name="request">The run.</param>
    /// <param name="intent">The intent.</param>
    /// <param name="gate">Its gate.</param>
    /// <param name="mode">How the handler applies it; null: it is held.</param>
    /// <param name="handlerColumns">The handler's columns.</param>
    /// <param name="settings">The run's settings.</param>
    /// <param name="decidedOn">
    /// The moment of the decision that a Task planned closed records, in UTC (task 405ap). Its UTC day is the closing day; the plan's date and today are never it. Null for every other intent.
    /// </param>
    internal static EngineEventCreate ClaimOf(
        PlanExecutionRequest request, PlanIntent intent, ContentGate gate, OutcomeApplyMode? mode, IReadOnlyDictionary<string, object?> handlerColumns,
        GateSettings settings, DateTime? decidedOn)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var closed = (intent as CreateTaskIntent)?.ClosedOutcome is { } outcome
            ? new EngineEventClosed(outcome, decidedOn ?? throw new InvalidOperationException("A Task planned closed is written with the moment of the decision it records."))
            : null;
        var columns = new Dictionary<string, object?>(handlerColumns, StringComparer.Ordinal);
        var first = new[] { intent.Rule.Assurance is { } tier ? AssuranceText.For(tier) : null, NotAppliedTextOf(request.Plan, intent), closed is null ? null : DecidedTextOf(closed.ClosedOn) }.OfType<string>().ToList();
        if (first.Count > 0)
        {
            var existing = columns.TryGetValue(DescriptionColumn, out var value) ? value as string : null;
            var text = string.Join(Environment.NewLine, string.IsNullOrWhiteSpace(existing) ? first : [.. first, existing]);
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

        // Task 405c: a Task planned closed is written closed. A caller that would hold it must not come here (RunIntentAsync).
        if (closed is not null && mode != OutcomeApplyMode.Apply)
            throw new InvalidOperationException("A Task planned closed has no held form.");
        return new EngineEventCreate(
            request.ActionEventId,
            // Task 411c R3 (uac-r2 ruling C): the job-verified right (EvaluateActionJobHandler checked the payload's right against the Action's own).
            request.RightId,
            intent.IntentId,
            StampOf(request, intent) with
            {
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
    /// The sentence of an open Task whose period has no standing decision because the walk through its instruction ended at a parent or family level (task 405ap): the raise of the same rule
    /// and period in the plan says it. Null for every other intent, a Task that is planned closed among them.
    /// </summary>
    private static string? NotAppliedTextOf(OutcomePlan plan, PlanIntent intent) =>
        intent is CreateTaskIntent { ClosedOutcome: null } && PeriodOf(intent.MemberKey) is { } period
        && RaisesOf(plan, intent, period).Any(InstructionWalk.EndedAtRelatedLevel)
            ? InstructionWalk.NotAppliedText
            : null;

    /// <summary>
    /// What a period's do-not-pay record says (task 405ap; uac-r2, 2026-12-28): that the period was decided not to be paid, on which day, and that it was under a standing instruction. Whose
    /// instruction that was on the day of the decision is not known, so no level is named; nor a record, person, code or release.
    /// </summary>
    private static string DecidedTextOf(DateOnly day) => $"'Do not pay' was decided for this renewal period on {HeldItemDates.Text(day)} under a standing instruction.";

    /// <summary>The raises of <paramref name="period"/> that <paramref name="plan"/> holds for the rule of <paramref name="intent"/>.</summary>
    private static IEnumerable<RaiseRenewalIntent> RaisesOf(OutcomePlan plan, PlanIntent intent, string period) => plan.Intents.OfType<RaiseRenewalIntent>().Where(raise =>
        string.Equals(raise.Rule.RuleKey, intent.Rule.RuleKey, StringComparison.Ordinal) && string.Equals(raise.MemberKey, period, StringComparison.Ordinal));

    /// <summary>The rule stamps <paramref name="intent"/>'s plan gives its row. The office zone is the create's alone (<see cref="ClaimOf"/>).</summary>
    private static EngineEventStamp StampOf(PlanExecutionRequest request, PlanIntent intent) =>
        new(intent.Rule.RuleKey, intent.Rule.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), request.ReleaseId, intent.Rule.ContentHash)
        {
            EngineVersion = request.Plan.EngineVersion,
            CalendarVersion = CalendarStampOf(request.Plan.CalendarVersions),
        };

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

    /// <summary>
    /// Ends the plan after the intent at <paramref name="index"/>: the later ones are not reached, and the execution fails with <paramref name="code"/>.
    /// <paramref name="theRest"/>: the code the later ones are still owed with; null when nothing is known about them.
    /// </summary>
    private PlanExecutionResult Stop(
        IReadOnlyList<PlanIntent> intents, int index, List<IntentOutcome> outcomes, string code, IReadOnlyList<RunDiagnostic>? reviews, string? theRest = null)
    {
        for (var rest = index + 1; rest < intents.Count; rest++)
            outcomes.Add(Outcome(intents[rest], GatePolicy.Effective(intents[rest], _settings), IntentState.NotReached, theRest));
        return new PlanExecutionResult(PlanExecutionState.Failed, code, outcomes, reviews is { Count: 0 } ? null : reviews);
    }

    private static IntentOutcome Outcome(PlanIntent intent, ContentGate gate, IntentState state, string? code, Guid? eventId = null) =>
        new(intent.IntentId, intent.Kind.ToString(), gate.ToString(), state.ToString(), code, eventId);
}

/// <summary>
/// Task 411-pre: a rule Task's office zone (<see cref="PlanExecutor.OfficeZoneOf"/>). Exactly one of <paramref name="ZoneId"/> (an exact
/// pinned-TZDB id) and <paramref name="Code"/> (why there is none) is set.
/// </summary>
internal sealed record OfficeZoneDecision(string? ZoneId, string? Code);
