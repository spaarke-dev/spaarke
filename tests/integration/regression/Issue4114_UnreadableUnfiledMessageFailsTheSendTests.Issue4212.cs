using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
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
