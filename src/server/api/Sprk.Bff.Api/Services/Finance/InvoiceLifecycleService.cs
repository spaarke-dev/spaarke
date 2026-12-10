using System.Data;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;

namespace Sprk.Bff.Api.Services.Finance;

/// <summary>
/// The invoice lifecycle states (ebilling-r1 FR-06, D-41). Business names; the Dataverse numbers live in
/// <see cref="InvoiceStatusCodes"/> and nowhere else.
/// </summary>
public enum InvoiceLifecycleStatus
{
    /// <summary>Active (statecode 0). Every new invoice starts here.</summary>
    InReview,

    /// <summary>Active (statecode 0).</summary>
    Approved,

    /// <summary>Active (statecode 0). Exported to accounts payable.</summary>
    SentToAp,

    /// <summary>Inactive (statecode 1). Final: one payment of the full approved total, never reopened.</summary>
    Paid,

    /// <summary>Inactive (statecode 1). Final: not payable, distinct from Return to Firm (D-34).</summary>
    Rejected,

    /// <summary>Inactive (statecode 1). Final: closed; an accepted resubmission is a new invoice (D-43).</summary>
    ReturnedToFirm,

    /// <summary>Inactive (statecode 1). Final.</summary>
    Cancelled,

    /// <summary>
    /// Inactive (statecode 1). Closed because a corrected invoice replaced it (task 097, model 9.1). Reached only from In Review, and left only
    /// back to In Review when the correction's commit is undone; both moves are request builders that a transaction carries
    /// (<see cref="IInvoiceLifecycleService.BuildSupersedeRequest"/>, <see cref="IInvoiceLifecycleService.BuildSupersedeUndoRequest"/>), never
    /// <see cref="IInvoiceLifecycleService.TransitionAsync"/>. Never counted in spend, never exportable, never decided.
    /// </summary>
    Superseded,
}

/// <summary>
/// The one home of the <c>sprk_invoice</c> <c>statecode</c> / <c>statuscode</c> numbers and their pairing. Values are the live dev
/// option values task 012 created (<c>scripts/ebilling/Deploy-EbillingInvoiceHeaderSchema.ps1</c>; recorded in
/// <c>docs/data-model/sprk_invoice.md</c> "Status"). In Review and Cancelled are the platform's own values 1 and 2, relabelled; the other
/// five are explicit publisher-range values (prefix 65949) so every environment gets the same numbers. Dataverse rejects a write whose
/// statecode does not own the statuscode, so the pair always travels together (see <see cref="StateCodeOf"/>).
/// </summary>
public static class InvoiceStatusCodes
{
    /// <summary>statecode of an in-flight invoice (In Review, Approved, Sent to AP).</summary>
    public const int StateActive = 0;

    /// <summary>statecode of a closed invoice (Paid, Rejected, Returned to Firm, Cancelled, Superseded).</summary>
    public const int StateInactive = 1;

    /// <summary>In Review — statecode 0 (the platform default "Active", relabelled).</summary>
    public const int InReview = 1;

    /// <summary>Approved — statecode 0.</summary>
    public const int Approved = 659490000;

    /// <summary>Sent to AP — statecode 0.</summary>
    public const int SentToAp = 659490001;

    /// <summary>Paid — statecode 1.</summary>
    public const int Paid = 659490002;

    /// <summary>Rejected — statecode 1.</summary>
    public const int Rejected = 659490003;

    /// <summary>Returned to Firm — statecode 1.</summary>
    public const int ReturnedToFirm = 659490004;

    /// <summary>Cancelled — statecode 1 (the platform default "Inactive", relabelled).</summary>
    public const int Cancelled = 2;

    /// <summary>Superseded — statecode 1 (task 088's <c>Deploy-EbillingStoredFileSchema.ps1</c> F5; set only by task 097).</summary>
    public const int Superseded = 659490005;

    /// <summary>The statuscode Dataverse stores for <paramref name="status"/>.</summary>
    public static int StatusCodeOf(InvoiceLifecycleStatus status) => status switch
    {
        InvoiceLifecycleStatus.InReview => InReview,
        InvoiceLifecycleStatus.Approved => Approved,
        InvoiceLifecycleStatus.SentToAp => SentToAp,
        InvoiceLifecycleStatus.Paid => Paid,
        InvoiceLifecycleStatus.Rejected => Rejected,
        InvoiceLifecycleStatus.ReturnedToFirm => ReturnedToFirm,
        InvoiceLifecycleStatus.Cancelled => Cancelled,
        InvoiceLifecycleStatus.Superseded => Superseded,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown invoice status."),
    };

