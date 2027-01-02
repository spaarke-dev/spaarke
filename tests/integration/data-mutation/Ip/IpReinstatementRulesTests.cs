using FluentAssertions;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Shared.Ip;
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

    private static IpLapsedPeriod Lapsed(params IpRenewalDecisionRow[] rows) => LapsedWith([], rows);

    private static IpLapsedPeriod LapsedWith(IReadOnlyList<IpClosedByMistake> inForce, params IpRenewalDecisionRow[] rows) =>
        IpReinstatementRules.LapsedPeriod(History(rows), ReinstatedOn, inForce);

    /// <summary>A period that a person closed.</summary>
    private static IpRenewalDecisionRow Closed(int period, string? due = null, long outcome = IpFactCodes.OutcomePaidOtherChannel) => Row(period, outcome, due) with
    {
        CreatedOn = IpPeriodCloseSamples.RowCreatedAt.AddMilliseconds(300),
        DecidedOn = IpPeriodCloseSamples.ClosedAt,
    };

    /// <summary>The statement in force that <paramref name="row"/> was closed by mistake, as the reader gives it.</summary>
    private static IpClosedByMistake Stated(IpRenewalDecisionRow row, string? notTrusted = null, bool readable = true) =>
        new(Right, IpPeriodCloseSamples.Mistake(Right, row.PeriodNumber!.Value, row.DesignItemId, IpRenewalDecisionKey.OutcomeText(row.Outcome), row.DecidedOn).RecordId, null)
        {
            RenewalId = readable ? row.Id : null,
            PeriodNumber = readable ? row.PeriodNumber : null,
            NotTrustedCode = notTrusted,
        };

    private const long PipelineLapsed = IpRenewalDecisionRules.PipelineLapsed;
    private const long OutcomeAbandoned = IpFactCodes.OutcomeAbandoned;
    private const long OutcomeNotPaid = IpFactCodes.OutcomeNotPaid;

    [Fact]
    public void ARowWhosePipelineIsLapsed_IsTheLapsedPeriod_AndIsOpenWithNoOutcome() =>
        Lapsed(Row(4, IpFactCodes.OutcomePaid, "2025-03-31"), Row(5, null, "2027-03-31", PipelineLapsed))
            .Should().Be(new IpLapsedPeriod(5, new DateOnly(2027, 3, 31), StillOpen: true, HasDesignItemRows: false));

    [Fact]
    public void ALapsedRowWithAnOutcome_IsNotOpen() =>
        Lapsed(Row(5, OutcomeAbandoned, "2026-03-31", PipelineLapsed)).Should().Be(new IpLapsedPeriod(5, new DateOnly(2026, 3, 31), StillOpen: false, HasDesignItemRows: false));

    /// <summary>A row that was abandoned and one that ended as not paid count alike.</summary>
    [Theory]
    [InlineData(OutcomeAbandoned)]
    [InlineData(OutcomeNotPaid)]
    public void AnAbandonedOrNotPaidRow_IsTheLapsedPeriod_UnlessALaterPaidRowFollows(long outcome)
    {
        Lapsed(Row(5, outcome, "2026-03-31")).Should().Be(new IpLapsedPeriod(5, new DateOnly(2026, 3, 31), false, false));
        Lapsed(Row(5, outcome, "2027-03-31")).Period.Should().Be(5, "it counts whatever its due date");
        Lapsed(Row(5, outcome), Row(4, IpFactCodes.OutcomePaid)).Period.Should().Be(5, "an earlier payment does not follow it");
        Lapsed(Row(5, outcome), Row(6, IpFactCodes.OutcomePaid)).Period.Should().BeNull();
        Lapsed(Row(5, outcome), Row(6, IpFactCodes.OutcomePaidOtherChannel)).Period.Should().BeNull();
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
    [InlineData(OutcomeNotPaid, null)]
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

    // ── A period stated as closed by mistake (close a renewal period by hand, slice S7) ───────────────────────────────────────────

    [Theory]
    [InlineData(IpFactCodes.OutcomePaidOtherChannel)]
    [InlineData(IpFactCodes.OutcomeNotPayable)]
    public void AStatedMistake_IsNoPayment_AndIsTheLapsedPeriodWhenItWasDue(long outcome)
    {
        var closed = Closed(5, "2026-03-31", outcome);

        Lapsed(closed).Period.Should().BeNull("the row alone says that nothing was owed");
        LapsedWith([Stated(closed)], closed).Should().Be(new IpLapsedPeriod(5, new DateOnly(2026, 3, 31), StillOpen: false, HasDesignItemRows: false),
            "the row still holds an outcome");
        LapsedWith([Stated(closed)], closed with { DueDate = ReinstatedOn }).Period.Should().BeNull("not due before the office's decision");
        LapsedWith([Stated(closed)], closed with { DueDate = null }).Period.Should().BeNull();
    }

    [Fact]
    public void AStatedMistake_DoesNotHideTheLapseOfAnEarlierPeriod_AndAnotherPeriodsPaymentStillDoes()
    {
        var (abandoned, later) = (Row(4, OutcomeAbandoned, "2025-03-31"), Closed(5, "2027-03-31"));
        Lapsed(abandoned, later).Period.Should().BeNull("period 5 is paid");
        LapsedWith([Stated(later)], abandoned, later).Period.Should().Be(4);
        LapsedWith([Stated(later)], abandoned, later, Row(6, IpFactCodes.OutcomePaid)).Period.Should().BeNull("period 6 is paid, and nobody says it is not");
        LapsedWith([Stated(Closed(7))], abandoned, later).Period.Should().BeNull("the statement is about another period");
    }

    /// <summary>A record that cannot be read names no period; its id says which row it is about.</summary>
    [Fact]
    public void AStatementThatIsNotTrusted_CountsAsWell_AndOneThatCannotBeReadIsFoundByItsId()
    {
        var (closed, other) = (Closed(5, "2026-03-31"), Closed(6, "2026-04-30"));

        foreach (var stated in new[] { Stated(closed, IpPeriodCloseRecords.ChangedCode), Stated(closed, IpPeriodCloseRecords.UnreadableFactsCode, readable: false) })
        {
            LapsedWith([stated], closed).Period.Should().Be(5);
            IpClosedByMistakeRules.LapseAnswer(closed, [stated]).Should().Be(IpLapseAnswer.NotKnownYet);
            IpClosedByMistakeRules.LapseAnswer(other, [stated]).Should().Be(IpLapseAnswer.DoNotLapse);
        }

        var unreadable = Stated(closed, IpPeriodCloseRecords.UnreadableFactsCode, readable: false);
        foreach (var moved in new[]
                 {
                     closed with { DecidedOn = IpPeriodCloseSamples.ClosedAt.AddSeconds(1) }, closed with { CreatedOn = IpPeriodCloseSamples.RowCreatedAt.AddSeconds(1) },
                     closed with { Outcome = IpFactCodes.OutcomePaid },
                 })
        {
            IpClosedByMistakeRules.LapseAnswer(moved, [unreadable]).Should().Be(IpLapseAnswer.DoNotLapse, "the row is no longer what it was stated about");
        }
    }

    /// <summary>What the lapse job of task 064f must ask, for a period whose last payable date has passed.</summary>
    [Fact]
    public void PastItsLastPayableDate_AStatedPeriodIsNotKnownYet_AndNeverALapse()
    {
        var now = new DateTime(2026, 12, 9, 0, 1, 0, DateTimeKind.Utc);
        var closed = Closed(5, "2026-06-08") with { GraceEnd = new DateOnly(2026, 12, 8) };
        IpRenewalDecisionRules.LapseDatePassed(closed, now).Should().BeTrue();

        IpClosedByMistakeRules.LapseAnswer(closed, []).Should().Be(IpLapseAnswer.DoNotLapse);
        IpClosedByMistakeRules.LapseAnswer(closed, [Stated(closed)]).Should().Be(IpLapseAnswer.NotKnownYet);
        IpClosedByMistakeRules.LapseAnswer(closed, [Stated(closed, IpPeriodCloseRecords.ChangedCode)]).Should().Be(IpLapseAnswer.NotKnownYet);

        // Settled: the statement is gone, and the row answers.
        IpClosedByMistakeRules.LapseAnswer(closed with { Outcome = IpFactCodes.OutcomePaid }, []).Should().Be(IpLapseAnswer.DoNotLapse);
        var abandoned = closed with { Outcome = OutcomeAbandoned, Decision = IpRenewalDecisionRules.DecisionAbandon };
        IpClosedByMistakeRules.LapseAnswer(abandoned, []).Should().Be(IpLapseAnswer.Lapse);
        IpClosedByMistakeRules.LapseAnswer(abandoned, [Stated(closed)]).Should().Be(IpLapseAnswer.NotKnownYet, "a statement in force comes first");
    }

    [Theory]
    [InlineData(null, null, null, false)] // still open: nobody has given it up
    [InlineData(IpFactCodes.OutcomeOnHold, null, null, false)]
    [InlineData(IpFactCodes.OutcomePaid, IpRenewalDecisionRules.DecisionAbandon, null, false)]
    [InlineData(IpFactCodes.OutcomePaidOtherChannel, null, null, false)]
    [InlineData(IpFactCodes.OutcomeNotPayable, null, null, false)]
    [InlineData(IpFactCodes.OutcomeCancelled, null, null, false)]
    [InlineData(null, IpRenewalDecisionRules.DecisionAbandon, null, true)]
    [InlineData(OutcomeAbandoned, null, null, true)]
    [InlineData(OutcomeNotPaid, null, null, true)]
    [InlineData(OutcomeNotPaid, IpRenewalDecisionRules.DecisionPay, null, true)]
    [InlineData(null, null, PipelineLapsed, true)]
    public void WithoutAStatement_TheRowAnswers(long? outcome, long? decision, long? pipeline, bool lapses) =>
        IpClosedByMistakeRules.LapseAnswer(Row(5, outcome, "2026-03-31", pipeline, decision), []).Should().Be(lapses ? IpLapseAnswer.Lapse : IpLapseAnswer.DoNotLapse);

    /// <summary>An outcome that this code does not know says nothing of the lapse, whatever else the row holds.</summary>
    [Theory]
    [InlineData(100000007L)]
    [InlineData(100000999L)]
    [InlineData(0L)]
    public void AnOutcomeThatIsNotKnown_IsNotKnownYet(long outcome)
    {
        IpFactCodes.IsKnownOutcome(outcome).Should().BeFalse();
        foreach (var row in new[]
                 {
                     Row(5, outcome, "2026-03-31"), Row(5, outcome, "2026-03-31", PipelineLapsed),
                     Row(5, outcome, "2026-03-31", decision: IpRenewalDecisionRules.DecisionAbandon),
                 })
        {
            IpClosedByMistakeRules.LapseAnswer(row, []).Should().Be(IpLapseAnswer.NotKnownYet);
        }
    }

    /// <summary>Whether it is stated as a mistake is not asked there: the row's own abandonment or lapse is what the stage route goes by.</summary>
    [Theory]
    [InlineData(IpFactCodes.OutcomePaidOtherChannel)]
    [InlineData(IpFactCodes.OutcomeNotPayable)]
    public void AStatedMistakeAlone_IsNotALapse(long outcome)
    {
        var closed = Closed(5, "2026-03-31", outcome);
        IpClosedByMistakeRules.LapseAnswer(closed, [Stated(closed)]).Should().Be(IpLapseAnswer.NotKnownYet);

        IpReinstatementRules.ShowsALapse(History(closed), new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc)).Should().BeFalse();
    }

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

    /// <summary>The outcome itself says that the period's last payable day has passed: no date is asked.</summary>
    [Fact]
    public void ANotPaidRow_ShowsALapse()
    {
        var now = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);
        foreach (var due in new[] { "2026-03-31", "2030-01-01", null })
            IpReinstatementRules.ShowsALapse(History(Row(5, OutcomeNotPaid, due)), now).Should().BeTrue($"due {due}");
    }

    /// <summary>The two differ on purpose: the right did lapse, so the stage route asks for a reinstatement, although no period is left to reinstate.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(OutcomeAbandoned)]
    public void ALapsedRowWithALaterPaidPeriod_ShowsALapse_AndIsNotTheLapsedPeriod(long? outcome)
    {
        var history = History(Row(5, outcome, "2026-03-31", PipelineLapsed), Row(6, IpFactCodes.OutcomePaid));

        IpReinstatementRules.LapsedPeriod(history, ReinstatedOn, []).Period.Should().BeNull();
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
