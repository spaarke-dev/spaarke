namespace Sprk.Onboarding.Job.Staging;

/// <summary>
/// Where a batch's extracted rows, mapped rows, reports and run ledger live between stages (spec FR-25, FR-26; design §9.2).
/// Two implementations run the same pipeline code: <see cref="BlobStagingStore"/> and, in task 020, a customer SQL repository.
/// The interface names no Blob or SQL type, so every member maps onto both: rows to a row table (batch, area, table, part, row),
/// a report to a (batch, name) row in the reports schema, a ledger entry to a (batch, table, chunk id) row in the ledger schema.
/// </summary>
/// <remarks>
/// <para><b>Row values.</b> A row is a column-to-value map. Supported values: null, string, bool, any integer type that fits a
/// <see cref="long"/>, and float, double or decimal. Anything else (a Guid, a date, a nested object) is refused with
/// <see cref="ArgumentException"/>; the caller formats it as a string. Read back, integers are <see cref="long"/> and fractional
/// numbers are <see cref="decimal"/>. Raw rows keep every source column, mapped or not (FR-26). Row order inside a part is kept.</para>
/// <para><b>Overwrite rules.</b> A row part is written once; rewriting it is allowed only for a re-run of the same stage, by
/// passing <c>overwrite: true</c>. A report and a ledger entry are create-only: writing the same content again is a no-op success,
/// different content fails with a <see cref="StagingException"/> (<see cref="StagingErrorCodes"/>). The validation report and the list of
/// its rows carry the hash of their own bytes in their name. Four reports may be replaced, with <c>overwrite: true</c>: the extract
/// summary, the profile, the mapping summary and the note on the last validation. Nothing is removed but a raw table of an extract
/// run.</para>
/// <para><b>Failures and logs.</b> Every argument is validated before any I/O (<see cref="StagingPaths"/>). Exception messages and
/// log lines carry batch id, area, table, part, counts, bytes and codes only, never a row value or a report or ledger content
/// (ADR-015, NFR-07).</para>
/// </remarks>
public interface IStagingStore
{
    /// <summary>
    /// Writes one part of one table's rows, streaming <paramref name="rows"/>; nothing is visible until the whole part is written.
    /// </summary>
    /// <param name="overwrite">False (the default) refuses an existing part with <see cref="StagingErrorCodes.PartExists"/> and leaves it unchanged.</param>
    /// <returns>The number of rows written.</returns>
    Task<long> WriteRowsAsync(
        Guid batchId, StagingArea area, string table, int part,
        IAsyncEnumerable<IReadOnlyDictionary<string, object?>> rows,
        bool overwrite = false, CancellationToken ct = default);

    /// <summary>
    /// Streams a table's rows: one part when <paramref name="part"/> is given, otherwise every part in part-number order.
    /// A missing table or part yields no rows.
    /// </summary>
    IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadRowsAsync(
        Guid batchId, StagingArea area, string table, int? part = null, CancellationToken ct = default);

    /// <summary>The tables that hold at least one part in <paramref name="area"/>, in ordinal order.</summary>
    Task<IReadOnlyList<string>> ListTablesAsync(Guid batchId, StagingArea area, CancellationToken ct = default);

    /// <summary>
    /// Removes one raw table of an extract run, every part of it; a table that is not there is no error. Any other name is refused with
    /// <see cref="ArgumentException"/> before any I/O (<see cref="StagingPaths.RemovableTablePrefix"/>).
    /// </summary>
    Task RemoveRawTableAsync(Guid batchId, string table, CancellationToken ct = default);

    /// <summary>Stores a report. Create-only: the same content again is a no-op, different content fails with <see cref="StagingErrorCodes.ReportExists"/>.</summary>
    /// <param name="overwrite">True replaces the report. Refused with <see cref="ArgumentException"/> before any I/O for every report
    /// that is not replaceable (<see cref="StagingPaths.ValidateReplaceable"/>).</param>
    Task PutReportAsync(Guid batchId, StagingReportName name, BinaryData content, bool overwrite = false, CancellationToken ct = default);

    /// <summary>
    /// Removes the note on a refused extract; when there is none, that is no error. Any other report is refused with
    /// <see cref="ArgumentException"/> before any I/O (<see cref="StagingPaths.RemovableReport"/>).
    /// </summary>
    Task RemoveReportAsync(Guid batchId, StagingReportName name, CancellationToken ct = default);