    /// <summary>The statecode that owns <paramref name="status"/>'s statuscode.</summary>
    public static int StateCodeOf(InvoiceLifecycleStatus status) => status switch
    {
        InvoiceLifecycleStatus.InReview or InvoiceLifecycleStatus.Approved or InvoiceLifecycleStatus.SentToAp => StateActive,
        InvoiceLifecycleStatus.Paid or InvoiceLifecycleStatus.Rejected or InvoiceLifecycleStatus.ReturnedToFirm or InvoiceLifecycleStatus.Cancelled
            or InvoiceLifecycleStatus.Superseded => StateInactive,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown invoice status."),
    };

    /// <summary>Maps a stored statuscode to its status; false for a value this lifecycle does not know (fail closed).</summary>
    public static bool TryFromStatusCode(long statusCode, out InvoiceLifecycleStatus status)
    {
        switch (statusCode)
        {
            case InReview: status = InvoiceLifecycleStatus.InReview; return true;
            case Approved: status = InvoiceLifecycleStatus.Approved; return true;
            case SentToAp: status = InvoiceLifecycleStatus.SentToAp; return true;
            case Paid: status = InvoiceLifecycleStatus.Paid; return true;
            case Rejected: status = InvoiceLifecycleStatus.Rejected; return true;
            case ReturnedToFirm: status = InvoiceLifecycleStatus.ReturnedToFirm; return true;
            case Cancelled: status = InvoiceLifecycleStatus.Cancelled; return true;
            case Superseded: status = InvoiceLifecycleStatus.Superseded; return true;
            default: status = default; return false;
        }
    }
}

/// <summary>What a transition call did.</summary>
public enum InvoiceTransitionOutcome
{
    /// <summary>The invoice moved; statecode and statuscode were written.</summary>
    Transitioned,

    /// <summary>The invoice was already in the requested status; nothing was written (idempotent no-op).</summary>
    AlreadyInTarget,

    /// <summary>Nothing was written; <see cref="InvoiceTransitionResult.Reason"/> is a stable code from <see cref="InvoiceTransitionReasons"/>.</summary>
    Refused,
}

/// <summary>Stable reason codes of a refused transition. Callers map them to their own responses; the strings are a contract.</summary>
public static class InvoiceTransitionReasons
{
    /// <summary>The (current, requested) pair is not in the FR-06 matrix. This includes every move out of a final status.</summary>
    public const string NotAllowed = "invoice.transition_not_allowed";

    /// <summary>The invoice does not exist (or was deleted while the transition ran).</summary>
    public const string NotFound = "invoice.not_found";

    /// <summary>The stored statuscode is not one the lifecycle knows, so no move out of it can be judged (fail closed).</summary>
    public const string StatusUnknown = "invoice.status_unknown";

    /// <summary>Other writers changed the invoice on every attempt; nothing was written. The caller may retry.</summary>
    public const string ConcurrentChange = "invoice.concurrent_change";

    /// <summary>
    /// <see cref="IInvoiceLifecycleService.BuildInvoiceCreateRequest"/>: the requested initial status is not In Review or Rejected (D-101). Every other
    /// status is refused, because an invoice is only ever created at the start of its lifecycle (In Review) or as an automatic rejection.
    /// </summary>
    public const string InitialStatusNotAllowed = "invoice.initial_status_not_allowed";

    /// <summary>
    /// <see cref="IInvoiceLifecycleService.BuildInvoiceCreateRequest"/>: the row the caller built already carries <c>statecode</c> or <c>statuscode</c>.
    /// The lifecycle service is the only owner of those two columns (ADR-002, I-6), so a caller's value is refused, never overridden silently.
    /// </summary>
    public const string StatusSuppliedByCaller = "invoice.status_supplied_by_caller";
}

/// <summary>The result of <see cref="IInvoiceLifecycleService.BuildInvoiceCreateRequest"/>.</summary>
/// <param name="Requested">The initial status the caller asked for.</param>
/// <param name="Requests">The requests to place, in this order, in one transaction (<c>IGenericEntityService.ExecuteTransactionAsync</c>);
/// empty when refused. Today one <c>CreateRequest</c> carrying the status pair. A list (task 049 part C) so that, if Dataverse refuses a create
/// directly in Rejected live, this becomes a create (In Review) followed by a state change with no signature change for callers.</param>
/// <param name="Reason">Set only when refused; one of <see cref="InvoiceTransitionReasons"/>.</param>
public sealed record InvoiceCreateRequestResult(InvoiceLifecycleStatus Requested, IReadOnlyList<OrganizationRequest> Requests, string? Reason)
{
    /// <summary>True when <see cref="Requests"/> is not empty; a refused result has no request, so it cannot be sent by mistake.</summary>
    public bool Succeeded => Requests.Count > 0;

