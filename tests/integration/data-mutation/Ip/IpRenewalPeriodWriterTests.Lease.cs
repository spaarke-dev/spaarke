using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 (uac-r2, row state pass): W3 renews the right's lease just before each of its three transactions, as W5 does. A lease that
/// expired or was taken sends nothing and is retryable. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    /// <summary>Each transaction W3 has: what is there before, and the period that leads to it.</summary>
    private async Task<IpRenewalPeriod> LeadTo(string transaction)
    {
        if (transaction != "create")
            await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        if (transaction == "date restore")
            _rights[Right]["sprk_nextrenewaldate"] = new DateTime(2020, 1, 1);
        _transactions.Clear();
        return transaction == "update" ? IpRenewalSamples.Period(4, due: new LocalDate(2026, 7, 1)) : IpRenewalSamples.Period(4);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("date restore")]
    public async Task ALeaseLostBeforeATransaction_SendsNothing_AndTheNextDeliveryFinishes(string transaction)
    {
        var period = await LeadTo(transaction);
        var row = _renewals.GetValueOrDefault(IdOf(4))?.GetAttributeValue<DateTime>("sprk_duedate");
        var date = _rights[Right].GetAttributeValue<DateTime?>("sprk_nextrenewaldate");
        _lease.LoseOnRenew = _lease.Renewals + 1;

        var result = await Writer().WriteFreshAsync(period, CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, IdOf(4), "ip_renewal.lease_lost", IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
        _renewals.GetValueOrDefault(IdOf(4))?.GetAttributeValue<DateTime>("sprk_duedate").Should().Be(row);
        _rights[Right].GetAttributeValue<DateTime?>("sprk_nextrenewaldate").Should().Be(date);
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("ip_renewal.lease_lost"));

        (await Writer().WriteFreshAsync(period, CancellationToken.None)).Outcome
            .Should().Be(transaction == "create" ? IpRenewalWriteOutcome.Written : IpRenewalWriteOutcome.Updated);
        _transactions.Should().ContainSingle();
    }

    /// <summary>The lease store can't be reached, or times out as a cancellation the caller did not ask for: retryable, never a refusal.</summary>
    [Theory]
    [InlineData("create", false)]
    [InlineData("create", true)]
    [InlineData("update", false)]
    [InlineData("update", true)]
    [InlineData("date restore", false)]
    [InlineData("date restore", true)]
    public async Task ALeaseRenewalThatThrowsBeforeATransaction_SendsNothing_AndTheNextDeliveryFinishes(string transaction, bool asCancellation)
    {
        var period = await LeadTo(transaction);
        var row = _renewals.GetValueOrDefault(IdOf(4))?.GetAttributeValue<DateTime>("sprk_duedate");
        var date = _rights[Right].GetAttributeValue<DateTime?>("sprk_nextrenewaldate");
        _lease.RenewFault = asCancellation ? new TaskCanceledException("lease store") : new InvalidOperationException("lease store");

        var result = await Writer().WriteFreshAsync(period, CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, IdOf(4), "ip_renewal.unavailable", IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
        _renewals.GetValueOrDefault(IdOf(4))?.GetAttributeValue<DateTime>("sprk_duedate").Should().Be(row);
        _rights[Right].GetAttributeValue<DateTime?>("sprk_nextrenewaldate").Should().Be(date);

        _lease.RenewFault = null;
        (await Writer().WriteFreshAsync(period, CancellationToken.None)).Outcome
            .Should().Be(transaction == "create" ? IpRenewalWriteOutcome.Written : IpRenewalWriteOutcome.Updated);
        _transactions.Should().ContainSingle();
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("date restore")]
    public async Task TheLeaseIsRenewedOnce_BeforeTheTransaction(string transaction)
    {
        var period = await LeadTo(transaction);
        var before = _lease.Renewals;
        int? atTheTransaction = null;
        _beforeApply = _ => atTheTransaction ??= _lease.Renewals - before;

        await Writer().WriteFreshAsync(period, CancellationToken.None);

        atTheTransaction.Should().Be(1);
    }

    [Fact]
    public async Task ACreate_RenewsTheLease_AfterTheOwnerIsResolved()
    {
        int? atTheOwner = null, atTheTransaction = null;
        _resolver.AnswerFor = _ =>
        {
            atTheOwner = _lease.Renewals;
            return null;
        };
        _beforeApply = _ => atTheTransaction ??= _lease.Renewals;

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        (atTheOwner, atTheTransaction).Should().Be((0, 1));
    }
}
