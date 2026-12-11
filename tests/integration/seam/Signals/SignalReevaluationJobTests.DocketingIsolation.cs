using FluentAssertions;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// spaarke-rules-engine-r1 task 302 (S3 of the 009 reader inventory): a re-evaluate-now of a Docketing policy is refused before any read
/// or write, even when its version would compile. A partial part of the harness in <c>tests/unit/domain/Signals/SignalReevaluationJobTests.cs</c>;
/// see <c>DocketingReaderIsolationSeamTests</c> for where every reader is proved.
/// </summary>
public partial class SignalReevaluationJobTests
{
    [Fact]
    public async Task ReevaluatePolicy_DocketingDomainPolicyId_IsRefused_BeforeAnyEvaluation()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        SetDomain(h, PolicyCode, RuleDomains.PolicyDomainDocketing);

        var act = () => h.Job.ReevaluatePolicyAsync(h.Sysadmin.PolicyIdOf(PolicyCode));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not an Ontology policy*");
        h.Org.CreatedPayloads.Should().BeEmpty();
    }
}
