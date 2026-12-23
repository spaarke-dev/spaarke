using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Membership;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// messaging-communication-app-r4 task 005, NFR-01 (#3881): an attachment is readable exactly by those who can read its message.
/// </summary>
/// <remarks>
/// <para><b>What is real.</b> The rows are written by the REAL <see cref="MessageAttachmentMaterializer"/> (the same owner, lookups
/// and link row the Message send writes, task 004), and read back by the REAL <see cref="DirectThreadAccessService"/> (the Direct
/// grant) and the REAL <see cref="CommunicationThreadReadService"/> (the impersonated thread read and the app-only external read).
/// The two production sides meet only through column names and the owner, so these tests fail when either side stops using the
/// other's: a writer that stamps a different message lookup, a grant that stops listing a content table, a read that stops asking
/// as the caller, or an external projection that starts returning attachments.</para>
/// <para><b>What is doubled.</b> Only the Dataverse boundary: <see cref="IGenericEntityService"/> (an evaluator over the rows the
/// materializer created: it answers a query only with rows whose lookup, owner team and id match the query's equality conditions),
/// the share seam, the SPE upload facade, and the query seams of the read service. Dataverse's row-level security is the one
/// thing no BFF test can run; it is modelled as "the rows the query returns to this caller" (as
/// <see cref="CommunicationThreadReadServiceTests"/> does), so the impersonated-read tests prove WHICH identity the BFF asks as
/// and that it adds no participant gate of its own, not that Dataverse hides rows.</para>
/// <para><b>Send path.</b> That the Message send writes these rows before the Direct join's grant and the owner step is pinned by
/// <see cref="CommunicationServiceMessageAttachmentSendTests"/> (task 004); this class starts from the rows it writes.
/// <b>Negative, unreadable document id:</b> a Message naming a document the caller cannot read is refused 403 by the send filter
/// before the transport send. That is covered by task 004's contract test
/// <c>CommunicationRecordAuthorizationContractTests.Send_AMessageNamingAnAttachmentTheCallerCannotRead_Is403_AndNothingIsSentOrRead</c>
/// (tests/integration/contract/Api/Communication) and is not repeated here.</para>
/// </remarks>
public class MessageAttachmentAccessTests
{
    private static readonly Guid Sender = Guid.Parse("11111111-0000-0000-0000-000000000005");
    private static readonly Guid Recipient = Guid.Parse("22222222-0000-0000-0000-000000000005");
    /// <summary>A user who holds a share on the Direct thread but is not the message's stamped pair (an anomalous third sharee).</summary>
    private static readonly Guid ThreadSharee = Guid.Parse("33333333-0000-0000-0000-000000000005");
    /// <summary>A user with no relation to the thread at all.</summary>
    private static readonly Guid Outsider = Guid.Parse("44444444-0000-0000-0000-000000000005");
    private static readonly Guid ThreadId = Guid.Parse("55555555-0000-0000-0000-000000000005");
    private static readonly Guid MessageId = Guid.Parse("66666666-0000-0000-0000-000000000005");
    private static readonly Guid OtherMessageId = Guid.Parse("77777777-0000-0000-0000-000000000005");
    private static readonly Guid DirectTeamId = Guid.Parse("d1d1d1d1-0000-0000-0000-0000000000d1");
    private static readonly Guid MatterId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000005");

    private const string DocumentSet = "sprk_documents";
    private const string AttachmentSet = "sprk_communicationattachments";
    private const string CommunicationSet = "sprk_communications";
    private const string ThreadSet = "sprk_communicationthreads";
    private const string ParticipantSet = "sprk_communicationparticipants";
    private const int ThreadTypeDirect = 100000001;
    private const int StatusDelivered = 659490003;

    private readonly Mock<IGenericEntityService> _entities = new();
    private readonly Mock<IDataverseRecordShareService> _shares = new();
    private readonly Mock<ISpeFileOperations> _uploads = new();
    private readonly List<Entity> _created = new();

