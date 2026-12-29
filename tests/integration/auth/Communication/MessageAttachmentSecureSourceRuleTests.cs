using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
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
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using DV = Sprk.Bff.Api.Services.Dataverse;
using EA = Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// messaging-communication-app-r4 task 005, FR-09 (#3881): "a copy is as protected as its source". The Message send copies each
/// attached document into a NEW <c>sprk_document</c> in the message's container, readable by every reader of the message, so the
/// pre-flight refuses (422 <c>ATTACHMENT_SOURCE_PROTECTED</c>, nothing sent or written) when
/// <list type="bullet">
/// <item><b>(a)</b> the source sits in a SECURE record's container and the message's container differs; or</item>
/// <item><b>(b) layer 1</b> the source is Restricted or under a Restricted parent and a participant (the sender, To, Cc, Bcc) is
/// flagged external or is an outside recipient.</item>
/// </list>
/// Both rules fail closed. The rule as decided by unified-access-control-r2 on 2026-12-08 (project notes/decisions.md).
/// </summary>
/// <remarks>
/// <para><b>What is real.</b> <see cref="CommunicationService.SendAsync"/> on the outbound Direct pair route with the REAL check
/// step; the REAL <see cref="RecordContainerResolver"/> over a Dataverse world (the document pointer check, the source's secure
/// container — the email archive's composition — and, through the REAL <see cref="CommunicationContainerResolver"/>, the message's
/// destination over the PREPARED row); THE REAL document narrowing (<see cref="EA.ExternalDocumentNarrowing.ReadAndDecideAsync"/>)
/// over an in-memory OData world, so "Restricted" and "under a Restricted parent" are decided by uac-r2's own decision, not
/// scripted here; the REAL 197b user-flag read (<see cref="EA.RestrictedExternalShareRemover.ReadUsersAsync"/>) over an in-memory
/// <c>systemusers</c> table; and the REAL <see cref="MessageAttachmentMaterializer"/> for the sends that pass.</para>
/// <para><b>What is doubled.</b> Only module boundaries: the Dataverse entity service, the document row read, the SPE facade's
/// metadata cache and download, the materializer's upload, the Direct thread access service, the e-mail directory
/// (<see cref="EA.IContactIdentityStore"/>), enrichment and the transport.</para>
/// <para><b>Inherent multi-record arrange (B15).</b> Every case needs a document world, a narrowing world and a user table that
/// agree on the same document and participants; the arrange is shared in the rig and each test states only what differs.</para>
/// </remarks>
public class MessageAttachmentSecureSourceRuleTests
{
    private const string SenderOid = "11111111-1111-1111-1111-111111111111";
    private const string SenderAddress = "sender@contoso.com";
    private const string OtherAddress = "other@contoso.com";
    private const string ExternalAddress = "partner@lawfirm.example";
    private const string OutsideAddress = "client@outside.example";
    private const string Correlation = "corr-r4-005-fr09";
    private const string BusinessUnitDrive = "drive-bu-north";
    private const string ArchiveDrive = "b!archive-drive";
    private const string SecureMatterContainer = "b!secure-matter-container";
    private const string SecureProjectContainer = "b!secure-project-container";
    private const string ThreadLookup = "sprk_communicationthread";
    private const int ThreadTypeDirect = 100000001;
    private const int StandardPermission = 100000000;
    private const int RestrictedPermission = 100000002;
    private const int OpenThread = 100000000;

    private static readonly Guid Sender = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Other = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid ExternalUser = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid DirectThread = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid MessageId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid SecureMatter = Guid.Parse("77777777-0000-4000-8000-000000000005");
    private static readonly Guid SecureProject = Guid.Parse("77777777-1111-4000-8000-000000000005");
    private static readonly Guid PlainMatter = Guid.Parse("77777777-2222-4000-8000-000000000005");
    private static readonly Guid UnreadableMatter = Guid.Parse("77777777-3333-4000-8000-000000000005");

    internal sealed record SourceDoc(Guid Id, string ItemId, string Name, string Drive);

    private readonly Mock<IGenericEntityService> _entities = new();
    private readonly Mock<IDirectThreadAccessService> _directAccess = new();
    private readonly Mock<IDataverseRecordShareService> _shares = RecordShareDoubles.SenderCanRead();
    private readonly Mock<IDocumentDataverseService> _documents = new();
    private readonly Mock<ISpeFileOperations> _uploads = new();
    /// <summary>Strict: a pair-routed send never asks it. A test whose send is not routed sets up the sender's new Direct thread.</summary>
    private readonly Mock<IThreadResolver> _resolver = new(MockBehavior.Strict);
    private readonly Mock<SpeFileStore> _spe;
    private readonly GraphMetadataCache _metadata;
    private readonly RecordingSender _sender = new();
    private readonly CapturingLogger<CommunicationService> _log = new();
    private readonly List<Entity> _created = new();

    /// <summary>The containers world: the root business unit stamps <see cref="BusinessUnitDrive"/>; a secure matter and project own theirs.</summary>
    private readonly TestRecordContainerResolver.DocumentPointerWorld _world;

    /// <summary>THE narrowing's world: the <c>sprk_documents</c> (and communication) rows it reads by id.</summary>
    private readonly NarrowingWorld _narrowing = new();

    /// <summary>The 197b user read's table: every participant, with its stored <c>sprk_isexternal</c>.</summary>
    private readonly SystemUsersTable _users = new();

    private Entity _threadRow = ThreadRow(owner: Sender);
    private List<DataversePrincipalAccess> _threadShares = new() { UserShare(Other) };

