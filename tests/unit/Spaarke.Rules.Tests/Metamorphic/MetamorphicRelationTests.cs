using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Canonical;
using Spaarke.Rules.Tests.Dates;
using Spaarke.Rules.Tests.Properties;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Metamorphic;

/// <summary>
/// Metamorphic relations of the evaluator (design 13.2, NFR-10, task 113): a change to the inputs whose effect on the output is
/// known without knowing the output. Inputs: the US DeadlineFamily spike drafts with the US patent golden fact fixtures, and the
/// golden date corpus written as rule formulas (<see cref="GoldenFormulaParityTests.Map"/>). All read-only.
/// </summary>
/// <remarks>
/// <b>The 28-year shift.</b> In 1901-2099 the Gregorian calendar repeats every 28 years: the same weekday, the same leap years, so
/// the same month lengths. Shifting every input date by 28 years must therefore shift every output date by 28 years, on a calendar
/// with weekends and no holidays (holidays are not periodic, so the production calendars cannot keep the relation).
/// </remarks>
public sealed class MetamorphicRelationTests
{
    private const int Samples = 120;
    private const int ShiftYears = 28;

    private static readonly LocalDate Min = new(2016, 1, 1);
    private static readonly LocalDate Max = new(2036, 6, 30);

    private static readonly Lazy<IReadOnlyList<JsonObject>> DraftJson = new(SuiteInputs.UsDeadlineDrafts);
    private static readonly Lazy<IReadOnlyList<CompiledRule>> Drafts = new(() => DraftJson.Value.Select(Compile).ToList());

    private static readonly Lazy<IReadOnlyList<CompiledRule>> OtherDrafts = new(() =>
        Directory.EnumerateFiles(RepoPath("content", "docketing", "drafts", "spike"), "*.json", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(path => JsonNode.Parse(File.ReadAllText(path))!.AsObject())
            .Where(rule => rule["ruleKey"] is not null && !DraftJson.Value.Any(d => d["ruleKey"]!.GetValue<string>() == rule["ruleKey"]!.GetValue<string>()))
            .Select(Compile)
            .ToList());

    private static readonly Lazy<IReadOnlyList<FactSnapshot>> Fixtures = new(() => GoldenFactFiles()
        .Select(GoldenFacts)
        .Where(f => f.TryGet("asset.office.st3Code", out var office) && office.Text == "US" && f.TryGet("asset.ipType", out var type) && type.Text == "PATENT")
        .ToList());

    private static readonly Lazy<CalendarSet> WeekendOnlyUspto = new(() => SuiteInputs.WeekendOnly([SuiteInputs.Uspto]));

    private static EvaluationContext Context(
        string trigger, LocalDate baseDate, FactSnapshot facts, IReadOnlyList<CompiledRule> rules, CalendarSet? calendars = null, Instant? knownAt = null) => new()
        {
            Action = Action(trigger, baseDate),
            Facts = facts,
            Rules = rules,
            Calendars = calendars ?? SuiteInputs.ProductionCalendars,
            Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = "test-release.1" },
            AsOf = baseDate,
            CalendarKnownAt = knownAt ?? SuiteInputs.KnownAtNow,
        };

    /// <summary>Each draft with each Action type it answers.</summary>
    private static readonly Lazy<IReadOnlyList<(JsonObject Rule, string Trigger)>> Triggered = new(() =>
        DraftJson.Value.SelectMany(rule => SuiteInputs.Triggers(rule).Select(trigger => (rule, trigger))).ToList());

    private static (JsonObject Rule, string Trigger, FactSnapshot Facts, LocalDate Date) Sample(Gen g)
    {
        var (rule, trigger) = g.Pick(Triggered.Value);
        return (rule, trigger, g.Pick(Fixtures.Value), g.Date(Min, Max));
    }

    private static string Bytes(OutcomePlan plan) => Convert.ToHexString(PlanJson.Canonical(plan));

    private static IReadOnlyList<CreateTaskIntent> Tasks(OutcomePlan plan) => plan.Intents.OfType<CreateTaskIntent>().ToList();

