using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Evaluation.Fixtures;
using Spaarke.Rules.Timeline;
using Xunit;
using Fixtures = Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;
using static Spaarke.Rules.Tests.Timeline.TimelineFixtures;

namespace Spaarke.Rules.Tests.Timeline;

/// <summary>
/// Task 114: the projected timeline (design 8.8, FR-20, FR-37). Dates are worked by hand from the date library's rules and the FIX-USPTO
/// golden calendar (weekends, US federal holidays, coverage to 2037-12-31). The as-of date is 2026-12-08.
/// </summary>
/// <remarks>
/// Hand calculations used below. Filing 2026-03-03. First office action expected 14 months later: 2027-05-03 (Monday). Response block
/// from it: ssp +3M 2027-08-03 (Tue); ext1 +4M 2027-09-03 (Fri); ext2 +5M 2027-10-03 is a Sunday, rolled forward to Monday 2027-10-04;
/// bar +6M 2027-11-03 (Wed). Grant expected 2 years after filing: 2028-03-03 (Fri). Maintenance fees count from the grant: 3.5, 7.5 and
/// 11.5 years: 2031-09-03 (Wed), 2035-09-03 (Labor Day, closed: rolled to Tue 2035-09-04) and 2039-09-03, which is outside the
/// calendar's coverage. Grace ends 6 months after the unrolled due date: 2032-03-03 (Wed) and 2036-03-03 (Mon). Windows open 6 months
/// before the unrolled due date: 2031-03-03, 2035-03-03.
/// </remarks>
public sealed class TimelineProjectionTests
{
    [Fact(DisplayName = "405d: the timeline of a reinstated right shows the periods its plans have: the reinstatement stays in every later step")]
    public void ReinstatedRight_ShowsWhatItsPlansHave()
    {
        // Annuities on 20 February. Period 7 (2025) is open; 8 (2026-02-20, no grace) could not be paid on the day of the reinstatement, so 9 follows 7.
        var facts = InForce("2020-02-18", 6, 6, 7);
        Assert.Equal(["period:8", "period:9"], Periods(facts));
        foreach (var (name, value) in new[]
        {
            ("skippedThroughPeriod", FactValue.OfInteger(5)), ("reinstatedOn", FactValue.OfDate(Fixtures.Date("2026-10-01"))), ("hasDesignItemRows", FactValue.OfBoolean(false)),
        })
        {
            facts = With(facts, "asset.renewal.reinstatement." + name, value);
        }

        Assert.Equal(["period:9", "period:10"], Periods(facts));

        static List<string> Periods(FactSnapshot facts) =>
            TimelineProjector.Project(Context(facts, [Annuity()], [RecordedGrant("2020-02-18")]), Settings("P2Y", 50)).Items
                .Where(i => i.Kind == ProjectedItemKind.RenewalPeriod).OrderBy(i => i.Date).Select(i => i.MemberKey).Take(2).ToList();
    }

    [Fact(DisplayName = "405ad: the timeline does not show a period that is not payable: the fact stays in every later step, so the one after it follows")]
    public void NotPayablePeriod_IsNotShown()
    {
        // Annuities on 20 February. Period 6 (2024) is paid and period 7 (2025) is open.
        var facts = InForce("2020-02-18", 6, 6, 7);
        Assert.Equal(["period:8", "period:9"], Periods(facts));
        Assert.Equal(["period:9", "period:10"], Periods(With(facts, "asset.renewal.lastNotPayablePeriod", FactValue.OfInteger(8))));
        Assert.Equal(["period:8", "period:9"], Periods(With(facts, "asset.renewal.lastNotPayablePeriod", FactValue.OfInteger(5))));

        static List<string> Periods(FactSnapshot facts) =>
            TimelineProjector.Project(Context(facts, [Annuity()], [RecordedGrant("2020-02-18")]), Settings("P2Y", 50)).Items
                .Where(i => i.Kind == ProjectedItemKind.RenewalPeriod).OrderBy(i => i.Date).Select(i => i.MemberKey).Take(2).ToList();
    }

    // ── AC-1: a filed US utility application ────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "AC-1: a filed US utility application projects its first office action window and later fee cycles up to the horizon")]
    public void FiledApplication_ProjectsFirstActionWindowAndFeeCycles()
    {
        var projection = TimelineProjector.Project(
            Context(Filed(), [NonFinal(), Maintenance()]),
            Settings("P15Y", 50, ExpectFirstAction(), ExpectGrant()));

        Assert.Equal(
            [
                "2027-08-03 US-PAT-OA-NONFINAL ssp",
                "2027-09-03 US-PAT-OA-NONFINAL ext1",
                "2027-10-04 US-PAT-OA-NONFINAL ext2",
                "2027-11-03 US-PAT-OA-NONFINAL bar",
                "2031-09-03 US-PAT-MAINTENANCE period:1",
                "2031-09-03 US-PAT-MAINTENANCE period:1/due",
                "2032-03-03 US-PAT-MAINTENANCE period:1/grace",
                "2035-09-04 US-PAT-MAINTENANCE period:2",
                "2035-09-04 US-PAT-MAINTENANCE period:2/due",
                "2036-03-03 US-PAT-MAINTENANCE period:2/grace",
            ],
            Rows(projection));

        // The third fee (2039-09-03) is outside the USPTO calendar's coverage: nothing is guessed, and the diagnostic says so.
        var outside = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.OutsideCalendarCoverage, outside.Kind);
        Assert.Equal("US-PAT-MAINTENANCE", outside.RuleKey);
        Assert.Equal(4, outside.Step);

