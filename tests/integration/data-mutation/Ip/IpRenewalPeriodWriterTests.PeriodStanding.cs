using FluentAssertions;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 (PeriodStanding): W3 passes W5's value through on Written, Updated and AlreadyWritten, and answers
/// <c>ip_renewal.standing_pending</c> when W5 could not judge. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private Task<IpRenewalWriteResult> Send(IpRenewalPeriod? period = null) =>
        Writer().WriteFreshAsync(period ?? IpRenewalSamples.Period(4), CancellationToken.None);

    [Fact]
    public async Task ADoNotRenewPeriod_IsStandingAbandoned_WhenWritten_AndWhenReSent()
    {
        InstructRight(DoNotRenewInstruction);

        var first = await Send();
        var again = await Send();

        (first.Outcome, first.PeriodStanding).Should().Be((IpRenewalWriteOutcome.Written, IpRenewalPeriodStanding.StandingAbandoned));
        (again.Outcome, again.PeriodStanding).Should().Be((IpRenewalWriteOutcome.AlreadyWritten, IpRenewalPeriodStanding.StandingAbandoned));
    }

    [Fact]
    public async Task AnUpdatedPeriod_CarriesTheValueToo()
    {
        (await Send()).PeriodStanding.Should().Be(IpRenewalPeriodStanding.Open);
        InstructRight(DoNotRenewInstruction);

        var updated = await Send(IpRenewalSamples.Period(4, through: 5));

        (updated.Outcome, updated.PeriodStanding).Should().Be((IpRenewalWriteOutcome.Updated, IpRenewalPeriodStanding.StandingAbandoned));
    }

    [Fact]
    public async Task TheMomentOfTheStandingDecision_IsPassedThrough_WhenWritten_AndWhenReSent()
    {
        InstructRight(DoNotRenewInstruction);

        var written = await Send();
        var again = await Send();

        var decided = IpRenewalDecisionWriterTests.DecidedOnOfTheRecordIn(_records);
        (written.Outcome, written.DecidedOn).Should().Be((IpRenewalWriteOutcome.Written, decided));
        (again.Outcome, again.DecidedOn).Should().Be((IpRenewalWriteOutcome.AlreadyWritten, decided));
        _log.Messages.Concat(_decisionLog.Messages).Should().NotContain(m => m.Contains(decided.ToString("HH:mm:ss")) || m.Contains(decided.ToString("s")));
    }

    [Fact]
    public async Task TheMomentOfTheStandingDecision_IsPassedThrough_WhenThePeriodWasUpdated_AndIsAbsentWhileItIsOpen()
    {
        (await Send()).DecidedOn.Should().BeNull();
        InstructRight(DoNotRenewInstruction);

        var updated = await Send(IpRenewalSamples.Period(4, through: 5));

        (updated.Outcome, updated.DecidedOn).Should().Be((IpRenewalWriteOutcome.Updated, IpRenewalDecisionWriterTests.DecidedOnOfTheRecordIn(_records)));
    }

    [Fact]
    public async Task APeriodPaidByAnotherChannel_IsSettled()
    {
        InstructRight(PayAutoInstruction);

        var first = await Send(IpRenewalSamples.Period(1, paidOtherChannel: true));
        var again = await Send(IpRenewalSamples.Period(1, paidOtherChannel: true));

        (first.Outcome, first.PeriodStanding).Should().Be((IpRenewalWriteOutcome.Written, IpRenewalPeriodStanding.Settled));
        (again.Outcome, again.PeriodStanding).Should().Be((IpRenewalWriteOutcome.AlreadyWritten, IpRenewalPeriodStanding.Settled));
    }

    [Fact]
    public async Task AReSendWhoseRecordQueryFaults_IsStandingPending_AndOneWithNoRecordIsOpen()
    {
        InstructRight(DoNotRenewInstruction);
        await Send();

        _recordSearchFault = new TimeoutException();
        var faulted = await Send();

        faulted.Should().Be(new IpRenewalWriteResult(
            IpRenewalWriteOutcome.Unavailable, IdOf(4), IpRenewalPeriodRules.StandingPendingCode, IpRenewalPeriodStanding.Open));

        _recordSearchFault = null;
        _records.Clear();
        var unrecorded = await Send();

        (unrecorded.Outcome, unrecorded.PeriodStanding).Should().Be((IpRenewalWriteOutcome.AlreadyWritten, IpRenewalPeriodStanding.Open));
    }
}
