using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using DV = Sprk.Bff.Api.Services.Dataverse;
using EA = Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// messaging-communication-app-r4, unified-access-control-r2 access gate F1: the impersonated thread reads do not list, to a
/// caller who is not an internal systemuser, an attachment whose <c>sprk_document</c> THE external document narrowing hides.
/// The link row <c>sprk_communicationattachment</c> carries the file's real name and is readable by every reader of its message
/// (<see cref="MessageAttachmentAccessTests"/>), so the read omits the ref; the message itself is still returned.
/// </summary>
/// <remarks>
/// <para><b>The scenario.</b> A flagged-external guest shares a Standard matter with an Open thread. An internal user replies on
/// the thread, To an internal person only, attaching "Settlement-offer-Acme.pdf", which is Restricted: FR-09 (c) creates its copy
/// own-Restricted, so the narrowing hides the copy from the guest. The same reply attaches a Standard document (the control).</para>
/// <para><b>What is real.</b> The attachment rows are written by the REAL <see cref="MessageAttachmentMaterializer"/> (the
/// Restricted one with its FR-09 (c) own Restricted), read by the REAL <see cref="CommunicationThreadReadService"/> with the REAL
/// <see cref="CommunicationAccessFilter"/>, and decided by THE REAL narrowing
/// (<see cref="EA.ExternalDocumentNarrowing.ReadAndDecideAsync"/>) behind the production seam type
/// (<see cref="EA.InternalRouteDocumentNarrowing"/>), over an in-memory OData world holding the copies exactly as the
/// materializer created them.</para>
/// <para><b>What is doubled.</b> The Dataverse boundary only: the entity service the materializer writes through, the SPE upload,
/// the impersonated query seam (Dataverse's row security modelled as "both readers are returned the message and its link rows",
/// as the access gate found), the caller resolver and the per-caller external flag.</para>
/// <para><b>Fail closed.</b> As the internal plane's document routes (<c>InternalPlaneDocumentNarrowing</c>): a narrowing that
/// faults, a document it cannot decide, and a seam the host does not compose hide the ref; the read still answers (no 500).</para>
/// </remarks>
public class ThreadReadAttachmentNarrowingTests
{
    private static readonly Guid Guest = Guid.Parse("e0000000-0000-0000-0000-0000000000f1");
    private static readonly Guid InternalReader = Guid.Parse("10000000-0000-0000-0000-0000000000f1");
    private static readonly Guid ThreadId = AppOnlySelectProjection.OpenThreadId;
    private static readonly Guid MessageId = Guid.Parse("66666666-0000-0000-0000-0000000000f1");
    private static readonly Guid MatterOwnerTeam = Guid.Parse("d1d1d1d1-0000-0000-0000-0000000000f1");

    private const string RestrictedName = "Settlement-offer-Acme.pdf";
    private const string StandardName = "Engagement-letter.pdf";
    private const int RestrictedPermission = 100000002;
    private const int OpenThread = 100000000;

    private const string AttachmentSet = "sprk_communicationattachments";
    private const string CommunicationSet = "sprk_communications";
    private const string ThreadSet = "sprk_communicationthreads";

    private readonly Mock<IGenericEntityService> _entities = new();
    private readonly Mock<ISpeFileOperations> _uploads = new();
    private readonly List<Entity> _created = new();
    private readonly NarrowingWorld _narrowing = new();

    public ThreadReadAttachmentNarrowingTests()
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

    // ═══ must-fire ═══════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Would fail if the thread read stopped asking THE narrowing for an external caller's attachment documents (the leak the
    /// access gate found), renamed a hidden ref instead of omitting it, dropped the message with it, or asked once per row.
    /// </summary>
    [Fact]
    public async Task ReadThread_FlaggedExternalGuest_RestrictedAttachmentOfAnInternalReply_IsOmitted_AndTheMessageIsReturned()
    {
        var (restricted, _) = await InternalReplyWithTwoAttachmentsAsync();
        var world = ReadWorld();

        var result = await world.Sut().ReadThreadAsync(ThreadId, Principal(Guest), since: null, top: null, CancellationToken.None);

        var message = result.Messages.Should().ContainSingle("the guest reads the reply itself").Which;
        message.MessageId.Should().Be(MessageId);
        message.Attachments.Should().NotContain(a => a.DocumentId == restricted, "the Restricted copy is hidden from the guest");
        message.Attachments.Should().NotContain(a => a.FileName == RestrictedName, "its file name is not listed either");
        message.Attachments.Should().OnlyContain(a => a.FileName == StandardName, "a hidden ref is omitted, never renamed");
        world.NarrowingCalls.Should().Be(1, "ONE batched decision for every attachment document of the read");
    }