    public MessageAttachmentAccessTests()
    {
        _entities
            .Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity entity, CancellationToken _) =>
            {
                entity.Id = Guid.NewGuid();
                _created.Add(entity);
                return entity.Id;
            });
        _uploads
            .Setup(u => u.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, Stream _, CancellationToken _) => new FileHandleDto(
                Id: $"item-{Guid.NewGuid():N}", Name: path, ParentId: null, Size: 10,
                CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
                ETag: null, IsFolder: false, WebUrl: null));
    }

    // ═══ NFR-01 (1): the Direct grant covers the attachment rows ═══════════════════════════════════════════════════════════

    /// <summary>
    /// Would fail if <c>DirectThreadAccessService.DirectContentRows</c> dropped <c>sprk_communicationattachment</c> or
    /// <c>sprk_document</c> (or named a different message lookup), or if the materializer stopped stamping the lookups and the
    /// Direct team owner the grant lists the rows by.
    /// </summary>
    [Fact]
    public async Task GrantMessageAccess_DirectMessageWithAttachments_GrantsBothParticipantsReadOnTheDocumentAndTheAttachmentRow()
    {
        var stored = await StoreAttachmentsAsync(MessageId, "Contract.pdf", "Exhibit.pdf");
        DirectTeamMessageWorld();

        await DirectSut().GrantMessageAccessAsync(MessageId, ThreadAssignment.Direct(ThreadId));

        stored.Should().HaveCount(2);
        foreach (var (documentId, attachmentId) in stored)
        {
            foreach (var participant in new[] { Sender, Recipient })
            {
                VerifyGrant(DocumentSet, documentId, participant, Times.Once());
                VerifyGrant(AttachmentSet, attachmentId, participant, Times.Once());
            }
        }

        // A closed set: the message and the four attachment rows, to the two participants, and nothing else.
        _shares.Verify(
            g => g.GrantAccessAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<DataversePrincipalRef>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2 + 2 * 4));
    }

    /// <summary>
    /// Would fail if the content-row grant took its audience from the thread's owner or sharees (or the anchor's members) instead
    /// of the message's stamped sender and recipient, or if it listed rows by the thread rather than by the message.
    /// </summary>
    [Fact]
    public async Task GrantMessageAccess_DirectMessageWithAttachments_NeverGrantsANonParticipant_OrARowOfAnotherMessage()
    {
        var stored = await StoreAttachmentsAsync(MessageId, "Contract.pdf");
        var otherMessagesRows = await StoreAttachmentsAsync(OtherMessageId, "Unrelated.pdf");
        DirectTeamMessageWorld();

        await DirectSut().GrantMessageAccessAsync(MessageId, ThreadAssignment.Direct(ThreadId));

        // The grants happened (so "never" below is not vacuous).
        VerifyGrant(DocumentSet, stored.Single().DocumentId, Recipient, Times.Once());
        VerifyGrant(AttachmentSet, stored.Single().AttachmentId, Recipient, Times.Once());

        foreach (var nonParticipant in new[] { ThreadSharee, Outsider })
        {
            _shares.Verify(
                g => g.GrantAccessAsync(It.IsAny<string>(), It.IsAny<Guid>(), DataversePrincipalRef.User(nonParticipant), It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never, $"user {nonParticipant} is not a participant of the Direct message");
        }

        _shares.Verify(
            g => g.GrantAccessAsync(It.IsAny<string>(), otherMessagesRows.Single().DocumentId, It.IsAny<DataversePrincipalRef>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never, "a row of another message is not this message's content");
        _shares.Verify(
            g => g.GrantAccessAsync(It.IsAny<string>(), otherMessagesRows.Single().AttachmentId, It.IsAny<DataversePrincipalRef>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never, "a row of another message is not this message's content");
    }

    // ═══ NFR-01 (2): a record reader who is not a participant reads the rows through the impersonated thread read ═════════

    /// <summary>
    /// Would fail if the thread read asked for attachments as any identity but the caller (an app-only or owner substitute), added
    /// a participant check of its own, or stopped projecting the rows the caller's own query returned.
    /// </summary>
    [Fact]
    public async Task ReadThread_RecordReaderWhoIsNotAParticipant_ReadsTheAttachmentRows_AsThatCallerAndWithNoParticipantGate()
    {
        var stored = await StoreAttachmentsAsync(MessageId, "Contract.pdf", "Exhibit.pdf");
        var recordReader = Guid.NewGuid(); // a member of the record's team: not in sprk_communicationparticipant
        var world = new ImpersonatedReadWorld(recordReader).WithMessage(MessageId, _created.Where(e => e.LogicalName == "sprk_communicationattachment"));

        var result = await world.ReadThreadAsync(recordReader);

        var message = result.Messages.Should().ContainSingle().Which;
        message.MessageId.Should().Be(MessageId);
        message.Attachments.Select(a => (a.DocumentId, a.FileName)).Should().BeEquivalentTo(
            new[] { ((Guid?)stored[0].DocumentId, "Contract.pdf"), ((Guid?)stored[1].DocumentId, "Exhibit.pdf") });
        world.Calls.Should().Contain(c => c.Set == AttachmentSet, "the attachments are read");
        world.Calls.Should().OnlyContain(c => c.Caller == recordReader, "every read is impersonated as the caller, never another identity");
        world.Calls.Should().NotContain(c => c.Set == ParticipantSet, "reading is Dataverse's row security, not a BFF participant list");
    }

    /// <summary>Would fail if a caller who cannot read the message could be given its attachments by any other path of the read.</summary>
    [Fact]
    public async Task ReadThread_CallerWhoCannotReadTheMessage_GetsNoMessageAndNoAttachment()
    {
        await StoreAttachmentsAsync(MessageId, "Contract.pdf");
        var reader = Guid.NewGuid();
        var world = new ImpersonatedReadWorld(reader).WithMessage(MessageId, _created.Where(e => e.LogicalName == "sprk_communicationattachment"));

        var result = await world.ReadThreadAsync(Outsider);

        result.Messages.Should().BeEmpty();
        world.Calls.Should().OnlyContain(c => c.Caller == Outsider);
        world.Calls.Should().NotContain(c => c.Set == AttachmentSet, "with no readable message there is nothing to ask the attachment rows for");
    }

    // ═══ NFR-01 (3): a contact's read projection returns no attachments ═════════════════════════════════════════════════════

    /// <summary>
    /// Would fail if the external (contact) projection of <c>ReadRegardingAppOnlyAsync</c> returned attachment rows
    /// (<c>CommunicationThreadReadService</c> line 834 <c>EmptyAttachments</c> replaced by a read), from either query seam.
    /// </summary>
    [Fact]
    public async Task ReadRegardingAppOnly_ContactReadingAMessageThatHasAttachments_ReturnsTheMessageWithNoAttachments()
    {
        await StoreAttachmentsAsync(MessageId, "Contract.pdf", "Exhibit.pdf");
        var world = new ExternalReadWorld(MessageId, _created.Where(e => e.LogicalName == "sprk_communicationattachment"));

        var result = await world.ReadAsContactAsync();

        var message = result.Messages.Should().ContainSingle("the contact does read the message").Which;
        message.MessageId.Should().Be(MessageId);
        message.Attachments.Should().BeEmpty();
        world.AttachmentQueries.Should().Be(0, "no attachment row is read for the external plane, app-only or impersonated");
    }

    // ═══ the Direct world: a Direct-team-owned message, its stamped pair, and the rows the materializer wrote ═════════════════

    private DirectThreadAccessService DirectSut() => new(
        _entities.Object,
        _shares.Object,
        new Lazy<IThreadMembershipDerivationService>(() => Mock.Of<IThreadMembershipDerivationService>()),
        new ConfigurationBuilder().Build(),
        NullLogger<DirectThreadAccessService>.Instance,
        new Sprk.Bff.Api.Tests.Services.Signals.GateSharingWorld().Sharing,
        new DirectMessageOwnerTeamDouble()
            .WithDirectTeam(DirectTeamId)
            .Team(Guid.Parse("d2d2d2d2-0000-0000-0000-0000000000d2"), "Some Owner Team", DirectMessageOwnerTeamDouble.RootUnitId)
            .Lookup(),
        new UserFlagDirectoryDouble().Internal(Sender, Recipient, ThreadSharee, Outsider));

    private void DirectTeamMessageWorld()
    {
        // The thread: owned by the sender, shared to the recipient AND (anomalously) a third user.
        _entities
            .Setup(s => s.RetrieveAsync("sprk_communicationthread", ThreadId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_communicationthread", ThreadId)
            {
                ["sprk_threadtype"] = new OptionSetValue(ThreadTypeDirect),
                ["ownerid"] = new EntityReference("systemuser", Sender),
            });
        _entities
            .Setup(s => s.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationthread"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity>
            {
                new("sprk_communicationthread", ThreadId) { ["sprk_communicationthreadid"] = ThreadId },
            }));
        _shares
            .Setup(g => g.GetPrincipalAccessOrThrowAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<DataversePrincipalAccess>());
        _shares
            .Setup(g => g.GetPrincipalAccessOrThrowAsync("sprk_communicationthread", ThreadId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { Recipient, ThreadSharee }
                .Select(u => new DataversePrincipalAccess(DataversePrincipalRef.User(u), 1, DateTimeOffset.UtcNow)).ToList());

        // The message: owned by the Direct message owner team, with its stamped pair and its thread (as the send and the owner step leave it).
        _entities
            .Setup(s => s.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                var row = new Entity("sprk_communication", MessageId)
                {
                    ["owningteam"] = new EntityReference("team", DirectTeamId),
                    ["sprk_sentby"] = new EntityReference("systemuser", Sender),
                    ["sprk_directrecipient"] = new EntityReference("systemuser", Recipient),
                    ["sprk_communicationthread"] = new EntityReference("sprk_communicationthread", ThreadId),
                };
                var projected = new Entity(row.LogicalName, row.Id);
                foreach (var column in row.Attributes.Keys.Where(c => q.ColumnSet.AllColumns || q.ColumnSet.Columns.Contains(c)))
                    projected[column] = row[column];
                return new EntityCollection(new List<Entity> { projected });
            });
        ServeDirectTeamRow();

        // The content rows: Dataverse's answer is the rows created by the materializer that match the query's conditions.
        foreach (var table in new[] { "sprk_communicationattachment", "sprk_communicationparticipant", "sprk_emailreviewlog", "sprk_document" })
        {
            _entities
                .Setup(s => s.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == table), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) => ContentRowsMatching(q));
        }
    }

    /// <summary>The <c>team</c> read of the owner check: the one Direct owner team, non-default, in the root unit.</summary>
    private void ServeDirectTeamRow()
    {
        _entities
            .Setup(s => s.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "team"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                var team = new Entity("team", DirectTeamId)
                {
                    ["teamid"] = DirectTeamId,
                    ["name"] = DirectMessageOwnerTeamDouble.OwnerTeamName,
                    ["businessunitid"] = DirectMessageOwnerTeamDouble.RootUnitId,
                    ["isdefault"] = false,
                    ["teamtype"] = new OptionSetValue(0),
                };
                var wantedId = q.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "teamid")?.Values.Single();
                if (wantedId is not null && !wantedId.Equals(DirectTeamId))
                    return new EntityCollection();
                var projected = new Entity("team", DirectTeamId);
                foreach (var column in q.ColumnSet.Columns.Where(team.Contains))
                    projected[column] = team[column];
                return new EntityCollection(new List<Entity> { projected });
            });
        _entities
            .Setup(s => s.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "businessunit"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
    }

    /// <summary>Evaluates a content-row query over the created rows: every equality condition must hold (a message lookup, the
    /// owning team, or the row's own id), as Dataverse evaluates it.</summary>
    private EntityCollection ContentRowsMatching(QueryExpression query)
    {
        bool Holds(Entity row, ConditionExpression condition) => condition.AttributeName switch
        {
            "owningteam" => row.GetAttributeValue<EntityReference>("ownerid")?.Id.Equals(condition.Values.Single()) == true,
            var own when own == query.EntityName + "id" => row.Id.Equals(condition.Values.Single()),
            var lookup => row.GetAttributeValue<EntityReference>(lookup)?.Id.Equals(condition.Values.Single()) == true,
        };

        var conditions = query.Criteria.Conditions.Where(c => c.Operator == ConditionOperator.Equal).ToList();
        return new EntityCollection(_created
            .Where(e => e.LogicalName == query.EntityName && conditions.All(c => Holds(e, c)))
            .Select(e => new Entity(e.LogicalName, e.Id)
            {
                ["owningteam"] = new EntityReference("team", e.GetAttributeValue<EntityReference>("ownerid")!.Id),
            })
            .ToList());
    }

    private void VerifyGrant(string entitySet, Guid rowId, Guid user, Times times) =>
        _shares.Verify(
            g => g.GrantAccessAsync(entitySet, rowId, DataversePrincipalRef.User(user), "ReadAccess", It.IsAny<CancellationToken>()),
            times);

    /// <summary>The rows a Message send stores: the REAL materializer, owned by the Direct team as the owner step leaves content rows.</summary>
    private async Task<(Guid DocumentId, Guid AttachmentId)[]> StoreAttachmentsAsync(Guid messageId, params string[] names)
    {
        var options = new CommunicationOptions
        {
            ApprovedSenders = Array.Empty<ApprovedSenderConfig>(),
            ArchiveContainerId = "b!archive-drive",
        };
        var materializer = new MessageAttachmentMaterializer(
            _uploads.Object,
            _entities.Object,
            Options.Create(options),
            new RecordOwnershipResolverDouble { AnswerFor = _ => Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(DirectTeamId) },
            NullLogger<MessageAttachmentMaterializer>.Instance,
            SpeScopeFactoryStub.NonSecureContainerResolver());

        var stored = new List<(Guid, Guid)>();
        foreach (var name in names)
        {
            var bytes = Encoding.UTF8.GetBytes($"bytes-of-{name}");
            var result = await materializer.MaterializeAsync(new MaterializeAttachmentRequest
            {
                CommunicationId = messageId,
                FileName = name,
                ContentType = "application/pdf",
                Content = new MemoryStream(bytes),
                SizeBytes = bytes.Length,
            });
            result.Succeeded.Should().BeTrue($"'{name}' is stored through the materializer");
            stored.Add((result.Reference!.DocumentId, result.Reference.CommunicationAttachmentId));
        }

        return stored.ToArray();
    }

    // ═══ the thread read worlds ═══════════════════════════════════════════════════════════════════════════════════════════

    private static JsonElement El<T>(T value) => JsonSerializer.SerializeToElement(value);

    private static Dictionary<string, JsonElement> MessageJson(Guid id) => new()
    {
        ["sprk_communicationid"] = El(id.ToString("D")),
        ["createdon"] = El("2026-12-08T10:00:00Z"),
        ["sprk_isinternalonly"] = El(false),
        ["sprk_privilegeclassification"] = El(100000000),
        ["sprk_isprivate"] = El(false),
        ["sprk_subject"] = El("Documents"),
        ["sprk_body"] = El("See attached"),
        ["sprk_bodyformat"] = El(1),
        ["sprk_communicationtype"] = El(100000004),
    };

    /// <summary>A stored <c>sprk_communicationattachment</c> as an OData read returns it (a lookup is <c>_{column}_value</c>).</summary>
    private static Dictionary<string, JsonElement> AttachmentJson(Entity row) => new()
    {
        ["sprk_communicationattachmentid"] = El(row.Id.ToString("D")),
        ["_sprk_communication_value"] = El(row.GetAttributeValue<EntityReference>("sprk_communication").Id.ToString("D")),
        ["_sprk_document_value"] = El(row.GetAttributeValue<EntityReference>("sprk_document").Id.ToString("D")),
        ["sprk_name"] = El(row.GetAttributeValue<string>("sprk_name")),
        ["sprk_attachmenttype"] = El(row.GetAttributeValue<OptionSetValue>("sprk_attachmenttype").Value),
    };

    /// <summary>
    /// The impersonated read, with Dataverse's row security modelled as "only <c>readers</c> are returned the message and its
    /// attachment rows". Every query is recorded with the identity it was made as.
    /// </summary>
    private sealed class ImpersonatedReadWorld
    {
        private readonly HashSet<Guid> _readers;
        private readonly List<Dictionary<string, JsonElement>> _messages = new();
        private readonly List<Dictionary<string, JsonElement>> _attachments = new();

        public ImpersonatedReadWorld(params Guid[] readers) => _readers = readers.ToHashSet();

        public List<(string Set, Guid Caller)> Calls { get; } = new();

        public ImpersonatedReadWorld WithMessage(Guid messageId, IEnumerable<Entity> attachmentRows)
        {
            _messages.Add(MessageJson(messageId));
            _attachments.AddRange(attachmentRows.Select(AttachmentJson));
            return this;
        }

        public Task<ThreadReadResult> ReadThreadAsync(Guid caller)
        {
            var query = new Mock<IImpersonatedCommunicationQuery>();
            query
                .Setup(q => q.QueryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string set, string odata, Guid asCaller, CancellationToken _) =>
                {
                    Calls.Add((set, asCaller));
                    if (!_readers.Contains(asCaller))
                        return Array.Empty<Dictionary<string, JsonElement>>();
                    return set switch
                    {
                        CommunicationSet => _messages,
                        AttachmentSet => _attachments.Where(a => odata.Contains(a["_sprk_communication_value"].GetString()!)).ToList(),
                        _ => Array.Empty<Dictionary<string, JsonElement>>(),
                    };
                });
            var resolver = new Mock<ICallerSystemUserResolver>();
            resolver
                .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((ClaimsPrincipal? principal, CancellationToken _) =>
                    CallerSystemUserResolution.Resolved(principal!.FindFirst("oid")!.Value));
            var identity = new Mock<ISystemUserIdentityResolver>();
            identity.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

            var sut = new CommunicationThreadReadService(
                query.Object,
                new CommunicationAccessFilter(Mock.Of<ILogger<CommunicationAccessFilter>>()),
                resolver.Object,
                identity.Object,
                Mock.Of<ILogger<CommunicationThreadReadService>>());
            var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("oid", caller.ToString("D")) }, "test"));
            return sut.ReadThreadAsync(ThreadId, principal, since: null, top: null, CancellationToken.None);
        }
    }

    /// <summary>
    /// The app-only external read for a contact (no systemuser). BOTH query seams would answer attachment rows if asked, so a read
    /// that started returning attachments, through either, shows.
    /// </summary>
    private sealed class ExternalReadWorld
    {
        private static readonly MessageRootsFilter AllRootsReadable = (_, _) => Task.FromResult<Func<MessageRootLookups, bool>>(_ => true);

        private readonly Guid _messageId;
        private readonly List<Dictionary<string, JsonElement>> _attachments;

        public ExternalReadWorld(Guid messageId, IEnumerable<Entity> attachmentRows)
        {
            _messageId = messageId;
            _attachments = attachmentRows.Select(AttachmentJson).ToList();
        }

        public int AttachmentQueries { get; private set; }

        public Task<AppOnlyRegardingReadResult> ReadAsContactAsync()
        {
            var appOnly = new Mock<IAppOnlyCommunicationQuery>();
            appOnly
                .Setup(q => q.QueryAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string set, string? odata, CancellationToken _) => Answer(set, odata));
            var impersonated = new Mock<IImpersonatedCommunicationQuery>();
            impersonated
                .Setup(q => q.QueryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string set, string odata, Guid _, CancellationToken _) => Answer(set, odata));

            var sut = new CommunicationThreadReadService(
                impersonated.Object,
                new CommunicationAccessFilter(Mock.Of<ILogger<CommunicationAccessFilter>>()),
                Mock.Of<ICallerSystemUserResolver>(MockBehavior.Strict),
                Mock.Of<ISystemUserIdentityResolver>(MockBehavior.Strict), // a contact has no systemuser: no flag is read
                Mock.Of<ILogger<CommunicationThreadReadService>>(),
                appOnly.Object,
                entities: CommunicationSchemaDouble.WithoutReferenceColumns());
            return sut.ReadRegardingAppOnlyAsync("sprk_matter", MatterId, callerSystemUserId: null, AllRootsReadable, CancellationToken.None);
        }

        private IReadOnlyList<Dictionary<string, JsonElement>> Answer(string set, string? odata)
        {
            switch (set)
            {
                case CommunicationSet:
                    var message = MessageJson(_messageId);
                    message["statuscode"] = El(StatusDelivered);
                    message["sprk_direction"] = El(100000001);
                    message["_sprk_regardingmatter_value"] = El(MatterId.ToString("D"));
                    return AppOnlySelectProjection.Project(AppOnlySelectProjection.WithOpenThread(new[] { message }), odata);
                case ThreadSet:
                    return AppOnlySelectProjection.OpenThreadAnswer(odata);
                case AttachmentSet:
                    AttachmentQueries++;
                    return _attachments;
                default:
                    return Array.Empty<Dictionary<string, JsonElement>>();
            }
        }
    }
}