    // ── MR-1: shift every date ───────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "MR-1 drafts: shifting every input date by 28 years shifts every planned date by 28 years")]
    public void ShiftingAllDates_ShiftsTheDraftOutputs() => Property.ForAll(401, Samples, Sample, s =>
    {
        var trigger = s.Trigger;
        var before = Evaluator.Evaluate(Context(trigger, s.Date, s.Facts, Drafts.Value, WeekendOnlyUspto.Value));
        var after = Evaluator.Evaluate(Context(trigger, s.Date.PlusYears(ShiftYears), Shift(s.Facts, ShiftYears), Drafts.Value, WeekendOnlyUspto.Value));
        Assert.NotEmpty(Tasks(before));
        AssertShifted(before, after, ShiftYears);
    });

    [Fact(DisplayName = "MR-1 control (must fire): a 27-year shift moves the weekdays, so the relation is broken for some sample")]
    public void ShiftingBy27Years_BreaksTheRelation() => Assert.Throws<PropertyFalsifiedException>(() => Property.ForAll(401, Samples, Sample, s =>
    {
        var trigger = s.Trigger;
        var before = Evaluator.Evaluate(Context(trigger, s.Date, s.Facts, Drafts.Value, WeekendOnlyUspto.Value));
        var after = Evaluator.Evaluate(Context(trigger, s.Date.PlusYears(27), Shift(s.Facts, 27), Drafts.Value, WeekendOnlyUspto.Value));
        AssertShifted(before, after, 27);
    }));

    public static TheoryData<string> ShiftableCorpusScenarios()
    {
        var data = new TheoryData<string>();
        foreach (var scenario in GoldenDateCorpus.Scenarios.Where(s => s.SkipReason is null && !s.NeedsNotificationFiction))
        {
            try
            {
                _ = GoldenFormulaParityTests.Map(scenario);
                data.Add(scenario.Id);
            }
            catch (NotSupportedException)
            {
                // The parity suite lists the scenarios with no rule formula form.
            }
        }

        return data;
    }

    [Theory(DisplayName = "MR-1 corpus: a golden scenario written as a rule, with every date shifted by 28 years, gives its dates shifted by 28 years")]
    [MemberData(nameof(ShiftableCorpusScenarios))]
    public void ShiftingAllDates_ShiftsTheCorpusOutputs(string scenarioId)
    {
        var mapped = GoldenFormulaParityTests.Map(GoldenDateCorpus.Scenarios.Single(s => s.Id == scenarioId)).Context;
        var calendars = SuiteInputs.WeekendOnly(GoldenDateCorpus.Calendars.CalendarIds);
        var before = Evaluator.Evaluate(Replace(mapped, calendars: calendars));
        var after = Evaluator.Evaluate(Replace(
            mapped,
            calendars: calendars,
            action: new EvaluationAction { ActionId = mapped.Action.ActionId, TypeCode = mapped.Action.TypeCode, BaseDate = mapped.Action.BaseDate.PlusYears(ShiftYears), Facts = Shift(mapped.Action.Facts, ShiftYears) },
            facts: Shift(mapped.Facts, ShiftYears),
            asOf: mapped.AsOf.PlusYears(ShiftYears)));
        AssertShifted(before, after, ShiftYears);
    }

    private static void AssertShifted(OutcomePlan before, OutcomePlan after, int years)
    {
        Assert.Equal(before.Diagnostics.Select(d => d.Kind + " " + string.Join(",", d.MissingFacts)), after.Diagnostics.Select(d => d.Kind + " " + string.Join(",", d.MissingFacts)));
        var shifted = Tasks(after).ToDictionary(t => t.Rule.RuleKey + "/" + t.MemberKey, StringComparer.Ordinal);
        Assert.Equal(Tasks(before).Count, shifted.Count);
        foreach (var task in Tasks(before))
        {
            var other = shifted[task.Rule.RuleKey + "/" + task.MemberKey];
            Assert.Equal(task.ComputedDate?.PlusYears(years), other.ComputedDate);
            Assert.Equal(task.DueDate?.PlusYears(years), other.DueDate);
            Assert.Equal(task.FinalDueDate?.PlusYears(years), other.FinalDueDate);
        }
    }

