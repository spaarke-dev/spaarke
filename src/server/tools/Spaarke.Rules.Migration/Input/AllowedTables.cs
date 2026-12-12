namespace Spaarke.Rules.Migration.Input;

/// <summary>How a table is used. Only <see cref="Rules"/> and <see cref="Lookup"/> tables are materialised row by row.</summary>
public enum TableRole
{
    /// <summary>The rule, condition, outcome and field-mapping tables.</summary>
    Rules,

    /// <summary>Master / enum tables (countries, operators, stages, treaties and so on).</summary>
    Lookup,

    /// <summary>Point-in-time copies (2019 to 2022). Frozen and counted; read row by row by later tasks only.</summary>
    Snapshot,

    /// <summary>The abandoned 2024 <c>rule_*</c> prototype tables. Frozen and counted only.</summary>
    Prototype,
}

/// <summary>One allow-listed legacy table. <see cref="FileName"/> is the exact name in the legacy folder.</summary>
public sealed record AllowedTable(string FileName, TableRole Role)
{
    /// <summary>The file name without its extension, as used in reports.</summary>
    public string TableName => Path.GetFileNameWithoutExtension(FileName);
}

/// <summary>
/// The explicit allow-list of legacy files this tool may read (owner directive: it never globs the
/// folder and reads everything). A name that is not here is refused, whatever it is called. The three
/// forbidden prefixes are never on this list; <see cref="ForbiddenTables"/> is checked first anyway.
/// DataSync bookkeeping files (<c>*_dss_tracking.json</c>, <c>*_dss.json</c>) are deliberately absent.
/// </summary>
public static class AllowedTables
{
    public const string RuleDefinition = "tblRuleDefination.json";
    public const string Conditions = "tblConditions.json";
    public const string Outcomes = "tblOutcomes.json";
    public const string FieldMapping = "tblFieldMapping.json";
    public const string CountryMaster = "tblCountryMaster.json";
    public const string Treaties = "tblTreaties.json";
    public const string TreatyGroup = "tblTreatyGroup.json";
    public const string MatterTypeMaster = "tblMatterTypeMaster.json";
    public const string SubTypeMaster = "tblSubTypeMaster.json";
    public const string StageMaster = "tblStageMaster.json";
    public const string RuleTypeMaster = "tblRuleTypeMaster.json";
    public const string TriggerdBy = "tblTriggerdBy.json";
    public const string TriggerCriteria = "tblTriggerCriteria.json";
    public const string OutcomeTypesMaster = "tblOutcomeTypesMaster.json";
    public const string Operators = "tblOperators.json";
    public const string ValueTypes = "tblValueTypes.json";
    public const string DocCodeMaster = "tblDocCodeMaster.json";

    private static readonly AllowedTable[] Tables =
    [
        new(RuleDefinition, TableRole.Rules),
        new(Conditions, TableRole.Rules),
        new(Outcomes, TableRole.Rules),
        new(FieldMapping, TableRole.Rules),

        new(CountryMaster, TableRole.Lookup),
        new(Treaties, TableRole.Lookup),
        new(TreatyGroup, TableRole.Lookup),
        new(MatterTypeMaster, TableRole.Lookup),
        new(SubTypeMaster, TableRole.Lookup),
        new(StageMaster, TableRole.Lookup),
        new(RuleTypeMaster, TableRole.Lookup),
        new(TriggerdBy, TableRole.Lookup),
        new(TriggerCriteria, TableRole.Lookup),
        new(OutcomeTypesMaster, TableRole.Lookup),
        new(Operators, TableRole.Lookup),
        new(ValueTypes, TableRole.Lookup),
        new(DocCodeMaster, TableRole.Lookup),
        new("tblChecklistMaster.json", TableRole.Lookup),
        new("tblLabelMaster.json", TableRole.Lookup),
        new("tblExecutionMaster.json", TableRole.Lookup),
        new("tblExecutionTypeMaster.json", TableRole.Lookup),
        new("tblDateTypeMaster.json", TableRole.Lookup),
        new("tblDateFieldOption.json", TableRole.Lookup),

        new("tblRuleDefination_20191122.json", TableRole.Snapshot),
        new("tblRuleDefination_20200113.json", TableRole.Snapshot),
        new("tblRuleDefination_20201002.json", TableRole.Snapshot),
        new("tblRuleDefination_20210426.json", TableRole.Snapshot),
        new("tblRuleDefination_20220418.json", TableRole.Snapshot),
        new("tblConditions_20201002.json", TableRole.Snapshot),
        new("tblOutcomes_20200703.json", TableRole.Snapshot),
        new("tblOutcomes_20201002.json", TableRole.Snapshot),
        new("tblCountryMaster_20200818.json", TableRole.Snapshot),
        new("tblSubTypeMaster_20200202.json", TableRole.Snapshot),

        new("rule_definition.json", TableRole.Prototype),
        new("rule_condition.json", TableRole.Prototype),
        new("rule_outcome.json", TableRole.Prototype),
        new("rule_family_reference.json", TableRole.Prototype),
        new("rule_family_membership.json", TableRole.Prototype),
    ];

    /// <summary>Every allow-listed table, in a fixed order (rules, lookups, snapshots, prototype).</summary>
    public static IReadOnlyList<AllowedTable> All => Tables;

    /// <summary>Exact, case-sensitive match on the canonical file name. A path or a near miss does not match.</summary>
    public static bool TryGet(string? fileName, out AllowedTable table)
    {
        foreach (var candidate in Tables)
        {
            if (string.Equals(candidate.FileName, fileName, StringComparison.Ordinal))
            {
                table = candidate;
                return true;
            }
        }

        table = null!;
        return false;
    }
}
