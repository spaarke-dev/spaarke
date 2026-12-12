using System.Net;
using FluentAssertions;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// bff-performance-r1 task 002 (spec FR-08): the route call profile reports, for one request, the Dataverse, Graph and Service Bus
/// call counts and the table-metadata paths read more than once. These are the profile's own must-fire and must-not-fire controls:
/// a per-route budget test (task 003) is only as good as the profile that counts for it.
/// </summary>
public class RouteCallProfileTests
{
    private const string AccountMetadata = "EntityDefinitions(LogicalName='account')?$select=LogicalName";
    private const string ContactMetadata = "EntityDefinitions(LogicalName='contact')?$select=LogicalName";

    [Fact]
    public async Task OneRequest_ReportsDataverseGraphAndServiceBusCalls_ByBoundaryAndOperation()
    {
        var profile = new RouteCallProfile();
        var dataverse = profile.Wrap(Dataverse(), "caller (IDataverseUserClient)");
        using var graph = new HttpClient(new RouteCallProfile.GraphWire(profile, "graph", new OkHandler()));
        var queue = profile.JobQueue().Object;

        await dataverse.GetAsync(AccountMetadata, CancellationToken.None);
        await dataverse.GetAsync("sprk_matters?$top=1", CancellationToken.None);
        await graph.GetAsync("https://graph.microsoft.com/v1.0/drives/b!abc/root/children?$top=10");
        await graph.PostAsync("https://graph.microsoft.com/v1.0/drives/b!abc/items/01ABC/createUploadSession", new StringContent("{}"));
        await graph.GetAsync("https://graph.microsoft.com/v1.0/drives/b!abc/items/01ABC");
        await queue.SubmitJobAsync(new JobContract { JobType = "RagIndexing" });
        await queue.SubmitCommunicationJobAsync(new JobContract { JobType = "CommunicationPostSend" });

        var counts = profile.Counts();

        counts.Dataverse.Should().Be(2);
        counts.Graph.Should().Be(3);
        counts.ServiceBus.Should().Be(2);
        counts.Total.Should().Be(7);
        counts.ByOperation.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            ["Dataverse/GetAsync"] = 2,
            ["Graph/GET"] = 2,
            ["Graph/POST"] = 1,
            ["ServiceBus/SubmitJobAsync"] = 1,
            ["ServiceBus/SubmitCommunicationJobAsync"] = 1,
        });
        profile.Count(CallBoundary.ServiceBus, target: "RagIndexing").Should().Be(1, "a queued job is named by its job type");
        profile.Count(CallBoundary.Graph, "GET").Should().Be(2);
        counts.DuplicateMetadataReads.Should().BeEmpty("the one metadata read was not repeated");
    }

    /// <summary>Must-fire: the same table's metadata read twice in one request is reported, and the assertion that none repeated fails.</summary>
    [Fact]
    public async Task ExtraMetadataReadOfTheSameTable_IsReportedAsADuplicate()
    {
        var profile = new RouteCallProfile();
        var dataverse = profile.Wrap(Dataverse(), "caller (IDataverseUserClient)");

        await dataverse.GetAsync(AccountMetadata, CancellationToken.None);
        await dataverse.GetAsync(ContactMetadata, CancellationToken.None);
        await dataverse.GetAsync(AccountMetadata, CancellationToken.None); // the extra read

        var duplicate = profile.DuplicateMetadataReads.Should().ContainSingle().Subject;
        duplicate.Key.Should().Be(AccountMetadata);
        duplicate.Count.Should().Be(2);
        profile.Counts().DuplicateMetadataReads.Should().ContainSingle();

        Action expectedAbsent = () => profile.DuplicateMetadataReads.Should().BeEmpty("a request reads each table's metadata once");
        expectedAbsent.Should().Throw<Exception>("the control must fail when a duplicate exists and none is expected");
    }

    /// <summary>Must-not-fire: one read per table (a table's sub-path is a different read) reports no duplicate.</summary>
    [Fact]
    public async Task OneMetadataReadPerTable_ReportsNoDuplicate()
    {
        var profile = new RouteCallProfile();
        var dataverse = profile.Wrap(Dataverse(), "caller (IDataverseUserClient)");

        await dataverse.GetAsync(AccountMetadata, CancellationToken.None);
        await dataverse.GetAsync(ContactMetadata, CancellationToken.None);
        await dataverse.GetAsync("EntityDefinitions(LogicalName='account')/Attributes?$select=LogicalName", CancellationToken.None);
        await dataverse.GetAsync("sprk_matters?$top=1", CancellationToken.None);
        await dataverse.GetAsync("sprk_matters?$top=1", CancellationToken.None); // a data read repeated is not a metadata read

        profile.MetadataReads.Should().HaveCount(3);
        profile.DuplicateMetadataReads.Should().BeEmpty();
    }

    private static IDataverseUserClient Dataverse()
    {
        var client = new Mock<IDataverseUserClient>();
        client.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataverseUserResponse.Ok(200, null));
        return client.Object;
    }

    private sealed class OkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
    }
}
