// specialist-legal-agents-contracts-r2 task 022 part B (additive to the run store; the portable half of the key-term table, owner decision 2026-12-10):
// the stored form of a key-term run's cells and the names, ids and content of the node-run rows that hold them. Same shape as task 021's redline rows
// (RedlineChangeRowName in PlaybookRunRecordStore.cs): bounded rows, then ONE closing row that commits the set.

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.PlaybookRuns;

/// <summary>One column of a stored key-term table: its id, heading and type. No capture text, position text or values: the columns are only what a reader needs to label the cells.</summary>
public sealed record StoredKeyTermColumn(string ColumnId, string Label, string Type);

/// <summary>One stored cell: the agreement (document) it belongs to and the cell the facade returned for it.</summary>
public sealed record StoredKeyTermCell(Guid DocumentId, AgreementKeyTermCell Cell);

/// <summary>
/// A key-term run's table as stored (<see cref="PlaybookRunRecordStore.RecordKeyTermCellsAsync"/>): the run's columns in order and, for each agreement, exactly one
/// cell per column. <see cref="Cells"/> are agreement by agreement (the order the agreements first appear), each agreement's cells in the order of <see cref="Columns"/>.
/// </summary>
public sealed record StoredKeyTermCells(IReadOnlyList<StoredKeyTermColumn> Columns, IReadOnlyList<StoredKeyTermCell> Cells)
{
    /// <summary>The Action name and version that wrote the cells (<see cref="AgreementKeyTermsAction.Version"/>); null when it was not recorded. Lives on the closing row.</summary>
    public string? ActionVersion { get; init; }

    /// <summary>The agreements of the table, in order of first appearance.</summary>
    public IReadOnlyList<Guid> Agreements => Cells.Select(c => c.DocumentId).Distinct().ToList();
}

/// <summary>
/// Task 022 part B: the names, ids and content of the node-run rows of a key-term table: <c>cell:{documentId:N}@{columnId}</c> per cell and the closing row
/// <c>cell:end@{count}</c>, for example <c>cell:0a0a0a0a002240228022000000000001@liability-cap</c> and <c>cell:end@6</c>. A <c>cell:</c> row belongs to the run it was
/// written to and, like the engine, position and change rows, is hidden from every playbook run read by the one exclusion rule
/// (<see cref="EngineNodeRunName.IsEngineRow"/>). The id of each row derives from the run, the agreement and the column (<see cref="RowId"/>), so a repeated or
/// concurrent delivery creates one row per cell and the first answer stays. ADR-015: the NAME carries a document id, a column id and a count only; the content is
/// the bounded JSON of <see cref="SerializeCell"/>, written to <c>sprk_outputjson</c> by the store's one writer and read by its one reader. A reader never logs it.
/// </summary>
public static class KeyTermCellRowName
{
    /// <summary>The prefix of every key-term row name.</summary>
    public const string Prefix = "cell:";

    /// <summary>
    /// The operation a key-term run records in its input context (<c>ReviewOperation</c>), the way a redline run records <c>markup</c>. A constant only: no code creates such a run yet
    /// (the shared runner of consolidation task 063 will). It is not an engine operation: nothing is dispatched to the engine for it.
    /// <para><b>Issuing such a run.</b> It must be issued with a review type and side (<c>ReviewRunStart.ReviewType</c>, <c>ReviewSide</c>), a review id and a route code, like every review
    /// run: the owned-run read, and so the status read, returns nothing for a run without them, and its starter could not read the table. A compare run's side is its caller's side.</para>
    /// </summary>
    public const string RunOperation = "key-terms";

    /// <summary>The most agreements one stored table covers (a compare). New bound of the store (the facade bounds one agreement, not a run): 5 agreements x 20 columns = 100 rows at the most.</summary>
    public const int MaxAgreements = 5;

    /// <summary>The most columns one stored table has: two of the facade's 10-column batches (<see cref="AgreementKeyTermsLimits.MaxColumnsPerRunLatin"/>). New bound of the store.</summary>
    public const int MaxColumns = 2 * AgreementKeyTermsLimits.MaxColumnsPerRunLatin;

