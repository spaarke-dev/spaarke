using System.Text.Json.Nodes;
using Spaarke.Rules.Migration.Taxonomy;

namespace Spaarke.Rules.Migration.Tests.Content;

/// <summary>
/// Task 203b: a rule that matches a right in the national or regional phase of a PCT application and reads its filing, entry or
/// priority date is on the classified list (<c>content/docketing/migration/phase-date-classes.json</c>) and reads the date of its class.
/// A second date is allowed only as a bound that the list names: no later than it and its period (<c>notAfter</c>, <c>notAfterPeriod</c>;
/// several periods when the members differ), or no earlier (<c>notBefore</c>). The priority date always comes first, with the filing date
/// for a right without one: the other way round every date would count from the filing date, which is later.
/// The Action a rule starts on says when it is read, not what it counts from; <see cref="CanStartCheck"/> looks at the start.
/// Class <c>none</c> is for a rule with a doubt that matches no such right or reads none of the three dates: the release gate reads the
/// doubts of this list only.
/// </summary>
internal static class PhaseDateCheck
{
    private const string DoubtOnly = "none";

    private static readonly Dictionary<string, string> FactByClass = new(StringComparer.Ordinal)
    {
        ["filing"] = FactTaxonomy.Filing,
        ["entry"] = FactTaxonomy.NationalPhaseEntry,
        ["priority"] = FactTaxonomy.EarliestPriority,
    };

    private static readonly Dictionary<string, string> MilestoneFacts = FactTaxonomy.Milestones.Values.ToDictionary(m => m.Code, m => m.Fact, StringComparer.Ordinal);

    /// <summary>The findings over <paramref name="rules"/> (source to rule document) and the list; empty when all is well.</summary>
    public static IReadOnlyList<string> Findings(IEnumerable<KeyValuePair<string, JsonObject>> rules, JsonObject list)
    {
        var findings = new List<string>();
        var classes = new Dictionary<string, string>(StringComparer.Ordinal);
        var bounds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in list["rules"]!.AsArray().Select(e => e!.AsObject()))
        {
            var key = Text(entry, "ruleKey");
            var name = Text(entry, "class");
            if (!classes.TryAdd(key, name))
            {
                findings.Add(key + ": listed twice.");
            }

            if (name == DoubtOnly && Text(entry, "doubt").Length == 0)
            {
                findings.Add(key + ": class 'none' is for a doubt, and it has none.");
            }

            if (name != DoubtOnly && !FactByClass.ContainsKey(name))
            {
                findings.Add(key + ": unknown class '" + name + "'.");
            }

            bounds[key] = string.Join(", ", new[] { "notAfter", "notBefore" }.Where(entry.ContainsKey).SelectMany(b => Text(entry, b + "Period").Split(", ")
                .Select(p => Bound(b, FactByClass.GetValueOrDefault(Text(entry, b), "(unknown class)"), p))).Order(StringComparer.Ordinal));

            if (Text(entry, "reason").Length == 0 || Text(entry, "source").Length == 0 || (entry.ContainsKey("doubt") && Text(entry, "doubt").Length == 0))
            {
                findings.Add(key + ": a reason, a source and, when there is one, a doubt in words are required.");
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var committed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (source, rule) in rules)
        {
            committed.Add(Text(rule, "ruleKey"));
            if (!MatchesPhaseRight(rule))
            {
                continue;
            }

            var (counts, read, bound) = Dates(rule);
            if (read.Count == 0)
            {
                continue;
            }

            var key = Text(rule, "ruleKey");
            seen.Add(key);
            if (!classes.TryGetValue(key, out var name))
            {
                findings.Add(source + ": matches a PCT phase right and reads " + string.Join(", ", read) + ", but is not on the list: classify it.");
                continue;
            }

            if (!FactByClass.TryGetValue(name, out var fact))
            {
                if (name == DoubtOnly)
                {
                    findings.Add(source + ": class 'none', but it matches a PCT phase right and reads " + string.Join(", ", read) + ": give it the class of its date.");
                }

                continue;
            }

            // The class's own date is read, the entry never together with the filing or the priority date, and what the periods count
            // from is the class's date (the filing date may follow as the fallback of the priority date).
            var right = read.Contains(fact)
                && read.Contains(FactTaxonomy.NationalPhaseEntry) == (name == "entry")
                && !(name == "entry" && read.Count > 1)
                && counts.All(c => c == fact || (name == "priority" && c == FactTaxonomy.Filing && counts.Contains(fact)))
                && (name != "priority" || counts.Contains(fact));
            if (!right)
            {
                findings.Add(source + ": class '" + name + "' (" + fact + "), but it reads " + string.Join(", ", read) + " and counts from " + (counts.Count == 0 ? "the Action date" : string.Join(", ", counts)) + ".");
            }

            findings.AddRange(PriorityFaults(rule, name).Select(f => source + ": " + f));
            if (bounds[key] != bound)
            {
                findings.Add(source + ": its bound is '" + bound + "', the list says '" + bounds[key] + "'.");
            }
        }

        findings.AddRange(classes.Where(c => c.Value == DoubtOnly && !committed.Contains(c.Key)).Select(c => c.Key + ": on the list, but there is no such rule."));
        findings.AddRange(classes.Where(c => c.Value != DoubtOnly).Select(c => c.Key).Where(k => !seen.Contains(k)).Select(k => k + ": on the list, but no such rule matches a PCT phase right and reads one of the dates."));
        return findings;
    }

