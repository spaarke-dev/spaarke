// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeFinalization/**`
//   - Justification: word-add-in-r1 task 172, slice 2: the re-file pass may move an email's .eml before the finalization worker reads
//     it. The attachments are then still saved, and a file that cannot be read fails the job instead of ending "Completed" without them.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Xunit;
using S = Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization.UploadFinalizationSameNameAttachmentsTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization;

public class UploadFinalizationMovedEmlTests
{
    private const string SavedDrive = "b!drive";
    private const string MovedDrive = "b!archive";
    private const string MovedItem = "item-moved";

    [Theory(DisplayName = "Task 172 slice 2: an .eml that moved before the worker read it still gives its attachments, stored where the save chose")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMovedEml_IsReadWhereItIsNow(bool attachmentsOnly)
    {
        var world = Moved(readable: true);

        var outcome = await world.Worker.ProcessAsync(
            world.Message(world.Payload([S.SameName], attachmentsOnly)), CancellationToken.None);

        outcome.IsSuccess.Should().BeTrue(outcome.ErrorMessage);
        world.Created.Should().ContainSingle().Which.ContainerId.Should().Be(SavedDrive);
        world.Spe.Verify(s => s.DownloadFileAsync(MovedDrive, MovedItem, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "Task 172 slice 2: a first save whose .eml cannot be found fails and is retried, never Completed without its attachments")]
    public async Task AMissingEml_FailsTheFirstSave()
    {
        var world = Moved(readable: false);

        var outcome = await world.Worker.ProcessAsync(world.Message(world.Payload([S.SameName])), CancellationToken.None);

        outcome.IsSuccess.Should().BeFalse();
        outcome.Retryable.Should().BeTrue();
        world.Created.Should().BeEmpty();
        world.JobUpdates.Should().NotContain(u => u.Stage == "Completed");
    }

    [Fact(DisplayName = "Task 172 slice 2: the retry ends: the last attempt records the job as Failed, with the reason")]
    public async Task AMissingEml_OnTheLastAttempt_IsRecordedAsFailed()
    {
        var world = Moved(readable: false);
        var first = world.Message(world.Payload([S.SameName]));

        var outcome = await world.Worker.ProcessAsync(first with { Attempt = first.MaxAttempts }, CancellationToken.None);

        outcome.IsSuccess.Should().BeFalse();
        outcome.Retryable.Should().BeFalse("the message is then dead-lettered");
        world.JobUpdates.Should().Contain(u => u.Stage == "Failed" && u.ErrorMessage!.Contains("attachments were not saved"));
    }

    [Fact(DisplayName = "Task 172 slice 2: when the record became secure meanwhile, no attachment is stored in the container the save chose")]
    public async Task AnEmlThatMovedIntoASecureContainer_GivesNoAttachmentInTheOldOne()
    {
        var world = Moved(readable: true);
        var matter = world.Pointers.Rows.Single(r => r.Key.Item1 == "sprk_matter");
        matter.Value["sprk_issecure"] = true;
        matter.Value["sprk_containerid"] = MovedDrive;
        world.Pointers.SecureClaims[MovedDrive] = matter.Key;

        var outcome = await world.Worker.ProcessAsync(world.Message(world.Payload([S.SameName])), CancellationToken.None);

        outcome.IsSuccess.Should().BeFalse();
        world.Created.Should().BeEmpty();
        world.Drive.Paths.Should().BeEmpty();
    }

    private static S.World Moved(bool readable)
    {
        var world = new S.World(S.Attachment("a1", S.SameName, S.First));
        world.Documents.Setup(d => d.GetDocumentAsync(S.EmlDocumentId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity
            {
                Id = S.EmlDocumentId.ToString(), Name = "Status.eml", GraphDriveId = MovedDrive, GraphItemId = MovedItem,
            });
        world.Spe.Setup(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string drive, string item, CancellationToken _) =>
                readable && (drive, item) == (MovedDrive, MovedItem) ? new MemoryStream(world.EmlBytes) : null);

        // The matter's container is the one the save chose.
        var matter = world.Pointers.Rows.Keys.Single(k => k.Item1 == "sprk_matter");
        world.Pointers.BusinessUnits[world.Pointers.Rows[matter].GetAttributeValue<EntityReference>("owningbusinessunit").Id] = (null, SavedDrive);
        world.Pointers.Rows[("sprk_document", S.EmlDocumentId)] = new Entity("sprk_document", S.EmlDocumentId)
        {
            ["sprk_matter"] = new EntityReference("sprk_matter", matter.Item2),
            ["sprk_isemailarchive"] = true,
        };
        return world;
    }
}
