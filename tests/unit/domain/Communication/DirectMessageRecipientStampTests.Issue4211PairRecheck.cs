using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Communication.Threads;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// #4211 (owner, 2026-12-15, option 1): a Direct pair send (a reply into a strict pair whose sender could not read it at the join,
/// or a send routed to its pair's thread) is checked again after the participant index and the Direct owner step, and BEFORE
/// enrichment, so a send that fails has queued no gate Decision Record or signal job and sent no notification. It fails only when
/// its sender still cannot read it AND the Direct message owner team, as the lookup resolves it now, does not own it; the undo then removes
/// its participant rows and the message. A reply keeps its thread; a routed send removes its pair's thread only when it holds no
/// other message. A message the Direct team owns is sent; the share job may add a missed share.
/// </summary>
public partial class DirectMessageRecipientStampTests
{
    private readonly List<string> _deletes = new();

    /// <summary>The message's owner as the recheck reads it: the Direct team once the owner step's write landed, else its creator.</summary>
    private void MessageOwnerReadsAsStored() =>
        _entities
            .Setup(e => e.RetrieveAsync(
                "sprk_communication", MessageId, It.Is<string[]>(c => c.Length == 1 && c[0] == "ownerid"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Entity("sprk_communication", MessageId)
            {
                ["ownerid"] = _messageOwnerTeam is { } team
                    ? new EntityReference("team", team)
                    : new EntityReference("systemuser", AppUser),
            });

    /// <summary>Every delete, in order, as "table:id".</summary>
    private void RecordDeletes(Func<string, Exception?>? fault = null) =>
        _entities
            .Setup(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, CancellationToken _) =>
            {
                _deletes.Add($"{table}:{id}");
                return fault?.Invoke(table) is { } failure ? Task.FromException(failure) : Task.CompletedTask;
            });

    /// <summary>A reply into the stored strict pair (the thread is the sender's, shared with Read to the other party).</summary>
    private Task ReplyIntoTheStrictPair(DirectMessageOwnerTeam lookup) =>
        Service(resolver: null, ownerStep: OwnerStep(lookup), participantIndexer: ParticipantIndexer(), ownerTeam: lookup)
            .SendAsync(MessageRequest() with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

    /// <summary>A send to one internal user, routed to the pair's Direct thread.</summary>
    private Task RoutedPairSend(DirectMessageOwnerTeam lookup)
    {
        PairThreadsAsStored();
        return Service(new StubStrategy(ThreadKeyResolution.CreateNew), Directory().Object, ownerStep: OwnerStep(lookup),
                participantIndexer: ParticipantIndexer(), ownerTeam: lookup)
            .SendAsync(MessageTo(OtherAddress), Caller(), CancellationToken.None);
    }

    private void ArrangeTheStrictPairReply()
    {
        _messageRow[RecipientColumn] = new EntityReference("systemuser", Other);
        ArrangeTheParticipantIndex();
        MessageOwnerReadsAsStored();
        RecordDeletes();
    }

    private void EnrichmentNeverRan() =>
        _enrichment.Verify(
            e => e.EnrichAsync(It.IsAny<Guid>(), It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(),
                It.IsAny<CancellationToken>()),
            Times.Never, "the recheck runs before enrichment, so a failed send queued no Decision Record or signal job");

    private void AssertTheUndoRemovedTheParticipantRowsThenTheMessage()
    {
        _participantRows.Should().NotBeEmpty("the send wrote its participant index before the recheck");
        var messageDelete = _deletes.IndexOf($"sprk_communication:{MessageId}");
        messageDelete.Should().BeGreaterThanOrEqualTo(0, "the message is deleted");
        _deletes.Take(messageDelete).Should().BeEquivalentTo(
            _participantRows.Keys.Select(id => $"sprk_communicationparticipant:{id}"),
            "every participant row goes first: deleting the message would only unlink them");
    }

    private void AssertTheUndoRemovedTheParticipantRowsThenTheMessage_AndKeptTheThread()
    {
        AssertTheUndoRemovedTheParticipantRowsThenTheMessage();
        _deletes.Should().NotContain(d => d.StartsWith("sprk_communicationthread:", StringComparison.Ordinal),
            "a reply's thread is the pair's conversation; it is kept");
    }

    /// <summary>
    /// The message's owner as the recheck reads it is <paramref name="owner"/>, whatever the owner step wrote: isolates the
    /// recheck's identity comparison of that owner with the Direct team the lookup resolves.
    /// </summary>
    private void MessageOwnerReads(Guid owner) =>
        _entities
            .Setup(e => e.RetrieveAsync(
                "sprk_communication", MessageId, It.Is<string[]>(c => c.Length == 1 && c[0] == "ownerid"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Entity("sprk_communication", MessageId) { ["ownerid"] = new EntityReference("team", owner) });

    // ── Must fire ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ReplyIntoAStrictPair_WhenTheDirectTeamIsNotConfigured_AndItsSenderCannotRead_Is503_AndUndoesBeforeEnrichment()
    {
        ArrangeTheStrictPairReply();
        ArrangeTheOwnerStepWorld();
        SenderReadsTheMessage(AccessRights.None);

        var act = () => ReplyIntoTheStrictPair(DirectMessageOwnerTeamDouble.Unconfigured());

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _messageOwnerTeam.Should().BeNull("no Direct team is configured, so the owner step moved nothing");
        AssertTheUndoRemovedTheParticipantRowsThenTheMessage_AndKeptTheThread();
        EnrichmentNeverRan();
        _shares.Verify(
            s => s.GetPrincipalRightsOrUnknownAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()),
            Times.Exactly(6), "asked three times at the join and three times after the owner step");
    }

    [Fact]
    public async Task RoutedPairSend_WhoseOwnerWriteFaults_AndWhoseSenderCannotRead_Is503_AndUndoesBeforeEnrichment_AndRemovesItsNewEmptyThread()
    {
        NoThreadStoredYet();
        NoOtherMessageIsInTheThread(); // before the owner step's by-id reads, which are set up after it and win for those reads
        ArrangeTheParticipantIndex();
        MessageOwnerReadsAsStored();
        RecordDeletes();
        var team = ArrangeTheOwnerStepWorld();
        _entities
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                "sprk_communication", MessageId, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("simulated 500 on the owner write"));
        SenderReadsTheMessage(AccessRights.None);

        var act = () => RoutedPairSend(new DirectMessageOwnerTeamDouble().WithDirectTeam(team).Lookup());

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _messageOwnerTeam.Should().BeNull("the owner write faulted");
        _pairThreadsCreated.Should().Be(1);
        AssertTheUndoRemovedTheParticipantRowsThenTheMessage();
        _deletes.Last().Should().Be($"sprk_communicationthread:{DirectThread}",
            "the first send created the pair's thread, which now holds nothing; it is not left shared with the recipient");
        EnrichmentNeverRan();
    }

    [Fact]
    public async Task ReplyIntoAStrictPair_OwnedByAnotherTeam_WhileTheLookupResolvesTheDirectTeam_Is503_AndUndoesBeforeEnrichment()
    {
        ArrangeTheStrictPairReply();
        var team = ArrangeTheOwnerStepWorld();
        MessageOwnerReads(Guid.NewGuid()); // a team, but not the Direct team
        SenderReadsTheMessage(AccessRights.None);

        var act = () => ReplyIntoTheStrictPair(new DirectMessageOwnerTeamDouble().WithDirectTeam(team).Lookup());

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        AssertTheUndoRemovedTheParticipantRowsThenTheMessage_AndKeptTheThread();
        EnrichmentNeverRan();
    }

    [Theory]
    [InlineData("fault")]   // every lookup read faults
    [InlineData("refused")] // a user is homed in the Direct unit: the lookup refuses (bu_has_users)
    public async Task ReplyIntoAStrictPair_OwnedByTheDirectTeamsId_WhenTheLookupDoesNotResolve_Is503_AndUndoesBeforeEnrichment(string lookupState)
    {
        ArrangeTheStrictPairReply();
        var team = ArrangeTheOwnerStepWorld();
        MessageOwnerReads(team); // the owner is the Direct team's id, but the lookup cannot vouch for it now
        SenderReadsTheMessage(AccessRights.None);
        // The owner step's lookup resolves (a step whose lookup faults or refuses fails the send itself, before the recheck); the
        // recheck's own read of the lookup then faults or refuses: its verdict changed between the two reads.
        var stepLookup = new DirectMessageOwnerTeamDouble().WithDirectTeam(team).Lookup();
        var world = new DirectMessageOwnerTeamDouble().WithDirectTeam(team);
        if (lookupState == "fault")
            world.Faults = true;
        else
            world.WithUserInDirectUnit(Guid.NewGuid());

        var act = () => Service(resolver: null, ownerStep: OwnerStep(stepLookup), participantIndexer: ParticipantIndexer(), ownerTeam: world.Lookup())
            .SendAsync(MessageRequest() with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        AssertTheUndoRemovedTheParticipantRowsThenTheMessage_AndKeptTheThread();
        EnrichmentNeverRan();
    }

    [Fact]
    public async Task PairSendUndo_WhoseDeletesFault_StillAnswers503_AndLogsWhatIsLeftForCleanup()
    {
        _messageRow[RecipientColumn] = new EntityReference("systemuser", Other);
        ArrangeTheParticipantIndex();
        MessageOwnerReadsAsStored();
        ArrangeTheOwnerStepWorld();
        RecordDeletes(_ => new HttpRequestException("simulated 500 on delete"));
        SenderReadsTheMessage(AccessRights.None);

        var act = () => ReplyIntoTheStrictPair(DirectMessageOwnerTeamDouble.Unconfigured());

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        problem.StatusCode.Should().Be(503);
        _serviceLog.Entries.Should().Contain(e => e.Level == LogLevel.Error
            && e.Message.Contains("Participant row", StringComparison.Ordinal) && e.Message.Contains("manual cleanup", StringComparison.Ordinal));
        _serviceLog.Entries.Should().Contain(e => e.Level == LogLevel.Error
            && e.Message.Contains("sprk_communication row could not be deleted", StringComparison.Ordinal));
        EnrichmentNeverRan();
    }

    [Fact]
    public async Task PairSendUndo_WhoseParticipantReadAnswersNothing_StillAnswers503_AndLogsTheRowsAsLeftForCleanup()
    {
        ArrangeTheStrictPairReply();
        ArrangeTheOwnerStepWorld();
        // The undo's read of the message's participant rows (TopCount 500) answers no result at all.
        _entities
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationparticipant" && q.TopCount == 500), It.IsAny<CancellationToken>()))
            .ReturnsAsync((EntityCollection)null!);
        SenderReadsTheMessage(AccessRights.None);

        var act = () => ReplyIntoTheStrictPair(DirectMessageOwnerTeamDouble.Unconfigured());

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _serviceLog.Entries.Should().Contain(e => e.Level == LogLevel.Error
            && e.Message.Contains("participant rows of failed message", StringComparison.Ordinal)
            && e.Message.Contains("manual cleanup", StringComparison.Ordinal),
            "a read that answers nothing proves nothing was left: it is logged like a read fault");
        _deletes.Should().Contain($"sprk_communication:{MessageId}");
    }

    [Fact]
    public async Task RoutedPairSendThatFails_AnswersExactlyAsASendToAnUnknownAddressThatFails()
    {
        // NFR-01: a refused send to a real internal user must not tell the sender more than one to an address nobody holds.
        NoThreadStoredYet();
        ArrangeTheParticipantIndex();
        MessageOwnerReadsAsStored();
        RecordDeletes();
        NoOtherMessageIsInTheThread();
        ArrangeTheOwnerStepWorld();
        SenderReadsTheMessage(AccessRights.None);
        var lookup = DirectMessageOwnerTeamDouble.Unconfigured();

        var routed = (await FluentActions.Awaiting(() => RoutedPairSend(lookup)).Should().ThrowAsync<SdapProblemException>()).Which;
        var unknown = (await FluentActions.Awaiting(() =>
                Service(new StubStrategy(ThreadKeyResolution.CreateNew), Directory().Object, ownerStep: OwnerStep(lookup), ownerTeam: lookup)
                    .SendAsync(MessageTo("nobody@external.example"), Caller(), CancellationToken.None))
            .Should().ThrowAsync<SdapProblemException>()).Which;

        routed.StatusCode.Should().Be(unknown.StatusCode);
        routed.Code.Should().Be(unknown.Code);
        routed.Title.Should().Be(unknown.Title);
        routed.Detail.Should().Be(unknown.Detail);
        routed.Extensions!.Keys.Should().BeEquivalentTo(unknown.Extensions!.Keys, "only the correlation id, never who the recipient is");
    }

    // ── Must not fire ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ReplyIntoAStrictPair_MovedToTheDirectTeam_WhoseSenderCannotReadYet_IsSent_AndGrantsAgainAfterEnrichment()
    {
        ArrangeTheStrictPairReply();
        var team = ArrangeTheOwnerStepWorld();
        SenderReadsTheMessage(AccessRights.None);
        _enrichment
            .Setup(e => e.EnrichAsync(MessageId, It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(),
                It.IsAny<CancellationToken>()))
            .Callback(() => _sequence.Add("enrich"))
            .Returns(Task.CompletedTask);
        _directAccess
            .Setup(a => a.GrantMessageAccessAsync(MessageId, It.IsAny<ThreadAssignment>(), It.IsAny<CancellationToken>()))
            .Callback(() => _sequence.Add("grant"))
            .Returns(Task.CompletedTask);

        await ReplyIntoTheStrictPair(new DirectMessageOwnerTeamDouble().WithDirectTeam(team).Lookup());

        _deletes.Should().BeEmpty();
        _messageOwnerTeam.Should().Be(team);
        _serviceLog.Entries.Should().Contain(e => e.Level == LogLevel.Warning
            && e.Message.Contains("owned by the Direct message owner team", StringComparison.Ordinal));
        var owner = _sequence.IndexOf("owner");
        var enrich = _sequence.IndexOf("enrich");
        enrich.Should().BeGreaterThan(owner, "enrichment runs after the owner step and its recheck");
        _sequence.LastIndexOf("grant").Should().BeGreaterThan(enrich, "rows enrichment writes are granted after it");
    }

    [Fact]
    public async Task RoutedPairSend_WhoseSenderCanRead_IsSent_AskedOnce_AndEnriched()
    {
        NoThreadStoredYet();
        ArrangeTheParticipantIndex();
        RecordDeletes();
        var team = ArrangeTheOwnerStepWorld();
        SenderReadsTheMessage(AccessRights.Read);

        await RoutedPairSend(new DirectMessageOwnerTeamDouble().WithDirectTeam(team).Lookup());

        _deletes.Should().BeEmpty();
        _shares.Verify(
            s => s.GetPrincipalRightsOrUnknownAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()),
            Times.Once);
        _enrichment.Verify(
            e => e.EnrichAsync(MessageId, It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
