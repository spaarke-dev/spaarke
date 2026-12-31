using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>The closure routes' settings (task 409a). Section <c>Rules:Closures</c>; an empty section is the default.</summary>
public sealed class ClosureOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Rules:Closures";

    /// <summary>The default bulk cap (POML: "capped by a setting (default 200)").</summary>
    public const int DefaultBulkCap = 200;

    /// <summary>The most Tasks one bulk close may name; a request over it is a 400. Validated at start (1 to 1000).</summary>
    [Range(1, 1000)]
    public int BulkCap { get; set; } = DefaultBulkCap;
}

/// <summary>The stable codes of the closure routes (ADR-019 <c>errorCode</c>; ADR-015: codes and ids only).</summary>
internal static class ClosureCodes
{
    internal const string InvalidRequest = "rules.closure.invalid_request";

    /// <summary>
    /// Task 408b-2: a close that names Tasks its completion Action would not create, while no close takes them (<see cref="TaskChoiceDoor.ClosingAcceptsAList"/>). The same answer whatever is named.
    /// Nothing is read or written.
    /// </summary>
    internal const string LeaveOutNotAvailable = "rules.closure.leave_out_not_available";

    /// <summary>
    /// Task 408b-2: a bulk close, a confirm, or the close of a renewal task or a notice names Tasks to leave out. None ever takes them. Answered after the caller's rights on the Task and its Action.
    /// Nothing is written.
    /// </summary>
    internal const string LeaveOutNotAccepted = "rules.closure.leave_out_not_accepted";

    /// <summary>Task 408b-2: the caller may not change the right, which a list needs. Nothing is written.</summary>
    internal const string RightNotWritable = "rules.closure.right_not_writable";

    /// <summary>Task 408b-2: the list is malformed. Nothing is written.</summary>
    internal const string LeaveOutInvalid = "rules.closure.leave_out_invalid";

    /// <summary>Task 408b-2: the list names a Task twice. Nothing is written.</summary>
    internal const string LeaveOutDuplicate = "rules.closure.leave_out_duplicate";

    /// <summary>Task 408b-2: a Task of the list is not one the plan can leave out as it is now. Nothing is written.</summary>
    internal const string LeaveOutNotAsPlanned = "rules.closure.leave_out_not_as_planned";

    /// <summary>Task 408b-2: a Task of the list needs a reason. Nothing is written.</summary>
    internal const string LeaveOutReasonNeeded = "rules.closure.leave_out_reason_needed";

    /// <summary>Task 408b-2: the list is more than one record holds. Nothing is written.</summary>
    internal const string LeaveOutTooLarge = "rules.closure.leave_out_too_large";

    /// <summary>Task 408b-2: no owner is decided for the completion Action. Nothing is written.</summary>
    internal const string LeaveOutOwnerNotDecided = "rules.closure.leave_out_owner_not_decided";

    /// <summary>Task 408b-2: the completion Action of the Task is recorded already, or a person deleted it. Nothing is written.</summary>
    internal const string LeaveOutTooLate = "rules.closure.leave_out_too_late";

    /// <summary>
    /// Task 408b-2: the request has a list and the Task is closed already with the outcome it names. The answer depends on nothing else: neither on how or by whom the Task was closed, nor on
    /// what was left out then. Nothing is written. The same close without a list is a repeat (<see cref="TaskCloseResponse.Repeated"/>).
    /// </summary>
    internal const string LeaveOutAlreadyClosed = "rules.closure.leave_out_already_closed";

    /// <summary>Task 408b-2: the list could not be checked or kept now, or a preview could not be made. Nothing is closed; the same request may be sent again.</summary>
    internal const string LeaveOutUnavailable = "rules.closure.leave_out_unavailable";

    internal const string InvalidOutcome = "rules.closure.invalid_outcome";
    internal const string FutureCompletion = "rules.closure.future_completion";
    internal const string CompletionBeforeTask = "rules.closure.completion_before_task";
    internal const string CompletedDateMismatch = "rules.closure.completed_date_mismatch";
    internal const string BulkOverCap = "rules.closure.bulk_over_cap";
    internal const string DecisionMember = "rules.closure.decision_member";
    internal const string NeedsConfirm = "rules.closure.needs_confirm";

    /// <summary>
    /// The close or the confirm could not be done now: a read faulted, or there is no right source.
    /// </summary>
    internal const string Unavailable = "rules.closure.unavailable";

    /// <summary>
    /// Task 405b: the close's write ended without an answer (a timeout), so whether the Task was closed is not known here. The same close again finds out:
    /// it closes a Task that is still open, and finishes one that was closed. It never closes it twice.
    /// </summary>
    internal const string CloseUnconfirmed = "rules.closure.close_unconfirmed";

