using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse.Ip;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1b: W3 after a reinstatement: a row of a period that lapsed is closed history. It does not stand in the way
/// of a later period, open or abandoned, and it is never written again.
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private static bool IsReinstatementSearch(QueryExpression? query) => IpReinstatementSamples.IsSearch(query);

    private Entity StoreReinstatement(int? lapsedPeriod)
    {
        var record = IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, lapsedPeriod));
        return _records[record.Id] = record;
    }

    private void StoreUntrustedReinstatement() => IpReinstatementSamples.ChangedForAPerson(StoreReinstatement(4));

    [Fact]
    public async Task AfterAReinstatement_TheNextPeriodIsWritten_AlthoughTheLapsedRowIsOpen_AndThatRowIsUnchanged()
    {
        StoreRow("already written");
        var before = Copy(_renewals[IdOf(4)]);

        var without = await Writer().WriteFreshAsync(IpRenewalSamples.Period(5), CancellationToken.None);
        (without.Outcome, without.Code).Should().Be((IpRenewalWriteOutcome.Refused, IpRenewalPeriodRules.PeriodNotOpenCode));
        _transactions.Should().BeEmpty();

        StoreReinstatement(4);
        (await WouldCreate(IpRenewalSamples.Period(5))).Should().Be(new IpRenewalWouldCreate.Yes());
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(5), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _renewals.Keys.Should().BeEquivalentTo([IdOf(4), IdOf(5)]);
        _renewals[IdOf(4)].Attributes.Should().BeEquivalentTo(before.Attributes);

        // The new period is open: one open period, as always.
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(6), CancellationToken.None)).Code.Should().Be(IpRenewalPeriodRules.PeriodNotOpenCode);
    }

    [Theory]
    [InlineData("sprk_outcome", true)]
    [InlineData("sprk_decision", false)]
    public async Task AfterAReinstatement_AnAbandonedSkippedPeriod_DoesNotRefuseTheNext(string column, bool byOutcome)
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(5), CancellationToken.None);
        _renewals[IdOf(5)][column] = new OptionSetValue((int)(byOutcome ? IpFactCodes.OutcomeAbandoned : IpRenewalDecisionRules.DecisionAbandon));
        var before = Copy(_renewals[IdOf(5)]);
        _transactions.Clear();
        var next = IpRenewalSamples.Period(6, due: new LocalDate(2027, 6, 1));

        (await Writer().WriteFreshAsync(next, CancellationToken.None)).Code.Should().Be(IpRenewalPeriodRules.AfterAbandonCode, "no reinstatement");
        var record = StoreReinstatement(4);
        (await Writer().WriteFreshAsync(next, CancellationToken.None)).Code.Should().Be(IpRenewalPeriodRules.AfterAbandonCode, "period 5 is above the limit");
        _transactions.Should().BeEmpty();

        _records.Remove(record.Id);
        StoreReinstatement(5);
        (await WouldCreate(next)).Should().Be(new IpRenewalWouldCreate.Yes());
        (await Writer().WriteFreshAsync(next, CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _renewals[IdOf(5)].Attributes.Should().BeEquivalentTo(before.Attributes);
    }

    [Fact]
    public async Task AfterAReinstatement_AnAbandonedBlockThatEndsAboveTheLimit_StillRefuses()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, through: 6), CancellationToken.None);
        _renewals[IdOf(4)]["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned);
        StoreReinstatement(5);
        _transactions.Clear();

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(7), CancellationToken.None)).Code.Should().Be(IpRenewalPeriodRules.AfterAbandonCode);
        _transactions.Should().BeEmpty();
    }

    /// <summary>Row 5 lapsed and is still open; period 6 was written after the reinstatement, so the right's next renewal date is period 6's.</summary>
    private async Task<IpRenewalPeriod> ASkippedOpenRowAndItsSuccessor()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(5), CancellationToken.None);
        StoreReinstatement(5);
        var next = IpRenewalSamples.Period(6, due: new LocalDate(2027, 6, 1));
        (await Writer().WriteFreshAsync(next, CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _transactions.Clear();
        return next;
    }

    private DateTime RightsNextRenewalDate() => _rights[Right].GetAttributeValue<DateTime>(IpRenewalPeriodWriter.NextRenewalDateColumn);

    [Theory]
    [InlineData(null)]
    [InlineData(PayAutoInstruction)]
    [InlineData(DoNotRenewInstruction)]
    public async Task AReSendOfASkippedOpenRow_WritesNothing_WhateverTheRightsInstruction(long? instruction)
    {
        await ASkippedOpenRowAndItsSuccessor();
        if (instruction is { } standing)
            InstructRight(standing);
        var before = Copy(_renewals[IdOf(5)]);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(5, zone: "Europe/London"), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(
            IpRenewalWriteOutcome.AlreadyWritten, IdOf(5), IpRenewalPeriodRules.AlreadyWrittenCode, IpRenewalPeriodStanding.Settled));
        _transactions.Should().BeEmpty();
        _records.Should().ContainSingle("the reinstatement's record only: no standing instruction is applied to a lapsed period");
        _renewals[IdOf(5)].Attributes.Should().BeEquivalentTo(before.Attributes);
        RightsNextRenewalDate().Should().Be(new DateTime(2027, 6, 1));
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalPeriodRules.ClosedPeriodReplannedCode));
    }

    /// <summary>A skipped row that is not open is not answered as finished by the lapse: the standing path judges it, as any row that is not open.</summary>
    [Theory]
    [InlineData(true)]  // abandoned by the right's standing instruction, with its record
    [InlineData(false)] // abandoned, and nothing says by whom
    public async Task AReSendOfASkippedRowThatIsNotOpen_GetsTheStandingPathsAnswer(bool byInstruction)
    {
        if (byInstruction)
            InstructRight(DoNotRenewInstruction);
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(5), CancellationToken.None);
        if (!byInstruction)
            _renewals[IdOf(5)]["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned);
        OptionOf(_renewals[IdOf(5)], "sprk_outcome").Should().Be(IpFactCodes.OutcomeAbandoned, "the test's premise");
        StoreReinstatement(5);
        var before = Copy(_renewals[IdOf(5)]);
        _transactions.Clear();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(5), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.AlreadyWritten, IdOf(5), IpRenewalPeriodRules.AlreadyWrittenCode,
            byInstruction ? IpRenewalPeriodStanding.StandingAbandoned : IpRenewalPeriodStanding.Open,
            byInstruction ? IpRenewalDecisionWriterTests.DecidedOnOfTheRecordIn(_records) : null));
        _transactions.Should().BeEmpty();
        _renewals[IdOf(5)].Attributes.Should().BeEquivalentTo(before.Attributes);
    }

    [Fact]
    public async Task ASkippedOpenRow_WithOtherValues_IsRefused_AndNothingIsWritten()
    {
        await ASkippedOpenRowAndItsSuccessor();
        var before = Copy(_renewals[IdOf(5)]);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(5, due: new LocalDate(2026, 7, 1)), CancellationToken.None);

        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Refused, IpRenewalPeriodRules.PeriodNotOpenCode));
        _transactions.Should().BeEmpty();
        _renewals[IdOf(5)].Attributes.Should().BeEquivalentTo(before.Attributes);
        RightsNextRenewalDate().Should().Be(new DateTime(2027, 6, 1));
    }

    [Fact]
    public async Task AfterAReinstatement_TheRowAboveTheLimit_IsUpdatedAndItsDateRestored()
    {
        var next = await ASkippedOpenRowAndItsSuccessor();
        _rights[Right][IpRenewalPeriodWriter.NextRenewalDateColumn] = new DateTime(2031, 1, 1);

        (await Writer().WriteFreshAsync(next, CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        RightsNextRenewalDate().Should().Be(new DateTime(2027, 6, 1));

        var moved = IpRenewalSamples.Period(6, due: new LocalDate(2027, 7, 1));
        (await Writer().WriteFreshAsync(moved, CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        _renewals[IdOf(6)].GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2027, 7, 1));
        RightsNextRenewalDate().Should().Be(new DateTime(2027, 7, 1));
    }

    [Fact]
    public async Task AReinstatementThatStatesNoLapsedPeriod_SkipsNothing()
    {
        StoreRow("already written");
        StoreReinstatement(null);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(5), CancellationToken.None)).Code.Should().Be(IpRenewalPeriodRules.PeriodNotOpenCode);
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task AReinstatementThatCannotBeRead_IsRetryable_AndNothingIsWritten()
    {
        _beforeRead = q =>
        {
            if (IsReinstatementSearch(q))
                throw new TimeoutException("a value that must not be logged");
        };

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Unavailable, IpRenewalPeriodRules.ReinstatementUnavailableCode));
        _transactions.Should().BeEmpty();
        _log.Entries.Should().NotContain(e => e.Message.Contains("must not be logged"));

        _beforeRead = null;
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written, "a retry may answer");
    }

    [Fact]
    public async Task TheReinstatement_IsReadUnderTheLeaseOfTheHistory()
    {
        var grants = new List<Task<ScheduledJobLeaseGrant>>();
        _beforeRead = q =>
        {
            if (IsReinstatementSearch(q))
                grants.Add(_lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, IpRenewalPeriodWriter.LeaseDuration, CancellationToken.None));
        };

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        (await grants.Should().ContainSingle().Subject).Status.Should().Be(ScheduledJobLeaseStatus.HeldElsewhere, "the write holds the right's lease");
    }
}
