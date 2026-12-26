using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064a (uac-r2 ruling on the 064a stop point, condition 2): W3's post-commit standing hand-off, end to end over the
/// scripted Dataverse: W3 commits its period, then hands the renewal id to W5's standing path; when that path is Unavailable, W3 answers
/// Unavailable <c>ip_renewal.standing_pending</c>, the engine re-sends the period, and the re-send's hand-off finishes the row from the record
/// already at the keyed id. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private const long PayAutoInstruction = 659490000;
    private const long DoNotRenewInstruction = 659490002;

    private void InstructRight(long instruction) =>
        _rights[Right][IpRenewalDecisionWriter.InstructionColumn] = new OptionSetValue((int)instruction);

    private static long? OptionOf(Entity e, string column) => e.GetAttributeValue<OptionSetValue>(column)?.Value;

    private static bool IsW5Update(OrganizationRequest r) =>
        r is UpdateRequest { Target: { LogicalName: IpRenewalPeriodWriter.Table } t } && t.Contains(IpRenewalDecisionRules.DecisionColumn);

    [Fact]
    public async Task AfterItsCommit_W3HandsThePeriodToTheStandingPath_WhichRecordsThenDecides()
    {
        InstructRight(PayAutoInstruction);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Written, IdOf(4), IpRenewalPeriodRules.WrittenCode, IpRenewalPeriodStanding.Open), "W3's result stands");
        _transactions.Should().HaveCount(2);
        _transactions[0].Should().Contain(r => r is CreateRequest, "W3 commits its row first");
        _transactions[1].Should().ContainSingle().Which.Should().Match<OrganizationRequest>(r => IsW5Update(r), "then W5 decides it");
        _records.Should().ContainKey(IpRenewalDecisionKey.StandingRecordIdOf(IdOf(4), null, null, IpRenewalDecisionKey.PayAuto));
        OptionOf(_renewals[IdOf(4)], IpRenewalDecisionRules.DecisionActorColumn).Should().Be(IpRenewalDecisionRules.ActorStanding);
    }

    [Fact]
    public async Task ACrashAfterTheRecord_IsStandingPending_AndTheEnginesReSendFinishesIt_WithNoSecondRecord_ThenARepeatWritesNothing()
    {
        InstructRight(DoNotRenewInstruction);
        _beforeApply = requests =>
        {
            if (requests.Any(IsW5Update))
                throw new TimeoutException("the process went away after the record");
        };

        var first = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        first.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, IdOf(4), IpRenewalPeriodRules.StandingPendingCode, IpRenewalPeriodStanding.Open),
            "the engine must re-send: the period is written, its standing decision is not");
        _renewals.Should().ContainKey(IdOf(4));
        _renewals[IdOf(4)].Contains(IpRenewalDecisionRules.DecisionColumn).Should().BeFalse();
        var recordId = IpRenewalDecisionKey.StandingRecordIdOf(IdOf(4), null, null, IpRenewalDecisionKey.DoNotRenew);
        _records.Should().ContainKey(recordId);
        _decisionLog.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalDecisionRules.StandingRecordUnappliedCode));

        _beforeApply = null;
        var resent = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        resent.Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten, "W3's own row needs nothing; its hand-off finished the decision");
        OptionOf(_renewals[IdOf(4)], IpRenewalDecisionRules.DecisionColumn).Should().Be(IpRenewalDecisionRules.DecisionAbandon);
        OptionOf(_renewals[IdOf(4)], IpRenewalDecisionRules.OutcomeColumn).Should().Be(IpFactCodes.OutcomeAbandoned);
        _standing.Creates.Should().Be(1, "the resume found the record at the keyed id");

        var transactions = _transactions.Count;
        var again = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        again.Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        _transactions.Should().HaveCount(transactions, "a repeated trigger is idempotent");
        _standing.Requests.Should().HaveCount(2, "the repeat judged the row first and asked for no record");
        _standing.Creates.Should().Be(1);
    }

    [Fact]
    public async Task ARightWithNoStandingInstruction_KeepsW3sResult_AndGetsNoRecord()
    {
        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _transactions.Should().ContainSingle();
        _records.Should().BeEmpty();
    }

    [Fact]
    public async Task APeriodPaidByAnotherChannel_UnderPayAutomatically_NeedsNothing_NoRecord_NoWarning()
    {
        InstructRight(PayAutoInstruction);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(1, paidOtherChannel: true), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _records.Should().BeEmpty();
        _decisionLog.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task AW3Refusal_HandsNothingOff()
    {
        InstructRight(PayAutoInstruction);
        _rights[Right][IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(1);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Refused);
        _standing.Requests.Should().BeEmpty();
    }
}
