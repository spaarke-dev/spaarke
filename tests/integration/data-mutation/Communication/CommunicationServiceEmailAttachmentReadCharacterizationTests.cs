using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Serialization;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Communication;

/// <summary>
/// Characterization (messaging-communication-app-r4 task 001): pins what the email send's attachment read
/// (<c>CommunicationService.DownloadAndBuildAttachmentsAsync</c>) does TODAY, so task 002 (extraction into a shared
/// check-and-read method) can prove it changed nothing. One test per <see cref="SdapProblemException"/> throw site, asserting
/// status, code, title and the identifying extension exactly, plus the success shape.
/// </summary>
/// <remarks>
/// <para>Driven through the public entry point, <see cref="CommunicationService.SendAsync"/>, on BOTH callers of the read: the
/// shared-mailbox path and the send-as-user path. Module-boundary doubles only: the channel sender seam, the SPE facade's
/// virtual download, the document read, the Dataverse writer, and a Graph request adapter (Kiota's own interface, so no
/// HTTP handler is mocked). The document-pointer container check is the REAL <see cref="RecordContainerResolver"/> over the
/// shared test world (<see cref="SpeScopeFactoryStub"/>), whose business unit claims every <c>drive-…</c> container.</para>
/// <para>Throw sites, in source order (the ten the notes file inventories): <c>count</c>, <c>lookup</c>, <c>document missing</c>,
/// <c>SPE pointer missing</c>, <c>container not allowed</c>, <c>metadata read faulted</c>, <c>metadata missing</c>,
/// <c>total size</c>, <c>download faulted</c>, <c>download returned no stream</c>. Two of them share the code
/// <c>ATTACHMENT_NOT_FOUND</c> and three share <c>ATTACHMENT_DOWNLOAD_FAILED</c>; the title, detail and
/// <c>failedDocumentId</c> tell them apart, so the tests assert those too.</para>
/// </remarks>
public class CommunicationServiceEmailAttachmentReadCharacterizationTests
{
    private const string Drive = "drive-bu-north";

    /// <summary>The send arrangement below is also used by the pinned-attachment tests (intake task 043).</summary>
    internal sealed record SourceDoc(Guid Id, string DriveId, string ItemId, string Name, byte[] Content, long? ReportedSize = null);

    /// <summary>The sender seam double: records what the email channel was asked to send.</summary>
    internal sealed class RecordingEmailSender : ICommunicationChannelSender
    {
        public CommunicationType SupportedType => CommunicationType.Email;
        public ChannelSendRequest? LastRequest { get; private set; }
        public int Sends { get; private set; }

