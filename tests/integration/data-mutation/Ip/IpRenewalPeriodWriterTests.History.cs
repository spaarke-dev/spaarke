using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: W3 and a renewal history that cannot be read (<see cref="IpRenewalHistory"/>). It writes nothing: no period, no correction
/// of a row, no next renewal date. Over the scripted application Dataverse of <see cref="IpRenewalPeriodWriterTests"/>. KEEP path:
/// tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private static readonly Guid OtherRight = Guid.Parse("06300000-0000-4000-8000-0000000000a2");

    /// <summary>Another active right of the same family.</summary>
    private void AddOtherRight(Guid id) => _rights[id] = new Entity(IpRenewalPeriodWriter.RightTable, id)
    {
        [IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(0),
        [IpRenewalPeriodWriter.RightFamilyColumn] = new EntityReference("sprk_ipfamily", Family),
    };

    private async Task AssertUnreadable(IpRenewalPeriod period)
    {
        _log.Entries.Clear();
        _transactions.Clear();

        var result = await Writer().WriteFreshAsync(period, CancellationToken.None);

        (result.Outcome, result.Code, result.PeriodStanding).Should().Be(
            (IpRenewalWriteOutcome.Refused, IpRenewalPeriodRules.HistoryUnreadableCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty("nothing is written");
        _standing.Requests.Should().BeEmpty();
        (await WouldCreate(period)).Should().Be(new IpRenewalWouldCreate.No(IpRenewalPeriodRules.HistoryUnreadableCode));
    }

    [Fact]
    public async Task ARowWhosePeriodNumberChanged_IsNeverCorrected_AndTheRightsDateIsNotRestored_WithOneWarningThatNamesTheRow()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _renewals[IdOf(4)]["sprk_periodnumber"] = 9;
        _renewals[IdOf(4)]["modifiedby"] = new EntityReference("systemuser", Person);
        _rights[Right][IpRenewalPeriodWriter.NextRenewalDateColumn] = new DateTime(2031, 1, 1);
        _standing.Requests.Clear();
        _log.Entries.Clear();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Refused, IpRenewalPeriodRules.HistoryUnreadableCode));
        _renewals[IdOf(4)].GetAttributeValue<int>("sprk_periodnumber").Should().Be(9);
        _rights[Right].GetAttributeValue<DateTime>(IpRenewalPeriodWriter.NextRenewalDateColumn).Should().Be(new DateTime(2031, 1, 1));
        _transactions.Should().ContainSingle("the first write alone");
        _log.Entries.Should().ContainSingle(e => e.Message.Contains("history unreadable")).Which.Should().Match<(LogLevel Level, string Message)>(e =>
            e.Level == LogLevel.Warning && e.Message.Contains(Right.ToString("D")) && e.Message.Contains($"{IdOf(4):D}={IpRenewalRowKind.IdMismatch}"));

        // An administrator sets the number back: the next delivery restores what is the engine's to set.
        _renewals[IdOf(4)]["sprk_periodnumber"] = 4;
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        _rights[Right].GetAttributeValue<DateTime>(IpRenewalPeriodWriter.NextRenewalDateColumn).Should().Be(new DateTime(2026, 6, 1));
    }

    [Fact]
    public async Task ARowMovedToAnotherRight_StopsBothRights_AndNotAThird()
    {
        var third = Guid.Parse("06300000-0000-4000-8000-0000000000a3");
        AddOtherRight(OtherRight);
        AddOtherRight(third);
        _renewals[IdOf(4)] = StoredRowFor(IpRenewalSamples.Period(4), Me);
        _renewals[IdOf(4)]["sprk_rightid"] = new EntityReference("sprk_ipright", OtherRight);

        await AssertUnreadable(IpRenewalSamples.Period(4));
        await AssertUnreadable(IpRenewalSamples.Period(5));
        await AssertUnreadable(IpRenewalSamples.Period(4, right: OtherRight));
        (await WouldCreate(IpRenewalSamples.Period(4, right: third))).Should().Be(new IpRenewalWouldCreate.Yes());
    }

    [Fact]
    public async Task EveryRowByAnotherApplication_StopsEveryRight_AndNothingIsWritten()
    {
        // The application's identity changed: every earlier row names the former one.
        AddOtherRight(OtherRight);
        foreach (var period in new[] { IpRenewalSamples.Period(3), IpRenewalSamples.Period(4), IpRenewalSamples.Period(4, right: OtherRight) })
        {
            var row = StoredRowFor(period, IpRenewalSamples.OtherApplication);
            row = period.RightId == Right ? row : Copy(new Entity(row.LogicalName, Spaarke.Dataverse.Ip.IpRenewalRowId.RowIdOf(OtherRight, null, 4)) { RowVersion = "1", Attributes = row.Attributes });
            _renewals[row.Id] = row;
        }

        foreach (var period in new[] { 3, 4, 5 })
        {
            await AssertUnreadable(IpRenewalSamples.Period(period));
            await AssertUnreadable(IpRenewalSamples.Period(period, right: OtherRight));
        }

        _renewals.Values.Should().HaveCount(3).And.OnlyContain(
            r => r.GetAttributeValue<EntityReference>("createdby").Id == IpRenewalSamples.OtherApplication && r.RowVersion == "1");
    }

    [Fact]
    public async Task ACreatorThatCannotBeRead_IsUnavailable_AndTheNextDeliveryAsksAgain()
    {
        _renewals[IdOf(9)] = StoredRowFor(IpRenewalSamples.Period(9), Person);
        var period = IpRenewalSamples.Period(4);
        var expected = await StateOf(period);
        var userReads = 0;
        // The one read with no query after the identity's is the creator's.
        _beforeRead = q =>
        {
            if (q is null && ++userReads == 2)
                throw new TimeoutException();
        };

        var result = await Writer().WriteAsync(period, expected, CancellationToken.None);

        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Unavailable, IpRenewalPeriodRules.UnavailableCode));
        _transactions.Should().BeEmpty();
        _beforeRead = null;
        (await Writer().WriteAsync(period, expected, CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Fact]
    public async Task APersonsRowWithAnApplication_IsReportedOnce_AndThePeriodIsWrittenAsWithoutIt()
    {
        _renewals[IdOf(9)] = StoredRowFor(IpRenewalSamples.Period(9), Person);
        _renewals[IdOf(9)]["createdonbehalfby"] = new EntityReference("systemuser", IpRenewalSamples.OtherApplication);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Written, IpRenewalPeriodRules.WrittenCode));
        _log.Entries.Should().ContainSingle(e => e.Message.Contains(IpRenewalHistorySource.PersonRowsWithApplicationCode)).Which.Should()
            .Match<(LogLevel Level, string Message)>(e =>
                e.Level == LogLevel.Warning && e.Message.Contains(Right.ToString("D")) && e.Message.EndsWith($"Rows: {IdOf(9):D}=Application"));
    }

    [Fact]
    public async Task NoCreatorIsLookedUp_WhenEveryRowIsTheApplications_AndEachOtherOneOnce()
    {
        _renewals[IdOf(3)] = WithOutcome(StoredRowFor(IpRenewalSamples.Period(3), Me), IpFactCodes.OutcomePaid);
        (await WouldCreate(IpRenewalSamples.Period(4))).Should().Be(new IpRenewalWouldCreate.Yes());
        UserReads().Should().BeEmpty();

        _renewals[IdOf(8)] = StoredRowFor(IpRenewalSamples.Period(8), Person);
        _renewals[IdOf(9)] = StoredRowFor(IpRenewalSamples.Period(9), Person);
        (await WouldCreate(IpRenewalSamples.Period(4))).Should().Be(new IpRenewalWouldCreate.Yes());
        UserReads().Should().Equal(Person);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheRenewalRowsAreReadOnce_WhetherARowIsAtTheIdOrNot(bool rowAtId)
    {
        if (rowAtId)
            StoreRow("updated");

        await WouldCreate(IpRenewalSamples.Period(4));

        _entities.Invocations.Select(i => i.Arguments[0]).OfType<Microsoft.Xrm.Sdk.Query.QueryExpression>()
            .Count(q => q.EntityName == IpRenewalPeriodWriter.Table).Should().Be(1);
    }

    [Fact]
    public async Task ACreateThatMeetsAnUnreadableRow_IsChanged_AndTheNextDeliveryJudgesTheHistory()
    {
        var period = IpRenewalSamples.Period(4);
        _beforeApply = _ => { _beforeApply = null; _renewals[IdOf(4)] = Renumbered(StoredRowFor(period, Me), 9); };

        (await Writer().WriteFreshAsync(period, CancellationToken.None)).Should().Match<IpRenewalWriteResult>(
            r => r.Outcome == IpRenewalWriteOutcome.Unavailable && r.Code == IpRenewalPeriodRules.ChangedCode);
        await AssertUnreadable(period);
    }

    private IEnumerable<Guid> UserReads() => _entities.Invocations.Where(i => i.Method.Name == "RetrieveAsync").Select(i => (Guid)i.Arguments[1]);
}
