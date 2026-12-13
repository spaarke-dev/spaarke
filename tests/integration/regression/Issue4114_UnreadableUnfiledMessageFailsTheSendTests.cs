using System.Security.Claims;
using System.Text;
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
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Communication.Threads;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using EA = Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// Regression for #4114 (owner decision 2026-12-12): an outbound Direct Message send filed under no record and NOT routed to its
/// pair (several recipients, an address that is not an active user, a Private pair) must get a new Direct thread owned by the
/// sender, whose Direct grant is the only thing that lets anyone, the sender included, read the message. Thread resolution is
/// non-fatal, so when that create faulted the send still answered 200 with a message nobody could read. Now that send fails with
/// 503 <see cref="CommunicationService.MessageNotSavedCode"/>, after undoing what it stored: each attachment (its
/// <c>sprk_communicationattachment</c> row, its <c>sprk_document</c>, its SPE item), then the <c>sprk_communication</c> row; and
/// no enrichment, owner step or notification runs. A send that resolves its thread, and a send filed under a record whose thread
/// fails, are unchanged.
/// </summary>
/// <remarks>
/// Driven through <see cref="CommunicationService.SendAsync"/> with the REAL attachment check, read and
/// <see cref="MessageAttachmentMaterializer"/> and the REAL <see cref="CommunicationArrivedProducer"/>. Doubled at module boundaries:
/// the thread resolver (it answers null, throws or resolves), the Dataverse boundary, the document row read, the SPE facade, the
/// materializer's upload facade, the Direct thread access service, the enrichment service and the transport. The rig follows
/// <see cref="CommunicationServiceMessageAttachmentSendTests"/> and <see cref="CommunicationServiceMessageSendCharacterizationTests"/>;
/// the multi-record arrange is inherent to a send that writes a message and its attachment rows.
/// </remarks>
public class Issue4114_UnreadableUnfiledMessageFailsTheSendTests
{
    private const string SenderOid = "11111111-1111-1111-1111-111111111111";
    private const string SenderAddress = "sender@contoso.com";
    private const string OtherAddress = "other@contoso.com";
    private const string ThirdAddress = "third@contoso.com";
    private const string Correlation = "corr-4114";
    private const string SourceDrive = "drive-bu-north";
    private const string ArchiveDrive = "b!archive-drive";
    private const string ThreadLookup = "sprk_communicationthread";

    private static readonly Guid Sender = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Other = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid DirectThread = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid MessageId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid Matter = Guid.Parse("4d4d4d4d-4444-4444-4444-444444444444");
    private static readonly Guid DocumentRowId = Guid.Parse("d0c00000-0000-0000-0000-000000000001");
    private static readonly Guid AttachmentRowId = Guid.Parse("a7700000-0000-0000-0000-000000000001");

    /// <summary>Every write and delete the send makes, in order (one send per test).</summary>
    private readonly List<string> _events = new();

