using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Dates;
using Spaarke.Rules.Tests.Properties;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Mutation;

/// <summary>
/// Content-mutation tests (design 13.2, NFR-10, task 113): shift one offset of a golden-covered rule by one unit and at least one
/// golden case must fail, or the golden coverage of that offset is inadequate.
/// </summary>
/// <remarks>
/// <para><b>Golden-covered rules.</b> The rules whose expected dates are golden are the task 002 date corpus written as rule formulas
/// (<see cref="GoldenFormulaParityTests.Map"/>, review R3b-11): one rule per case operator chain, run through the public
/// <see cref="Evaluator.Evaluate"/> for every active scenario that uses that chain (a case and the variants that inherit its chain).
/// The golden fact fixtures (task 011) carry facts only, no expected rule results, so the content drafts have no golden expectation
/// to kill a mutant with; they are not golden-covered (task notes, owner list).</para>
/// <para><b>Mutants.</b> Every member formula step's <c>period</c> (plus, minus, graceAfter and the cap/earliestOf/latestOf bound
/// offsets): each non-zero component one unit up and one unit down (a period that would become zero is not a period and is not a
/// mutant); every <c>shiftDays.days</c>: one day further and one day nearer (zero excluded). A mutant is killed when, for at least
/// one scenario of its rule, the plan is no longer the corpus's: a different computed or due date, a diagnostic, or a planned Task
/// where the corpus expects none.</para>
/// <para><b>In memory only.</b> Mutants edit a deep copy of the rule JSON; nothing is written. The sweep checks that every file under
/// <c>content/</c> has the same bytes after it as before it.</para>
/// </remarks>
public sealed class ContentMutationTests
{
    private const string FormulaPathPrefix = "/members/";

    /// <summary>A golden-covered rule: a case operator chain and the active scenarios that use it.</summary>
    internal sealed record CoveredRule(string Name, IReadOnlyList<GoldenScenario> Scenarios);

    /// <summary>One one-unit offset mutation of a rule formula, by JSON pointer.</summary>
    internal sealed record OffsetMutation(string Pointer, string Property, JsonNode From, JsonNode To)
    {
        public override string ToString() => Pointer + "/" + Property + " " + From.ToJsonString() + " -> " + To.ToJsonString();
    }

    private const string DominatedByCap =
        "equivalent: the offset is capped by a bar on the same anchor that is shorter than the offset and both neighbours (P6M, P8M), so every input gives the bar";

