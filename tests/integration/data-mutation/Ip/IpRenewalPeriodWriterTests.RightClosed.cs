using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064h (backstop for rules task 405): W3 refuses a right whose lifecycle is Closed (<c>ip_renewal.right_closed</c>, final),
/// not only an inactive one (<c>ip_renewal.right_unavailable</c>), on every path: a new period, an update and a re-send. A right in any other
/// lifecycle, or with none, writes as before. Over the scripted application Dataverse of <see cref="IpRenewalPeriodWriterTests"/>.
/// KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private const long LifecyclePending = 659490001;
    private const long LifecycleInForce = 659490002;

    private void SetLifecycle(long? lifecycle) =>
        _rights[Right][IpStatusRules.LifecycleColumn] = lifecycle is { } l ? new OptionSetValue((int)l) : null;

    [Fact]
    public async Task ANewPeriod_ForAClosedRight_IsRefusedRightClosed_AndNothingIsWritten()
    {
        SetLifecycle(IpStatusRules.ClosedLifecycle);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, IdOf(4), IpRenewalPeriodRules.RightClosedCode, IpRenewalPeriodStanding.Open));
        IpRenewalPeriodRules.RightClosedCode.Should().Be("ip_renewal.right_closed");
        _transactions.Should().BeEmpty("nothing is written");
        _renewals.Should().BeEmpty();
        _rights[Right].GetAttributeValue<DateTime>("sprk_nextrenewaldate").Should().Be(OldNextRenewal, "the right's date is untouched");
        var warning = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject.Message;
        warning.Should().Contain(IpRenewalPeriodRules.RightClosedCode).And.Contain(Right.ToString()).And.Contain(IdOf(4).ToString());
    }

    [Fact]
    public async Task AnOpenPeriod_ReSentWithNewDates_AfterTheRightClosed_IsRefused_AndNotUpdated()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        SetLifecycle(IpStatusRules.ClosedLifecycle);
        _transactions.Clear();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new NodaTime.LocalDate(2026, 7, 1)), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, IdOf(4), IpRenewalPeriodRules.RightClosedCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
        _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 6, 1));
    }

    [Fact]
    public async Task AnUnchangedReSend_AfterTheRightClosed_IsRefused_NotAlreadyWritten()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        SetLifecycle(IpStatusRules.ClosedLifecycle);
        _transactions.Clear();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, IdOf(4), IpRenewalPeriodRules.RightClosedCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task ARightThatClosesWhileACreateCollides_IsChanged_AndTheNextDeliveryRefusesIt()
    {
        // The create meets the application's own row (a concurrent delivery); in between the right was closed. The next delivery reads the right.
        var period = IpRenewalSamples.Period(4);
        _beforeApply = _ =>
        {
            _beforeApply = null;
            _renewals[IdOf(4)] = StoredRowFor(period, Me);
            SetLifecycle(IpStatusRules.ClosedLifecycle);
        };

        (await Writer().WriteFreshAsync(period, CancellationToken.None)).Code.Should().Be(IpRenewalPeriodRules.ChangedCode);
        var result = await Writer().WriteFreshAsync(period, CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, IdOf(4), IpRenewalPeriodRules.RightClosedCode, IpRenewalPeriodStanding.Open));
    }

    [Fact]
    public async Task AClosedRight_ThatIsAlsoInactive_IsStillUnavailableGenerically()
    {
        SetLifecycle(IpStatusRules.ClosedLifecycle);
        _rights[Right][IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(1);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Code.Should().Be(IpRenewalPeriodRules.RightUnavailableCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(659490000L)]
    [InlineData(LifecyclePending)]
    [InlineData(LifecycleInForce)]
    public async Task ARightThatIsNotClosed_IsWritten(long? lifecycle)
    {
        SetLifecycle(lifecycle);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _renewals.Should().ContainKey(IdOf(4));
    }

    [Fact]
    public async Task AnInForceRight_ReSentWithNewDates_IsUpdated()
    {
        SetLifecycle(LifecycleInForce);
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new NodaTime.LocalDate(2026, 7, 1)), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
    }
}