    // ═══ controls ═══════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>Would fail if the narrowing hid every attachment from an external caller rather than only the hidden ones.</summary>
    [Fact]
    public async Task ReadThread_FlaggedExternalGuest_StandardAttachmentOfTheSameReply_IsStillListed()
    {
        var (_, standard) = await InternalReplyWithTwoAttachmentsAsync();
        var world = ReadWorld();

        var result = await world.Sut().ReadThreadAsync(ThreadId, Principal(Guest), since: null, top: null, CancellationToken.None);

        var reference = result.Messages.Should().ContainSingle().Which.Attachments.Should().ContainSingle().Which;
        reference.DocumentId.Should().Be(standard);
        reference.FileName.Should().Be(StandardName);
    }

    /// <summary>Would fail if the narrowing applied to an internal systemuser, or cost an internal read an app-only read.</summary>
    [Fact]
    public async Task ReadThread_InternalReader_SeesBothAttachments_AndTheNarrowingIsNotAsked()
    {
        var (restricted, standard) = await InternalReplyWithTwoAttachmentsAsync();
        var world = ReadWorld();

        var result = await world.Sut().ReadThreadAsync(ThreadId, Principal(InternalReader), since: null, top: null, CancellationToken.None);

        result.Messages.Should().ContainSingle().Which.Attachments.Select(a => (a.DocumentId, a.FileName)).Should().BeEquivalentTo(
            new[] { ((Guid?)restricted, RestrictedName), ((Guid?)standard, StandardName) });
        world.NarrowingCalls.Should().Be(0);
    }

    /// <summary>
    /// Would fail if only the thread read narrowed: the by-regarding and filtered reads build their attachment refs on the same
    /// shared message pipeline (<c>QueryVisibleMessagesCoreAsync</c>).
    /// </summary>
    [Fact]
    public async Task QueryCommunications_FlaggedExternalGuest_ByThread_OmitsTheRestrictedAttachment_AndKeepsTheStandardOne()
    {
        var (_, standard) = await InternalReplyWithTwoAttachmentsAsync();
        var world = ReadWorld();

        var result = await world.Sut().QueryCommunicationsAsync(
            thread: ThreadId.ToString("D"), regarding: null, channel: null, from: null, to: null, participant: null,
            Principal(Guest), CancellationToken.None);

        var message = result.Messages.Should().ContainSingle().Which;
        message.Attachments.Select(a => (a.DocumentId, a.FileName)).Should().Equal(((Guid?)standard, StandardName));
    }

    // ═══ fail closed ═════════════════════════════════════════════════════════════════════════════════════════════════════

    public enum Undecided
    {
        /// <summary>The narrowing's own document read throws.</summary>
        NarrowingFaults,

        /// <summary>The documents do not come back to the narrowing's read (not decided).</summary>
        DocumentsNotDecidable,

        /// <summary>The host does not compose the narrowing seam.</summary>
        SeamNotComposed,
    }

    /// <summary>
    /// Would fail if a narrowing that cannot answer showed the refs (fail open) or failed the read (a 500): the internal plane's
    /// document routes hide every document on a fault and still answer, and this read matches them.
    /// </summary>
    [Theory]
    [InlineData(Undecided.NarrowingFaults)]
    [InlineData(Undecided.DocumentsNotDecidable)]
    [InlineData(Undecided.SeamNotComposed)]
    public async Task ReadThread_FlaggedExternalGuest_NarrowingCannotDecide_OmitsEveryAttachment_AndStillReturnsTheMessage(Undecided how)
    {
        await InternalReplyWithTwoAttachmentsAsync(seedNarrowingWorld: how != Undecided.DocumentsNotDecidable);
        if (how == Undecided.NarrowingFaults)
            _narrowing.Fault = "sprk_documents";
        var world = ReadWorld(composeSeam: how != Undecided.SeamNotComposed);

        var read = () => world.Sut().ReadThreadAsync(ThreadId, Principal(Guest), since: null, top: null, CancellationToken.None);

        var result = (await read.Should().NotThrowAsync("an undecidable narrowing hides, it does not fail the read")).Subject;
        var message = result.Messages.Should().ContainSingle("the message is still returned").Which;
        message.Attachments.Should().BeEmpty();
    }

