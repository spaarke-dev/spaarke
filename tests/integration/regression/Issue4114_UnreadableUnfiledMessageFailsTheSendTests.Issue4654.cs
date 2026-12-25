using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #4654, on the #4114 rig: a Message into a conversation filed under another record than the one it names must be readable by its
/// sender once it is filed. When it is not, the send fails and its files go with it.
/// </summary>
public partial class Issue4114_UnreadableUnfiledMessageFailsTheSendTests
{
    private static readonly Guid ThreadsMatter = Guid.Parse("4e4e4e4e-4444-4444-4444-444444444444");

    [Theory]
    [InlineData(false, 403)]
    [InlineData(true, 503)]
    public async Task SendMessage_IntoARecordThread_WhoseSenderCannotReadIt_RemovesItsFilesAndTheMessage_AndKeepsTheThread(
        bool notAnswered, int status)
    {
        _entities
            .Setup(e => e.RetrieveAsync(ThreadLookup, DirectThread, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(ThreadLookup, DirectThread)
            {
                ["sprk_threadtype"] = new OptionSetValue(100000000),
                ["sprk_regardingmatter"] = new EntityReference("sprk_matter", ThreadsMatter),
            });
        _shares
            .Setup(s => s.GetPrincipalRightsOrUnknownAsync(Sender, "sprk_communications", MessageId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(notAnswered ? null : (AccessRights?)AccessRights.None);
        var docId = await SeedAsync("Contract.pdf");

        var act = () => Service().SendAsync(
            MessageTo(OtherAddress) with
            {
                ThreadId = DirectThread,
                AttachmentDocumentIds = new[] { docId },
                Associations = new[] { new CommunicationAssociation { EntityType = "sprk_matter", EntityId = Matter } },
            },
            Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(status);
        _events.Where(e => e.Contains("delete:", StringComparison.Ordinal)).Should().Equal(
            $"delete:sprk_communicationattachment:{AttachmentRowId}",
            $"delete:sprk_document:{DocumentRowId}",
            $"spe-delete:{ArchiveDrive}:copy-1",
            $"delete:sprk_communication:{MessageId}");
        _arrivedReads.Should().BeEmpty("a failed send notifies nobody");
        _enrichment.Invocations.Should().BeEmpty("no later step runs for a failed send");
    }
}
