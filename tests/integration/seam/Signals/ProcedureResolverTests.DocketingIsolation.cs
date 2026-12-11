using FluentAssertions;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Procedures;
using Sprk.Bff.Api.Services.Finance.Resolution;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Signals.Billing;

/// <summary>
/// spaarke-rules-engine-r1 task 302 (B2 of the 009 reader inventory): the Procedure resolver never applies a Docketing rule set or a
/// Docketing policy, even one that names a Billing Procedure or sits in a Billing Procedure's set. A partial part of the harness in
/// <c>tests/unit/Sprk.Bff.Api.Tests/Services/Signals/Billing/ProcedureResolverTests.cs</c>.
/// </summary>
public sealed partial class ProcedureResolverTests
{
    [Fact]
    public async Task Resolution_NeverAppliesADocketingSetOrPolicy_EvenOneNamingABillingProcedure()
    {
        var (procedure, version, _, _) = Simple("ALL-1");

        // Adversarial: a Docketing set that names the Billing Procedure, with a rule published under its version.
        var docketingSet = Guid.NewGuid();
        _world.Add(RuleSet, docketingSet,
            ("sprk_procedure", Ref(ProcedureEntity.Entity, procedure)), (RuleDomains.PolicyDomainColumn, Option(RuleDomains.PolicyDomainDocketing)),
            ("sprk_scope", Option(100000004)), ("statecode", Option(0)));
        AddRuleVersion(DocketingRule(docketingSet, "DK-SET-RULE"), version, Jan1);
        // A Docketing policy inside the Billing Procedure's own set.
        AddRuleVersion(DocketingRule(_setOf[procedure], "DK-SETTINGS"), version, Jan1);

        (await CodesOn(CoreRecordKind.Matter, M, F, Feb1)).Should().Equal("ALL-1");
    }

    private Guid DocketingRule(Guid set, string code)
    {
        var id = Guid.NewGuid();
        _world.Add(Policy, id,
            ("sprk_policycode", code), ("sprk_ruleset", Ref(RuleSet, set)), ("sprk_enabled", true), ("statecode", Option(0)),
            (RuleDomains.PolicyDomainColumn, Option(RuleDomains.PolicyDomainDocketing)));
        return id;
    }
}
