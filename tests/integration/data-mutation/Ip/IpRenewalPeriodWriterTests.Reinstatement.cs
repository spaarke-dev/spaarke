using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1b: W3 after a reinstatement: the open row of the period that lapsed does not stand in the way of the next one.
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private static bool IsReinstatementSearch(QueryExpression? query) => query?.Criteria.Conditions.Any(c => c.Values.Contains("ip-reinstate")) == true;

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
