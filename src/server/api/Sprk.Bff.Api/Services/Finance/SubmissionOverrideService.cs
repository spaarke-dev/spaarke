using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Finance;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using FindingGroup = Sprk.Bff.Api.Services.Finance.DuplicateDetailGate.FindingGroup;

namespace Sprk.Bff.Api.Services.Finance;

/// <summary>Where a blocked internal submission stands, as the review screens show it.</summary>
public static class BlockedSubmissionStates
{
    /// <summary>The rejection rule would have rejected it; the invoice is In Review and held until Override or Return.</summary>
    public const string Blocked = "Blocked";

    /// <summary>A person with the eBilling Override privilege accepted it; the invoice is released to approval.</summary>
    public const string Overridden = "Overridden";

    /// <summary>A person returned it to the firm; the invoice is Returned to Firm.</summary>
    public const string Returned = "Returned";

    /// <summary>Anything else: not an internal blocked submission (an SPA submission, one still processing, accepted, rejected for another reason, or failed).</summary>
    public const string NotBlocked = "NotBlocked";
}

/// <summary>
/// Stable error codes of the blocked-submission routes (ADR-019). The strings are a contract with the Invoice Review wizard and page
/// (tasks 052 and 111). <see cref="NotPermitted"/> is the one the acceptance criteria name.
/// </summary>
public static class BlockedSubmissionErrors
{
    /// <summary>403: the caller does not hold the eBilling Override privilege, or sent no token. A check Dataverse did not answer is
    /// <see cref="CheckUnavailable"/> (#4351).</summary>
    public const string NotPermitted = "ebilling.override.not_permitted";

    /// <summary>403: the decision closes Signals and the caller lacks AppendTo on the invoice's core record or Write on a Signal's subject
    /// (FR-51, the commit route's rule, asked as the caller). Nothing was changed.</summary>
    public const string NotAuthorized = "ebilling.blocked.not_authorized";

    /// <summary>403 (Return only): the request carries no caller token, so the Decision Record could not name its decider. A caller whose
    /// identity Dataverse did not answer is <see cref="CheckUnavailable"/> (#4351).</summary>
    public const string DeciderUnverified = "ebilling.blocked.decider_unverified";

    /// <summary>400: a reason is required (shared with the invoice-level reject and return, task 104).</summary>
    public const string ReasonRequired = "ebilling.reason_required";

    /// <summary>400: the reason is longer than the Decision Record's reason column.</summary>
    public const string ReasonTooLong = "ebilling.reason_too_long";

    /// <summary>400: the decision as built would be refused by the Decision Record writer before any write (an invalid request).</summary>
    public const string DecisionInvalid = "ebilling.blocked.decision_invalid";

    /// <summary>404: the submission does not exist (the route's filter has already passed, so this is a delete between the check and the read).</summary>
    public const string NotFound = "ebilling.blocked.not_found";

    /// <summary>409: an SPA (or other non-internal) submission. Only an internal submission can be overridden or returned (D-24).</summary>
    public const string NotInternal = "ebilling.blocked.not_internal";

    /// <summary>409: the submission Failed. Nothing was decided about it; it has no invoice to release.</summary>
    public const string SubmissionFailed = "ebilling.blocked.submission_failed";

    /// <summary>409: processing accepted it (no blocking failure), so there is nothing to override.</summary>
    public const string AlreadyAccepted = "ebilling.blocked.already_accepted";

    /// <summary>409: it was already overridden, so it cannot be returned.</summary>
    public const string AlreadyOverridden = "ebilling.blocked.already_overridden";

    /// <summary>409: it was already returned, so it cannot be overridden.</summary>
    public const string AlreadyReturned = "ebilling.blocked.already_returned";

    /// <summary>409: it was not blocked (rejected for another reason, or received and not yet processed).</summary>
    public const string NotBlocked = "ebilling.blocked.not_blocked";

    /// <summary>409: processing has not finished writing its outcome; retry in a moment.</summary>
    public const string StillProcessing = "ebilling.blocked.still_processing";

    /// <summary>409: the invoice the submission created is missing or no longer In Review (for an override), so there is nothing to release.</summary>
    public const string InvoiceNotHeld = "ebilling.blocked.invoice_not_held";

    /// <summary>409: the stored findings cannot be read or are not those of a blocked submission, so the decision's facts cannot be built. Fails closed.</summary>
    public const string FindingsUnreadable = "ebilling.blocked.findings_unreadable";

    /// <summary>409: adding the decision to the stored findings would pass the column's limit.</summary>
    public const string FindingsTooLarge = "ebilling.blocked.findings_too_large";

    /// <summary>409: another decision on this invoice is running; retry in a moment.</summary>
    public const string InProgress = "ebilling.blocked.in_progress";

    /// <summary>409: the submission or the invoice changed while the decision ran; nothing was left half done that a retry does not finish. An
    /// override's release is retried inside the call when only the invoice's version moved (095f-2c review round 1); this answer means the bound was
    /// used up, or the submission itself changed.</summary>
    public const string ConcurrentChange = "ebilling.blocked.concurrent_change";

    /// <summary>409: the Decision Record for this decision already exists and this call cannot finish it. Either another person recorded it (their
    /// unfinished decision is theirs to complete by repeating it; nothing is written over it), or the record is ambiguous (more than one record, or
    /// a stored Signal set the writer cannot read). A repeat by the SAME decider is not refused for carrying another reason or note: it finishes from
    /// the stored record and the request's reason and note are ignored (095f-2c review round 1).</summary>
    public const string DecisionConflict = "ebilling.blocked.decision_conflict";

    /// <summary>409 (ISS-031): the OTHER decision on this blocked submission is already recorded but has not finished (an Override whose release
    /// failed, or a Return whose transition or submission write failed), so this one is refused and nothing is written. A submission ends with one
    /// decision. Only the pending decision's own decider can finish it by repeating it (<see cref="OtherDecisionPendingDetail"/> says which, and to
    /// whom). Also answered by the invoice's reject and return (<see cref="InvoiceRejectReturnCodes.OverridePending"/>) while an Override of the
    /// invoice's own submission is recorded but not released. The Invoice Review client has no mapping of its own for it: it shows this detail
    /// with the code, and treats it as a definite refusal.</summary>
    public const string OtherDecisionPending = "ebilling.blocked.other_decision_pending";

    /// <summary>The sentence with <see cref="OtherDecisionPending"/>: which decision is pending (<paramref name="pendingIsOverride"/>: an Override,
    /// else a Return), and who finishes it. Only the stored decider can (095f-2c's rule): <paramref name="callerIsDecider"/> is told to repeat it,
    /// anyone else that the person who recorded it completes it.</summary>
    public static string OtherDecisionPendingDetail(bool pendingIsOverride, bool callerIsDecider) => (pendingIsOverride, callerIsDecider) switch
    {
        (true, true) => "An override of this submission is recorded but has not finished, so it cannot also be returned. Repeat the override to finish it.",
        (true, false) => "Another person's override of this submission has not finished, so it cannot also be returned. They complete it by repeating it.",
        (false, true) => "A return of this submission to the firm is recorded but has not finished, so it cannot also be overridden. Repeat the return to finish it.",
        (false, false) => "Another person's return of this submission to the firm has not finished, so it cannot also be overridden. They complete it by repeating it.",
    };

    /// <summary>403 (ISS-034, EB-D-244): the operator finish of a stranded decision is refused because the caller does not hold the
    /// billing-admin marker, or (for a stranded Override) the eBilling Override privilege, or sent no token. A check Dataverse did not answer
    /// is <see cref="CheckUnavailable"/> (#4351). Nothing is read about the submission before the marker is asked.</summary>
    public const string OperatorNotPermitted = "ebilling.blocked.operator_not_permitted";

    /// <summary>409 (ISS-034, EB-D-244): the operator finish found no stranded decision on a held submission (neither the Override's nor the
    /// Return's Decision Record exists), so there is nothing to finish. Nothing was written.</summary>
    public const string NothingStranded = "ebilling.blocked.nothing_stranded";

    /// <summary>The sentence with <see cref="NothingStranded"/>.</summary>
    public const string NothingStrandedDetail = "No recorded override or return of this submission is waiting to be finished.";

    /// <summary>409 (ISS-034, EB-D-244; review round 1): the operator finish found BOTH the Override's and the Return's Decision Record on a held
    /// submission, so neither is finished (ISS-031). Not resolved by any route: it needs support. Nothing was written.</summary>
    public const string BothDecisionsRecorded = "ebilling.blocked.both_decisions_recorded";

    /// <summary>The sentence with <see cref="BothDecisionsRecorded"/>.</summary>
    public const string BothDecisionsRecordedDetail =
        "Both an override and a return of this submission are recorded, so neither can be finished. Contact support.";

    /// <summary>409 (ISS-034, EB-D-244; review round 1): the operator finish was asked by the stranded decision's own decider, who finishes it by
    /// repeating their own decision on its own route (no operator record). Nothing was written.</summary>
    public const string OwnDecisionPending = "ebilling.blocked.own_decision_pending";

    /// <summary>The sentence with <see cref="OwnDecisionPending"/>.</summary>
    public const string OwnDecisionDetail =
        "This decision is yours and has not finished. Repeat your own decision to finish it; this route finishes another person's decision.";

    /// <summary>409: the Decision Record writer refused the decision for a reason a retry does not change (its subject or owner).</summary>
    public const string RecordRefused = "ebilling.blocked.record_refused";

    /// <summary>503: the invoice's lock could not be asked for, or the Decision Record could not be written, right now; nothing was changed. Retry.</summary>
    public const string RecordUnavailable = "ebilling.blocked.record_unavailable";

    /// <summary>503: a read could not be done right now. Retry.</summary>
    public const string Unavailable = "ebilling.blocked.unavailable";

    /// <summary>503 (#4351): Dataverse did not answer who the caller is, whether they hold the privilege, or their rights to close the invoice's
    /// Signals (#5004), so this request was refused before it wrote anything. Retry. Never <see cref="Unavailable"/>, which can follow a decision that
    /// stood: the Invoice Review page reads that code as "saved in part" and locks the form. On this code the page sets no lock and keeps one it
    /// already has, so it is also the answer when an earlier attempt saved a part; only the detail differs.</summary>
    public const string CheckUnavailable = "ebilling.blocked.check_unavailable";

    /// <summary>409 (task 095d-0, EB-D-185; Override only): the invoice has no firm, is held for one, or its post-Set-firm re-run is pending, so no
    /// Override (an ordinary release or a Procedure-hold release) is made. Return is not gated. Nothing was changed.</summary>
    public const string FirmMissing = "ebilling.override.firm_missing";

    /// <summary>The sentence a reviewer reads with <see cref="FirmMissing"/> when the invoice names no firm.</summary>
    public const string FirmMissingDetail = "This invoice has no firm. A reviewer must add the firm before the submission can be overridden.";

    /// <summary>The sentence with <see cref="FirmMissing"/> when the invoice is held for its firm (a firm set outside the pipeline does not count).</summary>
    public const string FirmHeldDetail = "This invoice is waiting for its firm to be assigned. The submission can be overridden once the firm is assigned.";

    /// <summary>The sentence with <see cref="FirmMissing"/> while the re-run after Set firm has not completed.</summary>
    public const string FirmRerunPendingDetail =
        "This invoice's firm was just assigned and its billing rules are being checked again. Try again when the check finishes.";

    /// <summary>The <see cref="FirmMissing"/> sentence for <paramref name="gate"/> (<see cref="InvoiceFirmGateResult.Open"/> has none and gets the no-firm sentence).</summary>
    public static string FirmDetailFor(InvoiceFirmGateResult gate) => gate switch
    {
        InvoiceFirmGateResult.HeldForFirm => FirmHeldDetail,
        InvoiceFirmGateResult.RerunPending => FirmRerunPendingDetail,
        _ => FirmMissingDetail,
    };
}

/// <summary>The body of the override and return routes. The reason is required; the note (task 095f-2c, EB-D-236, EB-D-240) is optional.
/// The decider is the authenticated caller.</summary>
public sealed record BlockedDecisionRequest(string? Reason, string? Note = null);

/// <summary>Who decided a blocked submission, when, why, and the Decision Record that holds it. Internal reviewers only.
/// <see cref="CompletedBySystemUserId"/> (ISS-034 iss034c, EB-D-253) is the user whose request made the write that completed the decision: the decider
/// on their own decision or its repeat, the operator on an operator finish (then <see cref="BySystemUserId"/> stays the stored decider). It is written in
/// the same write as the stamp and is null for a stamp written before it existed ("not recorded", never a fault).</summary>
public sealed record BlockedDecisionStamp(Guid RecordId, Guid BySystemUserId, DateTimeOffset On, string Reason, Guid? CompletedBySystemUserId = null);

/// <summary>One value a rule read (as stored on the submission, D-112 scrubbing already applied; none for a group withheld at read time, D-176).</summary>
public sealed record BlockedValueRead(string? Name, string? Value, int? Line, string? Field, decimal? Confidence, bool BelowReliabilityThreshold);

/// <summary>
/// One finding of the stored evaluation. <see cref="Blocking"/> is true for a finding that made the rejection rule reject; once the
/// submission is overridden those are marked <see cref="Overridden"/>, and they stay on the page: an override never deletes or rewrites a finding.
/// <see cref="DetailWithheld"/> is true, and <see cref="ValuesRead"/> empty, for a duplicate across a secure wall (D-112, at write time) and for
/// every finding of a (policy, subject, line) group holding a Duplicate whose earlier invoice the caller cannot read (D-176, at read time).
/// </summary>
public sealed record BlockedFindingView(
    int Index,
    string? RuleType,
    string? PolicyCode,
    Guid? PolicyVersionId,
    string? Clause,
    string? ClauseLocation,
    string? Subject,
    int? Line,
    string? ReasonCode,
    bool DetailWithheld,
    string? Consequence,
    bool Blocking,
    string? HeldBecause,
    bool Overridden,
    IReadOnlyList<BlockedValueRead> ValuesRead);

/// <summary>The read of a blocked submission (GET). <see cref="CanOverride"/> is true only for a caller who holds the eBilling Override privilege.</summary>
public sealed record BlockedSubmissionView
{
    public required Guid SubmissionId { get; init; }
    public Guid? InvoiceId { get; init; }
    public string? TrackingNumber { get; init; }
    public string? FirmInvoiceNumber { get; init; }
    public string? Channel { get; init; }
    public string? Status { get; init; }
    public string? OutcomeReasonCode { get; init; }

    /// <summary>One of <see cref="BlockedSubmissionStates"/>.</summary>
    public required string State { get; init; }

    /// <summary>The caller may override: the submission is blocked, its invoice is still held In Review, and the caller holds the privilege.</summary>
    public bool CanOverride { get; init; }

    /// <summary>The submission is blocked and its invoice has not been decided otherwise. Return needs no privilege (D-73); the route still needs the caller's rights on the submission.</summary>
    public bool CanReturn { get; init; }

    public IReadOnlyList<BlockedFindingView> Findings { get; init; } = [];
    public BlockedDecisionStamp? Override { get; init; }
    public BlockedDecisionStamp? Return { get; init; }

    /// <summary>ISS-034 (EB-D-244), a read-only hint: the one decision on this held submission that is recorded but has not finished; null
    /// when none, when both are recorded, or when the lookup could not be done. The finish route still decides.</summary>
    public BlockedStrandedDecision? StrandedDecision { get; init; }

    /// <summary>ISS-034 (EB-D-244), a read-only hint: the caller may finish <see cref="StrandedDecision"/> as an operator (they hold the
    /// billing-admin marker, and for an Override the eBilling Override privilege, they are not its decider, and the invoice is where the
    /// decision expects it). Any fault gives false. The finish route still decides.</summary>
    public bool CanFinishAsOperator { get; init; }
}

/// <summary>ISS-034 (EB-D-244): a decision recorded on a held submission that has not finished.</summary>
/// <param name="Verb"><c>Override</c> or <c>Return</c>.</param>
/// <param name="RecordId">Its writer-created Decision Record.</param>
/// <param name="CallerIsDecider">The caller is the person who recorded it (they finish it by repeating it).</param>
public sealed record BlockedStrandedDecision(string Verb, Guid RecordId, bool CallerIsDecider);

/// <summary>How an override or a return ended.</summary>
public enum BlockedDecisionKind
{
    /// <summary>Decided now; the Decision Record was written (or found, on a retry that finished an interrupted decision).</summary>
    Decided,

    /// <summary>The submission was already decided this way; nothing was written (a repeat is a no-op).</summary>
    AlreadyDecided,

    /// <summary>Refused; <see cref="BlockedDecisionResult.StatusCode"/> and <see cref="BlockedDecisionResult.ErrorCode"/> say why. Nothing was changed except what a retry finishes.</summary>
    Refused,
}

/// <summary>The result of an override or a return.</summary>
public sealed record BlockedDecisionResult
{
    public required BlockedDecisionKind Kind { get; init; }
    public int StatusCode { get; init; } = StatusCodes.Status200OK;
    public string? ErrorCode { get; init; }
    public string? Detail { get; init; }
    public Guid SubmissionId { get; init; }
    public Guid? InvoiceId { get; init; }
    public Guid? RecordId { get; init; }

    /// <summary><c>Overridden</c> or <c>Returned</c>; null when refused.</summary>
    public string? Outcome { get; init; }

    internal static BlockedDecisionResult Refuse(Guid submissionId, int status, string code, string detail, Guid? invoiceId = null) =>
        new() { Kind = BlockedDecisionKind.Refused, StatusCode = status, ErrorCode = code, Detail = detail, SubmissionId = submissionId, InvoiceId = invoiceId };
}

