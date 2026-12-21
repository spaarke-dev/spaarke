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

    [Fact]
    public void TheKeys_AreTheAgreedFormats_WithTwoPrefixes()
    {
        IpRenewalDecisionKey.EngineKeyOf(Renewal, IpRenewalDecisionKey.Abandon)
            .Should().Be("rules-renewal-dr-sprk_iprenewal-06400000-0000-4000-8000-000000000041-ABANDON");
        IpRenewalDecisionKey.StandingKeyOf(Renewal, IpRenewalDecisionKey.DoNotRenew)
            .Should().Be("ip-renewal-dr-sprk_iprenewal-06400000-0000-4000-8000-000000000041-DO_NOT_RENEW");
    }

    [Fact]
    public void TheRecordId_IsTheKeyedEntriesDerivation_OfTheKeysHash()
    {
        var text = IpRenewalDecisionKey.EngineKeyOf(Renewal, IpRenewalDecisionKey.Pay);
        var keyId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));

        IpRenewalDecisionKey.KeyIdOf(text).Should().Be(keyId);
        IpRenewalDecisionKey.EngineRecordIdOf(Renewal, IpRenewalDecisionKey.Pay).Should().Be(DecisionRecordWriter.DecisionRecordIdOf(keyId));
    }

    [Fact]
    public void EveryDecisionOfEveryRenewal_HasItsOwnId_AndThePrefixesNeverCollide()
    {
        var other = Guid.Parse("06400000-0000-4000-8000-000000000042");
        var ids = new[] { Renewal, other }.SelectMany(r =>
                IpRenewalDecisionKey.UserDecisions.Select(d => IpRenewalDecisionKey.EngineRecordIdOf(r, d))
                    .Concat(IpRenewalDecisionKey.StandingDecisions.Select(d => IpRenewalDecisionKey.StandingRecordIdOf(r, d))))
            .ToList();

        ids.Should().OnlyHaveUniqueItems().And.HaveCount(10);
    }

    [Theory]
    [InlineData("PAY_AUTO")]
    [InlineData("DO_NOT_RENEW")]
    [InlineData("pay")]
    [InlineData("")]
    public void TheEngineKey_TakesOnlyAUsersDecision(string decision) =>
        FluentActions.Invoking(() => IpRenewalDecisionKey.EngineKeyOf(Renewal, decision)).Should().Throw<ArgumentOutOfRangeException>();

    [Theory]
    [InlineData("PAY")]
    [InlineData("ABANDON")]
    [InlineData("HOLD")]
    public void TheStandingKey_TakesOnlyAStandingDecision(string decision) =>
        FluentActions.Invoking(() => IpRenewalDecisionKey.StandingKeyOf(Renewal, decision)).Should().Throw<ArgumentOutOfRangeException>();

    [Fact]
    public void W5sRecordCheck_AcceptsOnlyTheHelpersId()
    {
        var writer = Guid.Parse("06400000-0000-4000-8000-0000000000aa");
        var right = Guid.Parse("06400000-0000-4000-8000-0000000000a1");
        var helperId = IpRenewalDecisionKey.EngineRecordIdOf(Renewal, IpRenewalDecisionKey.Pay);
        IpRenewalDecisionRecordFacts RecordAt(Guid id) => new(id, writer, null, right, IpRenewalDecisionKey.EngineActionCodeOf("PAY"), Guid.NewGuid());

        var ok = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay, helperId, null, DateTimeOffset.UnixEpoch);
        IpRenewalDecisionRules.RecordProblem(ok, RecordAt(helperId), right, writer).Should().BeNull();

        // The same key text hashed some other way (no "decision-record-id:" derivation) is not the record's id.
        var handMade = IpRenewalDecisionKey.KeyIdOf(IpRenewalDecisionKey.EngineKeyOf(Renewal, IpRenewalDecisionKey.Pay));
        var bad = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay, handMade, null, DateTimeOffset.UnixEpoch);
        IpRenewalDecisionRules.RecordProblem(bad, RecordAt(handMade), right, writer).Should().Be(IpRenewalDecisionRules.DecisionRecordInvalidCode);
    }
}
