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
/// Gate pass 1 (K3): the delete is always sent with <c>If-Match</c> (the caller's upload eTag); a 412 throws
/// <see cref="EtagPreconditionFailedException"/>; a blank tag sends nothing. Gate pass 2: an empty-body 412 (a bare Kiota
/// <c>ApiException</c>) is the same precondition failure.
/// </summary>
public class DriveItemOperationsPermanentDeleteTests
{
    private const string UploadETag = "\"{item-1},1\"";

    [Fact]
    public async Task Accepted_IsTrue_AndSendsThePermanentDeleteAction()
    {
        var (stub, ops) = Build();

        var deleted = await ops.PermanentDeleteFileAsync("drive-1", "item-1", UploadETag);

        deleted.Should().BeTrue();
        stub.Requests.Should().ContainSingle().Which.Should().StartWith("POST ").And.EndWith("/drives/drive-1/items/item-1/permanentDelete");
    }

    [Fact]
    public async Task TheRequestCarriesTheCallersETag_AsIfMatch()
    {
        var (stub, ops) = Build();

        await ops.PermanentDeleteFileAsync("drive-1", "item-1", UploadETag);

        var sent = stub.NoContentRequests.Should().ContainSingle().Subject;
        sent.Headers.TryGetValue("If-Match", out var ifMatch).Should().BeTrue("the delete is conditional on the upload's eTag");
        ifMatch.Should().Equal(UploadETag);
    }

    [Fact]
    public async Task PreconditionFailed_ThrowsTheTypedException_NamingTheTag()
    {
        var (stub, ops) = Build();
        stub.NoContentError = SpeContainerGraphStub.Error(412, "resourceModified", "The resource has changed.");

        var act = () => ops.PermanentDeleteFileAsync("drive-1", "item-1", UploadETag);

        (await act.Should().ThrowAsync<EtagPreconditionFailedException>()).Which.IfMatch.Should().Be(UploadETag);
    }

    /// <summary>
    /// Gate pass 2: a 412 whose body is empty (or not OData) reaches the SDK caller as a bare Kiota <see cref="Microsoft.Kiota.Abstractions.ApiException"/>,
    /// not an <c>ODataError</c>. It is the same precondition failure: never a generic failure, which the removal would answer with
    /// an unconditional recycle-bin delete of an item that changed.
    /// </summary>
    [Fact]
    public async Task PreconditionFailed_WithAnEmptyBody_ThrowsTheTypedException_NamingTheTag()
    {
        var (stub, ops) = Build();
        stub.NoContentError = new Microsoft.Kiota.Abstractions.ApiException { ResponseStatusCode = 412 };

        var act = () => ops.PermanentDeleteFileAsync("drive-1", "item-1", UploadETag);

        (await act.Should().ThrowAsync<EtagPreconditionFailedException>()).Which.IfMatch.Should().Be(UploadETag);
    }

    /// <summary>
    /// Gate pass 2 (must-not-fire for the catch above): a bare Kiota <see cref="Microsoft.Kiota.Abstractions.ApiException"/>
    /// with any other status is not the precondition failure. It propagates as itself, never as
    /// <see cref="EtagPreconditionFailedException"/>.
    /// </summary>
    [Theory]
    [InlineData(403)]
    [InlineData(500)]
    public async Task ABareApiException_WithAnotherStatus_IsNotThePreconditionFailure(int status)
    {
        var (stub, ops) = Build();
        stub.NoContentError = new Microsoft.Kiota.Abstractions.ApiException { ResponseStatusCode = status };

        var act = () => ops.PermanentDeleteFileAsync("drive-1", "item-1", UploadETag);

        var thrown = (await act.Should().ThrowAsync<Microsoft.Kiota.Abstractions.ApiException>()).Which;
        thrown.Should().NotBeOfType<EtagPreconditionFailedException>();
        thrown.ResponseStatusCode.Should().Be(status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task ABlankETag_SendsNothing(string blank)
    {
        var (stub, ops) = Build();

        var act = () => ops.PermanentDeleteFileAsync("drive-1", "item-1", blank);

        await act.Should().ThrowAsync<ArgumentException>();
        stub.Requests.Should().BeEmpty("an unconditional permanent delete is never sent");
    }

    [Fact]
    public async Task NotFound_IsFalse()
    {
        var (stub, ops) = Build();
        stub.NoContentError = SpeContainerGraphStub.Error(404, "itemNotFound", "The resource could not be found.");

        var deleted = await ops.PermanentDeleteFileAsync("drive-1", "item-1", UploadETag);

        deleted.Should().BeFalse();
    }

    [Theory]
    [InlineData(403)]
    [InlineData(500)]
    public async Task AnyOtherGraphError_Throws(int status)
    {
        var (stub, ops) = Build();
        stub.NoContentError = SpeContainerGraphStub.Error(status, "refused", "Refused.");

        var act = () => ops.PermanentDeleteFileAsync("drive-1", "item-1", UploadETag);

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
