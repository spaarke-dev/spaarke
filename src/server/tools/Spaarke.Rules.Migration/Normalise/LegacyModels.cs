using Spaarke.Rules.Migration.Input;

namespace Spaarke.Rules.Migration.Normalise;

/// <summary>A legacy rule header (<c>tblRuleDefination</c>). Free-text columns are kept in memory only, never written to a report.</summary>
public sealed record LegacyRule(
    long Id,
    string Activity,
    long? RuleTypeId,
    long? StageId,
    IReadOnlyList<long> MatterTypeIds,
    IReadOnlyList<long> JurisdictionIds,
    IReadOnlyList<long> SubTypeIds,
    IReadOnlyList<long> TriggerIds,
    string? ConditionFormat,
    long? TriggerCriteriaId,
    string? CalcCode,
    bool Active,
    string? Notes,
    string? Reference,
    string? ReferenceLink,
    string? VersionNotes)
{
    /// <summary>The legacy <c>ModifiedOn</c> column as stored (the last edit; coverage counts rules last edited before 2021, review Q10.3).</summary>
    public string? ModifiedOn { get; init; }

    /// <summary>The legacy <c>IsStatutory</c> flag; null when the column is empty (review Q10.3 item 5).</summary>
    public bool? IsStatutory { get; init; }
}

/// <summary>A legacy condition (<c>tblConditions</c>).</summary>
public sealed record LegacyCondition(long Id, long RuleId, long? FieldId, long? OperatorId, string? Value, long? ValueTypeId);

/// <summary>A legacy outcome row (<c>tblOutcomes</c>).</summary>
public sealed record LegacyOutcome(
    long Id,
    long RuleId,
    long? OutcomeTypeId,
    string? Label,
    long? FieldId,
    string? Value,
    long? ValueTypeId,
    long? BaseFieldId,
    long? BaseFieldValueTypeId);

/// <summary>A country or office from <c>tblCountryMaster</c>. Abbreviations are not unique (MO occurs twice); the id is.</summary>
public sealed record LegacyCountry(long Id, string Name, string Abbreviation);

/// <summary>The master and enum tables the rules point at, with a safe name lookup for each.</summary>
public sealed class LegacyLookups
{
    public required IReadOnlyDictionary<long, (string Object, string Name)> Fields { get; init; }

    public required IReadOnlyDictionary<long, string> Operators { get; init; }

    public required IReadOnlyDictionary<long, string> ValueTypes { get; init; }

    public required IReadOnlyDictionary<long, string> OutcomeTypes { get; init; }

    public required IReadOnlyDictionary<long, string> MatterTypes { get; init; }

    public required IReadOnlyDictionary<long, string> SubTypes { get; init; }

    public required IReadOnlyDictionary<long, string> Stages { get; init; }

    public required IReadOnlyDictionary<long, string> Treaties { get; init; }

    public required IReadOnlyDictionary<long, string> Triggers { get; init; }

    public required IReadOnlyDictionary<long, LegacyCountry> Countries { get; init; }

    /// <summary>(treaty id, country id) links from <c>tblTreatyGroup</c>.</summary>
    public required IReadOnlyList<(long TreatyId, long CountryId)> TreatyGroupLinks { get; init; }

    public required IReadOnlyList<string> DocCodeMaster { get; init; }

    /// <summary>The qualified field name, <c>Object.Field</c>, or <c>?id</c> when the mapping is missing.</summary>
    public string FieldName(long? id) =>
        id is { } key && Fields.TryGetValue(key, out var field) ? $"{field.Object}.{field.Name}" : $"?{(id is null ? "None" : id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}";

    public string OperatorName(long? id) => Name(Operators, id);

    public string ValueTypeName(long? id) => Name(ValueTypes, id);

    public string StageName(long? id) => id is { } key && Stages.TryGetValue(key, out var name) ? name : string.Empty;

    private static string Name(IReadOnlyDictionary<long, string> map, long? id) =>
        id is { } key && map.TryGetValue(key, out var name)
            ? name
            : $"?{(id is null ? "None" : id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}";
}

/// <summary>The typed legacy model: rules, conditions and outcomes with their lookups. Built once per run.</summary>
public sealed class LegacyDataSet
{
    public required LegacyLookups Lookups { get; init; }

    public required IReadOnlyList<LegacyRule> Rules { get; init; }

    public required IReadOnlyList<LegacyCondition> Conditions { get; init; }

    public required IReadOnlyList<LegacyOutcome> Outcomes { get; init; }

    /// <summary>Row counts as materialised by the loader, keyed by table name (for the self-check against the freeze manifest).</summary>
    public required IReadOnlyDictionary<string, int> RowCounts { get; init; }
}

/// <summary>
/// The three rule tables a data set is built from: the current tables, or one complete snapshot (only 2020-10-02 has all three,
/// review Q8.1). The lookups always come from the current tables.
/// </summary>
public sealed record RuleTables(string Rules, string Conditions, string Outcomes)
{
    public static RuleTables Current { get; } = new(AllowedTables.RuleDefinition, AllowedTables.Conditions, AllowedTables.Outcomes);

    /// <summary>The 2020-10-02 snapshot, the migration regression input (review section 4 step 10).</summary>
    public static RuleTables Snapshot20201002 { get; } = new("tblRuleDefination_20201002.json", "tblConditions_20201002.json", "tblOutcomes_20201002.json");

    public bool Contains(string fileName) => fileName == Rules || fileName == Conditions || fileName == Outcomes;
}

