using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Properties;

/// <summary>
/// Properties of whole evaluations (design 13.2): the US DeadlineFamily spike drafts on the production USPTO calendar, triggered on
/// seeded base dates for the US patent golden fact fixtures (task 011). The drafts are read-only inputs.
/// </summary>
public sealed class EvaluatorProperties
{
    private const int Samples = 150;

    private static readonly LocalDate Min = new(2016, 1, 1);
    private static readonly LocalDate Max = new(2036, 6, 30);

    private static readonly Lazy<IReadOnlyList<CompiledRule>> Drafts = new(() => SuiteInputs.UsDeadlineDrafts().Select(Compile).ToList());

    private static readonly Lazy<IReadOnlyList<FactSnapshot>> UsPatentFixtures = new(() => GoldenFactFiles()
        .Select(GoldenFacts)
        .Where(f => f.TryGet("asset.office.st3Code", out var office) && office.Text == "US" && f.TryGet("asset.ipType", out var type) && type.Text == "PATENT")
        .ToList());

    private static EvaluationContext DraftContext(string trigger, LocalDate baseDate, FactSnapshot facts, IReadOnlyList<CompiledRule>? rules = null) => new()
    {
        Action = Action(trigger, baseDate),
        Facts = facts,
        Rules = rules ?? Drafts.Value,
        Calendars = SuiteInputs.ProductionCalendars,
        Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = "test-release.1" },
        AsOf = baseDate,
        CalendarKnownAt = SuiteInputs.KnownAtNow,
    };

    /// <summary>Each draft with each Action type it answers.</summary>
    private static readonly Lazy<IReadOnlyList<(CompiledRule Rule, string Trigger)>> Triggered = new(() => Drafts.Value
        .SelectMany(rule => ((ActionTypeTrigger)rule.Document.Match.Trigger).Codes.Select(trigger => (rule, trigger))).ToList());

    private static DraftSample Pick(Gen g)
    {
        var (rule, trigger) = g.Pick(Triggered.Value);
        return new DraftSample(rule, trigger, g.Pick(UsPatentFixtures.Value));
    }

    /// <summary>A draft, one of its triggers and a fixture; shown by rule key and trigger in a falsification message.</summary>
    private sealed record DraftSample(CompiledRule Rule, string Trigger, FactSnapshot Facts)
    {
        public override string ToString() => Rule.Document.RuleKey + " on " + Trigger + " and fixture facts of " + (Facts.TryGet("asset.filingTypeCode", out var type) ? type.Text : "?");
    }

    private static IReadOnlyList<CreateTaskIntent> Tasks(OutcomePlan plan, CompiledRule rule) =>
        plan.Intents.OfType<CreateTaskIntent>().Where(t => t.Rule.RuleKey == rule.Document.RuleKey).ToList();

    [Fact(DisplayName = "Property: the inputs are real: five US DeadlineFamily drafts and at least two US patent fixtures, and every draft plans Tasks")]
    public void Inputs_AreNotVacuous()
    {
        Assert.Equal(5, Drafts.Value.Count);
        Assert.True(UsPatentFixtures.Value.Count >= 2);
        foreach (var (rule, trigger) in Triggered.Value)
        {
            Assert.NotEmpty(Tasks(Evaluator.Evaluate(DraftContext(trigger, new LocalDate(2026, 11, 30), UsPatentFixtures.Value[0])), rule));
        }
    }

    [Fact(DisplayName = "Property: evaluation is deterministic (the same inputs give byte-identical canonical plans) and every plan validates")]
    public void Evaluation_IsDeterministic() => Property.ForAll(301, Samples, g => (P: Pick(g), D: g.Date(Min, Max)), s =>
    {
        var first = Evaluator.Evaluate(DraftContext(s.P.Trigger, s.D, s.P.Facts));
        first.Validate();
        Assert.Equal(PlanJson.Canonical(first), PlanJson.Canonical(Evaluator.Evaluate(DraftContext(s.P.Trigger, s.D, s.P.Facts))));
    });

    [Fact(DisplayName = "Property: anchor monotonicity: a later trigger base date never gives an earlier computed or due date for any member")]
    public void LaterBaseDate_NeverGivesAnEarlierDate() => Property.ForAll(302, Samples, g => (P: Pick(g), Dates: g.DatePair(Min, Max)), s =>
    {
        var (early, late) = s.Dates;
        var earlyTasks = Tasks(Evaluator.Evaluate(DraftContext(s.P.Trigger, early, s.P.Facts)), s.P.Rule);
        var lateTasks = Tasks(Evaluator.Evaluate(DraftContext(s.P.Trigger, late, s.P.Facts)), s.P.Rule).ToDictionary(t => t.MemberKey!, StringComparer.Ordinal);
        Assert.NotEmpty(earlyTasks);
        foreach (var task in earlyTasks)
        {
            var later = lateTasks[task.MemberKey!];
            Assert.True(task.ComputedDate <= later.ComputedDate, task.MemberKey + " computed");
            Assert.True(task.DueDate <= later.DueDate, task.MemberKey + " due");
        }
    });

    [Fact(DisplayName = "Property: a planned due date is the forward roll of its computed date: never earlier, an open USPTO day, and stable under a second roll")]
    public void DueDate_IsTheRolledComputedDate() => Property.ForAll(303, Samples, g => (P: Pick(g), D: g.Date(Min, Max)), s =>
    {
        var view = SuiteInputs.ProductionCalendars.AsOf(SuiteInputs.Uspto, SuiteInputs.KnownAtNow);
        foreach (var task in Tasks(Evaluator.Evaluate(DraftContext(s.P.Trigger, s.D, s.P.Facts)), s.P.Rule))
        {
            Assert.True(task.ComputedDate <= task.DueDate, task.MemberKey);
            Assert.False(view.IsClosed(task.DueDate!.Value), task.MemberKey + " is due on a closed day");
            Assert.Equal(task.DueDate, view.Roll(task.ComputedDate!.Value, RuleRollMode.Forward).Rolled);
        }
    });

    [Fact(DisplayName = "Property: a linkDate bound selects the earliest or the latest dated link of its type, and links of another type are ignored")]
    public void LinkDate_SelectsTheEarliestOrLatestLink() => Property.ForAll(305, Samples, g =>
    {
        var own = Enumerable.Range(0, g.Int(1, 4)).Select(_ => g.Date(new LocalDate(2020, 1, 1), new LocalDate(2030, 12, 31))).ToArray();
        var other = Enumerable.Range(0, g.Int(0, 2)).Select(_ => g.Date(new LocalDate(2010, 1, 1), new LocalDate(2040, 12, 31))).ToArray();
        return (Own: own, Other: other, Latest: g.Chance(50));
    },
    s =>
    {
        // The base date is before every link, so latestOf(base, link) is the selected link.
        var rule = Variant(NonFinal(), "XX-LINKDATE", r => r["members"] = new JsonArray(new JsonObject
        {
            ["key"] = "due",
            ["taskType"] = "PAT.RESP.OA",
            ["class"] = "Mandatory",
            ["closureGroup"] = "RESPONSE",
            ["closeMode"] = "confirm",
            ["activation"] = new JsonObject { ["on"] = "trigger" },
            ["gate"] = "Auto",
            ["formula"] = new JsonArray(
                new JsonObject { ["op"] = "anchor", ["kind"] = "actionBaseDate" },
                new JsonObject { ["op"] = "latestOf", ["kind"] = "linkDate", ["linkTypeCode"] = "PCT_PARENT", ["select"] = s.Latest ? "latest" : "earliest", ["whenNull"] = "cannotEvaluate" },
                new JsonObject { ["op"] = "roll", ["mode"] = "none" }),
        }));
        var links = s.Own.Select(d => new LinkFact("PCT_PARENT", d)).Concat(s.Other.Select(d => new LinkFact("BENEFIT", d)));
        var facts = Facts([("asset.office.st3Code", FactValue.OfText("US")), ("asset.ipType", FactValue.OfText("PATENT"))], links);
        var plan = Evaluator.Evaluate(Context(Action(NonFinalAction, new LocalDate(2000, 1, 3)), facts, [Compile(rule)]));

        var task = Assert.IsType<CreateTaskIntent>(Assert.Single(plan.Intents));
        Assert.Equal(s.Latest ? s.Own.Max() : s.Own.Min(), task.ComputedDate);
    });

    [Fact(DisplayName = "Property: the bar holds: a member with a final due date is computed and due on or before it, and the bar is a member planned in the same block")]
    public void FinalDueDate_IsAPlannedBarNoMemberPasses() => Property.ForAll(304, Samples, g => (P: Pick(g), D: g.Date(Min, Max)), s =>
    {
        var tasks = Tasks(Evaluator.Evaluate(DraftContext(s.P.Trigger, s.D, s.P.Facts)), s.P.Rule);
        Assert.Equal(tasks.Count, tasks.Select(t => t.MemberKey).Distinct(StringComparer.Ordinal).Count());
        foreach (var task in tasks)
        {
            if (task.FinalDueDate is { } finalDue)
            {
                Assert.True(task.ComputedDate <= finalDue && task.DueDate <= finalDue, task.MemberKey + " is computed or due after its final due date");
                Assert.Contains(tasks, bar => bar.BlockId == task.BlockId && bar.FinalDueDate is null && bar.DueDate == finalDue);
            }
        }
    });
}
