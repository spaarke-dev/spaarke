using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>
/// Task 109: the CycleSchedule evaluator over the 14 Helios parameters (design 8.8, FR-04). Expected dates are the golden date-edge
/// cases where one exists (case-028 US maintenance fees, case-029 US trademark), else worked by hand from the date library's rules and
/// the FIX-USPTO calendar (loaded as <c>USPTO</c>). Every rule here is the schema example or a spike draft edited in one place.
/// </summary>
public sealed class CycleScheduleTests
{
    private const string Granted = "US.PAT.GRANTED";
    private const string Registered = "US.TM.REGISTERED";
    private static readonly LocalDate DefaultAsOf = new(2026, 12, 8);

    // ── fixtures ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The US utility maintenance-fee example: grant + 3.5 / 7.5 / 11.5 years, window 6 months before, 6-month grace tier.</summary>
    private static JsonObject Maintenance(Action<JsonObject>? cycle = null) => Variant(ExampleRule("rule.valid.cycle-schedule.json"), "US-PAT-MAINTENANCE", rule =>
    {
        cycle?.Invoke(rule["cycle"]!.AsObject());
    });

    /// <summary>An annuity variant of the example: filing + 1 year, yearly, 20 terms, no grace or window (parameters 11, 12, 14).</summary>
    private static JsonObject Annuity(Action<JsonObject>? cycle = null) => Maintenance(c =>
    {
        c["periodKind"] = "ANNUITY";
        c["base"] = new JsonObject { ["kind"] = "assetDate", ["fact"] = "asset.dates.filing" };
        c["firstPeriod"] = "P1Y";
        c["period"] = "P1Y";
        c["until"] = new JsonObject { ["kind"] = "count", ["count"] = 20 };
        c.Remove("grace");
        c.Remove("windowOpenBefore");
        c["dueTaskType"] = "PAT.ANNUITY.PAY";
        cycle?.Invoke(c);
    });

    /// <summary>A granted US utility patent with its renewal state (contract 1.3.0); a null state is "no renewal row".</summary>
    private static FactSnapshot Patent(LocalDate? grant, long? lastRecorded = null, long? lastPaid = null, long? open = null, params (string Name, FactValue Value)[] extra)
    {
        var facts = new Dictionary<string, FactValue>(StringComparer.Ordinal)
        {
            ["asset.office.st3Code"] = FactValue.OfText("US"),
            ["asset.ipType"] = FactValue.OfText("PATENT"),
            ["asset.filingType.subtypeCode"] = FactValue.OfText("UTILITY"),
            ["asset.status.stageCode"] = FactValue.OfText("GRANTED"),
            ["asset.status.lifecycle"] = FactValue.OfText("IN_FORCE"),
            ["asset.dates.grant"] = FactValue.OfDate(grant),
            ["asset.dates.filing"] = FactValue.OfDate(new LocalDate(2020, 5, 20)),
            ["asset.renewal.lastRecordedPeriod"] = Int(lastRecorded),
            ["asset.renewal.lastPaidPeriod"] = Int(lastPaid),
            ["asset.renewal.lastPaidOn"] = FactValue.Null,
            ["asset.renewal.openPeriodNumber"] = Int(open),
            ["asset.parent"] = FactValue.Null,
            ["asset.renewalScope.code"] = FactValue.OfText("ENGINE_MANAGED"),
            ["asset.renewalInstruction.code"] = FactValue.OfText("ASK"),
            ["asset.renewalInstruction.fromPeriod"] = FactValue.Null,
            ["asset.renewalInstruction.source"] = FactValue.OfText("DEFAULT"),
            ["asset.renewalInstruction.serviceStartDate"] = FactValue.Null,
            ["asset.renewalInstruction.belowFromPeriod"] = FactValue.Null,
        };
        foreach (var (name, value) in extra)
        {
            facts[name] = value;
        }

        return Facts(facts.Select(f => (f.Key, f.Value)));
    }

    private static FactValue Int(long? value) => value is { } v ? FactValue.OfInteger(v) : FactValue.Null;

    private static FactSnapshot Without(FactSnapshot facts, params string[] names) =>
        Facts(facts.Names.Where(n => !names.Contains(n, StringComparer.Ordinal)).Select(n => (n, Get(facts, n))));

    private static FactSnapshot With(FactSnapshot facts, params (string Name, FactValue Value)[] extra) =>
        Facts(facts.Names.Where(n => !extra.Any(e => e.Name == n)).Select(n => (n, Get(facts, n))).Concat(extra));

    private static FactValue Get(FactSnapshot facts, string name) => facts.TryGet(name, out var value) ? value : throw new InvalidOperationException(name);

    private static EvaluationContext Ctx(IEnumerable<JsonObject> rules, FactSnapshot facts, string trigger, LocalDate baseDate, LocalDate? asOf = null, ActionRegarding? regarding = null)
    {
        var context = Context(Action(trigger, baseDate, regarding: regarding), facts, rules.Select(Compile));
        return new EvaluationContext
        {
            Action = context.Action,
            Facts = context.Facts,
            Rules = context.Rules,
            Calendars = context.Calendars,
            Settings = context.Settings,
            AsOf = asOf ?? DefaultAsOf,
            CalendarKnownAt = context.CalendarKnownAt,
        };
    }

