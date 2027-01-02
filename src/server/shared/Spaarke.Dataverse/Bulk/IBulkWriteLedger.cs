using System.Collections.Concurrent;

namespace Spaarke.Dataverse.Bulk;

/// <summary>
/// A row of a completed chunk that was not written: a lasting refusal (<see cref="BulkWriteRowResult.IsLasting"/>), or a fault of the
/// row's own data (<see cref="DataverseServiceClientImpl.RowDataErrorCodes"/>). Kept in the ledger so a resumed run still reports it by name (FR-14) after the run that sent it was stopped before
/// returning its result.
/// </summary>
/// <param name="SourceId">The row's source id.</param>
/// <param name="Status"><see cref="BulkWriteRowStatus.Rejected"/> or <see cref="BulkWriteRowStatus.Failed"/>.</param>
/// <param name="Code">The row's stable code.</param>
/// <param name="Column">The column at fault, when known.</param>
/// <param name="ErrorCode">Dataverse's error code for a faulted row.</param>
public sealed record BulkWriteLedgerRow(string SourceId, BulkWriteRowStatus Status, string? Code, string? Column, int? ErrorCode);

/// <summary>
/// One completed chunk, as the writer records it once every row of it has a lasting outcome (FR-14).
/// </summary>
/// <remarks>
/// An entry without <see cref="Unwritten"/> rows holds under every release of the checks. One with such rows holds only under its own
/// <see cref="ChecksVersion"/>: under another release the chunk is judged again and gets an entry of its own beside this one. A row that
/// one of several entries does not list as unwritten is written. So
/// <see cref="Created"/> and <see cref="Updated"/> say what the call that made the entry did, and are never added up; what a batch created is
/// <see cref="IBulkWriteLedger.ReadCreatedAsync"/>.
/// </remarks>
/// <param name="BatchId">The import batch.</param>
/// <param name="Table">The table logical name.</param>
/// <param name="Pass">The pass the chunk was written in.</param>
/// <param name="Level">The level of its rows among the rows of their table.</param>
/// <param name="Round">The round of the load (<see cref="BulkWriteRequest.Round"/>).</param>
/// <param name="ChunkId">The chunk's id: <c>c</c> plus its six-digit index over the deduplicated, key-sorted rows (matches the
/// staging store's chunk-id rule <c>^[a-z0-9][a-z0-9_-]{0,79}$</c>).</param>
/// <param name="ChunkHash">SHA-256 (hex) over the pass, the level, the source system, the trigger policy's hash when there is one, and each row's landing key
/// and etag, in order.</param>
/// <param name="ChecksVersion">The release of the checks that judged the chunk (<see cref="BulkWriteRequest.ChecksVersion"/>).</param>
/// <param name="RowCount">Rows in the chunk.</param>
/// <param name="Created">Rows the call reported created.</param>
/// <param name="Updated">Rows the call reported updated.</param>
/// <param name="Unwritten">The chunk's rows that were not written (lasting refusals and faults of a row's own data), in key order;
/// empty when every row was written. Codes only: no column values and no fault text.</param>
public sealed record BulkWriteLedgerEntry(
    Guid BatchId,
    string Table,
    BulkWritePass Pass,
    int Level,
    int Round,
    string ChunkId,
    string ChunkHash,
    string ChecksVersion,
    int RowCount,
    int Created,
    int Updated,
    IReadOnlyList<BulkWriteLedgerRow> Unwritten)
{
    /// <summary>The chunk's rows whose record was confirmed to carry the Don't Monitor stamp when the chunk was judged
    /// (<see cref="BulkWriteRowResult.IsDontMonitorStamped"/>).</summary>
    public required int DontMonitorStamped { get; init; }

    /// <summary>True when <paramref name="other"/> records the same chunk outcome (the list compared by content).</summary>
    public bool SameContentAs(BulkWriteLedgerEntry other) =>
        other is not null &&
        BatchId == other.BatchId &&
        string.Equals(Table, other.Table, StringComparison.Ordinal) &&
        Pass == other.Pass &&
        Level == other.Level &&
        Round == other.Round &&
        string.Equals(ChunkId, other.ChunkId, StringComparison.Ordinal) &&
        string.Equals(ChunkHash, other.ChunkHash, StringComparison.Ordinal) &&
        string.Equals(ChecksVersion, other.ChecksVersion, StringComparison.Ordinal) &&
        RowCount == other.RowCount &&
        Created == other.Created &&
        Updated == other.Updated &&
        DontMonitorStamped == other.DontMonitorStamped &&
        Unwritten.SequenceEqual(other.Unwritten);
}

/// <summary>A record a batch created, for one source row.</summary>
/// <param name="SourceId">The row's source id.</param>
/// <param name="RecordId">The record's id.</param>
/// <param name="DontMonitorStamped">Whether the record is confirmed to carry the Don't Monitor stamp.</param>
public sealed record BulkWriteCreatedRecord(string SourceId, Guid RecordId, bool DontMonitorStamped)
{
    /// <summary>True when <paramref name="other"/> says the same of the same source row (<see cref="SourceKey.Comparer"/>).</summary>
    public bool SameContentAs(BulkWriteCreatedRecord other) =>
        other is not null
        && SourceKey.Comparer.Equals(SourceId, other.SourceId)
        && RecordId == other.RecordId
        && DontMonitorStamped == other.DontMonitorStamped;
}

