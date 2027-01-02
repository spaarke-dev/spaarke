using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using NodaTime;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 issue #4860: the title of an open renewal period row (<c>sprk_name</c>) follows a change of the period number or the
/// periods covered, in the same conditional update, while it is still the one W3 gave; a title a person changed stays. Over the scripted
/// application Dataverse of <see cref="IpRenewalPeriodWriterTests"/>. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private const string TitleColumn = "sprk_name";

    private string? TitleOf(int period) => _renewals[IdOf(period)].GetAttributeValue<string>(TitleColumn);

    private UpdateRequest RowUpdate() => _transactions[^1][0].Should().BeOfType<UpdateRequest>().Subject;

    [Theory]
    [InlineData(6, 7, "Year 5-6", "Year 5-7")]
    [InlineData(null, 6, "Year 5", "Year 5-6")]
    [InlineData(6, null, "Year 5-6", "Year 5")]
    public async Task AChangedCount_RewritesTheWritersOwnTitle_InTheSameConditionalUpdate(
        int? oldThrough, int? newThrough, string oldTitle, string newTitle)
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(5, through: oldThrough), CancellationToken.None);
        TitleOf(5).Should().Be(oldTitle);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(5, through: newThrough), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        var update = RowUpdate();
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.Attributes.Keys.Should().BeEquivalentTo([.. IpRenewalPeriodWriter.EngineColumns, TitleColumn]);
        TitleOf(5).Should().Be(newTitle);
    }

    [Theory]
    [InlineData("Second instalment")]
    [InlineData("Year 5-6 ")]
    [InlineData("")]
    [InlineData(null)]
    public async Task ATitleThatIsNotTheWritersOwn_Stays_WhileTheCountChanges(string? stored)
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(5, through: 6), CancellationToken.None);
        _renewals[IdOf(5)][TitleColumn] = stored;
        _renewals[IdOf(5)]["modifiedby"] = new EntityReference("systemuser", Person);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(5, through: 7), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        RowUpdate().Target.Attributes.Keys.Should().BeEquivalentTo(IpRenewalPeriodWriter.EngineColumns);
        _renewals[IdOf(5)].GetAttributeValue<int>("sprk_periodscovered").Should().Be(3);
        TitleOf(5).Should().Be(stored);
    }

    [Theory]
    [InlineData("Year 5-6")]
    [InlineData("Year 5")]
    [InlineData("Second instalment")]
    public async Task WithNoChangeOfNumberOrCount_NoTitleIsWritten_EvenWhenTheStoredOneDiffers(string stored)
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(5, through: 6), CancellationToken.None);
        _renewals[IdOf(5)][TitleColumn] = stored;

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(5, through: 6), CancellationToken.None)).Outcome
            .Should().Be(IpRenewalWriteOutcome.AlreadyWritten, "a title alone is never a reason to write");
        _transactions.Should().ContainSingle();

        var moved = IpRenewalSamples.Period(5, through: 6, due: new LocalDate(2026, 7, 1));
        (await Writer().WriteFreshAsync(moved, CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        RowUpdate().Target.Attributes.Keys.Should().BeEquivalentTo(IpRenewalPeriodWriter.EngineColumns);
        TitleOf(5).Should().Be(stored);
    }

    [Fact]
    public async Task AZoneOnlyWrite_NeverNamesTheTitle()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(5, through: 6), CancellationToken.None);
        _renewals[IdOf(5)][TitleColumn] = "Year 5";

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(5, through: 6, zone: NewYork), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        RowUpdate().Target.Attributes.Keys.Should().Equal(ZoneColumn);
        TitleOf(5).Should().Be("Year 5");
    }

    [Theory]
    [InlineData((int)IpFactCodes.OutcomePaid)]
    [InlineData(100000004)] // Cancelled
    public async Task ASettledRow_KeepsItsTitle_AndNothingIsWritten(int outcome)
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(5, through: 6), CancellationToken.None);
        _renewals[IdOf(5)]["sprk_outcome"] = new OptionSetValue(outcome);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(5, through: 7), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Refused);
        _transactions.Should().ContainSingle();
        TitleOf(5).Should().Be("Year 5-6");
    }
}
