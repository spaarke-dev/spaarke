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

        Assert.Equal(["code=PAY_AUTO", "fromPeriod=null"], Traced(Level("PAY_AUTO")));
        Assert.Equal(["code=PAY_AUTO", "fromPeriod=null", "serviceStartDate=2099-01-01"], Traced(Level("PAY_AUTO", null, "2099-01-01")));
        Assert.Equal(["code=ASK", "fromPeriod=null"], Traced(Level("ASK", null, "2099-01-01")));
        Assert.Equal(["code=ASK", "fromPeriod=5", "belowFromPeriod=null"], Traced(Level("ASK", 5)));
        Assert.Equal(
            ["code=ASK", "fromPeriod=5", "belowFromPeriod.code=PAY_AUTO", "belowFromPeriod.fromPeriod=2", "belowFromPeriod.serviceStartDate=2020-01-01"],
            Traced(Level("ASK", 5, "2099-01-01", Level("PAY_AUTO", 2, "2020-01-01"))));

        // A rule that asks nobody says the same for every instruction that is not NONE.
        Assert.Equal(
            ["code=PAY_AUTO", "fromPeriod=5", "belowFromPeriod.code=PAY_AUTO", "belowFromPeriod.fromPeriod=null", "belowFromPeriod.serviceStartDate=2099-01-01"],
            Traced(Level("PAY_AUTO", 5, null, Level("PAY_AUTO", null, "2099-01-01")), asks: false));
        Assert.Equal(["code=PAY_AUTO", "fromPeriod=5", "belowFromPeriod.code=DO_NOT_RENEW", "belowFromPeriod.fromPeriod=null"], Traced(Level("PAY_AUTO", 5, null, Level("DO_NOT_RENEW", null, "2099-01-01")), asks: false));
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

        Assert.Equal(["code=" + code, "fromPeriod=null"], TracedOf(own));
        Assert.Equal(["code=ASK", "fromPeriod=5", "belowFromPeriod.code=" + code, "belowFromPeriod.fromPeriod=null"], TracedOf(family));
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
            Assert.Equal(["code=ASK", "fromPeriod=5", "belowFromPeriod.code=PAY_AUTO", "belowFromPeriod.fromPeriod=null", .. start], TracedOf(plan));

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

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One level as the fact document gives it, all five members present.</summary>
    private static JsonObject Level(string code, int? from = null, string? serviceStart = null, JsonObject? below = null) => new()
    {
        ["code"] = code,
        ["source"] = "RIGHT",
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
