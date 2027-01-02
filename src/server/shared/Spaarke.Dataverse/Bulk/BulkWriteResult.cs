using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Bulk;

/// <summary>What became of one input row of a <see cref="IBulkRecordWriter.WriteAsync"/> call.</summary>
public enum BulkWriteRowStatus
{
    /// <summary>Dataverse confirmed it created the row.</summary>
    Created,

    /// <summary>Dataverse confirmed it updated the row (an upsert matched the landing key).</summary>
    Updated,

    /// <summary>The writer or the invariant registry refused the row; it was never sent (FR-09, FR-14). Also a row whose Update
    /// failed its row-version check (<see cref="BulkWriteCodes.ConcurrentEdit"/>): Dataverse wrote nothing.</summary>
    Rejected,

    /// <summary>The row was sent and not written, or Dataverse did not confirm it (see <see cref="BulkWriteRowResult.Code"/>).</summary>
    Failed,

    /// <summary>The row needed no send: an earlier duplicate of a later row, its chunk is complete in the ledger, or its record already holds
    /// what it would write (<see cref="BulkWriteCodes.NothingToWrite"/>, <see cref="BulkWriteCodes.WrittenRowRefused"/>).</summary>
    Skipped,
}

/// <summary>
/// One input row's outcome.
/// </summary>
/// <param name="InputIndex">The row's position in <see cref="BulkWriteRequest.Rows"/>.</param>
/// <param name="SourceId">The row's source id as given (so a caller can report a bad row by name).</param>
/// <param name="Status">What became of it.</param>
/// <param name="Id">The record id Dataverse returned for a created or updated row, or that of the record a row was found to match.</param>
/// <param name="Code">A stable code (<see cref="BulkWriteCodes"/>, an invariant code <c>invariant.*</c>, or a
/// <see cref="BulkFaultCodes"/> value) for every status but Created and Updated.</param>
/// <param name="Column">The column at fault as it is shown (<see cref="ShownColumnName"/>), when known.</param>
/// <param name="Reason">An explanation. It may quote row values: callers store it with the batch report and never log it
/// (NFR-07).</param>
/// <param name="ErrorCode">Dataverse's own error code for a faulted row.</param>
public sealed record BulkWriteRowResult(
    int InputIndex,
    string? SourceId,
    BulkWriteRowStatus Status,
    Guid? Id = null,
    string? Code = null,
    string? Column = null,
    string? Reason = null,
    int? ErrorCode = null)
{
    private readonly string? _column = ShownColumnName.Of(Column);

    /// <summary>The column at fault as it is shown, when known. It may come from the source row, so it is never the raw key.</summary>
    public string? Column
    {
        get => _column;
        init => _column = ShownColumnName.Of(value);
    }

    /// <summary>For a <see cref="BulkWriteRowStatus.Rejected"/> row and a <see cref="BulkWriteCodes.WrittenRowRefused"/> one, whether the refusal is
    /// lasting: the source row alone causes it, so the same row is refused again whatever else changes. False for every other refusal and
    /// status: the row can be loaded once the cause is put right. A chunk with a refusal that is not lasting is not recorded, so the next run
    /// judges it again.</summary>
    public bool IsLasting { get; init; }

    /// <summary>For a <see cref="BulkWriteCodes.WrittenRowRefused"/> row, the code of the rule that refuses it; otherwise null.</summary>
    public string? RefusalCode { get; init; }

    /// <summary>True when the record this batch created for the row is confirmed to carry the Don't Monitor stamp: Dataverse confirmed the
    /// create that carried it, or the record was read back with it.</summary>
    public bool IsDontMonitorStamped { get; init; }
}

/// <summary>
/// Pacing and failure facts for one call (NFR-09): ids, counts, codes and durations only.
/// </summary>
public sealed record BulkWriteMetrics
{
    /// <summary>Chunks the deduplicated, key-valid rows were split into.</summary>
    public int ChunkCount { get; init; }

    /// <summary>Chunks the ledger already held as complete, so not sent.</summary>
    public int ChunksSkippedFromLedger { get; init; }

    /// <summary>Chunks recorded in the ledger as complete by this call.</summary>
    public int ChunksRecorded { get; init; }

    /// <summary>Chunks that ended with at least one row unconfirmed (not recorded; resent on the next run).</summary>
    public int ChunksIncomplete { get; init; }

    /// <summary>Requests sent to Dataverse (each resend counts).</summary>
    public int Requests { get; init; }

    /// <summary>Requests that failed as a whole and were split or sent row by row.</summary>
    public int FailedRequests { get; init; }