/// <summary>
/// The run ledger seam (FR-14, design §7.2). It lives in staging, not Dataverse. The caller supplies it; the writer never chooses a store.
/// </summary>
/// <remarks>
/// Everything in it is create-only. Recording what already stands there with the same content succeeds and changes nothing; with
/// different content it throws (a second writer, or a changed input, must never overwrite a completed chunk or a created record).
/// </remarks>
public interface IBulkWriteLedger
{
    /// <summary>The completed chunks of (<paramref name="batchId"/>, <paramref name="table"/>, <paramref name="pass"/>,
    /// <paramref name="level"/>, <paramref name="round"/>) under every release of the checks, in any order. Those of another pass, level or
    /// round are never among them.</summary>
    Task<IReadOnlyList<BulkWriteLedgerEntry>> ReadAsync(
        Guid batchId, string table, BulkWritePass pass, int level, int round, CancellationToken ct = default);

    /// <summary>Records a completed chunk (create-only per chunk and <see cref="BulkWriteLedgerEntry.ChecksVersion"/>).</summary>
    Task RecordAsync(BulkWriteLedgerEntry entry, CancellationToken ct = default);

    /// <summary>
    /// Records, before the writer's first request for (<paramref name="batchId"/>, <paramref name="table"/>, <paramref name="pass"/>,
    /// <paramref name="level"/>, <paramref name="round"/>), that a send has started (create-only). Returns true when this call created the
    /// marker, false when it already existed: then an earlier run may have reached Dataverse with a chunk it never recorded, and the writer
    /// re-sends by key (K4).
    /// </summary>
    Task<bool> MarkStartedAsync(Guid batchId, string table, BulkWritePass pass, int level, int round, CancellationToken ct = default);

    /// <summary>The records the batch created in the table, over all passes, levels and rounds: one per source id, in any order.</summary>
    Task<IReadOnlyList<BulkWriteCreatedRecord>> ReadCreatedAsync(Guid batchId, string table, CancellationToken ct = default);

    /// <summary>Records that the batch created <paramref name="records"/> in the table (create-only per source id). One that is there already
    /// with the same content is left out; another record, or another stamp, for a source id throws and records nothing of the call.</summary>
    Task RecordCreatedAsync(Guid batchId, string table, IReadOnlyList<BulkWriteCreatedRecord> records, CancellationToken ct = default);
}

/// <summary>
/// A process-memory <see cref="IBulkWriteLedger"/>: for tests and for a single-process run that needs no resume across
/// restarts. It follows the same create-only rule as the staging ledger.
/// </summary>
public sealed class InMemoryBulkWriteLedger : IBulkWriteLedger
{
    private readonly ConcurrentDictionary<(Guid BatchId, string Table, BulkWritePass Pass, int Level, int Round, string ChunkId, string ChecksVersion), BulkWriteLedgerEntry> _entries = new();
    private readonly ConcurrentDictionary<(Guid BatchId, string Table, BulkWritePass Pass, int Level, int Round), bool> _started = new();
    private readonly Dictionary<(Guid BatchId, string Table), Dictionary<string, BulkWriteCreatedRecord>> _created = [];

    /// <inheritdoc />
    public Task<IReadOnlyList<BulkWriteLedgerEntry>> ReadAsync(
        Guid batchId, string table, BulkWritePass pass, int level, int round, CancellationToken ct = default)
    {
        IReadOnlyList<BulkWriteLedgerEntry> entries = _entries
            .Where(e => e.Key.BatchId == batchId && string.Equals(e.Key.Table, table, StringComparison.Ordinal)
                        && e.Key.Pass == pass && e.Key.Level == level && e.Key.Round == round)
            .Select(e => e.Value)
            .OrderBy(e => e.ChunkId, StringComparer.Ordinal).ThenBy(e => e.ChecksVersion, StringComparer.Ordinal)
            .ToList();
        return Task.FromResult(entries);
    }

    /// <inheritdoc />
    public Task RecordAsync(BulkWriteLedgerEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var stored = _entries.GetOrAdd((entry.BatchId, entry.Table, entry.Pass, entry.Level, entry.Round, entry.ChunkId, entry.ChecksVersion), entry);
        if (!ReferenceEquals(stored, entry) && !stored.SameContentAs(entry))
        {
            throw new InvalidOperationException(
                $"A ledger entry with different content is already stored. BatchId={entry.BatchId:D} Table={entry.Table} " +
                $"Pass={entry.Pass} Level={entry.Level} Round={entry.Round} ChunkId={entry.ChunkId}");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> MarkStartedAsync(Guid batchId, string table, BulkWritePass pass, int level, int round, CancellationToken ct = default) =>
        Task.FromResult(_started.TryAdd((batchId, table, pass, level, round), true));

    /// <inheritdoc />
    public Task<IReadOnlyList<BulkWriteCreatedRecord>> ReadCreatedAsync(Guid batchId, string table, CancellationToken ct = default)
    {
        lock (_created)
        {
            return Task.FromResult<IReadOnlyList<BulkWriteCreatedRecord>>(
                _created.TryGetValue((batchId, table), out var held) ? [.. held.Values.OrderBy(r => r.SourceId, StringComparer.Ordinal)] : []);
        }
    }

    /// <inheritdoc />
    public Task RecordCreatedAsync(Guid batchId, string table, IReadOnlyList<BulkWriteCreatedRecord> records, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        lock (_created)
        {
            var held = _created.TryGetValue((batchId, table), out var known)
                ? new Dictionary<string, BulkWriteCreatedRecord>(known, SourceKey.Comparer)
                : new Dictionary<string, BulkWriteCreatedRecord>(SourceKey.Comparer);
            foreach (var record in records)
            {
                if (!held.TryAdd(record.SourceId, record) && !held[record.SourceId].SameContentAs(record))
                {
                    throw new InvalidOperationException(
                        $"Another created record is already stored for a source row. BatchId={batchId:D} Table={table}");
                }
            }

            _created[(batchId, table)] = held;
        }

        return Task.CompletedTask;
    }
}
