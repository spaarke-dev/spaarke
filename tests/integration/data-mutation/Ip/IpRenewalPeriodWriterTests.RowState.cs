using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: W3 writes only while the period's row is in the state its caller read (<see cref="IpRenewalExpectedRow"/>); any other state
/// is Unavailable <c>ip_renewal.changed</c>, whatever W3 would have answered. Over the scripted application Dataverse of
/// <see cref="IpRenewalPeriodWriterTests"/>. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private Task<IpRenewalExpectedRow> StateOf(IpRenewalPeriod period) =>
        Writer().ReadRowStateAsync(period.RightId, period.DesignItemId, period.PeriodNumber, CancellationToken.None);

    /// <summary>The row now stored at period 4's id, by what W3 answers about it from a state read now.</summary>
    private void StoreRow(string otherwise)
    {
        var engine = IpRenewalSamples.Period(4);
        var earlier = IpRenewalSamples.Period(4, due: new NodaTime.LocalDate(2026, 5, 1));
        _rights[Right][IpRenewalPeriodWriter.NextRenewalDateColumn] = new DateTime(2026, 6, 1);
        _renewals[IdOf(4)] = otherwise switch
        {
            "updated" => StoredRowFor(earlier, Me),
            "already written" => StoredRowFor(engine, Me),
            "paid, same values" => WithOutcome(StoredRowFor(engine, Me), IpFactCodes.OutcomePaid),
            "paid, other values" => WithOutcome(StoredRowFor(earlier, Me), IpFactCodes.OutcomePaid),
            "cancelled, same values" => WithOutcome(StoredRowFor(engine, Me), OutcomeCancelled),
            "cancelled, other values" => WithOutcome(StoredRowFor(earlier, Me), OutcomeCancelled),
            "foreign" => StoredRowFor(engine, Person),
            "unreadable" => Renumbered(StoredRowFor(engine, Me), 9),
            _ => throw new ArgumentOutOfRangeException(nameof(otherwise)),
        };
    }

    private const long OutcomeCancelled = 100000004;

    /// <summary>The row with another stored period number: its id is no longer the computed one of its columns.</summary>
    private static Entity Renumbered(Entity row, int number)
    {
        row["sprk_periodnumber"] = number;
        return row;
    }

    private static Entity WithOutcome(Entity row, long outcome)
    {
        row["sprk_outcome"] = new OptionSetValue((int)outcome);
        return row;
    }

    /// <summary>A write with <paramref name="stale"/> is Unavailable changed and sends nothing; the same period with a state read now gives the
    /// answer it would otherwise have had, which proves the difference alone made it changed.</summary>
    private async Task AssertChangedThen(IpRenewalPeriod period, IpRenewalExpectedRow stale, string otherwiseCode)
    {
        var right = _rights[Right].GetAttributeValue<DateTime>(IpRenewalPeriodWriter.NextRenewalDateColumn);

        var result = await Writer().WriteAsync(period, stale, CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(
            IpRenewalWriteOutcome.Unavailable, IdOf(period.PeriodNumber), IpRenewalPeriodRules.ChangedCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty("no write is sent");
        _standing.Requests.Should().BeEmpty("nothing is handed off");
        _rights[Right].GetAttributeValue<DateTime>(IpRenewalPeriodWriter.NextRenewalDateColumn).Should().Be(right);
        _log.Entries.Should().Contain(e => e.Message.Contains(IpRenewalPeriodRules.ChangedCode) && e.Message.Contains(IdOf(period.PeriodNumber).ToString()));

        (await Writer().WriteFreshAsync(period, CancellationToken.None)).Code.Should().Be(otherwiseCode, "the control");
    }

    public static TheoryData<string, string> RowsOtherwise() => new()
    {
        { "updated", IpRenewalPeriodRules.UpdatedCode },
        { "already written", IpRenewalPeriodRules.AlreadyWrittenCode },
        { "paid, same values", IpRenewalPeriodRules.AlreadyWrittenCode },
        { "paid, other values", IpRenewalPeriodRules.PeriodRecordedCode },
        { "cancelled, same values", IpRenewalPeriodRules.AlreadyWrittenCode },
        { "cancelled, other values", IpRenewalPeriodRules.PeriodNotOpenCode },
        { "foreign", IpRenewalPeriodRules.IdForeignCode },
        { "unreadable", IpRenewalPeriodRules.HistoryUnreadableCode },
    };

    // =====================================================================================
    // Each difference on its own
    // =====================================================================================

    [Theory]
    [MemberData(nameof(RowsOtherwise))]
    public async Task ARowThatAppeared_IsChanged_WhateverItHolds(string otherwise, string otherwiseCode)
    {
        var period = IpRenewalSamples.Period(4);
        var noRow = await StateOf(period);
        StoreRow(otherwise);

        await AssertChangedThen(period, noRow, otherwiseCode);
    }

    [Theory]
    [MemberData(nameof(RowsOtherwise))]
    public async Task ARowWhoseVersionMoved_IsChanged_WhateverItHolds(string otherwise, string otherwiseCode)
    {
        var period = IpRenewalSamples.Period(4);
        StoreRow(otherwise);
        var read = await StateOf(period);
        _renewals[IdOf(4)].RowVersion = NextVersion(_renewals[IdOf(4)].RowVersion);

        await AssertChangedThen(period, read, otherwiseCode);
    }

    [Theory]
    [InlineData(false, IpRenewalPeriodRules.WrittenCode)]
    [InlineData(true, IpRenewalPeriodRules.PeriodNotOpenCode)]
    public async Task ARowThatIsGone_IsChanged_NeverCreatedAgain(bool anotherPeriodIsOpen, string otherwiseCode)
    {
        var period = IpRenewalSamples.Period(4);
        StoreRow("already written");
        var read = await StateOf(period);
        _renewals.Remove(IdOf(4));
        if (anotherPeriodIsOpen)
            _renewals[IdOf(3)] = StoredRowFor(IpRenewalSamples.Period(3), Me);

        await AssertChangedThen(period, read, otherwiseCode);
        _renewals.ContainsKey(IdOf(4)).Should().Be(!anotherPeriodIsOpen, "only the control, from a fresh state, creates it");
    }

    [Fact]
    public async Task TheRightAndScopeRefusals_StayFinal_AndComeBeforeTheComparison()
    {
        var period = IpRenewalSamples.Period(4);
        var noRow = await StateOf(period);
        StoreRow("already written");

        SetScope(IpFactCodes.RenewalScopeOff, null);
        (await Writer().WriteAsync(period, noRow, CancellationToken.None)).Should().Match<IpRenewalWriteResult>(
            r => r.Outcome == IpRenewalWriteOutcome.Refused && r.Code == IpRenewalPeriodRules.ScopeOffCode);
        SetLifecycle(IpStatusRules.ClosedLifecycle);
        (await Writer().WriteAsync(period, noRow, CancellationToken.None)).Should().Match<IpRenewalWriteResult>(
            r => r.Outcome == IpRenewalWriteOutcome.Refused && r.Code == IpRenewalPeriodRules.RightClosedCode);
    }

    // =====================================================================================
    // A pause between the state read and W3's own read, in both orders
    // =====================================================================================

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThePause_TheOtherWriterFirst_W3IsChanged_AndTheOtherWriteStands(bool rowExists)
    {
        var period = IpRenewalSamples.Period(4);
        if (rowExists)
            StoreRow("updated");
        var expected = await StateOf(period);
        // The other writer commits while W3 is already running: at W3's read of the right, before its read of the row.
        _beforeRead = q =>
        {
            if (q?.EntityName != IpRenewalPeriodWriter.RightTable)
                return;
            _beforeRead = null;
            if (!rowExists)
                StoreRow("updated");
            _renewals[IdOf(4)]["sprk_decision"] = new OptionSetValue(100000001);
            _renewals[IdOf(4)].RowVersion = NextVersion(_renewals[IdOf(4)].RowVersion);
        };

        var result = await Writer().WriteAsync(period, expected, CancellationToken.None);

        _beforeRead.Should().BeNull("the other writer ran inside W3's call");
        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Unavailable, IpRenewalPeriodRules.ChangedCode));
        _transactions.Should().BeEmpty();
        _renewals[IdOf(4)].GetAttributeValue<OptionSetValue>("sprk_decision").Value.Should().Be(100000001);
        _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 5, 1), "the row is the other writer's");
    }

    [Fact]
    public async Task ThePause_W3First_TheOtherWritersConditionalWriteFails_AndW3sStands()
    {
        var period = IpRenewalSamples.Period(4);
        StoreRow("updated");
        var expected = await StateOf(period);
        var otherWriterRead = _renewals[IdOf(4)].RowVersion; // the other writer read the row before the pause too

        var result = await Writer().WriteAsync(period, expected, CancellationToken.None);
        var other = () => _entities.Object.ExecuteTransactionAsync(
            [
                new UpdateRequest
                {
                    Target = new Entity(IpRenewalPeriodWriter.Table, IdOf(4)) { RowVersion = otherWriterRead, ["sprk_duedate"] = new DateTime(2020, 1, 1) },
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
                },
            ], CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        (await other.Should().ThrowAsync<Exception>()).Which.Should().Match<Exception>(e => DataverseConcurrencyFault.IsVersionMismatch(e));
        _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 6, 1), "W3's write stands");
    }

    [Fact]
    public async Task ThePause_W3CreatesFirst_TheOtherWritersCreateFails_AndW3sStands()
    {
        var period = IpRenewalSamples.Period(4);
        var expected = await StateOf(period);

        var result = await Writer().WriteAsync(period, expected, CancellationToken.None);
        var other = () => _entities.Object.ExecuteTransactionAsync(
            [new CreateRequest { Target = new Entity(IpRenewalPeriodWriter.Table, IdOf(4)) }], CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        await other.Should().ThrowAsync<InvalidOperationException>();
        _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 6, 1));
    }

    // =====================================================================================
    // The state itself
    // =====================================================================================

    [Fact]
    public async Task TheStateRead_IsOneReadOfTheRowsVersion_AtThePeriodsId_WithNoLeaseAndNoLog()
    {
        StoreRow("already written");
        (await _lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, TimeSpan.FromMinutes(1), CancellationToken.None))
            .Status.Should().Be(ScheduledJobLeaseStatus.Granted);

        var state = await StateOf(IpRenewalSamples.Period(4));

        state.RowId.Should().Be(IdOf(4));
        var query = _entities.Invocations.Should().ContainSingle().Which.Arguments[0].Should().BeOfType<QueryExpression>().Subject;
        query.EntityName.Should().Be(IpRenewalPeriodWriter.Table);
        query.ColumnSet.Columns.Should().Equal(IpRenewalPeriodWriter.VersionColumn);
        query.Criteria.Conditions.Should().ContainSingle().Which.Values.Should().Equal(IdOf(4));
        _log.Entries.Should().BeEmpty();
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(4, true)]
    public async Task AStateOfAnotherRow_IsRefusedMismatch_BeforeTheLease_WithNothingReadOrWritten(int statePeriod, bool otherRight)
    {
        var other = await StateOf(IpRenewalSamples.Period(statePeriod, right: otherRight ? Guid.NewGuid() : null));
        _entities.Invocations.Clear();
        // The right's lease is held: an answer other than busy proves the lease was never asked for.
        await _lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, TimeSpan.FromMinutes(1), CancellationToken.None);

        var result = await Writer().WriteAsync(IpRenewalSamples.Period(4), other, CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(
            IpRenewalWriteOutcome.Refused, IdOf(4), IpRenewalPeriodRules.RowStateMismatchCode, IpRenewalPeriodStanding.Open));
        IpRenewalPeriodRules.RowStateMismatchCode.Should().Be("ip_renewal.row_state_mismatch");
        _entities.Invocations.Should().BeEmpty();

        (await Writer().WriteAsync(IpRenewalSamples.Period(4, kind: "NO_SUCH_KIND"), other, CancellationToken.None)).Code
            .Should().Be(IpRenewalPeriodRules.PayloadInvalidCode, "the shape is checked first");
    }

    [Fact]
    public async Task NoState_Throws_AndNothingIsRead()
    {
        var act = () => Writer().WriteAsync(IpRenewalSamples.Period(4), null!, CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentNullException>()).Which.ParamName.Should().Be("expected");
        _entities.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task AStateReadThatFails_Throws_AndSoDoesARowWithoutAVersion()
    {
        StoreRow("already written");
        _renewals[IdOf(4)].RowVersion = null;
        await FluentActions.Awaiting(() => StateOf(IpRenewalSamples.Period(4))).Should().ThrowAsync<InvalidOperationException>();

        _beforeRead = _ => throw new TimeoutException();
        await FluentActions.Awaiting(() => StateOf(IpRenewalSamples.Period(4))).Should().ThrowAsync<TimeoutException>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARowW3ReadsWithoutAVersion_IsUnavailable_AndNothingIsWritten(bool theStateHasARow)
    {
        var period = IpRenewalSamples.Period(4);
        if (theStateHasARow)
            StoreRow("already written");
        var expected = await StateOf(period);
        StoreRow("already written");
        _renewals[IdOf(4)].RowVersion = null;

        var result = await Writer().WriteAsync(period, expected, CancellationToken.None);

        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Unavailable, IpRenewalPeriodRules.UnavailableCode));
        _transactions.Should().BeEmpty();
    }
}
