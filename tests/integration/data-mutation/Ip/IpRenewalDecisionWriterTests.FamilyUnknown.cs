using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a renewal decision needs the right's family. While the right names none, or the row it names is not found, W5's standing path decides
/// nothing, confirms nothing and takes nothing back (<c>ip_renewal.family_unknown</c>, retryable). A person's entries do not ask it. KEEP path:
/// tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private const string NoneNamed = "the right names no family";
    private const string RowNotFound = "the family's row is not found";

    private static readonly IpRenewalWriteResult FamilyUnknown = new(
        IpRenewalWriteOutcome.Unavailable, Renewal, "ip_renewal.family_unknown", IpRenewalPeriodStanding.Open);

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

    public static TheoryData<string, long?, long?> FamilyUnknownCases
    {
        get
        {
            var data = new TheoryData<string, long?, long?>();
            foreach (var how in new[] { NoneNamed, RowNotFound })
            {
                foreach (var scope in new long?[]
                         {
                             null, IpFactCodes.RenewalScopeEngineManaged, IpFactCodes.RenewalScopeMonitorOnly, IpFactCodes.RenewalScopeOff, 123456789,
                         })
                {
                    foreach (var instruction in new long?[] { null, PayAuto, DoNotRenew })
                        data.Add(how, scope, instruction);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(FamilyUnknownCases))]
    public async Task WhileTheFamilyIsNotKnown_NothingIsDecided_WhateverTheRightHolds(string how, long? scope, long? instruction)
    {
        Instruct(_rights[Right], instruction, scope: scope);
        LoseTheFamily(how);

        await IsRetryable(Standing, "ip_renewal.family_unknown");

        _standingRecords.Requests.Should().BeEmpty();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(Right.ToString()) && e.Message.Contains("ip_renewal.family_unknown"));
        Parts(await ReadStanding()).Should().Be((null, null, "ip_renewal.family_unknown"));
        _log.Messages.Should().NotContain(m => m.Contains(Family.ToString()));
    }

    /// <summary>A standing decision the row holds stays, whether the right's own instruction still says the same, says another, or ends the look-up.</summary>
    [Theory]
    [InlineData(NoneNamed, PayAuto, PayAuto, null)]
    [InlineData(NoneNamed, PayAuto, DoNotRenew, null)]
    [InlineData(NoneNamed, PayAuto, PayAuto, 0)]
    [InlineData(NoneNamed, DoNotRenew, DoNotRenew, null)]
    [InlineData(NoneNamed, DoNotRenew, DoNotRenew, 0)]
    [InlineData(RowNotFound, PayAuto, PayAuto, null)]
    [InlineData(RowNotFound, PayAuto, DoNotRenew, null)]
    [InlineData(RowNotFound, PayAuto, PayAuto, 0)]
    [InlineData(RowNotFound, DoNotRenew, DoNotRenew, null)]
    [InlineData(RowNotFound, DoNotRenew, DoNotRenew, 0)]
    public async Task WhileTheFamilyIsNotKnown_AStoredStandingDecisionStays(string how, long decided, long now, int? fromPeriod)
    {
        Instruct(_rights[Right], decided);
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Instruct(_rights[Right], now, fromPeriod, IpFactCodes.RenewalScopeEngineManaged);
        LoseTheFamily(how);
        var records = _standingRecords.Requests.Count;

        await IsRetryable(Standing, "ip_renewal.family_unknown");
        Parts(await ReadStanding()).Should().Be((null, null, "ip_renewal.family_unknown"));

        _standingRecords.Requests.Should().HaveCount(records);
    }

    /// <summary>The family is asked before the row is judged: a row that a person decided, or that is closed, is answered the same, and stays.</summary>
    [Theory]
    [InlineData(NoneNamed, false)]
    [InlineData(NoneNamed, true)]
    [InlineData(RowNotFound, false)]
    [InlineData(RowNotFound, true)]
    public async Task WhileTheFamilyIsNotKnown_ARowThatIsDecidedOrClosed_IsAnsweredTheSame(string how, bool closed)
    {
        Stored(closed ? IpFactCodes.OutcomePaid : null, IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser);
        Instruct(_rights[Right], DoNotRenew);
        LoseTheFamily(how);

        await IsRetryable(Standing, "ip_renewal.family_unknown");
        Parts(await ReadStanding()).Should().Be((null, null, "ip_renewal.family_unknown"));
    }

    [Theory]
    [InlineData(NoneNamed, PayAuto)]
    [InlineData(NoneNamed, DoNotRenew)]
    [InlineData(RowNotFound, PayAuto)]
    [InlineData(RowNotFound, DoNotRenew)]
    public async Task OnceTheFamilyIsKnown_TheNextHandOffDecidesOnce_AndAFurtherOneWritesNothing(string how, long instruction)
    {
        Instruct(_rights[Right], instruction);
        var putBack = LoseTheFamily(how);
        await IsRetryable(Standing, "ip_renewal.family_unknown");

        putBack();
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);

        _standingRecords.Creates.Should().Be(1);
        _records.Should().ContainSingle();
        _transactions.Should().ContainSingle();
    }

    [Fact]
    public async Task AFaultWhileTheFamilyIsRead_IsUnavailable_NotAnUnknownFamily()
    {
        Instruct(_rights[Right], PayAuto);
        _entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipfamily"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("scripted"));

        await IsRetryable(Standing, "ip_renewal.unavailable");
        Parts(await ReadStanding()).Should().Be((null, null, "ip_renewal.unavailable"));
    }

    [Fact]
    public async Task ARightThatIsNotThere_HasNoUnknownFamily()
    {
        (await Writer().StandingFactsAsync(Guid.NewGuid(), CancellationToken.None)).FamilyUnread.Should().BeFalse();
        (await Writer().StandingFactsAsync(Right, CancellationToken.None)).FamilyUnread.Should().BeFalse("its family is read");
        LoseTheFamily(NoneNamed);
        (await Writer().StandingFactsAsync(Right, CancellationToken.None)).FamilyUnread.Should().BeTrue();
    }

    // =====================================================================================
    // A person's entries do not ask for the family
    // =====================================================================================

    [Theory]
    [InlineData(NoneNamed)]
    [InlineData(RowNotFound)]
    public async Task APersonsDecision_IsWritten_WhileTheFamilyIsNotKnown(string how)
    {
        LoseTheFamily(how);

        Is(await Decide(IpRenewalDecisionKey.Hold), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
        Is(await Decide(IpRenewalDecisionKey.Abandon, SecretReason, at: At.AddDays(1)), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
        Is(await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(2)), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);

        _confirmation.Known.Add((Task4, Right, 4));
        Is(await Pay(), IpRenewalWriteOutcome.Written, IpRenewalDecisionRules.WrittenCode);
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaid);
    }

    /// <summary>The routes for a period closed by hand, from the person's request to the row: the family's row is never read, so its code cannot be their answer.</summary>
    [Theory]
    [InlineData(NoneNamed)]
    [InlineData(RowNotFound)]
    public async Task AChangeByHand_IsWritten_WhileTheFamilyIsNotKnown_AndNeverReadsTheFamily(string how)
    {
        LoseTheFamily(how);

        var statement = await AStatedMistake();
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaidOtherChannel);
        RefusalIn(await SendTrueOutcome(statement, Paid, seen: "1")).Code.Should().Be(IpErrorCodes.ChangeConflict, "a refusal is the row's own");
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, Paid));

        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaid);
        _steps.Should().Contain("read sprk_ipright").And.NotContain("read sprk_ipfamily");
        _log.Messages.Concat(_handLog.Messages).Should().NotContain(m => m.Contains("ip_renewal.family_unknown"));
    }
}
