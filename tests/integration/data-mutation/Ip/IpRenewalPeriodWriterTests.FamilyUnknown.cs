using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a renewal period needs the right's family. While the right names none, or the row it names is not found, W3 writes nothing and answers
/// <c>ip_renewal.family_unknown</c>, retryable, before it asks for the scope. W3 and W5 together. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private const string NoneNamed = "the right names no family";
    private const string RowNotFound = "the family's row is not found";

    /// <summary>Takes the family away; the answer puts it back.</summary>
    private Action LoseTheFamily(string how)
    {
        var (named, row) = (_rights[Right][IpRenewalPeriodWriter.RightFamilyColumn], _families[Family]);
        if (how == NoneNamed)
            _rights[Right].Attributes.Remove(IpRenewalPeriodWriter.RightFamilyColumn);
        else
            _families.Remove(Family);
        return () =>
        {
            _rights[Right][IpRenewalPeriodWriter.RightFamilyColumn] = named;
            _families[Family] = row;
        };
    }

    private static IpRenewalWriteResult FamilyUnknown(int period) =>
        new(IpRenewalWriteOutcome.Unavailable, IdOf(period), "ip_renewal.family_unknown", IpRenewalPeriodStanding.Open);

    [Theory]
    [MemberData(nameof(IpRenewalDecisionWriterTests.FamilyUnknownCases), MemberType = typeof(IpRenewalDecisionWriterTests))]
    public async Task WhileTheFamilyIsNotKnown_NoPeriodIsWritten_WhateverTheRightHolds(string how, long? scope, long? instruction)
    {
        SetScope(scope, null);
        if (instruction is { } i)
            InstructRight(i);
        LoseTheFamily(how);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Should().Be(FamilyUnknown(4));

        _transactions.Should().BeEmpty();
        _standing.Requests.Should().BeEmpty();
        _rights[Right].GetAttributeValue<DateTime>("sprk_nextrenewaldate").Should().Be(OldNextRenewal);
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Which.Message
            .Should().Contain("ip_renewal.family_unknown").And.Contain(Right.ToString()).And.NotContain(Family.ToString());
        (await WouldCreate(IpRenewalSamples.Period(4))).Should().Be(new IpRenewalWouldCreate.Unavailable("ip_renewal.family_unknown"));
    }

    [Theory]
    [InlineData(NoneNamed, 659490000)]
    [InlineData(NoneNamed, 659490002)]
    [InlineData(RowNotFound, 659490000)]
    [InlineData(RowNotFound, 659490002)]
    public async Task OnceTheFamilyIsKnown_TheNextDeliveryWritesThePeriodAndItsDecisionOnce_AndAFurtherOneWritesNothing(string how, int instruction)
    {
        InstructRight(instruction);
        var putBack = LoseTheFamily(how);
        for (var delivery = 0; delivery < 2; delivery++)
            (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Should().Be(FamilyUnknown(4));

        putBack();
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        _renewals.Should().ContainSingle().Which.Value.GetAttributeValue<OptionSetValue>("sprk_decision").Value
            .Should().Be((int)(instruction == 659490000 ? IpRenewalDecisionRules.DecisionPay : IpRenewalDecisionRules.DecisionAbandon));
        var (sent, version) = (_transactions.Count, _renewals[IdOf(4)].RowVersion);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        (_transactions.Count, _renewals[IdOf(4)].RowVersion, _standing.Creates, _records.Count).Should().Be((sent, version, 1, 1));
        _renewals.Should().ContainSingle();
    }

    /// <summary>A stored period keeps its dates and its standing decision, and the right its next renewal date, whatever the engine sends.</summary>
    [Theory]
    [InlineData(NoneNamed)]
    [InlineData(RowNotFound)]
    public async Task WhileTheFamilyIsNotKnown_AStoredPeriodStaysAsItIs(string how)
    {
        InstructRight(659490000);
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        InstructRight(659490002);
        _rights[Right]["sprk_nextrenewaldate"] = OldNextRenewal;
        LoseTheFamily(how);
        var (sent, version) = (_transactions.Count, _renewals[IdOf(4)].RowVersion);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new LocalDate(2026, 7, 1)), CancellationToken.None)).Should().Be(FamilyUnknown(4));
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Should().Be(FamilyUnknown(4));

        (_transactions.Count, _renewals[IdOf(4)].RowVersion, _standing.Creates).Should().Be((sent, version, 1));
        _rights[Right].GetAttributeValue<DateTime>("sprk_nextrenewaldate").Should().Be(OldNextRenewal);
    }

    [Theory]
    [InlineData(NoneNamed)]
    [InlineData(RowNotFound)]
    public async Task TheFamilyIsLostBeforeTheHandOff_ThePeriodIsOwedItsDecision_AndGetsItOnceTheFamilyIsKnown(string how)
    {
        InstructRight(659490000);
        Action? putBack = null;
        _beforeApply = _ =>
        {
            _beforeApply = null;
            putBack = LoseTheFamily(how);
        };

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Should().Be(
            new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, IdOf(4), IpRenewalPeriodRules.StandingPendingCode, IpRenewalPeriodStanding.Open));
        _renewals[IdOf(4)].Contains("sprk_decision").Should().BeFalse();
        _standing.Requests.Should().BeEmpty();

        putBack!();
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        _renewals[IdOf(4)].GetAttributeValue<OptionSetValue>("sprk_decision").Value.Should().Be((int)IpRenewalDecisionRules.DecisionPay);
        _standing.Creates.Should().Be(1);
    }

    [Fact]
    public async Task AFaultWhileTheFamilyIsRead_IsUnavailable_NotAnUnknownFamily()
    {
        _beforeRead = q =>
        {
            if (q?.EntityName == "sprk_ipfamily")
                throw new TimeoutException("scripted");
        };

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Code.Should().Be("ip_renewal.unavailable");
        _transactions.Should().BeEmpty();
    }
}