    /// <summary>Decision 2: the close was written but its completion Action was not enqueued. Closing the same Task with the same outcome again retries it.</summary>
    internal const string CompletionNotEnqueued = "rules.closure.completion_not_enqueued";

    /// <summary>
    /// Task 409c (uac-r2): the close was written but its completion Action was refused for good (the reasonCode says why, <c>rules.completion.*</c>),
    /// so closing again does not help.
    /// </summary>
    internal const string CompletionRefused = "rules.closure.completion_refused";

    /// <summary>Decision 2: the Task is already closed with another outcome.</summary>
    internal const string AlreadyClosed = "rules.closure.already_closed";

    /// <summary>Decision 3: the caller may not write a sibling the close would close by block (no sibling id is named).</summary>
    internal const string SiblingNotWritable = "rules.closure.sibling_not_writable";

    /// <summary>
    /// Task 409c (uac-r2 route pass K1): a close or a confirm whose source Action the caller may not read or write, that does not exist (#4436), or
    /// whose check could not answer. One answer for all; the Action is not named. Nothing is written or enqueued.
    /// </summary>
    internal const string SourceActionNotWritable = "rules.closure.source_action_not_writable";

    /// <summary>
    /// Task 408b B1: the row has no right of its own that the server can trust (made before the stamp existed, or the stamp is gone). A 503 like
    /// <see cref="Unavailable"/>, with its own code because trying again does not help. Nothing is written.
    /// </summary>
    internal const string RightUnavailable = "rules.closure.right_unavailable";

    /// <summary>
    /// Task 408b B1 (uac-r2, 2026-12-22): the right stamped on the Task or item is not its source Action's, or that Action has none. One answer for both; no
    /// right and no side is named, and it does not depend on the right the request names. Nothing is written. Task 405ag: the words are those of a run's review entry for
    /// the same case (<see cref="Execution.Core.ExecutorCodes.ActionMovedShown"/>, <see cref="Execution.Core.ExecutorCodes.ActionWithoutRightShown"/>); an Action that cannot be verified keeps general ones.
    /// </summary>
    internal const string RightLinkMismatch = "rules.closure.right_link_mismatch";

    /// <summary>
    /// Task 405h (uac-r2, 2026-12-24): the Action the Task or item was raised by cannot be verified: it names no source Action of its own and does not say
    /// which one it had. It speaks about that Action only, which the caller may read and change, and it does not depend on the right the request names. The same
    /// request again gets the same answer. Nothing is written.
    /// </summary>
    internal const string SourceActionUnproven = "rules.closure.source_action_unproven";

    internal const string NotEngineTask = "rules.closure.not_engine_task";
    internal const string NoSourceAction = "rules.closure.no_source_action";
    internal const string NoTaskType = "rules.closure.no_task_type";
    internal const string ReleaseUnavailable = "rules.closure.release_unavailable";
    internal const string MemberUnknown = "rules.closure.member_unknown";
    internal const string BlockMismatch = "rules.closure.block_mismatch";

    /// <summary>The Task, a task of its group or its closure record changed while this close ran. This close wrote nothing (<see cref="FinishChanged"/> is the answer after a write).</summary>
    internal const string RowChanged = "rules.closure.row_changed";

    internal const string WriteRefused = "rules.closure.write_refused";
    internal const string NotConfigured = "rules.closure.not_configured";
    internal const string NotFound = "rules.closure.not_found";

    /// <summary>
    /// uac-r2 409a K3: the Task's link to its source Action is not the engine's (<c>EngineTaskOrigin</c>): the Task was not created by this
    /// application, or its intent key is not a CreateTask intent of that Action. Nothing is written. A confirm answers it for an Action that does not
    /// exist too; a close answers <see cref="SourceActionDeleted"/> then.
    /// </summary>
    internal const string StampMismatch = "rules.closure.stamp_mismatch";

    /// <summary>
    /// Task 405b: an engine Task no longer names the Action it came from, so the Task is not closed here: the close asks the caller's rights on that Action.
    /// Dataverse empties the Task's source Action when the Action is deleted, so the Task's own row says it (<c>EngineTaskOrigin.LostItsAction</c>); an
    /// Action deleted between the caller's check and the origin check is the other case. An Action id the caller's check does not find stays
    /// <see cref="SourceActionNotWritable"/>. Nothing is written.
    /// </summary>
    internal const string SourceActionDeleted = "rules.closure.source_action_deleted";

    /// <summary>uac-r2 409a K3: the run row holding the block's plan is not this application's work, not this Action's and right's run, or its plan does not match its hash. Nothing is written.</summary>
    internal const string BlockPlanUntrusted = "rules.closure.block_plan_untrusted";

