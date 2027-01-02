using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064a (uac-r2 O-2, rules-engine R1): the ONE keyed-id helper of a renewal decision's Decision Record. Every caller
/// (W5's closure check today; rules task 410's keyed entry, W5's standing path and the will-lapse sweep 064f as they land) computes the same id
/// through <see cref="IpRenewalDecisionKey"/>; <c>IpRenewalDecisionKeyGuardTests</c> keeps the format strings in that one file.
/// </summary>
public sealed class IpRenewalDecisionKeyTests
{
    private static readonly Guid Renewal = Guid.Parse("06400000-0000-4000-8000-000000000041");

    private static readonly DateTime PriorOn = new(2026, 5, 3, 8, 15, 42, DateTimeKind.Utc);

    [Fact]
    public void TheKeys_AreTheAgreedFormats_WithTwoPrefixes_AndTheTransitionFromThePriorDecision()
    {
        IpRenewalDecisionKey.EngineKeyOf(Renewal, null, null, IpRenewalDecisionKey.Abandon)
            .Should().Be("rules-renewal-dr-sprk_iprenewal-06400000-0000-4000-8000-000000000041-NONE-0-ABANDON");
        IpRenewalDecisionKey.EngineKeyOf(Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn, IpRenewalDecisionKey.Abandon)
            .Should().Be("rules-renewal-dr-sprk_iprenewal-06400000-0000-4000-8000-000000000041-PAY-20260503T081542Z-ABANDON");
        IpRenewalDecisionKey.StandingKeyOf(Renewal, null, null, IpRenewalDecisionKey.DoNotRenew)
            .Should().Be("ip-renewal-dr-sprk_iprenewal-06400000-0000-4000-8000-000000000041-NONE-0-DO_NOT_RENEW");
        IpRenewalDecisionKey.StandingKeyOf(Renewal, IpRenewalDecisionRules.DecisionHold, PriorOn, IpRenewalDecisionKey.PayAuto)
            .Should().Be("ip-renewal-dr-sprk_iprenewal-06400000-0000-4000-8000-000000000041-HOLD-20260503T081542Z-PAY_AUTO");
        IpRenewalDecisionKey.StandingKeyOf(Renewal, IpRenewalDecisionRules.DecisionUndecided, null, IpRenewalDecisionKey.PayAuto)
            .Should().EndWith("-NONE-0-PAY_AUTO", "Undecided is no prior decision");
        IpRenewalDecisionKey.StandingKeyOf(Renewal, 7, null, IpRenewalDecisionKey.PayAuto).Should().EndWith("-OPT7-0-PAY_AUTO");
    }

    [Fact]
    public void TheStamp_IsTheStoredSecond_InUtc_WhateverTheKindOrTheSubSecond()
    {
        var local = PriorOn.AddMilliseconds(999).ToLocalTime();
        var unspecified = DateTime.SpecifyKind(PriorOn.AddTicks(1), DateTimeKind.Unspecified);

        IpRenewalDecisionKey.EngineKeyOf(Renewal, IpRenewalDecisionRules.DecisionPay, local, IpRenewalDecisionKey.Hold)
            .Should().Be(IpRenewalDecisionKey.EngineKeyOf(Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn, IpRenewalDecisionKey.Hold));
        IpRenewalDecisionKey.EngineKeyOf(Renewal, IpRenewalDecisionRules.DecisionPay, unspecified, IpRenewalDecisionKey.Hold)
            .Should().Be(IpRenewalDecisionKey.EngineKeyOf(Renewal, IpRenewalDecisionRules.DecisionPay, PriorOn, IpRenewalDecisionKey.Hold));
        IpRenewalDecisionKey.ToStoredSecond(PriorOn.AddMilliseconds(999)).Should().Be(PriorOn);
    }

    /// <summary>The text of an outcome in the facts of a record. An option that is not known is named as the number it is.</summary>
    [Theory]
    [InlineData(null, "NONE")]
    [InlineData(100000000L, "PAID")]
    [InlineData(100000003L, "ABANDONED")]
    [InlineData(100000006L, "NOT_PAID")]
    [InlineData(100000007L, "OPT100000007")]
    public void TheTextOfAnOutcome_IsItsCode(long? outcome, string text) => IpRenewalDecisionKey.OutcomeText(outcome).Should().Be(text);

