using FluentAssertions;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Procedures;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Finance.Procedures;

/// <summary>
/// spaarke-rules-engine-r1 task 302 (B8 of the 009 reader inventory): a record-level change of a Docketing policy is the uniform "rule
/// not found" and writes no <c>sprk_procedureassignment</c> row (L-1). A partial part of the harness in
/// <c>tests/unit/Sprk.Bff.Api.Tests/Services/Finance/Procedures/ProcedureAssignmentServiceTests.cs</c>.
/// </summary>
public sealed partial class ProcedureAssignmentServiceTests
{
    [Theory]
    [InlineData(100000004, RuleDomains.PolicyDomainDocketing)] // the Official release-manifest set
    [InlineData((int)RuleSetScope.ClientDefault, RuleDomains.PolicyDomainDocketing)] // a client-default-scoped Docketing set: only the domain refuses it
    [InlineData((int)RuleSetScope.ClientDefault, RuleDomains.PolicyDomainBilling)] // the settings policy placed in a Billing set: only the policy's own domain refuses it
    public async Task Change_ADocketingPolicy_IsRuleNotFound_AndWritesNoOverrideRow(int scope, int setDomain)
    {
        var w = new World();
        var set = w.H.RuleSet(RuleSetService.RuleSetPublished, scope: scope, domain: setDomain);
        var policy = w.H.Rule(set, "DK-SETTINGS", ProposalState.Accepted, current: true, domain: RuleDomains.PolicyDomainDocketing).Policy;

        var outcome = await w.Service().ChangeRuleAsync(Matter, MatterId, Change(policy), CallerOid, CallerUserId, Token, default);

        outcome.Kind.Should().Be(RuleSetOutcomeKind.Refused, outcome.Detail);
        outcome.StatusCode.Should().Be(404);
        outcome.ErrorCode.Should().Be(ProcedureAssignmentService.CodeRuleNotFound);
        w.Rows.Should().BeEmpty();
    }
}