        public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default)
        {
            Sends++;
            LastRequest = request;
            return Task.FromResult(new ChannelSendResult { FromAddress = request.FromAddress });
        }
    }

    internal sealed class Rig
    {
        public required CommunicationService Sut { get; init; }
        public required RecordingEmailSender Sender { get; init; }
        public required Mock<IDocumentDataverseService> Documents { get; init; }
        public required Mock<SpeFileStore> Spe { get; init; }
        public required Mock<IGenericEntityService> Entities { get; init; }
    }

    internal static SourceDoc Doc(string name, byte[]? content = null, string drive = Drive, long? reportedSize = null)
        => new(Guid.NewGuid(), drive, $"item-{Guid.NewGuid():N}", name, content ?? Encoding.UTF8.GetBytes($"bytes-of-{name}"), reportedSize);

    private static SendCommunicationRequest Request(SendMode mode, params string[] documentIds) => new()
    {
        To = new[] { "recipient@example.com" },
        Subject = "Draft for review",
        Body = "<p>Attached.</p>",
        BodyFormat = BodyFormat.HTML,
        CommunicationType = CommunicationType.Email,
        SendMode = mode,
        ArchiveToSpe = false,
        AttachmentDocumentIds = documentIds,
    };

    private static HttpContext? ContextFor(SendMode mode) => mode == SendMode.User
        ? new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("preferred_username", "author@contoso.com"),
                new Claim("oid", Guid.NewGuid().ToString()),
            }, "Test")),
        }
        : null;

    /// <summary>
    /// Builds the service over the doubles. <paramref name="metadataCacheSeed"/> are the documents whose file metadata the
    /// (real) cache-aside read finds; a document not seeded there takes the Graph path, which <paramref name="graph"/> answers.
    /// </summary>
    internal static async Task<Rig> BuildAsync(
        SourceDoc[] metadataCacheSeed,
        Action<Mock<IDocumentDataverseService>>? arrangeDocuments = null,
        Action<Mock<SpeFileStore>>? arrangeSpe = null,
        IRequestAdapter? graph = null,
        string mailbox = "noreply@contoso.com")
    {
        var options = new CommunicationOptions
        {
            ApprovedSenders = new[] { new ApprovedSenderConfig { Email = mailbox, DisplayName = "Contoso", IsDefault = true } },
            DefaultMailbox = mailbox,
        };

        var documents = new Mock<IDocumentDataverseService>();
        arrangeDocuments?.Invoke(documents);

        var metadataCache = new GraphMetadataCache(
            new MemoryDistributedCache(Microsoft.Extensions.Options.Options.Create(new MemoryDistributedCacheOptions())),
            Mock.Of<ILogger<GraphMetadataCache>>());
        foreach (var doc in metadataCacheSeed)
        {
            await metadataCache.SetFileMetadataAsync(doc.DriveId, doc.ItemId, new FileHandleDto(
                Id: doc.ItemId, Name: doc.Name, ParentId: null, Size: doc.ReportedSize ?? doc.Content.Length,
                CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
                ETag: null, IsFolder: false, WebUrl: null));
        }

        var gcf = new Mock<IGraphClientFactory>();
        gcf.Setup(f => f.ForApp()).Returns(new GraphServiceClient(graph ?? Mock.Of<IRequestAdapter>()));
        var spe = new Mock<SpeFileStore>(
            MockBehavior.Loose,
            new ContainerOperations(gcf.Object, TestSpeOwnership.AllowAll(gcf.Object), Mock.Of<ILogger<ContainerOperations>>()),
            new DriveItemOperations(gcf.Object, TestSpeOwnership.AllowAll(gcf.Object), Mock.Of<ILogger<DriveItemOperations>>(), metadataCache),
            new UploadSessionManager(gcf.Object, TestSpeOwnership.AllowAll(gcf.Object), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>()),
            new UserOperations(gcf.Object, Mock.Of<ILogger<UserOperations>>()),
            null!);
        arrangeSpe?.Invoke(spe);

        var entities = new Mock<IGenericEntityService>();
        entities.Setup(s => s.CreateAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>())).ReturnsAsync(Guid.NewGuid());

        var sender = new RecordingEmailSender();
        var dispatcher = new CommunicationChannelDispatcher(
            new ICommunicationChannelSender[] { sender },
            new ICommunicationArchiver[] { new EmailArchiver(new EmlGenerationService(Mock.Of<ILogger<EmlGenerationService>>())) });

        var accountService = new CommunicationAccountService(
            Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
            Mock.Of<ILogger<CommunicationAccountService>>());
        var senderValidator = new ApprovedSenderValidator(
            Microsoft.Extensions.Options.Options.Create(options), accountService, Mock.Of<IDistributedCache>(),
            Mock.Of<ILogger<ApprovedSenderValidator>>());

        var sut = new CommunicationService(
            dispatcher,
            senderValidator,
            Mock.Of<ICommunicationDataverseService>(c =>
                c.QuerySystemUserByAzureAdOidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()) == Task.FromResult<Guid?>(Guid.NewGuid())),
            entities.Object,
            documents.Object,
            accountService,
            null!, // JobSubmissionService — not reached with ArchiveToSpe = false
            Mock.Of<ICommunicationEnrichmentService>(),
            Microsoft.Extensions.Options.Options.Create(options),
            CoreAncestorResolverFixtures.Inert(),
            new RecordOwnershipResolverDouble(),
            Mock.Of<ILogger<CommunicationService>>(),
            scopeFactory: SpeScopeFactoryStub.Create(spe.Object));

        return new Rig { Sut = sut, Sender = sender, Documents = documents, Spe = spe, Entities = entities };
    }

    /// <summary>Answers each document's row (Dataverse read) and the bytes of each file (the SPE download).</summary>
    internal static void Serve(Mock<IDocumentDataverseService> documents, Mock<SpeFileStore> spe, params SourceDoc[] docs)
    {
        foreach (var doc in docs)
        {
            documents.Setup(d => d.GetDocumentAsync(doc.Id.ToString(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DocumentEntity { Id = doc.Id.ToString(), Name = doc.Name, GraphDriveId = doc.DriveId, GraphItemId = doc.ItemId });
            spe.Setup(s => s.DownloadFileAsync(doc.DriveId, doc.ItemId, It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string _, CancellationToken _) => (Stream?)new MemoryStream(doc.Content));
        }
    }

    private static async Task<SdapProblemException> RefusalOf(Rig rig, SendMode mode, params string[] documentIds)
    {
        var act = () => rig.Sut.SendAsync(Request(mode, documentIds), ContextFor(mode), CancellationToken.None);
        return (await act.Should().ThrowAsync<SdapProblemException>()).Which;
    }

    private static void AssertNothingSent(Rig rig)
    {
        rig.Sender.Sends.Should().Be(0, "an attachment refusal sends nothing");
        rig.Entities.Verify(s => s.CreateAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── throw site 1: more documents than the cap (MaxAttachmentCount = 150), refused before any lookup ──

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task SendAsync_WithMoreAttachmentsThanTheCap_Refuses400AttachmentLimitExceededBeforeAnyLookup(SendMode mode)
    {
        var rig = await BuildAsync([]);
        var ids = Enumerable.Range(0, CommunicationService.MaxAttachmentCount + 1).Select(_ => Guid.NewGuid().ToString()).ToArray();

        var problem = await RefusalOf(rig, mode, ids);

        problem.StatusCode.Should().Be(400);
        problem.Code.Should().Be("ATTACHMENT_LIMIT_EXCEEDED");
        problem.Title.Should().Be("Too Many Attachments");
        problem.Extensions!["maxAttachments"].Should().Be(CommunicationService.MaxAttachmentCount);
        problem.Extensions["requestedAttachments"].Should().Be(CommunicationService.MaxAttachmentCount + 1);
        rig.Documents.Verify(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        AssertNothingSent(rig);
    }

    [Fact]
    public async Task SendAsync_WithExactlyTheCapOfAttachments_IsNotRefusedForCount()
    {
        // The boundary of site 1: 150 is allowed. The first lookup answers "not found", which proves the count passed.
        var rig = await BuildAsync([]);
        var ids = Enumerable.Range(0, CommunicationService.MaxAttachmentCount).Select(_ => Guid.NewGuid().ToString()).ToArray();

        var problem = await RefusalOf(rig, SendMode.SharedMailbox, ids);

        problem.Code.Should().Be("ATTACHMENT_NOT_FOUND");
    }

    // ── throw site 2: the document row cannot be read (Dataverse fault) ──

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task SendAsync_WhenTheDocumentRowCannotBeRead_Refuses502AttachmentLookupFailed(SendMode mode)
    {
        var docId = Guid.NewGuid().ToString();
        var rig = await BuildAsync([], arrangeDocuments: d =>
            d.Setup(x => x.GetDocumentAsync(docId, It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("dataverse down")));

        var problem = await RefusalOf(rig, mode, docId);

        problem.StatusCode.Should().Be(502);
        problem.Code.Should().Be("ATTACHMENT_LOOKUP_FAILED");
        problem.Title.Should().Be("Attachment Lookup Failed");
        problem.Detail.Should().Contain(docId).And.NotContain("dataverse down", "#3903: the exception text is logged, never returned");
        problem.Extensions!["failedDocumentId"].Should().Be(docId);
        problem.Extensions["attachmentIndex"].Should().Be(0);
        AssertNothingSent(rig);
    }

    // ── throw site 3: no sprk_document row ──

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task SendAsync_WhenTheDocumentRowIsMissing_Refuses404AttachmentNotFoundNamingTheDocument(SendMode mode)
    {
        var docId = Guid.NewGuid().ToString();
        var rig = await BuildAsync([], arrangeDocuments: d =>
            d.Setup(x => x.GetDocumentAsync(docId, It.IsAny<CancellationToken>())).ReturnsAsync((DocumentEntity?)null));

        var problem = await RefusalOf(rig, mode, docId);

        problem.StatusCode.Should().Be(404);
        problem.Code.Should().Be("ATTACHMENT_NOT_FOUND");
        problem.Title.Should().Be("Document Not Found");
        problem.Extensions!["failedDocumentId"].Should().Be(docId);
        problem.Extensions["attachmentIndex"].Should().Be(0);
        AssertNothingSent(rig);
    }

    // ── throw site 4: the row names no SPE file (drive id or item id blank) ──

    [Theory]
    [InlineData(SendMode.SharedMailbox, null, "item-1", false, true)]
    [InlineData(SendMode.SharedMailbox, Drive, "", true, false)]
    [InlineData(SendMode.User, "  ", "item-1", false, true)]
    [InlineData(SendMode.User, Drive, null, true, false)]
    public async Task SendAsync_WhenTheRowHasNoSpePointer_Refuses422AttachmentMissingSpeRef(
        SendMode mode, string? drive, string? item, bool expectDrive, bool expectItem)
    {
        var docId = Guid.NewGuid().ToString();
        var rig = await BuildAsync([], arrangeDocuments: d =>
            d.Setup(x => x.GetDocumentAsync(docId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DocumentEntity { Id = docId, Name = "x.pdf", GraphDriveId = drive, GraphItemId = item }));

        var problem = await RefusalOf(rig, mode, docId);

        problem.StatusCode.Should().Be(422);
        problem.Code.Should().Be("ATTACHMENT_MISSING_SPE_REF");
        problem.Title.Should().Be("Document Missing SPE Reference");
        problem.Extensions!["failedDocumentId"].Should().Be(docId);
        problem.Extensions["hasGraphDriveId"].Should().Be(expectDrive);
        problem.Extensions["hasGraphItemId"].Should().Be(expectItem);
        AssertNothingSent(rig);
    }

    // ── throw site 5: the pointer's container is not one the document's record may use ──

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task SendAsync_WhenThePointersContainerIsNotAllowed_Refuses409DocumentStorageUnverified(SendMode mode)
    {
        var doc = Doc("stray.pdf", drive: "other-container"); // the test world's business unit claims only drive-… containers
        var rig = await BuildAsync([doc]);
        Serve(rig.Documents, rig.Spe, doc);

        var problem = await RefusalOf(rig, mode, doc.Id.ToString());

        problem.StatusCode.Should().Be(409);
        problem.Code.Should().Be(RecordContainerResolver.DocumentStorageUnverifiedCode).And.Be("document_storage_unverified");
        problem.Title.Should().Be("Document storage could not be verified");
        problem.Extensions!["failedDocumentId"].Should().Be(doc.Id.ToString());
        problem.Extensions["attachmentIndex"].Should().Be(0);
        rig.Spe.Verify(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        AssertNothingSent(rig);
    }

    // ── throw site 6: the file metadata read faults (Graph error) ──

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task SendAsync_WhenTheFileMetadataReadFaults_Refuses502AttachmentDownloadFailedNamingTheItem(SendMode mode)
    {
        var doc = Doc("report.pdf");
        var adapter = new Mock<IRequestAdapter>();
        adapter.Setup(a => a.SendAsync<DriveItem>(
                It.IsAny<RequestInformation>(), It.IsAny<ParsableFactory<DriveItem>>(),
                It.IsAny<Dictionary<string, ParsableFactory<IParsable>>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("graph down"));
        // No metadata seeded: the cache misses and the read goes to Graph.
        var rig = await BuildAsync([], graph: adapter.Object);
        Serve(rig.Documents, rig.Spe, doc);

        var problem = await RefusalOf(rig, mode, doc.Id.ToString());

        problem.StatusCode.Should().Be(502);
        problem.Code.Should().Be("ATTACHMENT_DOWNLOAD_FAILED");
        problem.Title.Should().Be("Attachment Download Failed");
        problem.Detail.Should().StartWith("Failed to retrieve metadata for document").And.NotContain("graph down", "#3903: the exception text is logged, never returned");
        problem.Extensions!["failedDocumentId"].Should().Be(doc.ItemId, "from here on the id named is the SPE item id, not the sprk_document id");
        problem.Extensions["attachmentIndex"].Should().Be(0);
        AssertNothingSent(rig);
    }

    // ── throw site 7: Graph has no such item (metadata answers null) ──

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task SendAsync_WhenTheFileIsNotInSpe_Refuses404AttachmentNotFoundNamingTheItem(SendMode mode)
    {
        var doc = Doc("gone.pdf");
        var adapter = new Mock<IRequestAdapter>();
        adapter.Setup(a => a.SendAsync<DriveItem>(
                It.IsAny<RequestInformation>(), It.IsAny<ParsableFactory<DriveItem>>(),
                It.IsAny<Dictionary<string, ParsableFactory<IParsable>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DriveItem?)null);
        var rig = await BuildAsync([], graph: adapter.Object);
        Serve(rig.Documents, rig.Spe, doc);

        var problem = await RefusalOf(rig, mode, doc.Id.ToString());

        problem.StatusCode.Should().Be(404);
        problem.Code.Should().Be("ATTACHMENT_NOT_FOUND");
        problem.Title.Should().Be("Attachment Not Found");
        problem.Detail.Should().Contain("was not found in SPE");
        problem.Extensions!["failedDocumentId"].Should().Be(doc.ItemId);
        AssertNothingSent(rig);
    }

    // ── throw site 8: the running total of the files' reported sizes passes the cap (36,700,160 bytes = 35 MB) ──

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task SendAsync_WhenTheTotalSizePassesTheCap_Refuses400AttachmentLimitExceededAtTheCrossingFile(SendMode mode)
    {
        // 20 MB + 20 MB: the first file passes, the second crosses; the size is checked before its bytes are read.
        const long twentyMb = 20L * 1024 * 1024;
        var first = Doc("a.pdf", reportedSize: twentyMb);
        var second = Doc("b.pdf", reportedSize: twentyMb);
        var rig = await BuildAsync([first, second]);
        Serve(rig.Documents, rig.Spe, first, second);

        var problem = await RefusalOf(rig, mode, first.Id.ToString(), second.Id.ToString());

        problem.StatusCode.Should().Be(400);
        problem.Code.Should().Be("ATTACHMENT_LIMIT_EXCEEDED");
        problem.Title.Should().Be("Attachments Too Large");
        problem.Extensions!["maxTotalSizeBytes"].Should().Be(CommunicationService.MaxTotalAttachmentSizeBytes);
        problem.Extensions["currentTotalSizeBytes"].Should().Be(2 * twentyMb);
        problem.Extensions["failedAtIndex"].Should().Be(1);
        rig.Spe.Verify(s => s.DownloadFileAsync(second.DriveId, second.ItemId, It.IsAny<CancellationToken>()), Times.Never);
        AssertNothingSent(rig);
    }

    [Fact]
    public async Task SendAsync_WhenTheTotalSizeEqualsTheCap_IsNotRefusedForSize()
    {
        // The boundary of site 8: a total exactly equal to the cap is allowed (the comparison is "greater than").
        var exact = Doc("exact.pdf", reportedSize: CommunicationService.MaxTotalAttachmentSizeBytes);
        var rig = await BuildAsync([exact]);
        Serve(rig.Documents, rig.Spe, exact);

        var response = await rig.Sut.SendAsync(Request(SendMode.SharedMailbox, exact.Id.ToString()), null, CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        rig.Sender.LastRequest!.Attachments.Should().ContainSingle();
    }

    // ── throw site 9: the content download faults ──

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task SendAsync_WhenTheContentDownloadFaults_Refuses502AttachmentDownloadFailedNamingTheItem(SendMode mode)
    {
        var doc = Doc("big.pdf");
        var rig = await BuildAsync([doc]);
        Serve(rig.Documents, rig.Spe, doc);
        rig.Spe.Setup(s => s.DownloadFileAsync(doc.DriveId, doc.ItemId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("spe down"));

        var problem = await RefusalOf(rig, mode, doc.Id.ToString());

        problem.StatusCode.Should().Be(502);
        problem.Code.Should().Be("ATTACHMENT_DOWNLOAD_FAILED");
        problem.Title.Should().Be("Attachment Download Failed");
        problem.Detail.Should().StartWith("Failed to download document").And.NotContain("spe down", "#3903: the exception text is logged, never returned");
        problem.Extensions!["failedDocumentId"].Should().Be(doc.ItemId);
        problem.Extensions["attachmentIndex"].Should().Be(0);
        AssertNothingSent(rig);
    }

    // ── throw site 10: the download answers no stream ──

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task SendAsync_WhenTheDownloadReturnsNoStream_Refuses502AttachmentDownloadFailed(SendMode mode)
    {
        var doc = Doc("empty.pdf");
        var rig = await BuildAsync([doc]);
        Serve(rig.Documents, rig.Spe, doc);
        rig.Spe.Setup(s => s.DownloadFileAsync(doc.DriveId, doc.ItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream?)null);

        var problem = await RefusalOf(rig, mode, doc.Id.ToString());

        problem.StatusCode.Should().Be(502);
        problem.Code.Should().Be("ATTACHMENT_DOWNLOAD_FAILED");
        problem.Title.Should().Be("Attachment Download Failed");
        problem.Detail.Should().StartWith("Download returned no content for document");
        problem.Extensions!["failedDocumentId"].Should().Be(doc.ItemId);
        AssertNothingSent(rig);
    }

    // ── success: each built attachment carries the file's name, an extension-inferred content type and its bytes ──

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task SendAsync_WithReadableDocuments_HandsTheChannelOneAttachmentPerDocumentInOrder(SendMode mode)
    {
        var pdf = Doc("Contract.PDF", Encoding.UTF8.GetBytes("%PDF-1.7 contract body"));
        var unknown = Doc("data.xyz", new byte[] { 1, 2, 3, 4, 5 });
        var xlsx = Doc("budget.xlsx", new byte[1024]);
        var rig = await BuildAsync([pdf, unknown, xlsx]);
        Serve(rig.Documents, rig.Spe, pdf, unknown, xlsx);

        var response = await rig.Sut.SendAsync(
            Request(mode, pdf.Id.ToString(), unknown.Id.ToString(), xlsx.Id.ToString()), ContextFor(mode), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        var attachments = rig.Sender.LastRequest!.Attachments!;
        attachments.Select(a => a.Name).Should().Equal("Contract.PDF", "data.xyz", "budget.xlsx");
        attachments.Select(a => a.ContentType).Should().Equal(
            "application/pdf", // the extension is matched case-insensitively
            "application/octet-stream", // an unknown extension falls back
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        attachments.Select(a => a.Content.Length).Should().Equal(pdf.Content.Length, 5, 1024);
        attachments[0].Content.Should().Equal(pdf.Content);
        attachments[1].Content.Should().Equal(unknown.Content);
        response.AttachmentCount.Should().Be(3);
    }
}