    // ═══ the world ═══════════════════════════════════════════════════════════════════════════════════════════════════════

    private static ClaimsPrincipal Principal(Guid user) =>
        new(new ClaimsIdentity(new[] { new Claim("oid", user.ToString("D")) }, "test"));

    /// <summary>
    /// The internal reply's two attachments, stored by the REAL materializer as the Message send stores them: the Restricted
    /// source's copy with its FR-09 (c) own Restricted, the Standard source's copy with none. Unless told otherwise, the
    /// narrowing's world then holds the reply (not internal-only, in the Open thread) and the two copies as created.
    /// </summary>
    private async Task<(Guid Restricted, Guid Standard)> InternalReplyWithTwoAttachmentsAsync(bool seedNarrowingWorld = true)
    {
        var restricted = await StoreAsync(RestrictedName, ownAccessPermission: DV.InheritedAccessPermission.Restricted);
        var standard = await StoreAsync(StandardName, ownAccessPermission: null);

        if (seedNarrowingWorld)
        {
            _narrowing.Communication(internalOnly: false, _narrowing.Thread(OpenThread), communicationId: MessageId);
            foreach (var copy in _created.Where(e => e.LogicalName == "sprk_document"))
            {
                _narrowing.Document(copy.Id, copy.GetAttributeValue<OptionSetValue>(DV.InheritedAccessPermission.Column)?.Value,
                    copy.GetAttributeValue<EntityReference>("sprk_relatedcommunication")?.Id);
            }

            // The premise, from THE decision itself: the guest cannot open the Restricted copy and can open the Standard one.
            var premise = await EA.ExternalDocumentNarrowing.ReadAndDecideAsync(new[] { restricted, standard }, _narrowing.Query, CancellationToken.None);
            premise.ReasonFor(restricted).Should().Be(EA.DocumentNarrowingReason.OwnRestricted);
            premise.ReasonFor(standard).Should().Be(EA.DocumentNarrowingReason.Visible);
        }

        return (restricted, standard);
    }

    private async Task<Guid> StoreAsync(string name, int? ownAccessPermission)
    {
        var materializer = new MessageAttachmentMaterializer(
            _uploads.Object,
            _entities.Object,
            Options.Create(new CommunicationOptions { ApprovedSenders = Array.Empty<ApprovedSenderConfig>(), ArchiveContainerId = "b!archive-drive" }),
            new RecordOwnershipResolverDouble { AnswerFor = _ => DV.RecordOwnerResolution.Owned(MatterOwnerTeam) },
            NullLogger<MessageAttachmentMaterializer>.Instance,
            SpeScopeFactoryStub.NonSecureContainerResolver());

        var bytes = Encoding.UTF8.GetBytes($"bytes-of-{name}");
        var result = await materializer.MaterializeAsync(new MaterializeAttachmentRequest
        {
            CommunicationId = MessageId,
            FileName = name,
            ContentType = "application/pdf",
            Content = new MemoryStream(bytes),
            SizeBytes = bytes.Length,
            OwnAccessPermission = ownAccessPermission,
        });
        result.Succeeded.Should().BeTrue($"'{name}' is stored through the materializer");
        return result.Reference!.DocumentId;
    }

    private ReadWorldState ReadWorld(bool composeSeam = true) => new(this, composeSeam);

    private static JsonElement El<T>(T value) => JsonSerializer.SerializeToElement(value);

    private sealed class ReadWorldState
    {
        private readonly ThreadReadAttachmentNarrowingTests _test;
        private readonly bool _composeSeam;

        public ReadWorldState(ThreadReadAttachmentNarrowingTests test, bool composeSeam)
        {
            _test = test;
            _composeSeam = composeSeam;
        }

        public int NarrowingCalls { get; private set; }

