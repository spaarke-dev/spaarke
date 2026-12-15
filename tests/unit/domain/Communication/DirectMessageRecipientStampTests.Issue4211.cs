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
            .Setup(s => s.GetPrincipalRightsAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(rights);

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
            .Setup(s => s.GetPrincipalRightsAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()))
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

    // ── Must not fire ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ReplyIntoAStrictPair_WhoseSenderCannotReadYet_IsSent_AndLeftToTheOwnerStepsRepair()
    {
        // The default thread: owned by the sender, shared with Read to the other party. The message carries the pair.
        _messageRow[RecipientColumn] = new EntityReference("systemuser", Other);
        SenderReadsTheMessage(AccessRights.None);

        await ReplyIntoTheThread();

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
