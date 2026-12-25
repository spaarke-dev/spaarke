using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using Microsoft.Kiota.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Communication.Threads;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using EA = Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Communication;

/// <summary>
/// messaging-communication-app-r4 task 004 (#3881): a Message send honours <c>AttachmentDocumentIds</c>. Every named document is
/// pre-flighted before anything is sent (a refusal sends and writes nothing); after the message row exists and before the Direct
/// join and <c>OwnDirectAfterContentAsync</c>, each file's bytes are read and written ONLY through
/// <see cref="MessageAttachmentMaterializer"/>; every send ends in a defined outcome, reported in
/// <see cref="SendCommunicationResponse.AttachmentsNotAttached"/>; and an attachment-only message is accepted.
/// </summary>
/// <remarks>
/// <para>Driven through <see cref="CommunicationService.SendAsync"/> on the outbound Direct pair route, with the REAL check and read
/// steps, the REAL <see cref="RecordContainerResolver"/> document-pointer check, the REAL <see cref="MessageAttachmentMaterializer"/>
/// (with the REAL non-secure <see cref="Sprk.Bff.Api.Services.Communication.Engine.CommunicationContainerResolver"/>), the REAL
/// <see cref="DirectMessageOwnerStep"/> and the REAL <see cref="CommunicationArrivedProducer"/>. Doubled at module boundaries: the
/// Dataverse boundary (<see cref="IGenericEntityService"/>, shared by the service and the materializer so one ordered event list
/// sees both), the document row read, the SPE facade's metadata cache and download, the materializer's upload facade
/// (<see cref="ISpeFileOperations"/>), the Direct thread access service, the enrichment service and the transport. The harness
/// follows <see cref="CommunicationServiceMessageSendCharacterizationTests"/>.</para>
/// <para>Access (NFR-01): the full recipient / non-participant access tests are task 005's. This class pins the two properties those
/// depend on: the rows land under the message (<c>sprk_relatedcommunication</c> / <c>sprk_communication</c>, the lookups
/// <c>DirectThreadAccessService</c> grants and owns by) and they are written before the join's grant and the Direct owner step.</para>
/// </remarks>
public class CommunicationServiceMessageAttachmentSendTests
{
    private const string SenderOid = "11111111-1111-1111-1111-111111111111";
    private const string SenderAddress = "sender@contoso.com";
    private const string OtherAddress = "other@contoso.com";
    private const string Correlation = "corr-r4-004";
    private const string SourceDrive = "drive-bu-north";
    private const string ArchiveDrive = "b!archive-drive";
    private const string ThreadLookup = "sprk_communicationthread";
    private const int ThreadTypeDirect = 100000001;
    private const long Mb = 1024L * 1024;

    private static readonly Guid Sender = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Other = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid DirectThread = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid MessageId = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private sealed record SourceDoc(Guid Id, string ItemId, string Name, string Drive, byte[] Bytes);

    /// <summary>Everything the send does, in the order it does it (one send per test).</summary>
    private readonly List<string> _events = new();

    private readonly Mock<IGenericEntityService> _entities = new();
    private readonly Mock<IDirectThreadAccessService> _directAccess = new();
    // #4211: the sender reads what they sent (the Direct pair route checks it after the owner step).
    private readonly Mock<IDataverseRecordShareService> _shares = RecordShareDoubles.SenderCanRead();
    private readonly Mock<IDocumentDataverseService> _documents = new();
    private readonly Mock<ICommunicationEnrichmentService> _enrichment = new();
    private readonly Mock<ISpeFileOperations> _uploads = new();
    private readonly Mock<SpeFileStore> _spe;
    private readonly GraphMetadataCache _metadata;
    private readonly RecordingSender _sender;
    private readonly CapturingLogger<CommunicationService> _log = new();
    private readonly List<Entity> _created = new();
    private readonly List<(string Path, string Text)> _uploaded = new();

    private Entity _threadRow = ThreadRow(owner: Sender);
    private List<DataversePrincipalAccess> _threadShares = new() { UserShare(Other) };
    private bool _failTheRecordCreate;
    private string? _uploadReturnsNoItemFor;