    /// <summary><c>ExecuteMultiple</c> continue-on-error requests sent.</summary>
    public int ExecuteMultipleRequests { get; init; }

    /// <summary>True when the table did not support the bulk message and the writer fell back to <c>ExecuteMultiple</c>.</summary>
    public bool FellBackToExecuteMultiple { get; init; }

    /// <summary>Service-protection refusals (HTTP 429 / SDK throttle faults) that reached the writer.</summary>
    public int ThrottleCount { get; init; }

    /// <summary>Keyed reads of stored rows (one per pending chunk, plus one per unknown-outcome reconciliation).</summary>
    public int KeyedReads { get; init; }

    /// <summary>Total time the writer waited on <c>Retry-After</c>.</summary>
    public TimeSpan RetryAfterTotal { get; init; }

    /// <summary>The first DOP hint the writer adopted; null when the server gave none.</summary>
    public int? InitialDopHint { get; init; }

    /// <summary>The concurrency cap in force at the end (the hint, lowered by options).</summary>
    public int FinalDopCap { get; init; }

    /// <summary>Wall time of the call, from the writer's <see cref="TimeProvider"/>.</summary>
    public TimeSpan Elapsed { get; init; }
}

/// <summary>
/// The result of one <see cref="IBulkRecordWriter.WriteAsync"/> call: one row result per input row, in input order.
/// </summary>
public sealed record BulkWriteResult
{
    /// <summary>One result per input row; <c>Rows[i].InputIndex == i</c>.</summary>
    public required IReadOnlyList<BulkWriteRowResult> Rows { get; init; }

    /// <summary>Pacing and failure facts.</summary>
    public required BulkWriteMetrics Metrics { get; init; }

    /// <summary>The hash of the trigger policy the rows were stamped under (<see cref="BulkWriteRequest.TriggerPolicy"/>); null without
    /// one.</summary>
    public string? TriggerPolicyHash { get; init; }

    /// <summary>
    /// Records the batch created for the request's rows, in this call or in any run before it, as the ledger names them
    /// (<see cref="IBulkWriteLedger.ReadCreatedAsync"/>): each once, also one that is gone by now. So the last result for a request holds its
    /// whole count, whatever earlier runs did or returned; results of several runs or rounds of the same rows are never added up. 0 on a later
    /// pass, which creates nothing and leaves the count to the first. <see cref="CreatedCount"/> is this call's part only.
    /// </summary>
    public int BatchCreatedCount { get; init; }

    /// <summary>The records of <see cref="BatchCreatedCount"/> that are confirmed to carry the Don't Monitor stamp, counted the same
    /// way.</summary>
    public int DontMonitorStampedCount { get; init; }

    /// <summary>Rows Dataverse confirmed created.</summary>
    public int CreatedCount => Count(BulkWriteRowStatus.Created);

    /// <summary>Rows Dataverse confirmed updated.</summary>
    public int UpdatedCount => Count(BulkWriteRowStatus.Updated);

    /// <summary>Rows refused before any send.</summary>
    public int RejectedCount => Count(BulkWriteRowStatus.Rejected);

    /// <summary>Rows sent and not written or not confirmed.</summary>
    public int FailedCount => Count(BulkWriteRowStatus.Failed);

    /// <summary>Rows not sent because they were duplicates, already complete in the ledger, or already written.</summary>
    public int SkippedCount => Count(BulkWriteRowStatus.Skipped);

    /// <summary>Rows this call changed in Dataverse (created plus updated). A re-run of a loaded batch reports 0 (NFR-05).</summary>
    public int ChangedCount => CreatedCount + UpdatedCount;

    private int Count(BulkWriteRowStatus status) => Rows.Count(r => r.Status == status);
}

/// <summary>Stable codes the writer returns or refuses with. Callers branch on these, never on a message.</summary>
public static class BulkWriteCodes
{
    /// <summary>The invariant registry has no entry for the table (contract §2.4); the whole request is refused before any I/O.</summary>
    public const string TableUnregistered = "onboarding.table_unregistered";

    /// <summary>The table is not in the BFF's record-table list (<c>RecordTableRules.All</c>, answered through the registry seam);
    /// the whole request is refused before any I/O (contract §2.8 "Tables").</summary>
    public const string TableNotARecordTable = "onboarding.table_not_record_table";

    /// <summary>The table is <c>GenericCreateRefused</c> (a writer-only table such as Signal or Decision Record); the whole request is
    /// refused before any I/O (contract §2.8 "Tables").</summary>
    public const string TableGenericCreateRefused = "onboarding.table_generic_create_refused";