        public CommunicationThreadReadService Sut()
        {
            var readers = new HashSet<Guid> { Guest, InternalReader };
            var message = new Dictionary<string, JsonElement>
            {
                ["sprk_communicationid"] = El(MessageId.ToString("D")),
                ["createdon"] = El("2026-12-09T10:00:00Z"),
                ["sprk_isinternalonly"] = El(false),
                ["sprk_privilegeclassification"] = El(100000000),
                ["sprk_isprivate"] = El(false),
                ["sprk_subject"] = El("Re: Settlement"),
                ["sprk_body"] = El("Attached"),
                ["sprk_bodyformat"] = El(1),
                ["sprk_communicationtype"] = El(100000004),
                ["_sprk_communicationthread_value"] = El(ThreadId.ToString("D")),
            };
            var links = _test._created.Where(e => e.LogicalName == "sprk_communicationattachment").Select(row => new Dictionary<string, JsonElement>
            {
                ["sprk_communicationattachmentid"] = El(row.Id.ToString("D")),
                ["_sprk_communication_value"] = El(row.GetAttributeValue<EntityReference>("sprk_communication").Id.ToString("D")),
                ["_sprk_document_value"] = El(row.GetAttributeValue<EntityReference>("sprk_document").Id.ToString("D")),
                ["sprk_name"] = El(row.GetAttributeValue<string>("sprk_name")),
                ["sprk_attachmenttype"] = El(row.GetAttributeValue<OptionSetValue>("sprk_attachmenttype").Value),
            }).ToList();

            var query = new Mock<IImpersonatedCommunicationQuery>();
            query
                .Setup(q => q.QueryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string set, string odata, Guid asCaller, CancellationToken _) =>
                {
                    if (!readers.Contains(asCaller))
                        return Array.Empty<Dictionary<string, JsonElement>>();
                    return set switch
                    {
                        CommunicationSet => new List<Dictionary<string, JsonElement>> { message },
                        AttachmentSet => links.Where(a => odata.Contains(a["_sprk_communication_value"].GetString()!)).ToList(),
                        ThreadSet => AppOnlySelectProjection.OpenThreadAnswer(odata),
                        _ => Array.Empty<Dictionary<string, JsonElement>>(),
                    };
                });
            var resolver = new Mock<ICallerSystemUserResolver>();
            resolver
                .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((ClaimsPrincipal? principal, CancellationToken _) =>
                    CallerSystemUserResolution.Resolved(principal!.FindFirst("oid")!.Value));
            var identity = new Mock<ISystemUserIdentityResolver>();
            identity.Setup(i => i.IsExternalAsync(Guest, It.IsAny<CancellationToken>())).ReturnsAsync(true);
            identity.Setup(i => i.IsExternalAsync(InternalReader, It.IsAny<CancellationToken>())).ReturnsAsync(false);

            var services = new ServiceCollection();
            if (_composeSeam)
            {
                services.AddSingleton<EA.InternalRouteDocumentNarrowing>((ids, ct) =>
                {
                    NarrowingCalls++;
                    return EA.ExternalDocumentNarrowing.ReadAndDecideAsync(ids, _test._narrowing.Query, ct);
                });
            }

            return new CommunicationThreadReadService(
                query.Object,
                new CommunicationAccessFilter(Mock.Of<ILogger<CommunicationAccessFilter>>()),
                resolver.Object,
                identity.Object,
                Mock.Of<ILogger<CommunicationThreadReadService>>(),
                attachmentNarrowing: new ThreadAttachmentReadNarrowing(
                    services.BuildServiceProvider(), NullLogger<ThreadAttachmentReadNarrowing>.Instance));
        }
    }

    /// <summary>
    /// THE narrowing's reads: an in-memory Dataverse for the sets it reads by key (as <see cref="MessageAttachmentSecureSourceRuleTests"/>'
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

        public void Document(Guid id, int? permission, Guid? communication) =>
            _sets["sprk_documents"].Rows.Add(Json(new Dictionary<string, object?>
            {
                ["sprk_documentid"] = id.ToString(),
                ["sprk_accesspermission"] = permission,
                ["_sprk_relatedcommunication_value"] = communication?.ToString(),
                ["_sprk_parentdocument_value"] = null,
            }));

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

        public void Communication(bool internalOnly, Guid thread, Guid communicationId) =>
            _sets["sprk_communications"].Rows.Add(Json(new Dictionary<string, object?>
            {
                ["sprk_communicationid"] = communicationId.ToString(),
                ["sprk_isinternalonly"] = internalOnly,
                ["_sprk_communicationthread_value"] = thread.ToString(),
                ["sprk_accesspermission"] = null,
                ["sprk_documentfilingpending"] = null,
            }));

        private static Dictionary<string, JsonElement> Json(Dictionary<string, object?> row) =>
            row.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value));
    }
}
