using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;

namespace Spaarke.Dataverse.Bulk;

/// <summary>
/// The validate-then-bulk-write path (FR-14, design §7.2; spaarke-data-onboarding-r1 task 014). One call writes the rows of one
/// table for one batch.
/// </summary>
/// <remarks>
/// <para><b>Order of work.</b></para>
/// <list type="number">
/// <item>Refuse a table the registry does not admit (unregistered, not in <c>RecordTableRules.All</c>, or
/// <c>GenericCreateRefused</c>; contract §2.4, §2.8), an invalid source system, a request without a <c>SourceAsOf</c> and one whose
/// pass, trigger policy and columns do not fit together (<see cref="PassRefusal"/>), before any I/O.</item>
/// <item>Per row: validate the source id (<see cref="SourceKey"/>); among rows with the same landing key keep the LAST in input
/// order (the earlier ones are Skipped <see cref="BulkWriteCodes.DuplicateKey"/>); reject a row that names an ownership column
/// (<see cref="BulkWriteCodes.OwnershipColumnRefused"/>), the origin column <c>sprk_source</c>
/// (<see cref="BulkWriteCodes.OriginColumnRefused"/>) or the Don't Monitor column
/// (<see cref="BulkWriteCodes.DontMonitorWriterOwned"/>); drop caller values for the other writer-owned columns and every value that
/// is not supplied under FR-02 (null or blank: omitted, never sent as a clear); compute <c>sprk_sourceetag</c>; ask the request's
/// trigger policy, when it has one, whether the row is created with the Don't Monitor stamp.</item>
/// <item>Sort by key and cut into chunks of <see cref="BulkWriterOptions.ChunkSize"/>. A chunk's id is its index; its hash covers
/// the pass, the level, the source system, the trigger policy's hash and each row's key, etag and mapped creator, so the same input always gives the same chunks.</item>
/// <item>Read the ledger of this pass, level and round. A recorded chunk whose hash differs from the recomputed one refuses the call
/// (<see cref="BulkWriteCodes.LedgerInputMismatch"/>), whichever release of the checks recorded it; a matching one is not resent (its rows are
/// Skipped <see cref="BulkWriteCodes.LedgerCompleted"/>), unless it has unwritten rows and was judged by another release of the checks
/// (<see cref="BulkWriteRequest.ChecksVersion"/>): then it is judged again. When nothing is left, the call returns without sending
/// anything.</item>
/// <item>Read the table's column metadata once (is <c>sprk_source</c> stamped?) and check the import batch row exists
/// (<see cref="BulkWriteCodes.ImportBatchMissing"/>).</item>
/// <item>Per pending chunk, the <b>mandatory keyed read</b> (contract §2.1 rev. 4): each row becomes Create (no stored row holds
/// its key) or Update(storedRow) (a stored row of THIS batch holds it). A stored row of another batch is rejected
/// (<see cref="BulkWriteCodes.RowOwnedByOtherBatch"/>, §2.7); a row whose stored state cannot be read is rejected
/// (<see cref="BulkWriteCodes.OperationUndecided"/>). Where the table takes the origin stamp, a stored row must hold the origin
/// this writer stamps: another one, or none, rejects the row (<see cref="BulkWriteCodes.StoredOriginDiffers"/>), and an origin the
/// identity cannot read is never taken as none. A stored row of this batch that is not known to be its own create rejects the row too
/// (<see cref="BulkWriteCodes.RowNotOwnCreate"/>). The stamp is written by a create only. The Create target is built only by the owner seam
/// <see cref="BuildCreateTarget"/>, which refuses a row with no <see cref="BulkWriteRow.Owner"/>; the Update target only by
/// <see cref="BuildUpdateTarget"/>, which never sets <c>ownerid</c> (§2.8). Every pending chunk is read before any row is judged,
/// so a row filed under another row of this call is rejected (<see cref="BulkWriteCodes.ParentInSameCall"/>) whichever chunk holds
/// that one.</item>
/// <item>Run EVERY classified row through <see cref="IRecordInvariantRegistry"/> before the first send. Rejected rows are returned
/// and never sent. Only that step creates the <see cref="RegistryClearedChunk"/> every send method requires (send guard,
/// <c>BulkRecordWriterSendGuardTests</c>).</item>
/// <item>Send the chunks in parallel, never more requests at once than the server's DOP hint (re-read every
/// <see cref="BulkWriterOptions.DopRefreshInterval"/>); honour <c>Retry-After</c>. Create rows: <c>CreateMultiple</c>, halved on
/// a rolled-back fault down to <see cref="BulkWriterOptions.MinSplitSize"/>, then <c>ExecuteMultiple</c> continue-on-error
/// (also the fallback for a table without the bulk message). Update rows: <c>ExecuteMultiple</c> of <c>UpdateRequest</c>s with
/// <see cref="ConcurrencyBehavior.IfRowVersionMatches"/> on the keyed read's row version (§2.7): <c>UpsertMultiple</c> has no
/// concurrency setting and <c>UpdateMultiple</c>'s is request-wide (one conflict would roll back the whole request without
/// naming the row), so the check is carried per row only by <c>UpdateRequest</c>. A conflict is rejected
/// <see cref="BulkWriteCodes.ConcurrentEdit"/>, never retried blindly.</item>
/// <item>Record a chunk in the ledger only when every row of it has a lasting outcome (see <see cref="IsConfirmed"/>): a refusal that
/// is not lasting (<see cref="BulkWriteRowResult.IsLasting"/>), a row fault that is not known to lie in the row's own data
/// (<see cref="DataverseServiceClientImpl.RowDataErrorCodes"/>) or an unknown outcome leaves the chunk unrecorded.
/// The next run reads it again instead of replaying a failure: the rows this run wrote are found by their landing key, never created
/// twice, and skipped when their content is unchanged (updated when it is not); the others are judged again.</item>
/// </list>
/// <para><b>Created records (task 037).</b> Every record this batch created is named in the ledger before its chunk is finished: after each
/// confirmed create, and when a keyed read finds one the ledger does not name yet (<see cref="OwnCreateFound"/>). A row whose created record no
/// longer stands under its key is refused (<see cref="BulkWriteCodes.CreatedRecordGone"/>) and never created again. An update of a record the
/// ledger names says so to the registry (<see cref="InvariantRow.CreatedByBatchId"/>). The totals of a result are counted from these
/// records.</para>
/// <para><b>Unknown outcomes are read, never assumed (K4, review F2).</b> A create whose outcome is unknown (a lost reply, or a
/// duplicate-key fault: an earlier attempt may have created the row) is resolved by a keyed read: a stored row carrying this
/// batch's <c>sprk_importbatch</c> and the row's source key, created by the loading identity, is reported Created; any other is refused; an
/// absent one is created once more.</para>
/// <para><b>A later pass (task 037)</b> fills lookups, each given by record id, of records the first pass created, and nothing else. Its rows are never
/// created: a row whose record is not there, is not of this batch and source, or cannot be told to be, is refused. A column is sent only where the record
/// holds nothing, on the row version that was read (<see cref="LaterOutcome"/>), and no landing column, owner or stamp goes with it. After a
/// version conflict the record is read once more: a value that is there by then is done, or refused when it is another one. Every rule of the
/// registry judges the row as on any update.</para>
/// <para><b>A row that is written already.</b> On a first pass a record of this batch with the row's own <c>sprk_sourceetag</c>, for which the
/// registry derives nothing, is not sent again (<see cref="BulkWriteCodes.NothingToWrite"/>), whichever level and chunk the row stands in now.
/// A row that one release of the checks wrote stays written: a rule that refuses it now is stated
/// (<see cref="BulkWriteCodes.WrittenRowRefused"/>), and the row is never unwritten in the ledger.</para>
/// <para><b>The Don't Monitor stamp (task 044).</b> Only <see cref="CreateTargetOf"/> sets the column, so it goes out with a create, a
/// message that fails when the record exists, and on every resend of one. It is this writer's alone: contract row 1 refuses the column on
/// every row it judges, so the registry judges the row without it. When a stamped row's record is already there, nothing of the row is
/// sent: a record of this batch that carries the stamp is reported Created, anything else is listed
/// (<see cref="StampedRowAlreadyThere"/>). A row counts as stamped only when Dataverse confirmed the create or the record was read back.
/// When a rule for the stamp tests a lookup of the policy's <c>codeColumns</c>, the texts of the rows it points to are read once for the
/// request, before anything else (<see cref="DontMonitorStamp.ReadTextsAsync"/>).</para>
/// <para><b>ADR-002.</b> The writer sends no bypass parameter, skips no invariant, and has no option to do either. It never
/// branches on a table name (FR-11), except to refuse a policy that stamps a table outside
/// <see cref="LandingColumns.MonitoringStampTables"/>.</para>
/// <para><b>Logs</b> carry ids, counts, codes, durations, the DOP cap and throttle facts only: never a column value, a source
/// id, a registry reason or a Dataverse fault text (NFR-07, NFR-09).</para>
/// </remarks>
public sealed class BulkRecordWriter : IBulkRecordWriter
{
    /// <summary>The wait used when a service-protection fault carries no <c>Retry-After</c>.</summary>
    internal static readonly TimeSpan FallbackRetryAfter = TimeSpan.FromSeconds(5);

    /// <summary>The owner column the Create seam binds and the Update builder never sets.</summary>
    internal const string OwnerColumn = "ownerid";

