using System.Text.Json;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Cli.Golden;

/// <summary>
/// The golden fact suite (spec FR-03): every fact fixture of <c>golden/facts</c> (IP fact contract 1.x) is read into a fact
/// snapshot and evaluated under every rule trigger of the release, on the release's own calendars and parameters. The fixtures carry
/// facts only, no expected rule results (their README: Helios output is never an expected result), so the contract checked here is
/// the engine's: the fixture reads, evaluation does not throw, the plan is valid, and evaluating twice gives the same bytes
/// (NFR-01). Expected plans belong to per-rule golden cases (<c>golden/{JUR}/{AREA}/</c>, <see cref="RuleGoldenSuite"/>); this
/// suite does not run them. A fixture is read by the engine's one document reader (<see cref="IpFactDocument"/>, as the BFF reads it:
/// review wave 4a, R4a-4). A run that evaluates nothing (no rule with an Action-type trigger) says so, and reports the rules it
/// evaluated (<see cref="GoldenSuiteResult.RulesEvaluated"/>) so the command can fail a run in which no suite evaluated a rule (R4a-5).
/// </summary>
internal static class FactGoldenSuite
{
    public const string Name = "golden-facts";

    /// <summary>The fixture folder under the content folder.</summary>
    public static readonly string[] FolderSegments = ["golden", "facts"];

    /// <param name="tree">The loaded content tree.</param>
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
            .SelectMany(t => t.Codes)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        var fixtures = Directory.GetFiles(folder, "*.json").Order(StringComparer.Ordinal).ToList();

        if (fixtures.Count == 0)
        {
            failures.Add(Failure("golden/facts", "The folder golden/facts has no fixture (*.json): a suite that read nothing proves nothing."));
        }

        var lookup = ActionRuleLookup.Build(rules);
        var evaluations = 0;
        foreach (var file in fixtures)
        {
            var source = ContentTree.Relative(tree.Root, file);
            FactFixture fixture;
            try
            {
                fixture = Read(File.ReadAllText(file));
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException)
            {
                failures.Add(Failure(source, "the fixture does not read: " + ex.Message));
                continue;
            }

            foreach (var trigger in triggers)
            {
                evaluations++;
                var problem = Evaluate(tree, rules, lookup, fixture, trigger);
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
        if (evaluations == 0 && fixtures.Count > 0)
        {
            summary.Add(rules.Count == 0
                ? "  no rules under rules/: the fixtures were read, nothing was evaluated."
                : "  no rule has an Action-type trigger: the fixtures were read, nothing was evaluated.");
        }

        // Every rule is in every evaluation's context, so a run that evaluated anything evaluated each rule of the release.
        var evaluated = evaluations == 0
            ? new HashSet<string>(StringComparer.Ordinal)
            : rules.Select(r => r.Document.RuleKey).ToHashSet(StringComparer.Ordinal);
        return new GoldenSuiteResult(Name, summary, failures) { RulesEvaluated = evaluated };
    }

    private static CliFinding Failure(string source, string message) =>
        new(ContentSeverity.Error, "GOLDEN-FACTS", source, string.Empty, message);

    /// <summary>Null when the evaluation passes; else why not.</summary>
    private static string? Evaluate(ContentTree tree, IReadOnlyList<CompiledRule> rules, ActionRuleLookup lookup, FactFixture fixture, string trigger)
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

        return Judge(() => Evaluator.Evaluate(context), plan => RuleSelectionCheck.Problem(plan, context, lookup));
    }

    /// <summary>
    /// Null when <paramref name="evaluate"/> passes the engine's contract (no throw, a valid plan, the same bytes when run twice,
    /// NFR-01) and <paramref name="check"/>; else why not.
    /// </summary>
    internal static string? Judge(Func<OutcomePlan> evaluate, Func<OutcomePlan, string?>? check = null)
    {
        try
        {
            var plan = evaluate();
            plan.Validate();
            return PlanJson.Canonical(plan).AsSpan().SequenceEqual(PlanJson.Canonical(evaluate()))
                ? check?.Invoke(plan)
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
    /// A fixture as a snapshot, read by the engine's one document reader (<see cref="IpFactDocument"/>). Its <c>asOf</c> is the
    /// evaluation instant, so a run never reads a clock; a fixture without one does not read.
    /// </summary>
    private static FactFixture Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        var read = IpFactDocument.Read(document.RootElement);
        var asOf = read.AsOf ?? throw new InvalidDataException("the fixture has no asOf (an ISO instant)");
        return new FactFixture(read.Facts, asOf);
    }
}