/// <summary>Builds the typed <see cref="LegacyDataSet"/> from tables the reader already returned.</summary>
public static class LegacyDataSetLoader
{
    /// <param name="tables">The tables the reader returned, by file name.</param>
    /// <param name="ruleTables">Which rule tables to build from; null means <see cref="RuleTables.Current"/>.</param>
    public static LegacyDataSet Load(IReadOnlyDictionary<string, LegacyTable> tables, RuleTables? ruleTables = null)
    {
        LegacyTable Table(string fileName) =>
            tables.TryGetValue(fileName, out var table)
                ? table
                : throw new MissingTableException(fileName);

        IReadOnlyDictionary<long, string> Names(string fileName, string column, string idColumn = "ID")
        {
            var map = new Dictionary<long, string>();
            foreach (var row in Table(fileName).Rows)
            {
                if (row.Long(idColumn) is { } id)
                {
                    map[id] = row.Text(column) ?? string.Empty;
                }
            }

            return map;
        }

        var fields = new Dictionary<long, (string, string)>();
        foreach (var row in Table(AllowedTables.FieldMapping).Rows)
        {
            if (row.Long("ID") is { } id)
            {
                fields[id] = (row.Text("IPFolioObjectName") ?? string.Empty, row.Text("IPFolioFieldName") ?? string.Empty);
            }
        }

        var countries = new Dictionary<long, LegacyCountry>();
        foreach (var row in Table(AllowedTables.CountryMaster).Rows)
        {
            if (row.Long("Id") is { } id)
            {
                countries[id] = new LegacyCountry(id, row.Text("Name") ?? string.Empty, row.Text("Abbreviation") ?? string.Empty);
            }
        }

        var links = Table(AllowedTables.TreatyGroup).Rows
            .Select(r => (Treaty: r.Long("TreatyID"), Country: r.Long("CountryID")))
            .Where(l => l.Treaty is not null && l.Country is not null)
            .Select(l => (l.Treaty!.Value, l.Country!.Value))
            .ToArray();

        var lookups = new LegacyLookups
        {
            Fields = fields,
            Operators = Names(AllowedTables.Operators, "Operator"),
            ValueTypes = Names(AllowedTables.ValueTypes, "ValueTypeOption"),
            OutcomeTypes = Names(AllowedTables.OutcomeTypesMaster, "OutcomeType"),
            MatterTypes = Names(AllowedTables.MatterTypeMaster, "MaterType"),
            SubTypes = Names(AllowedTables.SubTypeMaster, "SubType"),
            Stages = Names(AllowedTables.StageMaster, "Stage"),
            Treaties = Names(AllowedTables.Treaties, "TreatyName"),
            Triggers = Names(AllowedTables.TriggerdBy, "TriggerOption"),
            Countries = countries,
            TreatyGroupLinks = links,
            DocCodeMaster = Table(AllowedTables.DocCodeMaster).Rows.Select(r => r.Text("DocCode") ?? string.Empty).ToArray(),
        };

        ruleTables ??= RuleTables.Current;
        var rules = Table(ruleTables.Rules).Rows
            .Select(r => new LegacyRule(
                r.Long("ID") ?? throw new InvalidDataException("A rule row has no ID."),
                r.Text("Activity") ?? string.Empty,
                r.Long("RuleType"),
                r.Long("Stage"),
                Text.Ids(r.Text("MatterType")),
                Text.Ids(r.Text("Jurisdiction")),
                Text.Ids(r.Text("SubType")),
                Text.Ids(r.Text("TriggerdBy")),
                r.Text("ConditionFormat"),
                r.Long("TriggerCriteria"),
                r.Text("CalcCode"),
                r.Flag("Active"),
                r.Text("Notes"),
                r.Text("Reference"),
                r.Text("ReferenceLink"),
                r.Text("versionNotes"))
            {
                ModifiedOn = r.Text("ModifiedOn"),
                IsStatutory = r.NullableFlag("IsStatutory"),
            })
            .OrderBy(r => r.Id)
            .ToArray();

        var conditions = Table(ruleTables.Conditions).Rows
            .Select(r => new LegacyCondition(
                r.Long("ID") ?? throw new InvalidDataException("A condition row has no ID."),
                r.Long("Rule") ?? throw new InvalidDataException("A condition row has no Rule."),
                r.Long("Field"),
                r.Long("Operator"),
                r.Text("Value"),
                r.Long("ValueType")))
            .OrderBy(c => c.Id)
            .ToArray();

        var outcomes = Table(ruleTables.Outcomes).Rows
            .Select(r => new LegacyOutcome(
                r.Long("ID") ?? throw new InvalidDataException("An outcome row has no ID."),
                r.Long("Rule") ?? throw new InvalidDataException("An outcome row has no Rule."),
                r.Long("OutcomeType"),
                r.Text("Label"),
                r.Long("Field"),
                r.Text("Value"),
                r.Long("ValueType"),
                r.Long("BaseField"),
                r.Long("BaseFieldValueType")))
            .OrderBy(o => o.Id)
            .ToArray();

        return new LegacyDataSet
        {
            Lookups = lookups,
            Rules = rules,
            Conditions = conditions,
            Outcomes = outcomes,
            RowCounts = new SortedDictionary<string, int>(StringComparer.Ordinal)
            {
                ["tblRuleDefination"] = rules.Length,
                ["tblConditions"] = conditions.Length,
                ["tblOutcomes"] = outcomes.Length,
                ["tblFieldMapping"] = fields.Count,
                ["tblCountryMaster"] = countries.Count,
                ["tblTreatyGroup"] = links.Length,
            },
        };
    }
}
