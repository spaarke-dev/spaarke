using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// Regression for #4211 (owner option 1, 2026-12-15), on the #4114 rig with the REAL materializer and the REAL participant indexer:
/// a send routed to its pair's Direct thread that carries an attachment, whose sender cannot read the message after the owner step,
/// fails with the 503 BEFORE enrichment and before <c>communication-arrived</c>, and its undo removes, in order, what it stored: the
/// attachment's link row, its document and its SPE item; then the participant rows (deleting the message would only unlink them); then
/// the message; then the pair's thread, which the first send created and which now holds nothing.
/// </summary>
public partial class Issue4114_UnreadableUnfiledMessageFailsTheSendTests
{
    private const int ThreadTypeDirect = 100000001;
    private readonly Dictionary<Guid, Entity> _participantRows = new();

    /// <summary>The pair's Direct thread as find-or-create stores it: owned by the caller, shared with Read to the other party.</summary>
    private void PairThreadAsStored()
    {
        Entity threadRow = null!;
        List<DataversePrincipalAccess> threadShares = new();
        _directAccess
            .Setup(d => d.FindOrCreateDirectThreadAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid caller, Guid other, CancellationToken _) =>
            {
                threadRow = new Entity(ThreadLookup, DirectThread)
                {
                    ["sprk_threadtype"] = new OptionSetValue(ThreadTypeDirect),
                    ["sprk_privacystate"] = new OptionSetValue(100000000),
                    ["ownerid"] = new EntityReference("systemuser", caller),
                };
                threadShares = new() { new(DataversePrincipalRef.User(other), 1, DateTimeOffset.UtcNow) };
                return DirectThread;
            });
        _entities
            .Setup(e => e.RetrieveAsync(ThreadLookup, DirectThread, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => threadRow);
        _shares
            .Setup(s => s.GetPrincipalAccessOrThrowAsync(ThreadLookup, DirectThread, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => threadShares.ToList());
        _shares
            .Setup(s => s.GetPrincipalAccessAsync(ThreadLookup, DirectThread, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => threadShares.ToList());
    }

    /// <summary>The participant index as stored: each row the indexer creates gets its own id; reads by a lookup answer them.</summary>
    private void ParticipantIndexAsStored()
    {
        _entities
            .Setup(e => e.CreateAsync(It.Is<Entity>(x => x.LogicalName == "sprk_communicationparticipant"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity entity, CancellationToken _) =>
            {
                var id = Guid.NewGuid();
                var stored = new Entity("sprk_communicationparticipant", id);
                foreach (var attribute in entity.Attributes)
                    stored[attribute.Key] = attribute.Value;
                _participantRows[id] = stored;
                _events.Add("create:sprk_communicationparticipant");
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
    }

    private CommunicationParticipantIndexer ParticipantIndexer() => new(
        Mock.Of<ICommunicationDataverseService>(),
        _entities.Object,
        new RecordOwnershipResolverDouble(),
        NullLogger<CommunicationParticipantIndexer>.Instance);

    [Fact]
    public async Task SendMessage_RoutedPairSendWithAnAttachmentWhoseSenderCannotRead_Is503BeforeEnrichment_AndUndoesAttachmentThenParticipantsThenMessageThenThread()
    {
        PairThreadAsStored();
        ParticipantIndexAsStored();
        ThreadHoldsNoOtherMessage(); // the first send to this pair: its new thread holds nothing else
        SenderRights(AccessRights.None); // the join's grant to the sender faulted and was swallowed; no Direct team owns it
        var docId = await SeedAsync("Contract.pdf");

        var act = () => Service(ParticipantIndexer()).SendAsync(
            MessageTo(OtherAddress) with { AttachmentDocumentIds = new[] { docId } }, Caller(), CancellationToken.None);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(503);
        problem.Code.Should().Be(CommunicationService.MessageNotSavedCode);

        _participantRows.Should().NotBeEmpty("the send wrote its participant index before the recheck");
        var deletes = _events.Where(e => e.StartsWith("delete:", StringComparison.Ordinal) || e.StartsWith("spe-delete:", StringComparison.Ordinal)).ToList();
        deletes.Should().Equal(
            new[]
            {
                $"delete:sprk_communicationattachment:{AttachmentRowId}", // the link row first ...
                $"delete:sprk_document:{DocumentRowId}",                  // ... then the document ...
                $"spe-delete:{ArchiveDrive}:copy-1",                      // ... then the bytes no row points at any more ...
            }
            .Concat(_participantRows.Keys.Select(id => $"delete:sprk_communicationparticipant:{id}")) // ... then the participant rows ...
            .Concat(new[]
            {
                $"delete:sprk_communication:{MessageId}",                 // ... then the message ...
                $"delete:{ThreadLookup}:{DirectThread}",                  // ... then its pair's thread, now empty
            }));
        _events.IndexOf("grant").Should().BeGreaterThan(_events.IndexOf("create:sprk_communicationattachment"),
            "the attachment rows exist before the join's grant");
        _enrichment.Invocations.Should().BeEmpty("the recheck runs before enrichment: no Decision Record or signal job was queued");
        _arrivedReads.Should().BeEmpty("a failed send notifies nobody");
        _log.Entries.Should().Contain(e => e.Message.Contains(CommunicationService.UnreadableMessageFailedEventCode, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SendMessage_RoutedPairSendWhoseSenderCannotRead_IntoAPairThreadThatHoldsOtherMessages_Is503_AndKeepsTheThread()
    {
        PairThreadAsStored();
        ParticipantIndexAsStored();
        ThreadHoldsAnotherMessage(); // the pair's conversation already has messages
        SenderRights(AccessRights.None);

        var act = () => Service(ParticipantIndexer()).SendAsync(MessageTo(OtherAddress), Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _events.Should().Contain($"delete:sprk_communication:{MessageId}");
        _events.Should().NotContain($"delete:{ThreadLookup}:{DirectThread}", "a pair conversation that has messages is never removed");
        _enrichment.Invocations.Should().BeEmpty();
    }
}
