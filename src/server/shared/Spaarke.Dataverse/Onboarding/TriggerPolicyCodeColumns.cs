using Microsoft.Xrm.Sdk.Metadata;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// What a trigger policy's codes are in the environment (spaarke-data-onboarding-r1 task 045): whether each tested column has a type with a
/// code, where the codes of a tested lookup are, and whether each such code names exactly one active row. Validation binds a policy with
/// <see cref="BindAsync"/>; the baseline pass asks <see cref="CheckColumnsAsync"/> and <see cref="CheckCodesAsync"/> again.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="TriggerPolicyValidator"/>, which is pure and reads no metadata
/// and no row. Extension: its callers use it without a connection. Cost of doing nothing: validation approves a policy that the baseline pass
/// refuses, or the two read one code differently.</remarks>
public static class TriggerPolicyCodeColumns
{
    internal const string StateColumn = "statecode";

    /// <summary>The types of column whose value is its own code. Any other type but a lookup is refused.</summary>
    private static readonly HashSet<string> ComparableTypes = new(StringComparer.Ordinal)
    {
        nameof(AttributeTypeCode.Picklist), nameof(AttributeTypeCode.State), nameof(AttributeTypeCode.Status),
        nameof(AttributeTypeCode.String), nameof(AttributeTypeCode.Memo),
    };

    /// <summary>
    /// The policy as a batch stores it: <paramref name="policy"/> with a <c>codeColumns</c> entry for each tested lookup, taken from the
    /// mapping, and with each code of such a lookup in the reference table's spelling. Two codes of a rule that become the same both stay.
    /// </summary>
    /// <param name="sourcesOf">Where the code lists of the batch's mapping find the rows of a lookup, by table and column.</param>
    public static async Task<TriggerPolicyValidationResult> BindAsync(
        IGenericEntityService dataverse, ImportTriggerPolicy policy,
        Func<string, string, IReadOnlyCollection<TriggerPolicyCodeColumn>> sourcesOf, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(sourcesOf);

        var metadataOf = MetadataOnce(table => dataverse.GetColumnMetadataAsync(table, ct));
        var errors = new List<TriggerPolicyError>();
        var bound = policy.CodeColumns.ToDictionary(entry => (entry.Table, entry.Column), entry => entry.Source);
        foreach (var (table, column) in TestedCodes(policy))
        {
            if (!IsLookup((await metadataOf(table).ConfigureAwait(false)).GetValueOrDefault(column)))
            {
                continue;
            }

            switch (sourcesOf(table, column).Distinct().ToArray())
            {
                case []:
                    errors.Add(new(TriggerPolicyValidator.CodeListMissingCode, table, null, column,
                        $"A rule tests lookup '{column}' of table '{table}', which no code list of the mapping fills."));
                    break;
                case [var source]:
                    if (bound.TryGetValue((table, column), out var stated) && stated != source)
                    {
                        errors.Add(new(TriggerPolicyValidator.CodeColumnMismatchCode, table, null, column,
                            $"codeColumns of column '{column}' of table '{table}' names another place than the mapping's code list."));
                    }

                    bound[(table, column)] = source;
                    break;
                default:
                    errors.Add(new(TriggerPolicyValidator.CodeListsDifferCode, table, null, column,
                        $"The code lists that fill lookup '{column}' of table '{table}' differ in their reference table or match column."));
                    break;
            }
        }

        if (errors.Count > 0)
        {
            return new TriggerPolicyValidationResult(null, errors);
        }

        var placed = With(policy, policy.Tables, bound);
        if (await CheckColumnsAsync(placed, metadataOf).ConfigureAwait(false) is { Count: > 0 } refused)
        {
            return new TriggerPolicyValidationResult(null, refused);
        }

        var (spelled, unresolved) = await ResolveAsync(dataverse, placed, ct).ConfigureAwait(false);
        return unresolved.Count > 0
            ? new TriggerPolicyValidationResult(null, unresolved)
            : TriggerPolicyValidator.ValidateCore(With(placed, spelled, bound).ToCanonicalJson(), catalog: null);
    }

