using FluentAssertions;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 (PeriodStanding, agreed with rules-engine-r1; uac-r2 ruling): the pure classification of a renewal period
/// (<see cref="IpRenewalDecisionRules.PeriodStandingOf"/>). Every row of the table, the order between the rows, and the written state.
/// </summary>
public sealed class IpRenewalPeriodStandingRulesTests
{
    private static readonly Guid Right = IpRenewalSamples.Right;
    private static readonly Guid Me = IpRenewalSamples.Me;
    private static readonly Guid Person = IpRenewalSamples.Person;
    private static readonly Guid Renewal = IpRenewalRowId.RowIdOf(Right, null, 4);
    private const long Closed = IpStatusRules.ClosedLifecycle;
    private const long InForce = 659490002;
    private const string Dnr = IpRenewalDecisionKey.DoNotRenew;

    private static readonly IpRenewalRightStatus Live = new(true, InForce, null);

    private static IpRenewalDecisionRow Row(
        long? outcome = null, long? decision = null, long? actor = null, long? pipeline = null, Guid? createdBy = null) => new()
        {
            Id = Renewal,
            CreatedBy = createdBy ?? Me,
            RightId = Right,
            PeriodNumber = 4,
            Outcome = outcome,
            Decision = decision,
            DecisionActor = actor,
            Pipeline = pipeline,
        };

    private static IpRenewalDecisionRow StandingAbandon() => Row(
        IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorStanding,
        IpRenewalDecisionRules.PipelineAbandoned);

    private static IpRenewalPeriodStanding Of(
        IpRenewalDecisionRow? row, IpRenewalRightStatus? right = null, string? derived = null, bool intact = false) =>
        IpRenewalDecisionRules.PeriodStandingOf(row, Me, right ?? Live, derived, intact);

    public static TheoryData<string> SettledRows => new()
    {
        "paid", "paid by another channel", "not payable", "cancelled", "a person's Abandon", "a person's Abandon, outcome cleared",
        "pipeline Lapsed", "right Closed LAPSED", "right Closed lapsed (any case)", "not paid", "not paid, a standing Abandon", "not paid, right closed for another reason",
    };

    [Theory]
    [MemberData(nameof(SettledRows))]
    public void AFinishedPeriod_IsSettled_WhateverTheScopeAndInstructionDecide(string kind)
    {
        var (row, right) = kind switch
        {
            "paid" => (Row(outcome: IpFactCodes.OutcomePaid), Live),
            "paid by another channel" => (Row(outcome: IpFactCodes.OutcomePaidOtherChannel), Live),
            "not payable" => (Row(outcome: IpRenewalDecisionRules.OutcomeNotPayable), Live),
            "cancelled" => (Row(outcome: IpRenewalDecisionRules.OutcomeCancelled), Live),
            "a person's Abandon" => (Row(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorUser), Live),
            "a person's Abandon, outcome cleared" => (Row(decision: IpRenewalDecisionRules.DecisionAbandon, actor: IpRenewalDecisionRules.ActorUser), Live),
            "pipeline Lapsed" => (Row(pipeline: IpRenewalDecisionRules.PipelineLapsed), Live),
            "right Closed LAPSED" => (StandingAbandon(), new IpRenewalRightStatus(true, Closed, IpRenewalDecisionWriter.LapsedClosedReasonCode)),
            "not paid" => (Row(outcome: IpFactCodes.OutcomeNotPaid), Live),
            "not paid, a standing Abandon" => (StandingAbandon() with { Outcome = IpFactCodes.OutcomeNotPaid }, Live),
            "not paid, right closed for another reason" => (Row(outcome: IpFactCodes.OutcomeNotPaid), new IpRenewalRightStatus(true, Closed, "EXPIRED")),
            _ => (Row(), new IpRenewalRightStatus(true, Closed, "lapsed")),
        };

        // Scope Off, Monitor only, ASK and no instruction all derive nothing; DO_NOT_RENEW with an intact record changes nothing either.
        Of(row, right, derived: null).Should().Be(IpRenewalPeriodStanding.Settled);
        Of(row, right, derived: Dnr, intact: true).Should().Be(IpRenewalPeriodStanding.Settled);
    }