    private static FactSnapshot Shift(FactSnapshot facts, int years) => FactSnapshot.Create(
        facts.Names.Select(name =>
        {
            facts.TryGet(name, out var value);
            return new KeyValuePair<string, FactValue>(name, value.Date is { } date ? FactValue.OfDate(date.PlusYears(years)) : value);
        }),
        facts.Links.Select(link => new LinkFact(link.LinkTypeCode, link.Date?.PlusYears(years))));

    // ── MR-2: an unrelated rule ──────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "MR-2: adding unrelated rules (another trigger, another office, other drafts) does not change a byte of the plan")]
    public void AddingAnUnrelatedRule_ChangesNothing() => Property.ForAll(402, Samples, Sample, s =>
    {
        var trigger = s.Trigger;
        var otherTrigger = Variant(s.Rule, "XX-UNRELATED-TRIGGER", r =>
        {
            r["slot"] = "XX-UNRELATED-TRIGGER";
            r["match"]!["trigger"] = "XX.UNRELATED.MAILED";
        });
        var otherOffice = Variant(s.Rule, "XX-UNRELATED-OFFICE", r =>
        {
            r["slot"] = "XX-UNRELATED-OFFICE";
            r["scope"]!["offices"] = new JsonArray("EP");
        });

        var alone = Evaluator.Evaluate(Context(trigger, s.Date, s.Facts, Drafts.Value));
        var crowded = Evaluator.Evaluate(Context(trigger, s.Date, s.Facts, [.. Drafts.Value, Compile(otherTrigger), Compile(otherOffice), .. OtherDrafts.Value]));
        Assert.NotEmpty(alone.Intents);
        Assert.Equal(Bytes(alone), Bytes(crowded));
    });

    [Fact(DisplayName = "MR-2 control (must fire): adding a related rule (same trigger and office, another slot) does change the plan")]
    public void AddingARelatedRule_ChangesThePlan() => Property.ForAll(402, 30, Sample, s =>
    {
        var related = Variant(s.Rule, "XX-RELATED", r => r["slot"] = "XX-RELATED");
        var trigger = s.Trigger;
        Assert.NotEqual(
            Bytes(Evaluator.Evaluate(Context(trigger, s.Date, s.Facts, Drafts.Value))),
            Bytes(Evaluator.Evaluate(Context(trigger, s.Date, s.Facts, [.. Drafts.Value, Compile(related)]))));
    });

    // ── MR-3: order of the inputs ────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "MR-3: the order of the rules and of the facts given to the evaluator does not change a byte of the plan")]
    public void InputOrder_ChangesNothing() => Property.ForAll(403, Samples, g => (S: Sample(g), Seed: g.Int(0, int.MaxValue - 1)), s =>
    {
        var trigger = s.S.Trigger;
        var rules = Drafts.Value.Concat(OtherDrafts.Value).ToList();
        var shuffle = new Random(s.Seed);
        var shuffledRules = rules.OrderBy(_ => shuffle.Next()).ToList();
        var pairs = s.S.Facts.Names.Select(name =>
        {
            s.S.Facts.TryGet(name, out var value);
            return new KeyValuePair<string, FactValue>(name, value);
        }).OrderBy(_ => shuffle.Next()).ToList();
        var shuffledFacts = FactSnapshot.Create(pairs, s.S.Facts.Links.OrderBy(_ => shuffle.Next()));

        Assert.Equal(
            Bytes(Evaluator.Evaluate(Context(trigger, s.S.Date, s.S.Facts, rules))),
            Bytes(Evaluator.Evaluate(Context(trigger, s.S.Date, shuffledFacts, shuffledRules))));
    });