    private static OutcomePlan Run(JsonObject rule, FactSnapshot facts, string trigger = Granted, LocalDate? baseDate = null, LocalDate? asOf = null, ActionRegarding? regarding = null)
    {
        var ctx = Ctx([rule], facts, trigger, baseDate ?? new LocalDate(2023, 8, 15), asOf, regarding);
        var plan = Evaluator.Evaluate(ctx);
        plan.Validate();
        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(Evaluator.Evaluate(ctx)));
        return plan;
    }

    private static RaiseRenewalIntent Raise(OutcomePlan plan) => Assert.Single(plan.Intents.OfType<RaiseRenewalIntent>());

    private static Dictionary<string, CreateTaskIntent> Tasks(OutcomePlan plan) => plan.Intents.OfType<CreateTaskIntent>().ToDictionary(t => t.MemberKey, StringComparer.Ordinal);

    /// <summary>The plan is empty and gives exactly the reason named, naming a rule and no missing fact (task 405k).</summary>
    private static void Nothing(PlanDiagnosticKind reason, OutcomePlan plan)
    {
        Assert.Empty(plan.Intents);
        Assert.Empty(plan.CalendarVersions);
        var diagnostic = Assert.Single(plan.Diagnostics);
        Assert.Equal(reason, diagnostic.Kind);
        Assert.False(string.IsNullOrEmpty(diagnostic.RuleKey));
        Assert.Empty(diagnostic.MissingFacts);
    }

    private static string? TraceFact(PlanIntent intent, string name) => intent.Trace.Facts.FirstOrDefault(f => f.Name == name)?.Value;

    // ── acceptance: the US utility patent fee schedule ──────────────────────────────────────────────────────────────

    public static TheoryData<string, long?, int, string, string, string, string, string> UtilityFees() => new()
    {
        // grant, last recorded (= last paid), period, due computed, due rolled, grace computed, grace rolled, window open (golden case-028)
        { "2023-08-15", null, 1, "2027-02-15", "2027-02-16", "2027-08-15", "2027-08-16", "2026-08-15" },
        { "2020-02-18", 1, 2, "2027-08-18", "2027-08-18", "2028-02-18", "2028-02-18", "2027-02-18" },
        { "2016-02-16", 2, 3, "2027-08-16", "2027-08-16", "2028-02-16", "2028-02-16", "2027-02-16" },
    };

    [Theory(DisplayName = "AC-1: US utility maintenance fees at 3.5, 7.5 and 11.5 years, with grace ends, all rolled")]
    [MemberData(nameof(UtilityFees))]
    public void UsUtility_FeeWindows(string grant, long? recorded, int period, string dueComputed, string dueRolled, string graceComputed, string graceRolled, string windowOpen)
    {
        var plan = Run(Maintenance(), Patent(Date(grant), recorded, recorded), baseDate: Date(grant));

        Assert.Empty(plan.Diagnostics);
        var raise = Raise(plan);
        Assert.Equal(period, raise.PeriodNumber);
        Assert.Equal(Date(dueRolled), raise.DueDate);
        Assert.Equal(Date(graceRolled), raise.GraceEnd);

        var key = "period:" + period.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var tasks = Tasks(plan);
        Assert.Equal([key + "/due", key + "/grace"], plan.Intents.OfType<CreateTaskIntent>().Select(t => t.MemberKey));
        Assert.Equal(Date(dueComputed), tasks[key + "/due"].ComputedDate);
        Assert.Equal(Date(dueRolled), tasks[key + "/due"].DueDate);
        Assert.Equal(Date(graceRolled), tasks[key + "/due"].FinalDueDate);
        Assert.Equal(Date(graceComputed), tasks[key + "/grace"].ComputedDate);
        Assert.Equal(Date(graceRolled), tasks[key + "/grace"].DueDate);
        Assert.All(tasks.Values, t => Assert.Equal("PAT.MAINT.FEE", t.TypeCode));
        Assert.Equal(windowOpen, TraceFact(raise, "cycle.windowOpen"));
        Assert.Equal(["USPTO 2026.1"], plan.CalendarVersions);
    }

    [Fact(DisplayName = "AC-1: a patent imported mid-life with no renewal history gets the period still payable on the as-of date")]
    public void UsUtility_ImportedMidLife_CurrentPeriod()
    {
        // 3.5-year fee (2023-08-18, grace to 2024-02-18) is past on 2026-12-08; the 7.5-year fee (2027-08-18) is current.
        var raise = Raise(Run(Maintenance(), Patent(Date("2020-02-18")), baseDate: Date("2020-02-18")));
        Assert.Equal(2, raise.PeriodNumber);
        Assert.Equal(Date("2027-08-18"), raise.DueDate);
    }

    [Fact(DisplayName = "AC-1: after the third fee the series is complete and nothing is planned")]
    public void UsUtility_SeriesComplete() => Nothing(PlanDiagnosticKind.SeriesComplete, Run(Maintenance(), Patent(Date("2016-02-16"), 3, 3), baseDate: Date("2016-02-16")));

    // ── acceptance: the US trademark cycle ──────────────────────────────────────────────────────────────────────────

    /// <summary>The Section 8 (and 15) declaration between the 5th and 6th year: one term, window 1 year before, 6-month grace (case-029).</summary>
    private static JsonObject Section8And15() => Variant(SpikeRule("US/US-TM-RENEWAL-S8-S9.json"), "US-TM-S8-S15", rule =>
    {
        rule["slot"] = "US-TM-S8-S15";
        var c = rule["cycle"]!.AsObject();
        c["periodKind"] = "MAINTENANCE";
        c["firstPeriod"] = "P6Y";
        c["until"] = new JsonObject { ["kind"] = "count", ["count"] = 1 };
        c["windowOpenBefore"] = "P1Y";
        c["dueTaskType"] = "TM.DECLARATION.S8_S15";
    });

    private static FactSnapshot Trademark(LocalDate registration) => Facts(
    [
        ("asset.office.st3Code", FactValue.OfText("US")),
        ("asset.ipType", FactValue.OfText("TRADEMARK")),
        ("asset.filingType.routeCode", FactValue.OfText("NATIONAL")),
        ("asset.dates.registration", FactValue.OfDate(registration)),
        ("asset.renewal", FactValue.Null),
        ("asset.renewalScope.code", FactValue.OfText("ENGINE_MANAGED")),
        ("asset.renewalInstruction.code", FactValue.OfText("ASK")),
        ("asset.renewalInstruction.fromPeriod", FactValue.Null),
        ("asset.renewalInstruction.source", FactValue.OfText("DEFAULT")),
    ]);

    [Fact(DisplayName = "AC-2: a US trademark gets its Section 8/15 declaration Task and its Section 8/9 renewal Task")]
    public void UsTrademark_Section8And15_AndSection9()
    {
        var registration = Date("2021-05-04");
        var ctx = Ctx([Section8And15(), SpikeRule("US/US-TM-RENEWAL-S8-S9.json")], Trademark(registration), Registered, registration);
        var plan = Evaluator.Evaluate(ctx);
        plan.Validate();
        Assert.Empty(plan.Diagnostics);

        Assert.Equal(["TM.DECLARATION.S8_S15", "TM.RENEWAL.S8_S9"], plan.Intents.OfType<CreateTaskIntent>().Select(t => t.TypeCode).Order(StringComparer.Ordinal));

        // Section 8/15: deadline at 6 years, grace 6 months after (golden case-029 s8-deadline, s8-grace), window at 5 years.
        var s8 = plan.Intents.OfType<CreateTaskIntent>().Single(t => t.TypeCode == "TM.DECLARATION.S8_S15");
        Assert.Equal(Date("2027-05-04"), s8.DueDate);
        Assert.Equal(Date("2027-11-04"), s8.FinalDueDate);
        var s8Raise = plan.Intents.OfType<RaiseRenewalIntent>().Single(r => r.Rule.RuleKey == "US-TM-S8-S15");
        Assert.Equal("2026-05-04", TraceFact(s8Raise, "cycle.windowOpen"));

        // Section 8/9 renewal at 10 years: 2031-05-04 is a Sunday, rolled to Monday 2031-05-05.
        var s9 = plan.Intents.OfType<CreateTaskIntent>().Single(t => t.TypeCode == "TM.RENEWAL.S8_S9");
        Assert.Equal(Date("2031-05-04"), s9.ComputedDate);
        Assert.Equal(Date("2031-05-05"), s9.DueDate);
        Assert.Equal(ContentCloseMode.Confirm, s9.CloseMode);
        Assert.Equal(2, plan.Intents.OfType<RaiseRenewalIntent>().Count());
        Assert.Equal("period:1/due", s9.MemberKey);
        Assert.Equal("period:1/due", s8.MemberKey);
        Assert.NotEqual(s8.IntentId, s9.IntentId);
    }

    [Fact(DisplayName = "AC-2: the golden renewal-due trademark fixture gets its next renewal, rolled over a Sunday and a holiday")]
    public void UsTrademark_GoldenFixture_RenewalRolled()
    {
        // 1.2.0 fixture + the 1.3.0 "no renewal row" (renewal: null). Registered 2017-02-14; due 2027-02-14 is a Sunday and 15 February
        // 2027 is Washington's Birthday; the grace end 2027-08-14 is a Saturday.
        var facts = With(GoldenFacts("renewal-due-trademark-us"), ("asset.renewal", FactValue.Null));
        var plan = Run(SpikeRule("US/US-TM-RENEWAL-S8-S9.json"), facts, Registered, Date("2017-02-14"));

        var raise = Raise(plan);
        Assert.Equal(1, raise.PeriodNumber);
        Assert.Equal(ParametersCyclePeriodKind.RenewalTerm, raise.PeriodKind);
        Assert.Equal(Date("2017-02-14"), raise.BasisDate);
        Assert.Equal("REGISTRATION", raise.BasisDateKind);
        Assert.Equal(Date("2027-02-16"), raise.DueDate);
        Assert.Equal(Date("2027-08-16"), raise.GraceEnd);

        var due = Assert.Single(plan.Intents.OfType<CreateTaskIntent>());
        Assert.Equal("period:1/due", due.MemberKey);
        Assert.Equal(Date("2027-02-14"), due.ComputedDate);
        Assert.Equal(Date("2027-02-16"), due.DueDate);
        Assert.Contains("Washington", due.RollReason, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "AC-2: the golden trademark fixture as published (contract 1.3.0, period 1 open) plans period 1 again, rolled, with no diagnostic")]
    public void UsTrademark_GoldenFixture_1_3_0_OpenPeriodReplanned()
    {
        // renewal: openPeriodNumber 1, nothing recorded or paid. An open period is planned again (a recalculation; W3 updates the open row).
        var plan = Run(SpikeRule("US/US-TM-RENEWAL-S8-S9.json"), GoldenFacts("renewal-due-trademark-us"), Registered, Date("2017-02-14"));

        Assert.Empty(plan.Diagnostics);
        var raise = Raise(plan);
        Assert.Equal(1, raise.PeriodNumber);
        Assert.Equal(Date("2017-02-14"), raise.BasisDate);
        Assert.Equal(Date("2027-02-16"), raise.DueDate);
        Assert.Equal(Date("2027-08-16"), raise.GraceEnd);

        var due = Assert.Single(plan.Intents.OfType<CreateTaskIntent>());
        Assert.Equal("period:1/due", due.MemberKey);
        Assert.Equal(Date("2027-02-14"), due.ComputedDate);
        Assert.Equal(Date("2027-02-16"), due.DueDate);
    }

    [Fact(DisplayName = "AC-2: the golden trademark fixture without its renewal state (contract 1.2.0) reports the missing renewal facts")]
    public void UsTrademark_GoldenFixture_1_2_0_Missing()
    {
        // The fixture is contract 1.3.0 now (renewal state added, wave 3b fix B); its 1.2.0 shape is the same facts without them.
        var facts = Without(GoldenFacts("renewal-due-trademark-us"), "asset.renewal", "asset.renewal.lastRecordedPeriod", "asset.renewal.lastPaidPeriod", "asset.renewal.lastPaidOn", "asset.renewal.openPeriodNumber");
        var plan = Run(SpikeRule("US/US-TM-RENEWAL-S8-S9.json"), facts, Registered, Date("2017-02-14"));
        Assert.Empty(plan.Intents);
        var diagnostic = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.MissingFact, diagnostic.Kind);
        Assert.Equal(["asset.renewal.lastRecordedPeriod", "asset.renewal.lastPaidPeriod", "asset.renewal.openPeriodNumber"], diagnostic.MissingFacts);
    }

    // ── acceptance: the RaiseRenewal shape (contract 1.2.0 W3) ──────────────────────────────────────────────────────

    [Fact(DisplayName = "AC-3: RaiseRenewal carries the W3 engine fields and round-trips through the plan JSON")]
    public void RaiseRenewal_HasTheW3Shape()
    {
        var rule = Maintenance(c =>
        {
            c["instructionTaskType"] = "PAT.MAINT.INSTRUCT";
            c["instructionLead"] = "P1M";
            c["instructionCloseMode"] = "decision";
            c["decisionFlow"] = "RENEWAL_PAY_OR_ABANDON";
        });
        var facts = Patent(Date("2023-08-15"), extra: [("asset.renewalInstruction.code", FactValue.OfText("ASK")), ("asset.renewalInstruction.fromPeriod", FactValue.Null)]);
        var plan = Run(rule, facts);

        var raise = Raise(plan);
        Assert.Equal("period:1", raise.MemberKey);
        Assert.Equal(ContentGate.Auto, raise.Gate);
        Assert.Equal(1, raise.PeriodNumber);
        Assert.Null(raise.ThroughPeriodNumber);
        Assert.Equal(ParametersCyclePeriodKind.Maintenance, raise.PeriodKind);
        Assert.Equal(Date("2023-08-15"), raise.BasisDate);
        Assert.Equal("GRANT", raise.BasisDateKind);
        Assert.Equal(Date("2027-02-16"), raise.DueDate);
        Assert.Equal(Date("2027-08-16"), raise.GraceEnd);
        Assert.Equal(Date("2027-01-15"), raise.InstructionDeadline);
        Assert.Equal(raise.DueDate, raise.NextRenewalDate);
        Assert.Null(raise.PaidOtherChannel);
        Assert.Equal("NONE", raise.StandingDecision);
        Assert.Null(raise.DesignItem);
        Assert.Equal(new LocalDate(2027, 2, 15), raise.Trace.EffectiveDate); // cycleDate governs

        // The instruction Task comes first, then the due Task, then the grace tier.
        Assert.Equal(["period:1/instruction", "period:1/due", "period:1/grace"], plan.Intents.OfType<CreateTaskIntent>().Select(t => t.MemberKey));
        Assert.Equal(ContentCloseMode.Decision, Tasks(plan)["period:1/instruction"].CloseMode);

        var json = PlanJson.Serialize(plan);
        var node = JsonNode.Parse(json)!["intents"]![0]!.AsObject();
        Assert.Equal("RaiseRenewal", node["kind"]!.GetValue<string>());
        foreach (var field in new[] { "periodNumber", "periodKind", "basisDate", "basisDateKind", "dueDate", "graceEnd", "instructionDeadline", "nextRenewalDate", "standingDecision" })
        {
            Assert.True(node.ContainsKey(field), field);
        }

        Assert.Equal("MAINTENANCE", node["periodKind"]!.GetValue<string>());
        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(PlanJson.Parse(json)));
    }

    [Fact(DisplayName = "Task 421: the cycle's assignee roles ride on each of its Tasks (instruction, due, grace); a cycle with none plans none")]
    public void Assignees_RideOnEveryCycleTask()
    {
        var rule = Maintenance(c =>
        {
            c["instructionTaskType"] = "PAT.MAINT.INSTRUCT";
            c["instructionLead"] = "P1M";
            c["instructionCloseMode"] = "quick";
            c["assignees"] = JsonNode.Parse("{\"assignedTo1\":\"assignedAttorney2\"}");
        });
        var facts = Patent(Date("2023-08-15"), extra: [("asset.renewalInstruction.code", FactValue.OfText("ASK")), ("asset.renewalInstruction.fromPeriod", FactValue.Null)]);

        var tasks = Run(rule, facts).Intents.OfType<CreateTaskIntent>().ToList();

        Assert.Equal(["period:1/instruction", "period:1/due", "period:1/grace"], tasks.Select(t => t.MemberKey));
        Assert.All(tasks, t =>
        {
            Assert.Null(t.Assignees!.AssignedTo);
            Assert.Equal(RuleAssigneeRole.AssignedAttorney2, t.Assignees.AssignedTo1);
            Assert.Null(t.Assignees.AssignedTo2);
        });
        Assert.All(Run(Maintenance(), Patent(Date("2023-08-15"))).Intents.OfType<CreateTaskIntent>(), t => Assert.Null(t.Assignees));
    }

    [Fact(DisplayName = "AC-3: a standing PAY_AUTO instruction creates no instruction Task (contract 1.2.0)")]
    public void StandingInstruction_NoInstructionTask()
    {
        var rule = Maintenance(c =>
        {
            c["instructionTaskType"] = "PAT.MAINT.INSTRUCT";
            c["instructionLead"] = "P1M";
            c["instructionCloseMode"] = "quick";
        });
        var facts = Patent(Date("2023-08-15"), extra: [("asset.renewalInstruction.code", FactValue.OfText("PAY_AUTO")), ("asset.renewalInstruction.fromPeriod", FactValue.OfInteger(1)), (InstructionSource, FactValue.OfText("RIGHT"))]);
        var plan = Run(rule, facts);
        Assert.DoesNotContain("period:1/instruction", Tasks(plan).Keys);
        Assert.Equal(Date("2027-01-15"), Raise(plan).InstructionDeadline);

        // From a later period only: this period still gets its instruction Task.
        var later = With(facts, ("asset.renewalInstruction.fromPeriod", FactValue.OfInteger(2)));
        Assert.Contains("period:1/instruction", Tasks(Run(rule, later)).Keys);
    }

    // ── the 14 Helios parameters, one test or more each ─────────────────────────────────────────────────────────────

    [Fact(DisplayName = "P1: base date, first non-empty of two facts, minus one day")]
    public void P1_Base_FirstNonEmpty_ShiftDays()
    {
        var rule = Maintenance(c => c["base"] = new JsonObject { ["kind"] = "firstNonEmpty", ["fact"] = "asset.dates.grant", ["orElse"] = "asset.dates.filing", ["shiftDays"] = -1 });

        // grant is null, so the filing date 2023-08-16 is the base; minus one day is 2023-08-15.
        var facts = Patent(null, extra: [("asset.dates.filing", FactValue.OfDate(Date("2023-08-16")))]);
        var raise = Raise(Run(rule, facts));
        Assert.Equal(Date("2023-08-15"), raise.BasisDate);
        Assert.Equal("FILING", raise.BasisDateKind);
        Assert.Equal(Date("2027-02-16"), raise.DueDate);

        // Both null: the two facts are missing.
        var missing = Run(rule, Patent(null, extra: [("asset.dates.filing", FactValue.Null)]));
        var diagnostic = Assert.Single(missing.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.MissingFact, diagnostic.Kind);
        Assert.Equal(["asset.dates.grant", "asset.dates.filing"], diagnostic.MissingFacts);
    }

    [Fact(DisplayName = "P1: an actionBaseDate base reads the Action's date and has no W3 basis kind")]
    public void P1_Base_ActionBaseDate()
    {
        var raise = Raise(Run(Maintenance(c => c["base"] = new JsonObject { ["kind"] = "actionBaseDate" }), Patent(null), baseDate: Date("2023-08-15")));
        Assert.Equal(Date("2027-02-16"), raise.DueDate);
        Assert.Null(raise.BasisDateKind);
    }

    [Fact(DisplayName = "P2: the first-instance offset differs from the recurrence")]
    public void P2_FirstPeriod()
    {
        // grant + 3 years = 2026-08-15, a Saturday; its grace end 2027-02-15 is still ahead of the as-of date.
        var task = Tasks(Run(Maintenance(c => c["firstPeriod"] = "P3Y"), Patent(Date("2023-08-15"))))["period:1/due"];
        Assert.Equal(Date("2026-08-15"), task.ComputedDate);
        Assert.Equal(Date("2026-08-17"), task.DueDate);
    }

    [Fact(DisplayName = "P3: the first term number numbers the periods")]
    public void P3_FirstTermNumber()
    {
        var raise = Raise(Run(Maintenance(c => c["firstTermNumber"] = 4), Patent(Date("2023-08-15"))));
        Assert.Equal(4, raise.PeriodNumber);
        Assert.Equal("period:4", raise.MemberKey);
    }

    [Fact(DisplayName = "P3: a first term numbered 0 cannot be raised through W3 and is reported")]
    public void P3_FirstTermZero_Defect()
    {
        var plan = Run(Maintenance(c => c["firstTermNumber"] = 0), Patent(Date("2023-08-15")));
        Assert.Empty(plan.Intents);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, Assert.Single(plan.Diagnostics).Kind);
    }

    [Fact(DisplayName = "P4: the recurrence: period 2 is the base + first + one period, from the unrolled date")]
    public void P4_Recurrence()
    {
        // 2023-08-15 + P7Y6M = 2031-02-15 (Saturday); 17 February 2031 is Washington's Birthday, so the roll gives 18 February.
        var task = Tasks(Run(Maintenance(), Patent(Date("2023-08-15"), 1, 1)))["period:2/due"];
        Assert.Equal(Date("2031-02-15"), task.ComputedDate);
        Assert.Equal(Date("2031-02-18"), task.DueDate);
    }

    [Fact(DisplayName = "P4: an irregular instalment table, each term from the base")]
    public void P4_Instalments()
    {
        var rule = Maintenance(c =>
        {
            c.Remove("period");
            c["instalments"] = new JsonArray(
                new JsonObject { ["term"] = 2, ["offset"] = "P7Y" },
                new JsonObject { ["term"] = 3, ["offset"] = "P12Y" });
        });
        var task = Tasks(Run(rule, Patent(Date("2023-08-15"), 1, 1)))["period:2/due"];
        Assert.Equal(Date("2030-08-15"), task.ComputedDate);
    }

    [Theory(DisplayName = "P4 (G10): the instalment-table schema example plans the same fee dates as the period form")]
    [MemberData(nameof(UtilityFees))]
    public void InstalmentExample_SameAsPeriodForm(string grant, long? recorded, int period, string dueComputed, string dueRolled, string graceComputed, string graceRolled, string windowOpen)
    {
        var table = Run(ExampleRule("rule.valid.cycle-schedule-instalments.json"), Patent(Date(grant), recorded, recorded), baseDate: Date(grant));
        var key = "period:" + period.ToString(System.Globalization.CultureInfo.InvariantCulture);

        Assert.Empty(table.Diagnostics);
        Assert.Equal(Date(dueComputed), Tasks(table)[key + "/due"].ComputedDate);
        Assert.Equal(Date(dueRolled), Tasks(table)[key + "/due"].DueDate);
        Assert.Equal(Date(graceComputed), Tasks(table)[key + "/grace"].ComputedDate);
        Assert.Equal(Date(graceRolled), Raise(table).GraceEnd);
        Assert.Equal(windowOpen, TraceFact(Raise(table), "cycle.windowOpen"));
    }

    [Theory(DisplayName = "P4 (G10): an instalment table from a month-end base gives golden case-052 (offsets from the base, not the previous term)")]
    [InlineData(0, 1, "2027-02-28", "2027-03-01")]
    [InlineData(1, 2, "2028-02-29", "2028-02-29")]
    [InlineData(2, 3, "2029-08-31", "2029-08-31")]
    public void InstalmentTable_GoldenCase052(long recorded, int term, string computed, string rolled)
    {
        var rule = Maintenance(c =>
        {
            c["firstPeriod"] = "P6M";
            c.Remove("period");
            c["instalments"] = new JsonArray(new JsonObject { ["term"] = 2, ["offset"] = "P1Y6M" }, new JsonObject { ["term"] = 3, ["offset"] = "P3Y" });
            c.Remove("grace");
            c.Remove("windowOpenBefore");
        });

        var due = Tasks(Run(rule, Patent(Date("2026-08-31"), recorded, recorded), baseDate: Date("2026-08-31")))["period:" + term.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/due"];
        Assert.Equal(Date(computed), due.ComputedDate);
        Assert.Equal(Date(rolled), due.DueDate);
    }

    [Fact(DisplayName = "P5: a count stop, and an asset-date stop (missing when the date is unknown)")]
    public void P5_Until()
    {
        var rule = Maintenance(c => c["until"] = new JsonObject { ["kind"] = "assetDate", ["fact"] = "asset.dates.expiry" });

        // Period 2 (2031-02-15) is after the expiry: the series ends after period 1.
        Nothing(PlanDiagnosticKind.SeriesComplete, Run(rule, Patent(Date("2023-08-15"), 1, 1, extra: [("asset.dates.expiry", FactValue.OfDate(Date("2030-01-01")))])));
        Assert.Equal(2, Raise(Run(rule, Patent(Date("2023-08-15"), 1, 1, extra: [("asset.dates.expiry", FactValue.OfDate(Date("2043-08-15")))]))).PeriodNumber);

        var missing = Assert.Single(Run(rule, Patent(Date("2023-08-15"), 1, 1, extra: [("asset.dates.expiry", FactValue.Null)])).Diagnostics);
        Assert.Equal(["asset.dates.expiry"], missing.MissingFacts);
    }

    [Fact(DisplayName = "P6: grace as its own Task, or only the period's grace end")]
    public void P6_Grace()
    {
        var tier = Tasks(Run(Maintenance(), Patent(Date("2023-08-15"))));
        Assert.Contains("period:1/grace", tier.Keys);

        var dateOnly = Run(Maintenance(c => c["grace"]!["asTier"] = false), Patent(Date("2023-08-15")));
        Assert.Equal(["period:1/due"], Tasks(dateOnly).Keys);
        Assert.Equal(Date("2027-08-16"), Tasks(dateOnly)["period:1/due"].FinalDueDate);
        Assert.Equal(Date("2027-08-16"), Raise(dateOnly).GraceEnd);
    }

    [Fact(DisplayName = "P7: the window opening is computed from the unrolled due date and not rolled (case-028)")]
    public void P7_WindowOpen()
    {
        // 2027-02-15 - 6 months = 2026-08-15, a Saturday, stays as it is: an earliest payable date is not a deadline.
        Assert.Equal("2026-08-15", TraceFact(Raise(Run(Maintenance(), Patent(Date("2023-08-15")))), "cycle.windowOpen"));
        Assert.Null(TraceFact(Raise(Run(Maintenance(c => c.Remove("windowOpenBefore")), Patent(Date("2023-08-15")))), "cycle.windowOpen"));
    }

    [Fact(DisplayName = "P8: end of month moves the due date, the grace end and the window opening to the month end")]
    public void P8_EndOfMonth()
    {
        var plan = Run(Maintenance(c => c["endOfMonth"] = true), Patent(Date("2023-08-15")));
        var due = Tasks(plan)["period:1/due"];
        Assert.Equal(Date("2027-02-28"), due.ComputedDate); // a Sunday
        Assert.Equal(Date("2027-03-01"), due.DueDate);
        Assert.Equal(Date("2027-08-31"), Tasks(plan)["period:1/grace"].ComputedDate);
        Assert.Equal("2026-08-31", TraceFact(Raise(plan), "cycle.windowOpen"));
    }

    // ── month-end anchors: every period date counts from the base in one step (D-206-1) ────────────────────────────

    public static TheoryData<string, string, string, string, string, string> MonthEndFees() => new()
    {
        // grant, due computed (clamped), due rolled, grace computed (base + 8 years), grace rolled, window open (base + 7 years); period 2
        // 2027-12-31 is New Year's Day observed (2028-01-01 is a Saturday): the grace end rolls to Monday 2028-01-03.
        { "2019-12-31", "2027-06-30", "2027-06-30", "2027-12-31", "2028-01-03", "2026-12-31" },
        { "2019-08-31", "2027-02-28", "2027-03-01", "2027-08-31", "2027-08-31", "2026-08-31" },

        // The due date clamps to 29 February of a leap year; the grace end and window still keep the 31st.
        { "2020-08-31", "2028-02-29", "2028-02-29", "2028-08-31", "2028-08-31", "2027-08-31" },

        // A 29 February grant: the due date keeps the 29th (August), the window clamps to 28 February in a common year.
        { "2020-02-29", "2027-08-29", "2027-08-30", "2028-02-29", "2028-02-29", "2027-02-28" },
    };

    [Theory(DisplayName = "D-206-1: a month-end grant dates the due date, the grace end and the window opening from the grant, not from the clamped due date")]
    [MemberData(nameof(MonthEndFees))]
    public void MonthEndAnchor_DatesCountFromTheBase(string grant, string dueComputed, string dueRolled, string graceComputed, string graceRolled, string windowOpen)
    {
        var plan = Run(Maintenance(), Patent(Date(grant), 1, 1), baseDate: Date(grant));

        Assert.Empty(plan.Diagnostics);
        var raise = Raise(plan);
        Assert.Equal(2, raise.PeriodNumber);
        Assert.Equal(Date(dueRolled), raise.DueDate);
        Assert.Equal(Date(graceRolled), raise.GraceEnd);
        Assert.Equal(Date(dueComputed), Tasks(plan)["period:2/due"].ComputedDate);
        Assert.Equal(Date(graceComputed), Tasks(plan)["period:2/grace"].ComputedDate);
        Assert.Equal(Date(graceRolled), Tasks(plan)["period:2/grace"].DueDate);
        Assert.Equal(windowOpen, TraceFact(raise, "cycle.windowOpen"));
    }

    [Theory(DisplayName = "R4c-3: graceAndWindowFrom anchor, stated explicitly, dates month-end grants exactly as the default (D-206-1)")]
    [MemberData(nameof(MonthEndFees))]
    public void MonthEndAnchor_ExplicitAnchorOrigin_IsTheDefault(string grant, string dueComputed, string dueRolled, string graceComputed, string graceRolled, string windowOpen)
    {
        var plan = Run(Maintenance(c => c["graceAndWindowFrom"] = "anchor"), Patent(Date(grant), 1, 1), baseDate: Date(grant));

        Assert.Empty(plan.Diagnostics);
        var raise = Raise(plan);
        Assert.Equal(Date(dueComputed), Tasks(plan)["period:2/due"].ComputedDate);
        Assert.Equal(Date(dueRolled), raise.DueDate);
        Assert.Equal(Date(graceComputed), Tasks(plan)["period:2/grace"].ComputedDate);
        Assert.Equal(Date(graceRolled), raise.GraceEnd);
        Assert.Equal(windowOpen, TraceFact(raise, "cycle.windowOpen"));
    }

    // A 29 February base with a yearly term clamped to 28 February. Term 1: 2020-02-29 + 1 year = 2021-02-28. With origin anchor (the
    // default, D-206-1) the grace end is 2020-02-29 + 1 year 6 months = 2021-08-29 and the window 2020-02-29 + 9 months = 2020-11-29;
    // with origin due (R4c-3) they count from the clamped due date: 2021-08-28 and 2020-11-28. Neither reading is right in general: the
    // cycle states which one its law uses.
    public static TheoryData<string?, string, string> LeapDayOrigins() => new()
    {
        { null, "2021-08-29", "2020-11-29" },
        { "anchor", "2021-08-29", "2020-11-29" },
        { "due", "2021-08-28", "2020-11-28" },
    };

    [Theory(DisplayName = "R4c-3: a 29 February base with a term clamped to 28 February: grace end and window count from the anchor (default, or anchor) or from the clamped due date (due)")]
    [MemberData(nameof(LeapDayOrigins))]
    public void LeapDayAnchor_ClampedTerm_DatesCountFromTheStatedOrigin(string? origin, string graceEnd, string windowOpen)
    {
        var rule = Annuity(c =>
        {
            c["grace"] = new JsonObject { ["period"] = "P6M", ["asTier"] = true };
            c["windowOpenBefore"] = "P3M";
            c["roll"] = new JsonObject { ["mode"] = "none" };
            if (origin is not null)
            {
                c["graceAndWindowFrom"] = origin;
            }
        });
        var facts = Patent(Date("2024-09-18"), extra: [("asset.dates.filing", FactValue.OfDate(Date("2020-02-29")))]);

        var plan = Run(rule, facts, baseDate: Date("2024-09-18"), asOf: Date("2021-01-01"));
        var raise = Raise(plan);
        Assert.Equal(1, raise.PeriodNumber);
        Assert.Equal(Date("2021-02-28"), raise.DueDate);
        Assert.Equal(Date(graceEnd), raise.GraceEnd);
        Assert.Equal(windowOpen, TraceFact(raise, "cycle.windowOpen"));
    }

    /// <summary>A US trademark registered 2000-02-29 with periods 1 and 2 recorded and paid: period 3 falls due 2030-02-28 (clamped).</summary>
    private static FactSnapshot LeapDayTrademark() => Facts(
    [
        ("asset.office.st3Code", FactValue.OfText("US")),
        ("asset.ipType", FactValue.OfText("TRADEMARK")),
        ("asset.filingType.routeCode", FactValue.OfText("NATIONAL")),
        ("asset.dates.registration", FactValue.OfDate(Date("2000-02-29"))),
        ("asset.renewal.lastRecordedPeriod", FactValue.OfInteger(2)),
        ("asset.renewal.lastPaidPeriod", FactValue.OfInteger(2)),
        ("asset.renewal.lastPaidOn", FactValue.Null),
        ("asset.renewal.openPeriodNumber", FactValue.Null),
        ("asset.renewalScope.code", FactValue.OfText("ENGINE_MANAGED")),
        ("asset.renewalInstruction.code", FactValue.OfText("ASK")),
        ("asset.renewalInstruction.fromPeriod", FactValue.Null),
        ("asset.renewalInstruction.source", FactValue.OfText("DEFAULT")),
    ]);

    public static TheoryData<string?, string> TrademarkOrigins() => new()
    {
        // 15 USC 1059(a): grace "after the end of" the period, so due: 2030-02-28 + 6 months = 2030-08-28. The anchor reading (the
        // default, right for 37 CFR 1.362(e) anniversaries) counts 2000-02-29 + 30 years 6 months = 2030-08-29. Both are weekdays.
        { "due", "2030-08-28" },
        { "anchor", "2030-08-29" },
        { null, "2030-08-29" },
    };

    [Theory(DisplayName = "R4c-3: trademark registered 2000-02-29, period 3 due 2030-02-28: grace end 2030-08-28 counted from the due date, 2030-08-29 from the anchor")]
    [MemberData(nameof(TrademarkOrigins))]
    public void LeapDayTrademark_GraceEnd_FollowsTheOrigin(string? origin, string graceEnd)
    {
        var rule = Variant(SpikeRule("US/US-TM-RENEWAL-S8-S9.json"), "US-TM-RENEWAL-S8-S9", r =>
        {
            var c = r["cycle"]!.AsObject();
            c["windowOpenBefore"] = "P1Y";
            if (origin is not null)
            {
                c["graceAndWindowFrom"] = origin;
            }
        });

        var plan = Run(rule, LeapDayTrademark(), Registered, Date("2000-02-29"), asOf: Date("2026-12-08"));

        Assert.Empty(plan.Diagnostics);
        var raise = Raise(plan);
        Assert.Equal(3, raise.PeriodNumber);
        Assert.Equal(Date("2030-02-28"), raise.DueDate);
        Assert.Equal(Date(graceEnd), raise.GraceEnd);
        Assert.Equal(Date(graceEnd), Tasks(plan)["period:3/due"].FinalDueDate);

        // The window opening, one year before: 2030-02-28 - 1 year and 2000-02-29 + 29 years are both 2029-02-28.
        Assert.Equal("2029-02-28", TraceFact(raise, "cycle.windowOpen"));
    }

    [Fact(DisplayName = "R4c-3: with origin due, the current period of a right with no renewal history is judged on the grace end counted from the due date")]
    public void LeapDayTrademark_CurrentPeriod_UsesTheOrigin()
    {
        // No renewal history, as-of 2030-08-29. Period 3: due 2030-02-28, grace end due + 6 months = 2030-08-28, past, so period 4 is
        // current. Counted from the anchor (2030-08-29) period 3 would still be payable that day. No roll: period 4 (2040) is outside
        // the fixture calendar's coverage.
        FactSnapshot Facts0() => With(LeapDayTrademark(), ("asset.renewal.lastRecordedPeriod", FactValue.Null), ("asset.renewal.lastPaidPeriod", FactValue.Null));
        JsonObject Rule(string origin) => Variant(SpikeRule("US/US-TM-RENEWAL-S8-S9.json"), "US-TM-RENEWAL-S8-S9", r =>
        {
            r["cycle"]!["graceAndWindowFrom"] = origin;
            r["cycle"]!["roll"] = new JsonObject { ["mode"] = "none" };
        });

        Assert.Equal(4, Raise(Run(Rule("due"), Facts0(), Registered, Date("2000-02-29"), asOf: Date("2030-08-29"))).PeriodNumber);
        Assert.Equal(3, Raise(Run(Rule("anchor"), Facts0(), Registered, Date("2000-02-29"), asOf: Date("2030-08-29"))).PeriodNumber);
    }

    [Fact(DisplayName = "D-206-1: with no renewal history the current period is judged on the grace end counted from the base")]
    public void MonthEndAnchor_CurrentPeriod_GraceFromTheBase()
    {
        // Grant 2019-12-31, period 1: grace end 2019-12-31 + 4 years = 2023-12-31, so on that day period 1 is still payable. Counted from
        // the clamped due date (2023-06-30 + 6 months = 2023-12-30) it would already be past and period 2 would be planned.
        var rule = Maintenance(c => c["roll"] = new JsonObject { ["mode"] = "none" });
        var raise = Raise(Run(rule, Patent(Date("2019-12-31")), baseDate: Date("2019-12-31"), asOf: Date("2023-12-31")));
        Assert.Equal(1, raise.PeriodNumber);
        Assert.Equal(Date("2023-12-31"), raise.GraceEnd);
    }

    [Fact(DisplayName = "D-206-1: the instruction deadline is a lead before the clamped due date, not counted from the base (never less than the lead)")]
    public void MonthEndAnchor_InstructionDeadline_FromTheClampedDue()
    {
        var rule = Maintenance(c =>
        {
            c["instructionTaskType"] = "PAT.MAINT.INSTRUCT";
            c["instructionLead"] = "P1M";
            c["instructionCloseMode"] = "quick";
        });
        var facts = Patent(Date("2019-08-31"), 1, 1, extra: [("asset.renewalInstruction.code", FactValue.OfText("ASK")), ("asset.renewalInstruction.fromPeriod", FactValue.Null)]);

        // Period 2: due 2019-08-31 + 7 years 6 months = 2027-02-28 (clamped). The instruction lead is firm practice, a month before the
        // due date itself: 2027-02-28 - 1 month = 2027-01-28 (a Thursday). Counted from the base (2027-01-31, rolled to 2027-02-01) it
        // would be later and less than a month before the due date, the unsafe direction. The grace end and window still count from the base.
        var plan = Run(rule, facts, baseDate: Date("2019-08-31"));
        Assert.Equal(Date("2027-01-28"), Raise(plan).InstructionDeadline);
        Assert.Equal(Date("2027-01-28"), Tasks(plan)["period:2/instruction"].ComputedDate);
        Assert.Equal(Date("2027-08-31"), Raise(plan).GraceEnd);
    }

    [Fact(DisplayName = "P9: roll forward, backward and none; the plan names the roll")]
    public void P9_Roll()
    {
        // 2027-02-15 is Washington's Birthday; 13-14 February are a weekend.
        Assert.Equal(Date("2027-02-16"), Tasks(Run(Maintenance(), Patent(Date("2023-08-15"))))["period:1/due"].DueDate);
        Assert.Equal(Date("2027-02-12"), Tasks(Run(Maintenance(c => c["roll"]!["mode"] = "backward"), Patent(Date("2023-08-15"))))["period:1/due"].DueDate);

        var none = Run(Maintenance(c => c["roll"] = new JsonObject { ["mode"] = "none" }), Patent(Date("2023-08-15")));
        Assert.Equal(Date("2027-02-15"), Tasks(none)["period:1/due"].DueDate);
        Assert.Empty(none.CalendarVersions);
    }

    [Fact(DisplayName = "P10: the series starts only at a listed stage; a missing stage is reported")]
    public void P10_StartStage()
    {
        var refused = Run(Maintenance(), Patent(Date("2023-08-15"), extra: [("asset.status.stageCode", FactValue.OfText("FILED"))]));
        Assert.Empty(refused.Intents);
        Assert.Equal(PlanDiagnosticKind.NotStarted, Assert.Single(refused.Diagnostics).Kind);

        var missing = Assert.Single(Run(Maintenance(), Without(Patent(Date("2023-08-15")), "asset.status.stageCode")).Diagnostics);
        Assert.Equal(["asset.status.stageCode"], missing.MissingFacts);

        // No stage condition: a FILED right is planned.
        Assert.Single(Run(Maintenance(c => c.Remove("startStageCodes")), Patent(Date("2023-08-15"), extra: [("asset.status.stageCode", FactValue.OfText("FILED"))])).Intents.OfType<RaiseRenewalIntent>());
    }

    [Fact(DisplayName = "R4c-7: a start refused by the stage gate reports an informational NotStarted naming the rule, the Action, the stage and the start stages")]
    public void R4c7_StageRefused_NotStarted()
    {
        var plan = Run(
            Maintenance(c => c["startStageCodes"] = new JsonArray("ALLOWED", "GRANTED")),
            Patent(Date("2023-08-15"), extra: [("asset.status.stageCode", FactValue.OfText("FILED"))]));

        Assert.Empty(plan.Intents);
        var notStarted = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.NotStarted, notStarted.Kind);
        Assert.Equal("US-PAT-MAINTENANCE", notStarted.RuleKey);
        Assert.Null(notStarted.MemberKey);
        Assert.Equal(Granted, notStarted.ActionTypeCode);
        Assert.Equal("FILED", notStarted.StageCode);
        Assert.Equal(["ALLOWED", "GRANTED"], notStarted.StartStageCodes);
        Assert.Empty(notStarted.MissingFacts);
        Assert.Contains("FILED", notStarted.Message, StringComparison.Ordinal);
        Assert.Contains("ALLOWED, GRANTED", notStarted.Message, StringComparison.Ordinal);
        Assert.Contains(Granted, notStarted.Message, StringComparison.Ordinal);

        // The plan stays valid and its canonical JSON carries the fields (and reads back).
        var json = System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(plan));
        Assert.Contains("\"kind\":\"NotStarted\"", json, StringComparison.Ordinal);
        Assert.Contains("\"stageCode\":\"FILED\"", json, StringComparison.Ordinal);
        Assert.Contains("\"startStageCodes\":[\"ALLOWED\",\"GRANTED\"]", json, StringComparison.Ordinal);
        Assert.Contains("\"actionTypeCode\":\"" + Granted + "\"", json, StringComparison.Ordinal);
        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(PlanJson.Parse(json)));
    }

    [Fact(DisplayName = "405k: a cycle that plans nothing gives its own reason: abandoned, complete, outside the rule's range, no matching test, no version in force")]
    public void EveryEmptyPlan_GivesItsReason()
    {
        Nothing(PlanDiagnosticKind.SeriesComplete, Run(Maintenance(), Patent(Date("2016-02-16"), 3, 3), baseDate: Date("2016-02-16")));
        Nothing(PlanDiagnosticKind.SeriesComplete, Run(Maintenance(), Patent(Date("2013-04-01")), baseDate: Date("2013-04-01"))); // every period past, none recorded
        Nothing(PlanDiagnosticKind.Abandoned, Run(Maintenance(), Patent(Date("2020-02-18"), 2, 1), baseDate: Date("2020-02-18")));
        Nothing(PlanDiagnosticKind.OutsideRuleRange, Run(Maintenance(c => c["appliesWhenCycleDate"] = new JsonObject { ["to"] = "2026-12-31" }), Patent(Date("2023-08-15"))));

        var design = Run(Maintenance(), Patent(Date("2023-08-15"), extra: [("asset.filingType.subtypeCode", FactValue.OfText("DESIGN"))]));
        Nothing(PlanDiagnosticKind.RuleNotMatched, design);
        Assert.Contains("its test on asset.filingType.subtypeCode is not met", design.Diagnostics[0].Message, StringComparison.Ordinal);

        var later = Maintenance();
        later["governingDate"] = new JsonObject { ["kind"] = "actionBaseDate" };
        later["effective"] = new JsonObject { ["from"] = "2024-01-01" };
        var early = Run(later, Patent(Date("2023-08-15")));
        Nothing(PlanDiagnosticKind.RuleNotMatched, early);
        Assert.Contains("no version is in force on 2023-08-15", early.Diagnostics[0].Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405k: a cycle rule that does not match is not mentioned while another cycle rule the Action triggers applies, nor is a rule of another type")]
    public void RuleNotMatched_OnlyWhenNoCycleApplies()
    {
        var other = Variant(Maintenance(), "US-PAT-MAINTENANCE-DESIGN", rule =>
        {
            rule["slot"] = "US-PAT-DESIGN-FEE";
            rule["match"]!["tests"] = new JsonArray(new JsonObject { ["test"] = "in", ["attr"] = "asset.filingType.subtypeCode", ["values"] = new JsonArray("DESIGN") });
        });
        Assert.Empty(Evaluator.Evaluate(Ctx([Maintenance(), other], Patent(Date("2023-08-15")), Granted, Date("2023-08-15"))).Diagnostics);

        // A deadline rule out of scope for the right says nothing, as before.
        var ep = Facts([("asset.office.st3Code", FactValue.OfText("EP")), ("asset.ipType", FactValue.OfText("PATENT"))]);
        Assert.Empty(Evaluator.Evaluate(Ctx([NonFinal()], ep, NonFinalAction, Mailed)).Diagnostics);
    }

    [Fact(DisplayName = "R4c-7: an eligible start plans exactly as before: no diagnostic, the same plan bytes")]
    public void R4c7_EligibleStart_PlanUnchanged()
    {
        var plan = Run(Maintenance(), Patent(Date("2023-08-15")));

        Assert.Empty(plan.Diagnostics);
        var json = System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(plan));
        Assert.Contains("\"diagnostics\":[]", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"stageCode\":", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"startStageCodes\":", json, StringComparison.Ordinal);

        // The hash of the canonical plan of an eligible start (changes only if the example rule or the plan model does).
        var hash = PlanJson.Hash(plan);
        Assert.True(string.Equals(EligiblePlanHash, hash, StringComparison.Ordinal), "The eligible plan's hash moved: " + hash);

        // Task 405f added standingDecision to the renewal, and nothing else: without it the plan is byte for byte the one pinned before R4c-7.
        json = json.Replace("\"standingDecision\":\"NONE\",", string.Empty, StringComparison.Ordinal);
        Assert.Equal(EligiblePlanHashBefore405f, HashOf(json));

        // Task 213 added the rule's tier to each rule reference, additively: without those values the plan is byte for byte the one
        // pinned before task 213.
        var before213 = System.Text.RegularExpressions.Regex.Replace(json, "\"assurance\":\"[a-z-]+\",", string.Empty);
        Assert.Equal(EligiblePlanHashBefore213, HashOf(before213));
    }

    private static string HashOf(string canonicalJson) => Spaarke.Rules.Canonical.ContentHash.OfCanonicalBytes(System.Text.Encoding.UTF8.GetBytes(canonicalJson));

    private const string EligiblePlanHash = "sha256:e7f388559487e07d90690e1e130840be904c379416487d2b3b5674c4e52565fa";

    private const string EligiblePlanHashBefore405f = "sha256:d12f970642b4aae3c3efeb8c2a82ba553739e721c02cab446b6ccf80d76682ff";

    private const string EligiblePlanHashBefore213 = "sha256:9e35541865125756c8eb6ca8917f7e94d278a7d3b76e859e99e52b439b3dd2a9";

    [Fact(DisplayName = "P11: terms due before grant are payable together at grant + the due offset (toGrantDate)")]
    public void P11_AccumulatedAtGrant()
    {
        var rule = Annuity(c => c["accumulatedAtGrant"] = new JsonObject { ["mode"] = "toGrantDate", ["dueOffset"] = "P2M" });

        // Filed 2020-05-20, granted 2024-09-18: annuities 1-4 (2021-05-20 to 2024-05-20) accumulate, due 2024-11-18.
        var raise = Raise(Run(rule, Patent(Date("2024-09-18")), baseDate: Date("2024-09-18"), asOf: Date("2024-10-01")));
        Assert.Equal(1, raise.PeriodNumber);
        Assert.Equal(4, raise.ThroughPeriodNumber);
        Assert.Equal(Date("2024-11-18"), raise.DueDate);

        // After the accumulated period is recorded (as period 1-4 paid), the next is annuity 5.
        Assert.Equal(5, Raise(Run(rule, Patent(Date("2024-09-18"), 4, 4), baseDate: Date("2024-09-18"))).PeriodNumber);
    }

    /// <summary>Year 5 onward, counted from the filing date and paid by the month end, with the years up to a late grant in one payment three months after it.</summary>
    private static JsonObject AfterLateGrant(string? through, bool endOfMonth, Action<JsonObject>? cycle = null) => Annuity(c =>
    {
        c["firstTermNumber"] = 5;
        c["firstPeriod"] = "P4Y";
        c["until"] = new JsonObject { ["kind"] = "count", ["count"] = 16 };
        c["grace"] = new JsonObject { ["period"] = "P6M", ["asTier"] = false };
        c["endOfMonth"] = true;
        c["roll"] = new JsonObject { ["mode"] = "none" };
        c["accumulatedAtGrant"] = new JsonObject { ["mode"] = "toGrantDate", ["dueOffset"] = "P3M" };
        if (through is not null)
        {
            c["accumulatedAtGrant"]!["through"] = through;
        }

        if (endOfMonth)
        {
            c["accumulatedAtGrant"]!["endOfMonth"] = true;
        }

        cycle?.Invoke(c);
    });

    [Theory(DisplayName = "405am: the payment after the grant takes the terms its through member says, before any month-end move; its month end moves the due day and not the late end")]
    [InlineData("2018-09-20", "2024-07-01", null, false, 5, 6, "2024-10-01", "2025-04-30")]
    [InlineData("2018-09-20", "2024-07-01", "grant", false, 5, 6, "2024-10-01", "2025-04-30")]
    [InlineData("2018-09-20", "2024-07-01", "dueDay", false, 5, 7, "2024-10-01", "2025-04-30")]
    [InlineData("2018-09-20", "2024-07-01", null, true, 5, 6, "2024-10-31", "2025-04-30")]
    [InlineData("2018-09-20", "2024-07-01", "dueDay", true, 5, 7, "2024-10-31", "2025-04-30")]
    // The anniversary decides, not the month end it moves to: after it and before the month end the grant takes that year too.
    [InlineData("2018-03-15", "2023-03-28", null, false, 5, 5, "2023-06-28", "2023-12-31")]
    [InlineData("2018-03-15", "2023-03-28", "dueDay", false, 5, 6, "2023-06-28", "2023-12-31")]
    // The day three months after the grant decides, not its month end: the anniversary on that day is in, the one the day after is not.
    [InlineData("2018-10-15", "2024-07-15", "dueDay", true, 5, 7, "2024-10-31", "2025-04-30")]
    [InlineData("2018-10-15", "2024-07-14", "dueDay", true, 5, 6, "2024-10-31", "2025-04-30")]
    // A day three months later that the month does not have.
    [InlineData("2020-02-29", "2023-11-30", "dueDay", true, 5, 5, "2024-02-29", "2024-08-31")]
    [InlineData("2020-03-01", "2023-11-30", "dueDay", true, 5, 5, "2024-03-31", "2024-09-30")]
    public void AccumulatedAtGrant_ThroughAndEndOfMonth(string filing, string grant, string? through, bool endOfMonth, int first, int last, string due, string lateEnd)
    {
        var plan = Run(AfterLateGrant(through, endOfMonth), Filed(filing, Date(grant)), baseDate: Date(grant), asOf: Date(grant));

        var raise = Raise(plan);
        Assert.Equal((first, last), (raise.PeriodNumber, raise.ThroughPeriodNumber ?? raise.PeriodNumber));
        Assert.Equal((Date(due), Date(lateEnd)), (raise.DueDate, raise.GraceEnd!.Value));
        Assert.Equal(Date(due), Assert.Single(Tasks(plan)).Value.ComputedDate);

        // Once it is recorded the next year has its own days, whatever the payment took.
        var next = Raise(Run(AfterLateGrant(through, endOfMonth), Filed(filing, Date(grant), last), baseDate: Date(grant), asOf: Date(grant)));
        Assert.Equal((last + 1, null), (next.PeriodNumber, next.ThroughPeriodNumber));
        Assert.Equal(DateOperators.EndOfMonth(Date(filing).PlusYears(last)), next.DueDate);
    }

    [Fact(DisplayName = "405am: the late end counts from the due date, moved to its month end, where the cycle says that it does")]
    public void AccumulatedAtGrant_LateEndFromTheDueDate()
    {
        LocalDate LateEnd(string? origin) => Raise(Run(
            AfterLateGrant("dueDay", true, c =>
            {
                c["endOfMonth"] = false;
                if (origin is not null)
                {
                    c["graceAndWindowFrom"] = origin;
                }
            }),
            Filed("2018-09-20", Date("2024-07-10")), baseDate: Date("2024-07-10"), asOf: Date("2024-07-10"))).GraceEnd!.Value;

        Assert.Equal((Date("2025-04-10"), Date("2025-04-10"), Date("2025-04-30")), (LateEnd(null), LateEnd("anchor"), LateEnd("due")));
    }

    [Fact(DisplayName = "405am: the two members change nothing for a right with no payment after its grant, and the stated default changes nothing at all; only the hash of the rule's own text differs")]
    public void AccumulatedAtGrant_NoPayment_SamePlan()
    {
        string Bytes(string? through, bool endOfMonth, string grant, long? recorded = null) => System.Text.RegularExpressions.Regex.Replace(
            System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(
                Run(AfterLateGrant(through, endOfMonth), Filed("2020-03-15", Date(grant), recorded), baseDate: Date(grant), asOf: Date(grant)))),
            "\"contentHash\":\"sha256:[0-9a-f]+\"",
            "\"contentHash\":\"\"");

        // Granted more than three months before the fourth anniversary, and a late grant whose payment is recorded.
        Assert.Equal(Bytes(null, false, "2023-06-10"), Bytes("dueDay", true, "2023-06-10"));
        Assert.Equal(Bytes(null, false, "2024-05-10", 5), Bytes("dueDay", true, "2024-05-10", 5));

        Assert.Equal(Bytes(null, false, "2024-05-10"), Bytes("grant", false, "2024-05-10"));
        Assert.NotEqual(Bytes(null, false, "2024-05-10"), Bytes(null, true, "2024-05-10"));
    }

    /// <summary>Years 5 to 7 together, last day 2024-10-31, late until 2025-04-30; year 8 is due 2025-09-30.</summary>
    private static OutcomePlan OfLateGrant(JsonObject rule, long? recorded = null, long? open = null, string asOf = "2024-10-15", ActionRegarding? regarding = null, params (string Name, FactValue Value)[] extra) =>
        Run(rule, With(Filed("2018-09-20", Date("2024-07-01"), recorded, open), extra), baseDate: Date("2024-07-01"), asOf: Date(asOf), regarding: regarding);

    private static (int First, int Last) Years(OutcomePlan plan) => Raise(plan) is var raise ? (raise.PeriodNumber, raise.ThroughPeriodNumber ?? raise.PeriodNumber) : default;

    [Theory(DisplayName = "405am: when what is recorded, not payable or paid at the parent ends inside the payment after the grant, the years after it are planned, with the days of the whole payment")]
    [InlineData(null, 5, 7)]
    [InlineData(4, 5, 7)]
    [InlineData(5, 6, 7)]
    [InlineData(6, 7, 7)]
    [InlineData(7, 8, 8)]
    [InlineData(8, 9, 9)]
    public void AccumulatedAtGrant_RestAfterWhatIsDone(int? done, int first, int last)
    {
        var (rule, parents) = (AfterLateGrant("dueDay", true), AfterLateGrant("dueDay", true, c => c["inheritPaidTermsFromParent"] = true));
        var plans = new[]
        {
            OfLateGrant(rule, done),
            OfLateGrant(rule, extra: ("asset.renewal.lastNotPayablePeriod", Int(done))),
            OfLateGrant(parents, extra: ("asset.parent.lastPaidPeriod", Int(done))),
        };

        var whole = OfLateGrant(rule);
        foreach (var plan in plans)
        {
            Assert.Empty(plan.Diagnostics);
            Assert.Equal((first, last), Years(plan));
            var (raise, task) = (Raise(plan), Assert.Single(Tasks(plan)).Value);
            Assert.Equal(("period:" + first, "period:" + first + "/due"), (raise.MemberKey, task.MemberKey));
            if (last > 7)
            {
                continue;
            }

            Assert.Equal((Date("2024-10-31"), (LocalDate?)Date("2025-04-30")), (raise.DueDate, raise.GraceEnd));
            Assert.Equal((Date("2024-10-31"), Date("2024-10-31"), (LocalDate?)Date("2025-04-30")), (task.DueDate, task.ComputedDate, task.FinalDueDate));
            Assert.Equal(Raise(whole).Trace.Steps, raise.Trace.Steps);
            Assert.Equal(first == last ? null : first + "-" + last + " accumulated at grant", TraceFact(raise, "cycle.terms"));
            Assert.Equal(first == 5, raise.IntentId == Raise(whole).IntentId);
            Assert.Equal(first == 5, task.IntentId == Assert.Single(Tasks(whole)).Value.IntentId);
        }
    }

    [Fact(DisplayName = "405am: the rest of the payment after the grant is planned whichever terms the payment takes; a block of terms is one fee and is never planned in part")]
    public void AccumulatedAtGrant_RestWithoutTheMembers_NeverOfABlock()
    {
        var plain = Raise(OfLateGrant(AfterLateGrant(null, false), 5));
        Assert.Equal((6, null, Date("2024-10-01")), (plain.PeriodNumber, plain.ThroughPeriodNumber, plain.DueDate));

        var blocks = AfterLateGrant(null, false, c =>
        {
            c.Remove("accumulatedAtGrant");
            c["termsPerBlock"] = 3;
        });
        Assert.Equal((5, 7), Years(OfLateGrant(blocks, 4)));
        Assert.Equal((8, 10), Years(OfLateGrant(blocks, 5)));
        Assert.Equal((8, 10), Years(OfLateGrant(blocks, 6)));

        // Beside the payment after the grant, the blocks are those after it.
        var both = AfterLateGrant("dueDay", true, c => c["termsPerBlock"] = 3);
        Assert.Equal((7, 7), Years(OfLateGrant(both, 6)));
        Assert.Equal((8, 10), Years(OfLateGrant(both, 7)));
        Assert.Equal((11, 13), Years(OfLateGrant(both, 8)));
    }

    [Theory(DisplayName = "405am: an open year of the payment after the grant is planned with the years after what is recorded; one that is not after it gives the whole payment, as before")]
    [InlineData(null, 5, 5, 7)]
    [InlineData(null, 7, 5, 7)]
    [InlineData(4, 6, 5, 7)]
    [InlineData(5, 6, 6, 7)]
    [InlineData(5, 7, 6, 7)]
    [InlineData(6, 7, 7, 7)]
    [InlineData(6, 5, 5, 7)]
    [InlineData(6, 6, 5, 7)]
    [InlineData(6, 8, 8, 8)]
    public void AccumulatedAtGrant_RestWithAnOpenYear(int? recorded, int open, int first, int last) =>
        Assert.Equal((first, last), Years(OfLateGrant(AfterLateGrant("dueDay", true), recorded, open)));

    [Fact(DisplayName = "405am: a year of the payment after the grant that was abandoned or not paid ends the series, as before")]
    public void AccumulatedAtGrant_NoRestAfterAnAbandonedYear()
    {
        var rule = AfterLateGrant("dueDay", true);
        Nothing(PlanDiagnosticKind.Abandoned, OfLateGrant(rule, 6, extra: ("asset.renewal.lastPaidPeriod", Int(5))));
        Nothing(PlanDiagnosticKind.Abandoned, OfLateGrant(rule, 6, extra: ("asset.renewal.lastPaidPeriod", FactValue.Null)));
        Nothing(PlanDiagnosticKind.Abandoned, OfLateGrant(rule, regarding: new ActionRegarding { BlockId = "period", MemberKey = "period:5/due", Outcome = ContentCompletionOutcome.Abandoned }));
    }

    [Theory(DisplayName = "405am: the limit of a reinstatement inside the payment after the grant leaves the years after it, planned while they could be paid on the day of the reinstatement, else passed over")]
    [InlineData(5, null, null, null, "2024-12-01", 6, 7, "")]
    [InlineData(6, null, null, null, "2024-12-01", 7, 7, "")]
    [InlineData(6, 6, null, null, "2024-12-01", 7, 7, "")] // the lapsed year is at the limit
    [InlineData(5, 6, 6, null, "2024-12-01", 7, 7, "")]
    [InlineData(5, null, null, 6, "2024-12-01", 6, 7, "")]
    [InlineData(6, null, null, null, "2025-05-01", 8, 8, "7-7")]
    [InlineData(6, null, null, 8, "2025-05-01", 8, 8, "7-7")]
    [InlineData(7, null, null, null, "2024-12-01", 8, 8, "")]
    public void AccumulatedAtGrant_RestAfterAReinstatementsLimit(int limit, int? recorded, int? paid, int? open, string on, int first, int last, string passedOver)
    {
        var plan = OfLateGrant(AfterLateGrant("dueDay", true), recorded, open, on, extra:
        [
            ("asset.renewal.lastPaidPeriod", Int(paid)), ("asset.renewal.reinstatement.skippedThroughPeriod", Int(limit)),
            ("asset.renewal.reinstatement.reinstatedOn", FactValue.OfDate(Date(on))), ("asset.renewal.reinstatement.hasDesignItemRows", FactValue.OfBoolean(false)),
        ]);

        Assert.Equal((first, last), Years(plan));
        Assert.Equal(passedOver, string.Join(" ", plan.PassedOver.Select(p => p.Period + "-" + p.ThroughPeriod)));
    }

    [Theory(DisplayName = "P11: the accumulated modes whose meaning is not settled are reported, never guessed")]
    [InlineData("grantDateOnly", null)]
    [InlineData("byTerms", 2)]
    [InlineData("yearBeforeGrant", null)]
    public void P11_UnsettledModes_Defect(string mode, int? termCount)
    {
        var rule = Annuity(c =>
        {
            c["accumulatedAtGrant"] = new JsonObject { ["mode"] = mode, ["dueOffset"] = "P2M" };
            if (termCount is { } count)
            {
                c["accumulatedAtGrant"]!["termCount"] = count;
            }
        });
        var plan = Run(rule, Patent(Date("2024-09-18")), baseDate: Date("2024-09-18"));
        Assert.Empty(plan.Intents);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, Assert.Single(plan.Diagnostics).Kind);
    }

    [Fact(DisplayName = "P12: blocks of terms are one period that pays several terms")]
    public void P12_TermsPerBlock()
    {
        var raise = Raise(Run(Annuity(c => c["termsPerBlock"] = 5), Patent(Date("2024-09-18"), 5, 5), baseDate: Date("2024-09-18")));
        Assert.Equal(6, raise.PeriodNumber);
        Assert.Equal(10, raise.ThroughPeriodNumber);
        Assert.Equal(Date("2026-05-20"), Tasks(Run(Annuity(c => c["termsPerBlock"] = 5), Patent(Date("2024-09-18"), 5, 5), baseDate: Date("2024-09-18")))["period:6/due"].ComputedDate);
        Assert.Equal("6-10 in one block", TraceFact(raise, "cycle.terms"));
    }

    [Fact(DisplayName = "P13: what the fee depends on is a label in the trace, never a computed fee")]
    public void P13_FeeDependsOn()
    {
        var plan = Run(Maintenance(c => c["feeDependsOn"] = new JsonArray("claims", "entitySize")), Patent(Date("2023-08-15")));
        Assert.All(plan.Intents, intent => Assert.Equal("claims,entitySize", TraceFact(intent, "cycle.feeDependsOn")));
        Assert.Null(TraceFact(Raise(Run(Maintenance(c => c.Remove("feeDependsOn")), Patent(Date("2023-08-15")))), "cycle.feeDependsOn"));
    }

    [Fact(DisplayName = "P14a: terms paid at the procedural parent count for this right")]
    public void P14a_InheritPaidTermsFromParent()
    {
        var rule = Annuity(c => c["inheritPaidTermsFromParent"] = true);

        // The parent paid annuities 1-4 (golden fixture renewal-due-patent-gb-validation): this right starts at 5, due 2025-05-20.
        var facts = Patent(Date("2024-09-18"), extra: [("asset.parent", FactValue.OfText("parent")), ("asset.parent.lastPaidPeriod", FactValue.OfInteger(4))]);
        var raise = Raise(Run(rule, facts, baseDate: Date("2024-09-18"), asOf: Date("2024-10-01")));
        Assert.Equal(5, raise.PeriodNumber);
        Assert.Equal(Date("2025-05-20"), raise.DueDate);

        // No parent (parent: null): nothing inherited, the first payable annuity on the as-of date.
        Assert.Equal(5, Raise(Run(rule, Patent(Date("2024-09-18")), baseDate: Date("2024-09-18"), asOf: Date("2024-10-01"))).PeriodNumber);
        Assert.Equal(1, Raise(Run(rule, Patent(Date("2024-09-18")), baseDate: Date("2024-09-18"), asOf: Date("2021-01-01"))).PeriodNumber);

        // A parent whose paid period is not given at all: missing.
        var missing = Run(rule, Patent(Date("2024-09-18"), extra: [("asset.parent", FactValue.OfText("parent"))]), baseDate: Date("2024-09-18"));
        Assert.Equal(["asset.parent.lastPaidPeriod"], Assert.Single(missing.Diagnostics).MissingFacts);
    }

    // ── the first term by a date, and the end of a term (task 405al) ────────────────────────────────────────────────

    /// <summary>
    /// The national fees after a European grant: year n is due at the end of the month n - 1 years after the filing date, from <paramref name="firstTerm"/>
    /// through year 20. The first year of a right is the first whose anniversary is on or after its grant.
    /// </summary>
    private static JsonObject AfterGrant(int firstTerm = 2, Action<JsonObject>? cycle = null) => Annuity(c =>
    {
        c["firstTermNumber"] = firstTerm;
        c["firstPeriod"] = "P" + (firstTerm - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "Y";
        c["until"] = new JsonObject { ["kind"] = "count", ["count"] = 21 - firstTerm };
        c["grace"] = new JsonObject { ["period"] = "P6M", ["asTier"] = false };
        c["endOfMonth"] = true;
        c["roll"] = new JsonObject { ["mode"] = "none" };
        c["firstTermOnOrAfter"] = "asset.dates.grant";
        cycle?.Invoke(c);
    });

    private static FactSnapshot Filed(string filing, LocalDate? grant, long? recorded = null, long? open = null) =>
        Patent(grant, recorded, recorded, open, ("asset.dates.filing", FactValue.OfDate(Date(filing))), ("asset.parent", FactValue.OfText("parent")), ("asset.parent.lastPaidPeriod", Int(6)));

    [Theory(DisplayName = "405al: the first term is the first whose anniversary is on or after the date, before the month-end move, and never below the first term number")]
    [InlineData("2018-03-15", "2023-03-08", 2, 6, "2023-03-31")]
    [InlineData("2018-03-15", "2023-03-15", 2, 6, "2023-03-31")] // on the anniversary: the earlier year
    [InlineData("2018-03-15", "2023-03-16", 2, 7, "2024-03-31")]
    [InlineData("2018-03-15", "2023-03-28", 2, 7, "2024-03-31")] // after the anniversary and before the month end
    [InlineData("2018-03-15", "2023-04-05", 2, 7, "2024-03-31")]
    [InlineData("2020-03-15", "2022-05-04", 5, 5, "2024-03-31")] // the first term number is the floor
    [InlineData("2020-03-15", "2020-01-01", 2, 2, "2021-03-31")]
    public void FirstTermOnOrAfter_TheAnniversaryDecides(string filing, string grant, int firstTerm, int period, string due)
    {
        // The parent's record says six years were paid; the cycle does not read it.
        var plan = Run(AfterGrant(firstTerm), Filed(filing, Date(grant)), baseDate: Date(grant), asOf: Date(grant));
        var raise = Raise(plan);
        Assert.Equal((period, Date(due)), (raise.PeriodNumber, raise.DueDate));
        Assert.Equal(grant, TraceFact(raise, "asset.dates.grant"));
        Assert.Null(TraceFact(raise, "asset.parent.lastPaidPeriod"));
    }

    [Fact(DisplayName = "405al: the anniversary is counted from the shifted base")]
    public void FirstTermOnOrAfter_CountsFromTheShiftedBase()
    {
        // Filed 2018-03-16, minus one day: the fifth anniversary is 2023-03-15, before a grant on the 16th.
        int Period(string grant) => Raise(Run(AfterGrant(cycle: c => c["base"]!["shiftDays"] = -1), Filed("2018-03-16", Date(grant)), baseDate: Date(grant), asOf: Date(grant))).PeriodNumber;
        Assert.Equal((6, 7), (Period("2023-03-15"), Period("2023-03-16")));
    }

    [Fact(DisplayName = "405al: only the right's own recorded periods count, and one recorded below the first term does not bring the terms before it back")]
    public void FirstTermOnOrAfter_OwnHistory()
    {
        var grant = Date("2023-03-28");
        int Next(long recorded) => Raise(Run(AfterGrant(), Filed("2018-03-15", grant, recorded), baseDate: grant, asOf: grant)).PeriodNumber;
        Assert.Equal((7, 8), (Next(3), Next(7)));

        // The stop is that of the whole series: the last term is year 20, whatever the first one was.
        Assert.Equal((20, Date("2037-03-31")), (Next(19), Raise(Run(AfterGrant(), Filed("2018-03-15", grant, 19), baseDate: grant, asOf: grant)).DueDate));
        Nothing(PlanDiagnosticKind.SeriesComplete, Run(AfterGrant(), Filed("2018-03-15", grant, 20), baseDate: grant, asOf: grant));

        // A term before the first one is no term of the series, so an open row of one is said and not planned.
        var open = Assert.Single(Run(AfterGrant(), Filed("2018-03-15", grant, open: 6), baseDate: grant, asOf: grant).Diagnostics);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, open.Kind);
        Assert.Contains("is not a term of this series", open.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405al negative: without the date nothing is planned and the fact is reported missing; one that is no date is a content defect")]
    public void FirstTermOnOrAfter_NoDate()
    {
        var facts = Filed("2018-03-15", null);
        foreach (var without in new[] { facts, Without(facts, "asset.dates.grant") })
        {
            var plan = Run(AfterGrant(), without, baseDate: Date("2023-03-08"), asOf: Date("2023-03-08"));
            Assert.Empty(plan.Intents);
            Assert.Equal(["asset.dates.grant"], Assert.Single(plan.Diagnostics).MissingFacts);
        }

        var defect = Assert.Single(Run(AfterGrant(), With(facts, ("asset.dates.grant", FactValue.OfText("soon"))), baseDate: Date("2023-03-08")).Diagnostics);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, defect.Kind);
    }

    /// <summary>Yearly fees counted from the registration, from year 4, for a patent whose term ends 20 years after its filing date.</summary>
    private static JsonObject FromRegistration() => Annuity(c =>
    {
        c["base"]!["fact"] = "asset.dates.registration";
        c["firstTermNumber"] = 4;
        c["firstPeriod"] = "P3Y";
        c["until"] = new JsonObject { ["kind"] = "assetDate", ["fact"] = "asset.dates.filing", ["period"] = "P20Y" };
        c["roll"] = new JsonObject { ["mode"] = "none" };
    });

    [Theory(DisplayName = "405al: a stop a period after a date plans no fee due after that day")]
    [InlineData("2020-03-15", "2023-06-10", 16, "2039-06-10")]
    [InlineData("2020-03-15", "2023-06-10", 17, null)] // 2040-06-10 is after 2040-03-15
    [InlineData("2020-06-10", "2023-06-10", 17, "2040-06-10")] // a fee due on the last day itself is planned, as with an expiry date
    [InlineData("2020-06-09", "2023-06-10", 17, null)]
    [InlineData("2020-02-29", "2023-02-28", 17, "2040-02-28")] // the term ends on 2040-02-29
    public void Until_APeriodAfterADate(string filing, string registration, long recorded, string? due)
    {
        var facts = Patent(Date(registration), recorded, recorded, extra: [("asset.dates.filing", FactValue.OfDate(Date(filing))), ("asset.dates.registration", FactValue.OfDate(Date(registration)))]);
        var plan = Run(FromRegistration(), facts, baseDate: Date(registration));
        if (due is null)
        {
            Nothing(PlanDiagnosticKind.SeriesComplete, plan);
            return;
        }

        var raise = Raise(plan);
        Assert.Equal(((int)recorded + 1, Date(due)), (raise.PeriodNumber, raise.DueDate));
        Assert.Equal(filing, TraceFact(raise, "asset.dates.filing"));
    }

    [Fact(DisplayName = "405al negative: a stop a period after a date that is not known plans nothing and names the fact")]
    public void Until_APeriodAfterADate_NoDate()
    {
        var facts = Patent(Date("2023-06-10"), extra: [("asset.dates.filing", FactValue.Null), ("asset.dates.registration", FactValue.OfDate(Date("2023-06-10")))]);
        var plan = Run(FromRegistration(), facts, baseDate: Date("2023-06-10"));
        Assert.Empty(plan.Intents);
        Assert.Equal(["asset.dates.filing"], Assert.Single(plan.Diagnostics).MissingFacts);
    }

    /// <summary>The service start date the facts give: before the next period's due date (2024-05-20), after it, none, or not given at all.</summary>
    public static TheoryData<string> ServiceStarts() => new() { "2024-01-01", "2025-01-01", "none", "missing" };

    [Theory(DisplayName = "405i (P14b) must-fire: a stored rule that sets the service-start flag plans nothing and says why (RV069), whatever the service start date")]
    [MemberData(nameof(ServiceStarts))]
    public void P14b_ServiceStartFlag_IsRefused(string serviceStart)
    {
        var rule = Annuity(c => c["paidOtherChannelBeforeServiceStart"] = true);
        foreach (var instruction in new[] { "ASK", "DO_NOT_RENEW", "PAY_AUTO" })
        {
            var plan = Run(rule, ServiceStartFacts(serviceStart, instruction), baseDate: Date("2024-09-18"));

            Assert.Empty(plan.Intents);
            var said = Assert.Single(plan.Diagnostics);
            Assert.Equal(PlanDiagnosticKind.ContentDefect, said.Kind);
            Assert.Equal(rule["ruleKey"]!.GetValue<string>(), said.RuleKey);
            Assert.StartsWith("RV069: ", said.Message, StringComparison.Ordinal);
        }
    }

    [Theory(DisplayName = "405i (P14b) must-not-fire: the same rule without the flag plans its period and Task and never reads the service start date")]
    [MemberData(nameof(ServiceStarts))]
    public void P14b_WithoutTheFlag_PlansAsBefore(string serviceStart)
    {
        var plan = Run(Annuity(), ServiceStartFacts(serviceStart, "ASK"), baseDate: Date("2024-09-18"));

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(["period:4", "period:4/due"], Members(plan));
        Assert.Null(Raise(plan).PaidOtherChannel);
        Assert.Null(TraceFact(Raise(plan), "asset.renewalInstruction.serviceStartDate"));
    }

    [Fact(DisplayName = "405i: beside a rule with the flag, a rule without it plans exactly what it plans alone")]
    public void P14b_OnlyTheFlaggedRulePlansNothing()
    {
        var facts = Patent(Date("2023-08-15"), extra: [("asset.renewalInstruction.serviceStartDate", FactValue.Null)]);
        var flagged = Annuity(c => c["paidOtherChannelBeforeServiceStart"] = true);
        flagged["ruleKey"] = "US-PAT-ANNUITY-FLAGGED";
        flagged["slot"] = "US-PAT-ANNUITY-FLAGGED";

        var alone = Run(Maintenance(), facts);
        var both = Evaluator.Evaluate(Ctx([Maintenance(), flagged], facts, Granted, Date("2023-08-15")));

        Assert.NotEmpty(alone.Intents);
        Assert.Equal(Members(alone), Members(both));
        Assert.All(both.Intents, i => Assert.Equal("US-PAT-MAINTENANCE", i.Rule.RuleKey));
        var said = Assert.Single(both.Diagnostics);
        Assert.Equal("US-PAT-ANNUITY-FLAGGED", said.RuleKey);
        Assert.StartsWith("RV069: ", said.Message, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "405i (P14b): the renewal scope is read before the refusal: a right whose scope is off, or not one the engine knows, answers ScopeOff for a rule with the flag too")]
    [InlineData("OFF")]
    [InlineData("PROVIDER_X")]
    public void P14b_ScopeIsReadBeforeTheRefusal(string scope)
    {
        var plan = Run(Annuity(c => c["paidOtherChannelBeforeServiceStart"] = true), Scoped(scope));

        Assert.Empty(plan.Intents);
        Assert.Equal(PlanDiagnosticKind.ScopeOff, Assert.Single(plan.Diagnostics).Kind);
    }

    /// <summary>A right with periods 1 to 3 paid (period 4 is next), the standing instruction and the service start date.</summary>
    private static FactSnapshot ServiceStartFacts(string serviceStart, string instruction)
    {
        const string Fact = "asset.renewalInstruction.serviceStartDate";
        var facts = Patent(Date("2024-09-18"), 3, 3, extra: [(InstructionCode, FactValue.OfText(instruction)), (InstructionSource, FactValue.OfText("RIGHT"))]);
        return serviceStart switch
        {
            "missing" => Without(facts, Fact),
            "none" => With(facts, (Fact, FactValue.Null)),
            _ => With(facts, (Fact, FactValue.OfDate(Date(serviceStart)))),
        };
    }

    [Fact(DisplayName = "Legacy G8: a rule plans only the cycles whose unrolled due date is in its range")]
    public void AppliesWhenCycleDate()
    {
        Nothing(PlanDiagnosticKind.OutsideRuleRange, Run(Maintenance(c => c["appliesWhenCycleDate"] = new JsonObject { ["to"] = "2026-12-31" }), Patent(Date("2023-08-15"))));
        Assert.Single(Run(Maintenance(c => c["appliesWhenCycleDate"] = new JsonObject { ["from"] = "2027-01-01" }), Patent(Date("2023-08-15"))).Intents.OfType<RaiseRenewalIntent>());
    }

    // ── renewal state (IP fact contract 1.3.0) ──────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Contract 1.3.0: abandon, then In force, still raises no next period")]
    public void Abandoned_ThenInForce_RaisesNothing()
    {
        // Period 1 recorded as abandoned (recorded 1, paid none); IP keeps the right IN_FORCE until the office confirms the lapse.
        var facts = Patent(Date("2020-02-18"), 1, null, extra: [("asset.status.lifecycle", FactValue.OfText("IN_FORCE"))]);
        Nothing(PlanDiagnosticKind.Abandoned, Run(Maintenance(), facts, baseDate: Date("2020-02-18")));

        // An earlier period paid, the latest abandoned: still nothing.
        Nothing(PlanDiagnosticKind.Abandoned, Run(Maintenance(), Patent(Date("2016-02-16"), 2, 1), baseDate: Date("2016-02-16")));
    }

    [Fact(DisplayName = "Contract 1.3.0: an Action about an abandoned outcome (LAPSE_INSTRUCTED) raises no next period")]
    public void LapseInstructedAction_RaisesNothing()
    {
        var regarding = new ActionRegarding { BlockId = "renewal-1", MemberKey = "period:1/due", Outcome = ContentCompletionOutcome.Abandoned };
        Nothing(PlanDiagnosticKind.Abandoned, Run(Maintenance(), Patent(Date("2020-02-18"), 0, 0), baseDate: Date("2020-02-18"), regarding: regarding));
    }

    [Fact(DisplayName = "Contract 1.3.0: an open period is planned again (a recalculation), never N+1")]
    public void OpenPeriod_PlannedAgain()
    {
        var raise = Raise(Run(Maintenance(), Patent(Date("2020-02-18"), 1, 1, open: 2), baseDate: Date("2020-02-18")));
        Assert.Equal(2, raise.PeriodNumber);

        var stray = Run(Maintenance(), Patent(Date("2020-02-18"), 1, 1, open: 9), baseDate: Date("2020-02-18"));
        Assert.Equal(PlanDiagnosticKind.ContentDefect, Assert.Single(stray.Diagnostics).Kind);
    }

    [Fact(DisplayName = "Contract 1.3.0: renewal state that is not supplied at all is a missing fact, not 'no history'")]
    public void RenewalStateAbsent_Missing()
    {
        var facts = Without(Patent(Date("2023-08-15")), "asset.renewal.lastRecordedPeriod", "asset.renewal.lastPaidPeriod", "asset.renewal.lastPaidOn", "asset.renewal.openPeriodNumber");
        var diagnostic = Assert.Single(Run(Maintenance(), facts).Diagnostics);
        Assert.Equal(PlanDiagnosticKind.MissingFact, diagnostic.Kind);
        Assert.Equal(["asset.renewal.lastRecordedPeriod", "asset.renewal.lastPaidPeriod", "asset.renewal.openPeriodNumber"], diagnostic.MissingFacts);

        // renewal: null (no renewal row) is "no history".
        Assert.Single(Run(Maintenance(), With(facts, ("asset.renewal", FactValue.Null))).Intents.OfType<RaiseRenewalIntent>());
    }

    // ── task 405c: renewal scope, do not renew, and the period's latest decision ─────────────────────────────────────

    private const string ScopeCode = "asset.renewalScope.code";
    private const string InstructionCode = "asset.renewalInstruction.code";
    private const string InstructionFrom = "asset.renewalInstruction.fromPeriod";
    private const string InstructionSource = "asset.renewalInstruction.source";

    /// <summary>The maintenance rule with an instruction Task type, reminders and assignee roles: everything a closed record must not carry over.</summary>
    private static JsonObject Instructed() => Maintenance(c =>
    {
        c["instructionTaskType"] = "PAT.MAINT.INSTRUCT";
        c["instructionLead"] = "P1M";
        c["instructionCloseMode"] = "quick";
        c["reminders"] = "STANDARD";
        c["assignees"] = JsonNode.Parse("{\"assignedTo1\":\"assignedAttorney2\"}");
    });

    private static FactSnapshot Scoped(string scope, string instruction = "ASK", long? from = null, long? lastRecorded = null, long? lastPaid = null, long? open = null) =>
        Patent(Date("2023-08-15"), lastRecorded, lastPaid, open,
            [(ScopeCode, FactValue.OfText(scope)), (InstructionCode, FactValue.OfText(instruction)), (InstructionFrom, Int(from)),
                (InstructionSource, FactValue.OfText(instruction == "ASK" && from is null ? "DEFAULT" : "RIGHT"))]);

    private static IEnumerable<string> Members(OutcomePlan plan) => plan.Intents.Select(i => i.MemberKey);

    [Theory(DisplayName = "405c must-fire: scope Off, or a scope the engine does not know, plans no intent and says so once, for information")]
    [InlineData("OFF", "Renewal planning is off for the right (renewal scope OFF).")]
    [InlineData("PROVIDER_X", "The right's renewal scope PROVIDER_X is not one the engine knows, so it is treated as off.")]
    [InlineData("monitor_only", "The right's renewal scope monitor_only is not one the engine knows, so it is treated as off.")]
    public void Scope_Off_PlansNothingAndSaysSo(string scope, string message)
    {
        foreach (var rule in new[] { Maintenance(), Instructed() })
        {
            var plan = Run(rule, Scoped(scope, "DO_NOT_RENEW"));

            Assert.Empty(plan.Intents);
            var diagnostic = Assert.Single(plan.Diagnostics);
            Assert.Equal(PlanDiagnosticKind.ScopeOff, diagnostic.Kind);
            Assert.Equal("US-PAT-MAINTENANCE", diagnostic.RuleKey);
            Assert.StartsWith(message, diagnostic.Message, StringComparison.Ordinal);
            Assert.Empty(diagnostic.MissingFacts);
        }
    }

    [Fact(DisplayName = "405c: scope Off is decided before anything else, so a right with missing facts reports Off, not the missing facts")]
    public void Scope_Off_BeforeMissingFacts()
    {
        var facts = Without(Scoped("OFF"), "asset.renewal.lastRecordedPeriod", "asset.renewal.lastPaidPeriod", "asset.renewal.openPeriodNumber", "asset.status.stageCode", InstructionCode);
        Assert.Equal(PlanDiagnosticKind.ScopeOff, Assert.Single(Run(Maintenance(), facts).Diagnostics).Kind);
    }

    [Theory(DisplayName = "405c must-fire: Monitor only plans the period, /due and /grace and no /instruction, whatever the standing instruction says")]
    [InlineData("ASK")]
    [InlineData("PAY_AUTO")]
    [InlineData("DO_NOT_RENEW")]
    [InlineData("PAID_OTHER_CHANNEL")]
    public void Scope_MonitorOnly_NoInstructionTask(string instruction)
    {
        var plan = Run(Instructed(), Scoped("MONITOR_ONLY", instruction));

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(["period:1", "period:1/due", "period:1/grace"], Members(plan));
        Assert.All(plan.Intents.OfType<CreateTaskIntent>(), t => Assert.Null(t.ClosedOutcome));

        // The trace names the scope that changed the plan, and not the instruction, which was not read.
        Assert.All(plan.Intents, i => Assert.Equal("MONITOR_ONLY", TraceFact(i, ScopeCode)));
        Assert.All(plan.Intents, i => Assert.DoesNotContain(i.Trace.Facts, f => f.Name == InstructionCode));

        // Without the instruction facts at all: the same period, because the provider decides.
        Assert.Equal(Members(plan), Members(Run(Instructed(), Without(Scoped("MONITOR_ONLY"), InstructionCode, InstructionFrom))));
    }

    [Theory(DisplayName = "405c must-fire: a Monitor only plan of a rule with no instruction Task type is the plan made before task 405c, byte for byte (the pinned plan), whatever the instruction says")]
    [InlineData("ASK")]
    [InlineData("PAY_AUTO")]
    [InlineData("DO_NOT_RENEW")]
    [InlineData("PAID_OTHER_CHANNEL")]
    public void Scope_MonitorOnly_NoInstructionTaskType_PlansTheSameBytes(string instruction)
    {
        var plan = Run(Maintenance(), Scoped("MONITOR_ONLY", instruction));

        Assert.Equal(PlanJson.Canonical(Run(Maintenance(), Scoped("ENGINE_MANAGED"))), PlanJson.Canonical(plan));
        Assert.Equal(EligiblePlanHash, PlanJson.Hash(plan));
    }

    [Theory(DisplayName = "405c must-fire: a missing renewal scope (absent or null) plans nothing and names the fact")]
    [InlineData(true)]
    [InlineData(false)]
    public void Scope_Missing_PlansNothing(bool absent)
    {
        var facts = absent ? Without(Scoped("OFF"), ScopeCode) : With(Scoped("OFF"), (ScopeCode, FactValue.Null));
        foreach (var rule in new[] { Maintenance(), Instructed() })
        {
            var plan = Run(rule, facts);
            Assert.Empty(plan.Intents);
            var diagnostic = Assert.Single(plan.Diagnostics);
            Assert.Equal(PlanDiagnosticKind.MissingFact, diagnostic.Kind);
            Assert.Equal([ScopeCode], diagnostic.MissingFacts);
        }
    }

    [Fact(DisplayName = "405c: a missing standing instruction of an Engine-managed right is a missing fact, also for a rule with no instruction Task type")]
    public void Instruction_Missing_PlansNothing()
    {
        var plan = Run(Maintenance(), Without(Scoped("ENGINE_MANAGED"), InstructionCode, InstructionFrom));
        Assert.Empty(plan.Intents);
        Assert.Equal([InstructionCode, InstructionFrom], Assert.Single(plan.Diagnostics).MissingFacts);
    }

    [Theory(DisplayName = "405c must-fire: Do not renew plans the period, ONE Task created closed as Abandoned and, as the marked other alternative, the ordinary open due and grace Tasks; never an instruction Task")]
    [InlineData(false)]
    [InlineData(true)]
    public void DoNotRenew_CarriesBothAlternatives(bool declaresInstructionTask)
    {
        var rule = declaresInstructionTask ? Instructed() : Maintenance(c => c["reminders"] = "STANDARD");
        var asked = Run(rule, Scoped("ENGINE_MANAGED"));
        var plan = Run(rule, Scoped("ENGINE_MANAGED", "DO_NOT_RENEW"));

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(["period:1", "period:1/do-not-pay", "period:1/due", "period:1/grace"], Members(plan));
        var record = Tasks(plan)["period:1/do-not-pay"];
        var due = Tasks(asked)["period:1/due"];
        Assert.Equal(PlanAlternative.DoNotPayRecord, record.Alternative);

        // uac-r2 2026-12-22: the other side is the period's ordinary Tasks, their ids included (so an earlier plan's Tasks are the same claims),
        // open, with their reminders and assignees; only the mark and the trace differ.
        foreach (var member in new[] { "period:1/due", "period:1/grace" })
        {
            var (open, ordinary) = (Tasks(plan)[member], Tasks(asked)[member]);
            Assert.Equal(ordinary.IntentId, open.IntentId);
            Assert.Equal(PlanAlternative.OpenTasks, open.Alternative);
            Assert.Null(open.ClosedOutcome);
            Assert.Equal(ordinary with { Alternative = PlanAlternative.OpenTasks, Trace = open.Trace }, open);
        }

        Assert.Equal(4, plan.Intents.Select(i => i.IntentId).Distinct().Count());
        Assert.Equal(ContentCompletionOutcome.Abandoned, record.ClosedOutcome);
        Assert.Equal(PlanEventKind.Task, record.EventKind);
        Assert.Equal(due.TypeCode, record.TypeCode);
        Assert.Equal(due.DueDate, record.DueDate);
        Assert.Equal(due.ComputedDate, record.ComputedDate);
        Assert.Null(record.Reminders);
        Assert.Null(record.Assignees);
        Assert.NotEqual(due.IntentId, record.IntentId);

        // The renewal itself is the period's as usual, and the trace says why there is no open Task.
        Assert.Equal(Raise(asked) with { Trace = Raise(plan).Trace, StandingDecision = "DO_NOT_RENEW" }, Raise(plan));
        Assert.All(plan.Intents, i => Assert.Equal("DO_NOT_RENEW", TraceFact(i, InstructionCode)));

        // Every other Task is open work.
        Assert.All(asked.Intents.OfType<CreateTaskIntent>(), t => Assert.Null(t.ClosedOutcome));
        Assert.All(asked.Intents.OfType<CreateTaskIntent>(), t => Assert.Null(t.Alternative));

        var json = System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(plan));
        Assert.Contains("\"closedOutcome\":\"Abandoned\"", json, StringComparison.Ordinal);
        Assert.Contains("\"alternative\":\"DoNotPayRecord\"", json, StringComparison.Ordinal);
        Assert.Contains("\"alternative\":\"OpenTasks\"", json, StringComparison.Ordinal);
        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(PlanJson.Parse(json)));
    }

    [Fact(DisplayName = "405c must-not-fire: a rule with no instruction Task type and ASK or PAY_AUTO plans exactly what it did before (the pinned plan), and says which instruction it was, with the level for PAY_AUTO")]
    public void Ask_PlansTheSameBytes()
    {
        foreach (var instruction in new[] { "ASK", "PAY_AUTO" })
        {
            var plan = Run(Maintenance(), Scoped("ENGINE_MANAGED", instruction));
            var decision = "\"standingDecision\":\"" + (instruction == "ASK" ? "NONE" : instruction) + "\",";
            var json = System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(plan));
            Assert.Contains(decision, json, StringComparison.Ordinal);
            const string level = "{\"name\":\"asset.renewalInstruction.code\",\"value\":\"PAY_AUTO\"},{\"name\":\"asset.renewalInstruction.fromPeriod\"},{\"name\":\"asset.renewalInstruction.source\",\"value\":\"RIGHT\"},";
            Assert.Equal(instruction == "ASK" ? 0 : plan.Intents.Count, json.Split(level).Length - 1);
            var before = json.Replace(decision, string.Empty, StringComparison.Ordinal).Replace(level, string.Empty, StringComparison.Ordinal);
            Assert.Equal(EligiblePlanHashBefore405f, HashOf(before));
            Assert.DoesNotContain("closedOutcome", System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(plan)), StringComparison.Ordinal);
            Assert.DoesNotContain("alternative", System.Text.Encoding.UTF8.GetString(PlanJson.Canonical(plan)), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory(DisplayName = "405c: Do not renew decides from its first period on: a period below it is planned as before, byte for byte")]
    [InlineData(1L, true)]
    [InlineData(2L, true)]
    [InlineData(3L, false)]
    public void DoNotRenew_FromPeriod(long from, bool decides)
    {
        var plan = Run(Maintenance(), Scoped("ENGINE_MANAGED", "DO_NOT_RENEW", from, lastRecorded: 1, lastPaid: 1));
        if (decides)
        {
            Assert.Equal(["period:2", "period:2/do-not-pay", "period:2/due", "period:2/grace"], Members(plan));
            return;
        }

        Assert.Equal(["period:2", "period:2/due", "period:2/grace"], Members(plan));
        Assert.Equal(PlanJson.Hash(Run(Maintenance(), Scoped("ENGINE_MANAGED", lastRecorded: 1, lastPaid: 1))), PlanJson.Hash(plan));
    }

    [Fact(DisplayName = "405c (D2): the plan follows the period's latest decision through IP's renewal state: abandoned plans nothing; reversed plans it again; paid plans the next; on hold plans the same")]
    public void LatestDecision_FollowsTheRenewalState()
    {
        // Annuities of a right filed 2020-05-20, periods 1 and 2 paid; period 3 is the one decided.
        OutcomePlan Plan(long? recorded, long? paid, long? open) => Run(Annuity(), Patent(Date("2024-09-18"), recorded, paid, open), baseDate: Date("2024-09-18"));

        var first = Plan(2, 2, 3);
        Assert.Equal(["period:3", "period:3/due"], Members(first));

        Nothing(PlanDiagnosticKind.Abandoned, Plan(3, 2, null)); // abandoned: recorded, not paid

        // Reversed: IP opens the row again, and the period is planned again with the same ids (the claims find the same rows).
        var reversed = Plan(2, 2, 3);
        Assert.Equal(PlanJson.Canonical(first), PlanJson.Canonical(reversed));

        Assert.Equal(["period:4", "period:4/due"], Members(Plan(3, 3, null))); // then paid

        // On hold: the row stays open (a hold records nothing), so the same period is planned.
        Assert.Equal(["period:3", "period:3/due"], Members(Plan(2, 2, 3)));

        // A do-not-renew period that IP recorded as abandoned plans nothing more: the record Task is not planned twice.
        Nothing(PlanDiagnosticKind.Abandoned, Run(Annuity(), Patent(Date("2024-09-18"), 3, 2, extra: [(InstructionCode, FactValue.OfText("DO_NOT_RENEW")), (InstructionSource, FactValue.OfText("RIGHT"))]), baseDate: Date("2024-09-18")));
    }

    // ── re-entry through the completion Action (task 108) ───────────────────────────────────────────────────────────

    /// <summary>The S8/S9 draft triggered by an Action of the synthetic TM catalog of task 108 (a completion Action of TM.RENEWAL).</summary>
    private static JsonObject CycleOn(string trigger) => Variant(SpikeRule("US/US-TM-RENEWAL-S8-S9.json"), "XX-TEST-TM-CYCLE", rule =>
    {
        rule["slot"] = "XX-TEST-TM-CYCLE";
        rule["match"]!["trigger"] = trigger;
    });

    private static OutcomePlan Reenter(ContentCompletionOutcome outcome, JsonObject cycleRule, long lastRecorded, long? lastPaid, LocalDate? registration = null)
    {
        var catalog = Completions.TestCatalogs.TmRenewal();
        var completion = new TaskCompletion
        {
            TaskId = "task-tm-renewal-period-1",
            TaskTypeCode = "TM.RENEWAL",
            Outcome = outcome,
            CompletionDate = Date("2026-12-20"),
            Cause = CompletionCause.Person,
        };
        var action = CompletionActions.Decide(completion, catalog).Action!;
        var facts = With(
            GoldenFacts("renewal-due-trademark-us"),
            ("asset.renewal.lastRecordedPeriod", FactValue.OfInteger(lastRecorded)),
            ("asset.renewal.lastPaidPeriod", Int(lastPaid)),
            ("asset.renewal.openPeriodNumber", FactValue.Null),
            ("asset.dates.registration", registration is { } r ? FactValue.OfDate(r) : Get(GoldenFacts("renewal-due-trademark-us"), "asset.dates.registration")));
        var rules = new[] { Compile(Completions.TestCatalogs.Rule("rule.us-tm-renewal-term.json")), Compile(cycleRule) };
        var plan = Evaluator.Evaluate(Context(action, facts, rules, catalog: catalog));
        Assert.Equal(PlanJson.Canonical(plan), PlanJson.Canonical(Evaluator.Evaluate(Context(action, facts, rules, catalog: catalog))));
        return plan;
    }

    [Fact(DisplayName = "Re-entry (R3b-9): a completed renewal re-enters through its completion Action; the expiry is advanced and the cycle raises the next period from its own base fact")]
    public void Reenter_CompletedRenewal_RaisesNextPeriod()
    {
        // Period 1 (expiry 2027-02-14) completed and recorded paid by W3. The completion Action advances the expiry to 2037-02-14 (task
        // 108). The S8/S9 cycle counts from asset.dates.registration, here 2017-03-01 so that registration + 20 years (2037-03-01) and
        // the advanced expiry (2037-02-14) differ: the test then shows which fact the cycle read. Period 2 is computed on 2037-03-01, a
        // Sunday, so it is due 2037-03-02.
        var plan = Reenter(ContentCompletionOutcome.Completed, CycleOn("US.TM.RENEWAL.FILED"), 1, 1, registration: Date("2017-03-01"));

        Assert.Empty(plan.Diagnostics);
        var expiry = Assert.IsType<UpdateFieldIntent>(plan.Intents[0]);
        Assert.Equal(Date("2037-02-14"), expiry.DateValue);
        var raise = Raise(plan);
        Assert.Equal(2, raise.PeriodNumber);
        var due = Tasks(plan)["period:2/due"];
        Assert.Equal(Date("2037-03-01"), due.ComputedDate);
        Assert.Equal(Date("2037-03-02"), due.DueDate);
        Assert.Equal(Date("2037-03-02"), raise.NextRenewalDate);
        Assert.Equal("2017-03-01", TraceFact(raise, "asset.dates.registration"));
        Assert.Null(TraceFact(raise, "asset.dates.expiry"));
    }

    [Fact(DisplayName = "Re-entry negative: an abandoned renewal records the lapse instruction; a cycle it triggers raises no next period, the right still In force")]
    public void Reenter_AbandonedRenewal_RaisesNothing()
    {
        // The fixture's lifecycle stays IN_FORCE: the abandon is read from the renewal state (recorded 1, paid none), never the lifecycle.
        var plan = Reenter(ContentCompletionOutcome.Abandoned, CycleOn("US.TM.RENEWAL.LAPSE.INSTRUCTED"), 1, null);
        Nothing(PlanDiagnosticKind.Abandoned, plan);
    }

    // ── negative cases ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Negative: a cycle date on a closed day is rolled; the unrolled date is never emitted as a due date")]
    public void ClosedDay_IsRolled_NeverEmittedUnrolled()
    {
        var plan = Run(Maintenance(), Patent(Date("2023-08-15")));
        var unrolled = Date("2027-02-15");
        Assert.All(plan.Intents.OfType<CreateTaskIntent>(), t => Assert.NotEqual(t.ComputedDate, t.DueDate));
        Assert.DoesNotContain(plan.Intents.OfType<CreateTaskIntent>(), t => t.DueDate == unrolled);
        Assert.NotEqual(unrolled, Raise(plan).DueDate);
        Assert.NotEqual(unrolled, Raise(plan).NextRenewalDate);
        Assert.Contains(Raise(plan).Trace.Steps, s => s.Operator == "roll");
    }

    [Fact(DisplayName = "Negative: a month-end anchor does not drift (31 August + 6-month cycles stays on the 31st)")]
    public void MonthEndAnchor_DoesNotDrift()
    {
        var rule = Maintenance(c =>
        {
            c["firstPeriod"] = "P6M";
            c["period"] = "P6M";
            c["until"] = new JsonObject { ["kind"] = "count", ["count"] = 10 };
            c.Remove("grace");
            c.Remove("windowOpenBefore");
        });

        // Period 1: 2026-08-31 + 6 months = 2027-02-28 (clamped). Chaining from that date would give 2027-08-28; from the base it is 2027-08-31.
        var facts = Patent(Date("2026-08-31"), 1, 1);
        var due = Tasks(Run(rule, facts, baseDate: Date("2026-08-31")))["period:2/due"];
        Assert.Equal(Date("2027-08-31"), due.ComputedDate);
        Assert.Equal(Date("2027-08-31"), due.DueDate);
        Assert.Equal(Date("2028-08-31"), Tasks(Run(rule, Patent(Date("2026-08-31"), 3, 3), baseDate: Date("2026-08-31")))["period:4/due"].ComputedDate);
    }

    [Fact(DisplayName = "Negative: a roll outside the calendar's coverage plans nothing and says so")]
    public void OutsideCoverage_Reported()
    {
        // Granted 2034-06-30: due 2037-12-30, grace end 2038-06-30 beyond FIX-USPTO's coverage (to 2037-12-31).
        var plan = Run(Maintenance(), Patent(Date("2034-06-30")), baseDate: Date("2034-06-30"));
        Assert.Empty(plan.Intents);
        var diagnostic = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.OutsideCalendarCoverage, diagnostic.Kind);
        Assert.Equal("period:1", diagnostic.MemberKey);
    }

    [Fact(DisplayName = "Negative: a series per class is reported as not evaluated in R1")]
    public void ClassGranularity_Defect()
    {
        var plan = Run(Maintenance(c => c["granularity"] = "class"), Patent(Date("2023-08-15")));
        Assert.Empty(plan.Intents);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, Assert.Single(plan.Diagnostics).Kind);
    }

    // ── stub removed; governing date ────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "AC-6: evaluating every CycleSchedule example and draft does not throw (the task 107 stub is gone)")]
    public void NoStubThrow()
    {
        foreach (var rule in new[] { ExampleRule("rule.valid.cycle-schedule.json"), ExampleRule("rule.valid.cycle-schedule-helios.json"), SpikeRule("US/US-TM-MADRID-S71.json"), SpikeRule("US/US-TM-RENEWAL-S8-S9.json") })
        {
            foreach (var trigger in ((ActionTypeTrigger)Compile(rule).Document.Match.Trigger).Codes)
            {
                var plan = Evaluator.Evaluate(Ctx([rule], Patent(Date("2023-08-15")), trigger, Date("2023-08-15")));
                plan.Validate();
            }
        }
    }

    [Fact(DisplayName = "cycleDate: the version in force on the cycle's own due date is chosen, not the one on the Action's date")]
    public void CycleDate_SelectsVersion()
    {
        var v1 = Maintenance(c => c["dueTaskType"] = "PAT.MAINT.FEE.OLD");
        v1["effective"] = new JsonObject { ["from"] = "2013-03-19", ["to"] = "2027-03-31" };
        var v2 = Maintenance();
        v2["version"] = 2;
        v2["effective"] = new JsonObject { ["from"] = "2027-04-01" };

        // Granted 2020-02-18 (v1's window); period 2 falls due 2027-08-18, in v2's window.
        var plan = Evaluator.Evaluate(Ctx([v1, v2], Patent(Date("2020-02-18"), 1, 1), Granted, Date("2020-02-18")));
        var raise = Raise(plan);
        Assert.Equal(2, raise.Rule.Version);
        Assert.Equal(Date("2027-08-18"), raise.Trace.EffectiveDate);
        Assert.Equal("PAT.MAINT.FEE", Tasks(plan)["period:2/due"].TypeCode);

        // Period 1 of a 2016 grant (2019-08-16) is v1's.
        var early = Evaluator.Evaluate(Ctx([v1, v2], Patent(Date("2016-02-16")), Granted, Date("2016-02-16"), asOf: Date("2019-01-01")));
        Assert.Equal(1, Raise(early).Rule.Version);
    }

    /// <summary>
    /// Two versions of the maintenance rule: v1 (Task type PAT.MAINT.FEE.OLD) in force to 2027-03-31, v2 from 2027-04-01. For a grant on
    /// 2020-02-18 with period 1 paid, period 2 falls due 2027-08-18: v2 governs it, and the Action's own date is in v1's window.
    /// </summary>
    private static (JsonObject V1, JsonObject V2) TwoVersions(Action<JsonObject>? v1Cycle = null, Action<JsonObject>? v2Cycle = null)
    {
        var v1 = Maintenance(c =>
        {
            c["dueTaskType"] = "PAT.MAINT.FEE.OLD";
            v1Cycle?.Invoke(c);
        });
        v1["effective"] = new JsonObject { ["from"] = "2013-03-19", ["to"] = "2027-03-31" };
        var v2 = Maintenance(v2Cycle);
        v2["version"] = 2;
        v2["effective"] = new JsonObject { ["from"] = "2027-04-01" };
        return (v1, v2);
    }

    /// <summary>The plan of the grant on 2020-02-18 with period 1 paid (<see cref="TwoVersions"/>).</summary>
    private static OutcomePlan PlanPeriod2(JsonObject v1, JsonObject v2, params (string Name, FactValue Value)[] facts) =>
        Evaluator.Evaluate(Ctx([v1, v2], With(Patent(Date("2020-02-18"), 1, 1), facts), Granted, Date("2020-02-18")));

    [Fact(DisplayName = "405i (cycleDate) must-fire: when the version in force on the cycle's due date sets the service-start flag, the answer is RV069 and no plan, never the older version's plan")]
    public void CycleDate_FlaggedVersionInForce_IsRefused()
    {
        var (v1, v2) = TwoVersions(v2Cycle: c => c["paidOtherChannelBeforeServiceStart"] = true);

        var plan = PlanPeriod2(v1, v2);

        Assert.Empty(plan.Intents);
        var said = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, said.Kind);
        Assert.StartsWith("RV069: ", said.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405i (cycleDate) must-not-fire: the flag on an older version leaves the version in force alone: it plans the same bytes as without the flag")]
    public void CycleDate_FlaggedOlderVersion_LeavesTheVersionInForce()
    {
        var (v1, v2) = TwoVersions();
        var (flagged, _) = TwoVersions(v1Cycle: c => c["paidOtherChannelBeforeServiceStart"] = true);

        var plan = PlanPeriod2(flagged, v2);

        Assert.Equal(2, Raise(plan).Rule.Version);
        Assert.Equal(PlanJson.Canonical(PlanPeriod2(v1, v2)), PlanJson.Canonical(plan));
    }

    /// <summary>
    /// The ways the version in force on the cycle's due date cannot date its own cycle: the edit of v2 (or the whole of v2), the facts, and
    /// what the plan must say.
    /// </summary>
    public static TheoryData<string> UndatedVersions() => new()
    {
        "missing fact", "granularity", "accumulated mode", "calendar not in the release", "instalment table", "open period not a term",
        "fact of another kind", "no cycle",
    };

    private static (JsonObject V1, JsonObject V2, (string Name, FactValue Value)[] Facts, PlanDiagnosticKind Kind, string Says) Undated(string why)
    {
        var filingAsText = ("asset.dates.filing", FactValue.OfText("soon"));
        var parent = ("asset.parent", FactValue.OfText("parent"));
        (Action<JsonObject> Edit, (string, FactValue)[] Facts, PlanDiagnosticKind Kind, string Says) given = why switch
        {
            "missing fact" => (c => c["inheritPaidTermsFromParent"] = true, [parent], PlanDiagnosticKind.MissingFact, "asset.parent.lastPaidPeriod"),
            "granularity" => (c => c["granularity"] = "class", [], PlanDiagnosticKind.ContentDefect, "one series per class"),
            "accumulated mode" => (c => c["accumulatedAtGrant"] = new JsonObject { ["mode"] = "yearBeforeGrant", ["dueOffset"] = "P3M" }, [], PlanDiagnosticKind.ContentDefect, "accumulated-at-grant mode"),
            "calendar not in the release" => (c => c["roll"]!["calendar"] = "NOT-THERE", [], PlanDiagnosticKind.ContentDefect, "NOT-THERE"),
            "instalment table" => (c =>
            {
                c.Remove("period");
                c["instalments"] = new JsonArray(
                    new JsonObject { ["term"] = 3, ["offset"] = "P7Y6M" }, new JsonObject { ["term"] = 2, ["offset"] = "P11Y6M" });
            }, [], PlanDiagnosticKind.ContentDefect, "instalment table"),
            "open period not a term" => (c => c["until"]!["count"] = 1, [("asset.renewal.openPeriodNumber", Int(2))], PlanDiagnosticKind.ContentDefect, "is not a term of this series"),
            "fact of another kind" => (c => c["base"]!["fact"] = "asset.dates.filing", [filingAsText], PlanDiagnosticKind.ContentDefect, "asset.dates.filing is not a date"),
            _ => (_ => { }, [], PlanDiagnosticKind.ContentDefect, "carries its cycle"),
        };
        var (v1, v2) = TwoVersions(v2Cycle: given.Edit);
        if (why == "no cycle")
        {
            v2 = Variant(ExampleRule("rule.valid.deadline-family.json"), "US-PAT-MAINTENANCE", rule =>
            {
                foreach (var name in new[] { "version", "effective", "governingDate", "scope", "match", "slot", "hitPolicy" })
                {
                    rule[name] = v2[name]!.DeepClone();
                }
            });
        }

        return (v1, v2, given.Facts, given.Kind, given.Says);
    }

    [Theory(DisplayName = "cycleDate must-fire: when a newer version cannot date its cycle and the older one is not in force on the date of the cycle it plans, nothing is planned and the plan says why; the older version is never used instead")]
    [MemberData(nameof(UndatedVersions))]
    public void CycleDate_AVersionWithoutADate_NeverFallsBackSilently(string why)
    {
        var (v1, v2, facts, kind, says) = Undated(why);

        var plan = PlanPeriod2(v1, v2, facts);

        Assert.Empty(plan.Intents);
        var said = Assert.Single(plan.Diagnostics);
        Assert.Equal(kind, said.Kind);
        Assert.Equal("US-PAT-MAINTENANCE", said.RuleKey);
        Assert.Contains(says, said.Message + string.Join(",", said.MissingFacts), StringComparison.Ordinal);
    }

    [Theory(DisplayName = "cycleDate must-not-fire: the older version still plans the cycles that fall in its own window, with nothing said, whatever is wrong with the newer one")]
    [MemberData(nameof(UndatedVersions))]
    public void CycleDate_AVersionWithoutADate_LeavesTheOtherVersionsOwnCycles(string why)
    {
        var (v1, v2, facts, _, _) = Undated(why);
        v1["effective"]!["to"] = "2027-08-18"; // period 2's due date: the last day of v1's window
        v2["effective"]!["from"] = "2027-08-19";

        var plan = PlanPeriod2(v1, v2, facts);

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(1, Raise(plan).Rule.Version);
        Assert.Equal(["period:2", "period:2/due", "period:2/grace"], Members(plan));
        Assert.Equal(Date("2020-02-18"), Raise(plan).Trace.EffectiveDate);
    }

    [Fact(DisplayName = "cycleDate must-not-fire: a right outside every version's scope and tests is told nothing about a version that cannot date its cycle, only why the rule does not match")]
    public void CycleDate_AVersionWithoutADate_OutOfScope_SaysOnlyThat()
    {
        var (v1, v2, facts, _, _) = Undated("missing fact");

        var plan = PlanPeriod2(v1, v2, [.. facts, ("asset.filingType.subtypeCode", FactValue.OfText("DESIGN"))]);

        Nothing(PlanDiagnosticKind.RuleNotMatched, plan);
        Assert.Contains("asset.filingType.subtypeCode", plan.Diagnostics[0].Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "R3b-3: when no version is in force on its own cycle date the rule is undecided and says so, never dropped silently")]
    public void CycleDate_NoVersionInForceOnItsOwnDate_IsReported()
    {
        // v1 (to 2025-12-31, no grace): the 2025-11-01 annuity is past on 2026-01-10, so v1 plans the next one, 2026-11-01, after its
        // window. v2 (from 2026-01-01, 6-month grace): 2025-11-01 is still payable on 2026-01-10, before v2's window.
        var v1 = Annuity();
        v1["effective"] = new JsonObject { ["from"] = "2013-03-19", ["to"] = "2025-12-31" };
        var v2 = Annuity(c => c["grace"] = new JsonObject { ["period"] = "P6M", ["asTier"] = false });
        v2["version"] = 2;
        v2["effective"] = new JsonObject { ["from"] = "2026-01-01" };
        var facts = Patent(Date("2025-06-02"), extra: [("asset.dates.filing", FactValue.OfDate(Date("2024-11-01")))]);

        var plan = Evaluator.Evaluate(Ctx([v1, v2], facts, Granted, Date("2025-06-02"), asOf: Date("2026-01-10")));

        Assert.Empty(plan.Intents);
        var diagnostic = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, diagnostic.Kind);
        Assert.Equal("US-PAT-MAINTENANCE", diagnostic.RuleKey);
        Assert.Contains("version 1: 2026-11-01", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("version 2: 2025-11-01", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "R3b-3 negative: a cycle rule out of scope for the right is still not applied, and says only that it does not apply")]
    public void CycleDate_NoVersionInForce_OutOfScope_IsNotADefect()
    {
        var v1 = Annuity();
        v1["effective"] = new JsonObject { ["from"] = "2013-03-19", ["to"] = "2025-12-31" };
        var v2 = Annuity(c => c["grace"] = new JsonObject { ["period"] = "P6M", ["asTier"] = false });
        v2["version"] = 2;
        v2["effective"] = new JsonObject { ["from"] = "2026-01-01" };
        var facts = Patent(Date("2025-06-02"), extra: [("asset.dates.filing", FactValue.OfDate(Date("2024-11-01"))), ("asset.filingType.subtypeCode", FactValue.OfText("DESIGN"))]);

        Nothing(PlanDiagnosticKind.RuleNotMatched, Evaluator.Evaluate(Ctx([v1, v2], facts, Granted, Date("2025-06-02"), asOf: Date("2026-01-10"))));
    }
}
