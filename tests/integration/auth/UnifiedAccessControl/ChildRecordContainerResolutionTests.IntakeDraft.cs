using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Xunit;

namespace Sprk.Bff.Api.Tests.AccessControl;

/// <summary>
/// spaarke-intake-pipeline-r1 (Front Door draft): the premise the NDA harness's output-container check rests on, pinned against the
/// REAL <see cref="RecordContainerResolver"/>. A Front Door draft is a <c>sprk_document</c> whose only filing link is
/// <c>sprk_relatedservicerequest</c> (the requester-content gate requires it). The resolver HOLDS that column on a document (a
/// service request is core and carries no copy to compare), so the draft's own decision is <c>container_ancestor_unverifiable</c>,
/// while the REQUEST's own decision resolves. The harness excuses the draft's refusal on exactly that shape
/// (<c>NdaIntakeHarnessSeamTests</c>); if the resolver ever stops holding it, the excuse is dead code and this test says so.
/// </summary>
public partial class ChildRecordContainerResolutionTests
{
    private static readonly Guid FrontDoorRequestId = Guid.Parse("01500000-0000-4000-8000-0000000000e1");

    [Fact(DisplayName = "Intake: a document whose only filing link is sprk_relatedservicerequest is HELD (container_ancestor_unverifiable, 409)")]
    public async Task Document_FiledOnlyOnAServiceRequest_IsHeldUnverifiable()
    {
        var world = new World()
            .WithRow("sprk_document", ChildId, lookups: [("sprk_relatedservicerequest", "sprk_servicerequest", FrontDoorRequestId)])
            .WithRow("sprk_servicerequest", FrontDoorRequestId)
            .WithBusinessUnit(BusinessUnitContainer);

        var act = async () => await world.Resolver().ResolveForRecordAsync("sprk_document", ChildId);

        var refusal = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refusal.Code.Should().Be(RecordContainerResolver.AncestorUnverifiableCode).And.Be("container_ancestor_unverifiable");
        refusal.StatusCode.Should().Be(409);
    }

    [Fact(DisplayName = "Intake: the REQUEST the draft is filed on resolves on its own (its business unit's container)")]
    public async Task IntakeRequest_WithNoRoot_ResolvesItsBusinessUnitContainer()
    {
        var world = new World()
            .WithRow("sprk_servicerequest", FrontDoorRequestId)
            .WithBusinessUnit(BusinessUnitContainer);

        var decision = await world.Resolver().ResolveForRecordAsync("sprk_servicerequest", FrontDoorRequestId);

        decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedFallback);
        decision.ContainerId.Should().Be(BusinessUnitContainer);
    }

    [Fact(DisplayName = "Intake: a request regarding a SECURE matter resolves to the matter's own container — the secure ancestry the draft's excuse leaves to the request")]
    public async Task IntakeRequest_RegardingASecureMatter_ResolvesTheMattersContainer()
    {
        var world = new World()
            .WithRow("sprk_servicerequest", FrontDoorRequestId, lookups: [("sprk_regardingmatter", "sprk_matter", MatterId)])
            .WithRoot("sprk_matter", MatterId, isSecure: true, RootContainer)
            .WithBusinessUnit(BusinessUnitContainer);

        var decision = await world.Resolver().ResolveForRecordAsync("sprk_servicerequest", FrontDoorRequestId);

        decision.Outcome.Should().Be(ContainerDecisionOutcome.ResolvedSecure);
        decision.ContainerId.Should().Be(RootContainer);
    }
}
