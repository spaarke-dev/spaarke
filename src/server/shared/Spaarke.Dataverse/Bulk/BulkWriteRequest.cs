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
    /// <summary>The rows are expected to be new (a first load). A row this batch already wrote (a resumed run) is skipped when its content is
    /// unchanged (<see cref="BulkWriteCodes.NothingToWrite"/>) and updated when it is not.</summary>
    Create,

    /// <summary>The rows may exist already (a re-run or delta of the same batch).</summary>
    Upsert,
}

/// <summary>Which pass over a table's rows a call is. It comes from the load plan.</summary>
public enum BulkWritePass
{
    /// <summary>The pass that creates the rows, with everything that files them.</summary>
    First,

    /// <summary>A pass that fills columns of rows the first pass created: lookups whose records were not there yet. It creates nothing,
    /// overwrites nothing and writes no landing column, owner, creator or stamp.</summary>
    Later,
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

    /// <summary>
    /// The pass. On <see cref="BulkWritePass.Later"/> every row names <see cref="DeferredColumns"/> only (another column refuses the call,
    /// <see cref="BulkWriteCodes.ColumnNotDeferred"/>) and gives each as a lookup by record id or not at all (another value refuses the call,
    /// <see cref="BulkWriteCodes.DeferredValueNotALookup"/>). Its record is there, of this batch and this source, and each column is sent only
    /// where the record holds nothing: the same record there is done, another value refuses the row
    /// (<see cref="BulkWriteCodes.StoredValueDiffers"/>).
    /// </summary>
    public required BulkWritePass Pass { get; init; }

    /// <summary>The level of the rows among the rows of their own table, 0 and up: a row stands on a higher level than the row it is filed under,
    /// and the levels are loaded in order. With <see cref="Pass"/> it is part of the ledger's key and of every chunk's hash.</summary>
    public required int Level { get; init; }

    /// <summary>The round of the batch's load, 0 and up, a part of the ledger's key. A resumed load keeps its round: what the ledger holds
    /// complete is not loaded again. A higher round loads the same rows again on purpose, with the same or with changed content; the records
    /// the batch created stay known across rounds.</summary>
    public required int Round { get; init; }

    /// <summary>The release of the checks that judge the rows, as the caller's own program states it. Not blank. A recorded chunk with rows that
    /// were not written holds only under the release that judged it (<see cref="BulkWriteLedgerEntry"/>).</summary>
    public required string ChecksVersion { get; init; }

    /// <summary>
    /// The columns the first pass leaves to a later one. A later pass names every column of its rows here. A first pass may name them, so that
    /// a column no later pass can fill is refused before the rows are there; it then says which trigger policy applies or that none does
    /// (<see cref="BulkWriteCodes.TriggerPolicyUnstated"/>), on every table. Each is judged by <see cref="DeferredColumnRule"/>
    /// (<see cref="BulkWriteCodes.DeferredColumnRefused"/>) and by the batch's trigger policy, which may not test one
    /// (<see cref="BulkWriteCodes.DeferredPolicyColumnRefused"/>).
    /// </summary>
    public IReadOnlyCollection<string> DeferredColumns { get; init; } = [];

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
    /// only ever created: when its record is already there, nothing of the row is sent. So only a first pass takes the policy. On a table whose
    /// rows take the stamp (<see cref="LandingColumns.MonitoringStampTables"/>), and on any table when it names
    /// <see cref="DeferredColumns"/>, a first pass gives either the policy or <see cref="NoTriggerPolicyApplies"/>, never neither. That it is
    /// the approved policy is the caller's check; its hash is part of every chunk's hash and is stated in
    /// <see cref="BulkWriteResult.TriggerPolicyHash"/>.
    /// </summary>
    public ImportTriggerPolicy? TriggerPolicy { get; init; }

    /// <summary>The caller's statement that the batch has no trigger policy. Never together with <see cref="TriggerPolicy"/>, and never on a
    /// later pass.</summary>
    public bool NoTriggerPolicyApplies { get; init; }

    /// <summary>The caller's correlation id, written to the writer's log lines (NFR-09).</summary>
    public string? CorrelationId { get; init; }

    /// <summary>Per-call options; null uses the registered <see cref="BulkWriterOptions"/>. Validated the same way.</summary>
    public BulkWriterOptions? Options { get; init; }
}
