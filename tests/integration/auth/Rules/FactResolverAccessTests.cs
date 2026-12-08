using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// Record security of the fact read (spaarke-rules-engine-r1 task 400; ADR-003; unified-access-control-r2 conditions of 2026-12-08, sections 1
/// and 4): a right the caller cannot read is "not found" and leaks nothing. The IP facts service is a fake that denies the user caller for
/// walled rights and lets a background run read them.
/// </summary>
public sealed class FactResolverAccessTests
{
    private const string Fixture = "pct-family-us-national-phase";

    private static readonly Guid WalledRight = RulesFactTestSupport.RightIdOf(Fixture);
    private static readonly Guid OpenRight = RulesFactTestSupport.RightIdOf("trademark-us-application");

    private static FakeIpFactSource IpWithWalledRight()
    {
        var ip = new FakeIpFactSource()
            .Serve(WalledRight, RulesFactTestSupport.Document(Fixture))
            .Serve(OpenRight, RulesFactTestSupport.Document("trademark-us-application"));
        ip.Walled.Add(WalledRight);
        return ip;
    }

    private static IpFactResolver Resolver(FakeIpFactSource ip) => new(ip, NullLogger<IpFactResolver>.Instance);

    [Fact]
    public async Task Resolve_UserWhoCannotReadTheRight_GetsNotFoundWithNoSnapshot()
    {
        var result = await Resolver(IpWithWalledRight()).ResolveAsync(RulesFactTestSupport.Request(WalledRight, RulesFactTestSupport.User()));

        result.Status.Should().Be(FactResolutionStatus.NotFound);
        result.Snapshot.Should().BeNull("no partial facts and no nulled facts: an unreadable right is omitted entirely");
    }

    [Fact]
    public async Task Resolve_ForbiddenAndNonexistentRight_AreTheSameResultSoNothingSignalsExistence()
    {
        var resolver = Resolver(IpWithWalledRight());

        var forbidden = await resolver.ResolveAsync(RulesFactTestSupport.Request(WalledRight));
        var nonexistent = await resolver.ResolveAsync(RulesFactTestSupport.Request(Guid.NewGuid()));

        forbidden.Should().BeSameAs(nonexistent);
    }

    [Fact]
    public async Task Resolve_UserCanReadOtherRights_StillGetsThem()
    {
        var result = await Resolver(IpWithWalledRight()).ResolveAsync(RulesFactTestSupport.Request(OpenRight, RulesFactTestSupport.User()));

        result.Status.Should().Be(FactResolutionStatus.Resolved);
        result.Snapshot!.RightId.Should().Be(OpenRight);
    }

    [Fact]
    public async Task Resolve_BackgroundRunReadsTheWalledRight_BecauseItRunsAsTheManagedIdentity()
    {
        var result = await Resolver(IpWithWalledRight()).ResolveAsync(RulesFactTestSupport.Request(WalledRight, FactCaller.ForBackgroundRun()));

        result.Status.Should().Be(FactResolutionStatus.Resolved);
        result.Snapshot!.RightId.Should().Be(WalledRight);
    }

    [Fact]
    public async Task Resolve_UserDenied_TheCallerIdentityReachesTheSourceUnchangedAndIsNeverUpgraded()
    {
        var ip = IpWithWalledRight();
        var user = RulesFactTestSupport.User("user-c");

        await Resolver(ip).ResolveAsync(RulesFactTestSupport.Request(WalledRight, user));

        ip.Calls.Should().ContainSingle();
        ip.Calls[0].Caller.Should().BeSameAs(user);
        ip.Calls[0].Caller.Kind.Should().Be(FactCallerKind.User);
    }

    [Fact]
    public async Task Selector_IpAdapterOnAndUserDenied_DoesNotFallBackToTheFixtureFactsOfTheSameRight()
    {
        var fixtureHasIt = await new FixtureFactResolver(RulesFactTestSupport.Options())
            .ResolveAsync(RulesFactTestSupport.Request(WalledRight));
        fixtureHasIt.Status.Should().Be(FactResolutionStatus.Resolved, "the fixture folder holds this right, so a fallback would be visible");
        var selector = new FactResolverSelector(RulesFactTestSupport.Options(ipAdapterEnabled: true), Resolver(IpWithWalledRight()), new FixtureFactResolver(RulesFactTestSupport.Options()));

        var result = await selector.ResolveAsync(RulesFactTestSupport.Request(WalledRight, RulesFactTestSupport.User()));

        result.Should().BeSameAs(FactResolution.NotFound);
    }

    [Fact]
    public async Task Resolve_SourceAnswersAnotherRightsDocument_IsNotFoundAndHandsOnNoFacts()
    {
        var ip = new FakeIpFactSource().Serve(OpenRight, RulesFactTestSupport.Document(Fixture));

        var result = await Resolver(ip).ResolveAsync(RulesFactTestSupport.Request(OpenRight, FactCaller.ForBackgroundRun()));

        result.Should().BeSameAs(FactResolution.NotFound);
    }

}
