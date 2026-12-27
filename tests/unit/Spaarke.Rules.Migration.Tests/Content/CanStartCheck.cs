using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Migration.Taxonomy;

namespace Spaarke.Rules.Migration.Tests.Content;

/// <summary>
/// Task 203b: can a rule start on the rights it is written for? A right records one Action when it is created, named by its filing type
/// (<c>sprk_ipfilingtype_ref.sprk_creatingactioncode</c>): its entry for a right in the national or regional phase, its filing for any
/// other. A rule whose filing types record another Action than its trigger is read by nobody and plans nothing, without a message.
/// </summary>
internal static class CanStartCheck
{
    /// <summary>What the check reads of a filing type.</summary>
    /// <param name="Action">The Action that creating a right of this type records; <c>NONE</c> when it records none.</param>
    /// <param name="ParentRequired">True when the right has a parent, false when it has none, null when it may have one.</param>
    /// <param name="ParentCodes">The filing types its parent may have.</param>
    /// <param name="ParentAtSameOffice">True when the parent is a right at the same office.</param>
    /// <param name="IsValidAt">Whether an office has such rights.</param>
    internal sealed record FilingType(string Action, bool? ParentRequired, IReadOnlyList<string> ParentCodes, bool ParentAtSameOffice, Func<string, bool> IsValidAt);

    private const string AnotherOffice = "(another office)";
    private const long NationalOffice = 100000000;
    private const string PctFlag = "sprk_treatypct";

    /// <summary>
    /// The filing types of the IP module's reference table. An office has a type when the type lists it, or when it is a national office
    /// and in the type's treaty group (<c>IpFilingType.IsValidAt</c>). The office table has a few offices only. Whether any other is in
    /// the PCT comes from WIPO's list (<see cref="PctOffices"/>); for the other treaties it counts as a national office and a member, so that
    /// the check never accuses a rule for a gap in that table.
    /// </summary>
    public static IReadOnlyDictionary<string, FilingType> FilingTypes()
    {
        var offices = Rows("sprk_countryregion_ref").ToDictionary(r => r.GetProperty("sprk_st3code").GetString()!, StringComparer.Ordinal);
        bool Member(string office, string? flag) => !offices.TryGetValue(office, out var row)
            ? flag != PctFlag || PctOffices.HasPhase(office)
            : (row.GetProperty("sprk_officekind").GetInt64() == NationalOffice && (flag is null || row.GetProperty(flag).GetBoolean()));

        return Rows("sprk_ipfilingtype_ref").ToDictionary(
            r => r.GetProperty("sprk_code").GetString()!,
            r =>
            {
                var listed = List(r, "sprk_officecodes");
                var treaty = r.GetProperty("sprk_treatygroup").GetInt64() switch
                {
                    659490000 => PctFlag,
                    659490001 => "sprk_treatyepc",
                    659490002 => "sprk_treatymadrid",
                    659490003 => "sprk_treatyhague",
                    659490004 => "sprk_treatyeu",
                    _ => null,
                };
                return new FilingType(
                    r.GetProperty("sprk_creatingactioncode").GetString()!,
                    r.GetProperty("sprk_parentrule").GetInt64() switch { 659490000 => false, 659490002 => true, _ => null },
                    List(r, "sprk_allowedparentcodes"),
                    r.GetProperty("sprk_parentsameoffice").GetBoolean(),
                    office => listed.Contains(office, StringComparer.Ordinal) || ((treaty is not null || listed.Length == 0) && Member(office, treaty)));
            },
            StringComparer.Ordinal);
    }

    /// <summary>The offices of the IP module's table, with whether they are in the PCT.</summary>
    public static IReadOnlyDictionary<string, bool> PctFlags() =>
        Rows("sprk_countryregion_ref").ToDictionary(r => r.GetProperty("sprk_st3code").GetString()!, r => r.GetProperty(PctFlag).GetBoolean(), StringComparer.Ordinal);

    private static JsonElement[] Rows(string table)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Spaarke.sln")))
        {
            directory = directory.Parent;
        }

