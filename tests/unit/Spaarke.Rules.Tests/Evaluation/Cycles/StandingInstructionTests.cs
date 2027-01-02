using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>
/// Task 405f (IP fact contract 1.6.0 section 1.12): the planner applies to every period the instruction of the level that covers it, with that
/// level's service start date, as the IP module does, and the renewal says which instruction that was.
/// </summary>
public sealed class StandingInstructionTests
{
    private const string Below = "asset.renewalInstruction.belowFromPeriod";

    private static readonly InstructionLevelCases.Period Fourth = new(4, "2026-06-02", new("ASK", "DEFAULT", null, InstructionLevelCases.Undecided));

    // ── the shared cases ────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> CaseIds() => new(InstructionLevelCases.All.Select(c => c.Id));

    [Theory(DisplayName = "405f: every period of the shared case has, through the planner, the expected level, code, service start date and standing, and the daily check expects the same")]
    [MemberData(nameof(CaseIds))]
    public void SharedCase(string id) => Assert.Empty(Wrong(InstructionLevelCases.All.Single(c => c.Id == id)).SelectMany(p => p));

    [Fact(DisplayName = "405f: the shared table is not empty, and every case and period it holds is run")]
    public void TheWholeTableIsRun()
    {
        var table = JsonNode.Parse(InstructionLevelCases.Text)!["cases"]!.AsArray();
        var periods = table.Sum(c => c!["periods"]!.AsArray().Count);

        Assert.NotEmpty(table);
        Assert.All(table, c => Assert.NotEmpty(c!["periods"]!.AsArray()));
        Assert.Equal(table.Count, InstructionLevelCases.All.Count);
        Assert.Equal(periods, InstructionLevelCases.All.Sum(c => Wrong(c).Count()));
    }

    /// <summary>What each period of the case gets wrong, one entry a period, empty when nothing.</summary>
    private static IEnumerable<IReadOnlyList<string>> Wrong(InstructionLevelCases.Case c)
    {
        foreach (var period in c.Periods)
        {
            var wrong = new List<string>();
            void Check(string what, object? expected, object? actual)
            {
                if (!Equals(expected, actual))
                {
                    wrong.Add($"{c.Id} period {period.Number}: {what} is {actual ?? "none"}, expected {expected ?? "none"}");
                }
            }

            var (rule, expected) = (InstructionLevelCases.Rule(period), period.Expected);
            var context = InstructionLevelCases.Context(rule, InstructionLevelCases.Facts(c.ExpectedDocument, period), period);
            var plan = Evaluator.Evaluate(context);
            var raise = Assert.Single(plan.Intents.OfType<RaiseRenewalIntent>());
            Check("the period", period.Number, raise.PeriodNumber);
            Check("the due date", InstructionLevelCases.DueOf(period), raise.DueDate);

            // The level, its code and its date, from the planner; the level is the member of the document the planner stopped at.
            var probe = PlannerProbe.Plan(context, context.Rules[0].Document.Cycle!);
            Check("the level", expected.Source, InstructionLevelCases.Node(c.ExpectedDocument, probe.LevelCodeFact)?.GetProperty("source").GetString() ?? "DEFAULT");
            Check("the code", expected.Code, probe.Code);
            Check("the service start date", expected.ServiceStartDate, probe.ServiceStart is { } start ? Iso(start) : null);

            // What the plan says and does. A row with no due date is the one state no plan can show, because the engine dates every period it raises:
            // there the planner's rule is asked directly.
            // UNKNOWN (fact contract 1.7.0) decides nothing: planned as for ASK, with one finding that names the fact and the code.
            var unknown = expected.Code == "UNKNOWN";
            Check("StandingDecision", expected.Code == "ASK" || unknown ? "NONE" : expected.Code, raise.StandingDecision);
            Check("the diagnostics", unknown ? 1 : 0, plan.Diagnostics.Count);
            Check("the finding of an unknown code", unknown, plan.Diagnostics.Any(d => d.Kind == PlanDiagnosticKind.ContentDefect && d.MemberKey == "period:" + period.Number
                && d.Message.Contains("'UNKNOWN' (" + probe.LevelCodeFact + ")", StringComparison.Ordinal)));
            var decided = expected.Standing != InstructionLevelCases.Undecided;
            if (period.DueDate is null)
            {
                Check("decided with no due date", decided, probe.Decides(null));
            }
            else
            {
                Check("the Tasks", string.Join(" ", expected.Standing switch
                {
                    "DO_NOT_RENEW" => ["do-not-pay:DoNotPayRecord", "due:OpenTasks"],
                    "PAY_AUTO" => ["due:"],
                    _ => new[] { "instruction:", "due:" },
                }), string.Join(" ", plan.Intents.OfType<CreateTaskIntent>().Select(t => t.MemberKey.Split('/')[1] + ":" + t.Alternative)));
            }

            // The daily check expects the same period, date, Tasks and decision.
            var check = Assert.Single(ExpectedRenewal.For(InstructionLevelCases.CheckContext(context)));
            Check("the check's period", raise.PeriodNumber, check.Period);
            Check("the check's due date", raise.DueDate, check.DueDate);
            Check("the check's decision", raise.StandingDecision, check.StandingDecision);
            Check("what the instruction decides for the check", (period.DueDate is null ? probe.Decides(raise.DueDate) : decided) ? expected.Code : "NONE", check.InstructionDecides);
            Check("the check's Tasks", string.Join(" ", plan.Intents.OfType<CreateTaskIntent>().Select(t => t.MemberKey)), string.Join(" ", check.Tasks.Select(t => t.MemberKey)));
            yield return wrong;
        }
    }