/// <summary>
/// Override and Return of a blocked internal submission (ebilling-r1 task 105; FR-19, FR-37, D-24, D-39, D-73, D-76, D-101, D-102).
/// </summary>
/// <remarks>
/// <para><b>What "blocked" is.</b> Task 049 persists a submission the rejection rule would reject, on the internal channel, as an invoice
/// In Review (D-101) whose submission is Rejected with the reason code <see cref="SubmissionReasonCodes.Blocked"/>. That is the HELD set
/// (<see cref="FinanceBaseValues.HeldSubmissionConditions"/>): the invoice is excluded from pending spend (D-102) and from approval. This
/// service is the only way out of it.</para>
/// <para><b>Override</b> (privilege "eBilling Override", a reason, one person). There is no second invoice-creation path: the invoice and
/// its lines already exist, so an override changes nothing in them. It (1) records <c>override-submission</c> under the invoice
/// (<see cref="BillingDecisionRecorder"/>, D-100), then (2) sets the submission Accepted with the code <see cref="SubmissionReasonCodes.Overridden"/>
/// and stores the decision (who, when, why, the record) in <c>sprk_findingsjson</c> under <c>override</c>. Accepted leaves the held set,
/// which releases the invoice to approval and to pending spend. The blocking findings are not touched: the stored findings keep them and
/// the read marks them Overridden (FR-37, I-5); their Signals are resolved by the decision (below).</para>
/// <para><b>Procedure holds (task 114; model 15 answer 3, the owner's 2026-10-21 "push it through").</b> 082c-2 holds an invoice whose work
/// dates fall in a Procedure gap, or whose Procedures could not be resolved, as <see cref="SubmissionReasonCodes.ProcedureGap"/> /
/// <see cref="SubmissionReasonCodes.ProceduresUnresolved"/>: an Internal submission is Blocked (above), an SPA submission is Accepted with the
/// Procedure reason. Both are released by this same Override: the Internal one as above, the Accepted one (<see cref="Disposition.ProcedureHeld"/>,
/// whatever the channel) by setting its reason code to <see cref="SubmissionReasonCodes.Overridden"/>, which is the released state
/// (<see cref="InvoiceProcedureHold.ReasonsOf(string?, string?)"/> reads a submission in it as holding no Procedure reason, so approval stops
/// refusing <c>ebilling.approve.procedure_held</c>). A gap finding is no deciding finding (it is a pipeline finding, never a 073 rejection), so
/// the stored findings need either a deciding finding or a stored Procedure hold; neither is a decision to make, the Override is the same. The
/// release records the Procedure hold(s) it released (the stored name and work date of a gap, the cause of an unresolved) in the record's
/// values. It is for THIS invoice only: it creates no Procedure Version, assignment, override row or Signal.</para>
/// <para><b>The review detail (task 114; ontology D-205 writer 5).</b> When the release lifts a Procedure hold, <c>sprk_invoice.sprk_reviewdetail</c>
/// is re-derived from the holds that REMAIN after it, through the one derivation (<see cref="InvoiceOpenHolds.ReasonsAfterAsync"/>), and written in
/// the SAME transaction as the submission's state, each row conditioned on the version this call read. The invoice is In Review (checked under
/// the lock, and its version is the condition). The detail is blank only when nothing else holds the invoice: a firm hold still open keeps it
/// "Waiting for the firm". An Override that lifts no Procedure hold writes no review detail.</para>
/// <para><b>The decision note (task 095f-2c; EB-D-236, EB-D-240).</b> The request may carry an optional note, checked by
/// <see cref="InvoiceCorrectionNote.Check"/> after the reason and before any read, lock or write (400 <c>ebilling.note_too_long</c> /
/// <c>ebilling.note_invalid_characters</c>; never truncated or stripped). Given, it is the Decision Record's <c>Values["note"]</c> (a key only
/// when a note is given, so a decision with no note hashes as before). Every Override writes the invoice in the release transaction: the update
/// carries <c>sprk_invoice.sprk_decisionnote</c> (the note, or with no note the required reason; the internal column, never shown to a firm),
/// beside the review detail when a hold is lifted, and still no status. A version fault applies neither update. A Return passes the note (or the
/// reason) to the lifecycle's <c>TransitionAsync</c> overload, so the column lands in the same conditional update as the status. The firm's own
/// <c>sprk_correctionnote</c> is never written here. A repeat that arrives after the record was written but before the state change finishes THAT
/// decision (review round 1): <see cref="DecisionRecordWriter.BillingStoredResolvedSet"/> carries the record's stored reason and note, and the
/// repeat uses them (the column, the stamp, the transition) and never asks the writer to record again, so it need not recall the first text. The
/// request's reason and note are ignored once a record exists. Only the stored decider may finish it (another person gets 409
/// <see cref="BlockedSubmissionErrors.DecisionConflict"/>, as reject and return answer a claim held by another approver), and a record whose
/// content cannot be read answers 503 with nothing written. The release's invoice update is conditioned on the invoice's row version; a fault on
/// the invoice's request alone is retried under the lock after a re-read (<see cref="InvoiceReviewService.MaxConditionalWriteAttempts"/> attempts
/// in all), a fault on the submission's is not.</para>
/// <para><b>Signals (D-122, the human-decision close agreed with ontology-r1).</b> An override and a return each resolve every Open or
/// Acknowledged Signal on the invoice and on its lines, of every policy: the set is read once and stored in <c>sprk_findingsjson</c> under
/// <see cref="HumanDecisionSetMember"/> BEFORE the record (049's way, with this decision's id), the record lists it
/// (<c>ResolvedSignalIds</c>), then each Signal is closed as Acted by the record naming the decider (app-identity writer, no
/// impersonation), then the state changes. A retry reuses the set the writer stored with the decision's record when one exists (K1),
/// else the findings' set, never a fresh read. A set read back from the findings column is not trusted as stored (F1-1); it is checked
/// (<see cref="StoredSignalSetCheck"/>: each Signal's subject from its ROW, the invoice or one of its lines; the read time inside the
/// submission's life), else 409 <see cref="BlockedSubmissionErrors.FindingsUnreadable"/>. When the set is not empty the caller must first
/// hold AppendTo on the invoice's core record and Write on every Signal's subject, a line's asked on its parent invoice (ontology-r1
/// 2026-10-20, D-90), asked as the caller; otherwise 403 <see cref="BlockedSubmissionErrors.NotAuthorized"/> and nothing is written. A
/// close that fails (a timeout, or a Signal that kept changing) warns and the rest are still attempted, and the decision stands (the
/// state change and the notification still happen), but it is then answered 503 <see cref="BlockedSubmissionErrors.Unavailable"/>, never
/// Decided or AlreadyDecided (2026-10-29, ontology-r1 review of #1911, F2: nothing else closes that Signal later). A repeat of a decided
/// submission re-runs the close over the WRITER-CREATED record's set with that record and its decider (never the stamp), writes no second
/// record, and answers AlreadyDecided only once every close is done, else 503 again.</para>
/// <para><b>Return</b> (no privilege, D-73; EB-D-203 extends it to a Blocked SPA submission: no privilege, and the Return notification uses the
/// submission's own channel; the route requires the caller's rights on the submission, and the reviewer still needs Write on the invoice). It records <c>return-to-firm</c>
/// under the invoice, moves the invoice In Review to Returned to Firm through the lifecycle service (FR-06, D-43), and sets the submission's
/// code to <see cref="SubmissionReasonCodes.Returned"/> with the decision in <c>return</c>.</para>
/// <para><b>Order and retries (074 caller obligations).</b> Everything runs under a per-invoice lock (<see cref="IIdempotencyService"/>,
/// key <see cref="LockKey"/>), so two decisions on one invoice never run together (K-4). Inside the lock the submission and invoice are
/// re-read, every refusal that needs no write is given first, the Decision Record's I/O-free refusals run (<c>Preflight</c>), the record
/// is written, and only then does anything change (K-3). The decision id is derived from the submission id (a submission can be overridden,
/// or returned, once), so a retry after any partial failure finds the same record and finishes; its content (decider and reason) is the
/// same on every attempt, built only from the stored findings and the call (K-5). The decider is the authenticated caller's
/// <c>systemuserid</c> from the on-behalf-of identity, never request input. The resolved Signals are the stored set (above), and the
/// policy version is the first deciding finding's, read from the stored findings. A submission ends with ONE decision (ISS-031): while the
/// OTHER verb's record exists (recorded, not finished), a decision is refused 409 <see cref="BlockedSubmissionErrors.OtherDecisionPending"/>
/// with nothing written, after the rights check; the caller repeats the pending decision to finish it.</para>
/// <para><b>Operator finish (ISS-034, EB-D-244).</b> Only a decision's own decider repeats it. When that person cannot, a billing admin who
/// also holds the stranded verb's own authority finishes it through <see cref="FinishStrandedAsync"/>: the same code path as the decider's
/// repeat (a flag on <c>DecideAsync</c> / <c>DecideLockedAsync</c>), from the stored record, crediting the stored decider, plus ONE
/// append-only <c>finish-stranded-decision</c> record of the operator's own (one per submission, verb and operator), written after every
/// no-write refusal and before the finish's first write.</para>
/// <para><b>Fail closed.</b> No privilege, a probe that faults, a caller that cannot be identified, a missing reason, an unreadable
/// finding set, a lock or read that faults, and a transition the lifecycle does not allow all refuse. Logs carry ids and codes only.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="BillingDecisionRecorder"/> (the record),
/// <see cref="IInvoiceLifecycleService"/> (the invoice move), <see cref="InvoiceSubmissionService"/> (the submission read for the
/// reviewer) and 049's persister, which already created the invoice. Extension: none of them decides a held submission; the recorder and
/// lifecycle service are callers' tools and 044's service only reads status for the submitter. Cost of doing nothing: an internal user
/// cannot accept a legitimately blocked invoice (a negotiated rate not yet in the rate card) or return it, so FR-19 and FR-37 fail and a
/// held invoice stays held forever, outside pending spend and approval.</para>
/// </remarks>
public sealed class SubmissionOverrideService
{
    internal const string Entity = FinanceBaseValues.SubmissionEntity;
    private const string ChannelColumn = "sprk_channel";
    private const string RowVersionColumn = "versionnumber";
    private const string StatusCodeColumn = "statuscode";
    private const int ReasonMaxLength = 2000;
    internal const string OverrideMember = "override";
    internal const string ReturnMember = "return";

    /// <summary>Task 114: the record's values that name the Procedure hold(s) an override released: the codes, and the stored detail of each
    /// (a gap's Procedure name and first gapped work date, an unresolved hold's cause).</summary>
    internal const string ReleasedHoldsValue = "releasedHolds";
    internal const string ReleasedHoldDetailValue = "releasedHoldDetail";

    /// <summary>The <c>sprk_findingsjson</c> member that stores the D-122 set an override or a return resolves, before its record:
    /// <c>{ "decisionId", "setReadAtUtc", "signals": [ { "id", "policyCode" } ], "subjects": [ { "entity", "id" } ] }</c>. Separate from
    /// 049's <c>resolvedSignalSet</c> (the automatic rejection's), which is left alone.</summary>
    internal const string HumanDecisionSetMember = "humanDecisionSignalSet";

    // Task 114: the invoice's version (the release's condition on its review detail write) and its firm (the derivation's HasNoFirm).
    private static readonly string[] InvoiceDecisionColumns =
        [StatusCodeColumn, "sprk_matter", "sprk_project", "sprk_regardingworkassignment", RowVersionColumn, InvoiceSubmissionPersister.InvoiceVendorOrg];
    internal const string OverrideActionCode = "override-submission";
    internal const string ReturnActionCode = "return-to-firm";
    private const string OverrideDeciderRole = "internal user with the eBilling Override privilege";
    private const string ReturnDeciderRole = "internal user";

    /// <summary>ISS-034 (EB-D-244): the operator's own step when finishing another person's stranded decision (catalog code
    /// <c>finish-stranded-decision</c>, subject the invoice).</summary>
    internal const string FinishActionCode = "finish-stranded-decision";

    /// <summary>The <see cref="FinishActionCode"/> record's values: the finished decision's action code and its Decision Record id.</summary>
    internal const string FinishedDecisionValue = "finishedDecision";
    internal const string FinishedRecordValue = "finishedRecord";
    private const string OperatorRole = "billing admin finishing another person's recorded decision";

    /// <summary>The <see cref="FinishActionCode"/> record's outcome (review round 1): the operator ASKED for the finish. The record is written
    /// before the finish's writes, which can still fail (a repeat completes them) or be completed by the decider's own repeat instead, so it
    /// never claims the decision finished; the finished decision's stamp and state say that.</summary>
    internal const string FinishRequestedOutcome = "FinishRequested";

    /// <summary>ISS-034 (EB-D-244): the billing-admin marker, EVERY check <see cref="BillingAdminAuthorization.Admin"/> declares, read at the
    /// time of the call (never cached in a static initializer, so a change to the declaration cannot fault the type's load). The service asks
    /// each of them (as the caller, fail closed; all must hold) so a refusal answers the stable
    /// <see cref="BlockedSubmissionErrors.OperatorNotPermitted"/> rather than a filter's generic denial.</summary>
    internal static IReadOnlyList<FinanceAuthorizationCheck> AdminMarkerChecks() => BillingAdminAuthorization.Admin().Checks;

    /// <summary>How long a decision may hold the invoice's lock. A decision is a few reads and writes; a crashed one is released by this.</summary>
    internal static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(2);

    private static readonly string[] SubmissionColumns =
    [
        ChannelColumn, InvoiceSubmissionPersister.SubmissionStatus, InvoiceSubmissionPersister.SubmissionReasonCode,
        InvoiceSubmissionPersister.SubmissionInvoice, InvoiceSubmissionPersister.SubmissionFindingsJson,
        TrackingNumberAllocator.TrackingNumberColumn, TrackingNumberAllocator.FirmInvoiceNumberColumn, RowVersionColumn,
        StoredSignalSetCheck.ProcessingStartColumn,
    ];

    private readonly IGenericEntityService _entities;
    private readonly IInvoiceLifecycleService _lifecycle;
    private readonly IIdempotencyService _idempotency;
    private readonly IEbillingNotificationSink _sink;
    private readonly CallerRecordAccessProbe _probe;
    private readonly IDataverseUserClient _user;
    private readonly EarlierInvoiceReadability _earlierInvoices;
    private readonly Func<BillingDecision, CancellationToken, Task<BillingDecisionRecordResult>> _record;
    private readonly Action<BillingDecision> _preflight;
    private readonly HumanDecisionSignalClose.CloseActed _closeActed;
    private readonly Func<string, Guid, Guid, CancellationToken, Task<DecisionRecordWriter.BillingStoredResolvedSet?>> _findStored;
    private readonly TimeProvider _time;
    private readonly JobSubmissionService? _jobs;

    /// <summary>Task 114: whether <see cref="InvoiceReviewDetail.Column"/> exists (the process-wide probe; a test sets its own).</summary>
    internal ReviewDetailColumnProbe ReviewDetailProbe { get; init; } = ReviewDetailColumnProbe.Shared;
    private readonly ILogger<SubmissionOverrideService> _logger;

    /// <param name="user">The CALLER's Dataverse client (OBO): the read's D-176 earlier-invoice check reads with it, never app-only (ADR-028).</param>
    public SubmissionOverrideService(
        IGenericEntityService entities,
        IInvoiceLifecycleService lifecycle,
        BillingDecisionRecorder recorder,
        IIdempotencyService idempotency,
        IEbillingNotificationSink sink,
        CallerRecordAccessProbe probe,
        IDataverseUserClient user,
        EarlierInvoiceReadability earlierInvoices,
        SignalWriter signals,
        ILogger<SubmissionOverrideService> logger,
        JobSubmissionService? jobs = null)
        : this(
            entities, lifecycle, idempotency, sink, probe, user, earlierInvoices, logger,
            (recorder ?? throw new ArgumentNullException(nameof(recorder))).RecordAsync,
            recorder.Preflight,
            (signals ?? throw new ArgumentNullException(nameof(signals))).CloseActedByDecisionAsync,
            recorder.FindStoredResolvedSetAsync,
            time: null,
            jobs: jobs)
    {
    }

    /// <summary>The seam the unit tests use: the recorder and the Signal writer are concrete, so they are passed as their calls (the pattern
    /// of 049's after-steps). <paramref name="findStored"/> is <see cref="BillingDecisionRecorder.FindStoredResolvedSetAsync"/> (the set,
    /// record id and decider of a decision's WRITER-CREATED record).</summary>
    internal SubmissionOverrideService(
        IGenericEntityService entities,
        IInvoiceLifecycleService lifecycle,
        IIdempotencyService idempotency,
        IEbillingNotificationSink sink,
        CallerRecordAccessProbe probe,
        IDataverseUserClient user,
        EarlierInvoiceReadability earlierInvoices,
        ILogger<SubmissionOverrideService> logger,
        Func<BillingDecision, CancellationToken, Task<BillingDecisionRecordResult>> record,
        Action<BillingDecision> preflight,
        HumanDecisionSignalClose.CloseActed closeActed,
        Func<string, Guid, Guid, CancellationToken, Task<DecisionRecordWriter.BillingStoredResolvedSet?>> findStored,
        TimeProvider? time = null,
        JobSubmissionService? jobs = null)
    {
        _jobs = jobs; // Task 152: null in a test seam; the DI path always supplies it (JobSubmissionService is a singleton).
        _closeActed = closeActed ?? throw new ArgumentNullException(nameof(closeActed));
        _findStored = findStored ?? throw new ArgumentNullException(nameof(findStored));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
        _idempotency = idempotency ?? throw new ArgumentNullException(nameof(idempotency));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _user = user ?? throw new ArgumentNullException(nameof(user));
        _earlierInvoices = earlierInvoices ?? throw new ArgumentNullException(nameof(earlierInvoices));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _record = record ?? throw new ArgumentNullException(nameof(record));
        _preflight = preflight ?? throw new ArgumentNullException(nameof(preflight));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// The lock key of every decision on one invoice. Tasks 103 and 104 (approve, reject, return of the invoice) take the same key, so an
    /// approval and an override of one invoice never run together (074 K-4).
    /// </summary>
    public static string LockKey(Guid invoiceId) => $"ebilling-invoice-decision:{invoiceId:N}";

    /// <summary>The Decision Record's decision id of a submission's override: deterministic, so a retry finds the same record.</summary>
    public static Guid OverrideDecisionIdFor(Guid submissionId) => InvoiceSubmissionPersister.IdOf($"ebilling-override-{submissionId:D}");

    /// <summary>The Decision Record's decision id of a blocked submission's return.</summary>
    public static Guid ReturnDecisionIdFor(Guid submissionId) => InvoiceSubmissionPersister.IdOf($"ebilling-blocked-return-{submissionId:D}");

    /// <summary>ISS-034 (EB-D-244): the decision id of <paramref name="operatorId"/>'s finish of a submission's stranded <paramref name="verb"/>:
    /// one per submission, verb and operator (review round 1, F1), so the same operator's repeat finds the same record and writes no second one,
    /// and another operator writes their own (a finish interrupted after its record never strands the decision again).</summary>
    internal static Guid OperatorFinishDecisionIdFor(Guid submissionId, Verb verb, Guid operatorId) =>
        InvoiceSubmissionPersister.IdOf($"ebilling-operator-finish-{submissionId:D}-{(verb == Verb.Override ? OverrideMember : ReturnMember)}-{operatorId:N}");

    // ═════════════════════════════════════════════════════════════════════════════════════════════════
    // Disposition
    // ═════════════════════════════════════════════════════════════════════════════════════════════════

    internal enum Disposition
    {
        Blocked,

        /// <summary>Task 114: Accepted, with a Procedure hold as its outcome reason (SPA's 082c-2 hold; whatever the channel). Overridable like a
        /// Blocked one; it has no Return (Return to Firm is the invoice's own route).</summary>
        ProcedureHeld,
        StillProcessing,
        Overridden,
        Returned,
        AcceptedByProcessing,
        Failed,
        NotInternal,
        NotBlocked,
    }

    /// <summary>
    /// Classifies a stored submission. Pure. Anything it does not recognise is NotInternal or NotBlocked (fail closed).
    /// <para>Task 165a (K3): the held and released states are decided from the outcome recorded in the field-secured findings
    /// (<see cref="RecordedDispositionOf"/>) where the columns (status, reason code, channel) disagree with it, so a genuine Override or Return
    /// is neither refused nor answered as already decided on the columns alone. Findings that are absent, unreadable or record
    /// another outcome leave the column classification, as before; a decision then still requires readable findings that store the hold
    /// (<see cref="StoredHoldMatches"/>), so nothing is released from the columns.</para>
    /// <para>Task 165a fix round 2: a submission whose status is Processing is StillProcessing, decided BEFORE the recorded outcome is read.
    /// The persister's commit writes the findings, the invoice link and the reason code and leaves the status Processing until its after-steps
    /// finish, so a recorded Blocked outcome is not yet decidable. The status can only refuse here, never release.</para>
    /// </summary>
    internal static Disposition Classify(Entity submission) =>
        IsProcessing(submission) ? Disposition.StillProcessing : ClassifyRecorded(submission);

    /// <summary>ISS-031 review round 1: the submission columns <see cref="IsHeldForOverride"/> reads (a reader outside this service, such as the
    /// invoice's reject and return, reads exactly these).</summary>
    internal static readonly string[] OverrideStateColumns =
    [
        ChannelColumn, InvoiceSubmissionPersister.SubmissionStatus, InvoiceSubmissionPersister.SubmissionReasonCode,
        InvoiceSubmissionPersister.SubmissionInvoice, InvoiceSubmissionPersister.SubmissionFindingsJson,
    ];

    /// <summary>ISS-031 review round 1: whether <paramref name="submission"/> is still held in a state an Override releases (Blocked, or a
    /// Procedure hold), by <see cref="Classify"/>, the one classification. False once an Override or a Return released it, and for every other
    /// state. Pure.</summary>
    internal static bool IsHeldForOverride(Entity submission) => Classify(submission) is Disposition.Blocked or Disposition.ProcedureHeld;

    /// <summary>The classification without the Processing check: the recorded outcome, else the columns.</summary>
    private static Disposition ClassifyRecorded(Entity submission) =>
        RecordedDispositionOf(submission.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionFindingsJson)) ?? ClassifyByColumns(submission);

    private static bool IsProcessing(Entity submission) =>
        submission.GetAttributeValue<OptionSetValue>(InvoiceSubmissionPersister.SubmissionStatus)?.Value == (int)InvoiceSubmissionStatus.Processing;

