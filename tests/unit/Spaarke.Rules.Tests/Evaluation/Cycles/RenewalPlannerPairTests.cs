using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.RenewalFixtures;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>
/// Task 405n: <see cref="RenewalInputsFingerprint.PlannerNumber"/> and what the renewal planner does are pinned as a pair. The plans of fixed cases are
/// written as text and hashed; <see cref="History"/> has one line per number with that hash.
/// </summary>
/// <remarks>
/// <para><b>When this fails after a change of the planner.</b> Add a line at the end of <see cref="History"/> and raise the number; never correct a line.
/// A line stands for a planner that stored plans were made with, so its number cannot get another meaning.</para>
/// <para><b>What the text has.</b> Every stated value of the plan's intents and diagnostics: dates, period, slot, member Tasks, standing decision and the
/// kinds of refusal; and the periods it passed over, when there are any. Not what explains or names a run: <see cref="NotDeciding"/>. The inputs are <c>tests/fixtures/renewal-planner</c>, not the released
/// content, so a content change is not a planner change. A new case, or a change of an input, changes the hash too and needs a new line.</para>
/// <para><b>What this cannot catch.</b> A change that no case shows: whoever makes one adds a case. And somebody who edits an old line and
/// <see cref="Pin"/> with it: the pin makes that a second, deliberate edit that a review sees, not an impossible one.</para>
/// </remarks>
public sealed class RenewalPlannerPairTests
{
    /// <summary>One planner number: the hash of the cases' plans under it, and what changed.</summary>
    private sealed record Line(int Number, string Hash, string Changed);

    /// <summary>One line per number, oldest first. Lines are added at the end, never changed.</summary>
    private static readonly IReadOnlyList<Line> History =
    [
        new(1, "31ebe5759f980b43db007166760fffa7", "The first number: the planner with the standing instruction by period and both sides of a period that is not renewed."),
        new(2, "754b1fb04b2329aa238d83d5f1467f19", "Two more cases, no other plan: a rule's range that is the cycle date alone, and an open period that is not the first term of its payment."),
        new(3, "9099d888fdce99b85f46a8538a35f32b", "A reinstated right: its limit, its day and the periods passed over, and the two states that stop its plan. No other plan of the cases before."),
        new(4, "d25f31289c17d0a76b4bda306be1e4cf", "A period that is not payable: the plan starts after it, also after a reinstatement. No other plan of the cases before."),
        new(5, "cf6b4d2a08ed31e729dba49edc8826f6", "A period counted from the first application, above the parent; the first period by a date, and an end a period after a date; a year with no record and a fact nobody recorded are said. No other plan of the cases before."),
        new(6, "bd9e4aca396e930cf0f4355986af58a7", "A period that was not paid is recorded with no payment, as an abandoned one: nothing after it, unless a reinstatement left it behind. Three more cases, no other plan of the cases before."),
        new(7, "271c1c964e38fe0fed1d25e62822ea7c", "The payment after a late grant: a rule can have it take the terms whose anniversary is within its offset from the grant, and end with its month; when what is done ends inside it, the terms after that are planned. Fifteen more cases, no other plan of the cases before."),
        new(8, "8aa3108b6d4bb9f8c07e67ce912e3dea", "An instruction of a parent or family that starts after the first period decides no period: no standing decision and the ordinary open Tasks, whatever its code. Its cases replace the one that read such a level; no other plan of the cases before."),
        new(9, "ad8f70bb72de58f1dc24cb68105fc93f", "Whether priority is claimed is an input: a rule can take a PCT entry by it, and names it when it is not known. Seven more cases, no other plan of the cases before."),
    ];

    /// <summary>How many lines are closed, and the hash chained over them (<see cref="Chain"/>). Every line of <see cref="History"/> is closed once it is merged.</summary>
    private static readonly (int Lines, string Chain) Pin = (9, "9ca3ba7c3bd681517ff0fa98aa3c8356");

    private static readonly Lazy<IReadOnlyDictionary<string, JsonObject>> Rules = new(() =>
        JsonNode.Parse(File.ReadAllText(RepoPath("tests", "fixtures", "renewal-planner", "rules.json")))!.AsArray()
            .ToDictionary(r => r!["ruleKey"]!.GetValue<string>(), r => r!.AsObject(), StringComparer.Ordinal));

    private static readonly Lazy<CalendarSet> FixedCalendars = new(() =>
        CalendarSet.Load([new CatalogSource("USPTO.json", File.ReadAllText(RepoPath("tests", "fixtures", "renewal-planner", "calendar.json")))]).Value
        ?? throw new InvalidOperationException("The fixture calendar does not load."));

    [Fact(DisplayName = "The planner number and the plans of the fixed cases are a pair: other plans need a new line and the next number")]
    public void NumberAndPlans_AreAPair()
    {
        var problem = Problems(History, Pin, RenewalInputsFingerprint.PlannerNumber, HashOf(Text()));
        Assert.True(problem is null, problem);
    }

    [Theory(DisplayName = "The plans of the cases have one text in every culture")]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    [InlineData("fa-IR")]
    public void Text_IsTheSameInEveryCulture(string culture)
    {
        var expected = Text();
        var (before, beforeUi) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (new CultureInfo(culture), new CultureInfo(culture));
            Assert.Equal(expected, Text());
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (before, beforeUi);
        }

