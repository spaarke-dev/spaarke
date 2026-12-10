using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #3924: <c>MessageAttachmentMaterializer.MaterializeAsync</c> stores an attachment in three steps (SPE upload,
/// <c>sprk_document</c> create, <c>sprk_communicationattachment</c> create). When a create failed, nothing undid the
/// earlier steps: the send reported the file as not stored while an orphaned document and its SPE copy stayed behind,
/// and a resend stored the file twice. Each test fails if the compensation is removed.
/// </summary>
/// <remarks>The SPE facade and <see cref="IGenericEntityService"/> are the module boundary (the materializer's own
/// test file sets the same doubles up; its helpers are reused, not copied).</remarks>
public class Issue3924_MessageAttachmentCompensationTests
{
    private const string ItemId = "spe-item-abc";

    [Fact]
    public async Task MaterializeAsync_WhenTheLinkRowCreateFails_DeletesTheDocumentAndItsSpeItemAndRethrows()
    {
        var documentId = Guid.NewGuid();
        var spe = UploadingSpe();
        var generic = new Mock<IGenericEntityService>();
        generic.SetupSequence(g => g.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(documentId)
            .ThrowsAsync(new InvalidOperationException("link row create failed"));

        var act = () => MessageAttachmentMaterializerTests.CreateSut(spe, generic)
            .MaterializeAsync(MessageAttachmentMaterializerTests.ValidRequest());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("link row create failed");
        generic.Verify(g => g.DeleteAsync("sprk_document", documentId, CancellationToken.None), Times.Once);
        spe.Verify(s => s.DeleteFileAsync(MessageAttachmentMaterializerTests.DriveId, ItemId, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task MaterializeAsync_WhenTheDocumentCreateFails_DeletesOnlyTheSpeItemAndRethrows()
    {
        var spe = UploadingSpe();
        var generic = new Mock<IGenericEntityService>();
        generic.Setup(g => g.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("document create failed"));
        DocumentLookupFinds(generic, null);

        var act = () => MessageAttachmentMaterializerTests.CreateSut(spe, generic)
            .MaterializeAsync(MessageAttachmentMaterializerTests.ValidRequest());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("document create failed");
        generic.Verify(g => g.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        spe.Verify(s => s.DeleteFileAsync(MessageAttachmentMaterializerTests.DriveId, ItemId, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task MaterializeAsync_WhenTheDocumentCreateFailsAfterCommitting_FindsAndDeletesTheRowBeforeTheBytes()
    {
        // A lost response or timeout is reported like any failure, though the row may exist: it is found by the uploaded item.
        var committedDocumentId = Guid.NewGuid();
        var spe = UploadingSpe();
        var generic = new Mock<IGenericEntityService>();
        generic.Setup(g => g.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("document create timed out"));
        DocumentLookupFinds(generic, committedDocumentId);

        var act = () => MessageAttachmentMaterializerTests.CreateSut(spe, generic)
            .MaterializeAsync(MessageAttachmentMaterializerTests.ValidRequest());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("document create timed out");
        generic.Verify(g => g.DeleteAsync("sprk_document", committedDocumentId, CancellationToken.None), Times.Once);
        spe.Verify(s => s.DeleteFileAsync(MessageAttachmentMaterializerTests.DriveId, ItemId, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task MaterializeAsync_WhenTheDocumentLookupFails_KeepsTheSpeItemAndRethrowsTheOriginalFailure()
    {
        var spe = UploadingSpe();
        var generic = new Mock<IGenericEntityService>();
        generic.Setup(g => g.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("document create timed out"));
        generic.Setup(g => g.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("lookup failed"));

        var act = () => MessageAttachmentMaterializerTests.CreateSut(spe, generic)
            .MaterializeAsync(MessageAttachmentMaterializerTests.ValidRequest());

        // Unconfirmed whether a row points at the bytes: they stay, never a row pointing at nothing.
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("document create timed out");
        spe.Verify(s => s.DeleteFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MaterializeAsync_WhenTheSpeDeleteAlsoFails_StillRethrowsTheOriginalFailure()
    {
        var documentId = Guid.NewGuid();
        var spe = UploadingSpe();
        spe.Setup(s => s.DeleteFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("spe delete failed"));
        var generic = new Mock<IGenericEntityService>();
        generic.SetupSequence(g => g.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(documentId)
            .ThrowsAsync(new InvalidOperationException("link row create failed"));

        var act = () => MessageAttachmentMaterializerTests.CreateSut(spe, generic)
            .MaterializeAsync(MessageAttachmentMaterializerTests.ValidRequest());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("link row create failed");
        generic.Verify(g => g.DeleteAsync("sprk_document", documentId, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task MaterializeAsync_WhenTheRowDeleteAlsoFails_KeepsTheSpeItemAndRethrowsTheOriginalFailure()
    {
        var documentId = Guid.NewGuid();
        var spe = UploadingSpe();
        var generic = new Mock<IGenericEntityService>();
        generic.SetupSequence(g => g.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(documentId)
            .ThrowsAsync(new InvalidOperationException("link row create failed"));
        generic.Setup(g => g.DeleteAsync("sprk_document", documentId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("row delete failed"));

        var act = () => MessageAttachmentMaterializerTests.CreateSut(spe, generic)
            .MaterializeAsync(MessageAttachmentMaterializerTests.ValidRequest());

        // The caller reports the original failure; the row it could not delete keeps its bytes, never a row without them.
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("link row create failed");
        generic.Verify(g => g.DeleteAsync("sprk_document", documentId, CancellationToken.None), Times.Once);
        spe.Verify(s => s.DeleteFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MaterializeAsync_WhenTheRequestIsCancelledDuringTheLinkRowCreate_StillCleansUpWithoutTheCancelledToken()
    {
        var documentId = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var spe = UploadingSpe();
        var generic = new Mock<IGenericEntityService>();
        generic.SetupSequence(g => g.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(documentId)
            .Returns(() =>
            {
                cancellation.Cancel();
                return Task.FromException<Guid>(new OperationCanceledException(cancellation.Token));
            });

        var act = () => MessageAttachmentMaterializerTests.CreateSut(spe, generic)
            .MaterializeAsync(MessageAttachmentMaterializerTests.ValidRequest(), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        generic.Verify(g => g.DeleteAsync("sprk_document", documentId, CancellationToken.None), Times.Once);
        spe.Verify(s => s.DeleteFileAsync(MessageAttachmentMaterializerTests.DriveId, ItemId, CancellationToken.None), Times.Once);
    }

    private static void DocumentLookupFinds(Mock<IGenericEntityService> generic, Guid? documentId)
    {
        var found = new EntityCollection();
        if (documentId is { } id)
            found.Entities.Add(new DataverseEntity("sprk_document") { Id = id });
        generic.Setup(g => g.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_document"
                    && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_graphitemid" && (string)c.Values[0] == ItemId)
                    && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_relatedcommunication")),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(found);
    }

    private static Mock<ISpeFileOperations> UploadingSpe()
    {
        var spe = new Mock<ISpeFileOperations>();
        spe.Setup(s => s.UploadSmallAsync(
                MessageAttachmentMaterializerTests.DriveId, It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MessageAttachmentMaterializerTests.UploadedHandle(ItemId));
        spe.Setup(s => s.DeleteFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        return spe;
    }
}
