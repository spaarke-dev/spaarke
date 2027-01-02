using System.Text.RegularExpressions;

namespace Sprk.Onboarding.Job.Staging;

/// <summary>The row areas of a batch's staging (spec FR-26). Lineage gets its own area in task 038; the numbering leaves room.</summary>
public enum StagingArea
{
    /// <summary>Raw extracts, with every source column kept, mapped or not.</summary>
    Raw = 1,

    /// <summary>Mapped rows, ready for validation and load.</summary>
    Mapped = 2,
}

/// <summary>
/// The closed set of reports a batch keeps in staging. A report is addressed by this value only: the blob name comes from the
/// switch in <see cref="StagingPaths"/>, never from a caller string, and a renamed member does not rename the stored file.
/// </summary>
public enum StagingReportName
{
    ExtractSummary = 1,
    MappingSummary = 2,
    Load = 4,
    Reconciliation = 5,
    Profile = 6,

    /// <summary>What the last validation did, for people. Nothing is decided by it, and the job never reads it.</summary>
    ValidationLatest = 7,

    /// <summary>Which file, set or columns made the last extract refuse its source, for people. No stage reads it and nothing is decided by it.</summary>
    ExtractRefusal = 8,
}

/// <summary>
/// Every staging blob name, built from typed parts only (the intake engine's rule, copied from
/// <c>IntakeEngineStaging</c>/<c>IntakeEngineDispatchId</c>): a batch id (a non-empty GUID), an <see cref="StagingArea"/>, a table
/// logical name validated against <see cref="TableNamePattern"/>, a part number, a <see cref="StagingReportName"/> and a chunk id
/// validated against <see cref="ChunkIdPattern"/>. Anything else is refused with <see cref="ArgumentException"/> BEFORE any I/O,
/// and a refusal message never echoes the value (it may be a customer string). No caller string is used as a raw path.
/// </summary>
/// <remarks>
/// Layout: <c>{batchId}/source/</c> (the customer's files, by their own names), <c>{batchId}/raw/{table}/{part:D5}.ndjson.gz</c>, <c>{batchId}/mapped/...</c>, <c>{batchId}/reports/{name}.json</c>,
/// <c>{batchId}/reports/validation-{sha256}.json</c>, <c>{batchId}/reports/rows-{sha256}.csv</c>, <c>{batchId}/reports/pairs-{sha256}.json</c>,
/// <c>{batchId}/ledger/{table}/{chunkId}.json</c>. A raw table belongs to one extract run and carries its id in its name:
/// <c>x{runId:N}_{key}</c> (<see cref="ExtractTable"/>), so the rows of two extracts never stand under one name. What a map run stages
/// is named <c>m{runId:N}_{name}</c> (<see cref="MappedTable"/>) in the same way. What a validation decided about its rows is named by the
/// hash of its content (<see cref="DecisionTable"/>).
/// Pure: no I/O, so the in-memory store and the Blob store share one rule set.
/// </remarks>
public static class StagingPaths
{
    /// <summary>A Dataverse-style logical name: lower-case letter first, then lower-case letters, digits and underscores, up to 64.</summary>
    public const string TableNamePattern = "^[a-z][a-z0-9_]{0,63}\\z";

    /// <summary>A chunk id as the writer builds it (an index plus a hash): lower-case letters, digits, hyphen and underscore, up to 80.</summary>
    public const string ChunkIdPattern = "^[a-z0-9][a-z0-9_-]{0,79}\\z";

    /// <summary>Highest part number (five digits).</summary>
    public const int MaxPart = 99999;

    /// <summary>The file suffix of a row part.</summary>
    public const string RowPartSuffix = ".ndjson.gz";

    /// <summary>The file suffix of a ledger entry.</summary>
    public const string LedgerSuffix = ".json";

    /// <summary>A SHA-256 as staging names it: 64 lower-case hex characters.</summary>
    public const string Sha256Pattern = "^[0-9a-f]{64}\\z";

    private const string ExtractTablePattern = "^x(?<run>[0-9a-f]{32})_[a-z0-9_]+\\z";

    private const string MappedTablePattern = "^m[0-9a-f]{32}_[a-z0-9_]+\\z";