    private const string EndToken = "end";

    private const char Separator = '@';

    private const int DocumentIdChars = 32;

    /// <summary>The id of the row of one cell: a name-based id over the run, the agreement and the column ONLY.</summary>
    public static Guid RowId(Guid runId, Guid documentId, string columnId)
    {
        if (documentId == Guid.Empty || columnId is null || !IsColumnId(columnId))
        {
            throw new ArgumentException("A key-term row names an agreement and a column id.", nameof(columnId));
        }

        return EngineNodeRunName.RowId(runId, Build(documentId, columnId));
    }

    /// <summary>The id of the closing row of a run.</summary>
    public static Guid EndRowId(Guid runId) => EngineNodeRunName.RowId(runId, string.Concat(Prefix, EndToken));

    /// <summary>The row name of one cell. Anything that is not a document id and a kebab-case column id is an <see cref="ArgumentException"/>.</summary>
    public static string Build(Guid documentId, string columnId)
    {
        if (documentId == Guid.Empty || columnId is null || !IsColumnId(columnId))
        {
            throw new ArgumentException("A key-term row names an agreement and a column id.");
        }

        return string.Concat(Prefix, documentId.ToString("N", CultureInfo.InvariantCulture), Separator.ToString(), columnId);
    }

    /// <summary>Reads a name written by <see cref="Build"/>; anything else (including the closing row) is false.</summary>
    public static bool TryParse(string? name, out Guid documentId, out string columnId)
    {
        documentId = Guid.Empty;
        columnId = string.Empty;
        if (name is null || !name.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var separator = name.IndexOf(Separator, Prefix.Length);
        if (separator != Prefix.Length + DocumentIdChars)
        {
            return false;
        }

        var id = name.Substring(Prefix.Length, DocumentIdChars);
        var column = name[(separator + 1)..];
        if (!Guid.TryParseExact(id, "N", out var parsed) || parsed == Guid.Empty || !string.Equals(parsed.ToString("N", CultureInfo.InvariantCulture), id, StringComparison.Ordinal)
            || !IsColumnId(column))
        {
            return false;
        }

        documentId = parsed;
        columnId = column;
        return true;
    }

    /// <summary>The closing row's name: <c>cell:end@{count}</c>.</summary>
    public static string BuildEnd(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return string.Concat(Prefix, EndToken, Separator.ToString(), count.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Reads a name written by <see cref="BuildEnd"/>; anything else is false.</summary>
    public static bool TryParseEnd(string? name, out int count)
    {
        count = 0;
        var head = string.Concat(Prefix, EndToken, Separator.ToString());
        return name is not null && name.StartsWith(head, StringComparison.Ordinal)
            && int.TryParse(name.AsSpan(head.Length), NumberStyles.None, CultureInfo.InvariantCulture, out count)
            && BuildEnd(count) == name;
    }

    /// <summary>
    /// Checks a whole table against the store's bounds and returns its cells in storage order (agreement by agreement, each agreement's cells in the order of the columns). Throws an
    /// <see cref="ArgumentException"/> when a bound is broken, a closed value is outside its set, an agreement is missing a column's cell or has two, or a cell names a column the table lacks.
    /// </summary>
    internal static IReadOnlyList<StoredKeyTermCell> Validate(StoredKeyTermCells table)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(table.Columns);
        ArgumentNullException.ThrowIfNull(table.Cells);
        if (table.Columns.Count is < 1 or > MaxColumns)
        {
            throw new ArgumentException("A key-term table has between one and the most columns.", nameof(table));
        }

        foreach (var column in table.Columns)
        {
            if (column is null || column.ColumnId is null || !IsColumnId(column.ColumnId)
                || string.IsNullOrWhiteSpace(column.Label) || column.Label.Length > AgreementKeyTermsLimits.MaxLabelChars
                || !AgreementKeyTermTypes.IsKnown(column.Type))
            {
                throw new ArgumentException("A key-term column is over the store's bounds.", nameof(table));
            }
        }

        if (table.Columns.Select(c => c.ColumnId).Distinct(StringComparer.Ordinal).Count() != table.Columns.Count)
        {
            throw new ArgumentException("Two columns have the same id.", nameof(table));
        }

        if (table.ActionVersion is not null && !ActionVersionPattern.IsMatch(table.ActionVersion))
        {
            throw new ArgumentException("A key-term table's action version is not a name and a version.", nameof(table));
        }

        var agreements = table.Agreements;
        if (agreements.Count is < 1 or > MaxAgreements)
        {
            throw new ArgumentException("A key-term table covers between one and the most agreements.", nameof(table));
        }

        var ordered = new List<StoredKeyTermCell>();
        foreach (var documentId in agreements)
        {
            if (documentId == Guid.Empty)
            {
                throw new ArgumentException("A key-term cell names its agreement.", nameof(table));
            }

            var mine = table.Cells.Where(c => c.DocumentId == documentId).ToList();
            if (mine.Any(c => c.Cell is null) || mine.Select(c => c.Cell.ColumnId).Distinct(StringComparer.Ordinal).Count() != mine.Count)
            {
                throw new ArgumentException("An agreement has two cells for one column.", nameof(table));
            }

            foreach (var column in table.Columns)
            {
                var cell = mine.SingleOrDefault(c => string.Equals(c.Cell.ColumnId, column.ColumnId, StringComparison.Ordinal))
                    ?? throw new ArgumentException("An agreement has no cell for a column.", nameof(table));
                CheckCell(cell.Cell);
                ordered.Add(cell);
            }

            if (mine.Count != table.Columns.Count)
            {
                throw new ArgumentException("A cell names a column the table does not have.", nameof(table));
            }
        }

        return ordered;
    }

    private static void CheckCell(AgreementKeyTermCell cell)
    {
        if (!AgreementKeyTermStates.IsKnown(cell.State) || !IsKnownQuoteCheck(cell.QuoteCheck)
            || (cell.Rating is not null && !AgreementKeyTermRatings.IsKnown(cell.Rating))
            || (cell.Value ?? string.Empty).Length > AgreementKeyTermsLimits.MaxValueChars
            || (cell.Quote ?? string.Empty).Length > AgreementKeyTermsLimits.MaxQuoteChars
            || (cell.Clause ?? string.Empty).Length > AgreementKeyTermsLimits.MaxClauseChars
            || (cell.Note ?? string.Empty).Length > AgreementKeyTermsLimits.MaxNoteChars)
        {
            throw new ArgumentException("A key-term cell is over the store's bounds.");
        }
    }

    /// <summary>The bounded JSON a cell row keeps: <c>{"state","value","quote","clause","rating","note","quoteCheck"}</c> (empty and null members omitted). Throws when a value is over the bounds.</summary>
    internal static string SerializeCell(AgreementKeyTermCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        CheckCell(cell);
        return JsonSerializer.Serialize(
            new CellContent(cell.State, NullIfEmpty(cell.Value), NullIfEmpty(cell.Quote), NullIfEmpty(cell.Clause), cell.Rating, NullIfEmpty(cell.Note), cell.QuoteCheck), ContentJson);
    }

    /// <summary>Reads a cell row's content; false (the row is ignored, so the table is not committed) when it is not what <see cref="SerializeCell"/> writes.</summary>
    internal static bool TryReadCell(string? content, string columnId, out AgreementKeyTermCell cell)
    {
        cell = new AgreementKeyTermCell(columnId, AgreementKeyTermStates.NeedsReview, string.Empty, string.Empty, string.Empty, null, string.Empty, AgreementKeyTermQuoteChecks.Unchecked);
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        try
        {
            var read = JsonSerializer.Deserialize<CellContent>(content, ContentJson);
            if (read is null)
            {
                return false;
            }

            var candidate = new AgreementKeyTermCell(
                columnId, read.State ?? string.Empty, read.Value ?? string.Empty, read.Quote ?? string.Empty, read.Clause ?? string.Empty, read.Rating,
                read.Note ?? string.Empty, read.QuoteCheck ?? string.Empty);
            CheckCell(candidate);
            cell = candidate;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The closing row's JSON: <c>{"columns":[{"columnId","label","type"}],"agreements":["{documentId:N}"],"actionVersion"}</c>. The cells are the other rows'.</summary>
    internal static string SerializeEnd(StoredKeyTermCells table) =>
        JsonSerializer.Serialize(
            new EndContent(
                table.Columns.Select(c => new StoredKeyTermColumn(c.ColumnId, c.Label, c.Type)).ToList(),
                table.Agreements.Select(a => a.ToString("N", CultureInfo.InvariantCulture)).ToList(),
                table.ActionVersion),
            ContentJson);

    /// <summary>
    /// Reads the closing row's content into a table with no cells (the cell rows are the cells); false (the row is ignored, so the table is not committed) when it is not
    /// what <see cref="SerializeEnd"/> writes. The action version is read leniently: one that is not well formed reads as not recorded.
    /// </summary>
    internal static bool TryReadEnd(string? content, out StoredKeyTermCells end, out IReadOnlyList<Guid> agreements)
    {
        end = new StoredKeyTermCells([], []);
        agreements = [];
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        try
        {
            var read = JsonSerializer.Deserialize<EndContent>(content, ContentJson);
            if (read?.Columns is not { Count: >= 1 and <= MaxColumns } columns || read.Agreements is not { Count: >= 1 and <= MaxAgreements } documents
                || columns.Any(c => c is null || c.ColumnId is null || !IsColumnId(c.ColumnId) || string.IsNullOrWhiteSpace(c.Label) || c.Label.Length > AgreementKeyTermsLimits.MaxLabelChars
                    || !AgreementKeyTermTypes.IsKnown(c.Type))
                || columns.Select(c => c.ColumnId).Distinct(StringComparer.Ordinal).Count() != columns.Count)
            {
                return false;
            }

            var ids = new List<Guid>();
            foreach (var text in documents)
            {
                if (text is null || !Guid.TryParseExact(text, "N", out var id) || id == Guid.Empty || ids.Contains(id))
                {
                    return false;
                }

                ids.Add(id);
            }

            end = new StoredKeyTermCells(columns, [])
            {
                ActionVersion = read.ActionVersion is { } version && ActionVersionPattern.IsMatch(version) ? version : null,
            };
            agreements = ids;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsKnownQuoteCheck(string? check) =>
        check is AgreementKeyTermQuoteChecks.Verified or AgreementKeyTermQuoteChecks.NotFound or AgreementKeyTermQuoteChecks.Unchecked;

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private sealed record CellContent(string? State, string? Value, string? Quote, string? Clause, string? Rating, string? Note, string? QuoteCheck);

    private sealed record EndContent(IReadOnlyList<StoredKeyTermColumn> Columns, IReadOnlyList<string> Agreements, string? ActionVersion = null);

    private static readonly JsonSerializerOptions ContentJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // The column id of the facade's request: kebab-case, bounded at the facade's own label bound.
    private static bool IsColumnId(string value) => value.Length <= AgreementKeyTermsLimits.MaxLabelChars && ColumnIdPattern.IsMatch(value);

    // NonBacktracking matches in linear time, so neither pattern needs a match timeout. A timeout is wall-clock time: on a busy server it refused a valid short id (#4594).
    // \z so a trailing newline fails.
    private static readonly Regex ColumnIdPattern = new(
        @"^[a-z0-9]+(-[a-z0-9]+)*\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // The Action name and version (AGREEMENT-KEY-TERMS@v1), bounded.
    private static readonly Regex ActionVersionPattern = new(
        @"^[A-Z][A-Z0-9-]{0,62}@v[1-9][0-9]{0,2}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
}