    /// <summary>uac-r2 409a K3 (a 200's <see cref="TaskCloseResponse.SiblingsNotClosedCode"/>): the block's plan is not stored on the Task's run (or the run does not plan this Task), so only the Task was closed.</summary>
    internal const string BlockPlanUnavailable = "rules.closure.block_plan_unavailable";

    /// <summary>
    /// Task 405h (a 200's <see cref="TaskCloseResponse.SiblingsNotClosedCode"/>): the trusted plan names a member that is not among the rows of the Task's
    /// block now: it was deleted, or it no longer names the block. It was not closed.
    /// </summary>
    internal const string SiblingNotFound = "rules.closure.sibling_not_found";

    /// <summary>uac-r2 409a K3 (a 200's <see cref="TaskCloseResponse.SiblingsNotClosedCode"/>): a row marked as a sibling is not a member the stored plan names, so it was not closed.</summary>
    internal const string SiblingNotInPlan = "rules.closure.sibling_not_in_plan";

    /// <summary>Task 408b B1 (a 200's <see cref="TaskCloseResponse.SiblingsNotClosedCode"/>): a sibling the plan names is not trusted to be about the Task's right, so it was not closed.</summary>
    internal const string SiblingRightMismatch = "rules.closure.sibling_right_mismatch";

    /// <summary>Task 409b: the row is not a held item awaiting a confirmation (it is not Pending, or it changed while it was confirmed). Nothing is written.</summary>
    internal const string NotPending = "rules.closure.not_pending";

    /// <summary>Task 409b: the row is awaiting a person's review (a Manual gate), not a confirmation: a person does it, so the confirm route does not apply. Nothing is written.</summary>
    internal const string NotConfirmable = "rules.closure.not_confirmable";

    /// <summary>Task 409b (design D2): the run that held the item did not store its plan (or has none), so there is nothing to confirm from. Fails closed; nothing is written.</summary>
    internal const string PlanNotStored = "rules.closure.plan_not_stored";

    /// <summary>Task 409b: the run row holding the plan is not this application's work for this Action and right, or its plan does not match its hash. Nothing is written.</summary>
    internal const string PlanUntrusted = "rules.closure.plan_untrusted";

    /// <summary>Task 409b: the stored plan holds no CreateTask intent that is this item's (its intent key, rule, member, block and group). Nothing is written.</summary>
    internal const string IntentNotInPlan = "rules.closure.intent_not_in_plan";

    /// <summary>
    /// uac-r2 pre-master ruling (2026-12-13): the run that held the item recorded its fact source as <c>Synthetic</c> (the development-only synthetic
    /// portfolio), so the item is never confirmed into a Task. Nothing is written.
    /// </summary>
    internal const string SyntheticFacts = "rules.closure.synthetic_facts";

    /// <summary>uac-r2 pre-master ruling (2026-12-13): the run that held the item recorded no fact source this build knows, so it fails closed. Nothing is written.</summary>
    internal const string FactSourceUnknown = "rules.closure.fact_source_unknown";

    /// <summary>Task 405b (R2.4): a renewal due or grace Task is not closed as Abandoned here; the decision flow records it. Nothing is written.</summary>
    internal const string RenewalDecisionRequired = "rules.closure.renewal_decision_required";

    /// <summary>Task 405b: IP's renewal row of the Task's period could not be read. Nothing is written.</summary>
    internal const string RenewalStateUnavailable = "rules.closure.renewal_state_unavailable";

    /// <summary>
    /// Task 405b: the close was written but IP did not record the period as paid now (<c>reasonCode</c>: IP's code). No completion Action. The same close
    /// again retries it.
    /// </summary>
    internal const string RenewalNotRecorded = "rules.closure.renewal_not_recorded";

    /// <summary>
    /// Task 405b: a repeat found the Task's closure record changed while it finished the close. The Task may be closed; its next steps are not confirmed.
    /// The same close again answers for what is stored then.
    /// </summary>
    internal const string FinishChanged = "rules.closure.finish_changed";

    /// <summary>Task 405b: the close was written and IP refused to record the period as paid (<c>reasonCode</c>: IP's code). No completion Action.</summary>
    internal const string RenewalRefused = "rules.closure.renewal_refused";

    /// <summary>
    /// Task 405ad (rule 11): the Task asks for the true outcome of a period that was closed by mistake, and the statement is still in force. Every outcome is
    /// refused; nothing was written.
    /// </summary>
    internal const string ClosedByMistake = "rules.closure.closed_by_mistake";

    /// <summary>
    /// Task 405ad (rule 14a): the Task's renewal period is stated as closed by mistake. 409: every outcome is refused and nothing was written. 422: the
    /// statement was found after the Task was closed; no completion Action.
    /// </summary>
    internal const string RenewalMistakeStated = "rules.closure.renewal_mistake_stated";