    private static readonly Regex ExtractTableRegex = new(ExtractTablePattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex MappedTableRegex = new(MappedTablePattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex Sha256Regex = new(Sha256Pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex TableRegex = new(TableNamePattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ChunkRegex = new(ChunkIdPattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary><c>{batchId}/source/</c>: the customer's files, as they were uploaded. The source adapters read them.</summary>
    public static string SourcePrefix(Guid batchId)
    {
        ValidateBatch(batchId);
        return $"{batchId:D}/source/";
    }

    /// <summary><c>{batchId}/{area}/{table}/{part:D5}.ndjson.gz</c>.</summary>
    public static string RowPart(Guid batchId, StagingArea area, string table, int part)
    {
        ValidatePart(part);
        return $"{RowsPrefix(batchId, area, table)}{part:D5}{RowPartSuffix}";
    }

    /// <summary><c>{batchId}/{area}/{table}/</c>: every part of one table.</summary>
    public static string RowsPrefix(Guid batchId, StagingArea area, string table)
    {
        ValidateTable(table);
        return $"{AreaPrefix(batchId, area)}{table}/";
    }

    /// <summary><c>{batchId}/{area}/</c>: every table of one area.</summary>
    public static string AreaPrefix(Guid batchId, StagingArea area)
    {
        ValidateBatch(batchId);
        return $"{batchId:D}/{AreaSegment(area)}/";
    }

    /// <summary><c>x{runId:N}_{key}</c>: the raw table of one extract run that <paramref name="key"/> names.</summary>
    public static string ExtractTable(Guid runId, string key)
    {
        if (runId == Guid.Empty)
        {
            throw new ArgumentException("An extract run id (a non-empty GUID) is required.", nameof(runId));
        }

        var table = $"x{runId:N}_{key}";
        return IsExtractTable(table) && IsValidTable(table)
            ? table
            : throw new ArgumentException($"A raw table's key must give a name that matches {ExtractTablePattern}.", nameof(key));
    }

    /// <summary>
    /// <c>m{runId:N}_{name}</c>: what one map run stages in the mapped area under <paramref name="name"/>, a target table or one of the
    /// run's own lists. The whole name is a table name (<see cref="TableNamePattern"/>), so <paramref name="name"/> is at most 30
    /// characters.
    /// </summary>
    public static string MappedTable(Guid runId, string name)
    {
        if (runId == Guid.Empty)
        {
            throw new ArgumentException("A map run id (a non-empty GUID) is required.", nameof(runId));
        }

        var table = $"m{runId:N}_{name}";
        return MappedTableRegex.IsMatch(table) && IsValidTable(table)
            ? table
            : throw new ArgumentException($"A mapped table's name must give a name that matches {MappedTablePattern} and is a table name.", nameof(name));
    }

    /// <summary>
    /// <c>d{first 32 characters of the hash}_{table}</c>: the decisions about the mapped rows of <paramref name="table"/>, named by the hash
    /// of their content.
    /// </summary>
    public static string DecisionTable(string sha256, string table)
    {
        ValidateSha256(sha256);
        ValidateTable(table);
        var name = $"d{sha256.AsSpan(0, 32)}_{table}";
        ValidateTable(name);
        return name;
    }

    /// <summary>True when <paramref name="table"/> is the raw table of an extract run.</summary>
    public static bool IsExtractTable(string? table) => table is not null && ExtractTableRegex.IsMatch(table);

    /// <summary>True when <paramref name="table"/> is a raw table of the extract run <paramref name="runId"/>.</summary>
    public static bool IsExtractTableOf(Guid runId, string? table) =>
        table is not null && ExtractTableRegex.Match(table) is { Success: true } match && match.Groups["run"].Value == runId.ToString("N");

    /// <summary><c>{batchId}/raw/{table}/</c>: what a store removes with one raw table. Refuses a name that is no extract run's.</summary>
    public static string RemovableTablePrefix(Guid batchId, string table)
    {
        if (!IsExtractTable(table))
        {
            throw new ArgumentException("Only a raw table of an extract run is removed.", nameof(table));
        }

        return RowsPrefix(batchId, StagingArea.Raw, table);
    }

    /// <summary>
    /// Refuses to replace a report that must stay as it was written. Only what describes the last run is written again by a later one: the
    /// extract summary, the profile, the mapping summary, the note on the last validation and the one on a refused extract. A decision may
    /// rest on any other.
    /// </summary>
    public static void ValidateReplaceable(StagingReportName name)
    {
        if (name is not (StagingReportName.ExtractSummary or StagingReportName.Profile or StagingReportName.MappingSummary
            or StagingReportName.ValidationLatest or StagingReportName.ExtractRefusal))
        {
            throw new ArgumentException("This report is written once and never replaced.", nameof(name));
        }
    }

    /// <summary>The path of a report that may be removed: the note on a refused extract, and no other.</summary>
    /// <exception cref="ArgumentException">Any other report.</exception>
    public static string RemovableReport(Guid batchId, StagingReportName name) => name == StagingReportName.ExtractRefusal
        ? Report(batchId, name)
        : throw new ArgumentException("This report is never removed.", nameof(name));

    /// <summary><c>{batchId}/reports/{name}.json</c>.</summary>
    public static string Report(Guid batchId, StagingReportName name)
    {
        ValidateBatch(batchId);
        return $"{batchId:D}/reports/{ReportFileName(name)}.json";
    }

    /// <summary><c>{batchId}/reports/validation-{sha256}.json</c>: the validation report whose bytes have this hash.</summary>
    public static string ValidationReport(Guid batchId, string sha256)
    {
        ValidateBatch(batchId);
        ValidateSha256(sha256);
        return $"{batchId:D}/reports/validation-{sha256}.json";
    }

    /// <summary><c>{batchId}/reports/pairs-{sha256}.json</c>: the pairs that a person may confirm, whose bytes have this hash.</summary>
    public static string PairsFile(Guid batchId, string sha256)
    {
        ValidateBatch(batchId);
        ValidateSha256(sha256);
        return $"{batchId:D}/reports/pairs-{sha256}.json";
    }

    /// <summary><c>{batchId}/reports/{name}</c>, for a name of <see cref="RowsFileName"/>.</summary>
    public static string RowsFile(Guid batchId, string sha256)
    {
        ValidateBatch(batchId);
        return $"{batchId:D}/reports/{RowsFileName(sha256)}";
    }

    /// <summary><c>rows-{sha256}.csv</c>: the list of a validation's rows whose bytes have this hash.</summary>
    public static string RowsFileName(string sha256)
    {
        ValidateSha256(sha256);
        return $"rows-{sha256}.csv";
    }

    /// <summary><c>{batchId}/ledger/{table}/{chunkId}.json</c>.</summary>
    public static string LedgerEntry(Guid batchId, string table, string chunkId)
    {
        ValidateChunkId(chunkId);
        return $"{LedgerPrefix(batchId, table)}{chunkId}{LedgerSuffix}";
    }

    /// <summary><c>{batchId}/ledger/{table}/</c>: every ledger entry of one table.</summary>
    public static string LedgerPrefix(Guid batchId, string table)
    {
        ValidateBatch(batchId);
        ValidateTable(table);
        return $"{batchId:D}/ledger/{table}/";
    }

    /// <summary>The chunk id in <paramref name="name"/>, a whole name listed under <paramref name="ledgerPrefix"/> (<see cref="LedgerPrefix"/>), or
    /// null when it is the name of no ledger entry.</summary>
    public static string? LedgerChunkIdOf(string ledgerPrefix, string name)
    {
        ArgumentNullException.ThrowIfNull(ledgerPrefix);
        ArgumentNullException.ThrowIfNull(name);
        return name.Length > ledgerPrefix.Length + LedgerSuffix.Length
            && name.StartsWith(ledgerPrefix, StringComparison.Ordinal)
            && name.EndsWith(LedgerSuffix, StringComparison.Ordinal)
            && name[ledgerPrefix.Length..^LedgerSuffix.Length] is var id
            && IsValidChunkId(id)
                ? id
                : null;
    }

    /// <summary>True when <paramref name="table"/> is a valid table logical name (used to ignore any stray blob when listing).</summary>
    public static bool IsValidTable(string? table) => table is not null && TableRegex.IsMatch(table);

    /// <summary>True when <paramref name="chunkId"/> is a valid chunk id.</summary>
    public static bool IsValidChunkId(string? chunkId) => chunkId is not null && ChunkRegex.IsMatch(chunkId);

    /// <summary>True when <paramref name="sha256"/> is a hash as staging names it.</summary>
    public static bool IsValidSha256(string? sha256) => sha256 is not null && Sha256Regex.IsMatch(sha256);

    public static void ValidateSha256(string sha256)
    {
        if (!IsValidSha256(sha256))
        {
            throw new ArgumentException($"A hash must match {Sha256Pattern}.", nameof(sha256));
        }
    }

    public static void ValidateBatch(Guid batchId)
    {
        if (batchId == Guid.Empty)
        {
            throw new ArgumentException("A batch id (a non-empty GUID) is required.", nameof(batchId));
        }
    }

    public static void ValidateTable(string table)
    {
        if (!IsValidTable(table))
        {
            // The value is deliberately not echoed: it came from a caller and may be a customer string.
            throw new ArgumentException($"A table name must match {TableNamePattern}.", nameof(table));
        }
    }

    public static void ValidateChunkId(string chunkId)
    {
        if (!IsValidChunkId(chunkId))
        {
            throw new ArgumentException($"A chunk id must match {ChunkIdPattern}.", nameof(chunkId));
        }
    }

    public static void ValidatePart(int part)
    {
        if (part is < 0 or > MaxPart)
        {
            throw new ArgumentException($"A part number must be between 0 and {MaxPart}.", nameof(part));
        }
    }

    private static string AreaSegment(StagingArea area) => area switch
    {
        StagingArea.Raw => "raw",
        StagingArea.Mapped => "mapped",
        _ => throw new ArgumentException("The staging area is not a defined value.", nameof(area)),
    };

    private static string ReportFileName(StagingReportName name) => name switch
    {
        StagingReportName.ExtractSummary => "extract-summary",
        StagingReportName.MappingSummary => "mapping-summary",
        StagingReportName.Load => "load",
        StagingReportName.Reconciliation => "reconciliation",
        StagingReportName.Profile => "profile",
        StagingReportName.ValidationLatest => "validation-latest",
        StagingReportName.ExtractRefusal => "extract-refusal",
        _ => throw new ArgumentException("The report name is not a defined value.", nameof(name)),
    };
}