    [Fact]
    public void AStandingAbandon_WithItsInstructionAndItsRecord_IsStandingAbandoned_NeverSettled()
    {
        Of(StandingAbandon(), derived: Dnr, intact: true).Should().Be(IpRenewalPeriodStanding.StandingAbandoned);
        Of(StandingAbandon(), new IpRenewalRightStatus(true, Closed, "EXPIRED"), Dnr, intact: true)
            .Should().Be(IpRenewalPeriodStanding.StandingAbandoned, "Closed for another reason that was read is not a lapse");
        IpRenewalDecisionRules.IsSettled(StandingAbandon(), Live).Should().BeFalse("a standing Abandon is not Settled merely because it is abandoned");
    }

    public static TheoryData<string> OpenRows => new()
    {
        "no row", "a person-created row", "a row at no W3 id of its right", "another application's row", "a row on someone's behalf",
        "a row that names another period", "a row that names a design item", "an inactive right", "no right",
        "undecided", "a person's Pay", "a person's Hold", "a standing Pay", "an Abandon with no actor",
        "standing Abandon, instruction now nothing (ASK, Monitor only, Off)", "standing Abandon, instruction now PAY_AUTO",
        "standing Abandon, record not intact", "standing Abandon, outcome not Abandoned", "Abandoned outcome, no standing decision on the row",
        "standing Abandon, closed reason unreadable", "undecided, closed reason unreadable", "an unknown outcome",
    };

    [Theory]
    [MemberData(nameof(OpenRows))]
    public void EverythingElse_IsOpen(string kind)
    {
        var unreadable = new IpRenewalRightStatus(true, Closed, null);
        var actual = kind switch
        {
            "no row" => Of(null, derived: Dnr, intact: true),
            "a person-created row" => Of(Row(outcome: IpFactCodes.OutcomePaid, createdBy: Person), derived: Dnr, intact: true),
            "a row at no W3 id of its right" => Of(Row(outcome: IpFactCodes.OutcomePaid) with { Id = Guid.NewGuid() }),
            "another application's row" => Of(Row(outcome: IpFactCodes.OutcomePaid, createdBy: IpRenewalSamples.OtherApplication)),
            "a row on someone's behalf" => Of(Row(outcome: IpFactCodes.OutcomePaid) with { CreatedOnBehalfBy = Person }),
            "a row that names another period" => Of(Row(outcome: IpFactCodes.OutcomePaid) with { PeriodNumber = 5 }),
            "a row that names a design item" => Of(Row(outcome: IpFactCodes.OutcomePaid) with { DesignItemId = Guid.NewGuid() }),
            "an inactive right" => Of(Row(outcome: IpFactCodes.OutcomePaid), new IpRenewalRightStatus(false, InForce, null)),
            "no right" => IpRenewalDecisionRules.PeriodStandingOf(Row(outcome: IpFactCodes.OutcomePaid), Me, null, null, false),
            "undecided" => Of(Row(), derived: Dnr, intact: true),
            "a person's Pay" => Of(Row(decision: IpRenewalDecisionRules.DecisionPay, actor: IpRenewalDecisionRules.ActorUser), derived: Dnr, intact: true),
            "a person's Hold" => Of(
                Row(IpFactCodes.OutcomeOnHold, IpRenewalDecisionRules.DecisionHold, IpRenewalDecisionRules.ActorUser), derived: Dnr, intact: true),
            "a standing Pay" => Of(Row(decision: IpRenewalDecisionRules.DecisionPay, actor: IpRenewalDecisionRules.ActorStanding), derived: Dnr, intact: true),
            "an Abandon with no actor" => Of(Row(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon), derived: Dnr, intact: true),
            "standing Abandon, instruction now nothing (ASK, Monitor only, Off)" => Of(StandingAbandon(), derived: null, intact: true),
            "standing Abandon, instruction now PAY_AUTO" => Of(StandingAbandon(), derived: IpRenewalDecisionKey.PayAuto, intact: true),
            "standing Abandon, record not intact" => Of(StandingAbandon(), derived: Dnr, intact: false),
            "standing Abandon, outcome not Abandoned" => Of(StandingAbandon() with { Outcome = null }, derived: Dnr, intact: true),
            "Abandoned outcome, no standing decision on the row" => Of(Row(outcome: IpFactCodes.OutcomeAbandoned), derived: Dnr, intact: true),
            "standing Abandon, closed reason unreadable" => Of(StandingAbandon(), unreadable, Dnr, intact: true),
            "undecided, closed reason unreadable" => Of(Row(), unreadable, Dnr, intact: true),
            _ => Of(Row(outcome: 100000099), derived: Dnr, intact: true),
        };

        actual.Should().Be(IpRenewalPeriodStanding.Open);
    }

