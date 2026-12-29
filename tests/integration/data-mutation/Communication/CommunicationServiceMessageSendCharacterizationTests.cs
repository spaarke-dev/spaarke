using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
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
/// Characterization (messaging-communication-app-r4 task 001): pins what <c>CommunicationService.SendMessageAsync</c> does TODAY
/// for a Message send, so task 004 (attachments on a Message) and task 022 (the Spaarke-native channel replacing ACS Chat) can
/// prove they changed nothing else: which thread the message is filed into, the order of the steps, the record-create failure and
/// the empty-body refusal. The #3881 test (named attachments were dropped without a word) was flipped by task 004. Task 022 removed
/// the ACS-named tests, made a record-create failure fail the send and added the unfiled-send Direct thread test (owner, 2026-12-10).
/// </summary>
/// <remarks>
/// <para>Driven through the public entry point <see cref="CommunicationService.SendAsync"/> with the REAL
/// <see cref="ThreadResolver"/> + <see cref="MessagingThreadKeyStrategy"/>, the REAL <see cref="DirectMessageOwnerStep"/> and the
/// REAL <see cref="CommunicationArrivedProducer"/> where the order is observed. Doubled: the Dataverse boundary
/// (<see cref="IGenericEntityService"/>), the POA share seam, the Direct thread access service, the internal-user email read, the
/// enrichment service, and the channel sender (a recording double, so no ACS or Graph call). The harness follows
/// <c>DirectMessageRecipientStampTests</c> and <c>CommunicationServiceMessageSendTests</c> (not edited).</para>
/// <para>ACS isolation: until task 022 the Message sender's result carried an ACS thread id. Every assertion that depended on that
/// id, the ACS identity or the echo mark lived in a test whose name contained <c>Acs</c>, and task 022 removed exactly those.</para>
/// <para>Order of the steps (code order, which matches design.md section 4.2): prepare the record, the (native, no-op) sender, record
/// create, thread join with its grant, enrichment, participant index, <c>OwnDirectAfterContentAsync</c>, then
/// communication-arrived. The participant index is a no-op without an indexer, so its position is not characterizable here.</para>
/// </remarks>
public partial class CommunicationServiceMessageSendCharacterizationTests
{
    private const string SenderOid = "11111111-1111-1111-1111-111111111111";
    private const string SenderAddress = "sender@contoso.com";
    private const string OtherAddress = "other@contoso.com";
    private const string ThirdAddress = "third@contoso.com";
    private const string ThreadLookup = "sprk_communicationthread";
    private const int ThreadTypeDirect = 100000001;

    private static readonly Guid Sender = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Other = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid DirectThread = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid DefaultThread = Guid.Parse("56565656-5656-5656-5656-565656565656");
    private static readonly Guid MessageId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid Matter = Guid.Parse("4d4d4d4d-4444-4444-4444-444444444444");
    private static readonly Guid AppUser = Guid.Parse("77777777-7777-7777-7777-777777777777");

    /// <summary>Everything the send does, in the order it does it (single-threaded: one send per test).</summary>
    private readonly List<string> _events = new();

    private readonly Mock<IGenericEntityService> _entities = new();
    private readonly Mock<IDirectThreadAccessService> _directAccess = new();
    private readonly Mock<IDataverseRecordShareService> _shares = RecordShareDoubles.SenderCanRead();
    private readonly Mock<IDocumentDataverseService> _documents = new();
    private readonly Mock<ICommunicationEnrichmentService> _enrichment = new();
    private readonly RecordingSender _sender;
    private readonly List<Entity> _created = new();
    private readonly List<Dictionary<string, object>> _messageUpdates = new();
    private readonly List<QueryExpression> _threadQueries = new();
    private readonly List<Guid> _arrivedReads = new();
    private readonly EventLog<DirectMessageOwnerStep> _stepLog;

    private Entity _messageRow = MessageRow();
    private Entity _threadRow = ThreadRow(owner: Sender);
    private List<DataversePrincipalAccess> _threadShares = new() { UserShare(Other) };
    private bool _failTheRecordCreate;

    /// <summary>The readers the join's grant decides for a message with no pair; <c>null</c>: it could not read them.</summary>
    private IReadOnlyList<Guid>? _joinReaders = [Sender];