    // ── MR-4: facts no rule reads ────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "MR-4: adding facts that no rule reads does not change a byte of the plan")]
    public void AddingUnreadFacts_ChangesNothing() => Property.ForAll(404, Samples, g => (S: Sample(g), Extra: g.Int(1, 8), Day: g.Date(Min, Max)), s =>
    {
        var trigger = s.S.Trigger;
        var pairs = s.S.Facts.Names.Select(name =>
        {
            s.S.Facts.TryGet(name, out var value);
            return new KeyValuePair<string, FactValue>(name, value);
        }).ToList();
        for (var i = 0; i < s.Extra; i++)
        {
            pairs.Add(new("asset.unrelated.fact" + i, i % 3 == 0 ? FactValue.OfDate(s.Day) : i % 3 == 1 ? FactValue.OfText("X" + i) : FactValue.Null));
        }

        Assert.Equal(
            Bytes(Evaluator.Evaluate(Context(trigger, s.S.Date, s.S.Facts, Drafts.Value))),
            Bytes(Evaluator.Evaluate(Context(trigger, s.S.Date, FactSnapshot.Create(pairs, s.S.Facts.Links), Drafts.Value))));
    });

    // ── MR-5: thread culture ─────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "MR-5: the thread culture does not change a byte of the plan")]
    [InlineData("tr-TR")]
    [InlineData("th-TH")]
    [InlineData("ar-SA")]
    [InlineData("fa-IR")]
    [InlineData("ja-JP")]
    [InlineData("de-DE")]
    public void ThreadCulture_ChangesNothing(string culture) => Property.ForAll(405, 40, Sample, s =>
    {
        var context = Context(s.Trigger, s.Date, s.Facts, Drafts.Value);
        var invariant = CultureScope.Run("", () => Bytes(Evaluator.Evaluate(context)));
        Assert.Equal(invariant, CultureScope.Run(culture, () => Bytes(Evaluator.Evaluate(context))));
    });

    // ── MR-6: adding a closure ───────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "MR-6: recording one more closed day changes only the due dates that fell on it, and moves those later; computed dates never change")]
    public void AddingAClosure_ChangesOnlyTheDatesOnIt() =>
        CheckAddingAClosure((closed, recordedAt) => SuiteInputs.WeekendOnly([SuiteInputs.Uspto], (closed, recordedAt)));

    /// <summary>
    /// MR-6 over <paramref name="calendarsWith"/>, the calendars with one closed day recorded at an instant: the production calendars, or
    /// in the must-fire control (<see cref="PropertyControlTests"/>) calendars whose lookup ignores <c>recordedAt</c>. Same seed,
    /// samples and generator either way.
    /// </summary>
    internal static void CheckAddingAClosure(Func<LocalDate, Instant, CalendarSet> calendarsWith) => Property.ForAll(406, Samples, g =>
    {
        var s = Sample(g);
        var baseline = Tasks(Evaluator.Evaluate(Context(s.Trigger, s.Date, s.Facts, Drafts.Value, WeekendOnlyUspto.Value)));
        var picked = g.Chance(60) && baseline.Count > 0;
        var closed = picked ? g.Pick(baseline).DueDate!.Value : g.Date(s.Date, s.Date.PlusMonths(8));
        return (S: s, Closed: closed, Picked: picked);
    },
    s =>
    {
        var recordedAt = Instant.FromUtc(2016, 6, 1, 0, 0);
        var calendars = calendarsWith(s.Closed, recordedAt);
        var trigger = s.S.Trigger;
        var before = Tasks(Evaluator.Evaluate(Context(trigger, s.S.Date, s.S.Facts, Drafts.Value, calendars, recordedAt - Duration.FromSeconds(1))));
        var after = Tasks(Evaluator.Evaluate(Context(trigger, s.S.Date, s.S.Facts, Drafts.Value, calendars, recordedAt))).ToDictionary(t => t.Rule.RuleKey + "/" + t.MemberKey, StringComparer.Ordinal);
        if (s.Picked)
        {
            // The closed day is a baseline due date; recorded only later, it is still open just before: the else branch below is not vacuous (review R4b-3).
            Assert.Contains(before, t => t.DueDate == s.Closed);
        }

        Assert.Equal(before.Count, after.Count);
        foreach (var task in before)
        {
            var other = after[task.Rule.RuleKey + "/" + task.MemberKey];
            Assert.Equal(task.ComputedDate, other.ComputedDate);
            if (task.DueDate == s.Closed)
            {
                Assert.True(other.DueDate > s.Closed, task.MemberKey + " stays on the new closed day");
            }
            else
            {
                Assert.Equal(task.DueDate, other.DueDate);
            }
        }
    });

