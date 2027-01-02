using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Onboarding;

namespace Spaarke.Dataverse.Bulk;

/// <summary>The caller's intent for a request's rows (FR-14).</summary>
/// <remarks>
/// Since registry contract rev. 4 the writer does NOT let the server decide create-or-update: a mandatory keyed read per chunk
/// classifies every row as Create (no stored row holds the landing key) or Update(storedRow) (a stored row of THIS batch holds
/// it) before the registry runs, in both modes. Create rows go out through <c>CreateMultiple</c>; Update rows through
/// <c>ExecuteMultiple</c> of <c>UpdateRequest</c>s with a row-version check (contract §2.7). A stored row of another batch is
/// rejected (<see cref="BulkWriteCodes.RowOwnedByOtherBatch"/>) in both modes. The mode is kept for the caller's report and
/// API stability; it no longer changes what is sent.
/// </remarks>
public enum BulkWriteMode
{
    /// <summary>The rows are expected to be new (a first load). A row this batch already wrote (a resumed run) is updated.</summary>
    Create,

    /// <summary>The rows may exist already (a re-run or delta of the same batch).</summary>
    Upsert,
}

/// <summary>
/// One row to write: its source id, its mapped columns, and what the caller answered about it (<see cref="Owner"/>,
/// <see cref="MappedCreatorId"/>).
/// </summary>
/// <param name="SourceId">The row's id in the source system; becomes <c>sprk_sourceid</c>. A missing or invalid id rejects the
/// row (<see cref="SourceKey.ValidateSourceId"/>).</param>
/// <param name="Attributes">Mapped column values as SDK values (<c>string</c>, numbers, <c>bool</c>, <c>DateTime</c>,
/// <c>Guid</c>, <c>EntityReference</c>, <c>OptionSetValue</c>, <c>OptionSetValueCollection</c>, <c>Money</c>, <c>byte[]</c>, or
/// null). Values for <see cref="LandingColumns.WriterOwned"/> columns are ignored and replaced, except that naming
/// <see cref="LandingColumns.Source"/>, blank or not, refuses the row (<see cref="BulkWriteCodes.OriginColumnRefused"/>), and so does
/// naming the Don't Monitor column (<see cref="BulkWriteCodes.DontMonitorWriterOwned"/>). A value
/// that is not supplied under FR-02 (null, or a blank string) is OMITTED from the payload, never sent as a clear. Every column here is the source's. One
/// that names <c>ownerid</c> in any form, blank or not, refuses the row, on a Create and an Update alike (contract row 1): the owner
/// is <see cref="Owner"/>.</param>
public sealed record BulkWriteRow(string? SourceId, IReadOnlyDictionary<string, object?> Attributes)
{
    /// <summary>
    /// Who owns the row: the team the Create seam binds as <c>ownerid</c>, as given. It is the caller's answer, never a column
    /// of the source, and the registry judges it as the seam's bind. A Create row without a team with an id is refused
    /// (<see cref="BulkWriteCodes.OwnerUnbound"/>). An Update never sends it. It counts in the row's etag, as the column <c>ownerid</c>.
    /// </summary>
    public EntityReference? Owner { get; init; }

    /// <summary>The <c>systemuser</c> the row's legacy creator was mapped to, on a Create and an Update alike
    /// (<see cref="Invariants.InvariantRow.MappedCreatorId"/>). It is not written and is no part of the row's etag, but it counts in
    /// the chunk's hash: a chunk the ledger recorded under another creator is changed input
    /// (<see cref="BulkWriteCodes.LedgerInputMismatch"/>). Null is "not stated"; a rule that needs it then refuses the row.</summary>
    public Guid? MappedCreatorId { get; init; }
}

/// <summary>
/// One <see cref="IBulkRecordWriter.WriteAsync"/> call: the rows of ONE table, for one batch (design §7.2).
/// </summary>
public sealed record BulkWriteRequest
{
    /// <summary>The table logical name. It must be registered in the invariant registry.</summary>
    public required string Table { get; init; }

    /// <summary>The rows, in source order. Within one call the LAST row with a given landing key wins; earlier ones are
    /// <see cref="BulkWriteRowStatus.Skipped"/> with <see cref="BulkWriteCodes.DuplicateKey"/>.</summary>
    public required IReadOnlyList<BulkWriteRow> Rows { get; init; }

    /// <summary>Create or upsert.</summary>
    public required BulkWriteMode Mode { get; init; }

    /// <summary>The import batch; stamped as the <c>sprk_importbatch</c> lookup and the ledger's key. Not empty.</summary>
    public required Guid BatchId { get; init; }

    /// <summary>The registered source system id; stamped as <c>sprk_sourcesystem</c> (<see cref="SourceKey.ValidateSourceSystem"/>).</summary>
    public required string SourceSystem { get; init; }

    /// <summary>When the source rows were extracted; stamped as <c>sprk_sourceasof</c> (UTC). The default value is refused.</summary>
    public required DateTimeOffset SourceAsOf { get; init; }

    /// <summary>The writer's identity profile (design §9.4), passed to the invariant registry.</summary>
    public required string IdentityProfile { get; init; }

    /// <summary>The person who approved the batch (FR-03), passed to the invariant registry. Not empty.</summary>
    public required Guid ApproverSystemUserId { get; init; }

    /// <summary>The <c>systemuser</c> the writer's client runs as (<see cref="Invariants.InvariantWriteContext.LoadingIdentityId"/>).
    /// Null is "not stated"; a rule that needs it then refuses the row.</summary>
    public Guid? LoadingIdentityId { get; init; }

    /// <summary>The approved mapping version, when there is one.</summary>
    public string? MappingVersion { get; init; }

    /// <summary>
    /// The batch's approved trigger policy (spaarke-data-onboarding-r1 task 044), or null: then no row is stamped. With it, a row that
    /// the policy stamps (<see cref="ImportTriggerPolicy.DecideDontMonitorStamp"/>) is created with the Don't Monitor flag. Such a row is
    /// only ever created: when its record is already there, nothing of the row is sent. So only the call that creates the rows gives
    /// the policy; a later pass without it updates the rows once the ledger key holds the pass (task 037). That it is the approved policy is
    /// the caller's check; its hash is part of every chunk's hash and is stated in <see cref="BulkWriteResult.TriggerPolicyHash"/>.
    /// </summary>
    public ImportTriggerPolicy? TriggerPolicy { get; init; }

    /// <summary>The caller's correlation id, written to the writer's log lines (NFR-09).</summary>
    public string? CorrelationId { get; init; }

    /// <summary>Per-call options; null uses the registered <see cref="BulkWriterOptions"/>. Validated the same way.</summary>
    public BulkWriterOptions? Options { get; init; }
}