    /// <summary>The registry knows the table, but a rule a load needs is not registered yet
    /// (<c>RecordTableAdmission.RulesIncomplete</c>); the whole request is refused before any I/O.</summary>
    public const string TableRulesIncomplete = "onboarding.table_rules_incomplete";

    /// <summary>Whether the writer's identity can read the table's field-secured columns could not be established (the grants could
    /// not be read); nothing is sent and nothing is recorded, so the next run asks again.</summary>
    public const string SecuredColumnReadUnknown = "onboarding.secured_column_read_unknown";

    /// <summary>The request's import batch row (<c>sprk_importbatch</c>) does not exist; nothing is sent, so no chunk is recorded
    /// against a batch every row would fault on.</summary>
    public const string ImportBatchMissing = "onboarding.import_batch_missing";

    /// <summary>spaarke-data-onboarding-r1 036c item (i): the request's import batch is not Loading (<c>sprk_batchstatus</c>); nothing is
    /// sent and nothing is recorded. Rows land only on a batch the Approved-to-Loading move admitted.</summary>
    public const string ImportBatchNotLoading = "onboarding.import_batch_not_loading";

    /// <summary>The keyed read could not decide Create or Update for the row (the read failed, two stored rows hold the key, or the
    /// stored row has no row version). Rejected, never sent; its chunk is not recorded, so the next run reads it again (contract
    /// §2.1 rev. 4).</summary>
    public const string OperationUndecided = "onboarding.operation_undecided";

    /// <summary>The stored row changed after the keyed read (the row-version check failed): rejected, never retried blindly; its
    /// chunk is not recorded, so the next run reads it again (contract §2.7).</summary>
    public const string ConcurrentEdit = "onboarding.concurrent_edit";

    /// <summary>The stored row holding the landing key was written by a different import batch (or by none): a batch writes only its
    /// own source keys, so the row is rejected, never overwritten (contract §2.7 landing-key ownership). Its chunk is not recorded, because
    /// the stored row is the cause.</summary>
    public const string RowOwnedByOtherBatch = "onboarding.row_owned_by_other_batch";

    /// <summary>The ledger names a record this batch created for the row, and the keyed read says for certain that the record no longer stands
    /// under the row's key. Something else took it away, so it is never created again and nothing of the row is sent
    /// (<see cref="BulkWriteRowResult.Id"/> is the record the ledger names). Not lasting: the stored state is the cause, so every run reads and
    /// reports the row again, and loads it once its record is back. A read that failed, or did not read the key columns, is
    /// <see cref="OperationUndecided"/>.</summary>
    public const string CreatedRecordGone = "onboarding.created_record_gone";

    /// <summary>A record stands under the row's key and carries this batch's id, but it is not known to be this batch's own create: its
    /// <c>createdby</c> is another than <see cref="BulkWriteRequest.LoadingIdentityId"/> or could not be read, or the request states no identity. The
    /// ledger does not name it, nothing of the row is sent and the record is not recorded as created. Not lasting: the record, a grant or the
    /// call is the cause, so the next run reads the row again. Rejected; Failed when this call sent a create that may have landed.</summary>
    public const string RowNotOwnCreate = "onboarding.row_not_own_create";

    /// <summary>A later pass has a row whose record is not there. A later pass creates nothing, so nothing is sent for the row. Its chunk is not
    /// recorded, because the record may be created by a first pass.</summary>
    public const string RowMissing = "onboarding.row_missing";

    /// <summary>On a later pass the record of this batch has another source than the row, or spells it in another way: nothing is sent.</summary>
    public const string RowOfOtherSource = "onboarding.row_of_other_source";

    /// <summary>On a later pass the identity cannot read a stored column the row is decided by: a landing column, or a column the row fills. The
    /// record is not known to be this batch's, or the column not known to be empty, so nothing is sent.</summary>
    public const string StoredColumnUnread = "onboarding.stored_column_unread";

    /// <summary>On a later pass the record holds another value in a column the row fills. A later pass overwrites nothing, so nothing of the
    /// row is sent; a person looks at it. Its chunk is not recorded, because the stored record is the cause.</summary>
    public const string StoredValueDiffers = "onboarding.stored_value_differs";

    /// <summary>The record of this batch already holds what the row would write: nothing was sent, and the row is done.</summary>
    public const string NothingToWrite = "onboarding.nothing_to_write";

