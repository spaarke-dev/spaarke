using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.AccessControl.IdentityBinding;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Seam.Communication;

/// <summary>
/// #4644 (owner, 2026-12-25): a Message notifies everyone who has written in its conversation or been addressed in it, except its
/// sender, when they can read the conversation and the message. The real producer, fan-out, access filter and outbox run; Dataverse,
/// the user-by-email read, SignalR and the recipient access check are doubled at their boundary.
/// </summary>
public sealed class ConversationReplyRecipientsTests
{
    private const int TypeEmail = 100000000;
    private const int TypeMessage = 100000004;
    private const int PrivacyOpen = 100000000;
    private const int PrivacyPrivate = 100000001;

    private readonly Guid _messageId = Guid.NewGuid();
    private readonly Guid _threadId = Guid.NewGuid();
    private readonly Guid _sender = Guid.NewGuid();
    private readonly InMemoryContactIdentityStore _users = new();
    private readonly List<DataverseEntity> _onMessage = new();
    private readonly List<DataverseEntity> _inConversation = new();
    private readonly List<QueryExpression> _conversationReads = new();
    private readonly List<(Guid Recipient, string? Table, Guid RecordId)> _accessChecks = new();
    private readonly HashSet<Guid> _external = new();
    private readonly HashSet<Guid> _cannotReadMessage = new();
    private readonly HashSet<Guid> _cannotReadThread = new();
    private readonly List<Guid> _notified = new();
    private readonly List<Guid> _pinged = new();
    private readonly List<Guid> _wroteWithoutRow = new();
    private readonly List<QueryExpression> _writerReads = new();
    private readonly HashSet<Guid> _disabled = new();
    private EntityReference? _sentBy;
    private bool _disabledReadFails;
    private bool _conversationReadFails;
    private bool _writerReadFails;
    private bool _internalOnly;

    public ConversationReplyRecipientsTests()
    {
        _sentBy = new EntityReference("systemuser", _sender);
        // A reply names no addressee: its own rows hold only its sender, who is in the conversation too.
        _onMessage.Add(Writer(_sender));
        _inConversation.Add(Writer(_sender));
    }

    [Fact]
    public async Task AReply_NotifiesEveryoneWhoWroteOrWasAddressed_ExceptItsSender()
    {
        var writer = Guid.NewGuid();
        _inConversation.Add(Writer(writer));
        var bareAddress = User("bare@firm.test");
        _inConversation.Add(Addressee("Bare@Firm.test")); // no contact has this address: an unresolved row
        var alsoAContact = User("contact@firm.test");
        _inConversation.Add(Addressee("contact@firm.test", Guid.NewGuid()));

        await EmitAsync();

        _notified.Should().BeEquivalentTo(new[] { writer, bareAddress, alsoAContact });
        _pinged.Should().BeEquivalentTo(_notified);
    }