    private static string Bound(string kind, string fact, string period) => (kind + " " + fact + " " + period).TrimEnd();

    /// <summary>
    /// The steps that read the priority date in another way than "priority, else filing", and in a rule of class priority each anchor on
    /// another asset date.
    /// </summary>
    private static IEnumerable<string> PriorityFaults(JsonObject rule, string name)
    {
        foreach (var step in Objects(rule).Where(o => o.ContainsKey("kind") && o.ContainsKey("fact")))
        {
            var anchor = Text(step, "op") == "anchor" || ReferenceEquals(step.Parent, rule["cycle"]);
            var fact = Text(step, "fact");
            var orElse = Text(step, "orElse");
            var readsPriority = anchor && name == "priority" || fact == FactTaxonomy.EarliestPriority || orElse == FactTaxonomy.EarliestPriority;
            if (readsPriority && !ReferenceEquals(step, rule["governingDate"]) && (Text(step, "kind"), fact, orElse) != ("firstNonEmpty", FactTaxonomy.EarliestPriority, FactTaxonomy.Filing))
            {
                yield return "a step reads " + fact + (orElse.Length > 0 ? ", else " + orElse : string.Empty) + ", not the priority date, else the filing date.";
            }
        }
    }

    private static IEnumerable<JsonObject> Objects(JsonNode? node) => node switch
    {
        JsonObject item => item.SelectMany(p => Objects(p.Value)).Prepend(item),
        JsonArray items => items.SelectMany(Objects),
        _ => [],
    };

    /// <summary>True when the scope and the filing-type tests admit a right in the national or regional phase; no such test admits all types of the scope.</summary>
    public static bool MatchesPhaseRight(JsonObject rule)
    {
        var ipTypes = Strings(rule["scope"]?["ipTypes"]);
        var offices = Strings(rule["scope"]?["offices"]);
        var anyOffice = offices.Count == 0 || offices.Contains("ANY");
        var codes = FilingTypeTaxonomy.Codes.Keys.Where(PhaseDateTaxonomy.IsPhase)
            .Where(c => ipTypes.Count == 0 || ipTypes.Contains(c.Split('-')[1] == "UM" ? "UTILITY_MODEL" : "PATENT"))
            .Where(c => anyOffice || offices.Any(o => IsPhaseTypeAt(c, o)));
        var tests = (rule["match"]?["tests"] as JsonArray ?? []).Select(t => t!.AsObject()).ToArray();
        return codes.Any(c => tests.All(t => Admits(t, c)));
    }