    /// <summary>The record of this batch already holds what the row would write, and a rule of this release refuses the row
    /// (<see cref="BulkWriteRowResult.RefusalCode"/>, with its column and reason). Nothing was sent and the record stays as it is; a person looks at
    /// it. The row is written, so it is Skipped and the ledger never lists it as unwritten. When the refusal is lasting the row is done;
    /// otherwise its chunk is not recorded, and the next run judges it again.</summary>
    public const string WrittenRowRefused = "onboarding.written_row_refused";

    /// <summary>A row of a later pass names a column that <see cref="BulkWriteRequest.DeferredColumns"/> does not; the whole request is refused
    /// before any I/O.</summary>
    public const string ColumnNotDeferred = "onboarding.column_not_deferred";

    /// <summary>A row of a later pass gives a column something other than a lookup by record id: a value of another kind, a lookup by alternate
    /// key, or a lookup with an empty id. The whole request is refused before any I/O.</summary>
    public const string DeferredValueNotALookup = "onboarding.deferred_value_not_a_lookup";

    /// <summary>A column is to be filled by a later pass that only the first pass may write (<see cref="DeferredColumnRule"/>). The mapping does
    /// not load, and the writer refuses the whole request before any I/O.</summary>
    public const string DeferredColumnRefused = "onboarding.deferred_column_refused";

    /// <summary>A column is to be filled by a later pass that the batch's trigger policy tests (in a mapping: may test). The policy decides from
    /// the row as it is created. The mapping does not load, and the writer refuses the whole request before any send.</summary>
    public const string DeferredPolicyColumnRefused = "onboarding.deferred_policy_column_refused";

    /// <summary>A later pass could not read which columns the batch's trigger policy tests: the stored policy is not readable, or is not the
    /// approved one. The whole request is refused before any send.</summary>
    public const string TriggerPolicyUnread = "onboarding.trigger_policy_unread";

    /// <summary>A first pass over a table whose rows take the Don't Monitor stamp, or one that names deferred columns, gives no trigger policy and
    /// does not state that none applies; the whole request is refused before any I/O.</summary>
    public const string TriggerPolicyUnstated = "onboarding.trigger_policy_unstated";

    /// <summary>The request gives a trigger policy and states that none applies; the whole request is refused before any I/O.</summary>
    public const string TriggerPolicyContradicted = "onboarding.trigger_policy_contradicted";

    /// <summary>A later pass gives a trigger policy or states that none applies; only a first pass does. The whole request is refused before any
    /// I/O.</summary>
    public const string TriggerPolicyOnLaterPass = "onboarding.trigger_policy_on_later_pass";

    /// <summary>A mapping asks to update a matched record of a table whose records a load never updates by a match
    /// (<see cref="RecordInvariants.NeverUpdatedByAMatch"/>); the mapping does not load.</summary>
    public const string MatchUpdateRefused = "onboarding.match_update_refused";

    /// <summary>The row is filed under a row of the same call. Every row is judged before the first is sent, so its parent is judged as
    /// it was before this call: rejected, never sent. Load the parent's level in an earlier call. The chunk is not recorded, because
    /// the refusal is about the call and not about the row.</summary>
    public const string ParentInSameCall = "onboarding.parent_in_same_call";

    /// <summary>A Create row with no <see cref="BulkWriteRow.Owner"/>, or one that is not a team with an id: the Create seam refuses it and never sends it (contract §2.8; until task
    /// 015's batch owner route exists, every Create row is refused this way). Its chunk is not recorded, because the owner is not a value of the source.</summary>
    public const string OwnerUnbound = "onboarding.owner_unbound";

    /// <summary>The row's caller columns, or the invariant registry's derived values, name an ownership column a load never writes
    /// (<c>owningbusinessunit</c>, <c>owningteam</c>, <c>owninguser</c> or <c>sprk_securitybu</c>, compared case-insensitively),
    /// on a Create or an Update: the row is rejected, never silently stripped, and never sent (contract §2.7, §2.8).</summary>
    public const string OwnershipColumnRefused = "onboarding.ownership_column_refused";

    /// <summary>The row's caller columns, or the invariant registry's derived values, name the origin column <c>sprk_source</c>
    /// (<see cref="LandingColumns.Source"/>, in any letter case; a null or blank value too), on any table: only the writer sets the
    /// origin, so the row is rejected, never silently stripped, and never sent. Lasting when the source row names it.</summary>
    public const string OriginColumnRefused = "onboarding.origin_column_refused";

