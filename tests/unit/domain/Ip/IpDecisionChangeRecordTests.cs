using FluentAssertions;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpPeriodCloseSamples;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1: the record of a person's change of the decision on a renewal period: its key, its facts, and whether a row holds it. Its round trip and
/// its code are tested with the other records of a period (<see cref="IpPeriodCloseKeyTests"/>).
/// </summary>
public sealed class IpDecisionChangeRecordTests
{
    private const string Pay = IpRenewalDecisionKey.Pay, Hold = IpRenewalDecisionKey.Hold, Abandon = IpRenewalDecisionKey.Abandon;

    [Fact]
    public void TheKeyText_NamesTheRowItsVersionTheTransitionTheDecisionThePersonAndTheReason()
    {
        var renewal = RenewalOf(Right).ToString("D");

        IpRenewalDecisionKey.DecisionChangeKeyOf(Change(Pay, Abandon, prior: ClosedAt)).Should().Be(
            $"ip-renewal-decision-dr-sprk_iprenewal-{renewal}-20260301T083015Z-7001-ABANDON-20261220T090000Z-PAY-{Person:D}-{IpPeriodCloseRecords.HashOf(Reason)}");
        IpRenewalDecisionKey.DecisionChangeKeyOf(Change(reason: null)).Should().Be(
            $"ip-renewal-decision-dr-sprk_iprenewal-{renewal}-20260301T083015Z-7001-NONE-0-HOLD-{Person:D}-0");
    }

