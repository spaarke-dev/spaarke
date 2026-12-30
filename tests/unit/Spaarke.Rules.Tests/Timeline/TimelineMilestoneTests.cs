using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Timeline;
using Xunit;
using Fixtures = Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;
using static Spaarke.Rules.Tests.Timeline.TimelineFixtures;

namespace Spaarke.Rules.Tests.Timeline;

/// <summary>
/// Review R4b-2: a cycle whose base is a date fact that only an expected Action establishes (US maintenance fees on
/// <c>asset.dates.grant</c>, which an expected <c>US.PAT.GRANTED</c> records). The catalog marks the Action a milestone with
/// <c>recordsFact</c>; the evaluator's milestone overlay (review R3b-6) sets that fact to the Action's date, so the fees are projected,
/// and every date derived from the expected Action is <see cref="ProjectedDateBasis.Estimated"/>.
/// </summary>
/// <remarks>
/// Filing 2026-03-03, grant expected 2 years later: 2028-03-03. Fees at 3.5 and 7.5 years from it: 2031-09-03 and 2035-09-03 (Labor
/// Day, rolled to 2035-09-04); the third, 2039-09-03, is outside the USPTO calendar's coverage.
/// </remarks>
public sealed class TimelineMilestoneTests
{
    [Fact(DisplayName = "R4b-2: an expected grant establishes the grant date, so a grant-based fee cycle projects its periods, all Estimated")]
    public void ExpectedGrant_ProjectsGrantBasedFees_AsEstimated()
    {
        var facts = Filed();
        Assert.True(facts.TryGet("asset.dates.grant", out var grant) && grant.Kind == FactKind.Null); // only the expected Action can supply it

        var projection = TimelineProjector.Project(Context(facts, [Maintenance()]), Settings("P15Y", 50, ExpectGrant()));

        var periods = projection.Items.Where(i => i.Kind == ProjectedItemKind.RenewalPeriod).ToList();
        Assert.Equal([1, 2], periods.Select(p => p.PeriodNumber));
        Assert.All(periods, p => Assert.Equal(Fixtures.Date("2028-03-03"), p.Renewal!.BasisDate));
        Assert.Equal([Fixtures.Date("2031-09-03"), Fixtures.Date("2035-09-04")], periods.Select(p => p.Date));
        Assert.NotEmpty(projection.Items.Where(i => i.Kind == ProjectedItemKind.Task));
        Assert.All(projection.Items, item => Assert.Equal(ProjectedDateBasis.Estimated, item.DateBasis));
        Assert.DoesNotContain(projection.Diagnostics, d => d.Kind is ProjectionDiagnosticKind.MissingFact or ProjectionDiagnosticKind.ExpectedMilestoneRecorded);
    }

    [Fact(DisplayName = "405i: the timeline projects no period of a rule that sets the service-start flag, and says why; the same rule without it projects its periods")]
    public void ServiceStartFlag_ProjectsNothing()
    {
        var flagged = MaintenanceJson();
        flagged["cycle"]!["paidOtherChannelBeforeServiceStart"] = true;
        var facts = With(Filed(), "asset.renewalInstruction.serviceStartDate", FactValue.OfDate(Fixtures.Date("2033-01-01")));

        var projection = TimelineProjector.Project(Context(facts, [Fixtures.Compile(flagged)]), Settings("P15Y", 50, ExpectGrant()));

        Assert.DoesNotContain(projection.Items, i => i.Kind is ProjectedItemKind.RenewalPeriod or ProjectedItemKind.Task);
        Assert.Contains(projection.Diagnostics, d => d.Kind == ProjectionDiagnosticKind.ContentDefect && d.Message.StartsWith("RV069: ", StringComparison.Ordinal));

        var control = TimelineProjector.Project(Context(facts, [Maintenance()]), Settings("P15Y", 50, ExpectGrant()));
        Assert.Contains(control.Items, i => i.Kind == ProjectedItemKind.RenewalPeriod);
        Assert.DoesNotContain(control.Diagnostics, d => d.Kind == ProjectionDiagnosticKind.ContentDefect);
    }

