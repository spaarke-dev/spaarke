using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;
using Microsoft.Kiota.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// The parameters messaging-communication-app-r4 task 002 added to the shared attachment check step
/// (<c>CommunicationService.CheckAttachmentSourcesAsync</c>): the optional per-file cap and the optional content-type predicate,
/// which the Message send (task 004) sets and the email send does not. Everything the check step did before the extraction is pinned,
/// through the email send, by <see cref="CommunicationServiceEmailAttachmentReadCharacterizationTests"/>; this class covers only the new
/// parameters.
/// </summary>
/// <remarks>
/// Same module-boundary doubles as the characterization tests: the document read, the SPE facade's virtual download, the (real)
/// file-metadata cache that answers each file's name and reported size, and the REAL <see cref="RecordContainerResolver"/> over the
/// shared test world (<see cref="SpeScopeFactoryStub"/>). Each refusal test passes the email send's own read step as the per-document
/// callback, so "refused before any byte read" is observed on the SPE download, not assumed.
/// </remarks>
public class CommunicationServiceAttachmentCheckTests
{
    private const string Drive = "drive-bu-north";
    private const long TwentyFiveMb = 25L * 1024 * 1024;
    private const long ThirtyMb = 30L * 1024 * 1024;

    private sealed record SourceDoc(Guid Id, string ItemId, string Name, long ReportedSize);

    private sealed class Rig
    {
        public required CommunicationService Sut { get; init; }
        public required Mock<SpeFileStore> Spe { get; init; }
    }

    private static SourceDoc Doc(string name, long reportedSize) => new(Guid.NewGuid(), $"item-{Guid.NewGuid():N}", name, reportedSize);