    internal static InvoiceCreateRequestResult Built(InvoiceLifecycleStatus requested, IReadOnlyList<OrganizationRequest> requests) =>
        new(requested, requests, null);

    internal static InvoiceCreateRequestResult Refuse(InvoiceLifecycleStatus requested, string reason) => new(requested, [], reason);
}

/// <summary>
/// The result of <see cref="IInvoiceLifecycleService.BuildSupersedeRequest"/> and <see cref="IInvoiceLifecycleService.BuildSupersedeUndoRequest"/>.
/// </summary>
/// <param name="Requested">The status the request moves the invoice to.</param>
/// <param name="Current">The status the caller read (the move's starting point).</param>
/// <param name="Request">The update to place in the caller's transaction: the status pair, conditional on the row version the caller read
/// (<c>ConcurrencyBehavior.IfRowVersionMatches</c>). Null when refused, so a refused move can never be sent by mistake.</param>
/// <param name="Reason">Set only when refused; <see cref="InvoiceTransitionReasons.NotAllowed"/>.</param>
public sealed record InvoiceTransitionRequestResult(
    InvoiceLifecycleStatus Requested,
    InvoiceLifecycleStatus Current,
    UpdateRequest? Request,
    string? Reason)
{
    /// <summary>True when <see cref="Request"/> was built.</summary>
    public bool Succeeded => Request is not null;

    internal static InvoiceTransitionRequestResult Built(InvoiceLifecycleStatus from, InvoiceLifecycleStatus to, UpdateRequest request) =>
        new(to, from, request, null);

    internal static InvoiceTransitionRequestResult Refuse(InvoiceLifecycleStatus from, InvoiceLifecycleStatus to, string reason) =>
        new(to, from, null, reason);
}

/// <summary>The result of <see cref="IInvoiceLifecycleService.TransitionAsync"/>.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Requested">The status the caller asked for.</param>
/// <param name="Current">The status read last (before the write for <see cref="InvoiceTransitionOutcome.Transitioned"/>); null when the
/// invoice was not found or its stored status is unknown.</param>
/// <param name="Reason">Set only for <see cref="InvoiceTransitionOutcome.Refused"/>; one of <see cref="InvoiceTransitionReasons"/>.</param>
public sealed record InvoiceTransitionResult(
    InvoiceTransitionOutcome Outcome,
    InvoiceLifecycleStatus Requested,
    InvoiceLifecycleStatus? Current,
    string? Reason)
{
    /// <summary>True for <see cref="InvoiceTransitionOutcome.Transitioned"/> and <see cref="InvoiceTransitionOutcome.AlreadyInTarget"/>.</summary>
    public bool Succeeded => Outcome != InvoiceTransitionOutcome.Refused;

    internal static InvoiceTransitionResult Moved(InvoiceLifecycleStatus from, InvoiceLifecycleStatus to) =>
        new(InvoiceTransitionOutcome.Transitioned, to, from, null);

    internal static InvoiceTransitionResult Already(InvoiceLifecycleStatus status) =>
        new(InvoiceTransitionOutcome.AlreadyInTarget, status, status, null);

    internal static InvoiceTransitionResult Refuse(InvoiceLifecycleStatus requested, InvoiceLifecycleStatus? current, string reason) =>
        new(InvoiceTransitionOutcome.Refused, requested, current, reason);
}

/// <summary>
/// The single server-side owner of invoice status (ADR-002, FR-06, I-6): the only code that writes <c>sprk_invoice</c>
/// <c>statecode</c> / <c>statuscode</c> after creation. Callers (approve, reject / return, send to AP, mark paid) own authorization and
/// Decision Records; this service owns only the status move.
/// </summary>
public interface IInvoiceLifecycleService
{
    /// <summary>
    /// Moves the invoice to <paramref name="target"/> if FR-06 allows it from its current status. Reads the status and row version, validates,
    /// then writes statecode + statuscode conditionally on that version; on a concurrency conflict it re-reads and re-validates, so a
    /// concurrent writer's move is never overwritten.
    /// </summary>
    Task<InvoiceTransitionResult> TransitionAsync(Guid invoiceId, InvoiceLifecycleStatus target, CancellationToken ct = default);