    /// <summary>
    /// Every column that a rule tests a code on and that has none as the policy states it, by metadata: a lookup without an entry in
    /// <c>codeColumns</c>, an entry for a column that is no lookup or does not point to its table, an entry whose match column is no text
    /// column of a table with active rows, and a type without a code. <c>statusIn</c> tests the status column.
    /// </summary>
    /// <param name="metadataOf">The column metadata of a table.</param>
    public static async Task<IReadOnlyList<TriggerPolicyError>> CheckColumnsAsync(
        ImportTriggerPolicy policy, Func<string, Task<IReadOnlyDictionary<string, ColumnMetadata>>> metadataOf)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(metadataOf);

        var errors = new List<TriggerPolicyError>();
        foreach (var (table, column) in TestedCodes(policy))
        {
            var metadata = (await metadataOf(table).ConfigureAwait(false)).GetValueOrDefault(column);
            var source = policy.CodeColumnOf(table, column);
            if (source is null)
            {
                if (IsLookup(metadata))
                {
                    Refuse(TriggerPolicyValidator.CodeColumnMissingCode, $"A rule tests lookup '{column}' of table '{table}', and codeColumns does not name it.");
                }
                else if (metadata?.AttributeType is not { } type || !ComparableTypes.Contains(type))
                {
                    Refuse(TriggerPolicyValidator.CodeTypeUnsupportedCode, $"A rule tests a code on column '{column}' of table '{table}', whose type has no code.");
                }

                continue;
            }

            if (!IsLookup(metadata) || metadata!.Targets?.Contains(source.Table, StringComparer.OrdinalIgnoreCase) != true)
            {
                Refuse(TriggerPolicyValidator.CodeColumnMismatchCode, $"Column '{column}' of table '{table}' is no lookup to '{source.Table}', which codeColumns names.");
                continue;
            }

            var reference = await metadataOf(source.Table).ConfigureAwait(false);
            if (reference.GetValueOrDefault(source.Column)?.AttributeType != nameof(AttributeTypeCode.String) || !reference.ContainsKey(StateColumn))
            {
                Refuse(TriggerPolicyValidator.CodeColumnMismatchCode, $"'{source.Table}' has no text column '{source.Column}' or no active rows, and codeColumns names it for '{table}.{column}'.");
            }

            void Refuse(string code, string message) => errors.Add(new TriggerPolicyError(code, table, null, column, message));
        }

