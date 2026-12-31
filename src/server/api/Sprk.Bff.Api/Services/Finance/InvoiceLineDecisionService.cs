using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Resolution;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Services.Signals.Billing;

namespace Sprk.Bff.Api.Services.Finance;

/// <summary>What a reviewer does with a line (FR-31).</summary>
public enum LineDecisionAction
{
    /// <summary>Approved amount = billed amount.</summary>
    Accept,

    /// <summary>Approved amount below the billed amount (above it for a credit), reason required.</summary>
    Reduce,

    /// <summary>Approved amount 0, reason required.</summary>
    Disallow,
}

/// <summary>One line of a decision request. <see cref="ApprovedAmount"/> is for a Reduce only.</summary>
public sealed record LineDecisionLine(Guid LineId, decimal? ApprovedAmount = null);

/// <summary>
/// A line decision request. The decider is the authenticated caller's <c>systemuserid</c>, resolved by the endpoint from the caller's own
/// token and never read from the body (074 obligation 2).
/// </summary>
/// <param name="DecisionId">The client's decision id: a retry of the same request carries the same id and records nothing twice (FR-30).</param>
/// <param name="Bulk">The request came through the multi-line or Accept all Clean route: each Accepted line then writes the "Accepted in bulk"
/// correction rows (D-64). The single-line route writes none.</param>
/// <param name="CallerBearerToken">The caller's own token, from the request: the rights to close the lines' Signals (AppendTo on the core
/// record, Write on each line) are asked of Dataverse AS THE CALLER with it. Null answers every rights question "no".</param>
/// <param name="Note">Task 095f-2d1 (EB-D-236): the optional note of an individual decision (single-line and multi-line routes only). One note goes on
/// every line's own Decision Record, as <c>Values["note"]</c>, only when non-blank; it is checked by <see cref="InvoiceCorrectionNote.Check"/>
/// beside the reason (<see cref="ShapeError"/>). Never written to an invoice column, and always null for Accept all Clean and the approval's bulk accept.</param>
public sealed record LineDecisionCommand(
    Guid InvoiceId,
    Guid DecisionId,
    LineDecisionAction Action,
    string? Reason,
    IReadOnlyList<LineDecisionLine> Lines,
    Guid DeciderSystemUserId,
    bool Bulk,
    string? CallerBearerToken = null,
    string? Note = null);

/// <summary>Outcome class of a decision attempt. The endpoint maps each to one HTTP status and one stable code.</summary>
public enum LineDecisionStatus
{
    Applied,
    InvalidRequest,
    InvoiceNotFound,
    LineNotFound,
    NotInReview,
    LineNotDecidable,
    TotalsRefused,
    Busy,
    Changed,
    OwnerUnresolved,

    /// <summary>The decision was refused or could not be carried out and NOTHING was changed (a read or the lock failed, or the first write failed).</summary>
    Unavailable,

    /// <summary>The lines were changed but a later step failed; <see cref="LineDecisionResult.CommittedLineIds"/> names them. Retrying the same decision id
    /// through the multi-line route completes it (every step is idempotent).</summary>
    Incomplete,

    /// <summary>The decision closes Signals and the caller lacks AppendTo on the core record or Write on a decided line (FR-51, the commit
    /// route's rule); NOTHING was changed.</summary>
    Forbidden,

    /// <summary>Task 095d-0 (EB-D-185): the invoice has no firm, is held for one, or its post-Set-firm re-run is pending (<see cref="InvoiceFirmGate"/>);
    /// 409, NOTHING was changed.</summary>
    FirmRequired,

    /// <summary>ISS-029: the decision id already has a line's Decision Record holding another decision (another action, reason, amount, note
    /// or decider, as the writer compares them); 409, NOTHING was changed. A new decision needs a new decision id.</summary>
    IdReused,
}

/// <summary>Stable ProblemDetails codes (ADR-019). Callers branch on these, never on a message.</summary>
public static class LineDecisionCodes
{
    public const string InvalidRequest = "ebilling.request.invalid";
    public const string ReasonRequired = "ebilling.line.reason_required";
    public const string ReasonTooLong = "ebilling.line.reason_too_long";
    public const string AmountRequired = "ebilling.line.amount_required";
    public const string AmountOutOfRange = "ebilling.line.amount_out_of_range";
    public const string AmountNotAllowed = "ebilling.line.amount_not_allowed";
    public const string TooManyLines = "ebilling.request.too_many_lines";
    public const string DecisionInvalid = "ebilling.decision.invalid";
    public const string NotInReview = "ebilling.invoice.not_in_review";
    public const string LinePending = "ebilling.line.pending";
    public const string LineNotDecidable = "ebilling.line.not_decidable";
    public const string TotalsRefused = "ebilling.invoice.totals_refused";
    public const string Busy = "ebilling.invoice.busy";
    public const string LineChanged = "ebilling.line.changed";
    public const string OwnerUnresolved = "ebilling.decision.owner_unresolved";
    public const string Unavailable = "ebilling.decision.unavailable";

    /// <summary>503 (#5004, #5028): who the caller is, or the caller's rights to close the lines' Signals, could not be asked; this attempt wrote nothing. The Invoice Review
    /// page reads it as an ordinary refusal: its form stays open, and it is never "saved in part".</summary>
    public const string CheckUnavailable = "ebilling.decision.check_unavailable";
    public const string Incomplete = "ebilling.decision.incomplete";

    /// <summary>409 (ISS-029): the decision id is already recorded on a chosen line with another decision; nothing was changed.</summary>
    public const string IdReused = "ebilling.decision.id_reused";
    public const string DeciderUnresolved = "ebilling.decider.unresolved";
    public const string NotAuthorized = "ebilling.decision.not_authorized";

    /// <summary>101 fix round, part 3 (F-2): a correction of the line (for Accept all Clean, of the invoice) was saved but its follow-through has not
    /// finished; 409, nothing was changed. The detail names each correction by field and line and says to repeat it.</summary>
    public const string CorrectionsPending = "ebilling.line.corrections_pending";

    /// <summary>409 (task 095d-0, EB-D-185): no line is decided while the invoice has no firm, is held for one, or its post-Set-firm re-run is pending.</summary>
    public const string FirmMissing = "ebilling.line_decision.firm_missing";

    /// <summary>The sentence a reviewer reads with <see cref="FirmMissing"/> when the invoice names no firm.</summary>
    public const string FirmMissingDetail = "This invoice has no firm. A reviewer must add the firm before its lines can be decided.";

    /// <summary>The sentence with <see cref="FirmMissing"/> when the invoice is held for its firm (a firm set outside the pipeline does not count).</summary>
    public const string FirmHeldDetail = "This invoice is waiting for its firm to be assigned. Its lines can be decided once the firm is assigned.";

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

/// <summary>A decided line as the caller needs it to update the screen without a second read.</summary>
public sealed record DecidedLineDto(
    Guid LineId, string Status, decimal ApprovedAmount, string? Reason, DateTimeOffset ReviewedOn, bool AlreadyRecorded);

public sealed record LineDecisionResult(
    LineDecisionStatus Status,
    string Code,
    string? Detail = null,
    IReadOnlyList<DecidedLineDto>? Lines = null,
    ReviewTotalsDto? Totals = null,
    IReadOnlyList<Guid>? CommittedLineIds = null,
    string? FailedStep = null)
{
    public bool IsApplied => Status == LineDecisionStatus.Applied;
}

/// <summary>
/// The Finance-side owner of an invoice-line decision (ebilling-r1 task 100; FR-31, FR-07, FR-30, D-64, D-75, D-77, D-128, D-129): validates it,
/// writes the line, has 016 recompute the totals, writes the bulk correction rows and records the Decision Record(s) through 074.
/// </summary>
/// <remarks>
/// <para><b>Serialisation (074 K-4, obligation 1), two layers.</b> (1) A per-invoice processing lock (<see cref="IIdempotencyService"/>, key
/// <c>ebilling-line-decision:{invoice}</c>): one decision at a time per invoice, so two concurrent calls with the same decision id cannot both reach
/// the recorder; the loser gets 409 <c>ebilling.invoice.busy</c> and retries. (2) Every line write is conditional on the row version read in the same
/// request (<see cref="IGenericEntityService.BulkUpdateIfRowVersionsMatchAsync"/>, all-or-nothing), so a lock that expired mid-request, or a writer
/// that does not take the lock, makes the write fail (409 <c>ebilling.line.changed</c>) before anything is recorded. The Decision Record is written only
/// AFTER the line write succeeded, so a refused or conflicting decision leaves no record.</para>
/// <para><b>Lock renewal (ISS-050).</b> The lock lasts <see cref="LockDuration"/> (2 minutes) and a call can cover up to
/// <see cref="MaxLinesPerRequest"/> lines, one Decision Record each, so the call renews it
/// (<see cref="IIdempotencyService.RenewProcessingLockAsync"/>, owner-checked) at checkpoints: after each read or check before the first write
/// (the line read, the unapplied corrections, the Signal sets, the close rights, the firm gate), before each owner question for the correction
/// rows, and before every write (the line write, the totals, each correction chunk, each line's Decision Record and each line's Signal close). A
/// checkpoint renews only once <see cref="LockRenewInterval"/> has passed since the lock was taken or last renewed, so a short call makes no
/// renewal. The lock can lapse only when two consecutive checkpoints are more than <see cref="LockDuration"/> minus <see cref="LockRenewInterval"/>
/// apart (90 seconds on this route), that is when one read, one owner question or one write takes that long. A renewal that answers false or
/// throws means the lock is LOST: the call writes nothing more and answers 503 <c>ebilling.decision.incomplete</c> naming the step it stopped
/// before (503 <c>ebilling.decision.unavailable</c> when nothing was written yet), never 409 and never unlocked; the repeat of the same decision
/// completes it under a new lock. The approval's held paths (<see cref="AcceptCleanHeldAsync"/>, <see cref="CompleteBulkAcceptHeldAsync"/>,
/// <see cref="WriteUnreviewedAsync"/>) renew the approval's own lock the same way, at the approval's lock duration, and renew at their first
/// checkpoint (the caller's time under it is not known here): the approval's own reads before the call must fit in its lock.</para>
/// <para><b>Order and recovery.</b> Validate everything (all lines, the amount rules, the dry-run totals, the recorder's no-I/O preflight, the owner of
/// the correction rows) before the first write, then: lines (one conditional transaction) -> totals (016) -> correction rows (deterministic-id upserts) ->
/// Decision Records (one per line, idempotent by decision id). A failure after the lines were written answers 503 <c>ebilling.decision.incomplete</c>
/// with the committed line ids; the caller repeats the decision with the same decision id through the multi-line route
/// (<c>POST .../lines/decisions</c> with those line ids), which re-applies the same values, recomputes, upserts the same correction rows and records
/// only what is missing. Accept all Clean cannot be repeated by itself after its lines left Clean, which is why the committed ids are returned.
/// A repeat must be the SAME decision: when a chosen line already has a record under the decision id, the writer's own comparison
/// (<see cref="BillingDecisionRecorder.PreflightRepeat"/>, over the record the stored-set read already found) runs before the first write, and another
/// action, reason, amount, note or decider is 409 <c>ebilling.decision.id_reused</c> with nothing written (ISS-029), never a 503 no repeat could
/// complete.</para>
/// <para><b>Identity.</b> The decider is the caller's <c>systemuserid</c> from the authenticated principal. The linked contact is looked up by the
/// recorder. Lines are written by the application (D-90: the caller's role cannot write <c>sprk_billingevent</c>); the endpoint filter has already
/// proven Write on the invoice as the caller (D-77).</para>
/// <para><b>Signals (D-122, the human-decision close agreed with ontology-r1).</b> Each line's decision resolves every Open or Acknowledged
/// Signal whose subject is that line, of every policy. The set is read BEFORE the record and stored WITH it (<c>ResolvedSignalIds</c>, and the
/// read time and policy codes in the facts); a retry finds the recorded set (<see cref="BillingDecisionRecorder.FindStoredResolvedSetAsync"/>)
/// and closes exactly it, never a fresh read. When a decision closes any Signal, the caller must hold AppendTo on the core record and Write
/// for each decided line that has one, asked ON THE PARENT INVOICE (ontology-r1 2026-10-20: line subject → Write on the parent invoice,
/// D-90), as the caller (<see cref="HumanDecisionSignalClose.AuthorizeAsync"/>, the commit route's rule with that one mapping);
/// otherwise 403 and nothing is written. After each line's record, its Signals are closed as Acted by the app-identity writer naming the
/// decider. A close that fails (a timeout, or a Signal that kept changing) warns and the rest are still attempted, but the decision then
/// answers 503 <c>ebilling.decision.incomplete</c> with <c>failedStep</c> "signals" instead of Applied (2026-10-29, ontology-r1 review of
/// #1911, F2): nothing else closes that Signal later. The repeat of the same decision completes the remaining closes over the stored set
/// and writes no second record.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="InvoiceTotalsService"/> (totals only),
/// <see cref="BillingDecisionRecorder"/> (the record only), <see cref="InvoiceSubmissionPersister"/> (creates lines); nothing changes a line's decision.
/// Extension: those owners stay single-purpose (ADR-002 one owner per invariant); this service orchestrates them in the one order that keeps I-1 and
/// the ledger consistent. Cost of doing nothing: no line can be decided, so no invoice can be approved (FR-31, FR-35).</para>
/// </remarks>
public sealed class InvoiceLineDecisionService
{
    public const int MaxLinesPerRequest = 1000;
    public const int ReasonMaxLength = 2000;
    public const string DeciderRole = "invoice-reviewer";