    /// <summary>
    /// Task 405b (uac-r2 item 6 and the ruling after it): IP has no renewal row for the Task's right and period, so a close as Completed is refused until the
    /// renewal record is corrected. Nothing is written. A close as another outcome goes through: this code is logged, the answer says so
    /// (<see cref="TaskCloseResponse.RenewalRecordNeedsCorrection"/>), and the closure record says so too when the close replaces an open one. Such a close
    /// opens no record of its own; the log and the answer are enough then (uac-r2 ruling, 2026-12-22).
    /// </summary>
    internal const string RenewalMissing = "rules.closure.renewal_missing";

    /// <summary>As <see cref="RenewalMissing"/>, for a row that is there but is not this application's own row of that right and period, or its outcome is a value this version does not know.</summary>
    internal const string RenewalUntrusted = "rules.closure.renewal_untrusted";

    /// <summary>Task 405b (uac-r2 item 3): IP already shows the period paid, so its Task is closed as Completed and no other way. Nothing is written.</summary>
    internal const string RenewalAlreadyPaid = "rules.closure.renewal_already_paid";

    /// <summary>
    /// Task 405b (uac-r2, 2026-12-22): IP's renewal row of the period has a final outcome that is not a payment, so its Task is not closed as Completed.
    /// Refused before anything is written.
    /// </summary>
    internal const string RenewalEnded = "rules.closure.renewal_ended";

    /// <summary>
    /// Task 405b (uac-r2 ruling, 2026-12-22): a renewal due or grace Task is closed as Completed with the date the period was paid, and the request names
    /// none. The server never fills in today, because the date becomes IP's paid date. Nothing is written. A repeat needs no date.
    /// </summary>
    internal const string CompletedDateRequired = "rules.closure.completed_date_required";

    /// <summary>
    /// Task 405b (uac-r2 item 2): the Task is open, but its closure record says it was closed. A person must look at it; there is never a second record.
    /// Nothing is written.
    /// </summary>
    internal const string ClosedTaskReopened = "rules.closure.closed_task_reopened";

    /// <summary>
    /// Task 405b (uac-r2 item 5 and the ruling after it): a repeat of a close this route wrote without a closure record: renewals were switched off then, or
    /// IP showed the period paid then and does not now. A Task that is opened again closes with a record. Nothing is recorded.
    /// </summary>
    internal const string ClosedWithoutRenewalRecord = "rules.closure.closed_without_renewal_record";

    /// <summary>
    /// Task 405b: a repeat of a close already written does not match the Task's closure record (outcome, person or date). The record is left as it is.
    /// </summary>
    internal const string ClosureRecordMismatch = "rules.closure.record_mismatch";

    /// <summary>Task 405b: the renewal Task is Completed, but has no closure record, and IP does not show its period paid. Nothing is recorded.</summary>
    internal const string ClosureRecordMissing = "rules.closure.record_missing";

    /// <summary>Task 405b: the row at the closure record's id is not this application's work. Nothing is written.</summary>
    internal const string ClosureRecordUntrusted = "rules.closure.record_untrusted";
}

/// <summary>A confirmation of one held Task (<c>POST /api/rules/tasks/{id}/confirm</c>, task 409b).</summary>
/// <param name="RightId">The right the item is about; the server confirms it is the one stamped on the item and its source Action's (task 408b B1, as the close).</param>
/// <param name="Version">
/// Task 405n: the item's row version (<c>versionnumber</c>, its digits) from the read the person was looking at. Required for an item of a renewal period (400
/// <c>rules.renewal.version_required</c>); optional for any other. When given, the item is confirmed at that version only (409
/// <c>rules.renewal.item_updated</c>, with the new version and dates).
/// </param>
/// <param name="LeaveOut">Refused when it names anything (<see cref="ClosureCodes.LeaveOutNotAccepted"/>).</param>
public sealed record TaskConfirmRequest(Guid? RightId, string? Version = null, IReadOnlyList<LeaveOutRequest>? LeaveOut = null);

