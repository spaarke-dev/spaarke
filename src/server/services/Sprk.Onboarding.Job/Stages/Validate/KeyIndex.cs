using System.Buffers.Binary;
using System.Collections;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// A column whose value names one row of a table: the source id, the record number, or a column that a
/// relationship matches on. It says which value a row has there and when two values are one.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="SourceKey.Comparer"/> and
/// <see cref="RecordNumberKey.Comparer"/>, which it uses. Extension: they compare two texts and know no row. Cost of doing nothing: the
/// index, the checks and the queries each choose a comparison.</remarks>
internal sealed record KeyColumn(string Table, string Column)
{
    private static readonly (CompareInfo Compare, CompareOptions Options) SourceKeyRule =
        StringComparer.IsWellKnownCultureAwareComparer(SourceKey.Comparer, out var compare, out var options)
            ? (compare, options)
            : throw new InvalidOperationException("The comparison of source keys gives no sort key.");

    private static readonly string[] NumberColumns =
        [RecordColumnSets.MatterNumberColumn, RecordColumnSets.ProjectNumberColumn, RecordColumnSets.EventNumberColumn];

    public static KeyColumn SourceIdOf(string table) => new(table, LandingColumns.SourceId);

    /// <summary>
    /// The record number of <paramref name="table"/>, or null when the table has none. A number column is named after its table; the shared
    /// map of each table's columns is not read here, because only reviewed refusals may read it.
    /// </summary>
    public static KeyColumn? NumberOf(string table) =>
        NumberColumns.FirstOrDefault(column => column == $"{table}number") is { } number ? new KeyColumn(table, number) : null;

    public bool IsSourceId => Column == LandingColumns.SourceId;

    /// <summary>When two values are one key.</summary>
    public IEqualityComparer<string> Comparer => IsNumber ? new NumberComparer(Table) : SourceKey.Comparer;

    private bool IsNumber => NumberOf(Table)?.Column == Column;

    /// <summary>The key that <paramref name="value"/> states, or null when it states none. A source id the load refuses is no key.</summary>
    public string? KeyOf(object? value) =>
        !IsSourceId ? TransformValues.Trimmed(value)
        : TransformValues.Text(value) is { } id && SourceKey.ValidateSourceId(id) is null ? id
        : null;

    /// <summary>The first 16 bytes of a SHA-256 over the column and the key as <see cref="Comparer"/> sees it.</summary>
    public KeyHash HashOf(string key)
    {
        var folded = IsNumber
            ? Encoding.UTF8.GetBytes(RecordNumberCheck.FoldForCollation(key).ToUpperInvariant())
            : SourceKeyRule.Compare.GetSortKey(key, SourceKeyRule.Options).KeyData;
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData([.. Encoding.UTF8.GetBytes($"{Table}\0{Column}\0"), .. folded], hash);
        return new KeyHash(BinaryPrimitives.ReadUInt64BigEndian(hash), BinaryPrimitives.ReadUInt64BigEndian(hash[8..]));
    }

    private sealed class NumberComparer(string table) : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) =>
            x is null || y is null ? x == y : RecordNumberKey.Comparer.Equals(RecordNumberCheck.NumberKey(table, x), RecordNumberCheck.NumberKey(table, y));

        public int GetHashCode(string number) => RecordNumberKey.Comparer.GetHashCode(RecordNumberCheck.NumberKey(table, number));
    }
}

/// <summary>16 bytes that stand for a key.</summary>
internal readonly record struct KeyHash(ulong High, ulong Low);

/// <summary>
/// Which row of the batch has which key, for every table of one map run. A row is known by its number over all tables, in load order; the
/// index holds the hash of a key and that number, and no text but the keys that several rows share. For a column other than the source id it
/// also holds one bit per row: whether the row states a value there.
/// </summary>
/// <remarks>
/// <para><b>Passes.</b> One over all rows; one more over the tables in which two rows have one hash, to compare the keys themselves.</para>
/// <para>A key that is looked for is taken for the row with its hash. Two such keys would have to share 16 bytes of a SHA-256.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: none; a set of texts is several times larger. Extension: none. Cost of
/// doing nothing: parents and duplicates need one query per row.</para>
/// </remarks>
internal sealed class KeyIndex
{
    private readonly Func<KeyColumn, string, KeyHash> _hashOf;
    private readonly Dictionary<string, TableRows> _tables = new(StringComparer.Ordinal);
    private readonly Dictionary<KeyHash, int> _rowByHash;
    private readonly Dictionary<KeyHash, List<SharedKey>> _shared = [];
    private readonly Dictionary<KeyColumn, BitArray> _stated = [];