    // ── MR-7: tier N alone ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "MR-7: tier N computed with tiers 1..N-1 removed equals tier N computed with them present")]
    public void TierN_DoesNotDependOnEarlierTiers()
    {
        var checkedRules = 0;
        Property.ForAll(407, Samples, Sample, s =>
        {
            var members = s.Rule["members"]!.AsArray();
            if (s.Rule.ToJsonString().Contains("\"memberDate\"", StringComparison.Ordinal) || members.Count < 2)
            {
                // A member dated from an earlier member reads it, so the relation's precondition does not hold.
                return;
            }

            var trigger = s.Trigger;
            var full = Tasks(Evaluator.Evaluate(Context(trigger, s.Date, s.Facts, Drafts.Value))).Where(t => t.Rule.RuleKey == s.Rule["ruleKey"]!.GetValue<string>()).ToDictionary(t => t.MemberKey, StringComparer.Ordinal);
            for (var drop = 1; drop < members.Count; drop++)
            {
                var kept = members.Skip(drop).Select(m => m!["key"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
                if (members.Skip(drop).Any(m => m!["finalDueMember"] is JsonValue f && !kept.Contains(f.GetValue<string>())))
                {
                    continue;
                }

                var trimmed = Variant(s.Rule, s.Rule["ruleKey"]!.GetValue<string>(), r =>
                {
                    r["members"] = new JsonArray(members.Skip(drop).Select(m => m!.DeepClone()).ToArray());
                    var groups = kept.Select(k => members.Single(m => m!["key"]!.GetValue<string>() == k)!["closureGroup"]?.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
                    r["closureGroups"] = new JsonArray(r["closureGroups"]!.AsArray().Where(c => groups.Contains(c!["code"]!.GetValue<string>())).Select(c => c!.DeepClone()).ToArray());
                });
                var rules = Drafts.Value.Where(d => d.Document.RuleKey != s.Rule["ruleKey"]!.GetValue<string>()).Append(Compile(trimmed)).ToList();
                var alone = Tasks(Evaluator.Evaluate(Context(trigger, s.Date, s.Facts, rules))).Where(t => t.Rule.RuleKey == s.Rule["ruleKey"]!.GetValue<string>()).ToList();

                Assert.Equal(kept.Order(StringComparer.Ordinal), alone.Select(t => t.MemberKey).Order(StringComparer.Ordinal));
                foreach (var task in alone)
                {
                    var withTiers = full[task.MemberKey];
                    Assert.Equal((withTiers.ComputedDate, withTiers.DueDate, withTiers.FinalDueDate), (task.ComputedDate, task.DueDate, task.FinalDueDate));
                }

                checkedRules++;
            }
        });

        Assert.True(checkedRules >= 100, "MR-7 checked only " + checkedRules + " trimmed rules");
    }

    private static EvaluationContext Replace(
        EvaluationContext context, CalendarSet? calendars = null, EvaluationAction? action = null, FactSnapshot? facts = null, LocalDate? asOf = null) => new()
        {
            Catalog = context.Catalog,
            Action = action ?? context.Action,
            Facts = facts ?? context.Facts,
            Rules = context.Rules,
            Calendars = calendars ?? context.Calendars,
            Parameters = context.Parameters,
            Settings = context.Settings,
            AsOf = asOf ?? context.AsOf,
            CalendarKnownAt = context.CalendarKnownAt,
            OpenBlocks = context.OpenBlocks,
        };
}