    /// <summary>The report, or null when it has not been written.</summary>
    Task<BinaryData?> GetReportAsync(Guid batchId, StagingReportName name, CancellationToken ct = default);

    /// <summary>
    /// Stores a validation report under the hash of its bytes (<see cref="StagingPaths.ValidationReport"/>). Create-only: the same bytes
    /// again are a no-op, and other bytes have another name.
    /// </summary>
    /// <returns>The SHA-256 of the stored bytes, in lower-case hex.</returns>
    Task<string> PutValidationReportAsync(Guid batchId, BinaryData content, CancellationToken ct = default);

    /// <summary>
    /// Stores the file with the pairs a person may confirm under the hash of its bytes (<see cref="StagingPaths.PairsFile"/>). Create-only,
    /// like <see cref="PutValidationReportAsync"/>.
    /// </summary>
    /// <returns>The SHA-256 of the stored bytes, in lower-case hex.</returns>
    Task<string> PutPairsFileAsync(Guid batchId, BinaryData content, CancellationToken ct = default);

    /// <summary>
    /// Stores the text file that lists a validation's rows under the hash of its bytes (<see cref="StagingPaths.RowsFile"/>), without
    /// holding it in memory. Create-only, like <see cref="PutValidationReportAsync"/>. Nothing is visible until the whole file is written.
    /// </summary>
    /// <param name="write">Writes the file's bytes to the stream it is given, which it leaves open.</param>
    /// <returns>The file's name and hash.</returns>
    Task<StagedTextFile> PutTextFileAsync(Guid batchId, Func<Stream, CancellationToken, Task> write, CancellationToken ct = default);

    /// <summary>
    /// Appends the ledger entry for one chunk. Create-only: the same content again returns false (no-op success), different content
    /// fails with <see cref="StagingErrorCodes.LedgerConflict"/> and the first entry is unchanged.
    /// </summary>
    /// <returns>True when this call stored the entry, false when an identical entry was already there.</returns>
    Task<bool> AppendLedgerEntryAsync(Guid batchId, string table, string chunkId, BinaryData entry, CancellationToken ct = default);

    /// <summary>A table's ledger entries in chunk-id order, or only <paramref name="chunkId"/>'s entry when given (none if absent).</summary>
    /// <remarks>A table is read whole or not at all: something in its area whose name is no chunk id, or an entry that is listed and cannot be
    /// found, fails with <see cref="StagingErrorCodes.LedgerUnreadable"/>.</remarks>
    IAsyncEnumerable<StagingLedgerEntry> ReadLedgerAsync(Guid batchId, string table, string? chunkId = null, CancellationToken ct = default);
}

/// <summary>One ledger entry as stored: the chunk it records and its content (whoever appends it owns the content's shape).</summary>
public sealed record StagingLedgerEntry(string ChunkId, BinaryData Content);

/// <summary>A text file as stored: its name beside the reports, and the SHA-256 of its bytes in lower-case hex.</summary>
public sealed record StagedTextFile(string Name, string Sha256);

/// <summary>Stable codes carried by <see cref="StagingException"/>.</summary>
public static class StagingErrorCodes
{
    /// <summary>A row part exists and <c>overwrite</c> was not requested.</summary>
    public const string PartExists = "staging-part-exists";

    /// <summary>A ledger entry exists with different content.</summary>
    public const string LedgerConflict = "staging-ledger-conflict";

    /// <summary>A stored ledger entry is not one its reader wrote: an unknown format version or name, a missing or unknown field, or no JSON.
    /// Also one that is listed and cannot be found.</summary>
    public const string LedgerUnreadable = "staging-ledger-unreadable";

    /// <summary>A report or a text file exists with different content.</summary>
    public const string ReportExists = "staging-report-exists";

    /// <summary>A stored row part is not readable as gzip NDJSON rows.</summary>
    public const string PartCorrupt = "staging-part-corrupt";
}

/// <summary>A refusal by a staging store. The message carries the code and ids only, never a customer value.</summary>
public sealed class StagingException : Exception
{
    public StagingException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>One of <see cref="StagingErrorCodes"/>.</summary>
    public string Code { get; }
}