    private KeyIndex(int rows, Func<KeyColumn, string, KeyHash> hashOf)
    {
        Rows = rows;
        _hashOf = hashOf;
        _rowByHash = new Dictionary<KeyHash, int>(rows);
    }

    /// <summary>How many rows the batch has.</summary>
    public int Rows { get; }

    /// <summary>The tables with a row whose source id is missing or refused, or whose source id or record number another row has.</summary>
    public HashSet<string> TablesWithDefects { get; } = new(StringComparer.Ordinal);

    /// <param name="context">The map run.</param>
    /// <param name="reader">Reads its rows.</param>
    /// <param name="hashOf">Gives a key's hash: <see cref="KeyColumn.HashOf"/>.</param>
    /// <param name="ct">Cancels the reads.</param>
    public static async Task<KeyIndex> BuildAsync(
        ValidationContext context, MappedRowReader reader, Func<KeyColumn, string, KeyHash> hashOf, CancellationToken ct)
    {
        var rows = (context.Mapping.Tables ?? []).Sum(table => table.Rows);
        if (rows > Array.MaxLength)
        {
            throw new StageRefusedException(StageCodes.BatchTooLarge);
        }

        var index = new KeyIndex((int)rows, hashOf);
        var next = 0;
        foreach (var name in context.Tables)
        {
            var table = index._tables[name] = new TableRows(next, ColumnsOf(context, name));
            foreach (var column in table.Columns.Where(column => !column.IsSourceId))
            {
                index._stated[column] = new BitArray(index.Rows);
            }

            await foreach (var row in reader.ReadAsync(context.BatchId, context.Mapping, name, ct).ConfigureAwait(false))
            {
                index.Add(name, table, row, next++);
            }
        }

        foreach (var name in context.Tables.Where(name => index._tables[name].SharesAHash))
        {
            var row = index._tables[name].First;
            await foreach (var staged in reader.ReadAsync(context.BatchId, context.Mapping, name, ct).ConfigureAwait(false))
            {
                index.Compare(index._tables[name], staged, row++);
            }
        }

        return index;
    }

    /// <summary>The first row with <paramref name="key"/> in <paramref name="column"/>, or -1, and how many have it.</summary>
    /// <param name="column">The column.</param>
    /// <param name="key">The key.</param>
    /// <param name="gone">The rows that do not count, or null when each does.</param>
    public (int Row, int Count) Find(KeyColumn column, string key, BitArray? gone = null)
    {
        var hash = _hashOf(column, key);
        if (_shared.TryGetValue(hash, out var keys))
        {
            var (first, count) = (-1, 0);
            foreach (var one in keys.Find(shared => shared.Is(column, key))?.Rows ?? [])
            {
                if (gone?[one] != true)
                {
                    first = count++ == 0 ? one : first;
                }
            }

            return (first, count);
        }

        return _rowByHash.TryGetValue(hash, out var row) && gone?[row] != true ? (row, 1) : (-1, 0);
    }

    /// <summary>The rows with <paramref name="key"/> in <paramref name="column"/>, in their order.</summary>
    public IReadOnlyList<int> RowsWith(KeyColumn column, string key)
    {
        var hash = _hashOf(column, key);
        return _shared.TryGetValue(hash, out var keys) ? keys.Find(shared => shared.Is(column, key))?.Rows ?? []
            : _rowByHash.TryGetValue(hash, out var row) ? [row]
            : [];
    }

    /// <summary>Whether the row with the number <paramref name="row"/> states a value in <paramref name="column"/>, not the source id.</summary>
    public bool States(KeyColumn column, int row) => _stated[column][row];

    /// <summary>The number of the first row of <paramref name="table"/>; its rows follow each other in the order they are read.</summary>
    public int FirstOf(string table) => _tables[table].First;

    /// <summary>How many rows <paramref name="table"/> has.</summary>
    public int RowsOf(string table) => _tables[table].End - _tables[table].First;

    /// <summary>The number of the row at <paramref name="position"/>, or -1 when the table has none there.</summary>
    public int RowAt(string table, StagedRowPosition position)
    {
        var rows = _tables[table];
        if (position.Part < 0 || position.Part >= rows.Parts.Count || position.RowNumber < 1)
        {
            return -1;
        }

        var row = rows.Parts[position.Part] + position.RowNumber - 1;
        return row < (position.Part + 1 < rows.Parts.Count ? rows.Parts[position.Part + 1] : rows.End) ? (int)row : -1;
    }

