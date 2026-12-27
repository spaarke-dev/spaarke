using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// field-mapping-server-write-path-r1 task 054 piece 3a: the one step after a message joins a thread
/// (<see cref="DirectMessageOwnerStep"/>). It grants the message first, then assigns a Direct message filed under nothing, and its
/// content rows, to the configured Direct message owner team. A lookup that is not configured writes nothing and refuses nothing;
/// any other unresolved answer keeps today's owner with an Error. No owner is rolled back. A Message the Direct team owns from its
/// create is not moved, but its content rows are. It is also the pre-send check of a Message filed under no record, and the move of
/// one the share job finds still owned by an application user.
/// </summary>
/// <remarks>The lookup is the real <see cref="DirectMessageOwnerTeam"/> over <see cref="DirectMessageOwnerTeamDouble"/>; Dataverse is
/// an in-memory row store behind <see cref="IGenericEntityService"/>.</remarks>
public partial class DirectMessageOwnerStepTests
{
    private static readonly Guid MessageId = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000001");
    private static readonly Guid ThreadId = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000002");
    private static readonly Guid Sender = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000003");
    private static readonly Guid Recipient = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000004");
    private static readonly Guid AppUser = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000005");
    private static readonly Guid DirectTeam = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000006");
    private static readonly Guid OtherTeam = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000007");
    private static readonly Guid Attachment = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000011");
    private static readonly Guid Participant = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000012");
    private static readonly Guid ReviewLog = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000013");
    private static readonly Guid OwnDocument = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000014");
    private static readonly Guid FiledDocument = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000015");
    private static readonly Guid MessageAttachmentDocument = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000031");
    private static readonly Guid SecondMessageAttachmentDocument = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000032");
    private static readonly Guid CreatorTeam = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000033");

    private readonly Mock<IGenericEntityService> _dataverse = new();
    private readonly Mock<IDirectThreadAccessService> _access = new();
    private readonly RecordingLogger _log = new();
    private readonly Dictionary<(string Table, Guid Id), Entity> _rows = new();
    private readonly List<string> _calls = new();
    private readonly HashSet<Guid> _refusedWrites = new();
    private readonly HashSet<Guid> _changedRows = new();
    private readonly List<Guid> _secureUnits = new() { SecureUnit };

