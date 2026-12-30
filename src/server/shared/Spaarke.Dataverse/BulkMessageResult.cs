namespace Spaarke.Dataverse;

/// <summary>Optional parameters of a Dataverse write request.</summary>
public static class WriteRequestParameters
{
    /// <summary>
    /// With the value true Dataverse starts no cloud flow for the write. It needs no privilege, skips no plug-in, workflow or business rule,
    /// and does not reach what a plug-in writes itself.
    /// </summary>
    public const string SuppressFlows = "SuppressCallbackRegistrationExpanderJob";
}

/// <summary>
/// What became of one input row of a bulk primitive (<see cref="IGenericEntityService.CreateMultipleAsync"/>,
/// <see cref="IGenericEntityService.UpsertMultipleAsync"/>, <see cref="IGenericEntityService.ExecuteMultipleContinueOnErrorAsync"/>).
/// </summary>
public enum BulkRowOutcomeKind
{
    /// <summary>Dataverse confirmed it created the row.</summary>
    Created,

    /// <summary>Dataverse confirmed it updated an existing row.</summary>
    Updated,

    /// <summary>The row was not written, or Dataverse did not confirm it was (see <see cref="BulkRowOutcome.FaultCode"/>).</summary>
    Failed,

    /// <summary>Dataverse never ran the row: the request was refused before it executed (service protection), or Dataverse
    /// returned no response for it inside a continue-on-error batch.</summary>
    NotSent,
}

/// <summary>
/// One input row's outcome, at the row's zero-based <see cref="Index"/> in the payload.
/// </summary>
/// <param name="Index">The row's position in the input payload.</param>
/// <param name="Kind">What became of it.</param>
/// <param name="Id">The record id Dataverse returned for a <see cref="BulkRowOutcomeKind.Created"/> or
/// <see cref="BulkRowOutcomeKind.Updated"/> row; null otherwise. A <see cref="Guid"/> value, so it has no brace or case form
/// (ADR-044 applies when a caller turns it into a string).</param>
/// <param name="FaultCode">For a <see cref="BulkRowOutcomeKind.Failed"/> or <see cref="BulkRowOutcomeKind.NotSent"/> row, one of the
/// stable <see cref="BulkFaultCodes"/>; null otherwise.</param>
/// <param name="ErrorCode">Dataverse's own error code (<c>OrganizationServiceFault.ErrorCode</c>) when a fault carried one.</param>
/// <param name="Message">Dataverse's fault text (or this library's explanation when there was no fault). It may quote row values;
/// callers decide where it is stored and never log it (NFR-07).</param>
public sealed record BulkRowOutcome(
    int Index,
    BulkRowOutcomeKind Kind,
    Guid? Id = null,
    string? FaultCode = null,
    int? ErrorCode = null,
    string? Message = null);

/// <summary>
/// Stable codes a <see cref="BulkRowOutcome"/> carries when a row did not succeed. Callers branch on these, never on the message.
/// </summary>
public static class BulkFaultCodes
{
    /// <summary>A standard-table <c>CreateMultiple</c> / <c>UpsertMultiple</c> faulted. Dataverse rolls the whole request back, so
    /// no row of it was applied (<see cref="BulkMessageResult.RequestRolledBack"/> is true).</summary>
    public const string BulkRequestFaulted = "bulk-request-faulted";

    /// <summary>The table does not support this bulk message (some core tables, such as Account or Contact, lack
    /// <c>CreateMultiple</c> / <c>UpdateMultiple</c>). Nothing was applied; the caller falls back to <c>ExecuteMultiple</c>.</summary>
    public const string MessageNotSupported = "bulk-message-not-supported";

    /// <summary>Dataverse refused the request under a service protection limit after the SDK's own retries; nothing ran. The
    /// wait Dataverse asked for is in <see cref="BulkMessageResult.RetryAfterWaits"/>.</summary>
    public const string Throttled = "service-protection-throttled";

    /// <summary>One request inside a continue-on-error <c>ExecuteMultiple</c> faulted; the other rows carry their own outcomes.</summary>
    public const string RowFaulted = "row-faulted";

    /// <summary>A continue-on-error <c>ExecuteMultiple</c> returned no response for this row, so it did not run.</summary>
    public const string NoResponse = "no-response";

