namespace Spaarke.Dataverse.Onboarding;

/// <summary>The kind of a column a trigger policy may test (owner D-ON-23: a closed, typed predicate set).</summary>
public enum TriggerPolicyColumnKind
{
    /// <summary>The table's status column. At most one per table; tested by <c>statusIn</c> and carried in <see cref="RowFacts.StatusCode"/>.</summary>
    Status,

    /// <summary>A code column (a record type, an office, a filing-type code); tested by <c>in</c> / <c>notIn</c>, carried in <see cref="RowFacts.Codes"/>.</summary>
    Code,

    /// <summary>A date column; tested by <c>onOrAfter</c>, carried in <see cref="RowFacts.Dates"/>.</summary>
    Date,
}

/// <summary>
/// What the "initial-import" preset needs to know about one table (<see cref="TriggerPolicyPresets.InitialImport"/>): which status
/// codes are active, which are inactive, and which date column dates the record.
/// </summary>
/// <param name="ActiveStatusCodes">Status codes of active records. Empty: the live rule has no status test.</param>
/// <param name="InactiveStatusCodes">Status codes of inactive records, stamped Don't Monitor at import. Empty: nothing is stamped.</param>
/// <param name="RecordDateColumn">The date column the record cutoff applies to; null: the live rule has no date test.</param>
public sealed record TriggerPolicyPresetDefaults(
    IReadOnlyList<string> ActiveStatusCodes,
    IReadOnlyList<string> InactiveStatusCodes,
    string? RecordDateColumn);

/// <summary>
/// The columns a trigger policy may name, per table, with their kinds (spaarke-data-onboarding-r1 task 040). Two implementers:
/// the onboarding job's table descriptors (task 030), against which a policy is validated when the job saves it, and
/// <see cref="TriggerPolicyColumns"/>, the stored policy's own <c>columns</c> section, which is the catalog inside the BFF and the
/// rules engine's docket build (the job validated it against the descriptors, and its hash is checked before use).
/// </summary>
/// <remarks>Names are Dataverse logical names, compared ordinally; callers never rely on the implementer's own comparer.</remarks>
public interface ITriggerPolicyColumnCatalog
{
    /// <summary>The tables the catalog knows.</summary>
    IEnumerable<string> Tables { get; }

    /// <summary>The columns of <paramref name="table"/> with their kinds, or null when the catalog does not know the table.</summary>
    IReadOnlyDictionary<string, TriggerPolicyColumnKind>? ColumnsOf(string table);

    /// <summary>
    /// The "initial-import" preset's defaults for <paramref name="table"/>, or null when the catalog declares none: the preset then
    /// gives the table no rules, so its rows are baselined and none is stamped (the safe side of D-ON-17).
    /// </summary>
    TriggerPolicyPresetDefaults? PresetDefaults(string table);
}

/// <summary>
/// The stored policy's own <c>columns</c> section as a catalog (<see cref="ImportTriggerPolicy.Columns"/>): every table and column
/// the policy names, with its kind. It declares no preset defaults: a stored policy is already expanded.
/// </summary>
public sealed class TriggerPolicyColumns : ITriggerPolicyColumnCatalog
{
    private readonly SortedDictionary<string, IReadOnlyDictionary<string, TriggerPolicyColumnKind>> _tables;

    internal TriggerPolicyColumns(IEnumerable<KeyValuePair<string, IReadOnlyDictionary<string, TriggerPolicyColumnKind>>> tables)
    {
        _tables = new SortedDictionary<string, IReadOnlyDictionary<string, TriggerPolicyColumnKind>>(StringComparer.Ordinal);
        foreach (var (table, columns) in tables)
        {
            _tables[table] = OrdinalCopy(columns);
        }
    }

    /// <inheritdoc />
    public IEnumerable<string> Tables => _tables.Keys;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, TriggerPolicyColumnKind>? ColumnsOf(string table) =>
        _tables.TryGetValue(table, out var columns) ? columns : null;

    /// <inheritdoc />
    public TriggerPolicyPresetDefaults? PresetDefaults(string table) => null;

    /// <summary>The status column of <paramref name="table"/>, or null when it has none (or the table is unknown).</summary>
    public string? StatusColumnOf(string table) =>
        ColumnsOf(table)?.FirstOrDefault(c => c.Value == TriggerPolicyColumnKind.Status).Key;

    /// <summary>
    /// The columns of <paramref name="table"/> keyed ordinally, or null when the catalog does not list the table under exactly that
    /// name (ordinal): a catalog whose own lookup ignores case can never make "SPRK_MATTER" a known table.
    /// </summary>
    internal static SortedDictionary<string, TriggerPolicyColumnKind>? OrdinalColumnsOf(ITriggerPolicyColumnCatalog catalog, string table) =>
        catalog.Tables.Contains(table, StringComparer.Ordinal) && catalog.ColumnsOf(table) is { } columns ? OrdinalCopy(columns) : null;

    /// <summary>A copy of <paramref name="columns"/> keyed ordinally, so a lookup never depends on the source's comparer.</summary>
    internal static SortedDictionary<string, TriggerPolicyColumnKind> OrdinalCopy(IReadOnlyDictionary<string, TriggerPolicyColumnKind> columns)
    {
        var copy = new SortedDictionary<string, TriggerPolicyColumnKind>(StringComparer.Ordinal);
        foreach (var (column, kind) in columns)
        {
            copy[column] = kind;
        }

        return copy;
    }
}
