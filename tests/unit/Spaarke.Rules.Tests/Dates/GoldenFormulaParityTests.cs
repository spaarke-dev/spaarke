using System.Text.Json;
using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Dates;

/// <summary>
/// Parity of the golden date corpus with the production path (review R3b-11). <see cref="EdgeCaseCorpusTests"/> runs every active
/// scenario through <see cref="DateChain"/>; rules are dated by the evaluator's formula code, which <see cref="DateChain"/> does not
/// exercise. Here every active scenario is written as the formula of one DeadlineFamily trigger member and evaluated through the public
/// <see cref="Evaluator.Evaluate"/>: the planned Task's computed and due dates must be the corpus's <c>expected.computed</c> and
/// <c>expected.rolled</c>. A scenario the rule grammar cannot express is listed in <see cref="Unmapped"/> with the reason; the theory
/// checks that the listed ones really do not map, so nothing is skipped silently.
/// </summary>
/// <remarks>
/// <para><b>Mapping.</b> Each golden anchor starts a segment. The last segment is the member's formula: its anchor is
/// <c>actionBaseDate</c> (the golden <c>actionBaseDate</c>, the Action's base date) or an asset date fact
/// <c>asset.dates.{name}</c>; <c>firstNonEmpty</c> maps to the rule's firstNonEmpty reference. A segment saved with <c>as</c> before
/// the last one is a bound's reference: its anchor and at most one offset (the bound's sign and period). <c>cap</c>, <c>earliestOf</c>
/// and <c>latestOf</c> on saved names become bounds of the formula (for earliestOf and latestOf, the current value must be one of the
/// names, since the rule bound takes the current value and one reference). The steps run in the golden order; the evaluator does not
/// re-order them. <c>notificationFiction</c> maps when its document date is the formula's anchor date (the rule's document date), its
/// receipt date being the Action fact <c>action.receivedDate</c>.</para>
/// <para>Calendars are the corpus fixtures (<see cref="GoldenDateCorpus.Calendars"/>), as known at <c>inputs.calendarKnownAt</c>.</para>
/// </remarks>
public sealed class GoldenFormulaParityTests
{
    private const string Anniversary =
        "anniversary with a year count: the rule form (of, strict, leapDay) names no year count and the evaluator reports it as not evaluated in R1 (FormulaEvaluator, task 107 notes)";

    private const string Trigger = "XX.GOLDEN.PARITY";

