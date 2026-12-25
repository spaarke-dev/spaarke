using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// Regression for #4211, on the #4114 rig (same send pipeline, same undo): a sender-only Message send (filed under no record, not
/// routed to its pair) gets a new Direct thread, and one grant, to the sender, is the only thing that lets anyone read the message.
/// That grant logs and swallows its faults, and nothing repairs it later (the owner step and the share job act only on a message with
/// two participants), so the send answered 200 with a message nobody could read. Now the send asks Dataverse whether the sender can
/// read the message; when not (or when that cannot be answered), the send fails with the 503 and removes the message and its now-empty
/// thread.
/// </summary>
public partial class Issue4114_UnreadableUnfiledMessageFailsTheSendTests
{
    private void ResolverCreatesTheSendersThread() =>
        _resolver
            .Setup(r => r.ResolveAndAssignAsync(It.IsAny<ThreadResolutionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ThreadAssignment.Direct(DirectThread));

    private void SenderRights(AccessRights rights) =>
        _shares
            .Setup(s => s.GetPrincipalRightsOrUnknownAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AccessRights?)rights);

    private void ThreadHoldsNoOtherMessage() =>
        _entities
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());

    private void ThreadHoldsAnotherMessage() =>
        _entities
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_communication"
                    && q.Criteria.Conditions.Any(c => c.AttributeName == ThreadLookup && c.Values.Contains(DirectThread))),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity> { new("sprk_communication", Guid.NewGuid()) }));

    /// <summary>The named thread is a Direct thread (sprk_threadtype Direct) carrying no record, as the sender's own thread is.</summary>
    private void NamedThreadIsDirect() =>
        _entities
            .Setup(e => e.RetrieveAsync(ThreadLookup, DirectThread, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(ThreadLookup, DirectThread) { ["sprk_threadtype"] = new OptionSetValue(100000001) });

    // ── Must fire ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SendMessage_SenderOnlySendWhoseSenderCannotReadTheMessage_Is503_DeletesTheMessageThenItsThread_AndNotifiesNobody()
    {
        ResolverCreatesTheSendersThread();
        SenderRights(AccessRights.None); // the grant to the sender faulted and was swallowed
        ThreadHoldsNoOtherMessage();

        var act = () => Service().SendAsync(MessageTo(OtherAddress, ThirdAddress), Caller(), CancellationToken.None);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(503);
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _events.Should().Equal(
            "create:sprk_communication", "grant",
            $"delete:sprk_communication:{MessageId}", $"delete:{ThreadLookup}:{DirectThread}");
        _arrivedReads.Should().BeEmpty("a failed send notifies nobody");
        _enrichment.Invocations.Should().BeEmpty("no later step runs for a failed send");
        _log.Entries.Should().Contain(e => e.Message.Contains(CommunicationService.UnreadableMessageFailedEventCode, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SendMessage_SenderOnlySendWhoseReadCheckFaults_FailsClosed_Is503_AndDeletesTheMessage()
    {
        ResolverCreatesTheSendersThread();
        _shares
            .Setup(s => s.GetPrincipalRightsOrUnknownAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("simulated Dataverse fault on the rights read"));

        var act = () => Service().SendAsync(MessageTo(OtherAddress, ThirdAddress), Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task SendMessage_SenderOnlySendWhoseSenderCannotRead_KeepsAThreadThatHoldsAnotherMessage()
    {
        ResolverCreatesTheSendersThread();
        SenderRights(AccessRights.None);
        ThreadHoldsAnotherMessage();

        var act = () => Service().SendAsync(MessageTo(OtherAddress, ThirdAddress), Caller(), CancellationToken.None);

        await act.Should().ThrowAsync<SdapProblemException>();
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
        _entities.Verify(e => e.DeleteAsync(ThreadLookup, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendMessage_SenderOnlySendWhoseMessageCannotBeDeleted_IsStill503_AndKeepsTheThreadThatStillHoldsIt()
    {
        ResolverCreatesTheSendersThread();
        SenderRights(AccessRights.None);
        _failTheMessageDelete = true;

        var act = () => Service().SendAsync(MessageTo(OtherAddress, ThirdAddress), Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _entities.Verify(e => e.DeleteAsync(ThreadLookup, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "the message the delete left behind is still filed into the thread");
    }

    [Fact]
    public async Task SendMessage_SenderOnlySendWhoseThreadEmptinessReadFaults_IsStill503_KeepsTheThread_AndLogsAWarning()
    {
        ResolverCreatesTheSendersThread();
        SenderRights(AccessRights.None);
        _entities
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("simulated Dataverse fault on the thread's message read"));

        var act = () => Service().SendAsync(MessageTo(OtherAddress, ThirdAddress), Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
        _entities.Verify(e => e.DeleteAsync(ThreadLookup, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _log.Entries.Should().Contain(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && e.Message.Contains(DirectThread.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task SendMessage_UnfiledReplyIntoADirectThreadThatIsNotAPair_WhoseSenderCannotReadIt_Is503_AndKeepsTheThread()
    {
        // The review's F1: a reply named by ThreadId into a thread with no two-participant pair (e.g. the sender's own thread)
        // has no later repair either, so it gets the same check. The thread is the conversation's, so it is never deleted.
        NamedThreadIsDirect();
        SenderRights(AccessRights.None);

        var act = () => Service().SendAsync(MessageTo(OtherAddress) with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
        _entities.Verify(e => e.DeleteAsync(ThreadLookup, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendMessage_UnfiledReplyIntoAThreadWhoseJoinGrantsNobody_WhoseSenderCannotReadIt_Is503_AndKeepsTheThread()
    {
        // uac-r2 pass 3: an untyped thread (or a record thread whose typed regarding was cleared) joins with NoGrant.
        _entities
            .Setup(e => e.RetrieveAsync(ThreadLookup, DirectThread, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(ThreadLookup, DirectThread));
        SenderRights(AccessRights.None);

        var act = () => Service().SendAsync(MessageTo(OtherAddress) with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
        _entities.Verify(e => e.DeleteAsync(ThreadLookup, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>A thread that is anchored, between the message's create and its join, to something that owns nothing filed under it
    /// (a contact, an account, an organization) leaves the reply filed under no record, so its sender is checked like any other's.</summary>
    [Theory]
    [InlineData("sprk_regardingperson", "contact")]
    [InlineData("sprk_regardingaccount", "account")]
    [InlineData("sprk_regardingorganization", "sprk_organization")]
    public async Task SendMessage_UnfiledReplyIntoAThreadAnchoredToAPartySinceItsCreate_WhoseSenderCannotReadIt_Is503_AndKeepsTheThread(string lookup, string target)
    {
        NamedThreadIsAnchoredAfterTheCreateTo(lookup, target);
        SenderRights(AccessRights.None);

        var act = () => Service().SendAsync(MessageTo(OtherAddress) with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
        _entities.Verify(e => e.DeleteAsync(ThreadLookup, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _enrichment.Invocations.Should().BeEmpty();
    }

    /// <summary>The named thread names nothing until the message is created, and <paramref name="lookup"/> from then on.</summary>
    private void NamedThreadIsAnchoredAfterTheCreateTo(string lookup, string target) =>
        _entities
            .Setup(e => e.RetrieveAsync(ThreadLookup, DirectThread, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var thread = new Entity(ThreadLookup, DirectThread) { ["sprk_threadtype"] = new OptionSetValue(100000000) };
                if (_events.Contains("create:sprk_communication"))
                    thread[lookup] = new EntityReference(target, Guid.NewGuid());
                return thread;
            });

    // ── Must not fire ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SendMessage_UnfiledReplyIntoADirectThreadWhoseSenderCanReadIt_Is200_AndDeletesNothing()
    {
        NamedThreadIsDirect();
        SenderRights(AccessRights.Read);

        var response = await Service().SendAsync(
            MessageTo(OtherAddress) with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        _entities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendMessage_SenderOnlySendWhoseSenderCanRead_Is200_AndDeletesNothing()
    {
        ResolverCreatesTheSendersThread();
        SenderRights(AccessRights.Read);

        var response = await Service().SendAsync(MessageTo(OtherAddress, ThirdAddress), Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        response.Status.Should().Be(CommunicationStatus.Send);
        _entities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