    public static TheoryData<long?, DateTime?> Priors() => new()
    {
        { null, null },
        { IpRenewalDecisionRules.DecisionUndecided, null },
        { IpRenewalDecisionRules.DecisionHold, PriorOn },
        { IpRenewalDecisionRules.DecisionPay, PriorOn.AddMilliseconds(999) },
        { IpRenewalDecisionRules.DecisionAbandon, PriorOn },
        { 7L, PriorOn },
    };

    /// <summary>uac-r2's check of 5785d7d1fd (K): one helper writes the facts and rebuilds the key from them; facts -> key -> id round-trips
    /// for engine and standing records, whatever the two stamp formats.</summary>
    [Theory]
    [MemberData(nameof(Priors))]
    public void TheFacts_RebuildTheKey_ForEngineAndStandingRecords(long? prior, DateTime? priorOn)
    {
        var priorFact = IpRenewalDecisionKey.PriorText(prior);
        var onFact = IpRenewalDecisionKey.PriorDecidedOnFact(priorOn);

        foreach (var decision in IpRenewalDecisionKey.UserDecisions)
        {
            IpRenewalDecisionKey.EngineRecordIdOfFacts(Renewal, priorFact, onFact, decision)
                .Should().Be(IpRenewalDecisionKey.EngineRecordIdOf(Renewal, prior, priorOn, decision));
        }

        foreach (var decision in IpRenewalDecisionKey.StandingDecisions)
        {
            IpRenewalDecisionKey.StandingRecordIdOfFacts(Renewal, priorFact, onFact, decision)
                .Should().Be(IpRenewalDecisionKey.StandingRecordIdOf(Renewal, prior, priorOn, decision));
        }
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("pay", null)]
    [InlineData("OPT", null)]
    [InlineData("OPTx", null)]
    [InlineData("PAY", "20260503T081542Z")]
    [InlineData("PAY", "2026-05-03T08:15:42.123Z")]
    [InlineData("PAY", "2026-05-03 08:15:42")]
    public void UnreadableFacts_RebuildNoId(string? priorFact, string? onFact)
    {
        IpRenewalDecisionKey.EngineRecordIdOfFacts(Renewal, priorFact, onFact, IpRenewalDecisionKey.Pay).Should().BeNull();
        IpRenewalDecisionKey.StandingRecordIdOfFacts(Renewal, priorFact, onFact, IpRenewalDecisionKey.PayAuto).Should().BeNull();
    }

    [Fact]
    public void TheFactStamp_IsIsoToTheSecond()
    {
        IpRenewalDecisionKey.PriorDecidedOnFact(PriorOn.AddMilliseconds(999)).Should().Be("2026-05-03T08:15:42Z");
        IpRenewalDecisionKey.PriorDecidedOnFact(null).Should().BeNull();
    }

