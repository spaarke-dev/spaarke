// ebilling-r1 task 103 (FR-35, FR-11, FR-30, I-2; D-40, D-72, D-78, D-100, D-122; EB-D-171, EB-D-172; notes 103-approval-worklist.md).
//
// Component Justification (CLAUDE.md §11):
//   (1) Existing — InvoiceLifecycleService moves the status (014) but checks no approver; BillingDecisionRecorder records a decision (074) but
//       decides nothing; InvoiceLineDecisionService decides lines (100); SubmissionOverrideService decides a held submission (105). Nothing
//       approves an invoice, checks I-2 or freezes the approved total on the portion (grep: no approve route, no sprk_approvedamount writer).
//   (2) Extension — each of those owns one invariant (ADR-002); approve must run them in one order under one lock (claim → transition →
//       portion → record) with a recovery for each partial state. Folding that into the lifecycle service would make it the owner of
//       eligibility and the ledger; folding it into the line service would give a line-scoped service the invoice decision.
//   (3) Cost of doing nothing — no invoice can be approved (FR-35), so nothing reaches Sent to AP and success criterion 4 fails.
//
// Placement (bff-extensions.md): BFF, Services/Finance (B1 caller identity, B4 live request). Scoped like its scoped dependencies.

using System.Data;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Services.Signals.Billing.Handlers;
using Sprk.Bff.Api.Services.Workspace;

namespace Sprk.Bff.Api.Services.Finance;

/// <summary>The outcome class of an approve call. The endpoint maps each to one HTTP status and one stable code.</summary>
public enum ApprovalOutcome
{
    /// <summary>This call approved the invoice (or completed this caller's own interrupted approval).</summary>
    Approved,

    /// <summary>The invoice was already approved: nothing was written by this call (a second approve is a no-op, FR-35).</summary>
    AlreadyApproved,

    InvalidRequest,
    InvoiceNotFound,
    NotEligible,
    LinesOpen,
    Held,
    NotInReview,
    Conflict,
    Busy,
    Forbidden,

    /// <summary>Nothing was changed by this call (a read, the lock or the first write failed). Try again.</summary>
    Unavailable,

    /// <summary>Something was written and a later step did not finish. The same caller repeating the approve completes it.</summary>
    Incomplete,

    /// <summary>A server-side invariant failed (no single core record, a decision the writer would refuse); nothing was changed.</summary>
    Failed,
}

/// <summary>Stable ProblemDetails codes of the approval routes (ADR-019).</summary>
public static class InvoiceApprovalCodes
{
    public const string NotEligible = "ebilling.approver.not_eligible";
    public const string LinesOpen = "ebilling.approve.lines_open";
    public const string Held = "ebilling.approve.held";

    /// <summary>409 (task 095c-4): the invoice has no firm, or a submission of it is held "firm needed" (<see cref="InvoiceFirmHold"/>). A firm set
    /// natively does not lift it; the firm is assigned through the pipeline (095d). Checked before I-2, so an invoice with no lines is refused too.</summary>
    public const string FirmMissing = "ebilling.approve.firm_missing";

    /// <summary>The sentence a reviewer reads with <see cref="FirmMissing"/> when the invoice names no firm (<see cref="InvoiceFirmNeed.NoFirm"/>).</summary>
    public const string FirmMissingDetail = "This invoice has no firm. A reviewer must add the firm before it can be approved.";

    /// <summary>095c-4 review K1: the sentence with <see cref="FirmMissing"/> when the invoice shows a firm but is held for one
    /// (<see cref="InvoiceFirmNeed.Held"/>: a firm set outside the pipeline does not count).</summary>
    public const string FirmHeldDetail = "This invoice is waiting for its firm to be assigned. It can be approved once the firm is assigned.";

    /// <summary>The <see cref="FirmMissing"/> sentence for <paramref name="need"/>.</summary>
    public static string FirmDetailFor(InvoiceFirmNeed need) => need == InvoiceFirmNeed.Held ? FirmHeldDetail : FirmMissingDetail;

    /// <summary>Task 095d-0 (EB-D-185): the sentence with <see cref="FirmMissing"/> while the re-run after Set firm has not completed
    /// (<see cref="InvoiceFirmGateResult.RerunPending"/>).</summary>
    public const string FirmRerunPendingDetail =
        "This invoice's firm was just assigned and its billing rules are being checked again. Try again when the check finishes.";

    /// <summary>The <see cref="FirmMissing"/> sentence for <paramref name="gate"/> (<see cref="InvoiceFirmGateResult.Open"/> has none and gets the no-firm sentence).</summary>
    public static string FirmDetailFor(InvoiceFirmGateResult gate) => gate switch
    {
        InvoiceFirmGateResult.HeldForFirm => FirmHeldDetail,
        InvoiceFirmGateResult.RerunPending => FirmRerunPendingDetail,
        _ => FirmMissingDetail,
    };

    /// <summary>409 (ebilling-r1 082c-2, brief C11, C14): the invoice is held for its Procedures (<see cref="InvoiceProcedureHold"/>): a work date has
    /// no billing terms in force, or the terms could not be checked. Refused until a re-check clears it. Checked after the FR-20 and firm holds.</summary>
    public const string ProcedureHeld = "ebilling.approve.procedure_held";

    /// <summary>The sentence a reviewer reads with <see cref="ProcedureHeld"/> for a gap.</summary>
    public const string ProcedureGapDetail = "This invoice is on hold because no billing terms are in force for some of its work dates. It can be approved once the terms are set up and the invoice is re-checked.";

    /// <summary>The sentence a reviewer reads with <see cref="ProcedureHeld"/> when the terms could not be checked.</summary>
    public const string ProceduresUnresolvedDetail = "This invoice is on hold because its billing terms could not be checked. It can be approved once they are re-checked.";

    /// <summary>The <see cref="ProcedureHeld"/> sentence for the open hold codes (unresolved first, as the review detail).</summary>
    public static string ProcedureDetailFor(IReadOnlySet<string> reasons) =>
        reasons.Contains(SubmissionReasonCodes.ProceduresUnresolved) ? ProceduresUnresolvedDetail : ProcedureGapDetail;
    public const string NotInReview = LineDecisionCodes.NotInReview;
    public const string PortionMissing = "ebilling.approval.missing";
    public const string PortionAmbiguous = "ebilling.approval.ambiguous";
    public const string AlreadyDecided = "ebilling.approval.already_decided";
    public const string Changed = "ebilling.approval.changed";

    /// <summary>409 (K1): another person's approve claimed the portion and has not finished; only that person's repeat completes it.</summary>
    public const string Claimed = "ebilling.approval.claimed";

    /// <summary>409 (K4): the portion's status is none of Pending, Approved, Rejected, Returned; it is never treated as approvable.</summary>
    public const string StatusUnknown = "ebilling.approval.status_unknown";

    /// <summary>409 (F2): a line was decided by another person whose decision is not recorded yet; they repeat it, then approve.</summary>
    public const string LineDecisionIncomplete = "ebilling.approve.decision_incomplete";

    /// <summary>409 (101 fix round, part 3): a correction's value was saved but its follow-through (findings, status, Signals, totals) did not finish; the reviewer repeats it.</summary>
    public const string CorrectionsPending = "ebilling.approval.corrections_pending";

    /// <summary>403 (EB-D-172): closing the invoice's Signals needs the caller's rights, and the caller does not hold them.</summary>
    public const string NotAuthorized = LineDecisionCodes.NotAuthorized;

    /// <summary>409 (task 165b item 1): a Fee or Expense line of unknown origin (<see cref="InvoiceLineOrigin"/>); nothing was written.</summary>
    public const string LineOriginUnknown = InvoiceLineOrigin.UnknownOriginCode;

    /// <summary>409 (task 165b-3): the approval's completion re-ran the approval checks and one failed; no approve record was written. The log
    /// names the failed check's reason code, the table and the row id only.</summary>
    public const string CompletionRefused = "ebilling.approve.completion_refused";

    /// <summary>The log reason code of a <see cref="CompletionRefused"/>: a Clean line is undecided (approve accepts them before its claim).</summary>
    public const string CompletionCleanUndecided = "ebilling.approve.completion.clean_undecided";

    /// <summary>The log reason code of a <see cref="CompletionRefused"/>: the approved amount is not the total derived from the lines.</summary>
    public const string CompletionAmountMismatch = "ebilling.approve.completion.amount_mismatch";

    /// <summary>The log reason code of a <see cref="CompletionRefused"/> (165b-3 fix round, F1): the portion says Approved but the invoice is
    /// not Approved and no writer-created approve record exists. Nothing is written.</summary>
    public const string CompletionStatusWithoutRecord = "ebilling.approve.completion.status_without_record";

    /// <summary>The log reason code of a <see cref="CompletionRefused"/> (F2): the portion's decision time is missing, later than the server's
    /// clock allows, or (part B) earlier than the invoice's own server-written <c>createdon</c>. The time is a user-writable column, so completion
    /// never takes a future, absent or impossible one.</summary>
    public const string CompletionDecidedOnInvalid = "ebilling.approve.completion.decided_on_invalid";

    /// <summary>409 (165b-3 part B fix round, uac-r2 note a): the invoice's currency has more than 2 minor-unit decimals, or is text that
    /// <c>BillingCurrency.Normalise</c> cannot read as a 3-letter code. <see cref="InvoiceTotalsCalculator"/> rounds every total to 2 decimals,
    /// so such an invoice is refused at approve before its claim, and (the same check) at completion, where it is the log reason of
    /// <see cref="CompletionRefused"/>. A missing currency is the R1 default, USD (D-115), and is not refused.</summary>
    public const string CurrencyUnsupported = "ebilling.approve.currency_unsupported";

    /// <summary>The log reason code of a <see cref="CompletionRefused"/> (K3): the writer answered "already recorded" for a decision the
    /// completion's read found no writer-created record for. Since ontology task 223 (DI-144) both reads apply <see cref="WriterCreatedRecord"/>,
    /// so the record the writer names is a writer-created one that landed after the completion's read: a concurrent approve of the same
    /// decision (a double-click, a retry racing the first request), not a forged row. The name predates that and overstates it; it is kept
    /// because logs and tests key on it.</summary>
    public const string CompletionRecordNotWriterCreated = "ebilling.approve.completion.record_not_writer_created";

    /// <summary>409 (task 165b-2, EB-D-200 item 3): a stored total of the invoice differs from what <see cref="InvoiceTotalsCalculator"/> derives from
    /// its lines (<see cref="InvoiceTotalsService.StoredTotalsOf"/>). Refused at approve before any write and, the same check, at completion, where it
    /// is the log reason of <see cref="CompletionRefused"/>.</summary>
    public const string TotalsMismatch = "ebilling.approve.totals_mismatch";

    public const string TransitionRefused = "ebilling.approve.refused";
    public const string TotalsRefused = LineDecisionCodes.TotalsRefused;
    public const string Busy = LineDecisionCodes.Busy;
    public const string Unavailable = "ebilling.approval.unavailable";

    /// <summary>503 (#5004, #5028): who the caller is, or the caller's rights to close the invoice's Signals, could not be asked; this attempt wrote nothing. The Invoice Review
    /// page reads it as an ordinary refusal: its form stays open, and it is never "saved in part".</summary>
    public const string CheckUnavailable = "ebilling.approval.check_unavailable";
    public const string Incomplete = "ebilling.approval.incomplete";
    public const string CoreUnresolved = "ebilling.approval.core_unresolved";
    public const string DecisionInvalid = LineDecisionCodes.DecisionInvalid;
    public const string DeciderUnresolved = LineDecisionCodes.DeciderUnresolved;
}

/// <summary>Open-line counts (I-2).</summary>
public sealed record ApprovalOpenLinesDto(int Pending, int Flagged)
{
    public int Total => Pending + Flagged;
}

/// <summary>The approval state the Invoice Review page shows (GET, and the body of a 200 approve).</summary>
/// <param name="Status"><c>Pending</c>, <c>Approved</c>, <c>Rejected</c>, <c>Returned</c>, <c>Unknown</c>, or <c>None</c> when the invoice has no portion.</param>
/// <param name="EligibleApprovers">The display names of the people who may approve (live), e.g. "Awaiting: J. Smith, A. Lee".</param>
/// <param name="NoEligibleApprover">Nobody may approve: the core record's roles name no assigned person linked to a user (FR-14).</param>
/// <param name="EligibilityUnavailable">The live resolution failed; <paramref name="CallerEligible"/> is false until it succeeds.</param>
/// <param name="CallerEligible">The caller's OWN contact (EB-D-171) is one of the eligible approvers.</param>
/// <param name="CanApprove">The caller is eligible and holds Write on the invoice, the invoice is In Review and not held, no line is Pending or
/// Flagged, no correction is waiting for its follow-through (101), the portion is Pending, and the invoice does not need a firm (095c-4).</param>
/// <param name="UndecidedCleanLines">Clean lines an approve accepts in bulk (D-72).</param>
/// <param name="Held">Approve is refused for a hold: a blocked submission (FR-20, <see cref="InvoiceBlockedHold"/>) or the invoice's Procedures
/// (082c-2, <see cref="InvoiceProcedureHold"/>).</param>
/// <param name="BlockedSubmissionHeld">The FR-20 blocked-submission hold alone (<see cref="InvoiceBlockedHold"/>): Reject and Return are refused too
/// (the submission's Override or Return is the way out). False for a Procedure-only hold, which refuses Approve only.</param>
/// <param name="IncompleteDecision">ISS-032: a reject, return or approve that moved the invoice's status but whose Decision Record was never
/// written (<see cref="InvoiceIncompleteDecisionDto"/>), reported only to the caller whose repeat finishes it; null otherwise, and null when
/// the lookup faulted (never a guess).</param>
public sealed record InvoiceApprovalStateDto(
    Guid InvoiceId,
    Guid? ApprovalId,
    string Status,
    IReadOnlyList<string> EligibleApprovers,
    bool NoEligibleApprover,
    bool EligibilityUnavailable,
    bool CallerEligible,
    bool CanApprove,
    ApprovalOpenLinesDto OpenLines,
    int UndecidedCleanLines,
    bool Held,
    decimal? ApprovedAmount,
    string? DecidedBy,
    DateTime? DecidedOn,
    Guid? DecisionRecordId,
    DateTime? EligibleResolvedOn,
    bool FirmNeeded = false,
    bool BlockedSubmissionHeld = false,
    InvoiceIncompleteDecisionDto? IncompleteDecision = null);

