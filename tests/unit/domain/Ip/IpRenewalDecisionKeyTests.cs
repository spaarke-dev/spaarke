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
    public void W5sRecordCheck_AcceptsOnlyTheHelpersId_FromTheRowsPriorState()
    {
        var writer = Guid.Parse("06400000-0000-4000-8000-0000000000aa");
        var right = Guid.Parse("06400000-0000-4000-8000-0000000000a1");
        var row = new IpRenewalDecisionRow { Id = Renewal, RightId = right, Decision = IpRenewalDecisionRules.DecisionHold, DecidedOn = PriorOn };
        var helperId = IpRenewalDecisionKey.EngineRecordIdOf(Renewal, IpRenewalDecisionRules.DecisionHold, PriorOn, IpRenewalDecisionKey.Pay);
        IpRenewalDecisionRecordFacts RecordAt(Guid id) => new(id, writer, null, right, IpRenewalDecisionKey.EngineActionCodeOf("PAY"), Guid.NewGuid());

        var ok = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay, helperId, null, DateTimeOffset.UnixEpoch);
        IpRenewalDecisionRules.RecordProblem(ok, row, RecordAt(helperId), right, writer).Should().BeNull();

        // The same key text hashed some other way (no "decision-record-id:" derivation) is not the record's id.
        var handMade = IpRenewalDecisionKey.KeyIdOf(IpRenewalDecisionKey.EngineKeyOf(Renewal, IpRenewalDecisionRules.DecisionHold, PriorOn, IpRenewalDecisionKey.Pay));
        var bad = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay, handMade, null, DateTimeOffset.UnixEpoch);
        IpRenewalDecisionRules.RecordProblem(bad, row, RecordAt(handMade), right, writer).Should().Be(IpRenewalDecisionRules.DecisionRecordInvalidCode);

        // A record keyed on another transition (the Pay before the Hold) is not this one's.
        var stale = IpRenewalDecisionKey.EngineRecordIdOf(Renewal, null, null, IpRenewalDecisionKey.Pay);
        var old = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay, stale, null, DateTimeOffset.UnixEpoch);
        IpRenewalDecisionRules.RecordProblem(old, row, RecordAt(stale), right, writer).Should().Be(IpRenewalDecisionRules.DecisionRecordInvalidCode);
    }
}
