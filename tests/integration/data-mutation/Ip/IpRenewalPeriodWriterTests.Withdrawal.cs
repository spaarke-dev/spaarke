using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064c-4 (fact contract 1.13.0): W3 and W5 together, when the standing hand-off takes an earlier standing decision back. The row that W3
/// left as it was, because it was Abandoned, owes the values sent: the period is asked for once more, and once only. KEEP path: tests/integration/data-mutation
/// (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private static readonly Guid WithdrawalParent = Guid.Parse("06400000-0000-4000-8000-0000000000b3");

    // Dates ahead of the clock: W5 runs on the system's here.
    private static readonly LocalDate Due = new(2099, 6, 1);
    private static readonly LocalDate MovedDue = new(2099, 7, 1);
    private static readonly LocalDate Grace = new(2099, 12, 1);

    private void InstructParent(long instruction, int? fromPeriod = null)
    {
        _families[Family] = new Entity("sprk_ipfamily", Family);
        _rights[Right][IpRenewalDecisionWriter.ParentColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, WithdrawalParent);
        _rights[WithdrawalParent] = new Entity(IpRenewalPeriodWriter.RightTable, WithdrawalParent)
        {
            ["statecode"] = new OptionSetValue(0),
            [IpRenewalDecisionWriter.InstructionColumn] = new OptionSetValue((int)instruction),
            [IpRenewalDecisionWriter.FromPeriodColumn] = fromPeriod,
        };
    }

    private async Task DecidedThenEnded(long instruction)
    {
        InstructParent(instruction);
        (await Send(IpRenewalSamples.Period(4, due: Due, grace: Grace))).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        InstructParent(instruction, 3);
    }

    private int Withdrawals => _records.Values.Count(r => r.GetAttributeValue<string>("sprk_actioncode") == "ip-renewal-standing-withdrawn");

    private DateTime StoredDue => _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_duedate");

    [Fact]
    public async Task AnAbandonedPeriodSentWithAnotherDueDate_IsOpenedAndAskedForOnce_ThenUpdated()
    {
        await DecidedThenEnded(DoNotRenewInstruction);

        var first = await Send(IpRenewalSamples.Period(4, due: MovedDue, grace: Grace));

        first.Should().Be(new IpRenewalWriteResult(
            IpRenewalWriteOutcome.Unavailable, IdOf(4), IpRenewalPeriodRules.StandingPendingCode, IpRenewalPeriodStanding.Open));
        OptionOf(_renewals[IdOf(4)], "sprk_outcome").Should().BeNull();
        OptionOf(_renewals[IdOf(4)], "sprk_decision").Should().BeNull();
        StoredDue.Should().Be(new DateTime(2099, 6, 1));
        Withdrawals.Should().Be(1);

        var second = await Send(IpRenewalSamples.Period(4, due: MovedDue, grace: Grace));

        (second.Outcome, second.PeriodStanding).Should().Be((IpRenewalWriteOutcome.Updated, IpRenewalPeriodStanding.Open));
        StoredDue.Should().Be(new DateTime(2099, 7, 1));
        Withdrawals.Should().Be(1);

        var third = await Send(IpRenewalSamples.Period(4, due: MovedDue, grace: Grace));
        (third.Outcome, third.PeriodStanding).Should().Be((IpRenewalWriteOutcome.AlreadyWritten, IpRenewalPeriodStanding.Open));
    }

    [Fact]
    public async Task AnAbandonedPeriodSentWithAnotherOfficeZoneOnly_IsAskedForOnceToo()
    {
        InstructParent(DoNotRenewInstruction);
        await Send(IpRenewalSamples.Period(4, due: Due, zone: "Europe/Berlin", grace: Grace));
        InstructParent(DoNotRenewInstruction, 3);

        (await Send(IpRenewalSamples.Period(4, due: Due, zone: "Europe/Paris", grace: Grace))).Code.Should().Be(IpRenewalPeriodRules.StandingPendingCode);

        (await Send(IpRenewalSamples.Period(4, due: Due, zone: "Europe/Paris", grace: Grace))).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        _renewals[IdOf(4)].GetAttributeValue<string>("sprk_officetimezone").Should().Be("Europe/Paris");
    }

    [Theory]
    [InlineData(DoNotRenewInstruction, false, "AlreadyWritten")] // the row holds what is sent
    [InlineData(PayAutoInstruction, false, "AlreadyWritten")]
    [InlineData(PayAutoInstruction, true, "Updated")] // W3 updates a paid-by-instruction row before the hand-off
    public async Task WhereNothingIsOwed_ThePeriodIsOpenInTheSameDelivery(long instruction, bool moved, string outcome)
    {
        await DecidedThenEnded(instruction);

        var result = await Send(IpRenewalSamples.Period(4, due: moved ? MovedDue : Due, grace: Grace));

        (result.Outcome.ToString(), result.PeriodStanding).Should().Be((outcome, IpRenewalPeriodStanding.Open));
        OptionOf(_renewals[IdOf(4)], "sprk_decision").Should().BeNull();
        StoredDue.Should().Be(moved ? new DateTime(2099, 7, 1) : new DateTime(2099, 6, 1));
        Withdrawals.Should().Be(1);
    }

    [Theory]
    [InlineData("a person's abandon", IpRenewalPeriodRules.PeriodRecordedCode)]
    [InlineData("the reading did not end", IpRenewalPeriodRules.PeriodRecordedCode)]
    [InlineData("no date", IpRenewalDecisionRules.LapseDateMissingCode)]
    [InlineData("the hand-off faults", IpRenewalPeriodRules.StandingPendingCode)]
    public async Task WhereNothingIsTakenBack_AnAbandonedPeriodWithOtherValues_IsRefusedAsBefore_OrSaysWhy(string kind, string code)
    {
        await DecidedThenEnded(DoNotRenewInstruction);
        var row = _renewals[IdOf(4)];
        switch (kind)
        {
            case "a person's abandon": row["sprk_decisionactor"] = new OptionSetValue((int)IpRenewalDecisionRules.ActorUser); break;
            case "the reading did not end": InstructParent(DoNotRenewInstruction); break;
            case "no date":
                row.Attributes.Remove("sprk_duedate");
                row.Attributes.Remove("sprk_graceperiodend");
                break;
            case "the hand-off faults": _standing.FaultBeforeCreate = true; break;
        }

        (await Send(IpRenewalSamples.Period(4, due: MovedDue, grace: Grace))).Code.Should().Be(code);

        OptionOf(row, "sprk_outcome").Should().Be(IpFactCodes.OutcomeAbandoned);
        Withdrawals.Should().Be(0);
    }

    /// <summary>Runs <paramref name="change"/> between W3's judgement and W5's: right before W5's own read of the reinstatement, the second of a delivery.</summary>
    private void BetweenTheTwoLeases(Action change)
    {
        var reads = 0;
        _beforeRead = q =>
        {
            if (IsReinstatementSearch(q) && ++reads == 2)
                change();
        };
    }

    [Theory]
    [InlineData("the reinstatement is no longer trusted", IpRenewalPeriodRules.ReinstatementNotTrustedCode)]
    [InlineData("the row lost its dates", IpRenewalDecisionRules.LapseDateMissingCode)]
    [InlineData("a record that is no withdrawal", IpRenewalDecisionRules.DecisionRecordInvalidCode)]
    public async Task ARefusalThatLeavesTheRowAbandoned_IsTheAnswer_AlsoWhenTheRowHoldsWhatIsSent(string kind, string code)
    {
        await DecidedThenEnded(DoNotRenewInstruction);
        var row = _renewals[IdOf(4)];
        var reads = 0;
        switch (kind)
        {
            case "the reinstatement is no longer trusted": BetweenTheTwoLeases(StoreUntrustedReinstatement); break;
            case "the row lost its dates":
                // W3 judges the row on its first reads; the hand-off starts with W5's own read of the right's levels.
                _beforeRead = q =>
                {
                    if (IsReinstatementSearch(q))
                        reads++;
                    else if (reads == 1 && q?.EntityName == IpRenewalPeriodWriter.Table && q.Criteria.Conditions.Any(c => c.Values.Contains(IdOf(4))))
                    {
                        row.Attributes.Remove("sprk_duedate");
                        row.Attributes.Remove("sprk_graceperiodend");
                    }
                };
                break;
            case "a record that is no withdrawal":
                var id = IpRenewalDecisionKey.WithdrawalRecordIdOf(
                    IdOf(4), IpRenewalDecisionRules.DecisionAbandon, row.GetAttributeValue<DateTime>("sprk_decidedon"));
                _records[id] = new Entity("sprk_decisionrecord", id);
                break;
        }

        var result = await Send(IpRenewalSamples.Period(4, due: Due, grace: Grace));

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, IdOf(4), code, IpRenewalPeriodStanding.Open));
        OptionOf(row, "sprk_outcome").Should().Be(IpFactCodes.OutcomeAbandoned);
        Withdrawals.Should().Be(0);
    }
}