        Assert.Equal(4, projection.StepsTaken); // the first action, the grant, period 2, and the period 3 that cannot be dated
        Assert.False(projection.StepLimitReached);
        Assert.Equal(Fixtures.Date("2041-12-08"), projection.HorizonEnd);
        Assert.Equal(["USPTO 2026.1"], projection.CalendarVersions);
        Assert.Empty(projection.NextSteps);
    }

    [Fact(DisplayName = "AC-1: the first office action's response block carries its tiers, bar and provenance")]
    public void FiledApplication_FirstActionWindow_Details()
    {
        var projection = TimelineProjector.Project(Context(Filed(), [NonFinal()]), Settings("P2Y", 10, ExpectFirstAction()));

        var items = projection.Items.ToDictionary(i => i.MemberKey, StringComparer.Ordinal);
        Assert.Equal(["bar", "ext1", "ext2", "ssp"], items.Keys.Order(StringComparer.Ordinal));
        Assert.All(items.Values, item =>
        {
            Assert.Equal(ProjectedItemKind.Task, item.Kind);
            Assert.Equal("PAT.RESP.OA", item.TypeCode);
            Assert.Equal("RESPONSE", item.ClosureGroup);
            Assert.Equal(1, item.Step);
            Assert.Equal(ProjectedDateBasis.Estimated, item.DateBasis);
            Assert.Null(item.PeriodNumber);
            Assert.Null(item.Renewal);
            Assert.Equal(ProjectedTriggerOrigin.ExpectedAction, item.Trigger.Origin);
            Assert.Equal(FirstActionCode, item.Trigger.ActionTypeCode);
            Assert.Equal(Fixtures.Date("2027-05-03"), item.Trigger.ActionDate);
            Assert.Equal("US-PAT-OA-NONFINAL", item.Trace.Rule.RuleKey);
            Assert.Equal(1, item.Trace.Rule.Version);
            Assert.StartsWith("sha256:", item.Trace.Rule.ContentHash, StringComparison.Ordinal);
            Assert.NotEmpty(item.Trace.Steps);
        });

        Assert.Equal(ContentTaskClass.Mandatory, items["ssp"].TaskClass);
        Assert.Equal(ContentTaskClass.Recommended, items["ext1"].TaskClass);
        Assert.Equal(Fixtures.Date("2027-10-03"), items["ext2"].ComputedDate); // a Sunday ...
        Assert.Equal(Fixtures.Date("2027-10-04"), items["ext2"].Date); // ... rolled to the Monday
        Assert.NotNull(items["ext2"].RollReason);
        Assert.Equal(Fixtures.Date("2027-11-03"), items["ssp"].FinalDueDate); // the bar the tiers sit under
        Assert.Null(items["bar"].FinalDueDate);
    }

    [Fact(DisplayName = "AC-1: the renewal periods carry the W3 dates, and a later period names the completion that creates it")]
    public void FiledApplication_FeeCycle_Details()
    {
        var projection = TimelineProjector.Project(
            Context(Filed(), [Maintenance()]),
            Settings("P15Y", 50, ExpectGrant()));

        var periods = projection.Items.Where(i => i.Kind == ProjectedItemKind.RenewalPeriod).ToList();
        Assert.Equal([1, 2], periods.Select(p => p.PeriodNumber));

        var first = periods[0];
        Assert.Equal(Fixtures.Date("2031-09-03"), first.Date);
        Assert.Equal(Fixtures.Date("2028-03-03"), first.Renewal!.BasisDate);
        Assert.Equal("GRANT", first.Renewal.BasisDateKind);
        Assert.Equal(ParametersCyclePeriodKind.Maintenance, first.Renewal.PeriodKind);
        Assert.Equal(Fixtures.Date("2032-03-03"), first.Renewal.GraceEnd);
        Assert.Equal(Fixtures.Date("2031-03-03"), first.Renewal.WindowOpen); // computed, never rolled
        Assert.Null(first.Renewal.InstructionDeadline);
        Assert.False(first.Renewal.PaidOtherChannel);
        Assert.Equal(ProjectedTriggerOrigin.ExpectedAction, first.Trigger.Origin);
        Assert.Equal(GrantedCode, first.Trigger.ActionTypeCode);
        Assert.Equal(Fixtures.Date("2028-03-03"), first.Trigger.ActionDate);

        var second = periods[1];
        Assert.Equal(Fixtures.Date("2035-09-04"), second.Date);
        Assert.Equal(Fixtures.Date("2035-03-03"), second.Renewal!.WindowOpen);
        Assert.Equal(ProjectedTriggerOrigin.PreviousPeriod, second.Trigger.Origin);
        Assert.Equal("US.PAT.MAINT_FEE.PAID", second.Trigger.ActionTypeCode); // what completing period 1 records (the catalog's)
        Assert.Equal(1, second.Trigger.PreviousPeriodNumber);
        Assert.Null(second.Trigger.ActionDate);
        Assert.Equal(2, second.PeriodNumber);

        // The Tasks of a period belong to it; the grace Task is its own tier.
        var tasks = projection.Items.Where(i => i.Kind == ProjectedItemKind.Task).ToList();
        Assert.Equal(["period:1/due", "period:1/grace", "period:2/due", "period:2/grace"], tasks.Select(t => t.MemberKey));
        Assert.Equal([1, 1, 2, 2], tasks.Select(t => t.PeriodNumber));
        Assert.All(tasks, t => Assert.Equal("PAT.MAINT.FEE", t.TypeCode));
        Assert.Equal(Fixtures.Date("2032-03-03"), tasks[0].FinalDueDate);
        Assert.Equal(
            [ProjectedTriggerOrigin.ExpectedAction, ProjectedTriggerOrigin.ExpectedAction, ProjectedTriggerOrigin.PreviousPeriod, ProjectedTriggerOrigin.PreviousPeriod],
            tasks.Select(t => t.Trigger.Origin));
        Assert.Equal(new int?[] { null, null, 1, 1 }, tasks.Select(t => t.Trigger.PreviousPeriodNumber));
    }

    [Fact(DisplayName = "AC-1: an expected Action not at its stage, or beyond the horizon, projects nothing and says nothing")]
    public void Expectation_OutOfStageOrBeyondHorizon_IsSilent()
    {
        var granted = TimelineProjector.Project(Context(Filed("GRANTED"), [NonFinal()]), Settings("P5Y", 10, ExpectFirstAction()));
        Assert.Empty(granted.Items);
        Assert.Empty(granted.Diagnostics);
        Assert.Equal(0, granted.StepsTaken);

        // The action is expected on 2027-05-03; a 4-month horizon ends on 2027-04-08.
        var far = TimelineProjector.Project(Context(Filed(), [NonFinal()]), Settings("P4M", 10, ExpectFirstAction()));
        Assert.Empty(far.Items);
        Assert.Empty(far.Diagnostics);
        Assert.Equal(0, far.StepsTaken);

        // Inside a 6-month horizon the action is simulated, but every Task it would create is dated after the horizon and is dropped.
        var edge = TimelineProjector.Project(Context(Filed(), [NonFinal()]), Settings("P6M", 10, ExpectFirstAction()));
        Assert.Empty(edge.Items);
        Assert.Empty(edge.Diagnostics);
        Assert.Equal(1, edge.StepsTaken);
    }

    [Fact(DisplayName = "R4c-7: a simulated start refused by the cycle's stage gate (informational NotStarted) is not reported as a projection defect")]
    public void SimulatedStart_StageRefused_IsNotADefect()
    {
        // The expected grant sets no stage, so the right is still FILED when it is simulated: the maintenance cycle does not start.
        var grantWithoutStage = new ExpectedActionSpec
        {
            ActionTypeCode = ExpectGrant().ActionTypeCode,
            AnchorFact = ExpectGrant().AnchorFact,
            Lag = ExpectGrant().Lag,
            WhenStageCodes = ExpectGrant().WhenStageCodes,
        };

        var projection = TimelineProjector.Project(Context(Filed(), [Maintenance()]), Settings("P15Y", 50, grantWithoutStage));

        Assert.Empty(projection.Items);
        Assert.Empty(projection.Diagnostics);
        Assert.Equal(1, projection.StepsTaken);
    }

    // ── AC-2: the step limit ────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "AC-2: a cycle of 20 terms stops at the maximum step count")]
    public void Cycle_StopsAtMaxSteps()
    {
        var context = Context(InForceForAnnuity(), [Annuity()], [RecordedGrant("2026-11-03")]);

        var projection = TimelineProjector.Project(context, Settings("P30Y", 5));

        Assert.Equal(
            [
                "2027-03-03 US-PAT-ANNUITY period:1",
                "2027-03-03 US-PAT-ANNUITY period:1/due",
                "2028-03-03 US-PAT-ANNUITY period:2",
                "2028-03-03 US-PAT-ANNUITY period:2/due",
                "2029-03-03 US-PAT-ANNUITY period:3",
                "2029-03-03 US-PAT-ANNUITY period:3/due",
                "2030-03-03 US-PAT-ANNUITY period:4",
                "2030-03-03 US-PAT-ANNUITY period:4/due",
                "2031-03-03 US-PAT-ANNUITY period:5",
                "2031-03-03 US-PAT-ANNUITY period:5/due",
            ],
            Rows(projection));
        Assert.Equal(5, projection.StepsTaken);
        Assert.True(projection.StepLimitReached);
        Assert.Equal(5, projection.MaxSteps);
        var limit = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.StepLimitReached, limit.Kind);
    }

    [Fact(DisplayName = "AC-2: with room to spare the same cycle runs its 20 terms and no further")]
    public void Cycle_RunsToItsEnd()
    {
        var projection = TimelineProjector.Project(
            Context(InForceForAnnuity(), [Annuity()], [RecordedGrant("2026-11-03")]),
            Settings("P30Y", 50));

        var periods = projection.Items.Where(i => i.Kind == ProjectedItemKind.RenewalPeriod).ToList();
        Assert.Equal(Enumerable.Range(1, 20), periods.Select(p => p.PeriodNumber!.Value));
        Assert.Equal(Fixtures.Date("2046-03-03"), periods[^1].Date);
        Assert.Equal(21, projection.StepsTaken); // the 21st step finds the series ended
        Assert.False(projection.StepLimitReached);
        Assert.Empty(projection.Diagnostics);
        Assert.Null(periods[1].Trigger.ActionTypeCode); // the catalog has no Task type PAT.ANNUITY.PAY: no completion Action is named
    }

    [Theory(DisplayName = "AC-2: the step limit bounds every projection, whatever the limit")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    public void StepLimit_IsNeverExceeded(int maxSteps)
    {
        var projection = TimelineProjector.Project(
            Context(Filed(), [NonFinal(), Maintenance()]),
            Settings("P15Y", maxSteps, ExpectFirstAction(), ExpectGrant()));

        Assert.True(projection.StepsTaken <= maxSteps);
        Assert.Equal(Math.Min(maxSteps, 4), projection.StepsTaken);
        Assert.All(projection.Items, item => Assert.True(item.Step <= maxSteps));
    }

    [Fact(DisplayName = "AC-2: a limit that cuts the starts keeps the nearest expected Action and reports the cut")]
    public void StepLimit_CutsStartsNearestFirst()
    {
        var projection = TimelineProjector.Project(
            Context(Filed(), [NonFinal(), Maintenance()]),
            Settings("P15Y", 1, ExpectGrant(), ExpectFirstAction()));

        Assert.All(projection.Items, item => Assert.Equal("US-PAT-OA-NONFINAL", item.Rule.RuleKey));
        Assert.Equal(4, projection.Items.Count);
        Assert.True(projection.StepLimitReached);
        Assert.Contains(projection.Diagnostics, d => d.Kind == ProjectionDiagnosticKind.StepLimitReached);
    }

    // ── bounds: nothing beyond the horizon ──────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "AC-5: nothing is projected beyond the horizon, and a longer horizon only adds items")]
    [InlineData("P1Y")]
    [InlineData("P2Y")]
    [InlineData("P5Y")]
    [InlineData("P6Y")]
    [InlineData("P10Y")]
    [InlineData("P15Y")]
    public void Horizon_BoundsEveryItem(string horizon)
    {
        var projection = TimelineProjector.Project(
            Context(Filed(), [NonFinal(), Maintenance()]),
            Settings(horizon, 50, ExpectFirstAction(), ExpectGrant()));

        Assert.All(projection.Items, item => Assert.True(item.Date <= projection.HorizonEnd, Row(item) + " is beyond " + Fixtures.Iso(projection.HorizonEnd)));

        var longer = TimelineProjector.Project(
            Context(Filed(), [NonFinal(), Maintenance()]),
            Settings("P20Y", 50, ExpectFirstAction(), ExpectGrant()));
        Assert.Subset(longer.Items.Select(Row).ToHashSet(StringComparer.Ordinal), projection.Items.Select(Row).ToHashSet(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "AC-5: an item on the last day of the horizon is kept; one a day later is not")]
    public void Horizon_LastDayIsIncluded()
    {
        // 2026-12-08 + 10 months = 2027-10-08; + 26 days = 2027-11-03, the bar's date.
        var onTheDay = TimelineProjector.Project(Context(Filed(), [NonFinal()]), Settings("P10M26D", 10, ExpectFirstAction()));
        Assert.Equal(Fixtures.Date("2027-11-03"), onTheDay.HorizonEnd);
        Assert.Equal(["ssp", "ext1", "ext2", "bar"], onTheDay.Items.Select(i => i.MemberKey));

        var dayBefore = TimelineProjector.Project(Context(Filed(), [NonFinal()]), Settings("P10M25D", 10, ExpectFirstAction()));
        Assert.Equal(Fixtures.Date("2027-11-02"), dayBefore.HorizonEnd);
        Assert.Equal(["ssp", "ext1", "ext2"], dayBefore.Items.Select(i => i.MemberKey));
    }

    [Fact(DisplayName = "AC-5: a cycle whose next period lies beyond the horizon is not advanced further")]
    public void Horizon_RetiresACycle()
    {
        // The grant is expected in 2028, inside the 2-year horizon (to 2028-12-08); its first fee (2031) is beyond it.
        var projection = TimelineProjector.Project(
            Context(Filed(), [NonFinal(), Maintenance()]),
            Settings("P2Y", 50, ExpectFirstAction(), ExpectGrant()));

        Assert.Equal(["ssp", "ext1", "ext2", "bar"], projection.Items.Select(i => i.MemberKey));
        Assert.Equal(2, projection.StepsTaken); // the first action and the grant; the grant's period 1 is dated beyond the horizon and dropped
        Assert.Empty(projection.Diagnostics);
    }

    [Fact(DisplayName = "AC-5: a cycle is advanced only while its last period is within the horizon")]
    public void Horizon_BoundsAnAnnuity()
    {
        var projection = TimelineProjector.Project(
            Context(InForceForAnnuity(), [Annuity()], [RecordedGrant("2026-11-03")]),
            Settings("P5Y", 50));

        // Periods 1 to 5 fall due 2027-03-03 to 2031-03-03; period 6 (2032-03-03) is dated beyond 2031-12-08 and dropped.
        Assert.Equal([1, 2, 3, 4, 5], projection.Items.Where(i => i.Kind == ProjectedItemKind.RenewalPeriod).Select(i => i.PeriodNumber!.Value));
        Assert.Equal(6, projection.StepsTaken);
        Assert.False(projection.StepLimitReached);
    }

    // ── recorded cycles ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A right in force projects the periods after its recorded one, counted from its grant date")]
    public void Recorded_ProjectsLaterPeriods()
    {
        // Granted 2020-02-18, period 1 recorded and paid: period 2 falls due 2027-08-18 and period 3 on 2031-08-18 (golden case-028).
        var projection = TimelineProjector.Project(
            Context(InForce("2020-02-18", 1, 1), [Maintenance()], [RecordedGrant("2020-02-18")]),
            Settings("P10Y", 20));

        Assert.Equal(
            [
                "2027-08-18 US-PAT-MAINTENANCE period:2",
                "2027-08-18 US-PAT-MAINTENANCE period:2/due",
                "2028-02-18 US-PAT-MAINTENANCE period:2/grace",
                "2031-08-18 US-PAT-MAINTENANCE period:3",
                "2031-08-18 US-PAT-MAINTENANCE period:3/due",
                "2032-02-18 US-PAT-MAINTENANCE period:3/grace",
            ],
            Rows(projection));
        Assert.All(projection.Items, item => Assert.Equal(ProjectedDateBasis.Computed, item.DateBasis));
        Assert.Equal(ProjectedTriggerOrigin.RecordedAction, projection.Items[0].Trigger.Origin);
        Assert.Equal(Fixtures.Date("2020-02-18"), projection.Items[0].Trigger.ActionDate);
        Assert.Equal(ProjectedTriggerOrigin.PreviousPeriod, projection.Items[3].Trigger.Origin);
        Assert.Equal(2, projection.Items[3].Trigger.PreviousPeriodNumber);
        Assert.Equal(3, projection.StepsTaken); // period 2, period 3, and the step that finds the series complete
        Assert.Empty(projection.Diagnostics);
    }

    [Fact(DisplayName = "A period the right already has open is real, so it is not projected; the next one is")]
    public void Recorded_OpenPeriodIsNotProjected()
    {
        var projection = TimelineProjector.Project(
            Context(InForce("2020-02-18", 1, 1, open: 2), [Maintenance()], [RecordedGrant("2020-02-18")]),
            Settings("P10Y", 20));

        Assert.Equal(
            [
                "2031-08-18 US-PAT-MAINTENANCE period:3",
                "2031-08-18 US-PAT-MAINTENANCE period:3/due",
                "2032-02-18 US-PAT-MAINTENANCE period:3/grace",
            ],
            Rows(projection));
        Assert.Equal(ProjectedTriggerOrigin.PreviousPeriod, projection.Items[0].Trigger.Origin);
        Assert.Equal("US.PAT.MAINT_FEE.PAID", projection.Items[0].Trigger.ActionTypeCode);
        Assert.Equal(2, projection.Items[0].Trigger.PreviousPeriodNumber);
    }

    // ── task 405c: the projection agrees with the plan on scope and do not renew ─────────────────────────────────────

    private static FactSnapshot Instructed(FactSnapshot facts, string scope, string instruction, long? from = null) =>
        With(With(With(With(facts, "asset.renewalScope.code", FactValue.OfText(scope)), "asset.renewalInstruction.code", FactValue.OfText(instruction)),
            "asset.renewalInstruction.fromPeriod", from is { } period ? FactValue.OfInteger(period) : FactValue.Null),
            "asset.renewalInstruction.source", FactValue.OfText(instruction == "ASK" && from is null ? "DEFAULT" : "RIGHT"));

    private static CompiledRule InstructedMaintenance() => Fixtures.Compile(Fixtures.Variant(MaintenanceJson(), "US-PAT-MAINTENANCE", rule =>
    {
        var cycle = rule["cycle"]!.AsObject();
        cycle["instructionTaskType"] = "PAT.MAINT.INSTRUCT";
        cycle["instructionLead"] = "P1M";
        cycle["instructionCloseMode"] = "quick";
    }));

    [Fact(DisplayName = "405c: scope Off projects nothing and reports no defect")]
    public void ScopeOff_ProjectsNothing()
    {
        var projection = TimelineProjector.Project(
            Context(Instructed(InForce("2020-02-18", 1, 1), "OFF", "ASK"), [Maintenance()], [RecordedGrant("2020-02-18")]), Settings("P10Y", 20));

        Assert.Empty(projection.Items);
        Assert.Empty(projection.Diagnostics);
    }

    [Fact(DisplayName = "405k: a complete series, an abandoned period, a period outside the rule's range and a rule that does not match project nothing and report no defect, as before")]
    public void DecidedNothing_ProjectsNothing()
    {
        foreach (var (grant, recorded, paid, rule) in new[]
        {
            ("2016-02-16", 3, 3, Maintenance()),
            ("2020-02-18", 2, 1, Maintenance()),
            ("2020-02-18", 1, 1, Fixtures.Compile(Fixtures.Variant(MaintenanceJson(), "US-PAT-MAINTENANCE", r => r["cycle"]!["appliesWhenCycleDate"] = new System.Text.Json.Nodes.JsonObject { ["to"] = "2026-12-31" }))),
            ("2020-02-18", 1, 1, Fixtures.Compile(Fixtures.Variant(MaintenanceJson(), "US-PAT-MAINTENANCE", r => r["scope"]!["offices"] = new System.Text.Json.Nodes.JsonArray("EP")))),
        })
        {
            var projection = TimelineProjector.Project(Context(InForce(grant, recorded, paid), [rule], [RecordedGrant(grant)]), Settings("P10Y", 20));
            Assert.Empty(projection.Items);
            Assert.Empty(projection.Diagnostics);
        }
    }

    [Fact(DisplayName = "405c: Monitor only projects every period with its due and grace Tasks and no instruction Task; Engine-managed projects them")]
    public void MonitorOnly_ProjectsNoInstructionTask()
    {
        TimelineProjection Project(string scope) => TimelineProjector.Project(
            Context(Instructed(InForce("2020-02-18", 1, 1), scope, "DO_NOT_RENEW", 9), [InstructedMaintenance()], [RecordedGrant("2020-02-18")]), Settings("P10Y", 20));

        Assert.Equal(
            [
                "period:2", "period:2/due", "period:2/grace", "period:3", "period:3/due", "period:3/grace",
            ],
            Project("MONITOR_ONLY").Items.Select(i => i.MemberKey));
        Assert.Contains(Project("ENGINE_MANAGED").Items, i => i.MemberKey == "period:2/instruction");
    }

    [Fact(DisplayName = "405f: an instruction code the engine does not know projects every period as for ASK, and is reported at each period it covers")]
    public void AnUnknownInstructionCode_ProjectsAsAsk_AndIsReported()
    {
        TimelineProjection Project(string code) => TimelineProjector.Project(
            Context(Instructed(InForce("2020-02-18", 1, 1), "ENGINE_MANAGED", code, 3), [InstructedMaintenance()], [RecordedGrant("2020-02-18")]), Settings("P10Y", 20));

        var projection = Project("PAY_ATUO");

        Assert.Equal(Project("ASK").Items.Select(i => (i.MemberKey, i.Date)), projection.Items.Select(i => (i.MemberKey, i.Date)));
        Assert.Empty(Project("ASK").Diagnostics);
        var diagnostic = Assert.Single(projection.Diagnostics); // period 2 is below the from-period
        Assert.Equal((ProjectionDiagnosticKind.ContentDefect, "period:3"), (diagnostic.Kind, diagnostic.MemberKey));
    }

    // ── no renewal rule (task 405am) ────────────────────────────────────────────────────────────────────────────────

    /// <summary>A patent right in force, over the curated and the authored renewal rules, with no recorded Action.</summary>
    private static Dictionary<string, FactValue> PatentRight(string office, string filingType) => RenewalFixtures.Patent("2023-08-15")
        .With("asset.office.st3Code", office).With("asset.filingType.code", filingType).With("asset.dates.filing", RenewalFixtures.Day("2020-03-15"));

    private static TimelineProjection OfRight(Dictionary<string, FactValue> facts, IReadOnlyList<CompiledRule>? rules = null, params EvaluationAction[] recorded) =>
        TimelineProjector.Project(RenewalRight(facts, rules, recorded), Settings("P10Y", 20));

    private static ProjectionContext RenewalRight(Dictionary<string, FactValue> facts, IReadOnlyList<CompiledRule>? rules = null, params EvaluationAction[] recorded)
    {
        var right = RenewalFixtures.Right(facts, []);
        return new ProjectionContext
        {
            Facts = right.Facts,
            Rules = rules ?? RenewalRulesInUse.Value,
            Calendars = right.Calendars,
            Settings = right.Settings,
            AsOf = right.AsOf,
            CalendarKnownAt = right.CalendarKnownAt,
            Catalog = right.Catalog,
            RecordedActions = recorded,
        };
    }

    private static readonly Lazy<IReadOnlyList<CompiledRule>> RenewalRulesInUse = new(() =>
        RenewalFixtures.EveryRenewalRule().Where(r => r.Where.Contains("authored", StringComparison.Ordinal)).Select(r => r.Rule).Concat(RenewalFixtures.RenewalRules()).Select(Fixtures.Compile).ToList());

    [Theory(DisplayName = "405am: a patent right no renewal rule applies to says so once, with its office and filing type, in force, pending or with no known lifecycle")]
    [InlineData("IT", "XX-PAT-VAL", "IN_FORCE")]
    [InlineData("CN", "XX-PAT-APP", "IN_FORCE")]
    [InlineData("DE", "XX-PAT-DIV", "IN_FORCE")]
    [InlineData("CN", "XX-PAT-APP", "PENDING")]
    [InlineData("CN", "XX-PAT-APP", null)]
    public void NoRenewalRule_IsSaidOnce(string office, string filingType, string? lifecycle)
    {
        var projection = OfRight(PatentRight(office, filingType).With("asset.status.lifecycle", lifecycle is null ? FactValue.Null : FactValue.OfText(lifecycle)));

        var said = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.NoRenewalRule, said.Kind);
        Assert.Equal(
            "No renewal rule was found for this right (" + office + ", " + filingType + "), so no renewal dates are projected. Please check with the office whether a renewal fee is due.",
            said.Message);
        Assert.Empty(projection.Items);
    }

    [Theory(DisplayName = "405am: a German entry from a PCT application that claims no priority says that no renewal rule was found, at its entry and after a recorded year; with priority claimed it does not")]
    [InlineData(false)]
    [InlineData(true)]
    public void NoRenewalRule_IsSaidOfAGermanEntryWithoutPriority(bool afterARecordedYear)
    {
        var entered = new EvaluationAction { ActionId = "entry", TypeCode = "ASSET.NATIONAL_PHASE_ENTRY.RECORDED", BaseDate = new LocalDate(2022, 10, 12) };
        var paid = new EvaluationAction { ActionId = "paid", TypeCode = "COMPLETION.PAY_ANNUAL_MAINTENANCE_FEE", BaseDate = new LocalDate(2023, 2, 1) };
        var facts = PatentRight("DE", "XX-PAT-NP").With("asset.dates.grant", FactValue.Null).With("asset.status.lifecycle", "PENDING").With(StageFact, "FILED")
            .With("asset.dates.nationalPhaseEntry", RenewalFixtures.Day("2022-10-12"))
            .Without("asset.parent").With("asset.parent.filingTypeCode", "WO-PAT-PCT").With("asset.parent.dates.filing", RenewalFixtures.Day("2020-03-15"));
        if (afterARecordedYear)
            facts = facts.Recorded(3, 3);
        TimelineProjection With(string claim) => OfRight(facts.With("asset.priorityClaim.code", claim), null, afterARecordedYear ? [entered, paid] : [entered]);

        var none = With("NONE");
        var said = Assert.Single(none.Diagnostics, d => d.Kind == ProjectionDiagnosticKind.NoRenewalRule);
        Assert.Equal(
            "No renewal rule was found for this right (DE, XX-PAT-NP), so no renewal dates are projected. Please check with the office whether a renewal fee is due.", said.Message);
        Assert.DoesNotContain(none.Items, item => item.Kind == ProjectedItemKind.RenewalPeriod);

        var claimed = With("CLAIMED");
        Assert.DoesNotContain(claimed.Diagnostics, d => d.Kind == ProjectionDiagnosticKind.NoRenewalRule);
        Assert.Contains(claimed.Items, item => item.Kind == ProjectedItemKind.RenewalPeriod);
    }

    [Fact(DisplayName = "405am: nothing is said of a missing rule where a rule applies, where nothing can be known, or where no fee is owed")]
    public void NoRenewalRule_IsNotSaid()
    {
        const string Lifecycle = "asset.status.lifecycle";
        const string FirstType = "asset.parentChain.firstApplication.filingTypeCode";
        var italian = PatentRight("IT", "XX-PAT-VAL");
        var german = PatentRight("DE", "XX-PAT-VAL").Without("asset.parent").With("asset.parent.filingTypeCode", "EP-PAT-APP").With("asset.parent.dates.filing", RenewalFixtures.Day("2020-03-15"))
            .With(FirstType, "EP-PAT-APP").With("asset.parentChain.firstApplication.filingDate", RenewalFixtures.Day("2020-03-15"));
        foreach (var (name, code, facts) in new (string, string?, Dictionary<string, FactValue>)[]
        {
            ("a US utility patent: one slot plans it, the reissue slot does not match", "planned", PatentRight("US", "US-PAT-UTIL")),
            ("a period planned for a national part", "planned", german),
            ("every period paid", "series_complete", PatentRight("US", "US-PAT-UTIL").Recorded(3, 3)),
            ("not started: a UK application has no fee before its grant", "not_started", PatentRight("GB", "XX-PAT-APP").With("asset.dates.grant", FactValue.Null).With(Lifecycle, "PENDING").With(StageFact, "FILED")),
            ("a missing fact", "missing_fact", german.With(StageFact, FactValue.Null)),
            ("a first application that is not counted", "first_application_type_not_counted", german.With(FirstType, "EP-PAT-EPCT")),
            ("a trademark", null, italian.With("asset.ipType", "TRADEMARK").With("asset.filingType.code", "XX-TM-APP")),
            ("the IP type not known", null, italian.With("asset.ipType", FactValue.Null)),
            ("the scope off", null, italian.With("asset.renewalScope.code", "OFF")),
            ("a scope that is not known", null, italian.With("asset.renewalScope.code", "ANOTHER")),
            ("a lapsed right", null, italian.With(Lifecycle, "CLOSED")),
            ("a planned right", null, italian.With(Lifecycle, "PLANNED")),
            ("the office not known", null, italian.With("asset.office.st3Code", FactValue.Null)),
            ("the filing type not known", null, italian.With("asset.filingType.code", FactValue.Null)),
            ("the filing type not served", null, italian.Without("asset.filingType.code")),
            ("a US plant patent", null, PatentRight("US", "US-PAT-PLANT")),
            ("a US provisional application", null, PatentRight("US", "US-PAT-PROV").With("asset.dates.grant", FactValue.Null).With(Lifecycle, "PENDING").With(StageFact, "FILED")),
            ("a PCT application", null, PatentRight("WO", "WO-PAT-PCT").With("asset.dates.grant", FactValue.Null).With(Lifecycle, "PENDING").With(StageFact, "FILED")),
        })
        {
            Assert.False(OfRight(facts).Diagnostics.Any(d => d.Kind == ProjectionDiagnosticKind.NoRenewalRule), name);
            if (code is not null) // the right is in the state its name says
            {
                Assert.Contains(code, ExpectedRenewal.For(RenewalRight(facts)).Select(result => result.Code));
            }
        }

        // The type and the office are asked of the right, not of the rules: with no rule at all an unknown one is still not "no renewal rule".
        Assert.Empty(OfRight(italian.With("asset.office.st3Code", FactValue.Null), []).Diagnostics);
        Assert.Single(OfRight(italian, []).Diagnostics);
    }

    [Fact(DisplayName = "405am: nothing is said of a missing rule beside a renewal period the timeline shows")]
    public void NoRenewalRule_IsNotSaidBesideAPeriod()
    {
        // Only the rule for later fees, which no milestone of the right starts; the recorded payment does.
        CompiledRule[] next = [Fixtures.Compile(RenewalFixtures.ContentRule("US-PAT-MAINT-FEE-NEXT"))];
        var facts = PatentRight("US", "US-PAT-UTIL").Recorded(1, 1);
        var paid = Fixtures.Action(((ActionTypeTrigger)next[0].Document.Match.Trigger).Codes[0], Fixtures.Date("2026-12-01"), "action-paid-1");

        var projection = OfRight(facts, next, paid);

        Assert.Contains(projection.Items, item => item.Kind == ProjectedItemKind.RenewalPeriod);
        Assert.Empty(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.NoRenewalRule, Assert.Single(OfRight(facts, next).Diagnostics).Kind); // control: without the payment no period is shown
    }

    [Fact(DisplayName = "405al: every kind of plan diagnostic is named in the timeline's table; the ones it does not show are the informational ones")]
    public void EveryPlanDiagnosticKind_HasItsAnswer()
    {
        Assert.Equal(Enum.GetValues<PlanDiagnosticKind>(), TimelineProjector.DiagnosticKinds.Keys.Order());
        Assert.Equal(
            [
                PlanDiagnosticKind.NotStarted, PlanDiagnosticKind.ScopeOff, PlanDiagnosticKind.Abandoned,
                PlanDiagnosticKind.SeriesComplete, PlanDiagnosticKind.OutsideRuleRange, PlanDiagnosticKind.RuleNotMatched, PlanDiagnosticKind.LeftOutByPerson,
            ],
            TimelineProjector.DiagnosticKinds.Where(entry => entry.Value is null).Select(entry => entry.Key).Order());

        // The general kind is for content that cannot be evaluated, and for the two of a reinstated right. A new kind is not to end there by default.
        Assert.Equal(
            [PlanDiagnosticKind.ContentDefect, PlanDiagnosticKind.ReinstatementNotTrusted, PlanDiagnosticKind.ReinstatementDesignItems],
            TimelineProjector.DiagnosticKinds.Where(entry => entry.Value == ProjectionDiagnosticKind.ContentDefect).Select(entry => entry.Key).Order());
    }

    [Fact(DisplayName = "405c must-fire: a do-not-renew period is projected as both alternatives, the closed record and the open Tasks, and nothing after it")]
    public void DoNotRenew_EndsTheProjection()
    {
        var start = InForce("2020-02-18", 1, 1);
        var atOnce = TimelineProjector.Project(Context(Instructed(start, "ENGINE_MANAGED", "DO_NOT_RENEW"), [Maintenance()], [RecordedGrant("2020-02-18")]), Settings("P10Y", 20));

        Assert.Equal(["period:2", "period:2/do-not-pay", "period:2/due", "period:2/grace"], atOnce.Items.Select(i => i.MemberKey).Order(StringComparer.Ordinal));
        var record = Assert.Single(atOnce.Items, i => i.ClosedOutcome is not null);
        Assert.Equal((ContentCompletionOutcome.Abandoned, PlanAlternative.DoNotPayRecord), (record.ClosedOutcome, record.Alternative));
        Assert.All(atOnce.Items.Where(i => i.MemberKey is "period:2/due" or "period:2/grace"), i => Assert.Equal(PlanAlternative.OpenTasks, i.Alternative));
        Assert.Null(atOnce.Items.Single(i => i.MemberKey == "period:2").Alternative);
        Assert.Empty(atOnce.Diagnostics);

        // From period 3: period 2 is projected as open work, period 3 as the record.
        var later = TimelineProjector.Project(Context(Instructed(start, "ENGINE_MANAGED", "DO_NOT_RENEW", 3), [Maintenance()], [RecordedGrant("2020-02-18")]), Settings("P20Y", 20));
        Assert.Equal(
            ["period:2", "period:2/due", "period:2/grace", "period:3", "period:3/do-not-pay", "period:3/due", "period:3/grace"],
            later.Items.Select(i => i.MemberKey).Order(StringComparer.Ordinal));
        Assert.All(later.Items.Where(i => i.MemberKey.StartsWith("period:2", StringComparison.Ordinal)), i => Assert.Null(i.Alternative));
        Assert.All(later.Items.Where(i => !i.MemberKey.EndsWith("/do-not-pay", StringComparison.Ordinal)), i => Assert.Null(i.ClosedOutcome));
    }

    [Fact(DisplayName = "405c must-fire: a later period the client does not renew ends the projection, although the series has another period inside the horizon")]
    public void DoNotRenew_FromALaterPeriod_EndsTheProjectionThere()
    {
        TimelineProjection Project(string instruction) => TimelineProjector.Project(
            Context(Instructed(InForce("2025-02-18"), "ENGINE_MANAGED", instruction, 2), [Maintenance()], [RecordedGrant("2025-02-18")]), Settings("P20Y", 20));

        Assert.Contains(Project("ASK").Items, i => i.MemberKey == "period:3"); // the premise: period 3 exists and is inside the horizon

        var projection = Project("DO_NOT_RENEW");
        Assert.Equal(
            ["period:1", "period:1/due", "period:1/grace", "period:2", "period:2/do-not-pay", "period:2/due", "period:2/grace"],
            projection.Items.Select(i => i.MemberKey).Order(StringComparer.Ordinal));
        Assert.Empty(projection.Diagnostics);
    }

    [Fact(DisplayName = "405c: an open period the client does not renew is real, so nothing at all is projected (no later period)")]
    public void DoNotRenew_OpenPeriod_ProjectsNothing()
    {
        var facts = Instructed(InForce("2020-02-18", 1, 1, open: 2), "ENGINE_MANAGED", "DO_NOT_RENEW");
        var projection = TimelineProjector.Project(Context(facts, [Maintenance()], [RecordedGrant("2020-02-18")]), Settings("P10Y", 20));

        Assert.Empty(projection.Items);
        Assert.Empty(projection.Diagnostics);
    }

    [Fact(DisplayName = "No next period after an abandon: the latest recorded period was not paid, so nothing is projected")]
    public void Recorded_AbandonedPeriod_ProjectsNothing()
    {
        var projection = TimelineProjector.Project(
            Context(InForce("2020-02-18", lastRecorded: 2, lastPaid: 1), [Maintenance()], [RecordedGrant("2020-02-18")]),
            Settings("P10Y", 20));

        Assert.Empty(projection.Items);
        Assert.Empty(projection.Diagnostics);
        Assert.Equal(1, projection.StepsTaken);
    }

    [Fact(DisplayName = "No next period after an abandon: a recorded Action about an abandoned outcome projects nothing")]
    public void Recorded_AbandonedOutcome_ProjectsNothing()
    {
        var abandoned = new ActionRegarding { BlockId = "block-1", MemberKey = "period:2/due", Outcome = ContentCompletionOutcome.Abandoned };
        var projection = TimelineProjector.Project(
            Context(InForce("2020-02-18", 1, 1), [Maintenance()], [RecordedGrant("2020-02-18", regarding: abandoned)]),
            Settings("P10Y", 20));

        Assert.Empty(projection.Items);
        Assert.Empty(projection.Diagnostics);
    }

    [Fact(DisplayName = "A series that is complete projects nothing")]
    public void Recorded_CompleteSeries_ProjectsNothing()
    {
        var projection = TimelineProjector.Project(
            Context(InForce("2016-02-16", 3, 3), [Maintenance()], [RecordedGrant("2016-02-16")]),
            Settings("P10Y", 20));

        Assert.Empty(projection.Items);
        Assert.Empty(projection.Diagnostics);
    }

    [Fact(DisplayName = "Two recorded Actions that start one cycle project it once: no duplicate item, and the cycle is not advanced twice")]
    public void Recorded_TwoStartsOfOneCycle_ProjectItOnce()
    {
        var single = TimelineProjector.Project(
            Context(InForce("2020-02-18", 1, 1), [Maintenance()], [RecordedGrant("2020-02-18", "action-grant-1")]),
            Settings("P10Y", 20));
        var twice = TimelineProjector.Project(
            Context(InForce("2020-02-18", 1, 1), [Maintenance()], [RecordedGrant("2020-02-18", "action-grant-1"), RecordedGrant("2020-02-18", "action-grant-2")]),
            Settings("P10Y", 20));

        Assert.Equal(Rows(single), Rows(twice));
        Assert.Equal(single.StepsTaken + 1, twice.StepsTaken); // the second Action is one step; its cycle adds none
        Assert.Empty(twice.Diagnostics);
    }

    [Fact(DisplayName = "A recorded Action that starts no cycle is not simulated")]
    public void Recorded_ActionWithoutACycle_TakesNoStep()
    {
        var other = Fixtures.Action("US.PAT.OA.RESPONSE.FILED", Fixtures.Date("2026-11-01"), "action-response-1");
        var projection = TimelineProjector.Project(Context(InForce("2020-02-18", 1, 1), [Maintenance()], [other]), Settings("P10Y", 20));

        Assert.Empty(projection.Items);
        Assert.Equal(0, projection.StepsTaken);
    }

    [Fact(DisplayName = "A cycle that starts on a stage a derivation writes keeps its later periods: each is evaluated with the derivations too")]
    public void Recorded_LaterPeriodsNeedTheDerivations()
    {
        // The right is still at stage FILED; the grant's own derivation writes GRANTED, which the maintenance cycle starts on.
        var facts = With(InForce("2026-02-10"), StageFact, FactValue.OfText("FILED"));
        var derivation = Fixtures.Compile(Fixtures.ExampleRule("rule.valid.field-derivation.json"));

        var projection = TimelineProjector.Project(Context(facts, [Maintenance(), derivation], [RecordedGrant("2026-02-10")]), Settings("P10Y", 20));
        var without = TimelineProjector.Project(Context(facts, [Maintenance()], [RecordedGrant("2026-02-10")]), Settings("P10Y", 20));

        Assert.Equal(["period:1", "period:2"], projection.Items.Select(i => i.MemberKey).Where(k => !k.Contains('/', StringComparison.Ordinal)));
        Assert.Empty(without.Items); // the control: the cycle does not start without the derivation
    }

    [Fact(DisplayName = "A recorded Action projects its cycle only: the Tasks its other rules created already exist")]
    public void Recorded_OtherRulesOfTheAction_AreNotProjected()
    {
        const string familyKey = "US-PAT-GRANT-FAMILY";
        var family = Fixtures.Compile(Fixtures.Variant(NonFinalJson(), familyKey, r => r["match"]!["trigger"] = GrantedCode));

        var recorded = TimelineProjector.Project(
            Context(InForce("2020-02-18", 1, 1), [Maintenance(), family], [RecordedGrant("2020-02-18")]), Settings("P10Y", 20));
        var expected = TimelineProjector.Project(Context(Filed(), [Maintenance(), family]), Settings("P10Y", 20, ExpectGrant()));

        Assert.NotEmpty(recorded.Items);
        Assert.DoesNotContain(recorded.Items, i => i.Rule.RuleKey == familyKey);
        Assert.Contains(expected.Items, i => i.Rule.RuleKey == familyKey); // the control: an expected grant does project the family
    }

    // ── nothing is guessed ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "An expected Action dated before the as-of date is reported, not projected")]
    public void Expectation_Elapsed_IsReported()
    {
        // Filed 2026-03-03 + 3 months = 2026-06-03, before 2026-12-08, and no office action is recorded.
        var projection = TimelineProjector.Project(Context(Filed(), [NonFinal()]), Settings("P5Y", 10, ExpectFirstAction("P3M")));

        Assert.Empty(projection.Items);
        var elapsed = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.ExpectedDateElapsed, elapsed.Kind);
        Assert.Equal(FirstActionCode, elapsed.ActionTypeCode);
        Assert.Contains("2026-06-03", elapsed.Message, StringComparison.Ordinal);
        Assert.Equal(0, projection.StepsTaken);
    }

    [Fact(DisplayName = "An expectation whose date runs past the last representable date is reported as a content defect, not thrown")]
    public void Expectation_AbsurdLag_IsReported()
    {
        var projection = TimelineProjector.Project(Context(Filed(), [NonFinal()]), Settings("P5Y", 10, ExpectFirstAction("P200000Y")));

        Assert.Empty(projection.Items);
        var defect = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.ContentDefect, defect.Kind);
        Assert.Equal(FirstActionCode, defect.ActionTypeCode);
        Assert.Equal(0, projection.StepsTaken);
    }

    [Theory(DisplayName = "An expectation whose anchor fact is missing or null is reported with the fact's name")]
    [InlineData(false)]
    [InlineData(true)]
    public void Expectation_MissingAnchor_IsReported(bool present)
    {
        var facts = present ? With(Filed(), "asset.dates.publication", FactValue.Null) : Filed();
        var spec = new ExpectedActionSpec
        {
            ActionTypeCode = FirstActionCode,
            AnchorFact = "asset.dates.publication",
            Lag = Spaarke.Rules.Dates.DatePeriod.Parse("P6M"),
        };

        var projection = TimelineProjector.Project(Context(facts, [NonFinal()]), Settings("P5Y", 10, spec));

        Assert.Empty(projection.Items);
        var missing = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.MissingFact, missing.Kind);
        Assert.Equal(["asset.dates.publication"], missing.MissingFacts);
    }

    [Theory(DisplayName = "An expectation restricted to stages needs the stage fact; absent or null, the projection says so")]
    [InlineData(false)]
    [InlineData(true)]
    public void Expectation_MissingStage_IsReported(bool present)
    {
        var facts = present
            ? With(Filed(), StageFact, FactValue.Null)
            : Fixtures.Facts(Filed().Names.Where(n => n != StageFact).Select(n => (n, GetFact(Filed(), n))));

        var projection = TimelineProjector.Project(Context(facts, [NonFinal()]), Settings("P5Y", 10, ExpectFirstAction()));

        var missing = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.MissingFact, missing.Kind);
        Assert.Equal([StageFact], missing.MissingFacts);
    }

    [Fact(DisplayName = "A missing renewal fact is reported by the step that needed it, and the cycle is not projected")]
    public void Cycle_MissingRenewalFacts_AreReported()
    {
        var facts = Fixtures.Facts(InForce("2020-02-18").Names
            .Where(n => !n.StartsWith("asset.renewal", StringComparison.Ordinal))
            .Select(n => (n, GetFact(InForce("2020-02-18"), n))));

        var projection = TimelineProjector.Project(Context(facts, [Maintenance()], [RecordedGrant("2020-02-18")]), Settings("P10Y", 10));

        Assert.Empty(projection.Items);
        var missing = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.MissingFact, missing.Kind);
        Assert.Equal("US-PAT-MAINTENANCE", missing.RuleKey);
        Assert.Equal(1, missing.Step);
        Assert.Contains("asset.renewal.lastRecordedPeriod", missing.MissingFacts);
    }

    [Fact(DisplayName = "With no expectations and no recorded Actions there is nothing to project")]
    public void NothingExpected_NothingProjected()
    {
        var projection = TimelineProjector.Project(Context(Filed(), [NonFinal(), Maintenance()]), Settings("P10Y", 10));

        Assert.Empty(projection.Items);
        Assert.Empty(projection.Diagnostics);
        Assert.Equal(0, projection.StepsTaken);
        Assert.False(projection.StepLimitReached);
    }

    // ── settings ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "The step limit is between 1 and the hard maximum")]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(ProjectionSettings.HardMaxSteps + 1)]
    public void Settings_RefuseAnOutOfRangeStepLimit(int maxSteps)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineProjector.Project(Context(Filed(), [NonFinal()]), Settings("P1Y", maxSteps)));
    }

    [Fact(DisplayName = "Two expectations for one Action type, and a code fact set twice, are refused")]
    public void Settings_RefuseDuplicates()
    {
        Assert.Throws<ArgumentException>(() => TimelineProjector.Project(Context(Filed(), [NonFinal()]), Settings("P5Y", 10, ExpectFirstAction(), ExpectFirstAction("P15M"))));

        var twice = ExpectGrant();
        var settings = Settings("P5Y", 10, new ExpectedActionSpec
        {
            ActionTypeCode = twice.ActionTypeCode,
            AnchorFact = twice.AnchorFact,
            Lag = twice.Lag,
            SetsCodes = [new KeyValuePair<string, string>(StageFact, "GRANTED"), new KeyValuePair<string, string>(StageFact, "PENDING")],
        });
        Assert.Throws<ArgumentException>(() => TimelineProjector.Project(Context(Filed(), [NonFinal()]), settings));
    }

    [Theory(DisplayName = "An expectation with no stage list or no code facts is refused as a null, not as a crash in the simulation")]
    [InlineData(true)]
    [InlineData(false)]
    public void Settings_RefuseNullLists(bool stages)
    {
        var spec = new ExpectedActionSpec
        {
            ActionTypeCode = FirstActionCode,
            AnchorFact = "asset.dates.filing",
            Lag = Spaarke.Rules.Dates.DatePeriod.Parse("P14M"),
            WhenStageCodes = stages ? null! : [],
            SetsCodes = stages ? [] : null!,
        };

        Assert.Throws<ArgumentNullException>(() => TimelineProjector.Project(Context(Filed(), [NonFinal()]), Settings("P5Y", 10, spec)));
    }

    [Fact(DisplayName = "A horizon that runs past the last representable date is refused, not wrapped")]
    public void Settings_RefuseAnAbsurdHorizon() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineProjector.Project(Context(Filed(), [NonFinal()]), Settings("P200000Y", 10)));

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A US utility patent granted 2026-11-03 (filed 2026-03-03) with no renewal history: the annuity counts from the filing date.</summary>
    private static FactSnapshot InForceForAnnuity() => Fixtures.Facts(InForce("2026-11-03").Names
        .Select(n => (n, n == "asset.dates.filing" ? FactValue.OfDate(Fixtures.Date("2026-03-03")) : GetFact(InForce("2026-11-03"), n))));

    private static FactValue GetFact(FactSnapshot facts, string name) => facts.TryGet(name, out var value) ? value : throw new InvalidOperationException(name);
}
