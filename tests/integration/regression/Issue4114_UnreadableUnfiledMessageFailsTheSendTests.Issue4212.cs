using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// Regression for #4212, on the #4114 rig: a Message send filed under no record that names a ThreadId (or is routed to its pair's
/// thread) is read only through that thread. When the thread stamp faulted, the stamp was non-fatal and the send answered 200 with a
/// message nobody could read, naming a thread it was not in. Now that send fails with the 503 and the message is removed, the same as
/// #4114. A send filed under a record is still readable through the record, so its stamp fault stays non-fatal. (The pair-routed case
/// is pinned in <c>DirectMessageRecipientStampTests.WhenTheFilingFaultsAfterThePairThreadIsFound_TheSendFails_AndTheMessageIsRemoved</c>,
/// whose rig models the pair routing.)
/// </summary>
public partial class Issue4114_UnreadableUnfiledMessageFailsTheSendTests
{
    private void TheThreadStampFaults() =>
        _entities
            .Setup(e => e.UpdateAsync(
                "sprk_communication", MessageId,
                It.Is<Dictionary<string, object>>(d => d.ContainsKey(ThreadLookup)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("simulated Dataverse fault on the thread stamp"));

    [Fact]
    public async Task SendMessage_UnfiledSendNamingAThreadWhoseStampFails_Is503_AndDeletesTheMessageButNotTheThread()
    {
        TheThreadStampFaults();

        var act = () => Service().SendAsync(MessageTo(OtherAddress) with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(503);
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _entities.Verify(e => e.DeleteAsync("sprk_communication", MessageId, CancellationToken.None), Times.Once);
        _entities.Verify(e => e.DeleteAsync(ThreadLookup, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "the named thread is the conversation's, not this send's");
        _resolver.Invocations.Should().BeEmpty("a named thread is never re-resolved");
        _arrivedReads.Should().BeEmpty("a failed send notifies nobody");
    }

    /// <summary>
    /// #4318: the named thread is filed under a matter whose owner cannot be settled, so the join is refused. The send is still filed
    /// under nothing because its first read of the thread (which would have copied the matter) faulted.
    /// </summary>
    private RecordOwnershipResolverDouble TheThreadsRecordRefusesTheMessage(string refusalCode)
    {
        var reads = 0;
        _entities
            .Setup(e => e.RetrieveAsync(ThreadLookup, DirectThread, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(() => ++reads == 1
                ? Task.FromException<Entity>(new HttpRequestException("simulated fault on the first thread read"))
                : Task.FromResult(new Entity(ThreadLookup, DirectThread)
                {
                    ["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter),
                }));
        // The create, which names no record, gets its owner; the join, which would file the message under the matter, is refused.
        return new RecordOwnershipResolverDouble
        {
            TeamId = null,
            RefusalCode = refusalCode,
            AnswerFor = question => question.HasParent ? null : RecordOwnerResolution.Owned(RecordOwnershipResolverDouble.DefaultTeamId),
        };
    }

    /// <summary>#4318: a refusal every retry would get again has its own answer, one sentence for each, naming nothing; the undo is the 503's.</summary>
    [Theory]
    [InlineData(RecordOwnerRefusal.NoDefaultOwnerTeam)]
    [InlineData(RecordOwnerRefusal.NoOwnerSource)]
    [InlineData(RecordOwnerRefusal.DirectTeamUnusable)]
    public async Task SendMessage_UnfiledSendIntoAThreadThatRefusesIt_Is409ThreadRefused_NotTryAgain_AndIsUndoneInFull(string refusalCode)
    {
        var ownership = TheThreadsRecordRefusesTheMessage(refusalCode);
        var docId = await SeedAsync("Contract.pdf");

        var act = () => Service(ownership: ownership).SendAsync(
            MessageTo(OtherAddress) with { ThreadId = DirectThread, AttachmentDocumentIds = new[] { docId } }, Caller(), CancellationToken.None);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(409);
        problem.Code.Should().Be(CommunicationService.ThreadRefusedMessageCode);
        problem.Detail.Should().Be(
            "This conversation can't take the message, so it was not sent. Sending it again won't help. "
            + "Start a new conversation, or ask an administrator.");
        problem.Extensions!.Keys.Should().Equal("correlationId");
        _events.Should().EndWith(new[]
        {
            $"delete:sprk_communicationattachment:{AttachmentRowId}",
            $"delete:sprk_document:{DocumentRowId}",
            $"spe-delete:{ArchiveDrive}:copy-1",
            $"delete:sprk_communication:{MessageId}",
        });
        _arrivedReads.Should().BeEmpty("a failed send notifies nobody");
    }

    /// <summary>#4318: these say, or may say, that something could not be READ this time, so a retry may work and the 503 stays.</summary>
    [Theory]
    [InlineData(RecordOwnerRefusal.DirectTeamUnavailable)]
    [InlineData(RecordOwnerRefusal.ParentUndetermined)]
    [InlineData(RecordOwnerRefusal.RestrictedContentOwnerTeamUnresolved)]
    [InlineData(RecordOwnerRefusal.CommunicationFilingUnresolved)]
    public async Task SendMessage_UnfiledSendWhoseThreadStampCouldNotBeDecided_KeepsThe503(string refusalCode)
    {
        var ownership = TheThreadsRecordRefusesTheMessage(refusalCode);

        var act = () => Service(ownership: ownership).SendAsync(MessageTo(OtherAddress) with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(503);
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);
    }

    [Fact]
    public async Task SendMessage_IntoAThreadThatRefusesIt_WhoseMessageDeleteFails_IsStill409_AndLogsTheLeftoverAsAnError()
    {
        var ownership = TheThreadsRecordRefusesTheMessage(RecordOwnerRefusal.NoDefaultOwnerTeam);
        _failTheMessageDelete = true;

        var act = () => Service(ownership: ownership).SendAsync(MessageTo(OtherAddress) with { ThreadId = DirectThread }, Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.ThreadRefusedMessageCode);
        _log.Entries.Should().Contain(e =>
            e.Level == Microsoft.Extensions.Logging.LogLevel.Error && e.Message.Contains("could not be deleted", StringComparison.Ordinal));
    }

    /// <summary>#4504: files are stored side by side, so one that finishes after another failed must still reach the undo.</summary>
    [Fact]
    public async Task SendMessage_WhoseSecondFileIsStoredAfterTheFirstFailed_UndoesTheSecondToo()
    {
        ResolverJoinsNoThread(throws: false);
        var firstFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _uploads
            .Setup(u => u.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, string path, Stream _, CancellationToken _) =>
            {
                if (path.EndsWith("_First.pdf", StringComparison.Ordinal))
                {
                    firstFailed.SetResult();
                    throw new HttpRequestException("simulated fault on the first file's upload");
                }

                await firstFailed.Task;
                await Task.Delay(50);
                return new FileHandleDto(
                    Id: "copy-late", Name: path, ParentId: null, Size: 10,
                    CreatedDateTime: DateTimeOffset.UnixEpoch, LastModifiedDateTime: DateTimeOffset.UnixEpoch,
                    ETag: null, IsFolder: false, WebUrl: null);
            });
        var first = await SeedAsync("First.pdf");
        var second = await SeedAsync("Second.pdf");

        var act = () => Service().SendAsync(
            MessageTo(OtherAddress, ThirdAddress) with { AttachmentDocumentIds = new[] { first, second } }, Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _events.Should().Equal(
            "create:sprk_communication",
            "create:sprk_document",
            "create:sprk_communicationattachment",
            $"delete:sprk_communicationattachment:{AttachmentRowId}",
            $"delete:sprk_document:{DocumentRowId}",
            $"spe-delete:{ArchiveDrive}:copy-late",
            $"delete:sprk_communication:{MessageId}");
    }

    [Fact]
    public async Task SendMessage_FiledUnderARecordNamingAThreadWhoseStampFails_StillSucceeds_AndDeletesNothing()
    {
        TheThreadStampFaults();
        _messageRow["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter);

        var response = await Service().SendAsync(
            MessageTo(OtherAddress) with
            {
                ThreadId = DirectThread,
                Associations = new[] { new CommunicationAssociation { EntityType = "sprk_matter", EntityId = Matter } },
            },
            Caller(),
            CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        response.Status.Should().Be(CommunicationStatus.Send);
        _entities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