    /// <summary>
    /// The ownership columns a load never writes, compared case-insensitively (contract §2.7, §2.8; uac-r2 review round 1). A row
    /// whose caller columns, or whose registry-derived values, name one is REJECTED <see cref="BulkWriteCodes.OwnershipColumnRefused"/>,
    /// never silently dropped: Dataverse derives the owning business unit, team and user from <c>ownerid</c>, and the Secure
    /// Record business unit (<c>sprk_securitybu</c>) is the Repair pass's alone. <c>ownerid</c> itself is not listed: contract
    /// row 1 refuses a source column that names it, the Create seam binds <see cref="BulkWriteRow.Owner"/>, and the Update builder
    /// never sets it.
    /// </summary>
    internal static readonly IReadOnlySet<string> OwnershipColumns = new HashSet<string>(
        Invariants.RecordColumnSets.OwnerColumns
            .Where(column => !string.Equals(column, OwnerColumn, StringComparison.OrdinalIgnoreCase))
            .Append("sprk_securitybu"),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>The user Dataverse says created a record.</summary>
    private const string CreatedByColumn = "createdby";

    /// <summary><c>ConcurrencyVersionMismatch</c> (0x80060882): the stored row's version differs from the one sent.</summary>
    internal const int ConcurrencyVersionMismatchErrorCode = -2147088254;

    /// <summary>The faults of a write that sets a field-secured column without the permission for it, as Microsoft's list of Dataverse error
    /// codes names them: <c>AttributePrivilegeCreateIsMissing</c>, <c>AttributePermissionUpdateIsMissingDuringShare</c>,
    /// <c>AttributePermissionUpdateIsMissingDuringUpdate</c> and <c>AttributePermissionIsMissing</c>.</summary>
    internal static readonly IReadOnlySet<int> SecuredColumnWriteErrorCodes = new[]
    {
        unchecked((int)0x8004F502), unchecked((int)0x8004F503), unchecked((int)0x8004F507), unchecked((int)0x80048D37),
    }.ToFrozenSet();

    /// <summary>The batch's trigger policy and its approved hash.</summary>
    private static readonly string[] PolicyColumns =
        [Onboarding.ImportBatchStore.TriggerPolicyColumn, Onboarding.ImportBatchStore.TriggerPolicyHashColumn];

    private readonly IGenericEntityService _entities;
    private readonly IRecordInvariantRegistry _registry;
    private readonly IBulkWriteLedger _ledger;
    private readonly BulkWriterOptions _options;
    private readonly ILogger<BulkRecordWriter> _logger;
    private readonly TimeProvider _time;

    /// <summary>
    /// Creates the writer. The entity service, the registry and the ledger come from the caller; there is no default for any of
    /// them (a writer without a registry cannot exist).
    /// </summary>
    public BulkRecordWriter(
        IGenericEntityService entities,
        IRecordInvariantRegistry registry,
        IBulkWriteLedger ledger,
        IOptions<BulkWriterOptions> options,
        ILogger<BulkRecordWriter> logger,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _entities = entities;
        _registry = registry;
        _ledger = ledger;
        _options = options.Value ?? throw new ArgumentException("Options value is required.", nameof(options));
        BulkWriterOptionsValidator.ThrowIfInvalid(_options);
        _logger = logger;
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<BulkWriteResult> WriteAsync(BulkWriteRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var options = (request.Options ?? _options).Copy();
        BulkWriterOptionsValidator.ThrowIfInvalid(options);
        ValidateRequestShape(request);

        var table = request.Table;
        if (AdmissionRefusal(_registry.GetTableAdmission(table)) is { } admissionCode)
        {
            _logger.LogWarning(
                "[BULK-WRITER] Refused {Table} batch {BatchId}: {Code} (correlation {CorrelationId})",
                table, request.BatchId, admissionCode, request.CorrelationId);
            throw new BulkWriteRefusedException(
                admissionCode, $"The invariant registry does not admit table '{table}' to the bulk writer ({admissionCode}).");
        }

        if (SourceKey.ValidateSourceSystem(request.SourceSystem) is { } sourceSystemCode)
        {
            throw new BulkWriteRefusedException(sourceSystemCode, "The request's source system is not a valid landing-key value.");
        }

        if (PassRefusal(request) is { } passRefusal)
        {
            throw Refused(request, passRefusal.Code, passRefusal.Why);
        }

        if (request.TriggerPolicy is { } policy && DontMonitorStamp.AsksForAnotherTable(policy, TableInPolicy(request)))
        {
            _logger.LogWarning(
                "[BULK-WRITER] Refused {Table} batch {BatchId}: {Code} (correlation {CorrelationId})",
                table, request.BatchId, BulkWriteCodes.DontMonitorTableRefused, request.CorrelationId);
            throw new BulkWriteRefusedException(
                BulkWriteCodes.DontMonitorTableRefused,
                $"The trigger policy has a Don't Monitor rule for table '{table}', whose rows never take the stamp; nothing was sent.");
        }

        var started = _time.GetTimestamp();
        var run = new RunContext(request, options, new DegreeOfParallelismGate(options.MaxDegreeOfParallelism, options.DopRefreshInterval, _time));

        var texts = await DontMonitorStamp.ReadTextsAsync(_entities, request.TriggerPolicy, TableInPolicy(request), request.Rows, ct).ConfigureAwait(false);
        var chunks = PlanChunks(run, texts);
        if (!run.IsLaterPass) // a later pass creates nothing, and its own checks decide every row
        {
            foreach (var created in await _ledger.ReadCreatedAsync(request.BatchId, table, ct).ConfigureAwait(false))
            {
                run.Created[created.SourceId] = created;
            }
        }

        await SkipLedgerCompletedChunksAsync(run, chunks, ct).ConfigureAwait(false);
        var pending = chunks.Where(c => !c.CompleteInLedger).ToList();

        _logger.LogInformation(
            "[BULK-WRITER] Write {Table} batch {BatchId} mode {Mode} pass {Pass} level {Level} round {Round}: {RowCount} rows, {ChunkCount} chunks, {PendingChunks} pending, " +
            "{LedgerChunks} complete in ledger (correlation {CorrelationId})",
            table, request.BatchId, request.Mode, request.Pass, request.Level, request.Round, request.Rows.Count, chunks.Count, pending.Count,
            chunks.Count - pending.Count, request.CorrelationId);

        if (pending.Count > 0)
        {
            var columns = await _entities.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
            run.StampSource = ReadSourceStamp(run, columns);
            await EnsureImportBatchExistsAsync(run, ct).ConfigureAwait(false);
            run.BatchReleased = false; // the status just read is Loading, which comes before every release
            run.Read = await ReadableColumnsAsync(run, table, columns.Values, ct).ConfigureAwait(false);

            // Every pending chunk is read by key and through the registry before the first send: a registry fault fails the call
            // with nothing sent. All are read first, so which records this call writes is known before a row is judged.
            foreach (var chunk in pending)
            {
                await ReadAndClassifyAsync(run, chunk, ct).ConfigureAwait(false);
            }

            run.Writes = RowsOfThisCall.Of(run, pending);
            var cleared = new List<RegistryClearedChunk>(pending.Count);
            foreach (var chunk in pending)
            {
                cleared.Add(await EvaluateChunkAsync(run, chunk, ct).ConfigureAwait(false));
            }

            // Kept for the staging ledger's audit trail (task 037); since rev. 4 the keyed read, not this marker, decides how a
            // resumed run sends.
            var firstStart = await _ledger.MarkStartedAsync(request.BatchId, table, request.Pass, request.Level, request.Round, ct).ConfigureAwait(false);
            run.Resumed = run.LedgerHadEntries || !firstStart;
            await SendChunksAsync(run, cleared, ct).ConfigureAwait(false);
        }

        var result = BuildResult(run, chunks, _time.GetElapsedTime(started));
        var metrics = result.Metrics;
        _logger.LogInformation(
            "[BULK-WRITER] Done {Table} batch {BatchId} (resumed {Resumed}): {CreatedCount} created, {UpdatedCount} updated, " +
            "{RejectedCount} rejected, {FailedCount} failed, {SkippedCount} skipped; of all runs {BatchCreatedCount} created, " +
            "{StampedCount} stamped Don't Monitor; " +
            "{Requests} requests, {FailedRequests} failed requests, " +
            "{ExecuteMultipleRequests} ExecuteMultiple, fallback {FellBack}, {ThrottleCount} throttled, retry-after {RetryAfterMs} ms, " +
            "DOP hint {InitialDopHint} cap {FinalDopCap}, {ChunksRecorded} chunks recorded, {ChunksIncomplete} incomplete in {ElapsedMs} ms " +
            "(correlation {CorrelationId})",
            table, request.BatchId, run.Resumed, result.CreatedCount, result.UpdatedCount, result.RejectedCount, result.FailedCount,
            result.SkippedCount, result.BatchCreatedCount, result.DontMonitorStampedCount, metrics.Requests, metrics.FailedRequests, metrics.ExecuteMultipleRequests,
            metrics.FellBackToExecuteMultiple, metrics.ThrottleCount, (long)metrics.RetryAfterTotal.TotalMilliseconds,
            metrics.InitialDopHint, metrics.FinalDopCap, metrics.ChunksRecorded, metrics.ChunksIncomplete,
            (long)metrics.Elapsed.TotalMilliseconds, request.CorrelationId);

        return result;
    }

    /// <summary>Pure: the refusal code for a registry admission answer, or null when the table is admitted (contract §2.4, §2.8).</summary>
    internal static string? AdmissionRefusal(RecordTableAdmission admission) => admission switch
    {
        RecordTableAdmission.Admitted => null,
        RecordTableAdmission.NotARecordTable => BulkWriteCodes.TableNotARecordTable,
        RecordTableAdmission.GenericCreateRefused => BulkWriteCodes.TableGenericCreateRefused,
        RecordTableAdmission.RulesIncomplete => BulkWriteCodes.TableRulesIncomplete,
        _ => BulkWriteCodes.TableUnregistered,
    };

    /// <summary>
    /// Pure: why the request's pass, trigger policy and columns do not fit together, or null. A first pass over a table whose rows take the
    /// Don't Monitor stamp, and a first pass that names deferred columns, says which policy applies or that none does; a later pass says
    /// neither. Every deferred column is one a later pass may fill (<see cref="DeferredColumnRule"/>), and the rows of a later pass name no
    /// other column and give each as a lookup by record id, or not at all.
    /// </summary>
    private static (string Code, string Why)? PassRefusal(BulkWriteRequest request)
    {
        var table = request.Table;
        var hasPolicy = request.TriggerPolicy is not null;
        if (request.Pass == BulkWritePass.Later && (hasPolicy || request.NoTriggerPolicyApplies))
        {
            return (BulkWriteCodes.TriggerPolicyOnLaterPass, "A later pass gives no trigger policy and states nothing about one.");
        }

        if (hasPolicy && request.NoTriggerPolicyApplies)
        {
            return (BulkWriteCodes.TriggerPolicyContradicted, "The request gives a trigger policy and states that none applies.");
        }

        if (request.Pass == BulkWritePass.First && !hasPolicy && !request.NoTriggerPolicyApplies
            && (request.DeferredColumns.Count > 0 || LandingColumns.MonitoringStampTables.Contains(table)))
        {
            return (BulkWriteCodes.TriggerPolicyUnstated, $"The first pass over '{table}' gives the batch's trigger policy or states that none applies.");
        }

        if (request.DeferredColumns.FirstOrDefault(column => DeferredColumnRule.Refuses(table, column)) is { } refused)
        {
            return (BulkWriteCodes.DeferredColumnRefused, $"The column '{table}.{ShownColumnName.Of(refused)}' is written by the first pass or not at all.");
        }

        if (request.TriggerPolicy is { } policy && DeferredColumnRule.FirstTestedBy(policy, table, request.DeferredColumns) is { } tested)
        {
            return (BulkWriteCodes.DeferredPolicyColumnRefused, $"The batch's trigger policy tests '{table}.{tested}', so the first pass writes it.");
        }

        if (request.Pass == BulkWritePass.Later)
        {
            var deferred = request.DeferredColumns.ToHashSet(StringComparer.Ordinal);
            if (request.Rows.SelectMany(row => row.Attributes.Keys).Where(name => !deferred.Contains(name)).Order(StringComparer.Ordinal).FirstOrDefault()
                is { } other)
            {
                return (BulkWriteCodes.ColumnNotDeferred, $"The column '{ShownColumnName.Of(other)}' is not one of the deferred columns of '{table}'.");
            }

            if (request.Rows.SelectMany(row => row.Attributes).Where(given => RowSupply.IsSupplied(given.Value) && !IsLookupById(given.Value))
                    .Select(given => given.Key).Order(StringComparer.Ordinal).FirstOrDefault() is { } wrong)
            {
                return (BulkWriteCodes.DeferredValueNotALookup, $"The column '{table}.{ShownColumnName.Of(wrong)}' takes a lookup given by its record id.");
            }
        }

        return null;
    }

    /// <summary>A lookup that names its record by id alone, which is the only value a later pass takes.</summary>
    private static bool IsLookupById(object? value) => value is EntityReference { KeyAttributes.Count: 0 } lookup && lookup.Id != Guid.Empty;

    /// <summary>The refusal of the whole request, once it is in the log.</summary>
    private BulkWriteRefusedException Refused(BulkWriteRequest request, string code, string why)
    {
        _logger.LogWarning(
            "[BULK-WRITER] Refused {Table} batch {BatchId} pass {Pass} level {Level}: {Code} (correlation {CorrelationId})",
            request.Table, request.BatchId, request.Pass, request.Level, code, request.CorrelationId);
        return new BulkWriteRefusedException(code, why + " Nothing was sent.");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Planning: key validation, duplicates, etag, chunks (pure apart from the run's outcome array)
    // ---------------------------------------------------------------------------------------------------------------------------

    private static void ValidateRequestShape(BulkWriteRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Table, nameof(request.Table));
        ArgumentNullException.ThrowIfNull(request.Rows, nameof(request.Rows));
        ArgumentException.ThrowIfNullOrWhiteSpace(request.IdentityProfile, nameof(request.IdentityProfile));

        if (request.BatchId == Guid.Empty)
        {
            throw new ArgumentException("A batch id is required.", nameof(request));
        }

        if (request.ApproverSystemUserId == Guid.Empty)
        {
            throw new ArgumentException("The batch approver is required (FR-03).", nameof(request));
        }

        if (request.SourceAsOf == default)
        {
            // A default (0001-01-01) would be stamped as sprk_sourceasof on every row and read later as "extracted at the epoch".
            throw new ArgumentException("The source extraction time (SourceAsOf) is required.", nameof(request));
        }

        if (!Enum.IsDefined(request.Mode))
        {
            throw new ArgumentException("Unknown write mode.", nameof(request));
        }

        if (!Enum.IsDefined(request.Pass))
        {
            throw new ArgumentException("Unknown pass.", nameof(request));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(request.Level, nameof(request.Level));
        ArgumentOutOfRangeException.ThrowIfNegative(request.Round, nameof(request.Round));
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ChecksVersion, nameof(request.ChecksVersion));
        if (request.DeferredColumns is null || request.DeferredColumns.Any(column => column is null))
        {
            throw new ArgumentException("The deferred columns are a list of names.", nameof(request));
        }

        for (var i = 0; i < request.Rows.Count; i++)
        {
            if (request.Rows[i] is null || request.Rows[i].Attributes is null)
            {
                throw new ArgumentException($"Row {i} is null or has no attributes.", nameof(request));
            }
        }
    }

    private static string TableInPolicy(BulkWriteRequest request) =>
        request.TriggerPolicy is { } policy ? DontMonitorStamp.TableOf(policy, request.Table) : request.Table;

    private static List<ChunkPlan> PlanChunks(RunContext run, ReferenceTexts texts)
    {
        var rows = run.Request.Rows;

        // 1. Source ids. 2. Last occurrence of a key wins (Dataverse's key match is case-insensitive).
        var lastIndexByKey = new Dictionary<string, int>(SourceKey.Comparer);
        for (var i = 0; i < rows.Count; i++)
        {
            var sourceId = rows[i].SourceId;
            if (SourceKey.ValidateSourceId(sourceId) is { } code)
            {
                run.Outcomes[i] = new BulkWriteRowResult(i, sourceId, BulkWriteRowStatus.Rejected, Code: code, Column: LandingColumns.SourceId) { IsLasting = true };
                continue;
            }

            if (lastIndexByKey.TryGetValue(sourceId!, out var earlier))
            {
                run.Outcomes[earlier] = new BulkWriteRowResult(
                    earlier, rows[earlier].SourceId, BulkWriteRowStatus.Skipped, Code: BulkWriteCodes.DuplicateKey, Column: LandingColumns.SourceId);
            }

            lastIndexByKey[sourceId!] = i;
        }

        // 3. Writer-owned columns dropped, and every value that is not supplied (FR-02: null or blank is "not supplied", so it is
        //    omitted, never sent as a clear of a stored value); etag over what is left and the row's owner. A column of the source
        //    that names the owner is set apart, a blank one too: it is never sent, and contract row 1 refuses the row for it.
        var prepared = new List<PreparedRow>(lastIndexByKey.Count);
        foreach (var index in lastIndexByKey.Values)
        {
            var row = rows[index];
            if (OwnershipColumnOf(row.Attributes.Keys) is { } ownershipColumn)
            {
                // Named at all (even with a null value) is a mapping error: rejected, never dropped (uac-r2 review round 1).
                run.Outcomes[index] = new BulkWriteRowResult(
                    index, row.SourceId, BulkWriteRowStatus.Rejected, Code: BulkWriteCodes.OwnershipColumnRefused, Column: ownershipColumn)
                {
                    IsLasting = true,
                };
                continue;
            }

            if (OriginColumnOf(row.Attributes.Keys) is { } originColumn)
            {
                // Named at all, as above: the origin is the writer's alone, whether or not this table takes the stamp.
                run.Outcomes[index] = new BulkWriteRowResult(
                    index, row.SourceId, BulkWriteRowStatus.Rejected, Code: BulkWriteCodes.OriginColumnRefused, Column: originColumn)
                {
                    IsLasting = true,
                };
                continue;
            }

            if (DontMonitorStamp.NamedIn(row.Attributes.Keys) is { } stampColumn)
            {
                run.Outcomes[index] = new BulkWriteRowResult(
                    index, row.SourceId, BulkWriteRowStatus.Rejected, Code: BulkWriteCodes.DontMonitorWriterOwned, Column: stampColumn)
                {
                    IsLasting = true,
                };
                continue;
            }

            var attributes = new Dictionary<string, object?>(StringComparer.Ordinal);
            var sourceNamesOwner = false;
            foreach (var (name, value) in row.Attributes)
            {
                if (Invariants.ServerOwnedColumnsCheck.NamesOwner(name))
                {
                    sourceNamesOwner = true;
                }
                else if (!LandingColumns.WriterOwned.Contains(name) && RowSupply.IsSupplied(value))
                {
                    attributes[name] = value;
                }
            }

            if (!TryComputeEtag(attributes, row.Owner, out var etag, out var badColumn))
            {
                run.Outcomes[index] = new BulkWriteRowResult(
                    index, row.SourceId, BulkWriteRowStatus.Rejected, Code: BulkWriteCodes.ValueUnsupported, Column: badColumn)
                {
                    IsLasting = true,
                };
                continue;
            }

            prepared.Add(new PreparedRow(index, row.SourceId!, etag, attributes)
            {
                SourceNamesOwner = sourceNamesOwner,
                MappedCreatorId = row.MappedCreatorId,
                Supplied = attributes.ToFrozenDictionary(StringComparer.Ordinal),
                StampDontMonitor = run.Request.TriggerPolicy is { } policy
                    && DontMonitorStamp.IsDecidedFor(policy, TableInPolicy(run.Request), attributes, texts),
            });
        }

        // 4. Ordinal key order (independent of culture data, so the same input always gives the same chunks), then chunks.
        prepared.Sort((a, b) => string.CompareOrdinal(a.SourceId, b.SourceId));

        var chunks = new List<ChunkPlan>();
        for (var start = 0; start < prepared.Count; start += run.Options.ChunkSize)
        {
            var chunkRows = prepared.GetRange(start, Math.Min(run.Options.ChunkSize, prepared.Count - start));
            var index = chunks.Count;
            chunks.Add(new ChunkPlan(index, ChunkIdOf(index), ComputeChunkHash(run.Request, chunkRows), chunkRows));
        }

        return chunks;
    }

    /// <summary>Pure: the first (ordinal order) of <paramref name="columns"/> that is an <see cref="OwnershipColumns"/> member, or null.</summary>
    internal static string? OwnershipColumnOf(IEnumerable<string> columns) =>
        columns.Where(OwnershipColumns.Contains).Order(StringComparer.Ordinal).FirstOrDefault();

    /// <summary>Pure: the first (ordinal order) of <paramref name="columns"/> that names the origin column
    /// (<see cref="LandingColumns.Source"/>) in any form (normalised and trimmed, as for the owner), or null.</summary>
    internal static string? OriginColumnOf(IEnumerable<string> columns) =>
        columns.Where(c => string.Equals(Invariants.ServerOwnedColumnRule.NormalizeColumn(c).Trim(), LandingColumns.Source, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).FirstOrDefault();

    /// <summary>Pure: a chunk id the staging store accepts (<c>^[a-z0-9][a-z0-9_-]{0,79}$</c>).</summary>
    internal static string ChunkIdOf(int index) => "c" + index.ToString("D6", CultureInfo.InvariantCulture);

    /// <summary>
    /// Pure: SHA-256 (hex) over the request's pass, level and source system, its trigger policy's hash when there is one, and each row's key and etag, in order.
    /// What decides a row's outcome and is not in its etag is added to that row's etag here: its mapped creator, and that its source names the owner. A row with neither adds
    /// nothing. So a refusal the ledger recorded is never replayed for a row whose creator was mapped, or whose owner column was
    /// taken out, since.
    /// </summary>
    internal static string ComputeChunkHash(BulkWriteRequest request, IReadOnlyList<PreparedRow> rows)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendField(hash, "pass:" + request.Pass);
        AppendField(hash, "level:" + request.Level.ToString(CultureInfo.InvariantCulture));
        AppendField(hash, request.SourceSystem);
        if (request.TriggerPolicy?.Hash is { } policyHash)
        {
            AppendField(hash, "policy:" + policyHash);
        }

        foreach (var row in rows)
        {
            AppendField(hash, row.SourceId);
            AppendField(hash, row.Etag
                + (row.MappedCreatorId is { } creator ? "|creator:" + creator.ToString("D") : string.Empty)
                + (row.SourceNamesOwner ? "|source-owner" : string.Empty));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>
    /// Pure: <c>sprk_sourceetag</c>, SHA-256 (hex, 64 characters) over the mapped column names and values in ordinal name order,
    /// with the row's owner, when it has one, as the column <c>ownerid</c>.
    /// False (with the column) when a value is of a type that has no canonical form here.
    /// </summary>
    internal static bool TryComputeEtag(
        IReadOnlyDictionary<string, object?> attributes, EntityReference? owner, out string etag, out string? badColumn)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var hashed = owner is null ? attributes : attributes.Append(KeyValuePair.Create(OwnerColumn, (object?)owner));
        foreach (var (name, value) in hashed.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            var canonical = Canonical(value);
            if (canonical is null)
            {
                etag = string.Empty;
                badColumn = name;
                return false;
            }

            AppendField(hash, name);
            AppendField(hash, canonical);
        }

        etag = Convert.ToHexStringLower(hash.GetHashAndReset());
        badColumn = null;
        return true;
    }

    private static string? Canonical(object? value) => value switch
    {
        null => "n",
        string text => "s:" + text,
        bool flag => flag ? "b:1" : "b:0",
        int number => "i:" + number.ToString(CultureInfo.InvariantCulture),
        long number => "i:" + number.ToString(CultureInfo.InvariantCulture),
        short number => "i:" + number.ToString(CultureInfo.InvariantCulture),
        decimal number => "d:" + number.ToString(CultureInfo.InvariantCulture),
        double number => "f:" + number.ToString("R", CultureInfo.InvariantCulture),
        float number => "f:" + ((double)number).ToString("R", CultureInfo.InvariantCulture),
        DateTime moment => "t:" + moment.ToString("O", CultureInfo.InvariantCulture),
        Guid id => "g:" + id.ToString("D"),
        Money money => "m:" + money.Value.ToString(CultureInfo.InvariantCulture),
        OptionSetValue option => "o:" + option.Value.ToString(CultureInfo.InvariantCulture),
        OptionSetValueCollection options => "oc:" + string.Join(
            ",", options.Select(o => o.Value).Order().Select(v => v.ToString(CultureInfo.InvariantCulture))),
        EntityReference reference => CanonicalReference(reference),
        byte[] bytes => "x:" + Convert.ToBase64String(bytes),
        _ => null,
    };

    private static string? CanonicalReference(EntityReference reference)
    {
        if (reference.Id != Guid.Empty)
        {
            return "r:" + reference.LogicalName + ":" + reference.Id.ToString("D");
        }

        // A lookup bound by alternate key (e.g. the parent's landing key).
        var parts = new List<string>();
        foreach (var key in reference.KeyAttributes.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var value = Canonical(key.Value);
            if (value is null)
            {
                return null;
            }

            parts.Add(key.Key.Length.ToString(CultureInfo.InvariantCulture) + ":" + key.Key + "=" +
                      value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value);
        }

        return "rk:" + reference.LogicalName + ":" + string.Join(";", parts);
    }

    private static void AppendField(IncrementalHash hash, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Ledger, metadata, import batch
    // ---------------------------------------------------------------------------------------------------------------------------

    private async Task SkipLedgerCompletedChunksAsync(RunContext run, List<ChunkPlan> chunks, CancellationToken ct)
    {
        var request = run.Request;
        var entries = await _ledger.ReadAsync(request.BatchId, request.Table, request.Pass, request.Level, request.Round, ct).ConfigureAwait(false);
        var byId = chunks.ToDictionary(c => c.Id, StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            if (!byId.TryGetValue(entry.ChunkId, out var chunk) || !string.Equals(chunk.Hash, entry.ChunkHash, StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "[BULK-WRITER] Refused {Table} batch {BatchId}: {Code} at chunk {ChunkId} (correlation {CorrelationId})",
                    request.Table, request.BatchId, BulkWriteCodes.LedgerInputMismatch, entry.ChunkId, request.CorrelationId);
                throw new BulkWriteRefusedException(
                    BulkWriteCodes.LedgerInputMismatch,
                    $"Ledger chunk '{entry.ChunkId}' of batch {request.BatchId:D} was recorded for different input; nothing was sent.");
            }
        }

        foreach (var answers in entries.GroupBy(e => e.ChunkId, StringComparer.Ordinal))
        {
            // An entry whose rows are all written holds under every release of the checks; one that lists unwritten rows, only under its own.
            if (answers.Where(e => e.Unwritten.Count == 0 || string.Equals(e.ChecksVersion, request.ChecksVersion, StringComparison.Ordinal))
                    .MinBy(e => e.Unwritten.Count) is not { } entry)
            {
                continue;
            }

            var chunk = byId[entry.ChunkId];
            chunk.CompleteInLedger = true;

            // Rows the recording run did not write are reported again by name: that run may have been stopped before its result
            // reached the caller (FR-14). Every other row of the chunk is written and needs nothing. What one release wrote stays written,
            // so a row counts as unwritten only when no release wrote it.
            var perRelease = answers.Select(e => e.Unwritten.Select(r => r.SourceId).ToHashSet(StringComparer.Ordinal)).ToList();
            var unwritten = new Dictionary<string, BulkWriteLedgerRow>(StringComparer.Ordinal);
            foreach (var row in entry.Unwritten.Where(r => perRelease.All(ids => ids.Contains(r.SourceId))))
            {
                unwritten[row.SourceId] = row;
            }

            foreach (var row in chunk.Rows)
            {
                run.Outcomes[row.Index] = unwritten.TryGetValue(row.SourceId, out var earlier)
                    ? new BulkWriteRowResult(
                        row.Index, row.SourceId, earlier.Status, Code: earlier.Code, Column: earlier.Column, ErrorCode: earlier.ErrorCode)
                    {
                        IsLasting = earlier.Status == BulkWriteRowStatus.Rejected, // no other rejection is recorded
                    }
                    : new BulkWriteRowResult(row.Index, row.SourceId, BulkWriteRowStatus.Skipped, Code: BulkWriteCodes.LedgerCompleted);
            }
        }

        run.LedgerHadEntries = entries.Count > 0;
    }

    /// <summary>
    /// The columns the keyed read (which asks for every column) really reads. A field-secured column this identity cannot read
    /// comes back absent, exactly like an empty one, so it counts as read only when a field security profile of this identity,
    /// its own or a team's, grants Read on it. Any other stays unread: a check that needs its stored value refuses the row
    /// instead of taking it as empty. A column whose metadata does not state whether it is secured counts as secured. When the
    /// grants cannot be read, the call is refused before any send.
    /// </summary>
    private async Task<StoredColumns> ReadableColumnsAsync(
        RunContext run, string table, IEnumerable<ColumnMetadata> columns, CancellationToken ct)
    {
        var secured = columns.Where(c => c.IsSecured != false).Select(c => c.LogicalName).ToArray();
        if (secured.Length == 0)
        {
            return StoredColumns.All;
        }

        var unread = new HashSet<string>(secured, StringComparer.OrdinalIgnoreCase);
        try
        {
            unread.ExceptWith(await ColumnReadProof.ProvenAsync(
                new SdkColumnReadPermissionSource(_entities), table, secured, orAdministrator: false, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(
                "[BULK-WRITER] Refused {Table} batch {BatchId}: {Code} ({ExceptionType}) (correlation {CorrelationId})",
                table, run.Request.BatchId, BulkWriteCodes.SecuredColumnReadUnknown, ex.GetType().Name, run.Request.CorrelationId);
            throw new BulkWriteRefusedException(
                BulkWriteCodes.SecuredColumnReadUnknown,
                $"Whether this identity can read the field-secured columns of '{table}' could not be established; nothing was sent.");
        }

        if (unread.Count == 0)
        {
            return StoredColumns.All;
        }

        _logger.LogWarning(
            "[BULK-WRITER] {Table} batch {BatchId}: no field security profile grants Read on {Columns}; a rule that needs a stored " +
            "value of one refuses the row (correlation {CorrelationId})",
            table, run.Request.BatchId, string.Join(", ", unread.Order(StringComparer.Ordinal)), run.Request.CorrelationId);
        return StoredColumns.Of([.. columns.Select(c => c.LogicalName).Where(name => !unread.Contains(name))]);
    }

    private bool ReadSourceStamp(RunContext run, IReadOnlyDictionary<string, ColumnMetadata> columns)
    {
        var source = columns.TryGetValue(LandingColumns.Source, out var exact)
            ? exact
            : columns.Values.FirstOrDefault(c => string.Equals(c.LogicalName, LandingColumns.Source, StringComparison.OrdinalIgnoreCase));

        if (source is null)
        {
            return false;
        }

        if (source.OptionValues is null || !source.OptionValues.Contains(LandingColumns.SourceMigrationValue))
        {
            _logger.LogWarning(
                "[BULK-WRITER] Refused {Table} batch {BatchId}: {Code} (correlation {CorrelationId})",
                run.Request.Table, run.Request.BatchId, BulkWriteCodes.SourceOptionMissing, run.Request.CorrelationId);
            throw new BulkWriteRefusedException(
                BulkWriteCodes.SourceOptionMissing,
                $"Table '{run.Request.Table}' has a {LandingColumns.Source} column without the Migration value " +
                $"({LandingColumns.SourceMigrationValue}); nothing was sent.");
        }

        return true;
    }

    /// <summary>
    /// Refuses the call before any send when the request's <c>sprk_importbatch</c> row does not exist: every row would then fault
    /// on its batch lookup, and those faults must never reach the ledger as a completed chunk (review finding 4). Also refuses
    /// (spaarke-data-onboarding-r1 036c item i) when the batch is not Loading (<c>sprk_batchstatus</c>): rows land only on a batch
    /// whose approval was checked by the Approved-to-Loading move, never on a staged, validated, unapproved or finished one. A later pass is
    /// given no trigger policy, so what the batch's policy tests is read here with the batch (<see cref="EnsureNoPolicyTestsAsync"/>).
    /// </summary>
    private async Task EnsureImportBatchExistsAsync(RunContext run, CancellationToken ct)
    {
        var idColumn = LandingColumns.ImportBatchTable + "id";
        var query = new QueryExpression(LandingColumns.ImportBatchTable)
        {
            ColumnSet = new ColumnSet([idColumn, Onboarding.ImportBatchStore.StatusColumn, .. run.IsLaterPass ? PolicyColumns : []]),
            TopCount = 1,
        };
        query.Criteria.AddCondition(idColumn, ConditionOperator.Equal, run.Request.BatchId);

        var found = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        if (found?.Entities is not { Count: > 0 })
        {
            _logger.LogWarning(
                "[BULK-WRITER] Refused {Table} batch {BatchId}: {Code} (correlation {CorrelationId})",
                run.Request.Table, run.Request.BatchId, BulkWriteCodes.ImportBatchMissing, run.Request.CorrelationId);
            throw new BulkWriteRefusedException(
                BulkWriteCodes.ImportBatchMissing, $"Import batch {run.Request.BatchId:D} does not exist; nothing was sent.");
        }

        var status = found.Entities[0].GetAttributeValue<OptionSetValue>(Onboarding.ImportBatchStore.StatusColumn)?.Value;
        if (status != (int)Onboarding.ImportBatchStatus.Loading)
        {
            _logger.LogWarning(
                "[BULK-WRITER] Refused {Table} batch {BatchId}: {Code}, status {Status} (correlation {CorrelationId})",
                run.Request.Table, run.Request.BatchId, BulkWriteCodes.ImportBatchNotLoading, status, run.Request.CorrelationId);
            throw new BulkWriteRefusedException(
                BulkWriteCodes.ImportBatchNotLoading, $"Import batch {run.Request.BatchId:D} is not Loading; nothing was sent.");
        }

        if (run.IsLaterPass)
        {
            await EnsureNoPolicyTestsAsync(run, found.Entities[0], ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Refuses a later pass that fills a column the batch's approved trigger policy tests: the policy decides from the row as it is created. A
    /// batch without a policy tests nothing, but a column this identity cannot read comes back empty too, so then both columns must be
    /// readable. A policy that cannot be read, or is not the approved one, refuses the call.
    /// </summary>
    private async Task EnsureNoPolicyTestsAsync(RunContext run, Entity batch, CancellationToken ct)
    {
        var text = batch.GetAttributeValue<string>(Onboarding.ImportBatchStore.TriggerPolicyColumn);
        var hash = batch.GetAttributeValue<string>(Onboarding.ImportBatchStore.TriggerPolicyHashColumn);
        if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(hash))
        {
            var columns = await _entities.GetColumnMetadataAsync(LandingColumns.ImportBatchTable, ct).ConfigureAwait(false);
            var policyColumns = columns.Values.Where(c => PolicyColumns.Contains(c.LogicalName, StringComparer.OrdinalIgnoreCase)).ToList();
            var read = await ReadableColumnsAsync(run, LandingColumns.ImportBatchTable, policyColumns, ct).ConfigureAwait(false);
            if (policyColumns.Count != PolicyColumns.Length || !PolicyColumns.All(read.Includes))
            {
                throw Refused(run.Request, BulkWriteCodes.TriggerPolicyUnread, "Whether the batch has a trigger policy could not be read.");
            }

            return;
        }

        ImportTriggerPolicy policy;
        try
        {
            policy = ImportTriggerPolicy.ParseApproved(text ?? string.Empty, hash);
        }
        catch (TriggerPolicyException)
        {
            throw Refused(run.Request, BulkWriteCodes.TriggerPolicyUnread, "The batch's trigger policy is not readable, or is not the approved one.");
        }

        if (DeferredColumnRule.FirstTestedBy(policy, run.Request.Table, run.Request.DeferredColumns) is { } tested)
        {
            throw Refused(
                run.Request, BulkWriteCodes.DeferredPolicyColumnRefused,
                $"The batch's trigger policy tests '{run.Request.Table}.{tested}', so the first pass writes it.");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Keyed read, classification, builders, invariants
    // ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The mandatory keyed read (contract §2.1 rev. 4): the stored rows holding the landing keys of <paramref name="rows"/>, by
    /// source id (<see cref="SourceKey.Comparer"/>). Null when the read failed or was incomplete: no row of it can be decided.
    /// Takes a DOP slot like every other request.
    /// </summary>
    private async Task<Dictionary<string, List<Entity>>?> ReadStoredRowsAsync(
        RunContext run, IReadOnlyList<PreparedRow> rows, CancellationToken ct)
    {
        var query = new QueryExpression(run.Request.Table) { ColumnSet = new ColumnSet(true) };
        query.Criteria.AddCondition(LandingColumns.SourceSystem, ConditionOperator.Equal, run.Request.SourceSystem);
        query.Criteria.AddCondition(LandingColumns.SourceId, ConditionOperator.In, rows.Select(r => (object)r.SourceId).ToArray());

        EntityCollection found;
        await run.Gate.WaitAsync(ahead: true, ct).ConfigureAwait(false);
        try
        {
            found = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning(
                "[BULK-WRITER] {Table} batch {BatchId}: keyed read of {RowCount} rows failed ({ExceptionType}); rows undecided " +
                "(correlation {CorrelationId})",
                run.Request.Table, run.Request.BatchId, rows.Count, ex.GetType().Name, run.Request.CorrelationId);
            return null;
        }
        finally
        {
            run.Gate.Release();
        }

        run.Metrics.KeyedRead();
        if (found?.Entities is null || found.MoreRecords)
        {
            return null;
        }

        var byKey = new Dictionary<string, List<Entity>>(SourceKey.Comparer);
        foreach (var entity in found.Entities)
        {
            if (entity.GetAttributeValue<string>(LandingColumns.SourceId) is not { } sourceId)
            {
                continue;
            }

            if (!byKey.TryGetValue(sourceId, out var list))
            {
                byKey[sourceId] = list = [];
            }

            list.Add(entity);
        }

        return byKey;
    }

    /// <summary>
    /// Pure: whether <paramref name="stored"/> is a row THIS batch wrote for <paramref name="row"/>'s landing key — its
    /// <c>sprk_importbatch</c> is the request's batch and its <c>sprk_sourcesystem</c> / <c>sprk_sourceid</c> are the row's key
    /// (contract §2.7 landing-key ownership).
    /// </summary>
    private static bool IsThisBatchRow(RunContext run, PreparedRow row, Entity stored) =>
        LandedRecord.IsOfBatch(stored, run.Request.BatchId, run.Request.SourceSystem, row.SourceId);

    /// <summary>
    /// Classifies <paramref name="row"/> from the keyed read: Create (no stored row), Update(storedRow) (one stored row of this
    /// batch, with a row version), or a rejection with its outcome set. A row with no outcome stays to be judged. A later pass has its own
    /// answer (<see cref="LaterOutcome"/>) and never a Create.
    /// </summary>
    private static void Classify(RunContext run, PreparedRow row, Dictionary<string, List<Entity>>? stored)
    {
        if (stored is null)
        {
            run.Outcomes[row.Index] = Rejected(row, BulkWriteCodes.OperationUndecided, LandingColumns.SourceId);
            return;
        }

        if (run.IsLaterPass)
        {
            run.Outcomes[row.Index] = LaterOutcome(run, row, stored.GetValueOrDefault(row.SourceId));
            return;
        }

        var created = run.Created.GetValueOrDefault(row.SourceId);
        if (!stored.TryGetValue(row.SourceId, out var matches))
        {
            if (created is not null)
            {
                // The read finds a record by these two columns, so it is certain only when both were read.
                run.Outcomes[row.Index] = run.Read.Includes(LandingColumns.SourceSystem) && run.Read.Includes(LandingColumns.SourceId)
                    ? CreatedRecordGone(row, created)
                    : Rejected(row, BulkWriteCodes.OperationUndecided, LandingColumns.SourceId);
                return;
            }

            // A Create: the owner is captured NOW, as an immutable (table, id) value. Every build binds a new EntityReference
            // from it, so nothing that holds a built target (the registry included) can re-own the row (uac-r2 review round 1).
            row.Stored = null;
            row.Owner = CapturedOwner.Of(run.Request.Rows[row.Index].Owner);
            return;
        }

        if (matches.Count != 1)
        {
            run.Outcomes[row.Index] = Rejected(row, BulkWriteCodes.OperationUndecided, LandingColumns.SourceId);
            return;
        }

        var existing = matches[0];
        if (!IsThisBatchRow(run, row, existing))
        {
            run.Outcomes[row.Index] = Rejected(row, BulkWriteCodes.RowOwnedByOtherBatch, LandingColumns.ImportBatch);
            return;
        }

        if (existing.Id == Guid.Empty || LandedRecord.RowVersionOf(existing) is not { } rowVersion)
        {
            run.Outcomes[row.Index] = Rejected(row, BulkWriteCodes.OperationUndecided, LandingColumns.SourceId);
            return;
        }

        if (created is not null && created.RecordId != existing.Id)
        {
            run.Outcomes[row.Index] = CreatedRecordGone(row, created); // another record stands under the key, and this batch did not create it
            return;
        }

        if ((OriginRefusal(run, row, existing) ?? CreatorRefusal(run, row, existing, afterCreate: false)) is { } refused)
        {
            run.Outcomes[row.Index] = refused;
            return;
        }

        if (row.StampDontMonitor)
        {
            run.Outcomes[row.Index] = StampedRowAlreadyThere(run, row, existing, afterCreate: false);
            return;
        }

        row.Stored = new StoredRow(existing.Id, rowVersion, existing);
    }

    /// <summary>The refusal of a row whose created record no longer stands under its key.</summary>
    private static BulkWriteRowResult CreatedRecordGone(PreparedRow row, BulkWriteCreatedRecord created) =>
        Rejected(row, BulkWriteCodes.CreatedRecordGone, LandingColumns.SourceId) with { Id = created.RecordId };

    /// <summary>
    /// Pure: the created record a keyed read proves for <paramref name="row"/>, or null. It is the one place that says which stored row is this
    /// batch's own create: one row stands under the key, it carries this batch's id and this source (<see cref="IsThisBatchRow"/>; an update never
    /// writes the batch's id), where the table takes the origin stamp it holds the origin a load writes, and the loading identity created it
    /// (<see cref="CreatorRefusal"/>). A matched or foreign record is none. A row that takes the Don't Monitor stamp waits until the column can
    /// be read: one that was not read is not "not stamped".
    /// </summary>
    private static BulkWriteCreatedRecord? OwnCreateFound(RunContext run, PreparedRow row, List<Entity>? matches)
    {
        if (matches is not [{ } found]
            || found.Id == Guid.Empty
            || !IsThisBatchRow(run, row, found)
            || OriginRefusal(run, row, found) is not null
            || CreatorRefusal(run, row, found, afterCreate: false) is not null)
        {
            return null;
        }

        var stamped = DontMonitorStamp.IsHeldBy(found, run.Read);
        return stamped is null && row.StampDontMonitor ? null : new BulkWriteCreatedRecord(row.SourceId, found.Id, stamped is true);
    }

    /// <summary>
    /// Pure: the refusal of <paramref name="row"/> when <paramref name="stored"/>, a record with this batch's id and the row's key, is not known to
    /// be this batch's own create; null when it is. It is when the ledger names it, or when its stored <c>createdby</c> is the identity the
    /// call states (<see cref="BulkWriteRequest.LoadingIdentityId"/>). A creator that was not read, and an identity that is not stated, are a no.
    /// After an ambiguous create (<paramref name="afterCreate"/>) such an unknown is Failed, not Rejected: the create may have landed.
    /// </summary>
    private static BulkWriteRowResult? CreatorRefusal(RunContext run, PreparedRow row, Entity stored, bool afterCreate)
    {
        if (run.Created.GetValueOrDefault(row.SourceId)?.RecordId == stored.Id)
        {
            return null;
        }

        var creator = stored.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id ?? Guid.Empty;
        var loader = run.Request.LoadingIdentityId ?? Guid.Empty;
        var isKnown = creator != Guid.Empty && loader != Guid.Empty;
        return isKnown && creator == loader
            ? null
            : Rejected(row, BulkWriteCodes.RowNotOwnCreate, CreatedByColumn) with
            {
                Status = afterCreate && !isKnown ? BulkWriteRowStatus.Failed : BulkWriteRowStatus.Rejected,
                Id = stored.Id,
                Reason = isKnown
                    ? "The record carries this batch's id, but the loading identity did not create it, so the load leaves it as it is."
                    : "The record carries this batch's id, but whether the loading identity created it is not known, so the load leaves it as it is.",
            };
    }

    /// <summary>
    /// Names the created records in the ledger that it does not name yet. Not under the run's token: the records are there, so they are named
    /// even when a sibling chunk failed or the caller cancelled meanwhile.
    /// </summary>
    private async Task RecordCreatedAsync(RunContext run, IEnumerable<BulkWriteCreatedRecord?> records)
    {
        var unnamed = records.OfType<BulkWriteCreatedRecord>().Where(record => !run.Created.ContainsKey(record.SourceId)).ToList();
        if (unnamed.Count == 0)
        {
            return;
        }

        await _ledger.RecordCreatedAsync(run.Request.BatchId, run.Request.Table, unnamed, CancellationToken.None).ConfigureAwait(false);
        foreach (var record in unnamed)
        {
            run.Created[record.SourceId] = record;
        }
    }

    /// <summary>Names the records Dataverse confirmed it created for <paramref name="rows"/>.</summary>
    private Task RecordConfirmedCreatesAsync(RunContext run, IReadOnlyList<PreparedRow> rows) =>
        RecordCreatedAsync(run, rows.Select(row => run.Outcomes[row.Index] is { Status: BulkWriteRowStatus.Created, Id: { } id } outcome
            ? new BulkWriteCreatedRecord(row.SourceId, id, outcome.IsDontMonitorStamped)
            : null));

    /// <summary>
    /// The outcome of a row of a later pass, or null when it is still to be written: then <see cref="PreparedRow.Stored"/> is the record it
    /// fills, and <see cref="PreparedRow.Attributes"/> are the columns of the source that the record holds nothing in. The record must be
    /// there, be of this batch and this source, and hold the origin a load writes. A column that was not read is not "empty" and not "another
    /// batch": it has its own answer (<see cref="BulkWriteCodes.StoredColumnUnread"/>). No refusal here is lasting: the stored record or a grant is
    /// the cause.
    /// </summary>
    private static BulkWriteRowResult? LaterOutcome(RunContext run, PreparedRow row, List<Entity>? matches)
    {
        if (matches is null)
        {
            // The read finds a record by these two columns, so one that cannot be read hides the record.
            return new[] { LandingColumns.SourceSystem, LandingColumns.SourceId }.FirstOrDefault(column => !run.Read.Includes(column)) is { } hidden
                ? Rejected(row, BulkWriteCodes.StoredColumnUnread, hidden)
                : Rejected(row, BulkWriteCodes.RowMissing, LandingColumns.SourceId);
        }

        if (matches.Count != 1 || matches[0].Id == Guid.Empty || LandedRecord.RowVersionOf(matches[0]) is not { } rowVersion)
        {
            return Rejected(row, BulkWriteCodes.OperationUndecided, LandingColumns.SourceId);
        }

        var existing = matches[0];
        var held = InvariantOperation.Update(existing, run.Read);
        string[] landing = [LandingColumns.ImportBatch, LandingColumns.SourceSystem, LandingColumns.SourceId, .. run.StampSource ? [LandingColumns.Source] : Array.Empty<string>()];
        if (landing.FirstOrDefault(column => held.ReadStored(column).State == StoredValueState.Unread) is { } unread)
        {
            return Rejected(row, BulkWriteCodes.StoredColumnUnread, unread) with { Id = existing.Id };
        }

        if (!IsThisBatchRow(run, row, existing))
        {
            return (existing.GetAttributeValue<EntityReference>(LandingColumns.ImportBatch)?.Id == run.Request.BatchId
                ? Rejected(row, BulkWriteCodes.RowOfOtherSource, LandingColumns.SourceSystem)
                : Rejected(row, BulkWriteCodes.RowOwnedByOtherBatch, LandingColumns.ImportBatch)) with
            { Id = existing.Id };
        }

        if (OriginRefusal(run, row, existing) is { } refused)
        {
            return refused with { Id = existing.Id };
        }

        row.Attributes.Clear();
        foreach (var (column, value) in row.Supplied.OrderBy(supplied => supplied.Key, StringComparer.Ordinal))
        {
            var stored = held.ReadStored(column);
            if (stored.State == StoredValueState.KnownEmpty)
            {
                row.Attributes[column] = value;
            }
            else if (stored.State == StoredValueState.Unread)
            {
                return Rejected(row, BulkWriteCodes.StoredColumnUnread, column) with { Id = existing.Id };
            }
            else if (!IsSameRecord(stored.Value, value))
            {
                return Rejected(row, BulkWriteCodes.StoredValueDiffers, column) with { Id = existing.Id };
            }
        }

        row.Stored = new StoredRow(existing.Id, rowVersion, existing);
        return row.Attributes.Count == 0 ? WrittenAlready(row, existing.Id) : null;
    }

    /// <summary>Whether two lookups name the same record: the same table, in any letter case, and the same id.</summary>
    private static bool IsSameRecord(object? stored, object? supplied) =>
        stored is EntityReference held && supplied is EntityReference given && held.Id == given.Id
        && string.Equals(held.LogicalName, given.LogicalName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The outcome of a row whose record already holds what it would write.</summary>
    private static BulkWriteRowResult WrittenAlready(PreparedRow row, Guid id) =>
        new(row.Index, row.SourceId, BulkWriteRowStatus.Skipped, Id: id, Code: BulkWriteCodes.NothingToWrite);

    /// <summary>
    /// The refusal of <paramref name="row"/> for the origin <paramref name="stored"/> holds, or null when the table takes no origin
    /// stamp or the stored origin is the one this writer stamps on a create. Judged on every read of a stored row, from the columns of
    /// that read, whose row version makes an Update conditional. Another origin, or none, is
    /// <see cref="BulkWriteCodes.StoredOriginDiffers"/>, and it is never filled in. An origin this identity cannot read is not "none":
    /// the answer is the one for any other unread column (<see cref="BulkWriteCodes.DerivationConflict"/>). Neither is lasting: the
    /// cause is the stored record or a grant, not the source row, so the next run reads and judges the row again.
    /// </summary>
    private static BulkWriteRowResult? OriginRefusal(RunContext run, PreparedRow row, Entity stored)
    {
        if (!run.StampSource)
        {
            return null;
        }

        var held = stored.Attributes.TryGetValue(LandingColumns.Source, out var origin) && RowSupply.IsSupplied(origin);
        if (held && origin is OptionSetValue { Value: LandingColumns.SourceMigrationValue })
        {
            return null;
        }

        if (!held && !run.Read.Includes(LandingColumns.Source))
        {
            return Rejected(row, BulkWriteCodes.DerivationConflict, LandingColumns.Source) with
            {
                Reason = "The stored origin of this record was not read, so the row is not written.",
            };
        }

        return Rejected(row, BulkWriteCodes.StoredOriginDiffers, LandingColumns.Source) with
        {
            Reason = "The stored record does not hold the origin a load writes, so the load leaves it as it is.",
        };
    }

    /// <summary>
    /// The outcome of a stamped row whose record this batch created earlier (task 044): nothing of the row is sent, whatever the
    /// record holds. With the stamp and the row's own etag the record is the earlier create's, so the row is Created, or Skipped
    /// (<see cref="BulkWriteCodes.NothingToWrite"/>) when the ledger names the record already: then an earlier call reported it. Otherwise it is
    /// listed <see cref="BulkWriteCodes.DontMonitorStoredStateDiffers"/>, not lasting; a record that carries the stamp still counts. The row is
    /// Rejected when it was never sent and Failed when this call sent the create (<paramref name="afterCreate"/>).
    /// </summary>
    private static BulkWriteRowResult StampedRowAlreadyThere(RunContext run, PreparedRow row, Entity stored, bool afterCreate)
    {
        var stamped = DontMonitorStamp.IsHeldBy(stored, run.Read) is true;
        return stamped && string.Equals(stored.GetAttributeValue<string>(LandingColumns.SourceEtag), row.Etag, StringComparison.Ordinal)
            ? (run.Created.ContainsKey(row.SourceId)
                ? WrittenAlready(row, stored.Id)
                : new BulkWriteRowResult(row.Index, row.SourceId, BulkWriteRowStatus.Created, Id: stored.Id)) with
            { IsDontMonitorStamped = true }
            : Rejected(row, BulkWriteCodes.DontMonitorStoredStateDiffers, column: null) with
            {
                Status = afterCreate ? BulkWriteRowStatus.Failed : BulkWriteRowStatus.Rejected,
                Id = stored.Id,
                IsDontMonitorStamped = stamped,
                Reason = stamped
                    ? "The record of this batch was written from other source values, so the load leaves it as it is."
                    : "The record of this batch is not known to carry the Don't Monitor stamp, so the load leaves it as it is.",
            };
    }

    /// <summary>
    /// THE OWNER SEAM (census <c>OwnerSeam("BulkRecordWriter.cs", "BuildCreateTarget", RefusesAndBindsTheOwner)</c>, contract
    /// §2.8): the only place a Create target is built. It refuses a row with no <see cref="BulkWriteRow.Owner"/>
    /// (<see cref="BulkWriteCodes.OwnerUnbound"/>; null target) and binds the owner it was handed, never stripping or replacing
    /// it. Task 015's row-5 check proves that owner is the batch owner route's answer. The owner is the one captured at
    /// classification (<see cref="PreparedRow.Owner"/>), bound as a NEW <see cref="EntityReference"/> on every build: a holder of
    /// an earlier build (the registry) that mutates its copy changes nothing that is sent. The census pins this method's full
    /// shape (<c>RefusesAndBindsTheOwner</c>): the bind is the target's last owner assignment before it is returned.
    /// </summary>
    private static Entity? BuildCreateTarget(RunContext run, PreparedRow row, out string? refusal)
    {
        if (RequireOwner(row.Owner, out var owner) is { } code)
        {
            refusal = code;
            return null;
        }

        var target = new Entity(run.Request.Table);
        CopyPayload(run, row, target);
        target[OwnerColumn] = owner;
        refusal = null;
        return target;
    }

    /// <summary>
    /// Pure: <see cref="BulkWriteCodes.OwnerUnbound"/> unless <paramref name="captured"/> is a team with an id; then null,
    /// with a NEW reference to that owner in <paramref name="owner"/> (never a shared object).
    /// </summary>
    private static string? RequireOwner(CapturedOwner? captured, out EntityReference owner)
    {
        if (captured is { Table: "team" } bound && bound.Id != Guid.Empty)
        {
            owner = new EntityReference(bound.Table, bound.Id);
            return null;
        }

        owner = null!;
        return BulkWriteCodes.OwnerUnbound;
    }

    /// <summary>
    /// The Update target (contract §2.7, §2.8): the stored row by id, with the keyed read's row version for the optimistic-
    /// concurrency check. It NEVER sets <c>ownerid</c> (a load never re-owns a record), whatever the row carries. A raised Access
    /// Permission the registry decided (<see cref="PreparedRow.Raise"/>) is added here, for that same row version.
    /// </summary>
    private static Entity BuildUpdateTarget(RunContext run, PreparedRow row)
    {
        var stored = row.Stored ?? throw new InvalidOperationException($"Row {row.Index} has no stored row; it is not an Update.");
        var target = new Entity(run.Request.Table, stored.Id) { RowVersion = stored.RowVersion };
        CopyPayload(run, row, target);
        if (row.Raise is { } raise)
        {
            // Asked for by the version this very target is conditional on: a level judged on another version throws.
            target[RecordColumnSets.AccessPermissionColumn] = raise.For(target.RowVersion);
        }

        return target;
    }

    /// <summary>
    /// The supplied caller columns (never <c>ownerid</c>) and the writer's landing stamps, onto <paramref name="target"/>. The
    /// batch's id and the origin stamp go on a Create only (<see cref="PreparedRow.Stored"/> is null): the id names the batch that created the
    /// record, and an Update never writes it. A later pass writes no landing
    /// stamp at all, so the record keeps the <c>sprk_sourceetag</c> of the row that created it. Every
    /// value is a deep copy (<see cref="CopyValue"/>; uac-r2 round 2): each build gets its own SDK objects, so what is sent shares
    /// no object with the target the registry saw, and a registry that changes a lookup or a choice in place changes nothing sent.
    /// </summary>
    private static void CopyPayload(RunContext run, PreparedRow row, Entity target)
    {
        var request = run.Request;
        foreach (var (name, value) in row.Attributes)
        {
            if (!string.Equals(name, OwnerColumn, StringComparison.OrdinalIgnoreCase) && RowSupply.IsSupplied(value))
            {
                target.Attributes[name] = CopyValue(value);
            }
        }

        if (run.IsLaterPass)
        {
            return;
        }

        target.Attributes[LandingColumns.SourceSystem] = request.SourceSystem;
        target.Attributes[LandingColumns.SourceId] = row.SourceId;
        target.Attributes[LandingColumns.SourceEtag] = row.Etag;
        target.Attributes[LandingColumns.SourceAsOf] = request.SourceAsOf.UtcDateTime;
        if (row.Stored is null)
        {
            target.Attributes[LandingColumns.ImportBatch] = new EntityReference(LandingColumns.ImportBatchTable, request.BatchId);
            if (run.StampSource)
            {
                target.Attributes[LandingColumns.Source] = new OptionSetValue(LandingColumns.SourceMigrationValue);
            }
        }
    }

    /// <summary>
    /// Pure: a deep copy of a payload value (uac-r2 round 2). The mutable SDK types (<see cref="EntityReference"/> with its alternate
    /// key values, <see cref="OptionSetValue"/>, <see cref="OptionSetValueCollection"/>, <see cref="Money"/>) and <c>byte[]</c> are
    /// copied; the immutable ones are returned as they are. Every other type is refused before a target is built (a caller value
    /// at planning, a derived value in <see cref="ApplyDecision"/>, both by <see cref="Canonical"/>), so reaching the last arm is
    /// a writer bug and fails the call with nothing sent.
    /// </summary>
    internal static object? CopyValue(object? value) => value switch
    {
        null or string or bool or int or long or short or decimal or double or float or DateTime or Guid => value,
        EntityReference reference => CopyReference(reference),
        OptionSetValue option => new OptionSetValue(option.Value),
        OptionSetValueCollection options => new OptionSetValueCollection(options.Select(o => new OptionSetValue(o.Value)).ToList()),
        Money money => new Money(money.Value),
        byte[] bytes => (byte[])bytes.Clone(),
        _ => throw new InvalidOperationException(
            $"A payload value of type {value.GetType().Name} has no copy; nothing was sent."),
    };

    private static EntityReference CopyReference(EntityReference reference)
    {
        var copy = new EntityReference { LogicalName = reference.LogicalName, Id = reference.Id, Name = reference.Name, RowVersion = reference.RowVersion };
        foreach (var key in reference.KeyAttributes)
        {
            copy.KeyAttributes[key.Key] = CopyValue(key.Value);
        }

        return copy;
    }

    /// <summary>
    /// The Create target of a row the seam already accepted (rows are classified before any send), with the Don't Monitor stamp where the
    /// trigger policy decided it. The only place that sets that column (send guard, <c>BulkRecordWriterSendGuardTests</c>): every create,
    /// every resend and every split builds its target here, so a stamped row is never sent without the stamp, and no update
    /// carries it.
    /// </summary>
    private static Entity CreateTargetOf(RunContext run, PreparedRow row)
    {
        var target = BuildCreateTarget(run, row, out _)
            ?? throw new InvalidOperationException($"Row {row.Index} reached a create without an owner; nothing was sent.");
        if (row.StampDontMonitor)
        {
            target[RecordColumnSets.MonitoringFlagColumn] = true;
        }

        return target;
    }

    /// <summary>Reads the chunk by key, classifies every row of it (<see cref="Classify"/>) and names the created records the read proves
    /// (<see cref="OwnCreateFound"/>): a run that stopped between a create and its record left them unnamed.</summary>
    private async Task ReadAndClassifyAsync(RunContext run, ChunkPlan chunk, CancellationToken ct)
    {
        var rows = chunk.Rows.Where(r => run.Outcomes[r.Index] is null).ToList();
        var stored = rows.Count == 0 ? null : await ReadStoredRowsAsync(run, rows, ct).ConfigureAwait(false);
        foreach (var row in rows)
        {
            Classify(run, row, stored);
        }

        if (!run.IsLaterPass && stored is not null)
        {
            await RecordCreatedAsync(run, rows.Select(row => OwnCreateFound(run, row, stored.GetValueOrDefault(row.SourceId)))).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Pure: the row as the registry judges it, with what this writer states about it. <see cref="InvariantRow.SuppliedColumns"/> are
    /// the source's columns that hold a value, taken before a derived value or a landing stamp is added: the stamps are the writer's,
    /// and contract row 1 judges them as keys of the row. A source column that names the owner is among them as <c>ownerid</c>, whatever
    /// form it has and a blank one too, so row 1 refuses the row; the owner the seam binds (<see cref="BulkWriteRow.Owner"/>) is not. <see
    /// cref="InvariantRow.ConditionalRowVersion"/> is the version of the very target that is sent.
    /// <see cref="InvariantRow.CreatedByBatchId"/> is stated only when the ledger names the stored row as the one this batch created, and never on
    /// a later pass: that fills its own columns only, and a value the registry would derive from the statement refuses the row there.
    /// </summary>
    private static InvariantRow AsJudged(RunContext run, PreparedRow row, Entity target) =>
        new(target, row.Stored is { } stored ? InvariantOperation.Update(stored.Row, run.Read) : InvariantOperation.Create)
        {
            SuppliedColumns = (row.SourceNamesOwner ? row.Attributes.Keys.Append(OwnerColumn) : row.Attributes.Keys)
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            MappedCreatorId = row.MappedCreatorId,
            ConditionalRowVersion = row.Stored is null ? null : target.RowVersion,
            CreatedByBatchId = !run.IsLaterPass && row.Stored is { } own && run.Created.GetValueOrDefault(row.SourceId)?.RecordId == own.Id
                ? run.Request.BatchId
                : null,
        };

    /// <summary>
    /// Pure: the column of <paramref name="row"/> that files it under a row this call writes, or null. The columns are the table's
    /// ownership lookups to itself (<see cref="OwnershipLookups"/>) and its regarding pair, each as the written row will hold it.
    /// </summary>
    private static string? ParentInThisCall(RunContext run, InvariantRow row)
    {
        var table = run.Request.Table;
        foreach (var (column, target) in OwnershipLookups.ByTable.GetValueOrDefault(table) ?? [])
        {
            if (string.Equals(target, table, StringComparison.OrdinalIgnoreCase)
                && row.GetMergedValue(column) is EntityReference parent
                && run.Writes.Holds(run.Request, parent))
            {
                return column;
            }
        }

        const string pairId = RecordColumnSets.RegardingPairIdColumn;
        return RecordColumnSets.R1RegardingPairTables.Contains(table)
               && RegardingPair.TryReadId(row.GetMergedValue(pairId), out var paired)
               && run.Writes.Ids.Contains(paired)
            ? pairId
            : null;
    }

    /// <summary>
    /// Builds the target of every classified row, and runs the registry over them. Returns the chunk's
    /// <see cref="RegistryClearedChunk"/>, which only <see cref="RegistryClearedChunk.AfterRegistryAsync"/> can make, after the
    /// registry call (its constructor is private: the compiler refuses any other construction; the send guard scan stays).
    /// </summary>
    private async Task<RegistryClearedChunk> EvaluateChunkAsync(RunContext run, ChunkPlan chunk, CancellationToken ct)
    {
        var request = run.Request;
        var rows = chunk.Rows.Where(r => run.Outcomes[r.Index] is null).ToList();
        var evaluated = new List<PreparedRow>(rows.Count);
        var targets = new List<InvariantRow>(rows.Count);
        foreach (var row in rows)
        {
            string? refusal = null;
            var target = row.Stored is null ? BuildCreateTarget(run, row, out refusal) : BuildUpdateTarget(run, row);
            if (target is null)
            {
                run.Outcomes[row.Index] = Rejected(row, refusal!, OwnerColumn);
                continue;
            }

            var judged = AsJudged(run, row, target);
            if (ParentInThisCall(run, judged) is { } parentColumn)
            {
                run.Outcomes[row.Index] = Rejected(row, BulkWriteCodes.ParentInSameCall, parentColumn);
                continue;
            }

            evaluated.Add(row);
            targets.Add(judged);
        }

        // The bulk path always writes as an approved onboarding batch (contract §2.1, D-ON-08); an engine run would need its
        // principal on the request (rules-engine-r1, not wired in R1).
        var context = new InvariantWriteContext(
            new InvariantPrincipal.Migration(
                request.IdentityProfile, request.BatchId, request.ApproverSystemUserId, request.MappingVersion),
            request.CorrelationId)
        {
            LoadingIdentityId = request.LoadingIdentityId,
            BatchReleased = run.BatchReleased,
        };
        return await RegistryClearedChunk.AfterRegistryAsync(
            _registry,
            request.Table,
            chunk,
            targets,
            context,
            decisions =>
            {
                for (var i = 0; i < evaluated.Count; i++)
                {
                    ApplyDecision(run, chunk, evaluated[i], decisions[i], i);
                }
            },
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A registry decision onto its row: a rejection is the row's outcome; derived values fill only columns neither the row nor
    /// (on Update) the stored row supplies (contract §2.1, §2.3). A derived value for a supplied column, a writer-owned column or
    /// <c>ownerid</c> refuses the row instead of overwriting; one for an <see cref="OwnershipColumns"/> member refuses it
    /// <see cref="BulkWriteCodes.OwnershipColumnRefused"/>, and one for the origin column
    /// <see cref="BulkWriteCodes.OriginColumnRefused"/>, and one for the Don't Monitor column
    /// <see cref="BulkWriteCodes.DontMonitorWriterOwned"/>. The one value that may replace a stored one is a
    /// <see cref="RaisedAccessPermission"/> on an Update's own column (contract row 7): it is kept as it is, and only
    /// <see cref="BuildUpdateTarget"/> turns it into a value. A supplied or unread column still refuses the row. A later pass writes the columns
    /// of its rows only, so there any derived value refuses the row. An Update of a first pass whose record holds the row's etag
    /// (<see cref="WrittenRecordOf"/>) is written: without a derived value it is done and is not sent, and a rejection says so
    /// (<see cref="BulkWriteCodes.WrittenRowRefused"/>).
    /// </summary>
    private static void ApplyDecision(RunContext run, ChunkPlan chunk, PreparedRow row, InvariantRowDecision? decision, int position)
    {
        if (decision is null)
        {
            throw new InvalidOperationException(
                $"The invariant registry returned no decision for row {position} of chunk {chunk.Id}; nothing was sent.");
        }

        var written = WrittenRecordOf(run, row);
        if (!decision.IsAccepted)
        {
            var rejected = new BulkWriteRowResult(
                row.Index, row.SourceId, BulkWriteRowStatus.Rejected, Code: decision.Code, Column: decision.Column, Reason: decision.Reason)
            {
                IsLasting = decision.IsLasting,
            };
            run.Outcomes[row.Index] = written is null
                ? rejected
                : rejected with
                {
                    Status = BulkWriteRowStatus.Skipped,
                    Id = written.Id,
                    Code = BulkWriteCodes.WrittenRowRefused,
                    RefusalCode = decision.Code,
                };
            return;
        }

        if (OwnershipColumnOf(decision.DerivedValues.Keys) is { } ownershipColumn)
        {
            run.Outcomes[row.Index] = new BulkWriteRowResult(
                row.Index, row.SourceId, BulkWriteRowStatus.Rejected, Code: BulkWriteCodes.OwnershipColumnRefused, Column: ownershipColumn,
                Reason: "The invariant registry proposed a value for an ownership column a load never writes.");
            return;
        }

        if (OriginColumnOf(decision.DerivedValues.Keys) is { } originColumn)
        {
            run.Outcomes[row.Index] = new BulkWriteRowResult(
                row.Index, row.SourceId, BulkWriteRowStatus.Rejected, Code: BulkWriteCodes.OriginColumnRefused, Column: originColumn,
                Reason: "The invariant registry proposed a value for the origin column, which only the writer sets.");
            return;
        }

        if (DontMonitorStamp.NamedIn(decision.DerivedValues.Keys) is { } stampColumn)
        {
            run.Outcomes[row.Index] = new BulkWriteRowResult(
                row.Index, row.SourceId, BulkWriteRowStatus.Rejected, Code: BulkWriteCodes.DontMonitorWriterOwned, Column: stampColumn,
                Reason: "The invariant registry proposed a value for the Don't Monitor column, which only the writer sets.");
            return;
        }

        // The same value types a caller may supply (uac-r2 round 2): every one has a deep copy (CopyValue).
        if (decision.DerivedValues.FirstOrDefault(d => RowSupply.IsSupplied(d.Value) && d.Value is not RaisedAccessPermission && Canonical(d.Value) is null)
            is { Key: { } unsupported })
        {
            run.Outcomes[row.Index] = new BulkWriteRowResult(
                row.Index, row.SourceId, BulkWriteRowStatus.Rejected, Code: BulkWriteCodes.ValueUnsupported, Column: unsupported,
                Reason: "The invariant registry proposed a value of a type the writer does not send.");
            return;
        }

        bool IsRaise(string column) =>
            decision.DerivedValues[column] is RaisedAccessPermission
            && row.Stored is not null
            && string.Equals(column, RecordColumnSets.AccessPermissionColumn, StringComparison.Ordinal);

        var conflict = decision.DerivedValues.Keys.FirstOrDefault(column =>
            LandingColumns.WriterOwned.Contains(column)
            || string.Equals(column, OwnerColumn, StringComparison.OrdinalIgnoreCase)
            || (row.Attributes.TryGetValue(column, out var supplied) && RowSupply.IsSupplied(supplied))
            || (decision.DerivedValues[column] is RaisedAccessPermission && !IsRaise(column))
            || (row.Stored is { } stored
                && (!run.Read.Includes(column) // the stored row may hold a value this identity cannot see
                    || (!IsRaise(column)
                        && stored.Row.Attributes.TryGetValue(column, out var storedValue) && RowSupply.IsSupplied(storedValue)))));
        if (conflict is not null)
        {
            run.Outcomes[row.Index] = new BulkWriteRowResult(
                row.Index, row.SourceId, BulkWriteRowStatus.Rejected, Code: BulkWriteCodes.DerivationConflict, Column: conflict,
                Reason: "The invariant registry proposed a value for a supplied, stored, unread, owner or writer-owned column.");
            return;
        }

        if (run.IsLaterPass && decision.DerivedValues.FirstOrDefault(d => RowSupply.IsSupplied(d.Value)) is { Key: { } derived })
        {
            run.Outcomes[row.Index] = Rejected(row, BulkWriteCodes.DerivationConflict, derived) with
            {
                Reason = "The invariant registry proposed a value for another column than the pass fills.",
            };
            return;
        }

        if (written is not null && !decision.DerivedValues.Values.Any(RowSupply.IsSupplied))
        {
            run.Outcomes[row.Index] = WrittenAlready(row, written.Id);
            return;
        }

        foreach (var (column, value) in decision.DerivedValues)
        {
            if (value is RaisedAccessPermission raise)
            {
                _ = raise.For(row.Stored!.RowVersion); // judged on another version: a defect, found before anything is sent
                row.Raise = raise;
            }
            else if (RowSupply.IsSupplied(value))
            {
                row.Attributes[column] = CopyValue(value); // own copy: a registry keeping the reference cannot change a later build (uac-r2 round 2 nit)
            }
        }
    }

    /// <summary>The record of an Update of a first pass that holds what the source gives already (the row's own <c>sprk_sourceetag</c>), or null.
    /// An earlier send wrote that row.</summary>
    private static StoredRow? WrittenRecordOf(RunContext run, PreparedRow row) =>
        !run.IsLaterPass
        && row.Stored is { } stored
        && string.Equals(stored.Row.GetAttributeValue<string>(LandingColumns.SourceEtag), row.Etag, StringComparison.Ordinal)
            ? stored
            : null;

    /// <summary>A refusal of the writer's own that is not lasting: what was read, the owner it was handed or the call is why.</summary>
    private static BulkWriteRowResult Rejected(PreparedRow row, string code, string? column) =>
        new(row.Index, row.SourceId, BulkWriteRowStatus.Rejected, Code: code, Column: column);

    // ---------------------------------------------------------------------------------------------------------------------------
    // Sending. Every method that reaches a bulk send takes a RegistryClearedChunk (send guard, BulkRecordWriterSendGuardTests).
    // ---------------------------------------------------------------------------------------------------------------------------

    private async Task SendChunksAsync(RunContext run, List<RegistryClearedChunk> cleared, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // Every chunk starts at once; each REQUEST waits for a slot under the DOP cap (first come, first served, with a chunk's
        // follow-up requests ahead of new chunks). Entities are built only once a slot is taken, so waiting chunks hold no payload.
        var tasks = cleared.Select(chunk => RunChunkGuardedAsync(run, chunk, linked)).ToList();

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch when (run.FirstFailure is not null)
        {
            // A chunk failed and cancelled the others: surface ITS exception, not a sibling's cancellation.
            run.FirstFailure.Throw();
        }

        ct.ThrowIfCancellationRequested();
    }

    private async Task RunChunkGuardedAsync(RunContext run, RegistryClearedChunk cleared, CancellationTokenSource linked)
    {
        try
        {
            await RunChunkAsync(run, cleared, linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!(ex is OperationCanceledException && linked.IsCancellationRequested))
            {
                run.RecordFailure(ex);
            }

            await linked.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task RunChunkAsync(RunContext run, RegistryClearedChunk cleared, CancellationToken ct)
    {
        var chunk = cleared.Chunk;
        var started = _time.GetTimestamp();
        var sendable = chunk.Rows.Where(r => run.Outcomes[r.Index] is null).ToList();
        var creates = sendable.Where(r => r.Stored is null).ToList();
        var updates = sendable.Where(r => r.Stored is not null).ToList();
        if (creates.Count > 0)
        {
            await SendCreatesAsync(run, cleared, creates, followUp: false, reconciled: false, ct).ConfigureAwait(false);
        }

        if (updates.Count > 0)
        {
            await SendUpdatesAsync(run, cleared, updates, followUp: creates.Count > 0, ct).ConfigureAwait(false);
        }

        var outcomes = chunk.Rows.Select(r => run.Outcomes[r.Index]
            ?? throw new InvalidOperationException($"Row {r.Index} of chunk {chunk.Id} has no outcome.")).ToList();
        var confirmed = outcomes.All(IsConfirmed);
        var created = outcomes.Count(o => o.Status == BulkWriteRowStatus.Created);
        var updated = outcomes.Count(o => o.Status == BulkWriteRowStatus.Updated);
        var failed = outcomes.Count(o => o.Status == BulkWriteRowStatus.Failed);
        var rejected = outcomes.Count(o => o.Status == BulkWriteRowStatus.Rejected);

        if (confirmed)
        {
            var unwritten = outcomes
                .Where(o => o.Status is BulkWriteRowStatus.Failed or BulkWriteRowStatus.Rejected)
                .Select(o => new BulkWriteLedgerRow(o.SourceId!, o.Status, o.Code, o.Column, o.ErrorCode))
                .ToList();

            // Not the run's token: Dataverse has confirmed this chunk, so it is recorded even when a sibling chunk failed or the
            // caller cancelled meanwhile; otherwise the next run would resend it (NFR-05).
            await _ledger.RecordAsync(
                new BulkWriteLedgerEntry(
                    run.Request.BatchId, run.Request.Table, run.Request.Pass, run.Request.Level, run.Request.Round, chunk.Id, chunk.Hash,
                    run.Request.ChecksVersion, chunk.Rows.Count, created, updated, unwritten)
                {
                    DontMonitorStamped = outcomes.Count(o => o.IsDontMonitorStamped),
                },
                CancellationToken.None).ConfigureAwait(false);
            run.Metrics.ChunkRecorded();
        }
        else
        {
            run.Metrics.ChunkIncomplete();
        }

        _logger.Log(
            confirmed ? LogLevel.Information : LogLevel.Warning,
            "[BULK-WRITER] Chunk {ChunkId} of {Table} batch {BatchId}: {RowCount} rows, {CreatedCount} created, {UpdatedCount} updated, " +
            "{FailedCount} failed, {RejectedCount} rejected in {ElapsedMs} ms; recorded {Recorded} (correlation {CorrelationId})",
            chunk.Id, run.Request.Table, run.Request.BatchId, chunk.Rows.Count, created, updated, failed, rejected,
            (long)_time.GetElapsedTime(started).TotalMilliseconds, confirmed, run.Request.CorrelationId);
    }

    /// <summary>
    /// A row is settled when its outcome is LASTING: Dataverse confirmed that it wrote the row, its record was read and holds what the row
    /// writes (<see cref="BulkWriteCodes.NothingToWrite"/>, or <see cref="BulkWriteCodes.WrittenRowRefused"/> when that refusal is lasting), or
    /// Dataverse named a fault of the row's own data
    /// (the closed list <see cref="DataverseServiceClientImpl.RowDataErrorCodes"/>), or the row was refused for a lasting reason
    /// (<see cref="BulkWriteRowResult.IsLasting"/>, which the refusal itself states; no code is looked at). Only when
    /// every row of a chunk is settled is the chunk recorded as complete and its refusals replayed from the ledger. Anything else is read
    /// and judged again on the next run: a refusal that is not lasting, an unknown outcome, a throttle, and every row fault that is not on
    /// the list, one with an unknown code or no code included (a privilege, a missing table or column, a plug-in, a lookup target not
    /// loaded yet: what causes it can be put right without changing the row).
    /// </summary>
    internal static bool IsConfirmed(BulkWriteRowResult outcome) => outcome.Status switch
    {
        BulkWriteRowStatus.Created or BulkWriteRowStatus.Updated => true,
        BulkWriteRowStatus.Skipped => outcome.Code == BulkWriteCodes.NothingToWrite
                                      || (outcome.Code == BulkWriteCodes.WrittenRowRefused && outcome.IsLasting),
        BulkWriteRowStatus.Rejected => outcome.IsLasting,
        BulkWriteRowStatus.Failed => outcome.Code == BulkFaultCodes.RowFaulted
                                     && outcome.ErrorCode is { } errorCode
                                     && DataverseServiceClientImpl.RowDataErrorCodes.Contains(errorCode),
        _ => false,
    };

    /// <summary>
    /// Sends Create rows: <c>CreateMultiple</c> (or <c>ExecuteMultiple</c> after a fallback). A rolled-back request is halved
    /// and resent; an unknown outcome (a lost reply, a duplicate key) is first resolved by a keyed read (review F2), and only the
    /// rows found absent are created again, once. When that second request meets a duplicate key too, the key is not the landing key
    /// (another unique key of the table, or a record id): a duplicate refuses the whole create request, so nothing of it was written, and
    /// the rows are sent one by one, which writes the others and names the row that collides.
    /// </summary>
    private async Task SendCreatesAsync(
        RunContext run, RegistryClearedChunk cleared, IReadOnlyList<PreparedRow> rows, bool followUp, bool reconciled, CancellationToken ct)
    {
        var chunk = cleared.Chunk;
        if (run.FellBackToExecuteMultiple)
        {
            await SendCreatesRowByRowAsync(run, cleared, rows, followUp, reconciled, ct).ConfigureAwait(false);
            return;
        }

        var result = await SendWithThrottleAsync(
            run,
            token => _entities.CreateMultipleAsync(rows.Select(r => CreateTargetOf(run, r)).ToList(), suppressFlows: true, token),
            followUp,
            ct).ConfigureAwait(false);

        if (result.RequestFaultCode is null || result.RequestFaultCode == BulkFaultCodes.Throttled)
        {
            // Success, or still throttled after every retry (rows NotSent: nothing ran; the chunk stays unrecorded).
            ApplyOutcomes(run, rows, result);
            await RecordConfirmedCreatesAsync(run, rows).ConfigureAwait(false);
            return;
        }

        if (result.RequestFaultCode == BulkFaultCodes.MessageNotSupported)
        {
            if (run.MarkFallBack())
            {
                _logger.LogWarning(
                    "[BULK-WRITER] {Table} does not support {MessageName}; falling back to ExecuteMultiple (batch {BatchId}, correlation {CorrelationId})",
                    run.Request.Table, result.MessageName, run.Request.BatchId, run.Request.CorrelationId);
            }

            await SendCreatesRowByRowAsync(run, cleared, rows, followUp: true, reconciled, ct).ConfigureAwait(false);
            return;
        }

        run.Metrics.FailedRequest();
        if (result.OutcomeUnknown)
        {
            var requestErrorCode = result.Rows.FirstOrDefault()?.ErrorCode;
            var otherKeyTaken = reconciled && requestErrorCode is { } code && DataverseServiceClientImpl.DuplicateKeyErrorCodes.Contains(code);
            _logger.LogWarning(
                "[BULK-WRITER] Chunk {ChunkId} of {Table} batch {BatchId}: {MessageName} of {RowCount} rows has an unknown outcome " +
                "(error code {ErrorCode}); {Action} (correlation {CorrelationId})",
                chunk.Id, run.Request.Table, run.Request.BatchId, result.MessageName, rows.Count, requestErrorCode,
                otherKeyTaken ? "sending row by row to name the row whose other key is taken"
                    : reconciled ? "left unconfirmed for the next run" : "reading the rows by key",
                run.Request.CorrelationId);

            if (otherKeyTaken)
            {
                await SendCreatesRowByRowAsync(run, cleared, rows, followUp: true, reconciled: true, ct).ConfigureAwait(false);
                return;
            }

            if (reconciled)
            {
                ApplyOutcomes(run, rows, result);
                return;
            }

            var absent = await ReconcileCreatesAsync(run, rows, ct).ConfigureAwait(false);
            if (absent.Count > 0)
            {
                await SendCreatesAsync(run, cleared, absent, followUp: true, reconciled: true, ct).ConfigureAwait(false);
            }

            return;
        }

        // Rolled back: nothing of this request was applied. Split, ending in continue-on-error.
        var split = rows.Count > run.Options.MinSplitSize;
        _logger.LogWarning(
            "[BULK-WRITER] Chunk {ChunkId} of {Table} batch {BatchId}: {MessageName} of {RowCount} rows failed ({Code}); {Action} " +
            "(correlation {CorrelationId})",
            chunk.Id, run.Request.Table, run.Request.BatchId, result.MessageName, rows.Count, result.RequestFaultCode,
            split ? "splitting" : "sending row by row with ExecuteMultiple", run.Request.CorrelationId);

        if (split)
        {
            var half = rows.Count / 2;
            await SendCreatesAsync(run, cleared, rows.Take(half).ToList(), followUp: true, reconciled, ct).ConfigureAwait(false);
            await SendCreatesAsync(run, cleared, rows.Skip(half).ToList(), followUp: true, reconciled, ct).ConfigureAwait(false);
            return;
        }

        await SendCreatesRowByRowAsync(run, cleared, rows, followUp: true, reconciled, ct).ConfigureAwait(false);
    }

    /// <summary>A loaded row starts no cloud flow. The parameter counts on the request that writes the row, not on the batch around it.</summary>
    private static OrganizationRequest WithoutFlows(OrganizationRequest request)
    {
        request.Parameters[WriteRequestParameters.SuppressFlows] = true;
        return request;
    }

    /// <summary>
    /// Sends Create rows as one continue-on-error <c>ExecuteMultiple</c> of <c>CreateRequest</c>s, so each bad row is named. A
    /// row whose outcome is unknown or that met a duplicate key is resolved by a keyed read (once).
    /// </summary>
    private async Task SendCreatesRowByRowAsync(
        RunContext run, RegistryClearedChunk cleared, IReadOnlyList<PreparedRow> rows, bool followUp, bool reconciled, CancellationToken ct)
    {
        run.Metrics.ExecuteMultipleRequest();
        var result = await SendWithThrottleAsync(
            run,
            token => _entities.ExecuteMultipleContinueOnErrorAsync(
                rows.Select(r => WithoutFlows(new CreateRequest { Target = CreateTargetOf(run, r) })).ToList(),
                token),
            followUp,
            ct).ConfigureAwait(false);
        ApplyOutcomes(run, rows, result);
        await RecordConfirmedCreatesAsync(run, rows).ConfigureAwait(false);

        if (reconciled)
        {
            return;
        }

        var unknown = rows.Where(r => run.Outcomes[r.Index] is { Status: BulkWriteRowStatus.Failed } outcome
                                      && (outcome.Code == BulkFaultCodes.OutcomeUnknown
                                          || (outcome.ErrorCode is { } errorCode && DataverseServiceClientImpl.DuplicateKeyErrorCodes.Contains(errorCode))))
            .ToList();
        if (unknown.Count == 0)
        {
            return;
        }

        var absent = await ReconcileCreatesAsync(run, unknown, ct).ConfigureAwait(false);
        if (absent.Count > 0)
        {
            await SendCreatesRowByRowAsync(run, cleared, absent, followUp: true, reconciled: true, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Resolves Create rows whose outcome is unknown by a keyed read (review F2): a stored row carrying THIS batch's
    /// <c>sprk_importbatch</c> and the row's key is reported Created (an earlier attempt wrote it), unless its origin is refused
    /// (<see cref="OriginRefusal"/>) or was not read (outcome unknown: the create may have landed), unless it is not known to be this batch's
    /// own create (<see cref="CreatorRefusal"/>), and a stamped row also unless its record is as the create left it
    /// (<see cref="StampedRowAlreadyThere"/>); another batch's (or none's) is rejected <see cref="BulkWriteCodes.RowOwnedByOtherBatch"/>; two stored rows leave the row undecided. Returns the rows no
    /// stored row holds: those were not applied and may be created. A failed read leaves every row unconfirmed (Failed,
    /// outcome unknown) for the next run.
    /// </summary>
    private async Task<List<PreparedRow>> ReconcileCreatesAsync(RunContext run, IReadOnlyList<PreparedRow> rows, CancellationToken ct)
    {
        var stored = await ReadStoredRowsAsync(run, rows, ct).ConfigureAwait(false);
        var absent = new List<PreparedRow>();
        foreach (var row in rows)
        {
            if (stored is null)
            {
                run.Outcomes[row.Index] = new BulkWriteRowResult(
                    row.Index, row.SourceId, BulkWriteRowStatus.Failed, Code: BulkFaultCodes.OutcomeUnknown);
                continue;
            }

            if (!stored.TryGetValue(row.SourceId, out var matches))
            {
                absent.Add(row);
                continue;
            }

            run.Outcomes[row.Index] = matches.Count != 1
                ? Rejected(row, BulkWriteCodes.OperationUndecided, LandingColumns.SourceId)
                : !IsThisBatchRow(run, row, matches[0])
                    ? Rejected(row, BulkWriteCodes.RowOwnedByOtherBatch, LandingColumns.ImportBatch)
                    : OriginRefusalAfterCreate(run, row, matches[0])
                      ?? CreatorRefusal(run, row, matches[0], afterCreate: true)
                      ?? (row.StampDontMonitor ? StampedRowAlreadyThere(run, row, matches[0], afterCreate: true) : null)
                      ?? new BulkWriteRowResult(row.Index, row.SourceId, BulkWriteRowStatus.Created, Id: matches[0].Id);
        }

        if (stored is not null)
        {
            await RecordCreatedAsync(run, rows.Select(row => OwnCreateFound(run, row, stored.GetValueOrDefault(row.SourceId)))).ConfigureAwait(false);
        }

        return absent;
    }

    /// <summary><see cref="OriginRefusal"/> of a record found after an ambiguous create. "Rejected" says nothing was written, which is not
    /// known when the origin was not read: that row is Failed, outcome unknown, like a read that failed.</summary>
    private static BulkWriteRowResult? OriginRefusalAfterCreate(RunContext run, PreparedRow row, Entity stored)
    {
        var refusal = OriginRefusal(run, row, stored);
        return refusal is not { Code: BulkWriteCodes.DerivationConflict }
            ? refusal
            : refusal with
            {
                Status = BulkWriteRowStatus.Failed,
                Code = BulkFaultCodes.OutcomeUnknown,
                Reason = "A record of this batch holds the key, but its origin was not read, so the create is not confirmed.",
            };
    }

    /// <summary>
    /// Sends Update rows as one continue-on-error <c>ExecuteMultiple</c> of <c>UpdateRequest</c>s, each with
    /// <see cref="ConcurrencyBehavior.IfRowVersionMatches"/> on the keyed read's row version (contract §2.7). A version conflict
    /// is rejected <see cref="BulkWriteCodes.ConcurrentEdit"/> and never retried here: Dataverse wrote nothing, and the next run
    /// reads the row again. On a later pass the record is read once more first (<see cref="LaterOutcome"/>): this call's own write may have
    /// landed before the answer, and then the row is done.
    /// </summary>
    private async Task SendUpdatesAsync(
        RunContext run, RegistryClearedChunk cleared, IReadOnlyList<PreparedRow> rows, bool followUp, CancellationToken ct)
    {
        run.Metrics.ExecuteMultipleRequest();
        var result = await SendWithThrottleAsync(
            run,
            token => _entities.ExecuteMultipleContinueOnErrorAsync(
                rows.Select(r => WithoutFlows(new UpdateRequest
                {
                    Target = BuildUpdateTarget(run, r),
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
                }))
                    .ToList(),
                token),
            followUp,
            ct).ConfigureAwait(false);
        ApplyOutcomes(run, rows, result);

        var conflicting = new List<PreparedRow>();
        foreach (var row in rows)
        {
            if (run.Outcomes[row.Index] is { Status: BulkWriteRowStatus.Failed, ErrorCode: ConcurrencyVersionMismatchErrorCode } outcome)
            {
                run.Outcomes[row.Index] = new BulkWriteRowResult(
                    row.Index, row.SourceId, BulkWriteRowStatus.Rejected, Code: BulkWriteCodes.ConcurrentEdit,
                    Column: LandingColumns.SourceId, ErrorCode: outcome.ErrorCode);
                conflicting.Add(row);
            }
        }

        if (run.IsLaterPass && conflicting.Count > 0
            && await ReadStoredRowsAsync(run, conflicting, ct).ConfigureAwait(false) is { } now)
        {
            foreach (var row in conflicting)
            {
                run.Outcomes[row.Index] = LaterOutcome(run, row, now.GetValueOrDefault(row.SourceId)) ?? run.Outcomes[row.Index];
            }
        }

        var conflicts = conflicting.Count(row => run.Outcomes[row.Index]!.Code == BulkWriteCodes.ConcurrentEdit);

        if (conflicts > 0)
        {
            _logger.LogWarning(
                "[BULK-WRITER] Chunk {ChunkId} of {Table} batch {BatchId}: {ConflictCount} rows changed after the keyed read; rejected " +
                "{Code}, not retried (correlation {CorrelationId})",
                cleared.Chunk.Id, run.Request.Table, run.Request.BatchId, conflicts, BulkWriteCodes.ConcurrentEdit, run.Request.CorrelationId);
        }
    }

    /// <summary>
    /// Sends one request under the DOP cap: takes a slot, sends, reads the response's hint BEFORE freeing the slot (so a lowered
    /// hint governs the next request), then frees it. A throttled request waits its <c>Retry-After</c> without holding a slot and
    /// goes again ahead of new chunks.
    /// </summary>
    private async Task<BulkMessageResult> SendWithThrottleAsync(
        RunContext run, Func<CancellationToken, Task<BulkMessageResult>> send, bool followUp, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await run.Gate.WaitAsync(ahead: followUp || attempt > 0, ct).ConfigureAwait(false);
            BulkMessageResult result;
            try
            {
                result = await send(ct).ConfigureAwait(false);
                run.Gate.Observe(result.RecommendedDegreesOfParallelism);
            }
            finally
            {
                run.Gate.Release();
            }

            run.Metrics.Request();
            if (result.RequestFaultCode != BulkFaultCodes.Throttled)
            {
                return result;
            }

            run.Metrics.Throttled();
            if (attempt >= run.Options.MaxThrottleRetries)
            {
                _logger.LogWarning(
                    "[BULK-WRITER] {Table} batch {BatchId}: {MessageName} still throttled after {Attempts} attempts; rows left unconfirmed " +
                    "(correlation {CorrelationId})",
                    run.Request.Table, run.Request.BatchId, result.MessageName, attempt + 1, run.Request.CorrelationId);
                return result;
            }

            var wait = result.RetryAfterTotal > TimeSpan.Zero ? result.RetryAfterTotal : FallbackRetryAfter;
            run.Metrics.Waited(wait);
            _logger.LogInformation(
                "[BULK-WRITER] {Table} batch {BatchId}: {MessageName} throttled; waiting {RetryAfterMs} ms before resending " +
                "(correlation {CorrelationId})",
                run.Request.Table, run.Request.BatchId, result.MessageName, (long)wait.TotalMilliseconds, run.Request.CorrelationId);
            await Task.Delay(wait, _time, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The outcome Dataverse gave each row. A create confirmed without the record's id is an unknown outcome: the ledger cannot name the
    /// record, so a keyed read has to find it.</summary>
    private static void ApplyOutcomes(RunContext run, IReadOnlyList<PreparedRow> rows, BulkMessageResult result)
    {
        var matched = result.Rows.Count == rows.Count;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var outcome = matched ? result.Rows[i] : null;
            run.Outcomes[row.Index] = outcome?.Kind switch
            {
                BulkRowOutcomeKind.Created when outcome.Id is null || outcome.Id == Guid.Empty =>
                    new BulkWriteRowResult(row.Index, row.SourceId, BulkWriteRowStatus.Failed, Code: BulkFaultCodes.OutcomeUnknown),
                BulkRowOutcomeKind.Created => new BulkWriteRowResult(row.Index, row.SourceId, BulkWriteRowStatus.Created, Id: outcome.Id)
                {
                    IsDontMonitorStamped = row.StampDontMonitor,
                },
                BulkRowOutcomeKind.Updated => new BulkWriteRowResult(row.Index, row.SourceId, BulkWriteRowStatus.Updated, Id: outcome.Id),
                _ => new BulkWriteRowResult(
                    row.Index,
                    row.SourceId,
                    BulkWriteRowStatus.Failed,
                    Code: row.StampDontMonitor && outcome is { ErrorCode: { } errorCode } && SecuredColumnWriteErrorCodes.Contains(errorCode)
                        ? BulkWriteCodes.DontMonitorFieldSecurityRefused
                        : outcome?.FaultCode ?? BulkFaultCodes.OutcomeUnknown,
                    Reason: outcome?.Message,
                    ErrorCode: outcome?.ErrorCode),
            };
        }
    }

    private static BulkWriteResult BuildResult(RunContext run, List<ChunkPlan> chunks, TimeSpan elapsed)
    {
        var rows = new BulkWriteRowResult[run.Outcomes.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            rows[i] = run.Outcomes[i] ?? throw new InvalidOperationException($"Row {i} has no outcome.");
        }

        var created = run.Request.Rows.Select(row => row.SourceId).OfType<string>().Distinct(SourceKey.Comparer)
            .Select(run.Created.GetValueOrDefault).OfType<BulkWriteCreatedRecord>().ToList();
        return new BulkWriteResult
        {
            Rows = rows,
            Metrics = run.Metrics.Snapshot(run, chunks, elapsed),
            TriggerPolicyHash = run.Request.TriggerPolicy?.Hash,
            BatchCreatedCount = created.Count,
            DontMonitorStampedCount = created.Count(record => record.DontMonitorStamped),
        };
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Per-call state
    // ---------------------------------------------------------------------------------------------------------------------------

    internal sealed record PreparedRow(int Index, string SourceId, string Etag, Dictionary<string, object?> Attributes)
    {
        /// <summary>True when a column of the source names the owner, in any form, blank or not; none is in <see cref="Attributes"/>.</summary>
        public bool SourceNamesOwner { get; init; }

        /// <summary>The row's supplied columns as planned. On a later pass <see cref="Attributes"/> are the ones still to be written.</summary>
        public FrozenDictionary<string, object?> Supplied { get; init; } = FrozenDictionary<string, object?>.Empty;

        /// <summary>The caller's <see cref="BulkWriteRow.MappedCreatorId"/>.</summary>
        public Guid? MappedCreatorId { get; init; }

        /// <summary>True when the trigger policy stamps the row on its create. Such a row never becomes an Update: see
        /// <see cref="StampedRowAlreadyThere"/>.</summary>
        public bool StampDontMonitor { get; init; }

        /// <summary>Set by the keyed read: the stored row this row updates; null for a Create.</summary>
        public StoredRow? Stored { get; set; }

        /// <summary>Set by the keyed read for a Create: the row's <see cref="BulkWriteRow.Owner"/> then, as a value (null: none given).</summary>
        public CapturedOwner? Owner { get; set; }

        /// <summary>Set by the registry's decision on an Update: the stricter Access Permission that replaces the stored one.</summary>
        public RaisedAccessPermission? Raise { get; set; }
    }

    /// <summary>
    /// A Create row's owner, captured at classification as an immutable (table, id) value (uac-r2 review round 1): the seam binds
    /// a new <see cref="EntityReference"/> from it on every build, so no shared object can carry a different owner to the send.
    /// </summary>
    internal readonly record struct CapturedOwner(string Table, Guid Id)
    {
        /// <summary><paramref name="owner"/>, copied; null when there is none.</summary>
        public static CapturedOwner? Of(EntityReference? owner) =>
            owner is null ? null : new CapturedOwner(owner.LogicalName, owner.Id);
    }

    /// <summary>The stored row a row updates: its id, the row version the Update is checked against, and the row as read.</summary>
    internal sealed record StoredRow(Guid Id, string RowVersion, Entity Row);

    /// <summary>The records a call is still to write, once every pending chunk is classified: those its rows update, those the source gives
    /// an id, and all by landing key. A row that is refused, or whose chunk the ledger holds complete, is not written.</summary>
    private sealed record RowsOfThisCall(IReadOnlySet<Guid> Ids, IReadOnlySet<string> SourceIds)
    {
        public static RowsOfThisCall None { get; } = new(new HashSet<Guid>(), new HashSet<string>());

        public static RowsOfThisCall Of(RunContext run, IEnumerable<ChunkPlan> pending)
        {
            var ids = new HashSet<Guid>();
            var sourceIds = new HashSet<string>(SourceKey.Comparer);
            foreach (var row in pending.SelectMany(chunk => chunk.Rows).Where(row => run.Outcomes[row.Index] is null))
            {
                sourceIds.Add(row.SourceId);
                if (row.Stored is { } stored)
                {
                    ids.Add(stored.Id);
                }
                else if (RegardingPair.TryReadId(row.Attributes.GetValueOrDefault(run.Request.Table + "id"), out var given))
                {
                    ids.Add(given);
                }
            }

            return new RowsOfThisCall(ids, sourceIds);
        }

        /// <summary>Whether <paramref name="reference"/>, to the call's table, names one of them, by id or by landing key.</summary>
        public bool Holds(BulkWriteRequest request, EntityReference reference) =>
            Ids.Contains(reference.Id)
            || (reference.KeyAttributes.TryGetValue(LandingColumns.SourceId, out var sourceId)
                && sourceId is string id
                && SourceIds.Contains(id)
                && reference.KeyAttributes.TryGetValue(LandingColumns.SourceSystem, out var system)
                && string.Equals(system as string, request.SourceSystem, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class ChunkPlan(int index, string id, string hash, List<PreparedRow> rows)
    {
        public int Index { get; } = index;
        public string Id { get; } = id;
        public string Hash { get; } = hash;
        public List<PreparedRow> Rows { get; } = rows;
        public bool CompleteInLedger { get; set; }
    }

    /// <summary>
    /// Proof that the invariant registry has run on a chunk, required by every method that sends (contract §2.8 send guard).
    /// Enforced twice: by the COMPILER (the constructor is private, so only <see cref="AfterRegistryAsync"/>, which runs the
    /// registry first, can make one; uac-r2 review round 1) and by <c>tests/Spaarke.ArchTests/BulkRecordWriterSendGuardTests.cs</c>.
    /// </summary>
    private sealed class RegistryClearedChunk
    {
        private RegistryClearedChunk(ChunkPlan chunk) => Chunk = chunk;

        public ChunkPlan Chunk { get; }

        /// <summary>
        /// The only way to obtain a token: runs <paramref name="registry"/> over <paramref name="targets"/> (when there are any),
        /// hands its decisions to <paramref name="apply"/>, then returns the chunk's token. A registry that answers a different
        /// number of decisions fails the call with nothing sent.
        /// </summary>
        public static async Task<RegistryClearedChunk> AfterRegistryAsync(
            IRecordInvariantRegistry registry,
            string table,
            ChunkPlan chunk,
            IReadOnlyList<InvariantRow> targets,
            InvariantWriteContext context,
            Action<IReadOnlyList<InvariantRowDecision>> apply,
            CancellationToken ct)
        {
            if (targets.Count > 0)
            {
                var decisions = await registry.EvaluateAsync(table, targets, context, ct).ConfigureAwait(false);
                if (decisions is null || decisions.Count != targets.Count)
                {
                    throw new InvalidOperationException(
                        $"The invariant registry returned {decisions?.Count ?? 0} decisions for {targets.Count} rows of chunk " +
                        $"{chunk.Id}; nothing was sent.");
                }

                apply(decisions);
            }

            return new RegistryClearedChunk(chunk);
        }
    }

    private sealed class RunContext(BulkWriteRequest request, BulkWriterOptions options, DegreeOfParallelismGate gate)
    {
        private int _fellBack;

        public BulkWriteRequest Request { get; } = request;
        public bool IsLaterPass { get; } = request.Pass == BulkWritePass.Later;
        public BulkWriterOptions Options { get; } = options;
        public DegreeOfParallelismGate Gate { get; } = gate;
        public BulkWriteRowResult?[] Outcomes { get; } = new BulkWriteRowResult?[request.Rows.Count];
        public MetricsAccumulator Metrics { get; } = new();
        private ExceptionDispatchInfo? _firstFailure;

        public bool Resumed { get; set; }
        public bool LedgerHadEntries { get; set; }

        /// <summary>The records this batch created, as the ledger names them, by source id. Chunks add to it in parallel. Empty on a later
        /// pass.</summary>
        public ConcurrentDictionary<string, BulkWriteCreatedRecord> Created { get; } = new(SourceKey.Comparer);
        public ExceptionDispatchInfo? FirstFailure => Volatile.Read(ref _firstFailure);

        /// <summary>Keeps the first real failure of the run (a sibling's cancellation is not one).</summary>
        public void RecordFailure(Exception ex) =>
            Interlocked.CompareExchange(ref _firstFailure, ExceptionDispatchInfo.Capture(ex), null);
        public bool StampSource { get; set; }

        /// <summary>What the keyed read really reads (<see cref="ReadableColumnsAsync"/>); nothing until it is established.</summary>
        public StoredColumns Read { get; set; } = StoredColumns.Of();

        /// <summary>False once this call read the batch's status as Loading; null until then.</summary>
        public bool? BatchReleased { get; set; }

        /// <summary>The records this call is still to write; none until every pending chunk is classified.</summary>
        public RowsOfThisCall Writes { get; set; } = RowsOfThisCall.None;
        public bool FellBackToExecuteMultiple => Volatile.Read(ref _fellBack) == 1;

        /// <summary>True for the first caller only (one log line per call).</summary>
        public bool MarkFallBack() => Interlocked.Exchange(ref _fellBack, 1) == 0;
    }

    private sealed class MetricsAccumulator
    {
        private readonly object _sync = new();
        private int _requests;
        private int _failedRequests;
        private int _executeMultiple;
        private int _throttles;
        private int _keyedReads;
        private TimeSpan _waited;
        private int _recorded;
        private int _incomplete;

        public void Request() => Interlocked.Increment(ref _requests);
        public void FailedRequest() => Interlocked.Increment(ref _failedRequests);
        public void ExecuteMultipleRequest() => Interlocked.Increment(ref _executeMultiple);
        public void Throttled() => Interlocked.Increment(ref _throttles);
        public void KeyedRead() => Interlocked.Increment(ref _keyedReads);
        public void ChunkRecorded() => Interlocked.Increment(ref _recorded);
        public void ChunkIncomplete() => Interlocked.Increment(ref _incomplete);

        public void Waited(TimeSpan wait)
        {
            lock (_sync)
            {
                _waited += wait;
            }
        }

        public BulkWriteMetrics Snapshot(RunContext run, List<ChunkPlan> chunks, TimeSpan elapsed)
        {
            lock (_sync)
            {
                return new BulkWriteMetrics
                {
                    ChunkCount = chunks.Count,
                    ChunksSkippedFromLedger = chunks.Count(c => c.CompleteInLedger),
                    ChunksRecorded = _recorded,
                    ChunksIncomplete = _incomplete,
                    Requests = _requests,
                    FailedRequests = _failedRequests,
                    ExecuteMultipleRequests = _executeMultiple,
                    FellBackToExecuteMultiple = run.FellBackToExecuteMultiple,
                    ThrottleCount = _throttles,
                    KeyedReads = _keyedReads,
                    RetryAfterTotal = _waited,
                    InitialDopHint = run.Gate.InitialHint,
                    FinalDopCap = run.Gate.Cap,
                    Elapsed = elapsed,
                };
            }
        }
    }
}

/// <summary>
/// Bounds how many requests the writer has in flight: never more than the server's DOP hint (lowered, never raised, by
/// <see cref="BulkWriterOptions.MaxDegreeOfParallelism"/>). Until the first hint arrives the cap is 1; the first hint is adopted
/// at once, and later hints only when <see cref="BulkWriterOptions.DopRefreshInterval"/> has passed since the last adoption.
/// A lowered cap holds back new requests until the in-flight count is under it; it never cancels one already running.
/// Waiters are served first come, first served, except that a chunk's follow-up requests (splits, ExecuteMultiple, throttle
/// retries) go ahead of new chunks, so a started chunk finishes before the next one begins.
/// </summary>
internal sealed class DegreeOfParallelismGate
{
    private readonly object _sync = new();
    private readonly Queue<TaskCompletionSource> _ahead = new();
    private readonly Queue<TaskCompletionSource> _waiters = new();
    private readonly int _optionsCap;
    private readonly TimeSpan _refreshInterval;
    private readonly TimeProvider _time;
    private int _cap = 1;
    private int _inFlight;
    private int? _latestHint;
    private DateTimeOffset? _lastAdopted;

    public DegreeOfParallelismGate(int? maxDegreeOfParallelism, TimeSpan refreshInterval, TimeProvider time)
    {
        _optionsCap = maxDegreeOfParallelism ?? int.MaxValue;
        _refreshInterval = refreshInterval;
        _time = time;
    }

    /// <summary>The first hint adopted; null until one arrives.</summary>
    public int? InitialHint { get; private set; }

    /// <summary>The cap in force now.</summary>
    public int Cap
    {
        get
        {
            lock (_sync)
            {
                return _cap;
            }
        }
    }

    /// <summary>
    /// Completes when a slot is free under the current cap. <paramref name="ahead"/> queues the waiter before every new-chunk
    /// waiter (still first come, first served among themselves).
    /// </summary>
    public Task WaitAsync(bool ahead, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_sync)
        {
            RefreshIfDue();
            if (_ahead.Count == 0 && (ahead || _waiters.Count == 0) && _inFlight < _cap)
            {
                _inFlight++;
                return Task.CompletedTask;
            }

            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            (ahead ? _ahead : _waiters).Enqueue(waiter);
            if (ct.CanBeCanceled)
            {
                var registration = ct.Register(() => waiter.TrySetCanceled(ct));
                waiter.Task.ContinueWith(_ => registration.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }

            return waiter.Task;
        }
    }

    /// <summary>Frees a slot taken by <see cref="WaitAsync"/>.</summary>
    public void Release()
    {
        lock (_sync)
        {
            _inFlight--;
            RefreshIfDue();
            Pump();
        }
    }

    /// <summary>Records the hint a response carried (null or non-positive: ignored).</summary>
    public void Observe(int? hint)
    {
        if (hint is not > 0)
        {
            return;
        }

        lock (_sync)
        {
            _latestHint = hint;
            if (_lastAdopted is null)
            {
                InitialHint = hint;
                Adopt(hint.Value);
            }
            else
            {
                RefreshIfDue();
            }

            Pump();
        }
    }

    private void RefreshIfDue()
    {
        if (_lastAdopted is { } last && _latestHint is { } hint && _time.GetUtcNow() - last >= _refreshInterval)
        {
            Adopt(hint);
        }
    }

    private void Adopt(int hint)
    {
        _cap = Math.Max(1, Math.Min(hint, _optionsCap));
        _lastAdopted = _time.GetUtcNow();
    }

    private void Pump()
    {
        while (_inFlight < _cap && (_ahead.Count > 0 || _waiters.Count > 0))
        {
            var waiter = _ahead.Count > 0 ? _ahead.Dequeue() : _waiters.Dequeue();
            if (waiter.TrySetResult())
            {
                _inFlight++;
            }
        }
    }
}
