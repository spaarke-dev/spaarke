namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// The resolved facts of one row that a trigger policy decides on (shape agreed with rules-engine-r1 on 2026-12-08; task 040).
/// Keys are the catalog's column names, compared ordinally. Build one with <see cref="Create"/>, which refuses a key the catalog does
/// not hold for the table (<see cref="TriggerPolicyValidator.UnknownFactCode"/>); <see cref="ImportTriggerPolicy.IsLive"/> checks the
/// keys again against the policy's own columns, so a fact built by hand is never silently ignored either.
/// </summary>
/// <param name="StatusCode">The value of the table's status column; null when it is missing.</param>
/// <param name="Codes">Code column values by column name; an absent key or a null value is a missing code.</param>
/// <param name="Dates">Date column values by column name; an absent key or a null value is a missing date.</param>
/// <param name="DontMonitor">True when the row carries the Don't Monitor flag (D-ON-22): it is never live.</param>
public sealed record RowFacts(
    string? StatusCode,
    IReadOnlyDictionary<string, string?> Codes,
    IReadOnlyDictionary<string, DateOnly?> Dates,
    bool DontMonitor)
{
    private static readonly IReadOnlyDictionary<string, string?> NoCodes = new Dictionary<string, string?>(StringComparer.Ordinal);
    private static readonly IReadOnlyDictionary<string, DateOnly?> NoDates = new Dictionary<string, DateOnly?>(StringComparer.Ordinal);

    /// <summary>
    /// Builds the facts of a row of <paramref name="table"/>, checked against <paramref name="catalog"/>: every code key must be a code
    /// column of the table, every date key a date column, and a status value needs a status column. Every problem is reported
    /// together in one <see cref="TriggerPolicyException"/>, naming table and column only (never a value, ADR-015).
    /// </summary>
    /// <param name="table">The table's logical name.</param>
    /// <param name="catalog">The catalog the keys are checked against (the job's descriptors, or a stored policy's <see cref="ImportTriggerPolicy.Columns"/>).</param>
    /// <param name="statusCode">The status value, or null when missing.</param>
    /// <param name="codes">Code values by column; null means none.</param>
    /// <param name="dates">Date values by column; null means none.</param>
    /// <param name="dontMonitor">The row's Don't Monitor flag.</param>
    /// <returns>The facts, with their dictionaries copied and keyed ordinally.</returns>
    /// <exception cref="TriggerPolicyException">A key the catalog does not hold for the table, or a key of the wrong kind.</exception>
    public static RowFacts Create(
        string table,
        ITriggerPolicyColumnCatalog catalog,
        string? statusCode,
        IReadOnlyDictionary<string, string?>? codes,
        IReadOnlyDictionary<string, DateOnly?>? dates,
        bool dontMonitor)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(catalog);

        var columns = TriggerPolicyColumns.OrdinalColumnsOf(catalog, table);
        var facts = new RowFacts(
            statusCode,
            codes is null ? NoCodes : new Dictionary<string, string?>(codes, StringComparer.Ordinal),
            dates is null ? NoDates : new Dictionary<string, DateOnly?>(dates, StringComparer.Ordinal),
            dontMonitor);

        ThrowIfUnknown(table, columns, facts);
        return facts;
    }

    /// <summary>The codes, never null (a record built by hand may pass null).</summary>
    internal IReadOnlyDictionary<string, string?> CodesOrEmpty => Codes ?? NoCodes;

    /// <summary>The dates, never null (a record built by hand may pass null).</summary>
    internal IReadOnlyDictionary<string, DateOnly?> DatesOrEmpty => Dates ?? NoDates;

    /// <summary>
    /// Throws when a key of <paramref name="facts"/> is not a column of the right kind in <paramref name="columns"/> (null: the table
    /// is unknown, so every key is). A status value needs a status column.
    /// </summary>
    internal static void ThrowIfUnknown(string table, IReadOnlyDictionary<string, TriggerPolicyColumnKind>? columns, RowFacts facts)
    {
        var errors = new List<TriggerPolicyError>();

        if (facts.StatusCode is not null && (columns is null || !columns.Values.Contains(TriggerPolicyColumnKind.Status)))
        {
            errors.Add(new TriggerPolicyError(
                TriggerPolicyValidator.UnknownFactCode, table, null, null, $"Table '{table}' has no status column, but the facts carry a status."));
        }

        Check(facts.CodesOrEmpty.Keys, TriggerPolicyColumnKind.Code);
        Check(facts.DatesOrEmpty.Keys, TriggerPolicyColumnKind.Date);

        if (errors.Count > 0)
        {
            throw new TriggerPolicyException(errors);
        }

        void Check(IEnumerable<string> keys, TriggerPolicyColumnKind expected)
        {
            foreach (var key in keys.Order(StringComparer.Ordinal))
            {
                if (columns is null || !columns.TryGetValue(key, out var kind))
                {
                    errors.Add(new TriggerPolicyError(
                        TriggerPolicyValidator.UnknownFactCode, table, null, key, $"Column '{key}' is not a known column of table '{table}'."));
                }
                else if (kind != expected)
                {
                    errors.Add(new TriggerPolicyError(
                        TriggerPolicyValidator.WrongKindCode, table, null, key,
                        $"Column '{key}' of table '{table}' is a {kind} column, not a {expected} column."));
                }
            }
        }
    }
}
