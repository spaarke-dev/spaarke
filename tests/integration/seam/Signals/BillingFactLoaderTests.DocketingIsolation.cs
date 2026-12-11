using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Signals.Billing;

/// <summary>
/// spaarke-rules-engine-r1 task 302 (B1 of the 009 reader inventory): the billing fact loader's legacy-rule read never loads a Docketing
/// release-manifest set nor a Docketing policy, even one placed in a Billing rule set. A partial part of the harness in
/// <c>tests/unit/Sprk.Bff.Api.Tests/Services/Signals/Billing/BillingFactLoaderTests.cs</c>.
/// </summary>
public partial class BillingFactLoaderTests
{
    [Fact]
    public async Task Rules_NeverIncludeADocketingReleaseSet_OrADocketingPolicyInABillingSet()
    {
        const string body = """{"type":"TimeIncrement","incrementHours":0.5}""";
        var billingSet = RuleSet(RuleSetScope.ClientDefault);
        Policy(billingSet, "CD", RuleType.TimeIncrement, body);

        // The Official release-manifest row (scope 100000004, domain Docketing), with a policy under it.
        var release = RuleSet((RuleSetScope)100000004, domain: RuleDomains.PolicyDomainDocketing);
        DocketingPolicy(release, "DK-RELEASE-RULE");
        // A Client-default-scoped Docketing set, so only the domain can exclude it.
        DocketingPolicy(RuleSet(RuleSetScope.ClientDefault, domain: RuleDomains.PolicyDomainDocketing), "DK-CD");
        // The settings policy placed (wrongly) in the Billing set: only the policy's own domain can exclude it.
        DocketingPolicy(billingSet, "DK-SETTINGS");

        var loaded = await Loader().LoadAsync(Request(null), CancellationToken.None);

        loaded.Rules.Select(r => r.PolicyCode).Should().Equal("CD");
    }

    private void DocketingPolicy(Guid ruleSet, string code)
    {
        var policy = Guid.NewGuid();
        var version = Version(policy, 1, RuleType.DocketingSettings, "{}", RulesFrom, null);
        _world.Add("sprk_policy", policy,
            (RuleDomains.PolicyDomainColumn, new OptionSetValue(RuleDomains.PolicyDomainDocketing)), ("sprk_ruleset", Ref("sprk_ruleset", ruleSet)),
            ("sprk_enabled", true), ("statecode", new OptionSetValue(0)), ("sprk_policycode", code),
            ("sprk_currentversion", Ref("sprk_policyversion", version)));
    }
}
