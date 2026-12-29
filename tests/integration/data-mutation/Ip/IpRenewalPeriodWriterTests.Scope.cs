using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064h: W3 refuses a right whose provider scope resolves to Off (<c>ip_renewal.scope_off</c>, final), resolved by the one
/// helper W5 uses (<see cref="IpFactCodes.ResolveRenewalScope"/>): the right's own value, else its family's, else Engine-managed. An unknown
/// value is refused with its own code (<c>ip_renewal.scope_unknown</c>, final). Engine-managed and Monitor only write. Over the scripted application Dataverse of <see cref="IpRenewalPeriodWriterTests"/>.
/// KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private const long ScopeUnknown = 123456789;

    private void SetScope(long? right, long? family)
    {
        if (right is { } r)
            _rights[Right][IpRenewalDecisionWriter.ScopeColumn] = new OptionSetValue((int)r);
        if (family is { } f)
        {
            _families[Family] = new Entity("sprk_ipfamily", Family) { [IpRenewalDecisionWriter.ScopeColumn] = new OptionSetValue((int)f) };
        }
    }

    private async Task AssertRefusedAsync(string code)
    {
        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, IdOf(4), code, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty("nothing is written");
        _renewals.Should().BeEmpty();
        _rights[Right].GetAttributeValue<DateTime>("sprk_nextrenewaldate").Should().Be(OldNextRenewal, "the right's date is untouched");
        var warning = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject.Message;
        warning.Should().Contain(code).And.Contain(Right.ToString()).And.Contain(IdOf(4).ToString());
    }

    [Fact]
    public async Task ScopeOffOnTheRight_IsRefused()
    {
        SetScope(IpFactCodes.RenewalScopeOff, null);
        await AssertRefusedAsync("ip_renewal.scope_off");
    }

    [Fact]
    public async Task ScopeOffOnTheFamilyOnly_IsRefused()
    {
        SetScope(null, IpFactCodes.RenewalScopeOff);
        await AssertRefusedAsync("ip_renewal.scope_off");
    }

    [Theory]
    [InlineData(IpFactCodes.RenewalScopeEngineManaged)]
    [InlineData(IpFactCodes.RenewalScopeMonitorOnly)]
    public async Task AnOffFamily_WithARightThatSetsItsOwnScope_IsWritten_BecauseTheRightWins(long rightScope)
    {
        SetScope(rightScope, IpFactCodes.RenewalScopeOff);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _renewals.Should().ContainKey(IdOf(4));
    }

    [Fact]
    public async Task ScopeOffOnTheRight_IsRefused_EvenWithAnEngineManagedFamily()
    {
        SetScope(IpFactCodes.RenewalScopeOff, IpFactCodes.RenewalScopeEngineManaged);
        await AssertRefusedAsync("ip_renewal.scope_off");
    }

    [Fact]
    public async Task AnUnknownScopeValue_OnTheRight_IsRefusedWithItsOwnCode()
    {
        SetScope(ScopeUnknown, IpFactCodes.RenewalScopeEngineManaged);
        await AssertRefusedAsync("ip_renewal.scope_unknown");
    }

    [Fact]
    public async Task AnUnknownScopeValue_OnTheFamilyOnly_IsRefusedWithItsOwnCode()
    {
        SetScope(null, ScopeUnknown);
        await AssertRefusedAsync("ip_renewal.scope_unknown");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(IpFactCodes.RenewalScopeEngineManaged, null)]
    [InlineData(null, IpFactCodes.RenewalScopeEngineManaged)]
    [InlineData(IpFactCodes.RenewalScopeMonitorOnly, null)]
    [InlineData(null, IpFactCodes.RenewalScopeMonitorOnly)]
    public async Task EngineManaged_MonitorOnly_AndNoScope_AreWritten(long? right, long? family)
    {
        SetScope(right, family);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written, "Monitor only still records periods; it only decides nothing");
    }

    [Fact]
    public async Task AFamilyThatIsNotFound_WritesNothing_AndTheSameDeliveryWritesOneRow_OnceItIsFound()
    {
        var family = _families[Family];
        _families.Remove(Family);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Should().Be(
            new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, IdOf(4), IpRenewalPeriodRules.UnavailableCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
        _renewals.Should().BeEmpty();
        _rights[Right].GetAttributeValue<DateTime>("sprk_nextrenewaldate").Should().Be(OldNextRenewal);

        _families[Family] = family;
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _renewals.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)] // a scope of the right's own: the family is not asked
    [InlineData(false)] // the family is read, a parent is not: W3 takes no scope from a parent
    public async Task ALevelThatDoesNotGiveTheScope_MayBeMissing(bool ownScope)
    {
        if (ownScope)
        {
            SetScope(IpFactCodes.RenewalScopeEngineManaged, null);
            _families.Remove(Family);
        }
        else
        {
            _rights[Right][IpRenewalDecisionWriter.ParentColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, Guid.NewGuid());
        }

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _renewals.Should().ContainSingle();
    }

    [Fact]
    public async Task AnOpenPeriod_ReSentWhileTheFamilyIsNotFound_IsNotUpdated()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _families.Remove(Family);
        _transactions.Clear();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new NodaTime.LocalDate(2026, 7, 1)), CancellationToken.None);

        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Unavailable, IpRenewalPeriodRules.UnavailableCode));
        _transactions.Should().BeEmpty();
        _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 6, 1));
    }

    [Fact]
    public async Task AnOpenPeriod_ReSentAfterTheScopeTurnsOff_IsRefused_AndNotUpdated()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        SetScope(IpFactCodes.RenewalScopeOff, null);
        _transactions.Clear();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new NodaTime.LocalDate(2026, 7, 1)), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, IdOf(4), IpRenewalPeriodRules.ScopeOffCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
        _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 6, 1));
    }
}
