using System.Text.Json;
using System.Text.Json.Nodes;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Tests.Evaluation.Fixtures;

/// <summary>
/// Inputs for the evaluator tests, read from the repository's content: the task 004 spike drafts, the golden date-edge calendars
/// (FIX-USPTO is loaded under the id <c>USPTO</c>, the calendar the drafts roll on), the task 011 golden fact fixtures, and the schema
/// examples. Rules are edited as JSON so each test changes one thing.
/// </summary>
internal static class EvaluationFixtures
{
    internal const string NonFinalAction = "US.PAT.OA.NONFINAL.MAILED";
    internal const string ResponseFiledAction = "US.PAT.OA.RESPONSE.FILED";

    internal static readonly LocalDate Mailed = new(2026, 11, 30);
    internal static readonly Instant KnownAt = Instant.FromUtc(2026, 12, 8, 0, 0);

    private static readonly Lazy<string> Root = new(FindRoot);

    internal static string RepoPath(params string[] parts) => Path.Combine([Root.Value, .. parts]);

    /// <summary>A spike draft rule as JSON (<c>US/US-PAT-OA-NONFINAL.json</c>).</summary>
    internal static JsonObject SpikeRule(string relative) =>
        JsonNode.Parse(File.ReadAllText(RepoPath("content", "docketing", "drafts", "spike", relative)))!.AsObject();

    /// <summary>A schema example rule as JSON.</summary>
    internal static JsonObject ExampleRule(string fileName) =>
        JsonNode.Parse(File.ReadAllText(RepoPath("content", "docketing", "schema", "examples", fileName)))!.AsObject();

    internal static JsonObject NonFinal() => SpikeRule("US/US-PAT-OA-NONFINAL.json");

    internal static CompiledRule Compile(JsonObject rule) => CompiledRule.Compile(RuleJson.Parse(rule.ToJsonString()));

    /// <summary>A copy of <paramref name="rule"/> under another key, with an edit applied.</summary>
    internal static JsonObject Variant(JsonObject rule, string ruleKey, Action<JsonObject>? edit = null)
    {
        var copy = rule.DeepClone().AsObject();
        copy["ruleKey"] = ruleKey;
        edit?.Invoke(copy);
        return copy;
    }

    /// <summary>The golden calendars: FIX-USPTO as <c>USPTO</c>, and the FIX-EPO union with its members under their own ids.</summary>
    internal static CalendarSet Calendars()
    {
        var folder = RepoPath("content", "docketing", "golden", "date-edge-cases", "calendars");
        var sources = new List<CatalogSource>();
        foreach (var file in new[] { "FIX-USPTO", "FIX-EPO", "FIX-EPO-MUNICH", "FIX-EPO-THEHAGUE", "FIX-EPO-BERLIN" })
        {
            var json = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, file + ".json")))!.AsObject();
            if (file == "FIX-USPTO")
            {
                json["calendarId"] = "USPTO";
            }

            sources.Add(new CatalogSource(json["calendarId"]!.GetValue<string>() + ".json", json.ToJsonString()));
        }

        var result = CalendarSet.Load(sources);
        return result.Value ?? throw new InvalidOperationException("Calendars did not load: " + string.Join("; ", result.Errors));
    }

    /// <summary>The facts of a US patent.</summary>
    internal static FactSnapshot UsPatent(params (string Name, FactValue Value)[] extra) => Facts(
        [("asset.office.st3Code", FactValue.OfText("US")), ("asset.ipType", FactValue.OfText("PATENT")), .. extra]);

    internal static FactSnapshot Facts(IEnumerable<(string Name, FactValue Value)> facts, IEnumerable<LinkFact>? links = null) =>
        FactSnapshot.Create(facts.Select(f => new KeyValuePair<string, FactValue>(f.Name, f.Value)), links);

    internal static EvaluationAction Action(string typeCode, LocalDate baseDate, string actionId = "action-0001", FactSnapshot? facts = null, ActionRegarding? regarding = null) => new()
    {
        ActionId = actionId,
        TypeCode = typeCode,
        BaseDate = baseDate,
        Facts = facts ?? FactSnapshot.Empty,
        Regarding = regarding,
    };

    internal static EvaluationContext Context(
        EvaluationAction action,
        FactSnapshot facts,
        IEnumerable<CompiledRule> rules,
        IReadOnlyList<OpenBlock>? openBlocks = null,
        IReadOnlyList<ParametersDocument>? parameters = null,
        CatalogSet? catalog = null,
        IReadOnlyList<LeftOutBlock>? leftOut = null) => new()
        {
            Catalog = catalog,
            Action = action,
            Facts = facts,
            Rules = rules.ToList(),
            Calendars = Calendars(),
            Parameters = parameters ?? [],
            Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = "test-release.1" },
            AsOf = new LocalDate(2026, 12, 8),
            CalendarKnownAt = KnownAt,
            OpenBlocks = openBlocks ?? [],
            LeftOut = leftOut ?? [],
        };

    /// <summary>The context of the non-final rejection mailed on 2026-11-30 for a US patent, with only that rule.</summary>
    internal static EvaluationContext NonFinalContext(params JsonObject[] extraRules) =>
        Context(Action(NonFinalAction, Mailed), UsPatent(), [Compile(NonFinal()), .. extraRules.Select(Compile)]);

    // ── golden fact fixtures (task 011) ───────────────────────────────────────────────────────────────────────────────

    internal static IReadOnlyList<string> GoldenFactFiles() =>
        Directory.EnumerateFiles(RepoPath("content", "docketing", "golden", "facts"), "*.json")
            .Select(path => Path.GetFileNameWithoutExtension(path)!)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// A golden fixture as a snapshot, read by the engine's one document reader (<see cref="IpFactDocument"/>, the reader the BFF resolver
    /// and the CLI use: review wave 4a, R4a-4).
    /// </summary>
    internal static FactSnapshot GoldenFacts(string name)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(RepoPath("content", "docketing", "golden", "facts", name + ".json")));
        return IpFactDocument.Read(document.RootElement).Facts;
    }

    internal static LocalDate Date(string iso) => LocalDatePattern.Iso.Parse(iso).GetValueOrThrow();

    internal static string Iso(LocalDate? date) => date is { } value ? LocalDatePattern.Iso.Format(value) : "null";

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "content", "docketing", "drafts", "spike")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (content/docketing/drafts/spike) was not found above " + AppContext.BaseDirectory);
    }
}