    /// <summary>
    /// Task 095f-2a (EB-D-236, EB-D-240): <see cref="TransitionAsync(Guid, InvoiceLifecycleStatus, CancellationToken)"/> that also writes
    /// <paramref name="decisionNote"/> to <see cref="InvoiceCorrectionNote.DecisionColumn"/> in the SAME conditional update as the status, so the
    /// note lands with its decision or not at all: a version conflict, a refusal or an invoice already in <paramref name="target"/> writes neither.
    /// </summary>
    /// <param name="invoiceId">The invoice to move.</param>
    /// <param name="target">The status to move it to.</param>
    /// <param name="decisionNote">The decision note, already checked by the caller (<see cref="InvoiceCorrectionNote.Check"/>); null writes no
    /// note column (the three-argument member passes null). A note, never an open column map: the lifecycle stays the owner of the status and
    /// writes no other caller-chosen column.</param>
    /// <param name="ct">The cancellation token.</param>
    Task<InvoiceTransitionResult> TransitionAsync(Guid invoiceId, InvoiceLifecycleStatus target, string? decisionNote, CancellationToken ct = default);

    /// <summary>
    /// Builds, without sending, the requests that create <paramref name="invoice"/> directly in <paramref name="initialStatus"/>: today one
    /// <c>CreateRequest</c> of a copy of the row with this service's <c>statecode</c> + <c>statuscode</c> pair added. The caller places the list,
    /// in order, in its transaction. Only <see cref="InvoiceLifecycleStatus.InReview"/>
    /// and <see cref="InvoiceLifecycleStatus.Rejected"/> are allowed (D-101: an invoice is created In Review, or as an automatic rejection);
    /// every other status, and a row that already carries a status column, is refused with a stable reason and no request.
    /// </summary>
    /// <remarks>
    /// Pure: no I/O and no clock, so it needs no <c>CancellationToken</c>. It returns the request rather than executing it so the caller
    /// (task 049's processor) can place the create in the same <c>ExecuteTransactionAsync</c> as the invoice's lines, approval portion and
    /// document link: the status is still owned here, but the all-or-nothing write belongs to the caller. A created invoice never passes
    /// <see cref="TransitionAsync"/>, which only moves an existing row.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="invoice"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="invoice"/> is not a <c>sprk_invoice</c> row.</exception>
    InvoiceCreateRequestResult BuildInvoiceCreateRequest(Entity invoice, InvoiceLifecycleStatus initialStatus);

    /// <summary>
    /// Task 097 (model 9.1 step 4): builds, without sending, the update that closes the invoice a correction replaces: In Review to
    /// Superseded, conditional on <paramref name="rowVersion"/> (<c>IfRowVersionMatches</c>), so an invoice approved, decided or otherwise
    /// changed since the caller read it faults the request and the caller's whole transaction rolls back. Any <paramref name="current"/>
    /// other than In Review is refused with <see cref="InvoiceTransitionReasons.NotAllowed"/> and no request.
    /// </summary>
    /// <param name="invoiceId">The invoice being replaced.</param>
    /// <param name="current">Its status, as the caller read it together with <paramref name="rowVersion"/>.</param>
    /// <param name="rowVersion">Its <c>versionnumber</c> from that same read.</param>
    /// <remarks>Pure: no I/O. The caller owns the transaction and, after it commits, the invoice's re-index (task 152).</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="rowVersion"/> is not positive (no version was read).</exception>
    InvoiceTransitionRequestResult BuildSupersedeRequest(Guid invoiceId, InvoiceLifecycleStatus current, long rowVersion);

    /// <summary>
    /// Task 097 (model 9.1 step 5): builds, without sending, the undo of <see cref="BuildSupersedeRequest"/>: Superseded back to In Review,
    /// conditional on <paramref name="rowVersion"/> (<c>IfRowVersionMatches</c>), so the reopen never overwrites a change made since the
    /// caller read the invoice. This is the only way out of Superseded. Any <paramref name="current"/> other than Superseded is refused with
    /// <see cref="InvoiceTransitionReasons.NotAllowed"/> and no request (the result's <see cref="InvoiceTransitionRequestResult.Current"/>
    /// tells a caller that finds the invoice already In Review that there is nothing to undo).
    /// </summary>
    /// <param name="invoiceId">The invoice to reopen.</param>
    /// <param name="current">Its status, as the caller read it together with <paramref name="rowVersion"/>.</param>
    /// <param name="rowVersion">Its <c>versionnumber</c> from that same read.</param>
    /// <param name="reviewDetail">
    /// 082c-2 fix round 1 (ontology D-205 writer 7, the undo): the review detail the reopened invoice's REMAINING hold reasons derive
    /// (<c>InvoiceReviewDetail.ReviewDetailOf</c>), written in the same request as the status. The close blanked it, and a reopened invoice that is
    /// still held for billing terms or a firm must say so. Null: none of the three reasons is open (the detail stays blank).
    /// </param>
    /// <remarks>Pure: no I/O. The caller owns the transaction and, after it commits, the invoice's re-index (task 152).</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="rowVersion"/> is not positive (no version was read).</exception>
    InvoiceTransitionRequestResult BuildSupersedeUndoRequest(Guid invoiceId, InvoiceLifecycleStatus current, long rowVersion, int? reviewDetail = null);
}