        Assert.DoesNotContain('\r', expected); // one text on every platform: no line end or path of the machine is in it
    }

    [Fact(DisplayName = "Every slot, standing decision and kind of answer is in the cases, and every case says something")]
    public void Cases_CoverThePlanner()
    {
        var plans = Cases().Select(c => (c.Name, Plan: Evaluator.Evaluate(c.Context))).ToList();
        var raised = plans.SelectMany(p => p.Plan.Intents.OfType<RaiseRenewalIntent>()).ToList();

        Assert.Equal([PctEntrySlot, EuroPctPartSlot, PatentSlot, ReissueSlot, TrademarkSlot, MadridSlot], raised.Select(r => SlotOf(r.Rule.RuleKey)).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(["DO_NOT_RENEW", "NONE", "PAID_OTHER_CHANNEL", "PAY_AUTO"], raised.Select(r => r.StandingDecision!).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(["do-not-pay", "due", "grace", "instruction"],
            plans.SelectMany(p => p.Plan.Intents.OfType<CreateTaskIntent>()).Select(t => t.MemberKey[(t.MemberKey.IndexOf('/') + 1)..]).Distinct().Order(StringComparer.Ordinal));
        // Two rules in conflict are the matcher's answer, and a left-out Task is about a task block: neither is the planner's.
        Assert.Equal(Enum.GetValues<PlanDiagnosticKind>().Except([PlanDiagnosticKind.HitPolicyConflict, PlanDiagnosticKind.LeftOutByPerson]).Order(),
            plans.SelectMany(p => p.Plan.Diagnostics).Select(d => d.Kind).Distinct().Order());
        Assert.All(plans, p => Assert.True(p.Plan.Intents.Count + p.Plan.Diagnostics.Count > 0, p.Name + " says nothing"));
        Assert.Equal(plans.Count, plans.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count());
    }

    // ── a period that is not payable (task 405ad, slice 1) ──────────────────────────────────────────────────────────

    /// <summary>A US patent whose first fee is in grace on <see cref="AsOf"/>: with no history its first period is planned.</summary>
    private static Dictionary<string, FactValue> InGrace => Patent("2022-12-13");

    private static OutcomePlan PlanOf(Dictionary<string, FactValue> facts, LocalDate? asOf = null, ActionRegarding? regarding = null) => Evaluator.Evaluate(Case(facts, asOf: asOf, regarding: regarding));

    private static int PeriodOf(OutcomePlan plan)
    {
        Assert.Empty(plan.Diagnostics);
        return Assert.Single(plan.Intents.OfType<RaiseRenewalIntent>()).PeriodNumber;
    }

    [Fact(DisplayName = "405ad: the plan starts after the highest of the last recorded, the parent's paid and the last not payable period, whichever it is; the plan names the fact")]
    public void NotPayablePeriod_PlansTheNextOne()
    {
        Assert.Equal(1, PeriodOf(PlanOf(InGrace)));
        Assert.Equal(2, PeriodOf(PlanOf(InGrace.NotPayable(1))));

        // Each of the three values is the highest once.
        Dictionary<string, FactValue> Three(long recorded, long parent, long notPayable) =>
            Reissue("2020-06-02", "2018-06-05").Recorded(recorded, recorded).With("asset.parent.lastPaidPeriod", Whole(parent)).NotPayable(notPayable);
        Assert.Equal(3, PeriodOf(PlanOf(Three(2, 1, 1))));
        Assert.Equal(3, PeriodOf(PlanOf(Three(1, 2, 1))));
        Assert.Equal(3, PeriodOf(PlanOf(Three(1, 1, 2))));

        // The last period of the series: nothing is left. An open period is planned again, as before.
        Assert.Equal(PlanDiagnosticKind.SeriesComplete, Assert.Single(PlanOf(InGrace.NotPayable(3)).Diagnostics).Kind);
        Assert.Equal(1, PeriodOf(PlanOf(InGrace.NotPayable(2).With("asset.renewal.openPeriodNumber", Whole(1)))));

        Assert.Equal("1", Assert.Single(PlanOf(InGrace.NotPayable(1)).Intents.OfType<RaiseRenewalIntent>()).Trace.Facts.Single(f => f.Name == NotPayableFact).Value);
    }

    private const string NotPayableFact = "asset.renewal.lastNotPayablePeriod";

    [Fact(DisplayName = "405ad: whether a right was abandoned is asked of the recorded and the paid period alone: a not payable one neither stops a series nor starts one again")]
    public void NotPayable_DoesNotDecideWhetherARightIsAbandoned()
    {
        Assert.Equal(PlanDiagnosticKind.Abandoned, Assert.Single(PlanOf(Patent("2020-02-18").Recorded(1, null).NotPayable(2)).Diagnostics).Kind);
        Assert.Equal(PlanDiagnosticKind.Abandoned, Assert.Single(PlanOf(Patent("2020-02-18").Recorded(2, 1).NotPayable(1)).Diagnostics).Kind);
        Assert.Equal(PlanDiagnosticKind.Abandoned, Assert.Single(PlanOf(Patent("2020-02-18").Recorded(2, 1).NotPayable(2)).Diagnostics).Kind);
        Assert.Equal(3, PeriodOf(PlanOf(Patent("2018-06-05").Recorded(1, 1).NotPayable(2))));
    }

    [Fact(DisplayName = "405ad: a document that leaves the last not payable period out has none: no missing fact, the same plan and the same derivation as with a null; a value that is no number is a content defect")]
    public void NotPayable_FactLeftOut_IsNone()
    {
        foreach (var facts in new[] { InGrace, InGrace.Recorded(1, 1), Reissue("2024-06-04", "2022-12-13").With("asset.parent.lastPaidPeriod", Whole(1)) })
        {
            var plan = PlanOf(facts);
            PeriodOf(plan);
            Assert.DoesNotContain(plan.Intents.SelectMany(i => i.Trace.Facts), fact => fact.Name == NotPayableFact);
            Assert.Equal(PlanJson.Hash(plan), PlanJson.Hash(PlanOf(facts.With(NotPayableFact, FactValue.Null))));
        }

        var defect = Assert.Single(PlanOf(InGrace.With(NotPayableFact, "one")).Diagnostics);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, defect.Kind);
        Assert.Contains(NotPayableFact, defect.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405ad: after a reinstatement a not payable period above the limit counts as recorded above it, so the series goes on from the day of the reinstatement; one at or below the limit does not")]
    public void NotPayableAboveTheLimit_CountsAsRecorded()
    {
        // The second fee can be paid through Friday 2026-12-11: still on the day of the reinstatement, no more on the day of the plan.
        var (right, later) = (Patent("2018-12-11"), new LocalDate(2026, 12, 18));
        Assert.Equal(2, PeriodOf(PlanOf(Reinstated(right.Recorded(1, 1), null, "2026-12-01"), later)));
        Assert.Equal(2, PeriodOf(PlanOf(Reinstated(right.NotPayable(1), null, "2026-12-01"), later)));

        // At the limit it is history: the plan is the one of a right with nothing recorded above the limit.
        var atTheLimit = PlanOf(Reinstated(right.NotPayable(1), 1, "2026-12-01"), later);
        Assert.Equal(3, PeriodOf(atTheLimit));
        Assert.Equal([2], atTheLimit.PassedOver.Select(p => p.Period));

        // Beside an open period it is done, so it is not listed as passed over.
        var open = Reinstated(InGrace, null, "2026-12-15").With("asset.renewal.openPeriodNumber", Whole(2));
        Assert.Equal([1], PlanOf(open).PassedOver.Select(p => p.Period));
        Assert.Empty(PlanOf(open.NotPayable(1)).PassedOver);
    }

    [Fact(DisplayName = "405ad: a not payable period of the parent does not count for the child, also where the rule counts what the parent paid; the child's own does")]
    public void ParentNotPayable_DoesNotCountForTheChild()
    {
        var child = Reissue("2024-06-04", "2022-12-13");
        Assert.Equal(2, PeriodOf(PlanOf(child.With("asset.parent.lastPaidPeriod", Whole(1)))));

        var plan = PlanOf(child.With("asset.parent.lastNotPayablePeriod", Whole(1)));
        Assert.Equal(1, PeriodOf(plan));
        Assert.Equal(PlanJson.Hash(PlanOf(child)), PlanJson.Hash(plan));
        Assert.Equal(2, PeriodOf(PlanOf(child.NotPayable(1))));
    }

    [Fact(DisplayName = "405ad: when the period's row is changed from not payable the fact falls with it: cancelled, the period is planned again; paid, the next one is planned after the payment")]
    public void RowChangedFromNotPayable_TheFactFalls()
    {
        var notPayable = InGrace.NotPayable(1);
        Assert.Equal(2, PeriodOf(PlanOf(notPayable)));
        Assert.Equal(1, PeriodOf(PlanOf(notPayable.Without(NotPayableFact))));

        var paid = PlanOf(notPayable.Without(NotPayableFact).Recorded(1, 1));
        Assert.Equal(2, PeriodOf(paid));
        Assert.Equal(PlanJson.Hash(PlanOf(InGrace.Recorded(1, 1))), PlanJson.Hash(paid));
    }

    /// <summary>Two more lines and their pin, to check the check: the closed lines are the first two.</summary>
    private static readonly IReadOnlyList<Line> Sample = [new(1, "aa", "first"), new(2, "bb", "second"), new(3, "cc", "third")];

    [Theory(DisplayName = "The check itself: an unchanged line, a new last line and its number pass; other plans, a changed, removed or moved line, or a number with no line fail and say what to do")]
    [InlineData("nothing", null)]
    [InlineData("other plans, the same number", "Add a line")]
    [InlineData("a number with no line", "Add a line")]
    [InlineData("a line with no number", "Raise RenewalInputsFingerprint.PlannerNumber")]
    [InlineData("a new line that is not in the pin", "Pin = (3,")]
    [InlineData("a closed line's hash changed", "never correct a line")]
    [InlineData("a closed line's text changed", "never correct a line")]
    [InlineData("the last line's hash changed to the new plans", "never correct a line")]
    [InlineData("a closed line removed", "never correct a line")]
    [InlineData("two closed lines swapped", "never correct a line")]
    [InlineData("a number skipped", "one line per number")]
    public void Problems_SayWhatToDo(string change, string? expected)
    {
        IReadOnlyList<Line> two = [Sample[0], Sample[1]];
        var pin = (2, Chain(two));
        var three = (3, Chain(Sample));
        var problem = change switch
        {
            "nothing" => Problems(two, pin, 2, "bb") ?? Problems(Sample, three, 3, "cc"),
            "other plans, the same number" => Problems(two, pin, 2, "cc"),
            "a number with no line" => Problems(two, pin, 3, "cc"),
            "a line with no number" => Problems(Sample, three, 2, "cc"),
            "a new line that is not in the pin" => Problems(Sample, pin, 3, "cc"),
            "a closed line's hash changed" => Problems([Sample[0] with { Hash = "ax" }, Sample[1]], pin, 2, "bb"),
            "a closed line's text changed" => Problems([Sample[0] with { Changed = "First" }, Sample[1]], pin, 2, "bb"),
            "the last line's hash changed to the new plans" => Problems([Sample[0], Sample[1] with { Hash = "cc" }], pin, 2, "cc"),
            "a closed line removed" => Problems([Sample[1]], pin, 2, "bb"),
            "two closed lines swapped" => Problems([Sample[1], Sample[0]], pin, 2, "bb"),
            "a number skipped" => Problems([.. two, Sample[2] with { Number = 4 }], (3, Chain([.. two, Sample[2] with { Number = 4 }])), 4, "cc"),
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };

        if (expected is null)
        {
            Assert.Null(problem);
        }
        else
        {
            Assert.Contains(expected, problem, StringComparison.Ordinal);
        }
    }

    // ── the check ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What is wrong with the pair or the history, as an instruction; null when nothing is.</summary>
    private static string? Problems(IReadOnlyList<Line> history, (int Lines, string Chain) pin, int number, string hash)
    {
        if (history.Count < pin.Lines || Chain(history.Take(pin.Lines)) != pin.Chain)
        {
            return "A line of the history was changed, moved or removed. Put it back as it was: never correct a line. A planner that plans differently gets a new line and the next number.";
        }

        if (history.Where((line, i) => line.Number != i + 1).Any())
        {
            return "The history has one line per number: 1, 2, 3 and so on, in order.";
        }

        var last = history[^1];
        if (last.Hash != hash || last.Number < number)
        {
            return "The renewal plans of the fixed cases are not the ones of planner number " + Diagnostic(last.Number) + ". Add a line and raise the number, never correct a line: new("
                + Diagnostic(last.Number + 1) + ", \"" + hash + "\", \"what changed\"), and RenewalInputsFingerprint.PlannerNumber = " + Diagnostic(last.Number + 1)
                + ". If no plan was meant to change, the change is not finished.";
        }

        if (last.Number != number)
        {
            return "Raise RenewalInputsFingerprint.PlannerNumber to " + Diagnostic(last.Number) + ", the number of the last line.";
        }

        return history.Count == pin.Lines ? null : "Close the new line: Pin = (" + Diagnostic(history.Count) + ", \"" + Chain(history) + "\").";
    }

    /// <summary>The hash over the lines in order, each with everything before it.</summary>
    private static string Chain(IEnumerable<Line> lines) =>
        lines.Aggregate("", (before, line) => HashOf(before + "\n" + Diagnostic(line.Number) + "\n" + line.Hash + "\n" + line.Changed));

    private static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];

    private static string Diagnostic(int number) => number.ToString(CultureInfo.InvariantCulture);

    // ── the plans as text ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The members left out of the text: they name the run or explain the plan, and decide nothing.</summary>
    private static readonly HashSet<string> NotDeciding = new(StringComparer.Ordinal)
    {
        nameof(PlanIntent.IntentId), // from the Action's id
        nameof(PlanIntent.Trace), // the derivation; its window opening is a date of the period and is written by itself
        nameof(PlanIntent.Rule), // written as the slot and the rule key
        nameof(CreateTaskIntent.RollReason),
        nameof(PlanDiagnostic.Message),
    };

    private static string Text()
    {
        var text = new StringBuilder("renewal-planner-cases\n");
        foreach (var (name, context) in Cases())
        {
            var plan = Evaluator.Evaluate(context);
            text.Append("case ").Append(name).Append('\n');
            foreach (var intent in plan.Intents)
            {
                text.Append("  ").Append(intent.GetType().Name).Append(" Slot=").Append(SlotOf(intent.Rule.RuleKey)).Append(" RuleKey=").Append(intent.Rule.RuleKey);
                Members(text, intent);
                if (intent is RaiseRenewalIntent)
                {
                    text.Append(" WindowOpen=").Append(intent.Trace.Facts.SingleOrDefault(f => f.Name == "cycle.windowOpen")?.Value ?? "none");
                }

                text.Append('\n');
            }

            foreach (var diagnostic in plan.Diagnostics)
            {
                Members(text.Append("  said"), diagnostic);
                text.Append('\n');
            }

            foreach (var passed in plan.PassedOver)
            {
                Members(text.Append("  passed over"), passed);
                text.Append('\n');
            }
        }

        return text.ToString();
    }

    /// <summary>Every member that has a value, by name; one that has none is not written, so a new member changes nothing until a plan uses it.</summary>
    private static void Members(StringBuilder text, object item)
    {
        foreach (var property in item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (!NotDeciding.Contains(property.Name) && property.GetValue(item) is { } value)
            {
                text.Append(' ').Append(property.Name).Append('=').Append(Value(value));
            }
        }
    }

    private static string Value(object value) => value switch
    {
        string s => s,
        bool b => b ? "true" : "false",
        int i => Diagnostic(i),
        Enum e => e.ToString(),
        LocalDate date => Iso(date),
        IEnumerable list => "[" + string.Join(",", list.Cast<object>().Select(Value)) + "]",
        RuleTaskAssignees assignees => AssigneesText(assignees),
        _ => throw new InvalidOperationException("Say how a " + value.GetType().Name + " is written, the same in every culture."),
    };

    private static string AssigneesText(RuleTaskAssignees assignees)
    {
        var text = new StringBuilder("{");
        Members(text, assignees);
        return text.Append(" }").ToString();
    }

    private static string SlotOf(string ruleKey) => Rules.Value[ruleKey]["slot"]!.GetValue<string>();

    // ── the cases ───────────────────────────────────────────────────────────────────────────────────────────────────

    private const string Granted = "US.PAT.GRANTED";
    private const string Registered = "ASSET.REGISTRATION.RECORDED";
    private const string FeePaid = "US.PAT.MAINT.FEE.PAID";
    private const string GrantRecorded = "ASSET.GRANT.RECORDED";
    private const string EntryRecorded = "ASSET.NATIONAL_PHASE_ENTRY.RECORDED";
    private const string EuroPctPartSlot = "PART-OF-EURO-PCT";
    private const string PctEntrySlot = "ENTRY-FROM-THE-PCT";
    private const string PriorityClaim = "asset.priorityClaim.code";
    private const string BelowLevel = "asset.renewalInstruction.belowFromPeriod";

    private static readonly LocalDate AsOf = new(2026, 12, 8);

    private static IEnumerable<(string Name, EvaluationContext Context)> Cases()
    {
        // Each slot, with surcharge and grace: the fee is payable from the window opening, and with a surcharge from the due date to the end of grace.
        yield return ("patent, due on a holiday", Case(Patent("2023-08-15")));
        yield return ("patent, on a business day", Case(Patent("2023-09-13")));
        yield return ("patent, granted on the last day of a month", Case(Patent("2023-08-31")));
        yield return ("reissue", Case(Reissue("2024-06-04", "2023-06-13")));
        yield return ("trademark", Case(Trademark("2017-03-01"), Registered));
        yield return ("Madrid extension", Case(Trademark("2017-03-01", "XX-TM-MD"), Registered));
        yield return ("Madrid extension from 29 February, to the month end", Case(Trademark("2016-02-29", "XX-TM-MD"), Registered, c => c["endOfMonth"] = true, asOf: new(2026, 1, 5)));
        yield return ("grace as a Task of its own", Case(Patent("2023-08-15"), edit: c => c["grace"]!["asTier"] = true));
        yield return ("no grace and no window", Case(Patent("2023-08-15"), edit: c => Remove(c, "grace", "windowOpenBefore")));
        yield return ("in grace, no history", Case(Patent("2022-12-13")));
        yield return ("the last day of grace, moved by a weekend", Case(Patent("2023-01-16"), asOf: new(2027, 1, 19)));
        yield return ("imported in mid-life", Case(Patent("2019-08-13")));
        yield return ("roll backward", Case(Patent("2023-08-15"), edit: c => c["roll"]!["mode"] = "backward"));
        yield return ("no roll", Case(Patent("2023-08-15"), edit: c => c["roll"] = new JsonObject { ["mode"] = "none" }));

        // Each standing decision, at each level, with and without somebody to ask.
        foreach (var code in new[] { "ASK", "PAY_AUTO", "DO_NOT_RENEW", "PAID_OTHER_CHANNEL", "NEW_CODE" })
        {
            yield return ("standing " + code, Case(Patent("2023-08-15").Instructed(code)));
            yield return ("standing " + code + ", with an instruction Task", Case(Patent("2023-08-15").Instructed(code), edit: Asked));
        }

        var fromPeriod2 = Patent("2023-08-15").Instructed("DO_NOT_RENEW", 2);
        yield return ("not renewed from period 2, period 1", Case(fromPeriod2.With(BelowLevel, FactValue.Null), edit: Asked));
        yield return ("not renewed from period 2, period 2", Case(fromPeriod2.With("asset.dates.grant", Day("2020-02-18")).Recorded(1, 1), edit: Asked));
        yield return ("the level below decides period 1", Case(fromPeriod2.With(BelowLevel + ".code", "PAY_AUTO").With(BelowLevel + ".source", "FAMILY"), edit: Asked));

        // A parent or family level that starts after period 1 ends the walk for every period (task 405ap), also where a level behind it covers the period.
        var parentFrom2 = fromPeriod2.With(BelowLevel + ".code", "PAY_AUTO").With(BelowLevel + ".source", "PARENT").With(BelowLevel + ".fromPeriod", Whole(2));
        yield return ("the parent's level from period 2 ends the walk, period 1", Case(
            parentFrom2.With(BelowLevel + ".belowFromPeriod.code", "PAID_OTHER_CHANNEL").With(BelowLevel + ".belowFromPeriod.source", "FAMILY"), edit: Asked));
        foreach (var (source, code) in new[] { ("PARENT", "DO_NOT_RENEW"), ("FAMILY", "DO_NOT_RENEW"), ("PARENT", "PAY_AUTO"), ("FAMILY", "PAY_AUTO") })
        {
            var numbered = Patent("2020-02-18").Recorded(1, 1).Instructed(code, 2).With("asset.renewalInstruction.source", source);
            yield return ($"{source} {code} from period 2, period 2", Case(numbered.With(BelowLevel, FactValue.Null), edit: Asked));
            yield return ($"{source} {code} from period 2, period 2, nobody to ask", Case(numbered.With(BelowLevel, FactValue.Null)));
        }

        yield return ("the right's own level covers the period above a parent's from period 2", Case(parentFrom2.With("asset.dates.grant", Day("2020-02-18")).Recorded(1, 1), edit: Asked));
        yield return ("not renewed, grace as a Task of its own", Case(Patent("2023-08-15").Instructed("DO_NOT_RENEW"), edit: c => c["grace"]!["asTier"] = true));

        // On, before and after the service start; the due date is 2027-02-15 computed and 2027-02-16 rolled.
        foreach (var start in new[] { "2027-02-15", "2027-02-16", "2027-02-17" })
        {
            yield return ("paid automatically, service from " + start, Case(
                Patent("2023-08-15").Instructed("PAY_AUTO").With("asset.renewalInstruction.serviceStartDate", Day(start)), edit: Asked));
        }

        // A yearly series from the filing date, with the terms before the grant due together.
        var yearly = Patent("2025-12-10").With("asset.dates.filing", Day("2022-03-31")).With("asset.dates.expiry", Day("2042-03-31"));
        yield return ("yearly, the terms before the grant together", Case(yearly, edit: Yearly, asOf: new(2026, 1, 5)));
        yield return ("yearly, after the grant", Case(yearly.Recorded(4, 4), edit: Yearly));
        yield return ("yearly, no filing date: from the grant", Case(yearly.With("asset.dates.filing", FactValue.Null), edit: Yearly));

        // Blocks, and the parent's history.
        yield return ("two terms in one payment", Case(Trademark("2017-03-01"), Registered, c => c["termsPerBlock"] = 2));
        yield return ("reissue, the parent paid period 1 that is still in grace", Case(Reissue("2024-06-04", "2022-12-13").With("asset.parent.lastPaidPeriod", Whole(1))));
        yield return ("reissue, its own history beside the parent's", Case(Reissue("2024-06-04", "2016-02-16").With("asset.parent.lastPaidPeriod", Whole(1)).Recorded(2, 2)));

        // The right's own history.
        yield return ("period 1 paid in grace", Case(Patent("2022-12-13").Recorded(1, 1)));
        yield return ("period 1 paid in grace, from its completion", Case(Patent("2022-12-13").Recorded(1, 1), FeePaid));
        yield return ("period 1 decided, not paid", Case(Patent("2020-02-18").Recorded(1, null)));
        yield return ("period 1 paid, period 2 decided and not paid", Case(Patent("2020-02-18").Recorded(2, 1)));
        yield return ("an open period again", Case(Patent("2023-08-15").With("asset.renewal.openPeriodNumber", Whole(1))));
        yield return ("an open period before a paid one", Case(Patent("2023-08-15").Recorded(2, 2).With("asset.renewal.openPeriodNumber", Whole(1))));
        yield return ("the Action says the period was abandoned", Case(Patent("2023-08-15"),
            regarding: new ActionRegarding { BlockId = "period", MemberKey = "period:1/due", Outcome = ContentCompletionOutcome.Abandoned }));
        yield return ("an open period that is not the first term of its payment", Case(
            Trademark("2017-03-01").With("asset.renewal.openPeriodNumber", Whole(2)), Registered, c => c["termsPerBlock"] = 2));
        yield return ("an open period that is no term", Case(Patent("2023-08-15").With("asset.renewal.openPeriodNumber", Whole(9))));

        // Nothing due.
        yield return ("every period recorded", Case(Patent("2016-02-16").Recorded(3, 3)));
        yield return ("every period past", Case(Patent("2005-02-15")));
        yield return ("not at a start stage", Case(Patent("2023-08-15").With("asset.status.stageCode", "LAPSED")));
        yield return ("outside the rule's range", Case(Patent("2023-08-15"), edit: c => c["appliesWhenCycleDate"] = new JsonObject { ["to"] = "2026-12-31" }));
        yield return ("the rule's range is the cycle date alone", Case(Patent("2023-08-15"), edit: c => c["appliesWhenCycleDate"] = new JsonObject { ["from"] = "2027-02-15", ["to"] = "2027-02-15" }));
        yield return ("no rule for the right", Case(Patent("2023-08-15").With("asset.filingType.code", "US-PAT-PLANT")));

        // The scope.
        yield return ("scope off", Case(Patent("2023-08-15").With("asset.renewalScope.code", "OFF")));
        yield return ("scope off, the grant date missing", Case(Patent("2023-08-15").With("asset.renewalScope.code", "OFF").Without("asset.dates.grant")));
        yield return ("a scope nobody knows", Case(Patent("2023-08-15").With("asset.renewalScope.code", "NEW_SCOPE")));
        yield return ("monitor only, not renewed", Case(
            Patent("2023-08-15").With("asset.renewalScope.code", "MONITOR_ONLY").Instructed("DO_NOT_RENEW"), edit: Asked));

        // A missing fact.
        foreach (var fact in new[] { "asset.dates.grant", "asset.status.stageCode", "asset.renewalScope.code", "asset.renewalInstruction.code", "asset.renewal.lastPaidPeriod" })
        {
            yield return ("without " + fact, Case(Patent("2023-08-15").Without(fact)));
        }

        yield return ("without the level below that period 1 needs", Case(fromPeriod2.Without(BelowLevel + ".code").Without(BelowLevel)));

        // Refused.
        yield return ("paid elsewhere before the service start is refused", Case(Patent("2023-08-15"), edit: c => c["paidOtherChannelBeforeServiceStart"] = true));
        yield return ("a series per class is refused", Case(Patent("2023-08-15"), edit: c => c["granularity"] = "class"));
        yield return ("outside the calendar", Case(Trademark("2022-03-01"), Registered));

        // A reinstated right (task 405d). Its first fee is due on 2026-06-13 and payable through Monday 2026-12-14, the second one through 2030-12-13.
        var lapsed = Patent("2022-12-13");
        yield return ("reinstated, the lapsed period is at the limit", Case(Reinstated(lapsed.Recorded(1, null), 1)));
        yield return ("reinstated, no period had lapsed, on the last payable day", Case(Reinstated(lapsed, null, "2026-12-14")));
        yield return ("reinstated, no period had lapsed, after the last payable day", Case(Reinstated(lapsed, null, "2026-12-15")));
        yield return ("reinstated, seen after the last payable day", Case(Reinstated(lapsed, null, "2026-12-14"), asOf: new(2027, 6, 1)));
        yield return ("reinstated, nothing recorded above the limit, the next period passed since", Case(Reinstated(Patent("2015-06-16").Recorded(1, null), 1, "2023-06-01")));
        yield return ("reinstated, a period recorded above the limit, seen after the next one's last payable day", Case(Reinstated(lapsed.Recorded(1, 1), null, "2026-12-14"), asOf: new(2030, 12, 20)));
        yield return ("reinstated reissue, only the parent's period above the limit, the next one passed since", Case(
            Reinstated(Reissue("2024-06-04", "2015-06-16").With("asset.parent.lastPaidPeriod", Whole(1)), null, "2023-06-01")));
        yield return ("reinstated, without grace, after the due date", Case(Reinstated(lapsed, null, "2026-06-16"), edit: c => Remove(c, "grace", "windowOpenBefore")));
        yield return ("reinstated, the limit is above what is recorded", Case(Reinstated(Patent("2019-08-13").Recorded(1, 1), 2)));
        yield return ("reinstated, a later period paid", Case(Reinstated(Patent("2019-08-13").Recorded(2, 2), 1)));
        yield return ("reinstated reissue, the parent paid above the limit", Case(Reinstated(Reissue("2024-06-04", "2016-02-16").With("asset.parent.lastPaidPeriod", Whole(2)), 1)));
        yield return ("reinstated, abandoned just above the limit", Case(Reinstated(lapsed.Recorded(2, 1), 1)));
        yield return ("reinstated, the Action says the period at the limit was abandoned", Case(Reinstated(lapsed, 1), regarding: AbandonedTask("period:1/due")));
        yield return ("reinstated, the Action says the period above the limit was abandoned", Case(Reinstated(lapsed, 1), regarding: AbandonedTask("period:2/due")));
        yield return ("reinstated, two terms in one payment abandoned, the limit is the first", Case(
            Reinstated(Trademark("2017-03-01"), 1), Registered, c => c["termsPerBlock"] = 2, regarding: AbandonedTask("period:1/due")));
        yield return ("reinstated, an open period above the limit", Case(Reinstated(lapsed.Recorded(1, null), 1, "2030-12-16").With("asset.renewal.openPeriodNumber", Whole(2))));
        yield return ("reinstated, no period left", Case(Reinstated(Patent("2015-06-16"), 2, "2027-07-01")));
        yield return ("reinstated, a last payable day outside the calendar", Case(Reinstated(Patent("2019-08-13"), null)));
        yield return ("reinstated, a last payable day outside the calendar, 31 days before", Case(Reinstated(Patent("2019-08-13"), null, "2023-09-13"), asOf: new(2023, 9, 13)));
        yield return ("reinstated, a last payable day outside the calendar, 32 days before", Case(Reinstated(Patent("2019-08-13"), null, "2023-09-14"), asOf: new(2023, 9, 14)));
        yield return ("reinstated, a last payable day outside the calendar, 31 days before the as-of date", Case(Reinstated(Patent("2019-08-13"), null, "2023-08-20"), asOf: new(2023, 9, 13)));
        yield return ("reinstated, a last payable day outside the calendar, 32 days before the as-of date", Case(Reinstated(Patent("2019-08-13"), null, "2023-08-20"), asOf: new(2023, 9, 14)));
        yield return ("reinstated, an open period after one that has passed", Case(Reinstated(lapsed, null, "2026-12-15").With("asset.renewal.openPeriodNumber", Whole(2))));
        yield return ("reinstated, an open period after one whose last payable day is not known", Case(
            Reinstated(Patent("2019-08-13"), null, "2023-09-13").With("asset.renewal.openPeriodNumber", Whole(2))));
        yield return ("reinstated, outside the rule's range after a period that has passed", Case(
            Reinstated(lapsed, null, "2026-12-15"), edit: c => c["appliesWhenCycleDate"] = new JsonObject { ["to"] = "2026-12-31" }));
        yield return ("reinstated, with renewal rows of a design item", Case(Reinstated(lapsed, 1).With(ReinstatementFact + "hasDesignItemRows", FactValue.OfBoolean(true))));
        yield return ("reinstated, the day of it missing", Case(Reinstated(lapsed, 1).Without(ReinstatementFact + "reinstatedOn")));
        yield return ("the reinstatement is not trusted", Case(lapsed.With("asset.renewal.openPeriodNumber", Whole(1)).With("asset.unavailableFacts", FactValue.OfCodes(["renewal.reinstatement"]))));

        // A period that is not payable (task 405ad): the plan starts after it.
        var (inGrace, third) = (Patent("2022-12-13"), Patent("2018-06-05"));
        yield return ("period 1 not payable, still in grace", Case(inGrace.NotPayable(1)));
        yield return ("period 1 paid, period 2 not payable", Case(third.Recorded(1, 1).NotPayable(2)));
        yield return ("period 2 paid, period 1 not payable", Case(third.Recorded(2, 2).NotPayable(1)));
        yield return ("period 2 not payable, period 1 open", Case(third.NotPayable(2).With("asset.renewal.openPeriodNumber", Whole(1))));
        yield return ("period 1 decided and not paid, period 2 not payable", Case(third.Recorded(1, null).NotPayable(2)));
        yield return ("the last period not payable", Case(inGrace.NotPayable(3)));
        yield return ("reissue, the parent paid period 1, period 2 not payable", Case(Reissue("2020-06-02", "2018-06-05").With("asset.parent.lastPaidPeriod", Whole(1)).NotPayable(2)));
        yield return ("reissue, a not payable period of the parent", Case(Reissue("2024-06-04", "2022-12-13").With("asset.parent.lastNotPayablePeriod", Whole(1))));
        yield return ("reinstated, a not payable period above the limit, seen after the next one's last payable day", Case(
            Reinstated(Patent("2018-12-11").NotPayable(1), null, "2026-12-01"), asOf: new(2026, 12, 18)));
        yield return ("reinstated, a not payable period at the limit, seen after the next one's last payable day", Case(
            Reinstated(Patent("2018-12-11").NotPayable(1), 1, "2026-12-01"), asOf: new(2026, 12, 18)));
        // A period counted from the first application, above the parent (task 405ak).
        var part = EuroPctPart("2022-06-15");
        yield return ("part of a Euro-PCT patent, from the PCT filing date", Case(part, GrantRecorded));
        yield return ("part of a Euro-PCT patent, the PCT application not recorded", Case(EuroPctPart(null), GrantRecorded));
        yield return ("part of a Euro-PCT patent, the first application's type known and its date missing", Case(
            part.Without("asset.parentChain.firstApplication.filingDate"), GrantRecorded));
        yield return ("reinstated, an open period after a not payable one", Case(Reinstated(lapsed, null, "2026-12-15").NotPayable(1).With("asset.renewal.openPeriodNumber", Whole(2))));

        // The first term by the grant date, and an end a period after a date (task 405al). The part was granted on 2024-09-18; its rule is the one above, edited.
        yield return ("the first period on or after the grant, before the anniversary", Case(part.With("asset.dates.grant", Day("2027-06-14")), GrantRecorded, FromGrant, asOf: new(2027, 6, 14)));
        yield return ("the first period on or after the grant, on the anniversary", Case(part.With("asset.dates.grant", Day("2027-06-15")), GrantRecorded, FromGrant, asOf: new(2027, 6, 15)));
        yield return ("the first period on or after the grant, after the anniversary and before the month end", Case(
            part.With("asset.dates.grant", Day("2027-06-16")), GrantRecorded, FromGrant, asOf: new(2027, 6, 16)));
        yield return ("the first period on or after the grant, never below the first term", Case(part.With("asset.dates.grant", Day("2024-06-16")), GrantRecorded, FromGrant));
        yield return ("the first period on or after the grant, an earlier one recorded", Case(
            part.With("asset.dates.grant", Day("2027-06-16")).Recorded(5, 5), GrantRecorded, FromGrant, asOf: new(2027, 6, 16)));
        yield return ("the first period on or after the grant, an earlier one open", Case(
            part.With("asset.dates.grant", Day("2027-06-16")).With("asset.renewal.openPeriodNumber", Whole(5)), GrantRecorded, FromGrant));
        yield return ("the first period on or after the grant, the grant date missing", Case(part.With("asset.dates.grant", FactValue.Null), GrantRecorded, FromGrant));
        yield return ("reinstated, the first period on or after the grant", Case(
            Reinstated(part.With("asset.dates.grant", Day("2025-06-16")), null, "2026-07-01"), GrantRecorded, FromGrant, asOf: new(2027, 2, 1)));
        yield return ("an end 20 years after a date, the last period", Case(part.Recorded(20, 20), GrantRecorded, EndsAfterTwentyYears));
        yield return ("an end 20 years after a date, no period left", Case(part.Recorded(21, 21), GrantRecorded, EndsAfterTwentyYears));
        yield return ("an end 20 years after a date, the date missing", Case(part.With("asset.dates.filing", FactValue.Null), GrantRecorded, EndsAfterTwentyYears));

        // A year of the right that no record covers is said, and so is a fact without which no rule can take the right (task 405al, review).
        var older = EuroPctPart("2018-06-15");
        yield return ("the first period on or after the grant, a year with no record that can no longer be paid", Case(older, GrantRecorded, FromGrant));
        yield return ("the first period on or after the grant, a later year open and the first one with no record", Case(
            older.With("asset.renewal.openPeriodNumber", Whole(9)), GrantRecorded, FromGrant));
        yield return ("the first period on or after the grant, a later year open and the first one still payable", Case(
            part.With("asset.dates.grant", Day("2025-06-16")).With("asset.renewal.openPeriodNumber", Whole(6)), GrantRecorded, FromGrant));
        yield return ("the first period on or after the grant, years with no record and none left", Case(EuroPctPart("2006-06-15"), GrantRecorded, FromGrant));
        yield return ("the first period on or after the grant, counted from 29 February, granted on 1 March of a year without it", Case(
            EuroPctPart("2020-02-29").With("asset.dates.grant", Day("2025-03-01")), GrantRecorded, FromGrantNotRolled, asOf: new(2025, 3, 1)));
        yield return ("the first period on or after the grant, counted from 29 February, granted the day after", Case(
            EuroPctPart("2020-02-29").With("asset.dates.grant", Day("2025-03-02")), GrantRecorded, FromGrantNotRolled, asOf: new(2025, 3, 2)));
        var unknown = part.With("asset.parentChain.firstApplication.filingTypeCode", FactValue.Null).With("asset.parentChain.firstApplication.filingDate", FactValue.Null);
        yield return ("part of a Euro-PCT patent, the first application not known", Case(unknown, GrantRecorded));

        // The state of the right decides, whatever fact is null.
        yield return ("part of a Euro-PCT patent, the first application not known, the scope off", Case(unknown.With("asset.renewalScope.code", "OFF"), GrantRecorded));
        yield return ("part of a Euro-PCT patent, the first application not known, the right lapsed", Case(unknown.With("asset.status.stageCode", "LAPSED"), GrantRecorded));
        yield return ("part of a Euro-PCT patent, the first application not known, the last period abandoned", Case(unknown.Recorded(5, 4), GrantRecorded));

        // A period that was not paid (task 405ah) is recorded with no payment: nothing after it, unless a reinstatement left it behind.
        yield return ("period 1 not paid, period 2 open", Case(third.Recorded(1, null).With("asset.renewal.openPeriodNumber", Whole(2))));
        yield return ("the last period not paid", Case(inGrace.Recorded(3, 2)));
        yield return ("reinstated, a not paid period below the limit", Case(Reinstated(third.Recorded(1, null), 2)));

        // The payment after the grant (task 405am): which terms it takes and the end of its month. Granted on 2026-02-10 it falls due on 2026-04-10; the fourth anniversary is
        // 2026-03-30.
        var opening = yearly.With("asset.dates.grant", Day("2026-02-10"));
        LocalDate granted = new(2026, 2, 10);
        yield return ("yearly, the payment after the grant with the term inside its offset", Case(opening, edit: Opening("dueDay", false), asOf: granted));
        yield return ("yearly, the payment after the grant to the month end", Case(opening, edit: Opening(null, true), asOf: granted));
        yield return ("yearly, the payment after the grant with the term inside its offset, to the month end", Case(opening, edit: Opening("dueDay", true), asOf: granted));
        yield return ("yearly, the payment after the grant, a term after its offset in the same month", Case(
            yearly.With("asset.dates.grant", Day("2026-01-25")), edit: Opening("dueDay", true), asOf: new(2026, 1, 25)));
        yield return ("yearly, the payment after the grant, the first term alone inside its offset", Case(
            opening.With("asset.dates.filing", Day("2025-03-31")), edit: Opening("dueDay", true), asOf: granted));
        yield return ("yearly, the payment after the grant recorded", Case(opening.Recorded(4, 4), edit: Opening("dueDay", true), asOf: granted));
        yield return ("yearly, the payment after the grant open", Case(opening.With("asset.renewal.openPeriodNumber", Whole(1)), edit: Opening("dueDay", true), asOf: granted));

        // What is done ends inside that payment: the terms after it, with its days. A block is one fee.
        yield return ("yearly, the terms before the grant together, two of three recorded", Case(yearly.Recorded(2, 2), edit: Yearly, asOf: new(2026, 1, 5)));
        yield return ("yearly, the payment after the grant, two of four terms recorded", Case(opening.Recorded(2, 2), edit: Opening("dueDay", true), asOf: granted));
        yield return ("yearly, the payment after the grant, three of four terms not payable", Case(opening.NotPayable(3), edit: Opening("dueDay", true), asOf: granted));
        yield return ("yearly, the payment after the grant, three of four terms recorded and the last one open", Case(
            opening.Recorded(3, 3).With("asset.renewal.openPeriodNumber", Whole(4)), edit: Opening("dueDay", true), asOf: granted));
        yield return ("yearly, the payment after the grant, a term open that is not after the recorded one", Case(
            opening.Recorded(3, 3).With("asset.renewal.openPeriodNumber", Whole(2)), edit: Opening("dueDay", true), asOf: granted));
        yield return ("yearly, the payment after the grant, the last recorded of its terms not paid", Case(opening.Recorded(3, 2), edit: Opening("dueDay", true), asOf: granted));
        yield return ("reinstated, the limit inside the payment after the grant", Case(Reinstated(opening, 2, "2026-06-01"), edit: Opening("dueDay", true), asOf: new(2026, 6, 1)));
        yield return ("two terms in one payment, the first recorded", Case(Trademark("2017-03-01").Recorded(1, 1), Registered, c => c["termsPerBlock"] = 2));

        // An entry from the PCT (task 405am, S6): whether priority is claimed decides that the rule takes the right, and no date.
        var entry = PctEntry("2025-01-15", "2026-10-05");
        yield return ("entry from the PCT, priority claimed", Case(entry.With(PriorityClaim, "CLAIMED"), EntryRecorded));
        yield return ("entry from the PCT, no priority claimed", Case(entry.With(PriorityClaim, "NONE"), EntryRecorded));
        yield return ("entry from the PCT, no priority claimed, after the first year's last payable day", Case(
            PctEntry("2023-11-20", "2026-06-20").With(PriorityClaim, "NONE"), EntryRecorded, asOf: new(2026, 6, 20)));
        yield return ("entry from the PCT, the priority claim not known", Case(entry, EntryRecorded));
        yield return ("entry from the PCT, the priority claim unavailable", Case(entry.With("asset.unavailableFacts", FactValue.OfCodes(["priorityClaim"])), EntryRecorded));
        yield return ("entry from the PCT, the priority claim left out", Case(entry.Without(PriorityClaim), EntryRecorded));
        yield return ("entry from the PCT, the priority claim not known, the scope off", Case(entry.With("asset.renewalScope.code", "OFF"), EntryRecorded));
    }

    /// <summary>A pending European application that entered from the PCT application filed on <paramref name="pct"/>; whether priority is claimed is not known.</summary>
    private static Dictionary<string, FactValue> PctEntry(string pct, string entry) => Patent(null).Without("asset.parent")
        .With("asset.office.st3Code", "EP").With("asset.filingType.code", "EP-PAT-EPCT").With("asset.filingType.routeCode", "REGIONAL_PCT_PHASE")
        .With("asset.status.lifecycle", "PENDING").With("asset.status.stageCode", "FILED")
        .With("asset.dates.filing", Day(pct)).With("asset.dates.nationalPhaseEntry", Day(entry))
        .With("asset.parent.filingTypeCode", "WO-PAT-PCT").With("asset.parent.dates.filing", Day(pct));

    /// <summary>The series starts with the first period whose anniversary is on or after the grant; the parent's payments are not read.</summary>
    private static void FromGrant(JsonObject cycle)
    {
        Remove(cycle, "inheritPaidTermsFromParent");
        cycle["firstTermOnOrAfter"] = "asset.dates.grant";
    }

    /// <summary>As <see cref="FromGrant"/>, with no roll, for the days the fixture calendar does not cover.</summary>
    private static void FromGrantNotRolled(JsonObject cycle)
    {
        FromGrant(cycle);
        cycle["roll"] = new JsonObject { ["mode"] = "none" };
    }

    /// <summary>The series ends 20 years after the right's own filing date; no roll, for the years no calendar covers.</summary>
    private static void EndsAfterTwentyYears(JsonObject cycle)
    {
        cycle["until"] = new JsonObject { ["kind"] = "assetDate", ["fact"] = "asset.dates.filing", ["period"] = "P20Y" };
        cycle["roll"] = new JsonObject { ["mode"] = "none" };
    }

    private const string ReinstatementFact = "asset.renewal.reinstatement.";

    /// <summary>The right with a reinstatement on <paramref name="on"/> that leaves the periods through <paramref name="limit"/> behind.</summary>
    private static Dictionary<string, FactValue> Reinstated(Dictionary<string, FactValue> facts, long? limit, string on = "2026-12-01") => facts
        .With(ReinstatementFact + "skippedThroughPeriod", Whole(limit)).With(ReinstatementFact + "reinstatedOn", Day(on))
        .With(ReinstatementFact + "hasDesignItemRows", FactValue.OfBoolean(false));

    private static ActionRegarding AbandonedTask(string member) => new() { BlockId = "period", MemberKey = member, Outcome = ContentCompletionOutcome.Abandoned };

    private static void Remove(JsonObject cycle, params string[] names)
    {
        foreach (var name in names)
        {
            cycle.Remove(name);
        }
    }

    /// <summary>The client is asked one month before the period is due.</summary>
    private static void Asked(JsonObject cycle)
    {
        cycle["instructionTaskType"] = "PAT.MAINT.INSTRUCT";
        cycle["instructionLead"] = "P1M";
        cycle["instructionCloseMode"] = "confirm";
    }

    /// <summary>One term a year to the month end, counted from the day before the filing date, or the grant date when there is none.</summary>
    private static void Yearly(JsonObject cycle)
    {
        Remove(cycle, "instalments");
        cycle["periodKind"] = "ANNUITY";
        cycle["base"] = new JsonObject { ["kind"] = "firstNonEmpty", ["fact"] = "asset.dates.filing", ["orElse"] = "asset.dates.grant", ["shiftDays"] = -1 };
        cycle["firstPeriod"] = "P1Y";
        cycle["period"] = "P1Y";
        cycle["until"] = new JsonObject { ["kind"] = "assetDate", ["fact"] = "asset.dates.expiry" };
        cycle["endOfMonth"] = true;
        cycle["accumulatedAtGrant"] = new JsonObject { ["mode"] = "toGrantDate", ["dueOffset"] = "P2M" };
    }

    /// <summary>As <see cref="Yearly"/>, with the two optional members of the payment after the grant.</summary>
    private static Action<JsonObject> Opening(string? through, bool endOfMonth) => cycle =>
    {
        Yearly(cycle);
        var payment = cycle["accumulatedAtGrant"]!;
        if (through is not null)
        {
            payment["through"] = through;
        }

        if (endOfMonth)
        {
            payment["endOfMonth"] = true;
        }
    };

    /// <summary>The fixed rules, each cycle edited by <paramref name="edit"/>, for one right and the Action that starts or goes on with its series.</summary>
    private static EvaluationContext Case(
        Dictionary<string, FactValue> facts, string action = Granted, Action<JsonObject>? edit = null, LocalDate? asOf = null, ActionRegarding? regarding = null)
    {
        var date = action switch
        {
            Granted or GrantRecorded => facts.TryGetValue("asset.dates.grant", out var grant) ? grant.Date : null,
            Registered => facts["asset.dates.registration"].Date,
            EntryRecorded => facts["asset.dates.nationalPhaseEntry"].Date,
            _ => null,
        };
        var rules = Rules.Value.Values.Select(rule =>
        {
            var copy = rule.DeepClone().AsObject();
            edit?.Invoke(copy["cycle"]!.AsObject());
            return Compile(copy);
        }).ToList();
        return new EvaluationContext
        {
            Action = Action(action, date ?? new LocalDate(2026, 12, 1), "renewal-planner-case", regarding: regarding),
            Facts = Snapshot(facts),
            Rules = rules,
            Calendars = FixedCalendars.Value,
            Parameters = [],
            Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = "renewal-planner-cases" },
            AsOf = asOf ?? AsOf,
            CalendarKnownAt = KnownAt,
            OpenBlocks = [],
        };
    }
}