    public static TheoryData<string> OpenOnlyColumns()
    {
        var data = new TheoryData<string>();
        foreach (var column in IpRenewalDecisionRules.OpenOnlyColumns)
            data.Add(column);
        return data;
    }

    /// <summary>Periods the stored outcome, decision, actor, pipeline and lapse do not finish.</summary>
    private static IEnumerable<(IpRenewalDecisionRow Row, IpRenewalRightStatus Right)> UnfinishedPeriods() =>
    [
        (Row(), Live),
        (Row(decision: IpRenewalDecisionRules.DecisionPay, actor: IpRenewalDecisionRules.ActorUser), Live),
        (Row(IpFactCodes.OutcomeOnHold, IpRenewalDecisionRules.DecisionHold, IpRenewalDecisionRules.ActorUser), Live),
        (Row(decision: IpRenewalDecisionRules.DecisionPay, actor: IpRenewalDecisionRules.ActorStanding), Live),
        (Row(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon), Live),
        (StandingAbandon(), Live),
        (Row(), new IpRenewalRightStatus(true, Closed, null)),
        (Row(), new IpRenewalRightStatus(true, Closed, "EXPIRED")),
    ];

    /// <summary>The period with <paramref name="column"/> changed, one variant per value tried.</summary>
    private static IEnumerable<(IpRenewalDecisionRow Row, IpRenewalRightStatus Right)> Changed(
        string column, IpRenewalDecisionRow row, IpRenewalRightStatus right) => column switch
        {
            "sprk_iprenewal.createdby" => new Guid?[] { Me, Person, null }.Select(v => (row with { CreatedBy = v }, right)),
            "sprk_iprenewal.createdonbehalfby" => new Guid?[] { Me, Person, null }.Select(v => (row with { CreatedOnBehalfBy = v }, right)),
            "sprk_iprenewal.sprk_rightid" => new Guid?[] { Right, Guid.NewGuid(), null }.Select(v => (row with { RightId = v }, right)),
            "sprk_iprenewal.sprk_designitemid" => new Guid?[] { Guid.NewGuid(), null }.Select(v => (row with { DesignItemId = v }, right)),
            "sprk_iprenewal.sprk_periodnumber" => new int?[] { null, 0, 4, 99 }.Select(v => (row with { PeriodNumber = v }, right)),
            "sprk_iprenewal.sprk_periodscovered" => new int?[] { null, 0, 1, 99 }.Select(v => (row with { PeriodsCovered = v }, right)),
            "sprk_ipright.statecode" => new[] { true, false }.Select(v => (row, right with { Active = v })),
            _ => throw new InvalidOperationException($"No case for {column}: add one."),
        };

    [Theory]
    [MemberData(nameof(OpenOnlyColumns))]
    public void AColumnThatCanOnlyKeepItOpen_NeverMakesAnUnfinishedPeriodSettled(string column)
    {
        foreach (var (row, right) in UnfinishedPeriods())
            foreach (var (changedRow, changedRight) in Changed(column, row, right))
                foreach (var derived in new[] { null, Dnr, IpRenewalDecisionKey.PayAuto })
                    Of(changedRow, changedRight, derived, intact: true).Should().NotBe(IpRenewalPeriodStanding.Settled, $"{column} on {row}");
    }

