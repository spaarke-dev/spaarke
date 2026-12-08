using System.Text.Json;
using System.Text.Json.Nodes;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Cli.Golden;

/// <summary>
/// The golden fact suite (spec FR-03): every fact fixture of <c>golden/facts</c> (IP fact contract 1.2.0) is read into a fact
/// snapshot and evaluated under every rule trigger of the release, on the release's own calendars and parameters. The fixtures carry
/// facts only, no expected rule results (their README: Helios output is never an expected result), so the contract checked here is
/// the engine's: the fixture reads, evaluation does not throw, the plan is valid, and evaluating twice gives the same bytes
/// (NFR-01). Expected plans belong to per-rule golden cases (<c>golden/{JUR}/{AREA}/</c>), which the content tasks define; this
/// suite does not run them. A release with no rules runs no evaluation and says so.
/// </summary>
internal static class FactGoldenSuite
{
    public const string Name = "golden-facts";

    /// <summary>The fixture folder under the content folder.</summary>
    public static readonly string[] FolderSegments = ["golden", "facts"];

    // The snapshot metadata of a fixture: not facts (README "Engine fact names").
    private static readonly HashSet<string> Metadata = new(StringComparer.Ordinal) { "contractVersion", "asOf", "referenceRelease", "rightId" };

    public static GoldenSuiteResult Run(ContentTree tree)
    {
        var folder = Path.Combine([tree.Root, .. FolderSegments]);
        var failures = new List<CliFinding>();
        if (!Directory.Exists(folder))
        {
            failures.Add(Failure("golden/facts", "The golden fact fixture folder golden/facts is missing."));
            return new GoldenSuiteResult(Name, ["Fact golden: fixtures missing."], failures);
        }

        var rules = tree.Rules.Where(r => r.Document is not null).Select(r => CompiledRule.Compile(r.Document!)).ToList();
        var triggers = rules
            .Select(r => r.Document.Match.Trigger)
            .OfType<ActionTypeTrigger>()
            .Select(t => t.Code)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        var fixtures = Directory.GetFiles(folder, "*.json").Order(StringComparer.Ordinal).ToList();

        if (fixtures.Count == 0)
        {
            failures.Add(Failure("golden/facts", "The folder golden/facts has no fixture (*.json): a suite that read nothing proves nothing."));
        }

        var evaluations = 0;
        foreach (var file in fixtures)
        {
            var source = ContentTree.Relative(tree.Root, file);
            FactFixture fixture;
            try
            {
                fixture = Read(File.ReadAllText(file));
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or FormatException or InvalidOperationException or ArgumentException)
            {
                failures.Add(Failure(source, "the fixture does not read: " + ex.Message));
                continue;
            }

            foreach (var trigger in triggers)
            {
                evaluations++;
                var problem = Evaluate(tree, rules, fixture, trigger);
                if (problem is not null)
                {
                    failures.Add(Failure(source, "trigger " + trigger + ": " + problem));
                }
            }
        }

        var summary = new List<string>
        {
            $"Fact golden: {fixtures.Count} fixtures, {rules.Count} rules with {triggers.Count} trigger(s); {evaluations} evaluations, {failures.Count} failed.",
        };
        if (rules.Count == 0)
        {
            summary.Add("  no rules under rules/: the fixtures were read, nothing was evaluated.");
        }

        return new GoldenSuiteResult(Name, summary, failures);
    }

    private static CliFinding Failure(string source, string message) =>
        new(ContentSeverity.Error, "GOLDEN-FACTS", source, string.Empty, message);