/// <summary>
/// <see cref="IInvoiceLifecycleService"/> over the app-only Dataverse Web API, using the conditional write
/// (<c>If-Match</c> on <c>versionnumber</c>) that <see cref="InvoiceReviewService"/> uses for document confirmation.
/// </summary>
/// <remarks>
/// FR-06 matrix: In Review to Approved, Rejected, Returned to Firm or Cancelled; Approved to Sent to AP or Cancelled; Sent to AP to Paid.
/// Anything else, including every move out of Paid, Rejected, Returned to Firm and Cancelled, is refused with
/// <see cref="InvoiceTransitionReasons.NotAllowed"/> and no write. Task 097: In Review to Superseded and its undo, Superseded to In Review,
/// are the only moves into or out of Superseded; each is a request a transaction carries (<see cref="BuildSupersedeRequest"/>,
/// <see cref="BuildSupersedeUndoRequest"/>), so <see cref="TransitionAsync"/> refuses both.
/// </remarks>
public sealed class InvoiceLifecycleService : IInvoiceLifecycleService
{
    private const string StateCode = "statecode";
    private const string StatusCode = "statuscode";

    private readonly IFieldMappingDataverseService _records;
    private readonly ILogger<InvoiceLifecycleService> _logger;
    private readonly JobSubmissionService? _jobs;
    private readonly IGenericEntityService? _entities;

    /// <param name="records">The Dataverse boundary.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="jobs">Task 152 (FR-43): enqueues the invoice's re-index after each status move. Registered in DI always; the unit-test
    /// seam leaves it null, which enqueues nothing.</param>
    /// <param name="entities">082c-2: the app-only read of whether <see cref="InvoiceReviewDetail.Column"/> exists
    /// (<see cref="ReviewDetailColumnProbe"/>). Registered in DI always; the unit-test seam leaves it null, which uses the probe's cached answer
    /// (the column is written unless it was found missing).</param>
    public InvoiceLifecycleService(
        IFieldMappingDataverseService records,
        ILogger<InvoiceLifecycleService> logger,
        JobSubmissionService? jobs = null,
        IGenericEntityService? entities = null,
        FinanceRollupService? rollup = null)
    {
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _jobs = jobs;
        _entities = entities;
        RefreshInvoiceParents = rollup is null ? null : rollup.RefreshInvoiceParentsAsync;
    }

    /// <summary>
    /// Ebilling-r1 task 199 (EB-D-274): <see cref="FinanceRollupService.RefreshInvoiceParentsAsync"/>, run after a committed Approved to
    /// Cancelled move, the one <see cref="TransitionAsync"/> move that takes an invoice out of counted spend (In Review to Approved counts
    /// only once the approve record exists, so <see cref="InvoiceApprovalService"/> refreshes after that; Approved to Sent to AP and Sent to AP
    /// to Paid stay counted; the moves out of In Review were never counted). Null (no rollup registered, or a test host): no refresh. Best
    /// effort inside; a test sets its own.
    /// </summary>
    internal Func<Guid, CancellationToken, Task>? RefreshInvoiceParents { get; init; }

    /// <summary>082c-2: whether <see cref="InvoiceReviewDetail.Column"/> exists (the process-wide probe; a test sets its own).</summary>
    internal ReviewDetailColumnProbe ReviewDetailProbe { get; init; } = ReviewDetailColumnProbe.Shared;

    /// <summary>
    /// 082c-2 (ontology D-205 writers 6 and 7; uac-r2 condition (b)): whether a move to <paramref name="target"/> also writes the review
    /// detail. Every move out of In Review writes it blank in the same write as the status, so a closed invoice never carries a hold label;
    /// the column is left out only where it does not exist yet. A move back to In Review (the supersede undo) does not blank it: the caller
    /// passes the detail the reopened invoice's remaining holds derive (fix round 1, F2; see <see cref="BuildSupersedeUndoRequest"/>).
    /// </summary>
    private static bool BlanksReviewDetail(InvoiceLifecycleStatus target) => target != InvoiceLifecycleStatus.InReview;