    /// <summary>The request failed without a Dataverse fault (a timeout, a dropped connection), a non-transactional request faulted
    /// as a whole, or a success response could not be matched to the rows. Dataverse may or may not have applied the row: the caller
    /// must reconcile it (by key) before retrying a create.</summary>
    public const string OutcomeUnknown = "outcome-unknown";
}

/// <summary>
/// The result of ONE bulk primitive request: one <see cref="BulkRowOutcome"/> per input row in input order, plus the throttling
/// and parallelism facts the caller (the bulk writer, task 014) needs to pace itself (NFR-09).
/// </summary>
/// <remarks>
/// A row is <see cref="BulkRowOutcomeKind.Created"/> or <see cref="BulkRowOutcomeKind.Updated"/> only when Dataverse confirmed it in a
/// success response; a row is never reported written on inference.
/// </remarks>
public sealed record BulkMessageResult
{
    /// <summary>The Dataverse message sent: <c>CreateMultiple</c>, <c>UpsertMultiple</c> or <c>ExecuteMultiple</c>.</summary>
    public required string MessageName { get; init; }

    /// <summary>The table every row targets.</summary>
    public required string EntityLogicalName { get; init; }

    /// <summary>One outcome per input row, in input order (<c>Rows[i].Index == i</c>).</summary>
    public required IReadOnlyList<BulkRowOutcome> Rows { get; init; }

    /// <summary>True when Dataverse confirms the whole request was rolled back or refused before it ran, so NO row was applied: a
    /// standard-table bulk fault, an unsupported-message fault. False for a success, a throttle refusal (nothing ran either; see
    /// <see cref="BulkFaultCodes.Throttled"/>), a continue-on-error batch, and an unknown outcome.</summary>
    public bool RequestRolledBack { get; init; }

    /// <summary>True when the caller cannot tell from Dataverse's answer whether some rows were applied (every such row is
    /// <see cref="BulkRowOutcomeKind.Failed"/> with <see cref="BulkFaultCodes.OutcomeUnknown"/>).</summary>
    public bool OutcomeUnknown { get; init; }

    /// <summary>The request-level stable code (<see cref="BulkFaultCodes"/>) when the request as a whole did not succeed; null for a
    /// success, including a continue-on-error batch in which single rows faulted.</summary>
    public string? RequestFaultCode { get; init; }

    /// <summary>The request's round trip as this client measured it, including any throttle pause the SDK took inside the call.
    /// Dataverse's own execution time is not exposed by the SDK (<c>Microsoft.PowerPlatform.Dataverse.Client</c> 1.2.26).</summary>
    public TimeSpan Elapsed { get; init; }

    /// <summary>The <c>Retry-After</c> waits Dataverse returned on service protection faults that reached this call (after the SDK's
    /// built-in retries). Waits the SDK absorbed silently inside its own retry are not exposed by SDK 1.2.26 and are not counted;
    /// a caller that must count every 429 runs its bulk client with the SDK retry off.</summary>
    public IReadOnlyList<TimeSpan> RetryAfterWaits { get; init; } = [];

    /// <summary>The sum of <see cref="RetryAfterWaits"/>.</summary>
    public TimeSpan RetryAfterTotal => RetryAfterWaits.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait);

    /// <summary>The server's recommended degree of parallelism (<c>ServiceClient.RecommendedDegreesOfParallelism</c>, the
    /// <c>x-ms-dop-hint</c> header) read after the request; null when it was not available.</summary>
    public int? RecommendedDegreesOfParallelism { get; init; }

    /// <summary>Rows Dataverse confirmed created.</summary>
    public int CreatedCount => Rows.Count(r => r.Kind == BulkRowOutcomeKind.Created);

    /// <summary>Rows Dataverse confirmed updated.</summary>
    public int UpdatedCount => Rows.Count(r => r.Kind == BulkRowOutcomeKind.Updated);

    /// <summary>Rows not written or not confirmed.</summary>
    public int FailedCount => Rows.Count(r => r.Kind == BulkRowOutcomeKind.Failed);

    /// <summary>Rows Dataverse never ran.</summary>
    public int NotSentCount => Rows.Count(r => r.Kind == BulkRowOutcomeKind.NotSent);
}
