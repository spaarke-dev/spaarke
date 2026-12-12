using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Infrastructure.Graph;

/// <summary>
/// spaarkeai-word-add-in-r1 task 162 fix round 1 (item 8): <see cref="DriveItemOperations.PermanentDeleteFileAsync"/>'s answer
/// contract, which <c>OfficeService.DeleteOwnCopyUploadAsync</c>'s fallback depends on: accepted → <c>true</c>, Graph 404 →
/// <c>false</c>, any other Graph error → an exception. Over the SDK's own seam (<see cref="SpeContainerGraphStub"/>, an
/// <c>IRequestAdapter</c>), not a transport mock.
/// </summary>
public class DriveItemOperationsPermanentDeleteTests
{
    [Fact]
    public async Task Accepted_IsTrue_AndSendsThePermanentDeleteAction()
    {
        var (stub, ops) = Build();

        var deleted = await ops.PermanentDeleteFileAsync("drive-1", "item-1");

        deleted.Should().BeTrue();
        stub.Requests.Should().ContainSingle().Which.Should().StartWith("POST ").And.EndWith("/drives/drive-1/items/item-1/permanentDelete");
    }

    [Fact]
    public async Task NotFound_IsFalse()
    {
        var (stub, ops) = Build();
        stub.NoContentError = SpeContainerGraphStub.Error(404, "itemNotFound", "The resource could not be found.");

        var deleted = await ops.PermanentDeleteFileAsync("drive-1", "item-1");

        deleted.Should().BeFalse();
    }

    [Theory]
    [InlineData(403)]
    [InlineData(500)]
    public async Task AnyOtherGraphError_Throws(int status)
    {
        var (stub, ops) = Build();
        stub.NoContentError = SpeContainerGraphStub.Error(status, "refused", "Refused.");

        var act = () => ops.PermanentDeleteFileAsync("drive-1", "item-1");

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    private static (SpeContainerGraphStub Stub, DriveItemOperations Ops) Build()
    {
        var stub = new SpeContainerGraphStub();
        var graph = stub.Client;
        var factory = Mock.Of<IGraphClientFactory>(f => f.ForApp() == graph);
        return (stub, new DriveItemOperations(factory, TestSpeOwnership.AllowAll(factory), NullLogger<DriveItemOperations>.Instance));
    }
}