/// <summary>A confirmation as recorded: ids and the state (no content, ADR-015).</summary>
/// <param name="TaskId">The item confirmed.</param>
/// <param name="ConfirmationState">Always <c>Confirmed</c> in a 200.</param>
/// <param name="Repeated">True when the item was already confirmed: nothing was written (design D2: a repeat is a 200 no-op, so confirming twice creates nothing twice).</param>
/// <param name="AssigneesNotFilled">
/// Task 421 K3 (uac-r2 pass 1 F2, 2026-12-13): set, with a code, when the Task was confirmed but blank assignee slots were NOT filled because of a
/// fault: <c>settings_unreadable</c> or <c>settings_version_missing</c> (the settings version its run recorded could not be read; no slot is filled),
/// <c>role_read_failed</c> (the record the Task is about could not be read) or <c>contact_state_read_failed</c> (the active-contact query failed).
/// Omitted when the decision ran (a slot may still be blank for a per-slot reason, which is logged). Never a value or a person.
/// </param>
/// <param name="Note">
/// Task 405n: a code when a renewal item was confirmed while the renewal switch is off and what it was planned from is no longer so
/// (<c>rules.renewal.item_out_of_date</c>), or that could not be checked (<c>rules.renewal.unavailable</c>). Omitted otherwise.
/// </param>
public sealed record TaskConfirmResponse(
    Guid TaskId,
    string ConfirmationState,
    bool Repeated,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? AssigneesNotFilled = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Note = null);

/// <summary>Event ids of the closure area (spaarke-rules-engine-r1 tasks 409a/409b; the rules closure range is 50520-50529).</summary>
public static class RulesClosureEvents
{
    /// <summary>
    /// Warning (counted): a held item was confirmed into its Task but no assignee slot was filled, because the settings version its run recorded
    /// could not be read (task 421 K3, uac-r2 ruling 2026-12-13). The code says why; ids only.
    /// </summary>
    public static readonly EventId ConfirmAssigneesNotFilled = new(50520, nameof(ConfirmAssigneesNotFilled));
}

