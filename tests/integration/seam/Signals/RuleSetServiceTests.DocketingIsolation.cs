using FluentAssertions;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Finance;

/// <summary>
/// spaarke-rules-engine-r1 task 302 (B4 of the 009 reader inventory): the billing rule-set list never shows a Docketing release-manifest
/// set and never counts a Docketing policy as a rule of a Billing set. A partial part of the harness in
/// <c>tests/unit/Sprk.Bff.Api.Tests/Services/Finance/RuleSetServiceTests.cs</c>; opening a Docketing set (404) is its existing
/// <c>Get_ARuleSetOfAnotherDomain_IsNotFound</c>.
/// </summary>
public sealed partial class RuleSetServiceTests
{
    [Fact]
    public async Task List_NeverReturnsADocketingReleaseSet_OrCountsADocketingPolicy()
    {
        var h = new Harness();
        var billing = h.RuleSet(RuleSetService.RuleSetPublished);
        var release = h.RuleSet(RuleSetService.RuleSetPublished, scope: 100000004, domain: RuleDomains.PolicyDomainDocketing);
        h.Rule(billing, "BILL-A");
        h.Rule(billing, "DK-SETTINGS", domain: RuleDomains.PolicyDomainDocketing);
        h.Rule(release, "DK-RELEASE-RULE", domain: RuleDomains.PolicyDomainDocketing);

        var outcome = await h.Service().ListAsync(default);

        outcome.Value!.Select(s => s.Id).Should().Equal(billing);
        outcome.Value!.Single().RuleCount.Should().Be(1, "a Docketing policy pointing at a billing rule set is not a rule of it");
    }
}