    // ── StandingDecision ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "405f: StandingDecision is the resolved instruction code, whatever became of it, and NONE when there is none; never absent")]
    [InlineData("PAY_AUTO", null, "ENGINE_MANAGED", "PAY_AUTO", false)]
    [InlineData("PAY_AUTO", "2099-01-01", "ENGINE_MANAGED", "PAY_AUTO", true)] // before its service start: somebody is asked, and it is still the instruction
    [InlineData("DO_NOT_RENEW", null, "ENGINE_MANAGED", "DO_NOT_RENEW", false)]
    [InlineData("DO_NOT_RENEW", "2099-01-01", "ENGINE_MANAGED", "DO_NOT_RENEW", false)]
    [InlineData("PAID_OTHER_CHANNEL", null, "ENGINE_MANAGED", "PAID_OTHER_CHANNEL", true)]
    [InlineData("ASK", null, "ENGINE_MANAGED", "NONE", true)]
    [InlineData("ASK_LATER", null, "ENGINE_MANAGED", "NONE", true)] // a code the engine does not know reads as ASK
    [InlineData("pay_auto", null, "ENGINE_MANAGED", "NONE", true)]
    [InlineData("PAY_AUTO", null, "MONITOR_ONLY", "NONE", false)]
    [InlineData("DO_NOT_RENEW", null, "MONITOR_ONLY", "NONE", false)]
    public void StandingDecision_Values(string code, string? serviceStart, string scope, string expected, bool asked)
    {
        var plan = Plan(Level(code, null, serviceStart), scope);

        Assert.Equal(expected, Raise(plan).StandingDecision);
        Assert.Equal(asked, plan.Intents.Any(i => i.MemberKey == "period:4/instruction"));
        Assert.Equal(expected == "DO_NOT_RENEW", plan.Intents.Any(i => i.MemberKey == "period:4/do-not-pay"));
        Assert.Contains("\"standingDecision\":\"" + expected + "\"", Json(plan), StringComparison.Ordinal);
        Assert.Contains("StandingDecision = " + expected, Raise(plan).ToString(), StringComparison.Ordinal);
        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(PlanJson.Parse(Json(plan))));
    }

    [Theory(DisplayName = "405o: what the instruction decides of a period is the planner's own answer: Pay automatically from its service start on, Do not renew always, and nothing for every other code and for Monitor only")]
    [InlineData("PAY_AUTO", null, "ENGINE_MANAGED", "PAY_AUTO")]
    [InlineData("PAY_AUTO", "2020-01-01", "ENGINE_MANAGED", "PAY_AUTO")]
    [InlineData("PAY_AUTO", "2099-01-01", "ENGINE_MANAGED", "NONE")]
    [InlineData("DO_NOT_RENEW", null, "ENGINE_MANAGED", "DO_NOT_RENEW")]
    [InlineData("DO_NOT_RENEW", "2099-01-01", "ENGINE_MANAGED", "DO_NOT_RENEW")]
    [InlineData("PAID_OTHER_CHANNEL", null, "ENGINE_MANAGED", "NONE")]
    [InlineData("ASK", null, "ENGINE_MANAGED", "NONE")]
    [InlineData("ASK_LATER", null, "ENGINE_MANAGED", "NONE")]
    [InlineData("PAY_AUTO", null, "MONITOR_ONLY", "NONE")]
    [InlineData("DO_NOT_RENEW", null, "MONITOR_ONLY", "NONE")]
    public void WhatTheInstructionDecides(string code, string? serviceStart, string scope, string expected)
    {
        foreach (var asks in new[] { true, false })
        {
            var rule = InstructionLevelCases.Rule(Fourth);
            var context = ContextOf(Level(code, null, serviceStart), scope, asks ? rule : AsksNobody(rule));

            Assert.Equal(expected, Assert.Single(ExpectedRenewal.For(InstructionLevelCases.CheckContext(context))).InstructionDecides);
            Assert.Equal(expected, InstructionWalk.DecisionOf(Raise(PlanJson.Parse(Json(Evaluator.Evaluate(context)))))); // and of the plan as it is stored
        }
    }

    [Fact(DisplayName = "405f: an unknown code holds its level, so the levels below it are not asked")]
    public void AnUnknownCode_HoldsItsLevel()
    {
        Assert.Equal("NONE", Raise(Plan(Level("ASK_LATER", 4, null, Level("DO_NOT_RENEW")))).StandingDecision);
        Assert.Equal("DO_NOT_RENEW", Raise(Plan(Level("ASK_LATER", 5, null, Level("DO_NOT_RENEW")))).StandingDecision);
    }

    [Theory(DisplayName = "405f must-fire: an unknown code in the level that covers the period plans it as for ASK, and says so once for review, with the fact and the code")]
    [InlineData(0, "asset.renewalInstruction.code")]
    [InlineData(1, Below + ".code")]
    [InlineData(2, Below + ".belowFromPeriod.code")]
    public void AnUnknownCode_IsReported(int depth, string fact)
    {
        JsonObject Levels(string code) => depth switch
        {
            0 => Level(code, 4, null, Level("DO_NOT_RENEW")),
            1 => Level("DO_NOT_RENEW", 5, null, Level(code, 2, null, Level("PAY_AUTO"))),
            _ => Level("DO_NOT_RENEW", 6, null, Level("PAY_AUTO", 5, null, Level(code))),
        };

        foreach (var asks in new[] { true, false })
        {
            JsonObject Rule() => asks ? InstructionLevelCases.Rule(Fourth) : AsksNobody(InstructionLevelCases.Rule(Fourth));
            var context = ContextOf(Levels("PAY_ATUO"), rule: Rule());
            var plan = Evaluator.Evaluate(context);

            // The plan of ASK, but for the code in the trace.
            var asked = Plan(Levels("ASK"), rule: Rule());
            Assert.Empty(asked.Diagnostics);
            Assert.Equal("NONE", Raise(plan).StandingDecision);
            Assert.Equal(Json(asked), Json(plan with { Diagnostics = [] }).Replace("PAY_ATUO", "ASK", StringComparison.Ordinal));
            Assert.Equal(asks, plan.Intents.Any(i => i.MemberKey == "period:4/instruction"));

            var diagnostic = Assert.Single(plan.Diagnostics);
            Assert.Equal((PlanDiagnosticKind.ContentDefect, Raise(plan).Rule.RuleKey, "period:4"), (diagnostic.Kind, diagnostic.RuleKey, diagnostic.MemberKey));
            Assert.Contains("'PAY_ATUO' (" + fact + ")", diagnostic.Message, StringComparison.Ordinal);
            Assert.Empty(diagnostic.MissingFacts);
            Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(PlanJson.Parse(Json(plan))));

            // Explained as a planned period to review, not as a reason nothing was decided.
            var text = RuleExplainer.ExplainPlan(plan, _ => ContentAssurance.AuthoredDraft);
            Assert.Contains("Planned, and for review (1):", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Reasons nothing was decided", text, StringComparison.Ordinal);
            Assert.DoesNotContain("No outcome is created for it", text, StringComparison.Ordinal);

            // The daily check: planned, with the diagnostic beside it; never "could not plan".
            var check = Assert.Single(ExpectedRenewal.For(InstructionLevelCases.CheckContext(context)));
            Assert.Equal((ExpectedRenewalStatus.Planned, ExpectedRenewalCodes.Planned, 4, "NONE"), (check.Status, check.Code, check.Period, check.StandingDecision));
            Assert.Equal(diagnostic.Message, Assert.Single(check.Review).Message);
            Assert.Equal(plan.Intents.OfType<CreateTaskIntent>().Select(t => t.MemberKey), check.Tasks.Select(t => t.MemberKey));
        }
    }

    [Fact(DisplayName = "405f must-not-fire: ASK, no level that covers the period, Monitor only, and an unknown code in a level that does not cover it are not reported")]
    public void NothingToReport()
    {
        (JsonObject Levels, string Scope)[] quiet =
        [
            (Level("ASK"), "ENGINE_MANAGED"),
            (Level("DO_NOT_RENEW", 5), "ENGINE_MANAGED"), // no level left: the default
            (Level("PAY_ATUO"), "MONITOR_ONLY"),
            (Level("PAY_ATUO", 5, null, Level("PAY_AUTO")), "ENGINE_MANAGED"), // above the covering level
            (Level("PAY_ATUO", 5), "ENGINE_MANAGED"),
            (Level("PAY_AUTO", 4, null, Level("PAY_ATUO")), "ENGINE_MANAGED"), // below it
        ];
        Assert.All(quiet, q =>
        {
            var context = ContextOf(q.Levels, q.Scope);
            var plan = Evaluator.Evaluate(context);
            Assert.NotEmpty(plan.Intents);
            Assert.Empty(plan.Diagnostics);
            Assert.Empty(Assert.Single(ExpectedRenewal.For(InstructionLevelCases.CheckContext(context))).Review);
        });
    }

    [Fact(DisplayName = "405f: a rule with no instruction Task type resolves the same instruction")]
    public void ARuleThatAsksNobody_SaysTheSame()
    {
        var silent = AsksNobody(InstructionLevelCases.Rule(Fourth));
        foreach (var code in new[] { "PAY_AUTO", "DO_NOT_RENEW", "PAID_OTHER_CHANNEL" })
        {
            Assert.Equal(code, Raise(Plan(Level("ASK", 9, null, Level(code)), rule: silent)).StandingDecision);
        }
    }

    // ── a stored plan ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "405f negative: a plan stored without the field is read with none, keeps its bytes and hash, and has the same intent ids")]
    public void AStoredPlanWithoutTheField_KeepsItsHash()
    {
        var plan = Plan(Level("PAY_AUTO"));
        var node = JsonNode.Parse(Json(plan))!;
        Assert.True(node["intents"]!.AsArray().Single(i => i!["kind"]!.GetValue<string>() == "RaiseRenewal")!.AsObject().Remove("standingDecision"));
        var stored = node.ToJsonString();
        var hash = Spaarke.Rules.Canonical.ContentHash.OfCanonicalBytes(Spaarke.Rules.Canonical.CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(stored)));

        var read = PlanJson.Parse(stored);

        Assert.Null(Raise(read).StandingDecision);
        Assert.Equal(hash, PlanJson.Hash(read));
        Assert.DoesNotContain("standingDecision", Json(read), StringComparison.Ordinal);
        Assert.Equal(plan.Intents.Select(i => (i.IntentId, i.MemberKey)), read.Intents.Select(i => (i.IntentId, i.MemberKey)));
    }

    [Theory(DisplayName = "405f negative: a value that is not one of the four, or an explicit null, is refused at its place")]
    [InlineData("\"ASK\"")]
    [InlineData("\"none\"")]
    [InlineData("\"\"")]
    [InlineData("null")]
    [InlineData("1")]
    public void AnUnknownValue_IsRefused(string value)
    {
        var json = Json(Plan(Level("PAY_AUTO"))).Replace("\"standingDecision\":\"PAY_AUTO\"", "\"standingDecision\":" + value, StringComparison.Ordinal);

        Assert.False(PlanJson.TryParse(json, out _, out var error));
        Assert.Equal("/intents/0/standingDecision", error!.Pointer);
    }

    // ── missing facts ───────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "405f negative: a level the period needs and the document does not hold is a missing fact by name, with no plan")]
    [InlineData(1, Below)]
    [InlineData(2, Below + ".belowFromPeriod")]
    public void ANeededLevelThatIsAbsent_IsMissing(int depth, string missing)
    {
        var levels = depth == 1 ? Level("DO_NOT_RENEW", 5) : Level("DO_NOT_RENEW", 6, null, Level("PAY_AUTO", 5));
        Innermost(levels).Remove("belowFromPeriod");

        var plan = Plan(levels);

        Assert.Empty(plan.Intents);
        var diagnostic = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.MissingFact, diagnostic.Kind);
        Assert.Equal([missing], diagnostic.MissingFacts);

        // The daily check: could not plan, with the same fact. Never "nothing due".
        var check = Assert.Single(ExpectedRenewal.For(InstructionLevelCases.CheckContext(ContextOf(levels))));
        Assert.Equal((ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.MissingFact), (check.Status, check.Code));
        Assert.Equal([missing], check.MissingFacts);
        Assert.Null(check.StandingDecision);
    }

    [Theory(DisplayName = "405f negative: a member of a needed level that is absent is a missing fact by name; the service start date only for PAY_AUTO")]
    [InlineData("PAY_AUTO", "fromPeriod", true)]
    [InlineData("PAY_AUTO", "serviceStartDate", true)]
    [InlineData("DO_NOT_RENEW", "serviceStartDate", false)]
    [InlineData("ASK", "serviceStartDate", false)]
    [InlineData("PAID_OTHER_CHANNEL", "serviceStartDate", false)]
    public void AMemberOfANeededLevelThatIsAbsent(string code, string member, bool isMissing)
    {
        foreach (var nested in new[] { false, true })
        {
            var levels = nested ? Level("ASK", 5, null, Level(code)) : Level(code);
            Assert.True(Innermost(levels).Remove(member));

            var plan = Plan(levels);

            if (isMissing)
            {
                Assert.Empty(plan.Intents);
                Assert.Equal([(nested ? Below : "asset.renewalInstruction") + "." + member], Assert.Single(plan.Diagnostics).MissingFacts);
            }
            else
            {
                Assert.Empty(plan.Diagnostics);
                Assert.NotEmpty(plan.Intents);
            }
        }
    }

    [Fact(DisplayName = "405f negative: a level the period does not need changes nothing, absent or present, whatever it says")]
    public void ALevelThatIsNotNeeded_ChangesNothing()
    {
        foreach (var from in new int?[] { null, 1, 4 })
        {
            var absent = Level("PAY_AUTO", from);
            absent.Remove("belowFromPeriod");
            var expected = Json(Plan(absent));

            Assert.Contains("RaiseRenewal", expected, StringComparison.Ordinal);
            Assert.Equal(expected, Json(Plan(Level("PAY_AUTO", from))));
            Assert.Equal(expected, Json(Plan(Level("PAY_AUTO", from, null, Level("DO_NOT_RENEW", 2, "2099-01-01")))));
        }
    }

    [Fact(DisplayName = "405f: a right with nothing to plan is said so, also when a lower level is absent: no period, no level needed")]
    public void NoPeriod_NeedsNoLevel()
    {
        var levels = Level("DO_NOT_RENEW", 5);
        levels.Remove("belowFromPeriod");
        var context = ContextOf(levels, change: facts => [
            ("asset.renewal.openPeriodNumber", FactValue.Null), ("asset.renewal.lastRecordedPeriod", FactValue.OfInteger(3)), ("asset.renewal.lastPaidPeriod", FactValue.OfInteger(2))]);

        Assert.Equal(PlanDiagnosticKind.Abandoned, Assert.Single(Evaluator.Evaluate(context).Diagnostics).Kind);
    }

    // ── do not renew from a lower level; the trace ──────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "405f: Do not renew from a lower level gives the two alternatives of task 405c; from a level that does not cover the period, neither")]
    public void DoNotRenew_FromALowerLevel()
    {
        foreach (var levels in new[] { Level("PAY_AUTO", 5, null, Level("DO_NOT_RENEW")), Level("PAY_AUTO", 9, null, Level("ASK", 5, null, Level("DO_NOT_RENEW", 4))) })
        {
            var plan = Plan(levels);
            Assert.Equal(
                [("period:4/do-not-pay", (PlanAlternative?)PlanAlternative.DoNotPayRecord, (ContentCompletionOutcome?)ContentCompletionOutcome.Abandoned), ("period:4/due", PlanAlternative.OpenTasks, null)],
                plan.Intents.OfType<CreateTaskIntent>().Select(t => (t.MemberKey, t.Alternative, t.ClosedOutcome)));
        }

        foreach (var levels in new[] { Level("DO_NOT_RENEW", 5), Level("PAY_AUTO", 4, null, Level("DO_NOT_RENEW")), Level("ASK", 9, null, Level("DO_NOT_RENEW", 5, null, Level("PAY_AUTO"))) })
        {
            Assert.All(Plan(levels).Intents.OfType<CreateTaskIntent>(), t => Assert.Equal((null, null), (t.Alternative, t.ClosedOutcome)));
        }
    }

    [Fact(DisplayName = "405f: the trace names the levels down to the covering one, and its service start date only where that date was compared")]
    public void TheTrace_NamesWhatDecided()
    {
        static List<string> Traced(JsonObject levels, bool asks = true, string scope = "ENGINE_MANAGED") => TracedOf(Plan(levels, scope, RuleOf(asks)));

        Assert.Equal(["code=PAY_AUTO", "fromPeriod=null", "source=RIGHT"], Traced(Level("PAY_AUTO")));
        Assert.Equal(["code=PAY_AUTO", "fromPeriod=null", "source=RIGHT", "serviceStartDate=2099-01-01"], Traced(Level("PAY_AUTO", null, "2099-01-01")));
        Assert.Equal(["code=ASK", "fromPeriod=null", "source=RIGHT"], Traced(Level("ASK", null, "2099-01-01")));
        Assert.Equal(["code=ASK", "fromPeriod=5", "source=RIGHT", "belowFromPeriod=null"], Traced(Level("ASK", 5)));
        Assert.Equal(
            ["code=ASK", "fromPeriod=5", "source=RIGHT", "belowFromPeriod.code=PAY_AUTO", "belowFromPeriod.fromPeriod=2", "belowFromPeriod.source=RIGHT", "belowFromPeriod.serviceStartDate=2020-01-01"],
            Traced(Level("ASK", 5, "2099-01-01", Level("PAY_AUTO", 2, "2020-01-01"))));

        // A rule that asks nobody says the same for every instruction that is not NONE.
        Assert.Equal(
            ["code=PAY_AUTO", "fromPeriod=5", "source=RIGHT", "belowFromPeriod.code=PAY_AUTO", "belowFromPeriod.fromPeriod=null", "belowFromPeriod.source=RIGHT", "belowFromPeriod.serviceStartDate=2099-01-01"],
            Traced(Level("PAY_AUTO", 5, null, Level("PAY_AUTO", null, "2099-01-01")), asks: false));
        Assert.Equal(["code=PAY_AUTO", "fromPeriod=5", "source=RIGHT", "belowFromPeriod.code=DO_NOT_RENEW", "belowFromPeriod.fromPeriod=null", "belowFromPeriod.source=RIGHT"], Traced(Level("PAY_AUTO", 5, null, Level("DO_NOT_RENEW", null, "2099-01-01")), asks: false));
        Assert.Empty(Traced(Level("DO_NOT_RENEW"), scope: "MONITOR_ONLY"));
    }

    [Theory(DisplayName = "405f: a plan with an instruction that is not NONE names the level it rests on, whether or not the rule asks somebody; its Tasks and dates do not depend on that level")]
    [InlineData("PAY_AUTO", true)]
    [InlineData("PAY_AUTO", false)]
    [InlineData("PAID_OTHER_CHANNEL", true)]
    [InlineData("PAID_OTHER_CHANNEL", false)]
    [InlineData("DO_NOT_RENEW", true)]
    [InlineData("DO_NOT_RENEW", false)]
    public void TheLevelItRestsOn_IsNamed(string code, bool asks)
    {
        var own = Plan(Level(code), rule: RuleOf(asks));
        var family = Plan(Level("ASK", 5, null, Level(code)), rule: RuleOf(asks));

        Assert.Equal(["code=" + code, "fromPeriod=null", "source=RIGHT"], TracedOf(own));
        Assert.Equal(["code=ASK", "fromPeriod=5", "source=RIGHT", "belowFromPeriod.code=" + code, "belowFromPeriod.fromPeriod=null", "belowFromPeriod.source=RIGHT"], TracedOf(family));
        Assert.NotEqual(PlanJson.Hash(own), PlanJson.Hash(family));
        Assert.Equal(WithoutInstructionFacts(own), WithoutInstructionFacts(family));
        Assert.Equal((code, code), (Raise(own).StandingDecision, Raise(family).StandingDecision));
    }

    [Theory(DisplayName = "405f must-not-fire: a rule that asks nobody names no level when the instruction is NONE")]
    [InlineData("ASK", null, "ENGINE_MANAGED")]
    [InlineData("ASK", "2099-01-01", "ENGINE_MANAGED")]
    [InlineData("ASK_LATER", "2099-01-01", "ENGINE_MANAGED")] // a code the engine does not know: named by its diagnostic
    [InlineData("PAY_AUTO", "2099-01-01", "MONITOR_ONLY")]
    public void None_NamesNoLevel(string code, string? serviceStart, string scope)
    {
        var plan = Plan(Level(code, null, serviceStart), scope, RuleOf(asks: false));

        Assert.Equal("NONE", Raise(plan).StandingDecision);
        Assert.Empty(TracedOf(plan));
        Assert.Contains("\n  No standing instruction decides this period\n", Explained(plan), StringComparison.Ordinal);
        Assert.DoesNotContain("service start", Explained(plan), StringComparison.Ordinal);
    }

    [Theory(DisplayName = "405f: Pay automatically names the service start it was compared with, and the text says it when the period is due before it, as rolled; the date itself is in service")]
    [InlineData("2026-06-02", "2026-06-03", "3 Jun 2026")]
    [InlineData("2026-06-02", "2099-01-01", "1 Jan 2099")]
    [InlineData("2026-06-02", "2026-06-02", null)]
    [InlineData("2026-06-02", "2026-06-01", null)]
    [InlineData("2026-06-02", null, null)]
    [InlineData("2026-06-08", "2026-06-09", "9 Jun 2026")] // due Saturday 6 June, rolled to Monday 8 June
    [InlineData("2026-06-08", "2026-06-08", null)]
    [InlineData("2026-06-08", "2026-06-07", null)] // between the computed and the rolled date
    public void PayAuto_SaysItsServiceStart(string due, string? serviceStart, string? said)
    {
        var period = Fourth with { DueDate = due };
        foreach (var asks in new[] { true, false })
        {
            var rule = InstructionLevelCases.Rule(period);
            var context = InstructionLevelCases.Context(
                asks ? rule : AsksNobody(rule), InstructionLevelCases.Facts(Element(Level("ASK", 5, "2020-01-01", Level("PAY_AUTO", null, serviceStart))), period), period);
            var plan = Evaluator.Evaluate(context);

            string[] start = serviceStart is null ? [] : ["belowFromPeriod.serviceStartDate=" + serviceStart];
            Assert.Equal(["code=ASK", "fromPeriod=5", "source=RIGHT", "belowFromPeriod.code=PAY_AUTO", "belowFromPeriod.fromPeriod=null", "belowFromPeriod.source=RIGHT", .. start], TracedOf(plan));

            var line = "\n  Standing instruction for this period: pay automatically" + (said is null ? string.Empty : ", from service start " + said) + "\n";
            Assert.Contains(line, Explained(plan), StringComparison.Ordinal);
            Assert.Equal(asks && said is not null, plan.Intents.Any(i => i.MemberKey == "period:4/instruction")); // the text and the Tasks agree
        }
    }

    [Fact(DisplayName = "405f: only Pay automatically says a service start; an instruction that is not known says none, whatever the trace holds")]
    public void OnlyPayAuto_SaysAServiceStart()
    {
        var raise = Raise(Plan(Level("PAY_AUTO", null, "2099-01-01")));
        Assert.Contains(raise.Trace.Facts, f => f.Name.EndsWith(".serviceStartDate", StringComparison.Ordinal));
        string Text(string? decision) => RuleExplainer.ExplainIntent(raise with { StandingDecision = decision }, ContentAssurance.AuthoredDraft, null);

        Assert.Contains("from service start 1 Jan 2099", Text("PAY_AUTO"), StringComparison.Ordinal);
        Assert.All(new[] { "DO_NOT_RENEW", "PAID_OTHER_CHANNEL", "NONE", null }, decision => Assert.DoesNotContain("from service start", Text(decision), StringComparison.Ordinal));
        Assert.Contains("Standing instruction for this period: not known", Text(null), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405f: the plan hash tells the levels and the service starts of Pay automatically apart, also for a rule that asks nobody")]
    public void TheHashTellsThemApart()
    {
        JsonObject[] levels = [Level("PAY_AUTO"), Level("ASK", 5, null, Level("PAY_AUTO")), Level("PAY_AUTO", null, "2099-01-01"), Level("PAY_AUTO", null, "2020-01-01")];

        Assert.Equal(4, levels.Select(l => PlanJson.Hash(Plan(l, rule: RuleOf(asks: false)))).Distinct().Count());
    }

    [Fact(DisplayName = "405f: a stored plan that names a lower level and its service start is read with its own bytes and hash, and says both")]
    public void AStoredPlanWithALowerLevel_IsRead()
    {
        string Stored(string extension) => File.ReadAllText(RepoPath("tests", "fixtures", "rules-plans", "405f-pay-auto-lower-level" + extension));

        var plan = PlanJson.Parse(Stored(".json"));

        Assert.Equal(Stored(".json"), Json(plan));
        Assert.Equal(Stored(".hash").Trim(), PlanJson.Hash(plan));
        Assert.Equal(
            ["code=ASK", "fromPeriod=5", "belowFromPeriod.code=PAY_AUTO", "belowFromPeriod.fromPeriod=2", "belowFromPeriod.serviceStartDate=2099-01-01"],
            TracedOf(plan));
        Assert.Contains("pay automatically, from service start 1 Jan 2099", Explained(plan), StringComparison.Ordinal);
    }

    // ── a period that pays several terms; a diagnostic of something else ────────────────────────────────────────────

    [Fact(DisplayName = "405f: a period that pays several terms has the instruction of its first term")]
    public void ABlock_HasTheInstructionOfItsFirstTerm()
    {
        foreach (var from in new[] { 4, 5, 6, 7 })
        {
            var rule = InstructionLevelCases.Rule(Fourth);
            rule["cycle"]!["termsPerBlock"] = 3; // terms 1-3, 4-6, ...
            var context = ContextOf(Level("DO_NOT_RENEW", from, null, Level("PAY_AUTO")), rule: rule);
            var raise = Raise(Evaluator.Evaluate(context));

            Assert.Equal((4, 6), (raise.PeriodNumber, raise.ThroughPeriodNumber));
            Assert.Equal(from == 4 ? "DO_NOT_RENEW" : "PAY_AUTO", raise.StandingDecision);
            Assert.Equal(raise.StandingDecision, Assert.Single(ExpectedRenewal.For(InstructionLevelCases.CheckContext(context))).StandingDecision);
        }
    }

    [Fact(DisplayName = "405f must-not-fire: a diagnostic of another rule, or of another member, is not beside this period: not in the daily check's Review, and in the text a reason nothing was decided")]
    public void ADiagnosticOfSomethingElse_IsNotOfThisPeriod()
    {
        var plan = Plan(Level("PAY_ATUO"));
        var own = Assert.Single(plan.Diagnostics);
        PlanDiagnostic[] others =
        [
            own with { RuleKey = "ANOTHER-RULE", Message = "of another rule" },
            own with { MemberKey = "period:5", Message = "of another member" },
            own with { MemberKey = null, Message = "of the rule" },
            own with { RuleKey = null, Message = "of no rule" },
        ];

        Assert.Equal([own], PlannerProbe.ExpectedOf(plan with { Diagnostics = [own] }).Review);
        foreach (var other in others)
        {
            var both = plan with { Diagnostics = [other, own] };
            Assert.Equal([own], PlannerProbe.ExpectedOf(both).Review);

            var text = RuleExplainer.ExplainPlan(both, _ => ContentAssurance.AuthoredDraft);
            var (nothing, review) = (text.IndexOf("Reasons nothing was decided (1):", StringComparison.Ordinal), text.IndexOf("Planned, and for review (1):", StringComparison.Ordinal));
            Assert.InRange(text.IndexOf(other.Message + " No outcome is created for it.", StringComparison.Ordinal), nothing, review);
            Assert.True(text.IndexOf("'PAY_ATUO'", review, StringComparison.Ordinal) > review);
        }
    }

    // ── parameter 14b, behind its refusal ───────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "405f (P14b): past its refusal, the flag compares the covering level's date with the rolled due date, and Do not renew goes first")]
    [InlineData("ASK", "2026-06-09", true, "NONE")] // due Saturday 6 June, rolled to Monday 8 June
    [InlineData("ASK", "2026-06-08", false, "NONE")]
    [InlineData("ASK", "2026-06-07", false, "NONE")] // between the computed and the rolled date
    [InlineData("ASK", null, false, "NONE")]
    [InlineData("PAY_AUTO", "2026-06-09", true, "PAY_AUTO")]
    [InlineData("PAY_AUTO", "2026-06-07", false, "PAY_AUTO")]
    [InlineData("PAID_OTHER_CHANNEL", "2026-06-09", true, "PAID_OTHER_CHANNEL")]
    [InlineData("DO_NOT_RENEW", "2026-06-09", false, "DO_NOT_RENEW")]
    public void ServiceStartFlag_PastItsRefusal(string code, string? serviceStart, bool paidElsewhere, string decision)
    {
        var period = Fourth with { DueDate = "2026-06-08" };
        var rule = InstructionLevelCases.Rule(period);
        rule["cycle"]!["paidOtherChannelBeforeServiceStart"] = true;

        // The first level holds the opposite date, so using it for the level below gives the opposite answer.
        var opposite = paidElsewhere ? "2020-01-01" : "2099-01-01";
        var levels = Level("ASK", 5, opposite, Level(code, null, serviceStart));
        var context = InstructionLevelCases.Context(rule, InstructionLevelCases.Facts(Element(levels), period), period);
        var cycle = context.Rules[0].Document.Cycle!;

        // The refusal stands: the rule plans nothing.
        Assert.Equal("Defect", PlannerProbe.Plan(context, cycle).Kind);
        Assert.Empty(Evaluator.Evaluate(context).Intents);

        var probe = PlannerProbe.PlanAccepted(context, cycle);
        Assert.Equal("Planned", probe.Kind);
        Assert.Equal((paidElsewhere, decision), (probe.PaidOtherChannel, probe.StandingDecision));
        Assert.Equal(code == "DO_NOT_RENEW", probe.DoNotRenew);
        Assert.False(paidElsewhere && probe.InstructionTask);
        Assert.Equal(paidElsewhere || (code == "PAY_AUTO" && serviceStart is not null), probe.Traced.Contains(Below + ".serviceStartDate"));

        // Needed for every code when the flag is set, so never guessed when it is absent.
        Assert.True(Innermost(levels).Remove("serviceStartDate"));
        var absent = PlannerProbe.PlanAccepted(InstructionLevelCases.Context(rule, InstructionLevelCases.Facts(Element(levels), period), period), cycle);
        Assert.Equal("Missing", absent.Kind);
        Assert.Equal([Below + ".serviceStartDate"], absent.Missing);
    }

    // ── a level that ends the walk (task 405ap, S2) ─────────────────────────────────────────────────────────────────

    private const string Sentence = "An instruction from a related record was not applied to this period, because the years may be counted differently there. "
        + "If nobody has decided yet, please decide for this period.";

    private static InstructionLevelCases.Period At(int period) => Fourth with { Number = period };

    /// <summary>The evaluation of <paramref name="period"/>, due 2026-06-02, under these levels, for a rule with an instruction Task or without one.</summary>
    private static EvaluationContext ContextAt(int period, JsonObject levels, bool asks = true, string scope = "ENGINE_MANAGED")
    {
        var rule = InstructionLevelCases.Rule(At(period));
        return InstructionLevelCases.Context(asks ? rule : AsksNobody(rule), InstructionLevelCases.Facts(Element(levels), At(period), scope), At(period));
    }

    private static OutcomePlan PlanAt(int period, JsonObject levels, bool asks = true, string scope = "ENGINE_MANAGED") => Evaluator.Evaluate(ContextAt(period, levels, asks, scope));

    /// <summary>The plan of a period nobody decided: NONE, not paid by another channel, and its ordinary open Tasks.</summary>
    private static void IsOrdinary(OutcomePlan plan, int period, bool asks = true)
    {
        Assert.Empty(plan.Diagnostics);
        Assert.Equal((period, "NONE", (bool?)null), (Raise(plan).PeriodNumber, Raise(plan).StandingDecision, Raise(plan).PaidOtherChannel));
        Assert.Equal(asks ? [$"period:{period}/instruction", $"period:{period}/due"] : [$"period:{period}/due"], plan.Intents.OfType<CreateTaskIntent>().Select(t => t.MemberKey));
        Assert.All(plan.Intents.OfType<CreateTaskIntent>(), t => Assert.Equal((null, null), (t.Alternative, t.ClosedOutcome)));
        Assert.DoesNotContain(plan.Intents.SelectMany(i => i.Trace.Facts), fact => fact.Name.EndsWith(".serviceStartDate", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "405ap: the sentence is the one a person is told, word for word")]
    public void TheSentence_IsExact() => Assert.Equal(Sentence, InstructionWalk.NotAppliedText);

    [Theory(DisplayName = "405ap must-fire: a parent or family level that starts after period 1 decides no period, before its number or from it on, whatever its code: NONE and the ordinary open Tasks; the family below it is not read")]
    [InlineData("DO_NOT_RENEW")]
    [InlineData("PAY_AUTO")]
    [InlineData("PAID_OTHER_CHANNEL")]
    [InlineData("ASK")]
    public void ANumberedRelatedLevel_EndsTheWalk(string code)
    {
        foreach (var period in new[] { 5, 10 })
        {
            foreach (var asks in new[] { true, false })
            {
                // An un-numbered family instruction behind the parent's; and the same when the document does not hold that level at all.
                var parent = Level(code, 10, "2099-01-01", Level("DO_NOT_RENEW", source: "FAMILY"), "PARENT");
                var withoutFamily = Level(code, 10, null, null, "PARENT");
                withoutFamily.Remove("belowFromPeriod");
                withoutFamily.Remove("serviceStartDate");
                foreach (var levels in new[] { parent, withoutFamily, Level(code, 10, "2099-01-01", source: "FAMILY") })
                {
                    var plan = PlanAt(period, levels, asks);

                    IsOrdinary(plan, period, asks);
                    Assert.Equal(["code=" + code, "fromPeriod=10", "source=" + levels["source"]], TracedOf(plan));
                }
            }
        }
    }

    [Theory(DisplayName = "405ap must-fire: the same below the right's own level that starts later: the walk reaches the parent or the family and ends there")]
    [InlineData("PARENT", "belowFromPeriod.")]
    [InlineData("FAMILY", "belowFromPeriod.belowFromPeriod.")]
    public void ANumberedLowerLevel_EndsTheWalk(string source, string prefix)
    {
        var numbered = Level("DO_NOT_RENEW", 2, null, source == "PARENT" ? Level("PAY_AUTO", source: "FAMILY") : null, source);
        var levels = Level("PAY_AUTO", 9, null, source == "PARENT" ? numbered : Level("PAY_AUTO", 8, null, numbered));
        var plan = PlanAt(5, levels);

        IsOrdinary(plan, 5);
        Assert.Equal([prefix + "code=DO_NOT_RENEW", prefix + "fromPeriod=2", prefix + "source=" + source], TracedOf(plan).TakeLast(3));
        Assert.True(InstructionWalk.EndedAtRelatedLevel(Raise(plan)));
    }

    [Fact(DisplayName = "405ap must-fire (P14b): past its refusal, the flag reads no service start date of a level that ended the walk: not paid by another channel, and the instruction Task stays")]
    public void ServiceStartFlag_OfALevelThatEndsTheWalk()
    {
        PlannerProbe Probe(JsonObject levels, bool monitorOnly = false)
        {
            var rule = InstructionLevelCases.Rule(At(5));
            rule["cycle"]!["paidOtherChannelBeforeServiceStart"] = true;
            var context = InstructionLevelCases.Context(rule, InstructionLevelCases.Facts(Element(levels), At(5)), At(5));
            return PlannerProbe.PlanAccepted(context, context.Rules[0].Document.Cycle!, monitorOnly);
        }

        foreach (var source in new[] { "PARENT", "FAMILY" })
        {
            foreach (var code in new[] { "ASK", "PAY_AUTO", "PAID_OTHER_CHANNEL", "DO_NOT_RENEW" })
            {
                var ended = Probe(Level(code, 3, "2099-01-01", source: source));
                Assert.Equal(("Planned", false, "NONE", true), (ended.Kind, ended.PaidOtherChannel, ended.StandingDecision, ended.InstructionTask));
                Assert.DoesNotContain(ended.Traced, name => name.EndsWith(".serviceStartDate", StringComparison.Ordinal));
                Assert.False(Probe(Level(code, 3, "2099-01-01", source: source), monitorOnly: true).PaidOtherChannel);

                // The same date of a level that covers the period counts.
                Assert.Equal(code != "DO_NOT_RENEW", Probe(Level(code, 1, "2099-01-01", source: source)).PaidOtherChannel);
            }
        }
    }

    [Theory(DisplayName = "405ap must-not-fire: a level that covers the period, or passes it on, is read as before")]
    [InlineData(5, "PARENT", "DO_NOT_RENEW")] // the right's own level from 10 over an un-numbered parent
    [InlineData(10, "RIGHT", "PAY_AUTO")]
    public void TheRightsOwnNumber_NeverEndsTheWalk(int period, string covering, string decision)
    {
        foreach (var from in new int?[] { null, 1 })
        {
            var raise = Raise(PlanAt(period, Level("PAY_AUTO", 10, null, Level("DO_NOT_RENEW", from, source: "PARENT"))));

            Assert.Equal((decision, covering, false), (raise.StandingDecision, InstructionWalk.CoveringLevel(raise), InstructionWalk.EndedAtRelatedLevel(raise)));
        }
    }

    [Fact(DisplayName = "405ap must-not-fire: a right's own level that covers the period is used and the parent behind it is not asked, also when it is numbered or its facts are absent")]
    public void ARightThatCovers_AsksNobodyElse()
    {
        foreach (var from in new int?[] { null, 1, 5 })
        {
            var absent = Level("PAY_AUTO", from);
            absent.Remove("belowFromPeriod");
            foreach (var levels in new[] { absent, Level("PAY_AUTO", from, null, Level("DO_NOT_RENEW", 10, source: "PARENT")) })
            {
                var plan = PlanAt(5, levels);
                Assert.Empty(plan.Diagnostics);
                Assert.Equal(("PAY_AUTO", "RIGHT"), (Raise(plan).StandingDecision, InstructionWalk.CoveringLevel(Raise(plan))));
            }
        }
    }

    [Fact(DisplayName = "405ap must-fire: a right's own level from 10 above a parent's from 10: period 5 reaches the parent, and the walk ends there")]
    public void RightAndParentFromTheSamePeriod_EndsAtTheParent()
    {
        var levels = Level("PAY_AUTO", 10, null, Level("DO_NOT_RENEW", 10, null, Level("DO_NOT_RENEW", source: "FAMILY"), "PARENT"));
        var plan = PlanAt(5, levels);

        IsOrdinary(plan, 5);
        Assert.True(InstructionWalk.EndedAtRelatedLevel(Raise(plan)));
        Assert.Equal("PAY_AUTO", Raise(PlanAt(10, levels)).StandingDecision);
    }

    [Theory(DisplayName = "405ap must-not-fire: a parent or family level from period 1, or for every period, counts as before")]
    [InlineData("PARENT", null)]
    [InlineData("PARENT", 1)]
    [InlineData("FAMILY", null)]
    [InlineData("FAMILY", 1)]
    public void AnUnnumberedRelatedLevel_Counts(string source, int? from)
    {
        foreach (var levels in new[] { Level("DO_NOT_RENEW", from, source: source), Level("PAY_AUTO", 9, null, Level("DO_NOT_RENEW", from, source: source)) })
        {
            var raise = Raise(PlanAt(5, levels));
            Assert.Equal(("DO_NOT_RENEW", source, false), (raise.StandingDecision, InstructionWalk.CoveringLevel(raise), InstructionWalk.EndedAtRelatedLevel(raise)));
        }
    }

    [Theory(DisplayName = "405ap negative: the source of a level the walk reaches is a missing fact by name when it is absent, with no plan; so is one that is null")]
    [InlineData(0, "asset.renewalInstruction.source")]
    [InlineData(1, Below + ".source")]
    [InlineData(2, Below + ".belowFromPeriod.source")]
    public void AnAbsentSource_IsMissing(int depth, string missing)
    {
        foreach (var isNull in new[] { false, true })
        {
            var last = Level("DO_NOT_RENEW");
            var levels = depth switch { 0 => last, 1 => Level("PAY_AUTO", 9, null, last), _ => Level("PAY_AUTO", 9, null, Level("PAY_AUTO", 8, null, last)) };
            if (isNull)
            {
                last["source"] = null;
            }
            else
            {
                last.Remove("source");
            }

            var plan = Plan(levels);

            Assert.Empty(plan.Intents);
            Assert.Equal((PlanDiagnosticKind.MissingFact, missing), (Assert.Single(plan.Diagnostics).Kind, Assert.Single(plan.Diagnostics[0].MissingFacts)));
        }
    }

    [Theory(DisplayName = "405ap negative: an unknown source, or a from-period below 1, on any of the three levels: NONE and the ordinary open Tasks, without the sentence, and told apart from the end a person is told about")]
    [InlineData("COUSIN", null)]
    [InlineData("parent", 3)]
    [InlineData("DEFAULT", null)]
    [InlineData("RIGHT", 0)]
    [InlineData("RIGHT", -1)]
    [InlineData("PARENT", 0)]
    [InlineData("FAMILY", -1)]
    public void ALevelThatCannotBeUsed_EndsTheWalk(string source, int? from)
    {
        for (var depth = 0; depth < 3; depth++)
        {
            var last = Level("DO_NOT_RENEW", from, source: source);
            var levels = depth switch { 0 => last, 1 => Level("PAY_AUTO", 9, null, last), _ => Level("PAY_AUTO", 9, null, Level("PAY_AUTO", 8, null, last)) };
            foreach (var asks in new[] { true, false })
            {
                var plan = PlanAt(5, levels, asks);

                IsOrdinary(plan, 5, asks);
                Assert.Equal((false, true, null), (InstructionWalk.EndedAtRelatedLevel(Raise(plan)), InstructionWalk.EndedAtUnusableLevel(Raise(plan)), InstructionWalk.CoveringLevel(Raise(plan))));
                Assert.Contains("\n  No standing instruction decides this period\n", Explained(plan), StringComparison.Ordinal);
            }
        }
    }

    /// <summary>The levels, the scope, whether the walk ends at a parent or family level, and whose level covers period 5.</summary>
    public static TheoryData<string, string, bool, string?> Walks() => new()
    {
        { "parent from 3", "ENGINE_MANAGED", true, null },
        { "family from 9 below the right's from 9", "ENGINE_MANAGED", true, null },
        { "parent from 3", "MONITOR_ONLY", false, null },
        { "right", "ENGINE_MANAGED", false, "RIGHT" },
        { "right from 5", "ENGINE_MANAGED", false, "RIGHT" },
        { "parent below the right's from 9", "ENGINE_MANAGED", false, "PARENT" },
        { "family", "ENGINE_MANAGED", false, "FAMILY" },
        { "no level", "ENGINE_MANAGED", false, null },
        { "right from 9 alone", "ENGINE_MANAGED", false, null },
        { "right from 0", "ENGINE_MANAGED", false, null },
    };

    private static JsonObject LevelsOf(string name, string code) => name switch
    {
        "parent from 3" => Level(code, 3, null, Level("PAY_AUTO", source: "FAMILY"), "PARENT"),
        "family from 9 below the right's from 9" => Level("PAY_AUTO", 9, null, Level(code, 9, source: "FAMILY")),
        "right" => Level(code),
        "right from 5" => Level(code, 5, null, Level("ASK", 3, source: "PARENT")),
        "parent below the right's from 9" => Level("PAY_AUTO", 9, null, Level(code, source: "PARENT")),
        "family" => Level(code, 1, source: "FAMILY"),
        "no level" => Level("ASK", source: "DEFAULT"),
        "right from 9 alone" => Level(code, 9),
        "right from 0" => Level(code, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory(DisplayName = "405ap: the two readers say of a real plan whether its walk ended at a parent or family level, and whose level covers the period; the explanation has the sentence exactly when it ended there")]
    [MemberData(nameof(Walks))]
    public void TheReaders_OfARealPlan(string levels, string scope, bool ended, string? covering)
    {
        foreach (var code in new[] { "DO_NOT_RENEW", "PAY_AUTO", "PAID_OTHER_CHANNEL" })
        {
            foreach (var asks in new[] { true, false })
            {
                var plan = PlanAt(5, LevelsOf(levels, code), asks, scope);
                Assert.Empty(plan.Diagnostics);

                // Read as it is, and as a run stores it.
                foreach (var raise in new[] { Raise(plan), Raise(PlanJson.Parse(Json(plan))) })
                {
                    Assert.Equal((ended, covering), (InstructionWalk.EndedAtRelatedLevel(raise), InstructionWalk.CoveringLevel(raise)));
                }

                var text = Explained(plan);
                Assert.Equal(ended, text.Contains("\n  " + Sentence + "\n", StringComparison.Ordinal));
                Assert.Equal(!ended && Raise(plan).StandingDecision == "NONE", text.Contains("No standing instruction decides this period", StringComparison.Ordinal));
            }
        }
    }

    [Theory(DisplayName = "405ap negative: a plan stored before its trace named the sources: not ended, whose level it is is not known, and the service start is said as before")]
    [InlineData("405f-do-not-renew")]
    [InlineData("405f-none")]
    [InlineData("405f-paid-other-channel")]
    [InlineData("405f-pay-auto")]
    [InlineData("405f-pay-auto-lower-level")]
    public void TheReaders_OfAPlanWithoutSources(string name)
    {
        var plan = PlanJson.Parse(File.ReadAllText(RepoPath("tests", "fixtures", "rules-plans", name + ".json")));
        var raise = Raise(plan);

        Assert.DoesNotContain(raise.Trace.Facts, fact => fact.Name.EndsWith(".source", StringComparison.Ordinal));
        Assert.Equal((false, false, null), (InstructionWalk.EndedAtRelatedLevel(raise), InstructionWalk.EndedAtUnusableLevel(raise), InstructionWalk.CoveringLevel(raise)));
        Assert.Equal(name == "405f-pay-auto-lower-level", Explained(plan).Contains(", from service start 1 Jan 2099", StringComparison.Ordinal));
        Assert.DoesNotContain(Sentence, Explained(plan), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405ap negative: a from-period in a trace that cannot be read is no level for every period: not ended, nobody's level and no service start; the sign of one that can be read counts")]
    public void AFromPeriodThatCannotBeRead_IsNoAnswer()
    {
        var raise = Raise(PlanAt(5, Level("PAY_AUTO", 1, "2099-01-01", source: "PARENT")));
        RaiseRenewalIntent From(string? value) => raise with
        {
            Trace = raise.Trace with { Facts = raise.Trace.Facts.Select(f => f.Name == "asset.renewalInstruction.fromPeriod" ? f with { Value = value } : f).ToList() },
        };
        (bool, bool, string?) Read(string? value) =>
            (InstructionWalk.EndedAtRelatedLevel(From(value)), InstructionWalk.EndedAtUnusableLevel(From(value)), InstructionWalk.CoveringLevel(From(value)));
        string Text(string? value) => RuleExplainer.ExplainIntent(From(value), ContentAssurance.AuthoredDraft, null);

        Assert.Equal((false, false, "PARENT"), Read("1"));
        Assert.Contains("from service start 1 Jan 2099", Text("1"), StringComparison.Ordinal);
        Assert.All(new[] { "three", string.Empty, "1.5", "99999999999999999999" }, value =>
        {
            Assert.Equal((false, false, null), Read(value));
            Assert.DoesNotContain("from service start", Text(value), StringComparison.Ordinal);
        });
        Assert.Equal((false, true, null), Read("-1"));
        Assert.Equal((true, false, null), Read("3"));
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One level as the fact document gives it, all five members present.</summary>
    private static JsonObject Level(string code, int? from = null, string? serviceStart = null, JsonObject? below = null, string? source = "RIGHT") => new()
    {
        ["code"] = code,
        ["source"] = source,
        ["fromPeriod"] = from,
        ["serviceStartDate"] = serviceStart,
        ["belowFromPeriod"] = below,
    };

    /// <summary>The rule without an instruction Task.</summary>
    private static JsonObject AsksNobody(JsonObject rule)
    {
        foreach (var member in new[] { "instructionTaskType", "instructionLead", "instructionCloseMode" })
        {
            Assert.True(rule["cycle"]!.AsObject().Remove(member));
        }

        return rule;
    }

    /// <summary>The rule of period 4, with its instruction Task or without one.</summary>
    private static JsonObject RuleOf(bool asks) => asks ? InstructionLevelCases.Rule(Fourth) : AsksNobody(InstructionLevelCases.Rule(Fourth));

    /// <summary>The facts of the standing instruction the renewal's trace names, without their common prefix.</summary>
    private static List<string> TracedOf(OutcomePlan plan) => Raise(plan).Trace.Facts.Where(f => f.Name.StartsWith("asset.renewalInstruction", StringComparison.Ordinal))
        .Select(f => f.Name["asset.renewalInstruction.".Length..] + "=" + (f.Value ?? "null")).ToList();

    /// <summary>The canonical plan with the facts of the standing instruction taken out of every trace.</summary>
    private static string WithoutInstructionFacts(OutcomePlan plan) => Json(plan with
    {
        Intents = plan.Intents
            .Select(i => i with { Trace = i.Trace with { Facts = i.Trace.Facts.Where(f => !f.Name.StartsWith("asset.renewalInstruction", StringComparison.Ordinal)).ToList() } })
            .ToList(),
    });

    /// <summary>The explanation of the plan's renewal.</summary>
    private static string Explained(OutcomePlan plan) => RuleExplainer.ExplainIntent(Raise(plan), ContentAssurance.AuthoredDraft, plan.Release).ReplaceLineEndings("\n");

    private static JsonObject Innermost(JsonObject level) => level["belowFromPeriod"] is JsonObject below ? Innermost(below) : level;

    private static JsonElement Element(JsonObject node) => JsonSerializer.SerializeToElement(node);

    private static EvaluationContext ContextOf(JsonObject levels, string scope = "ENGINE_MANAGED", JsonObject? rule = null, Func<FactSnapshot, IEnumerable<(string Name, FactValue Value)>>? change = null)
    {
        var facts = InstructionLevelCases.Facts(Element(levels), Fourth, scope);
        if (change is not null)
        {
            var changed = change(facts).ToList();
            facts = Facts(facts.Names.Where(n => changed.All(x => x.Name != n)).Select(n => (n, facts.TryGet(n, out var value) ? value : FactValue.Null)).Concat(changed));
        }

        return InstructionLevelCases.Context(rule ?? InstructionLevelCases.Rule(Fourth), facts, Fourth);
    }

    /// <summary>The plan of period 4, due 2026-06-02, under these levels.</summary>
    private static OutcomePlan Plan(JsonObject levels, string scope = "ENGINE_MANAGED", JsonObject? rule = null) => Evaluator.Evaluate(ContextOf(levels, scope, rule));

    private static RaiseRenewalIntent Raise(OutcomePlan plan) => Assert.Single(plan.Intents.OfType<RaiseRenewalIntent>());

    private static string Json(OutcomePlan plan) => Encoding.UTF8.GetString(PlanJson.Canonical(plan));
}