    /// <summary>
    /// Mutants that no input can kill (equivalent mutants), with the reason. A survivor is accepted only when it is listed here AND
    /// the equivalence probe finds no input that tells it from the rule; a listed mutant that is killed, or that the probe can tell
    /// apart, fails the test, so the list cannot hide a golden gap or go stale.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Equivalent = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["case-024 (+1): /members/0/formula/1/period \"P7M\" -> \"P6M\""] = DominatedByCap,
        ["case-024 (+1): /members/0/formula/1/period \"P7M\" -> \"P8M\""] = DominatedByCap,
    };

    [Fact(DisplayName = "Mutation: every one-unit offset mutant of every golden-covered rule is killed by a golden case (or is a listed equivalent mutant), and content/ is unchanged")]
    public void EveryOneUnitOffsetMutant_IsKilled()
    {
        var before = ContentFingerprint();

        var rules = CoveredRules();
        var mutants = 0;
        var killed = 0;
        var problems = new List<string>();
        var equivalentSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            var mapped = rule.Scenarios.Select(s => (Scenario: s, Mapped: GoldenFormulaParityTests.Map(s))).ToList();
            foreach (var mutation in OneUnitMutations(mapped[0].Mapped.Rule))
            {
                mutants++;
                var name = rule.Name + ": " + mutation;
                if (mapped.Any(m => FailsGolden(m.Scenario, Mutate(m.Mapped, mutation))))
                {
                    killed++;
                    if (Equivalent.ContainsKey(name))
                    {
                        problems.Add("listed as equivalent but killed (remove it from Equivalent): " + name);
                    }

                    continue;
                }

                var witness = mapped.Select(m => Distinguish(m.Scenario, m.Mapped, mutation)).FirstOrDefault(w => w is not null);
                if (witness is not null)
                {
                    problems.Add("SURVIVED (golden gap: add a golden case with a source, or list it for the owner): " + name + "; an input that tells it apart: " + witness);
                }
                else if (!Equivalent.ContainsKey(name))
                {
                    problems.Add("survived, and no probe input tells it apart (list it in Equivalent with the reason, after checking it is equivalent): " + name);
                }
                else
                {
                    equivalentSeen.Add(name);
                }
            }
        }

        Assert.Equal(before, ContentFingerprint());

        problems.AddRange(Equivalent.Keys.Where(k => !equivalentSeen.Contains(k) && !problems.Any(p => p.EndsWith(k, StringComparison.Ordinal))).Select(k => "listed as equivalent but not generated: " + k));

        // Vacuity guard: the corpus has well over a hundred offsets; a loader or mapping regression that finds none must fail here.
        Assert.True(rules.Count >= 45, "only " + rules.Count + " golden-covered rules were found");
        Assert.True(mutants >= 150, "only " + mutants + " mutants were generated");
        Assert.True(problems.Count == 0, problems.Count + " problem(s) over " + mutants + " mutants (" + killed + " killed):\n" + string.Join("\n", problems));
        Assert.Equal(mutants, killed + Equivalent.Count);
    }

    [Fact(DisplayName = "Mutation: every golden-covered rule passes its own golden cases unmutated (the baseline the mutants are judged against)")]
    public void UnmutatedRules_PassTheirGoldenCases()
    {
        foreach (var rule in CoveredRules())
        {
            foreach (var scenario in rule.Scenarios)
            {
                Assert.False(FailsGolden(scenario, GoldenFormulaParityTests.Map(scenario).Context), rule.Name + " fails " + scenario.Id + " unmutated");
            }
        }
    }

    [Fact(DisplayName = "Mutation seeding proof: a test copy of a rule with one month added to its offset is caught; the unmutated copy is not")]
    public void SeededOneUnitOffset_IsCaught()
    {
        // case-001: anchor + P3M, rolled on the fixture USPTO calendar. The test copy lives in memory only.
        var rule = CoveredRules().Single(r => r.Scenarios.Any(s => s.Id == "case-001"));
        var scenario = rule.Scenarios.First(s => s.Id == "case-001");
        var mapped = GoldenFormulaParityTests.Map(scenario);

        var plus = OneUnitMutations(mapped.Rule).First(m => m.Property == "period" && m.From.GetValue<string>() == "P3M" && m.To.GetValue<string>() == "P4M");
        Assert.False(FailsGolden(scenario, mapped.Context));
        Assert.True(FailsGolden(scenario, Mutate(mapped, plus)));

        // The same proof by hand, without the mutation helper: one day added to the offset.
        var copy = mapped.Rule.DeepClone().AsObject();
        var step = copy["members"]![0]!["formula"]!.AsArray().Single(s => s!["op"]!.GetValue<string>() == "plus")!;
        step["period"] = "P3M1D";
        Assert.True(FailsGolden(scenario, WithRule(mapped.Context, copy)));
    }

    [Fact(DisplayName = "Mutation: the period mutations are one unit per non-zero component, never zero, and parse")]
    public void PeriodMutations_AreOneUnit()
    {
        Assert.Equal(["P2M", "P4M"], PeriodNeighbours("P3M"));
        Assert.Equal(["P6M", "P2Y6M", "P1Y5M", "P1Y7M"], PeriodNeighbours("P1Y6M"));
        Assert.Equal(["P2M"], PeriodNeighbours("P1M"));
        Assert.Equal(["P9D", "P11D"], PeriodNeighbours("P10D"));
        Assert.All(PeriodNeighbours("P1Y1M1W1D"), p => Assert.True(DatePeriod.TryParse(p, out _), p));
    }

    // ── corpus ───────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The golden-covered rules: active scenarios that map to a rule formula (the parity suite's unmapped anniversary scenarios
    /// excluded), grouped by case and operator chain, in corpus order.
    /// </summary>
    internal static IReadOnlyList<CoveredRule> CoveredRules()
    {
        var groups = new List<(string Key, List<GoldenScenario> Scenarios)>();
        foreach (var scenario in GoldenDateCorpus.Scenarios.Where(s => s.SkipReason is null))
        {
            if (!Maps(scenario))
            {
                continue;
            }

            // Compact JSON, so a variant that repeats its case's chain verbatim (only indented deeper) is the same rule.
            var key = CaseId(scenario.Id) + "|" + JsonNode.Parse(scenario.Chain.GetRawText())!.ToJsonString();
            var group = groups.FirstOrDefault(g => g.Key == key);
            if (group.Scenarios is null)
            {
                groups.Add((key, [scenario]));
            }
            else
            {
                group.Scenarios.Add(scenario);
            }
        }

        return groups
            .Select(g => new CoveredRule(g.Scenarios[0].Id + (g.Scenarios.Count > 1 ? " (+" + (g.Scenarios.Count - 1).ToString(CultureInfo.InvariantCulture) + ")" : string.Empty), g.Scenarios))
            .ToList();
    }

    private static bool Maps(GoldenScenario scenario)
    {
        try
        {
            _ = GoldenFormulaParityTests.Map(scenario);
            return true;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    private static string CaseId(string scenarioId) => scenarioId.Split('/')[0];

    // ── mutation ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Every one-unit offset mutation of the rule's member formulas, in document order.</summary>
    internal static IReadOnlyList<OffsetMutation> OneUnitMutations(JsonObject rule)
    {
        var mutations = new List<OffsetMutation>();
        var members = rule["members"]?.AsArray() ?? [];
        for (var m = 0; m < members.Count; m++)
        {
            var formula = members[m]?["formula"]?.AsArray() ?? [];
            for (var s = 0; s < formula.Count; s++)
            {
                if (formula[s] is not JsonObject step)
                {
                    continue;
                }

                var pointer = FormulaPathPrefix + m.ToString(CultureInfo.InvariantCulture) + "/formula/" + s.ToString(CultureInfo.InvariantCulture);
                if (step["period"] is JsonValue period && period.TryGetValue<string>(out var text))
                {
                    mutations.AddRange(PeriodNeighbours(text).Select(n => new OffsetMutation(pointer, "period", JsonValue.Create(text), JsonValue.Create(n))));
                }

                if (step["op"]?.GetValue<string>() == "shiftDays" && step["days"] is JsonValue days && days.TryGetValue<int>(out var shift))
                {
                    var further = shift + Math.Sign(shift);
                    var nearer = shift - Math.Sign(shift);
                    mutations.Add(new OffsetMutation(pointer, "days", JsonValue.Create(shift), JsonValue.Create(further)));
                    if (nearer != 0)
                    {
                        mutations.Add(new OffsetMutation(pointer, "days", JsonValue.Create(shift), JsonValue.Create(nearer)));
                    }
                }
            }
        }

        return mutations;
    }

    /// <summary>The periods one unit away from <paramref name="text"/> in one non-zero component (Y, M, W, D order; down before up).</summary>
    internal static IReadOnlyList<string> PeriodNeighbours(string text)
    {
        var period = DatePeriod.Parse(text);
        int[] parts = [period.Years, period.Months, period.Weeks, period.Days];
        var neighbours = new List<string>();
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i] == 0)
            {
                continue;
            }

            foreach (var delta in new[] { -1, 1 })
            {
                var next = (int[])parts.Clone();
                next[i] += delta;
                if (next.Any(p => p != 0))
                {
                    neighbours.Add(Render(next));
                }
            }
        }

        return neighbours;
    }

    private static string Render(int[] parts)
    {
        var text = new StringBuilder("P");
        var units = "YMWD";
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i] != 0)
            {
                text.Append(parts[i].ToString(CultureInfo.InvariantCulture)).Append(units[i]);
            }
        }

        return text.ToString();
    }

    private static EvaluationContext Mutate(GoldenFormulaParityTests.Mapped mapped, OffsetMutation mutation)
    {
        var copy = mapped.Rule.DeepClone().AsObject();
        var segments = mutation.Pointer.Trim('/').Split('/');
        JsonNode node = copy;
        foreach (var segment in segments)
        {
            node = int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? node[index]! : node[segment]!;
        }

        var current = node[mutation.Property]!;
        if (!JsonNode.DeepEquals(current, mutation.From))
        {
            // The scenarios of one rule share the operator chain, so they map to the same formula; a mismatch is a mapping change.
            throw new InvalidOperationException("The mutant " + mutation + " does not apply: the value is " + current.ToJsonString());
        }

        node[mutation.Property] = mutation.To.DeepClone();
        return WithRule(mapped.Context, copy);
    }

    private static EvaluationContext WithRule(EvaluationContext context, JsonObject rule) => Rebuild(context, rules: [Compile(rule)]);

    private static EvaluationContext Rebuild(
        EvaluationContext context, IReadOnlyList<CompiledRule>? rules = null, EvaluationAction? action = null, FactSnapshot? facts = null, CalendarSet? calendars = null) => new()
        {
            Catalog = context.Catalog,
            Action = action ?? context.Action,
            Facts = facts ?? context.Facts,
            Rules = rules ?? context.Rules,
            Calendars = calendars ?? context.Calendars,
            Parameters = context.Parameters,
            Settings = context.Settings,
            AsOf = action?.BaseDate ?? context.AsOf,
            CalendarKnownAt = context.CalendarKnownAt,
            OpenBlocks = context.OpenBlocks,
        };

    // ── equivalence probe ────────────────────────────────────────────────────────────────────────────────────────────

    private const int ProbeInputs = 200;

    private static readonly Lazy<CalendarSet> WeekendOnlyCorpus = new(() => SuiteInputs.WeekendOnly(GoldenDateCorpus.Calendars.CalendarIds));

    /// <summary>
    /// An input on which the mutant plans differently from the rule, or null when none of <see cref="ProbeInputs"/> seeded inputs
    /// does: the base date and every date fact moved independently by up to 400 days, rolled on weekend-only calendars that cover
    /// 1990-2090 (so no roll leaves its coverage), or on the corpus calendars when the chain needs their notification fiction.
    /// Null is evidence of an equivalent mutant, not proof: a listed equivalent also carries its reason.
    /// </summary>
    private static string? Distinguish(GoldenScenario scenario, GoldenFormulaParityTests.Mapped mapped, OffsetMutation mutation)
    {
        var context = mapped.Context;
        var mutant = Mutate(mapped, mutation);
        var calendars = scenario.NeedsNotificationFiction ? context.Calendars : WeekendOnlyCorpus.Value;
        var gen = new Gen(113);
        for (var i = 0; i < ProbeInputs; i++)
        {
            var action = new EvaluationAction
            {
                ActionId = context.Action.ActionId,
                TypeCode = context.Action.TypeCode,
                BaseDate = context.Action.BaseDate.PlusDays(gen.Int(-400, 400)),
                Facts = MoveDates(context.Action.Facts, gen),
                Regarding = context.Action.Regarding,
            };
            var facts = MoveDates(context.Facts, gen);
            var original = Outcome(Rebuild(context, action: action, facts: facts, calendars: calendars));
            var changed = Outcome(Rebuild(mutant, action: action, facts: facts, calendars: calendars));
            if (!string.Equals(original, changed, StringComparison.Ordinal))
            {
                return "base " + Iso(action.BaseDate) + ", facts " + string.Join(" ", facts.Names.Select(n => n + "=" + (facts.TryGet(n, out var v) ? v.ToTraceText() : "?"))) + ": " + original + " vs " + changed;
            }
        }

        return null;
    }

    private static FactSnapshot MoveDates(FactSnapshot facts, Gen gen) => FactSnapshot.Create(
        facts.Names.Select(name =>
        {
            facts.TryGet(name, out var value);
            return new KeyValuePair<string, FactValue>(name, value.Date is { } date ? FactValue.OfDate(date.PlusDays(gen.Int(-400, 400))) : value);
        }).ToList(),
        facts.Links);

    private static string Outcome(EvaluationContext context)
    {
        try
        {
            var plan = Evaluator.Evaluate(context);
            return string.Join("; ", plan.Intents.OfType<CreateTaskIntent>().Select(t => Iso(t.ComputedDate) + "/" + Iso(t.DueDate)))
                + " | " + string.Join("; ", plan.Diagnostics.Select(d => d.Kind.ToString()));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return "throws " + ex.GetType().Name;
        }
    }

    /// <summary>True when the plan is not the corpus's expectation for <paramref name="scenario"/> (the parity suite's assertions as a predicate).</summary>
    internal static bool FailsGolden(GoldenScenario scenario, EvaluationContext context)
    {
        OutcomePlan plan;
        try
        {
            plan = Evaluator.Evaluate(context);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return true;
        }

        if (scenario.ExpectedComputed is not { } computed)
        {
            return plan.Intents.Count != 0 || plan.Diagnostics.Count != 1 || plan.Diagnostics[0].Kind != PlanDiagnosticKind.MissingFact;
        }

        if (plan.Diagnostics.Count != 0 || plan.Intents.Count != 1 || plan.Intents[0] is not CreateTaskIntent task)
        {
            return true;
        }

        return task.ComputedDate != computed || task.DueDate != (scenario.ExpectedRolled ?? computed);
    }

    // ── content guard ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A SHA-256 over every file under <c>content/</c>: relative path and bytes, in ordinal path order.</summary>
    private static string ContentFingerprint()
    {
        var root = RepoPath("content");
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(root, file).Replace('\\', '/') + "\n"));
            sha.AppendData(File.ReadAllBytes(file));
        }

        return Convert.ToHexString(sha.GetHashAndReset());
    }
}
