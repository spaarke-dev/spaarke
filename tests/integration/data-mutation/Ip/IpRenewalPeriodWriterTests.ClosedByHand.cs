using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S3): the engine creates the next period (W3) while a person records a closed period's true
/// outcome as Abandoned (W5), over one Dataverse and one lease. Whichever is first, the right never has an Abandoned period with a later one.
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    /// <summary>Period 4, written by W3 as paid by another channel and stated as closed by mistake, with a recorded answer Abandoned.</summary>
    private async Task<IpRenewalDecisionInput> AbandonedAnswerForPeriod4()
    {
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, paidOtherChannel: true), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        var statement = new IpMistakeStatementFacts(IdOf(4), Right, null, 4, IpPeriodCloseSamples.RowCreatedAt, IpRenewalDecisionKey.OutcomePaidOtherChannel, MistakenDecidedOn: null);
        var answer = IpPeriodCloseSamples.TrueOutcome(statement, outcome: IpRenewalDecisionKey.OutcomeAbandoned, toWrite: IpPeriodCloseSamples.ClosedAt);
        foreach (var record in new[] { IpPeriodCloseSamples.Record(statement), IpPeriodCloseSamples.Record(answer) })
            _records[record.Id] = record;
        return IpRenewalDecisionInput.ForCorrection(
            IdOf(4), answer.TrueOutcome, statement.RecordId, answer.RecordId, IpPeriodCloseSamples.Reason, _renewals[IdOf(4)].RowVersion);
    }

    private Task<IpRenewalWriteResult> CreatePeriod5() => Writer().WriteFreshAsync(IpRenewalSamples.Period(5), CancellationToken.None);

    [Fact]
    public async Task TheNextPeriodCreatedJustBefore_RefusesAbandoned()
    {
        var input = await AbandonedAnswerForPeriod4();
        // W5 has read the row once and waits for the lease; W3 finishes with it.
        _lease.OnAcquire = _ =>
        {
            _lease.OnAcquire = null;
            CreatePeriod5().IsCompletedSuccessfully.Should().BeTrue();
        };

        var result = await Decisions().RecordCorrectedOutcomeAsync(input, MayWrite, CancellationToken.None);

        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Refused, IpRenewalDecisionRules.LaterPeriodExistsCode));
        _renewals.Should().ContainKey(IdOf(5));
        _renewals[IdOf(4)].GetAttributeValue<OptionSetValue>("sprk_outcome").Value.Should().Be((int)IpFactCodes.OutcomePaidOtherChannel);
    }

    [Fact]
    public async Task TheNextPeriodAskedForWhileAbandonedIsWritten_WaitsForTheLease_AndIsThenRefused()
    {
        var input = await AbandonedAnswerForPeriod4();
        Task<IpRenewalWriteResult>? during = null;
        _beforeApply = _ =>
        {
            _beforeApply = null;
            during = CreatePeriod5();
        };

        (await Decisions().RecordCorrectedOutcomeAsync(input, MayWrite, CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        (await during!).Code.Should().Be(IpRenewalPeriodRules.BusyCode);
        (await CreatePeriod5()).Code.Should().Be(IpRenewalPeriodRules.AfterAbandonCode);
        _renewals.Should().NotContainKey(IdOf(5));
        _renewals[IdOf(4)].GetAttributeValue<OptionSetValue>("sprk_outcome").Value.Should().Be((int)IpFactCodes.OutcomeAbandoned);
    }

    /// <summary>The engine reads a decided-on or a decided-by on such a row as a person's close.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACreate_NamesNobodyAndNoTimeAsTheDecision(bool paidOtherChannel)
    {
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, paidOtherChannel: paidOtherChannel), CancellationToken.None))
            .Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        var created = _transactions[0][0].Should().BeOfType<Microsoft.Xrm.Sdk.Messages.CreateRequest>().Which.Target;
        created.Contains("sprk_outcome").Should().Be(paidOtherChannel);
        created.Contains("sprk_decidedon").Should().BeFalse();
        created.Contains("sprk_decidedbyid").Should().BeFalse();
    }
}
