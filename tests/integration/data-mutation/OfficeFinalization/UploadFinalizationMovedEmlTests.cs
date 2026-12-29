// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeFinalization/**`
//   - Justification: word-add-in-r1 task 172, slice 2: the re-file pass may move an email's .eml before the finalization worker reads
//     it. The attachments are then still saved, and a file that cannot be read fails the job instead of ending "Completed" without them.

using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;
using S = Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization.UploadFinalizationSameNameAttachmentsTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization;

public class UploadFinalizationMovedEmlTests
{
    private const string SavedDrive = "b!drive";
    private const string MovedDrive = "b!archive";
    private const string MovedItem = "item-moved";
    private const int Completed = 2;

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
        world.JobUpdates.Should().NotContain(u => u.Stage == "Complete" || u.Stage == "AiAnalysisQueued" || u.Status == Completed);
    }

    [Theory(DisplayName = "Task 172 slice 2: a fault while the .eml is located or read is retried, never Completed without the attachments")]
    [InlineData("where it is")]
    [InlineData("its bytes")]
    [InlineData("its saved attachments")]
    public async Task AFaultWhileReadingTheEml_IsRetried(string read)
    {
        var world = Moved(readable: true);
        if (read == "its saved attachments")
        {
            world.Documents.Setup(d => d.GetDocumentsByParentAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("Test: Dataverse is busy."));
        }
        else if (read == "where it is")
        {
            world.Documents.Setup(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("Test: Dataverse is busy."));
        }
        else
        {
            world.Spe.Setup(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("Test: Graph is throttling."));
        }

        var outcome = await world.Worker.ProcessAsync(world.Message(world.Payload([S.SameName])), CancellationToken.None);

        outcome.IsSuccess.Should().BeFalse();
        outcome.Retryable.Should().BeTrue();
    }

    [Theory(DisplayName = "Task 172 slice 2: a pointer that is not the row's own is not followed")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AForgedPointer_IsNotRead(bool attachmentsOnly)
    {
        var world = Moved(readable: true);
        world.Pointers.Rows[("sprk_document", S.EmlDocumentId)]["sprk_graphitemidbound"] = "item-eml";

        var outcome = await world.Worker.ProcessAsync(
            world.Message(world.Payload([S.SameName], attachmentsOnly)), CancellationToken.None);

        world.Created.Should().BeEmpty();
        world.Spe.Verify(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        if (attachmentsOnly)
        {
            world.JobUpdates.Should().Contain(u => u.ErrorMessage != null && u.ErrorMessage.Contains(S.SameName), "the add is reported as incomplete");
        }
        else
        {
            outcome.IsSuccess.Should().BeFalse();
        }
    }

    [Fact(DisplayName = "Task 172 slice 2: an email deleted before the worker ran, row and file, is no failure")]
    public async Task ADeletedEmail_IsNoFailure()
    {
        var world = Moved(readable: false);
        world.Documents.Setup(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((DocumentEntity?)null);

        var outcome = await world.Worker.ProcessAsync(world.Message(world.Payload([S.SameName])), CancellationToken.None);

        outcome.IsSuccess.Should().BeTrue(outcome.ErrorMessage);
        world.Created.Should().BeEmpty();
    }

    [Fact(DisplayName = "Task 172 slice 2: an attachment an earlier attempt saved, moved along since, is not saved again")]
    public async Task AChildThatMovedAlong_IsNotCreatedAgain()
    {
        var world = Moved(readable: true);
        world.Documents.Setup(d => d.GetDocumentsByParentAsync(S.EmlDocumentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new DocumentEntity
            {
                Id = Guid.NewGuid().ToString(), Name = S.SameName, FileName = S.SameName, GraphDriveId = MovedDrive,
                GraphItemId = "item-moved-child", ParentDocumentId = S.EmlDocumentId.ToString(),
            }]);

        var outcome = await world.Worker.ProcessAsync(world.Message(world.Payload([S.SameName])), CancellationToken.None);

        outcome.IsSuccess.Should().BeTrue(outcome.ErrorMessage);
        world.Created.Should().BeEmpty();
    }

    [Fact(DisplayName = "Task 172 slice 2: a retry does not save again what the first attempt saved, when only the attachment moved")]
    public async Task ARetry_ChecksWhatIsAlreadySaved()
    {
        var world = new S.World(S.Attachment("a1", S.SameName, S.First));
        world.Documents.Setup(d => d.GetDocumentsByParentAsync(S.EmlDocumentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new DocumentEntity
            {
                Id = Guid.NewGuid().ToString(), Name = S.SameName, FileName = S.SameName, GraphDriveId = MovedDrive,
                GraphItemId = "item-moved-child", ParentDocumentId = S.EmlDocumentId.ToString(),
            }]);

        var outcome = await world.Worker.ProcessAsync(
            world.Message(world.Payload([S.SameName])) with { Attempt = 2 }, CancellationToken.None);

        outcome.IsSuccess.Should().BeTrue(outcome.ErrorMessage);
        world.Created.Should().BeEmpty();
    }

    [Fact(DisplayName = "Task 172 slice 2: a retry that cannot tell whether a same-named attachment is saved fails visibly")]
    public async Task AnUndecidedAttachment_FailsTheFirstSave()
    {
        var world = new S.World(S.Attachment("a1", S.SameName, S.First), S.Attachment("a2", S.SameName, S.Second));
        world.SeedOldRuleChild(S.SameName, S.First);
        world.UnreadableItems.Add("item-1");

        var outcome = await world.Worker.ProcessAsync(
            world.Message(world.Payload([S.SameName])) with { Attempt = 2 }, CancellationToken.None);

        outcome.IsSuccess.Should().BeFalse();
        outcome.Retryable.Should().BeTrue();
        world.JobUpdates.Should().NotContain(u => u.Status == Completed);
    }

    [Fact(DisplayName = "Task 172 slice 2: the retry ends: the job is recorded as Failed with the reason, and the email's own work is done once")]
    public async Task AMissingEml_OnTheLastAttempt_IsRecordedAsFailed()
    {
        var world = Moved(readable: false);
        var payload = JsonSerializer.SerializeToNode(world.Payload([S.SameName]))!.AsObject();
        payload["TriggerAiProcessing"] = true;
        var message = world.Message(JsonSerializer.SerializeToElement(payload));

        for (var attempt = 1; attempt < message.MaxAttempts; attempt++)
        {
            (await world.Worker.ProcessAsync(message with { Attempt = attempt }, CancellationToken.None)).Retryable.Should().BeTrue();
        }

        var outcome = await world.Worker.ProcessAsync(message with { Attempt = message.MaxAttempts }, CancellationToken.None);

        outcome.IsSuccess.Should().BeFalse();
        outcome.Retryable.Should().BeFalse("the message is then dead-lettered");
        world.JobUpdates[^1].Stage.Should().Be("Failed");
        world.JobUpdates[^1].ErrorMessage.Should().Contain("attachments were not saved");
        world.JobUpdates.Should().NotContain(u => u.Status == Completed);
        world.Jobs.Invocations.Count(i => i.Method.Name == "CreateEmailArtifactAsync").Should().Be(1);
        world.Submissions.Verify(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()), Times.Once);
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
                Id = S.EmlDocumentId.ToString(),
                Name = "Status.eml",
                GraphDriveId = MovedDrive,
                GraphItemId = MovedItem,
            });
        world.Spe.Setup(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string drive, string item, CancellationToken _) =>
                readable && (drive, item) == (MovedDrive, MovedItem) ? new MemoryStream(world.EmlBytes) : null);

        // The matter's container is the one the save chose.
        var matter = world.Pointers.Rows.Keys.Single(k => k.Item1 == "sprk_matter");
        world.Pointers.BusinessUnits[world.Pointers.Rows[matter].GetAttributeValue<EntityReference>("owningbusinessunit").Id] = (null, SavedDrive);
        var row = TestRecordContainerResolver.DocumentPointerWorld.Document(S.EmlDocumentId);
        row["ownerid"] = new EntityReference("team", Guid.Parse("17217217-0172-4172-8172-0000000000ee"));
        row["sprk_matter"] = new EntityReference("sprk_matter", matter.Item2);
        row["sprk_isemailarchive"] = true;
        row["sprk_graphitemidbound"] = MovedItem;
        world.Pointers.Rows[("sprk_document", S.EmlDocumentId)] = row;
        return world;
    }
}