    internal const string LockKeyPrefix = "ebilling-line-decision:";

    /// <summary>The <see cref="LineDecisionResult.FailedStep"/> of a decision whose Decision Records were written but whose Signal close did
    /// not finish for every Signal; the repeat of the same decision completes it.</summary>
    internal const string SignalsStep = "signals";
    internal const string CorrectionEntity = "sprk_invoicecorrection";
    internal const string SystemUserEntity = "systemuser";
    internal const string AcceptedInBulkLabel = "Accepted in bulk";

    private const int OutcomeAcceptedInBulk = 100000002;
    private const int OutcomeUnreviewed = 100000003;
    private const int CorrectionChunk = 400;
    private static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(2);

    /// <summary>
    /// ISS-050: how long a call runs on its lock before the next checkpoint renews it (a quarter of <see cref="LockDuration"/>). A checkpoint that
    /// does not renew is less than this past the last renewal, so the lock lapses only when the next checkpoint is more than the lock's duration
    /// minus this later (90 seconds at <see cref="LockDuration"/>): one pre-write read or check, one owner question, one conditional line
    /// transaction, one totals recalculation (with the best-effort index enqueue after it), one correction chunk, or one line's record or close
    /// taking that long.
    /// </summary>
    internal static readonly TimeSpan LockRenewInterval = TimeSpan.FromSeconds(30);

    private static readonly string[] InvoiceColumns =
    [
        "statuscode", InvoiceTotalsService.InvoiceBilledTotal, InvoiceSubmissionPersister.InvoiceVendorOrg, // 095d-0: the firm gate reads the firm column
        "sprk_matter", "sprk_project", "sprk_regardingworkassignment",
        CoreAncestorResolver.RegardingRecordTypeColumn, CoreAncestorResolver.RegardingRecordIdColumn,
        "sprk_regardingrecordname", "sprk_regardingrecordurl", "sprk_regardingrecordnumber",
    ];