    /// <summary>Null when the evaluation passes; else why not.</summary>
    private static string? Evaluate(ContentTree tree, IReadOnlyList<CompiledRule> rules, FactFixture fixture, string trigger)
    {
        var context = new EvaluationContext
        {
            Action = new EvaluationAction { ActionId = "golden-action", TypeCode = trigger, BaseDate = fixture.AsOfDate },
            Facts = fixture.Facts,
            Rules = rules,
            Calendars = tree.Calendars,
            Parameters = tree.Parameters,

            // The release catalog: without it Evaluate skips the milestone overlay (wave 3b R3b-6), unlike a host evaluation.
            Catalog = tree.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "cli-golden" },
            AsOf = fixture.AsOfDate,
            CalendarKnownAt = fixture.AsOf,
            OpenBlocks = [],
        };

        return Judge(() => Evaluator.Evaluate(context));
    }

    /// <summary>
    /// Null when <paramref name="evaluate"/> passes the engine's contract (no throw, a valid plan, the same bytes when run twice,
    /// NFR-01); else why not.
    /// </summary>
    internal static string? Judge(Func<OutcomePlan> evaluate)
    {
        try
        {
            var plan = evaluate();
            plan.Validate();
            return PlanJson.Canonical(plan).AsSpan().SequenceEqual(PlanJson.Canonical(evaluate()))
                ? null
                : "two evaluations of the same inputs gave different plans";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return "the evaluation threw " + ex.GetType().Name + ": " + ex.Message;
        }
    }

    /// <summary>One fixture: its facts as of <see cref="AsOf"/>.</summary>
    private sealed record FactFixture(FactSnapshot Facts, Instant AsOf)
    {
        public LocalDate AsOfDate => AsOf.InUtc().Date;
    }

    /// <summary>
    /// A fixture as a snapshot: engine fact name = <c>asset.</c> + the contract path (fixture README); keys that start with <c>_</c>
    /// and the snapshot metadata are dropped. A string that is an ISO date is a date; a list of strings is a code list; only
    /// <c>links</c> is read from a list of objects, as the snapshot's links. <c>asOf</c> is the evaluation instant, so a run never
    /// reads a clock.
    /// </summary>
    private static FactFixture Read(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("the fixture is not a JSON object");
        var asOfText = root["asOf"]?.GetValue<string>() ?? throw new InvalidDataException("the fixture has no asOf");
        var asOf = InstantPattern.General.Parse(asOfText).GetValueOrThrow();

        var facts = new List<KeyValuePair<string, FactValue>>();
        foreach (var (key, value) in root)
        {
            if (!key.StartsWith('_') && !Metadata.Contains(key))
            {
                Flatten("asset." + key, value, facts);
            }
        }

        var links = (root["links"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(link => new LinkFact(
                link["linkTypeCode"]?.GetValue<string>() ?? throw new InvalidDataException("a link has no linkTypeCode"),
                link["date"] is JsonValue date ? LocalDatePattern.Iso.Parse(date.GetValue<string>()).GetValueOrThrow() : null));
        return new FactFixture(FactSnapshot.Create(facts, links), asOf);
    }

    private static void Flatten(string name, JsonNode? node, List<KeyValuePair<string, FactValue>> facts)
    {
        switch (node)
        {
            case null:
                facts.Add(new(name, FactValue.Null));
                break;

            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    Flatten(name + "." + key, value, facts);
                }

                break;

            case JsonArray array:
                if (array.All(item => item is JsonValue v && v.GetValueKind() == JsonValueKind.String))
                {
                    facts.Add(new(name, FactValue.OfCodes(array.Select(item => item!.GetValue<string>()))));
                }

                break;

            case JsonValue value:
                facts.Add(new(name, value.GetValueKind() switch
                {
                    JsonValueKind.String when LocalDatePattern.Iso.Parse(value.GetValue<string>()) is { Success: true } date => FactValue.OfDate(date.Value),
                    JsonValueKind.String => FactValue.OfText(value.GetValue<string>()),
                    JsonValueKind.Number => FactValue.OfInteger(value.GetValue<long>()),
                    JsonValueKind.True => FactValue.OfBoolean(true),
                    JsonValueKind.False => FactValue.OfBoolean(false),
                    _ => FactValue.Null,
                }));
                break;
        }
    }
}