    /// <summary>
    /// Task 165a: the disposition the recorded outcome in the field-secured findings decides, or null when it decides none (pure): a valid
    /// <c>override</c> stamp is Overridden and a valid <c>return</c> stamp Returned (each written only in the release's own write, and dropped
    /// by a re-run that re-holds); otherwise <c>kind</c> Blocked is Blocked, and an Accepted outcome whose recorded reason is a Procedure hold
    /// is ProcedureHeld. Absent, unreadable, or any other outcome: null (the columns decide).
    /// </summary>
    internal static Disposition? RecordedDispositionOf(string? findingsJson)
    {
        if (string.IsNullOrWhiteSpace(findingsJson))
        {
            return null;
        }

        try
        {
            if (JsonNode.Parse(findingsJson) is not JsonObject root)
            {
                return null;
            }

            if (InvoiceBlockedHold.IsValidStamp(ReadStamp(root, OverrideMember)))
            {
                return Disposition.Overridden;
            }

            if (InvoiceBlockedHold.IsValidStamp(ReadStamp(root, ReturnMember)))
            {
                return Disposition.Returned;
            }

            var kind = root[InvoiceBlockedHold.KindMember] is JsonValue k && k.TryGetValue<string>(out var text) ? text : null;
            var reason = root["reasonCode"] is JsonValue r && r.TryGetValue<string>(out var code) ? code : null;
            return kind switch
            {
                nameof(SubmissionEvaluationKind.Blocked) => Disposition.Blocked,
                nameof(SubmissionEvaluationKind.Accepted) or nameof(SubmissionEvaluationKind.AcceptedUncoded)
                    when reason is SubmissionReasonCodes.ProcedureGap or SubmissionReasonCodes.ProceduresUnresolved => Disposition.ProcedureHeld,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>The classification from the columns alone (before task 165a, the whole of <see cref="Classify"/>).</summary>
    private static Disposition ClassifyByColumns(Entity submission)
    {
        var status = submission.GetAttributeValue<OptionSetValue>(InvoiceSubmissionPersister.SubmissionStatus)?.Value;
        var code = submission.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionReasonCode);

        // Task 114: whatever the channel, an Accepted submission with a Procedure hold as its reason is held, and one an Override released is
        // Overridden. (Any other non-internal submission, and every internal one that is not Blocked, is classified as before.)
        if (status == (int)InvoiceSubmissionStatus.Accepted)
        {
            if (string.Equals(code, SubmissionReasonCodes.ProcedureGap, StringComparison.Ordinal)
                || string.Equals(code, SubmissionReasonCodes.ProceduresUnresolved, StringComparison.Ordinal))
            {
                return Disposition.ProcedureHeld;
            }

            if (string.Equals(code, SubmissionReasonCodes.Overridden, StringComparison.Ordinal))
            {
                // F1 review round: the code alone is not a release, so only the code WITH the Override's stamp (InvoiceProcedureHold.IsReleased,
                // the one definition) is Overridden. Without it, findings that store a hold keep the submission held (a genuine Override can still
                // proceed and record, and the stamp it writes is what releases it); findings that store none classify as before, below.
                var json = submission.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionFindingsJson);
                if (InvoiceProcedureHold.IsReleased(code, json))
                {
                    return Disposition.Overridden;
                }

                if (InvoiceProcedureHold.ReasonsOf(code, json).Count > 0)
                {
                    return Disposition.ProcedureHeld;
                }
            }
        }

        if (submission.GetAttributeValue<OptionSetValue>(ChannelColumn)?.Value != (int)InvoiceSubmissionChannel.Internal)
        {
            return Disposition.NotInternal;
        }

        return status switch
        {
            (int)InvoiceSubmissionStatus.Failed => Disposition.Failed,
            (int)InvoiceSubmissionStatus.Accepted =>
                string.Equals(code, SubmissionReasonCodes.Overridden, StringComparison.Ordinal) ? Disposition.Overridden : Disposition.AcceptedByProcessing,
            (int)InvoiceSubmissionStatus.Rejected => code switch
            {
                SubmissionReasonCodes.Blocked => Disposition.Blocked,
                SubmissionReasonCodes.Returned => Disposition.Returned,
                _ => Disposition.NotBlocked,
            },
            (int)InvoiceSubmissionStatus.Processing =>
                string.Equals(code, SubmissionReasonCodes.Blocked, StringComparison.Ordinal) ? Disposition.StillProcessing : Disposition.NotBlocked,
            _ => Disposition.NotBlocked,
        };
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════
    // Read
    // ═════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The state of a submission for the review screens, with its stored findings (blocking ones marked, and Overridden once overridden) and
    /// whether THIS caller may override. Read app-only; the route's filter has decided the caller may read the submission. Null when the
    /// submission does not exist; a read fault throws <see cref="InvoiceSubmissionService.ReadUnavailable"/> (503).
    /// <para><b>D-176 (#2118, task 119 round 2).</b> A stored Duplicate finding quotes an earlier submission (<c>duplicateOf.invoiceId</c>,
    /// <c>duplicateOf.trackingNumber</c>, <c>duplicateOf.lineIndex</c>) and the duplicated line's values. They are returned only when the
    /// caller's own read returns that earlier invoice: <see cref="DuplicateDetailGate"/> (the helper the Invoice Review read model uses, over
    /// <see cref="EarlierInvoiceReadability"/>), one check per response with the caller's <see cref="IDataverseUserClient"/>. #2294 / DEF-043:
    /// a number-only Duplicate is withheld (no number is looked up); a same-invoice repeat is judged by the caller's Read of the submission's
    /// own invoice (<c>sprk_invoice</c>, refused to app-only generic writers). Otherwise every
    /// finding of the (policy, subject, line) group is returned with <c>detailWithheld</c> and no values read. A fault withholds every
    /// Duplicate group; the view still loads. This view carries no sentence, so there is none to replace.</para>
    /// </summary>
    public async Task<BlockedSubmissionView?> GetAsync(Guid submissionId, string? callerBearerToken, CancellationToken ct)
    {
        if (submissionId == Guid.Empty)
        {
            return null;
        }

        Entity? row;
        try
        {
            row = await _entities.RetrieveAsync(Entity, submissionId, SubmissionColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsNotFound(ex))
        {
            return null;
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogWarning(ex, "Blocked submission {SubmissionId} could not be read", submissionId);
            throw InvoiceSubmissionService.ReadUnavailable();
        }

        if (row is null)
        {
            return null;
        }

        var disposition = Classify(row);
        var invoiceId = row.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.SubmissionInvoice)?.Id;
        var json = row.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionFindingsJson);
        var root = ParseRoot(json);
        var overrideStamp = ReadStamp(root, OverrideMember);
        var returnStamp = ReadStamp(root, ReturnMember);

        // The shown state of a Processing submission is what its record says so far (display only); nothing is offered for it (below).
        var shown = disposition == Disposition.StillProcessing ? ClassifyRecorded(row) : disposition;
        var state = shown switch
        {
            Disposition.Blocked or Disposition.ProcedureHeld or Disposition.StillProcessing => BlockedSubmissionStates.Blocked,
            Disposition.Overridden => BlockedSubmissionStates.Overridden,
            Disposition.Returned => BlockedSubmissionStates.Returned,
            _ => BlockedSubmissionStates.NotBlocked,
        };

        var canOverride = false;
        var canReturn = false;
        BlockedStrandedDecision? strandedDecision = null;
        var canFinishAsOperator = false;
        // F1-a: a sprk_invoice link to an invoice the submission did not create is refused by Override and Return, so neither is offered.
        if (disposition is Disposition.Blocked or Disposition.ProcedureHeld && invoiceId is { } held && InvoiceBlockedHold.IsOwnSubmission(held, submissionId))
        {
            InvoiceLifecycleStatus? invoiceStatus;
            try
            {
                invoiceStatus = await ReadInvoiceStatusAsync(held, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, ct))
            {
                _logger.LogWarning(ex, "Invoice {InvoiceId} of blocked submission {SubmissionId} could not be read", held, submissionId);
                throw InvoiceSubmissionService.ReadUnavailable();
            }

            canReturn = disposition == Disposition.Blocked
                && invoiceStatus is InvoiceLifecycleStatus.InReview or InvoiceLifecycleStatus.ReturnedToFirm;
            canOverride = invoiceStatus == InvoiceLifecycleStatus.InReview
                && await EbillingOverridePrivilege.HoldsAsync(_probe, callerBearerToken, _logger, ct).ConfigureAwait(false);

            // ISS-034 (EB-D-244): read-only hints for the operator finish; the POST still decides. A stranded Override is finishable only on an
            // In Review invoice, where canOverride IS the caller's Override privilege answer, so it is reused, not asked again (review round 1).
            (strandedDecision, canFinishAsOperator) = await StrandedHintAsync(
                submissionId, held, disposition, invoiceStatus, overridePrivilegeHeld: canOverride, callerBearerToken, ct).ConfigureAwait(false);
        }

        var overridden = overrideStamp is not null;
        var findings = ReadFindings(root, overridden);
        var withheld = await DuplicateDetailGate.WithheldGroupsAsync(
            findings, GroupOf, f => f.ValuesRead.Select(v => (v.Name, v.Value)), f => f.ReasonCode, invoiceId,
            _earlierInvoices, _user, _logger, "Blocked submission", ct).ConfigureAwait(false);
        return new BlockedSubmissionView
        {
            SubmissionId = submissionId,
            InvoiceId = invoiceId,
            TrackingNumber = row.GetAttributeValue<string>(TrackingNumberAllocator.TrackingNumberColumn),
            FirmInvoiceNumber = row.GetAttributeValue<string>(TrackingNumberAllocator.FirmInvoiceNumberColumn),
            Channel = row.GetAttributeValue<OptionSetValue>(ChannelColumn)?.Value == (int)InvoiceSubmissionChannel.Internal ? "Internal" : "Other",
            Status = row.GetAttributeValue<OptionSetValue>(InvoiceSubmissionPersister.SubmissionStatus)?.Value is { } s
                && Enum.IsDefined(typeof(InvoiceSubmissionStatus), s) ? ((InvoiceSubmissionStatus)s).ToString() : null,
            OutcomeReasonCode = row.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionReasonCode),
            State = state,
            CanOverride = canOverride,
            CanReturn = canReturn,
            Findings = withheld.Count == 0 ? findings : findings.Select(f => Withhold(f, withheld)).ToList(),
            Override = overrideStamp,
            Return = returnStamp,
            StrandedDecision = strandedDecision,
            CanFinishAsOperator = canFinishAsOperator,
        };
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════
    // Override and Return
    // ═════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Accepts a blocked internal submission despite its blocking failure. The caller MUST hold the eBilling Override privilege (checked here,
    /// on every call, as the caller); the reason is required. A repeat is a no-op with no new Decision Record.
    /// </summary>
    public Task<BlockedDecisionResult> OverrideAsync(Guid submissionId, string? reason, string? callerBearerToken, CancellationToken ct) =>
        OverrideAsync(submissionId, reason, note: null, callerBearerToken, ct);

    /// <summary>Task 095f-2c (EB-D-236, EB-D-240): <see cref="OverrideAsync(Guid, string?, string?, CancellationToken)"/> with the optional decision
    /// <paramref name="note"/> (null, empty or whitespace-only means none).</summary>
    public Task<BlockedDecisionResult> OverrideAsync(Guid submissionId, string? reason, string? note, string? callerBearerToken, CancellationToken ct) =>
        DecideAsync(Verb.Override, submissionId, reason, note, callerBearerToken, ct);

    /// <summary>
    /// Returns a blocked submission to the firm (D-73: no privilege; EB-D-203: a Blocked SPA submission too, also with no privilege, while the
    /// reviewer still needs Write on the invoice). The reason is required. A repeat is a no-op with no new Decision Record.
    /// </summary>
    public Task<BlockedDecisionResult> ReturnAsync(Guid submissionId, string? reason, string? callerBearerToken, CancellationToken ct) =>
        ReturnAsync(submissionId, reason, note: null, callerBearerToken, ct);

    /// <summary>Task 095f-2c (EB-D-236, EB-D-240): <see cref="ReturnAsync(Guid, string?, string?, CancellationToken)"/> with the optional decision
    /// <paramref name="note"/> (null, empty or whitespace-only means none).</summary>
    public Task<BlockedDecisionResult> ReturnAsync(Guid submissionId, string? reason, string? note, string? callerBearerToken, CancellationToken ct) =>
        DecideAsync(Verb.Return, submissionId, reason, note, callerBearerToken, ct);

    /// <summary>
    /// ISS-034 (#2888, EB-D-244): a billing admin finishes ANOTHER person's blocked Override or Return that was recorded (its writer-created
    /// Decision Record exists) but did not finish, exactly as it was recorded. Which decision is stranded is derived here, never taken from the
    /// request. The finish is the decision's own repeat (the same code path as <see cref="OverrideAsync(Guid, string?, string?, string?, CancellationToken)"/>
    /// and <see cref="ReturnAsync(Guid, string?, string?, string?, CancellationToken)"/>): the stored reason, note, Signal set and decider, the same
    /// lock, re-read, firm gate, holds derivation, release, transition and notification. The operator's <paramref name="reason"/> and
    /// <paramref name="note"/> (checked by the same rules as a decision's) never replace the stored ones: they go on the operator's own
    /// append-only <c>finish-stranded-decision</c> record, written after every refusal that needs no write and before the finish's first write.
    /// </summary>
    /// <remarks>
    /// <para><b>Order.</b> (1) The caller, then the billing-admin marker (every check of <see cref="AdminMarkerChecks"/>), as the caller and before anything
    /// about the submission is read: 403 <see cref="BlockedSubmissionErrors.OperatorNotPermitted"/>, or 503 <see cref="BlockedSubmissionErrors.CheckUnavailable"/> when Dataverse gave no answer (#4351). (2) The reason and note (400). (3) The
    /// submission is read (404, 503). (4) The stranded verb: a finished decision is that verb (its repeat answers AlreadyDecided, with the
    /// existing repair and re-close, and no operator record); on a held submission exactly one of the two writer-created records must exist
    /// (neither: 409 <see cref="BlockedSubmissionErrors.NothingStranded"/>; both: 409 <see cref="BlockedSubmissionErrors.BothDecisionsRecorded"/>;
    /// a lookup fault: 503). (5) For an Override, the eBilling Override privilege (403 <see cref="BlockedSubmissionErrors.OperatorNotPermitted"/>, or 503 as in 1).
    /// (6) The invoice lock and everything a decision does under it; the FR-51 rights are asked as the operator (403), and the stored decider
    /// must be someone else (the decider is told to repeat their own decision: 409 <see cref="BlockedSubmissionErrors.OwnDecisionPending"/>).
    /// (7) The stamp must fit the findings column (409 findings_too_large), before any write. (8) The operator's own record, one per submission,
    /// verb and operator, then the finish's writes.</para>
    /// </remarks>
    public Task<BlockedDecisionResult> FinishStrandedAsync(Guid submissionId, string? reason, string? note, string? callerBearerToken, CancellationToken ct) =>
        DecideAsync(requestedVerb: null, submissionId, reason, note, callerBearerToken, ct, operatorFinish: true);

    internal enum Verb { Override, Return }

    private async Task<BlockedDecisionResult> DecideAsync(
        Verb? requestedVerb, Guid submissionId, string? reason, string? rawNote, string? token, CancellationToken ct, bool operatorFinish = false)
    {
        // ── 1. Who is asking, and may they. Before anything is read, so a refusal says nothing about the submission. ──
        //    Every fault refuses, but never as a missing right (#4351): the caller is told to try again, not that they lost it. ──
        var decider = await ResolveCallerAsync(token, ct).ConfigureAwait(false);
        if (decider is null && !string.IsNullOrWhiteSpace(token))
        {
            // The route's filter has just asked Dataverse as this caller, so no identity here is a fault, not a person Dataverse does not know.
            _logger.LogWarning("A decision on submission {SubmissionId} refused: the caller's identity was not answered", submissionId);
            return CheckUnavailable(submissionId);
        }

        if (decider is null && requestedVerb == Verb.Return)
        {
            _logger.LogWarning("Return of submission {SubmissionId} refused: the request carries no caller token", submissionId);
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status403Forbidden, BlockedSubmissionErrors.DeciderUnverified,
                "The caller could not be identified, so the decision cannot be attributed.");
        }

        if (operatorFinish)
        {
            // ISS-034 (EB-D-244): the billing-admin marker, asked as the caller BEFORE the submission is read. The stranded verb's own authority
            // (the Override privilege) is asked once the verb is known (step 3b), still before the lock and any write.
            var marker = await AdminMarkerAnswerAsync(token, ct).ConfigureAwait(false);
            if (decider is null || marker != CallerPrivilegeAnswer.Held)
            {
                _logger.LogWarning("Operator finish of submission {SubmissionId} refused: the billing-admin marker answered {Answer}", submissionId, marker);
                return marker == CallerPrivilegeAnswer.Faulted ? CheckUnavailable(submissionId) : OperatorNotPermitted(submissionId);
            }
        }
        else if (requestedVerb == Verb.Override)
        {
            var held = await OverrideAnswerAsync(token, ct).ConfigureAwait(false);
            if (decider is null || held != CallerPrivilegeAnswer.Held)
            {
                _logger.LogWarning("Override of submission {SubmissionId} refused: the eBilling Override privilege answered {Answer}", submissionId, held);
                return held == CallerPrivilegeAnswer.Faulted
                    ? CheckUnavailable(submissionId)
                    : BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status403Forbidden, BlockedSubmissionErrors.NotPermitted,
                        "Overriding a blocked submission needs the eBilling Override privilege.");
            }
        }