    /// <summary>Builds the service over the doubles; each document's row, file metadata and bytes are served.</summary>
    private static async Task<Rig> BuildAsync(params SourceDoc[] docs)
    {
        var options = new CommunicationOptions
        {
            ApprovedSenders = new[] { new ApprovedSenderConfig { Email = "noreply@contoso.com", DisplayName = "Contoso", IsDefault = true } },
            DefaultMailbox = "noreply@contoso.com",
        };

        var documents = new Mock<IDocumentDataverseService>();
        var metadataCache = new GraphMetadataCache(
            new MemoryDistributedCache(Microsoft.Extensions.Options.Options.Create(new MemoryDistributedCacheOptions())),
            Mock.Of<ILogger<GraphMetadataCache>>());

        var gcf = new Mock<IGraphClientFactory>();
        gcf.Setup(f => f.ForApp()).Returns(new GraphServiceClient(Mock.Of<IRequestAdapter>()));
        var spe = new Mock<SpeFileStore>(
            MockBehavior.Loose,
            new ContainerOperations(gcf.Object, TestSpeOwnership.AllowAll(gcf.Object), Mock.Of<ILogger<ContainerOperations>>()),
            new DriveItemOperations(gcf.Object, TestSpeOwnership.AllowAll(gcf.Object), Mock.Of<ILogger<DriveItemOperations>>(), metadataCache),
            new UploadSessionManager(gcf.Object, TestSpeOwnership.AllowAll(gcf.Object), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>()),
            new UserOperations(gcf.Object, Mock.Of<ILogger<UserOperations>>()),
            null!);

        foreach (var doc in docs)
        {
            documents.Setup(d => d.GetDocumentAsync(doc.Id.ToString(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DocumentEntity { Id = doc.Id.ToString(), Name = doc.Name, GraphDriveId = Drive, GraphItemId = doc.ItemId });
            await metadataCache.SetFileMetadataAsync(Drive, doc.ItemId, new FileHandleDto(
                Id: doc.ItemId, Name: doc.Name, ParentId: null, Size: doc.ReportedSize,
                CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
                ETag: null, IsFolder: false, WebUrl: null));
            spe.Setup(s => s.DownloadFileAsync(Drive, doc.ItemId, It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string _, CancellationToken _) => (Stream?)new MemoryStream(Encoding.UTF8.GetBytes($"bytes-of-{doc.Name}")));
        }

        var accountService = new CommunicationAccountService(
            Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
            Mock.Of<ILogger<CommunicationAccountService>>());
        var senderValidator = new ApprovedSenderValidator(
            Microsoft.Extensions.Options.Options.Create(options), accountService, Mock.Of<IDistributedCache>(),
            Mock.Of<ILogger<ApprovedSenderValidator>>());

        var sut = new CommunicationService(
            new CommunicationChannelDispatcher(Array.Empty<ICommunicationChannelSender>(), Array.Empty<ICommunicationArchiver>()),
            senderValidator,
            Mock.Of<ICommunicationDataverseService>(),
            Mock.Of<IGenericEntityService>(),
            documents.Object,
            accountService,
            null!, // JobSubmissionService — not reached by the check step
            Mock.Of<ICommunicationEnrichmentService>(),
            Microsoft.Extensions.Options.Options.Create(options),
            CoreAncestorResolverFixtures.Inert(),
            new RecordOwnershipResolverDouble(),
            Mock.Of<ILogger<CommunicationService>>(),
            scopeFactory: SpeScopeFactoryStub.Create(spe.Object));

        return new Rig { Sut = sut, Spe = spe };
    }

    /// <summary>Runs the check step with the email send's shape: each document that passes is read at once.</summary>
    private static Task<IReadOnlyList<CommunicationService.CheckedAttachmentSource>> CheckAndReadAsync(
        Rig rig, CommunicationService.AttachmentSourceCaps caps, params SourceDoc[] docs)
        => rig.Sut.CheckAttachmentSourcesAsync(
            docs.Select(d => d.Id.ToString()).ToArray(),
            caps,
            "corr-002",
            CancellationToken.None,
            onChecked: (source, store) => rig.Sut.ReadAttachmentSourceAsync(source, store, "corr-002", CancellationToken.None));

    [Fact]
    public async Task CheckAttachmentSources_WithAPerFileCapAndAFileOverIt_Refuses413AttachmentTooLargeBeforeAnyByteRead()
    {
        var big = Doc("deposition.pdf", TwentyFiveMb + 1);
        var rig = await BuildAsync(big);
        var caps = new CommunicationService.AttachmentSourceCaps(MaxCount: 5, MaxTotalBytes: 5 * TwentyFiveMb, MaxBytesPerFile: TwentyFiveMb);

        var act = () => CheckAndReadAsync(rig, caps, big);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(413);
        problem.Code.Should().Be("ATTACHMENT_TOO_LARGE");
        problem.Title.Should().Be("Attachment too large");
        problem.Extensions!["maxFileSizeBytes"].Should().Be(TwentyFiveMb);
        problem.Extensions["fileSizeBytes"].Should().Be(TwentyFiveMb + 1);
        problem.Extensions["failedDocumentId"].Should().Be(big.Id.ToString(), "the sprk_document id, as the lookup refusals name it");
        problem.Extensions["attachmentIndex"].Should().Be(0);
        rig.Spe.Verify(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CheckAttachmentSources_WithAContentTypePredicateAndADisallowedType_Refuses415AttachmentTypeNotAllowedBeforeAnyByteRead()
    {
        var allowed = Doc("brief.pdf", 1024);
        var disallowed = Doc("setup.exe", 1024);
        var rig = await BuildAsync(allowed, disallowed);
        var caps = new CommunicationService.AttachmentSourceCaps(
            MaxCount: 5, MaxTotalBytes: 5 * TwentyFiveMb, IsContentTypeAllowed: type => type == "application/pdf");

        var act = () => CheckAndReadAsync(rig, caps, allowed, disallowed);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(415);
        problem.Code.Should().Be("ATTACHMENT_TYPE_NOT_ALLOWED");
        problem.Title.Should().Be("Attachment type not allowed");
        problem.Extensions!["contentType"].Should().Be("application/octet-stream", "the type is inferred from the file name, as the built attachment's is");
        problem.Extensions["failedDocumentId"].Should().Be(disallowed.Id.ToString(), "the sprk_document id, as the lookup refusals name it");
        problem.Extensions["attachmentIndex"].Should().Be(1);
        rig.Spe.Verify(s => s.DownloadFileAsync(Drive, disallowed.ItemId, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("pleading.pdf", "application/pdf")]
    [InlineData("installer.exe", "application/octet-stream")]
    public async Task CheckAttachmentSources_WithTheEmailCaps_PassesA30MbFileOfAnyContentType(string fileName, string expectedType)
    {
        // The email configuration: no per-file cap and no predicate. 30 MB is within the 35 MB total, so it passes as it always has.
        var doc = Doc(fileName, ThirtyMb);
        var rig = await BuildAsync(doc);

        var checkedSources = await CheckAndReadAsync(rig, CommunicationService.AttachmentSourceCaps.Email, doc);

        checkedSources.Should().ContainSingle().Which.Should().Be(new CommunicationService.CheckedAttachmentSource(
            Index: 0, DocumentId: doc.Id.ToString(), DriveId: Drive, ItemId: doc.ItemId, FileName: fileName,
            ContentType: expectedType, SizeBytes: ThirtyMb));
        rig.Spe.Verify(s => s.DownloadFileAsync(Drive, doc.ItemId, It.IsAny<CancellationToken>()), Times.Once);
    }
}