    private readonly Mock<IGenericEntityService> _entities = new();
    private readonly Mock<IDirectThreadAccessService> _directAccess = new();
    private readonly Mock<IDataverseRecordShareService> _shares = new();
    private readonly Mock<IDocumentDataverseService> _documents = new();
    private readonly Mock<ICommunicationEnrichmentService> _enrichment = new();
    private readonly Mock<ISpeFileOperations> _uploads = new();
    private readonly Mock<IThreadResolver> _resolver = new();
    private readonly Mock<SpeFileStore> _spe;
    private readonly GraphMetadataCache _metadata;
    private readonly CapturingLogger<CommunicationService> _log = new();
    private readonly List<Guid> _arrivedReads = new();
    private Entity _messageRow = new("sprk_communication", MessageId)
    {
        ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Message),
        ["sprk_sentby"] = new EntityReference("systemuser", Sender),
    };
    private bool _failTheMessageDelete;

    public Issue4114_UnreadableUnfiledMessageFailsTheSendTests()
    {
        _entities
            .Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity entity, CancellationToken _) =>
            {
                _events.Add("create:" + entity.LogicalName);
                return Task.FromResult(entity.LogicalName switch
                {
                    "sprk_communication" => MessageId,
                    "sprk_document" => DocumentRowId,
                    "sprk_communicationattachment" => AttachmentRowId,
                    _ => DirectThread,
                });
            });
        _entities
            .Setup(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((string logicalName, Guid id, CancellationToken _) =>
            {
                _events.Add($"delete:{logicalName}:{id}");
                if (logicalName == "sprk_communication" && _failTheMessageDelete)
                    throw new HttpRequestException("simulated Dataverse fault on the message delete");
                return Task.CompletedTask;
            });
        _entities
            .Setup(e => e.RetrieveAsync("sprk_communication", MessageId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _messageRow);
        _entities
            .Setup(e => e.UpdateAsync("sprk_communication", MessageId, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _entities
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "systemuser"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                if (q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_communicationuserid"))
                    return new EntityCollection();
                var ids = q.Criteria.Conditions.Single(c => c.AttributeName == "systemuserid").Values.Cast<Guid>();
                return new EntityCollection(ids.Select(id => new Entity("systemuser", id) { ["isdisabled"] = false }).ToList());
            });

        _directAccess
            .Setup(d => d.GrantMessageAccessAsync(It.IsAny<Guid>(), It.IsAny<ThreadAssignment>(), It.IsAny<CancellationToken>()))
            .Callback(() => _events.Add("grant"))
            .Returns(Task.CompletedTask);

        _enrichment
            .Setup(e => e.EnrichAsync(
                It.IsAny<Guid>(), It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback(() => _events.Add("enrich"))
            .Returns(Task.CompletedTask);

        _uploads
            .Setup(u => u.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, Stream _, CancellationToken _) =>
            {
                _events.Add("upload");
                return new FileHandleDto(
                    Id: "copy-1", Name: path, ParentId: null, Size: 10,
                    CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
                    ETag: null, IsFolder: false, WebUrl: null);
            });
        _uploads
            .Setup(u => u.DeleteFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((string drive, string item, CancellationToken _) => _events.Add($"spe-delete:{drive}:{item}"))
            .ReturnsAsync(true);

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

    // ── Must fire: the unfiled, not-routed send that joined no thread fails, and what it stored is undone ─────────────────

    [Theory]
    [InlineData(false)] // the resolver answers no thread (it swallows its own faults)
    [InlineData(true)]  // the resolver throws (the send's catch answers no thread)
    public async Task SendMessage_UnfiledNotRoutedSendWhoseThreadIsNotCreated_Is503MessageNotSaved_DeletesTheMessage_AndNotifiesNobody(
        bool resolverThrows)
    {
        ResolverJoinsNoThread(resolverThrows);

        var act = () => Service().SendAsync(MessageTo(OtherAddress, ThirdAddress), Caller(), CancellationToken.None);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(503);
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        problem.Title.Should().Be("Message Not Sent");
        problem.Detail.Should().Be("The message could not be saved, so it was not sent. Try again.");
        problem.Extensions.Should().ContainKey("correlationId");

        _events.Should().Equal("create:sprk_communication", $"delete:sprk_communication:{MessageId}");
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
        _arrivedReads.Should().BeEmpty("a failed send notifies nobody");
        _enrichment.Invocations.Should().BeEmpty("no later step runs for a failed send");
        _directAccess.Verify(
            d => d.GrantMessageAccessAsync(It.IsAny<Guid>(), It.IsAny<ThreadAssignment>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendMessage_UnfiledNotRoutedSendWithAnAttachmentWhoseThreadIsNotCreated_DeletesTheLinkRowDocumentAndSpeItemBeforeTheMessage()
    {
        ResolverJoinsNoThread(throws: false);
        var docId = await SeedAsync("Contract.pdf");

        var act = () => Service().SendAsync(
            MessageTo(OtherAddress, ThirdAddress) with { AttachmentDocumentIds = new[] { docId } }, Caller(), CancellationToken.None);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(503);
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _events.Should().Equal(
            "create:sprk_communication",
            "upload",
            "create:sprk_document",
            "create:sprk_communicationattachment",
            $"delete:sprk_communicationattachment:{AttachmentRowId}", // the link row first ...
            $"delete:sprk_document:{DocumentRowId}",                  // ... then the document ...
            $"spe-delete:{ArchiveDrive}:copy-1",                      // ... then the bytes no row points at any more ...
            $"delete:sprk_communication:{MessageId}");                // ... then the message row
        _arrivedReads.Should().BeEmpty();
        _enrichment.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task SendMessage_UnfiledNotRoutedSendWhoseThreadIsNotCreatedAndWhoseMessageDeleteFails_IsStill503_AndLogsTheLeftoverAsAnError()
    {
        ResolverJoinsNoThread(throws: false);
        _failTheMessageDelete = true;

        var act = () => Service().SendAsync(MessageTo(OtherAddress, ThirdAddress), Caller(), CancellationToken.None);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(503);
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _log.Entries.Should().Contain(e =>
            e.Level == LogLevel.Error
            && e.Exception is HttpRequestException
            && e.Message.Contains("could not be deleted", StringComparison.Ordinal)
            && e.Message.Contains(MessageId.ToString(), StringComparison.Ordinal));
        _arrivedReads.Should().BeEmpty();
    }

    [Fact]
    public async Task SendMessage_WhoseAttachmentLinkRowCannotBeDeleted_KeepsItsDocumentAndBytes_AndIsStill503()
    {
        // No row may be left pointing at nothing: when the link row stays, its document and SPE item stay with it.
        ResolverJoinsNoThread(throws: false);
        _entities
            .Setup(e => e.DeleteAsync("sprk_communicationattachment", AttachmentRowId, It.IsAny<CancellationToken>()))
            .Callback(() => _events.Add($"delete:sprk_communicationattachment:{AttachmentRowId}"))
            .ThrowsAsync(new HttpRequestException("simulated Dataverse fault on the link-row delete"));
        var docId = await SeedAsync("Contract.pdf");

        var act = () => Service().SendAsync(
            MessageTo(OtherAddress, ThirdAddress) with { AttachmentDocumentIds = new[] { docId } }, Caller(), CancellationToken.None);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(503);
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _events.Should().NotContain(e => e.StartsWith("delete:sprk_document", StringComparison.Ordinal));
        _events.Should().NotContain(e => e.StartsWith("spe-delete:", StringComparison.Ordinal));
    }

    // ── Must not fire ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SendMessage_UnfiledNotRoutedSendWhoseClientDisconnectsDuringTheThreadStep_IsKept_AndDeletesNothing()
    {
        // A disconnect after the message is written must not lose it (#4114 review): the thread step ignores the request token.
        using var disconnect = new CancellationTokenSource();
        _resolver
            .Setup(r => r.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .Returns((ThreadResolutionRequest _, CancellationToken token) =>
            {
                disconnect.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.FromResult<ThreadAssignment?>(ThreadAssignment.Direct(DirectThread));
            });

        var act = () => Service().SendAsync(MessageTo(OtherAddress, ThirdAddress), Caller(), disconnect.Token);

        await act.Should().NotThrowAsync();
        _entities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendMessage_UnfiledNotRoutedSendWhoseThreadResolves_Is200WithRecipientsNotReached_AndDeletesNothing()
    {
        _resolver
            .Setup(r => r.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ThreadAssignment.Direct(DirectThread));

        var response = await Service().SendAsync(MessageTo(OtherAddress, ThirdAddress), Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        response.Status.Should().Be(CommunicationStatus.Send);
        response.RecipientsNotReached.Should().BeEquivalentTo(new[]
        {
            new { Address = OtherAddress, Reason = RecipientNotReached.SeveralRecipients },
            new { Address = ThirdAddress, Reason = RecipientNotReached.SeveralRecipients },
        });
        _entities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _enrichment.Invocations.Should().NotBeEmpty("the send carries on past the thread step");
    }

    [Fact]
    public async Task SendMessage_FiledUnderARecordWhoseThreadIsNotResolved_StillSucceeds_AndDeletesNothing()
    {
        ResolverJoinsNoThread(throws: false);
        _messageRow["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter);

        var response = await Service().SendAsync(
            MessageTo(OtherAddress) with
            {
                Associations = new[] { new CommunicationAssociation { EntityType = "sprk_matter", EntityId = Matter } },
            },
            Caller(),
            CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        response.Status.Should().Be(CommunicationStatus.Send);
        response.RecipientsNotReached.Should().BeNull();
        _entities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendMessage_NamingAThreadWhoseStampFails_StillSucceeds_AndDeletesNothing()
    {
        // A send that names a ThreadId is filed by the sender's choice of thread, not by the resolver; its stamp fault stays
        // non-fatal. Guards the trigger against being narrowed to "joined no thread" alone.
        _entities
            .Setup(e => e.UpdateAsync(
                "sprk_communication", MessageId,
                It.Is<Dictionary<string, object>>(d => d.ContainsKey(ThreadLookup)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("simulated Dataverse fault on the thread stamp"));

        var response = await Service().SendAsync(
            MessageTo(OtherAddress) with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        response.Status.Should().Be(CommunicationStatus.Send);
        _entities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _resolver.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task SendMessage_UnfiledNotRoutedSendWhoseThreadIsNotCreated_LogsTheErrorWithItsEventCode()
    {
        ResolverJoinsNoThread(throws: false);

        var act = () => Service().SendAsync(MessageTo(OtherAddress, ThirdAddress), Caller(), CancellationToken.None);

        await act.Should().ThrowAsync<SdapProblemException>();
        _log.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Error
            && e.Message.Contains(CommunicationService.UnreadableMessageFailedEventCode, StringComparison.Ordinal)
            && e.Message.Contains(MessageId.ToString(), StringComparison.Ordinal));
    }

    // ── The resolver removes a new Direct thread the message was not filed into ─────────────────────────────────────────

    [Fact]
    public async Task ResolveAndAssign_NewDirectThreadWhoseFilingWriteFails_DeletesTheThread_AndAnswersNoThread()
    {
        var resolver = ResolverOverAMessage(regarding: null, out var resolverEntities);

        var assignment = await resolver.ResolveAndAssignAsync(ResolutionRequest(), CancellationToken.None);

        assignment.Should().BeNull("the message was not filed into the thread");
        VerifyCreatedAndFilingAttempted(resolverEntities);
        resolverEntities.Verify(e => e.DeleteAsync(ThreadLookup, DirectThread, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task ResolveAndAssign_NewRecordThreadWhoseFilingWriteFails_KeepsTheThread()
    {
        // A record thread is owned by its record's team and is the record's conversation, readable there; only a Direct thread is
        // removed.
        var resolver = ResolverOverAMessage(regarding: Matter, out var resolverEntities);

        var assignment = await resolver.ResolveAndAssignAsync(ResolutionRequest(), CancellationToken.None);

        assignment.Should().BeNull();
        VerifyCreatedAndFilingAttempted(resolverEntities);
        resolverEntities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>The thread was created and the filing write was tried, so the test exercised the step after the create.</summary>
    private static void VerifyCreatedAndFilingAttempted(Mock<IGenericEntityService> entities)
    {
        entities.Verify(
            e => e.CreateAsync(It.Is<Entity>(x => x.LogicalName == ThreadLookup), It.IsAny<CancellationToken>()), Times.Once);
        entities.Verify(
            e => e.UpdateAsync(
                "sprk_communication", MessageId,
                It.Is<Dictionary<string, object>>(d => d.ContainsKey(ThreadLookup)), It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    /// <summary>The REAL <see cref="ThreadResolver"/>: its strategy answers "create", the create lands, the filing write faults.</summary>
    private static ThreadResolver ResolverOverAMessage(Guid? regarding, out Mock<IGenericEntityService> entities)
    {
        entities = new Mock<IGenericEntityService>();
        var message = new Entity("sprk_communication", MessageId);
        if (regarding is { } matter)
        {
            message["sprk_regardingmatter"] = new EntityReference("sprk_matter", matter);
            message["sprk_regardingrecordid"] = matter.ToString();
        }

        entities
            .Setup(e => e.RetrieveAsync("sprk_communication", MessageId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(message);
        entities
            .Setup(e => e.CreateAsync(It.Is<Entity>(x => x.LogicalName == ThreadLookup), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DirectThread);
        entities
            .Setup(e => e.UpdateAsync("sprk_communication", MessageId, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("simulated Dataverse fault on the filing write"));

        return new ThreadResolver(
            new IThreadKeyStrategy[] { new CreatingStrategy() }, entities.Object, new RecordOwnershipResolverDouble(),
            NullLogger<ThreadResolver>.Instance);
    }

    private static ThreadResolutionRequest ResolutionRequest() => new()
    {
        CommunicationId = MessageId,
        ChannelType = CommunicationType.Message,
        Direction = CommunicationDirection.Outgoing,
        Message = new NormalizedMessage { Direction = CommunicationDirection.Outgoing, Subject = "Issue 4114" },
    };

    private sealed class CreatingStrategy : IThreadKeyStrategy
    {
        public CommunicationType SupportedType => CommunicationType.Message;

        public Task<ThreadKeyResolution> ResolveAsync(ThreadResolutionRequest request, CancellationToken ct) =>
            Task.FromResult(ThreadKeyResolution.CreateNew);

        public Task OnThreadCreatedAsync(Guid threadId, ThreadResolutionRequest request, CancellationToken ct) => Task.CompletedTask;
    }

    // ── Rig ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private void ResolverJoinsNoThread(bool throws)
    {
        var setup = _resolver.Setup(r => r.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()));
        if (throws)
            setup.ThrowsAsync(new InvalidOperationException("simulated fault creating the new Direct thread"));
        else
            setup.ReturnsAsync((ThreadAssignment?)null);
    }

    /// <summary>A document whose row, SPE metadata and bytes are served from <see cref="SourceDrive"/>.</summary>
    private async Task<string> SeedAsync(string name)
    {
        var id = Guid.NewGuid();
        var itemId = $"item-{Guid.NewGuid():N}";
        var bytes = Encoding.UTF8.GetBytes($"bytes-of-{name}");
        _documents.Setup(d => d.GetDocumentAsync(id.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity { Id = id.ToString(), Name = name, GraphDriveId = SourceDrive, GraphItemId = itemId });
        await _metadata.SetFileMetadataAsync(SourceDrive, itemId, new FileHandleDto(
            Id: itemId, Name: name, ParentId: null, Size: 1024,
            CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
            ETag: null, IsFolder: false, WebUrl: null));
        _spe.Setup(s => s.DownloadFileAsync(SourceDrive, itemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => (Stream?)new MemoryStream(bytes));
        return id.ToString();
    }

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
            new ICommunicationChannelSender[] { new NativeMessageSender() },
            new ICommunicationArchiver[] { new EmailArchiver(new EmlGenerationService(NullLogger<EmlGenerationService>.Instance)) });
        var comm = new Mock<ICommunicationDataverseService>();
        comm.Setup(c => c.QuerySystemUserByAzureAdOidAsync(SenderOid, It.IsAny<CancellationToken>())).ReturnsAsync(Sender);

        var materializer = new MessageAttachmentMaterializer(
            _uploads.Object, _entities.Object, Options.Create(options), new RecordOwnershipResolverDouble(),
            NullLogger<MessageAttachmentMaterializer>.Instance, SpeScopeFactoryStub.NonSecureContainerResolver());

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
            new RecordOwnershipResolverDouble(),
            _log,
            _resolver.Object,
            scopeFactory: SpeScopeFactoryStub.Create(
                _spe.Object, SpeScopeFactoryStub.NonSecureContainerResolver(), SourceWorld(),
                messageAttachmentMaterializer: materializer, documentNarrowing: NothingNarrowed),
            directThreadAccess: _directAccess.Object,
            arrivedProducer: ArrivedProducer(),
            recordShares: _shares.Object,
            contactIdentities: Directory());
    }

    private static RecordContainerResolver SourceWorld()
    {
        var world = new TestRecordContainerResolver.DocumentPointerWorld { RootClaims = c => c.StartsWith("drive-", StringComparison.Ordinal) };
        world.BusinessUnits[TestRecordContainerResolver.PointerWorldRootBusinessUnit] = (null, SourceDrive);
        return world.Build();
    }

    private static readonly EA.InternalRouteDocumentNarrowing NothingNarrowed = (ids, _) => Task.FromResult(
        EA.DocumentNarrowingResult.NotNarrowed(ids.Select(id => new EA.DocumentNarrowingRow(id, EA.DocumentPermission.NotNarrowed, Guid.Empty, Guid.Empty))));

    private static SendCommunicationRequest MessageTo(params string[] to) => new()
    {
        To = to,
        Subject = "Issue 4114",
        Body = "hello",
        BodyFormat = BodyFormat.PlainText,
        CommunicationType = CommunicationType.Message,
        CorrelationId = Correlation,
    };

    private static HttpContext Caller() => new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("oid", SenderOid), new Claim("preferred_username", SenderAddress) }, "test")),
    };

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

    /// <summary>The REAL arrived producer; its first act re-reads the communication, which records the notification.</summary>
    private CommunicationArrivedProducer ArrivedProducer()
    {
        var reads = new Mock<IGenericEntityService>();
        reads.Setup(r => r.RetrieveAsync("sprk_communication", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string[] _, CancellationToken _) =>
            {
                _arrivedReads.Add(id);
                return Task.FromResult(new Entity("sprk_communication", id));
            });
        static T Unused<T>() => (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T));
        return new CommunicationArrivedProducer(
            reads.Object,
            Unused<CommunicationFanOutTargetingService>(),
            Unused<Sprk.Bff.Api.Services.Notifications.OutboxService>(),
            Unused<Sprk.Bff.Api.Services.Notifications.SignalRDeliveryService>(),
            Mock.Of<Sprk.Bff.Api.Services.Ai.PublicContracts.IActionSeam>(),
            Mock.Of<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(), // #4177: the recipient access lease; unused here
            NullLogger<CommunicationArrivedProducer>.Instance);
    }

    /// <summary>The Spaarke-native Message sender: transmits nothing (the record is the delivery).</summary>
    private sealed class NativeMessageSender : ICommunicationChannelSender
    {
        public CommunicationType SupportedType => CommunicationType.Message;

        public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChannelSendResult { FromAddress = SenderAddress, ProviderMessageId = "native" });
    }
}