        return JsonDocument.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "scripts", "seed-data", "reference", table + ".json")))
            .RootElement.GetProperty("rows").EnumerateArray().ToArray();
    }

    private static string[] List(JsonElement row, string column) =>
        (row.GetProperty(column).GetString() ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// The rules (source to document) that match no filing type, or that start on the Action of a right's creation and admit a filing type
    /// that records another one; each finding names the rule and the filing types. Empty when all is well.
    /// </summary>
    public static IReadOnlyList<string> Findings(IEnumerable<KeyValuePair<string, JsonObject>> rules, IReadOnlyDictionary<string, FilingType> types)
    {
        var creating = types.Values.Select(t => t.Action).ToHashSet(StringComparer.Ordinal);
        var findings = new List<string>();
        foreach (var (source, rule) in rules)
        {
            var admitted = Admitted(rule, types);
            if (admitted.Count == 0)
            {
                findings.Add(source + ": cannot start on any right: no filing type passes its filing-type and parent tests.");
                continue;
            }

            var triggers = Triggers(rule);
            if (triggers.Count == 0 || !triggers.All(creating.Contains))
            {
                continue; // It also starts on an Action after the creation, which any right can have.
            }

            var missed = admitted.Where(c => !triggers.Contains(types[c].Action)).Select(c => c + " (records " + types[c].Action + ")").ToArray();
            if (missed.Length > 0)
            {
                findings.Add(source + ": starts on " + string.Join(", ", triggers) + (missed.Length == admitted.Count ? " and cannot start on any right: " : " and never starts on: ") + string.Join(", ", missed) + ".");
            }
        }

        return findings;
    }

    /// <summary>
    /// The offices of a rule where no right can start it, although one at another of its offices can: the rule names the office and plans
    /// nothing there. A rule that starts nowhere is in <see cref="Findings"/>.
    /// </summary>
    public static IReadOnlyList<string> OfficesWithoutAStart(JsonObject rule, IReadOnlyDictionary<string, FilingType> types)
    {
        var offices = Strings(rule["scope"]?["offices"]);
        if (offices.Count == 0 || offices.Contains("ANY"))
        {
            return [];
        }

        var without = offices.Where(o => Admitted(rule, types, new SortedSet<string>(StringComparer.Ordinal) { o }).Count == 0).ToArray();
        return without.Length == offices.Count ? [] : without;
    }

    /// <summary>True when the rule names the office and a right there has a filing type it takes.</summary>
    public static bool TakesARightAt(JsonObject rule, IReadOnlyDictionary<string, FilingType> types, string office) =>
        Strings(rule["scope"]?["offices"]).Contains(office) && Admitted(rule, types, new SortedSet<string>(StringComparer.Ordinal) { office }).Count > 0;

    /// <summary>The codes of the rule's trigger; empty for a trigger of another form.</summary>
    public static IReadOnlySet<string> Triggers(JsonObject rule) => rule["match"]?["trigger"] switch
    {
        JsonArray several => Strings(several),
        JsonValue one when one.TryGetValue<string>(out var single) => new SortedSet<string>(StringComparer.Ordinal) { single },
        _ => new SortedSet<string>(StringComparer.Ordinal),
    };

    /// <summary>The filing types a right this rule matches can have, by its scope and its tests on the filing type and the parent's office.</summary>
    public static IReadOnlyList<string> Admitted(JsonObject rule, IReadOnlyDictionary<string, FilingType> types) =>
        Admitted(rule, types, Strings(rule["scope"]?["offices"]));

    private static IReadOnlyList<string> Admitted(JsonObject rule, IReadOnlyDictionary<string, FilingType> types, SortedSet<string> offices)
    {
        var ipTypes = Strings(rule["scope"]?["ipTypes"]);
        var anyOffice = offices.Count == 0 || offices.Contains("ANY");
        var tests = (rule["match"]?["tests"] as JsonArray ?? []).Select(t => t!.AsObject()).ToArray();
        return FilingTypeTaxonomy.Codes
            .Where(p => ipTypes.Count == 0 || ipTypes.Contains(IpTypeOf(p.Key)))
            .Where(p => anyOffice || offices.Any(types[p.Key].IsValidAt))
            .Where(p => Passes(tests, ConditionTranslator.FilingTypeCode, p.Key)
                && Passes(tests, ConditionTranslator.RouteCode, p.Value.Route)
                && Passes(tests, ConditionTranslator.FilingKindCode, p.Value.Kind))
            .Where(p => ParentOffices(types[p.Key], anyOffice ? null : offices, tests).Any(o => Passes(tests, ConditionTranslator.ParentOffice, o)))
            .Select(p => p.Key)
            .ToArray();
    }

    /// <summary>The offices the parent of such a right can be at; null for no parent.</summary>
    private static IEnumerable<string?> ParentOffices(FilingType type, IReadOnlySet<string>? offices, IEnumerable<JsonObject> tests)
    {
        // An office any parent can be at: the ones the tests name, and one they do not.
        var named = tests.Where(t => t["attr"]!.GetValue<string>() == ConditionTranslator.ParentOffice).SelectMany(t => Strings(t["values"])).Append(AnotherOffice).ToArray();
        IEnumerable<string?> parents = type.ParentRequired == false ? [] : type.ParentCodes.Count == 0 ? named : type.ParentCodes
            .SelectMany(c => type.ParentAtSameOffice ? offices ?? named.ToHashSet(StringComparer.Ordinal) : FilingTypeTaxonomy.Codes[c].Offices is { Count: > 0 } own ? own : (IEnumerable<string>)named);
        return parents.Distinct(StringComparer.Ordinal).Concat(type.ParentRequired == true ? [] : [null]);
    }

    private static bool Passes(IEnumerable<JsonObject> tests, string attr, string? value) => tests.Where(t => t["attr"]!.GetValue<string>() == attr).All(t => t["test"]!.GetValue<string>() switch
    {
        "in" => value is null ? MatchesNull(t) : Strings(t["values"]).Contains(value),
        "notIn" => value is null ? MatchesNull(t) : !Strings(t["values"]).Contains(value),
        "isNull" => t["value"]!.GetValue<bool>() == value is null,
        _ => true,
    });

    private static bool MatchesNull(JsonObject test) => test["matchesNull"]?.GetValue<bool>() ?? false;

    private static string IpTypeOf(string code) => (code.Split('-') is [_, var segment, ..] ? segment : code) switch
    {
        "PAT" => "PATENT",
        "UM" => "UTILITY_MODEL",
        "DES" => "DESIGN",
        "TM" => "TRADEMARK",
        var other => other,
    };

    private static SortedSet<string> Strings(JsonNode? array) => new((array as JsonArray ?? []).Select(v => v!.GetValue<string>()), StringComparer.Ordinal);
}
