using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;
using PushHost = Sprk.Bff.Api.Tests.Api.FieldMappings.FieldMappingPushAuthorizationContractTests.PushHost;

namespace Sprk.Bff.Api.Tests.Api.FieldMappings;

/// <summary>A push, or a preview, whose rules target a message column of a communication is refused whole with the code.</summary>
public partial class FieldMappingPushFamilyContractTests
{
    [Theory]
    [InlineData("sprk_subject", false)]
    [InlineData("sprk_subject", true)]
    [InlineData("SPRK_From", false)]
    [InlineData("sprk_body", true)]
    public async Task ARuleOnACommunicationsMessageColumn_IsRefusedWhole_OnThePushAndThePreview(string target, bool preview)
    {
        await using var world = await CommunicationsAsync(PushHost.Rule(Column, 0, "sprk_name", 0), PushHost.Rule(Column, 0, target, 0));

        var response = await PushToCommunicationsAsync(world, preview);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        var problem = JsonNode.Parse(body)!;
        problem["reasonCode"]!.GetValue<string>().Should().Be(RecordTableRules.MessageServicesOnlyReasonCode);
        problem["detail"]!.GetValue<string>().Should().StartWith("Nothing was updated:").And.Contain("email.draft");
        world.Host.Writes.Should().BeEmpty("the other rule's column is not written either");
    }

    [Theory]
    [InlineData("sprk_name")]
    [InlineData("sprk_triagepriority")]
    public async Task ARuleOnAnotherColumnOfACommunication_IsPushed(string target)
    {
        await using var world = await CommunicationsAsync(PushHost.Rule(Column, 0, target, 0));

        var response = await PushToCommunicationsAsync(world, preview: false);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        world.Host.Writes.Should().ContainSingle().Which.Payload.Should().ContainKey(target);
    }

    private static Task<World> CommunicationsAsync(params FieldMappingRuleEntity[] rules) => World.StartAsync(
        writable: [ChildA], target: "sprk_communication", targetSet: "sprk_communications", rules: rules);

    private static Task<HttpResponseMessage> PushToCommunicationsAsync(World world, bool preview) => world.PostAsync(new
    {
        sourceEntity = "sprk_matter",
        sourceRecordId = MatterId,
        targetEntity = "sprk_communication",
        preview,
        childIds = new[] { ChildA },
    });
}
