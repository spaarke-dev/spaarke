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
    public async Task AnOpenRowWithNoZone_IsFilledInByTheNextSend_AndOnlyThatColumnIsWritten()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().BeNull();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        _transactions[1][0].Should().BeOfType<UpdateRequest>().Subject.Target.Attributes.Keys
            .Should().Equal(ZoneColumn);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(NewYork);
    }

    [Fact]
    public async Task AnotherZoneOnAnUndecidedRow_IsReplaced_AndAZoneTheEngineDoesNotSend_IsKept()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);
        _renewals[IdOf(4)][ZoneColumn] = "Pacific/Auckland";
        _renewals[IdOf(4)]["modifiedby"] = new EntityReference("systemuser", Person);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(NewYork);

        _log.Entries.Should().ContainSingle(e => e.Message.Contains("office zone set")).Which.Message.Should()
            .Contain($"RenewalId: {IdOf(4)}").And.EndWith("From: Pacific/Auckland | To: America/New_York");

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(NewYork, "no zone sent never blanks a stored one");
    }

    [Fact]
    public async Task AnUpdateOfOtherEngineValues_WithNoZoneSent_KeepsTheStoredZone()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);
        _renewals[IdOf(4)]["sprk_engineruleversion"] = "0";

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);

        _transactions[1][0].Should().BeOfType<UpdateRequest>().Subject.Target.Attributes.Keys.Should().BeEquivalentTo(IpRenewalPeriodWriter.EngineColumns);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(NewYork);
    }

    private const string Unconfirmed = IpOfficeLocalDate.UnconfirmedOfficeZoneId;

    /// <summary>A row a person decided and left open: a missing or not-confirmed zone is filled, a confirmed one is never replaced.</summary>
    [Theory]
    [InlineData(null, NewYork, NewYork)]
    [InlineData(null, Unconfirmed, Unconfirmed)]
    [InlineData(Unconfirmed, NewYork, NewYork)]
    [InlineData(Unconfirmed, null, Unconfirmed)]
    [InlineData("Not A Zone", NewYork, NewYork)]
    [InlineData(NewYork, "Pacific/Auckland", NewYork)]
    [InlineData(NewYork, Unconfirmed, NewYork)]
    public async Task ADecidedOpenRow_TakesAZone_OnlyWhereItHasNoConfirmedOne(string? stored, string? sent, string? after)
    {
        await ADecidedRowTakesAZone(stored, sent, after, outcome: null);
    }

    [Theory]
    [InlineData(null, NewYork, NewYork)]
    [InlineData(Unconfirmed, NewYork, NewYork)]
    [InlineData(NewYork, "Pacific/Auckland", NewYork)]
    public async Task ADecidedRowOnHold_IsOpen_AndTakesAZoneAlike(string? stored, string? sent, string? after) =>
        await ADecidedRowTakesAZone(stored, sent, after, IpFactCodes.OutcomeOnHold);

    private async Task ADecidedRowTakesAZone(string? stored, string? sent, string? after, long? outcome)
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        var row = _renewals[IdOf(4)];
        row[ZoneColumn] = stored;
        row["sprk_decision"] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionPay);
        row["sprk_decisionactor"] = new OptionSetValue((int)IpRenewalDecisionRules.ActorUser);
        row["sprk_decidedbyid"] = new EntityReference("systemuser", Person);
        row["sprk_decidedon"] = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        row["modifiedby"] = new EntityReference("systemuser", Person);
        if (outcome is { } o)
            row["sprk_outcome"] = new OptionSetValue((int)o);
        var before = row.Attributes.Where(a => a.Key is not ZoneColumn).ToDictionary(a => a.Key, a => a.Value);
        _transactions.Clear();

        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: sent), CancellationToken.None);

        var now = _renewals[IdOf(4)];
        now.GetAttributeValue<string>(ZoneColumn).Should().Be(after);
        foreach (var column in new[] { "sprk_decision", "sprk_decisionactor", "sprk_decidedbyid", "sprk_decidedon" })
            now[column].Should().Be(before[column], column);
        if (stored == after)
        {
            _transactions.Should().BeEmpty();
            return;
        }

        var update = _transactions.Should().ContainSingle().Subject[0].Should().BeOfType<UpdateRequest>().Subject;
        update.Target.Attributes.Keys.Should().Equal(ZoneColumn);
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.RowVersion.Should().NotBeNullOrEmpty();
        _log.Entries.Should().ContainSingle(e => e.Message.Contains("office zone set")).Which.Message.Should()
            .Contain($"RightId: {IpRenewalSamples.Period(4).RightId}").And.EndWith($"From: {(stored == Unconfirmed ? stored : "none")} | To: {after}");
        _log.Entries.Should().NotContain(e => e.Message.Contains("Not A Zone"), "only a checked id is logged");
        _log.Entries.Should().NotContain(e => e.Message.Contains("engine values restored"), "a zone was filled in; no engine value was changed back");
    }

    /// <summary>Someone else touched the row: "engine values restored" is said when a value the engine gave was changed, and only then.</summary>
    [Theory]
    [InlineData("nothing", false)]
    [InlineData("the row's zone", true)]
    [InlineData("the right's date", true)]
    public async Task AZoneOnlyUpdate_SaysValuesWereRestored_OnlyWhenOneWasChanged(string changed, bool restored)
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        var row = _renewals[IdOf(4)];
        row["modifiedby"] = new EntityReference("systemuser", Person);
        if (changed == "the row's zone")
            row[ZoneColumn] = "Pacific/Auckland";
        else
            row.Attributes.Remove(ZoneColumn);
        if (changed == "the right's date")
            _rights[Right]["sprk_nextrenewaldate"] = new DateTime(2020, 1, 1);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);

        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(NewYork);
        _log.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalPeriodRules.EngineValueRestoredCode)).Should().Be(restored ? 1 : 0);
    }

    /// <summary>A late send of an older run may bring the not-confirmed zone back to an undecided row: a date then only passes later. The next
    /// current send restores the confirmed one.</summary>
    [Fact]
    public async Task AnUndecidedRow_GivenTheNotConfirmedZoneByALateSend_GetsTheConfirmedOneBack_OnTheNextSend()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);

        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: Unconfirmed), CancellationToken.None);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(Unconfirmed);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(NewYork);
    }

    [Theory]
    [InlineData("Pacific/Auckland")]
    [InlineData(Unconfirmed)]
    [InlineData(null)]
    public async Task ADecidedRow_WithAConfirmedZone_KeepsIt_WhenTheEngineChangesOtherValues(string? sent)
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);
        _renewals[IdOf(4)]["sprk_decision"] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionPay);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new NodaTime.LocalDate(2026, 7, 1), zone: sent), CancellationToken.None)).Outcome
            .Should().Be(IpRenewalWriteOutcome.Updated);

        _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 7, 1), "the engine's other values land");
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(NewYork);
        _log.Entries.Should().NotContain(e => e.Message.Contains("office zone set"));
    }

    [Fact]
    public async Task ADecisionMadeWhileTheZoneIsFilledIn_Wins_AndTheNextSendJudgesTheRowAgain()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _beforeApply = _ =>
        {
            _beforeApply = null;
            var row = _renewals[IdOf(4)];
            row["sprk_decision"] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionAbandon);
            row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned);
            row.RowVersion = (long.Parse(row.RowVersion!, System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        };

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);

        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Unavailable, IpRenewalPeriodRules.ChangedCode));
        _log.Entries.Should().NotContain(e => e.Message.Contains("office zone set"), "nothing was written");

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        var now = _renewals[IdOf(4)];
        now.GetAttributeValue<string>(ZoneColumn).Should().BeNull("an Abandoned row is never written");
        now.GetAttributeValue<OptionSetValue>("sprk_decision").Value.Should().Be((int)IpRenewalDecisionRules.DecisionAbandon);
        now.GetAttributeValue<OptionSetValue>("sprk_outcome").Value.Should().Be((int)IpFactCodes.OutcomeAbandoned);
    }

    [Fact]
    public async Task ARowDecidedToAbandon_TakesNoZone_AlsoWhileItsOutcomeIsOpen()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: Unconfirmed), CancellationToken.None);
        _renewals[IdOf(4)]["sprk_decision"] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionAbandon);
        _transactions.Clear();

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);

        _transactions.Should().BeEmpty();
        _renewals[IdOf(4)].GetAttributeValue<string>(ZoneColumn).Should().Be(Unconfirmed);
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
    public async Task ACreate_DoesNotLogItsZone()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, zone: NewYork), CancellationToken.None);

        _log.Entries.Should().NotContain(e => e.Message.Contains(NewYork), "only a change of a stored zone is logged");
    }
}