    /// <summary>
    /// True when FR-06 allows <see cref="TransitionAsync"/> to move from <paramref name="from"/> to <paramref name="to"/> (never for from == to).
    /// Superseded is absent on purpose: its two moves are built only as transaction requests (<see cref="IsAllowedInTransaction"/>).
    /// </summary>
    internal static bool IsAllowed(InvoiceLifecycleStatus from, InvoiceLifecycleStatus to) => (from, to) switch
    {
        (InvoiceLifecycleStatus.InReview, InvoiceLifecycleStatus.Approved) => true,
        (InvoiceLifecycleStatus.InReview, InvoiceLifecycleStatus.Rejected) => true,
        (InvoiceLifecycleStatus.InReview, InvoiceLifecycleStatus.ReturnedToFirm) => true,
        (InvoiceLifecycleStatus.InReview, InvoiceLifecycleStatus.Cancelled) => true,
        (InvoiceLifecycleStatus.Approved, InvoiceLifecycleStatus.SentToAp) => true,
        (InvoiceLifecycleStatus.Approved, InvoiceLifecycleStatus.Cancelled) => true,
        (InvoiceLifecycleStatus.SentToAp, InvoiceLifecycleStatus.Paid) => true,
        _ => false,
    };

    /// <summary>
    /// Task 097: the moves built only as requests inside a caller's transaction, conditional on the row version the caller read: a correction
    /// closes the invoice it replaces (In Review to Superseded), and the correction's undo reopens it (Superseded to In Review).
    /// </summary>
    internal static bool IsAllowedInTransaction(InvoiceLifecycleStatus from, InvoiceLifecycleStatus to) => (from, to) switch
    {
        (InvoiceLifecycleStatus.InReview, InvoiceLifecycleStatus.Superseded) => true,
        (InvoiceLifecycleStatus.Superseded, InvoiceLifecycleStatus.InReview) => true,
        _ => false,
    };

    /// <summary>The statuses an invoice may be created in (D-101): In Review, or Rejected for an automatic rejection.</summary>
    internal static bool IsAllowedInitialStatus(InvoiceLifecycleStatus status) =>
        status is InvoiceLifecycleStatus.InReview or InvoiceLifecycleStatus.Rejected;

    /// <inheritdoc />
    public InvoiceCreateRequestResult BuildInvoiceCreateRequest(Entity invoice, InvoiceLifecycleStatus initialStatus)
    {
        ArgumentNullException.ThrowIfNull(invoice);

        if (invoice.LogicalName != InvoiceReviewService.InvoiceEntity)
        {
            throw new ArgumentException(
                $"The lifecycle service creates {InvoiceReviewService.InvoiceEntity} rows only; got {invoice.LogicalName}.", nameof(invoice));
        }

        if (!IsAllowedInitialStatus(initialStatus))
        {
            _logger.LogWarning("Refused building an invoice create in status {Status}: only In Review and Rejected are allowed", initialStatus);
            return InvoiceCreateRequestResult.Refuse(initialStatus, InvoiceTransitionReasons.InitialStatusNotAllowed);
        }

        // Case-insensitive: Dataverse treats attribute names so, and a differently-cased "StatusCode" must not slip past the guard.
        if (invoice.Attributes.Keys.Any(k =>
                string.Equals(k, StateCode, StringComparison.OrdinalIgnoreCase) || string.Equals(k, StatusCode, StringComparison.OrdinalIgnoreCase)))
        {
            _logger.LogWarning("Refused building an invoice create: the row already carries a status column, which only the lifecycle service writes");
            return InvoiceCreateRequestResult.Refuse(initialStatus, InvoiceTransitionReasons.StatusSuppliedByCaller);
        }

        // A copy, so the caller's row is never changed behind its back.
        var row = new Entity(invoice.LogicalName, invoice.Id);
        foreach (var attribute in invoice.Attributes)
        {
            row[attribute.Key] = attribute.Value;
        }

        // The pair travels together: Dataverse refuses a statuscode whose statecode does not own it.
        row[StateCode] = new OptionSetValue(InvoiceStatusCodes.StateCodeOf(initialStatus));
        row[StatusCode] = new OptionSetValue(InvoiceStatusCodes.StatusCodeOf(initialStatus));

        return InvoiceCreateRequestResult.Built(initialStatus, [new CreateRequest { Target = row }]);
    }

    /// <inheritdoc />
    public InvoiceTransitionRequestResult BuildSupersedeRequest(Guid invoiceId, InvoiceLifecycleStatus current, long rowVersion) =>
        BuildConditionalTransition(invoiceId, current, InvoiceLifecycleStatus.Superseded, rowVersion);

    /// <inheritdoc />
    public InvoiceTransitionRequestResult BuildSupersedeUndoRequest(Guid invoiceId, InvoiceLifecycleStatus current, long rowVersion, int? reviewDetail = null) =>
        BuildConditionalTransition(invoiceId, current, InvoiceLifecycleStatus.InReview, rowVersion, reviewDetail);