    public DirectMessageOwnerStepTests()
    {
        Store(DirectMessage());
        Store(Thread());
        // Rows that exist before the join (an attachment and its document uploaded with the message). The participant index and
        // the review logs are written by the path after the join: WriteContentAfterJoin.
        Store(Content("sprk_communicationattachment", Attachment, "sprk_communication", Owner(AppUser)));
        Store(Content("sprk_document", OwnDocument, "sprk_relatedcommunication", Owner(AppUser)));
        // A document related to the message but owned by another team (it is filed elsewhere): it is not the message's to move.
        Store(Content("sprk_document", FiledDocument, "sprk_relatedcommunication", new EntityReference("team", OtherTeam)));

        _dataverse
            .Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => Query(q));
        _dataverse
            .Setup(d => d.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
                Write(table, id, version, fields));
        _access
            .Setup(a => a.GrantMessageAccessAsync(It.IsAny<Guid>(), It.IsAny<ThreadAssignment>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, ThreadAssignment, CancellationToken>((_, assignment, _) =>
            {
                _calls.Add("grant " + assignment.Audience);
                _grants.Add(assignment);
            })
            .Returns(Task.CompletedTask);
    }

    /// <summary>The assignment each grant was called with, in order.</summary>
    private readonly List<ThreadAssignment> _grants = new();

    [Fact]
    public async Task TheJoinsGrant_AndTheGrantsAfterTheContent_CarryOneReaderSet()
    {
        var step = Step(Resolved());

        var join = await step.GrantAtJoinAsync(MessageId, Direct(), CancellationToken.None);
        WriteContentAfterJoin();
        await step.OwnDirectAfterContentAsync(join!, CancellationToken.None);

        _grants.Should().HaveCountGreaterThan(1);
        _grants[0].JoinReaders.Should().NotBeNull();
        _grants.Should().OnlyContain(g => ReferenceEquals(g.JoinReaders, _grants[0].JoinReaders));
        Direct().JoinReaders.Should().BeNull("only a join decides readers");
    }

    // ── Resolved: the message and its content rows go to the Direct team, after the grant ────────────────────────────────────

    [Fact]
    public async Task Resolved_GrantsFirst_ThenAssignsTheMessageToTheDirectTeam_ThenGrantsAgain()
    {
        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().Be(DirectTeam);
        _calls.First().Should().Be("grant DirectParticipants", "the message is granted while it is still owned by its creator");
        _calls.IndexOf("owner sprk_communication " + MessageId).Should().BeGreaterThan(0);
        _calls.Last().Should().Be("grant DirectParticipants", "the grant after the move takes the Direct-team branch");
        _log.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task Resolved_ContentRowsOwnedLikeTheMessage_FollowIt_AndARowOwnedElsewhereStays()
    {
        var step = Step(Resolved());
        var join = await step.GrantAtJoinAsync(MessageId, Direct(), CancellationToken.None);
        WriteContentAfterJoin();
        await step.OwnDirectAfterContentAsync(join!, CancellationToken.None);

        OwningTeam("sprk_communicationattachment", Attachment).Should().Be(DirectTeam, "a row that existed before the join moves too");
        OwningTeam("sprk_communicationparticipant", Participant).Should().Be(DirectTeam);
        OwningTeam("sprk_emailreviewlog", ReviewLog).Should().Be(DirectTeam);
        OwningTeam("sprk_document", OwnDocument).Should().Be(DirectTeam);
        OwningTeam("sprk_document", FiledDocument).Should().Be(OtherTeam);
        _calls.Should().NotContain(c => c.Contains(FiledDocument.ToString()));
    }

    [Fact]
    public async Task GrantAtJoin_GrantsOnly_AndTheOwnerPartRunsOnlyWhenCalled()
    {
        var step = Step(Resolved());

        var join = await step.GrantAtJoinAsync(MessageId, Direct(), CancellationToken.None);

        join.Should().NotBeNull();
        join!.CommunicationId.Should().Be(MessageId);
        _calls.Should().Equal("grant DirectParticipants");
        OwningTeam("sprk_communication", MessageId).Should().BeNull("the owner part waits for the path's content rows");

        await step.OwnDirectAfterContentAsync(join, CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().Be(DirectTeam);
        _calls.Last().Should().Be("grant DirectParticipants");
    }

    [Fact]
    public async Task GrantAtJoin_AnAnchoredJoin_HasNoOwnerPart()
    {
        var join = await Step(Resolved()).GrantAtJoinAsync(
            MessageId, new ThreadAssignment(ThreadId, ThreadGrantAudience.AnchorRecordMembers), CancellationToken.None);

        join.Should().BeNull();
        _calls.Should().Equal("grant AnchorRecordMembers");
    }

    [Fact]
    public async Task Resolved_AContentRowRefused_StaysWithAnError_TheOthersAndTheMessageStillMove()
    {
        _refusedWrites.Add(Participant);

        var step = Step(Resolved());
        var join = await step.GrantAtJoinAsync(MessageId, Direct(), CancellationToken.None);
        WriteContentAfterJoin();
        await step.OwnDirectAfterContentAsync(join!, CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().Be(DirectTeam, "an owner already set is never rolled back");
        OwningTeam("sprk_communicationparticipant", Participant).Should().BeNull();
        OwningTeam("sprk_communicationattachment", Attachment).Should().Be(DirectTeam);
        _log.Errors.Should().ContainSingle(e => e.Event.Id == 5416);
    }

    [Fact]
    public async Task Resolved_TheMessageChangedSinceItWasRead_KeepsItsOwner_WithAnError_AndMovesNoContentRow()
    {
        _changedRows.Add(MessageId);

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
        OwningTeam("sprk_communicationattachment", Attachment).Should().BeNull();
        _log.Errors.Should().ContainSingle(e => e.Event.Id == 5415);
        _calls.Count(c => c.StartsWith("grant", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public async Task Resolved_TheOwnerWriteIsATypedTeamReference_ConditionalOnTheVersionRead()
    {
        Dictionary<string, object>? written = null;
        string? version = null;
        _dataverse
            .Setup(d => d.UpdateIfRowVersionMatchesAsync("sprk_communication", MessageId, It.IsAny<string>(),
                It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, string, Dictionary<string, object>, CancellationToken>((_, _, v, f, _) => (version, written) = (v, f))
            .Returns((string table, Guid id, string v, Dictionary<string, object> fields, CancellationToken _) => Write(table, id, v, fields));

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        written.Should().ContainSingle().Which.Key.Should().Be("ownerid");
        written!["ownerid"].Should().BeEquivalentTo(new EntityReference("team", DirectTeam));
        version.Should().Be("101");
    }

    // ── The configuration states ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NotConfigured_GrantsOnly_ReadsNoMessage_WritesNothing_AndLogsNoError()
    {
        await Step(DirectMessageOwnerTeamDouble.Unconfigured()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        _calls.Should().Equal("grant DirectParticipants");
        _dataverse.Verify(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Never);
        _log.Errors.Should().BeEmpty();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Debug);
    }

    [Fact]
    public async Task NotConfigured_LogsNothingAboveDebug()
    {
        await Step(DirectMessageOwnerTeamDouble.Unconfigured()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        _log.Entries.Should().NotBeEmpty();
        _log.Entries.Should().OnlyContain(e => e.Level <= LogLevel.Debug, "the Direct owner rule is off while both settings are unset");
    }

    [Theory]
    [InlineData(DirectMessageOwnerTeam.BusinessUnitNameConfigKey, DirectMessageOwnerTeam.OwnerTeamNameConfigKey)]
    [InlineData(DirectMessageOwnerTeam.OwnerTeamNameConfigKey, DirectMessageOwnerTeam.BusinessUnitNameConfigKey)]
    public async Task OnlyOneSettingSet_KeepsTodaysOwner_WithAnErrorNamingTheMissingSetting(string onlySet, string missing)
    {
        await Step(PartiallyConfigured(onlySet)).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
        Owner("sprk_communication", MessageId).Should().Be(AppUser);
        _calls.Should().Equal("grant DirectParticipants");
        var error = _log.Errors.Should().ContainSingle().Subject;
        error.Event.Id.Should().Be(5414);
        error.Message.Should().Contain(DirectMessageOwnerTeamRefusal.PartiallyConfigured).And.Contain(missing);
    }

    [Fact]
    public async Task ConfiguredButRefused_KeepsTodaysOwner_WithAnError_AndNoDefaultTeam()
    {
        var lookup = new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectTeam).WithUserInDirectUnit(Sender).Lookup();

        await Step(lookup).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
        _dataverse.Verify(d => d.UpdateIfRowVersionMatchesAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(),
            It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
        _log.Errors.Should().ContainSingle(e => e.Event.Id == 5414 && e.Message.Contains(DirectMessageOwnerTeamRefusal.BusinessUnitHasUsers));
    }

    [Fact]
    public async Task LookupFaults_KeepsTodaysOwner_WithAnError()
    {
        var world = new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectTeam);
        world.Faults = true;

        await Step(world.Lookup()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
        _log.Errors.Should().ContainSingle(e => e.Event.Id == 5414);
    }

    // ── The pair rule ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task EmptyRecipient_KeepsTodaysOwner_AndWritesNothing()
    {
        Store(DirectMessage(recipient: Guid.Empty));

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
        _calls.Should().Equal("grant DirectParticipants");
        _log.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task SenderAndRecipientTheSameUser_KeepsTodaysOwner()
    {
        Store(DirectMessage(recipient: Sender));

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
    }

    // ── Must not fire (AC3) ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RecordFiledMessage_InADirectTypeThread_KeepsTodaysOwner()
    {
        var row = DirectMessage();
        row["sprk_regardingmatter"] = new EntityReference("sprk_matter", Guid.NewGuid());
        Store(row);

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
        _log.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task APrivateMessage_CarryingOnlyAContextReference_HasNoOwnershipParent_AndMovesToTheDirectTeam()
    {
        // fm task 056: the context reference cites a record; it never files the message under it.
        var row = DirectMessage();
        row[PrivateContextColumns.Matter] = new EntityReference("sprk_matter", Guid.NewGuid());
        Store(row);

        Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ParentsOf(row).Should().BeEmpty();
        DirectMessageOwnerStep.WhyFiledUnderARecord(row).Should().BeNull();

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().Be(DirectTeam);
        _log.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task AnchoredJoin_GrantsOnly_AndNeverAsksTheLookup()
    {
        // A Direct-typed thread filed to a (secure) record joins as Anchored.
        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, new ThreadAssignment(ThreadId, ThreadGrantAudience.AnchorRecordMembers),
            CancellationToken.None);

        _calls.Should().Equal("grant AnchorRecordMembers");
        _dataverse.Verify(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReplyIntoThePerUserMaster_JoinsAsDirectParticipantsOnTheDefaultThread_KeepsTodaysOwner()
    {
        // The real path: the per-user master is typed Direct, so a reply into it joins as DirectParticipants (ThreadResolver's join).
        // The stamp names no recipient there (the master holds no pair), and the thread is the default thread.
        Store(Thread(isDefault: true));
        Store(DirectMessage(recipient: Guid.Empty));

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
        Owner("sprk_communication", MessageId).Should().Be(AppUser);
        _log.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task AStrictPairMessage_InTheDefaultThread_KeepsTodaysOwner()
    {
        Store(Thread(isDefault: true));

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
        Owner("sprk_communication", MessageId).Should().Be(AppUser);
        _calls.Should().Equal("grant DirectParticipants");
    }

    [Fact]
    public async Task AStrictPairMessage_InAThreadNotTypedDirect_KeepsTodaysOwner()
    {
        Store(Thread(threadType: 100000000));

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
    }

    [Fact]
    public async Task TheThreadReadFaults_KeepsTodaysOwner_WithAnError()
    {
        _dataverse
            .Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationthread"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("simulated read fault"));

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
        _log.Errors.Should().ContainSingle(e => e.Event.Id == 5415);
    }

    [Fact]
    public async Task Resolved_AContentRowFiledUnderARecord_WithTheSameOwner_StaysWhereItIs()
    {
        var filed = Content("sprk_document", FiledDocument, "sprk_relatedcommunication", Owner(AppUser));
        filed["sprk_matter"] = new EntityReference("sprk_matter", Guid.NewGuid());
        Store(filed);

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().Be(DirectTeam);
        OwningTeam("sprk_document", OwnDocument).Should().Be(DirectTeam);
        Owner("sprk_document", FiledDocument).Should().Be(AppUser, "a document filed under a matter is the matter's, not the message's");
        _calls.Should().NotContain(c => c.Contains(FiledDocument.ToString()));
    }

    // spaarke-ip-module-r1 task 030, uac-r2 C1: a document of the message also filed under an IP family or right (the document link
    // vocabulary's sprk_relatedipfamily / sprk_relatedipright) is the family's, not the message's: it keeps its owner. Before C1 the
    // content read did not select the IP links, so the row read as unfiled and moved to the Direct team.
    [Theory]
    [InlineData("sprk_relatedipfamily", "sprk_ipfamily")]
    [InlineData("sprk_relatedipright", "sprk_ipright")]
    public async Task Resolved_AContentDocumentFiledUnderAnIpFamilyOrRight_StaysWhereItIs(string column, string target)
    {
        var filed = Content("sprk_document", FiledDocument, "sprk_relatedcommunication", Owner(AppUser));
        filed[column] = new EntityReference(target, Guid.NewGuid());
        Store(filed);

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        _dataverse.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync))
            .Select(i => (QueryExpression)i.Arguments[0])
            .Where(q => q.EntityName == "sprk_document")
            .Should().Contain(q => q.ColumnSet.Columns.Contains(column),
                "the content read must select every link that files a document (the owner read-back selects owningteam only)");
        OwningTeam("sprk_document", OwnDocument).Should().Be(DirectTeam);
        Owner("sprk_document", FiledDocument).Should().Be(AppUser, "a document filed under an IP family is the family's, not the message's");
        _calls.Should().NotContain(c => c.Contains(FiledDocument.ToString()));
    }

    [Fact]
    public async Task UnfiledEmail_KeepsTodaysOwner()
    {
        var row = DirectMessage();
        row["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email);
        Store(row);

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
    }

    [Fact]
    public async Task MessageFiledIntoAnotherThread_KeepsTodaysOwner()
    {
        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, new ThreadAssignment(Guid.NewGuid(), ThreadGrantAudience.DirectParticipants),
            CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
    }

    [Fact]
    public async Task MessageAlreadyTeamOwned_IsNotReassigned()
    {
        var row = DirectMessage();
        row["ownerid"] = new EntityReference("team", OtherTeam);
        row["owningteam"] = new EntityReference("team", OtherTeam);
        Store(row);

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().Be(OtherTeam);
    }

    [Fact]
    public async Task TheThreadIsNeverWritten()
    {
        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        _dataverse.Verify(d => d.UpdateIfRowVersionMatchesAsync("sprk_communicationthread", It.IsAny<Guid>(), It.IsAny<string>(),
            It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
        _dataverse.Verify(d => d.UpdateAsync("sprk_communicationthread", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── A Message the Direct team owns from its create ──────────────────────────────────────────────────────────────────

    /// <summary>A Message as its send creates it: owned by the Direct team, created by the application user; with no stamped pair when
    /// <paramref name="recipient"/> is empty.</summary>
    private void CreatedOwnedByTheDirectTeam(Guid? recipient = null)
    {
        var row = DirectMessage(recipient);
        row["ownerid"] = new EntityReference("team", DirectTeam);
        row["owningteam"] = new EntityReference("team", DirectTeam);
        row["createdby"] = Owner(AppUser);
        Store(row);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreatedOwnedByTheDirectTeam_IsNotWrittenAgain_ItsCreatorsContentRowsFollow_ThenItIsGrantedAgain(bool pair)
    {
        CreatedOwnedByTheDirectTeam(pair ? null : Guid.Empty);
        var step = Step(Resolved());
        var join = await step.GrantAtJoinAsync(MessageId, Direct(), CancellationToken.None);
        WriteContentAfterJoin();

        await step.OwnDirectAfterContentAsync(join!, CancellationToken.None);

        _calls.Should().NotContain("owner sprk_communication " + MessageId, "it has its owner already");
        OwningTeam("sprk_communicationattachment", Attachment).Should().Be(DirectTeam);
        OwningTeam("sprk_communicationparticipant", Participant).Should().Be(DirectTeam);
        OwningTeam("sprk_emailreviewlog", ReviewLog).Should().Be(DirectTeam);
        OwningTeam("sprk_document", OwnDocument).Should().Be(DirectTeam);
        OwningTeam("sprk_document", FiledDocument).Should().Be(OtherTeam, "a document another team owns is not the message's to move");
        _calls.First().Should().Be("grant DirectParticipants");
        _calls.Last().Should().Be("grant DirectParticipants", "the grant after the move covers the rows that moved");
        _log.Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("filed under a record")]
    [InlineData("an email")]
    [InlineData("in another thread")]
    public async Task OwnedByTheDirectTeam_ButNotAnUnfiledMessageOfTheJoinedThread_MovesNoContentRow(string shape)
    {
        CreatedOwnedByTheDirectTeam();
        var row = _rows[("sprk_communication", MessageId)];
        if (shape == "filed under a record")
            row["sprk_regardingmatter"] = new EntityReference("sprk_matter", Guid.NewGuid());
        else if (shape == "an email")
            row["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email);
        else
            row["sprk_communicationthread"] = new EntityReference("sprk_communicationthread", Guid.NewGuid());

        await Step(Resolved()).GrantThenOwnDirectAsync(MessageId, Direct(), CancellationToken.None);

        _calls.Should().Equal("grant DirectParticipants");
    }

    // ── The share job's move of a shared Message an application user still owns ──────────────────────────────────────────

    private readonly Mock<IDataverseRecordShareService> _shares = new();
    private readonly HashSet<Guid> _people = new() { Sender, Recipient };

    private void SharedWith(params (Guid User, int Mask)[] shares) =>
        _shares
            .Setup(s => s.GetPrincipalAccessOrThrowAsync("sprk_communication", MessageId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(shares.Select(s => new DataversePrincipalAccess(DataversePrincipalRef.User(s.User), s.Mask, DateTimeOffset.UtcNow)).ToList());

    private async Task<DirectMessageOwnerStep.SharedMessageMove> MoveShared(DirectMessageOwnerTeam? lookup = null) =>
        (await MoveSharedWithReason(lookup)).Move;

    private Task<(DirectMessageOwnerStep.SharedMessageMove Move, string? Reason)> MoveSharedWithReason(DirectMessageOwnerTeam? lookup = null) =>
        new DirectMessageOwnerStep(_access.Object, _dataverse.Object, lookup ?? Resolved(), _log,
                configuration: new ConfigurationBuilder().Build(), recordShares: _shares.Object)
            .MoveSharedMessageAsync(MessageId, ThreadId, AppUser, CancellationToken.None);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MoveShared_AMessageAPersonReads_MovesItAndItsContentRows_ThenGrants_WithOrWithoutAPair(bool pair)
    {
        Store(DirectMessage(pair ? null : Guid.Empty));
        WriteContentAfterJoin();
        SharedWith((Sender, 1));

        (await MoveShared()).Should().Be(DirectMessageOwnerStep.SharedMessageMove.Moved);

        OwningTeam("sprk_communication", MessageId).Should().Be(DirectTeam);
        OwningTeam("sprk_communicationattachment", Attachment).Should().Be(DirectTeam);
        OwningTeam("sprk_communicationparticipant", Participant).Should().Be(DirectTeam);
        OwningTeam("sprk_document", FiledDocument).Should().Be(OtherTeam);
        _calls.Last().Should().Be("grant DirectParticipants");
    }

    [Theory]
    [InlineData("nobody")]
    [InlineData("only the application user")]
    [InlineData("only another application user")]
    [InlineData("a share without Read")]
    public async Task MoveShared_WhenNoPersonReadsIt_WritesNothing(string shape)
    {
        switch (shape)
        {
            case "nobody": SharedWith(); break;
            case "only the application user": SharedWith((AppUser, 1)); break;
            case "only another application user": SharedWith((Guid.NewGuid(), 1)); break; // not in _people
            default: SharedWith((Sender, 2)); break;
        }

        (await MoveShared()).Should().Be(DirectMessageOwnerStep.SharedMessageMove.NoReader);

        _calls.Should().BeEmpty();
        OwningTeam("sprk_communication", MessageId).Should().BeNull();
    }

    [Theory]
    [InlineData("owned by a person")]
    [InlineData("filed under a record")]
    [InlineData("in the master thread")]
    [InlineData("in a thread not typed Direct")]
    [InlineData("the team is not usable")]
    public async Task MoveShared_AMessageTheStepMayNotAssign_KeepsItsOwner_AndIsNotGranted(string shape)
    {
        SharedWith((Sender, 1));
        var row = _rows[("sprk_communication", MessageId)];
        DirectMessageOwnerTeam? lookup = null;
        switch (shape)
        {
            case "owned by a person": row["ownerid"] = Owner(Sender); break;
            case "filed under a record": row["sprk_regardingmatter"] = new EntityReference("sprk_matter", Guid.NewGuid()); break;
            case "in the master thread": Store(Thread(isDefault: true)); break;
            case "in a thread not typed Direct": Store(Thread(threadType: 100000000)); break;
            default: lookup = PartiallyConfigured(DirectMessageOwnerTeam.OwnerTeamNameConfigKey); break;
        }

        var (move, reason) = await MoveSharedWithReason(lookup);

        move.Should().Be(DirectMessageOwnerStep.SharedMessageMove.KeepsOwner);
        reason.Should().NotBeNullOrEmpty("the job logs it");

        OwningTeam("sprk_communication", MessageId).Should().BeNull();
        _calls.Should().NotContain(c => c.StartsWith("grant", StringComparison.Ordinal));
        OwningTeam("sprk_communicationattachment", Attachment).Should().BeNull("no content row moves without its message");
    }

    /// <summary>A row that changed after it was read is nothing to do; a write that faults is an Error the job looks at again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MoveShared_AnOwnerWriteThatDoesNotLand_IsChangedOnlyWhenTheRowChanged(bool rowChanged)
    {
        SharedWith((Sender, 1));
        (rowChanged ? _changedRows : _refusedWrites).Add(MessageId);

        (await MoveShared()).Should().Be(
            rowChanged ? DirectMessageOwnerStep.SharedMessageMove.Changed : DirectMessageOwnerStep.SharedMessageMove.Faulted);

        _log.Errors.Should().HaveCount(rowChanged ? 0 : 1);
        OwningTeam("sprk_communication", MessageId).Should().BeNull();
        OwningTeam("sprk_communicationattachment", Attachment).Should().BeNull("no content row moves without its message");
        _calls.Should().NotContain(c => c.StartsWith("grant", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MoveShared_AMessageTheDirectTeamAlreadyOwns_IsChanged_AndIsNotWritten()
    {
        SharedWith((Sender, 1));
        var row = _rows[("sprk_communication", MessageId)];
        row["ownerid"] = new EntityReference("team", DirectTeam);
        row["owningteam"] = new EntityReference("team", DirectTeam);

        (await MoveShared()).Should().Be(DirectMessageOwnerStep.SharedMessageMove.Changed);

        _calls.Should().BeEmpty();
        _log.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task MoveShared_WhenTheSharesCannotBeRead_Throws_AndWritesNothing()
    {
        _shares
            .Setup(s => s.GetPrincipalAccessOrThrowAsync("sprk_communication", MessageId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("simulated 429"));

        await FluentActions.Awaiting(() => MoveShared()).Should().ThrowAsync<HttpRequestException>("the job reports it and looks again");

        _calls.Should().BeEmpty();
    }

    // ── The pre-send check ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CheckBeforeSend_Resolved_Proceeds()
    {
        (await Step(Resolved()).CheckBeforeSendAsync(CancellationToken.None)).Should().Be(DirectOwnerSendCheck.Proceed);
    }

    [Fact]
    public async Task CheckBeforeSend_NotConfigured_IsRefused_NotTransient()
    {
        var check = await Step(DirectMessageOwnerTeamDouble.Unconfigured()).CheckBeforeSendAsync(CancellationToken.None);

        check.Should().Be(DirectOwnerSendCheck.Refused(DirectMessageOwnerTeamRefusal.NotConfigured));
        check.IsTransient.Should().BeFalse();
    }

    [Theory]
    [InlineData(DirectMessageOwnerTeam.BusinessUnitNameConfigKey)]
    [InlineData(DirectMessageOwnerTeam.OwnerTeamNameConfigKey)]
    public async Task CheckBeforeSend_OnlyOneSettingSet_IsRefused_NotTransient(string onlySet)
    {
        var check = await Step(PartiallyConfigured(onlySet)).CheckBeforeSendAsync(CancellationToken.None);

        check.CanSend.Should().BeFalse();
        check.IsTransient.Should().BeFalse();
        check.RefusalCode.Should().Be(DirectMessageOwnerTeamRefusal.PartiallyConfigured);
    }

    [Fact]
    public async Task CheckBeforeSend_LookupFaults_IsUnavailable()
    {
        var world = new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectTeam);
        world.Faults = true;

        (await Step(world.Lookup()).CheckBeforeSendAsync(CancellationToken.None)).Should().Be(DirectOwnerSendCheck.Unavailable);
    }

    // ── Piece 3b: the unfile direction, decided before the write ─────────────────────────────────────────────────────────

    [Fact]
    public async Task DecideUnfile_AnEligibleDirectMessage_WithAResolvedLookup_GoesToTheDirectTeam()
    {
        var decision = await Decide(Resolved(), FiledDirectMessage());

        decision.Verdict.Should().Be(DirectUnfileVerdict.ToDirectTeam);
        _calls.Should().BeEmpty("the decision writes and grants nothing");
    }

    [Fact]
    public async Task DecideUnfile_NotConfigured_KeepsTheOwner_AndReadsNothing()
    {
        var decision = await Decide(DirectMessageOwnerTeamDouble.Unconfigured(), FiledDirectMessage());

        decision.Verdict.Should().Be(DirectUnfileVerdict.KeepOwner);
        _dataverse.Verify(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Never);
        _log.Entries.Should().BeEmpty();
    }

    [Theory]
    [InlineData(DirectMessageOwnerTeam.BusinessUnitNameConfigKey)]
    [InlineData(DirectMessageOwnerTeam.OwnerTeamNameConfigKey)]
    public async Task DecideUnfile_OnlyOneSettingSet_IsRefused_WithAStableWarning(string onlySet)
    {
        var decision = await Decide(PartiallyConfigured(onlySet), FiledDirectMessage());

        decision.Verdict.Should().Be(DirectUnfileVerdict.Refused);
        decision.Refusal.Should().Be(DirectMessageOwnerTeamRefusal.PartiallyConfigured);
        _log.Entries.Should().ContainSingle(e => e.Event.Id == 5419 && e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task DecideUnfile_ConfiguredButRefused_IsRefused_WithTheLookupsCode()
    {
        var lookup = new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectTeam).WithUserInDirectUnit(Sender).Lookup();

        var decision = await Decide(lookup, FiledDirectMessage());

        decision.Verdict.Should().Be(DirectUnfileVerdict.Refused);
        decision.Refusal.Should().Be(DirectMessageOwnerTeamRefusal.BusinessUnitHasUsers);
    }

    [Fact]
    public async Task DecideUnfile_LookupFaults_IsUnavailable()
    {
        var world = new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectTeam);
        world.Faults = true;

        var decision = await Decide(world.Lookup(), FiledDirectMessage());

        decision.Verdict.Should().Be(DirectUnfileVerdict.Unavailable);
        decision.Fault.Should().NotBeNull();
        _log.Entries.Should().ContainSingle(e => e.Event.Id == 5419 && e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task DecideUnfile_TheThreadReadFaults_IsUnavailable()
    {
        _dataverse
            .Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationthread"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("simulated read fault"));

        var decision = await Decide(Resolved(), FiledDirectMessage());

        decision.Verdict.Should().Be(DirectUnfileVerdict.Unavailable);
    }

    [Theory]
    [InlineData("empty recipient")]
    [InlineData("same user")]
    [InlineData("email")]
    [InlineData("record thread")]
    [InlineData("default thread")]
    public async Task DecideUnfile_NotADirectMessage_KeepsTheOwner_EvenWhenTheLookupCannotAnswer(string shape)
    {
        var message = FiledDirectMessage(shape switch
        {
            "empty recipient" => Guid.Empty,
            "same user" => Sender,
            _ => null,
        });
        if (shape == "email")
            message["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email);
        if (shape == "record thread")
            Store(Thread(threadType: 100000000));
        if (shape == "default thread")
            Store(Thread(isDefault: true));

        var decision = await Decide(PartiallyConfigured(DirectMessageOwnerTeam.BusinessUnitNameConfigKey), message);

        decision.Verdict.Should().Be(DirectUnfileVerdict.KeepOwner, "only an eligible Direct message is ever refused");
        _log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task DecideUnfile_NoThread_KeepsTheOwner()
    {
        var decision = await DirectMessageOwnerStep.DecideUnfileAsync(
            _dataverse.Object, Resolved(), Unfiled(FiledDirectMessage(), threadAfter: null), threadId: null, _log, CancellationToken.None);

        decision.Verdict.Should().Be(DirectUnfileVerdict.KeepOwner);
    }

    // ── Piece 3b fix round: the row as the change leaves it ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("the change links a contact")]
    [InlineData("the row already links a contact")]
    [InlineData("the change links an account")]
    public async Task DecideUnfile_ARowStillLinkedToARecordAfterTheChange_KeepsTheOwner_AndIsNeverRefused(string shape)
    {
        var filed = FiledDirectMessage();
        var links = new Dictionary<string, EntityReference>();
        switch (shape)
        {
            case "the change links a contact":
                links["sprk_regardingperson"] = new EntityReference("contact", Guid.NewGuid());
                break;
            case "the row already links a contact":
                filed["sprk_regardingperson"] = new EntityReference("contact", Guid.NewGuid());
                break;
            default:
                links["sprk_regardingaccount"] = new EntityReference("account", Guid.NewGuid());
                break;
        }

        var rowAfter = DirectMessageOwnerStep.RowAfterChange(
            filed, new Dictionary<string, EntityReference?> { ["sprk_regardingmatter"] = null }, links, ThreadId);
        var decision = await Decide(PartiallyConfigured(DirectMessageOwnerTeam.BusinessUnitNameConfigKey), rowAfter, unfile: false);

        decision.Verdict.Should().Be(DirectUnfileVerdict.KeepOwner, "a message still linked to a record is not unfiled");
        _log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task DecideUnfile_TheChangeClearsTheContactToo_IsAnUnfile()
    {
        var filed = FiledDirectMessage();
        filed["sprk_regardingperson"] = new EntityReference("contact", Guid.NewGuid());

        var rowAfter = DirectMessageOwnerStep.RowAfterChange(
            filed,
            new Dictionary<string, EntityReference?> { ["sprk_regardingmatter"] = null, ["sprk_regardingperson"] = null },
            new Dictionary<string, EntityReference>(), ThreadId);

        (await Decide(Resolved(), rowAfter, unfile: false)).Verdict.Should().Be(DirectUnfileVerdict.ToDirectTeam);
    }

    [Theory]
    [InlineData("email")]
    [InlineData("empty recipient")]
    [InlineData("still linked")]
    public async Task DecideUnfile_NotAnEligibleUnfile_ReadsNeitherTheLookupNorTheThread(string shape)
    {
        var message = FiledDirectMessage(shape == "empty recipient" ? Guid.Empty : null);
        if (shape == "email")
            message["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email);
        if (shape == "still linked")
            message["sprk_regardingorganization"] = new EntityReference("sprk_organization", Guid.NewGuid());
        var world = new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectTeam);

        var decision = await Decide(world.Lookup(), message);

        decision.Verdict.Should().Be(DirectUnfileVerdict.KeepOwner);
        world.Reads.Should().Be(0, "a communication that is not an eligible Direct message reads nothing extra");
        _dataverse.Verify(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DecideUnfile_AnEligibleUnfile_DoesReadTheLookup()
    {
        var world = new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectTeam);

        (await Decide(world.Lookup(), FiledDirectMessage())).Verdict.Should().Be(DirectUnfileVerdict.ToDirectTeam);
        world.Reads.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task AfterReparent_WhenTheRowReadBackIsStillLinkedToARecord_GrantsNothing_AndMovesNothing()
    {
        UnfiledFromRecordTeam();
        _rows[("sprk_communication", MessageId)]["sprk_regardingperson"] = new EntityReference("contact", Guid.NewGuid());

        await Step(Resolved()).AfterReparentAsync(MessageId, Due(leavesSecureOwner: false), CancellationToken.None);

        _calls.Should().BeEmpty("the participants are granted only for a message that moves");
        OwningTeam("sprk_communication", MessageId).Should().Be(RecordTeam);
        OwningTeam("sprk_communicationattachment", Attachment).Should().Be(RecordTeam);
    }

    [Theory]
    [InlineData("a record thread")]
    [InlineData("an unresolved lookup")]
    public async Task AfterReparent_WhenTheThreadOrTheLookupDoesNotPass_GrantsNothing(string shape)
    {
        UnfiledFromRecordTeam();
        var lookup = Resolved();
        if (shape == "a record thread")
            Store(Thread(threadType: 100000000));
        else
            lookup = new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectTeam).WithUserInDirectUnit(Sender).Lookup();

        await Step(lookup).AfterReparentAsync(MessageId, Due(leavesSecureOwner: false), CancellationToken.None);

        _calls.Should().BeEmpty();
        OwningTeam("sprk_communication", MessageId).Should().Be(RecordTeam);
    }

    [Fact]
    public async Task DecideUnfile_AMessageTheDirectTeamAlreadyOwns_KeepsTheOwner()
    {
        var message = FiledDirectMessage();
        message["owningteam"] = new EntityReference("team", DirectTeam);

        (await Decide(Resolved(), message)).Verdict.Should().Be(DirectUnfileVerdict.KeepOwner);
    }

    // ── Piece 3b: the move after the write ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AfterReparent_FromAnOrdinaryRecord_GrantsFirst_AssignsTheMessage_MovesItsContentRows_ThenGrantsAgain()
    {
        UnfiledFromRecordTeam();

        await Step(Resolved()).AfterReparentAsync(MessageId, Due(leavesSecureOwner: false), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().Be(DirectTeam);
        OwningTeam("sprk_communicationattachment", Attachment).Should().Be(DirectTeam);
        OwningTeam("sprk_document", OwnDocument).Should().Be(DirectTeam);
        OwningTeam("sprk_document", FiledDocument).Should().Be(OtherTeam, "a row owned elsewhere is not the message's");
        _calls.First().Should().Be("grant DirectParticipants", "the participants are granted before the owner moves");
        _calls.IndexOf("owner sprk_communication " + MessageId).Should().Be(1);
        _calls.Last().Should().Be("grant DirectParticipants");
        _log.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task AfterReparent_FromASecureRecord_AssignsTheMessage_AndLeavesItsContentRowsToTheSecureChildReconcile()
    {
        UnfiledFromRecordTeam();

        await Step(Resolved()).AfterReparentAsync(MessageId, Due(leavesSecureOwner: true), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().Be(DirectTeam);
        OwningTeam("sprk_communicationattachment", Attachment).Should().Be(RecordTeam);
        OwningTeam("sprk_document", OwnDocument).Should().Be(RecordTeam);
        _calls.Should().Equal("grant DirectParticipants", "owner sprk_communication " + MessageId, "grant DirectParticipants");
    }

    [Fact]
    public async Task AfterReparent_AMessageAttachmentStillFiledUnderTheMatterItLeft_FollowsTheMessage_AHandLinkedDocumentStays()
    {
        // #3880 (uac-r2 F1): a Direct message filed to a matter, its attachment filed with it (matter, matter team), then unfiled
        // back to Direct with the mirror not yet finished: the attachment still holds the matter. It is the message's content and
        // follows the message to the Direct team (the mirror's later re-file keeps the owner it finds). A hand-linked document
        // filed under the same matter with the same owner is the matter's and stays.
        UnfiledFromRecordTeam();
        var matter = new EntityReference("sprk_matter", Guid.NewGuid());
        var attachment = Content("sprk_document", MessageAttachmentDocument, "sprk_relatedcommunication", new EntityReference("team", RecordTeam));
        attachment["sprk_matter"] = matter;
        attachment["sprk_sourcetype"] = new OptionSetValue(Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeMessageAttachment);
        Store(attachment);
        var handLinked = Content("sprk_document", FiledDocument, "sprk_relatedcommunication", new EntityReference("team", RecordTeam));
        handLinked["sprk_matter"] = matter;
        Store(handLinked);

        await Step(Resolved()).AfterReparentAsync(MessageId, Due(leavesSecureOwner: false, matter), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().Be(DirectTeam);
        OwningTeam("sprk_document", MessageAttachmentDocument).Should().Be(DirectTeam, "the message's attachment has the message's audience");
        OwningTeam("sprk_document", FiledDocument).Should().Be(RecordTeam, "a hand-linked document filed under the matter is the matter's");
        _log.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task AfterReparent_AMessageAttachmentReFiledOnItsOwnToAnotherRecord_KeepsItsOwner_SoTheParticipantsAreNotGrantedIt()
    {
        // uac-r2 F1 (A): a Direct message filed to Standard matter A, its attachment then re-filed by hand to Restricted matter B
        // in the same business unit (so the same team owns both), then the message is unfiled back to Direct. The attachment is
        // B's now, not the message's: it keeps its owner, so the participant grant (which covers the Direct team's rows only)
        // never reaches it.
        UnfiledFromRecordTeam();
        var matterA = new EntityReference("sprk_matter", Guid.NewGuid());
        var restrictedB = new EntityReference("sprk_matter", Guid.NewGuid());
        Store(MessageAttachmentFiledTo(MessageAttachmentDocument, restrictedB));

        await Step(Resolved()).AfterReparentAsync(MessageId, Due(leavesSecureOwner: false, matterA), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().Be(DirectTeam, "control: the message itself moves");
        OwningTeam("sprk_document", MessageAttachmentDocument).Should().Be(RecordTeam, "filed on its own under B, it is B's");
        _calls.Should().NotContain(c => c.Contains(MessageAttachmentDocument.ToString()), "no owner write is tried for it");
        _log.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task AfterReparent_197a_AGroupMessagesAttachmentReFiledOnItsOwnToARestrictedRecord_StaysWithItsTeam()
    {
        // uac-r2 F1 (B): a group message filed to Standard matter A is unfiled to its creator's team (uac-r2 197a). Its attachment
        // re-filed by hand to Restricted matter B stays with its team; its other attachment still holding only A follows it
        // (control: the 197a path does move a filed attachment of the message's own filing).
        UnfiledFromRecordTeam();
        var matterA = new EntityReference("sprk_matter", Guid.NewGuid());
        var restrictedB = new EntityReference("sprk_matter", Guid.NewGuid());
        Store(MessageAttachmentFiledTo(MessageAttachmentDocument, restrictedB));
        Store(MessageAttachmentFiledTo(SecondMessageAttachmentDocument, matterA));

        await Step(Resolved()).AfterReparentAsync(MessageId, ToCreatorsTeam(matterA), CancellationToken.None);

        OwningTeam("sprk_document", MessageAttachmentDocument).Should().Be(RecordTeam, "filed on its own under B, it is B's");
        OwningTeam("sprk_document", SecondMessageAttachmentDocument).Should().Be(CreatorTeam, "it holds only the message's prior filing");
        _calls.Should().NotContain(c => c.Contains(MessageAttachmentDocument.ToString()));
        _log.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task AfterReparent_197a_TheCommunicationTypeReadFaults_AMessageAttachmentFiledOnlyToThePriorFiling_KeepsItsOwner()
    {
        // uac-r2 F1 (D): the type read that decides whether the communication is a Message fails closed. When the sprk_communication
        // read throws, the attachment (filed to the message's prior filing only, the very row that follows when the read answers)
        // is not moved, and the fault does not escape: the message's own move stands.
        UnfiledFromRecordTeam();
        var matterA = new EntityReference("sprk_matter", Guid.NewGuid());
        Store(MessageAttachmentFiledTo(MessageAttachmentDocument, matterA));
        _dataverse
            .Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("simulated read fault"));

        await Step(Resolved()).AfterReparentAsync(MessageId, ToCreatorsTeam(matterA), CancellationToken.None);

        OwningTeam("sprk_document", MessageAttachmentDocument).Should().Be(RecordTeam, "the type could not be read, so it is not moved");
        _calls.Should().NotContain(c => c.Contains(MessageAttachmentDocument.ToString()));
        _log.Errors.Should().BeEmpty("a type read that fails is a warning with the narrower answer, not an error");
    }

    [Theory]
    [InlineData("Direct return")]
    [InlineData("197a creator's team")]
    public async Task AfterReparent_AnEmailsLinkedDocumentCarryingTheMessageAttachmentSourceType_IsNotMoved(string path)
    {
        // uac-r2 F1 (C): sprk_sourcetype is not field-secured, so a user can set Message Attachment on an email's linked document
        // (an invoice submission, say) filed to the email's own record. The source type only narrows: the communication, read from
        // its row, is not a Message, so the document keeps its owner on either path.
        UnfiledFromRecordTeam();
        _rows[("sprk_communication", MessageId)]["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Email);
        var matterA = new EntityReference("sprk_matter", Guid.NewGuid());
        Store(MessageAttachmentFiledTo(MessageAttachmentDocument, matterA));

        // The "Direct return" arm is a regression guard only: that path refuses a non-Message at its eligibility check (WhyNotAMessage), never reaching IsAMessageAsync.
        await Step(Resolved()).AfterReparentAsync(
            MessageId, path == "Direct return" ? Due(leavesSecureOwner: false, matterA) : ToCreatorsTeam(matterA), CancellationToken.None);

        OwningTeam("sprk_document", MessageAttachmentDocument).Should().Be(RecordTeam, "an email's document never follows as a message's");
        _calls.Should().NotContain(c => c.Contains(MessageAttachmentDocument.ToString()));
    }

    [Fact]
    public async Task AfterReparent_WithNoMoveDue_DoesNothing()
    {
        UnfiledFromRecordTeam();
        var step = Step(Resolved());

        await step.AfterReparentAsync(MessageId, null, CancellationToken.None);
        await step.AfterReparentAsync(MessageId, Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Unchanged("unchanged"),
            CancellationToken.None);

        _calls.Should().BeEmpty();
        OwningTeam("sprk_communication", MessageId).Should().Be(RecordTeam);
    }

    [Fact]
    public async Task AfterReparent_TheOwnerWriteNotConfirmed_KeepsTheOwner_WithAStableError_AndNeverThrows()
    {
        UnfiledFromRecordTeam();
        _changedRows.Add(MessageId);

        await Step(Resolved()).AfterReparentAsync(MessageId, Due(leavesSecureOwner: false), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().Be(RecordTeam, "the unfile stands; 054c is the recovery");
        OwningTeam("sprk_communicationattachment", Attachment).Should().Be(RecordTeam);
        _log.Errors.Should().ContainSingle(e => e.Event.Id == 5415);
    }

    [Theory]
    [InlineData("it is now in the Secure Record business unit")]
    [InlineData("its owning unit did not come back")]
    [InlineData("the Secure Record business unit is ambiguous")]
    [InlineData("the step has no configuration to name the Secure Record business unit")]
    public async Task AfterReparent_WhenTheOwnerReadBackIsSecureOrCannotBeTold_ButTheDecisionSaidItWasNot_GrantsNothing_MovesNothing_AndLogsTheError(
        string shape)
    {
        UnfiledFromRecordTeam();
        var row = _rows[("sprk_communication", MessageId)];
        switch (shape)
        {
            case "it is now in the Secure Record business unit":
                row["owningbusinessunit"] = new EntityReference("businessunit", SecureUnit);
                break;
            case "its owning unit did not come back":
                row.Attributes.Remove("owningbusinessunit");
                break;
            case "the Secure Record business unit is ambiguous":
                _secureUnits.Add(Guid.NewGuid());
                break;
        }

        await Step(Resolved(), withConfiguration: shape != "the step has no configuration to name the Secure Record business unit")
            .AfterReparentAsync(MessageId, Due(leavesSecureOwner: false), CancellationToken.None);

        _calls.Should().BeEmpty("nothing is granted or written when the owner is not the one the decision saw");
        OwningTeam("sprk_communication", MessageId).Should().Be(RecordTeam, "the unfile stands; 054c is the recovery");
        OwningTeam("sprk_communicationattachment", Attachment).Should().Be(RecordTeam);
        OwningTeam("sprk_document", OwnDocument).Should().Be(RecordTeam);
        _log.Errors.Should().ContainSingle(e => e.Event.Id == 5415 && e.Message.Contains("owner changed after the unfile was decided"));
    }

    [Fact]
    public async Task AfterReparent_WhenThereIsNoSecureRecordBusinessUnit_AndTheDecisionSaidNotSecure_StillMoves()
    {
        UnfiledFromRecordTeam();
        _secureUnits.Clear();
        _rows[("sprk_communication", MessageId)].Attributes.Remove("owningbusinessunit");

        await Step(Resolved()).AfterReparentAsync(MessageId, Due(leavesSecureOwner: false), CancellationToken.None);

        OwningTeam("sprk_communication", MessageId).Should().Be(DirectTeam, "an environment with no Secure Record unit has none to be in");
        _log.Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_communication", true, true, Sprk.Bff.Api.Services.Dataverse.UnfiledOwnership.UnfiledCommunication)]
    [InlineData("sprk_communication", true, false, Sprk.Bff.Api.Services.Dataverse.UnfiledOwnership.KeepCreator)]
    [InlineData("sprk_communication", false, true, Sprk.Bff.Api.Services.Dataverse.UnfiledOwnership.ActingUserTeam)]
    [InlineData("sprk_event", true, true, Sprk.Bff.Api.Services.Dataverse.UnfiledOwnership.ActingUserTeam)]
    public void UnfiledOwnershipFor_IsTheOneRuleEveryWriterTakes(
        string table, bool actsForAPerson, bool withStep, Sprk.Bff.Api.Services.Dataverse.UnfiledOwnership expected) =>
        DirectMessageOwnerStep.UnfiledOwnershipFor(table, actsForAPerson, withStep ? Step(Resolved()) : null).Should().Be(expected);

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly Guid RecordTeam = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000021");
    private static readonly Guid SecureUnit = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000022");
    private static readonly Guid OrdinaryUnit = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000023");

    /// <summary>The decision before an unfile: <paramref name="message"/> as read before the change, unfiled by clearing its matter
    /// (<see cref="Unfiled"/>) unless <paramref name="unfile"/> is false (the row is already the row after the change).</summary>
    private Task<DirectUnfileDecision> Decide(DirectMessageOwnerTeam lookup, Entity message, bool unfile = true) =>
        DirectMessageOwnerStep.DecideUnfileAsync(
            _dataverse.Object, lookup, unfile ? Unfiled(message, ThreadId) : message, ThreadId, _log, CancellationToken.None);

    /// <summary>The row the unfile leaves: <paramref name="filed"/> with its matter cleared, in <paramref name="threadAfter"/>.</summary>
    private static Entity Unfiled(Entity filed, Guid? threadAfter) =>
        DirectMessageOwnerStep.RowAfterChange(
            filed, new Dictionary<string, EntityReference?> { ["sprk_regardingmatter"] = null },
            new Dictionary<string, EntityReference>(), threadAfter);

    /// <summary>The message as the reparent reads it before an unfile: filed under a matter, owned by that matter's team.</summary>
    private static Entity FiledDirectMessage(Guid? recipient = null)
    {
        var row = DirectMessage(recipient);
        row["sprk_regardingmatter"] = new EntityReference("sprk_matter", Guid.NewGuid());
        row["ownerid"] = new EntityReference("team", RecordTeam);
        row["owningteam"] = new EntityReference("team", RecordTeam);
        return row;
    }

    /// <summary>The message after its unfile was written: filed under nothing, still owned (with its content rows) by the team of
    /// the record it left.</summary>
    private void UnfiledFromRecordTeam()
    {
        var row = DirectMessage();
        row["ownerid"] = new EntityReference("team", RecordTeam);
        row["owningteam"] = new EntityReference("team", RecordTeam);
        row["owningbusinessunit"] = new EntityReference("businessunit", OrdinaryUnit);
        Store(row);
        Store(Content("sprk_communicationattachment", Attachment, "sprk_communication", new EntityReference("team", RecordTeam)));
        Store(Content("sprk_document", OwnDocument, "sprk_relatedcommunication", new EntityReference("team", RecordTeam)));
    }

    /// <param name="filingBefore">The records the message was filed to before the unfile (#3880).</param>
    private static Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution Due(bool leavesSecureOwner, params EntityReference[] filingBefore) =>
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Unchanged("unfiled") with
        {
            DirectUnfile = new DirectUnfileDue(ThreadId, leavesSecureOwner) { MessageFilingBefore = Keys(filingBefore) },
        };

    /// <summary>uac-r2 197a: the message moved from <see cref="RecordTeam"/> to its creator's team, filed before to
    /// <paramref name="filingBefore"/>.</summary>
    private static Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution ToCreatorsTeam(params EntityReference[] filingBefore) =>
        Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(CreatorTeam) with
        {
            UnfiledContentFollows = new UnfiledContentMove(RecordTeam, CreatorTeam) { MessageFilingBefore = Keys(filingBefore) },
        };

    private static HashSet<(string Table, Guid Id)> Keys(IEnumerable<EntityReference> records) =>
        records.Select(r => (r.LogicalName, r.Id)).ToHashSet();

    /// <summary>A Message Attachment of the message, owned (as the message was) by <see cref="RecordTeam"/>, filed to
    /// <paramref name="record"/>.</summary>
    private static Entity MessageAttachmentFiledTo(Guid id, EntityReference record)
    {
        var document = Content("sprk_document", id, "sprk_relatedcommunication", new EntityReference("team", RecordTeam));
        document[record.LogicalName] = record;
        document["sprk_sourcetype"] = new OptionSetValue(EmailDocumentClassifier.SourceTypeMessageAttachment);
        return document;
    }

    private DirectMessageOwnerStep Step(DirectMessageOwnerTeam lookup, bool withConfiguration = true) =>
        new(_access.Object, _dataverse.Object, lookup, _log,
            configuration: withConfiguration ? new ConfigurationBuilder().Build() : null);

    private static DirectMessageOwnerTeam Resolved() => new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectTeam).Lookup();

    /// <summary>The lookup with exactly one Direct setting set. It reads nothing, so its client is never called.</summary>
    internal static DirectMessageOwnerTeam PartiallyConfigured(string onlySetKey)
    {
        var client = new DataverseWebApiClient(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
            }).Build(),
            NullLogger<DataverseWebApiClient>.Instance,
            new NoCredential());
        return new DirectMessageOwnerTeam(
            client,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [onlySetKey] = onlySetKey == DirectMessageOwnerTeam.BusinessUnitNameConfigKey
                    ? DirectMessageOwnerTeamDouble.BusinessUnitName
                    : DirectMessageOwnerTeamDouble.OwnerTeamName,
            }).Build(),
            TimeProvider.System,
            NullLogger<DirectMessageOwnerTeam>.Instance);
    }

    private static ThreadAssignment Direct() => new(ThreadId, ThreadGrantAudience.DirectParticipants);

    private static EntityReference Owner(Guid user) => new("systemuser", user);

    private static Entity DirectMessage(Guid? recipient = null)
    {
        var row = new Entity("sprk_communication", MessageId)
        {
            ["sprk_communicationid"] = MessageId,
            ["sprk_communicationtype"] = new OptionSetValue((int)CommunicationType.Message),
            ["sprk_communicationthread"] = new EntityReference("sprk_communicationthread", ThreadId),
            ["sprk_sentby"] = new EntityReference("systemuser", Sender),
            ["ownerid"] = Owner(AppUser),
            ["versionnumber"] = 101L,
        };
        if (recipient != Guid.Empty)
            row["sprk_directrecipient"] = new EntityReference("systemuser", recipient ?? Recipient);
        return row;
    }

    /// <summary>The joined thread as task 198 narrows on it: typed Direct and not the per-user master thread by default.</summary>
    private static Entity Thread(int threadType = 100000001, bool isDefault = false) => new("sprk_communicationthread", ThreadId)
    {
        ["sprk_communicationthreadid"] = ThreadId,
        ["sprk_threadtype"] = new OptionSetValue(threadType),
        ["sprk_isdefaultthread"] = isDefault,
    };

    private static Entity Content(string table, Guid id, string lookup, EntityReference owner) => new(table, id)
    {
        [lookup] = new EntityReference("sprk_communication", MessageId),
        ["ownerid"] = owner,
        ["owningteam"] = owner.LogicalName == "team" ? owner : null,
        ["versionnumber"] = 7L,
    };

    private void Store(Entity row) => _rows[(row.LogicalName, row.Id)] = row;

    /// <summary>The rows the path writes after the join and before the owner part (the participant index, the review logs), owned
    /// by their creator as the message is.</summary>
    private void WriteContentAfterJoin()
    {
        Store(Content("sprk_communicationparticipant", Participant, "sprk_communication", Owner(AppUser)));
        Store(Content("sprk_emailreviewlog", ReviewLog, "sprk_communication", Owner(AppUser)));
    }

    private Guid? OwningTeam(string table, Guid id) => _rows[(table, id)].GetAttributeValue<EntityReference>("owningteam")?.Id;

    private Guid? Owner(string table, Guid id) => _rows[(table, id)].GetAttributeValue<EntityReference>("ownerid")?.Id;

    private EntityCollection Query(QueryExpression q)
    {
        if (q.EntityName == "businessunit")
            return new EntityCollection(_secureUnits.Select(id => new Entity("businessunit", id)).ToList());

        if (q.EntityName == "systemuser")
        {
            // Whether any of these users is a person: a systemuser with no applicationid.
            q.Criteria.Conditions.Should().Contain(c => c.AttributeName == "applicationid" && c.Operator == ConditionOperator.Null);
            var asked = q.Criteria.Conditions.Single(c => c.AttributeName == "systemuserid").Values.Cast<Guid>();
            return new EntityCollection(asked.Where(_people.Contains).Select(id => new Entity("systemuser", id)).ToList());
        }

        var condition = q.Criteria.Conditions.Single();
        var value = (Guid)condition.Values.Single();
        var rows = condition.AttributeName == q.EntityName + "id"
            ? _rows.Values.Where(r => r.LogicalName == q.EntityName && r.Id == value)
            : _rows.Values.Where(r => r.LogicalName == q.EntityName
                                      && r.GetAttributeValue<EntityReference>(condition.AttributeName)?.Id == value);
        // As Dataverse does: a row comes back with the columns the query asks for only.
        return new EntityCollection(rows.Select(r => Project(r, q.ColumnSet)).ToList());
    }

    private static Entity Project(Entity row, ColumnSet columns)
    {
        if (columns.AllColumns)
            return row;
        var projected = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
        foreach (var column in columns.Columns)
        {
            if (row.Attributes.TryGetValue(column, out var value))
                projected[column] = value;
        }
        return projected;
    }

    private Task Write(string table, Guid id, string version, Dictionary<string, object> fields)
    {
        _calls.Add($"owner {table} {id}");
        if (_changedRows.Contains(id))
            return Task.FromException(new System.Data.DBConcurrencyException("The row changed."));
        if (_refusedWrites.Contains(id))
            return Task.FromException(new InvalidOperationException("Refused."));

        var row = _rows[(table, id)];
        DirectMessageOwnerStep.VersionOf(row)!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be(version);
        var team = (EntityReference)fields["ownerid"];
        row["ownerid"] = team;
        row["owningteam"] = team;
        return Task.CompletedTask;
    }

    private sealed class NoCredential : Azure.Core.TokenCredential
    {
        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new NotSupportedException("This lookup reads nothing.");

        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new NotSupportedException("This lookup reads nothing.");
    }

    /// <summary>Records each log entry's level, event and formatted message.</summary>
    internal sealed class RecordingLogger : ILogger<DirectMessageOwnerStep>
    {
        public List<(LogLevel Level, EventId Event, string Message)> Entries { get; } = new();

        public IEnumerable<(LogLevel Level, EventId Event, string Message)> Errors => Entries.Where(e => e.Level == LogLevel.Error);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, eventId, formatter(state, exception)));
    }
}