/// <summary>
/// The run id of a person's confirmation (task 409b): deterministic over ("confirmation", item), in <see cref="ClosureRunId"/>'s style, so a repeat
/// names the same run. It is the route's run id and the run recorded in the confirmed values' provenance; the item keeps its creating run's
/// <c>sprk_runid</c> (a later close reads its block plan by it), so no run row is recorded for this id (the same side effect as a close's, 409a Q3).
/// </summary>
internal static class ConfirmationRunId
{
    internal static Guid For(Guid itemId)
    {
        if (itemId == Guid.Empty)
            throw new ArgumentException("The item is required.", nameof(itemId));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"rules-confirmation|{itemId:N}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}

/// <summary>A quick close of one Task (<c>POST /api/rules/tasks/{id}/close</c>).</summary>
/// <param name="Outcome">The catalog outcome name (<see cref="ContentCompletionOutcome"/>: Completed, Extended, Waived, Abandoned, Missed, NotApplicable).</param>
/// <param name="RightId">The right the Task is about; the server confirms it is the one stamped on the Task and its source Action's (task 408b B1).</param>
/// <param name="CompletedDate">
/// The completion date; today in the caller's time zone when absent. Never after that day (design 8.7). Task 405b: a renewal due or grace Task closed as
/// Completed must name it while renewals are switched on (<see cref="ClosureCodes.CompletedDateRequired"/>).
/// </param>
/// <param name="LeaveOut">
/// The Tasks of the completion Action's plan that are not created. Refused when it names anything while <see cref="TaskChoiceDoor.ClosingAcceptsAList"/> is off
/// (<see cref="ClosureCodes.LeaveOutNotAvailable"/>). For a Task that is closed already with the same outcome it changes nothing and is refused (<see cref="ClosureCodes.LeaveOutAlreadyClosed"/>): what was left out was decided at the close.
/// </param>
public sealed record TaskCloseRequest(string? Outcome, Guid? RightId, DateOnly? CompletedDate, IReadOnlyList<LeaveOutRequest>? LeaveOut = null);

/// <summary>What a close of one Task would bring (<c>POST /api/rules/tasks/{id}/close/preview</c>, task 408b-2): the close's own request without its list. Writes nothing.</summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="TaskCloseRequest"/>. (2) Extension: it has <c>leaveOut</c>, which a preview does not take. (3) Cost of doing nothing: a
/// list sent to the preview would be dropped without a word.
/// </remarks>
/// <param name="Outcome">As <see cref="TaskCloseRequest.Outcome"/>.</param>
/// <param name="RightId">As <see cref="TaskCloseRequest.RightId"/>.</param>
/// <param name="CompletedDate">As <see cref="TaskCloseRequest.CompletedDate"/>. The dates of the plan count from it, so the close must name the same one.</param>
public sealed record TaskClosePreviewRequest(string? Outcome, Guid? RightId, DateOnly? CompletedDate);

/// <summary>A bulk quick close (<c>POST /api/rules/tasks/close-bulk</c>).</summary>
public sealed record TaskBulkCloseRequest(IReadOnlyList<TaskBulkCloseItem>? Items);

/// <summary>One Task of a bulk quick close. <paramref name="LeaveOut"/> is refused when it names anything (<see cref="ClosureCodes.LeaveOutNotAccepted"/>).</summary>
public sealed record TaskBulkCloseItem(Guid? TaskId, string? Outcome, Guid? RightId, DateOnly? CompletedDate, IReadOnlyList<LeaveOutRequest>? LeaveOut = null);

/// <summary>A close as recorded: ids, the outcome and status names, counts and the completion state (no content, ADR-015).</summary>
/// <param name="TaskId">The Task closed.</param>
/// <param name="Outcome">The outcome recorded.</param>
/// <param name="Status">The status the Task is in (Completed or Closed).</param>
/// <param name="SiblingsClosed">The <c>firstCompletes</c> siblings closed by block in the same write.</param>
/// <param name="SiblingsAwaitingConfirmation">Siblings left open because their group's close gate is not Auto (ADR-041; task 409b).</param>
/// <param name="Completion">The completion Action's state (<c>Enqueued</c>, <c>AlreadyRecorded</c>, <c>NothingToRecord</c>).</param>
/// <param name="CompletionActionId">The completion Action's row, when one is recorded or holds the key.</param>
/// <param name="Repeated">True when the Task was already closed with this outcome: nothing was written, the enqueue ran again.</param>
/// <param name="SiblingsNotClosed">uac-r2 409a K3: rows marked as the Task's siblings that the close left open because the engine's stored block plan does not name them, or is not available, because they are not trusted to be about the Task's right, or because they are not verified (task 405h; a member the plan names that its block does not hold is counted with them).</param>
/// <param name="SiblingsNotClosedCode">Why (<see cref="ClosureCodes.BlockPlanUnavailable"/>, <c>rules.exec.seal_refused</c>, <see cref="ClosureCodes.SiblingNotFound"/>, <see cref="ClosureCodes.SiblingNotInPlan"/> or <see cref="ClosureCodes.SiblingRightMismatch"/>, the first that applies); null when none was left open.</param>
/// <param name="RenewalAlreadyPaid">Task 405b: true when IP already showed the renewal's period paid, so its paid date and person were left as they are. Omitted otherwise.</param>
/// <param name="RenewalRecordNeedsCorrection">
/// Task 405b: true when a renewal Task was closed as another outcome than Completed while IP's renewal row of its period was missing or not trusted: that
/// record needs correcting, and the period is still open. Omitted otherwise.
/// </param>
public sealed record TaskCloseResponse(
    Guid TaskId, string Outcome, string Status, int SiblingsClosed, int SiblingsAwaitingConfirmation, string Completion, Guid? CompletionActionId, bool Repeated,
    int SiblingsNotClosed = 0, string? SiblingsNotClosedCode = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool RenewalAlreadyPaid = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool RenewalRecordNeedsCorrection = false);

/// <summary>One item's answer in a bulk close.</summary>
/// <param name="TaskId">The Task the item named.</param>
/// <param name="Result"><c>succeeded</c>, <c>forbidden</c>, <c>notFound</c> or <c>failed</c>.</param>
/// <param name="Status">The HTTP status the single close would have answered.</param>
/// <param name="ErrorCode">The stable code of a refusal.</param>
/// <param name="Close">The close, when it succeeded.</param>
/// <param name="ReasonCode">Task 405an: the reason a single close would have answered beside the code of a <c>failed</c> one, for the text a person reads. Omitted otherwise.</param>
public sealed record TaskBulkCloseItemResult(
    Guid? TaskId, string Result, int Status, string? ErrorCode, TaskCloseResponse? Close,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null);

/// <summary>A bulk close's answer: one result per item, in request order (no all-or-nothing).</summary>
public sealed record TaskBulkCloseResponse(IReadOnlyList<TaskBulkCloseItemResult> Items, int Succeeded, int Failed);

/// <summary>Why a close ended without a close (ADR-019): status, stable code, a fixed detail, and whether it is the uniform not-found.</summary>
internal sealed record ClosureRefusal(int Status, string ErrorCode, string Detail, string? ReasonCode = null, bool UniformNotFound = false)
{
    /// <summary>The uniform not-found: an absent Task, one the caller cannot read and a right that is not the Task's are one answer.</summary>
    public static ClosureRefusal NotFound { get; } =
        new(StatusCodes.Status404NotFound, ClosureCodes.NotFound, "The requested record was not found.", UniformNotFound: true);

    /// <summary>
    /// Task 405n: what else the answer carries: an item's new version and dates, or the Task a period already has when the caller may read it. Null for none.
    /// </summary>
    public IReadOnlyDictionary<string, object?>? Extensions { get; init; }
}

/// <summary>A close's answer: the close, or the refusal. Exactly one is set.</summary>
internal sealed record ClosureResult(TaskCloseResponse? Value, ClosureRefusal? Refusal)
{
    public static ClosureResult Ok(TaskCloseResponse value) => new(value, null);

    public static ClosureResult Refused(ClosureRefusal refusal) => new(null, refusal);

    public static ClosureResult Refused(int status, string code, string detail, string? reason = null) => new(null, new ClosureRefusal(status, code, detail, reason));
}

/// <summary>
/// The person closing: their system user id (the closer recorded in provenance), today in their time zone (the default completion date and the
/// future-date bound), and their own Write check on another row (the Task's source Action, task 409c, and the siblings a close would close by
/// block, decision 3), asked AS THE CALLER.
/// </summary>
internal sealed record ClosureCaller(Guid SystemUserId, DateOnly Today, Func<Guid, CancellationToken, Task<bool>> CanWrite)
{
    /// <summary>
    /// The source Actions this request was already refused on (task 409c). Refusals only, never an allow: a refusal repeated within one request
    /// fails closed. One caller is built per request, so it never outlives it.
    /// </summary>
    internal HashSet<Guid> RefusedActions { get; } = [];

    /// <summary>
    /// Task 405n: whether the caller can read another Task, asked AS THE CALLER, so an answer names it only then. Null, no, unknown or a fault: it is not named.
    /// </summary>
    internal Func<Guid, CancellationToken, Task<bool>>? CanRead { get; init; }

    /// <summary>Task 408b-2: whether the caller can change a right, asked AS THE CALLER. Only a close with a list asks. Null, no, unknown or a fault: they cannot.</summary>
    internal Func<Guid, CancellationToken, Task<bool>>? CanWriteRight { get; init; }

    /// <summary>Task 408b-2: the signed-in person, as whom the plan of a close with a list is made. Null: no list is taken.</summary>
    internal System.Security.Claims.ClaimsPrincipal? User { get; init; }
}

/// <summary>What a close needs to know about a rule member: its close mode, its class, and its closure group's policy and close gate.</summary>
internal sealed record ClosureMemberRule(ContentCloseMode CloseMode, ContentTaskClass Class, RuleClosurePolicy Policy, ContentGate CloseGate);

/// <summary>What the applied release says about a member key of a rule (<see cref="ClosureRelease.BlockMembership"/>).</summary>
internal enum ReleaseMembership
{
    /// <summary>The release does not hold the rule at that version, so it says nothing (a close fails closed).</summary>
    RuleUnknown,

    /// <summary>The key is a block member of the rule (at any version the release holds), whether or not its group is declared.</summary>
    BlockMember,

    /// <summary>The release holds the rule at that version and no version of it the release holds lists the key as a block member.</summary>
    NotBlockMember,
}

/// <summary>What a close needs to know about a lone member (a CycleSchedule Task): its close mode and its class.</summary>
internal sealed record ClosureLoneRule(ContentCloseMode CloseMode, ContentTaskClass Class);

/// <summary>The applied release as a close reads it: the catalog (outcomes per Task type) and the rule members.</summary>
internal sealed class ClosureRelease
{
    private readonly Func<string, int, string, ClosureMemberRule?> _member;
    private readonly Func<string, int, string, ReleaseMembership> _membership;
    private readonly Func<string, int, string, ClosureLoneRule?> _lone;

    /// <param name="catalog">The release's catalog.</param>
    /// <param name="member">The member rule of (rule key, version, member key), or null.</param>
    /// <param name="membership">
    /// The release's block membership of (rule key, version, member key). When omitted, a key <paramref name="member"/> resolves is a block
    /// member and anything else is <see cref="ReleaseMembership.RuleUnknown"/>: it never answers "not a block member" (fail closed).
    /// </param>
    /// <param name="lone">The lone-member rule of (rule key, version, member key), or null. When omitted, there is never one (fail closed).</param>
    public ClosureRelease(
        CatalogSet catalog, Func<string, int, string, ClosureMemberRule?> member, Func<string, int, string, ReleaseMembership>? membership = null,
        Func<string, int, string, ClosureLoneRule?>? lone = null)
    {
        Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _member = member ?? throw new ArgumentNullException(nameof(member));
        _membership = membership ?? ((ruleKey, version, memberKey) =>
            _member(ruleKey, version, memberKey) is null ? ReleaseMembership.RuleUnknown : ReleaseMembership.BlockMember);
        _lone = lone ?? ((_, _, _) => null);
    }

    /// <summary>
    /// uac-r2 ruling on lone members' close mode (409a): the close mode and class of lone member <paramref name="memberKey"/> of the CycleSchedule
    /// rule <paramref name="ruleKey"/> at exactly <paramref name="version"/> (the Task's OWN version, the one its intent key binds; held versions
    /// may disagree, so no other version answers). Null when the release does not hold that version, the rule is not a CycleSchedule, or the
    /// key is not one of its Tasks (a close fails closed).
    /// </summary>
    public ClosureLoneRule? FindLoneMember(string ruleKey, int version, string memberKey) => _lone(ruleKey, version, memberKey);

    /// <summary>The release's catalog.</summary>
    public CatalogSet Catalog { get; }

    /// <summary>The member <paramref name="memberKey"/> of rule <paramref name="ruleKey"/> version <paramref name="version"/>, or null when the release has no such member, or its group is not declared.</summary>
    public ClosureMemberRule? FindMember(string ruleKey, int version, string memberKey) => _member(ruleKey, version, memberKey);

    /// <summary>
    /// uac-r2 ruling on lone members (409a): whether <paramref name="memberKey"/> is a block member of rule <paramref name="ruleKey"/> by the
    /// release's own definition (the rule's <c>members</c>), never by a row's block column. A Task with a member key and no block id closes alone
    /// only on <see cref="ReleaseMembership.NotBlockMember"/>, so blanking a real member's block id natively does not escape its block's rules.
    /// </summary>
    public ReleaseMembership BlockMembership(string ruleKey, int version, string memberKey) => _membership(ruleKey, version, memberKey);

    /// <summary>The close's view of a compiled release.</summary>
    internal static ClosureRelease From(ReleaseBundleContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var rules = content.Rules.Select(r => r.Document).ToList();
        return new ClosureRelease(content.Catalog, (ruleKey, version, memberKey) =>
        {
            var rule = rules.FirstOrDefault(r => string.Equals(r.RuleKey, ruleKey, StringComparison.Ordinal) && r.Version == version);
            var member = rule?.Members?.FirstOrDefault(m => string.Equals(m.Key, memberKey, StringComparison.Ordinal));
            var group = member is null ? null : rule!.ClosureGroups?.FirstOrDefault(g => string.Equals(g.Code, member.ClosureGroup, StringComparison.Ordinal));
            return member is null || group is null ? null : new ClosureMemberRule(member.CloseMode, member.Class, group.Policy, group.CloseGate);
        },
        (ruleKey, version, memberKey) =>
        {
            var versions = rules.Where(r => string.Equals(r.RuleKey, ruleKey, StringComparison.Ordinal)).ToList();
            if (versions.Any(r => r.Members?.Any(m => string.Equals(m.Key, memberKey, StringComparison.Ordinal)) == true))
                return ReleaseMembership.BlockMember;
            return versions.Any(r => r.Version == version) ? ReleaseMembership.NotBlockMember : ReleaseMembership.RuleUnknown;
        },
        (ruleKey, version, memberKey) =>
        {
            var rule = rules.FirstOrDefault(r => string.Equals(r.RuleKey, ruleKey, StringComparison.Ordinal) && r.Version == version);
            return rule?.Cycle is { } cycle ? CycleLoneRule(cycle, memberKey) : null;
        });
    }

    /// <summary>
    /// The close mode and class a CycleSchedule gives its Task <paramref name="memberKey"/>, as <c>CycleScheduleEvaluator</c> plans it:
    /// <c>period:{n}/due</c> and <c>period:{n}/grace</c> (only when grace is a tier) take <c>closeMode</c>; <c>period:{n}/instruction</c>
    /// (only when the rule declares an instruction Task) takes <c>instructionCloseMode</c>; every Task takes the rule's <c>class</c>. A period with a
    /// mark takes the same (<see cref="CycleMemberKeys.Read"/>, task 405ah). Anything else is null.
    /// </summary>
    internal static ClosureLoneRule? CycleLoneRule(ParametersCycleSchedule cycle, string memberKey)
    {
        ArgumentNullException.ThrowIfNull(cycle);
        ContentCloseMode? mode = CycleMemberKeys.Read(memberKey)?.Part switch
        {
            CycleMemberKeys.DuePart => cycle.CloseMode,
            CycleMemberKeys.GracePart when cycle.Grace is { AsTier: true } => cycle.CloseMode,
            CycleMemberKeys.InstructionPart when cycle.InstructionTaskType is not null => cycle.InstructionCloseMode,
            _ => null,
        };
        return mode is { } closeMode ? new ClosureLoneRule(closeMode, cycle.Class) : null;
    }
}

/// <summary>
/// The run id of a person's close (decision 4): deterministic over ("closure", Task, outcome choice), in <c>RunRecorder.RunIdFor</c>'s style, so
/// a repeat of the same close names the same run and another outcome names another.
/// </summary>
internal static class ClosureRunId
{
    internal static Guid For(Guid taskId, int completionOutcomeChoice)
    {
        if (taskId == Guid.Empty)
            throw new ArgumentException("The Task is required.", nameof(taskId));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"rules-closure|{taskId:N}|{completionOutcomeChoice.ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}
