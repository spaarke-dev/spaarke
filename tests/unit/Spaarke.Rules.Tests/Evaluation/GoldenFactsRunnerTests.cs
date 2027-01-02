using Spaarke.Rules.Calendars;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>
/// Every golden fact fixture of task 011 (<c>content/docketing/golden/facts/</c>) against every DeadlineFamily spike draft of task 004,
/// for every Action type those drafts are triggered by. The fixtures carry facts only, no expected rule results (their README), so the
/// expectation here is the contract: a valid plan, the same bytes twice, no throw, and each rule either planned whole, reported, or
/// out of scope by the right's office and IP type. The CycleSchedule drafts (US-TM-*) run in their own theory (task 109).
/// </summary>
public sealed class GoldenFactsRunnerTests
{
    private static readonly IReadOnlyList<CompiledRule> DeadlineDrafts = LoadDrafts(RuleType.DeadlineFamily);
    private static readonly IReadOnlyList<CompiledRule> CycleDrafts = LoadDrafts(RuleType.CycleSchedule);

    private static IEnumerable<(CompiledRule Rule, string Trigger)> PerTrigger(CompiledRule rule) =>
        ((ActionTypeTrigger)rule.Document.Match.Trigger).Codes.Select(trigger => (rule, trigger));

    private static IReadOnlyList<CompiledRule> LoadDrafts(RuleType ruleType)
    {
        var root = RepoPath("content", "docketing", "drafts", "spike");
        return new[] { "US", "EP-PCT" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.json"))
            .Order(StringComparer.Ordinal)
            .Select(path => RuleJson.Parse(File.ReadAllText(path)))
            .Where(rule => rule.RuleType == ruleType)
            .Select(rule => CompiledRule.Compile(rule))
            .ToList();
    }

    // The drafts roll on USPTO and EPO: the production calendars of task 204 (content/docketing/calendars/), as published, not the
    // golden test copies (task 108 hand-off from 107).
    private static readonly Lazy<CalendarSet> ProductionCalendars = new(() =>
    {
        var files = Directory.GetFiles(RepoPath("content", "docketing", "calendars"), "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        var result = CalendarSet.Load(files.Select(f => new CatalogSource(Path.GetFileName(f), File.ReadAllText(f))));
        return result.Value ?? throw new InvalidOperationException("The production calendars do not load: " + string.Join("; ", result.Errors));
    });

    private static EvaluationContext OnProductionCalendars(EvaluationContext ctx) => new()
    {
        Action = ctx.Action,
        Facts = ctx.Facts,
        Rules = ctx.Rules,
        Calendars = ProductionCalendars.Value,
        Parameters = ctx.Parameters,
        Settings = ctx.Settings,
        AsOf = ctx.AsOf,
        CalendarKnownAt = ctx.CalendarKnownAt,
        OpenBlocks = ctx.OpenBlocks,
    };

    public static TheoryData<string> Fixtures()
    {
        var data = new TheoryData<string>();
        foreach (var name in GoldenFactFiles())
        {
            data.Add(name);
        }

        return data;
    }

    [Fact(DisplayName = "Golden: the runner sees the thirteen fixtures and the eight DeadlineFamily drafts")]
    public void Runner_SeesTheCorpus()
    {
        Assert.Equal(13, GoldenFactFiles().Count);
        Assert.Equal(8, DeadlineDrafts.Count);
        Assert.Equal(["US-TM-MADRID-S71", "US-TM-RENEWAL-S8-S9"], CycleDrafts.Select(rule => rule.Document.RuleKey));
    }

    [Theory(DisplayName = "Golden: each fixture under each CycleSchedule draft trigger gives a valid, repeatable plan; in scope, a period or the missing facts")]
    [MemberData(nameof(Fixtures))]
    public void Fixture_UnderEveryCycleTrigger(string fixture)
    {
        var facts = GoldenFacts(fixture);
        facts.TryGet("asset.office.st3Code", out var office);
        facts.TryGet("asset.ipType", out var ipType);

        foreach (var (rule, trigger) in CycleDrafts.SelectMany(PerTrigger))
        {
            var ctx = OnProductionCalendars(Context(Action(trigger, Mailed), facts, CycleDrafts));

            var plan = Evaluator.Evaluate(ctx);
            plan.Validate();
            Assert.DoesNotContain(plan.CalendarVersions, version => version.StartsWith("FIX-", StringComparison.Ordinal));
            Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(Evaluator.Evaluate(ctx)));

            var inScope = rule.Document.Scope.Offices.Contains(office.Text ?? string.Empty, StringComparer.Ordinal)
                && ContentEnumNames.TryParse<ContentIpType>(ipType.Text, out var type) && rule.Document.Scope.IpTypes.Contains(type);
            var mine = plan.Intents.Where(i => i.Rule.RuleKey == rule.Document.RuleKey).ToList();
            var reported = plan.Diagnostics.Where(d => d.RuleKey == rule.Document.RuleKey).ToList();
            if (inScope && mine.Count > 0)
            {
                // A period: one RaiseRenewal first, then its Tasks, and nothing reported.
                Assert.IsType<RaiseRenewalIntent>(mine[0]);
                Assert.Single(mine.OfType<RaiseRenewalIntent>());
                Assert.Empty(reported);
            }
            else if (inScope)
            {
                // Nothing planned: the plan says why (R3b-10, task 405k): a match test the right does not meet, or the missing facts (fixtures
                // of contract 1.2.0 carry no renewal state).
                var reason = FailsAMatchTest(rule.Document, facts) ? PlanDiagnosticKind.RuleNotMatched : PlanDiagnosticKind.MissingFact;
                Assert.NotEmpty(reported);
                Assert.All(reported, d => Assert.Equal(reason, d.Kind));
            }
            else
            {
                Assert.Empty(mine);
                Assert.Equal(PlanDiagnosticKind.RuleNotMatched, Assert.Single(reported).Kind);
            }
        }
    }

    /// <summary>
    /// True when one of the rule's match tests is false for the facts. Only the test kinds the CycleSchedule drafts use are read here
    /// (an <c>in</c> test on a code); any other kind fails the runner rather than be guessed.
    /// </summary>
    private static bool FailsAMatchTest(RuleDocument rule, FactSnapshot facts)
    {
        foreach (var test in rule.Match.Tests)
        {
            if (test is not InTest inTest)
            {
                throw new InvalidOperationException(rule.RuleKey + ": the golden runner does not read the test '" + test.Test + "'; extend FailsAMatchTest.");
            }

            // An absent fact decides nothing: the matcher reports it as missing.
            if (facts.TryGet(test.Attr, out var value) && !(value.Text is { } text && inTest.Values.Any(v => v.Text == text)))
            {
                return true;
            }
        }

        return false;
    }

    [Theory(DisplayName = "Golden: each fixture under each draft trigger gives a valid, repeatable plan, and in-scope rules plan their trigger tiers")]
    [MemberData(nameof(Fixtures))]
    public void Fixture_UnderEveryTrigger(string fixture)
    {
        var facts = GoldenFacts(fixture);
        facts.TryGet("asset.office.st3Code", out var office);
        facts.TryGet("asset.ipType", out var ipType);

        foreach (var (rule, trigger) in DeadlineDrafts.SelectMany(PerTrigger))
        {
            // 2026-11-30: inside the production calendars' coverage (USPTO to 2037, EPO to 2028) for every tier of every draft.
            var ctx = OnProductionCalendars(Context(Action(trigger, Mailed), facts, DeadlineDrafts));

            var plan = Evaluator.Evaluate(ctx);
            plan.Validate();
            Assert.DoesNotContain(plan.CalendarVersions, version => version.StartsWith("FIX-", StringComparison.Ordinal));
            Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(Evaluator.Evaluate(ctx)));

            var inScope = rule.Document.Scope.Offices.Contains(office.Text ?? string.Empty, StringComparer.Ordinal)
                && ContentEnumNames.TryParse<ContentIpType>(ipType.Text, out var type) && rule.Document.Scope.IpTypes.Contains(type);
            var mine = plan.Intents.Where(i => i.Rule.RuleKey == rule.Document.RuleKey).ToList();
            if (inScope)
            {
                var triggerMembers = rule.Document.Members!.Where(m => m.Activation is TriggerActivation).Select(m => m.Key);
                Assert.Equal(triggerMembers, mine.Select(i => i.MemberKey));
                Assert.Empty(plan.Diagnostics);
            }
            else
            {
                Assert.Empty(mine);
                Assert.DoesNotContain(plan.Diagnostics, d => d.RuleKey == rule.Document.RuleKey);
            }
        }
    }
}