/// <summary>
/// ISS-032: a decision of the invoice stranded after its status transition, before it was complete (its Decision Record written AND the
/// approval portion linked to it, the repeat's own definition). A read-only hint: the caller finishes it by repeating the same decision
/// (approve, reject or return), under that route's own rules.
/// </summary>
/// <param name="Verb"><c>Approve</c>, <c>Reject</c> or <c>Return</c>.</param>
/// <param name="FailedStep">Where it stopped: <c>portion</c> (no Decision Record; the approval portion's status was not moved yet),
/// <c>record</c> (no Decision Record; the portion's status moved) or <c>link</c> (the Decision Record exists; a step after it did not
/// finish: its Signals, the portion's link to it, or the portion's status). At <c>link</c> the repeat finishes from the stored record and
/// ignores the request's reason and note.</param>
public sealed record InvoiceIncompleteDecisionDto(string Verb, string? FailedStep);

public sealed record ApprovalResult(
    ApprovalOutcome Outcome,
    string Code,
    string? Detail = null,
    ApprovalOpenLinesDto? OpenLines = null,
    Guid? DecisionId = null,
    Guid? DecisionRecordId = null,
    string? FailedStep = null,
    IReadOnlyList<Guid>? CommittedLineIds = null,
    Guid? LineDecisionId = null);

/// <summary>
/// Approves an invoice (FR-35): any one eligible approver (D-40), I-2 enforced, undecided Clean lines accepted in bulk (D-72), the status moved to
/// Approved through 014, the approved total frozen on the portion, the invoice's open Signals closed (D-122, EB-D-172), and exactly one Decision
/// Record naming who decided (074, D-100).
/// </summary>
/// <remarks>
/// <para><b>Authorization.</b> The route has already proven Write on the invoice as the caller (<c>ebilling.invoice.decide</c>). Eligibility is
/// resolved LIVE from the core record on every call (<see cref="EligibleApproverResolver.ResolveAsync"/>); the stored N:N never grants. The caller
/// is eligible only when the caller's OWN contact (<see cref="IIdentityNormalizationService.ResolveAsync"/>, the recorder's rule) is one of the
/// eligible assignment contacts (EB-D-171): a contact's <c>sprk_systemuser</c> column is editable and never grants. A caller with no resolvable
/// contact gets <see cref="ApprovalOutcome.NotEligible"/>, a caller whose identity could not be read <see cref="ApprovalOutcome.Unavailable"/>,
/// both before anything is written. The decider is the caller's <c>systemuserid</c> from the authenticated principal; no contact id, Signal id
/// or policy version is taken from the request.</para>
/// <para><b>Exactly once (074 K-1 / K-4), three layers.</b> (1) Two processing locks, the invoice-decision lock shared with 104 / 105
/// (<see cref="SubmissionOverrideService.LockKey"/>) and the line-decision lock (<see cref="InvoiceLineDecisionService.LockKeyFor"/>, the
/// per-invoice <see cref="InvoiceLineDecisionService.LockKeyPrefix"/> key every line decision takes), so one decision runs per invoice. The bulk
/// accepts renew the line-decision lock (at <see cref="LockDuration"/>) while they write and stop when it is lost (ISS-050). (2) The
/// CLAIM: before the transition, the portion's decider, time and approved amount are written conditional on the portion's row version as read,
/// and only when the portion names no decider or the caller's own contact (K1); a concurrent approve that read the same version gets 409
/// <c>ebilling.approval.changed</c>, another person's unfinished claim 409 <c>ebilling.approval.claimed</c>, and nothing else is written. A
/// refused transition clears the claim again (K2). (3) Only the call whose 014 transition answered Transitioned writes the portion as Approved
/// and records; AlreadyInTarget is a no-op. The decision id is DERIVED from the portion (<see cref="DecisionIdFor"/>), so every attempt by
/// anyone uses one id and the writer's same-id check refuses a second, different record.</para>
/// <para><b>Signals (D-122, EB-D-172).</b> The decision resolves every Open or Acknowledged Signal whose subject is the INVOICE, created at or
/// before the decision time (the line Signals are their lines' decisions'). The set is derived server-side, the caller's close rights are
/// asked as the caller BEFORE any write (<see cref="HumanDecisionSignalClose.AuthorizeAsync"/>: AppendTo on the core record, Write on the
/// invoice), and the set is stored WITH the record (<c>ResolvedSignalIds</c> and the read time and policy codes in the facts). After the record
/// the set is closed as Acted naming the approver, before the link; a close that failed (a fault or a change since the read) answers 503
/// <c>ebilling.approval.incomplete</c> at step <c>signals</c>, and the claimant's repeat finishes the remaining closes under the same record (no
/// second record), then links. A repeat closes the set stored with the record
/// (<see cref="BillingDecisionRecorder.FindStoredResolvedSetAsync"/>), never a fresh read; before the record exists it re-derives the set with
/// the decision time frozen by the claim as the bound, so a Signal raised after the decision is never added.</para>
/// <para><b>Order and recovery (074 K-3).</b> Every permanent refusal the writer can give is checked before the first write: the invoice names
/// exactly one core record (<see cref="InvoiceFamilyCoreRecordGuard.CoreRecordLookups"/>) and the recorder's filing read derives exactly that one
/// (<see cref="CoreAncestorResolver.ResolveStampsAsync"/>), the Signal close is authorized, and the decision passes
/// <see cref="BillingDecisionRecorder.Preflight"/>. The order is: complete an earlier attempt's bulk accept (F2) → accept Clean → Unreviewed rows
/// → totals → claim → transition → portion Approved → record → Signals → link. A failure after the transition answers 503
/// <c>ebilling.approval.incomplete</c>; the CLAIMANT repeating the approve finds the invoice Approved and completes the portion, the record (same
/// id, same content: the hash ignores facts and time), the Signals and the link. Anyone else gets a 200 no-op and no record. Task 165b-3:
/// completion decides only from server-written sources: "complete" needs the writer-created approve record, and before the repeat writes that
/// record it re-runs the approval checks and requires the approved amount to equal the line-derived total (409
/// <c>ebilling.approve.completion_refused</c> otherwise, nothing written).</para>
/// </remarks>
public sealed class InvoiceApprovalService
{
    public const string ApproverRole = "invoice-approver";
    internal const string ApproveActionCode = "approve-invoice";

    internal const int PortionPending = InvoiceSubmissionPersister.ApprovalStatusPending;
    internal const int PortionApproved = 100000001;
    internal const int PortionRejected = 100000002;
    internal const int PortionReturned = 100000003;

    internal const string PortionAmount = "sprk_approvedamount";
    internal const string PortionDecidedOn = "sprk_decidedon";
    internal const string PortionDecidedBy = "sprk_decidedby";
    internal const string PortionRecord = "sprk_decisionrecord";

    /// <summary>The line-decision codes whose record proves a line's decision is recorded (F2).</summary>
    private static readonly string[] LineActionCodes = ["accept-line", "reduce-line", "disallow-line"];

    /// <summary>Task 165b-3 part B: the invoice's server-written creation time, the lower bound of the portion's decision time at completion.</summary>
    private const string InvoiceCreatedOn = "createdon";

    /// <summary>
    /// Task 165b-3 part B fix round (uac-r2 note a): the ISO 4217 codes whose minor unit has MORE than 2 decimals (3 for each of these).
    /// <see cref="InvoiceTotalsCalculator"/> rounds every total to 2 decimals, so an amount in one of these would lose a digit: approve refuses
    /// them before its claim, and completion runs the same check (<see cref="CurrencyRefused"/>). A code with 2 decimals or fewer (USD, AUD,
    /// JPY) is not refused: rounding to 2 decimals loses nothing there.
    /// </summary>
    private static readonly HashSet<string> MoreThanTwoDecimalCurrencies = new(StringComparer.Ordinal) { "BHD", "KWD", "JOD", "OMR", "TND", "LYD", "IQD" };

    /// <summary>Long enough for the accept-Clean, the totals and the record; a lock that outlives a crash expires by itself.</summary>
    internal static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(5);

    private static readonly string[] InvoiceColumns =
    [
        "statuscode", InvoiceSubmissionPersister.InvoiceVendorOrg,
        // Task 165b-2: the billed total and the five stored totals, compared with the calculator over the lines (no extra query).
        .. InvoiceTotalsService.StoredTotalsColumns,
        // Task 165b-3 part B: the completion's bounds, read with the invoice (no extra query): server-written createdon, and the currency.
        InvoiceCreatedOn, InvoiceSubmissionPersister.InvoiceCurrency,
        .. EligibleApproverResolver.CoreLookupColumns(InvoiceReviewReadService.InvoiceEntity),
    ];

    private readonly IGenericEntityService _entities;
    private readonly EligibleApproverResolver _resolver;
    private readonly InvoiceLineDecisionService _lines;
    private readonly IInvoiceTotalsService _totals;
    private readonly IInvoiceLifecycleService _lifecycle;
    private readonly BillingDecisionRecorder _recorder;
    private readonly IIdempotencyService _locks;
    private readonly IIdentityNormalizationService _identity;
    private readonly CoreAncestorResolver _coreAncestors;
    private readonly CallerRecordAccessProbe _probe;
    private readonly HumanDecisionSignalClose.CloseActed _closeActed;
    private readonly Func<InvoiceContextService.InvoiceCaller, Guid, CancellationToken, Task<bool>> _canDecide;
    private readonly ILogger<InvoiceApprovalService> _logger;
    private readonly TimeProvider _time;

    /// <summary>Task 199 (EB-D-274): <see cref="FinanceRollupService.RefreshInvoiceParentsAsync"/>, run once an approve has answered
    /// Approved (its approve record exists, so the invoice now counts). A seam so the tests see each call; best effort inside.</summary>
    private readonly Func<Guid, CancellationToken, Task> _refreshParents;

    public InvoiceApprovalService(
        IGenericEntityService entities,
        EligibleApproverResolver resolver,
        InvoiceLineDecisionService lines,
        IInvoiceTotalsService totals,
        IInvoiceLifecycleService lifecycle,
        BillingDecisionRecorder recorder,
        IIdempotencyService locks,
        IIdentityNormalizationService identity,
        CoreAncestorResolver coreAncestors,
        CallerRecordAccessProbe probe,
        SignalWriter signals,
        AuthorizationService authorization,
        FinanceRollupService rollup,
        ILogger<InvoiceApprovalService> logger)
        : this(
            entities, resolver, lines, totals, lifecycle, recorder, locks, identity, coreAncestors, probe,
            (signals ?? throw new ArgumentNullException(nameof(signals))).CloseActedByDecisionAsync,
            DecideCheck(authorization ?? throw new ArgumentNullException(nameof(authorization)), logger),
            logger,
            null,
            (rollup ?? throw new ArgumentNullException(nameof(rollup))).RefreshInvoiceParentsAsync)
    {
    }