    public CommunicationServiceMessageAttachmentSendTests()
    {
        _sender = new RecordingSender(_events);

        _entities
            .Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity entity, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested(); // as a real Dataverse call does for a cancelled token
                lock (_created) // #4504: a send's files are created side by side
                {
                    _events.Add("create:" + entity.LogicalName);
                    if (entity.LogicalName == "sprk_communication" && _failTheRecordCreate)
                        throw new HttpRequestException("simulated Dataverse fault on the record create");
                    _created.Add(entity);
                }
                return Task.FromResult(entity.LogicalName switch
                {
                    "sprk_communication" => MessageId,
                    "sprk_document" or "sprk_communicationattachment" => Guid.NewGuid(),
                    _ => DirectThread,
                });
            });
        _entities
            .Setup(e => e.RetrieveAsync("sprk_communication", MessageId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Entity("sprk_communication", MessageId)
            {
                ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Message),
                ["sprk_sentby"] = new EntityReference("systemuser", Sender),
            });
        _entities
            .Setup(e => e.RetrieveAsync(ThreadLookup, DirectThread, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _threadRow);
        _entities
            .Setup(e => e.UpdateAsync("sprk_communication", MessageId, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, Dictionary<string, object>, CancellationToken>((_, _, fields, _) =>
            {
                if (fields.ContainsKey(ThreadLookup))
                    _events.Add("file:thread");
                return Task.CompletedTask;
            });
        _entities
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationparticipant" || q.EntityName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression _, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(new EntityCollection());
            });
        _entities
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "systemuser"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => SystemUsers(q));

        _shares
            .Setup(s => s.GetPrincipalAccessOrThrowAsync(ThreadLookup, DirectThread, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _threadShares.ToList());
        _shares
            .Setup(s => s.GetPrincipalAccessAsync(ThreadLookup, DirectThread, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _threadShares.ToList());

        // The pair's Direct thread as POST /threads/direct stores it: owned by the caller, shared with Read to the other party.
        _directAccess
            .Setup(d => d.FindOrCreateDirectThreadAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid caller, Guid other, CancellationToken _) =>
            {
                _threadRow = ThreadRow(caller);
                _threadShares = new() { UserShare(other) };
                return DirectThread;
            });
        _directAccess
            .Setup(d => d.GrantMessageAccessAsync(It.IsAny<Guid>(), It.IsAny<ThreadAssignment>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, ThreadAssignment _, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                _events.Add("grant");
                return Task.CompletedTask;
            });

        _directAccess
            .Setup(d => d.GrantMessageAttachmentAccessAsync(It.IsAny<Guid>(), It.IsAny<ThreadAssignment>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, ThreadAssignment _, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                _events.Add("grant:files");
                return Task.CompletedTask;
            });

        _enrichment
            .Setup(e => e.EnrichAsync(
                It.IsAny<Guid>(), It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, CommunicationDirection _, NormalizedMessage _, Guid? _, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                _events.Add("enrich");
                return Task.CompletedTask;
            });

        // The materializer's upload: records the path and the bytes; answers a new drive item, or none for one named file.
        _uploads
            .Setup(u => u.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string drive, string path, Stream content, CancellationToken _) =>
            {
                _events.Add("upload");
                using var reader = new StreamReader(content, Encoding.UTF8, leaveOpen: true);
                _uploaded.Add((path, reader.ReadToEnd()));
                if (_uploadReturnsNoItemFor is { } failing && path.EndsWith(failing, StringComparison.Ordinal))
                    return null;
                return new FileHandleDto(
                    Id: $"copy-{_uploaded.Count}", Name: path, ParentId: null, Size: 10,
                    CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
                    ETag: null, IsFolder: false, WebUrl: null);
            });

        // The SPE facade the check and read steps use: metadata from the (real) cache, bytes from the virtual download.
        _metadata = new GraphMetadataCache(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            Mock.Of<ILogger<GraphMetadataCache>>());
        var gcf = new Mock<IGraphClientFactory>();
        gcf.Setup(f => f.ForApp()).Returns(new GraphServiceClient(Mock.Of<IRequestAdapter>()));
        _spe = new Mock<SpeFileStore>(
            MockBehavior.Loose,
            new ContainerOperations(gcf.Object, TestSpeOwnership.AllowAll(gcf.Object), Mock.Of<ILogger<ContainerOperations>>()),
            new DriveItemOperations(gcf.Object, TestSpeOwnership.AllowAll(gcf.Object), Mock.Of<ILogger<DriveItemOperations>>(), _metadata),
            new UploadSessionManager(gcf.Object, TestSpeOwnership.AllowAll(gcf.Object), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>()),
            new UserOperations(gcf.Object, Mock.Of<ILogger<UserOperations>>()),
            null!);
    }

    // ── Pre-flight refusals: nothing is sent, no message row, no attachment row ───────────────────────────────────────

    [Fact]
    public async Task SendMessage_NamingAMissingDocument_Is404AttachmentNotFound_AndNothingIsSentOrWritten()
    {
        var refusal = await RefusedBeforeTheSendAsync(WithAttachments(Guid.NewGuid().ToString()));

        refusal.StatusCode.Should().Be(404);
        refusal.Code.Should().Be("ATTACHMENT_NOT_FOUND");
    }

    [Fact]
    public async Task SendMessage_NamingADocumentWithNoSpePointer_Is422AttachmentMissingSpeRef_AndNothingIsSentOrWritten()
    {
        var doc = await SeedAsync("Contract.pdf", hasPointer: false);

        var refusal = await RefusedBeforeTheSendAsync(WithAttachments(doc));

        refusal.StatusCode.Should().Be(422);
        refusal.Code.Should().Be("ATTACHMENT_MISSING_SPE_REF");
    }

    [Fact]
    public async Task SendMessage_NamingADocumentInAContainerItsRecordMayNotUse_Is409DocumentStorageUnverified_AndNothingIsSentOrWritten()
    {
        var doc = await SeedAsync("Contract.pdf", drive: "b!foreign-drive");

        var refusal = await RefusedBeforeTheSendAsync(WithAttachments(doc));

        refusal.StatusCode.Should().Be(409);
        refusal.Code.Should().Be(RecordContainerResolver.DocumentStorageUnverifiedCode);
    }

    [Fact]
    public async Task SendMessage_NamingAContentTypeOutsideTheCommunicationAllowList_Is415AttachmentTypeNotAllowed_AndNothingIsSentOrWritten()
    {
        var allowed = await SeedAsync("Contract.pdf");
        var disallowed = await SeedAsync("setup.exe");

        var refusal = await RefusedBeforeTheSendAsync(WithAttachments(allowed, disallowed));

        refusal.StatusCode.Should().Be(415);
        refusal.Code.Should().Be("ATTACHMENT_TYPE_NOT_ALLOWED");
    }

    [Fact]
    public async Task SendMessage_NamingAFileOver25Mb_Is413AttachmentTooLarge_AndNothingIsSentOrWritten()
    {
        var big = await SeedAsync("Deposition.pdf", reportedSize: 25 * Mb + 1);

        var refusal = await RefusedBeforeTheSendAsync(WithAttachments(big));

        refusal.StatusCode.Should().Be(413);
        refusal.Code.Should().Be("ATTACHMENT_TOO_LARGE");
    }

    /// <summary>Task 002's K3, closed here: a size SPE does not report cannot be shown to be within the per-file cap (fail closed).</summary>
    [Fact]
    public async Task SendMessage_NamingAFileWithNoReportedSize_Is413AttachmentTooLarge_AndNothingIsSentOrWritten()
    {
        var unsized = await SeedAsync("Contract.pdf", reportedSize: null);

        var refusal = await RefusedBeforeTheSendAsync(WithAttachments(unsized));

        refusal.StatusCode.Should().Be(413);
        refusal.Code.Should().Be("ATTACHMENT_TOO_LARGE");
        refusal.Extensions!.Should().NotContainKey("fileSizeBytes", "there is no size to report");
    }

    /// <summary>The Message count cap is the email send's (150): a Message is not held to SprkChat's 5 (main session, 2026-12-07).</summary>
    [Fact]
    public async Task SendMessage_NamingMoreThan150Documents_Is400AttachmentLimitExceeded_AndNothingIsSentOrWritten()
    {
        var ids = Enumerable.Range(0, 151).Select(_ => Guid.NewGuid().ToString()).ToArray();

        var refusal = await RefusedBeforeTheSendAsync(WithAttachments(ids));

        refusal.StatusCode.Should().Be(400);
        refusal.Code.Should().Be("ATTACHMENT_LIMIT_EXCEEDED");
        _documents.Invocations.Should().BeEmpty("the count is refused before any document is read");
    }

    [Fact]
    public async Task SendMessage_NamingFilesOverThe35MbTotal_Is400AttachmentLimitExceeded_AndNothingIsSentOrWritten()
    {
        var first = await SeedAsync("Exhibit-A.pdf", reportedSize: 20 * Mb);
        var second = await SeedAsync("Exhibit-B.pdf", reportedSize: 20 * Mb);

        var refusal = await RefusedBeforeTheSendAsync(WithAttachments(first, second));

        refusal.StatusCode.Should().Be(400);
        refusal.Code.Should().Be("ATTACHMENT_LIMIT_EXCEEDED");
        refusal.Title.Should().Be("Attachments Too Large");
    }

    // ── Sent: defined outcomes ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SendMessage_WithTwoValidAttachments_MaterializesBothUnderTheNewMessage_AndReportsNoneNotAttached()
    {
        var contract = await SeedAsync("Contract.pdf");
        var notes = await SeedAsync("Notes.md"); // text/markdown: task 002's K4, closed here

        var response = await Service().SendAsync(WithAttachments(contract, notes), Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        response.CommunicationId.Should().Be(MessageId);
        response.AttachmentsNotAttached.Should().BeNull("every file was attached");
        response.AttachmentCount.Should().Be(2);

        var documents = _created.Where(e => e.LogicalName == "sprk_document").ToList();
        documents.Select(d => d.GetAttributeValue<string>("sprk_filename")).Should().Equal("Contract.pdf", "Notes.md");
        documents.Should().OnlyContain(d => d.GetAttributeValue<EntityReference>("sprk_relatedcommunication").Id == MessageId);
        _created.Where(e => e.LogicalName == "sprk_communicationattachment").Should().HaveCount(2)
            .And.OnlyContain(a => a.GetAttributeValue<EntityReference>("sprk_communication").Id == MessageId);

        // The bytes read through SpeFileStore are the bytes stored, in the message's container, under the new message's id.
        _uploaded.Should().Equal(
            ($"{MessageId:N}_Contract.pdf", "bytes-of-Contract.pdf"),
            ($"{MessageId:N}_Notes.md", "bytes-of-Notes.md"));
        _uploads.Verify(u => u.UploadSmallAsync(ArchiveDrive, It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    /// <summary>
    /// The order NFR-01 depends on: the attachment rows exist before the Direct join's grant and before
    /// <c>OwnDirectAfterContentAsync</c>, which grant and own the message's content rows by their message lookups.
    /// </summary>
    [Fact]
    public async Task SendMessage_WithAnAttachmentOnTheDirectPairRoute_WritesItsRowsAfterTheRecordAndBeforeTheJoinAndTheDirectOwnerStep()
    {
        var contract = await SeedAsync("Contract.pdf");

        await Service().SendAsync(WithAttachments(contract), Caller(), CancellationToken.None);

        _events.Should().Equal(
            "prepare",                              // BuildMessageDataverseRecordAsync
            "check",                                // the pre-flight reads the document row, BEFORE the send
            "send",                                 // the transport send
            "create:sprk_communication",            // CreatePreparedRecordAsync
            "read",                                 // the read step: the file's bytes through SpeFileStore
            "upload",                               // MessageAttachmentMaterializer: the copy ...
            "create:sprk_document",                 // ... its document under the message ...
            "create:sprk_communicationattachment",  // ... and its link row
            "file:thread",                          // the Direct join ...
            "grant",                                // ... and its grant
            "ownDirect",                            // OwnDirectAfterContentAsync (#4211: before enrichment)
            "enrich",
            "grant",                                // #4211: the join's grant again, after enrichment
            "grant:files",                          // #4501: the files of a message the Direct team does not own, its owner settled
            "arrived");
    }

    [Fact]
    public async Task SendMessage_WhenOneAttachmentIsNotStoredAfterTheSend_SucceedsAndListsThatFileOnly_AndLogsItWithTheCorrelationId()
    {
        var contract = await SeedAsync("Contract.pdf");
        var notes = await SeedAsync("Notes.md");
        _uploadReturnsNoItemFor = "_Notes.md"; // SPE answers no drive item: the materializer refuses ATTACHMENT_UPLOAD_FAILED

        var response = await Service().SendAsync(WithAttachments(contract, notes), Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        response.CommunicationId.Should().Be(MessageId);
        response.AttachmentCount.Should().Be(1);
        response.AttachmentsNotAttached.Should().ContainSingle().Which.Should().Be(new AttachmentNotAttached
        {
            DocumentId = notes.Id.ToString(),
            FileName = "Notes.md",
            Reason = "ATTACHMENT_UPLOAD_FAILED",
        });
        _created.Where(e => e.LogicalName == "sprk_document").Should().ContainSingle()
            .Which.GetAttributeValue<string>("sprk_filename").Should().Be("Contract.pdf");
        _log.Entries.Should().Contain(e =>
            e.Level == LogLevel.Warning && e.Message.Contains(Correlation) && e.Message.Contains(notes.Id.ToString()));
    }

    /// <summary>
    /// #4504: files are stored at most three at a time, and the answer keeps the sender's order whatever order they finish in. Each
    /// upload waits until three are in flight, so storing one at a time never gets past the first.
    /// </summary>
    [Fact]
    public async Task SendMessage_WithSeveralAttachments_StoresThreeAtOnce_AndReportsThemInTheSendersOrder()
    {
        var gate = new object();
        var threeInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int inFlight = 0, most = 0;
        _uploads
            .Setup(u => u.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, string path, Stream _, CancellationToken _) =>
            {
                lock (gate)
                {
                    most = Math.Max(most, ++inFlight);
                    if (inFlight == 3)
                        threeInFlight.TrySetResult();
                }

                try
                {
                    await threeInFlight.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    await Task.Delay(50); // long enough for a fourth to start, were it let in
                    if (path.EndsWith("_1.pdf", StringComparison.Ordinal))
                        await secondFailed.Task.WaitAsync(TimeSpan.FromSeconds(10)); // the first file fails last
                    if (path.EndsWith("_4.pdf", StringComparison.Ordinal))
                        secondFailed.TrySetResult();
                    if (path.EndsWith("_1.pdf", StringComparison.Ordinal) || path.EndsWith("_4.pdf", StringComparison.Ordinal))
                        return null;
                    return new FileHandleDto(
                        Id: $"copy-of-{path}", Name: path, ParentId: null, Size: 10,
                        CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
                        ETag: null, IsFolder: false, WebUrl: null);
                }
                finally
                {
                    lock (gate)
                        inFlight--;
                }
            });
        var docs = new List<SourceDoc>();
        foreach (var name in new[] { "1.pdf", "2.pdf", "3.pdf", "4.pdf", "5.pdf" })
            docs.Add(await SeedAsync(name));

        var response = await Service().SendAsync(WithAttachments(docs.ToArray()), Caller(), CancellationToken.None);

        most.Should().Be(3);
        response.AttachmentCount.Should().Be(3);
        response.AttachmentsNotAttached!.Select(n => n.FileName).Should().Equal("1.pdf", "4.pdf");
        _created.Where(e => e.LogicalName == "sprk_document").Select(d => d.GetAttributeValue<string>("sprk_filename"))
            .Should().BeEquivalentTo("2.pdf", "3.pdf", "5.pdf");
    }

    /// <summary>
    /// #4504: a file that was stored stays stored (so a later failure can undo it) when closing its scope faults afterwards.
    /// MUTATION: removing the <c>stored is not null</c> catch of the store step reports the file as not attached.
    /// </summary>
    [Fact]
    public async Task SendMessage_WhenClosingAStoredFilesScopeFaults_StillReportsTheFileAsAttached()
    {
        _failTheStoreScopeDisposal = true;
        var doc = await SeedAsync("Contract.pdf");

        var response = await Service().SendAsync(WithAttachments(doc), Caller(), CancellationToken.None);

        response.AttachmentCount.Should().Be(1);
        response.AttachmentsNotAttached.Should().BeNullOrEmpty();
        _log.Entries.Should().Contain(e => e.Exception is ObjectDisposedException, "the fault is logged");
    }

    [Fact]
    public async Task SendMessage_WhenTheRecordCreateFails_Is503MessageNotSaved_AndAttachesNothing()
    {
        // r4 task 022 (owner, 2026-12-10): the native Message is delivered by its record, so a failed create fails the send.
        var contract = await SeedAsync("Contract.pdf");
        var notes = await SeedAsync("Notes.md");
        _failTheRecordCreate = true;

        var act = () => Service().SendAsync(WithAttachments(contract, notes), Caller(), CancellationToken.None);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        problem.StatusCode.Should().Be(503);
        _uploads.Invocations.Should().BeEmpty("the materializer is never called without a message row");
        _created.Should().NotContain(e => e.LogicalName == "sprk_document" || e.LogicalName == "sprk_communicationattachment");
        _spe.Verify(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendMessage_WithAnEmptyBodyAndOneAttachment_SendsAndStoresTheGeneratedBody()
    {
        var contract = await SeedAsync("Contract.pdf");

        var response = await Service().SendAsync(WithAttachments(contract) with { Body = "" }, Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        _created.Single(e => e.LogicalName == "sprk_communication").GetAttributeValue<string>("sprk_body").Should().Be("Attached: Contract.pdf");
        _sender.LastRequest!.Communication.Body.Should().Be("Attached: Contract.pdf");
        _created.Should().ContainSingle(e => e.LogicalName == "sprk_communicationattachment");
    }

    [Fact]
    public async Task SendMessage_WithAttachments_TheSenderPayloadCarriesTheTypedBody_AndNoDocumentIdItemIdOrLink()
    {
        var contract = await SeedAsync("Contract.pdf");

        await Service().SendAsync(WithAttachments(contract) with { Body = "Please review." }, Caller(), CancellationToken.None);

        var transport = _sender.LastRequest!.Communication;
        transport.Body.Should().Be("Please review.", "r4 task 022: no transport, so no fallback line; the files are attachment rows");
        transport.AttachmentDocumentIds.Should().BeNull("the transport is never handed the document ids");
        var payload = JsonSerializer.Serialize(transport);
        payload.Should().NotContain(contract.Id.ToString()).And.NotContain(contract.ItemId).And.NotContain(contract.Drive)
            .And.NotContain("http", "no URL or SAS link reaches the transport");
        _created.Single(e => e.LogicalName == "sprk_communication").GetAttributeValue<string>("sprk_body")
            .Should().Be("Please review.", "the stored body is the one the sender typed; the files are its attachment rows");
    }

    /// <summary>
    /// Beyond the POML's list, because the materializer stores each file at <c>{communicationId:N}_{name}</c> with a path-keyed upload
    /// that replaces silently: without distinct names the second file would overwrite the first one's bytes under both rows.
    /// </summary>
    [Fact]
    public async Task SendMessage_WithTwoAttachmentsOfTheSameName_StoresEachUnderItsOwnPath()
    {
        var first = await SeedAsync("Contract.pdf");
        var second = await SeedAsync("Contract.pdf");

        var response = await Service().SendAsync(WithAttachments(first, second), Caller(), CancellationToken.None);

        response.AttachmentsNotAttached.Should().BeNull();
        _uploaded.Select(u => u.Path).Should().Equal($"{MessageId:N}_Contract.pdf", $"{MessageId:N}_Contract (2).pdf");
    }

    /// <summary>
    /// #4421: the copy carries the document's own name, never the SPE stored name; the type is still the stored file's.
    /// MUTATION: naming the copy after the drive item again fails the first four cases.
    /// </summary>
    [Theory]
    [InlineData("nda-01 - Clean.docx", "3b8e2afe_clean.docx", "3b8e2afe_clean.docx", "nda-01 - Clean.docx")]
    [InlineData("nda-01 - Clean.docx", null, "3b8e2afe_clean.docx", "nda-01 - Clean.docx")]
    [InlineData("Master agreement", "Contract.docx", "3b8e2afe_Contract.docx", "Contract.docx")]
    [InlineData("Master agreement v1.2", null, "3b8e2afe.docx", "Master agreement v1.2.docx")]
    [InlineData("Untitled", null, "Contract.docx", "Contract.docx")]
    public async Task SendMessage_NamesTheCopyAfterTheDocument_NotItsStoredFile(
        string documentName, string? fileName, string storedName, string expected)
    {
        var doc = await SeedAsync(documentName, storedName: storedName, fileName: fileName);

        await Service().SendAsync(WithAttachments(doc), Caller(), CancellationToken.None);

        var copy = _created.Single(e => e.LogicalName == "sprk_document");
        copy.GetAttributeValue<string>("sprk_documentname").Should().Be(expected);
        copy.GetAttributeValue<string>("sprk_filename").Should().Be(expected);
        _created.Single(e => e.LogicalName == "sprk_communicationattachment").GetAttributeValue<string>("sprk_name").Should().Be(expected);
    }

    /// <summary>#4421: the name columns are editable, so an allowed-looking name on a stored file of another type is still refused.</summary>
    [Fact]
    public async Task SendMessage_WhenTheDocumentIsNamedAsAnAllowedTypeButTheStoredFileIsNot_Is415()
    {
        var doc = await SeedAsync("Contract.pdf", storedName: "setup.exe", fileName: "Contract.pdf");

        var refusal = await RefusedBeforeTheSendAsync(WithAttachments(doc));

        refusal.StatusCode.Should().Be(415);
        refusal.Code.Should().Be("ATTACHMENT_TYPE_NOT_ALLOWED");
        refusal.Detail.Should().Contain("Contract.pdf.exe", "the name keeps the stored file's real type");
    }

    /// <summary>
    /// Review fix 2: once the transport has accepted the message, a client disconnect (the request's token cancelled) must not lose
    /// the record or the attachments, nor (task 090) any step after them: the Direct owner step, the enrichment, the grants or the
    /// recipient's notification. The rig's doubles honour a cancelled token, as the real calls do.
    /// </summary>
    [Fact]
    public async Task SendMessage_WhenTheRequestIsCancelledAfterTheSend_StillStoresTheMessageAndRunsEveryLaterStep()
    {
        var contract = await SeedAsync("Contract.pdf");
        _indexAndOwnerStepRead = true; // both take the token into a Dataverse read
        using var disconnect = new CancellationTokenSource();
        _sender.AfterAccepted = disconnect.Cancel;

        var response = await Service().SendAsync(WithAttachments(contract), Caller(), disconnect.Token);

        disconnect.IsCancellationRequested.Should().BeTrue("the client disconnected after the transport accepted the message");
        response.CommunicationId.Should().Be(MessageId, "the record is created with a token that cannot be cancelled");
        response.AttachmentCount.Should().Be(1);
        response.AttachmentsNotAttached.Should().BeNull();
        _created.Should().ContainSingle(e => e.LogicalName == "sprk_communication");
        _created.Should().ContainSingle(e => e.LogicalName == "sprk_document");
        _created.Should().ContainSingle(e => e.LogicalName == "sprk_communicationattachment");
        _uploaded.Should().ContainSingle();
        _events.SkipWhile(e => e != "file:thread").Should().Equal(
            "file:thread", "grant", "create:sprk_communicationparticipant", "create:sprk_communicationparticipant", "ownDirect", "enrich",
            "grant", "grant:files", "arrived");
    }

    /// <summary>#4504: the readers get the files before the answer, after the message's own grant ran once more (they go to the people who
    /// hold the message). The queue is not reached here, so the rest runs in the request.</summary>
    [Fact]
    public async Task SendMessage_DeferringItsPostSendWork_GrantsItsFilesBeforeTheEnrichment()
    {
        var contract = await SeedAsync("Contract.pdf");

        await Service().SendAsync(WithAttachments(contract) with { DeferPostSend = true }, Caller(), CancellationToken.None);

        _events.SkipWhile(e => e != "ownDirect").Should().Equal(
            "ownDirect", "grant", "grant:files", "enrich", "grant", "grant:files", "arrived");
    }

    /// <summary>
    /// Task 090: the attach button accepts a file by the type the browser reports, and a browser reports an allowed type for these
    /// extensions too. The pre-flight judges by extension, so it must know them, or the file uploads and every send is a 415.
    /// </summary>
    [Theory]
    [InlineData("Photo.jfif")]
    [InlineData("Notes.markdown")]
    [InlineData("server.log")]
    public async Task SendMessage_WithAnotherExtensionOfAnAllowedType_AttachesIt(string fileName)
    {
        var file = await SeedAsync(fileName);

        var response = await Service().SendAsync(WithAttachments(file), Caller(), CancellationToken.None);

        response.AttachmentCount.Should().Be(1);
        response.AttachmentsNotAttached.Should().BeNull();
    }

    /// <summary>Review fix 3: the new 413 / 415 refusals name the sprk_document id under <c>failedDocumentId</c>, as the lookup refusals do.</summary>
    [Fact]
    public async Task SendMessage_RefusedForSizeOrType_NamesTheSprkDocumentIdUnderFailedDocumentId()
    {
        var big = await SeedAsync("Deposition.pdf", reportedSize: 25 * Mb + 1);
        var unsized = await SeedAsync("Contract.pdf", reportedSize: null);
        var disallowed = await SeedAsync("setup.exe");

        var tooLarge = await RefusedBeforeTheSendAsync(WithAttachments(big));
        var noSize = await RefusedBeforeTheSendAsync(WithAttachments(unsized));
        var wrongType = await RefusedBeforeTheSendAsync(WithAttachments(disallowed));

        tooLarge.Extensions!["failedDocumentId"].Should().Be(big.Id.ToString());
        noSize.Extensions!["failedDocumentId"].Should().Be(unsized.Id.ToString());
        wrongType.Extensions!["failedDocumentId"].Should().Be(disallowed.Id.ToString());
    }

    /// <summary>Review fix 4: one document named twice (even in another letter case) is checked and stored once.</summary>
    [Fact]
    public async Task SendMessage_NamingTheSameDocumentTwice_StoresItOnce()
    {
        var contract = await SeedAsync("Contract.pdf");
        var id = contract.Id.ToString();

        var response = await Service().SendAsync(WithAttachments(id, id.ToUpperInvariant(), id), Caller(), CancellationToken.None);

        response.AttachmentCount.Should().Be(1);
        response.AttachmentsNotAttached.Should().BeNull();
        _uploaded.Select(u => u.Path).Should().Equal($"{MessageId:N}_Contract.pdf");
        _created.Should().ContainSingle(e => e.LogicalName == "sprk_communicationattachment");
        _sender.LastRequest!.Communication.Body.Should().Be("hello", "the native sender gets the typed body; the file is an attachment row");
    }

    /// <summary>Review fix 5: the generated line of an attachment-only message lists at most 10 names, then "and N more" (r4 task 022:
    /// with no transport, the line is only ever the stored body of an empty-body message).</summary>
    [Fact]
    public async Task SendMessage_WithMoreThanTenAttachments_TheFallbackLineListsTenNamesAndTheRemainderCount()
    {
        var docs = new List<SourceDoc>();
        for (var n = 1; n <= 13; n++)
            docs.Add(await SeedAsync($"File{n:00}.pdf"));

        var response = await Service().SendAsync(WithAttachments(docs.ToArray()) with { Body = "" }, Caller(), CancellationToken.None);

        response.AttachmentCount.Should().Be(13, "every file is still attached; only the line is bounded");
        var expectedNames = string.Join(", ", docs.Take(10).Select(d => d.Name));
        _created.Single(e => e.LogicalName == "sprk_communication").GetAttributeValue<string>("sprk_body")
            .Should().Be($"Attached: {expectedNames}, and 3 more");
    }

    /// <summary>Review fix 1 (#3903) on the Message pre-flight: a Dataverse fault while checking a document returns a fixed detail, not the exception text.</summary>
    [Fact]
    public async Task SendMessage_WhenTheDocumentLookupFaults_Is502AttachmentLookupFailedWithoutTheExceptionText()
    {
        var id = Guid.NewGuid().ToString();
        _documents.Setup(d => d.GetDocumentAsync(id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("dataverse tenant-secret-detail 401"));

        var refusal = await RefusedBeforeTheSendAsync(WithAttachments(id));

        refusal.StatusCode.Should().Be(502);
        refusal.Code.Should().Be("ATTACHMENT_LOOKUP_FAILED");
        refusal.Detail.Should().Contain(id).And.NotContain("tenant-secret-detail");
        refusal.Extensions!["failedDocumentId"].Should().Be(id);
    }

    /// <summary>#3903 (ADR-019), fixed here because it sits in <c>SendMessageAsync</c>: an unexpected fault's text is logged, never returned.</summary>
    [Fact]
    public async Task SendMessage_WhenTheTransportFaultsUnexpectedly_Is500WithAFixedDetailAndTheCorrelationId_NotTheExceptionText()
    {
        _sender.Fault = new InvalidOperationException("Communication:Acs:Endpoint is not configured for tenant contoso");

        var act = () => Service().SendAsync(MessageTo(OtherAddress), Caller(), CancellationToken.None);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(500);
        problem.Code.Should().Be("CHANNEL_SEND_FAILED");
        problem.Detail.Should().NotContain("Communication:Acs:Endpoint").And.Contain(Correlation);
        problem.Extensions!["correlationId"].Should().Be(Correlation);
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Exception == _sender.Fault);
    }

    // ── Rig ────────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Sends <paramref name="request"/>, expects a refusal, and asserts all three absences: no send, no message row, no attachment row.</summary>
    private async Task<SdapProblemException> RefusedBeforeTheSendAsync(SendCommunicationRequest request)
    {
        var act = () => Service().SendAsync(request, Caller(), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        _sender.Sends.Should().Be(0, "nothing is sent");
        _created.Should().NotContain(e => e.LogicalName == "sprk_communication", "no message row is created");
        _created.Should().NotContain(e => e.LogicalName == "sprk_communicationattachment" || e.LogicalName == "sprk_document",
            "no attachment row is written");
        _uploads.Invocations.Should().BeEmpty("nothing is stored");
        _spe.Verify(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never,
            "the pre-flight reads no bytes");
        return refusal;
    }

    /// <summary>A document whose row, SPE metadata and bytes are served; <paramref name="reportedSize"/> null = SPE reports none.</summary>
    private async Task<SourceDoc> SeedAsync(
        string name, long? reportedSize = 1024, string drive = SourceDrive, bool hasPointer = true, string? storedName = null,
        string? fileName = null)
    {
        var doc = new SourceDoc(Guid.NewGuid(), $"item-{Guid.NewGuid():N}", name, drive, Encoding.UTF8.GetBytes($"bytes-of-{name}"));

        _documents.Setup(d => d.GetDocumentAsync(doc.Id.ToString(), It.IsAny<CancellationToken>()))
            .Callback(() => _events.Add("check"))
            .ReturnsAsync(new DocumentEntity
            {
                Id = doc.Id.ToString(),
                Name = name,
                FileName = fileName,
                GraphDriveId = hasPointer ? drive : null,
                GraphItemId = hasPointer ? doc.ItemId : null,
            });
        await _metadata.SetFileMetadataAsync(drive, doc.ItemId, new FileHandleDto(
            Id: doc.ItemId, Name: storedName ?? name, ParentId: null, Size: reportedSize,
            CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
            ETag: null, IsFolder: false, WebUrl: null));
        _spe.Setup(s => s.DownloadFileAsync(drive, doc.ItemId, It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, _, token) =>
            {
                token.ThrowIfCancellationRequested();
                _events.Add("read");
            })
            .ReturnsAsync(() => (Stream?)new MemoryStream(doc.Bytes));
        return doc;
    }

    /// <summary>The participant index is composed, and the owner step has a Direct team to look up; without it neither step reads
    /// anything, so neither could show a cancelled token.</summary>
    private bool _indexAndOwnerStepRead;

    private CommunicationService Service()
    {
        var options = new CommunicationOptions
        {
            ApprovedSenders = Array.Empty<ApprovedSenderConfig>(),
            DefaultMailbox = "noreply@contoso.com",
            ArchiveContainerId = ArchiveDrive,
        };
        var senderValidator = new ApprovedSenderValidator(
            Options.Create(options),
            new CommunicationAccountService(
                Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
                NullLogger<CommunicationAccountService>.Instance),
            Mock.Of<IDistributedCache>(),
            NullLogger<ApprovedSenderValidator>.Instance);
        var dispatcher = new CommunicationChannelDispatcher(
            new ICommunicationChannelSender[] { _sender },
            new ICommunicationArchiver[] { new EmailArchiver(new EmlGenerationService(NullLogger<EmlGenerationService>.Instance)) });
        var comm = new Mock<ICommunicationDataverseService>();
        comm.Setup(c => c.QuerySystemUserByAzureAdOidAsync(SenderOid, It.IsAny<CancellationToken>())).ReturnsAsync(Sender);

        // "prepare": the record's owner is decided inside BuildMessageDataverseRecordAsync, before the send.
        var ownership = new RecordOwnershipResolverDouble
        {
            AnswerFor = _ =>
            {
                if (!_events.Contains("prepare"))
                    _events.Add("prepare");
                return null;
            },
        };

        // The REAL materializer over the shared Dataverse double; its own owner double and the non-secure container decision.
        var materializer = new MessageAttachmentMaterializer(
            _uploads.Object, _entities.Object, Options.Create(options), new RecordOwnershipResolverDouble(),
            NullLogger<MessageAttachmentMaterializer>.Instance, SpeScopeFactoryStub.NonSecureContainerResolver());

        var ownerStep = new DirectMessageOwnerStep(
            _directAccess.Object, _entities.Object,
            _indexAndOwnerStepRead
                ? new DirectMessageOwnerTeamDouble().WithDirectTeam(Guid.NewGuid()).Lookup()
                : DirectMessageOwnerTeamDouble.Unconfigured(),
            new OwnerStepLog(_events),
            recordShares: _shares.Object);

        var scopes = SpeScopeFactoryStub.Create(
            _spe.Object, SpeScopeFactoryStub.NonSecureContainerResolver(), SourceWorld(),
            messageAttachmentMaterializer: materializer, documentNarrowing: NothingNarrowed);

        return new CommunicationService(
            dispatcher,
            senderValidator,
            comm.Object,
            _entities.Object,
            _documents.Object,
            null!, // CommunicationAccountService: not reached on the message path
            null!, // JobSubmissionService: not reached on the message path
            _enrichment.Object,
            Options.Create(options),
            CoreAncestorResolverFixtures.Inert(),
            ownership,
            _log,
            new Mock<IThreadResolver>(MockBehavior.Strict).Object, // the pair route files the message; the resolver is not reached
            scopeFactory: _failTheStoreScopeDisposal ? new FaultingStoreScopes(scopes) : scopes,
            directThreadAccess: _directAccess.Object,
            participantIndexer: _indexAndOwnerStepRead
                ? new CommunicationParticipantIndexer(
                    comm.Object, _entities.Object, new RecordOwnershipResolverDouble(), NullLogger<CommunicationParticipantIndexer>.Instance)
                : null,
            arrivedProducer: ArrivedProducer(),
            recordShares: _shares.Object,
            contactIdentities: Directory(),
            directMessageOwnerStep: ownerStep);
    }

    private bool _failTheStoreScopeDisposal;

    /// <summary>Scopes whose disposal faults once they have handed out the materializer (the store step's scopes, no other).</summary>
    private sealed class FaultingStoreScopes(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory inner)
        : Microsoft.Extensions.DependencyInjection.IServiceScopeFactory
    {
        public Microsoft.Extensions.DependencyInjection.IServiceScope CreateScope() => new Scope(inner.CreateScope());

        private sealed class Scope(Microsoft.Extensions.DependencyInjection.IServiceScope inner)
            : Microsoft.Extensions.DependencyInjection.IServiceScope, IServiceProvider
        {
            private bool _stores;

            public IServiceProvider ServiceProvider => this;

            public object? GetService(Type serviceType)
            {
                _stores |= serviceType == typeof(MessageAttachmentMaterializer);
                return inner.ServiceProvider.GetService(serviceType);
            }

            public void Dispose()
            {
                inner.Dispose();
                if (_stores)
                    throw new ObjectDisposedException("simulated fault while closing the scope");
            }
        }
    }

    /// <summary>
    /// The REAL resolver over a document world in which the root business unit stamps <see cref="SourceDrive"/> (and claims every
    /// <c>drive-…</c> container): each source is an unfiled document there, so task 005's secure-source rule (FR-09 (a)) decides it
    /// "not secure" from the same answers the pointer check uses.
    /// </summary>
    private static RecordContainerResolver SourceWorld()
    {
        var world = new TestRecordContainerResolver.DocumentPointerWorld { RootClaims = c => c.StartsWith("drive-", StringComparison.Ordinal) };
        world.BusinessUnits[TestRecordContainerResolver.PointerWorldRootBusinessUnit] = (null, SourceDrive);
        return world.Build();
    }

    /// <summary>THE document narrowing as it answers for ordinary documents (task 005, FR-09 (b)): nothing is narrowed.</summary>
    private static readonly EA.InternalRouteDocumentNarrowing NothingNarrowed = (ids, _) => Task.FromResult(
        EA.DocumentNarrowingResult.NotNarrowed(ids.Select(id => new EA.DocumentNarrowingRow(id, EA.DocumentPermission.NotNarrowed, Guid.Empty, Guid.Empty))));

    private static SendCommunicationRequest MessageTo(params string[] to) => new()
    {
        To = to,
        Subject = "Attachments",
        Body = "hello",
        BodyFormat = BodyFormat.PlainText,
        CommunicationType = CommunicationType.Message,
        CorrelationId = Correlation,
    };

    private static SendCommunicationRequest WithAttachments(params SourceDoc[] docs) =>
        WithAttachments(docs.Select(d => d.Id.ToString()).ToArray());

    private static SendCommunicationRequest WithAttachments(params string[] documentIds) =>
        MessageTo(OtherAddress) with { AttachmentDocumentIds = documentIds };

    private static HttpContext Caller() => new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("oid", SenderOid), new Claim("preferred_username", SenderAddress) }, "test")),
    };

    private static Entity ThreadRow(Guid owner) => new(ThreadLookup, DirectThread)
    {
        ["sprk_threadtype"] = new OptionSetValue(ThreadTypeDirect),
        ["sprk_privacystate"] = new OptionSetValue(100000000),
        ["ownerid"] = new EntityReference("systemuser", owner),
    };

    private static DataversePrincipalAccess UserShare(Guid systemUserId) =>
        new(DataversePrincipalRef.User(systemUserId), 1, DateTimeOffset.UtcNow);

    /// <summary>The internal-user email read: one enabled systemuser per address.</summary>
    private static EA.IContactIdentityStore Directory()
    {
        var store = new Mock<EA.IContactIdentityStore>(MockBehavior.Strict);
        store
            .Setup(s => s.FindEnabledSystemUsersByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string email, CancellationToken _) => EA.SystemUserEmailLookup.Of(
                new[] { (Sender, SenderAddress), (Other, OtherAddress) }
                    .Where(u => string.Equals(u.Item2, email, StringComparison.OrdinalIgnoreCase))
                    .Select(u => new EA.SystemUserEmailRow(u.Item1, false, u.Item2, null))
                    .ToArray()));
        return store.Object;
    }

    private static EntityCollection SystemUsers(QueryExpression query)
    {
        if (query.Criteria.Conditions.Any(c => c.AttributeName == "sprk_communicationuserid"))
            return new EntityCollection();

        var ids = query.Criteria.Conditions.Single(c => c.AttributeName == "systemuserid").Values.Cast<Guid>();
        return new EntityCollection(ids.Select(id => new Entity("systemuser", id) { ["isdisabled"] = false }).ToList());
    }

    /// <summary>The REAL arrived producer; its first act re-reads the communication, which marks the step.</summary>
    private CommunicationArrivedProducer ArrivedProducer()
    {
        var reads = new Mock<IGenericEntityService>();
        reads.Setup(r => r.RetrieveAsync("sprk_communication", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string[] _, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                _events.Add("arrived");
                return Task.FromResult(new Entity("sprk_communication", id));
            });
        static T Unused<T>() => (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T));
        return new CommunicationArrivedProducer(
            reads.Object,
            Unused<CommunicationFanOutTargetingService>(),
            Unused<Sprk.Bff.Api.Services.Notifications.OutboxService>(),
            Unused<Sprk.Bff.Api.Services.Notifications.SignalRDeliveryService>(),
            Mock.Of<Sprk.Bff.Api.Services.Ai.PublicContracts.IActionSeam>(),
            Mock.Of<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(), // never reached: the producer stops at the thread read
            NullLogger<CommunicationArrivedProducer>.Instance);
    }

    /// <summary>The transport double: records the send, its place in the order and its request; optionally faults.</summary>
    private sealed class RecordingSender(List<string> events) : ICommunicationChannelSender
    {
        public CommunicationType SupportedType => CommunicationType.Message;

        public int Sends { get; private set; }

        public ChannelSendRequest? LastRequest { get; private set; }

        public Exception? Fault { get; set; }

        /// <summary>Runs once the transport has accepted the message (a test cancels the request's token here: a client disconnect).</summary>
        public Action? AfterAccepted { get; set; }

        public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default)
        {
            if (Fault is not null)
                throw Fault;
            Sends++;
            LastRequest = request;
            events.Add("send");
            AfterAccepted?.Invoke();
            return Task.FromResult(new ChannelSendResult { FromAddress = "8:acs:sender-identity", ProviderMessageId = "1790000000000" });
        }
    }

    /// <summary>
    /// Marks "ownDirect" when <c>OwnDirectAfterContentAsync</c> reaches its owner decision: with no Direct team configured it logs that
    /// the message keeps its owner, a line only that step writes (as in the task 001 characterization rig). With one configured it
    /// first looks the team up, then logs that the message (which this rig does not serve to it) could not be read.
    /// </summary>
    private sealed class OwnerStepLog(List<string> events) : ILogger<DirectMessageOwnerStep>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var line = formatter(state, exception);
            if (line.Contains("keeps its owner: no Direct message owner team is configured")
                || line.Contains("keeps its owner: it could not be read before its Direct owner write"))
                events.Add("ownDirect");
        }
    }
}