    [Fact]
    public async Task SomeoneWhoWroteWithoutAParticipantRow_IsNotified()
    {
        var poster = Guid.NewGuid();
        _wroteWithoutRow.AddRange(new[] { poster, _sender });

        await EmitAsync();

        _notified.Should().Equal(poster);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhenOneConversationReadFails_ThePeopleFromTheOther_AreStillNotified(bool writersFail)
    {
        var poster = Guid.NewGuid();
        var writer = Guid.NewGuid();
        _wroteWithoutRow.Add(poster);
        _inConversation.Add(Writer(writer));
        _writerReadFails = writersFail;
        _conversationReadFails = !writersFail;

        await EmitAsync();

        _notified.Should().Equal(writersFail ? writer : poster);
    }

    [Fact]
    public async Task AnAuthorWhoIsNotAUser_IsNotNotifiedOfTheirOwnPost_ButTheOthersAre()
    {
        _sentBy = null;
        User("author@firm.test");
        var colleague = User("colleague@firm.test");
        _inConversation.AddRange(new[] { Addressee("Author@Firm.test"), Addressee("colleague@firm.test") });

        await EmitAsync(from: "author@firm.test");

        _notified.Should().BeEquivalentTo(new[] { _sender, colleague }, "only the author of this post is left out");
    }

    [Fact]
    public async Task InAVeryLongConversation_TheMessagesOwnAddressees_AreLookedUpFirst()
    {
        var addressee = User("to@firm.test");
        _onMessage.Add(Addressee("to@firm.test"));
        var beyondTheLimit = User("late@firm.test");
        _inConversation.AddRange(Enumerable.Range(0, CommunicationFanOutTargetingService.MaxAddressLookups)
            .Select(i => Addressee($"p{i}@elsewhere.test")));
        _inConversation.Add(Addressee("late@firm.test"));

        await EmitAsync();

        _notified.Should().Contain(addressee).And.NotContain(beyondTheLimit);
    }

    [Fact]
    public async Task TheSender_IsNotNotified_WhenAnEarlierMessageWasAddressedToThem()
    {
        _users.AddSystemUser(_sender, Guid.NewGuid(), "sender@firm.test");
        _inConversation.Add(Addressee("sender@firm.test"));

        await EmitAsync();

        _notified.Should().BeEmpty();
    }

    [Fact]
    public async Task SomeoneAddressedOnTheMessageItself_IsNotified_EvenWhenTheConversationCannotBeRead()
    {
        var addressee = User("to@firm.test");
        _onMessage.Add(Addressee("to@firm.test"));
        _inConversation.Add(Writer(Guid.NewGuid()));
        _conversationReadFails = true;

        await EmitAsync();

        _notified.Should().Equal(addressee);
    }

    [Fact]
    public async Task SomeoneInTheConversationWhoCannotReadTheMessage_IsNotNotified()
    {
        var reader = Guid.NewGuid();
        var notOnTheMessage = Guid.NewGuid();
        var notInTheThread = Guid.NewGuid();
        _inConversation.AddRange(new[] { Writer(reader), Writer(notOnTheMessage), Writer(notInTheThread) });
        _cannotReadMessage.Add(notOnTheMessage);
        _cannotReadThread.Add(notInTheThread);

        await EmitAsync();

        _notified.Should().Equal(reader);
        _pinged.Should().Equal(reader);
        _accessChecks.Should().Contain((reader, "sprk_communicationthread", _threadId));
        _accessChecks.Should().Contain((reader, "sprk_communication", _messageId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnExternalUserInTheConversation_IsNotNotified(bool internalOnly)
    {
        _internalOnly = internalOnly;
        var colleague = Guid.NewGuid();
        var external = User("outside@partner.test");
        _external.Add(external);
        _inConversation.AddRange(new[] { Writer(colleague), Addressee("outside@partner.test") });

        await EmitAsync();

        _notified.Should().Equal(colleague);
    }

    [Fact]
    public async Task AnAddressWithNoUser_TwoUsers_OrADisabledUser_NotifiesNobody()
    {
        User("shared@firm.test");
        User("shared@firm.test");
        User("left@firm.test", disabled: true);
        var colleague = Guid.NewGuid();
        _inConversation.AddRange(new[]
        {
            Addressee("nobody@elsewhere.test"), Addressee("shared@firm.test"), Addressee("left@firm.test"),
            Addressee("not-an-email"), Writer(colleague),
        });

        await EmitAsync();

        _notified.Should().Equal(colleague);
    }

    /// <summary>#4678: whichever read named them, and without a check of what they can read.</summary>
    [Fact]
    public async Task AWriterWhoIsDisabledNow_IsNeitherCheckedNorNotified()
    {
        var left = Guid.NewGuid();
        var leftWithoutRow = Guid.NewGuid();
        var colleague = Guid.NewGuid();
        _disabled.UnionWith(new[] { left, leftWithoutRow });
        _inConversation.AddRange(new[] { Writer(left), Writer(colleague) });
        _wroteWithoutRow.AddRange(new[] { left, leftWithoutRow });

        await EmitAsync();

        _notified.Should().Equal(colleague);
        _accessChecks.Select(c => c.Recipient).Distinct().Should().Equal(colleague);
    }

    [Fact]
    public async Task WhenItCannotBeReadWhoIsDisabled_TheWriters_AreStillNotified()
    {
        var writer = Guid.NewGuid();
        _inConversation.Add(Writer(writer));
        _disabledReadFails = true;

        await EmitAsync();

        _notified.Should().Equal(writer);
    }

    [Fact]
    public async Task WhenAddressesCannotBeLookedUp_ThoseWhoWrote_AreStillNotified()
    {
        _users.FailLicensedUserLookup = true;
        var writer = Guid.NewGuid();
        _inConversation.AddRange(new[] { Writer(writer), Addressee("to@firm.test") });

        await EmitAsync();

        _notified.Should().Equal(writer);
    }

    [Fact]
    public async Task APrivateConversation_NotifiesNobody()
    {
        _inConversation.Add(Writer(Guid.NewGuid()));

        await EmitAsync(privacy: PrivacyPrivate);

        _notified.Should().BeEmpty();
        _pinged.Should().BeEmpty();
    }

    [Fact]
    public async Task AnEmail_StillNotifiesOnlyThePeopleOnIt_AndDoesNotReadTheConversation()
    {
        _inConversation.Add(Writer(Guid.NewGuid()));

        await EmitAsync(type: TypeEmail);

        _notified.Should().Equal(_sender);
        _conversationReads.Should().BeEmpty();
        _writerReads.Should().BeEmpty();
        _accessChecks.Should().OnlyContain(c => c.Table == "sprk_communicationthread");
    }

    [Fact]
    public async Task TheConversationIsReadFromItsOwnActiveMessagesOnly()
    {
        await EmitAsync();

        var query = _conversationReads.Should().ContainSingle().Which;
        query.Distinct.Should().BeTrue();
        query.TopCount.Should().Be(CommunicationFanOutTargetingService.MaxConversationParticipants);
        var writers = _writerReads.Should().ContainSingle().Which;
        writers.Distinct.Should().BeTrue();
        writers.TopCount.Should().Be(CommunicationFanOutTargetingService.MaxConversationParticipants);
        writers.Criteria.Conditions.Should().HaveCount(3);
        writers.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_communicationthread" && c.Values.Contains(_threadId));
        writers.Criteria.Conditions.Should().Contain(c => c.AttributeName == "statecode" && c.Values.Contains(0));
        writers.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_sentby" && c.Operator == ConditionOperator.NotNull);
        var link = query.LinkEntities.Should().ContainSingle().Which;
        link.LinkToEntityName.Should().Be("sprk_communication");
        link.LinkFromAttributeName.Should().Be("sprk_communication");
        link.LinkToAttributeName.Should().Be("sprk_communicationid");
        link.JoinOperator.Should().Be(JoinOperator.Inner);
        link.LinkCriteria.Conditions.Should().HaveCount(2);
        link.LinkCriteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_communicationthread" && c.Values.Contains(_threadId));
        link.LinkCriteria.Conditions.Should().Contain(c => c.AttributeName == "statecode" && c.Values.Contains(0));
    }

    private Guid User(string email, bool disabled = false)
    {
        var id = Guid.NewGuid();
        _users.AddSystemUser(id, Guid.NewGuid(), email, disabled: disabled);
        return id;
    }

    private static DataverseEntity Writer(Guid user) => new("sprk_communicationparticipant")
    {
        ["sprk_isresolved"] = true,
        ["sprk_systemuser"] = new EntityReference("systemuser", user),
        ["sprk_addresstext"] = $"{user:N}@writers.test",
    };

    private static DataverseEntity Addressee(string address, Guid? contact = null)
    {
        var row = new DataverseEntity("sprk_communicationparticipant")
        {
            ["sprk_isresolved"] = contact is not null,
            ["sprk_addresstext"] = address,
        };
        if (contact is { } id)
            row["sprk_contact"] = new EntityReference("contact", id);
        return row;
    }

    /// <summary>Like Dataverse, returns only the columns that were asked for.</summary>
    private static DataverseEntity Project(DataverseEntity stored, IEnumerable<string> columns)
    {
        var row = new DataverseEntity(stored.LogicalName, stored.Id);
        foreach (var column in columns.Where(stored.Contains))
            row[column] = stored[column];
        return row;
    }

    private static EntityCollection Rows(QueryExpression query, IEnumerable<DataverseEntity> stored) =>
        new(stored.Select(r => Project(r, query.ColumnSet.Columns)).ToList());

    private async Task EmitAsync(int type = TypeMessage, int privacy = PrivacyOpen, string? from = null)
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveAsync("sprk_communication", _messageId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid _, string[] columns, CancellationToken _) =>
            {
                var stored = new DataverseEntity("sprk_communication", _messageId)
                {
                    ["sprk_communicationthread"] = new EntityReference("sprk_communicationthread", _threadId),
                    ["sprk_communicationtype"] = new OptionSetValue(type),
                    ["sprk_direction"] = new OptionSetValue(100000001),
                    ["sprk_isinternalonly"] = _internalOnly,
                    ["sprk_sentby"] = _sentBy,
                    ["sprk_from"] = from,
                    ["createdon"] = DateTime.UtcNow,
                };
                return Project(stored, columns);
            });
        entities.Setup(e => e.RetrieveAsync("sprk_communicationthread", _threadId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_communicationthread", _threadId) { ["sprk_privacystate"] = new OptionSetValue(privacy) });
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                if (query.EntityName == "systemuser")
                {
                    if (_disabledReadFails)
                        throw new InvalidOperationException("transient Dataverse fault");
                    query.Criteria.Conditions.Should().Contain(c =>
                        c.AttributeName == "isdisabled" && c.Operator == ConditionOperator.Equal && c.Values.Contains(true));
                    var asked = query.Criteria.Conditions.Single(c => c.AttributeName == "systemuserid" && c.Operator == ConditionOperator.In);
                    return new EntityCollection(
                        asked.Values.Cast<Guid>().Where(_disabled.Contains).Select(id => new DataverseEntity("systemuser", id)).ToList());
                }

                if (query.EntityName == "sprk_communication")
                {
                    _writerReads.Add(query);
                    if (_writerReadFails)
                        throw new InvalidOperationException("transient Dataverse fault");
                    return Rows(query, _wroteWithoutRow.Select(id => new DataverseEntity("sprk_communication")
                    {
                        ["sprk_sentby"] = new EntityReference("systemuser", id),
                    }));
                }

                query.EntityName.Should().Be("sprk_communicationparticipant");
                if (query.LinkEntities.Count == 0)
                {
                    query.Criteria.Conditions.Should().ContainSingle(c => c.AttributeName == "sprk_communication" && c.Values.Contains(_messageId));
                    return Rows(query, _onMessage);
                }

                _conversationReads.Add(query);
                if (_conversationReadFails)
                    throw new InvalidOperationException("transient Dataverse fault");
                return Rows(query, _inConversation);
            });
        entities.Setup(e => e.CreateAsync(It.Is<DataverseEntity>(x => x.LogicalName == "sprk_notificationoutbox"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid);

        var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        identities.Setup(r => r.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => _external.Contains(id));

        var access = NotificationRecipientAccessDoubles.Answering(NotificationRecipientDecision.Allowed);
        access.Setup(a => a.CheckAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid recipient, string? table, Guid recordId, CancellationToken _) =>
            {
                _accessChecks.Add((recipient, table, recordId));
                var refused = table == "sprk_communication" ? _cannotReadMessage : _cannotReadThread;
                return refused.Contains(recipient) ? NotificationRecipientDecision.Refused : NotificationRecipientDecision.Allowed;
            });

        var seam = new Mock<IActionSeam>();
        seam.Setup(s => s.CreateNotificationAsync(It.IsAny<CreateNotificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CreateNotificationRequest, CancellationToken>((request, _) => _notified.Add(request.RecipientId!.Value))
            .ReturnsAsync(new CreateNotificationResult(true, Guid.NewGuid(), false, null));

        var fanOut = new CommunicationFanOutTargetingService(
            entities.Object, new CommunicationAccessFilter(NullLogger<CommunicationAccessFilter>.Instance),
            new DenyAllThreadPrivateGrantProvider(), identities.Object, _users, NullLogger<CommunicationFanOutTargetingService>.Instance);
        var producer = new CommunicationArrivedProducer(
            entities.Object, fanOut, new OutboxService(entities.Object, NullLogger<OutboxService>.Instance), new RecordingDelivery(_pinged),
            seam.Object, NotificationRecipientAccessDoubles.ScopeFactoryWith(access.Object), NullLogger<CommunicationArrivedProducer>.Instance);

        await producer.EmitCommunicationArrivedAsync(_messageId);
    }

    private sealed class RecordingDelivery(List<Guid> pinged)
        : SignalRDeliveryService((ISystemUserIdentityResolver?)null, NullLogger<SignalRDeliveryService>.Instance)
    {
        public override Task PingUserAsync(Guid outboxRowId, Guid recipientSystemUserId, NotificationKind kind, CancellationToken ct = default)
        {
            pinged.Add(recipientSystemUserId);
            return Task.CompletedTask;
        }
    }
}
