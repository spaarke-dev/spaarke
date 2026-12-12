using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Migration.Vocabulary;

namespace Spaarke.Rules.Migration.Assemble;

/// <summary>Reads the parts of a normalised legacy rule the assemblers check: fields, offsets, labels, scope.</summary>
public static class LegacyRead
{
    public const string ActionDate = "Action.Action Date";
    public const string TaskBaseDate = "Task/Action.Base Date";
    public const string TaskDueDate = "Task/Action.Due Date";
    public const string TaskCompletionDate = "Task/Action.Completion Date";
    public const string EqualTo = "EqualTo";
    public const string NotEqualTo = "NotEqualTo";
    public const string LessThan = "LessThan";

    /// <summary>Status values, as comparison keys.</summary>
    public const string StatusMissed = "missed";
    public const string StatusCompleted = "completed";
    public const string StatusHistorical = "historical";
    public const string StatusExtensionFiled = "extension filed";

    /// <summary>The ipType enum of schema v1, in schema order.</summary>
    public static IReadOnlyList<string> IpTypeOrder { get; } = ["PATENT", "UTILITY_MODEL", "DESIGN", "TRADEMARK", "SPC"];

    /// <summary>The active rule with this id, or a stop: the plan names a rule the data does not have.</summary>
    public static NormalisedRule RuleOf(IReadOnlyDictionary<long, NormalisedRule> rules, long id)
    {
        if (!rules.TryGetValue(id, out var rule))
        {
            throw new AssemblyException($"Rule {id} is not in the legacy data.");
        }

        return rule.Rule.Active ? rule : throw new AssemblyException($"Rule {id} is inactive.");
    }

    /// <summary>Stops unless every jurisdiction of the rule is the given office.</summary>
    public static void CheckOffice(NormalisedRule rule, string office, LegacyLookups lookups)
    {
        var abbreviations = rule.Rule.JurisdictionIds
            .Select(id => lookups.Countries.TryGetValue(id, out var country) ? country.Abbreviation : "?")
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (abbreviations.Length != 1 || abbreviations[0] != office)
        {
            throw new AssemblyException($"Rule {rule.Id} is not scoped to the office {office} alone.");
        }
    }

    /// <summary>The comparison key of the one Task label the rule creates.</summary>
    public static string CreatedLabelKey(NormalisedRule rule)
    {
        var keys = rule.NewTasks.Select(o => Text.Key(o.Label)).Distinct(StringComparer.Ordinal).ToArray();
        return keys.Length == 1 ? keys[0] : throw new AssemblyException($"Rule {rule.Id} creates {keys.Length} Task labels; exactly one was expected.");
    }

    /// <summary>The comparison keys of the values a rule tests on one field with one operator.</summary>
    public static IReadOnlyList<string> Tested(NormalisedRule rule, string field, string op) =>
        rule.Conditions.Where(c => c.Field == field && c.Operator == op).Select(c => Text.Key(c.Value)).ToArray();

    public static bool TestsSubject(NormalisedRule rule, string labelKey) =>
        Tested(rule, VocabularyExtractor.TaskSubject, EqualTo).Contains(labelKey, StringComparer.Ordinal);

    /// <summary>(label key, status key) of every status write of the rule.</summary>
    public static IReadOnlyList<(string Label, string Status)> StatusWrites(NormalisedRule rule, LegacyLookups lookups) =>
        rule.Updates
            .Where(o => lookups.FieldName(o.FieldId) == VocabularyExtractor.TaskStatus)
            .Select(o => (Text.Key(o.Label), Text.Key(o.Value)))
            .ToArray();

    /// <summary>True when the rule writes today's date as a completion date (legacy miss rules).</summary>
    public static bool WritesCompletionToday(NormalisedRule rule, LegacyLookups lookups) =>
        rule.Updates.Any(o => lookups.FieldName(o.FieldId) == TaskCompletionDate && o.ValueTypeId == RuleNormaliser.ValueTypeToday);

    /// <summary>The ipType of a legacy matter type name, or null when contract 1.2.0 has none (Domain Names, Special Proceeding).</summary>
    public static string? IpTypeOf(string matterType) => Text.Key(matterType) switch
    {
        "patent" => "PATENT",
        "utility model" => "UTILITY_MODEL",
        "design" => "DESIGN",
        "trademark" => "TRADEMARK",
        "spc" => "SPC",
        _ => null,
    };

    /// <summary>The ipTypes of the rule's matter types, in schema order.</summary>
    public static IReadOnlyList<string> IpTypes(NormalisedRule rule, LegacyLookups lookups)
    {
        var types = rule.Rule.MatterTypeIds
            .Select(id => lookups.MatterTypes.TryGetValue(id, out var name) ? IpTypeOf(name) : null)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        return IpTypeOrder.Where(types.Contains).ToArray();
    }

    /// <summary>
    /// The ipTypes every rule shares, plus a finding (MS-08) naming the rules whose own set is wider.
    /// Stops when the rules share none.
    /// </summary>
    public static IReadOnlyList<string> SharedIpTypes(IReadOnlyList<NormalisedRule> rules, LegacyLookups lookups, List<GapFinding> findings, string what)
    {
        var sets = rules.Select(r => (r.Id, Types: IpTypes(r, lookups))).ToArray();
        var shared = IpTypeOrder.Where(t => sets.All(s => s.Types.Contains(t, StringComparer.Ordinal))).ToArray();
        if (shared.Length == 0)
        {
            throw new AssemblyException($"Rules {string.Join(", ", rules.Select(r => r.Id))} share no IP type.");
        }

        var wider = sets.Where(s => s.Types.Count != shared.Length).Select(s => s.Id).ToArray();
        if (wider.Length > 0)
        {
            findings.Add(new GapFinding(SpikeGaps.MergedScopeMismatch, wider, what));
        }

        return shared;
    }

    /// <summary>The proposed Action type code for a legacy Action name.</summary>
    public static string ActionCodeOf(string? actionName) =>
        SpikeSpecs.ActionCodes.TryGetValue(Text.Key(actionName), out var code)
            ? code
            : VocabularyExtractor.CandidateCode("ACTION.", Text.Key(actionName));
}