    [Fact]
    public void TheGates_HoldAFinishedPeriodOpen_AndSettledStillRestsOnTheStoredValues()
    {
        var paid = Row(outcome: IpFactCodes.OutcomePaid);

        Of(paid with { CreatedBy = Person }).Should().Be(IpRenewalPeriodStanding.Open);
        Of(paid, Live with { Active = false }).Should().Be(IpRenewalPeriodStanding.Open);
        Of(paid).Should().Be(IpRenewalPeriodStanding.Settled);
        var lapsed = Row() with { Pipeline = IpRenewalDecisionRules.PipelineLapsed };
        Of(lapsed).Should().Be(IpRenewalPeriodStanding.Settled);
        Of(lapsed with { Outcome = 100000007 }).Should().Be(IpRenewalPeriodStanding.Open, "a row whose outcome is not a known value does not count");
        Of(Row()).Should().Be(IpRenewalPeriodStanding.Open, "the same row without the outcome: the gates alone settle nothing");
    }

    /// <summary>A missed answer to the office says nothing about the fee of a period: the code is compared as a whole, and only LAPSED is the lapse of a fee.</summary>
    [Fact]
    public void AnAnswerMissed_IsNotTheLapseOfAFee()
    {
        var answerMissed = new IpRenewalRightStatus(true, Closed, "LAPSED_ANSWER");

        (answerMissed.LapseRead, answerMissed.LapsedForDecisions).Should().Be((false, false));
        Of(Row(), answerMissed).Should().Be(IpRenewalPeriodStanding.Open, "the period itself is not finished by it");
        var feeMissed = new IpRenewalRightStatus(true, Closed, IpRenewalDecisionWriter.LapsedClosedReasonCode);
        (feeMissed.LapseRead, feeMissed.LapsedForDecisions).Should().Be((true, true), "the control");
    }

    [Fact]
    public void AnUnreadableClosedReason_StillClosesDecisions_ButIsNotAReadLapse()
    {
        var unreadable = new IpRenewalRightStatus(true, Closed, null);

        unreadable.LapsedForDecisions.Should().BeTrue("decisions fail closed, as before");
        unreadable.LapseRead.Should().BeFalse();
        IpRenewalDecisionRules.IsDecisionClosed(Row() with { RightLapsed = unreadable.LapsedForDecisions }).Should().BeTrue();
        new IpRenewalRightStatus(true, Closed, "LAPSED").LapsedForDecisions.Should().BeTrue();
        new IpRenewalRightStatus(true, Closed, "EXPIRED").LapsedForDecisions.Should().BeFalse();
        new IpRenewalRightStatus(true, InForce, null).LapsedForDecisions.Should().BeFalse();
    }

    // =====================================================================================
    // The moment of the decision: exactly with StandingAbandoned, on both answers
    // =====================================================================================

    private static readonly DateTime Moment = new(2026, 5, 3, 21, 14, 37, DateTimeKind.Utc);

    /// <summary>Every way to state a standing with a moment, on the two answers.</summary>
    private static IEnumerable<Func<(IpRenewalPeriodStanding? Standing, DateTime? DecidedOn)>> Statements(IpRenewalPeriodStanding standing, DateTime? decidedOn)
    {
        yield return () => Parts(new IpRenewalWriteResult(IpRenewalWriteOutcome.AlreadyWritten, Renewal, "ip_renewal.x", standing, decidedOn));
        yield return () => Parts(new IpRenewalWriteResult(IpRenewalWriteOutcome.AlreadyWritten, Renewal, "ip_renewal.x", IpRenewalPeriodStanding.Open)
            .WithStanding(standing, decidedOn));
        yield return () => Parts(new IpRenewalWriteResult(IpRenewalWriteOutcome.AlreadyWritten, Renewal, "ip_renewal.x", IpRenewalPeriodStanding.StandingAbandoned, Moment)
            .WithStanding(standing, decidedOn));
        yield return () => IpRenewalStandingAnswer.Of(standing, decidedOn) is var answer ? (answer.Standing, answer.DecidedOn) : default;

        static (IpRenewalPeriodStanding?, DateTime?) Parts(IpRenewalWriteResult result) => (result.PeriodStanding, result.DecidedOn);
    }