    [Fact]
    public void WhatTheKeyHolds_ChangesTheId_AndTheDecidedOnToWrite_DoesNot()
    {
        var change = Change(Hold, Pay, prior: ClosedAt);
        IpDecisionChangeFacts[] others =
        [
            change with { RowVersion = "7002" }, change with { RowCreatedOn = RowCreatedAt.AddSeconds(1) }, change with { PriorDecidedOn = ClosedAt.AddSeconds(1) },
            Change(Abandon, Pay, prior: ClosedAt), Change(Hold, prior: ClosedAt), Change(Hold, Pay, person: OtherPerson, prior: ClosedAt),
            Change(Hold, Pay, reason: "Another reason.", prior: ClosedAt), Change(Hold, Pay, reason: null, prior: ClosedAt), Change(Hold, Pay, prior: ClosedAt, period: 5),
        ];

        others.Select(c => c.RecordId).Append(change.RecordId).Should().OnlyHaveUniqueItems();
        (change with { DecidedOnToWrite = ClosedAt.AddSeconds(5) }).RecordId.Should().Be(change.RecordId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("W/\"7001\"")]
    [InlineData("7001-1")]
    public void ARowVersionThatIsNotInDigits_HasNoKey_AndIsNotComplete(string? version)
    {
        var facts = Change() with { RowVersion = version! };

        facts.IsComplete().Should().BeFalse();
        new Action(() => IpRenewalDecisionKey.DecisionChangeKeyOf(facts)).Should().Throw<ArgumentException>();
    }

    public static TheoryData<string, bool> Complete => new()
    {
        { "from undecided", true }, { "from undecided, on hold", true }, { "by an instruction before", true }, { "a reason for a Hold", true },
        { "a person before who is not named", true }, { "nobody before is named", true }, { "a person before by an unknown actor", true },
        { "from undecided with a person", false }, { "an instruction before with a person", false }, { "an instruction before, a person not stated", false },
        { "a person's decision before without a person", false }, { "a person before that is no id", false },
        { "from undecided with an actor", false }, { "a decision before without an actor", false }, { "another actor", false },
        { "a decision before that no user makes", false }, { "a closed outcome", false }, { "no user decision", false }, { "nobody", false }, { "an empty person before", false },
        { "a last payable date before the due date", false }, { "no later decided-on", false }, { "a reason that is no hash", false },
        { "an Abandon without a reason", false }, { "from Abandon without a reason", false }, { "from an abandoned outcome without a reason", false },
        { "another period than the renewal's", false },
    };

    [Theory]
    [MemberData(nameof(Complete))]
    public void TheFacts_AreCompleteOnlyWhenTheyFit(string what, bool complete)
    {
        var fromUndecided = Change(reason: null, toWrite: ClosedAt);
        var fromPay = Change(Hold, Pay, reason: null, prior: ClosedAt, toWrite: ClosedAt.AddSeconds(1));
        var facts = what switch
        {
            "from undecided" => fromUndecided,
            "from undecided, on hold" => fromUndecided with { PriorOutcome = "ON_HOLD" },
            "by an instruction before" => fromPay with { PriorActor = IpRenewalDecisionKey.ActorInstruction, PriorDecidedBy = null },
            "a reason for a Hold" => Change(Hold, Pay, prior: ClosedAt),
            "a person before who is not named" => fromPay with { PriorDecidedBy = IpRenewalDecisionKey.NotStated },
            "nobody before is named" => fromPay with { PriorActor = IpRenewalDecisionKey.NotStated, PriorDecidedBy = IpRenewalDecisionKey.NotStated },
            "a person before by an unknown actor" => fromPay with { PriorActor = IpRenewalDecisionKey.NotStated },
            "from undecided with a person" => fromUndecided with { PriorDecidedBy = OtherPerson.ToString("D") },
            "an instruction before with a person" => fromPay with { PriorActor = IpRenewalDecisionKey.ActorInstruction },
            "an instruction before, a person not stated" =>
                fromPay with { PriorActor = IpRenewalDecisionKey.ActorInstruction, PriorDecidedBy = IpRenewalDecisionKey.NotStated },
            "a person's decision before without a person" => fromPay with { PriorDecidedBy = null },
            "a person before that is no id" => fromPay with { PriorDecidedBy = "NOBODY" },
            "from undecided with an actor" => fromUndecided with { PriorActor = IpRenewalDecisionKey.ActorPerson },
            "a decision before without an actor" => fromPay with { PriorActor = null },
            "another actor" => fromPay with { PriorActor = "RIGHT" },
            "a decision before that no user makes" => fromPay with { PriorDecision = "OPT7" },
            "a closed outcome" => fromPay with { PriorOutcome = IpRenewalDecisionKey.OutcomePaid },
            "no user decision" => fromPay with { ChangedDecision = IpRenewalDecisionKey.PayAuto },
            "nobody" => fromPay with { ChangedBy = Guid.Empty },
            "an empty person before" => fromPay with { PriorDecidedBy = Guid.Empty.ToString("D") },
            "a last payable date before the due date" => fromPay with { LastPayableDate = new(2026, 5, 31) },
            "no later decided-on" => fromPay with { DecidedOnToWrite = ClosedAt },
            "a reason that is no hash" => fromPay with { ReasonHash = Reason },
            "an Abandon without a reason" => fromPay with { ChangedDecision = Abandon },
            "from Abandon without a reason" => fromPay with { PriorDecision = Abandon },
            "from an abandoned outcome without a reason" => fromPay with { PriorOutcome = IpRenewalDecisionKey.OutcomeAbandoned },
            _ => fromPay with { PeriodNumber = 5 },
        };

        facts.IsComplete().Should().Be(complete);
        (IpPeriodRecordFacts.Parse(IpPeriodRecordKind.DecisionChange, SnapshotOf(facts with { DecidedOnToWrite = facts.DecidedOnToWrite ?? ClosedAt.AddSeconds(1) })) is not null)
            .Should().Be(complete);
    }

    [Fact]
    public void AChangeAndAClose_FollowEachOther_OnTheSameRenewalOnly()
    {
        IpPeriodRecordFacts change = Change(), close = Close();
        foreach (var (later, earlier) in new[] { (change, change), (change, close), (close, change), (close, close) })
        {
            later.ComesAfter(earlier).Should().BeTrue($"{later.Kind} after {earlier.Kind}");
            later.ComesAfter(earlier.Kind == IpPeriodRecordKind.Close ? Close(period: 5) : Change(period: 5)).Should().BeFalse("another renewal");
        }

        change.ComesAfter(Mistake()).Should().BeFalse();
        change.ComesAfter(TrueOutcome()).Should().BeFalse();
        TrueOutcome().ComesAfter(change).Should().BeFalse();
    }

    [Theory]
    [InlineData("as the change left it", true)]
    [InlineData("paid since", true)]
    [InlineData("another decision", false)]
    [InlineData("decided by an instruction", false)]
    [InlineData("no actor", false)]
    [InlineData("another person", false)]
    [InlineData("another decided-on", false)]
    public void ARowHoldsTheChange_ByItsDecisionItsActorItsPersonAndItsDecidedOn(string how, bool holds)
    {
        var facts = Change(Pay, toWrite: ClosedAt);
        IpRenewalDecisionRow Row(
            long decision = IpRenewalDecisionRules.DecisionPay, long? actor = IpRenewalDecisionRules.ActorUser, Guid? by = null, DateTime? on = null, long? outcome = null) => new()
            {
                Id = facts.RenewalId,
                Decision = decision,
                DecisionActor = actor,
                DecidedBy = by ?? Person,
                DecidedOn = on ?? ClosedAt.AddMilliseconds(300),
                Outcome = outcome,
            };
        var row = how switch
        {
            "as the change left it" => Row(),
            "paid since" => Row(outcome: IpFactCodes.OutcomePaid),
            "another decision" => Row(decision: IpRenewalDecisionRules.DecisionHold),
            "decided by an instruction" => Row(actor: IpRenewalDecisionRules.ActorStanding),
            "no actor" => Row(actor: null),
            "another person" => Row(by: OtherPerson),
            _ => Row(on: ClosedAt.AddSeconds(1)),
        };

        IpRenewalDecisionRules.HoldsRecord(row, facts, Person).Should().Be(holds);
    }

    [Fact]
    public void TheEntriesForACloseAndACorrection_TakeNoRecordOfAChange()
    {
        var change = Change();
        foreach (var input in new[]
                 {
                     IpRenewalDecisionInput.ForPersonClose(change.RenewalId, IpRenewalDecisionKey.OutcomePaidOtherChannel, change.RecordId, "7001"),
                     IpRenewalDecisionInput.ForClosure(change.RenewalId, Hold, change.RecordId, Reason, new DateTimeOffset(ClosedAt, TimeSpan.Zero)),
                 })
            IpRenewalDecisionRules.IsThisCallsRecord(input, change).Should().BeFalse(input.Entry.ToString());
    }
}
