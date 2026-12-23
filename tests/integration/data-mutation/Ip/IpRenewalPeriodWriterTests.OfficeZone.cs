using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064h: W3 stores the office's IANA zone id, as the rules engine resolved it, on the renewal row
/// (<c>sprk_officetimezone</c>), so W5's office-local lapse-date check has a zone to read. Over the scripted application Dataverse of
/// <see cref="IpRenewalPeriodWriterTests"/>. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private const string ZoneColumn = "sprk_officetimezone";
    private const string NewYork = "America/New_York";

    [Fact]
    public async Task AGivenOfficeZone_IsStoredOnTheNewRow()
    {
        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        IpRenewalPeriodWriter.OfficeZoneColumn.Should().Be(ZoneColumn);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(NewYork);
        IpRenewalPeriodWriter.EngineColumns.Should().Contain(ZoneColumn, "it is an engine-only column: written on create and on an update of an open row");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ABlankOrMissingZone_IsStoredAsNull(string? zone)
    {
        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: zone), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().BeNull();
    }

    [Fact]
    public async Task AZoneWithSpaces_IsStoredTrimmed()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: "  " + NewYork + " "), CancellationToken.None);

        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(NewYork);
    }

    [Fact]
    public async Task AReSendOfTheSamePeriodAndZone_IsAlreadyWritten_AndWritesNothing()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);

        var again = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);

        again.Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        _transactions.Should().ContainSingle();
    }

    [Fact]
    public async Task ARowWrittenBeforeTheColumnExisted_IsFilledInByTheNextSend_AndOnlyTheEngineColumnsAreWritten()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().BeNull();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        _transactions[1][0].Should().BeOfType<UpdateRequest>().Subject.Target.Attributes.Keys
            .Should().BeEquivalentTo(IpRenewalPeriodWriter.EngineColumns);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(NewYork);
    }

    [Fact]
    public async Task ANativelyEditedZone_IsRestored_AndAZoneTheEngineNoLongerHas_IsCleared()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);
        _renewals[IdOf(4)][ZoneColumn] = "Pacific/Auckland";
        _renewals[IdOf(4)]["modifiedby"] = new EntityReference("systemuser", Person);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(NewYork);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().BeNull("the release has no calendar for the office: no zone");
    }

    [Fact]
    public async Task ARecordedRow_IsNeverRewrittenForAZone()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _renewals[IdOf(4)]["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid);
        _transactions.Clear();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        _transactions.Should().BeEmpty("history is not rewritten");
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().BeNull();
    }

    [Fact]
    public async Task AnAbandonedRow_IsNeverRewrittenForAZone_SoOneWithNoZoneStaysWithNone()
    {
        // uac-r2 K2: W5 judges the lapse date on an Abandoned row, and W3 never rewrites it, so a null zone stays null.
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _renewals[IdOf(4)]["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned);
        _transactions.Clear();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        _transactions.Should().BeEmpty("history is not rewritten");
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().BeNull();
    }

    [Theory]
    [InlineData("America/New\u0000York")]
    [InlineData("America/New\tYork")]
    [InlineData("Mars/Olympus_Mons")]
    public async Task AZoneTheEngineRefuses_IsStoredAsNull_AndNeverReachesTheColumn(string zone)
    {
        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: zone), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written, "the zone is optional: the period is written without it");
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().BeNull();
    }

    [Fact]
    public async Task TheZoneIsNeverLogged()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);

        _log.Entries.Should().NotContain(e => e.Message.Contains(NewYork), "logs carry ids and codes only");
    }
}