    /// <summary>
    /// The status pair as an update conditional on <paramref name="rowVersion"/>, for one of the <see cref="IsAllowedInTransaction"/> moves.
    /// The condition is what keeps the move safe without a read here: Dataverse faults the request (and rolls back the caller's transaction)
    /// when the invoice no longer has that version, so a status read earlier is never written over.
    /// </summary>
    private InvoiceTransitionRequestResult BuildConditionalTransition(
        Guid invoiceId, InvoiceLifecycleStatus current, InvoiceLifecycleStatus target, long rowVersion, int? reviewDetail = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rowVersion);

        if (!IsAllowedInTransaction(current, target))
        {
            _logger.LogWarning(
                "Invoice {InvoiceId}: refused building the move {From} to {Target}; only In Review to Superseded and its undo are built as requests",
                invoiceId, current, target);
            return InvoiceTransitionRequestResult.Refuse(current, target, InvoiceTransitionReasons.NotAllowed);
        }

        // The pair travels together: Dataverse refuses a statuscode whose statecode does not own it.
        var row = new Entity(InvoiceReviewService.InvoiceEntity, invoiceId)
        {
            RowVersion = rowVersion.ToString(CultureInfo.InvariantCulture),
            [StateCode] = new OptionSetValue(InvoiceStatusCodes.StateCodeOf(target)),
            [StatusCode] = new OptionSetValue(InvoiceStatusCodes.StatusCodeOf(target)),
        };

        // 082c-2: Superseded closes the invoice, so its review detail goes blank in the same request (the cached answer: this builder does not
        // read; the persister probes before it builds the correction's transaction).
        if (BlanksReviewDetail(target) && ReviewDetailProbe.WriteColumn)
        {
            row[InvoiceReviewDetail.Column] = null;
        }
        else if (!BlanksReviewDetail(target) && reviewDetail is { } detail && ReviewDetailProbe.WriteColumn)
        {
            // Fix round 1 (F2, D-205 writer 7's undo): the reopened invoice shows the detail its remaining holds derive, in the status write.
            row[InvoiceReviewDetail.Column] = InvoiceReviewDetail.ValueOf(detail);
        }