    public MessageAttachmentSecureSourceRuleTests()
    {
        _world = new TestRecordContainerResolver.DocumentPointerWorld { RootClaims = c => c.StartsWith("drive-", StringComparison.Ordinal) };
        _world.BusinessUnits[TestRecordContainerResolver.PointerWorldRootBusinessUnit] = (null, BusinessUnitDrive);
        SecureRecord("sprk_matter", SecureMatter, SecureMatterContainer);
        SecureRecord("sprk_project", SecureProject, SecureProjectContainer);
        _world.Rows[("sprk_matter", PlainMatter)] = new Entity("sprk_matter", PlainMatter)
        {
            ["sprk_issecure"] = false,
            ["owningbusinessunit"] = new EntityReference("businessunit", TestRecordContainerResolver.PointerWorldRootBusinessUnit),
        };

        _users.Add(Sender, isExternal: false);
        _users.Add(Other, isExternal: false);
        _users.Add(ExternalUser, isExternal: true);

        _entities
            .Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity entity, CancellationToken _) =>
            {
                _created.Add(entity);
                if (entity.LogicalName == "sprk_communication")
                {
                    // The saved row, as the materializer's container decision reads it after the send.
                    var saved = new Entity("sprk_communication", MessageId);
                    foreach (var attribute in entity.Attributes)
                        saved[attribute.Key] = attribute.Value;
                    _world.Rows[("sprk_communication", MessageId)] = saved;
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
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "systemuser"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => SystemUsers(q));

        _shares
            .Setup(s => s.GetPrincipalAccessOrThrowAsync(ThreadLookup, DirectThread, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _threadShares.ToList());
        _shares
            .Setup(s => s.GetPrincipalAccessAsync(ThreadLookup, DirectThread, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _threadShares.ToList());

        _directAccess
            .Setup(d => d.FindOrCreateDirectThreadAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid caller, Guid other, CancellationToken _) =>
            {
                _threadRow = ThreadRow(caller);
                _threadShares = new() { UserShare(other) };
                return DirectThread;
            });
        // The join's grant decides who reads a message with no pair, as the Direct thread access service does.
        _directAccess
            .Setup(d => d.GrantMessageAccessAsync(It.IsAny<Guid>(), It.IsAny<ThreadAssignment>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, ThreadAssignment, CancellationToken>((_, assignment, _) => assignment.JoinReaders?.Decide([Sender]))
            .Returns(Task.CompletedTask);

        _uploads
            .Setup(u => u.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string drive, string path, Stream _, CancellationToken _) => new FileHandleDto(
                Id: $"copy-of-{path}", Name: path, ParentId: null, Size: 10,
                CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
                ETag: null, IsFolder: false, WebUrl: null));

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

    // ── Rule (a): a secure source may be copied only into its own secure container ───────────────────────────────────

    [Fact]
    public async Task SendMessage_WithASourceInASecureMattersContainer_AndAnUnfiledMessage_Is422SourceProtected_AndNothingIsSentOrWritten()
    {
        var secureSource = await SeedAsync("Merger.pdf", filedTo: SecureMatter, drive: SecureMatterContainer);

        var refusal = await RefusedBeforeTheSendAsync(MessageTo(OtherAddress).WithAttachments(secureSource));

        refusal.Extensions!["failedDocumentId"].Should().Be(secureSource.Id.ToString());
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("FR-09 a"), "the log says which rule fired");
    }

    [Fact]
    public async Task SendMessage_WithASourceInASecureMattersContainer_AndAMessageFiledToADifferentSecureRecord_Is422SourceProtected()
    {
        var secureSource = await SeedAsync("Merger.pdf", filedTo: SecureMatter, drive: SecureMatterContainer);

        await RefusedBeforeTheSendAsync(MessageTo(OtherAddress).FiledTo(("sprk_project", SecureProject)).WithAttachments(secureSource));
    }

    /// <summary>Fail closed: a message filed to two different secure records has no one container (ambiguous).</summary>
    [Fact]
    public async Task SendMessage_WithASecureSource_WhenTheMessagesContainerIsAmbiguous_Is422SourceProtected()
    {
        var secureSource = await SeedAsync("Merger.pdf", filedTo: SecureMatter, drive: SecureMatterContainer);

        await RefusedBeforeTheSendAsync(MessageTo(OtherAddress)
            .FiledTo(("sprk_matter", SecureMatter), ("sprk_project", SecureProject))
            .WithAttachments(secureSource));
    }

    /// <summary>Fail closed: the message's record cannot be read, so its container cannot be decided.</summary>
    [Fact]
    public async Task SendMessage_WithASecureSource_WhenTheMessagesContainerCannotBeRead_Is422SourceProtected()
    {
        var secureSource = await SeedAsync("Merger.pdf", filedTo: SecureMatter, drive: SecureMatterContainer);
        _world.Rows.Remove(("sprk_matter", UnreadableMatter)); // not in the world: its read faults ("Unmodelled row")

        await RefusedBeforeTheSendAsync(MessageTo(OtherAddress).FiledTo(("sprk_matter", UnreadableMatter)).WithAttachments(secureSource));
    }

    // ── Rule (b) layer 1: a Restricted source may not reach a flagged-external or outside participant ─────────────────

    [Fact]
    public async Task SendMessage_WithARestrictedSource_AndAFlaggedExternalAddressee_Is422SourceProtected_AndNothingIsSentOrWritten()
    {
        var restricted = await SeedAsync("Privileged.pdf", permission: RestrictedPermission);

        var refusal = await RefusedBeforeTheSendAsync(MessageTo(ExternalAddress).WithAttachments(restricted));

        refusal.Extensions!["failedDocumentId"].Should().Be(restricted.Id.ToString());
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("FR-09 b"));
    }

    [Fact]
    public async Task SendMessage_WithASourceUnderARestrictedParent_AndAFlaggedExternalAddressee_Is422SourceProtected()
    {
        var parent = _narrowing.Document(permission: RestrictedPermission);
        var child = await SeedAsync("Exhibit.pdf", permission: StandardPermission, parent: parent);
        var premise = await EA.ExternalDocumentNarrowing.ReadAndDecideAsync(new[] { child.Id }, _narrowing.Query, CancellationToken.None);
        premise.ReasonFor(child.Id).Should().Be(EA.DocumentNarrowingReason.AncestorRestricted, "the premise: its own value is Standard");

        await RefusedBeforeTheSendAsync(MessageTo(ExternalAddress).WithAttachments(child));
    }

    [Fact]
    public async Task SendMessage_WithARestrictedSource_AndAnOutsideRecipientOnCc_Is422SourceProtected()
    {
        var restricted = await SeedAsync("Privileged.pdf", permission: RestrictedPermission);

        await RefusedBeforeTheSendAsync(MessageTo(OtherAddress).WithAttachments(restricted) with { Cc = new[] { OutsideAddress } });
    }

    /// <summary>Bcc is part of the participant set (To ∪ Cc ∪ Bcc): a flagged-external user addressed ONLY on Bcc still refuses.</summary>
    [Fact]
    public async Task SendMessage_WithARestrictedSource_AndAFlaggedExternalAddresseeOnBcc_Is422SourceProtected()
    {
        var restricted = await SeedAsync("Privileged.pdf", permission: RestrictedPermission);

        // To is internal and unflagged; the flagged-external partner is on Bcc alone.
        var refusal = await RefusedBeforeTheSendAsync(MessageTo(OtherAddress).WithAttachments(restricted) with { Bcc = new[] { ExternalAddress } });

        refusal.Extensions!["failedDocumentId"].Should().Be(restricted.Id.ToString());
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("FR-09 b"));
    }