    /// <summary>The extracted line fields a bulk accept records, with the line column holding the value as read (the AI value).</summary>
    internal static readonly IReadOnlyDictionary<string, string> AiFieldColumns = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ResolutionFieldNames.Date] = InvoiceSubmissionPersister.LineEventDate,
        [ResolutionFieldNames.TimekeeperAsBilled] = InvoiceSubmissionPersister.LineTimekeeper,
        [ResolutionFieldNames.Hours] = InvoiceSubmissionPersister.LineQuantity,
        [ResolutionFieldNames.Quantity] = InvoiceSubmissionPersister.LineQuantity,
        [ResolutionFieldNames.Rate] = InvoiceSubmissionPersister.LineRate,
        [ResolutionFieldNames.UnitCost] = InvoiceSubmissionPersister.LineRate,
        [ResolutionFieldNames.Amount] = InvoiceTotalsService.LineAmount,
        [BillingFieldNames.Narrative] = InvoiceSubmissionPersister.LineDescription,
        [BillingFieldNames.BilledTaskCode] = InvoiceSubmissionPersister.LineTaskCodeAsBilled,
        [BillingFieldNames.BilledActivityCode] = InvoiceSubmissionPersister.LineActivityCodeAsBilled,
        [BillingFieldNames.BilledExpenseCode] = InvoiceSubmissionPersister.LineExpenseCodeAsBilled,
    };

    private readonly IGenericEntityService _entities;
    private readonly IInvoiceTotalsService _totals;
    private readonly BillingDecisionRecorder _recorder;
    private readonly IIdempotencyService _locks;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly CallerRecordAccessProbe _probe;
    private readonly HumanDecisionSignalClose.CloseActed _closeActed;
    private readonly ILogger<InvoiceLineDecisionService> _logger;
    private readonly TimeProvider _time;
    private readonly JobSubmissionService? _jobs;

    public InvoiceLineDecisionService(
        IGenericEntityService entities,
        IInvoiceTotalsService totals,
        BillingDecisionRecorder recorder,
        IIdempotencyService locks,
        IRecordOwnershipResolver ownership,
        SignalWriter signals,
        CallerRecordAccessProbe probe,
        ILogger<InvoiceLineDecisionService> logger,
        JobSubmissionService? jobs = null)
        : this(
            entities, totals, recorder, locks, ownership, probe,
            (signals ?? throw new ArgumentNullException(nameof(signals))).CloseActedByDecisionAsync,
            logger,
            time: null,
            jobs)
    {
    }

    /// <summary>The seam the unit tests use: the ontology-owned writer is concrete, so its close is passed as its call (049's pattern).</summary>
    internal InvoiceLineDecisionService(
        IGenericEntityService entities,
        IInvoiceTotalsService totals,
        BillingDecisionRecorder recorder,
        IIdempotencyService locks,
        IRecordOwnershipResolver ownership,
        CallerRecordAccessProbe probe,
        HumanDecisionSignalClose.CloseActed closeActed,
        ILogger<InvoiceLineDecisionService> logger,
        TimeProvider? time = null,
        JobSubmissionService? jobs = null)
    {
        _jobs = jobs; // Task 152: null in a test seam; the DI path always supplies it (JobSubmissionService is a singleton).
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _totals = totals ?? throw new ArgumentNullException(nameof(totals));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _locks = locks ?? throw new ArgumentNullException(nameof(locks));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _closeActed = closeActed ?? throw new ArgumentNullException(nameof(closeActed));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Accept all Clean: accepts every Clean Fee and Expense line of the invoice at its billed amount, as one bulk decision (D-64).</summary>
    public Task<LineDecisionResult> AcceptCleanAsync(
        Guid invoiceId, Guid decisionId, Guid deciderSystemUserId, CancellationToken ct, string? callerBearerToken = null) =>
        RunAsync(
            new LineDecisionCommand(invoiceId, decisionId, LineDecisionAction.Accept, null, [], deciderSystemUserId, Bulk: true, callerBearerToken),
            acceptClean: true,
            ct);

    /// <summary>One decision on one or more lines of the invoice (the single-line route has Bulk false).</summary>
    public Task<LineDecisionResult> DecideAsync(LineDecisionCommand command, CancellationToken ct) =>
        RunAsync(command ?? throw new ArgumentNullException(nameof(command)), acceptClean: false, ct);

    private async Task<LineDecisionResult> RunAsync(LineDecisionCommand command, bool acceptClean, CancellationToken ct)
    {
        if (ShapeError(command, acceptClean) is { } invalid)
        {
            return invalid;
        }

        var key = LockKeyFor(command.InvoiceId);
        var owner = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var takenAt = _time.GetUtcNow(); // read before the acquire: the lock lasts at least LockDuration from here
        bool acquired;
        try
        {
            acquired = await _locks.TryAcquireProcessingLockAsync(key, owner, LockDuration, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Fail closed: without the lock the one-at-a-time guarantee is gone.
            _logger.LogWarning("Line decision on invoice {InvoiceId}: the processing lock could not be taken ({ExceptionType}); nothing changed.",
                command.InvoiceId, ex.GetType().Name);
            return new LineDecisionResult(LineDecisionStatus.Unavailable, LineDecisionCodes.Unavailable, "The decision could not be started; nothing was changed. Try again.");
        }

        if (!acquired)
        {
            return new LineDecisionResult(LineDecisionStatus.Busy, LineDecisionCodes.Busy, "Another decision on this invoice is in progress. Try again.");
        }

        try
        {
            return await ApplyAsync(command, acceptClean, checkCorrections: true, new LockLease(key, owner, LockDuration, takenAt), ct).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await _locks.ReleaseProcessingLockAsync(key, owner, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The lock expires by itself (LockDuration); a failed release must not hide the decision's own outcome.
                _logger.LogWarning("Line decision on invoice {InvoiceId}: the processing lock could not be released ({ExceptionType}); it expires.",
                    command.InvoiceId, ex.GetType().Name);
            }
        }
    }

    /// <summary>The per-invoice line-decision lock (K-4). Task 103's approve holds it while it accepts the Clean lines.</summary>
    internal static string LockKeyFor(Guid invoiceId) => LockKeyPrefix + invoiceId.ToString("N", CultureInfo.InvariantCulture);

    /// <summary>
    /// Task 103 (D-72, F-2): Accept all Clean as a bulk decision, run by the approval, which already HOLDS <see cref="LockKeyFor"/>. Same rules,
    /// order and recovery as <see cref="AcceptCleanAsync"/>; only the lock is the caller's.
    /// </summary>
    /// <param name="lockOwner">ISS-050: the owner id under which the caller holds <see cref="LockKeyFor"/>; the call renews that lock (owner-checked)
    /// for <paramref name="lockDuration"/>, the caller's own lock duration, and stops before its next write when the lock is lost.</param>
    internal Task<LineDecisionResult> AcceptCleanHeldAsync(
        Guid invoiceId, Guid decisionId, Guid deciderSystemUserId, string? callerBearerToken, string lockOwner, TimeSpan lockDuration, CancellationToken ct)
    {
        var command = new LineDecisionCommand(invoiceId, decisionId, LineDecisionAction.Accept, null, [], deciderSystemUserId, Bulk: true, callerBearerToken);
        return ShapeError(command, acceptClean: true) is { } invalid
            ? Task.FromResult(invalid)
            : ApplyAsync(command, acceptClean: true, checkCorrections: false, LockLease.Held(LockKeyFor(invoiceId), lockOwner, lockDuration), ct);
    }

    /// <summary>
    /// Task 103 (F2): completes the approval's bulk accept over lines it already wrote (they left Clean, so <see cref="AcceptCleanHeldAsync"/>
    /// no longer chooses them). The documented repeat of an Incomplete bulk decision: the same decision id over those lines, Bulk, Accept, so
    /// the same values, the same correction row ids ("Accepted in bulk") and only the missing records. The caller holds <see cref="LockKeyFor"/>.
    /// </summary>
    /// <param name="lockOwner">ISS-050: as on <see cref="AcceptCleanHeldAsync"/>.</param>
    internal Task<LineDecisionResult> CompleteBulkAcceptHeldAsync(
        Guid invoiceId, Guid decisionId, IReadOnlyList<Guid> lineIds, Guid deciderSystemUserId, string? callerBearerToken, string lockOwner, TimeSpan lockDuration,
        CancellationToken ct)
    {
        var command = new LineDecisionCommand(
            invoiceId, decisionId, LineDecisionAction.Accept, null, lineIds.Select(id => new LineDecisionLine(id)).ToList(), deciderSystemUserId, Bulk: true, callerBearerToken);
        return ShapeError(command, acceptClean: false) is { } invalid
            ? Task.FromResult(invalid)
            : ApplyAsync(command, acceptClean: false, checkCorrections: false, LockLease.Held(LockKeyFor(invoiceId), lockOwner, lockDuration), ct);
    }

    /// <summary>ISS-050: the line-decision lock one call holds, and when it was last taken or renewed (by this service's clock).</summary>
    private sealed class LockLease(string key, string owner, TimeSpan duration, DateTimeOffset renewedAt)
    {
        public string Key { get; } = key;

        public string Owner { get; } = owner;

        public TimeSpan Duration { get; } = duration;

        public DateTimeOffset RenewedAt { get; set; } = renewedAt;

        /// <summary>A lock the caller took at a time not known here: the first checkpoint renews it.</summary>
        public static LockLease Held(string key, string owner, TimeSpan duration) => new(key, owner, duration, DateTimeOffset.MinValue);
    }

    /// <summary>
    /// ISS-050: the checkpoint before a write. Renews the lock once <see cref="LockRenewInterval"/> has passed since it was taken or last renewed;
    /// otherwise does nothing. <see langword="false"/> = the lock is LOST (the renewal answered false or threw): the caller writes nothing more.
    /// </summary>
    private async Task<bool> KeepLockAsync(LockLease lease, Guid invoiceId, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (now - lease.RenewedAt < LockRenewInterval)
        {
            return true;
        }

        bool renewed;
        try
        {
            renewed = await _locks.RenewProcessingLockAsync(lease.Key, lease.Owner, lease.Duration, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Line decision on invoice {InvoiceId}: the processing lock could not be renewed ({ExceptionType}).", invoiceId, ex.GetType().Name);
            renewed = false;
        }

        if (!renewed)
        {
            _logger.LogError("Line decision on invoice {InvoiceId}: lock-lost: the processing lock is no longer this call's; nothing more is written.", invoiceId);
            return false;
        }

        lease.RenewedAt = now; // read before the renewal: the lock lasts at least its duration from here
        return true;
    }

    /// <summary>ISS-050: the answer of a call that lost its lock. Nothing written yet: 503 unavailable. Lines written: 503 incomplete at <paramref name="step"/>.</summary>
    private LineDecisionResult LockLost(LineDecisionCommand command, IReadOnlyList<Guid>? committed, string step) =>
        committed is null ? LockLostBeforeWrite() : Incomplete(command, committed, step, "lock-lost");

    /// <summary>ISS-050: the lock was lost before this call wrote anything: 503 unavailable, nothing changed, safe to repeat.</summary>
    private static LineDecisionResult LockLostBeforeWrite() =>
        new(LineDecisionStatus.Unavailable, LineDecisionCodes.Unavailable, "The decision could not be finished; nothing was changed. Try again.");

    /// <summary>
    /// Task 103 (D-72): every AI-sourced field of a decided Fee or Expense line (Accepted, Reduced, Disallowed) that has no correction row yet
    /// gets one "Unreviewed" row (<c>sprk_islabel</c> false), attributed to the approver. Fields that already have a row (Accepted in bulk,
    /// Corrected, Confirmed individually) are left alone. Row ids are deterministic per (<paramref name="scopeId"/>, line, field), so a repeat
    /// upserts the same rows. The caller holds <see cref="LockKeyFor"/>. Returns Applied (with <see cref="LineDecisionResult.CommittedLineIds"/>
    /// set to the lines that got rows, when any did), or Unavailable / OwnerUnresolved with nothing written, or Incomplete when a later chunk
    /// failed (a repeat completes it).
    /// </summary>
    /// <param name="lockOwner">ISS-050: as on <see cref="AcceptCleanHeldAsync"/>: the caller's lock is renewed while the owners are resolved and
    /// before each chunk; a lost lock stops before the next chunk (Unavailable when none was written, Incomplete otherwise).</param>
    internal async Task<LineDecisionResult> WriteUnreviewedAsync(
        Guid invoiceId, Guid scopeId, Guid reviewerSystemUserId, string reviewerRole, DateTime decidedOnUtc, string lockOwner, TimeSpan lockDuration,
        CancellationToken ct)
    {
        var lease = LockLease.Held(LockKeyFor(invoiceId), lockOwner, lockDuration);
        Entity? invoice;
        List<Entity> lineRows;
        HashSet<(Guid Line, string Field)> existing;
        try
        {
            invoice = await ReadInvoiceAsync(invoiceId, ct).ConfigureAwait(false);
            if (invoice is null)
            {
                return new LineDecisionResult(LineDecisionStatus.InvoiceNotFound, "ebilling.invoice.not_found");
            }

            lineRows = await InvoiceReviewReadService.ReadPagedAsync(_entities, InvoiceReviewReadService.LineQuery(invoiceId), ct).ConfigureAwait(false);
            existing = await ReadCorrectionKeysAsync(invoiceId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return ReadFailed(invoiceId, ex);
        }

        // #2455: exactly one core record, before any row is built (none or several is refused, never the first one found, never a throw).
        if (SingleCoreOf(invoice) is not { } singleCore)
        {
            return NoSingleCore(invoiceId);
        }

        var kind = new CorrectionKind(
            invoiceId, (line, field) => IdOf($"ebilling-correction-unreviewed-{scopeId:D}-{line:D}-{field}"),
            OutcomeUnreviewed, reviewerRole, reviewerSystemUserId, singleCore);
        var rows = lineRows
            .Select(ToTarget)
            .Where(t => t.Type is InvoiceLineCostType.Fee or InvoiceLineCostType.Expense
                && t.Status is InvoiceLineStatus.Accepted or InvoiceLineStatus.Reduced or InvoiceLineStatus.Disallowed)
            .OrderBy(t => t.Sequence).ThenBy(t => t.Id)
            .SelectMany(t => CorrectionRowsFor(t, kind, invoice, decidedOnUtc))
            .Where(row => !existing.Contains((row.GetAttributeValue<EntityReference>("sprk_invoiceline").Id, row.GetAttributeValue<string>("sprk_fieldname"))))
            .ToList();
        if (rows.Count == 0)
        {
            return new LineDecisionResult(LineDecisionStatus.Applied, "ok");
        }

        if (await StampOwnerAsync(rows, invoice, invoiceId, reviewerSystemUserId, lease, ct).ConfigureAwait(false) is { } failure)
        {
            return failure;
        }

        var written = 0;
        try
        {
            for (var offset = 0; offset < rows.Count; offset += CorrectionChunk)
            {
                if (!await KeepLockAsync(lease, invoiceId, ct).ConfigureAwait(false))
                {
                    return written == 0
                        ? LockLostBeforeWrite()
                        : new LineDecisionResult(
                            LineDecisionStatus.Incomplete, LineDecisionCodes.Incomplete, "The Unreviewed correction rows could not all be written. Try again.",
                            FailedStep: "unreviewed");
                }

                var requests = rows.Skip(offset).Take(CorrectionChunk).Select(row => (OrganizationRequest)new UpsertRequest { Target = row }).ToList();
                await _entities.ExecuteTransactionAsync(requests, ct).ConfigureAwait(false);
                written += requests.Count;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("Unreviewed correction rows of invoice {InvoiceId}: {Written} of {Count} written, then a chunk failed ({ExceptionType}).",
                invoiceId, written, rows.Count, ex.GetType().Name);
            return new LineDecisionResult(
                written == 0 ? LineDecisionStatus.Unavailable : LineDecisionStatus.Incomplete,
                written == 0 ? LineDecisionCodes.Unavailable : LineDecisionCodes.Incomplete,
                "The Unreviewed correction rows could not all be written. Try again.",
                FailedStep: "unreviewed");
        }

        _logger.LogInformation("Unreviewed correction rows of invoice {InvoiceId}: {Count} written.", invoiceId, rows.Count);

        // ISS-050 fix round 2: the lines that got rows, so the approval knows it wrote (a later refusal then never says "nothing was changed").
        var writtenLines = rows.Select(row => row.GetAttributeValue<EntityReference>("sprk_invoiceline").Id).Distinct().ToList();
        return new LineDecisionResult(LineDecisionStatus.Applied, "ok", CommittedLineIds: writtenLines);
    }

    /// <summary>The (line, field) pairs that already have a correction row on the invoice (any outcome).</summary>
    private async Task<HashSet<(Guid Line, string Field)>> ReadCorrectionKeysAsync(Guid invoiceId, CancellationToken ct)
    {
        var query = new QueryExpression(CorrectionEntity)
        {
            ColumnSet = new ColumnSet("sprk_invoiceline", "sprk_fieldname"),
            Criteria = new FilterExpression(LogicalOperator.And),
            PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
        };
        query.Criteria.AddCondition("sprk_invoice", ConditionOperator.Equal, invoiceId);
        query.AddOrder($"{CorrectionEntity}id", OrderType.Ascending);
        var rows = await InvoiceReviewReadService.ReadPagedAsync(_entities, query, ct).ConfigureAwait(false);
        return rows
            .Where(r => r.GetAttributeValue<EntityReference>("sprk_invoiceline") is { } line && line.Id != Guid.Empty
                && !string.IsNullOrEmpty(r.GetAttributeValue<string>("sprk_fieldname")))
            .Select(r => (r.GetAttributeValue<EntityReference>("sprk_invoiceline").Id, r.GetAttributeValue<string>("sprk_fieldname")))
            .ToHashSet();
    }

    /// <summary>The request-shape rules that need no data (400). Reduce / Disallow need a reason; only Reduce takes an amount; an optional note
    /// (095f-2d1) is refused when too long or when it holds a control character other than newline, carriage return or tab.</summary>
    internal static LineDecisionResult? ShapeError(LineDecisionCommand command, bool acceptClean)
    {
        static LineDecisionResult Bad(string code, string detail) => new(LineDecisionStatus.InvalidRequest, code, detail);

        if (command.InvoiceId == Guid.Empty || command.DecisionId == Guid.Empty || command.DeciderSystemUserId == Guid.Empty)
        {
            return Bad(LineDecisionCodes.InvalidRequest, "An invoice id and a decision id are required.");
        }

        if (acceptClean)
        {
            return null;
        }

        if (command.Lines is null || command.Lines.Count == 0)
        {
            return Bad(LineDecisionCodes.InvalidRequest, "At least one line is required.");
        }

        if (command.Lines.Count > MaxLinesPerRequest)
        {
            return Bad(LineDecisionCodes.TooManyLines, $"A decision covers at most {MaxLinesPerRequest} lines.");
        }

        if (command.Lines.Any(l => l.LineId == Guid.Empty) || command.Lines.Select(l => l.LineId).Distinct().Count() != command.Lines.Count)
        {
            return Bad(LineDecisionCodes.InvalidRequest, "Every line id must be a distinct, non-empty id.");
        }

        var reason = command.Reason?.Trim();
        if (command.Action is LineDecisionAction.Reduce or LineDecisionAction.Disallow)
        {
            if (string.IsNullOrWhiteSpace(reason))
            {
                return Bad(LineDecisionCodes.ReasonRequired, "A reason is required to reduce or disallow a line.");
            }

            if (reason.Length > ReasonMaxLength)
            {
                return Bad(LineDecisionCodes.ReasonTooLong, $"The reason is at most {ReasonMaxLength} characters.");
            }
        }

        // 095f-2d1 (design 1.1, 5.1): the note by the one shared rule, after the reason and before any lock or read; never truncated or stripped.
        // The refusal never echoes the note. (Accept all Clean returned above: it carries no note.)
        if (InvoiceCorrectionNote.DecisionRefusalOf(InvoiceCorrectionNote.Check(command.Note).Refusal) is { } noteRefusal)
        {
            return Bad(noteRefusal.Code, noteRefusal.Detail);
        }

        if (command.Action == LineDecisionAction.Reduce)
        {
            if (command.Lines.Any(l => l.ApprovedAmount is null))
            {
                return Bad(LineDecisionCodes.AmountRequired, "A reduction needs an approved amount for every line.");
            }
        }
        else if (command.Lines.Any(l => l.ApprovedAmount is not null))
        {
            return Bad(LineDecisionCodes.AmountNotAllowed, "Only a reduction takes an approved amount.");
        }

        return null;
    }

    // ── The decision ──

    private sealed record Target(Entity Row, int Sequence, InvoiceLineCostType? Type, InvoiceLineStatus? Status, decimal Billed, decimal? PreviousApproved, long Version)
    {
        public Guid Id => Row.Id;
    }

    private sealed record Proposal(Target Line, InvoiceLineStatus Status, decimal Approved, string? Reason, string Action, string Outcome);

    /// <param name="checkCorrections">Refuse while a correction is unapplied (<see cref="RefuseUnappliedAsync"/>). False on the approval's held paths: the
    /// approval's own guard has just refused on the same read (<see cref="InvoiceApprovalCodes.CorrectionsPending"/>).</param>
    /// <param name="lease">ISS-050: the lock this call holds, renewed at the checkpoint before every write (<see cref="KeepLockAsync"/>).</param>
    private async Task<LineDecisionResult> ApplyAsync(LineDecisionCommand command, bool acceptClean, bool checkCorrections, LockLease lease, CancellationToken ct)
    {
        Entity? invoice;
        List<Entity> lineRows;
        try
        {
            invoice = await ReadInvoiceAsync(command.InvoiceId, ct).ConfigureAwait(false);
            if (invoice is null)
            {
                return new LineDecisionResult(LineDecisionStatus.InvoiceNotFound, "ebilling.invoice.not_found");
            }

            if (invoice.GetAttributeValue<OptionSetValue>("statuscode")?.Value != InvoiceStatusCodes.InReview)
            {
                return new LineDecisionResult(LineDecisionStatus.NotInReview, LineDecisionCodes.NotInReview, "Lines can be decided only while the invoice is In Review.");
            }

            // #2455: a decision is made on an invoice that names exactly ONE core record (013). None or several is refused here, before anything
            // is chosen or written: the rights, the correction rows and the Decision Records all file under that one core.
            if (SingleCoreOf(invoice) is null)
            {
                return NoSingleCore(command.InvoiceId);
            }

            lineRows = await InvoiceReviewReadService.ReadPagedAsync(_entities, InvoiceReviewReadService.LineQuery(command.InvoiceId), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return ReadFailed(command, ex);
        }

        var all = new Dictionary<Guid, Target>(lineRows.Count);
        foreach (var row in lineRows)
        {
            all[row.Id] = ToTarget(row);
        }

        // ── Choose the lines. Every id must be one of THIS invoice's lines (uniform 404 otherwise), checked before anything is written. ──
        List<LineDecisionLine> chosen;
        if (acceptClean)
        {
            chosen = all.Values
                .Where(t => t.Status == InvoiceLineStatus.Clean && t.Type is InvoiceLineCostType.Fee or InvoiceLineCostType.Expense)
                .OrderBy(t => t.Sequence).ThenBy(t => t.Id)
                .Select(t => new LineDecisionLine(t.Id))
                .ToList();
        }
        else
        {
            if (command.Lines.Any(l => !all.ContainsKey(l.LineId)))
            {
                return new LineDecisionResult(LineDecisionStatus.LineNotFound, "ebilling.line.not_found");
            }

            chosen = command.Lines.ToList();
        }

        if (chosen.Count == 0)
        {
            // Nothing is Clean: nothing to do, nothing written, no totals touched.
            return new LineDecisionResult(LineDecisionStatus.Applied, "ok", Lines: [], Totals: null);
        }

        // ── ISS-050 (fix round 1): the reads and checks before the first write grow with the line count, so the lock is kept after each of
        //    them too (and before each owner question in StampOwnerAsync). A loss here is Unavailable: nothing was written. ──
        if (!await KeepLockAsync(lease, command.InvoiceId, ct).ConfigureAwait(false))
        {
            return LockLostBeforeWrite();
        }

        // ── Validate every line (all or nothing) and build the proposals. ──
        var reason = command.Action == LineDecisionAction.Accept ? null : command.Reason!.Trim();
        var proposals = new List<Proposal>(chosen.Count);
        foreach (var line in chosen)
        {
            var target = all[line.LineId];
            if (target.Type is not (InvoiceLineCostType.Fee or InvoiceLineCostType.Expense))
            {
                return new LineDecisionResult(LineDecisionStatus.LineNotDecidable, LineDecisionCodes.LineNotDecidable, "An Adjustment line is computed, not decided.");
            }

            if (target.Status == InvoiceLineStatus.Pending)
            {
                return new LineDecisionResult(LineDecisionStatus.LineNotDecidable, LineDecisionCodes.LinePending, "A line still being processed cannot be decided.");
            }

            if (target.Status is null)
            {
                return new LineDecisionResult(LineDecisionStatus.LineNotDecidable, LineDecisionCodes.LineNotDecidable, "The line has no recognised status.");
            }

            if (target.Version <= 0)
            {
                return new LineDecisionResult(LineDecisionStatus.Unavailable, LineDecisionCodes.Unavailable, "The line version could not be read; nothing was changed.");
            }

            switch (command.Action)
            {
                case LineDecisionAction.Accept:
                    proposals.Add(new Proposal(target, InvoiceLineStatus.Accepted, target.Billed, null, "accept-line", "Accepted"));
                    break;

                case LineDecisionAction.Disallow:
                    proposals.Add(new Proposal(target, InvoiceLineStatus.Disallowed, 0m, reason, "disallow-line", "Disallowed"));
                    break;

                default:
                    var approved = Math.Round(line.ApprovedAmount!.Value, 2, MidpointRounding.AwayFromZero);
                    // D-129 (3): between 0 and the billed amount whichever sign the line has, and not the billed amount itself.
                    if (approved < Math.Min(0m, target.Billed) || approved > Math.Max(0m, target.Billed) || approved == target.Billed)
                    {
                        return new LineDecisionResult(
                            LineDecisionStatus.InvalidRequest, LineDecisionCodes.AmountOutOfRange,
                            "The approved amount must be between 0 and the line's billed amount, and lower than it.");
                    }

                    proposals.Add(new Proposal(target, InvoiceLineStatus.Reduced, approved, reason, "reduce-line", "Reduced"));
                    break;
            }
        }

        // ── 101 fix round, part 3 (F-2): no line is decided while a correction of it has not been followed through. ──
        if (checkCorrections && await RefuseUnappliedAsync(command.InvoiceId, acceptClean, chosen, lineRows, ct).ConfigureAwait(false) is { } pending)
        {
            return pending;
        }

        if (!await KeepLockAsync(lease, command.InvoiceId, ct).ConfigureAwait(false))
        {
            return LockLostBeforeWrite();
        }

        // ── Dry-run the totals (I-1 via 016's calculator): a refusal changes nothing. ──
        var billedTotal = invoice.GetAttributeValue<Money>(InvoiceTotalsService.InvoiceBilledTotal)?.Value;
        var proposed = proposals.ToDictionary(p => p.Line.Id);
        var inputs = lineRows.Select(row =>
        {
            var t = all[row.Id];
            var reviewerAdded = InvoiceTotalsService.ReviewerAddedOf(row);
            return proposed.TryGetValue(row.Id, out var p)
                ? new InvoiceLineInput(row.Id, t.Type, t.Billed, p.Approved, p.Status, AdjustmentMethodOf(row), row.GetAttributeValue<decimal?>(InvoiceTotalsService.LineAdjustmentValue), reviewerAdded)
                : new InvoiceLineInput(row.Id, t.Type, t.Billed, t.PreviousApproved, t.Status, AdjustmentMethodOf(row), row.GetAttributeValue<decimal?>(InvoiceTotalsService.LineAdjustmentValue), reviewerAdded);
        }).ToList();
        var dryRun = InvoiceTotalsCalculator.Calculate(billedTotal, inputs);
        if (dryRun.IsRefused)
        {
            _logger.LogInformation("Line decision on invoice {InvoiceId}: the totals would be refused ({ReasonCode}); nothing changed.", command.InvoiceId, dryRun.Refusal!.Code);
            return new LineDecisionResult(LineDecisionStatus.TotalsRefused, LineDecisionCodes.TotalsRefused, dryRun.Refusal.Code);
        }

        // ── D-122: the Signals each line's decision resolves: the set stored with its record (a retry), else read now. ──
        var signalSets = await ResolveSignalSetsAsync(command, proposals, ct).ConfigureAwait(false);
        if (signalSets.Failure is { } setFailure)
        {
            return setFailure;
        }

        if (!await KeepLockAsync(lease, command.InvoiceId, ct).ConfigureAwait(false))
        {
            return LockLostBeforeWrite();
        }

        // ── FR-51, before any write: closing Signals (app identity, no impersonation) needs the caller's rights, asked as the caller. ──
        //    #5004: this attempt has written nothing, but it may be the repeat of one that did: a line already recorded under this decision id,
        //    or already holding this decision's outcome by this decider (written, its record missing).
        var earlierMayHaveSaved = signalSets.Stored is { Count: > 0 }
            || proposals.Any(p => p.Line.Status == p.Status && p.Line.PreviousApproved == p.Approved
                && p.Line.Row.GetAttributeValue<EntityReference>(InvoiceReviewReadService.LineReviewedBy)?.Id == command.DeciderSystemUserId);
        if (await AuthorizeCloseAsync(command, invoice, signalSets.ByLine, earlierMayHaveSaved, ct).ConfigureAwait(false) is { } denied)
        {
            return denied;
        }

        if (!await KeepLockAsync(lease, command.InvoiceId, ct).ConfigureAwait(false))
        {
            return LockLostBeforeWrite();
        }

        // ── Task 095d-0 (EB-D-185): a firm comes first. After the caller's rights (403 first), before any write: no firm, held for one, or the
        //    post-Set-firm re-run pending refuses (409). A read fault refuses (fail closed). ──
        if (await FirmGateRefusalAsync(command, invoice, ct).ConfigureAwait(false) is { } firmRefused)
        {
            return firmRefused;
        }

        if (!await KeepLockAsync(lease, command.InvoiceId, ct).ConfigureAwait(false))
        {
            return LockLostBeforeWrite();
        }

        // ── The recorder's no-I/O refusals, before our first write (074 obligation: refuse before you change anything). ──
        var decidedOn = _time.GetUtcNow();
        var decisions = proposals.Select(p => BuildDecision(command, p, decidedOn, signalSets.ByLine[p.Line.Id])).ToList();
        try
        {
            foreach (var decision in decisions)
            {
                _recorder.Preflight(decision);
            }
        }
        catch (DecisionRecordRefusedException ex)
        {
            _logger.LogWarning("Line decision on invoice {InvoiceId}: the Decision Record would be refused ({Reason}); nothing changed.", command.InvoiceId, ex.Reason);
            return new LineDecisionResult(LineDecisionStatus.InvalidRequest, LineDecisionCodes.DecisionInvalid, ex.Reason);
        }

        // ── ISS-029: a line already recorded under this decision id must be recorded with THIS decision, decided by the writer's own comparison
        //    against the record read above (no new read). Another action, reason, amount, note or decider (or a recorded content that cannot be
        //    read) would be refused at the record step after the line, the totals and the corrections were rewritten, and every repeat would be
        //    refused the same way: so it is 409 id_reused here, before any write. The same content passes and the repeat completes as before. ──
        if (signalSets.Stored is { Count: > 0 } stored)
        {
            try
            {
                foreach (var decision in decisions)
                {
                    BillingDecisionRecorder.PreflightRepeat(decision, stored.GetValueOrDefault(decision.SubjectId));
                }
            }
            catch (DecisionRecordRefusedException ex)
            {
                _logger.LogWarning(
                    "Line decision {DecisionId} on invoice {InvoiceId}: the decision id is already recorded on a chosen line with another decision ({Reason}, other content {OtherContent}); nothing changed.",
                    command.DecisionId, command.InvoiceId, ex.Reason, ex.IsOtherContent);
                return new LineDecisionResult(
                    LineDecisionStatus.IdReused, LineDecisionCodes.IdReused,
                    ex.IsOtherContent
                        ? "This decision id was already used on one of these lines with another reason, amount, note or reviewer. Nothing was changed. Use a new decision id."
                        : "This decision id was already used on one of these lines for another action, or its recorded decision cannot be read. Nothing was changed. Use a new decision id.");
            }
        }

        // ── The bulk correction rows (D-64) and their owner, resolved before the first write. ──
        List<Entity> corrections = [];
        if (command.Bulk && command.Action == LineDecisionAction.Accept)
        {
            var built = await BuildCorrectionsAsync(command, invoice, proposals, decidedOn.UtcDateTime, lease, ct).ConfigureAwait(false);
            if (built.Failure is not null)
            {
                return built.Failure;
            }

            corrections = built.Rows;
        }

        // ── ISS-050: every write below is preceded by a lock checkpoint; a lost lock stops the call before that write. ──
        if (!await KeepLockAsync(lease, command.InvoiceId, ct).ConfigureAwait(false))
        {
            return LockLost(command, committed: null, "lines");
        }

        // ── 1. The lines: one conditional all-or-nothing transaction. ──
        var updates = proposals.Select(p => (
            id: p.Line.Id,
            fields: LineFields(p, command.DeciderSystemUserId, decidedOn.UtcDateTime),
            rowVersion: p.Line.Version)).ToList();
        try
        {
            await _entities.BulkUpdateIfRowVersionsMatchAsync(InvoiceReviewReadService.LineEntity, updates, ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            return new LineDecisionResult(LineDecisionStatus.Changed, LineDecisionCodes.LineChanged, "A line changed while the decision was prepared; nothing was changed. Reload and decide again.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A timeout can land after the commit (outcome unknown): the message says so, and a retry with the same decision id is safe.
            _logger.LogError("Line decision on invoice {InvoiceId}: the line update failed ({ExceptionType}); the outcome may be unknown.", command.InvoiceId, ex.GetType().Name);
            return new LineDecisionResult(LineDecisionStatus.Unavailable, LineDecisionCodes.Unavailable, "The lines could not be updated. Repeat the same decision to be sure.");
        }

        var committed = proposals.Select(p => p.Line.Id).ToList();

        // ── 2. Totals (016): the approved total follows the approved amounts (D-130). ──
        if (!await KeepLockAsync(lease, command.InvoiceId, ct).ConfigureAwait(false))
        {
            return LockLost(command, committed, "totals");
        }

        InvoiceTotalsCalculation calculation;
        try
        {
            calculation = await _totals.RecalculateAsync(command.InvoiceId, ct).ConfigureAwait(false);
            if (calculation.IsRefused)
            {
                return Incomplete(command, committed, "totals", calculation.Refusal!.Code);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Incomplete(command, committed, "totals", ex.GetType().Name);
        }

        // ── 2b. Task 152 (FR-43): the approved total and the lines' statuses changed, so the invoice's index document is rebuilt. The change is the
        //    decision id: a retry of the same decision reuses it (one re-index), a new decision has its own. Best effort; never fails the decision. ──
        await InvoiceChangeJobs.TryEnqueueAsync(
            _jobs, _logger, command.InvoiceId, $"d{command.DecisionId.ToString("N", CultureInfo.InvariantCulture)}").ConfigureAwait(false);

        // ── 3. Correction rows: deterministic-id upserts, so a repeat rewrites the same rows. ──
        try
        {
            for (var offset = 0; offset < corrections.Count; offset += CorrectionChunk)
            {
                if (!await KeepLockAsync(lease, command.InvoiceId, ct).ConfigureAwait(false))
                {
                    return LockLost(command, committed, "corrections");
                }

                var requests = corrections.Skip(offset).Take(CorrectionChunk)
                    .Select(row => (OrganizationRequest)new UpsertRequest { Target = row }).ToList();
                await _entities.ExecuteTransactionAsync(requests, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Incomplete(command, committed, "corrections", ex.GetType().Name);
        }

        // ── 4. Decision Records: one per line (D-75), idempotent by decision id. Every line is attempted. ──
        var decided = new List<DecidedLineDto>(proposals.Count);
        var failedStep = default(string);
        var signalsNotClosed = 0;
        for (var i = 0; i < proposals.Count; i++)
        {
            // ISS-050: a lost lock stops the loop (unlike a failed record, after which the other lines are still attempted).
            if (!await KeepLockAsync(lease, command.InvoiceId, ct).ConfigureAwait(false))
            {
                return LockLost(command, committed, "record");
            }

            try
            {
                var recorded = await _recorder.RecordAsync(decisions[i], ct).ConfigureAwait(false);
                decided.Add(new DecidedLineDto(
                    proposals[i].Line.Id, proposals[i].Status.ToString(), proposals[i].Approved, proposals[i].Reason, decidedOn, recorded.AlreadyRecorded));

                var lineSignals = signalSets.ByLine[proposals[i].Line.Id];
                if (lineSignals.Signals.Count > 0 && !await KeepLockAsync(lease, command.InvoiceId, ct).ConfigureAwait(false))
                {
                    // The last line's record is written and only its close is left; otherwise later lines are not recorded yet.
                    return LockLost(command, committed, failedStep is null && i == proposals.Count - 1 ? SignalsStep : "record");
                }

                // ── 5. The line's Signals, closed as Acted by its record (a retry: AlreadyClosedByThisRecord). Every Signal and every line is
                //    still attempted, but a close that failed is counted: nothing else closes that Signal later, so the answer is 'incomplete'. ──
                signalsNotClosed += await HumanDecisionSignalClose.CloseSetAsync(
                    _closeActed, lineSignals, recorded.RecordId, command.DeciderSystemUserId, _logger, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                failedStep = "record:" + ((ex as DecisionRecordRefusedException)?.Reason ?? ex.GetType().Name);
                _logger.LogError("Line decision on invoice {InvoiceId}: the Decision Record of line {LineId} was not written ({Reason}).",
                    command.InvoiceId, proposals[i].Line.Id, failedStep);
            }
        }

        if (failedStep is not null)
        {
            return Incomplete(command, committed, "record", failedStep);
        }

        // A Signal left Open with no Decision Record link is not a finished decision (ontology-r1 review of #1911, F2): the repeat re-runs the
        // close over the stored set, so it completes the remaining closes and writes no second record.
        return signalsNotClosed > 0
            ? Incomplete(command, committed, SignalsStep, $"signals-not-closed:{signalsNotClosed}")
            : new LineDecisionResult(LineDecisionStatus.Applied, "ok", Lines: decided, Totals: TotalsOf(invoice, calculation));
    }

    /// <summary>
    /// 101 fix round, part 3 (F-2): a decision is refused (409 <see cref="LineDecisionCodes.CorrectionsPending"/>, nothing changed) while a correction of a
    /// chosen line was saved but not followed through (<see cref="InvoiceCorrectionReevaluation.ReadUnappliedAsync"/>): the line's findings and status may
    /// not show the corrected value yet, and once decided its findings are never patched again. Accept all Clean is refused while ANY correction of the
    /// invoice is unapplied (a header correction, or one of another line, can still place a finding on a Clean line), and names them all. A read fault
    /// refuses (503 <see cref="LineDecisionCodes.Unavailable"/>): fail closed.
    /// </summary>
    private async Task<LineDecisionResult?> RefuseUnappliedAsync(
        Guid invoiceId, bool acceptClean, IReadOnlyList<LineDecisionLine> chosen, IReadOnlyList<Entity> lineRows, CancellationToken ct)
    {
        IReadOnlyList<InvoiceCorrectionReevaluation.UnappliedCorrection> unapplied;
        try
        {
            unapplied = await InvoiceCorrectionReevaluation.ReadUnappliedAsync(_entities, invoiceId, lineRows, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return ReadFailed(invoiceId, ex);
        }

        var chosenIds = chosen.Select(l => l.LineId).ToHashSet();
        var blocking = acceptClean ? unapplied : unapplied.Where(u => u.LineId is { } id && chosenIds.Contains(id)).ToList();
        if (blocking.Count == 0)
        {
            return null;
        }

        _logger.LogWarning("Line decision on invoice {InvoiceId}: {Count} corrections have not been followed through; nothing changed.", invoiceId, blocking.Count);
        return new LineDecisionResult(
            LineDecisionStatus.LineNotDecidable, LineDecisionCodes.CorrectionsPending,
            InvoiceCorrectionReevaluation.UnappliedText(blocking, lineRows, acceptClean ? "accept the Clean lines again" : "decide the line again"));
    }

    private LineDecisionResult ReadFailed(LineDecisionCommand command, Exception ex) => ReadFailed(command.InvoiceId, ex);

    private LineDecisionResult ReadFailed(Guid invoiceId, Exception ex)
    {
        _logger.LogWarning("Line decision on invoice {InvoiceId}: a read failed ({ExceptionType}); nothing changed.", invoiceId, ex.GetType().Name);
        return new LineDecisionResult(LineDecisionStatus.Unavailable, LineDecisionCodes.Unavailable, "The invoice could not be read; nothing was changed.");
    }

    private LineDecisionResult Incomplete(LineDecisionCommand command, IReadOnlyList<Guid> committed, string step, string detail)
    {
        _logger.LogError(
            "Line decision {DecisionId} on invoice {InvoiceId}: the lines ({Count}) were written but the {Step} step failed ({Detail}); the caller repeats the decision to finish it.",
            command.DecisionId, command.InvoiceId, committed.Count, step, detail);
        return new LineDecisionResult(
            LineDecisionStatus.Incomplete, LineDecisionCodes.Incomplete,
            "The lines were updated but a later step did not finish. Repeat the same decision (same decision id, these lines) to complete it.",
            CommittedLineIds: committed, FailedStep: step);
    }

    // ── Builders ──

    private static Target ToTarget(Entity row)
    {
        var type = row.GetAttributeValue<OptionSetValue>(InvoiceTotalsService.LineCostType)?.Value;
        var status = row.GetAttributeValue<OptionSetValue>(InvoiceTotalsService.LineStatus)?.Value;
        return new Target(
            row,
            row.GetAttributeValue<int?>(InvoiceSubmissionPersister.LineSequence) ?? 0,
            type is { } t && Enum.IsDefined(typeof(InvoiceLineCostType), t) ? (InvoiceLineCostType)t : null,
            status is { } s && Enum.IsDefined(typeof(InvoiceLineStatus), s) ? (InvoiceLineStatus)s : null,
            row.GetAttributeValue<Money>(InvoiceTotalsService.LineAmount)?.Value ?? 0m,
            row.GetAttributeValue<Money>(InvoiceTotalsService.LineApprovedAmount)?.Value,
            row.TryGetAttributeValue<long>(InvoiceTotalsService.VersionNumber, out var version) ? version : 0L);
    }

    private static InvoiceAdjustmentMethod? AdjustmentMethodOf(Entity row) =>
        row.GetAttributeValue<OptionSetValue>(InvoiceTotalsService.LineAdjustmentMethod) is { } m && Enum.IsDefined(typeof(InvoiceAdjustmentMethod), m.Value)
            ? (InvoiceAdjustmentMethod)m.Value
            : null;

    private static Dictionary<string, object> LineFields(Proposal p, Guid decider, DateTime decidedOnUtc) => new()
    {
        [InvoiceTotalsService.LineStatus] = new OptionSetValue((int)p.Status),
        [InvoiceTotalsService.LineApprovedAmount] = new Money(p.Approved),
        // An Accept clears an earlier reduction's reason (DBNull clears the column).
        [InvoiceReviewReadService.LineReason] = p.Reason is null ? DBNull.Value : p.Reason,
        [InvoiceReviewReadService.LineReviewedBy] = new EntityReference(SystemUserEntity, decider),
        [InvoiceReviewReadService.LineReviewedOn] = decidedOnUtc,
    };

    private BillingDecision BuildDecision(
        LineDecisionCommand command, Proposal p, DateTimeOffset decidedOn, InvoiceSubmissionAfterSteps.ResolvedSignalSet signals)
    {
        // Values are built the same way on every attempt (same keys, decimals normalised by the hash): 074 K-5.
        // 095f-2d1 (design 1.2): the note is a value only when one is given (checked and trimmed by ShapeError already; never a null-valued key,
        // which would hash differently from no key), so a decision without a note hashes exactly as before. One note, every line's record.
        var note = InvoiceCorrectionNote.Check(command.Note).Value;
        Dictionary<string, object?>? values = null;
        if (p.Status == InvoiceLineStatus.Reduced || note is not null)
        {
            values = [];
            if (p.Status == InvoiceLineStatus.Reduced)
            {
                values["approvedAmount"] = p.Approved;
            }

            if (note is not null)
            {
                values["note"] = note;
            }
        }

        // Ids, codes and amounts only (ADR-015): no narrative, no extracted text.
        var facts = new Dictionary<string, object?>
        {
            ["invoiceId"] = command.InvoiceId,
            ["lineId"] = p.Line.Id,
            ["lineSequence"] = p.Line.Sequence,
            ["billedAmount"] = p.Line.Billed,
            ["previousStatus"] = p.Line.Status?.ToString(),
            ["previousApprovedAmount"] = p.Line.PreviousApproved,
            ["status"] = p.Status.ToString(),
            ["approvedAmount"] = p.Approved,
            ["bulk"] = command.Bulk,
        };
        if (signals.SetReadAtUtc != DateTime.MinValue)
        {
            // D-122: what the close needs beside the ids (the record's ResolvedSignalIds): when the set was read and each policy code.
            facts[DecisionRecordWriter.BillingResolvedSetFact] = SetFact(signals);
        }

        return new BillingDecision(
            command.DecisionId,
            p.Action,
            p.Line.Id,
            BillingDecider.Human(command.DeciderSystemUserId, DeciderRole),
            facts,
            p.Outcome,
            Reason: p.Reason,
            Values: values,
            ResolvedSignalIds: signals.Signals.Count > 0 ? signals.Signals.Select(s => s.Id).ToList() : null,
            DecidedOn: decidedOn);
    }

    /// <summary>The stored set as a fact (<see cref="DecisionRecordWriter.BillingResolvedSetFact"/>): ids, read time and policy codes only.</summary>
    internal static Dictionary<string, object?> SetFact(InvoiceSubmissionAfterSteps.ResolvedSignalSet set) => new(StringComparer.Ordinal)
    {
        ["setReadAtUtc"] = set.SetReadAtUtc.ToString("O", CultureInfo.InvariantCulture),
        ["signals"] = set.Signals
            .Select(s => new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = s.Id.ToString("D"), ["policyCode"] = s.PolicyCode })
            .ToList(),
    };

    /// <param name="Stored">ISS-029: the record already written under this decision id, per line that has one (the same read as the stored set);
    /// <see cref="ApplyAsync"/> checks the decision against it before any write.</param>
    private sealed record SignalSets(
        Dictionary<Guid, InvoiceSubmissionAfterSteps.ResolvedSignalSet> ByLine, LineDecisionResult? Failure,
        IReadOnlyDictionary<Guid, DecisionRecordWriter.BillingStoredResolvedSet>? Stored = null);

    /// <summary>
    /// D-122 per decided line. A line whose decision is already recorded under this decision id keeps the set stored with that record (a
    /// stored set wins: never re-read or widened, so a Signal raised after the first attempt stays open). The stored sets of ALL the lines
    /// are found in ONE query (K2, inside the lock: never one lookup per line). Every other line's set is read now, in ONE query over those
    /// lines, with the clock read before it. Nothing is written; a refusal here changes nothing.
    /// </summary>
    private async Task<SignalSets> ResolveSignalSetsAsync(LineDecisionCommand command, IReadOnlyList<Proposal> proposals, CancellationToken ct)
    {
        var byLine = new Dictionary<Guid, InvoiceSubmissionAfterSteps.ResolvedSignalSet>(proposals.Count);
        var storedByLine = new Dictionary<Guid, DecisionRecordWriter.BillingStoredResolvedSet>();
        var fresh = new List<Guid>();
        try
        {
            // One action per decision, so one query; grouped all the same, so a mixed list could never pair a line with another code's table.
            foreach (var group in proposals.GroupBy(p => p.Action, StringComparer.Ordinal))
            {
                var found = await _recorder.FindStoredResolvedSetsAsync(group.Key, group.Select(p => p.Line.Id).ToList(), command.DecisionId, ct).ConfigureAwait(false);
                foreach (var p in group)
                {
                    if (found.TryGetValue(p.Line.Id, out var stored) && stored is not null)
                    {
                        storedByLine[p.Line.Id] = stored;
                        byLine[p.Line.Id] = new InvoiceSubmissionAfterSteps.ResolvedSignalSet(
                            stored.SetReadAtUtc ?? DateTime.MinValue,
                            stored.Signals.Select(s => new InvoiceSubmissionAfterSteps.ResolvedSignal(s.SignalId, s.PolicyCode)).ToList());
                    }
                    else
                    {
                        fresh.Add(p.Line.Id);
                    }
                }
            }
        }
        catch (DecisionRecordRefusedException ex)
        {
            _logger.LogWarning("Line decision on invoice {InvoiceId}: the stored Signal set could not be read ({Reason}); nothing changed.", command.InvoiceId, ex.Reason);
            return new SignalSets(byLine, ex.Reason == DecisionRecordRefusalReason.ReviewInvalid
                ? new LineDecisionResult(LineDecisionStatus.InvalidRequest, LineDecisionCodes.DecisionInvalid, ex.Reason)
                : new LineDecisionResult(LineDecisionStatus.Unavailable, LineDecisionCodes.Unavailable, "The decision could not be checked; nothing was changed. Try again."));
        }

        if (fresh.Count > 0)
        {
            var setReadAt = _time.GetUtcNow().UtcDateTime;
            IReadOnlyList<(InvoiceSubmissionAfterSteps.ResolvedSignal Signal, string SubjectEntity, Guid SubjectId)> open;
            try
            {
                open = await InvoiceSubmissionAfterSteps.ReadOpenSignalsAsync(_entities, invoiceId: null, fresh, _logger, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return new SignalSets(byLine, ReadFailed(command, ex));
            }

            foreach (var line in fresh)
            {
                // Ordered by id so the record's hash is stable.
                byLine[line] = new InvoiceSubmissionAfterSteps.ResolvedSignalSet(
                    setReadAt,
                    open.Where(s => s.SubjectId == line).Select(s => s.Signal).DistinctBy(s => s.Id).OrderBy(s => s.Id).ToList());
            }
        }

        return new SignalSets(byLine, null, storedByLine);
    }

    /// <summary>
    /// FR-51 when the decision closes at least one Signal: AppendTo on the invoice's core record and Write for every decided line that has a
    /// Signal (each Signal's subject is its line), asked as the caller. A line's Write is asked on its PARENT INVOICE (ontology-r1 2026-10-20:
    /// line subject → Write on the parent invoice, D-90; <see cref="HumanDecisionSignalClose.AuthorizeAsync"/>): every decided line was read
    /// by this invoice, so the parent is <see cref="LineDecisionCommand.InvoiceId"/>. Null when allowed or there is nothing to close. A check that
    /// got no answer is <see cref="LineDecisionCodes.CheckUnavailable"/>, never a missing right (#5004).
    /// </summary>
    /// <param name="earlierMayHaveSaved">An earlier attempt may have saved a part, so the text does not say that nothing was changed.</param>
    private async Task<LineDecisionResult?> AuthorizeCloseAsync(
        LineDecisionCommand command, Entity invoice, IReadOnlyDictionary<Guid, InvoiceSubmissionAfterSteps.ResolvedSignalSet> sets, bool earlierMayHaveSaved,
        CancellationToken ct)
    {
        var subjects = sets.Where(s => s.Value.Signals.Count > 0).Select(s => (InvoiceReviewReadService.LineEntity, s.Key)).ToList();
        if (subjects.Count == 0)
        {
            return null;
        }

        if (SingleCoreOf(invoice) is not { } core)
        {
            return NoSingleCore(command.InvoiceId);
        }

        var refusal = await HumanDecisionSignalClose.AuthorizeAsync(
            _entities, _probe, command.CallerBearerToken, new DecisionCoreRecord(core.Entity, core.Id), command.InvoiceId, subjects, _logger, ct).ConfigureAwait(false);
        switch (refusal)
        {
            case DecisionCallerRefusal.None:
                return null;
            case DecisionCallerRefusal.Unavailable:
                return new LineDecisionResult(LineDecisionStatus.Unavailable, LineDecisionCodes.CheckUnavailable,
                    earlierMayHaveSaved ? HumanDecisionSignalClose.CheckUnavailableEarlierAttemptText : HumanDecisionSignalClose.CheckUnavailableText);
            default:
                _logger.LogWarning("Line decision on invoice {InvoiceId}: the caller may not close its Signals ({Refusal}); nothing changed.", command.InvoiceId, refusal);
                return new LineDecisionResult(LineDecisionStatus.Forbidden, LineDecisionCodes.NotAuthorized,
                    "You do not have permission to record a decision on these lines.");
        }
    }

    /// <summary>Task 095d-0 (EB-D-185): <see cref="LineDecisionStatus.FirmRequired"/> unless <see cref="InvoiceFirmGate"/> is open; a read fault is
    /// <see cref="LineDecisionStatus.Unavailable"/> (nothing changed). Null when the decision may proceed.</summary>
    private async Task<LineDecisionResult?> FirmGateRefusalAsync(LineDecisionCommand command, Entity invoice, CancellationToken ct)
    {
        InvoiceFirmGateResult gate;
        try
        {
            gate = await InvoiceFirmGate.CheckAsync(_entities, invoice, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Line decision on invoice {InvoiceId}: the firm gate could not be read ({ExceptionType}); nothing changed.", command.InvoiceId, ex.GetType().Name);
            return new LineDecisionResult(LineDecisionStatus.Unavailable, LineDecisionCodes.Unavailable, "The decision could not be checked; nothing was changed. Try again.");
        }

        if (gate == InvoiceFirmGateResult.Open)
        {
            return null;
        }

        _logger.LogWarning("Line decision on invoice {InvoiceId}: the invoice is not open for decisions ({Gate}); nothing changed.", command.InvoiceId, gate);
        return new LineDecisionResult(LineDecisionStatus.FirmRequired, LineDecisionCodes.FirmMissing, LineDecisionCodes.FirmDetailFor(gate));
    }

    private sealed record CorrectionBuild(List<Entity> Rows, LineDecisionResult? Failure);

    private async Task<CorrectionBuild> BuildCorrectionsAsync(
        LineDecisionCommand command, Entity invoice, IReadOnlyList<Proposal> proposals, DateTime decidedOnUtc, LockLease lease, CancellationToken ct)
    {
        if (SingleCoreOf(invoice) is not { } singleCore)
        {
            return new CorrectionBuild([], NoSingleCore(command.InvoiceId));
        }

        var kind = new CorrectionKind(
            command.InvoiceId, (line, field) => IdOf($"ebilling-correction-{command.DecisionId:D}-{line:D}-{field}"),
            OutcomeAcceptedInBulk, DeciderRole, command.DeciderSystemUserId, singleCore);
        var rows = new List<Entity>();
        foreach (var proposal in proposals)
        {
            rows.AddRange(CorrectionRowsFor(proposal.Line, kind, invoice, decidedOnUtc));
        }

        if (rows.Count == 0)
        {
            return new CorrectionBuild(rows, null);
        }

        return new CorrectionBuild(rows, await StampOwnerAsync(rows, invoice, command.InvoiceId, command.DeciderSystemUserId, lease, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// Files the correction rows (013): each line's owner asked through the row's own question (194b R3b-2, below), the creating person,
    /// and 013's guard. Null when stamped; a refusal otherwise (nothing is written).
    /// </summary>
    /// <param name="lease">ISS-050: one owner question per line can take minutes on a large invoice, so the lock is kept before each question; a
    /// lost lock is Unavailable (nothing written).</param>
    private async Task<LineDecisionResult?> StampOwnerAsync(
        List<Entity> rows, Entity invoice, Guid invoiceId, Guid creatorSystemUserId, LockLease lease, CancellationToken ct)
    {
        if (SingleCoreOf(invoice) is null)
        {
            return NoSingleCore(invoiceId);
        }

        // UAC 194b R3b-2: each row's question is built from the row itself (RecordOwnershipContext.ForChild: its invoice, its line, its core
        // record, in sprk_invoicecorrection's primary order), the question the secure-child reconciler asks the written row. The rows of one
        // line hold the same lookups, so one question is asked per line; every answer is read before any row is written.
        var owners = new Dictionary<Guid, RecordOwnerResolution>();
        foreach (var row in rows)
        {
            var lineId = row.GetAttributeValue<EntityReference>("sprk_invoiceline")?.Id ?? Guid.Empty;
            if (owners.ContainsKey(lineId))
            {
                continue;
            }

            if (!await KeepLockAsync(lease, invoiceId, ct).ConfigureAwait(false))
            {
                return LockLostBeforeWrite();
            }

            RecordOwnerResolution answer;
            try
            {
                answer = await _ownership.ResolveOwnerAsync(RecordOwnershipContext.ForChild(row), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return ReadFailed(invoiceId, ex);
            }

            if (!answer.IsOwned)
            {
                _logger.LogWarning("Line decision on invoice {InvoiceId}: no owner for the correction rows ({Code}); nothing changed.", invoiceId, answer.RefusalCode);
                return new LineDecisionResult(LineDecisionStatus.OwnerUnresolved, LineDecisionCodes.OwnerUnresolved, "The correction rows have no owner; nothing was changed.");
            }

            owners[lineId] = answer;
        }

        foreach (var row in rows)
        {
            owners[row.GetAttributeValue<EntityReference>("sprk_invoiceline")?.Id ?? Guid.Empty].ApplyTo(row);
            RecordCreatorPerson.Stamp(row, creatorSystemUserId);
            if (InvoiceFamilyCoreRecordGuard.Check(row) is { IsRefused: true } refused)
            {
                // A builder defect, never sent (013's guard decides every invoice-family row as built).
                throw new InvalidOperationException($"The correction row names no single core record ({refused.RefusalCode}).");
            }
        }

        return null;
    }

    /// <summary>What a correction row records: its invoice, its deterministic id, the outcome type, and the reviewer and role.</summary>
    private sealed record CorrectionKind(Guid InvoiceId, Func<Guid, string, Guid> IdFor, int Outcome, string Role, Guid Reviewer, (string Entity, Guid Id) Core);

    /// <summary>
    /// #2455: the invoice's ONE core record (013's lookups: exactly one of them is set). None or several is null: the callers refuse
    /// (<see cref="NoSingleCore"/>), never the first one found.
    /// </summary>
    internal static (string Entity, Guid Id)? SingleCoreOf(Entity invoice) =>
        EligibleApproverResolver.SingleCoreOf(InvoiceReviewReadService.InvoiceEntity, invoice);

    /// <summary>The stable refusal when the invoice names no single core record (none, or several): nothing was written.</summary>
    private LineDecisionResult NoSingleCore(Guid invoiceId)
    {
        _logger.LogWarning("Line decision on invoice {InvoiceId}: the invoice names no single core record; nothing changed.", invoiceId);
        return new LineDecisionResult(LineDecisionStatus.OwnerUnresolved, LineDecisionCodes.OwnerUnresolved, "The invoice names no single core record.");
    }

    /// <summary>
    /// The "Accepted in bulk" rows of one line (D-64): one per AI-sourced field, <c>sprk_islabel</c> false. A field is AI-sourced when the stored
    /// extraction JSON has a confidence for it and the line holds a value; the coded task, activity and expense codes count when the line was coded.
    /// The row id is deterministic (decision, line, field), so a repeat upserts the same row.
    /// </summary>
    private static IEnumerable<Entity> CorrectionRowsFor(Target line, CorrectionKind kind, Entity invoice, DateTime decidedOnUtc)
    {
        var extraction = line.Row.GetAttributeValue<string>(InvoiceSubmissionPersister.LineExtractionConfidence);
        if (string.IsNullOrWhiteSpace(extraction))
        {
            yield break;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(extraction);
        }
        catch (JsonException)
        {
            yield break;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                yield break;
            }

            if (root.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in fields.EnumerateObject())
                {
                    if (!AiFieldColumns.TryGetValue(field.Name, out var column) || field.Value.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var confidence = LineExtraction.Decimal(field.Value, "combined") ?? LineExtraction.Decimal(field.Value, "confidence");
                    if (LineExtraction.Decimal(field.Value, "confidence") is null || ValueText(line.Row, column) is not { } value)
                    {
                        continue;
                    }

                    yield return CorrectionRow(line, kind, invoice, decidedOnUtc, field.Name, value, confidence, "invoice-extraction");
                }
            }

            if (root.TryGetProperty("coding", out var coding) && coding.ValueKind == JsonValueKind.Object
                && !string.Equals(LineExtraction.Text(coding, "status"), "NotCoded", StringComparison.Ordinal)
                && !(coding.TryGetProperty("recoded", out var recoded) && recoded.ValueKind == JsonValueKind.True)) // 101 B2c: a reviewer's re-code is not an AI code
            {
                var codingConfidence = LineExtraction.Decimal(coding, "confidence");
                foreach (var (member, name) in new[] { ("task", BillingFieldNames.TaskCode), ("activity", BillingFieldNames.ActivityCode), ("expense", BillingFieldNames.ExpenseCode) })
                {
                    if (coding.TryGetProperty(member, out var code) && code.ValueKind == JsonValueKind.Object && LineExtraction.Text(code, "code") is { Length: > 0 } text)
                    {
                        yield return CorrectionRow(line, kind, invoice, decidedOnUtc, name, text, codingConfidence, "invoice-line-code");
                    }
                }
            }
        }
    }

    private static Entity CorrectionRow(
        Target line, CorrectionKind kind, Entity invoice, DateTime decidedOnUtc, string fieldName, string value, decimal? confidence, string sourceCode)
    {
        var id = kind.IdFor(line.Id, fieldName);
        var row = new Entity(CorrectionEntity, id)
        {
            ["sprk_name"] = $"{fieldName} - line {line.Sequence.ToString(CultureInfo.InvariantCulture)}",
            ["sprk_fieldname"] = fieldName,
            ["sprk_aivalue"] = Cap(value),
            ["sprk_finalvalue"] = Cap(value),
            // Accepted in bulk and Unreviewed are never labels (D-64, D-72).
            ["sprk_outcometype"] = new OptionSetValue(kind.Outcome),
            ["sprk_islabel"] = false,
            ["sprk_sourcecode"] = sourceCode,
            ["sprk_reviewerrole"] = kind.Role,
            ["sprk_reviewedon"] = decidedOnUtc,
            ["sprk_reviewedby"] = new EntityReference(SystemUserEntity, kind.Reviewer),
            ["sprk_invoice"] = new EntityReference(InvoiceReviewReadService.InvoiceEntity, kind.InvoiceId),
            ["sprk_invoiceline"] = new EntityReference(InvoiceReviewReadService.LineEntity, line.Id),
        };
        if (confidence is { } c)
        {
            row["sprk_aiconfidence"] = Math.Round(c, 4, MidpointRounding.AwayFromZero);
        }

        // 013: exactly one core-record lookup (the caller resolved it with SingleCoreOf, #2455), plus the resolver fields, copied from the
        // invoice (a line shares its invoice's core record).
        var core = kind.Core;
        row[CoreAncestorResolver.StampColumnFor(core.Entity)] = new EntityReference(core.Entity, core.Id);
        foreach (var column in new[]
        {
            CoreAncestorResolver.RegardingRecordTypeColumn, CoreAncestorResolver.RegardingRecordIdColumn,
            "sprk_regardingrecordname", "sprk_regardingrecordurl", "sprk_regardingrecordnumber",
        })
        {
            if (invoice.Contains(column) && invoice[column] is { } carried)
            {
                row[column] = carried;
            }
        }

        return row;
    }

    private static string? ValueText(Entity row, string column)
    {
        if (!row.Contains(column) || row[column] is not { } raw)
        {
            return null;
        }

        var text = raw switch
        {
            Money m => m.Value.ToString("0.00", CultureInfo.InvariantCulture),
            DateTime d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            decimal d => d.ToString(CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => raw.ToString(),
        };
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string Cap(string value) => value.Length > 4000 ? value[..4000] : value;

    internal static Guid IdOf(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));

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
        var page = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return page.Entities.FirstOrDefault();
    }

    private static ReviewTotalsDto TotalsOf(Entity invoice, InvoiceTotalsCalculation calculation) => new(
        invoice.GetAttributeValue<Money>(InvoiceTotalsService.InvoiceBilledTotal)?.Value,
        calculation.FeesTotal, calculation.ExpensesTotal, calculation.LineAdjustmentsTotal, calculation.InvoiceAdjustmentsTotal, calculation.ApprovedTotal);
}
