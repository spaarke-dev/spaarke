using FluentAssertions;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a: which period lapsed, and whether a history shows a lapse (<see cref="IpReinstatementRules"/>), over the one
/// judged history (<see cref="IpRenewalHistory.Judge{T}"/>). KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class IpReinstatementRulesTests
{
    private static readonly Guid Right = Guid.Parse("a064c000-0000-4000-8000-0000000000d1");
    private static readonly Guid App = Guid.Parse("a064c000-0000-4000-8000-0000000000aa");
    private static readonly Guid DesignItem = Guid.Parse("a064c000-0000-4000-8000-0000000000c1");
    private static readonly DateOnly ReinstatedOn = new(2026, 12, 1);

    private static IpRenewalDecisionRow Row(
        int period, long? outcome = null, string? due = null, long? pipeline = null, long? decision = null, int? covered = null, Guid? designItem = null) => new()
        {
            Id = IpRenewalRowId.RowIdOf(Right, designItem, period),
            CreatedBy = App,
            RightId = Right,
            DesignItemId = designItem,
            PeriodNumber = period,
            PeriodsCovered = covered,
            Outcome = outcome,
            Pipeline = pipeline,
            Decision = decision,
            DueDate = due is null ? null : DateOnly.ParseExact(due, "yyyy-MM-dd"),
            OfficeZoneId = "Europe/London",
        };

    private static IpRenewalJudgedHistory<IpRenewalDecisionRow>.Readable History(params IpRenewalDecisionRow[] rows) =>
        IpRenewalHistory.Judge(rows, Right, App, new Dictionary<Guid, IpRenewalCreatorKind>(), skippedThroughPeriod: null)
            .Should().BeOfType<IpRenewalJudgedHistory<IpRenewalDecisionRow>.Readable>().Subject;

    private static IpLapsedPeriod Lapsed(params IpRenewalDecisionRow[] rows) => IpReinstatementRules.LapsedPeriod(History(rows), ReinstatedOn);

    private const long PipelineLapsed = IpRenewalDecisionRules.PipelineLapsed;
    private const long OutcomeAbandoned = IpFactCodes.OutcomeAbandoned;

    [Fact]
    public void ARowWhosePipelineIsLapsed_IsTheLapsedPeriod_AndIsOpenWithNoOutcome() =>
        Lapsed(Row(4, IpFactCodes.OutcomePaid, "2025-03-31"), Row(5, null, "2027-03-31", PipelineLapsed))
            .Should().Be(new IpLapsedPeriod(5, new DateOnly(2027, 3, 31), StillOpen: true, HasDesignItemRows: false));

    [Fact]
    public void ALapsedRowWithAnOutcome_IsNotOpen() =>
        Lapsed(Row(5, OutcomeAbandoned, "2026-03-31", PipelineLapsed)).Should().Be(new IpLapsedPeriod(5, new DateOnly(2026, 3, 31), StillOpen: false, HasDesignItemRows: false));

    [Fact]
    public void AnAbandonedRow_IsTheLapsedPeriod_UnlessALaterPaidRowFollows()
    {
        Lapsed(Row(5, OutcomeAbandoned, "2026-03-31")).Should().Be(new IpLapsedPeriod(5, new DateOnly(2026, 3, 31), false, false));
        Lapsed(Row(5, OutcomeAbandoned), Row(4, IpFactCodes.OutcomePaid)).Period.Should().Be(5, "an earlier payment does not follow it");
        Lapsed(Row(5, OutcomeAbandoned), Row(6, IpFactCodes.OutcomePaid)).Period.Should().BeNull();
        Lapsed(Row(5, OutcomeAbandoned), Row(6, IpFactCodes.OutcomePaidOtherChannel)).Period.Should().BeNull();
    }

    /// <summary>A row whose pipeline is Lapsed stops counting when a later period is paid, as an abandoned row does, with or without an outcome.</summary>
    [Theory]
    [InlineData(null)] // no outcome, and due before the office's decision: it counts as a lapsed row only, never as an open one
    [InlineData(OutcomeAbandoned)]
    public void ARowWhosePipelineIsLapsed_IsTheLapsedPeriod_UnlessALaterPaidRowFollows(long? outcome)
    {
        var five = Row(5, outcome, "2026-03-31", PipelineLapsed);
        Lapsed(five).Should().Be(new IpLapsedPeriod(5, new DateOnly(2026, 3, 31), StillOpen: outcome is null, HasDesignItemRows: false));
        Lapsed(five, Row(6, IpFactCodes.OutcomePaid)).Should().Be(new IpLapsedPeriod(null, null, null, false));
        Lapsed(five, Row(6, IpFactCodes.OutcomePaidOtherChannel)).Period.Should().BeNull();
        Lapsed(five, Row(6, IpFactCodes.OutcomePaid), Row(7, outcome, "2026-09-30", PipelineLapsed)).Period.Should().Be(7);
        Lapsed(five, Row(4, IpFactCodes.OutcomePaid)).Period.Should().Be(5, "an earlier payment does not follow it");
        Lapsed(five, Row(4, IpFactCodes.OutcomePaid, covered: 3)).Period.Should().BeNull("a paid row counts through its last period, here 6");
        Lapsed(five, Row(3, IpFactCodes.OutcomePaid, covered: 2)).Period.Should().Be(5, "here through period 4");
    }

    [Fact]
    public void AnOpenRowWithAnyOtherPipeline_StillCounts_WhateverIsPaidLater() =>
        Lapsed(Row(5, null, "2026-03-31"), Row(6, IpFactCodes.OutcomePaid)).Should().Be(new IpLapsedPeriod(5, new DateOnly(2026, 3, 31), StillOpen: true, false));

    [Theory]
    [InlineData("2026-11-30", 5)]
    [InlineData("2026-12-01", null)] // due on the day itself is not before it
    [InlineData("2027-03-31", null)]
    [InlineData(null, null)]
    public void AnOpenRow_IsTheLapsedPeriod_OnlyWhenItWasDueBeforeTheOfficesDecision(string? due, int? period)
    {
        Lapsed(Row(5, null, due)).Period.Should().Be(period);
        Lapsed(Row(5, IpFactCodes.OutcomeOnHold, due)).Period.Should().Be(period, "a row on hold is open");
        Lapsed(Row(5, IpFactCodes.OutcomeOnHold, due)).StillOpen.Should().Be(period is null ? null : true);
    }

    [Theory]
    [InlineData(IpFactCodes.OutcomePaid)]
    [InlineData(IpFactCodes.OutcomeCancelled)]
    [InlineData(IpFactCodes.OutcomeNotPayable)]
    public void ARowThatIsFinished_IsNoLapse_WhateverWasDecidedOnItBefore(long outcome) =>
        Lapsed(Row(5, outcome, "2026-03-31", decision: IpRenewalDecisionRules.DecisionAbandon)).Should().Be(new IpLapsedPeriod(null, null, null, false));

    [Fact]
    public void WhenSeveralRowsQualify_TheHighestPeriodIsChosen_AndTheAnswerDescribesThatRow()
    {
        Lapsed(Row(5, null, "2026-03-31", PipelineLapsed), Row(6, OutcomeAbandoned, "2027-03-31"))
            .Should().Be(new IpLapsedPeriod(6, new DateOnly(2027, 3, 31), StillOpen: false, HasDesignItemRows: false));
        Lapsed(Row(6, null, "2026-09-30"), Row(5, OutcomeAbandoned, "2026-03-31", PipelineLapsed))
            .Should().Be(new IpLapsedPeriod(6, new DateOnly(2026, 9, 30), StillOpen: true, HasDesignItemRows: false));
    }

    [Fact]
    public void ARowThatCoversSeveralPeriods_CountsThroughItsLastOne()
    {
        Lapsed(Row(5, null, "2026-03-31", PipelineLapsed, covered: 5)).Period.Should().Be(9);
        Lapsed(Row(3, null, "2026-03-31", PipelineLapsed, covered: 5), Row(6, null, "2026-04-30")).Period.Should().Be(7, "the block reaches further than period 6");
        // "Later" too: a paid block that starts before the abandoned period and reaches past it follows it.
        Lapsed(Row(6, OutcomeAbandoned), Row(5, IpFactCodes.OutcomePaid, covered: 5)).Period.Should().BeNull();
    }

    /// <summary>A period that is itself paid is not the lapsed one, also when it is the last period of the paid block.</summary>
    [Theory]
    [InlineData(OutcomeAbandoned, null)]
    [InlineData(null, PipelineLapsed)]
    public void ARowInsideAPaidBlock_IsNotTheLapsedPeriod(long? outcome, long? pipeline)
    {
        var block = Row(4, IpFactCodes.OutcomePaid, "2025-03-31", covered: 3); // periods 4 to 6
        Lapsed(Row(5, outcome, "2026-03-31", pipeline), block).Period.Should().BeNull("inside the block");
        Lapsed(Row(6, outcome, "2026-03-31", pipeline), block).Period.Should().BeNull("the block's last period");
        Lapsed(Row(7, outcome, "2026-03-31", pipeline), block).Period.Should().Be(7, "the first period after the block is not paid");
    }

    [Fact]
    public void RowsOfADesignItem_AreNeverTheLapsedPeriod_AndAreReported()
    {
        Lapsed(Row(5, null, "2026-03-31", PipelineLapsed, designItem: DesignItem)).Should().Be(new IpLapsedPeriod(null, null, null, HasDesignItemRows: true));
        // A paid row of a design item says nothing about the right's own series.
        Lapsed(Row(5, OutcomeAbandoned), Row(6, IpFactCodes.OutcomePaid, designItem: DesignItem)).Should().Be(new IpLapsedPeriod(5, null, false, true));
    }

    [Fact]
    public void NoRow_IsNoLapsedPeriod() => Lapsed().Should().Be(new IpLapsedPeriod(null, null, null, false));

    // ── Whether the history shows a lapse at all (the stage route) ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("2026-12-08T23:59:00Z", false)] // still 8 December in London
    [InlineData("2026-12-09T00:01:00Z", true)]
    public void AnAbandonedRow_ShowsALapse_OnceItsLastPayableDateHasPassed_InTheOfficesOwnZone(string now, bool shows)
    {
        var row = Row(5, OutcomeAbandoned, "2026-06-08") with { GraceEnd = new DateOnly(2026, 12, 8) };
        IpReinstatementRules.ShowsALapse(History(row), DateTimeOffset.Parse(now).UtcDateTime).Should().Be(shows);
        IpReinstatementRules.ShowsALapse(History(row with { GraceEnd = null, DueDate = new DateOnly(2026, 12, 8) }), DateTimeOffset.Parse(now).UtcDateTime)
            .Should().Be(shows, "with no grace end the due date is the last payable date");
    }

    [Fact]
    public void AnAbandonedRow_WithNoUsableZoneOrNoDate_CountsAsPassed()
    {
        var now = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);
        IpReinstatementRules.ShowsALapse(History(Row(5, OutcomeAbandoned, "2030-01-01") with { OfficeZoneId = null }), now).Should().BeTrue();
        IpReinstatementRules.ShowsALapse(History(Row(5, OutcomeAbandoned, "2030-01-01") with { OfficeZoneId = "Not/AZone" }), now).Should().BeTrue();
        IpReinstatementRules.ShowsALapse(History(Row(5, OutcomeAbandoned)), now).Should().BeTrue();
        IpReinstatementRules.ShowsALapse(History(Row(5, OutcomeAbandoned, "2030-01-01")), now).Should().BeFalse();
    }

    /// <summary>The two differ on purpose: the right did lapse, so the stage route asks for a reinstatement, although no period is left to reinstate.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(OutcomeAbandoned)]
    public void ALapsedRowWithALaterPaidPeriod_ShowsALapse_AndIsNotTheLapsedPeriod(long? outcome)
    {
        var history = History(Row(5, outcome, "2026-03-31", PipelineLapsed), Row(6, IpFactCodes.OutcomePaid));

        IpReinstatementRules.LapsedPeriod(history, ReinstatedOn).Period.Should().BeNull();
        IpReinstatementRules.ShowsALapse(history, new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc)).Should().BeTrue();
    }

    [Fact]
    public void AnOpenRowThatIsOverdue_IsNotALapseByItself()
    {
        var now = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);
        IpReinstatementRules.ShowsALapse(History(Row(5, null, "2026-03-31")), now).Should().BeFalse();
        IpReinstatementRules.ShowsALapse(History(Row(5, null, "2026-03-31", PipelineLapsed)), now).Should().BeTrue();
    }
}