    [Fact]
    public async Task SendMessage_WithARestrictedSource_WhenTheSenderIsFlaggedExternal_Is422SourceProtected()
    {
        _users.Add(Sender, isExternal: true);
        var restricted = await SeedAsync("Privileged.pdf", permission: RestrictedPermission);

        await RefusedBeforeTheSendAsync(MessageTo(OtherAddress).WithAttachments(restricted));
    }

    /// <summary>Fail closed: the sources' Access Permission cannot be read, so whether one is Restricted is unknown.</summary>
    [Fact]
    public async Task SendMessage_WhenTheNarrowingReadFaults_Is422SourceProtected()
    {
        var source = await SeedAsync("Contract.pdf");
        _narrowing.Fault = "sprk_documents";

        await RefusedBeforeTheSendAsync(MessageTo(OtherAddress).WithAttachments(source));
    }

    /// <summary>Fail closed: an Access Permission value that is not a known level is unreadable (OwnUnreadable).</summary>
    [Fact]
    public async Task SendMessage_WithASourceWhoseAccessPermissionIsUnreadable_AndAFlaggedExternalAddressee_Is422SourceProtected()
    {
        var unreadable = await SeedAsync("Contract.pdf", permission: 7);

        await RefusedBeforeTheSendAsync(MessageTo(ExternalAddress).WithAttachments(unreadable));
    }