    [Fact(DisplayName = "R4b-2: a recorded grant date wins over the expected grant's estimate: fees count from it and are Computed, and a diagnostic says so")]
    public void RecordedGrant_WinsOverTheEstimate()
    {
        // Stage still FILED, so the grant is expected (estimate 2028-03-03), but the grant date 2027-06-15 is already recorded.
        var facts = With(Filed(), "asset.dates.grant", FactValue.OfDate(Fixtures.Date("2027-06-15")));

        var projection = TimelineProjector.Project(Context(facts, [Maintenance()]), Settings("P15Y", 50, ExpectGrant()));

        // 3.5 years: 2030-12-15 is a Sunday, rolled to Monday 2030-12-16; 7.5 years: 2034-12-15 (Friday); 11.5 years is outside the coverage.
        var periods = projection.Items.Where(i => i.Kind == ProjectedItemKind.RenewalPeriod).ToList();
        Assert.Equal([1, 2], periods.Select(p => p.PeriodNumber));
        Assert.All(periods, p => Assert.Equal(Fixtures.Date("2027-06-15"), p.Renewal!.BasisDate));
        Assert.Equal([Fixtures.Date("2030-12-16"), Fixtures.Date("2034-12-15")], periods.Select(p => p.Date));
        Assert.All(projection.Items, item => Assert.Equal(ProjectedDateBasis.Computed, item.DateBasis));
        Assert.Equal(Fixtures.Date("2027-06-15"), periods[0].Trigger.ActionDate);
        Assert.Equal(ProjectedTriggerOrigin.ExpectedAction, periods[0].Trigger.Origin);

        var recorded = Assert.Single(projection.Diagnostics, d => d.Kind == ProjectionDiagnosticKind.ExpectedMilestoneRecorded);
        Assert.Equal(GrantedCode, recorded.ActionTypeCode);
        Assert.Contains("asset.dates.grant", recorded.Message, StringComparison.Ordinal);
        Assert.Contains("2027-06-15", recorded.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "R4c-4: a recorded grant with renewal period 1 open and the stage lagging: period 1 is real (not projected), period 2 is projected once")]
    public void RecordedGrant_OpenPeriod_IsNotProjectedAgain()
    {
        // Granted 2023-06-15 (recorded), stage still ALLOWED so the grant is expected; the right already has period 1 open (its Tasks
        // exist). Period 1: due 2026-12-15. Period 2: 2030-12-15 is a Sunday, rolled to 2030-12-16. Period 3: 2034-12-15.
        var facts = With(With(Filed("ALLOWED"), "asset.dates.grant", FactValue.OfDate(Fixtures.Date("2023-06-15"))), "asset.renewal.openPeriodNumber", FactValue.OfInteger(1));
        var expectGrant = ExpectGrantWhenAllowed();

        var projection = TimelineProjector.Project(Context(facts, [Maintenance()]), Settings("P10Y", 50, expectGrant));

        Assert.DoesNotContain(projection.Items, i => i.PeriodNumber == 1);
        var periods = projection.Items.Where(i => i.Kind == ProjectedItemKind.RenewalPeriod).ToList();
        Assert.Equal([2, 3], periods.Select(p => p.PeriodNumber));
        Assert.Equal([Fixtures.Date("2030-12-16"), Fixtures.Date("2034-12-15")], periods.Select(p => p.Date));
        Assert.Single(projection.Items, i => i.Kind == ProjectedItemKind.Task && i.MemberKey == "period:2/due");
        Assert.Equal(ProjectedTriggerOrigin.PreviousPeriod, periods[0].Trigger.Origin);
        Assert.Equal(1, periods[0].Trigger.PreviousPeriodNumber);
        Assert.All(projection.Items, item => Assert.Equal(ProjectedDateBasis.Computed, item.DateBasis));
        Assert.Single(projection.Diagnostics, d => d.Kind == ProjectionDiagnosticKind.ExpectedMilestoneRecorded);
    }

    [Fact(DisplayName = "R4c-4 (negative): the same recorded grant with no open period projects period 1")]
    public void RecordedGrant_NoOpenPeriod_ProjectsPeriodOne()
    {
        var facts = With(Filed("ALLOWED"), "asset.dates.grant", FactValue.OfDate(Fixtures.Date("2023-06-15")));
        var expectGrant = ExpectGrantWhenAllowed();

        var projection = TimelineProjector.Project(Context(facts, [Maintenance()]), Settings("P10Y", 50, expectGrant));

        Assert.Equal([1, 2, 3], projection.Items.Where(i => i.Kind == ProjectedItemKind.RenewalPeriod).Select(p => p.PeriodNumber));
    }

    /// <summary>The grant expected while the right lags at ALLOWED (the milestone may already be recorded).</summary>
    private static ExpectedActionSpec ExpectGrantWhenAllowed() => new()
    {
        ActionTypeCode = GrantedCode,
        AnchorFact = "asset.dates.filing",
        Lag = ExpectGrant().Lag,
        WhenStageCodes = ["ALLOWED"],
        SetsCodes = ExpectGrant().SetsCodes,
    };

    [Fact(DisplayName = "R4b-2: a recorded milestone date before the as-of date is a fact, not a stale estimate")]
    public void RecordedGrant_BeforeAsOf_IsNotStale()
    {
        var facts = With(Filed(), "asset.dates.grant", FactValue.OfDate(Fixtures.Date("2025-06-16")));

        var projection = TimelineProjector.Project(Context(facts, [Maintenance()]), Settings("P15Y", 50, ExpectGrant()));

        Assert.DoesNotContain(projection.Diagnostics, d => d.Kind == ProjectionDiagnosticKind.ExpectedDateElapsed);
        var periods = projection.Items.Where(i => i.Kind == ProjectedItemKind.RenewalPeriod).ToList();
        Assert.NotEmpty(periods);
        Assert.All(periods, p => Assert.Equal(Fixtures.Date("2025-06-16"), p.Renewal!.BasisDate));
        Assert.All(projection.Items, item => Assert.Equal(ProjectedDateBasis.Computed, item.DateBasis));
    }

    [Fact(DisplayName = "R4b-2: the same projection twice is byte-identical")]
    public void ExpectedGrant_IsDeterministic()
    {
        byte[] Once() => TimelineJson.Canonical(TimelineProjector.Project(Context(Filed(), [Maintenance()]), Settings("P15Y", 50, ExpectGrant())));

        Assert.Equal(Once(), Once());
    }

    [Fact(DisplayName = "R4b-2: with no catalog there is no recordsFact, so the grant date stays missing and nothing is guessed")]
    public void NoCatalog_GrantDateMissing_ProjectsNothing()
    {
        var projection = TimelineProjector.Project(Context(Filed(), [Maintenance()], withCatalog: false), Settings("P15Y", 50, ExpectGrant()));

        Assert.Empty(projection.Items);
        var missing = Assert.Single(projection.Diagnostics);
        Assert.Equal(ProjectionDiagnosticKind.MissingFact, missing.Kind);
        Assert.Contains("asset.dates.grant", missing.MissingFacts);
        Assert.Equal(GrantedCode, missing.ActionTypeCode);
    }
}