    /// <summary>The active scenarios with no rule formula form, and why. Every other active scenario runs.</summary>
    private static readonly IReadOnlyDictionary<string, string> Unmapped = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["case-027"] = Anniversary,
        ["case-027/apr30-to-oct31"] = Anniversary,
        ["case-027/aug31-to-feb"] = Anniversary,
        ["case-043/ep-due-leap-filing"] = Anniversary,
    };

    public static TheoryData<string> ActiveScenarios()
    {
        var data = new TheoryData<string>();
        foreach (var scenario in GoldenDateCorpus.Scenarios.Where(s => s.SkipReason is null))
        {
            data.Add(scenario.Id);
        }

        return data;
    }

    [Fact(DisplayName = "R3b-11: every listed unmapped scenario is an active scenario of the corpus, and most scenarios map")]
    public void Unmapped_AreActiveScenarios()
    {
        var active = GoldenDateCorpus.Scenarios.Where(s => s.SkipReason is null).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);

        Assert.All(Unmapped.Keys, id => Assert.Contains(id, active));
        Assert.True(active.Count - Unmapped.Count >= 90, "only " + (active.Count - Unmapped.Count) + " active scenarios map to a rule formula");
    }

    [Theory(DisplayName = "R3b-11 parity: an active golden scenario, written as a rule formula, gives the corpus's computed and rolled dates through the evaluator")]
    [MemberData(nameof(ActiveScenarios))]
    public void Formula_MatchesTheGoldenDates(string scenarioId)
    {
        var scenario = GoldenDateCorpus.Scenarios.Single(s => s.Id == scenarioId);
        if (Unmapped.TryGetValue(scenarioId, out var reason))
        {
            var refused = Assert.Throws<NotSupportedException>(() => Map(scenario));
            Assert.False(string.IsNullOrEmpty(reason));
            Assert.Contains("anniversary", refused.Message, StringComparison.Ordinal);
            return;
        }

        var mapped = Map(scenario);
        var plan = Evaluator.Evaluate(mapped.Context);
        plan.Validate();

        if (scenario.ExpectedComputed is not { } computed)
        {
            // The corpus's only null date on an active scenario is a missing anchor fact (case-037 grant-date-missing).
            Assert.Equal("cannotEvaluate", scenario.ExpectedOutcome);
            Assert.Empty(plan.Intents);
            var missing = Assert.Single(plan.Diagnostics);
            Assert.Equal(PlanDiagnosticKind.MissingFact, missing.Kind);
            Assert.Equal(scenario.ExpectedMissing.Select(FactName), missing.MissingFacts);
            return;
        }

        Assert.True(plan.Diagnostics.Count == 0, scenarioId + ": " + string.Join("; ", plan.Diagnostics.Select(d => d.Kind + " " + d.Message + " " + string.Join(",", d.MissingFacts))));
        var task = Assert.IsType<CreateTaskIntent>(Assert.Single(plan.Intents));
        Assert.Equal(Iso(computed), Iso(task.ComputedDate));
        Assert.Equal(Iso(scenario.ExpectedRolled ?? computed), Iso(task.DueDate));

        if (mapped.FictionKind is { } kind)
        {
            Assert.Equal(kind, Assert.Single(task.Trace.Steps, s => s.Fiction is not null).Fiction!.Kind);
        }
    }

    // ── mapping ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A scenario written as a rule: the context to evaluate, the fiction kind it must apply, and the rule's JSON (the content-mutation suite edits a copy of it, task 113).</summary>
    internal sealed record Mapped(EvaluationContext Context, NotificationFictionKind? FictionKind, JsonObject Rule);

    private sealed class Segment
    {
        internal required JsonElement Anchor { get; init; }

        internal List<JsonElement> Steps { get; } = [];

        internal string? SavedAs { get; set; }
    }

    private static string FactName(string goldenName) => "asset.dates." + goldenName;

    /// <summary>Writes <paramref name="scenario"/> as the formula of one DeadlineFamily trigger member; throws <see cref="NotSupportedException"/> when the rule grammar cannot express it.</summary>
    internal static Mapped Map(GoldenScenario scenario)
    {
        var segments = new List<Segment>();
        foreach (var step in scenario.Chain.EnumerateArray())
        {
            var op = step.GetProperty("op").GetString()!;
            if (op == "anchor")
            {
                segments.Add(new Segment { Anchor = step, SavedAs = Optional(step, "as") });
                continue;
            }

            if (segments.Count == 0)
            {
                throw new NotSupportedException(scenario.Id + ": the chain does not start with its anchor.");
            }

            segments[^1].Steps.Add(step);
            if (Optional(step, "as") is { } savedAs)
            {
                segments[^1].SavedAs = savedAs;
            }
        }

        var main = segments[^1];
        var saved = segments.Take(segments.Count - 1).ToDictionary(
            s => s.SavedAs ?? throw new NotSupportedException(scenario.Id + ": a segment before the last is not saved, so nothing can read it."),
            s => s,
            StringComparer.Ordinal);

        var dates = new Dictionary<string, FactValue>(StringComparer.Ordinal);
        var actionFacts = new List<(string Name, FactValue Value)>();
        var formula = new JsonArray(DateRef("anchor", main.Anchor, scenario, dates));
        var anchorDate = AnchorDate(main.Anchor, scenario);
        NotificationFictionKind? fictionKind = null;
        var rolled = false;

        foreach (var step in main.Steps)
        {
            var op = step.GetProperty("op").GetString()!;
            switch (op)
            {
                case "plus" or "minus" or "graceAfter":
                    if (step.TryGetProperty("periodFact", out _))
                    {
                        throw new NotSupportedException(scenario.Id + ": a stated period is reserved in v1.");
                    }

                    formula.Add(new JsonObject { ["op"] = op, ["period"] = step.GetProperty("period").GetString() });
                    break;

                case "shiftDays":
                    formula.Add(new JsonObject { ["op"] = op, ["days"] = step.GetProperty("days").GetInt32() });
                    break;

                case "endOfMonth":
                    formula.Add(new JsonObject { ["op"] = op });
                    break;

                case "anniversary":
                    throw new NotSupportedException(scenario.Id + ": " + Anniversary);

                case "cap":
                    formula.Add(Bound("cap", saved, step.GetProperty("ref").GetString()!, scenario, dates));
                    break;

                case "earliestOf" or "latestOf":
                    var refs = step.GetProperty("refs").EnumerateArray().Select(r => r.GetString()!).ToList();
                    if (main.SavedAs is null || !refs.Remove(main.SavedAs))
                    {
                        throw new NotSupportedException(scenario.Id + ": " + op + " does not take the current value, which a rule bound always does.");
                    }

                    foreach (var name in refs)
                    {
                        formula.Add(Bound(op, saved, name, scenario, dates));
                    }

                    break;

                case "notificationFiction":
                    var document = scenario.Dates[step.GetProperty("documentDate").GetString()!];
                    if (document != anchorDate)
                    {
                        throw new NotSupportedException(scenario.Id + ": the fiction's document date is not the formula's anchor date.");
                    }

                    if (Optional(step, "receivedDate") is { } received)
                    {
                        actionFacts.Add(("action.receivedDate", FactValue.OfDate(scenario.Dates[received])));
                    }

                    var calendar = scenario.CalendarRefs.Single(id => GoldenDateCorpus.Calendars.Find(id)!.DefinesNotificationFiction(GoldenDateCorpus.FixtureFictionCode));
                    formula.Add(new JsonObject { ["op"] = op, ["fiction"] = GoldenDateCorpus.FixtureFictionCode, ["calendar"] = calendar });
                    fictionKind = step.GetProperty("kind").GetString() switch
                    {
                        "EPO-10-DAY" => NotificationFictionKind.DocumentDatePlusDays,
                        "EPO-7-DAY-EXCESS" => NotificationFictionKind.DocumentDateWithExcessExtension,
                        var other => throw new NotSupportedException(scenario.Id + ": golden fiction kind '" + other + "' is not mapped."),
                    };
                    break;

                case "roll":
                    var mode = step.GetProperty("mode").GetString()!;
                    formula.Add(mode == "none"
                        ? new JsonObject { ["op"] = "roll", ["mode"] = "none" }
                        : new JsonObject { ["op"] = "roll", ["mode"] = mode, ["calendar"] = step.GetProperty("calendar").GetString() });
                    rolled = true;
                    break;

                default:
                    throw new NotSupportedException(scenario.Id + ": the operator '" + op + "' has no rule formula form.");
            }
        }

        if (!rolled)
        {
            // No roll in the chain: the corpus says the rolled date is the computed one, which is a roll of mode none.
            formula.Add(new JsonObject { ["op"] = "roll", ["mode"] = "none" });
        }

        var rule = Variant(ExampleRule("rule.valid.deadline-family.json"), "XX-GOLDEN-PARITY", r =>
        {
            r["slot"] = "XX-GOLDEN-PARITY";
            r["scope"] = JsonNode.Parse("""{ "offices": ["ANY"], "ipTypes": ["PATENT"] }""");
            r["match"] = new JsonObject { ["trigger"] = Trigger, ["tests"] = new JsonArray() };
            r.Remove("blockClosingActions");
            r["members"] = new JsonArray(new JsonObject
            {
                ["key"] = "due",
                ["taskType"] = "XX.GOLDEN.DUE",
                ["class"] = "Mandatory",
                ["closureGroup"] = "WORK",
                ["closeMode"] = "quick",
                ["activation"] = new JsonObject { ["on"] = "trigger" },
                ["gate"] = "Auto",
                ["formula"] = formula,
            });
        });

        var baseDate = scenario.Dates.TryGetValue("actionBaseDate", out var given) && given is { } d ? d : new LocalDate(2026, 1, 1);
        var facts = Facts([("asset.office.st3Code", FactValue.OfText("US")), ("asset.ipType", FactValue.OfText("PATENT")), .. dates.Select(kv => (kv.Key, kv.Value))]);
        var context = new EvaluationContext
        {
            Action = Action(Trigger, baseDate, "golden-" + scenario.Id, Facts(actionFacts)),
            Facts = facts,
            Rules = [Compile(rule)],
            Calendars = GoldenDateCorpus.Calendars,
            Settings = new EvaluationSettings { EngineVersion = "golden-parity" },
            AsOf = baseDate,
            CalendarKnownAt = scenario.CalendarKnownAt ?? KnownAt,
        };
        return new Mapped(context, fictionKind, rule);
    }

    private static JsonObject Bound(string op, IReadOnlyDictionary<string, Segment> saved, string name, GoldenScenario scenario, Dictionary<string, FactValue> dates)
    {
        if (!saved.TryGetValue(name, out var segment))
        {
            throw new NotSupportedException(scenario.Id + ": " + op + " reads '" + name + "', which no earlier segment saves.");
        }

        var bound = DateRef(op, segment.Anchor, scenario, dates);
        bound["whenNull"] = "cannotEvaluate";
        switch (segment.Steps.Count)
        {
            case 0:
                return bound;
            case 1 when segment.Steps[0].GetProperty("op").GetString() is "plus" or "minus":
                bound["sign"] = segment.Steps[0].GetProperty("op").GetString();
                bound["period"] = segment.Steps[0].GetProperty("period").GetString();
                return bound;
            default:
                throw new NotSupportedException(scenario.Id + ": the saved value '" + name + "' is more than an anchor and one offset, which a bound cannot express.");
        }
    }

    private static JsonObject DateRef(string op, JsonElement anchor, GoldenScenario scenario, Dictionary<string, FactValue> dates)
    {
        if (anchor.TryGetProperty("actionFact", out _))
        {
            throw new NotSupportedException(scenario.Id + ": actionFactDate is reserved in v1.");
        }

        if (anchor.TryGetProperty("firstNonEmpty", out var names))
        {
            var list = names.EnumerateArray().Select(n => n.GetString()!).ToList();
            if (list.Count != 2)
            {
                throw new NotSupportedException(scenario.Id + ": a rule's firstNonEmpty reads two facts.");
            }

            foreach (var name in list)
            {
                dates[FactName(name)] = FactValue.OfDate(scenario.Dates[name]);
            }

            return new JsonObject { ["op"] = op, ["kind"] = "firstNonEmpty", ["fact"] = FactName(list[0]), ["orElse"] = FactName(list[1]) };
        }

        var from = anchor.GetProperty("from").GetString()!;
        if (from == "actionBaseDate")
        {
            return new JsonObject { ["op"] = op, ["kind"] = "actionBaseDate" };
        }

        dates[FactName(from)] = FactValue.OfDate(scenario.Dates[from]);
        return new JsonObject { ["op"] = op, ["kind"] = "assetDate", ["fact"] = FactName(from) };
    }

    private static LocalDate? AnchorDate(JsonElement anchor, GoldenScenario scenario) =>
        anchor.TryGetProperty("from", out var from) ? scenario.Dates[from.GetString()!]
        : anchor.TryGetProperty("firstNonEmpty", out var names) ? names.EnumerateArray().Select(n => scenario.Dates[n.GetString()!]).FirstOrDefault(d => d is not null)
        : null;

    private static string? Optional(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