    [Fact]
    public void TheRecordId_IsTheKeyedEntriesDerivation_OfTheKeysHash()
    {
        var text = IpRenewalDecisionKey.EngineKeyOf(Renewal, null, null, IpRenewalDecisionKey.Pay);
        var keyId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));

        IpRenewalDecisionKey.KeyIdOf(text).Should().Be(keyId);
        IpRenewalDecisionKey.EngineRecordIdOf(Renewal, null, null, IpRenewalDecisionKey.Pay).Should().Be(DecisionRecordWriter.DecisionRecordIdOf(keyId));
    }

    [Fact]
    public void EveryDecisionOfEveryRenewal_AndEveryTransition_HasItsOwnId_AndThePrefixesNeverCollide()
    {
        var other = Guid.Parse("06400000-0000-4000-8000-000000000042");
        (long?, DateTime?)[] priors = [(null, null), (IpRenewalDecisionRules.DecisionPay, PriorOn), (IpRenewalDecisionRules.DecisionPay, PriorOn.AddSeconds(1))];
        var ids = new[] { Renewal, other }.SelectMany(r => priors.SelectMany(p =>
                IpRenewalDecisionKey.UserDecisions.Select(d => IpRenewalDecisionKey.EngineRecordIdOf(r, p.Item1, p.Item2, d))
                    .Concat(IpRenewalDecisionKey.StandingDecisions.Select(d => IpRenewalDecisionKey.StandingRecordIdOf(r, p.Item1, p.Item2, d)))))
            .ToList();

        ids.Should().OnlyHaveUniqueItems().And.HaveCount(30);
    }

    [Theory]
    [InlineData("PAY_AUTO")]
    [InlineData("DO_NOT_RENEW")]
    [InlineData("pay")]
    [InlineData("")]
    public void TheEngineKey_TakesOnlyAUsersDecision(string decision) =>
        FluentActions.Invoking(() => IpRenewalDecisionKey.EngineKeyOf(Renewal, null, null, decision)).Should().Throw<ArgumentOutOfRangeException>();

    [Theory]
    [InlineData("PAY")]
    [InlineData("ABANDON")]
    [InlineData("HOLD")]
    public void TheStandingKey_TakesOnlyAStandingDecision(string decision) =>
        FluentActions.Invoking(() => IpRenewalDecisionKey.StandingKeyOf(Renewal, null, null, decision)).Should().Throw<ArgumentOutOfRangeException>();

    [Fact]
    public void AWithdrawalsKey_IsItsOwn_NamesTheDecisionItTakesBack_AndIsRebuiltFromItsFacts()
    {
        IpRenewalDecisionKey.WithdrawalKeyOf(Renewal, IpRenewalDecisionRules.DecisionAbandon, PriorOn).Should()
            .Be($"ip-renewal-withdraw-dr-sprk_iprenewal-{Renewal:D}-ABANDON-20260503T081542Z");

        var ids = new[] { IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.DecisionAbandon }
            .SelectMany(d => new[] { PriorOn, PriorOn.AddSeconds(1) }.Select(on => IpRenewalDecisionKey.WithdrawalRecordIdOf(Renewal, d, on)))
            .Concat(IpRenewalDecisionKey.StandingDecisions.Select(d => IpRenewalDecisionKey.StandingRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionAbandon, PriorOn, d)));
        ids.Should().OnlyHaveUniqueItems().And.HaveCount(6);

        IpRenewalDecisionKey.WithdrawalRecordIdOfFacts(Renewal, "ABANDON", IpRenewalDecisionKey.PriorDecidedOnFact(PriorOn))
            .Should().Be(IpRenewalDecisionKey.WithdrawalRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionAbandon, PriorOn));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(IpRenewalDecisionRules.DecisionUndecided)]
    [InlineData(IpRenewalDecisionRules.DecisionHold)]
    public void AWithdrawalsKey_TakesOnlyADecisionThatAStandingInstructionMakes(long? decision) =>
        FluentActions.Invoking(() => IpRenewalDecisionKey.WithdrawalKeyOf(Renewal, decision, PriorOn)).Should().Throw<ArgumentOutOfRangeException>();

    [Fact]
    public void W5sRecordCheck_AcceptsOnlyTheHelpersId_FromTheRowsPriorState()
    {
        var right = Guid.Parse("06400000-0000-4000-8000-0000000000a1");
        var row = new IpRenewalDecisionRow { Id = Renewal, RightId = right, Decision = IpRenewalDecisionRules.DecisionHold, DecidedOn = PriorOn };
        var helperId = IpRenewalDecisionKey.EngineRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionHold, PriorOn, IpRenewalDecisionKey.Pay);
        IpRenewalDecisionRecordFacts RecordAt(Guid id) => new(id, true, right, IpRenewalDecisionKey.EngineActionCodeOf("PAY"), Guid.NewGuid());

        var ok = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay, helperId, null, DateTimeOffset.UnixEpoch);
        IpRenewalDecisionRules.RecordProblem(ok, row, RecordAt(helperId), right).Should().BeNull();

        // The same key text hashed some other way (no "decision-record-id:" derivation) is not the record's id.
        var handMade = IpRenewalDecisionKey.KeyIdOf(IpRenewalDecisionKey.EngineKeyOf(Renewal, IpRenewalDecisionRules.DecisionHold, PriorOn, IpRenewalDecisionKey.Pay));
        var bad = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay, handMade, null, DateTimeOffset.UnixEpoch);
        IpRenewalDecisionRules.RecordProblem(bad, row, RecordAt(handMade), right).Should().Be(IpRenewalDecisionRules.DecisionRecordInvalidCode);

        // A record keyed on another transition (the Pay before the Hold) is not this one's.
        var stale = IpRenewalDecisionKey.EngineRecordIdOf(Renewal, null, null, IpRenewalDecisionKey.Pay);
        var old = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay, stale, null, DateTimeOffset.UnixEpoch);
        IpRenewalDecisionRules.RecordProblem(old, row, RecordAt(stale), right).Should().Be(IpRenewalDecisionRules.DecisionRecordInvalidCode);
    }
}