        // ── 2. The reason. ──
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status400BadRequest, BlockedSubmissionErrors.ReasonRequired, "A reason is required.");
        }

        if (trimmed.Length > ReasonMaxLength)
        {
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status400BadRequest, BlockedSubmissionErrors.ReasonTooLong,
                $"The reason may be at most {ReasonMaxLength} characters.");
        }

        // ── 2b. Task 095f-2c (design 1.1): the note by the one shared rule, after the reason and before any read, lock or write; never truncated
        //    or stripped. ──
        var checkedNote = InvoiceCorrectionNote.Check(rawNote);
        if (InvoiceCorrectionNote.DecisionRefusalOf(checkedNote.Refusal) is { } noteRefusal)
        {
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status400BadRequest, noteRefusal.Code, noteRefusal.Detail);
        }

        var note = checkedNote.Value;

        // ── 3. Read, and every refusal that needs no write or lock. ──
        Entity? row;
        try
        {
            row = await ReadSubmissionAsync(submissionId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogWarning(ex, "Submission {SubmissionId} could not be read for a decision", submissionId);
            return Unavailable(submissionId);
        }

        if (row is null)
        {
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status404NotFound, BlockedSubmissionErrors.NotFound, "The submission was not found.");
        }

        // ── 3b. ISS-034 (EB-D-244): the operator finish derives the stranded verb (never from the request), then asks that verb's own authority. ──
        Verb verb;
        if (!operatorFinish)
        {
            verb = requestedVerb ?? throw new ArgumentNullException(nameof(requestedVerb));
        }
        else
        {
            var (stranded, notStranded) = await StrandedVerbAsync(row, submissionId, ct).ConfigureAwait(false);
            if (notStranded is not null)
            {
                return notStranded;
            }

            verb = stranded;
            var held = verb == Verb.Override ? await OverrideAnswerAsync(token, ct).ConfigureAwait(false) : CallerPrivilegeAnswer.Held;
            if (held != CallerPrivilegeAnswer.Held)
            {
                _logger.LogWarning("Operator finish of submission {SubmissionId} refused: the eBilling Override privilege answered {Answer}", submissionId, held);
                return held == CallerPrivilegeAnswer.Faulted ? CheckUnavailable(submissionId) : OperatorNotPermitted(submissionId);
            }
        }

        if (Refusal(verb, Classify(row), submissionId, row.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.SubmissionInvoice)?.Id) is { } early)
        {
            if (early.Kind == BlockedDecisionKind.AlreadyDecided
                && await RepairReleasedColumnsAsync(verb, row, early.InvoiceId, ct).ConfigureAwait(false) is { } unrepaired)
            {
                return unrepaired;
            }

            if (early.Kind == BlockedDecisionKind.AlreadyDecided
                && await RecloseAsync(verb, row, token, ct).ConfigureAwait(false) > 0)
            {
                // A repeat finishes a close that failed (the stored set, the writer-created record). While one still fails it is never
                // answered AlreadyDecided: 503, and the next repeat tries again (F2).
                return Unavailable(submissionId, early.InvoiceId);
            }

            return early;
        }

        if (row.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.SubmissionInvoice)?.Id is not { } invoiceId || invoiceId == Guid.Empty)
        {
            _logger.LogError("Blocked submission {SubmissionId} links no invoice; it cannot be decided", submissionId);
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.InvoiceNotHeld,
                "The submission has no invoice to release or return.");
        }

        if (!InvoiceBlockedHold.IsOwnSubmission(invoiceId, submissionId))
        {
            // F1-a (ontology-r1 round 2): the persister only ever links the invoice derived from the submission id (049 requires the
            // same). Any other invoice link is refused: deciding it would record and move an invoice the caller may hold no Write on.
            _logger.LogWarning("Submission {SubmissionId} links invoice {InvoiceId}, not the invoice it created; it cannot be decided", submissionId, invoiceId);
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.InvoiceNotHeld,
                "The submission's invoice is not the one it created, so there is nothing to release or return.");
        }

        // ── 4. One decision at a time per invoice (074 K-4). ──
        var key = LockKey(invoiceId);
        var owner = Guid.NewGuid().ToString("N");
        bool acquired;
        try
        {
            acquired = await _idempotency.TryAcquireProcessingLockAsync(key, owner, LockDuration, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            // Not Unavailable (#4300): the page reads that code as "saved in part", and here nothing was written. The stored
            // decision is not read yet, so the text speaks of this attempt only: an earlier one may have saved a part (#5004).
            _logger.LogWarning(ex, "The decision lock for invoice {InvoiceId} could not be taken", invoiceId);
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status503ServiceUnavailable, BlockedSubmissionErrors.RecordUnavailable,
                "The decision could not be recorded right now. This attempt changed nothing. Try again.", invoiceId);
        }

        if (!acquired)
        {
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.InProgress,
                "Another decision on this invoice is running. Try again shortly.", invoiceId);
        }

        try
        {
            return await DecideLockedAsync(verb, submissionId, invoiceId, trimmed, note, decider!.Value, token, ct, operatorFinish).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await _idempotency.ReleaseProcessingLockAsync(key, owner, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The lock expires by itself; a failed release must not turn a finished decision into an error.
                _logger.LogWarning(ex, "The decision lock for invoice {InvoiceId} could not be released; it expires on its own", invoiceId);
            }
        }
    }

    private async Task<BlockedDecisionResult> DecideLockedAsync(
        Verb verb, Guid submissionId, Guid invoiceId, string reason, string? note, Guid decider, string? token, CancellationToken ct, bool operatorFinish = false)
    {
        // Re-read under the lock: what was read before it may have been decided by the call that held it.
        Entity? row;
        Entity? invoice;
        try
        {
            row = await ReadSubmissionAsync(submissionId, ct).ConfigureAwait(false);
            invoice = await ReadInvoiceAsync(invoiceId, InvoiceDecisionColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogWarning(ex, "Submission {SubmissionId} or its invoice {InvoiceId} could not be read for a decision", submissionId, invoiceId);
            return Unavailable(submissionId, invoiceId);
        }

        if (row is null)
        {
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status404NotFound, BlockedSubmissionErrors.NotFound, "The submission was not found.", invoiceId);
        }

        if (Refusal(verb, Classify(row), submissionId, invoiceId) is { } refused)
        {
            if (refused.Kind == BlockedDecisionKind.AlreadyDecided
                && await RepairReleasedColumnsAsync(verb, row, invoiceId, ct).ConfigureAwait(false) is { } unrepaired)
            {
                return unrepaired;
            }

            if (refused.Kind == BlockedDecisionKind.AlreadyDecided
                && await RecloseAsync(verb, row, token, ct).ConfigureAwait(false) > 0)
            {
                return Unavailable(submissionId, invoiceId);
            }

            return refused;
        }

        var invoiceStatus = StatusOf(invoice);

        // The invoice must still be where the decision expects it. Override releases a HELD invoice, so it must be In Review. Return
        // moves an In Review invoice, or finishes an interrupted return (the invoice already Returned to Firm, the submission not yet).
        // Task 097: a Superseded invoice (closed by its correction) is neither, so both verbs refuse it as not held.
        var invoiceOk = verb == Verb.Override
            ? invoiceStatus == InvoiceLifecycleStatus.InReview
            : invoiceStatus is InvoiceLifecycleStatus.InReview or InvoiceLifecycleStatus.ReturnedToFirm;
        if (!invoiceOk)
        {
            var code = invoiceStatus == InvoiceLifecycleStatus.ReturnedToFirm ? BlockedSubmissionErrors.AlreadyReturned : BlockedSubmissionErrors.InvoiceNotHeld;
            _logger.LogWarning("Submission {SubmissionId}: invoice {InvoiceId} is {Status}, not where a {Verb} expects it", submissionId, invoiceId, invoiceStatus, verb);
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, code,
                "The invoice is not held for review, so there is nothing to " + (verb == Verb.Override ? "release." : "return."), invoiceId);
        }

        var findingsJson = row.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionFindingsJson);
        var stored = InvoiceSubmissionAfterSteps.StoredFindings.Parse(findingsJson);
        var disposition = Classify(row);
        if (stored is null || stored.InvoiceId != invoiceId || !StoredHoldMatches(disposition, stored))
        {
            _logger.LogWarning("Submission {SubmissionId}: the stored findings are missing, unreadable, name another invoice or are not a blocked evaluation", submissionId);
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.FindingsUnreadable,
                "The stored findings of this submission cannot be read, so the decision cannot be recorded.", invoiceId);
        }

        // ── D-122: the Signals this decision resolves. The set the WRITER stored with this decision's record wins (K1: a retry, also one
        //    across a deploy); else a set stored in the findings for THIS decision, checked (F1-1: that column is not trusted as stored); else it is
        //    read now. The subjects are always the Signal ROWS' (never the findings'), each the invoice or one of its lines. ──
        var decisionId = verb == Verb.Override ? OverrideDecisionIdFor(submissionId) : ReturnDecisionIdFor(submissionId);
        DecisionRecordWriter.BillingStoredResolvedSet? recordedSet;
        try
        {
            recordedSet = await _findStored(verb == Verb.Override ? OverrideActionCode : ReturnActionCode, invoiceId, decisionId, ct).ConfigureAwait(false);
        }
        catch (DecisionRecordRefusedException ex)
        {
            return RecordRefusal(submissionId, invoiceId, ex);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogWarning(ex, "Submission {SubmissionId}: whether its decision is already recorded could not be checked", submissionId);
            return Unavailable(submissionId, invoiceId);
        }

        InvoiceSubmissionAfterSteps.ResolvedSignalSet signalSet;
        IReadOnlyList<(string Entity, Guid Id)> subjects;
        // Task 114b F1: the set the caller's rights (FR-51) are asked on. It is the set as determined, BEFORE the hold filter below, because the
        // Decision Record is core-bound and the review detail is an invoice write even when the filter leaves no Signal to close.
        InvoiceSubmissionAfterSteps.ResolvedSignalSet authSet;
        IReadOnlyList<(string Entity, Guid Id)> authSubjects;
        var storeSet = false;
        IReadOnlyList<(InvoiceSubmissionAfterSteps.ResolvedSignal Signal, string SubjectEntity, Guid SubjectId)>? freshOpen = null;
        try
        {
            StoredSignalSetCheck.Result check;
            if (recordedSet is not null)
            {
                signalSet = new InvoiceSubmissionAfterSteps.ResolvedSignalSet(
                    recordedSet.SetReadAtUtc ?? DateTime.MinValue,
                    recordedSet.Signals.Select(s => new InvoiceSubmissionAfterSteps.ResolvedSignal(s.SignalId, s.PolicyCode)).ToList());
                check = await StoredSignalSetCheck.SubjectsAsync(_entities, invoiceId, signalSet, ct).ConfigureAwait(false);
            }
            else if (ReadHumanDecisionSet(ParseRoot(findingsJson), decisionId) is { } held)
            {
                signalSet = held;
                check = await StoredSignalSetCheck.CheckAsync(_entities, _time, invoiceId, held,
                    row.GetAttributeValue<DateTime?>(StoredSignalSetCheck.ProcessingStartColumn), ct).ConfigureAwait(false);
            }
            else
            {
                var read = await InvoiceSubmissionAfterSteps.ReadOpenSignalSetWithSubjectsAsync(_entities, _time, invoiceId, _logger, ct).ConfigureAwait(false);
                (signalSet, storeSet, freshOpen) = (read.Set, true, read.Open);
                check = new StoredSignalSetCheck.Result(true, null, read.Subjects);
            }

            if (!check.Trusted)
            {
                _logger.LogWarning("Submission {SubmissionId}: the stored Signal set of its {Verb} cannot be trusted ({Why}); nothing was changed", submissionId, verb, check.Why);
                return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.FindingsUnreadable,
                    "The stored findings of this submission cannot be read, so the decision cannot be recorded.", invoiceId);
            }

            subjects = check.Subjects;
            (authSet, authSubjects) = (signalSet, subjects);

            if (!storeSet && verb == Verb.Override && signalSet.Signals.Count == 0)
            {
                // Replay of a stored set that is empty (no Signal was open, or the 114b filter left none): the rights are asked on what is open NOW,
                // unfiltered, so a retry by another caller cannot write the record and the review detail unasked. A read only; the replayed
                // decision (the stored set, the closes) is not changed. Nothing open now asks nothing, as for a first attempt.
                var now = await InvoiceSubmissionAfterSteps.ReadOpenSignalSetWithSubjectsAsync(_entities, _time, invoiceId, _logger, ct).ConfigureAwait(false);
                (authSet, authSubjects) = (now.Set, now.Subjects);
            }
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogWarning(ex, "Submission {SubmissionId}: the Signals of invoice {InvoiceId} could not be read", submissionId, invoiceId);
            return Unavailable(submissionId, invoiceId);
        }

        // ── FR-51, before any write and before any other read (114 position; 114b F1): closing Signals (app identity, no impersonation) needs the
        //    caller's rights, asked as the caller, on the set BEFORE the hold filter. An unauthorised caller gets 403 before the review-detail probe
        //    or the app-only holds read, so a fault in those cannot answer 503 first. ──
        //    #5004: this attempt has written nothing, but a set stored for this decision (in its record or in the findings) or an invoice already
        //    Returned to Firm is an earlier attempt's write.
        var earlierSaved = !storeSet || invoiceStatus == InvoiceLifecycleStatus.ReturnedToFirm;
        if (await AuthorizeCloseAsync(submissionId, invoiceId, invoice!, authSet, authSubjects, token, earlierSaved, ct).ConfigureAwait(false) is { } denied)
        {
            return denied;
        }

        // ── ISS-031 (#2882): one blocked submission ends with ONE decision. The OTHER verb's writer-created record is looked up through the same
        //    lookup; when it exists, that decision was recorded but did not finish (its release, closes or transition failed: the submission is
        //    still held, else the refusals above answered). Finishing this verb now would leave an Override record on a returned invoice, or a
        //    Return record on a released one, so it is refused 409 and nothing is written; that decision's own decider repeats it to finish it (the
        //    detail tells the caller whether that is them: review round 1, F1). After the
        //    rights (403 first, as for the same verb's stored decider below) and the not-held checks above (a finished other decision already
        //    answers already_overridden / already_returned / invoice_not_held there, and needs no read here), and BEFORE the same verb's stored
        //    record is used, so a state with both records (reachable only before this fix) is never finished either way. A fault answers as the
        //    same verb's lookup does: 503, nothing written. ──
        var otherVerb = verb == Verb.Override ? Verb.Return : Verb.Override;
        DecisionRecordWriter.BillingStoredResolvedSet? otherRecorded;
        try
        {
            otherRecorded = await _findStored(
                otherVerb == Verb.Override ? OverrideActionCode : ReturnActionCode,
                invoiceId,
                otherVerb == Verb.Override ? OverrideDecisionIdFor(submissionId) : ReturnDecisionIdFor(submissionId),
                ct).ConfigureAwait(false);
        }
        catch (DecisionRecordRefusedException ex)
        {
            return RecordRefusal(submissionId, invoiceId, ex);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogWarning(ex, "Submission {SubmissionId}: whether its other decision is already recorded could not be checked", submissionId);
            return Unavailable(submissionId, invoiceId);
        }

        if (otherRecorded is not null)
        {
            _logger.LogWarning("Submission {SubmissionId}: its {OtherVerb} is recorded ({RecordId}) but not finished, so a {Verb} is refused; nothing was changed",
                submissionId, otherVerb, otherRecorded.RecordId, verb);
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.OtherDecisionPending,
                BlockedSubmissionErrors.OtherDecisionPendingDetail(
                    pendingIsOverride: otherVerb == Verb.Override, callerIsDecider: otherRecorded.ConfirmedByUserId == decider), invoiceId);
        }

        // ── 095f-2c review round 1 (F1, found in passing): a writer-created record already exists, so this call finishes THAT decision. As 105
        //    does for its Signals and as reject and return do for their repeat, it is finished as the record holds it: the request's reason and
        //    note no longer matter, the column takes the STORED note (or reason), and the record is never asked for again (so a repeat that cannot
        //    recall the first text is not refused). The decider is the stored one: another person's unfinished decision is theirs to complete
        //    (the same rule as reject and return's "claimed"; nothing is written over it). A record that cannot be read fails closed. After the
        //    rights (re-check: a caller without them gets 403, as before the fix, not a 409 that tells them a decision is pending). ──
        // ── ISS-034 (EB-D-244): the operator finish. The stranded record must exist (it did before the lock; records are append-only, so this is
        //    the re-check under it), and it must be ANOTHER person's: its own decider is told to repeat their decision, with no operator record.
        //    From here on the decision is the stored decider's (the stamp, the holds derivation and the Signal closes credit them, exactly as their
        //    own repeat would); the operator's reason and note are kept only for the operator's own record. ──
        var operatorId = decider;
        var (operatorReason, operatorNote) = (reason, note);
        if (operatorFinish)
        {
            if (recordedSet is null)
            {
                _logger.LogWarning("Operator finish of submission {SubmissionId}: no {Verb} record under the lock; nothing was changed", submissionId, verb);
                return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.NothingStranded,
                    BlockedSubmissionErrors.NothingStrandedDetail, invoiceId);
            }

            if (recordedSet.ConfirmedByUserId == operatorId)
            {
                _logger.LogWarning("Operator finish of submission {SubmissionId}: the caller is the {Verb}'s own decider; nothing was changed", submissionId, verb);
                return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.OwnDecisionPending,
                    BlockedSubmissionErrors.OwnDecisionDetail, invoiceId);
            }

            if (recordedSet.ConfirmedByUserId is not { } storedDecider || storedDecider == Guid.Empty)
            {
                // A human decision's record always names its decider (K3); one that names none cannot be finished in anyone's name.
                _logger.LogWarning("Operator finish of submission {SubmissionId}: Decision Record {RecordId} of its {Verb} names no decider; nothing was changed",
                    submissionId, recordedSet.RecordId, verb);
                return Unavailable(submissionId, invoiceId);
            }

            decider = storedDecider;
        }

        if (recordedSet is not null)
        {
            if (recordedSet.ConfirmedByUserId != decider)
            {
                _logger.LogWarning("Submission {SubmissionId}: its {Verb} was recorded by another decider (or none); nothing was changed", submissionId, verb);
                return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.DecisionConflict,
                    "Another person's decision on this submission has not finished. They complete it by repeating it.", invoiceId);
            }

            if (!recordedSet.StoredContentReadable || string.IsNullOrWhiteSpace(recordedSet.Reason))
            {
                _logger.LogWarning("Submission {SubmissionId}: the stored Decision Record {RecordId} of its {Verb} cannot be read as a decision; nothing was changed",
                    submissionId, recordedSet.RecordId, verb);
                return Unavailable(submissionId, invoiceId);
            }

            (reason, note) = (recordedSet.Reason, recordedSet.Note);
        }

        // ── Task 095d-0 (EB-D-185, ontology-r1 2026-11-05): a firm comes first. Override only (Return stays open). After the rights (403 first), and BEFORE
        //    the holds derivation, the set's store, the Decision Record and the Signal closes, so a refused request leaves nothing for a retry to
        //    trip over. A read fault answers 503 with nothing written. ──
        long overrideInvoiceVersion = 0;
        if (verb == Verb.Override)
        {
            InvoiceFirmGateResult gate;
            try
            {
                gate = await InvoiceFirmGate.CheckAsync(_entities, invoice!, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, ct))
            {
                _logger.LogWarning("Submission {SubmissionId}: the firm gate of invoice {InvoiceId} could not be read ({ExceptionType}); nothing was written",
                    submissionId, invoiceId, ex.GetType().Name);
                return Unavailable(submissionId, invoiceId);
            }

            if (gate != InvoiceFirmGateResult.Open)
            {
                _logger.LogWarning("Override of submission {SubmissionId}: invoice {InvoiceId} is not open for decisions ({Gate}); nothing was written", submissionId, invoiceId, gate);
                return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.FirmMissing,
                    BlockedSubmissionErrors.FirmDetailFor(gate), invoiceId);
            }

            // Task 095f-2c: the release always writes the invoice (its internal decision note), so its version is the condition of the release
            // transaction for every override, not only one that lifts a Procedure hold. Checked here, before any write.
            if (RowVersionOf(invoice!) is not { } readInvoiceVersion)
            {
                _logger.LogWarning("Invoice {InvoiceId} was read without a row version; the release of submission {SubmissionId} is not written", invoiceId, submissionId);
                return Unavailable(submissionId, invoiceId);
            }

            overrideInvoiceVersion = readInvoiceVersion;
        }

        // ── Task 114 (F4 review round; 114b order change): the holds that REMAIN are derived BEFORE any write (the set store, the Decision Record,
        //    the Signal closes), so a fault reading them leaves nothing behind (503, no record, no closed Signal) while the hold stays in force. The
        //    derivation does not depend on the record: it asks "what remains once this submission reads as released", through a provisional stamp
        //    (the decision id; the real stamp, with the record id, is written below). 114b: it also runs BEFORE the Decision
        //    Record's build and the set's store (after the authorisation, which asks on the unfiltered set), because the same answer decides which Signals this decision may close (a Signal whose hold still
        //    stands stays open), so the record's resolved set, the stored set and the close all name the same Signals. ──
        var liftsProcedureHold = verb == Verb.Override && InvoiceProcedureHold.ReasonsOf(row).Count > 0;
        var holdBearingOpen = verb == Verb.Override && freshOpen is { } openNow && openNow.Any(s => IsHoldBearingSignal(s.Signal, s.SubjectEntity, s.SubjectId, invoiceId));
        (long InvoiceVersion, int? ReviewDetail)? releaseDetail = null;
        IReadOnlySet<string>? remaining = null;
        if (liftsProcedureHold || holdBearingOpen)
        {
            try
            {
                var writesDetail = liftsProcedureHold && await ReviewDetailProbe.IsPresentAsync(_entities, _logger, ct).ConfigureAwait(false);
                if (writesDetail || holdBearingOpen)
                {
                    // 095f-2c re-check F2: the one derivation, shared with the release retry (ReReadInvoiceForReleaseAsync), so both write the same detail.
                    remaining = await ReasonsAfterReleaseAsync(invoice!, submissionId, findingsJson!, decisionId, decider, reason, ct).ConfigureAwait(false);
                    if (writesDetail)
                    {
                        releaseDetail = (overrideInvoiceVersion, InvoiceReviewDetail.ReviewDetailOf(remaining));
                    }
                }
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, ct))
            {
                // Held, not guessed: nothing is written. The type only: a message can name rows.
                _logger.LogWarning("Submission {SubmissionId}: the holds that remain on invoice {InvoiceId} could not be read ({ExceptionType}); nothing was written",
                    submissionId, invoiceId, ex.GetType().Name);
                return Unavailable(submissionId, invoiceId);
            }
        }

        // ── Task 114b (ontology D-201 ruling, 2026-11-05): a human decision closes a Signal as Acted, and names it in its record's resolved set,
        //    ONLY if the decision released that Signal's hold. The shared SubmissionIntegrity Signal of the invoice carries every hold reason of
        //    every submission linked to it (firm_missing, procedure_gap, procedures_unresolved); while ANY reason remains after this release it
        //    stays Open, with no Decision Record link (the 095d-2 re-run closes it as ConditionCleared once every reason clears). Only on a FRESH
        //    read: a set already stored (with the record, or in the findings by an earlier attempt of this decision) is replayed verbatim, so a
        //    retry names the same Signals. ──
        if (storeSet && freshOpen is { } read0 && remaining is { Count: > 0 } && holdBearingOpen)
        {
            var kept = read0.Where(s => !IsHoldBearingSignal(s.Signal, s.SubjectEntity, s.SubjectId, invoiceId)).ToList();
            _logger.LogInformation(
                "Submission {SubmissionId}: {Count} Signal(s) of invoice {InvoiceId} stay open because the hold(s) {Holds} remain; the decision resolves {Resolved}",
                submissionId, read0.Count - kept.Count, invoiceId, string.Join(",", remaining.Order(StringComparer.Ordinal)), kept.Count);
            var keptIds = kept.Select(s => s.Signal.Id).ToHashSet();
            signalSet = new InvoiceSubmissionAfterSteps.ResolvedSignalSet(signalSet.SetReadAtUtc, signalSet.Signals.Where(s => keptIds.Contains(s.Id)).ToList());
            subjects = kept.Select(s => (s.SubjectEntity, s.SubjectId)).Distinct().ToList();
        }

        // A decision whose record already exists (above) is not built again: it is finished from the stored record, never recorded a second time.
        BillingDecision? decision = null;
        if (recordedSet is null)
        {
            decision = BuildDecision(verb, stored, submissionId, invoiceId, decider, reason, signalSet, ChannelNameOf(row), note);
            try
            {
                _preflight(decision);
            }
            catch (DecisionRecordRefusedException ex)
            {
                _logger.LogWarning("Submission {SubmissionId}: the decision would be refused before any write ({Reason})", submissionId, ex.Reason);
                return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status400BadRequest, BlockedSubmissionErrors.DecisionInvalid,
                    "The decision is not valid.", invoiceId);
            }
        }

        // ── ISS-034 review round 1 (F4): the decision's stamp must fit the findings column, and a decision that cannot store it is refused HERE,
        //    before any write (the set's store, the Decision Record, the operator's record, the Signal closes), not after them. The stamp written
        //    below differs from this one only in its record id and time, and both are fixed-width ("D" Guid, round-trip "O" time), so the length
        //    checked here is the length written. The check after the closes stays as a backstop. ──
        var withSet = storeSet ? WithHumanDecisionSet(findingsJson!, decisionId, signalSet, subjects) : null;
        var stampMember = verb == Verb.Override ? OverrideMember : ReturnMember;
        if (WithStamp(withSet ?? findingsJson!, stampMember, new BlockedDecisionStamp(recordedSet?.RecordId ?? decisionId, decider, _time.GetUtcNow(), reason, operatorId)).Length
            > InvoiceSubmissionPersister.FindingsJsonMaxLength)
        {
            _logger.LogWarning("Submission {SubmissionId}: its {Verb} does not fit the stored findings; nothing was written", submissionId, verb);
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.FindingsTooLarge,
                "The decision could not be added to the stored findings.", invoiceId);
        }

        // ── The set is stored BEFORE the record (049's way), so a retry closes exactly it. ──
        if (withSet is not null)
        {
            if (withSet.Length > InvoiceSubmissionPersister.FindingsJsonMaxLength)
            {
                return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.FindingsTooLarge,
                    "The decision could not be added to the stored findings.", invoiceId);
            }

            var stored0 = await StoreHumanDecisionSetAsync(verb, submissionId, invoiceId, row, disposition, withSet, ct).ConfigureAwait(false);
            if (stored0.Stop is { } storeStopped)
            {
                return storeStopped;
            }

            (row, findingsJson) = (stored0.Row, stored0.FindingsJson);
        }

        // ── ISS-034 (EB-D-244): the operator's own step, ONE append-only record, written after every refusal that needs no write (the rights, the
        //    firm gate, the invoice's and the submission's row versions, the holds derivation, the stamp's size) and before the finish's first write (the Signal
        //    closes below; an operator finish never stores a set or records the decision again, because its record exists). So every finish has
        //    it, and a finish interrupted after it completes on the next call with the same one. ──
        if (operatorFinish
            && await RecordOperatorFinishAsync(verb, submissionId, invoiceId, recordedSet!, row, operatorId, operatorReason, operatorNote, ct).ConfigureAwait(false) is { } operatorRefused)
        {
            return operatorRefused;
        }

        // ── Record first (074 K-3): a refusal here leaves the submission and the invoice exactly as they were. A decision whose record
        //    already exists is not recorded again (095f-2c review round 1): its stored record is the one the state change below names. ──
        Guid recordId;
        var alreadyRecorded = recordedSet is not null;
        if (recordedSet is not null)
        {
            recordId = recordedSet.RecordId;
        }
        else
        {
            try
            {
                var recorded = await _record(decision!, ct).ConfigureAwait(false);
                (recordId, alreadyRecorded) = (recorded.RecordId, recorded.AlreadyRecorded);
            }
            catch (DecisionRecordRefusedException ex) when (ex.Reason == DecisionRecordRefusalReason.OwnerRefused && signalSet.Signals.Count > 0)
            {
                // ── DEF-030 (#2145): 049's shrink path. The writer refuses a record that lists a Signal which no longer exists, and every retry
                //    replays the stored set, so without this the decision is refused 409 for good. When some listed Signals are gone, ONLY those
                //    are removed (the read time is kept), the smaller set is stored for this decision, and the record is tried ONCE more with it;
                //    a refusal then is answered as any refusal. When nothing is missing, the refusal stands. ──
                var shrink = await RecordWithoutMissingSignalsAsync(
                    verb, stored, submissionId, invoiceId, decider, reason, note, decisionId, row, disposition, findingsJson!, signalSet, ex, ct).ConfigureAwait(false);
                if (shrink.Stop is { } shrinkStopped)
                {
                    return shrinkStopped;
                }

                (row, findingsJson, signalSet) = (shrink.Row, shrink.FindingsJson, shrink.Set);
                (recordId, alreadyRecorded) = (shrink.Recorded!.RecordId, shrink.Recorded.AlreadyRecorded);
            }
            catch (DecisionRecordRefusedException ex)
            {
                return RecordRefusal(submissionId, invoiceId, ex);
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, ct))
            {
                _logger.LogError(ex, "Submission {SubmissionId}: the Decision Record could not be written", submissionId);
                return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status503ServiceUnavailable, BlockedSubmissionErrors.RecordUnavailable,
                    "The decision could not be recorded right now. Nothing was changed. Try again.", invoiceId);
            }
        }

        // ── The stored set, closed as Acted by the record naming the decider (a retry: AlreadyClosedByThisRecord). Every Signal is still
        //    attempted and the state change below still runs (the decision stands, as for a line decision), but a close that failed is
        //    counted: nothing else closes that Signal later, so the answer is 503 unavailable, never Decided (F2). A finished decision
        //    closes under the STORED decider (095f-2a round 2; it is the caller's, checked above). ──
        var signalsNotClosed = await HumanDecisionSignalClose.CloseSetAsync(_closeActed, signalSet, recordId, recordedSet?.ConfirmedByUserId ?? decider, _logger, ct).ConfigureAwait(false);

        // ── Then change state. A failure from here on leaves a record a retry finds and finishes. ──
        if (verb == Verb.Return && invoiceStatus == InvoiceLifecycleStatus.InReview)
        {
            InvoiceTransitionResult moved;
            try
            {
                // 095f-2c (EB-D-240): the invoice's internal decision note lands in the same conditional update as the status, holding the
                // note, or with no note the required reason. A repeat that finds the invoice already Returned to Firm moves nothing and so
                // writes no note (the column keeps the first one).
                moved = await _lifecycle.TransitionAsync(invoiceId, InvoiceLifecycleStatus.ReturnedToFirm, note ?? reason, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, ct))
            {
                _logger.LogError(ex, "Submission {SubmissionId}: invoice {InvoiceId} could not be moved to Returned to Firm", submissionId, invoiceId);
                return Unavailable(submissionId, invoiceId);
            }

            if (!moved.Succeeded)
            {
                _logger.LogWarning("Submission {SubmissionId}: invoice {InvoiceId} was not returned ({Reason})", submissionId, invoiceId, moved.Reason);
                var code = moved.Reason == InvoiceTransitionReasons.ConcurrentChange ? BlockedSubmissionErrors.ConcurrentChange : BlockedSubmissionErrors.InvoiceNotHeld;
                return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, code,
                    "The invoice could not be returned. Nothing further was changed; try again.", invoiceId);
            }
        }

        var stamp = new BlockedDecisionStamp(recordId, decider, _time.GetUtcNow(), reason, operatorId);
        var member = verb == Verb.Override ? OverrideMember : ReturnMember;
        var newJson = WithStamp(findingsJson!, member, stamp);
        if (newJson.Length > InvoiceSubmissionPersister.FindingsJsonMaxLength)
        {
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.FindingsTooLarge,
                "The decision could not be added to the stored findings.", invoiceId);
        }

        var fields = new Dictionary<string, object>
        {
            [InvoiceSubmissionPersister.SubmissionReasonCode] = verb == Verb.Override ? SubmissionReasonCodes.Overridden : SubmissionReasonCodes.Returned,
            [InvoiceSubmissionPersister.SubmissionFindingsJson] = newJson,
        };
        if (verb == Verb.Override)
        {
            fields[InvoiceSubmissionPersister.SubmissionStatus] = new OptionSetValue((int)InvoiceSubmissionStatus.Accepted);
        }

        if (RowVersionOf(row) is not { } version)
        {
            _logger.LogWarning("Submission {SubmissionId} was read without a row version; its decision is not written", submissionId);
            return Unavailable(submissionId, invoiceId);
        }

        // ── Task 114 (ontology D-205 writer 5): an Override that lifts a Procedure hold writes the invoice's review detail, derived BEFORE the
        //    record (above) from the holds that REMAIN, in the SAME transaction as the submission's state, each row conditioned on the version read.
        //    Task 095f-2c (EB-D-240): every Override writes that transaction, because the invoice's internal decision note (the note, or with no
        //    note the required reason) lands with the release; the review detail is in it only when a Procedure hold is lifted. ──
        //
        //    095f-2c review round 1 (F1): the invoice's version is the release's condition, so ANY unrelated write to the invoice between the
        //    read and the release (a totals recalculation, a line decision, a form edit; none takes this lock) faults the release on the invoice's
        //    request. That is retried under the same lock, as the lifecycle's TransitionAsync retries its own conditional write: the invoice is
        //    re-read, must still be In Review with its firm gate open, the review detail is re-derived when it is written, and the release is sent
        //    again, up to MaxConditionalWriteAttempts in all. A fault of the submission's request is not retried, and an exhausted bound answers
        //    as before (409 concurrent_change, nothing applied).
        var releaseAttempt = 0;
        while (true)
        {
            releaseAttempt++;
            IReadOnlyList<OrganizationRequest>? releaseTransaction = verb == Verb.Override
                ? BuildReleaseTransaction(submissionId, fields, version, invoiceId, overrideInvoiceVersion,
                    writesReviewDetail: releaseDetail is not null, releaseDetail?.ReviewDetail, note ?? reason)
                : null;

            try
            {
                if (releaseTransaction is null)
                {
                    await _entities.BulkUpdateIfRowVersionsMatchAsync(Entity, [(submissionId, fields, version)], ct).ConfigureAwait(false);
                }
                else
                {
                    await _entities.ExecuteTransactionAsync(releaseTransaction, ct).ConfigureAwait(false);
                }

                break;
            }
            catch (Exception ex) when (IsVersionConflict(ex))
            {
                var conflictSide = releaseTransaction is null ? ReleaseConflictSide.Submission : ConflictSideOf(ex);
                if (conflictSide == ReleaseConflictSide.Invoice && releaseAttempt < InvoiceReviewService.MaxConditionalWriteAttempts)
                {
                    _logger.LogWarning("Submission {SubmissionId}: invoice {InvoiceId} changed before its release was written (attempt {Attempt} of {MaxAttempts}); re-reading it",
                        submissionId, invoiceId, releaseAttempt, InvoiceReviewService.MaxConditionalWriteAttempts);
                    var reread = await ReReadInvoiceForReleaseAsync(
                        submissionId, invoiceId, releaseDetail is not null, findingsJson!, decisionId, decider, reason, ct).ConfigureAwait(false);
                    if (reread.Refusal is { } stop)
                    {
                        return stop;
                    }

                    overrideInvoiceVersion = reread.InvoiceVersion;
                    releaseDetail = releaseDetail is null ? null : (reread.InvoiceVersion, reread.ReviewDetail);
                    continue;
                }

                var afterConflict = await AfterConflictAsync(verb, submissionId, invoiceId, recordId, ct, conflictSide).ConfigureAwait(false);

                // A concurrent run finished the state change, but this run's closes failed: the repeat (AlreadyDecided) re-runs them.
                return signalsNotClosed > 0 && afterConflict.Kind == BlockedDecisionKind.AlreadyDecided
                    ? Unavailable(submissionId, invoiceId)
                    : afterConflict;
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, ct))
            {
                _logger.LogError(ex, "Submission {SubmissionId}: the decision could not be written to it", submissionId);
                return Unavailable(submissionId, invoiceId);
            }
        }

        _logger.LogInformation("Submission {SubmissionId} {Outcome} by {Decider}; invoice {InvoiceId}, Decision Record {RecordId}, already recorded {AlreadyRecorded}, Signals not closed {SignalsNotClosed}",
            submissionId, verb == Verb.Override ? "overridden" : "returned", decider, invoiceId, recordId, alreadyRecorded, signalsNotClosed);
        if (operatorFinish)
        {
            _logger.LogInformation("Submission {SubmissionId}: the {Verb} recorded by {Decider} was finished by operator {Operator}", submissionId, verb, decider, operatorId);
        }

        // Task 152 (FR-43): an override releases the hold without a status move (a Return moves the status, and the lifecycle service re-indexes
        // that), so the index document is rebuilt here. The change is the override's decision id (one per submission). Best effort; never fails the decision.
        if (verb == Verb.Override)
        {
            await InvoiceChangeJobs.TryEnqueueAsync(
                _jobs, _logger, invoiceId, $"o{decisionId.ToString("N", CultureInfo.InvariantCulture)}").ConfigureAwait(false);
        }

        await NotifyDecidedAsync(
            verb, submissionId, invoiceId,
            row.GetAttributeValue<OptionSetValue>(ChannelColumn)?.Value == (int)InvoiceSubmissionChannel.Internal ? InvoiceSubmissionChannel.Internal : InvoiceSubmissionChannel.Spa,
            ct).ConfigureAwait(false);

        if (signalsNotClosed > 0)
        {
            // The decision stands (the record, the state change and the notification are done), but a Signal is still Open with no Decision
            // Record link. The repeat finds the decided submission (AlreadyDecided) and re-runs the close over the writer-created record's set
            // (RecloseAsync): no second record, and the answer is Decided / AlreadyDecided only once every close is done.
            _logger.LogWarning("Submission {SubmissionId}: {Count} Signal close(s) of Decision Record {RecordId} did not finish; answering unavailable so the decision is repeated to complete them",
                submissionId, signalsNotClosed, recordId);
            return Unavailable(submissionId, invoiceId);
        }

        return new BlockedDecisionResult
        {
            Kind = BlockedDecisionKind.Decided,
            SubmissionId = submissionId,
            InvoiceId = invoiceId,
            RecordId = recordId,
            Outcome = verb == Verb.Override ? "Overridden" : "Returned",
        };
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════
    // ISS-034 (EB-D-244): the operator finish of a stranded decision
    // ═════════════════════════════════════════════════════════════════════════════════════════════════

    private static BlockedDecisionResult OperatorNotPermitted(Guid submissionId) =>
        BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status403Forbidden, BlockedSubmissionErrors.OperatorNotPermitted,
            "Finishing another person's recorded decision needs billing administration rights, and for an override the eBilling Override privilege.");

    /// <summary>The CALLER's answer for the eBilling Override privilege (<see cref="EbillingOverridePrivilege.AnswerAsync"/>).</summary>
    private Task<CallerPrivilegeAnswer> OverrideAnswerAsync(string? token, CancellationToken ct) =>
        EbillingOverridePrivilege.AnswerAsync(_probe, token, EbillingOverridePrivilege.PrivilegeName, _logger, ct);

    /// <summary>Whether the CALLER holds the billing-admin marker, for a read that only shows it: false for a "no" and every fault.</summary>
    private async Task<bool> HoldsAdminMarkerAsync(string? token, CancellationToken ct) =>
        await AdminMarkerAnswerAsync(token, ct).ConfigureAwait(false) == CallerPrivilegeAnswer.Held;

    /// <summary>The CALLER's answer for the billing-admin marker: EVERY check of <see cref="AdminMarkerChecks"/>, each asked as the caller, all of
    /// which must hold; the first other answer is the answer. A declaration with no check, or with a check that is not a table privilege (which
    /// this service cannot ask), is answered not held (fail closed): repeating the request cannot help.</summary>
    private async Task<CallerPrivilegeAnswer> AdminMarkerAnswerAsync(string? token, CancellationToken ct)
    {
        var checks = AdminMarkerChecks();
        if (checks.Count == 0 || checks.Any(c => c.Path != FinanceCheckPath.Privilege))
        {
            _logger.LogError("The billing-admin marker declares no check, or a check that is not a table privilege; the operator finish is refused (fail closed)");
            return CallerPrivilegeAnswer.NotHeld;
        }

        foreach (var check in checks)
        {
            var answer = await EbillingOverridePrivilege.AnswerAsync(_probe, token, check.Operation, _logger, ct).ConfigureAwait(false);
            if (answer != CallerPrivilegeAnswer.Held)
            {
                return answer;
            }
        }

        return CallerPrivilegeAnswer.Held;
    }

    /// <summary>
    /// The verb an operator finish acts on, derived from the submission and its writer-created records (never from the request). A finished
    /// decision is that verb (its repeat answers AlreadyDecided). On a held submission exactly ONE of the two records must exist: neither is 409
    /// <see cref="BlockedSubmissionErrors.NothingStranded"/>, both is 409 <see cref="BlockedSubmissionErrors.BothDecisionsRecorded"/> (no finish
    /// either way, as ISS-031), and a lookup fault is 503. Any other state is refused as a decision would refuse it. Nothing is written.
    /// </summary>
    private async Task<(Verb Verb, BlockedDecisionResult? Refusal)> StrandedVerbAsync(Entity row, Guid submissionId, CancellationToken ct)
    {
        var disposition = Classify(row);
        var linked = row.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.SubmissionInvoice)?.Id;
        switch (disposition)
        {
            case Disposition.Overridden:
                return (Verb.Override, null);
            case Disposition.Returned:
                return (Verb.Return, null);
            case Disposition.Blocked or Disposition.ProcedureHeld:
                break;
            default:
                return (Verb.Override, Refusal(Verb.Override, disposition, submissionId, linked)
                    ?? BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.NotBlocked, "The submission is not blocked.", linked));
        }

        if (linked is not { } invoiceId || invoiceId == Guid.Empty || !InvoiceBlockedHold.IsOwnSubmission(invoiceId, submissionId))
        {
            // F1-a, as for a decision: only the invoice the submission created is decided, so only its records are looked up.
            _logger.LogWarning("Operator finish of submission {SubmissionId}: it links no invoice, or not the one it created; nothing to finish", submissionId);
            return (Verb.Override, BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.InvoiceNotHeld,
                "The submission's invoice is not the one it created, so there is nothing to finish."));
        }

        DecisionRecordWriter.BillingStoredResolvedSet? overrideRecorded;
        DecisionRecordWriter.BillingStoredResolvedSet? returnRecorded;
        try
        {
            overrideRecorded = await _findStored(OverrideActionCode, invoiceId, OverrideDecisionIdFor(submissionId), ct).ConfigureAwait(false);
            returnRecorded = await _findStored(ReturnActionCode, invoiceId, ReturnDecisionIdFor(submissionId), ct).ConfigureAwait(false);
        }
        catch (DecisionRecordRefusedException ex)
        {
            return (Verb.Override, RecordRefusal(submissionId, invoiceId, ex));
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogWarning(ex, "Operator finish of submission {SubmissionId}: whether a decision is recorded could not be checked", submissionId);
            return (Verb.Override, Unavailable(submissionId, invoiceId));
        }

        return (overrideRecorded, returnRecorded) switch
        {
            (not null, not null) => (Verb.Override, BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict,
                BlockedSubmissionErrors.BothDecisionsRecorded, BlockedSubmissionErrors.BothDecisionsRecordedDetail, invoiceId)),
            (null, null) => (Verb.Override, BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict,
                BlockedSubmissionErrors.NothingStranded, BlockedSubmissionErrors.NothingStrandedDetail, invoiceId)),
            (not null, null) => (Verb.Override, null),
            _ => (Verb.Return, null),
        };
    }

    /// <summary>
    /// The operator's own step: ONE <see cref="FinishActionCode"/> record under the invoice, confirmed by the operator, naming the finished
    /// decision and its record. Its decision id is per submission, verb and operator (review round 1, F1): a record this operator already wrote
    /// for this finish is reused (no second record; the repeat's text is ignored, as a decider's repeat ignores its own), and another operator
    /// writes their own, so a finish interrupted after its record by an operator who then leaves never strands the decision again. Null when the
    /// record exists (now or before); otherwise the refusal, with nothing written.
    /// </summary>
    private async Task<BlockedDecisionResult?> RecordOperatorFinishAsync(
        Verb verb, Guid submissionId, Guid invoiceId, DecisionRecordWriter.BillingStoredResolvedSet finished, Entity row, Guid operatorId,
        string operatorReason, string? operatorNote, CancellationToken ct)
    {
        // The submission's version is the condition of the finish's state write; checked here so that refusal cannot follow the operator record.
        if (RowVersionOf(row) is null)
        {
            _logger.LogWarning("Submission {SubmissionId} was read without a row version; the operator finish is not written", submissionId);
            return Unavailable(submissionId, invoiceId);
        }

        var decision = BuildOperatorFinishDecision(verb, submissionId, invoiceId, finished.RecordId, finished.ConfirmedByUserId, operatorId, operatorReason, operatorNote);
        try
        {
            _preflight(decision);
        }
        catch (DecisionRecordRefusedException ex)
        {
            _logger.LogWarning("Operator finish of submission {SubmissionId}: its record would be refused before any write ({Reason})", submissionId, ex.Reason);
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status400BadRequest, BlockedSubmissionErrors.DecisionInvalid, "The decision is not valid.", invoiceId);
        }

        try
        {
            if (await _findStored(FinishActionCode, invoiceId, decision.DecisionId, ct).ConfigureAwait(false) is not null)
            {
                return null;
            }

            await _record(decision, ct).ConfigureAwait(false);
            return null;
        }
        catch (DecisionRecordRefusedException ex)
        {
            return RecordRefusal(submissionId, invoiceId, ex);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogError(ex, "Operator finish of submission {SubmissionId}: its record could not be written", submissionId);
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status503ServiceUnavailable, BlockedSubmissionErrors.RecordUnavailable,
                "The decision could not be recorded right now. Nothing was changed. Try again.", invoiceId);
        }
    }

    /// <summary>
    /// ISS-034 (EB-D-244): the operator's <see cref="FinishActionCode"/> decision. Subject the invoice; confirmed by the operator; the operator's
    /// reason; values the finished decision's action code and record id (the catalog's required parameters) and the operator's note only when
    /// given (never a null key, so the hash does not change with it). It resolves no Signal: the finished decision's own record resolves them.
    /// </summary>
    internal static BillingDecision BuildOperatorFinishDecision(
        Verb verb, Guid submissionId, Guid invoiceId, Guid finishedRecordId, Guid? finishedDecider, Guid operatorId, string reason, string? note)
    {
        var finished = verb == Verb.Override ? OverrideActionCode : ReturnActionCode;
        var facts = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["decision"] = FinishActionCode,
            ["submissionId"] = submissionId.ToString("D"),
            [FinishedDecisionValue] = finished,
            [FinishedRecordValue] = finishedRecordId.ToString("D"),
            ["finishedDecidedBy"] = finishedDecider?.ToString("D"),
        };
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [FinishedDecisionValue] = finished,
            [FinishedRecordValue] = finishedRecordId.ToString("D"),
            ["submissionId"] = submissionId.ToString("D"),
        };
        if (!string.IsNullOrWhiteSpace(note))
        {
            values["note"] = note;
        }

        return new BillingDecision(
            OperatorFinishDecisionIdFor(submissionId, verb, operatorId),
            FinishActionCode,
            invoiceId,
            BillingDecider.Human(operatorId, OperatorRole),
            facts,
            Outcome: FinishRequestedOutcome,
            Reason: reason,
            Values: values,
            Written: [new DecisionRecordRef(InvoiceReviewService.InvoiceEntity, invoiceId)]);
    }

    /// <summary>
    /// ISS-034 (EB-D-244), GET's read-only hints: the one stranded decision on a held submission (null when neither or both records exist, or
    /// a lookup faults), and whether this caller may finish it as an operator (the billing-admin marker, the Override privilege for an
    /// Override, not its decider, the invoice where the decision expects it). Every fault gives no hint and false; the view still loads.
    /// Review round 1: the two record lookups run together (one round trip's wait on every read of a held submission, not two), and the
    /// Override privilege is not asked again: <paramref name="overridePrivilegeHeld"/> is the read's <c>canOverride</c>, which on an In Review
    /// invoice (the only one a stranded Override is finishable on) is exactly the caller's Override privilege answer.
    /// </summary>
    private async Task<(BlockedStrandedDecision? Stranded, bool CanFinish)> StrandedHintAsync(
        Guid submissionId, Guid invoiceId, Disposition disposition, InvoiceLifecycleStatus? invoiceStatus, bool overridePrivilegeHeld, string? token,
        CancellationToken ct)
    {
        DecisionRecordWriter.BillingStoredResolvedSet? overrideRecorded;
        DecisionRecordWriter.BillingStoredResolvedSet? returnRecorded;
        try
        {
            var overrideLookup = _findStored(OverrideActionCode, invoiceId, OverrideDecisionIdFor(submissionId), ct);
            var returnLookup = _findStored(ReturnActionCode, invoiceId, ReturnDecisionIdFor(submissionId), ct);
            await Task.WhenAll(overrideLookup, returnLookup).ConfigureAwait(false);
            (overrideRecorded, returnRecorded) = (await overrideLookup.ConfigureAwait(false), await returnLookup.ConfigureAwait(false));
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogWarning("Blocked submission {SubmissionId}: whether a decision is recorded could not be checked ({ExceptionType}); no stranded hint", submissionId, ex.GetType().Name);
            return (null, false);
        }

        if ((overrideRecorded is null) == (returnRecorded is null))
        {
            return (null, false);
        }

        var verb = overrideRecorded is not null ? Verb.Override : Verb.Return;
        var recorded = overrideRecorded ?? returnRecorded!;
        var caller = await ResolveCallerAsync(token, ct).ConfigureAwait(false);
        var callerIsDecider = caller is { } id && recorded.ConfirmedByUserId == id;
        var stranded = new BlockedStrandedDecision(verb == Verb.Override ? "Override" : "Return", recorded.RecordId, callerIsDecider);
        var invoiceOk = verb == Verb.Override
            ? invoiceStatus == InvoiceLifecycleStatus.InReview
            : disposition == Disposition.Blocked && invoiceStatus is InvoiceLifecycleStatus.InReview or InvoiceLifecycleStatus.ReturnedToFirm;
        if (caller is null || callerIsDecider || DeciderMissing(recorded) || !invoiceOk)
        {
            return (stranded, false);
        }

        var canFinish = (verb == Verb.Return || overridePrivilegeHeld) && await HoldsAdminMarkerAsync(token, ct).ConfigureAwait(false);
        return (stranded, canFinish);

        static bool DeciderMissing(DecisionRecordWriter.BillingStoredResolvedSet r) => r.ConfirmedByUserId is not { } by || by == Guid.Empty;
    }

    /// <summary>
    /// Task 114 (ontology D-205 writer 5) and task 095f-2c (EB-D-236, EB-D-240): the release as ONE transaction, in this order: the submission's
    /// state (<paramref name="submissionFields"/>), then the invoice's columns. The invoice update always carries the internal decision note
    /// (<see cref="InvoiceCorrectionNote.DecisionColumn"/>: <paramref name="decisionNote"/>, which the caller sets to the note, or with no note
    /// the required reason), and the review detail (<paramref name="reviewDetail"/>, null = blank) only when <paramref name="writesReviewDetail"/>
    /// (an Override that lifts a Procedure hold). Each row is conditioned on the version this call read
    /// (<see cref="ConcurrencyBehavior.IfRowVersionMatches"/>), so a submission or an invoice that changed since (the invoice no longer In
    /// Review, its firm set, a status move) faults the transaction and neither update is applied. It writes no status and no other invoice
    /// column: the invoice stays In Review (the caller checked that under the lock and the invoice's version is the condition that it still is).
    /// It never writes <c>sprk_correctionnote</c>, the firm's own text (EB-D-240).
    /// </summary>
    internal static IReadOnlyList<OrganizationRequest> BuildReleaseTransaction(
        Guid submissionId, IReadOnlyDictionary<string, object> submissionFields, long submissionVersion,
        Guid invoiceId, long invoiceVersion, bool writesReviewDetail, int? reviewDetail, string decisionNote)
    {
        var submission = new Microsoft.Xrm.Sdk.Entity(Entity, submissionId) { RowVersion = submissionVersion.ToString(CultureInfo.InvariantCulture) };
        foreach (var (column, value) in submissionFields)
        {
            submission[column] = value;
        }

        var invoice = new Microsoft.Xrm.Sdk.Entity(InvoiceReviewService.InvoiceEntity, invoiceId)
        {
            RowVersion = invoiceVersion.ToString(CultureInfo.InvariantCulture),
            [InvoiceCorrectionNote.DecisionColumn] = decisionNote,
        };
        if (writesReviewDetail)
        {
            invoice[InvoiceReviewDetail.Column] = InvoiceReviewDetail.ValueOf(reviewDetail);
        }

        return
        [
            new UpdateRequest { Target = submission, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches },
            new UpdateRequest { Target = invoice, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches },
        ];
    }

    /// <summary>The position of the submission's update in <see cref="BuildReleaseTransaction"/> (Dataverse names the request that faulted by index).</summary>
    internal const int ReleaseSubmissionRequestIndex = 0;

    /// <summary>The position of the invoice's update in <see cref="BuildReleaseTransaction"/>.</summary>
    internal const int ReleaseInvoiceRequestIndex = 1;

    /// <summary>Which row's version a release fault names (095f-2c review round 1).</summary>
    private enum ReleaseConflictSide
    {
        /// <summary>The submission's request faulted (or the single conditional update of a Return): never retried.</summary>
        Submission,

        /// <summary>The invoice's request faulted: an unrelated write to the invoice, retried after a re-read.</summary>
        Invoice,

        /// <summary>Dataverse did not say which request faulted: not retried (as before), and the answer names neither row.</summary>
        Unknown,
    }

    /// <summary>The side of the release transaction a version fault names, from the transaction exception's failed request index.</summary>
    private static ReleaseConflictSide ConflictSideOf(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is DataverseTransactionException { FailedRequestIndex: { } index })
            {
                return index switch
                {
                    ReleaseInvoiceRequestIndex => ReleaseConflictSide.Invoice,
                    ReleaseSubmissionRequestIndex => ReleaseConflictSide.Submission,
                    _ => ReleaseConflictSide.Unknown,
                };
            }
        }

        return ReleaseConflictSide.Unknown;
    }

    /// <summary>What a re-read of the invoice for a retried release found: a refusal to answer, or the version the release is now conditioned on
    /// and the review detail re-derived against it (null = blank, or none is written).</summary>
    private sealed record ReleaseReread(BlockedDecisionResult? Refusal, long InvoiceVersion = 0, int? ReviewDetail = null);

    /// <summary>
    /// 095f-2c review round 1 (F1): after the invoice's request of the release faulted on its version. Under the same lock: the invoice is re-read
    /// and must still be In Review (else 409, as at the first check) with its firm gate open (else 409 firm_missing), it must carry a row version
    /// (else 503), and, when the release writes the review detail, the holds that remain are derived again against the invoice as it is now. Nothing
    /// is written here; a fault reading is 503.
    /// </summary>
    private async Task<ReleaseReread> ReReadInvoiceForReleaseAsync(
        Guid submissionId, Guid invoiceId, bool writesDetail, string findingsJson, Guid decisionId, Guid decider, string reason, CancellationToken ct)
    {
        try
        {
            if (await ReadInvoiceAsync(invoiceId, InvoiceDecisionColumns, ct).ConfigureAwait(false) is not { } invoice
                || StatusOf(invoice) != InvoiceLifecycleStatus.InReview)
            {
                _logger.LogWarning("Submission {SubmissionId}: invoice {InvoiceId} is no longer held In Review; its release is not retried", submissionId, invoiceId);
                return new ReleaseReread(BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.InvoiceNotHeld,
                    "The invoice is not held for review, so there is nothing to release.", invoiceId));
            }

            var gate = await InvoiceFirmGate.CheckAsync(_entities, invoice, ct).ConfigureAwait(false);
            if (gate != InvoiceFirmGateResult.Open)
            {
                _logger.LogWarning("Override of submission {SubmissionId}: invoice {InvoiceId} is not open for decisions ({Gate}); its release is not retried", submissionId, invoiceId, gate);
                return new ReleaseReread(BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.FirmMissing,
                    BlockedSubmissionErrors.FirmDetailFor(gate), invoiceId));
            }

            if (RowVersionOf(invoice) is not { } version)
            {
                _logger.LogWarning("Invoice {InvoiceId} was re-read without a row version; the release of submission {SubmissionId} is not written", invoiceId, submissionId);
                return new ReleaseReread(Unavailable(submissionId, invoiceId));
            }

            int? detail = null;
            if (writesDetail)
            {
                var remaining = await ReasonsAfterReleaseAsync(invoice, submissionId, findingsJson, decisionId, decider, reason, ct).ConfigureAwait(false);
                detail = InvoiceReviewDetail.ReviewDetailOf(remaining);
            }

            return new ReleaseReread(null, version, detail);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            // The type only: a message can name rows. The record and the closes stand; the repeat finishes the release.
            _logger.LogWarning("Submission {SubmissionId}: invoice {InvoiceId} could not be re-read for its release ({ExceptionType}); nothing more was written",
                submissionId, invoiceId, ex.GetType().Name);
            return new ReleaseReread(Unavailable(submissionId, invoiceId));
        }
    }

    /// <summary>The holds that remain on the invoice once this submission reads as released, through a provisional stamp (the decision id; the real
    /// stamp, with the record id, is written with the release). The ONE derivation of the Override release (<see cref="InvoiceOpenHolds.ReasonsAfterAsync"/>):
    /// <see cref="DecideLockedAsync"/> calls it before the record and the release retry calls it again, so both write the same detail (095f-2c re-check F2;
    /// pinned by InvoiceReviewDetailWritersGuardTests).</summary>
    private async Task<IReadOnlySet<string>> ReasonsAfterReleaseAsync(
        Entity invoice, Guid submissionId, string findingsJson, Guid decisionId, Guid decider, string reason, CancellationToken ct)
    {
        // Never written, and the holds derivation reads only the record id and decider; the completer is left as "not recorded" (iss034c).
        var provisional = WithStamp(findingsJson, OverrideMember, new BlockedDecisionStamp(decisionId, decider, _time.GetUtcNow(), reason));
        return await InvoiceOpenHolds.ReasonsAfterAsync(
            _entities, invoice, submissionId, new InvoiceOpenHolds.StoredSubmission(SubmissionReasonCodes.Overridden, provisional), ct).ConfigureAwait(false);
    }

    /// <summary>A row version that no longer matches, from either write: the single conditional update, or the release transaction (whose fault
    /// Dataverse words with the same code, wrapped in the transaction's exception).</summary>
    private static bool IsVersionConflict(Exception ex) =>
        ex is System.Data.DBConcurrencyException || (ex is not OperationCanceledException && DataverseServiceClientImpl.IsRowVersionMismatch(ex));

    /// <summary>The channel as the Decision Record's facts name it: the submission's own, so a release of an SPA submission does not say Internal.</summary>
    private static string ChannelNameOf(Entity submission) =>
        submission.GetAttributeValue<OptionSetValue>(ChannelColumn)?.Value switch
        {
            (int)InvoiceSubmissionChannel.Internal => "Internal",
            (int)InvoiceSubmissionChannel.Spa => "SPA",
            _ => "Other",
        };

    /// <summary>
    /// What the stored findings must show for <paramref name="disposition"/> to be decided (fail closed): a held internal submission is a Blocked
    /// evaluation with a deciding finding OR a stored Procedure hold (task 114, C22: a gap or unresolved hold has no deciding finding, so
    /// requiring one refused every invoice Blocked only by it); an Accepted submission with a Procedure reason must store that hold (its findings
    /// are Accepted, or Blocked where an Internal hold's status or code was altered outside the BFF: the F1 review round classifies it held, and a
    /// genuine Override must still be able to record).
    /// </summary>
    internal static bool StoredHoldMatches(Disposition disposition, InvoiceSubmissionAfterSteps.StoredFindings stored) =>
        disposition == Disposition.ProcedureHeld
            ? stored.Kind is SubmissionEvaluationKind.Accepted or SubmissionEvaluationKind.AcceptedUncoded or SubmissionEvaluationKind.Blocked && stored.ProcedureHolds().Count > 0
            : stored.Kind == SubmissionEvaluationKind.Blocked && (stored.DecidingIndexes.Count > 0 || stored.ProcedureHolds().Count > 0);

    /// <summary>
    /// The submission or its invoice changed between the read and the conditional write. Re-read once: already decided this way means a concurrent
    /// run finished it (a no-op); anything else means it changed under us and the caller retries (the record is found again).
    /// <paramref name="side"/> words the 409 for the row that changed (095f-2c review round 1).
    /// </summary>
    private async Task<BlockedDecisionResult> AfterConflictAsync(
        Verb verb, Guid submissionId, Guid invoiceId, Guid? recordId, CancellationToken ct, ReleaseConflictSide side = ReleaseConflictSide.Submission)
    {
        Entity? row;
        try
        {
            row = await ReadSubmissionAsync(submissionId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogWarning(ex, "Submission {SubmissionId} could not be re-read after a version conflict", submissionId);
            return Unavailable(submissionId, invoiceId);
        }

        var now = row is null ? Disposition.NotBlocked : Classify(row);
        if ((verb == Verb.Override && now == Disposition.Overridden) || (verb == Verb.Return && now == Disposition.Returned))
        {
            return AlreadyDecided(verb, submissionId, invoiceId, recordId);
        }

        _logger.LogWarning("Submission {SubmissionId} or its invoice changed while its {Verb} was written ({Side}); nothing more was changed", submissionId, verb, side);
        return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.ConcurrentChange,
            side switch
            {
                ReleaseConflictSide.Invoice => "The invoice changed while the decision was written. Try again.",
                ReleaseConflictSide.Submission => "The submission changed while the decision was written. Try again.",
                _ => "The submission or its invoice changed while the decision was written. Try again.",
            }, invoiceId);
    }

    /// <summary>The reason code a column-state repair logs (the table and row id only, ADR-015).</summary>
    internal const string ReleasedColumnsRepaired = "ebilling.release.columns_repaired";

    /// <summary>
    /// Task 165a fix round 2: a repeat of a decision the recorded outcome already shows (a valid stamp of THIS verb in the field-secured
    /// findings) puts the columns back into the state that decision's own write left, when they differ from it: Override writes status Accepted
    /// and reason code Overridden (the FR-20 release and <see cref="InvoiceProcedureHold.IsReleased"/>), Return writes reason code Returned. The
    /// hold readers add a hold from the column state, so without this a released invoice stays held and every repeat answers AlreadyDecided.
    /// One write conditioned on the row version read; nothing else is written (no record, no Signal, no notification). Null when nothing needed
    /// writing or the write landed; otherwise the refusal to answer (409 concurrent change, 503 unavailable).
    /// <para>The callers run this before the own-invoice and close-rights checks on purpose: it writes back only the fixed released values the
    /// original decision wrote, it runs behind the verb's own gate (the Override privilege for Override; Return per D-73 and EB-D-203), and it
    /// takes no caller input.</para>
    /// </summary>
    private async Task<BlockedDecisionResult?> RepairReleasedColumnsAsync(Verb verb, Entity row, Guid? invoiceId, CancellationToken ct)
    {
        var member = verb == Verb.Override ? OverrideMember : ReturnMember;
        if (!InvoiceBlockedHold.IsValidStamp(ReadStamp(ParseRoot(row.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionFindingsJson)), member)))
        {
            return null;
        }

        var fields = ReleasedColumnsToWrite(verb, row);
        if (fields.Count == 0)
        {
            return null;
        }

        var submissionId = row.Id;
        if (RowVersionOf(row) is not { } version)
        {
            _logger.LogWarning("Submission {SubmissionId} was read without a row version; its released state is not rewritten", submissionId);
            return Unavailable(submissionId, invoiceId);
        }

        try
        {
            await _entities.BulkUpdateIfRowVersionsMatchAsync(Entity, [(submissionId, fields, version)], ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.ConcurrentChange,
                "The submission changed while the decision was checked. Try again.", invoiceId);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogWarning("Submission {SubmissionId}: its released state could not be rewritten ({ExceptionType})", submissionId, ex.GetType().Name);
            return Unavailable(submissionId, invoiceId);
        }

        _logger.LogWarning("{ReasonCode}: {Table} {RowId}", ReleasedColumnsRepaired, Entity, submissionId);
        return null;
    }

    /// <summary>The columns of the state <paramref name="verb"/>'s own write leaves that <paramref name="row"/> no longer has (pure; empty when none).</summary>
    internal static Dictionary<string, object> ReleasedColumnsToWrite(Verb verb, Entity row)
    {
        var fields = new Dictionary<string, object>();
        var code = verb == Verb.Override ? SubmissionReasonCodes.Overridden : SubmissionReasonCodes.Returned;
        if (!string.Equals(row.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionReasonCode), code, StringComparison.Ordinal))
        {
            fields[InvoiceSubmissionPersister.SubmissionReasonCode] = code;
        }

        if (verb == Verb.Override
            && row.GetAttributeValue<OptionSetValue>(InvoiceSubmissionPersister.SubmissionStatus)?.Value != (int)InvoiceSubmissionStatus.Accepted)
        {
            fields[InvoiceSubmissionPersister.SubmissionStatus] = new OptionSetValue((int)InvoiceSubmissionStatus.Accepted);
        }

        return fields;
    }

    private static BlockedDecisionResult AlreadyDecided(Verb verb, Guid submissionId, Guid? invoiceId, Guid? recordId = null) => new()
    {
        Kind = BlockedDecisionKind.AlreadyDecided,
        SubmissionId = submissionId,
        InvoiceId = invoiceId,
        RecordId = recordId,
        Outcome = verb == Verb.Override ? "Overridden" : "Returned",
    };

    /// <summary>
    /// The refusal (or no-op) a disposition gives for a verb; null when the submission is blocked and the verb may proceed.
    /// A repeat of the same verb is a no-op (<see cref="BlockedDecisionKind.AlreadyDecided"/>), never a second record.
    /// </summary>
    private static BlockedDecisionResult? Refusal(Verb verb, Disposition disposition, Guid submissionId, Guid? invoiceId)
    {
        BlockedDecisionResult Conflict(string code, string detail) =>
            BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, code, detail, invoiceId);

        return disposition switch
        {
            Disposition.Blocked => null,

            // Task 114: a Procedure hold on an Accepted submission is overridden like a blocked one. It has no Return here: Return to Firm of
            // such an invoice is the invoice's own route, so the verb is refused as it was for any submission that is not an internal blocked one.
            Disposition.ProcedureHeld => verb == Verb.Override
                ? null
                : Conflict(BlockedSubmissionErrors.NotInternal, "Only an internal submission can be overridden or returned."),
            Disposition.Overridden => verb == Verb.Override
                ? AlreadyDecided(verb, submissionId, invoiceId)
                : Conflict(BlockedSubmissionErrors.AlreadyOverridden, "The submission was already overridden."),
            Disposition.Returned => verb == Verb.Return
                ? AlreadyDecided(verb, submissionId, invoiceId)
                : Conflict(BlockedSubmissionErrors.AlreadyReturned, "The submission was already returned to the firm."),
            Disposition.NotInternal => Conflict(BlockedSubmissionErrors.NotInternal, "Only an internal submission can be overridden or returned."),
            Disposition.Failed => Conflict(BlockedSubmissionErrors.SubmissionFailed, "The submission failed; there is nothing to decide."),
            Disposition.AcceptedByProcessing => Conflict(BlockedSubmissionErrors.AlreadyAccepted, "The submission was accepted; it has no blocking failure."),
            Disposition.StillProcessing => Conflict(BlockedSubmissionErrors.StillProcessing, "The submission is still being processed. Try again shortly."),
            _ => Conflict(BlockedSubmissionErrors.NotBlocked, "The submission is not blocked."),
        };
    }

    /// <summary>What storing a decision's Signal set left: the submission row and findings as they now are, or the answer that stops the decision.</summary>
    private sealed record SetStored(Entity Row, string FindingsJson, BlockedDecisionResult? Stop)
    {
        internal static SetStored Stopped(BlockedDecisionResult stop) => new(null!, null!, stop);
    }

    /// <summary>
    /// Stores <paramref name="withSet"/> (the findings with this decision's <see cref="HumanDecisionSetMember"/>) on the submission, conditioned
    /// on the row version <paramref name="row"/> was read at, and re-reads the row (the write moved its version). A concurrent change answers as
    /// the state write does (<see cref="AfterConflictAsync"/>); a fault is 503; a row that changed disposition or lost its findings is 409.
    /// </summary>
    private async Task<SetStored> StoreHumanDecisionSetAsync(
        Verb verb, Guid submissionId, Guid invoiceId, Entity row, Disposition disposition, string withSet, CancellationToken ct)
    {
        if (RowVersionOf(row) is not { } setVersion)
        {
            _logger.LogWarning("Submission {SubmissionId} was read without a row version; its decision is not written", submissionId);
            return SetStored.Stopped(Unavailable(submissionId, invoiceId));
        }

        Entity? reread;
        try
        {
            await _entities.BulkUpdateIfRowVersionsMatchAsync(
                Entity, [(submissionId, new Dictionary<string, object> { [InvoiceSubmissionPersister.SubmissionFindingsJson] = withSet }, setVersion)], ct)
                .ConfigureAwait(false);
            // Our own write moved the row version: the state write after it rests on the row as it now is.
            reread = await ReadSubmissionAsync(submissionId, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            // As at the state write: a concurrent run that finished this same decision makes this call a no-op, anything else a 409.
            return SetStored.Stopped(await AfterConflictAsync(verb, submissionId, invoiceId, recordId: null, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogError(ex, "Submission {SubmissionId}: the Signal set could not be stored", submissionId);
            return SetStored.Stopped(Unavailable(submissionId, invoiceId));
        }

        if (reread is null || Classify(reread) != disposition
            || reread.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionFindingsJson) is not { } findingsJson)
        {
            return SetStored.Stopped(BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.ConcurrentChange,
                "The submission changed while the decision was written. Try again.", invoiceId));
        }

        return new SetStored(reread, findingsJson, null);
    }

    /// <summary>What the DEF-030 shrink path left: the record and the set it lists, with the row and findings as they now are; or the answer that stops the decision.</summary>
    private sealed record ShrinkRecorded(
        BillingDecisionRecordResult? Recorded, InvoiceSubmissionAfterSteps.ResolvedSignalSet Set, Entity Row, string FindingsJson, BlockedDecisionResult? Stop)
    {
        internal static ShrinkRecorded Stopped(InvoiceSubmissionAfterSteps.ResolvedSignalSet set, BlockedDecisionResult stop) => new(null, set, null!, null!, stop);
    }

    /// <summary>
    /// DEF-030 (#2145), the override and return's copy of 049's shrink path (<c>InvoiceSubmissionAfterSteps.RecordRejectionAsync</c>): after
    /// the writer refused the record <see cref="DecisionRecordRefusalReason.OwnerRefused"/>, the listed Signals that no longer exist are read
    /// (one query by id). None missing: the refusal stands. Otherwise ONLY those ids are removed (the read time kept), the subjects are taken
    /// again from the remaining Signal rows (<see cref="StoredSignalSetCheck.SubjectsAsync"/>), the smaller set is stored for this decision
    /// (<see cref="StoreHumanDecisionSetAsync"/>, so every later retry replays it), and the record is tried ONCE more; its refusal is answered
    /// as any refusal. The caller's rights were asked on the larger set, which holds this one. A read or store fault is 503, nothing recorded.
    /// </summary>
    private async Task<ShrinkRecorded> RecordWithoutMissingSignalsAsync(
        Verb verb, InvoiceSubmissionAfterSteps.StoredFindings stored, Guid submissionId, Guid invoiceId, Guid decider, string reason, string? note,
        Guid decisionId, Entity row, Disposition disposition, string findingsJson, InvoiceSubmissionAfterSteps.ResolvedSignalSet set,
        DecisionRecordRefusedException refused, CancellationToken ct)
    {
        HashSet<Guid> missing;
        StoredSignalSetCheck.Result? check = null;
        InvoiceSubmissionAfterSteps.ResolvedSignalSet shrunk = set;
        try
        {
            missing = await InvoiceSubmissionAfterSteps.MissingSignalIdsAsync(_entities, set.Signals.Select(s => s.Id).ToList(), ct).ConfigureAwait(false);
            if (missing.Count > 0)
            {
                shrunk = set with { Signals = set.Signals.Where(s => !missing.Contains(s.Id)).ToList() };
                check = await StoredSignalSetCheck.SubjectsAsync(_entities, invoiceId, shrunk, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            // The type only: a message can name rows.
            _logger.LogWarning("Submission {SubmissionId}: after its Decision Record was refused, the Signals it lists could not be read ({ExceptionType})",
                submissionId, ex.GetType().Name);
            return ShrinkRecorded.Stopped(set, Unavailable(submissionId, invoiceId));
        }

        if (missing.Count == 0)
        {
            return ShrinkRecorded.Stopped(set, RecordRefusal(submissionId, invoiceId, refused));
        }

        if (check is not { Trusted: true })
        {
            _logger.LogWarning("Submission {SubmissionId}: the Signals left after removing the missing ones cannot be trusted ({Why}); nothing was changed", submissionId, check?.Why);
            return ShrinkRecorded.Stopped(set, BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.FindingsUnreadable,
                "The stored findings of this submission cannot be read, so the decision cannot be recorded.", invoiceId));
        }

        _logger.LogWarning("Submission {SubmissionId}: {Missing} of {Count} Signals listed for its {Verb} no longer exist; the set shrinks to {Left} and the record is tried once more",
            submissionId, missing.Count, set.Signals.Count, verb, shrunk.Signals.Count);

        // The rebuilt decision's I/O-free refusals run BEFORE the smaller set is stored, and answer as the main path's do (400).
        var decision = BuildDecision(verb, stored, submissionId, invoiceId, decider, reason, shrunk, ChannelNameOf(row), note);
        try
        {
            _preflight(decision);
        }
        catch (DecisionRecordRefusedException ex)
        {
            _logger.LogWarning("Submission {SubmissionId}: the decision would be refused before any write ({Reason})", submissionId, ex.Reason);
            return ShrinkRecorded.Stopped(set, BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status400BadRequest, BlockedSubmissionErrors.DecisionInvalid,
                "The decision is not valid.", invoiceId));
        }

        var setStored = await StoreHumanDecisionSetAsync(
            verb, submissionId, invoiceId, row, disposition, WithHumanDecisionSet(findingsJson, decisionId, shrunk, check.Subjects), ct).ConfigureAwait(false);
        if (setStored.Stop is { } storeStopped)
        {
            return ShrinkRecorded.Stopped(set, storeStopped);
        }

        try
        {
            var recorded = await _record(decision, ct).ConfigureAwait(false);
            return new ShrinkRecorded(recorded, shrunk, setStored.Row, setStored.FindingsJson, null);
        }
        catch (DecisionRecordRefusedException again)
        {
            return ShrinkRecorded.Stopped(shrunk, RecordRefusal(submissionId, invoiceId, again));
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogError(ex, "Submission {SubmissionId}: the Decision Record could not be written", submissionId);
            return ShrinkRecorded.Stopped(shrunk, BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status503ServiceUnavailable, BlockedSubmissionErrors.RecordUnavailable,
                "The decision could not be recorded right now. Nothing was changed. Try again.", invoiceId));
        }
    }

    private BlockedDecisionResult RecordRefusal(Guid submissionId, Guid invoiceId, DecisionRecordRefusedException ex)
    {
        _logger.LogWarning("Submission {SubmissionId}: the Decision Record was refused ({Reason})", submissionId, ex.Reason);
        return RefusalOf(submissionId, invoiceId, ex);
    }

    /// <summary>What a refused Decision Record answers; logs nothing (a catch filter asks it, and the handler logs once).</summary>
    private static BlockedDecisionResult RefusalOf(Guid submissionId, Guid invoiceId, DecisionRecordRefusedException ex) =>
        ex.Reason switch
        {
            DecisionRecordRefusalReason.ReviewInvalid => BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict,
                BlockedSubmissionErrors.DecisionConflict,
                "This decision is already recorded and cannot be completed from this request. The person who recorded it completes it by repeating it.", invoiceId),
            DecisionRecordRefusalReason.FactSnapshotMissing or DecisionRecordRefusalReason.SubjectUnsupported
                or DecisionRecordRefusalReason.SubjectUnfileable or DecisionRecordRefusalReason.RecordClassUnderivable
                or DecisionRecordRefusalReason.CoreUnsupported or DecisionRecordRefusalReason.OwnerRefused
                or DecisionRecordRefusalReason.OwnerMissing => BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict,
                    BlockedSubmissionErrors.RecordRefused, "The decision could not be recorded for this invoice.", invoiceId),
            _ => BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status503ServiceUnavailable, BlockedSubmissionErrors.RecordUnavailable,
                "The decision could not be recorded right now. Nothing was changed. Try again.", invoiceId),
        };

    /// <summary>
    /// Best effort: tell the notification seam the held submission was decided. An override is Accepted (task 132 notifies the eligible
    /// approvers); a return is Returned (task 132 notifies the firm, D-143). Both carry the submission's own <paramref name="channel"/>
    /// (EB-D-203: the Return of a Blocked SPA submission is announced on the SPA channel). The decision is already committed.
    /// </summary>
    private async Task NotifyDecidedAsync(Verb verb, Guid submissionId, Guid invoiceId, InvoiceSubmissionChannel channel, CancellationToken ct)
    {
        var notification = verb == Verb.Override
            ? new SubmissionDecidedNotification(submissionId, SubmissionDecisionOutcome.Accepted, channel, invoiceId, null)
            : new SubmissionDecidedNotification(submissionId, SubmissionDecisionOutcome.Returned, channel, invoiceId, SubmissionReasonCodes.Returned);
        try
        {
            await _sink.SubmissionDecidedAsync(notification, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogWarning(ex, "Submission {SubmissionId}: the {Outcome} notification failed; the decision stands", submissionId, notification.Outcome);
        }
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════
    // The decision
    // ═════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The Decision Record's decision, built only from the stored findings and the call, so every attempt builds the same one (074 K-5):
    /// the code on the invoice, the deterministic decision id, a human decider (the authenticated caller), the reason, the first deciding
    /// finding's policy version, strings-only values, and the stored, scrubbed Signal plan as facts (D-112: never the raw findings; a
    /// Duplicate reason's sentence is the withheld one, #2235, <see cref="InvoiceSubmissionAfterSteps.RecordSentence"/>). It
    /// resolves the stored D-122 set <paramref name="signals"/> (<c>ResolvedSignalIds</c>; its read time and policy codes in the facts).
    /// </summary>
    internal static BillingDecision BuildDecision(
        Verb verb, InvoiceSubmissionAfterSteps.StoredFindings stored, Guid submissionId, Guid invoiceId, Guid decider, string reason,
        InvoiceSubmissionAfterSteps.ResolvedSignalSet signals, string channel = "Internal", string? note = null)
    {
        var deciding = stored.DecidingIndexes
            .Select(i => stored.Findings.TryGetValue(i, out var f) ? f : null)
            .Where(f => f is not null)
            .Select(f => f!)
            .ToList();
        var codes = deciding.Select(f => f.ReasonCode).Distinct(StringComparer.Ordinal).ToList();
        var outcome = verb == Verb.Override ? "Overridden" : "Returned";
        var action = verb == Verb.Override ? OverrideActionCode : ReturnActionCode;

        var facts = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["decision"] = action,
            ["outcome"] = outcome,
            ["submissionId"] = submissionId.ToString("D"),
            ["trackingNumber"] = stored.TrackingNumber,
            ["channel"] = channel,
            ["invoiceStatusAtDecision"] = "In Review (held)",
            ["reliabilityThreshold"] = stored.ReliabilityThreshold,
            ["blockingReasonCodes"] = codes,
            ["reasons"] = stored.Plan.Select(p => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["policyCode"] = p.Request.PolicyCode,
                ["policyVersionId"] = p.Request.PolicyVersionId.ToString("D"),
                ["subject"] = p.Request.SubjectEntityLogicalName,
                ["subjectId"] = p.Request.SubjectId.ToString("D"),
                ["reasonCodes"] = p.ReasonCodes,
                ["consequence"] = p.Consequence,
                ["fingerprint"] = p.Fingerprint,
                ["decision"] = p.Decision,
                ["sentence"] = InvoiceSubmissionAfterSteps.RecordSentence(p),
            }).ToList(),
        };
        if (signals.SetReadAtUtc != DateTime.MinValue)
        {
            // K1: a record written before the set was stored has no set fact; its retry rebuilds it without one, so the hash still matches.
            facts[DecisionRecordWriter.BillingResolvedSetFact] = InvoiceLineDecisionService.SetFact(signals);
        }
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["submissionId"] = submissionId.ToString("D"),
            ["trackingNumber"] = stored.TrackingNumber,
        };

        // Task 095f-2c (design 1.2): the note is a value only when one is given, never a null-valued key (the hash covers every key, so
        // "note": null would hash differently from no key); a decision without a note hashes exactly as before. The caller passes the checked,
        // trimmed note (null for none).
        if (!string.IsNullOrWhiteSpace(note))
        {
            values["note"] = note;
        }

        // Task 114: an override that releases a Procedure hold names what it released, from the stored hold (reader members: the Procedure's
        // name and the first gapped work date, or the cause; never an id). The action's own parameter dictionary, so the record's shape is the
        // same; a decision that releases none adds nothing (its record is what it was).
        if (verb == Verb.Override && stored.ProcedureHolds() is { Count: > 0 } holds)
        {
            values[ReleasedHoldsValue] = string.Join(",", holds.Select(h => h.Code).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
            values[ReleasedHoldDetailValue] = string.Join("; ", holds
                .Select(h => h.Code == SubmissionReasonCodes.ProcedureGap
                    ? string.Join(" ", new[] { h.ProcedureName, h.WorkDate is { Length: > 0 } date ? $"({date})" : null }.Where(p => !string.IsNullOrWhiteSpace(p)))
                    : h.Cause ?? string.Empty)
                .Where(d => d.Length > 0));
        }

        return new BillingDecision(
            verb == Verb.Override ? OverrideDecisionIdFor(submissionId) : ReturnDecisionIdFor(submissionId),
            action,
            invoiceId,
            BillingDecider.Human(decider, verb == Verb.Override ? OverrideDeciderRole : ReturnDeciderRole),
            facts,
            Outcome: outcome,
            Reason: reason,
            Values: values,
            PolicyVersionId: deciding.Count > 0 ? deciding[0].PolicyVersionId : null,
            ResolvedSignalIds: signals.Signals.Count > 0 ? signals.Signals.Select(s => s.Id).ToList() : null,
            Written: [new DecisionRecordRef(InvoiceReviewService.InvoiceEntity, invoiceId)]);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════
    // Signals (D-122): the stored set, the caller's rights, the close
    // ═════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The set stored under <see cref="HumanDecisionSetMember"/> for <paramref name="decisionId"/>; null when none is stored for this
    /// decision (another decision's set is not this one's). An unreadable member is treated as none, so a fresh read replaces it. Only the
    /// ids, codes and read time are read: the stored <c>subjects</c> are never trusted (F1-1: the column is not trusted as stored), and the set itself
    /// is a claim the caller checks (<see cref="StoredSignalSetCheck.CheckAsync"/>).</summary>
    internal static InvoiceSubmissionAfterSteps.ResolvedSignalSet? ReadHumanDecisionSet(JsonObject? root, Guid decisionId)
    {
        if (root?[HumanDecisionSetMember] is not JsonObject node
            || !Guid.TryParse(Text(node, "decisionId"), out var stored) || stored != decisionId)
        {
            return null;
        }

        try
        {
            return InvoiceSubmissionAfterSteps.ResolvedSignalSet.Parse(node);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Adds the set under <see cref="HumanDecisionSetMember"/>; every other member is kept as it was. The <c>subjects</c> are written
    /// for a reader of the row only; this service never reads them back (<see cref="ReadHumanDecisionSet"/>).</summary>
    internal static string WithHumanDecisionSet(
        string findingsJson, Guid decisionId, InvoiceSubmissionAfterSteps.ResolvedSignalSet set, IReadOnlyList<(string Entity, Guid Id)> subjects)
    {
        var root = ParseRoot(findingsJson) ?? throw new FormatException("The stored findings are not a JSON object.");
        var node = set.ToJson();
        node["decisionId"] = decisionId.ToString("D");
        node["subjects"] = new JsonArray(subjects
            .Select(s => (JsonNode)new JsonObject { ["entity"] = s.Entity, ["id"] = s.Id.ToString("D") }).ToArray());
        root[HumanDecisionSetMember] = node;
        return root.ToJsonString();
    }

    /// <summary>
    /// Task 114b (ontology D-201 ruling): true for the Signal that carries the invoice's hold reasons: the SubmissionIntegrity Signal
    /// (<see cref="Sprk.Bff.Api.Services.Signals.Billing.BillingRuleCatalogue.SystemPolicyCode"/>) whose subject is the INVOICE itself. 049 and 082c-2
    /// write every system finding of every submission linked to an invoice (firm_missing, procedure_gap, procedures_unresolved, and the
    /// non-hold ones) to ONE such Signal per (policy, invoice) (<c>BillingFindingSignalMapper</c> groups by policy and subject), so the Signal
    /// carries no per-submission mark and cannot be split by submission or by reason: it belongs to the holds as a whole, and while any reason
    /// remains it stays open (fail toward open). Every other Signal (a rule's, or a system Signal on a line) names no hold and is closed as before.
    /// </summary>
    private static bool IsHoldBearingSignal(InvoiceSubmissionAfterSteps.ResolvedSignal signal, string subjectEntity, Guid subjectId, Guid invoiceId) =>
        string.Equals(signal.PolicyCode, Sprk.Bff.Api.Services.Signals.Billing.BillingRuleCatalogue.SystemPolicyCode, StringComparison.Ordinal)
        && subjectEntity == InvoiceReviewService.InvoiceEntity && subjectId == invoiceId;

    /// <summary>
    /// FR-51 when the set is not empty: AppendTo on the invoice's core record and Write on every Signal's subject, asked as the caller; a
    /// line's Write is asked on its parent invoice (ontology-r1 2026-10-20, D-90; <see cref="HumanDecisionSignalClose.AuthorizeAsync"/>).
    /// <paramref name="subjects"/> are row-derived and proven to be the invoice or its lines (<see cref="StoredSignalSetCheck"/>, or the open
    /// read by the invoice's lines). Null when allowed or there is nothing to close. A check that got no answer is never a missing right (#5004):
    /// 503 <see cref="BlockedSubmissionErrors.CheckUnavailable"/>; when <paramref name="earlierSaved"/> (an earlier attempt of this decision saved
    /// a part) its detail does not say nothing was changed.
    /// </summary>
    private async Task<BlockedDecisionResult?> AuthorizeCloseAsync(
        Guid submissionId, Guid invoiceId, Entity invoice, InvoiceSubmissionAfterSteps.ResolvedSignalSet set,
        IReadOnlyList<(string Entity, Guid Id)> subjects, string? token, bool earlierSaved, CancellationToken ct)
    {
        if (set.Signals.Count == 0)
        {
            return null;
        }

        if (CoreOf(invoice) is not { } core)
        {
            _logger.LogWarning("Submission {SubmissionId}: invoice {InvoiceId} names no single core record; its Signals cannot be closed", submissionId, invoiceId);
            return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status409Conflict, BlockedSubmissionErrors.RecordRefused,
                "The decision could not be recorded for this invoice.", invoiceId);
        }

        var refusal = await HumanDecisionSignalClose.AuthorizeAsync(_entities, _probe, token, core, invoiceId, subjects, _logger, ct).ConfigureAwait(false);
        switch (refusal)
        {
            case DecisionCallerRefusal.None:
                return null;
            case DecisionCallerRefusal.Unavailable:
                return earlierSaved
                    ? CheckUnavailable(submissionId, invoiceId)
                    : CheckUnavailable(submissionId, detail: HumanDecisionSignalClose.CheckUnavailableText);
            default:
                _logger.LogWarning("Submission {SubmissionId}: the caller may not close the invoice's Signals ({Refusal}); nothing was changed", submissionId, refusal);
                return BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status403Forbidden, BlockedSubmissionErrors.NotAuthorized,
                    "You do not have permission to record a decision on this invoice's findings.", invoiceId);
        }
    }

    /// <summary>
    /// A repeat of a decided submission: re-runs the close over the set the WRITER stored with that decision's Decision Record, with that
    /// record's id and its <c>sprk_confirmedby</c> decider (a close that failed is finished). Nothing is taken from the findings column
    /// (F1-1: neither the stamp nor the stored set is trusted); with no writer-created record nothing is closed. The set's
    /// subjects are read from the Signal rows and must be the invoice or its lines, then the caller's rights are asked, as for the decision;
    /// refused or untrusted, and nothing is written. Returns how many closes did NOT finish, and the caller answers 503 unavailable for a
    /// count above zero (F2), AlreadyDecided otherwise. Counted: a close that failed, and a TRANSIENT fault while reading the writer-created
    /// record, the stored Signals, the invoice or the entity sets, or a rights question Dataverse did not answer (#5004) (1: the Signals are
    /// still Open, so the repeat is not "done"). Not counted
    /// (PERMANENT, a known limit: only warn, AlreadyDecided): no writer-created record, a record naming no decider, untrusted subjects, a
    /// writer that refuses to read the set, an invoice that is gone, and a caller Dataverse answered does not hold the rights.
    /// </summary>
    private async Task<int> RecloseAsync(Verb verb, Entity row, string? token, CancellationToken ct)
    {
        var submissionId = row.Id;
        if (row.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.SubmissionInvoice)?.Id is not { } invoiceId || invoiceId == Guid.Empty
            || !InvoiceBlockedHold.IsOwnSubmission(invoiceId, submissionId))
        {
            // F1-a: only the invoice the submission created; any other link closes nothing.
            return 0;
        }

        var decisionId = verb == Verb.Override ? OverrideDecisionIdFor(submissionId) : ReturnDecisionIdFor(submissionId);
        InvoiceSubmissionAfterSteps.ResolvedSignalSet set;
        Guid recordId;
        Guid decider;
        try
        {
            if (await _findStored(verb == Verb.Override ? OverrideActionCode : ReturnActionCode, invoiceId, decisionId, ct).ConfigureAwait(false) is not { } recorded)
            {
                _logger.LogWarning("Submission {SubmissionId}: the repeat found no Decision Record written for its {Verb}; nothing is re-closed", submissionId, verb);
                return 0;
            }

            if (recorded.Signals.Count == 0)
            {
                return 0;
            }

            if (recorded.ConfirmedByUserId is not { } by)
            {
                // K3: a human decision's record always names its decider, so this one cannot be re-closed in anyone's name.
                _logger.LogWarning("Submission {SubmissionId}: Decision Record {RecordId} of its {Verb} names no decider; its {Count} Signals are not re-closed",
                    submissionId, recorded.RecordId, verb, recorded.Signals.Count);
                return 0;
            }

            (set, recordId, decider) = (
                new InvoiceSubmissionAfterSteps.ResolvedSignalSet(
                    recorded.SetReadAtUtc ?? DateTime.MinValue,
                    recorded.Signals.Select(s => new InvoiceSubmissionAfterSteps.ResolvedSignal(s.SignalId, s.PolicyCode)).ToList()),
                recorded.RecordId,
                by);

            var check = await StoredSignalSetCheck.SubjectsAsync(_entities, invoiceId, set, ct).ConfigureAwait(false);
            if (!check.Trusted
                || await ReadInvoiceAsync(invoiceId, InvoiceDecisionColumns, ct).ConfigureAwait(false) is not { } invoice)
            {
                // Permanent: untrusted subjects, or the invoice is gone. A repeat does not change either; the decision's answer stands.
                _logger.LogWarning("Submission {SubmissionId}: the repeat did not re-close the stored Signals (their subjects, the caller's rights or the invoice could not be shown)", submissionId);
                return 0;
            }

            if (await AuthorizeCloseAsync(submissionId, invoiceId, invoice, set, check.Subjects, token, earlierSaved: true, ct).ConfigureAwait(false) is { } denied)
            {
                _logger.LogWarning("Submission {SubmissionId}: the repeat did not re-close the stored Signals (their subjects, the caller's rights or the invoice could not be shown)", submissionId);

                // A refusal is permanent (no rights, no core record): AlreadyDecided as before. A 503 is an entity-set lookup that failed or a
                // rights question that was not answered (#5004): the Signals are still Open, so the repeat is not answered as done (F2).
                return denied.StatusCode == StatusCodes.Status503ServiceUnavailable ? 1 : 0;
            }
        }
        catch (DecisionRecordRefusedException ex) when (RefusalOf(submissionId, invoiceId, ex).StatusCode != StatusCodes.Status503ServiceUnavailable)
        {
            // Permanent: the writer refused to read the stored set (more than one record under the key, or a set that cannot be read). A repeat
            // does not change it, so the repeat's answer stands. A lookup that merely faulted (503 in RefusalOf) falls to the next catch. The filter logs nothing; this handler logs the refusal once.
            _logger.LogWarning("Submission {SubmissionId}: the repeat could not use the stored Signals ({Reason}); nothing is re-closed", submissionId, ex.Reason);
            return 0;
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            // A fault while reading the writer-created record, the stored Signals or the invoice is transient, and the Signals are still
            // Open: never an "already decided" answer (F2). Counted as one close not finished; the next repeat reads again.
            _logger.LogWarning("Submission {SubmissionId}: the repeat could not read the stored Signals ({ExceptionType}); answering unavailable so it is repeated", submissionId, ex.GetType().Name);
            return 1;
        }

        return await HumanDecisionSignalClose.CloseSetAsync(_closeActed, set, recordId, decider, _logger, ct).ConfigureAwait(false);
    }

    /// <summary>The invoice's ONE core record (approve's rule, <see cref="EligibleApproverResolver.SingleCoreOf"/>); null when it names none or several (fail closed, never the first found).</summary>
    private static DecisionCoreRecord? CoreOf(Entity invoice) =>
        EligibleApproverResolver.SingleCoreOf(InvoiceReviewReadService.InvoiceEntity, invoice) is { } core ? new DecisionCoreRecord(core.Entity, core.Id) : null;

    // ═════════════════════════════════════════════════════════════════════════════════════════════════
    // Reads and helpers
    // ═════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The caller's Dataverse <c>systemuserid</c> from the on-behalf-of identity; null when it cannot be established or the lookup faults (fail closed).</summary>
    private async Task<Guid?> ResolveCallerAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        try
        {
            var id = await _probe.GetCallerSystemUserIdAsync(token, ct).ConfigureAwait(false);
            return id is { } value && value != Guid.Empty ? value : null;
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            _logger.LogWarning("The caller's identity could not be resolved for a blocked-submission decision ({ExceptionType}); refusing.", ex.GetType().Name);
            return null;
        }
    }

    private async Task<Entity?> ReadSubmissionAsync(Guid submissionId, CancellationToken ct)
    {
        try
        {
            return await _entities.RetrieveAsync(Entity, submissionId, SubmissionColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsNotFound(ex))
        {
            return null;
        }
    }

    /// <summary>The invoice's lifecycle status; null when it does not exist or its status is unknown to the lifecycle.</summary>
    private async Task<InvoiceLifecycleStatus?> ReadInvoiceStatusAsync(Guid invoiceId, CancellationToken ct) =>
        StatusOf(await ReadInvoiceAsync(invoiceId, [StatusCodeColumn], ct).ConfigureAwait(false));

    /// <summary>The invoice with <paramref name="columns"/>; null when it does not exist.</summary>
    private async Task<Entity?> ReadInvoiceAsync(Guid invoiceId, string[] columns, CancellationToken ct)
    {
        try
        {
            return await _entities.RetrieveAsync(InvoiceReviewService.InvoiceEntity, invoiceId, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsNotFound(ex))
        {
            return null;
        }
    }

    private static InvoiceLifecycleStatus? StatusOf(Entity? invoice) =>
        invoice?.GetAttributeValue<OptionSetValue>(StatusCodeColumn)?.Value is { } code && InvoiceStatusCodes.TryFromStatusCode(code, out var status)
            ? status
            : null;

    private static BlockedDecisionResult Unavailable(Guid submissionId, Guid? invoiceId = null) =>
        BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status503ServiceUnavailable, BlockedSubmissionErrors.Unavailable,
            "The decision could not be completed right now. Try again.", invoiceId);

    /// <summary>The default detail holds whether or not an earlier attempt saved a part, which the caller questions cannot know (they are asked
    /// before the stored decision is read). Pass <see cref="HumanDecisionSignalClose.CheckUnavailableText"/> only where nothing is saved.</summary>
    private static BlockedDecisionResult CheckUnavailable(
        Guid submissionId, Guid? invoiceId = null, string detail = HumanDecisionSignalClose.CheckUnavailableEarlierAttemptText) =>
        BlockedDecisionResult.Refuse(submissionId, StatusCodes.Status503ServiceUnavailable, BlockedSubmissionErrors.CheckUnavailable, detail, invoiceId);

    private static long? RowVersionOf(Entity row) =>
        row.GetAttributeValue<long?>(RowVersionColumn)
        ?? (long.TryParse(row.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : null);

    private static bool IsCallerCancellation(Exception ex, CancellationToken ct) => ex is OperationCanceledException && ct.IsCancellationRequested;

    private static bool IsNotFound(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.IsRecordNotFound(e))
            {
                return true;
            }
        }

        return false;
    }

    // ── Stored findings (the JSON 049's persister wrote) ──

    internal static JsonObject? ParseRoot(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>Adds the decision under <paramref name="member"/> and returns the JSON. Every other member is kept as it was.</summary>
    internal static string WithStamp(string findingsJson, string member, BlockedDecisionStamp stamp)
    {
        var root = ParseRoot(findingsJson) ?? throw new FormatException("The stored findings are not a JSON object.");
        root[member] = new JsonObject
        {
            ["recordId"] = stamp.RecordId.ToString("D"),
            ["bySystemUserId"] = stamp.BySystemUserId.ToString("D"),
            ["on"] = stamp.On.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            ["reason"] = stamp.Reason,
        };
        if (stamp.CompletedBySystemUserId is { } completer)
        {
            // ISS-034 iss034c (EB-D-253): written only by the write that completes the decision, never for a stamp that does not name one.
            ((JsonObject)root[member]!)["completedBySystemUserId"] = completer.ToString("D");
        }

        return root.ToJsonString();
    }

    internal static BlockedDecisionStamp? ReadStamp(JsonObject? root, string member)
    {
        if (root?[member] is not JsonObject node
            || !Guid.TryParse(Text(node, "recordId"), out var recordId)
            || !Guid.TryParse(Text(node, "bySystemUserId"), out var by)
            || !DateTimeOffset.TryParse(Text(node, "on"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var on))
        {
            return null;
        }

        // A stamp written before iss034c has no completer: not recorded (null), never a fault. A malformed member reads the same way.
        Guid? completedBy = Guid.TryParse(Text(node, "completedBySystemUserId"), out var completer) && completer != Guid.Empty ? completer : null;
        return new BlockedDecisionStamp(recordId, by, on, Text(node, "reason") ?? string.Empty, completedBy);
    }

    private static IReadOnlyList<BlockedFindingView> ReadFindings(JsonObject? root, bool overridden)
    {
        if (root?["findings"] is not JsonArray array)
        {
            return [];
        }

        var findings = new List<BlockedFindingView>();
        foreach (var node in array.OfType<JsonObject>())
        {
            var blocking = node["rejects"]?.GetValueKind() == System.Text.Json.JsonValueKind.True;
            var values = new List<BlockedValueRead>();
            foreach (var v in (node["valuesRead"] as JsonArray ?? []).OfType<JsonObject>())
            {
                values.Add(new BlockedValueRead(
                    Text(v, "name"), Text(v, "value"), Int(v, "line"), Text(v, "field"), Dec(v, "confidence"),
                    v["belowReliabilityThreshold"]?.GetValueKind() == System.Text.Json.JsonValueKind.True));
            }

            findings.Add(new BlockedFindingView(
                Int(node, "index") ?? findings.Count,
                Text(node, "ruleType"),
                Text(node, "policyCode"),
                Guid.TryParse(Text(node, "policyVersionId"), out var version) ? version : null,
                Text(node, "clause"),
                Text(node, "clauseLocation"),
                Text(node, "subject"),
                Int(node, "line"),
                Text(node, "reasonCode"),
                node["detailWithheld"]?.GetValueKind() == System.Text.Json.JsonValueKind.True,
                Text(node, "consequence"),
                blocking,
                Text(node, "heldBecause"),
                blocking && overridden,
                values));
        }

        return findings;
    }

    private static FindingGroup GroupOf(BlockedFindingView finding) => new(finding.PolicyCode, finding.Subject, finding.Line);

    /// <summary>D-176: a finding of a withheld group in the write-time withheld shape (D-112): <c>detailWithheld</c>, no values read.</summary>
    private static BlockedFindingView Withhold(BlockedFindingView finding, IReadOnlySet<FindingGroup> withheld) =>
        withheld.Contains(GroupOf(finding)) ? finding with { DetailWithheld = true, ValuesRead = [] } : finding;

    private static string? Text(JsonObject node, string name) =>
        node.TryGetPropertyValue(name, out var value) && value is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    private static int? Int(JsonObject node, string name) =>
        node.TryGetPropertyValue(name, out var value) && value is JsonValue v && v.TryGetValue<int>(out var number) ? number : null;

    private static decimal? Dec(JsonObject node, string name) =>
        node.TryGetPropertyValue(name, out var value) && value is JsonValue v && v.TryGetValue<decimal>(out var number) ? number : null;
}