    public CommunicationServiceMessageSendCharacterizationTests()
    {
        _sender = new RecordingSender(_events);
        _stepLog = new EventLog<DirectMessageOwnerStep>(_events);

        _entities
            .Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity entity, CancellationToken _) =>
            {
                _events.Add("create:" + entity.LogicalName);
                if (entity.LogicalName == "sprk_communication" && _failTheRecordCreate)
                    throw new HttpRequestException("simulated Dataverse fault on the record create");
                _created.Add(entity);
                return Task.FromResult(entity.LogicalName == "sprk_communication" ? MessageId : DirectThread);
            });

        _entities
            .Setup(e => e.RetrieveAsync("sprk_communication", MessageId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _messageRow);
        _entities
            .Setup(e => e.RetrieveAsync(ThreadLookup, DirectThread, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _threadRow);

        _entities
            .Setup(e => e.UpdateAsync("sprk_communication", MessageId, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, Dictionary<string, object>, CancellationToken>((_, _, fields, _) =>
            {
                _messageUpdates.Add(fields);
                if (fields.ContainsKey(ThreadLookup))
                    _events.Add("file:thread");
                return Task.CompletedTask;
            });

        // The per-record default thread (Tier 2): the query is captured so a test can pin its keys.
        _entities
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == ThreadLookup), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                _threadQueries.Add(q);
                return new EntityCollection(new List<Entity> { new(ThreadLookup, DefaultThread) });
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

        _directAccess
            .Setup(d => d.GrantMessageAccessAsync(It.IsAny<Guid>(), It.IsAny<ThreadAssignment>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, ThreadAssignment, CancellationToken>((_, assignment, _) =>
            {
                _events.Add("grant");
                assignment.JoinReaders?.Decide(_joinReaders);
            })
            .Returns(Task.CompletedTask);

        _enrichment
            .Setup(e => e.EnrichAsync(
                It.IsAny<Guid>(), It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback(() => _events.Add("enrich"))
            .Returns(Task.CompletedTask);
    }

    // ── Thread targeting ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SendMessage_WithAnExplicitThreadId_FilesTheMessageIntoThatThread_AndNeverConsultsTheThreadResolver()
    {
        var resolver = new Mock<IThreadResolver>(MockBehavior.Strict); // any call would throw: the explicit branch bypasses it

        var response = await Service(resolver.Object)
            .SendAsync(MessageTo(OtherAddress) with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        var filing = _messageUpdates.Should().ContainSingle(u => u.ContainsKey(ThreadLookup), "the message is filed in ONE update").Which;
        ((EntityReference)filing[ThreadLookup]).Id.Should().Be(DirectThread);
        resolver.Invocations.Should().BeEmpty();
        _directAccess.Verify(d => d.FindOrCreateDirectThreadAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _directAccess.Verify(
            d => d.GrantMessageAccessAsync(
                MessageId, It.Is<ThreadAssignment>(a => a.ThreadId == DirectThread && a.Audience == ThreadGrantAudience.DirectParticipants),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _created.Should().NotContain(e => e.LogicalName == ThreadLookup, "no thread is created for an explicit target");
    }

    [Fact]
    public async Task SendMessage_WithNoThreadIdAndARegardingRecord_FilesTheMessageIntoTheRecordsDefaultThread()
    {
        _messageRow = MessageRow(regardingMatter: Matter);
        _sender.ProviderThreadId = null; // no transport thread id: the key strategy has nothing to group on and skips

        var response = await Service(RealResolver()).SendAsync(MessageFiledUnderMatter(), Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        var filing = _messageUpdates.Should().ContainSingle(u => u.ContainsKey(ThreadLookup)).Which;
        ((EntityReference)filing[ThreadLookup]).Id.Should().Be(DefaultThread);
        _created.Should().NotContain(e => e.LogicalName == ThreadLookup, "the record's existing default thread is joined, not a new thread");

        // Tier 2 is keyed on the default-thread marker and the regarding record's id.
        var query = _threadQueries.Should().ContainSingle().Which;
        query.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_isdefaultthread" && (bool)c.Values.Single());
        query.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_regardingrecordid" && (string)c.Values.Single() == Matter.ToString());
        _directAccess.Verify(
            d => d.GrantMessageAccessAsync(MessageId, ThreadAssignment.Anchored(DefaultThread, "sprk_matter", Matter), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task SendMessage_OneToOneDirectSendWithNoThreadId_FilesTheMessageIntoThePairsDirectThread()
    {
        var resolver = new Mock<IThreadResolver>(MockBehavior.Strict); // the pair route files it; the resolver is not reached
        PairThreadAsStored();

        var response = await Service(resolver.Object, identities: Directory()).SendAsync(MessageTo(OtherAddress), Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        _directAccess.Verify(d => d.FindOrCreateDirectThreadAsync(Sender, Other, It.IsAny<CancellationToken>()), Times.Once);
        var filing = _messageUpdates.Should().ContainSingle(u => u.ContainsKey(ThreadLookup)).Which;
        ((EntityReference)filing[ThreadLookup]).Id.Should().Be(DirectThread);
        ((EntityReference)filing["sprk_directrecipient"]).Id.Should().Be(Other, "the Direct filing write carries the other participant");
        resolver.Invocations.Should().BeEmpty();
        _created.Should().NotContain(e => e.LogicalName == ThreadLookup);
        response.RecipientsNotReached.Should().BeNull("the pair route reached the recipient");
    }

    /// <summary>
    /// r4 task 022 (owner, 2026-12-10): a send that names no thread, is filed under no record and is not routed to a pair (two
    /// recipients) gets a NEW Direct thread of its own, as each such send did under ACS, and never the sender's one per-user catch-all
    /// thread. (The two ACS-keyed tests that stood here were removed with the ACS transport.)
    /// </summary>
    [Fact]
    public async Task SendMessage_UnfiledSendNotRoutedToAPair_CreatesANewDirectThread_NotTheSendersCatchAllThread()
    {
        var response = await Service(RealResolver(), identities: Directory(), arrived: ArrivedProducer())
            .SendAsync(MessageTo(OtherAddress, ThirdAddress), Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        var thread = _created.Should().ContainSingle(e => e.LogicalName == ThreadLookup).Which;
        thread.GetAttributeValue<OptionSetValue>("sprk_threadtype").Value.Should().Be(ThreadTypeDirect);
        _created.Should().NotContain(e => e.LogicalName == "sprk_communicationchannelref", "a key-less create writes no channel-ref row");
        _threadQueries.Should().BeEmpty("neither the record's default thread nor the per-user catch-all thread is looked up");
        ((EntityReference)_messageUpdates.Should().ContainSingle(u => u.ContainsKey(ThreadLookup)).Which[ThreadLookup]).Id.Should().Be(DirectThread);
        _directAccess.Verify(d => d.FindOrCreateDirectThreadAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

        // uac-r2 F2 (owner, 2026-12-11): the sender can read what they sent. The new Direct thread is OWNED BY THE SENDER, and the
        // message is granted to the thread's Direct participants (its owner and shares: here, the sender alone).
        var owner = thread.GetAttributeValue<EntityReference>("ownerid");
        owner.Should().NotBeNull("an app-owned thread with no shares would leave the message readable by nobody");
        owner!.LogicalName.Should().Be("systemuser");
        owner.Id.Should().Be(Sender);
        _directAccess.Verify(
            d => d.GrantMessageAccessAsync(MessageId, ThreadAssignment.Direct(DirectThread), It.IsAny<CancellationToken>()),
            Times.Once);

        // Nobody else can read it, so nobody is notified, and the sender is told who was not reached and why.
        _arrivedReads.Should().BeEmpty("a message only its sender can read notifies nobody");
        response.RecipientsNotReached.Should().BeEquivalentTo(new[]
        {
            new { Address = OtherAddress, Reason = RecipientNotReached.SeveralRecipients },
            new { Address = ThirdAddress, Reason = RecipientNotReached.SeveralRecipients },
        });
        response.RecipientsNotReached!.Should().OnlyContain(r => !string.IsNullOrWhiteSpace(r.Detail));
    }

    /// <summary>uac-r2 F2 (owner, 2026-12-11): an address that is not a Spaarke user is named back to the sender with its reason.</summary>
    [Fact]
    public async Task SendMessage_UnfiledSendToAnAddressThatIsNotASpaarkeUser_IsReadableByTheSender_AndNamesTheRecipientAsNotReached()
    {
        const string stranger = "stranger@fabrikam.com";

        var response = await Service(RealResolver(), identities: Directory(), arrived: ArrivedProducer())
            .SendAsync(MessageTo(stranger), Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        _created.Single(e => e.LogicalName == ThreadLookup).GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(Sender);
        _arrivedReads.Should().BeEmpty();
        response.RecipientsNotReached.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { Address = stranger, Reason = RecipientNotReached.NotASpaarkeUser });
    }
    /// <summary>
    /// r4 task 022 review F1: with no ThreadId, a message filed under a record joins the record's default thread, known only after
    /// the create, and that thread may be Private. The row is written internal-only and lowered only when the joined thread reads
    /// Open; a Private (or unreadable) default thread keeps it internal-only. A row is never written shareable while its thread is
    /// unknown (CommunicationInternalOnlyFloor).
    /// </summary>
    [Theory]
    [InlineData(100000000, false)] // Open default thread → lowered to shareable
    [InlineData(100000001, true)]  // Private default thread → stays internal-only
    [InlineData(null, true)]       // no privacy value → stays internal-only (fail closed)
    public async Task SendMessage_FiledUnderARecordWithNoThreadId_IsWrittenInternalOnly_AndLoweredOnlyWhenTheDefaultThreadIsOpen(
        int? defaultThreadPrivacy, bool staysInternalOnly)
    {
        _messageRow = MessageRow(regardingMatter: Matter);
        var defaultThread = new Entity(ThreadLookup, DefaultThread);
        if (defaultThreadPrivacy is { } privacy)
            defaultThread["sprk_privacystate"] = new OptionSetValue(privacy);
        _entities
            .Setup(e => e.RetrieveAsync(ThreadLookup, DefaultThread, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(defaultThread);

        await Service(RealResolver()).SendAsync(MessageFiledUnderMatter(), Caller(), CancellationToken.None);

        _created.Single(e => e.LogicalName == "sprk_communication").GetAttributeValue<bool?>("sprk_isinternalonly")
            .Should().BeTrue("the row is written before its thread is known");
        var lowered = _messageUpdates.Where(u => u.ContainsKey("sprk_isinternalonly")).ToList();
        if (staysInternalOnly)
            lowered.Should().BeEmpty();
        else
            lowered.Should().ContainSingle().Which["sprk_isinternalonly"].Should().Be(false);
    }

    [Fact]
    public async Task SendMessage_FiledUnderARecordAndAskedInternalOnly_StaysInternalOnly_AndIsNeverLowered()
    {
        _messageRow = MessageRow(regardingMatter: Matter);
        _entities
            .Setup(e => e.RetrieveAsync(ThreadLookup, DefaultThread, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(ThreadLookup, DefaultThread) { ["sprk_privacystate"] = new OptionSetValue(100000000) });

        await Service(RealResolver()).SendAsync(MessageFiledUnderMatter() with { IsInternalOnly = true }, Caller(), CancellationToken.None);

        _created.Single(e => e.LogicalName == "sprk_communication").GetAttributeValue<bool?>("sprk_isinternalonly").Should().BeTrue();
        _messageUpdates.Should().NotContain(u => u.ContainsKey("sprk_isinternalonly"));
    }

    /// <summary>
    /// r4 task 022: a 1:1 unfiled send whose pair thread is not usable (here Private, so not a strict Open pair) is not routed to
    /// it; the thread resolver files it with CreateWhenNoChannelKey, so it gets a new Direct thread of its own.
    /// </summary>
    [Fact]
    public async Task SendMessage_OneToOneSendWhosePairThreadIsNotAStrictOpenPair_GetsANewDirectThread()
    {
        _directAccess
            .Setup(d => d.FindOrCreateDirectThreadAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid caller, Guid other, CancellationToken _) =>
            {
                var row = ThreadRow(caller);
                row["sprk_privacystate"] = new OptionSetValue(100000001); // Private
                _threadRow = row;
                _threadShares = new() { UserShare(other) };
                return DirectThread;
            });

        var response = await Service(RealResolver(), identities: Directory()).SendAsync(MessageTo(OtherAddress), Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        _directAccess.Verify(d => d.FindOrCreateDirectThreadAsync(Sender, Other, It.IsAny<CancellationToken>()), Times.Once);
        var created = _created.Should().ContainSingle(e => e.LogicalName == ThreadLookup).Which;
        created.GetAttributeValue<OptionSetValue>("sprk_threadtype").Value.Should().Be(ThreadTypeDirect);
        created.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(Sender, "the sender can read what they sent");
        _threadQueries.Should().BeEmpty("no default or catch-all thread is looked up");
        response.RecipientsNotReached.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { Address = OtherAddress, Reason = RecipientNotReached.ConversationUnavailable });
    }
    // ── Call order ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SendMessage_OnTheDirectPairRoute_RunsPrepareSendCreateJoinOwnDirectEnrichGrantArrivedInThatOrder()
    {
        PairThreadAsStored();
        var step = new DirectMessageOwnerStep(
            _directAccess.Object, _entities.Object, DirectMessageOwnerTeamDouble.Unconfigured(), _stepLog, recordShares: _shares.Object);

        await Service(new Mock<IThreadResolver>(MockBehavior.Strict).Object, identities: Directory(), ownerStep: step, arrived: ArrivedProducer())
            .SendAsync(MessageTo(OtherAddress), Caller(), CancellationToken.None);

        _events.Should().Equal(
            "prepare",                    // BuildMessageDataverseRecordAsync: the record, filing and owner are decided first
            "send",                       // the transport send
            "create:sprk_communication",  // CreatePreparedRecordAsync, after the send
            "file:thread",                // the join (ResolveSentMessageThreadAsync) ...
            "grant",                      // ... and its grant at the join (GrantAtJoinAsync)
            "ownDirect",                  // OwnDirectAfterContentAsync, after the participant index; #4211: before enrichment, so
                                          // the pair recheck comes before anything a failed send cannot take back
            "enrich",                     // direction-symmetric enrichment
            "grant",                      // #4211: the join's grant again, so the rows enrichment wrote are granted
            "arrived");                   // communication-arrived, last
    }

    /// <summary>A reply into a Direct thread of three (no pair): when the join could not read its readers, the message is removed before
    /// enrichment and nobody is notified; when it could, both run.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendMessage_IntoAThreadOfThree_RunsEnrichmentAndArrived_OnlyWhenItsReadersWereRead(bool readersRead)
    {
        _threadShares = new() { UserShare(Other), UserShare(AppUser) };
        _joinReaders = readersRead ? [Sender, Other] : null;
        var step = new DirectMessageOwnerStep(
            _directAccess.Object, _entities.Object, DirectMessageOwnerTeamDouble.Unconfigured(), _stepLog, recordShares: _shares.Object);
        var service = Service(new Mock<IThreadResolver>(MockBehavior.Strict).Object, ownerStep: step, arrived: ArrivedProducer());

        var act = () => service.SendAsync(MessageTo(OtherAddress) with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        if (readersRead)
        {
            await act.Should().NotThrowAsync();
            _events.Should().Contain("enrich").And.Contain("arrived");
            return;
        }

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(503);
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, It.IsAny<CancellationToken>()), Times.Once);
        _events.Should().NotContain("enrich").And.NotContain("arrived");
        _arrivedReads.Should().BeEmpty();
    }

    [Fact]
    public async Task SendMessage_WhenTheRecordCreateFails_Is503MessageNotSaved_AndRunsNoLaterStep()
    {
        // r4 task 022 (owner, 2026-12-10): a native Message is delivered by its record, so a failed create fails the send. Under
        // ACS this returned success with no record id, because the inbound echo stored the message later; no echo exists now.
        _failTheRecordCreate = true;

        var act = () => Service(new Mock<IThreadResolver>(MockBehavior.Strict).Object, arrived: ArrivedProducer())
            .SendAsync(MessageTo(OtherAddress), Caller(), CancellationToken.None);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        problem.StatusCode.Should().Be(503);
        _events.Should().Equal("prepare", "send", "create:sprk_communication");
        _messageUpdates.Should().BeEmpty("with no record there is no thread join, enrichment, owner step or arrival");
        _arrivedReads.Should().BeEmpty();
    }

    // ── Refusal ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SendMessage_WithAnEmptyBodyAndNoAttachments_Is400ValidationError_AndSendsAndWritesNothing(string body)
    {
        var act = () => Service(new Mock<IThreadResolver>(MockBehavior.Strict).Object)
            .SendAsync(MessageTo(OtherAddress) with { Body = body }, Caller(), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refusal.StatusCode.Should().Be(400);
        refusal.Code.Should().Be("VALIDATION_ERROR");
        refusal.Title.Should().Be("Validation Error");
        refusal.Detail.Should().Be("Message body is required.");
        _sender.Sends.Should().Be(0);
        _created.Should().BeEmpty();
        _events.Should().BeEmpty();
    }

    // ── #3881: named attachments are honoured (flipped by task 004) ────────────────────────────────────────────────────

    /// <summary>
    /// Flipped deliberately by task 004. Until then a Message naming documents succeeded and dropped them without a word (the
    /// documents were never read). Now every named document is checked BEFORE the send, so an unknown one refuses the whole send and
    /// nothing is sent or written. The attached, partial, record-less and attachment-only outcomes are pinned by
    /// <see cref="CommunicationServiceMessageAttachmentSendTests"/>.
    /// </summary>
    [Fact]
    public async Task SendMessage_NamingAttachmentDocumentIds_Issue3881_ChecksThemBeforeTheSend_AndAnUnknownOneRefusesTheWholeSend()
    {
        var unknown = Guid.NewGuid().ToString(); // no sprk_document row: the document read answers null
        var request = MessageTo(OtherAddress) with { AttachmentDocumentIds = new[] { unknown } };
        var speNeverCalled = (SpeFileStore)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SpeFileStore));

        var act = () => Service(new Mock<IThreadResolver>(MockBehavior.Strict).Object, scopeFactory: SpeScopeFactoryStub.Create(speNeverCalled))
            .SendAsync(request, Caller(), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refusal.StatusCode.Should().Be(404);
        refusal.Code.Should().Be("ATTACHMENT_NOT_FOUND");
        _documents.Verify(d => d.GetDocumentAsync(unknown, It.IsAny<CancellationToken>()), Times.Once, "the named document is read before the send");
        _sender.Sends.Should().Be(0);
        _created.Should().BeEmpty();
        _events.Should().Equal("prepare");
    }

    // ── Rig ────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private ThreadResolver RealResolver() =>
        new(new IThreadKeyStrategy[] { new MessagingThreadKeyStrategy() }, _entities.Object, new RecordOwnershipResolverDouble(),
            NullLogger<ThreadResolver>.Instance, _directAccess.Object, recordShares: _shares.Object);

    private CommunicationService Service(
        IThreadResolver resolver,
        EA.IContactIdentityStore? identities = null,
        DirectMessageOwnerStep? ownerStep = null,
        CommunicationArrivedProducer? arrived = null,
        Microsoft.Extensions.DependencyInjection.IServiceScopeFactory? scopeFactory = null,
        Sprk.Bff.Api.Services.Jobs.JobSubmissionService? jobs = null)
    {
        var options = new CommunicationOptions { ApprovedSenders = Array.Empty<ApprovedSenderConfig>(), DefaultMailbox = "noreply@contoso.com" };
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

        return new CommunicationService(
            dispatcher,
            senderValidator,
            comm.Object,
            _entities.Object,
            _documents.Object,
            null!, // CommunicationAccountService: not reached on the message path
            jobs!, // reached only by a send that defers its post-send work (#4504)
            _enrichment.Object,
            Options.Create(options),
            CoreAncestorResolverFixtures.Inert(),
            ownership,
            NullLogger<CommunicationService>.Instance,
            resolver,
            scopeFactory: scopeFactory,
            directThreadAccess: _directAccess.Object,
            arrivedProducer: arrived,
            recordShares: _shares.Object,
            contactIdentities: identities,
            directMessageOwnerStep: ownerStep);
    }

    private static SendCommunicationRequest MessageTo(params string[] to) => new()
    {
        To = to,
        Subject = "Characterization",
        Body = "hello",
        BodyFormat = BodyFormat.PlainText,
        CommunicationType = CommunicationType.Message,
    };

    private static SendCommunicationRequest MessageFiledUnderMatter() => MessageTo(OtherAddress) with
    {
        Associations = new[] { new CommunicationAssociation { EntityType = "sprk_matter", EntityId = Matter } },
    };

    private static HttpContext Caller() => new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("oid", SenderOid), new Claim("preferred_username", SenderAddress) }, "test")),
    };

    private static Entity MessageRow(Guid? regardingMatter = null)
    {
        var row = new Entity("sprk_communication", MessageId)
        {
            ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Message),
            ["sprk_sentby"] = new EntityReference("systemuser", Sender),
        };
        if (regardingMatter is { } m)
            row["sprk_regardingmatter"] = new EntityReference("sprk_matter", m);
        return row;
    }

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
            .ReturnsAsync((string email, CancellationToken _) =>
            {
                var users = new[] { (Sender, SenderAddress), (Other, OtherAddress) }
                    .Where(u => string.Equals(u.Item2, email, StringComparison.OrdinalIgnoreCase))
                    .Select(u => new EA.SystemUserEmailRow(u.Item1, false, u.Item2, null))
                    .ToArray();
                return EA.SystemUserEmailLookup.Of(users);
            });
        return store.Object;
    }

    /// <summary>The pair's Direct thread as <c>POST /threads/direct</c> stores it: owned by the caller, shared with Read to the other party.</summary>
    private void PairThreadAsStored() =>
        _directAccess
            .Setup(d => d.FindOrCreateDirectThreadAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid caller, Guid other, CancellationToken _) =>
            {
                _threadRow = ThreadRow(caller);
                _threadShares = new() { UserShare(other) };
                return DirectThread;
            });

    private EntityCollection SystemUsers(QueryExpression query)
    {
        if (query.Criteria.Conditions.Any(c => c.AttributeName == "sprk_communicationuserid"))
            return new EntityCollection();

        // The enabled / application-user check: both people are enabled and carry no applicationid.
        var ids = query.Criteria.Conditions.Single(c => c.AttributeName == "systemuserid").Values.Cast<Guid>();
        return new EntityCollection(ids.Select(id =>
        {
            var user = new Entity("systemuser", id) { ["isdisabled"] = false };
            if (id == AppUser)
                user["applicationid"] = Guid.NewGuid();
            return user;
        }).ToList());
    }

    /// <summary>The REAL arrived producer; its first act is to re-read the communication, which marks the step. The row has no thread, so it stops there.</summary>
    private CommunicationArrivedProducer ArrivedProducer()
    {
        var reads = new Mock<IGenericEntityService>();
        reads.Setup(r => r.RetrieveAsync("sprk_communication", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string[] _, CancellationToken _) =>
            {
                _events.Add("arrived");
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
            Mock.Of<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(), // never reached: the producer stops at the thread read
            NullLogger<CommunicationArrivedProducer>.Instance);
    }

    /// <summary>The transport double: records the send and its place in the order, and answers a message id and (optionally) a thread id.</summary>
    private sealed class RecordingSender(List<string> events) : ICommunicationChannelSender
    {
        public CommunicationType SupportedType => CommunicationType.Message;

        public int Sends { get; private set; }

        public string? ProviderThreadId { get; set; }

        public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default)
        {
            Sends++;
            events.Add("send");
            return Task.FromResult(new ChannelSendResult
            {
                FromAddress = "8:acs:sender-identity",
                ProviderMessageId = "1790000000000",
                ProviderThreadId = ProviderThreadId,
            });
        }
    }

    /// <summary>
    /// Marks "ownDirect" when the owner step reaches its owner decision. With no Direct team configured the step logs that the message
    /// keeps its owner, and that line is written only by <c>OwnDirectAfterContentAsync</c> (the join's grant logs a different line).
    /// </summary>
    private sealed class EventLog<T>(List<string> events) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception).Contains("keeps its owner: no Direct message owner team is configured"))
                events.Add("ownDirect");
        }
    }
}
