using FluentAssertions;
using Moq;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Workers.Office.Messages;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization.UploadFinalizationSameNameAttachmentsTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization;

/// <summary>
/// spaarkeai-word-add-in-r1 task 145: the upload-finalization worker's attachments-only add compares a saved same-name child by
/// content only after verifying that child's stored-file pointer (round 72 rule,
/// <c>RecordContainerResolver.IsDocumentPointerContainerAllowedAsync</c>). A child whose pointer is not verified is never read;
/// the add then cannot tell whether that child saves the ticked file, so it creates nothing for that name and reports it not added.
/// </summary>
/// <remarks>The real worker over a real <c>.eml</c> and the real pointer check, with the fixture of
/// <see cref="UploadFinalizationSameNameAttachmentsTests"/>. A pointer is not verified when its item was uploaded by someone
/// other than the row's creator.</remarks>
[Trait("status", "task-145-word-add-in-r1")]
public class UploadFinalizationChildPointerCheckTests
{
    private const int Completed = 2;
    private const int Failed = 3;

    [Fact]
    public async Task Add_WhenTheSavedChildsPointerIsNotVerified_CreatesNothing_ReadsNoChildFile_AndReportsItNotAdded()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.SeedOldRuleChild(SameName, First);
        var childItem = world.Drive.ItemAt($"{EmlDocumentId:N}_{SameName}")!.Id;
        world.Pointers.Items[("b!drive", childItem)] = new SpeItemCreator(SameName, Guid.NewGuid().ToString("D"), null);

        await world.Worker.ProcessAsync(world.Message(AddOf(world, Hashed(Second))), CancellationToken.None);

        world.Created.Should().BeEmpty("whether the child saves this file is not known: never a second copy");
        world.Spe.Verify(s => s.DownloadFileAsync(It.IsAny<string>(), childItem, It.IsAny<CancellationToken>()), Times.Never,
            "a pointer that is not verified is never read app-only");
        var last = world.JobUpdates.Last();
        last.Status.Should().Be(Failed);
        last.Stage.Should().Be(EmailAttachmentAddPlanner.AttachmentsIncompletePhase);
        last.ErrorMessage.Should().Contain(SameName);
    }

    [Fact]
    public async Task Add_WhenTheSavedChildsPointerIsVerified_ReadsItAndCreatesTheOtherFile()
    {
        // Must-not-fire control: a verified pointer is read and compared, as before.
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.SeedOldRuleChild(SameName, First);
        var childItem = world.Drive.ItemAt($"{EmlDocumentId:N}_{SameName}")!.Id;

        await world.Worker.ProcessAsync(world.Message(AddOf(world, Hashed(Second))), CancellationToken.None);

        world.Spe.Verify(s => s.DownloadFileAsync(It.IsAny<string>(), childItem, It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        var created = world.Created.Should().ContainSingle().Subject;
        world.Drive.BytesOf(created.FilePointer!.ItemId).Should().Equal(Second);
        world.JobUpdates.Last().Should().Be((Completed, EmailAttachmentAddPlanner.AttachmentsAddedPhase, (string?)null));
    }

    private static System.Text.Json.JsonElement AddOf(World world, List<SelectedAttachmentPayload> picks) =>
        world.Payload(new List<string> { SameName }, attachmentsOnly: true, selectedAttachments: picks);

    private static List<SelectedAttachmentPayload> Hashed(byte[] bytes) =>
        new() { new SelectedAttachmentPayload { FileName = SameName, ContentSha256 = EmlMimeParts.Sha256Hex(bytes) } };
}