        return InvoiceTransitionRequestResult.Built(
            current, target, new UpdateRequest { Target = row, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
    }

    /// <inheritdoc />
    public Task<InvoiceTransitionResult> TransitionAsync(Guid invoiceId, InvoiceLifecycleStatus target, CancellationToken ct = default) =>
        TransitionAsync(invoiceId, target, decisionNote: null, ct);

    /// <inheritdoc />
    public async Task<InvoiceTransitionResult> TransitionAsync(Guid invoiceId, InvoiceLifecycleStatus target, string? decisionNote, CancellationToken ct = default)
    {
        // Validates the target is a defined status before any read.
        var targetStatusCode = InvoiceStatusCodes.StatusCodeOf(target);
        var targetStateCode = InvoiceStatusCodes.StateCodeOf(target);
        InvoiceLifecycleStatus? lastSeen = null;

        for (var attempt = 1; attempt <= InvoiceReviewService.MaxConditionalWriteAttempts; attempt++)
        {
            var row = await _records.RetrieveRecordFieldsAsync(
                InvoiceReviewService.InvoiceEntity, invoiceId,
                new[] { StatusCode, InvoiceReviewService.VersionNumber }, ct);

            if (row.Count == 0)
            {
                _logger.LogWarning("Invoice {InvoiceId} not found; no transition to {Target}", invoiceId, target);
                return InvoiceTransitionResult.Refuse(target, null, InvoiceTransitionReasons.NotFound);
            }

            if (!TryReadLong(row, StatusCode, out var rawStatus) || !InvoiceStatusCodes.TryFromStatusCode(rawStatus, out var current))
            {
                _logger.LogError(
                    "Invoice {InvoiceId} has a statuscode the lifecycle does not know; refusing the move to {Target}", invoiceId, target);
                return InvoiceTransitionResult.Refuse(target, null, InvoiceTransitionReasons.StatusUnknown);
            }

            lastSeen = current;

            if (current == target)
            {
                _logger.LogDebug("Invoice {InvoiceId} is already {Status}; nothing written", invoiceId, target);
                return InvoiceTransitionResult.Already(target);
            }

            if (!IsAllowed(current, target))
            {
                _logger.LogWarning(
                    "Invoice {InvoiceId}: transition {From} to {Target} is not allowed by the lifecycle; nothing written",
                    invoiceId, current, target);
                return InvoiceTransitionResult.Refuse(target, current, InvoiceTransitionReasons.NotAllowed);
            }

            // Every Dataverse row has a version. Without one the write cannot be conditional, so refuse rather than overwrite blind.
            if (!TryReadLong(row, InvoiceReviewService.VersionNumber, out var version))
            {
                throw new InvalidOperationException(
                    $"The invoice's {InvoiceReviewService.VersionNumber} could not be read, so the status cannot be changed safely. Nothing was saved.");
            }

            var fields = new Dictionary<string, object?>
            {
                [StatusCode] = targetStatusCode,
                [StateCode] = targetStateCode,
            };

            // 082c-2: every TransitionAsync move leaves In Review or a later status, so the review detail goes blank in this same write.
            if (BlanksReviewDetail(target) && await WritesReviewDetailAsync(ct).ConfigureAwait(false))
            {
                fields[InvoiceReviewDetail.Column] = null;
            }

            // 095f-2a (EB-D-240): the decision note in this same conditional write, so a refused or concurrent move writes no note. Never logged.
            if (decisionNote is not null)
            {
                fields[InvoiceCorrectionNote.DecisionColumn] = decisionNote;
            }

            try
            {
                await _records.UpdateRecordFieldsIfUnchangedAsync(InvoiceReviewService.InvoiceEntity, invoiceId, fields, version, ct);
            }
            catch (DBConcurrencyException changed)
            {
                // Another writer touched the invoice (maybe moved its status): loop to re-read and re-validate.
                _logger.LogWarning(changed,
                    "Invoice {InvoiceId} changed before {Current} to {Target} was written (attempt {Attempt} of {MaxAttempts})",
                    invoiceId, current, target, attempt, InvoiceReviewService.MaxConditionalWriteAttempts);
                continue;
            }
            catch (KeyNotFoundException)
            {
                _logger.LogWarning("Invoice {InvoiceId} was deleted before its transition to {Target} was written", invoiceId, target);
                return InvoiceTransitionResult.Refuse(target, current, InvoiceTransitionReasons.NotFound);
            }

            _logger.LogInformation("Invoice {InvoiceId} moved {From} to {Target} (version {Version})", invoiceId, current, target, version);
            await EnqueueIndexAsync(invoiceId, version).ConfigureAwait(false);

            // Task 199 (EB-D-274): the status write above has committed, so the rollup's read no longer counts this invoice. Best effort: the
            // refresh logs its own faults, so the move's result is the same either way. The move has committed, so the refresh does not take
            // the caller's token (a cancellation now would turn a committed move into an exception). No verb cancels an Approved invoice
            // today; a future one calls this while it holds its own locks, so it may prefer to refresh after releasing them, as approve does.
            if (current == InvoiceLifecycleStatus.Approved && target == InvoiceLifecycleStatus.Cancelled && RefreshInvoiceParents is { } refresh)
            {
                // Guarded here too (ontology-r1 N1): best effort holds at this boundary whatever the delegate does.
                try
                {
                    await refresh(invoiceId, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Invoice {InvoiceId}: its parents' finance rollup was not refreshed after the cancel ({ExceptionType})", invoiceId, ex.GetType().Name);
                }
            }

            return InvoiceTransitionResult.Moved(current, target);
        }

        _logger.LogWarning(
            "Invoice {InvoiceId} kept changing; gave up moving it to {Target} after {MaxAttempts} attempts",
            invoiceId, target, InvoiceReviewService.MaxConditionalWriteAttempts);
        return InvoiceTransitionResult.Refuse(target, lastSeen, InvoiceTransitionReasons.ConcurrentChange);
    }

    /// <summary>
    /// Task 152 (FR-43, NFR-03): after a status move, asks for the invoice's index document to be rebuilt. The change key is the row version the
    /// move replaced: the write was conditional on it, so exactly one move owns each version and two moves never share an idempotency key
    /// (the key is the job's identity per change; duplicate detection is off on the job queues, JobQueueDuplicateDetectionOffGuardTests). Best effort: the move is already committed,
    /// so a failed enqueue is logged and never undoes or fails it; the next change re-indexes the invoice.
    /// </summary>
    private Task EnqueueIndexAsync(Guid invoiceId, long replacedVersion) =>
        InvoiceChangeJobs.TryEnqueueAsync(_jobs, _logger, invoiceId, $"v{replacedVersion.ToString(CultureInfo.InvariantCulture)}");

    private async Task<bool> WritesReviewDetailAsync(CancellationToken ct) =>
        _entities is null ? ReviewDetailProbe.WriteColumn : await ReviewDetailProbe.IsPresentAsync(_entities, _logger, ct).ConfigureAwait(false);

    private static bool TryReadLong(Dictionary<string, object?> row, string column, out long value)
    {
        value = 0;
        return row.TryGetValue(column, out var raw)
            && raw is not null
            && long.TryParse(raw.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}