        return errors;
    }

    /// <summary>Every code on a lookup of <c>codeColumns</c> that is not the code of exactly one active row, or that the row spells
    /// otherwise.</summary>
    public static async Task<IReadOnlyList<TriggerPolicyError>> CheckCodesAsync(
        IGenericEntityService dataverse, ImportTriggerPolicy policy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(policy);

        var (spelled, errors) = await ResolveAsync(dataverse, policy, ct).ConfigureAwait(false);
        if (errors.Count > 0)
        {
            return errors;
        }

        return
        [
            .. from table in policy.Tables
               from pair in RulesOf(table.Value).Zip(RulesOf(spelled[table.Key]))
               from predicate in pair.First.When.Zip(pair.Second.When)
               where !predicate.First.Codes.SequenceEqual(predicate.Second.Codes, StringComparer.Ordinal)
               select new TriggerPolicyError(
                   TriggerPolicyValidator.CodeNotFoundCode, table.Key, pair.First.Name, ColumnOf(policy, table.Key, predicate.First),
                   $"Rule '{pair.First.Name}' of table '{table.Key}' has a code that the reference table spells otherwise."),
        ];
    }

    /// <summary>A reader of column metadata that asks for each table once.</summary>
    public static Func<string, Task<IReadOnlyDictionary<string, ColumnMetadata>>> MetadataOnce(
        Func<string, Task<IReadOnlyDictionary<string, ColumnMetadata>>> read)
    {
        var known = new Dictionary<string, IReadOnlyDictionary<string, ColumnMetadata>>(StringComparer.Ordinal);
        return async table => known.TryGetValue(table, out var columns) ? columns : known[table] = await read(table).ConfigureAwait(false);
    }

    /// <summary>The rules of <paramref name="policy"/> with each code of a lookup of <c>codeColumns</c> as its reference row spells it, and
    /// every code that has not exactly one active row. Codes are compared without regard to case.</summary>
    private static async Task<(Dictionary<string, TriggerPolicyTable> Tables, List<TriggerPolicyError> Errors)> ResolveAsync(
        IGenericEntityService dataverse, ImportTriggerPolicy policy, CancellationToken ct)
    {
        var tests = (from table in policy.Tables
                     from predicate in RulesOf(table.Value).SelectMany(rule => rule.When)
                     let source = SourceOf(policy, table.Key, predicate)
                     where source is not null
                     select (Source: source, predicate.Codes)).ToArray();

        var spellings = new Dictionary<TriggerPolicyCodeColumn, ILookup<string, string>>();
        foreach (var source in tests.GroupBy(test => test.Source, test => test.Codes))
        {
            var rows = new Dictionary<Guid, string?>();
            foreach (var chunk in source.SelectMany(codes => codes).Distinct(StringComparer.OrdinalIgnoreCase).Chunk(ReferenceRows.ValuesPerQuery))
            {
                foreach (var (id, text) in await ReferenceRows.ReadAsync(
                    dataverse, source.Key, source.Key.Column, [.. chunk.Cast<object>()], onlyActive: true, ct).ConfigureAwait(false))
                {
                    rows[id] = text;
                }
            }

            spellings[source.Key] = rows.Values.OfType<string>().ToLookup(text => text, StringComparer.OrdinalIgnoreCase);
        }

        var errors = new List<TriggerPolicyError>();
        var tables = policy.Tables.ToDictionary(
            table => table.Key,
            table => table.Value with
            {
                LiveWhen = [.. table.Value.LiveWhen.Select(rule => Spelled(table.Key, rule))],
                DontMonitorWhen = [.. table.Value.DontMonitorWhen.Select(rule => Spelled(table.Key, rule))],
            },
            StringComparer.Ordinal);
        return (tables, errors);

        TriggerPolicyRule Spelled(string table, TriggerPolicyRule rule) => rule with
        {
            When =
            [
                .. rule.When.Select(predicate => SourceOf(policy, table, predicate) is { } source
                    ? predicate with { Codes = [.. predicate.Codes.Select((code, index) => SpellingOf(table, rule, predicate, source, code, index + 1))] }
                    : predicate),
            ],
        };

        string SpellingOf(string table, TriggerPolicyRule rule, TriggerPolicyPredicate predicate, TriggerPolicyCodeColumn source, string code, int place)
        {
            var found = spellings[source][code].ToArray();
            if (found is [var spelling])
            {
                return spelling;
            }

            errors.Add(new TriggerPolicyError(
                found.Length == 0 ? TriggerPolicyValidator.CodeNotFoundCode : TriggerPolicyValidator.CodeAmbiguousCode,
                table, rule.Name, ColumnOf(policy, table, predicate),
                $"Code {place} of rule '{rule.Name}' names {(found.Length == 0 ? "no" : "more than one")} active row of '{source.Table}'."));
            return code;
        }
    }

    private static ImportTriggerPolicy With(
        ImportTriggerPolicy policy, IEnumerable<KeyValuePair<string, TriggerPolicyTable>> tables,
        Dictionary<(string Table, string Column), TriggerPolicyCodeColumn> codeColumns) =>
        new(policy.Columns, tables, codeColumns.Select(entry => (entry.Key.Table, entry.Key.Column, entry.Value)));

    private static IEnumerable<(string Table, string Column)> TestedCodes(ImportTriggerPolicy policy) =>
        policy.Tables.SelectMany(table => policy.ColumnsTestedBy(table.Key, RulesOf(table.Value))
            .Where(column => column.Value != TriggerPolicyColumnKind.Date)
            .Select(column => (table.Key, column.Key)));

    private static IEnumerable<TriggerPolicyRule> RulesOf(TriggerPolicyTable table) => table.LiveWhen.Concat(table.DontMonitorWhen);

    private static string? ColumnOf(ImportTriggerPolicy policy, string table, TriggerPolicyPredicate predicate) =>
        predicate.Column ?? policy.Columns.StatusColumnOf(table);

    private static TriggerPolicyCodeColumn? SourceOf(ImportTriggerPolicy policy, string table, TriggerPolicyPredicate predicate) =>
        ColumnOf(policy, table, predicate) is { } column ? policy.CodeColumnOf(table, column) : null;

    private static bool IsLookup(ColumnMetadata? column) => column?.AttributeType == nameof(AttributeTypeCode.Lookup);
}