    /// <summary>On a table that takes the origin stamp, the stored row holding the landing key has another origin than the one this
    /// writer stamps on a create, or none: rejected, and nothing of the row is written; the stored origin is never filled in. Not
    /// lasting: the cause is the stored record. An origin the identity cannot read is <see cref="DerivationConflict"/> instead.</summary>
    public const string StoredOriginDiffers = "onboarding.stored_origin_differs";

    /// <summary>The row's caller columns, or the invariant registry's derived values, name the Don't Monitor column, in any letter case and
    /// with any value (a null or blank one too), on any table: only the writer sets it, so the row is rejected and never sent. Lasting when
    /// the source row names it.</summary>
    public const string DontMonitorWriterOwned = "dont-monitor-writer-owned";

    /// <summary>The trigger policy has a Don't Monitor rule for a table whose rows never take the stamp
    /// (<see cref="LandingColumns.MonitoringStampTables"/>); the whole request is refused before any I/O.</summary>
    public const string DontMonitorTableRefused = "dont-monitor-table-refused";

    /// <summary>A column the trigger policy tests holds a value the policy cannot be asked about: a type without a code, a lookup without an
    /// id, a lookup that the policy's <c>codeColumns</c> does not name, or one whose reference row has no text. Whether the row is stamped is not
    /// known, so the whole request is refused before any write.</summary>
    public const string DontMonitorFactUnreadable = "dont-monitor-fact-unreadable";

    /// <summary>A row that is created with the stamp has a record of this batch already, and that record does not carry the stamp, could not
    /// be read for it, or was written from other source values. Nothing is sent and the record stays as it is; a person looks at it. Its
    /// chunk is not recorded, because the stored record is the cause.</summary>
    public const string DontMonitorStoredStateDiffers = "dont-monitor-stored-state-differs";

    /// <summary>Field security refused the create of a row that carries the stamp: the identity may not set that column, or another
    /// secured column of the row. The row is not written and is never sent without the stamp. Its chunk is not recorded, so the next run sends the row
    /// again, with the stamp.</summary>
    public const string DontMonitorFieldSecurityRefused = "dont-monitor-field-security-refused";

    /// <summary>The ledger holds a chunk whose hash differs from the one recomputed from this input; nothing is sent.</summary>
    public const string LedgerInputMismatch = "ledger-input-mismatch";

    /// <summary>The table has a <c>sprk_source</c> column whose metadata does not list the Migration value; nothing is sent.</summary>
    public const string SourceOptionMissing = "source-option-missing";

    /// <summary>The row's source id is missing, blank or longer than 100 characters.</summary>
    public const string SourceIdInvalid = "sourceid-invalid";

    /// <summary>The row's source id contains a character that breaks access by key.</summary>
    public const string SourceIdReservedCharacter = "sourceid-reserved-character";

    /// <summary>The request's source system is missing, blank, longer than 50 characters, or not a code of <c>[a-z0-9-]</c>.</summary>
    public const string SourceSystemInvalid = "sourcesystem-invalid";

    /// <summary>The request's source system contains a character that breaks access by key.</summary>
    public const string SourceSystemReservedCharacter = "sourcesystem-reserved-character";

    /// <summary>A column value is of a type the writer cannot hash into <c>sprk_sourceetag</c>.</summary>
    public const string ValueUnsupported = "row-value-unsupported";

    /// <summary>A later row in the same call has the same landing key; this one was not sent.</summary>
    public const string DuplicateKey = "duplicate-key";

    /// <summary>The row's chunk is complete in the ledger; it was not resent.</summary>
    public const string LedgerCompleted = "ledger-completed";

    /// <summary>The registry proposed a value for a column the row supplied (or, on Update, the stored row holds), for
    /// <c>ownerid</c>, or for a writer-owned column; the row is refused. Also the answer for any column whose stored value the
    /// identity cannot read, the stored origin of an Update included (<see cref="StoredOriginDiffers"/>).</summary>
    public const string DerivationConflict = "invariant-derivation-conflict";
}

/// <summary>
/// A whole-request refusal before any row was sent: a table the registry does not admit, an invalid source system, a ledger
/// mismatch, a missing Migration option, a missing import batch. <see cref="Code"/> is a <see cref="BulkWriteCodes"/> value.
/// </summary>
public sealed class BulkWriteRefusedException : Exception
{
    /// <summary>Creates the refusal.</summary>
    public BulkWriteRefusedException(string code, string message) : base(message)
    {
        Code = code;
    }

    /// <summary>The stable refusal code.</summary>
    public string Code { get; }
}