    /// <summary>The position of the row with the number <paramref name="row"/>.</summary>
    public StagedRowPosition PositionOf(int row)
    {
        var parts = _tables[TableOf(row)].Parts;
        var part = parts.BinarySearch(row);
        part = part < 0 ? ~part - 1 : part;
        return new StagedRowPosition(part, row - parts[part] + 1);
    }

    /// <summary>The table of the row with the number <paramref name="row"/>.</summary>
    public string TableOf(int row) => _tables.Single(table => row >= table.Value.First && row < table.Value.End).Key;

    /// <summary>The columns by which a row of <paramref name="table"/> can be named, each once.</summary>
    private static List<KeyColumn> ColumnsOf(ValidationContext context, string table) =>
    [
        .. new[] { KeyColumn.SourceIdOf(table), KeyColumn.NumberOf(table) }.OfType<KeyColumn>()
            .Concat(context.Definition.Relationships
                .Where(relationship => relationship.MatchOn is not null
                    && context.Definition.Entities.Any(entity => entity.Name == relationship.Parent && entity.Table == table))
                .Select(relationship => new KeyColumn(table, relationship.MatchOn!)))
            .Distinct(),
    ];

    private void Add(string name, TableRows table, MappedRow row, int number)
    {
        if (row.Position.Part == table.Parts.Count)
        {
            table.Parts.Add(number);
        }

        table.End = number + 1;
        foreach (var column in table.Columns)
        {
            if (column.KeyOf(row.Values.GetValueOrDefault(column.Column)) is not { } key)
            {
                if (column.IsSourceId)
                {
                    TablesWithDefects.Add(name);
                }

                continue;
            }

            if (!column.IsSourceId)
            {
                _stated[column][number] = true;
            }

            var hash = _hashOf(column, key);
            if (!_rowByHash.TryAdd(hash, number))
            {
                _shared.TryAdd(hash, []);
                table.SharesAHash = true;
                _tables[TableOf(_rowByHash[hash])].SharesAHash = true;
            }
        }
    }

    /// <summary>Counts the rows of each key behind a hash that several rows have.</summary>
    private void Compare(TableRows table, MappedRow row, int number)
    {
        foreach (var column in table.Columns)
        {
            if (column.KeyOf(row.Values.GetValueOrDefault(column.Column)) is not { } key || !_shared.TryGetValue(_hashOf(column, key), out var keys))
            {
                continue;
            }

            if (keys.Find(shared => shared.Is(column, key)) is not { } found)
            {
                keys.Add(new SharedKey(column, key, number));
            }
            else
            {
                found.Rows.Add(number);
                if (column.IsSourceId || column == KeyColumn.NumberOf(column.Table))
                {
                    TablesWithDefects.Add(column.Table);
                }
            }
        }
    }

    private sealed class TableRows(int first, List<KeyColumn> columns)
    {
        public int First { get; } = first;

        /// <summary>The number after the last row's.</summary>
        public int End { get; set; } = first;

        /// <summary>The number of each part's first row.</summary>
        public List<int> Parts { get; } = [];

        public List<KeyColumn> Columns => columns;

        public bool SharesAHash { get; set; }
    }

    private sealed class SharedKey(KeyColumn column, string key, int row)
    {
        /// <summary>The rows that have it, in their order.</summary>
        public List<int> Rows { get; } = [row];

        public bool Is(KeyColumn other, string value) => other == column && column.Comparer.Equals(value, key);
    }
}

/// <summary>Gives the <see cref="KeyIndex"/> of a map run, built once: the checks of one run share it.</summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="ValidationContext"/>. Extension: it is made before any row
/// is read. Cost of doing nothing: each check that needs the index reads every row for it again.</remarks>
public sealed class KeyIndexes(MappedRowReader rows)
{
    private (Guid MapRunId, KeyIndex Index)? _last;

    /// <summary>Gives a key's hash; a test gives another, so that two keys share one.</summary>
    internal Func<KeyColumn, string, KeyHash> HashOf { get; init; } = (column, key) => column.HashOf(key);

    internal async Task<KeyIndex> OfAsync(ValidationContext context, CancellationToken ct)
    {
        if (_last?.MapRunId != context.MapRunId)
        {
            _last = (context.MapRunId, await KeyIndex.BuildAsync(context, rows, HashOf, ct).ConfigureAwait(false));
        }

        return _last.Value.Index;
    }
}