    /// <summary>
    /// Decision B (uac-r2 2026-12-09): a source whose ONLY narrowing is its message's OWN Restricted value (the message is also
    /// internal-only, as every inbound email starts) is Restricted for copy, so it refuses to a flagged-external addressee.
    /// </summary>
    [Fact]
    public async Task SendMessage_WithASourceWhoseMessageIsOwnRestricted_AndAFlaggedExternalAddressee_Is422SourceProtected_AndNothingIsSentOrWritten()
    {
        var restrictedMessage = _narrowing.Communication(
            internalOnly: true, _narrowing.Thread(OpenThread), permission: RestrictedPermission);
        var filedToMessage = await SeedAsync("Thread-attachment.pdf", permission: StandardPermission, communication: restrictedMessage);
        var premise = await EA.ExternalDocumentNarrowing.ReadAndDecideAsync(new[] { filedToMessage.Id }, _narrowing.Query, CancellationToken.None);
        premise.ReasonFor(filedToMessage.Id).Should().Be(EA.DocumentNarrowingReason.CommunicationRestricted,
            "the premise: its own value is Standard, and only its message's own Restricted narrows it");

        var refusal = await RefusedBeforeTheSendAsync(MessageTo(ExternalAddress).WithAttachments(filedToMessage));

        refusal.Extensions!["failedDocumentId"].Should().Be(filedToMessage.Id.ToString());
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("FR-09 b"));
    }

    /// <summary>Decision B: a source whose message's re-file of its email documents is still pending is Restricted for copy.</summary>
    [Fact]
    public async Task SendMessage_WithASourceWhoseMessageHasAPendingDocumentFiling_AndAFlaggedExternalAddressee_Is422SourceProtected()
    {
        var pendingMessage = _narrowing.Communication(
            internalOnly: false, _narrowing.Thread(OpenThread), filingPending: "[\"00000000-0000-0000-0000-000000000001\"]");
        var filedToMessage = await SeedAsync("Thread-attachment.pdf", permission: StandardPermission, communication: pendingMessage);
        var premise = await EA.ExternalDocumentNarrowing.ReadAndDecideAsync(new[] { filedToMessage.Id }, _narrowing.Query, CancellationToken.None);
        premise.ReasonFor(filedToMessage.Id).Should().Be(EA.DocumentNarrowingReason.CommunicationRestricted, "the premise");

        await RefusedBeforeTheSendAsync(MessageTo(ExternalAddress).WithAttachments(filedToMessage));
    }

    /// <summary>Fail closed: with a Restricted source, a participant's external flag that cannot be read counts as flagged.</summary>
    [Fact]
    public async Task SendMessage_WithARestrictedSource_WhenTheUserFlagReadFaults_Is422SourceProtected()
    {
        var restricted = await SeedAsync("Privileged.pdf", permission: RestrictedPermission);
        _users.Fault = new HttpRequestException("simulated Dataverse fault");

        await RefusedBeforeTheSendAsync(MessageTo(OtherAddress).WithAttachments(restricted));
    }

    /// <summary>Fail closed: a participant the user read does not return counts as flagged.</summary>
    [Fact]
    public async Task SendMessage_WithARestrictedSource_WhenAParticipantIsNotReturnedByTheUserRead_Is422SourceProtected()
    {
        var restricted = await SeedAsync("Privileged.pdf", permission: RestrictedPermission);
        _users.Remove(Other);

        await RefusedBeforeTheSendAsync(MessageTo(OtherAddress).WithAttachments(restricted));
    }

    /// <summary>The refusal carries the correlation id and the caller's own document id, and names nothing else.</summary>
    [Fact]
    public async Task SendMessage_RefusedBySecureSourceRule_TheResponseNamesNoRecordContainerParticipantOrRule()
    {
        var secureSource = await SeedAsync("Merger.pdf", filedTo: SecureMatter, drive: SecureMatterContainer);
        var restricted = await SeedAsync("Privileged.pdf", permission: RestrictedPermission);

        var byA = await RefusedBeforeTheSendAsync(MessageTo(OtherAddress).WithAttachments(secureSource));
        var byB = await RefusedBeforeTheSendAsync(MessageTo(ExternalAddress).WithAttachments(restricted));

        foreach (var refusal in new[] { byA, byB })
        {
            refusal.Title.Should().Be(byA.Title, "both rules give one text");
            refusal.Detail.Should().Be(byA.Detail);
            refusal.Extensions!.Keys.Should().BeEquivalentTo("correlationId", "failedDocumentId");
            refusal.Extensions["correlationId"].Should().Be(Correlation);
            var text = refusal.Title + " " + refusal.Detail;
            foreach (var named in new[]
            {
                SecureMatterContainer, ArchiveDrive, SecureMatter.ToString(), ExternalAddress, OtherAddress, ExternalUser.ToString(),
                "secure", "Restricted", "external", "rule", "matter", "container",
            })
            {
                text.Should().NotContainEquivalentOf(named);
            }
        }
    }

    // ── Must not fire ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SendMessage_WithASecureSource_AndAMessageFiledToTheSameSecureMatter_IsSent_AndTheCopyLandsInThatMattersContainer()
    {
        var secureSource = await SeedAsync("Merger.pdf", filedTo: SecureMatter, drive: SecureMatterContainer);

        var response = await Service().SendAsync(
            MessageTo(OtherAddress).FiledTo(("sprk_matter", SecureMatter)).WithAttachments(secureSource), Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        response.AttachmentsNotAttached.Should().BeNull();
        _uploads.Verify(u => u.UploadSmallAsync(SecureMatterContainer, It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()),
            Times.Once, "the destination the pre-flight compared is the one the materializer writes to");
    }

    [Fact]
    public async Task SendMessage_WithASourceFiledToANonSecureMatter_AndAFlaggedExternalAddressee_IsSent()
    {
        var plain = await SeedAsync("Contract.pdf", filedTo: PlainMatter);

        var response = await Service().SendAsync(MessageTo(ExternalAddress).WithAttachments(plain), Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        response.AttachmentCount.Should().Be(1);
    }

    [Fact]
    public async Task SendMessage_WithARestrictedSource_AndOnlyInternalParticipants_IsSent()
    {
        var restricted = await SeedAsync("Privileged.pdf", permission: RestrictedPermission);

        var response = await Service().SendAsync(MessageTo(OtherAddress).WithAttachments(restricted), Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        response.AttachmentCount.Should().Be(1);
    }

    /// <summary>A document hidden only by its message (the communication leg) is not Restricted.</summary>
    [Fact]
    public async Task SendMessage_WithASourceHiddenOnlyByItsInternalOnlyMessage_AndAFlaggedExternalAddressee_IsSent()
    {
        var internalOnlyMessage = _narrowing.Communication(internalOnly: true, _narrowing.Thread(OpenThread));
        var filedToMessage = await SeedAsync("Thread-attachment.pdf", permission: StandardPermission, communication: internalOnlyMessage);

        var premise = await EA.ExternalDocumentNarrowing.ReadAndDecideAsync(new[] { filedToMessage.Id }, _narrowing.Query, CancellationToken.None);
        premise.ReasonFor(filedToMessage.Id).Should().Be(EA.DocumentNarrowingReason.CommunicationHidden, "the premise: only its message hides it");

        var response = await Service().SendAsync(MessageTo(ExternalAddress).WithAttachments(filedToMessage), Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
    }

    /// <summary>Decision B, must not fire: a document hidden only because its message's thread is not Open is not Restricted.</summary>
    [Fact]
    public async Task SendMessage_WithASourceHiddenOnlyByItsMessagesNonOpenThread_AndAFlaggedExternalAddressee_IsSent()
    {
        var privateThread = _narrowing.Thread(100000001);
        var message = _narrowing.Communication(internalOnly: false, privateThread);
        var filedToMessage = await SeedAsync("Thread-attachment.pdf", permission: StandardPermission, communication: message);

        var premise = await EA.ExternalDocumentNarrowing.ReadAndDecideAsync(new[] { filedToMessage.Id }, _narrowing.Query, CancellationToken.None);
        premise.ReasonFor(filedToMessage.Id).Should().Be(EA.DocumentNarrowingReason.CommunicationHidden, "the premise: only its thread hides it");

        var response = await Service().SendAsync(MessageTo(ExternalAddress).WithAttachments(filedToMessage), Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        CopyOf("Thread-attachment.pdf").Contains(DV.InheritedAccessPermission.Column).Should().BeFalse("not Restricted for copy");
    }

    /// <summary>A local upload — a record-less document with no Access Permission in the sender's business-unit container — passes by construction.</summary>
    [Fact]
    public async Task SendMessage_WithALocalUpload_AndAnOutsideRecipient_IsSent()
    {
        var upload = await SeedAsync("Scan.pdf", permission: null);
        // The outside Bcc means the send is not routed to its pair: it gets the sender's new Direct thread (r4 task 022), without
        // which it would fail (#4114).
        _resolver
            .Setup(r => r.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ThreadAssignment.Direct(DirectThread));

        var response = await Service().SendAsync(
            MessageTo(OtherAddress).WithAttachments(upload) with { Bcc = new[] { OutsideAddress } }, Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        response.AttachmentCount.Should().Be(1);
        _uploads.Verify(u => u.UploadSmallAsync(ArchiveDrive, It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── (c), owner 2026-12-08: an allowed Restricted source's copy carries its own Restricted ─────────────────────────

    [Fact]
    public async Task SendMessage_WithARestrictedSource_AndOnlyInternalParticipants_CreatesTheCopyWithItsOwnRestricted()
    {
        var restricted = await SeedAsync("Privileged.pdf", permission: RestrictedPermission);

        var response = await Service().SendAsync(MessageTo(OtherAddress).WithAttachments(restricted), Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        ShouldCarryItsOwnRestricted(CopyOf("Privileged.pdf"));
    }

    /// <summary>
    /// Review pass 2 (F1): an attachment-only send STORES its "Attached:" line as the message body, which every reader of the
    /// message can read (external sharees of its record included). A Restricted source is counted, never named, there and in the
    /// transport text; a Standard source is still named.
    /// </summary>
    [Fact]
    public async Task SendMessage_WithAnEmptyBodyAndARestrictedSource_StoresAndSendsABodyThatNeverNamesTheRestrictedFile()
    {
        var restricted = await SeedAsync("Settlement-offer-Acme.pdf", permission: RestrictedPermission);
        var standard = await SeedAsync("Agenda.pdf", permission: StandardPermission);

        var response = await Service().SendAsync(
            MessageTo(OtherAddress).WithAttachments(restricted, standard) with { Body = "" }, Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        var stored = _created.Should().ContainSingle(e => e.LogicalName == "sprk_communication").Subject
            .GetAttributeValue<string>("sprk_body");
        foreach (var (where, body) in new[] { ("stored body", stored), ("transport text", _sender.LastBody) })
        {
            body.Should().NotContain("Settlement-offer-Acme", $"the {where} must not name a Restricted source");
            body.Should().Be("Attached: Agenda.pdf, 1 protected file", $"the {where} names the Standard source and counts the other");
        }
    }

    [Fact]
    public async Task SendMessage_WithASourceUnderARestrictedParent_AndOnlyInternalParticipants_CreatesTheCopyWithItsOwnRestricted()
    {
        var parent = _narrowing.Document(permission: RestrictedPermission);
        var child = await SeedAsync("Exhibit.pdf", permission: StandardPermission, parent: parent);

        var response = await Service().SendAsync(MessageTo(OtherAddress).WithAttachments(child), Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        ShouldCarryItsOwnRestricted(CopyOf("Exhibit.pdf"));
    }

    /// <summary>
    /// A flagged-external user who holds a share on the matter the message is filed to, and is not an addressee, sees the
    /// matter's documents unless THE narrowing hides one. The copy row exactly as the materializer created it is decided by the
    /// real decisions: <see cref="EA.ExternalDocumentNarrowing.ReadAndDecideAsync"/> hides it for its OWN Restricted, and the
    /// document rule (<see cref="DV.InheritedAccessPermission.DecideDocument"/>, max(own, inherited)) keeps it Restricted under a
    /// Standard parent AND after a Restricted parent widens — the second is what the record written with it secures. A Standard
    /// source's copy, created by the same send and decided the same way, is visible: the control that the hiding is the copy's own.
    /// </summary>
    [Fact]
    public async Task SendMessage_WithARestrictedSource_FiledToAMatter_TheCopyIsHiddenFromAFlaggedExternalSharee_AndStaysRestricted()
    {
        var restricted = await SeedAsync("Privileged.pdf", permission: RestrictedPermission);
        var standard = await SeedAsync("Contract.pdf", permission: StandardPermission);

        var response = await Service().SendAsync(
            MessageTo(OtherAddress).FiledTo(("sprk_matter", PlainMatter)).WithAttachments(restricted, standard), Caller(), CancellationToken.None);
        response.Status.Should().Be(CommunicationStatus.Send);

        var restrictedCopy = CopyOf("Privileged.pdf");
        var standardCopy = CopyOf("Contract.pdf");
        _narrowing.Communication(internalOnly: false, _narrowing.Thread(OpenThread), communicationId: MessageId);
        foreach (var copy in new[] { restrictedCopy, standardCopy })
        {
            _narrowing.Document(copy.Id, copy.GetAttributeValue<OptionSetValue>(DV.InheritedAccessPermission.Column)?.Value,
                copy.GetAttributeValue<EntityReference>("sprk_relatedcommunication")?.Id);
        }

        var external = await EA.ExternalDocumentNarrowing.ReadAndDecideAsync(
            new[] { restrictedCopy.Id, standardCopy.Id }, _narrowing.Query, CancellationToken.None);

        external.ReasonFor(restrictedCopy.Id).Should().Be(EA.DocumentNarrowingReason.OwnRestricted,
            "the external sharee cannot read the Restricted source's copy");
        external.ReasonFor(standardCopy.Id).Should().Be(EA.DocumentNarrowingReason.Visible,
            "control: the Standard source's copy of the same send is visible to them");

        var parents = DV.ParentLineage.ParentsIn("sprk_document", c => restrictedCopy.GetAttributeValue<EntityReference>(c));
        parents.Should().NotBeEmpty("the copy is filed under its message");
        var stored = restrictedCopy.GetAttributeValue<OptionSetValue>(DV.InheritedAccessPermission.Column)!.Value;
        var record = restrictedCopy.GetAttributeValue<string>(AccessInheritance.Column);

        var underStandard = DV.InheritedAccessPermission.DecideDocument(stored, record, parents, StandardPermission);
        underStandard.Target.Should().Be(RestrictedPermission, "max(own Restricted, inherited Standard)");
        underStandard.OwnKept.Should().BeTrue();

        // Created while its parent was Restricted, then the parent widens: the copy keeps its own Restricted.
        WidenedAfterARestrictedParent(stored, record, parents).Should().Be(RestrictedPermission,
            "the copy's own Restricted never follows its parent's widening");

        // Control: the same value WITHOUT its record reads as inherited (equal to the parent's) and follows the widening.
        WidenedAfterARestrictedParent(stored, null, parents).Should().Be(StandardPermission,
            "control: the record written with the value is what keeps it the copy's own");
    }

    /// <summary>The document rule run twice: once under a Restricted parent (its record written back), then after the parent widens.</summary>
    private static int? WidenedAfterARestrictedParent(int stored, string? record, IReadOnlyList<(string Table, Guid Id)> parents)
    {
        var underRestricted = DV.InheritedAccessPermission.DecideDocument(stored, record, parents, RestrictedPermission);
        underRestricted.Target.Should().Be(RestrictedPermission);
        var recordAfter = underRestricted.Record?.Serialize() ?? record;
        return DV.InheritedAccessPermission.DecideDocument(underRestricted.Target, recordAfter, parents, StandardPermission).Target;
    }

    /// <summary>Must not fire: a Standard source's copy and a local upload's copy are created with no own value and no record.</summary>
    [Fact]
    public async Task SendMessage_WithAStandardSourceAndALocalUpload_CreatesTheirCopiesWithNoOwnAccessPermission()
    {
        var standard = await SeedAsync("Contract.pdf", permission: StandardPermission);
        var upload = await SeedAsync("Scan.pdf", permission: null);
        var restricted = await SeedAsync("Privileged.pdf", permission: RestrictedPermission);

        var response = await Service().SendAsync(
            MessageTo(OtherAddress).WithAttachments(standard, upload, restricted), Caller(), CancellationToken.None);

        response.Status.Should().Be(CommunicationStatus.Send);
        response.AttachmentCount.Should().Be(3);
        foreach (var name in new[] { "Contract.pdf", "Scan.pdf" })
        {
            var copy = CopyOf(name);
            copy.Contains(DV.InheritedAccessPermission.Column).Should().BeFalse($"{name}'s copy follows its parents, as before");
            copy.Contains(AccessInheritance.Column).Should().BeFalse($"{name}'s copy has no own-narrowing record");
        }

        ShouldCarryItsOwnRestricted(CopyOf("Privileged.pdf")); // the mixed send marks only the Restricted source's copy
    }

    /// <summary>The <c>sprk_document</c> copy the materializer created for the source named <paramref name="name"/>.</summary>
    private Entity CopyOf(string name)
    {
        var copy = _created.Should().ContainSingle(e => e.LogicalName == "sprk_document" && (string)e["sprk_filename"] == name).Subject;
        copy.Id = copy.Id == Guid.Empty ? Guid.NewGuid() : copy.Id; // the create's returned id is not stamped on the entity
        return copy;
    }

    /// <summary>
    /// D7's person-equivalent own narrowing, in the copy's one create: Restricted, with the NON-provisional own-narrowing record
    /// (<see cref="AccessInheritance.OwnNarrowing"/>), never the round-122 provisional one.
    /// </summary>
    private static void ShouldCarryItsOwnRestricted(Entity copy)
    {
        copy.GetAttributeValue<OptionSetValue>(DV.InheritedAccessPermission.Column)!.Value.Should().Be(RestrictedPermission);
        var record = copy.GetAttributeValue<string>(AccessInheritance.Column);
        record.Should().Be(AccessInheritance.OwnNarrowing(RestrictedPermission).Serialize());
        record.Should().NotBe(AccessInheritance.OwnNarrowingUntilEmailIdentified(RestrictedPermission).Serialize(), "not the provisional marker");
    }

    // ── Rig ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Sends <paramref name="request"/>, expects THE FR-09 refusal, and asserts the absences: no send, no message row, no attachment row.</summary>
    private async Task<SdapProblemException> RefusedBeforeTheSendAsync(SendCommunicationRequest request)
    {
        var act = () => Service().SendAsync(request, Caller(), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refusal.StatusCode.Should().Be(422);
        refusal.Code.Should().Be("ATTACHMENT_SOURCE_PROTECTED");
        refusal.Title.Should().Be("Attachment cannot be shared here");
        refusal.Detail.Should().Be(
            "The message was not sent: one or more of the attached documents is protected and cannot be shared in this conversation.");
        _sender.Sends.Should().Be(0, "nothing is sent");
        _created.Should().NotContain(e => e.LogicalName == "sprk_communication", "no message row is created");
        _created.Should().NotContain(e => e.LogicalName == "sprk_communicationattachment" || e.LogicalName == "sprk_document",
            "no attachment row is written");
        _uploads.Invocations.Should().BeEmpty("nothing is stored");
        return refusal;
    }

    /// <summary>
    /// A document both worlds agree on: its row (filed to <paramref name="filedTo"/>, or unfiled in the business unit), its SPE
    /// pointer, metadata and bytes; and its narrowing row with <paramref name="permission"/> (null: no value, as a local upload).
    /// </summary>
    private async Task<SourceDoc> SeedAsync(
        string name, Guid? filedTo = null, string drive = BusinessUnitDrive, int? permission = StandardPermission,
        Guid? parent = null, Guid? communication = null)
    {
        var doc = new SourceDoc(Guid.NewGuid(), $"item-{Guid.NewGuid():N}", name, drive);

        var row = TestRecordContainerResolver.DocumentPointerWorld.Document(doc.Id);
        if (filedTo is { } matter)
            row["sprk_matter"] = new EntityReference("sprk_matter", matter);
        _world.Rows[("sprk_document", doc.Id)] = row;
        _narrowing.Document(doc.Id, permission, communication, parent);

        _documents.Setup(d => d.GetDocumentAsync(doc.Id.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity { Id = doc.Id.ToString(), Name = name, GraphDriveId = drive, GraphItemId = doc.ItemId });
        await _metadata.SetFileMetadataAsync(drive, doc.ItemId, new FileHandleDto(
            Id: doc.ItemId, Name: name, ParentId: null, Size: 1024,
            CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
            ETag: null, IsFolder: false, WebUrl: null));
        _spe.Setup(s => s.DownloadFileAsync(drive, doc.ItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => (Stream?)new MemoryStream(Encoding.UTF8.GetBytes($"bytes-of-{name}")));
        return doc;
    }

    private void SecureRecord(string entity, Guid id, string container)
    {
        _world.Rows[(entity, id)] = new Entity(entity, id)
        {
            ["sprk_issecure"] = true,
            ["sprk_containerid"] = container,
            ["owningbusinessunit"] = new EntityReference("businessunit", TestRecordContainerResolver.PointerWorldRootBusinessUnit),
        };
        _world.SecureClaims[container] = (entity, id);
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
            new ICommunicationChannelSender[] { _sender },
            new ICommunicationArchiver[] { new EmailArchiver(new EmlGenerationService(NullLogger<EmlGenerationService>.Instance)) });
        var comm = new Mock<ICommunicationDataverseService>();
        comm.Setup(c => c.QuerySystemUserByAzureAdOidAsync(SenderOid, It.IsAny<CancellationToken>())).ReturnsAsync(Sender);

        // ONE resolver over the world: the pointer check, the source's secure container, the prepared row's destination and the
        // materializer's container decision over the saved row all ask it.
        var recordContainers = _world.Build();
        var communicationContainers = new CommunicationContainerResolver(
            recordContainers, SecurableRegistry(), NullLogger<CommunicationContainerResolver>.Instance);

        var materializer = new MessageAttachmentMaterializer(
            _uploads.Object, _entities.Object, Options.Create(options), new RecordOwnershipResolverDouble(),
            NullLogger<MessageAttachmentMaterializer>.Instance, communicationContainers);

        var ownerStep = new DirectMessageOwnerStep(
            _directAccess.Object, _entities.Object, DirectMessageOwnerTeamDouble.Unconfigured(),
            NullLogger<DirectMessageOwnerStep>.Instance, recordShares: _shares.Object);

        return new CommunicationService(
            dispatcher,
            senderValidator,
            comm.Object,
            _entities.Object,
            _documents.Object,
            null!, // CommunicationAccountService: not reached on the message path
            null!, // JobSubmissionService: not reached on the message path
            Mock.Of<ICommunicationEnrichmentService>(),
            Options.Create(options),
            CoreAncestorResolverFixtures.Inert(),
            new RecordOwnershipResolverDouble(),
            _log,
            _resolver.Object,
            scopeFactory: SpeScopeFactoryStub.Create(
                _spe.Object, communicationContainers, recordContainers,
                messageAttachmentMaterializer: materializer,
                documentNarrowing: (ids, ct) => EA.ExternalDocumentNarrowing.ReadAndDecideAsync(ids, _narrowing.Query, ct),
                userReader: _users),
            directThreadAccess: _directAccess.Object,
            arrivedProducer: ArrivedProducer(),
            recordShares: _shares.Object,
            contactIdentities: Directory(),
            directMessageOwnerStep: ownerStep);
    }

    /// <summary>The securable roots — non-empty, so the communication resolver does not refuse.</summary>
    private static ISecurableEntityRegistry SecurableRegistry()
    {
        var registry = new Mock<ISecurableEntityRegistry>();
        var securable = new HashSet<string>(StringComparer.Ordinal) { "sprk_project", "sprk_matter", "sprk_workassignment" };
        registry.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(securable);
        // #3980: every securable root here carries the container column.
        registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(securable);
        return registry.Object;
    }

    private static SendCommunicationRequest MessageTo(params string[] to) => new()
    {
        To = to,
        Subject = "Attachments",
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

    private static Entity ThreadRow(Guid owner) => new(ThreadLookup, DirectThread)
    {
        ["sprk_threadtype"] = new OptionSetValue(ThreadTypeDirect),
        ["sprk_privacystate"] = new OptionSetValue(100000000),
        ["ownerid"] = new EntityReference("systemuser", owner),
    };

    private static DataversePrincipalAccess UserShare(Guid systemUserId) =>
        new(DataversePrincipalRef.User(systemUserId), 1, DateTimeOffset.UtcNow);

    /// <summary>The e-mail directory: the sender, an internal colleague and a flagged-external user have systemusers; the outside address has none.</summary>
    private static EA.IContactIdentityStore Directory()
    {
        var store = new Mock<EA.IContactIdentityStore>(MockBehavior.Strict);
        store
            .Setup(s => s.FindEnabledSystemUsersByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string email, CancellationToken _) => EA.SystemUserEmailLookup.Of(
                new[] { (Sender, SenderAddress), (Other, OtherAddress), (ExternalUser, ExternalAddress) }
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

    private CommunicationArrivedProducer ArrivedProducer()
    {
        var reads = new Mock<IGenericEntityService>();
        reads.Setup(r => r.RetrieveAsync("sprk_communication", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) => new Entity("sprk_communication", id));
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

    /// <summary>The transport double: counts the sends.</summary>
    private sealed class RecordingSender : ICommunicationChannelSender
    {
        public CommunicationType SupportedType => CommunicationType.Message;

        public int Sends { get; private set; }

        /// <summary>The body the last send carried to the transport.</summary>
        public string? LastBody { get; private set; }

        public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default)
        {
            Sends++;
            LastBody = request.Communication.Body;
            // The native Message sender transmits nothing and returns no provider ids (ADR-046 A1, r4 task 022/023).
            return Task.FromResult(new ChannelSendResult { FromAddress = request.FromAddress });
        }
    }

    /// <summary>
    /// THE narrowing's reads: an in-memory Dataverse for the sets it reads by key (as <c>ExternalDocumentNarrowingTests</c>'
    /// world). Each read returns the seeded rows whose key is in the query, with the selected columns only.
    /// </summary>
    private sealed class NarrowingWorld
    {
        private readonly Dictionary<string, (string Key, List<Dictionary<string, JsonElement>> Rows)> _sets = new()
        {
            ["sprk_documents"] = ("sprk_documentid", new()),
            ["sprk_communications"] = ("sprk_communicationid", new()),
            ["sprk_communicationthreads"] = ("sprk_communicationthreadid", new()),
        };

        /// <summary>An entity set whose reads throw.</summary>
        public string? Fault { get; set; }

        public Task<IReadOnlyList<Dictionary<string, JsonElement>>> Query(string set, string odata, CancellationToken ct)
        {
            if (set == Fault)
                throw new InvalidOperationException($"read of {set} failed");

            var (key, rows) = _sets[set];
            var ids = Regex.Matches(odata, $@"{key} eq ([0-9a-fA-F-]{{36}})").Select(m => m.Groups[1].Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var select = Regex.Match(odata, @"\$select=([^&]*)").Groups[1].Value.Split(',').ToHashSet(StringComparer.Ordinal);
            IReadOnlyList<Dictionary<string, JsonElement>> hit = rows
                .Where(r => ids.Contains(r[key].GetString()!))
                .Select(r => r.Where(kv => select.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value))
                .ToList();
            return Task.FromResult(hit);
        }

        public Guid Document(Guid? id = null, int? permission = null, Guid? communication = null, Guid? parent = null)
        {
            var documentId = id ?? Guid.NewGuid();
            _sets["sprk_documents"].Rows.Add(Json(new Dictionary<string, object?>
            {
                ["sprk_documentid"] = documentId.ToString(),
                ["sprk_documentname"] = "seeded",
                ["sprk_accesspermission"] = permission,
                ["_sprk_relatedcommunication_value"] = communication?.ToString(),
                ["_sprk_parentdocument_value"] = parent?.ToString(),
            }));
            return documentId;
        }

        public Guid Thread(int privacy)
        {
            var id = Guid.NewGuid();
            _sets["sprk_communicationthreads"].Rows.Add(Json(new Dictionary<string, object?>
            {
                ["sprk_communicationthreadid"] = id.ToString(),
                ["sprk_privacystate"] = privacy,
            }));
            return id;
        }

        /// <param name="permission">The communication's own Access Permission (null: an explicit null, not narrowed).</param>
        /// <param name="filingPending">The task 154 re-file retry marker (null: an explicit null, finished).</param>
        public Guid Communication(
            bool internalOnly, Guid? thread, Guid? communicationId = null, int? permission = null, string? filingPending = null)
        {
            var id = communicationId ?? Guid.NewGuid();
            _sets["sprk_communications"].Rows.Add(Json(new Dictionary<string, object?>
            {
                ["sprk_communicationid"] = id.ToString(),
                ["sprk_isinternalonly"] = internalOnly,
                ["_sprk_communicationthread_value"] = thread?.ToString(),
                ["sprk_accesspermission"] = permission,
                ["sprk_documentfilingpending"] = filingPending,
            }));
            return id;
        }

        private static Dictionary<string, JsonElement> Json(Dictionary<string, object?> row) =>
            row.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value));
    }

    /// <summary>The 197b user read's <c>systemusers</c> table: answers the ids its filter names; optionally faults. No HTTP.</summary>
    private sealed class SystemUsersTable : DataverseWebApiClient
    {
        private readonly Dictionary<Guid, bool> _rows = new();

        public SystemUsersTable()
            : base(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com" })
                    .Build(),
                NullLogger<DataverseWebApiClient>.Instance,
                NoCredential.Instance)
        {
        }

        public Exception? Fault { get; set; }

        public void Add(Guid id, bool isExternal) => _rows[id] = isExternal;

        public void Remove(Guid id) => _rows.Remove(id);

        public override Task<List<T>> QueryAsync<T>(string entitySetName, string? filter = null, string? select = null,
            int? top = null, int? skip = null, CancellationToken cancellationToken = default)
        {
            entitySetName.Should().Be("systemusers");
            if (Fault is not null)
                throw Fault;

            var asked = Regex.Matches(filter ?? "", @"systemuserid eq ([0-9a-fA-F-]{36})").Select(m => Guid.Parse(m.Groups[1].Value));
            var page = asked.Where(_rows.ContainsKey)
                .Select(id => new Dictionary<string, object?> { ["systemuserid"] = id, ["isdisabled"] = false, ["sprk_isexternal"] = _rows[id] })
                .ToList();
            return Task.FromResult(JsonSerializer.Deserialize<List<T>>(JsonSerializer.Serialize(page))!);
        }
    }

    private sealed class NoCredential : TokenCredential
    {
        public static readonly NoCredential Instance = new();

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new NotSupportedException("This double issues no HTTP.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new NotSupportedException("This double issues no HTTP.");
    }
}

/// <summary>Request builders for <see cref="MessageAttachmentSecureSourceRuleTests"/>.</summary>
internal static class SecureSourceRequestExtensions
{
    public static SendCommunicationRequest WithAttachments(
        this SendCommunicationRequest request, params MessageAttachmentSecureSourceRuleTests.SourceDoc[] docs) =>
        request with { AttachmentDocumentIds = docs.Select(d => d.Id.ToString()).ToArray() };

    /// <summary>Files the message: the first record is its primary association; each further one is also written to its lookup.</summary>
    public static SendCommunicationRequest FiledTo(this SendCommunicationRequest request, params (string Entity, Guid Id)[] records) =>
        request with
        {
            Associations = records.Select((r, i) => new CommunicationAssociation
            {
                EntityType = r.Entity,
                EntityId = r.Id,
                AlsoRegarding = i > 0,
            }).ToArray(),
        };
}
