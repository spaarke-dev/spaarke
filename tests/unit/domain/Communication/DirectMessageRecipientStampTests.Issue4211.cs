using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Threads;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// #4211 on the production composition: the Direct message owner step is composed (as <c>CommunicationModule</c> always does), so
/// every Direct join hands back an owner join. The check must still run for a sender-only send (never a pair) and for a reply into a
/// Direct thread that is not a strict pair; a strict pair is left to the owner step and the share job, which repair it.
/// (uac-r2 review of PR #4314, F1/F3: the first version gated the check on "no owner join", which never holds in production.)
/// </summary>
public partial class DirectMessageRecipientStampTests
{
    private DirectMessageOwnerStep ComposedOwnerStep() =>
        OwnerStep(new DirectMessageOwnerTeamDouble().WithDirectTeam(Guid.NewGuid()).Lookup());

    private void SenderReadsTheMessage(AccessRights rights) =>
        _shares
            .Setup(s => s.GetPrincipalRightsOrUnknownAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AccessRights?)rights);

    private void NoOtherMessageIsInTheThread() =>
        _entities
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());

    private Task SenderOnlySend() =>
        Service(new StubStrategy(ThreadKeyResolution.CreateNew), ownerStep: ComposedOwnerStep())
            .SendAsync(MessageRequest(), Caller(), CancellationToken.None);

    private Task ReplyIntoTheThread() =>
        Service(resolver: null, ownerStep: ComposedOwnerStep())
            .SendAsync(MessageRequest() with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

    // ── Must fire ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SenderOnlySend_WithTheOwnerStepComposed_WhoseSenderCannotRead_Is503_AndDeletesTheMessageThenItsNewThread()
    {
        SenderReadsTheMessage(AccessRights.None);
        NoOtherMessageIsInTheThread();

        var act = SenderOnlySend;

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
        _entities.Verify(e => e.DeleteAsync("sprk_communicationthread", DirectThread, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task SenderOnlySend_WithTheOwnerStepComposed_WhoseReadCheckFaults_FailsClosed_Is503()
    {
        _shares
            .Setup(s => s.GetPrincipalRightsOrUnknownAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("simulated 429 on the rights read"));
        NoOtherMessageIsInTheThread();

        var act = SenderOnlySend;

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task SenderOnlySend_WhoseThreadEmptinessReadAnswersNothing_KeepsTheThread()
    {
        // uac-r2 K2: a read that answers nothing does not prove the thread empty.
        SenderReadsTheMessage(AccessRights.None);
        _entities
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((EntityCollection)null!);

        var act = SenderOnlySend;

        await act.Should().ThrowAsync<SdapProblemException>();
        _entities.Verify(e => e.DeleteAsync("sprk_communicationthread", It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReplyIntoADirectThreadThatIsNotAPair_WithTheOwnerStepComposed_WhoseSenderCannotRead_Is503_AndKeepsTheThread()
    {
        _threadShares = new(); // the sender's own thread: shared to nobody, so no recipient is stamped
        SenderReadsTheMessage(AccessRights.None);

        var act = ReplyIntoTheThread;

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
        _entities.Verify(e => e.DeleteAsync("sprk_communicationthread", It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SenderOnlySend_WhoseRightsReadGivesNoAccessAnswer_IsUnknown_Is503_AndLogsItCouldNotBeChecked()
    {
        // A 403 that is not an access answer (e.g. the application user lacks prvActOnBehalfOfAnotherUser) reads as null.
        _shares
            .Setup(s => s.GetPrincipalRightsOrUnknownAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AccessRights?)null);
        NoOtherMessageIsInTheThread();

        var act = SenderOnlySend;

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _serviceLog.Entries.Should().Contain(e => e.Message.Contains("could not be checked", StringComparison.Ordinal));
        _shares.Verify(
            s => s.GetPrincipalRightsOrUnknownAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()),
            Times.Once, "an unanswered question is not re-asked");
    }

    [Fact]
    public async Task SenderOnlySend_WhoseSenderStaysWithoutAccess_IsAskedThreeTimes_ThenIs503()
    {
        SenderReadsTheMessage(AccessRights.None);
        NoOtherMessageIsInTheThread();

        var act = SenderOnlySend;

        await act.Should().ThrowAsync<SdapProblemException>();
        _shares.Verify(
            s => s.GetPrincipalRightsOrUnknownAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()),
            Times.Exactly(3), "a no-access answer is asked again twice, on the probe's not-found schedule");
    }

    /// <summary>A message with no pair is read by the people its join read. When they could not be read, the send fails though its
    /// sender can read the row (an administrator can read every row).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASendWhoseReadersCouldNotBeRead_Is503_ThoughItsSenderCanReadTheMessage(bool senderOnly)
    {
        SenderReadsTheMessage(AccessRights.Read);
        NoOtherMessageIsInTheThread();
        _joinReaders = null;
        if (!senderOnly)
            _threadShares = new() { UserShare(Other, ReadMask), UserShare(Third, ReadMask) };

        Func<Task> act = senderOnly ? SenderOnlySend : ReplyIntoTheThread;

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(503);
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        problem.Detail.Should().Be("The message could not be saved, so it was not sent. Try again.");
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
        _enrichment.Invocations.Should().BeEmpty("no later step runs for a failed send");
        _serviceLog.Entries.Should().Contain(e => e.Message.Contains("the people who read it could not be read", StringComparison.Ordinal));
    }

    /// <summary>A reply into a thread that gives its messages no reader is refused for good, not "Try again": the thread has no type, or is
    /// no longer there. That its sender can read the row (an administrator), or that the row names a pair, changes nothing.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task AReplyIntoAThreadThatGivesNobodyRead_Is409ThreadRefused_AndIsUndone(bool threadGone, bool namesAPair)
    {
        SenderReadsTheMessage(AccessRights.Read);
        NoOtherMessageIsInTheThread();
        _threadRow.Attributes.Remove("sprk_threadtype");
        if (threadGone)
            _threadRow = null!;
        if (namesAPair)
            _messageRow["sprk_directrecipient"] = new EntityReference("systemuser", Other);

        var act = ReplyIntoTheThread;

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(409);
        problem.Code.Should().Be(CommunicationService.ThreadRefusedMessageCode);
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
        _entities.Verify(e => e.DeleteAsync("sprk_communicationthread", It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _enrichment.Invocations.Should().BeEmpty("no later step runs for a failed send");
    }

    // ── Must not fire ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ReplyIntoAThreadOfThree_WhoseReadersWereRead_IsSent()
    {
        SenderReadsTheMessage(AccessRights.Read);
        _threadShares = new() { UserShare(Other, ReadMask), UserShare(Third, ReadMask) };
        _joinReaders = [Sender, Other, Third];

        await ReplyIntoTheThread();

        _entities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _enrichment.Invocations.Should().NotBeEmpty();
    }

    [Fact]
    public async Task SenderOnlySend_WhoseNewRowFirstAnswersNotFound_ThenRead_IsSent_AndDeletesNothing()
    {
        // uac-r2 pass 2: Dataverse answers a just-created row with a 404 (no access) until it replicates.
        _shares
            .SetupSequence(s => s.GetPrincipalRightsOrUnknownAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AccessRights?)AccessRights.None)
            .ReturnsAsync((AccessRights?)AccessRights.Read);

        await SenderOnlySend();

        _entities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SenderOnlySend_WithTheOwnerStepComposed_WhoseSenderCanRead_IsSent_AndDeletesNothing()
    {
        SenderReadsTheMessage(AccessRights.Read);

        await SenderOnlySend();

        _entities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