    [Fact]
    public void AStandingAbandonedPeriod_HasItsMoment_AndNoOtherHasOne()
    {
        foreach (var standing in Enum.GetValues<IpRenewalPeriodStanding>())
        {
            DateTime? decidedOn = standing == IpRenewalPeriodStanding.StandingAbandoned ? Moment : null;
            foreach (var statement in Statements(standing, decidedOn))
                statement().Should().Be((standing, decidedOn));
        }
    }

    [Fact]
    public void AnyOtherPairOfStandingAndMoment_IsRefused()
    {
        var refused = Enum.GetValues<IpRenewalPeriodStanding>().Where(s => s != IpRenewalPeriodStanding.StandingAbandoned).Select(s => (s, (DateTime?)Moment))
            .Append((IpRenewalPeriodStanding.StandingAbandoned, null))
            .Append((IpRenewalPeriodStanding.StandingAbandoned, Moment.AddMilliseconds(1)))
            .Append((IpRenewalPeriodStanding.StandingAbandoned, DateTime.SpecifyKind(Moment, DateTimeKind.Unspecified)))
            .Append((IpRenewalPeriodStanding.StandingAbandoned, DateTime.SpecifyKind(Moment, DateTimeKind.Local)));

        foreach (var (standing, decidedOn) in refused)
        {
            foreach (var statement in Statements(standing, decidedOn))
                statement.Should().Throw<ArgumentException>("{0} with {1:o}", standing, decidedOn).Which.Message.Should().NotContain("14:37", "a moment is not told");
        }
    }

    /// <summary>Neither can be set by itself on a result that is there already.</summary>
    [Theory]
    [InlineData(nameof(IpRenewalWriteResult.PeriodStanding))]
    [InlineData(nameof(IpRenewalWriteResult.DecidedOn))]
    public void TheStandingAndItsMoment_HaveNoSetter(string property) =>
        typeof(IpRenewalWriteResult).GetProperty(property)!.SetMethod.Should().BeNull();

    [Fact]
    public void AStandingGivenToAResult_LeavesTheRestAsItWas_AndACodeHasNoMoment()
    {
        var result = new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Renewal, "ip_renewal.x", IpRenewalPeriodStanding.Open) { LeavesEndedAbandon = true };

        result.WithStanding(IpRenewalPeriodStanding.Settled, null).Should().Be(
            new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Renewal, "ip_renewal.x", IpRenewalPeriodStanding.Settled) { LeavesEndedAbandon = true });
        IpRenewalStandingAnswer.Refused("ip_renewal.x").DecidedOn.Should().BeNull();
        IpRenewalStandingAnswer.Unavailable("ip_renewal.x").DecidedOn.Should().BeNull();
    }

    [Fact]
    public void TheWrittenState_TakesTheVerdictsColumns_AndKeepsTheRest()
    {
        var read = Row(decision: IpRenewalDecisionRules.DecisionPay, actor: IpRenewalDecisionRules.ActorStanding,
            pipeline: IpRenewalDecisionRules.PipelineInstructedToPay) with
        { DecidedOn = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc) };
        var verdict = IpRenewalDecisionRules.DecideStanding(read, Dnr, new DateTimeOffset(2026, 5, 2, 0, 0, 0, TimeSpan.Zero));

        var written = IpRenewalDecisionRules.AfterWrite(read, verdict.Columns);

        written.Should().Be(read with
        {
            Decision = IpRenewalDecisionRules.DecisionAbandon,
            DecisionActor = IpRenewalDecisionRules.ActorStanding,
            Outcome = IpFactCodes.OutcomeAbandoned,
            Pipeline = IpRenewalDecisionRules.PipelineAbandoned,
            DecidedOn = new DateTime(2026, 5, 2, 0, 0, 0, DateTimeKind.Utc),
        });
    }
}
