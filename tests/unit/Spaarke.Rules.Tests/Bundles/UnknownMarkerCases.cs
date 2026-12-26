using System.Text.Json.Nodes;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Tests.Bundles;

/// <summary>
/// One edit per <see cref="RuleMarkerKind"/> that puts a construct this build does not evaluate into a DeadlineFamily rule (task 405ad,
/// rule 18a): an unknown domain, an unknown trigger shape, and each kind of reserved name. Linked into Sprk.Bff.Api.Tests, so the core's
/// reader and the rules store are tested with the same rules.
/// </summary>
internal static class UnknownMarkerCases
{
    internal static IReadOnlyList<(RuleMarkerKind Kind, string Pointer, Action<JsonObject> Edit)> All { get; } =
    [
        (RuleMarkerKind.UnknownDomain, "/domain", r => r["domain"] = "Todo"),
        (RuleMarkerKind.UnknownTrigger, "/match/trigger", r => r["match"]!["trigger"] = JsonNode.Parse("""{ "kind": "schedule" }""")),
        (RuleMarkerKind.ReservedOperator, "/members/0/formula/1", r => r["members"]![0]!["formula"]!.AsArray().Insert(1, JsonNode.Parse("""{ "op": "plusBusinessDays", "period": "P10D" }"""))),
        (RuleMarkerKind.ReservedAnchorKind, "/members/0/formula/0/kind", r => r["members"]![0]!["formula"]![0] = JsonNode.Parse("""{ "op": "anchor", "kind": "actionFactDate", "fact": "action.mailDate" }""")),
        (RuleMarkerKind.ReservedOutcomeType, "/outcomes/0", r => r["outcomes"] = new JsonArray(JsonNode.Parse("""{ "type": "CreateTodo", "gate": "Auto", "name": "x" }"""))),
    ];

    public static IEnumerable<object[]> Kinds() => All.Select(c => new object[] { c.Kind.ToString() });

    /// <summary>The release bundle <paramref name="bundle"/> with the marker of <paramref name="kind"/> in its first DeadlineFamily rule.</summary>
    internal static (JsonNode Bundle, string RuleKey, string Pointer) Put(ReadOnlyMemory<byte> bundle, string kind)
    {
        var (_, pointer, edit) = All.Single(c => c.Kind.ToString() == kind);
        var root = JsonNode.Parse(bundle.Span)!;
        var rule = root["artifacts"]!.AsArray().First(a => a!["kind"]!.GetValue<string>() == "rule" && a["content"]!["ruleType"]!.GetValue<string>() == "DeadlineFamily")!["content"]!.AsObject();
        edit(rule);
        return (root, rule["ruleKey"]!.GetValue<string>(), pointer);
    }
}