    /// <summary>The offices with a phase type of their own do not use the generic one; WIPO has no phase.</summary>
    private static bool IsPhaseTypeAt(string code, string office) =>
        FilingTypeTaxonomy.Codes[code].Offices is { Count: > 0 } own ? own.Contains(office) : office is not ("US" or "EP" or "AP" or "EA" or "OA" or "WO");

    private static bool Admits(JsonObject test, string code)
    {
        var type = FilingTypeTaxonomy.Codes[code];
        var value = Text(test, "attr") switch
        {
            ConditionTranslator.FilingTypeCode => code,
            ConditionTranslator.RouteCode => type.Route,
            ConditionTranslator.FilingKindCode => type.Kind,
            _ => null,
        };
        return value is null || Text(test, "test") switch
        {
            "in" => Strings(test["values"]).Contains(value),
            "notIn" => !Strings(test["values"]).Contains(value),
            _ => true,
        };
    }

    /// <summary>
    /// The filing, entry and priority dates the rule counts periods from (anchors of its formulas, the base of its cycle), all it reads
    /// (those, its governing date, its tests), and its bounds. The date a milestone Action records is read when the rule reads the
    /// Action's own date, or no other.
    /// </summary>
    private static (IReadOnlySet<string> Counts, IReadOnlySet<string> Read, string Bound) Dates(JsonObject rule)
    {
        var bounds = new SortedSet<string>(StringComparer.Ordinal);
        rule = WithoutBounds(rule, bounds)!.AsObject();
        var counts = new SortedSet<string>(StringComparer.Ordinal);
        Collect(rule["members"], counts);
        Collect(rule["cycle"], counts);
        Collect(rule["outcomes"], counts);
        var read = new SortedSet<string>(StringComparer.Ordinal);
        Collect(rule, read);
        var actionDate = rule.ToJsonString().Contains("\"actionBaseDate\"", StringComparison.Ordinal);
        var recorded = CanStartCheck.Triggers(rule).Select(c => MilestoneFacts.GetValueOrDefault(c)).Where(f => f is not null && FactByClass.ContainsValue(f)).Select(f => f!).ToArray();
        if (actionDate)
        {
            counts.UnionWith(recorded);
        }

        if (actionDate || read.Count == 0)
        {
            read.UnionWith(recorded);
        }

        return (counts, read, string.Join(", ", bounds));
    }

    /// <summary>A copy without the steps that bound a date by one of the three dates; what they are goes to <paramref name="bounds"/>.</summary>
    private static JsonNode? WithoutBounds(JsonNode? node, SortedSet<string> bounds)
    {
        switch (node)
        {
            case JsonObject item:
                return new JsonObject(item.Select(p => KeyValuePair.Create(p.Key, WithoutBounds(p.Value, bounds))));
            case JsonArray items:
                var kept = new JsonArray();
                foreach (var item in items)
                {
                    if (item is JsonObject step && Text(step, "op") is ("earliestOf" or "cap" or "latestOf") && FactByClass.ContainsValue(Text(step, "fact")))
                    {
                        bounds.Add(Bound(Text(step, "op") == "latestOf" ? "notBefore" : "notAfter", Text(step, "fact"), Text(step, "period")));
                        continue;
                    }

                    kept.Add(WithoutBounds(item, bounds));
                }

                return kept;
            default:
                return node?.DeepClone();
        }
    }

    private static void Collect(JsonNode? node, SortedSet<string> facts)
    {
        switch (node)
        {
            case JsonObject item:
                foreach (var (name, value) in item)
                {
                    if (name is "fact" or "orElse" or "attr" && value is JsonValue text && text.TryGetValue<string>(out var fact) && FactByClass.ContainsValue(fact))
                    {
                        facts.Add(fact);
                    }
                    else
                    {
                        Collect(value, facts);
                    }
                }

                break;
            case JsonArray items:
                foreach (var item in items)
                {
                    Collect(item, facts);
                }

                break;
        }
    }

    private static string Text(JsonObject item, string name) => item[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : string.Empty;

    private static HashSet<string> Strings(JsonNode? array) => (array as JsonArray ?? []).Select(v => v!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
}
