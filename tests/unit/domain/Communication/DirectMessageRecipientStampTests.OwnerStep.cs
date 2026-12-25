using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// field-mapping-server-write-path-r1 task 054 piece 3a, through the real entry points: every join path (the send with no thread
/// id, the respond into a thread) runs the one owner step. A Message filed under no record is owned by the Direct message owner team
/// from its create, whoever it is addressed to, and is refused before anything is sent when that team is not set up or not usable
/// (409) or cannot be read (503). A Message filed under a record and an email never ask for that team.
/// </summary>
public partial class DirectMessageRecipientStampTests
{
    private readonly DirectMessageOwnerStepTests.RecordingLogger _stepLog = new();

    /// <summary>The lookup of the composed owner step; the record ownership resolver answers from the same one.</summary>
    private DirectMessageOwnerTeam? _stepLookup;

    private DirectMessageOwnerStep OwnerStep(DirectMessageOwnerTeam lookup)
    {
        _stepLookup = lookup;
        return new(_directAccess.Object, _entities.Object, lookup, _stepLog, recordShares: _shares.Object);
    }

    /// <summary>The team the owner step moved the message to, through its conditional owner write; <c>null</c> when it did not.</summary>
    private Guid? _messageOwnerTeam;

    // ── The refusal before anything is sent: every Message filed under no record ──────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(DirectMessageOwnerTeam.BusinessUnitNameConfigKey)]
    [InlineData(DirectMessageOwnerTeam.OwnerTeamNameConfigKey)]
    public async Task OneToOneSend_WithOnlyOneDirectSettingSet_Is409_AndSendsNothing(string onlySet)
    {
        var step = OwnerStep(DirectMessageOwnerStepTests.PartiallyConfigured(onlySet));

        var act = () => Service(Join(DirectThread), ownerStep: step).SendAsync(MessageRequest(), Caller(), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refusal.StatusCode.Should().Be(409);
        refusal.Code.Should().Be(DirectMessageOwnerTeamRefusal.PartiallyConfigured);
        refusal.Extensions!["reasonCode"].Should().Be(DirectMessageOwnerTeamRefusal.PartiallyConfigured);
        refusal.Detail.Should().Contain("not sent");
        _sender.Sends.Should().Be(0);
        _created.Should().NotContain(e => e.LogicalName == "sprk_communication");
    }

    [Fact]
    public async Task OneToOneSend_WhenTheDirectTeamCannotBeRead_Is503_AndSendsNothing()
    {
        var world = new DirectMessageOwnerTeamDouble().WithDirectTeam(Guid.NewGuid());
        world.Faults = true;
        var step = OwnerStep(world.Lookup());

        var act = () => Service(Join(DirectThread), ownerStep: step).SendAsync(MessageRequest(), Caller(), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refusal.StatusCode.Should().Be(503);
        refusal.Detail.Should().Contain("Try again");
        _sender.Sends.Should().Be(0);
        _created.Should().NotContain(e => e.LogicalName == "sprk_communication");
    }

    [Fact]
    public async Task OneToOneSend_WithNoDirectSetting_Is409NotSetUp_AndSendsNothing()
    {
        var step = OwnerStep(DirectMessageOwnerTeamDouble.Unconfigured());

        var act = () => Service(Join(DirectThread), ownerStep: step).SendAsync(MessageRequest(), Caller(), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refusal.StatusCode.Should().Be(409);
        refusal.Code.Should().Be(DirectMessageOwnerTeamRefusal.NotConfigured);
        refusal.Extensions!["reasonCode"].Should().Be(DirectMessageOwnerTeamRefusal.NotConfigured);
        refusal.Detail.Should().Contain("not sent");
        _sender.Sends.Should().Be(0);
        _created.Should().NotContain(e => e.LogicalName == "sprk_communication");
    }

    /// <summary>One check for every Message filed under no record, whoever it is addressed to.</summary>
    [Theory]
    [InlineData("someone@contoso.com", "another@contoso.com")]
    [InlineData("Sender@Contoso.com")]
    [InlineData("nobody@external.example")]
    public async Task UnfiledSend_WhoeverItIsAddressedTo_WhenTheDirectTeamIsNotUsable_Is409_AndSendsNothing(params string[] to)
    {
        var step = OwnerStep(DirectMessageOwnerStepTests.PartiallyConfigured(DirectMessageOwnerTeam.BusinessUnitNameConfigKey));

        var act = () => Service(Join(DirectThread), ownerStep: step)
            .SendAsync(MessageRequest() with { To = to }, Caller(), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refusal.StatusCode.Should().Be(409);
        refusal.Code.Should().Be(DirectMessageOwnerTeamRefusal.PartiallyConfigured);
        _sender.Sends.Should().Be(0);
        _created.Should().NotContain(e => e.LogicalName == "sprk_communication");
    }

    // ── The create itself: who owns a Message ───────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("someone@contoso.com")]
    [InlineData("someone@contoso.com", "another@contoso.com")]
    [InlineData("Sender@Contoso.com")]
    [InlineData("nobody@external.example")]
    public async Task UnfiledSend_WhoeverItIsAddressedTo_IsCreatedOwnedByTheDirectTeam(params string[] to)
    {
        var team = Guid.NewGuid();

        await Service(Join(DirectThread), ownerStep: OwnerStep(new DirectMessageOwnerTeamDouble().WithDirectTeam(team).Lookup()))
            .SendAsync(MessageRequest() with { To = to }, Caller(), CancellationToken.None);

        SentMessageCreate().GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", team),
            "the create itself names the owner; no later write is needed");
        _sender.Sends.Should().Be(1);
    }

    [Fact]
    public async Task ReplyWithNoAddressee_IntoAGroupThread_IsCreatedOwnedByTheDirectTeam()
    {
        _threadShares = new() { UserShare(Other, ReadMask), UserShare(Third, ReadMask) };
        var team = Guid.NewGuid();

        await Service(resolver: null, ownerStep: OwnerStep(new DirectMessageOwnerTeamDouble().WithDirectTeam(team).Lookup()))
            .SendAsync(ReplyRequest(), Caller(), CancellationToken.None);

        SentMessageCreate().GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", team));
    }

    /// <summary>The Direct team is asked for only when the Message names no record; a filed one is its record's. (An email keeps
    /// <see cref="UnfiledOwnership.KeepCreator"/>: <c>CommunicationServiceServerSendTests.WithoutTheOptions_TheSendIsUnchanged</c>.)</summary>
    [Theory]
    [InlineData(false, UnfiledOwnership.DirectMessageTeam)]
    [InlineData(true, UnfiledOwnership.KeepCreator)]
    public async Task ASend_AsksForTheDirectTeam_OnlyWhenTheMessageIsFiledUnderNoRecord(bool filed, UnfiledOwnership expected)
    {
        var associations = filed
            ? new[] { new CommunicationAssociation { EntityType = "sprk_matter", EntityId = Guid.NewGuid(), EntityName = "M-1" } }
            : null;

        await Service(Join(DirectThread)).SendAsync(
            MessageRequest() with { Associations = associations }, Caller(), CancellationToken.None);

        var asked = _outboundOwners.Requests.Single();
        asked.WhenUnfiled.Should().Be(expected);
        asked.HasParent.Should().Be(filed);
        SentMessageCreate().GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId);
    }

    /// <summary>A Message filed only under a record that owns nothing (a contact) is filed: it does not become the Direct team's, and
    /// its create names no owner, so it keeps its creator.</summary>
    [Fact]
    public async Task ASendFiledOnlyUnderAContact_KeepsItsCreatorAsOwner()
    {
        await Service(Join(DirectThread), ownerStep: OwnerStep(new DirectMessageOwnerTeamDouble().WithDirectTeam(Guid.NewGuid()).Lookup()))
            .SendAsync(
                MessageRequest() with
                {
                    Associations = new[] { new CommunicationAssociation { EntityType = "contact", EntityId = Guid.NewGuid(), EntityName = "C-1" } },
                },
                Caller(), CancellationToken.None);

        var create = SentMessageCreate();
        create.GetAttributeValue<EntityReference>("sprk_regardingperson").Should().NotBeNull("the premise: it is filed under the contact");
        create.Contains("ownerid").Should().BeFalse();
    }

    // ── The refusal of a reply: the same check, whatever the thread's shape ─────────────────────────────────────────────

    /// <summary>The Console's reply: a Message into a thread, with no addressee (<c>{ communicationType, threadId, body }</c>).</summary>
    private static SendCommunicationRequest ReplyRequest() => MessageRequest() with { ThreadId = DirectThread, To = Array.Empty<string>() };

    [Fact]
    public async Task ReplyIntoAStrictPair_WithNoTo_AndOnlyOneDirectSettingSet_Is409_AndSendsNothing()
    {
        var step = OwnerStep(DirectMessageOwnerStepTests.PartiallyConfigured(DirectMessageOwnerTeam.OwnerTeamNameConfigKey));

        var act = () => Service(resolver: null, ownerStep: step).SendAsync(ReplyRequest(), Caller(), CancellationToken.None);

        var refusal = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        refusal.StatusCode.Should().Be(409);
        refusal.Code.Should().Be(DirectMessageOwnerTeamRefusal.PartiallyConfigured);
        _sender.Sends.Should().Be(0);
        _created.Should().NotContain(e => e.LogicalName == "sprk_communication");
    }

    [Fact]
    public async Task ReplyIntoAStrictPair_WhenTheDirectTeamCannotBeRead_Is503_AndSendsNothing()
    {
        var world = new DirectMessageOwnerTeamDouble().WithDirectTeam(Guid.NewGuid());
        world.Faults = true;

        var act = () => Service(resolver: null, ownerStep: OwnerStep(world.Lookup())).SendAsync(ReplyRequest(), Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(503);
        _sender.Sends.Should().Be(0);
    }

    [Fact]
    public async Task ReplyIntoAGroupThread_WhenTheDirectTeamIsNotUsable_Is409_AndSendsNothing()
    {
        _threadShares = new() { UserShare(Other, ReadMask), UserShare(Third, ReadMask) };
        var step = OwnerStep(DirectMessageOwnerStepTests.PartiallyConfigured(DirectMessageOwnerTeam.OwnerTeamNameConfigKey));

        var act = () => Service(resolver: null, ownerStep: step).SendAsync(
            MessageRequest() with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(409);
        _sender.Sends.Should().Be(0);
    }

    [Fact]
    public async Task ReplyWithNoDirectSetting_IsRefused_AndTheThreadShapeIsNeverRead()
    {
        var sendsAtShareRead = new List<int>();
        _shares
            .Setup(s => s.GetPrincipalAccessOrThrowAsync("sprk_communicationthread", DirectThread, It.IsAny<CancellationToken>()))
            .Callback(() => sendsAtShareRead.Add(_sender.Sends))
            .ReturnsAsync(() => _threadShares.ToList());

        var act = () => Service(resolver: null, ownerStep: OwnerStep(DirectMessageOwnerTeamDouble.Unconfigured()))
            .SendAsync(ReplyRequest(), Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(409);
        _sender.Sends.Should().Be(0);
        sendsAtShareRead.Should().BeEmpty("the check asks about the team only, never the thread");
    }

    // ── Every join path, with a RESOLVED lookup: the message is the Direct team's from its create, never moved ──────────

    [Fact]
    public async Task SendJoin_WithAResolvedLookup_CreatesTheMessageOwnedByTheDirectTeam_AndMovesNothing()
    {
        var team = ArrangeTheOwnerStepWorld();

        await Service(Join(DirectThread), ownerStep: OwnerStep(new DirectMessageOwnerTeamDouble().WithDirectTeam(team).Lookup()))
            .SendAsync(MessageRequest(), Caller(), CancellationToken.None);

        OwningTeamOf(StoredMessage()).Should().Be(team);
        _messageOwnerTeam.Should().BeNull("there is no owner write after the create");
    }

    [Fact]
    public async Task RespondIntoADirectThread_WithAResolvedLookup_CreatesTheMessageOwnedByTheDirectTeam_AndMovesNothing()
    {
        var team = ArrangeTheOwnerStepWorld();

        await Service(resolver: null, ownerStep: OwnerStep(new DirectMessageOwnerTeamDouble().WithDirectTeam(team).Lookup()))
            .SendAsync(ReplyRequest(), Caller(), CancellationToken.None);

        OwningTeamOf(StoredMessage()).Should().Be(team);
        _messageOwnerTeam.Should().BeNull("there is no owner write after the create");
    }

    // ── fm 054 (F1): the participant rows the path itself writes move with the message ───────────────────────────────────

    [Fact]
    public async Task SendJoin_WithAResolvedLookup_TheParticipantRowsTheSendWrites_AreOwnedByTheDirectTeam()
    {
        var team = ArrangeTheOwnerStepWorld();
        ArrangeTheParticipantIndex();

        await Service(Join(DirectThread), ownerStep: OwnerStep(new DirectMessageOwnerTeamDouble().WithDirectTeam(team).Lookup()),
                participantIndexer: ParticipantIndexer())
            .SendAsync(MessageRequest(), Caller(), CancellationToken.None);

        _participantRows.Should().NotBeEmpty("the send writes its participant index");
        _participantRows.Values.Should().OnlyContain(r => OwningTeamOf(r) == team,
            "a participant row its creating identity still owns follows the message's owner");
    }

    [Fact]
    public async Task SendJoin_GrantsAtTheJoin_AndGrantsAgainAfterTheParticipantIndexAndItsRowsMove()
    {
        var team = ArrangeTheOwnerStepWorld();
        ArrangeTheParticipantIndex();
        _directAccess
            .Setup(a => a.GrantMessageAccessAsync(MessageId, It.IsAny<ThreadAssignment>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, ThreadAssignment, CancellationToken>((_, assignment, _) =>
            {
                _sequence.Add("grant");
                assignment.JoinReaders?.Decide(_joinReaders);
            })
            .Returns(Task.CompletedTask);

        await Service(Join(DirectThread), ownerStep: OwnerStep(new DirectMessageOwnerTeamDouble().WithDirectTeam(team).Lookup()),
                participantIndexer: ParticipantIndexer())
            .SendAsync(MessageRequest(), Caller(), CancellationToken.None);

        _sequence.First().Should().Be("grant", "the first grant runs at the join");
        var lastIndex = _sequence.LastIndexOf("index");
        var rowMove = _sequence.LastIndexOf("row-owner");
        lastIndex.Should().BeGreaterThan(0);
        rowMove.Should().BeGreaterThan(lastIndex, "the participant rows move once they exist");
        _sequence.Should().NotContain("owner", "the message has its owner from its create");
        _sequence.LastIndexOf("grant").Should().BeGreaterThan(rowMove, "the second grant follows the move and covers the participant rows");
    }

    /// <summary>The participant rows the run created, by id, as stored (their owner follows every owner write that landed).</summary>
    private readonly Dictionary<Guid, Entity> _participantRows = new();

    /// <summary>The order of the grants, the participant-row creates and the message's owner write.</summary>
    private readonly List<string> _sequence = new();

    private static Guid? OwningTeamOf(Entity row) => row.GetAttributeValue<EntityReference>("owningteam")?.Id;

    /// <summary>
    /// The participant index as stored: each row the indexer creates gets its own id and is owned by its creator (the application
    /// user) until an owner write moves it; reads by the message lookup or by id answer the stored rows; an owner write conditional
    /// on the stored version lands.
    /// </summary>
    private void ArrangeTheParticipantIndex()
    {
        _entities
            .Setup(e => e.CreateAsync(It.Is<Entity>(x => x.LogicalName == "sprk_communicationparticipant"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity entity, CancellationToken _) =>
            {
                var id = Guid.NewGuid();
                var stored = new Entity("sprk_communicationparticipant", id) { ["sprk_communicationparticipantid"] = id };
                foreach (var attribute in entity.Attributes)
                    stored[attribute.Key] = attribute.Value;
                if (!stored.Contains("ownerid"))
                    stored["ownerid"] = new EntityReference("systemuser", AppUser);
                stored["versionnumber"] = 1L;
                _participantRows[id] = stored;
                _sequence.Add("index");
                return id;
            });
        _entities
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationparticipant"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                var condition = q.Criteria.Conditions.Single();
                var value = (Guid)condition.Values.Single();
                return new EntityCollection(_participantRows.Values
                    .Where(r => condition.AttributeName == "sprk_communicationparticipantid"
                        ? r.Id == value
                        : r.GetAttributeValue<EntityReference>(condition.AttributeName)?.Id == value)
                    .ToList());
            });
        _entities
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                "sprk_communicationparticipant", It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                var row = _participantRows[id];
                version.Should().Be("1");
                row["ownerid"] = fields["ownerid"];
                row["owningteam"] = fields["ownerid"];
                _sequence.Add("row-owner");
                return Task.CompletedTask;
            });
        _entities
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                "sprk_communication", MessageId, "5", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, string, Dictionary<string, object>, CancellationToken>((_, _, _, fields, _) =>
            {
                _messageOwnerTeam = fields["ownerid"] is EntityReference { LogicalName: "team" } owner ? owner.Id : null;
                _sequence.Add("owner");
            })
            .Returns(Task.CompletedTask);
    }

    /// <summary>
    /// The real participant indexer. Its owner question for an unfiled message that its creator owns answers "keep the creator",
    /// as the record ownership resolver does (task 146 E1).
    /// </summary>
    private CommunicationParticipantIndexer ParticipantIndexer() => new(
        Mock.Of<Spaarke.Dataverse.ICommunicationDataverseService>(),
        _entities.Object,
        new RecordOwnershipResolverDouble
        {
            AnswerFor = context => context.KeepCreatorUnlessTargetIsTeamOwned
                ? Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Unchanged("an unfiled message's content keeps its creator")
                : null,
        },
        Microsoft.Extensions.Logging.Abstractions.NullLogger<CommunicationParticipantIndexer>.Instance);

    /// <summary>
    /// The rows the owner step reads, as stored: the message is its create plus every filing update that landed (so its pair is
    /// the one the join stamped), owned as its create says, or by the application user until an owner write moves it; the thread is
    /// the stored thread. Returns the Direct team's id.
    /// </summary>
    private Guid ArrangeTheOwnerStepWorld()
    {
        var team = Guid.NewGuid();
        _entities
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communication" && ById(q)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(new List<Entity> { StoredMessage() }));
        _entities
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationthread" && ById(q)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(new List<Entity> { _threadRow }));
        _entities
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                "sprk_communication", MessageId, "5", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, string, Dictionary<string, object>, CancellationToken>((_, _, _, fields, _) =>
                _messageOwnerTeam = fields["ownerid"] is EntityReference { LogicalName: "team" } owner ? owner.Id : null)
            .Returns(Task.CompletedTask);
        return team;
    }

    /// <summary>A read of one row by its id (the owner step's reads), not a search by another column.</summary>
    private static bool ById(QueryExpression query) =>
        query.Criteria.Conditions.Count == 1 && query.Criteria.Conditions[0].AttributeName == query.EntityName + "id";

    private Entity StoredMessage()
    {
        var row = new Entity("sprk_communication", MessageId)
        {
            ["ownerid"] = new EntityReference("systemuser", AppUser),
            ["createdby"] = new EntityReference("systemuser", AppUser),
        };
        foreach (var attribute in _created.Single(e => e.LogicalName == "sprk_communication").Attributes)
            row[attribute.Key] = attribute.Value;
        if (row["ownerid"] is EntityReference { LogicalName: "team" } createdFor)
            row["owningteam"] = createdFor;
        foreach (var update in _messageUpdates)
        {
            foreach (var (column, value) in update)
                row[column] = value;
        }

        row["versionnumber"] = 5L;
        if (_messageOwnerTeam is { } team)
        {
            row["ownerid"] = new EntityReference("team", team);
            row["owningteam"] = new EntityReference("team", team);
        }

        return row;
    }

    // ── Every join path runs the owner step ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SendJoin_RunsTheOwnerStep()
    {
        await Service(Join(DirectThread), ownerStep: ComposedOwnerStep())
            .SendAsync(MessageRequest(), Caller(), CancellationToken.None);

        StepRanFor(DirectThread);
    }

    [Fact]
    public async Task RespondIntoADirectThread_RunsTheOwnerStep()
    {
        await Service(resolver: null, ownerStep: ComposedOwnerStep())
            .SendAsync(MessageRequest() with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        StepRanFor(DirectThread);
    }

    /// <summary>The step's Debug "grant attempted" entry names the join's audience and thread.</summary>
    private void StepRanFor(Guid threadId)
    {
        _stepLog.Entries.Should().Contain(e => e.Message.Contains("DirectParticipants") && e.Message.Contains(threadId.ToString()),
            "the join's grant goes through the owner step");
        _directAccess.Verify(a => a.GrantMessageAccessAsync(MessageId, It.Is<ThreadAssignment>(x => x.ThreadId == threadId),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }
}
