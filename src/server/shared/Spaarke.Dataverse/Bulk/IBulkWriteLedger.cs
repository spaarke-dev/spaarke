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
/// One completed chunk, as the writer records it after Dataverse confirmed every row of it (FR-14).
/// </summary>
/// <param name="BatchId">The import batch.</param>
/// <param name="Table">The table logical name.</param>
/// <param name="Pass">The pass the chunk was written in.</param>
/// <param name="Level">The level of its rows among the rows of their table.</param>
/// <param name="ChunkId">The chunk's id: <c>c</c> plus its six-digit index over the deduplicated, key-sorted rows (matches the
/// staging store's chunk-id rule <c>^[a-z0-9][a-z0-9_-]{0,79}$</c>).</param>
/// <param name="ChunkHash">SHA-256 (hex) over the pass, the level, the source system, the trigger policy's hash when there is one, and each row's landing key
/// and etag, in order.</param>
/// <param name="RowCount">Rows in the chunk.</param>
/// <param name="Created">Rows Dataverse confirmed created.</param>
/// <param name="Updated">Rows Dataverse confirmed updated.</param>
/// <param name="Unwritten">The chunk's rows that were not written (lasting refusals and faults of a row's own data), in key order;
/// empty when every row was written. Codes only: no column values and no fault text.</param>
public sealed record BulkWriteLedgerEntry(
    Guid BatchId,
    string Table,
    BulkWritePass Pass,
    int Level,
    string ChunkId,
    string ChunkHash,
    int RowCount,
    int Created,
    int Updated,
    IReadOnlyList<BulkWriteLedgerRow> Unwritten)
{
    /// <summary>How many of <see cref="Created"/> are confirmed to carry the Don't Monitor stamp. Kept here because a resumed run does not
    /// read a recorded chunk's records again, and the run that wrote them may have ended before its result reached the caller.</summary>
    public int DontMonitorStamped { get; init; }

    /// <summary>True when <paramref name="other"/> records the same chunk outcome (the list compared by content).</summary>
    public bool SameContentAs(BulkWriteLedgerEntry other) =>
        other is not null &&
        BatchId == other.BatchId &&
        string.Equals(Table, other.Table, StringComparison.Ordinal) &&
        Pass == other.Pass &&
        Level == other.Level &&
        string.Equals(ChunkId, other.ChunkId, StringComparison.Ordinal) &&
        string.Equals(ChunkHash, other.ChunkHash, StringComparison.Ordinal) &&
        RowCount == other.RowCount &&
        Created == other.Created &&
        Updated == other.Updated &&
        DontMonitorStamped == other.DontMonitorStamped &&
        Unwritten.SequenceEqual(other.Unwritten);
}

/// <summary>
/// The run ledger seam (FR-14, design §7.2). It lives in staging, not Dataverse: task 037 adapts it onto <c>IStagingStore</c>'s
/// ledger area. The caller supplies it; the writer never chooses a store.
/// </summary>
/// <remarks>
/// Entries are create-only. Recording an entry that already exists with the same content succeeds and changes nothing; with
/// different content it throws (a second writer, or a changed input, must never overwrite a completed chunk).
/// </remarks>
public interface IBulkWriteLedger
{
    /// <summary>The completed chunks of (<paramref name="batchId"/>, <paramref name="table"/>, <paramref name="pass"/>,
    /// <paramref name="level"/>), in any order. Those of another pass or level are never among them.</summary>
    Task<IReadOnlyList<BulkWriteLedgerEntry>> ReadAsync(
        Guid batchId, string table, BulkWritePass pass, int level, CancellationToken ct = default);

    /// <summary>Records a completed chunk (create-only).</summary>
    Task RecordAsync(BulkWriteLedgerEntry entry, CancellationToken ct = default);

    /// <summary>
    /// Records, before the writer's first request for (<paramref name="batchId"/>, <paramref name="table"/>, <paramref name="pass"/>,
    /// <paramref name="level"/>), that a send has started (create-only). Returns true when this call created the marker, false when it already existed: then an earlier
    /// run may have reached Dataverse with a chunk it never recorded, and the writer re-sends by key (K4).
    /// </summary>
    Task<bool> MarkStartedAsync(Guid batchId, string table, BulkWritePass pass, int level, CancellationToken ct = default);
}

/// <summary>
/// A process-memory <see cref="IBulkWriteLedger"/>: for tests and for a single-process run that needs no resume across
/// restarts. It follows the same create-only rule as the staging ledger.
/// </summary>
public sealed class InMemoryBulkWriteLedger : IBulkWriteLedger
{
    private readonly ConcurrentDictionary<(Guid BatchId, string Table, BulkWritePass Pass, int Level, string ChunkId), BulkWriteLedgerEntry> _entries = new();
    private readonly ConcurrentDictionary<(Guid BatchId, string Table, BulkWritePass Pass, int Level), bool> _started = new();

    /// <inheritdoc />
    public Task<IReadOnlyList<BulkWriteLedgerEntry>> ReadAsync(
        Guid batchId, string table, BulkWritePass pass, int level, CancellationToken ct = default)
    {
        IReadOnlyList<BulkWriteLedgerEntry> entries = _entries
            .Where(e => e.Key.BatchId == batchId && string.Equals(e.Key.Table, table, StringComparison.Ordinal)
                        && e.Key.Pass == pass && e.Key.Level == level)
            .Select(e => e.Value)
            .OrderBy(e => e.ChunkId, StringComparer.Ordinal)
            .ToList();
        return Task.FromResult(entries);
    }

    /// <inheritdoc />
    public Task RecordAsync(BulkWriteLedgerEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var stored = _entries.GetOrAdd((entry.BatchId, entry.Table, entry.Pass, entry.Level, entry.ChunkId), entry);
        if (!ReferenceEquals(stored, entry) && !stored.SameContentAs(entry))
        {
            throw new InvalidOperationException(
                $"A ledger entry with different content is already stored. BatchId={entry.BatchId:D} Table={entry.Table} " +
                $"Pass={entry.Pass} Level={entry.Level} ChunkId={entry.ChunkId}");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> MarkStartedAsync(Guid batchId, string table, BulkWritePass pass, int level, CancellationToken ct = default) =>
        Task.FromResult(_started.TryAdd((batchId, table, pass, level), true));
}