    /// <summary>The seam the unit tests use: the Signal writer's close and the caller's decide right are passed as calls (100's pattern).</summary>
    internal InvoiceApprovalService(
        IGenericEntityService entities,
        EligibleApproverResolver resolver,
        InvoiceLineDecisionService lines,
        IInvoiceTotalsService totals,
        IInvoiceLifecycleService lifecycle,
        BillingDecisionRecorder recorder,
        IIdempotencyService locks,
        IIdentityNormalizationService identity,
        CoreAncestorResolver coreAncestors,
        CallerRecordAccessProbe probe,
        HumanDecisionSignalClose.CloseActed closeActed,
        Func<InvoiceContextService.InvoiceCaller, Guid, CancellationToken, Task<bool>> canDecide,
        ILogger<InvoiceApprovalService> logger,
        TimeProvider? time,
        Func<Guid, CancellationToken, Task>? refreshParents = null)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _lines = lines ?? throw new ArgumentNullException(nameof(lines));
        _totals = totals ?? throw new ArgumentNullException(nameof(totals));
        _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _locks = locks ?? throw new ArgumentNullException(nameof(locks));
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _coreAncestors = coreAncestors ?? throw new ArgumentNullException(nameof(coreAncestors));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _closeActed = closeActed ?? throw new ArgumentNullException(nameof(closeActed));
        _canDecide = canDecide ?? throw new ArgumentNullException(nameof(canDecide));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? TimeProvider.System;
        _refreshParents = refreshParents ?? ((_, _) => Task.CompletedTask);
    }

    /// <summary>F4: the decide right (Write on the invoice) asked of Dataverse as the caller, as the review read's <c>canDecide</c>.</summary>
    internal static Func<InvoiceContextService.InvoiceCaller, Guid, CancellationToken, Task<bool>> DecideCheck(AuthorizationService authorization, ILogger logger) =>
        async (caller, invoiceId, ct) => await CallerReadCheck.CheckAsync(
            authorization, caller, FinanceAuthorizationFilter.InvoiceEntitySet, "ebilling.invoice.decide", invoiceId, logger, "Invoice approval", ct)
            .ConfigureAwait(false) == CallerReadOutcome.Readable;

    /// <summary>The approval's one decision id: derived from the portion, so every attempt by every approver uses the same id (074: "103: from the
    /// approval portion").</summary>
    public static Guid DecisionIdFor(Guid approvalId) => InvoiceSubmissionPersister.IdOf($"ebilling-approve-{approvalId:D}");

    /// <summary>The decision id of the bulk accept an approve runs over the undecided Clean lines (D-72).</summary>
    public static Guid AcceptCleanDecisionIdFor(Guid approvalId) => InvoiceSubmissionPersister.IdOf($"ebilling-approve-accept-clean-{approvalId:D}");

    // ── GET ──

    /// <summary>
    /// The approval state for the caller, with the D-78 recheck: eligibility is resolved live and, while the portion is Pending on an invoice In
    /// Review, mirrored onto the stored set (best effort). <paramref name="caller"/> is asked for the decide right (F4); without it
    /// <c>canApprove</c> is false. Null when the invoice does not exist (uniform 404). Throws on a read fault.
    /// </summary>
    public async Task<InvoiceApprovalStateDto?> GetAsync(
        Guid invoiceId, Guid? callerSystemUserId, InvoiceContextService.InvoiceCaller? caller, CancellationToken ct)
    {
        var invoice = await ReadInvoiceAsync(invoiceId, ct).ConfigureAwait(false);
        if (invoice is null)
        {
            return null;
        }

        var portions = await _resolver.ReadPortionsAsync(invoiceId, ct).ConfigureAwait(false);
        var portion = portions.Count == 1 ? portions[0] : null;
        var lines = await ReadLinesAsync(invoiceId, ct).ConfigureAwait(false);
        // 082c-2: a Procedure hold refuses approve, so the state shows it as held (canApprove false). Only the blocked-submission hold also
        // refuses Reject and Return (InvoiceRejectReturnService), so the state names it apart for the page.
        var blockedSubmissionHeld = (await HoldAsync(invoiceId, ct).ConfigureAwait(false)).Held;
        var held = blockedSubmissionHeld
            || (await InvoiceProcedureHold.ReasonsAsync(_entities, invoiceId, ct).ConfigureAwait(false)).Count > 0;
        // Task 095d-0 (EB-D-185, EB-D-190): the page's Approve and Reject follow the same gate the routes refuse on (no firm, held, or the re-run pending).
        var firmNeeded = await InvoiceFirmGate.CheckAsync(_entities, invoice, ct).ConfigureAwait(false) != InvoiceFirmGateResult.Open;
        var correctionsPending = (await InvoiceCorrectionReevaluation.ReadUnappliedAsync(_entities, invoiceId, lines, ct).ConfigureAwait(false)).Count > 0;

        EligibleApproverSet? set = null;
        if (EligibleApproverResolver.SingleCoreOf(InvoiceReviewReadService.InvoiceEntity, invoice) is { } core)
        {
            try
            {
                set = await _resolver.ResolveAsync(core.Entity, core.Id, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("Approval state of invoice {InvoiceId}: eligibility could not be resolved ({ExceptionType}).", invoiceId, ex.GetType().Name);
            }
        }

        var resolvedOn = portion?.GetAttributeValue<DateTime?>(EligibleApproverResolver.ResolvedOnColumn);
        if (set is not null && portion is not null && StatusOf(portion) == PortionPending && InvoiceStatus(invoice) == InvoiceStatusCodes.InReview)
        {
            try
            {
                var sync = await _resolver.SyncAsync(portion.Id, set, resolvedOn, ct).ConfigureAwait(false);
                if (sync.Stamped)
                {
                    resolvedOn = _time.GetUtcNow().UtcDateTime;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // The stored set only feeds the view; the next GET or refresh run retries. Eligibility here is the live set.
                _logger.LogWarning("Approval state of invoice {InvoiceId}: the eligible approvers could not be stored ({ExceptionType}).", invoiceId, ex.GetType().Name);
            }
        }

        // ISS-032: the decision the invoice's status shows (Approved, Rejected, Returned to Firm) and the person the portion names as its decider.
        // Only they finish an unrecorded one (the claimant's repeat, below); the hint is then asked for them alone.
        var strandedKind = portion is null ? null : StrandedKindOf(InvoiceStatus(invoice));
        var claimedBy = portion?.GetAttributeValue<EntityReference>(PortionDecidedBy)?.Id is { } c && c != Guid.Empty ? c : (Guid?)null;

        // EB-D-171: eligible only by the caller's own contact. Best effort here: a read fault shows "not eligible"; approve refuses it.
        var callerEligible = false;
        var claimant = false;
        if ((set is not null || (strandedKind is not null && claimedBy is not null)) && callerSystemUserId is { } user && user != Guid.Empty)
        {
            var contact = await CallerContactAsync(invoiceId, user, ct).ConfigureAwait(false);
            callerEligible = set is not null && contact.Failure is null && set.ForContact(contact.ContactId) is not null;
            claimant = strandedKind is not null && contact.Failure is null && contact.ContactId is { } own && own == claimedBy;
        }

        // F4: canApprove also needs the decide right (Write on the invoice), asked as the caller; "could not answer" is no. ISS-032: the claimant's
        // repeat needs it too (the decide routes' filter), so it is asked for them as well; canApprove still needs eligibility.
        var canDecide = false;
        if ((callerEligible || claimant) && caller is not null)
        {
            try
            {
                canDecide = await _canDecide(caller, invoiceId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("Approval state of invoice {InvoiceId}: the caller's decide right could not be read ({ExceptionType}).", invoiceId, ex.GetType().Name);
            }
        }

        // Task 165b-3 part B (EB-D-208): the state counts the invoice as Approved, Sent to AP or Paid only with the writer-created approve record.
        // Read only when the portion and the invoice both say so; a fault (the read or the writer identity) throws, as every read here does.
        var approveRecorded = portion is not null && StatusOf(portion) == PortionApproved && IsCountedStatus(InvoiceStatus(invoice))
            && (await InvoicesWithApproveRecordAsync(_entities, [invoiceId], _recorder.WriterUserIdAsync, ct).ConfigureAwait(false)).Contains(invoiceId);

        // ISS-032: asked only for the claimant with the decide right; an approve's record read above (approveRecorded) is reused, not read again.
        var incomplete = claimant && canDecide && portion is not null
            ? await IncompleteDecisionAsync(invoiceId, portion, strandedKind!.Value, callerEligible, approveRecorded, ct).ConfigureAwait(false)
            : null;

        return State(invoice, portion, lines, held, correctionsPending, set, eligibilityUnavailable: set is null, callerEligible, canDecide, resolvedOn, firmNeeded,
            approveRecorded, blockedSubmissionHeld) with
        { IncompleteDecision = incomplete };
    }

    /// <summary>ISS-032: the decision a status shows. Approve has no <see cref="InvoiceDecisionKind"/>; null is any status that is not a decision's target.</summary>
    private enum StrandedKind
    {
        Approve,
        Reject,
        Return,
    }

    private static StrandedKind? StrandedKindOf(int? invoiceStatus) =>
        invoiceStatus == InvoiceStatusCodes.Approved ? StrandedKind.Approve
        : InvoiceRejectReturnService.KindOfInvoiceStatus(invoiceStatus) switch
        {
            InvoiceDecisionKind.Reject => StrandedKind.Reject,
            InvoiceDecisionKind.Return => StrandedKind.Return,
            _ => null,
        };

    /// <summary>
    /// ISS-032: the hint that the decision the invoice's status shows is not complete, for the claimant who holds the decide right (checked by
    /// the caller). "Complete" is the claimant's repeat's own definition: the portion has the decision's status AND names its record. Reject
    /// and return by <see cref="InvoiceRejectReturnService.UnfinishedStepAsync"/>. Approve: <paramref name="approveRecorded"/> (the
    /// writer-created approve record, the match completion uses, already read for the state when the portion is Approved) or, for a portion
    /// still Pending, <see cref="WriterApproveRecordsAsync"/>. With the record, an unlinked portion (or one not yet Approved) is <c>link</c>;
    /// the repeat finishes it without re-checking eligibility (<see cref="CheckCompletionAsync"/> runs only while no record exists), so neither
    /// does the hint. Without it, the repeat re-checks eligibility before it writes the record, so <c>record</c> and <c>portion</c> are
    /// hinted only to an eligible caller. A portion that records another decision is not this one's (none). A lookup fault gives no hint and
    /// is logged (ids only). Read only.
    /// </summary>
    private async Task<InvoiceIncompleteDecisionDto?> IncompleteDecisionAsync(
        Guid invoiceId, Entity portion, StrandedKind kind, bool callerEligible, bool approveRecorded, CancellationToken ct)
    {
        string? step;
        try
        {
            step = kind == StrandedKind.Approve
                ? await UnfinishedApproveStepAsync(invoiceId, portion, callerEligible, approveRecorded, ct).ConfigureAwait(false)
                : await InvoiceRejectReturnService.UnfinishedStepAsync(
                    _recorder, kind == StrandedKind.Reject ? InvoiceDecisionKind.Reject : InvoiceDecisionKind.Return, invoiceId, portion, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Approval state of invoice {InvoiceId}: whether its {Verb} decision is recorded could not be read ({Fault}); no hint is given.",
                invoiceId, kind, (ex as DecisionRecordRefusedException)?.Reason.ToString() ?? ex.GetType().Name);
            return null;
        }

        return step is null ? null : new InvoiceIncompleteDecisionDto(kind.ToString(), step);
    }

    /// <summary>ISS-032: the approve half of <see cref="IncompleteDecisionAsync"/>. Throws on a lookup fault.</summary>
    private async Task<string?> UnfinishedApproveStepAsync(Guid invoiceId, Entity portion, bool callerEligible, bool approveRecorded, CancellationToken ct)
    {
        // K1 (as reject and return): a portion that records another decision is not this approve's to finish.
        var portionStatus = StatusOf(portion);
        if (portionStatus is not (PortionPending or null) && portionStatus != PortionApproved)
        {
            return null;
        }

        // An Approved portion's record was read for the state (approveRecorded: the same match completion makes), so it is not read again (K3);
        // a Pending portion's was not, so it is read here.
        var recorded = portionStatus == PortionApproved
            ? approveRecorded
            : (await WriterApproveRecordsAsync(invoiceId, DecisionIdFor(portion.Id), ct).ConfigureAwait(false)).Count > 0;
        if (recorded)
        {
            var linked = portion.GetAttributeValue<EntityReference>(PortionRecord)?.Id is { } link && link != Guid.Empty;
            return portionStatus == PortionApproved && linked ? null : "link";
        }

        return !callerEligible ? null : portionStatus == PortionApproved ? "record" : "portion";
    }

    // ── POST approve ──

    /// <summary>Approves the invoice as the caller. See the class remarks for the order and the exactly-once rule.</summary>
    /// <param name="note">Task 095f-2a (EB-D-236, design 5.3): the optional approval note; null, empty or whitespace-only means none, and the
    /// approval then behaves (and its record hashes) exactly as before. Checked by <see cref="InvoiceCorrectionNote.Check"/> before any lock or
    /// read. Given, it is the record's <c>Values["note"]</c> and the invoice's <see cref="InvoiceCorrectionNote.DecisionColumn"/>, written in the
    /// transition's own conditional update; with none the column is left unchanged (EB-D-240). Never logged.</param>
    public async Task<ApprovalResult> ApproveAsync(Guid invoiceId, Guid callerSystemUserId, string? note, string? callerBearerToken, CancellationToken ct)
    {
        if (invoiceId == Guid.Empty || callerSystemUserId == Guid.Empty)
        {
            return new ApprovalResult(ApprovalOutcome.InvalidRequest, LineDecisionCodes.InvalidRequest, "An invoice and a caller are required.");
        }

        var checkedNote = InvoiceCorrectionNote.Check(note);
        if (InvoiceCorrectionNote.DecisionRefusalOf(checkedNote.Refusal) is { } noteRefusal)
        {
            return new ApprovalResult(ApprovalOutcome.InvalidRequest, noteRefusal.Code, noteRefusal.Detail);
        }

        var owner = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var decisionKey = SubmissionOverrideService.LockKey(invoiceId);
        var lineKey = InvoiceLineDecisionService.LockKeyFor(invoiceId);

        if (await AcquireAsync(decisionKey, owner, invoiceId, ct).ConfigureAwait(false) is { } first)
        {
            return first;
        }

        ApprovalResult result;
        try
        {
            if (await AcquireAsync(lineKey, owner, invoiceId, ct).ConfigureAwait(false) is { } second)
            {
                return second;
            }

            try
            {
                result = await ApproveHeldAsync(invoiceId, callerSystemUserId, checkedNote.Value, callerBearerToken, owner, ct).ConfigureAwait(false);
            }
            finally
            {
                await ReleaseAsync(lineKey, owner, invoiceId).ConfigureAwait(false);
            }
        }
        finally
        {
            await ReleaseAsync(decisionKey, owner, invoiceId).ConfigureAwait(false);
        }

        // Task 199 (EB-D-274): the invoice counts once its status is Approved and its approve record exists. An Approved answer says this
        // call wrote (or finished) both; an Incomplete one says the status moved and a later step (possibly after the record) did not
        // finish, so the invoice may already count. Both refresh the matter and project rollups: the recalculation reads what is stored, so
        // a refresh before the record is a no-op. Refused, conflicting and unavailable answers moved nothing and refresh nothing.
        // It runs after the locks are released and is best effort (RefreshInvoiceParentsAsync logs a fault and goes no further). The verb
        // has committed, so the refresh does not take the request's token: a client that leaves now must still get (and the endpoint must
        // still act on) the answer above, e.g. its adjustment notice; the Dataverse client's own timeouts bound the call.
        if (result.Outcome is ApprovalOutcome.Approved or ApprovalOutcome.Incomplete)
        {
            // Guarded here too (ontology-r1 N1): the refresh is a delegate, so best effort must hold at this boundary whatever it does.
            try
            {
                await _refreshParents(invoiceId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Approve of invoice {InvoiceId}: its parents' finance rollup was not refreshed ({ExceptionType})", invoiceId, ex.GetType().Name);
            }
        }

        return result;
    }

    /// <param name="lockOwner">ISS-050: the owner id under which this approve holds the line-decision lock; its bulk accepts renew that lock.</param>
    private async Task<ApprovalResult> ApproveHeldAsync(Guid invoiceId, Guid caller, string? note, string? callerBearerToken, string lockOwner, CancellationToken ct)
    {
        Entity? invoice;
        IReadOnlyList<Entity> portions;
        try
        {
            invoice = await ReadInvoiceAsync(invoiceId, ct).ConfigureAwait(false);
            if (invoice is null)
            {
                return new ApprovalResult(ApprovalOutcome.InvoiceNotFound, "ebilling.invoice.not_found");
            }

            portions = await _resolver.ReadPortionsAsync(invoiceId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(invoiceId, "read", ex);
        }

        if (portions.Count != 1)
        {
            _logger.LogWarning("Approve of invoice {InvoiceId}: {Count} approval portions; nothing changed.", invoiceId, portions.Count);
            return portions.Count == 0
                ? new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.PortionMissing, "The invoice has no approval record.")
                : new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.PortionAmbiguous, "The invoice has more than one approval record.");
        }

        var portion = portions[0];
        var approvalId = portion.Id;
        var decisionId = DecisionIdFor(approvalId);
        var portionStatus = StatusOf(portion);
        var invoiceStatus = InvoiceStatus(invoice);

        // ── Already approved (a second approve, or the claimant completing an interrupted one). ──
        if (portionStatus == PortionApproved || invoiceStatus == InvoiceStatusCodes.Approved)
        {
            return await CompleteOrNoOpAsync(invoice, portion, caller, note, callerBearerToken, decisionId, ct).ConfigureAwait(false);
        }

        if (portionStatus is PortionRejected or PortionReturned)
        {
            return new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.AlreadyDecided, "The invoice was already decided.");
        }

        // ── K4: only a Pending portion is approvable; an unknown (or missing) status is refused, never assumed Pending. ──
        if (portionStatus != PortionPending)
        {
            _logger.LogWarning("Approve of invoice {InvoiceId}: the approval status {Status} is not recognised; nothing changed.", invoiceId, portionStatus);
            return new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.StatusUnknown, "The approval record's status is not recognised.");
        }

        // Task 097: a Superseded invoice (closed by its correction) is refused here like every other status but In Review.
        if (invoiceStatus != InvoiceStatusCodes.InReview)
        {
            return new ApprovalResult(ApprovalOutcome.NotInReview, InvoiceApprovalCodes.NotInReview, "Only an invoice In Review can be approved.");
        }

        // ── F3 / 074 K-3: the invoice names exactly one core record (013's lookups), before anything is written. ──
        if (EligibleApproverResolver.SingleCoreOf(InvoiceReviewReadService.InvoiceEntity, invoice) is not { } core)
        {
            _logger.LogError("Approve of invoice {InvoiceId}: the invoice names no single core record; nothing changed.", invoiceId);
            return new ApprovalResult(ApprovalOutcome.Failed, InvoiceApprovalCodes.CoreUnresolved, "The invoice names no single core record.");
        }

        // ── FR-35, EB-D-171: eligibility, LIVE from the core record, by the caller's OWN contact. The stored N:N never grants. ──
        var callerContact = await CallerContactAsync(invoiceId, caller, ct).ConfigureAwait(false);
        if (callerContact.Failure is { } identityFailure)
        {
            return identityFailure;
        }

        var eligibility = await EligibleApproverAsync(invoiceId, core, callerContact.ContactId, ct).ConfigureAwait(false);
        if (eligibility.Refusal is { } notEligible)
        {
            return notEligible;
        }

        var approver = eligibility.Approver!;

        // ── K1: another person's unfinished claim is theirs to complete; nothing is written over it. ──
        if (portion.GetAttributeValue<EntityReference>(PortionDecidedBy) is { } claimedBy && claimedBy.Id != Guid.Empty && claimedBy.Id != approver.ContactId)
        {
            _logger.LogWarning("Approve of invoice {InvoiceId}: the approval is claimed by another approver's unfinished approve; nothing changed.", invoiceId);
            return new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.Claimed,
                "Another approver's approval of this invoice has not finished. They complete it by approving again.");
        }

        // ── The holds, the corrections, I-2, the line origin and the stored totals, on the line set read under both locks, before any write. ──
        var approvable = await CheckApprovableAsync(invoice, ct).ConfigureAwait(false);
        if (approvable.Refusal is { } refused)
        {
            return refused;
        }

        var lineRows = approvable.Lines;
        var decidedOn = Seconds(_time.GetUtcNow());

        // ── EB-D-172: the invoice's open Signals created by the decision time, derived server-side; the close authorized BEFORE any write. ──
        var signals = await ReadInvoiceSignalsAsync(invoiceId, decidedOn.UtcDateTime, ct).ConfigureAwait(false);
        if (signals.Failure is { } signalFailure)
        {
            return signalFailure;
        }

        // #5004: this attempt has written nothing, but an earlier one may have: its claim, the lines it accepted in bulk, or the Unreviewed rows
        // of decided lines (the last two leave decided lines, which a reviewer's own decisions do too, so this is "may").
        var earlierMayHaveSaved = portion.GetAttributeValue<EntityReference>(PortionDecidedBy) is { } claim && claim.Id != Guid.Empty
            || lineRows.Any(l => l.GetAttributeValue<OptionSetValue>(InvoiceTotalsService.LineStatus)?.Value
                is (int)InvoiceLineStatus.Accepted or (int)InvoiceLineStatus.Reduced or (int)InvoiceLineStatus.Disallowed);
        if (await AuthorizeCloseAsync(invoiceId, core, signals.Set, callerBearerToken, earlierMayHaveSaved, ct).ConfigureAwait(false) is { } denied)
        {
            return denied;
        }

        // ── F3: the recorder files the record by the invoice's derived core stamp; it must be exactly the core above, before any write. ──
        if (await CheckFilingAsync(invoiceId, core, ct).ConfigureAwait(false) is { } filing)
        {
            return filing;
        }

        // ── F2: an earlier attempt's bulk accept whose lines were written but not recorded is completed first (never skipped). ──
        // ISS-050 fix round 1: whether THIS approve has written anything yet, so a later refusal never says "nothing was changed".
        var (bulkIncomplete, approveWrote) =
            await CompleteEarlierBulkAcceptAsync(invoiceId, approvalId, caller, callerBearerToken, lockOwner, lineRows, ct).ConfigureAwait(false);
        if (bulkIncomplete is not null)
        {
            return bulkIncomplete;
        }

        // ── D-72 (F-2): undecided Clean lines are accepted in bulk ("Accepted in bulk" rows, not labels). The caller holds the line lock, which the
        //    bulk accept renews (ISS-050) and stops on losing: Unavailable before its line write, Incomplete after it (FromLineResult). ──
        if (CleanCount(lineRows) > 0)
        {
            var lineDecisionId = AcceptCleanDecisionIdFor(approvalId);
            var accepted = await _lines.AcceptCleanHeldAsync(invoiceId, lineDecisionId, caller, callerBearerToken, lockOwner, LockDuration, ct).ConfigureAwait(false);
            if (!accepted.IsApplied)
            {
                return FromLineResult(accepted, invoiceId, "accept-clean", lineDecisionId, approveWrote, earlierMayHaveSaved);
            }

            approveWrote = true;
        }

        // ── D-72: Unreviewed rows for the AI-sourced fields of individually decided lines that no reviewer touched. ──
        var unreviewed = await _lines.WriteUnreviewedAsync(invoiceId, approvalId, caller, ApproverRole, decidedOn.UtcDateTime, lockOwner, LockDuration, ct)
            .ConfigureAwait(false);
        if (!unreviewed.IsApplied)
        {
            return FromLineResult(unreviewed, invoiceId, "unreviewed", lineDecisionId: null, approveWrote);
        }

        approveWrote |= unreviewed.CommittedLineIds is { Count: > 0 };

        // ── The approved total to freeze (016 recomputes it from the decided lines). ──
        // ISS-050 fix round 2: from here on a refusal after this approve wrote says so (ApproveNotFinishedText), never "nothing was changed".
        InvoiceTotalsCalculation totals;
        try
        {
            totals = await _totals.RecalculateAsync(invoiceId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(invoiceId, "totals", ex, approveWrote);
        }

        if (totals.IsRefused)
        {
            return new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.TotalsRefused, totals.Refusal!.Code);
        }

        var approvedAmount = totals.ApprovedTotal;
        var decision = BuildDecision(decisionId, invoice, approvalId, caller, approvedAmount, note, decidedOn, signals.Set);
        try
        {
            _recorder.Preflight(decision);
        }
        catch (DecisionRecordRefusedException ex)
        {
            _logger.LogError("Approve of invoice {InvoiceId}: the Decision Record would be refused ({Reason}); nothing changed.", invoiceId, ex.Reason);
            return new ApprovalResult(ApprovalOutcome.Failed, InvoiceApprovalCodes.DecisionInvalid, ex.Reason.ToString());
        }

        // ── The CLAIM: decider, time and frozen amount, conditional on the portion as read. ──
        var version = portion.TryGetAttributeValue<long>("versionnumber", out var v) ? v : 0L;
        if (version <= 0)
        {
            return new ApprovalResult(ApprovalOutcome.Unavailable, InvoiceApprovalCodes.Unavailable,
                approveWrote ? ApproveNotFinishedText : "The approval version could not be read; nothing was changed.");
        }

        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(
                EligibleApproverResolver.ApprovalEntity, approvalId, version.ToString(CultureInfo.InvariantCulture),
                ClaimFields(approver.ContactId, decidedOn, approvedAmount), ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            return new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.Changed, "The approval changed while it was prepared. Reload and try again.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(invoiceId, "claim", ex, approveWrote);
        }

        // ── 014: the only status writer. Only Transitioned records. 095f-2a (EB-D-240): a note goes to the decision note column in the same
        //    conditional update; with none (null) the column is left unchanged. ──
        InvoiceTransitionResult transition;
        try
        {
            transition = await _lifecycle.TransitionAsync(invoiceId, InvoiceLifecycleStatus.Approved, note, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The outcome is unknown (a timeout can land after the commit): the claimant's repeat completes it either way.
            return Incomplete(invoiceId, decisionId, "transition", ex.GetType().Name);
        }

        switch (transition.Outcome)
        {
            case InvoiceTransitionOutcome.Refused:
                _logger.LogWarning("Approve of invoice {InvoiceId}: the transition was refused ({Reason}).", invoiceId, transition.Reason);
                await ReleaseClaimAsync(invoiceId, approvalId, approver.ContactId, decidedOn, ct).ConfigureAwait(false);
                return new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.TransitionRefused, transition.Reason);
            case InvoiceTransitionOutcome.AlreadyInTarget:
                // The status was already Approved: another approve moved it first (the lock was defeated), or the status moved outside this
                // call. Task 165b-3 part B fix round: "already approved" only with the writer-created approve record under this approval's key;
                // without it the answer is Incomplete at "transition", so the claimant's repeat runs completion and its checks.
                IReadOnlyList<Guid> recorded;
                try
                {
                    recorded = await WriterApproveRecordsAsync(invoiceId, decisionId, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    return Incomplete(invoiceId, decisionId, "transition", ex.GetType().Name);
                }

                if (recorded.Count == 0)
                {
                    return Incomplete(invoiceId, decisionId, "transition", "already Approved, no approve record");
                }

                _logger.LogWarning("Approve of invoice {InvoiceId}: already Approved by another call; nothing recorded.", invoiceId);
                return new ApprovalResult(ApprovalOutcome.AlreadyApproved, "ok", DecisionId: decisionId, DecisionRecordId: recorded[0]);
        }

        return await FinishAsync(invoiceId, approvalId, decision, PortionPending, recordId: null, approver.ContactId, signals.Set, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The invoice is already Approved (or the portion is). The claimant (the person the portion names, matched by the caller's OWN contact,
    /// EB-D-171) completes what is missing: the portion status, the record (same id and content), the Signals and the link. Anyone else gets a
    /// no-op, and at most the portion's status is aligned (no attribution changes).
    /// </summary>
    /// <remarks>Task 165b-3: approval completion decides only from server-written sources. "Complete" needs the writer-created approve record
    /// (<see cref="WriterApproveRecordsAsync"/>); the portion's link counts only when it names that record. While no such record exists, the
    /// claimant's completion re-runs the approval checks (<see cref="CheckCompletionAsync"/>) before it writes one.</remarks>
    private async Task<ApprovalResult> CompleteOrNoOpAsync(
        Entity invoice, Entity portion, Guid caller, string? note, string? callerBearerToken, Guid decisionId, CancellationToken ct)
    {
        var invoiceId = invoice.Id;
        var decidedBy = portion.GetAttributeValue<EntityReference>(PortionDecidedBy);
        var portionStatus = StatusOf(portion);

        IReadOnlyList<(Guid Id, decimal? ApprovedAmount)> recordRows;
        try
        {
            recordRows = await WriterApproveRecordRowsAsync(invoiceId, decisionId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(invoiceId, "read", ex);
        }

        var recorded = recordRows.Select(r => r.Id).ToList();

        // Task 165b-3 fix round (F1): the portion's status is a user-writable column. An invoice that is not Approved with no writer-created
        // approve record is not an approved one, whatever the portion says: refused, never answered as "already approved". Nothing is written.
        if (recorded.Count == 0 && InvoiceStatus(invoice) != InvoiceStatusCodes.Approved)
        {
            return CompletionRefused(invoiceId, reasonCode: InvoiceApprovalCodes.CompletionStatusWithoutRecord);
        }

        Guid? recordId = portion.GetAttributeValue<EntityReference>(PortionRecord)?.Id is { } link && recorded.Contains(link) ? link : null;
        var complete = portionStatus == PortionApproved && recordId is not null;

        var claimant = false;
        Guid? callerContactId = null;
        if (!complete && decidedBy is not null && decidedBy.Id != Guid.Empty)
        {
            var callerContact = await CallerContactAsync(invoiceId, caller, ct).ConfigureAwait(false);
            if (callerContact.Failure is { } failure)
            {
                return failure;
            }

            callerContactId = callerContact.ContactId;
            claimant = callerContactId == decidedBy.Id;
        }

        // Task 165b-3 part B (EB-D-208): an Approved invoice with no writer-created approve record is not an approved one, so only its claimant's
        // completion (below) may go on. Anyone else is refused, never answered "already approved": another person's claim is theirs to complete;
        // with no claim at all, the status has no record. Nothing is written either way.
        if (recorded.Count == 0 && !claimant)
        {
            return decidedBy is not null && decidedBy.Id != Guid.Empty
                ? new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.Claimed,
                    "Another approver's approval of this invoice has not finished. They complete it by approving again.")
                : CompletionRefused(invoiceId, reasonCode: InvoiceApprovalCodes.CompletionStatusWithoutRecord);
        }

        if (complete || !claimant || InvoiceStatus(invoice) != InvoiceStatusCodes.Approved)
        {
            if (!complete && !claimant && portionStatus == PortionPending && decidedBy is not null && InvoiceStatus(invoice) == InvoiceStatusCodes.Approved)
            {
                // The claimant's call stopped after the transition: align the portion's status for the view; the record stays the claimant's.
                try
                {
                    await _entities.UpdateAsync(EligibleApproverResolver.ApprovalEntity, portion.Id,
                        new Dictionary<string, object> { [EligibleApproverResolver.ApprovalStatus] = new OptionSetValue(PortionApproved) }, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _logger.LogWarning("Approve of invoice {InvoiceId}: the portion status could not be aligned ({ExceptionType}).", invoiceId, ex.GetType().Name);
                }
            }

            return new ApprovalResult(ApprovalOutcome.AlreadyApproved, "ok", DecisionId: decisionId,
                DecisionRecordId: recordId ?? (recorded.Count > 0 ? recorded[0] : null));
        }

        // The claimant's repeat: rebuild the decision from what the claim froze (the hash ignores facts and time, so it matches a first write).
        if (EligibleApproverResolver.SingleCoreOf(InvoiceReviewReadService.InvoiceEntity, invoice) is not { } core)
        {
            _logger.LogError("Approve of invoice {InvoiceId}: the invoice names no single core record; the approval cannot be completed.", invoiceId);
            return new ApprovalResult(ApprovalOutcome.Failed, InvoiceApprovalCodes.CoreUnresolved, "The invoice names no single core record.");
        }

        // ── Task 165b-3: no writer-created approve record yet, so this call would write it: the approval checks run again first. ──
        if (recorded.Count == 0
            && await CheckCompletionAsync(invoice, portion, core, callerContactId, ct).ConfigureAwait(false) is { } completionRefused)
        {
            return completionRefused;
        }

        var decidedOn = portion.GetAttributeValue<DateTime?>(PortionDecidedOn) is { } on
            ? new DateTimeOffset(DateTime.SpecifyKind(on, DateTimeKind.Utc))
            : Seconds(_time.GetUtcNow());

        // EB-D-172: the set stored with the record when it exists; otherwise re-derived with the frozen decision time as the bound (never widened).
        var signals = await ReplaySignalsAsync(invoiceId, decisionId, decidedOn.UtcDateTime, ct).ConfigureAwait(false);
        if (signals.Failure is { } signalFailure)
        {
            return signalFailure;
        }

        if (await AuthorizeCloseAsync(invoiceId, core, signals.Set, callerBearerToken, earlierMayHaveSaved: true, ct).ConfigureAwait(false) is { } denied)
        {
            // #5004: the invoice is already Approved, so an unanswered check is an unfinished approval (the claimant repeats it), not "nothing was changed".
            return denied.Code == InvoiceApprovalCodes.CheckUnavailable
                ? Incomplete(invoiceId, decisionId, "signal-rights", "not answered")
                : denied;
        }

        var amount = portion.GetAttributeValue<Money>(PortionAmount)?.Value ?? 0m;
        var decision = BuildDecision(decisionId, invoice, portion.Id, caller, amount, note, decidedOn, signals.Set);
        _logger.LogInformation("Approve of invoice {InvoiceId}: completing the caller's interrupted approval.", invoiceId);
        // 095f-2a review F1 (K-1, design 2 Change 3, as reject and return): once the writer-created record exists it is finished as it is, even
        // when the portion is not yet linked to it (the first call stopped at "signals" or "link"): its stored set is closed and the link written;
        // RecordAsync is never asked again, so a repeat with an edited (or no) note completes, and the edited note is dropped. Before the record
        // exists the record takes the repeat's note, while the decision note column keeps what the first call's transition wrote.
        var existingRecord = recordId ?? (recorded.Count > 0 ? recorded[0] : null);

        // Review round 2 F2: RecordAsync is not asked again once the record exists, so its hash (which covers approvedAmount) no longer refuses a
        // changed portion amount. The stored amount is compared here instead; a mismatch (or an unreadable amount) is answered as the writer's
        // refusal was (Incomplete at "record"), before anything is written, closed or linked. Ids only in the log, never the amounts.
        if (existingRecord is { } held && recordRows.First(r => r.Id == held).ApprovedAmount != amount)
        {
            _logger.LogWarning("Approve of invoice {InvoiceId}: the portion's approved amount is not the one Decision Record {RecordId} holds; nothing was changed.",
                invoiceId, held);
            return Incomplete(invoiceId, decisionId, "record", nameof(DecisionRecordRefusalReason.ReviewInvalid));
        }

        // Review round 2 F1: the closes name the stored record's decider (signals.StoredDeciderUserId), never this caller; the caller only finishes it.
        return await FinishAsync(invoiceId, portion.Id, decision, portionStatus, existingRecord, decidedBy!.Id,
            signals.Set, ct, refuseAlreadyRecorded: recorded.Count == 0, storedDeciderUserId: signals.StoredDeciderUserId).ConfigureAwait(false);
    }

    /// <summary>After the transition: the portion as Approved (re-asserting the decider), the record, the Signals, the link. Each step is idempotent.
    /// <paramref name="refuseAlreadyRecorded"/> (task 165b-3 fix round, K3): the completion found no writer-created record, so a writer's
    /// "already recorded" answer names a record that landed after that read (both reads apply <see cref="WriterCreatedRecord"/> since ontology
    /// task 223: a concurrent approve of the same decision); it is refused, not linked or closed against.</summary>
    private async Task<ApprovalResult> FinishAsync(
        Guid invoiceId, Guid approvalId, BillingDecision decision, int? portionStatus, Guid? recordId, Guid deciderContactId,
        InvoiceSubmissionAfterSteps.ResolvedSignalSet signals, CancellationToken ct, bool refuseAlreadyRecorded = false, Guid? storedDeciderUserId = null)
    {
        var amount = decision.Facts["approvedAmount"] is decimal d ? d : 0m;
        // 095f-2a review round 2 F1 (#2507 K1, as reject and return): a repeat names the closes for the decider the stored record names, never
        // for whoever repeats; a first attempt (no stored record) is the caller's own decision.
        var decider = storedDeciderUserId ?? decision.Decider.SystemUserId ?? Guid.Empty;
        if (portionStatus != PortionApproved)
        {
            try
            {
                var fields = ClaimFields(deciderContactId, decision.DecidedOn!.Value, amount);
                fields[EligibleApproverResolver.ApprovalStatus] = new OptionSetValue(PortionApproved);
                await _entities.UpdateAsync(EligibleApproverResolver.ApprovalEntity, approvalId, fields, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return Incomplete(invoiceId, decision.DecisionId, "portion", ex.GetType().Name);
            }
        }

        if (recordId is { } existing && existing != Guid.Empty)
        {
            var notClosed = await HumanDecisionSignalClose.CloseSetAsync(_closeActed, signals, existing, decider, _logger, ct).ConfigureAwait(false);
            if (notClosed > 0)
            {
                return Incomplete(invoiceId, decision.DecisionId, "signals", $"{notClosed} Signals not closed");
            }

            // 095f-2a review F1: the record may exist without its link (a repeat that found it by its key): the link is written here, idempotently.
            return await LinkAsync(invoiceId, approvalId, decision.DecisionId, existing, ct).ConfigureAwait(false);
        }

        BillingDecisionRecordResult recorded;
        try
        {
            recorded = await _recorder.RecordAsync(decision, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Incomplete(invoiceId, decision.DecisionId, "record", (ex as DecisionRecordRefusedException)?.Reason.ToString() ?? ex.GetType().Name);
        }

        if (refuseAlreadyRecorded && recorded.AlreadyRecorded)
        {
            // K3: a writer-created record the completion's read did not see, so one that landed after it (a concurrent approve; ontology task
            // 223 made both reads WriterCreatedRecord). Refused rather than linked or closed against; the reason code keeps its older name.
            return CompletionRefused(invoiceId, reasonCode: InvoiceApprovalCodes.CompletionRecordNotWriterCreated);
        }

        // ── D-122: the stored set, closed as Acted by the record (a repeat: AlreadyClosedByThisRecord). A close that failed (a fault or a
        //    change since the read) leaves the approve Incomplete at "signals" BEFORE the link, so the claimant's repeat finds the record by
        //    its key and finishes it in the existing-record branch above (no second record): the remaining closes run over the same stored set,
        //    then the link (095f-2a review F1). ──
        var failedCloses = await HumanDecisionSignalClose.CloseSetAsync(_closeActed, signals, recorded.RecordId, decider, _logger, ct).ConfigureAwait(false);
        if (failedCloses > 0)
        {
            return Incomplete(invoiceId, decision.DecisionId, "signals", $"{failedCloses} Signals not closed");
        }

        return await LinkAsync(invoiceId, approvalId, decision.DecisionId, recorded.RecordId, ct).ConfigureAwait(false);
    }

    /// <summary>The portion to its Decision Record; the last step, so Approved is answered only once it is written. Idempotent.</summary>
    private async Task<ApprovalResult> LinkAsync(Guid invoiceId, Guid approvalId, Guid decisionId, Guid recordId, CancellationToken ct)
    {
        try
        {
            await _entities.UpdateAsync(EligibleApproverResolver.ApprovalEntity, approvalId,
                new Dictionary<string, object> { [PortionRecord] = new EntityReference(InvoiceReviewReadService.DecisionRecordEntity, recordId) }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Incomplete(invoiceId, decisionId, "link", ex.GetType().Name);
        }

        return Approved(invoiceId, decisionId, recordId);
    }

    private ApprovalResult Approved(Guid invoiceId, Guid decisionId, Guid recordId)
    {
        _logger.LogInformation("Invoice {InvoiceId} approved; Decision Record {RecordId}.", invoiceId, recordId);
        return new ApprovalResult(ApprovalOutcome.Approved, "ok", DecisionId: decisionId, DecisionRecordId: recordId);
    }

    /// <summary>
    /// K2: a refused transition leaves no claim behind. The portion is re-read and, while it still holds THIS call's claim (our contact and
    /// our decision time), the claim fields are cleared conditional on the version just read, so a later writer's change is never undone.
    /// Best effort: a failure only warns (the claimant's own repeat writes the claim again).
    /// </summary>
    private async Task ReleaseClaimAsync(Guid invoiceId, Guid approvalId, Guid contactId, DateTimeOffset decidedOn, CancellationToken ct)
    {
        try
        {
            var current = (await _resolver.ReadPortionsAsync(invoiceId, ct).ConfigureAwait(false)).FirstOrDefault(p => p.Id == approvalId);
            var ours = current is not null
                && current.GetAttributeValue<EntityReference>(PortionDecidedBy)?.Id == contactId
                && current.GetAttributeValue<DateTime?>(PortionDecidedOn) is { } on
                && DateTime.SpecifyKind(on, DateTimeKind.Utc) == decidedOn.UtcDateTime
                && StatusOf(current) == PortionPending;
            if (!ours || !current!.TryGetAttributeValue<long>("versionnumber", out var version) || version <= 0)
            {
                return;
            }

            await _entities.UpdateIfRowVersionMatchesAsync(
                EligibleApproverResolver.ApprovalEntity, approvalId, version.ToString(CultureInfo.InvariantCulture),
                new Dictionary<string, object> { [PortionDecidedBy] = DBNull.Value, [PortionDecidedOn] = DBNull.Value, [PortionAmount] = DBNull.Value },
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Approve of invoice {InvoiceId}: the claim of a refused approval could not be cleared ({ExceptionType}).", invoiceId, ex.GetType().Name);
        }
    }

    // ── EB-D-171: the caller's own contact ──

    private sealed record CallerContact(Guid? ContactId, ApprovalResult? Failure);

    /// <summary>
    /// The caller's OWN linked contact, by the recorder's rule (<see cref="IIdentityNormalizationService.ResolveAsync"/>: the user's primary
    /// contact, else the contact bound to their Entra oid). Null contact: the caller has none (not eligible). A failed read is Unavailable:
    /// the answer is unknown, so nothing is written either way.
    /// </summary>
    private async Task<CallerContact> CallerContactAsync(Guid invoiceId, Guid caller, CancellationToken ct)
    {
        try
        {
            var identity = await _identity.ResolveAsync(caller, ct).ConfigureAwait(false);
            if (identity.ContactId is { } contact && contact != Guid.Empty)
            {
                return new CallerContact(contact, null);
            }

            if (identity.ContactUnreadable)
            {
                _logger.LogWarning("Approve of invoice {InvoiceId}: the caller's linked contact could not be read ({Faults}); nothing was changed.", invoiceId, identity.Faults);
                return new CallerContact(null, new ApprovalResult(ApprovalOutcome.Unavailable, InvoiceApprovalCodes.Unavailable,
                    "Your eligibility could not be checked; nothing was changed. Try again.", FailedStep: "identity"));
            }

            return new CallerContact(null, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new CallerContact(null, Unavailable(invoiceId, "identity", ex));
        }
    }

    // ── EB-D-172: the invoice's Signals ──

    /// <param name="StoredDeciderUserId">095f-2a review round 2 F1: the stored record's <c>sprk_confirmedby</c> when the set was read from it (as
    /// reject and return carry it); null on a first attempt.</param>
    private sealed record SignalRead(InvoiceSubmissionAfterSteps.ResolvedSignalSet Set, ApprovalResult? Failure, Guid? StoredDeciderUserId = null);

    /// <summary>The invoice-level Open or Acknowledged Signals created at or before <paramref name="decidedOnUtc"/>, ordered by id (the record's hash).</summary>
    private async Task<SignalRead> ReadInvoiceSignalsAsync(Guid invoiceId, DateTime decidedOnUtc, CancellationToken ct)
    {
        var setReadAt = _time.GetUtcNow().UtcDateTime;
        try
        {
            var open = await InvoiceSubmissionAfterSteps.ReadOpenSignalsAsync(
                _entities, invoiceId, [], _logger, ct, createdOnOrBefore: decidedOnUtc).ConfigureAwait(false);
            var signals = open
                .Where(s => s.SubjectEntity == InvoiceReviewReadService.InvoiceEntity && s.SubjectId == invoiceId)
                .Select(s => s.Signal).DistinctBy(s => s.Id).OrderBy(s => s.Id).ToList();
            return new SignalRead(new InvoiceSubmissionAfterSteps.ResolvedSignalSet(setReadAt, signals), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new SignalRead(new InvoiceSubmissionAfterSteps.ResolvedSignalSet(DateTime.MinValue, []), Unavailable(invoiceId, "signals", ex));
        }
    }

    /// <summary>The claimant's repeat: the set stored with the record (never re-read); with no record yet, re-derived under the frozen bound.</summary>
    private async Task<SignalRead> ReplaySignalsAsync(Guid invoiceId, Guid decisionId, DateTime decidedOnUtc, CancellationToken ct)
    {
        DecisionRecordWriter.BillingStoredResolvedSet? stored;
        try
        {
            stored = await _recorder.FindStoredResolvedSetAsync(ApproveActionCode, invoiceId, decisionId, ct).ConfigureAwait(false);
        }
        catch (DecisionRecordRefusedException ex)
        {
            _logger.LogWarning("Approve of invoice {InvoiceId}: the stored Signal set could not be read ({Reason}); nothing changed.", invoiceId, ex.Reason);
            return new SignalRead(
                new InvoiceSubmissionAfterSteps.ResolvedSignalSet(DateTime.MinValue, []),
                ex.Reason == DecisionRecordRefusalReason.ReviewInvalid
                    ? new ApprovalResult(ApprovalOutcome.Failed, InvoiceApprovalCodes.DecisionInvalid, ex.Reason.ToString())
                    : new ApprovalResult(ApprovalOutcome.Unavailable, InvoiceApprovalCodes.Unavailable, "The approval could not be checked; nothing was changed. Try again.", FailedStep: "signals"));
        }

        if (stored is not null)
        {
            return new SignalRead(
                new InvoiceSubmissionAfterSteps.ResolvedSignalSet(
                    stored.SetReadAtUtc ?? DateTime.MinValue,
                    stored.Signals.Select(s => new InvoiceSubmissionAfterSteps.ResolvedSignal(s.SignalId, s.PolicyCode)).ToList()),
                null,
                StoredDeciderUserId: stored.ConfirmedByUserId);
        }

        return await ReadInvoiceSignalsAsync(invoiceId, decidedOnUtc, ct).ConfigureAwait(false);
    }

    /// <summary>FR-51 when the approval closes at least one Signal: AppendTo on the core record and Write on the invoice, asked as the caller. A check
    /// that got no answer is <see cref="InvoiceApprovalCodes.CheckUnavailable"/>, never a missing right (#5004).</summary>
    /// <param name="earlierMayHaveSaved">An earlier attempt may have saved a part, so the text does not say that nothing was changed.</param>
    private async Task<ApprovalResult?> AuthorizeCloseAsync(
        Guid invoiceId, (string Entity, Guid Id) core, InvoiceSubmissionAfterSteps.ResolvedSignalSet set, string? callerBearerToken, bool earlierMayHaveSaved, CancellationToken ct)
    {
        if (set.Signals.Count == 0)
        {
            return null;
        }

        DecisionCallerRefusal refusal;
        try
        {
            refusal = await HumanDecisionSignalClose.AuthorizeAsync(
                _entities, _probe, callerBearerToken, new DecisionCoreRecord(core.Entity, core.Id), invoiceId,
                [(InvoiceReviewReadService.InvoiceEntity, invoiceId)], _logger, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Approve of invoice {InvoiceId}: the caller's rights to close its Signals could not be asked ({ExceptionType}).", invoiceId, ex.GetType().Name);
            refusal = DecisionCallerRefusal.Unavailable;
        }

        switch (refusal)
        {
            case DecisionCallerRefusal.None:
                return null;
            case DecisionCallerRefusal.Unavailable:
                // No FailedStep: the page reads a 503 that names a step as "saved in part".
                return new ApprovalResult(ApprovalOutcome.Unavailable, InvoiceApprovalCodes.CheckUnavailable,
                    earlierMayHaveSaved ? HumanDecisionSignalClose.CheckUnavailableEarlierAttemptText : HumanDecisionSignalClose.CheckUnavailableText);
            default:
                _logger.LogWarning("Approve of invoice {InvoiceId}: the caller may not close its {Count} Signals ({Refusal}); nothing changed.",
                    invoiceId, set.Signals.Count, refusal);
                return new ApprovalResult(ApprovalOutcome.Forbidden, InvoiceApprovalCodes.NotAuthorized,
                    "You do not have permission to record a decision that resolves this invoice's findings.");
        }
    }

    // ── F3: the recorder's filing read ──

    /// <summary>
    /// The writer files the record by the invoice's derived core stamp and refuses any answer but exactly one. Asked here, before any write, so
    /// a refusal leaves nothing behind: a fault is Unavailable, any other answer (none, several, or a different core) is Failed.
    /// </summary>
    private async Task<ApprovalResult?> CheckFilingAsync(Guid invoiceId, (string Entity, Guid Id) core, CancellationToken ct)
    {
        CoreAncestorResult derived;
        try
        {
            derived = await _coreAncestors.ResolveStampsAsync(InvoiceReviewReadService.InvoiceEntity, invoiceId, ct, CoreAncestorIntent.ReadOnly).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(invoiceId, "filing", ex);
        }

        if (!derived.Succeeded && !derived.IsPermanent)
        {
            _logger.LogWarning("Approve of invoice {InvoiceId}: the invoice's core record could not be derived ({Error}); nothing changed.", invoiceId, derived.Error);
            return new ApprovalResult(ApprovalOutcome.Unavailable, InvoiceApprovalCodes.Unavailable, "The approval could not be completed; nothing was changed. Try again.", FailedStep: "filing");
        }

        if (derived.Stamps is [var own] && string.Equals(own.EntityType, core.Entity, StringComparison.OrdinalIgnoreCase) && own.RecordId == core.Id)
        {
            return null;
        }

        _logger.LogError("Approve of invoice {InvoiceId}: the invoice's derived core record ({Status}, {Count} stamps) is not its one core lookup; nothing changed.",
            invoiceId, derived.Status, derived.Stamps.Count);
        return new ApprovalResult(ApprovalOutcome.Failed, InvoiceApprovalCodes.CoreUnresolved, "The invoice names no single core record.");
    }

    // ── Task 165b item 1: line origin ──

    /// <summary>
    /// Null when every Fee and Expense line has a known origin (<see cref="InvoiceLineOrigin"/>): the invoice's own submission's intake line, or
    /// an Add line line with its <c>add-line</c> Decision Record. Otherwise 409 <see cref="InvoiceLineOrigin.UnknownOriginCode"/>, nothing
    /// written, logged with the table and row id only. A read fault is Unavailable (fail closed).
    /// </summary>
    private async Task<ApprovalResult?> CheckLineOriginAsync(Guid invoiceId, IReadOnlyList<Entity> lineRows, CancellationToken ct)
    {
        IReadOnlyList<InvoiceLineOrigin.UnknownLine> unknown;
        try
        {
            var own = await InvoiceBlockedHold.ReadOwnSubmissionAsync(_entities, invoiceId, [InvoiceSubmissionPersister.SubmissionInvoice], ct).ConfigureAwait(false);
            unknown = await InvoiceLineOrigin.UnknownOriginLinesAsync(_entities, invoiceId, own?.Id, lineRows, _recorder.WriterUserIdAsync, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(invoiceId, "line-origin", ex);
        }

        if (unknown.Count == 0)
        {
            return null;
        }

        foreach (var line in unknown)
        {
            _logger.LogWarning("Approval refusal {ReasonCode} on {Table} {RowId}", InvoiceLineOrigin.UnknownOriginCode, InvoiceTotalsService.LineEntity, line.Id);
        }

        // K6: an added line with no record is most likely an add that did not finish; say how to recover.
        return new ApprovalResult(ApprovalOutcome.Conflict, InvoiceLineOrigin.UnknownOriginCode,
            "A line on this invoice has no known origin, so the invoice cannot be approved. An administrator must review the invoice's lines."
            + (unknown.Any(l => l.AddedWithoutRecord) ? " If a line was added and the add did not finish, repeat the add." : string.Empty));
    }

    // ── The approval checks (shared by approve and its completion, task 165b-3) ──

    private sealed record Eligibility(EligibleApprover? Approver, ApprovalResult? Refusal);

    /// <summary>FR-35, EB-D-171: the caller's eligible-approver entry, resolved LIVE from the core record by the caller's OWN contact (the stored
    /// N:N never grants). A read fault is Unavailable; a caller who is not eligible is NotEligible. Nothing is written.</summary>
    private async Task<Eligibility> EligibleApproverAsync(Guid invoiceId, (string Entity, Guid Id) core, Guid? callerContactId, CancellationToken ct)
    {
        EligibleApproverSet set;
        try
        {
            set = await _resolver.ResolveAsync(core.Entity, core.Id, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new Eligibility(null, Unavailable(invoiceId, "eligibility", ex));
        }

        if (set.ForContact(callerContactId) is { } approver)
        {
            return new Eligibility(approver, null);
        }

        _logger.LogWarning("Approve of invoice {InvoiceId}: the caller is not an eligible approver ({Eligible} eligible, caller contact {Resolved}); nothing changed.",
            invoiceId, set.Approvers.Count, callerContactId is null ? "unresolved" : "resolved");
        return new Eligibility(null, new ApprovalResult(ApprovalOutcome.NotEligible, InvoiceApprovalCodes.NotEligible, "You are not an eligible approver of this invoice."));
    }

    /// <summary>The lines read, the first failed check (null when all pass) and, once the stored-totals check ran, the calculator's result over the lines.</summary>
    private sealed record Approvable(List<Entity> Lines, ApprovalResult? Refusal, InvoiceTotalsCalculation? Totals = null);

    /// <summary>
    /// The checks approve runs on the invoice and its line set before any write, in this order: the currency (165b-3 part B), the FR-20 hold,
    /// the firm gate, the Procedure hold, the corrections whose follow-through did not finish, I-2 (no line Pending or Flagged), the line
    /// origin (165b) and the stored totals (165b-2). Returns the lines read (under the caller's locks) when every check passes. A read fault is Unavailable (fail closed).
    /// Nothing is written. Completion calls the same method, so approve and completion never disagree.
    /// </summary>
    private async Task<Approvable> CheckApprovableAsync(Entity invoice, CancellationToken ct)
    {
        var invoiceId = invoice.Id;

        // ── Task 165b-3 part B fix round (uac-r2 note a): the totals are rounded to 2 decimals, so a currency with more is refused here, before
        //    the claim (and at completion, which runs this method). A pure check on the invoice as read: no query. ──
        if (CurrencyRefused(invoice.GetAttributeValue<string>(InvoiceSubmissionPersister.InvoiceCurrency)))
        {
            _logger.LogWarning("Approve of invoice {InvoiceId}: the currency has more than 2 decimals or is not a currency code ({ReasonCode}); nothing changed.",
                invoiceId, InvoiceApprovalCodes.CurrencyUnsupported);
            return new Approvable([], new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.CurrencyUnsupported,
                "This invoice's currency has more than two decimal places, which the approved total cannot hold. An administrator must review the invoice."));
        }

        // ── FR-20: a blocked submission holds the invoice from approval until it is decided. ──
        // ── 101 fix round, part 3 (F-2): a correction whose follow-through did not finish holds it until repeated. A read fault refuses (fail closed). ──
        List<Entity> lineRows;
        IReadOnlyList<InvoiceCorrectionReevaluation.UnappliedCorrection> unapplied;
        try
        {
            if (await HoldAsync(invoiceId, ct).ConfigureAwait(false) is { Held: true } hold)
            {
                // Task 165a: the same code; an invoice whose own submission is not linked cannot be released by deciding a submission.
                return new Approvable([], new ApprovalResult(ApprovalOutcome.Held, InvoiceApprovalCodes.Held,
                    hold.ReasonCode == InvoiceBlockedHold.HeldOwnSubmissionUnlinked
                        ? InvoiceBlockedHold.OwnSubmissionUnlinkedDetail
                        : "The invoice is held until its blocked submission is decided."));
            }

            // ── Task 095c-4: no firm, or a stored "firm needed" hold (a firm set natively does not lift it). Before I-2, so zero lines are refused. ──
            //    Task 095d-0 (EB-D-185): the same gate every decision uses (InvoiceFirmGate): no firm, held for one, or the post-Set-firm re-run pending. ──
            if (await InvoiceFirmGate.CheckAsync(_entities, invoice, ct).ConfigureAwait(false) is not InvoiceFirmGateResult.Open and var need)
            {
                _logger.LogWarning("Approve of invoice {InvoiceId}: the invoice needs a firm ({Need}); nothing changed.", invoiceId, need);
                return new Approvable([], new ApprovalResult(ApprovalOutcome.Held, InvoiceApprovalCodes.FirmMissing, InvoiceApprovalCodes.FirmDetailFor(need)));
            }

            // ── 082c-2 (brief C11, C14): a Procedure hold, both channels (the stored submission state, never sprk_reviewdetail). After the FR-20 and
            //    firm holds (the review-detail priority: the firm first), before I-2. An Internal gap is Blocked, so the FR-20 hold answers first;
            //    this one answers for an SPA gap (Accepted) until a re-check clears it or task 114's Override releases it: a released submission
            //    (reason code Overridden AND the field-secured Override stamp, InvoiceProcedureHold.IsReleased) holds no Procedure reason
            //    (InvoiceProcedureHold.ReasonsOf), so an Internal gap passes here once overridden. ──
            if (await InvoiceProcedureHold.ReasonsAsync(_entities, invoiceId, ct).ConfigureAwait(false) is { Count: > 0 } procedureHolds)
            {
                _logger.LogWarning("Approve of invoice {InvoiceId}: the invoice is held for its Procedures ({Reasons}); nothing changed.",
                    invoiceId, string.Join(",", procedureHolds.Order(StringComparer.Ordinal)));
                return new Approvable([], new ApprovalResult(ApprovalOutcome.Held, InvoiceApprovalCodes.ProcedureHeld, InvoiceApprovalCodes.ProcedureDetailFor(procedureHolds)));
            }

            lineRows = await ReadLinesAsync(invoiceId, ct).ConfigureAwait(false);
            unapplied = await InvoiceCorrectionReevaluation.ReadUnappliedAsync(_entities, invoiceId, lineRows, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new Approvable([], Unavailable(invoiceId, "read", ex));
        }

        if (unapplied.Count > 0)
        {
            _logger.LogWarning("Approve of invoice {InvoiceId}: {Count} corrections have not been followed through; nothing changed.", invoiceId, unapplied.Count);
            return new Approvable(lineRows, new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.CorrectionsPending,
                InvoiceCorrectionReevaluation.UnappliedText(unapplied, lineRows, "approve again")));
        }

        // ── I-2: no line Pending or Flagged (a line with no recognised status counts as Pending: fail closed). ──
        var open = OpenLines(lineRows);
        if (open.Total > 0)
        {
            return new Approvable(lineRows, new ApprovalResult(ApprovalOutcome.LinesOpen, InvoiceApprovalCodes.LinesOpen,
                $"{open.Pending} lines are still being processed and {open.Flagged} are flagged; decide them before approving.", OpenLines: open));
        }

        // ── Task 165b item 1 (EB-D-200 (4)): approval refuses a line of unknown origin, on the line set read under both per-invoice locks and
        //    before any write. ──
        if (await CheckLineOriginAsync(invoiceId, lineRows, ct).ConfigureAwait(false) is { } unknownOrigin)
        {
            return new Approvable(lineRows, unknownOrigin);
        }

        // ── Task 165b-2 (EB-D-200 item 3): the stored totals equal the calculator over the same line set, before any write. ──
        var stored = InvoiceTotalsService.StoredTotalsOf(invoice, lineRows);
        return new Approvable(lineRows, CheckStoredTotals(invoiceId, stored), stored.Calculation);
    }

    /// <summary>
    /// Task 165b-2 (EB-D-200 item 3): approval decides only from server-written sources, so the invoice's stored totals must equal what
    /// <see cref="InvoiceTotalsCalculator"/> derives from its lines (<see cref="InvoiceTotalsService.StoredTotalsOf"/>). A calculation the calculator
    /// refuses is the answer approve already gave for it (<see cref="InvoiceApprovalCodes.TotalsRefused"/> with the calculator's code), now given before
    /// any write; a difference is 409 <see cref="InvoiceApprovalCodes.TotalsMismatch"/>. Either is logged with the reason code, the table and the row id
    /// only. Null when the totals match. Pure: no query, nothing written.
    /// </summary>
    private ApprovalResult? CheckStoredTotals(Guid invoiceId, InvoiceTotalsService.StoredTotals stored)
    {
        if (stored.Match)
        {
            return null;
        }

        if (stored.Calculation.Refusal is { } refusal)
        {
            _logger.LogWarning("Approval refusal {ReasonCode} on {Table} {RowId}", refusal.Code, InvoiceReviewReadService.InvoiceEntity, invoiceId);
            return new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.TotalsRefused, refusal.Code);
        }

        _logger.LogWarning("Approval refusal {ReasonCode} on {Table} {RowId}", InvoiceApprovalCodes.TotalsMismatch, InvoiceReviewReadService.InvoiceEntity, invoiceId);
        return new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.TotalsMismatch,
            "The stored totals do not match the invoice lines. Repeat the last line or adjustment decision, then approve again.");
    }

    /// <summary>
    /// Task 165b-3: before completion writes the approve record, the approval's checks run again under the same locks (approval completion
    /// decides only from server-written sources): the portion's decision time is present, not in the future and not before the invoice's
    /// <c>createdon</c> (F2), the caller is still an eligible approver, <see cref="CheckApprovableAsync"/> passes (with it the currency check,
    /// part B, the same one approve ran), no Clean line is undecided (approve accepts them in bulk before its claim, so a completion never has
    /// one), and the portion's approved amount equals the approved total <see cref="InvoiceTotalsCalculator"/> derives from the lines read now. Null when all pass. A read fault is Unavailable;
    /// any refusal is 409 <see cref="InvoiceApprovalCodes.CompletionRefused"/>, logged with the reason code, the table and the row id only.
    /// Nothing is written either way.
    /// </summary>
    private async Task<ApprovalResult?> CheckCompletionAsync(
        Entity invoice, Entity portion, (string Entity, Guid Id) core, Guid? callerContactId, CancellationToken ct)
    {
        var invoiceId = invoice.Id;

        // F2: the decision time is the portion's user-writable column; the record takes it, so it must be present and not in the future
        // (the tolerance is the lock duration, which covers clock skew between nodes). Part B (uac-r2): nor earlier than the invoice's own
        // server-written createdon (an invoice with no readable createdon is refused too).
        if (portion.GetAttributeValue<DateTime?>(PortionDecidedOn) is not { } decidedOn
            || new DateTimeOffset(DateTime.SpecifyKind(decidedOn, DateTimeKind.Utc)) > _time.GetUtcNow() + LockDuration
            || invoice.GetAttributeValue<DateTime?>(InvoiceCreatedOn) is not { } createdOn
            || DateTime.SpecifyKind(decidedOn, DateTimeKind.Utc) < DateTime.SpecifyKind(createdOn, DateTimeKind.Utc))
        {
            return CompletionRefused(invoiceId, reasonCode: InvoiceApprovalCodes.CompletionDecidedOnInvalid);
        }

        var eligibility = await EligibleApproverAsync(invoiceId, core, callerContactId, ct).ConfigureAwait(false);
        if (eligibility.Refusal is { } notEligible)
        {
            return CompletionRefused(invoiceId, notEligible);
        }

        var approvable = await CheckApprovableAsync(invoice, ct).ConfigureAwait(false);
        if (approvable.Refusal is { } refused)
        {
            return CompletionRefused(invoiceId, refused);
        }

        if (CleanCount(approvable.Lines) > 0)
        {
            return CompletionRefused(invoiceId, reasonCode: InvoiceApprovalCodes.CompletionCleanUndecided);
        }

        // Part B (uac-r2 note a): the currency is checked by CheckApprovableAsync above, the same check approve ran before its claim.
        // Task 165b-2: so are the stored totals against the lines; the calculation it ran (never refused here) gives the approved total.
        var totals = approvable.Totals!;
        return portion.GetAttributeValue<Money>(PortionAmount)?.Value == totals.ApprovedTotal
            ? null
            : CompletionRefused(invoiceId, reasonCode: InvoiceApprovalCodes.CompletionAmountMismatch);
    }

    /// <summary>A completion refusal: an Unavailable check stays Unavailable (nothing was changed; try again); anything else is 409
    /// <see cref="InvoiceApprovalCodes.CompletionRefused"/>, with one log line naming the reason code, the table and the row id.</summary>
    private ApprovalResult CompletionRefused(Guid invoiceId, ApprovalResult? check = null, string? reasonCode = null)
    {
        if (check is { Outcome: ApprovalOutcome.Unavailable })
        {
            return check;
        }

        _logger.LogWarning("Approval completion refusal {ReasonCode} on {Table} {RowId}",
            reasonCode ?? check?.Code, InvoiceReviewReadService.InvoiceEntity, invoiceId);
        return new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.CompletionRefused,
            "The approval cannot be completed because the invoice does not pass the approval checks. Nothing was changed. An administrator must review the invoice.");
    }

    /// <summary>
    /// Task 165b-3: the ids of the approve Decision Records for <paramref name="decisionId"/> on the invoice that the writer identity created
    /// (<see cref="WriterCreatedRecord"/>: <c>createdby</c> the writer, <c>createdonbehalfby</c> empty), matched on the
    /// record's key (<see cref="BillingDecisionKey.IdOf"/>). Read app-only. Whether an approval is complete is decided from these, never from
    /// the portion's columns. Throws on a read fault (the caller answers Unavailable).
    /// </summary>
    private async Task<IReadOnlyList<Guid>> WriterApproveRecordsAsync(Guid invoiceId, Guid decisionId, CancellationToken ct) =>
        (await WriterApproveRecordRowsAsync(invoiceId, decisionId, ct).ConfigureAwait(false)).Select(r => r.Id).ToList();

    /// <summary><see cref="WriterApproveRecordsAsync"/> with each record's stored approved amount (<see cref="StoredApprovedAmount"/>; null
    /// when unreadable), from the same read (095f-2a review round 2 F2).</summary>
    private async Task<IReadOnlyList<(Guid Id, decimal? ApprovedAmount)>> WriterApproveRecordRowsAsync(Guid invoiceId, Guid decisionId, CancellationToken ct)
    {
        var writer = await _recorder.WriterUserIdAsync(ct).ConfigureAwait(false);
        // Task 165b-4: the same record read the spend readers and InvoicesWithApproveRecordAsync use (InvoiceApproveRecord), here for one invoice.
        var query = InvoiceApproveRecord.RecordQuery(
            writer, new ConditionExpression(InvoiceApproveRecord.InvoiceLookup, ConditionOperator.Equal, invoiceId));

        var key = BillingDecisionKey.IdOf(InvoiceReviewReadService.InvoiceEntity, invoiceId, decisionId);
        return (await InvoiceReviewReadService.ReadPagedAsync(_entities, query, ct).ConfigureAwait(false))
            .Where(row => row.Id != Guid.Empty && InvoiceLineOrigin.ReviewIdOf(row) == key)
            .Select(row => (row.Id, StoredApprovedAmount(row)))
            .ToList();
    }

    /// <summary>
    /// 095f-2a review round 2 F2: the approved amount an approve record holds (<c>sprk_steps</c>: the taken <c>approve-invoice</c> step's
    /// <c>values.approvedAmount</c>, which the record's hash covers). Null when it cannot be read; the caller then refuses (fail closed).
    /// </summary>
    private static decimal? StoredApprovedAmount(Entity row)
    {
        try
        {
            using var steps = System.Text.Json.JsonDocument.Parse(row.GetAttributeValue<string>(InvoiceLineOrigin.RecordSteps) ?? "{}");
            if (steps.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object
                || !steps.RootElement.TryGetProperty("steps", out var list) || list.ValueKind != System.Text.Json.JsonValueKind.Array)
            {
                return null;
            }

            foreach (var step in list.EnumerateArray())
            {
                if (step.ValueKind == System.Text.Json.JsonValueKind.Object
                    && step.TryGetProperty("code", out var code) && code.ValueKind == System.Text.Json.JsonValueKind.String && code.GetString() == ApproveActionCode
                    && step.TryGetProperty("taken", out var taken) && taken.ValueKind == System.Text.Json.JsonValueKind.True
                    && step.TryGetProperty("values", out var values) && values.ValueKind == System.Text.Json.JsonValueKind.Object
                    && values.TryGetProperty("approvedAmount", out var amount) && amount.ValueKind == System.Text.Json.JsonValueKind.Number
                    && amount.TryGetDecimal(out var stored))
                {
                    return stored;
                }
            }

            return null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Task 165b-3 part B fix round (uac-r2 note a): true when approve (and completion) must refuse the invoice's currency. The text is read
    /// through <see cref="BillingCurrency.Normalise"/> (D-119: <c>$</c>, <c>US$</c> and <c>USD$</c> are USD). A missing currency is the R1 default,
    /// USD (D-115), and passes. Refused: text that does not normalise to a 3-letter code (fail closed), and an ISO code with more than 2
    /// minor-unit decimals (<see cref="MoreThanTwoDecimalCurrencies"/>).
    /// </summary>
    internal static bool CurrencyRefused(string? currency)
    {
        var code = BillingCurrency.Normalise(currency);
        if (code is null)
        {
            return false;
        }

        return code.Length != 3 || !code.All(c => c is >= 'A' and <= 'Z') || MoreThanTwoDecimalCurrencies.Contains(code);
    }

    /// <summary>
    /// Task 165b-3 part B (EB-D-208): the invoices among <paramref name="invoiceIds"/> that have an approve Decision Record the writer identity
    /// created (<see cref="WriterCreatedRecord"/>), regarding the invoice, action <c>approve-invoice</c>, whose key is the approval's own (fix
    /// round, uac-r2 F1): <see cref="InvoiceLineOrigin.ReviewIdOf"/>(record) equals <see cref="BillingDecisionKey.IdOf"/>(<c>sprk_invoice</c>,
    /// invoice, <see cref="DecisionIdFor"/>(a portion of that invoice)), the same match completion makes (<see cref="WriterApproveRecordsAsync"/>).
    /// Approval and AP export count an invoice as Approved, Sent to AP or Paid only when it is in this set. An invoice with no portion does not
    /// count (fail closed). Per chunk of <see cref="FinanceBaseValues.ParentChunkSize"/> invoices, at most TWO reads, each an <c>In</c> on the
    /// ids, paged and app-only: the portions, then the records (skipped when no invoice of the chunk has a portion). Never one query per invoice.
    /// Throws on a read fault, and a fault reading <paramref name="writerUserId"/> propagates: the caller fails its decision closed.
    /// Task 165b-4: the match lives once, in <see cref="InvoiceApproveRecord"/>, which the spend readers also use; this delegates to its
    /// invoice-id scope (no copy).
    /// </summary>
    internal static Task<IReadOnlySet<Guid>> InvoicesWithApproveRecordAsync(
        IGenericEntityService entities, IReadOnlyCollection<Guid> invoiceIds, Func<CancellationToken, Task<Guid>> writerUserId, CancellationToken ct) =>
        InvoiceApproveRecord.MatchedInvoicesAsync(entities, invoiceIds, writerUserId, ct);

    // ── F2: an earlier attempt's bulk accept ──

    /// <summary>
    /// F2: an approve whose bulk accept wrote its lines and then failed (totals, corrections or records) leaves Accepted lines with no line
    /// Decision Record. Those the CALLER decided (<c>sprk_reviewedby</c>) are completed now under the approval's bulk decision id
    /// (<see cref="AcceptCleanDecisionIdFor"/>): same values, the "Accepted in bulk" correction rows, the missing records. One decided by
    /// another person is theirs to repeat: 409 until it is recorded. A line with no reviewer is not a decision this service can complete
    /// and is left alone. Failure null when nothing is outstanding or it completed;
    /// Wrote tells whether this call wrote anything (ISS-050 fix round 1: a later refusal then never says "nothing was changed").
    /// </summary>
    private async Task<(ApprovalResult? Failure, bool Wrote)> CompleteEarlierBulkAcceptAsync(
        Guid invoiceId, Guid approvalId, Guid caller, string? callerBearerToken, string lockOwner, IReadOnlyList<Entity> lineRows, CancellationToken ct)
    {
        var accepted = lineRows
            .Where(l => l.GetAttributeValue<OptionSetValue>(InvoiceTotalsService.LineStatus)?.Value == (int)InvoiceLineStatus.Accepted
                && l.GetAttributeValue<OptionSetValue>(InvoiceTotalsService.LineCostType)?.Value is (int)InvoiceLineCostType.Fee or (int)InvoiceLineCostType.Expense
                && l.GetAttributeValue<EntityReference>(InvoiceReviewReadService.LineReviewedBy) is { } by && by.Id != Guid.Empty)
            .ToList();
        if (accepted.Count == 0)
        {
            return (null, false);
        }

        HashSet<Guid> recorded;
        try
        {
            recorded = await ReadRecordedLinesAsync(accepted.Select(l => l.Id).ToList(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (Unavailable(invoiceId, "read", ex), false);
        }

        var unrecorded = accepted.Where(l => !recorded.Contains(l.Id)).ToList();
        if (unrecorded.Count == 0)
        {
            return (null, false);
        }

        var others = unrecorded.Where(l => l.GetAttributeValue<EntityReference>(InvoiceReviewReadService.LineReviewedBy).Id != caller).Select(l => l.Id).ToList();
        if (others.Count > 0)
        {
            _logger.LogWarning("Approve of invoice {InvoiceId}: {Count} lines were decided by another person and not recorded; nothing changed.", invoiceId, others.Count);
            return (new ApprovalResult(ApprovalOutcome.Conflict, InvoiceApprovalCodes.LineDecisionIncomplete,
                "A line decision on this invoice has not finished. Its reviewer repeats it, then the invoice can be approved.", CommittedLineIds: others), false);
        }

        var lineDecisionId = AcceptCleanDecisionIdFor(approvalId);
        var ids = unrecorded.Select(l => l.Id).ToList();
        _logger.LogInformation("Approve of invoice {InvoiceId}: completing the earlier bulk accept over {Count} lines.", invoiceId, ids.Count);
        for (var offset = 0; offset < ids.Count; offset += InvoiceLineDecisionService.MaxLinesPerRequest)
        {
            var chunk = ids.Skip(offset).Take(InvoiceLineDecisionService.MaxLinesPerRequest).ToList();
            var result = await _lines.CompleteBulkAcceptHeldAsync(invoiceId, lineDecisionId, chunk, caller, callerBearerToken, lockOwner, LockDuration, ct).ConfigureAwait(false);
            if (!result.IsApplied)
            {
                return (FromLineResult(result, invoiceId, "accept-clean", lineDecisionId, approveWrote: offset > 0, earlierMayHaveSaved: true), offset > 0);
            }
        }

        return (null, ids.Count > 0);
    }

    /// <summary>The lines among <paramref name="lineIds"/> that have a line-decision record (accept, reduce or disallow; any decision id).</summary>
    private async Task<HashSet<Guid>> ReadRecordedLinesAsync(IReadOnlyList<Guid> lineIds, CancellationToken ct)
    {
        var found = new HashSet<Guid>();
        for (var offset = 0; offset < lineIds.Count; offset += InvoiceLineDecisionService.MaxLinesPerRequest)
        {
            var query = new QueryExpression(InvoiceReviewReadService.DecisionRecordEntity)
            {
                ColumnSet = new ColumnSet("sprk_regardinginvoiceline"),
                Criteria = new FilterExpression(LogicalOperator.And),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
                NoLock = true,
            };
            query.Criteria.AddCondition("sprk_regardinginvoiceline", ConditionOperator.In,
                lineIds.Skip(offset).Take(InvoiceLineDecisionService.MaxLinesPerRequest).Cast<object>().ToArray());
            query.Criteria.AddCondition("sprk_actioncode", ConditionOperator.In, LineActionCodes.Cast<object>().ToArray());
            query.AddOrder(InvoiceReviewReadService.DecisionRecordEntity + "id", OrderType.Ascending);
            foreach (var row in await InvoiceReviewReadService.ReadPagedAsync(_entities, query, ct).ConfigureAwait(false))
            {
                if (row.GetAttributeValue<EntityReference>("sprk_regardinginvoiceline") is { } line && line.Id != Guid.Empty)
                {
                    found.Add(line.Id);
                }
            }
        }

        return found;
    }

    // ── Builders ──

    private static BillingDecision BuildDecision(
        Guid decisionId, Entity invoice, Guid approvalId, Guid caller, decimal approvedAmount, string? note, DateTimeOffset decidedOn,
        InvoiceSubmissionAfterSteps.ResolvedSignalSet signals)
    {
        // Ids and amounts only (ADR-015). K3: the approved amount is in Values, so the record's hash covers what was approved (074 K-5: the
        // same key and a normalised decimal on every attempt). No policy version is named (K-2).
        var facts = new Dictionary<string, object?>
        {
            ["invoiceId"] = invoice.Id,
            ["approvalId"] = approvalId,
            ["approvedAmount"] = approvedAmount,
            ["billedAmount"] = invoice.GetAttributeValue<Money>(InvoiceTotalsService.InvoiceBilledTotal)?.Value,
        };
        if (signals.SetReadAtUtc != DateTime.MinValue)
        {
            // D-122: what the close needs beside the ids (the record's ResolvedSignalIds): when the set was read and each policy code.
            facts[DecisionRecordWriter.BillingResolvedSetFact] = InvoiceLineDecisionService.SetFact(signals);
        }

        // 095f-2a (design 1.2, 5.3): the catalog's optional "note", only when one is given; never a null-valued key, so an approve without a
        // note hashes exactly as before.
        var values = new Dictionary<string, object?> { ["approvedAmount"] = approvedAmount };
        if (note is not null)
        {
            values["note"] = note;
        }

        return new BillingDecision(
            decisionId,
            ApproveActionCode,
            invoice.Id,
            BillingDecider.Human(caller, ApproverRole),
            facts,
            "Approved",
            Values: values,
            ResolvedSignalIds: signals.Signals.Count > 0 ? signals.Signals.Select(s => s.Id).ToList() : null,
            Written: [new DecisionRecordRef(InvoiceReviewReadService.InvoiceEntity, invoice.Id), new DecisionRecordRef(EligibleApproverResolver.ApprovalEntity, approvalId)],
            DecidedOn: decidedOn);
    }

    private static Dictionary<string, object> ClaimFields(Guid contactId, DateTimeOffset decidedOn, decimal approvedAmount) => new()
    {
        [PortionDecidedBy] = new EntityReference(EligibleApproverResolver.ContactEntity, contactId),
        [PortionDecidedOn] = decidedOn.UtcDateTime,
        [PortionAmount] = new Money(approvedAmount),
    };

    private static DateTimeOffset Seconds(DateTimeOffset now) => new(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero);

    private static InvoiceApprovalStateDto State(
        Entity invoice, Entity? portion, IReadOnlyList<Entity> lines, bool held, bool correctionsPending, EligibleApproverSet? set, bool eligibilityUnavailable,
        bool callerEligible, bool canDecide, DateTime? resolvedOn, bool firmNeeded, bool approveRecorded, bool blockedSubmissionHeld)
    {
        var portionStatus = portion is null ? null : StatusOf(portion);

        // Task 165b-3 fix round (F1): the portion's status is a user-writable column, so the state never reports Approved from it alone.
        // Approved needs the invoice itself to be Approved or past it AND (part B, EB-D-208) the writer-created approve record; otherwise the
        // portion's claim is shown as Unknown (and no decided facts).
        if (portionStatus == PortionApproved && !(IsCountedStatus(InvoiceStatus(invoice)) && approveRecorded))
        {
            portionStatus = null;
        }

        var status = portion is null ? "None" : portionStatus switch
        {
            PortionPending => "Pending",
            PortionApproved => "Approved",
            PortionRejected => "Rejected",
            PortionReturned => "Returned",
            _ => "Unknown",
        };
        var open = OpenLines(lines);
        var decided = portionStatus is PortionApproved or PortionRejected or PortionReturned;
        return new InvoiceApprovalStateDto(
            invoice.Id,
            portion?.Id,
            status,
            set?.Approvers.Select(a => a.Name ?? string.Empty).Where(n => n.Length > 0).ToList() ?? [],
            NoEligibleApprover: set is not null && set.NoEligibleApprover,
            EligibilityUnavailable: eligibilityUnavailable,
            CallerEligible: callerEligible,
            CanApprove: callerEligible && canDecide && portionStatus == PortionPending
                && InvoiceStatus(invoice) == InvoiceStatusCodes.InReview && !held && !firmNeeded && !correctionsPending && open.Total == 0,
            OpenLines: open,
            UndecidedCleanLines: CleanCount(lines),
            Held: held,
            ApprovedAmount: decided ? portion!.GetAttributeValue<Money>(PortionAmount)?.Value : null,
            DecidedBy: decided ? portion!.GetAttributeValue<EntityReference>(PortionDecidedBy)?.Name : null,
            DecidedOn: decided ? portion!.GetAttributeValue<DateTime?>(PortionDecidedOn) : null,
            DecisionRecordId: portion?.GetAttributeValue<EntityReference>(PortionRecord)?.Id,
            EligibleResolvedOn: resolvedOn,
            FirmNeeded: firmNeeded,
            BlockedSubmissionHeld: blockedSubmissionHeld);
    }

    private static ApprovalOpenLinesDto OpenLines(IEnumerable<Entity> lines)
    {
        int pending = 0, flagged = 0;
        foreach (var line in lines)
        {
            var status = line.GetAttributeValue<OptionSetValue>(InvoiceTotalsService.LineStatus)?.Value;
            if (status == (int)InvoiceLineStatus.Flagged)
            {
                flagged++;
            }
            else if (status is null || status == (int)InvoiceLineStatus.Pending || !Enum.IsDefined(typeof(InvoiceLineStatus), status.Value))
            {
                pending++;
            }
        }

        return new ApprovalOpenLinesDto(pending, flagged);
    }

    private static int CleanCount(IEnumerable<Entity> lines) => lines.Count(l =>
        l.GetAttributeValue<OptionSetValue>(InvoiceTotalsService.LineStatus)?.Value == (int)InvoiceLineStatus.Clean
        && l.GetAttributeValue<OptionSetValue>(InvoiceTotalsService.LineCostType)?.Value is (int)InvoiceLineCostType.Fee or (int)InvoiceLineCostType.Expense);

    /// <summary>The portion's status; null when it has none (K4: never read as Pending).</summary>
    private static int? StatusOf(Entity portion) => portion.GetAttributeValue<OptionSetValue>(EligibleApproverResolver.ApprovalStatus)?.Value;

    private static int? InvoiceStatus(Entity invoice) => invoice.GetAttributeValue<OptionSetValue>("statuscode")?.Value;

    /// <summary>Approved, Sent to AP or Paid: the statuses that count an invoice as approved (EB-D-208 needs the approve record for each).</summary>
    private static bool IsCountedStatus(int? status) => status is InvoiceStatusCodes.Approved or InvoiceStatusCodes.SentToAp or InvoiceStatusCodes.Paid;

    // ── Results ──

    /// <param name="approveWrote">ISS-050 fix round 2: this approve already wrote (the bulk accept or the Unreviewed rows), so the text is
    /// <see cref="ApproveNotFinishedText"/>, never "nothing was changed". The outcome and code are the same either way.</param>
    private ApprovalResult Unavailable(Guid invoiceId, string step, Exception ex, bool approveWrote = false)
    {
        _logger.LogWarning("Approve of invoice {InvoiceId}: the {Step} step failed ({ExceptionType}); nothing was changed by this step.", invoiceId, step, ex.GetType().Name);
        return new ApprovalResult(ApprovalOutcome.Unavailable, InvoiceApprovalCodes.Unavailable,
            approveWrote ? ApproveNotFinishedText : "The approval could not be completed; nothing was changed. Try again.", FailedStep: step);
    }

    private ApprovalResult Incomplete(Guid invoiceId, Guid decisionId, string step, string detail)
    {
        _logger.LogError("Approve of invoice {InvoiceId}: the {Step} step failed after the status moved ({Detail}); the approver repeats the approve to finish it.",
            invoiceId, step, detail);
        return new ApprovalResult(ApprovalOutcome.Incomplete, InvoiceApprovalCodes.Incomplete,
            "The invoice was approved but a later step did not finish. Approve again to complete it.", DecisionId: decisionId, FailedStep: step);
    }

    /// <summary>ISS-050 fix round 1: the text of a refusal after this approve already wrote (the line service's "nothing was changed" is then false).</summary>
    internal const string ApproveNotFinishedText = "The approval did not finish; part of it was saved. Approve again to complete it.";

    /// <summary>A refusal of the bulk accept or the Unreviewed rows: nothing was approved.</summary>
    /// <param name="approveWrote">ISS-050 fix round 1: this approve already wrote (an earlier chunk, the completion of an earlier bulk accept, or
    /// the bulk accept itself). Every answer but Incomplete (whose text already says the lines were updated) and not-found then gets
    /// <see cref="ApproveNotFinishedText"/>, never the line service's "nothing was changed".</param>
    /// <param name="earlierMayHaveSaved">#5004: an earlier approve may have saved a part, which the line service cannot see.</param>
    private static ApprovalResult FromLineResult(
        LineDecisionResult result, Guid invoiceId, string step, Guid? lineDecisionId, bool approveWrote = false, bool earlierMayHaveSaved = false)
    {
        // #5004: the line service's own rights check got no answer and this approve has written nothing: the approve's own answer for that.
        if (result.Code == LineDecisionCodes.CheckUnavailable && !approveWrote)
        {
            return new ApprovalResult(ApprovalOutcome.Unavailable, InvoiceApprovalCodes.CheckUnavailable,
                earlierMayHaveSaved ? HumanDecisionSignalClose.CheckUnavailableEarlierAttemptText : result.Detail);
        }

        var mapped = MapLineResult(result, step, lineDecisionId);
        return approveWrote && mapped.Outcome is not (ApprovalOutcome.Incomplete or ApprovalOutcome.InvoiceNotFound) ? mapped with { Detail = ApproveNotFinishedText } : mapped;
    }

    private static ApprovalResult MapLineResult(LineDecisionResult result, string step, Guid? lineDecisionId) => result.Status switch
    {
        LineDecisionStatus.Forbidden => new(ApprovalOutcome.Forbidden, result.Code, result.Detail, FailedStep: step),
        LineDecisionStatus.Busy or LineDecisionStatus.Changed or LineDecisionStatus.TotalsRefused or LineDecisionStatus.NotInReview
            or LineDecisionStatus.LineNotDecidable or LineDecisionStatus.FirmRequired => new(ApprovalOutcome.Conflict, result.Code, result.Detail, FailedStep: step),
        // The approver's decision id is derived, not chosen, so the line route's "use a new decision id" does not apply: a neutral text, same code.
        LineDecisionStatus.IdReused => new(ApprovalOutcome.Conflict, result.Code, "This decision was already recorded with other content; nothing was changed. Reload the invoice.", FailedStep: step),
        LineDecisionStatus.InvoiceNotFound or LineDecisionStatus.LineNotFound => new(ApprovalOutcome.InvoiceNotFound, result.Code),
        LineDecisionStatus.OwnerUnresolved or LineDecisionStatus.InvalidRequest => new(ApprovalOutcome.Failed, result.Code, result.Detail, FailedStep: step),
        // The lines were written and a later line step failed: the caller's next approve completes the bulk accept (F2) before anything
        // else. The invoice is still In Review.
        LineDecisionStatus.Incomplete => new(ApprovalOutcome.Incomplete, result.Code, result.Detail, FailedStep: step,
            CommittedLineIds: result.CommittedLineIds, LineDecisionId: lineDecisionId),
        _ => new(ApprovalOutcome.Unavailable, InvoiceApprovalCodes.Unavailable, result.Detail, FailedStep: step),
    };

    // ── Locks ──

    private async Task<ApprovalResult?> AcquireAsync(string key, string owner, Guid invoiceId, CancellationToken ct)
    {
        bool acquired;
        try
        {
            acquired = await _locks.TryAcquireProcessingLockAsync(key, owner, LockDuration, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Fail closed: without the lock the one-at-a-time guarantee is gone. No FailedStep (#4300): the page reads a 503 that names a step
            // as "saved in part", and here nothing was written.
            return Unavailable(invoiceId, "lock", ex) with { FailedStep = null };
        }

        return acquired
            ? null
            : new ApprovalResult(ApprovalOutcome.Busy, InvoiceApprovalCodes.Busy, "Another decision on this invoice is in progress. Try again.");
    }

    private async Task ReleaseAsync(string key, string owner, Guid invoiceId)
    {
        try
        {
            await _locks.ReleaseProcessingLockAsync(key, owner, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Approve of invoice {InvoiceId}: a processing lock could not be released ({ExceptionType}); it expires.", invoiceId, ex.GetType().Name);
        }
    }

    // ── Reads ──

    private async Task<Entity?> ReadInvoiceAsync(Guid invoiceId, CancellationToken ct)
    {
        var query = new QueryExpression(InvoiceReviewReadService.InvoiceEntity)
        {
            ColumnSet = new ColumnSet(InvoiceColumns),
            Criteria = new FilterExpression(LogicalOperator.And),
            TopCount = 1,
        };
        query.Criteria.AddCondition($"{InvoiceReviewReadService.InvoiceEntity}id", ConditionOperator.Equal, invoiceId);
        return (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }

    private Task<List<Entity>> ReadLinesAsync(Guid invoiceId, CancellationToken ct) =>
        InvoiceReviewReadService.ReadPagedAsync(_entities, InvoiceReviewReadService.LineQuery(invoiceId), ct);

    /// <summary>FR-20: held while a blocked submission is undecided, decided only from server-written sources (task 165a,
    /// <see cref="InvoiceBlockedHold"/>). A hold logs its reason code with the table and row id only.</summary>
    private async Task<InvoiceBlockedHold.Verdict> HoldAsync(Guid invoiceId, CancellationToken ct)
    {
        var verdict = await InvoiceBlockedHold.CheckAsync(_entities, invoiceId, ct).ConfigureAwait(false);
        if (verdict.Held)
        {
            _logger.LogInformation("Invoice hold {ReasonCode} on {Table} {RowId}", verdict.ReasonCode, verdict.Table, verdict.RowId);
        }

        return verdict;
    }
}
