using FluentAssertions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Workers.Office.Messages;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization.UploadFinalizationSameNameAttachmentsTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization;

/// <summary>
/// spaarkeai-word-add-in-r1 task 145, review fixes S1, S2, S3, S6 and S8 in the upload-finalization worker: an add of a
/// same-name attachment that was not created is reported not added (the name check cannot see it, because a child of that name
/// exists); a saved attachment whose bytes cannot be read is never answered with a second copy; two identical files count by
/// content; a name present once among the saved parts keeps today's stored path; an add never writes over a saved child's file.
/// </summary>
/// <remarks>The real worker over a real <c>.eml</c> (the save's builder, the worker's converter), with the fixture of
/// <see cref="UploadFinalizationSameNameAttachmentsTests"/>. The job's last row update is the outcome the pane reads.</remarks>
[Trait("status", "task-145-word-add-in-r1")]
public class UploadFinalizationSameNameReviewFixTests
{
    private const string EmlItemId = "item-eml";
    private const int Completed = 2;
    private const int Failed = 3;

    // ── S1: an add that did not create a repeated-name attachment never ends "AttachmentsAdded" ────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Add_WhenTheEmlCannotBeRead_ReportsTheRepeatedNameNotAdded(bool readThrows)
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.SeedOldRuleChild(SameName, First);
        var read = world.Spe.Setup(s => s.DownloadFileAsync(It.IsAny<string>(), EmlItemId, It.IsAny<CancellationToken>()));
        if (readThrows)
            read.ThrowsAsync(new IOException("Test: SPE read failed."));
        else
            read.ReturnsAsync((Stream?)null);

        await world.Worker.ProcessAsync(world.Message(AddOf(world, Hashed(Second))), CancellationToken.None);

        world.Created.Should().BeEmpty();
        ShouldEndNotAdded(world, SameName);
    }

    [Fact]
    public async Task Add_WhoseRepeatedNameCreateFails_WhenTheUploadDisposesTheStream_EndsAttachmentsIncomplete()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.SeedOldRuleChild(SameName, First);
        DisposeEveryUploadedStream(world);
        world.Documents
            .Setup(d => d.CreateDocumentAsync(It.IsAny<CreateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Test: Dataverse refused the child create."));

        await world.Worker.ProcessAsync(world.Message(AddOf(world, Hashed(Second))), CancellationToken.None);

        ShouldEndNotAdded(world, SameName);
    }

    [Fact]
    public async Task Add_WhenTheUploadDisposesTheStream_CreatesTheOtherFile_AndEndsAttachmentsAdded()
    {
        // Must-not-fire control: the outcome is decided from what the run did, never by re-reading a stream after its upload.
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.SeedOldRuleChild(SameName, First);
        DisposeEveryUploadedStream(world);

        await world.Worker.ProcessAsync(world.Message(AddOf(world, Hashed(Second))), CancellationToken.None);

        var created = world.Created.Should().ContainSingle().Subject;
        world.Drive.BytesOf(created.FilePointer!.ItemId).Should().Equal(Second);
        world.JobUpdates.Last().Should().Be((Completed, EmailAttachmentAddPlanner.AttachmentsAddedPhase, (string?)null));
    }

    [Fact]
    public async Task Add_OfAHashNoStoredPartHas_ReportsItNotAdded()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.SeedOldRuleChild(SameName, First);

        await world.Worker.ProcessAsync(world.Message(AddOf(world, Hashed(Bytes(77)))), CancellationToken.None);

        world.Created.Should().BeEmpty("a pick no stored part matches is never guessed");
        ShouldEndNotAdded(world, SameName);
    }

    // ── S3: a saved attachment that cannot be read is never answered with a second copy ────────────────────────────────

    [Fact]
    public async Task Add_WhenTheSavedChildCannotBeRead_CreatesNothing_AndReportsItNotAdded()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.SeedOldRuleChild(SameName, First);
        var oldItem = world.Drive.ItemAt($"{EmlDocumentId:N}_{SameName}")!.Id;
        world.UnreadableItems.Add(oldItem);

        await world.Worker.ProcessAsync(world.Message(AddOf(world, Hashed(Second))), CancellationToken.None);

        world.Created.Should().BeEmpty("the unreadable child may hold this very file: a copy could leave the other unaddable");
        world.UnreadableItems.Clear();
        world.Drive.BytesOf(oldItem).Should().Equal(First, "the saved child's file is untouched");
        ShouldEndNotAdded(world, SameName);
    }

    // ── S2: two identical files count by content ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Add_OfTwoIdenticalFiles_OneSaved_AddsTheSecond_AndThenNothingMore()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, First));
        world.SeedOldRuleChild(SameName, First);
        var oldItem = world.Drive.ItemAt($"{EmlDocumentId:N}_{SameName}")!.Id;

        await world.Worker.ProcessAsync(world.Message(AddOf(world, Hashed(First))), CancellationToken.None);

        var created = world.Created.Should().ContainSingle("one of two identical files is saved: ticking either adds the second").Subject;
        created.FilePointer!.ItemId.Should().NotBe(oldItem);
        world.Drive.BytesOf(created.FilePointer.ItemId).Should().Equal(First);
        world.JobUpdates.Last().Stage.Should().Be(EmailAttachmentAddPlanner.AttachmentsAddedPhase);

        await world.Worker.ProcessAsync(world.Message(AddOf(world, Hashed(First))), CancellationToken.None);

        world.Created.Should().HaveCount(1, "both are saved now");
    }

    // ── S6: a name present once among the parts that become documents keeps today's path ──────────────────────────────

    [Fact]
    public async Task FirstSave_AFilteredInlineImageSharingTheName_LeavesTheRealOneAtTodaysPath()
    {
        var photo = Bytes(4);
        var world = new World(
            Attachment("a-inline", "photo.png", Bytes(9), contentType: "image/png") with { IsInline = true, ContentId = "photo@145" },
            Attachment("a1", "photo.png", photo, contentType: "image/png"));

        await world.Worker.ProcessAsync(world.Message(world.Payload(selection: null)), CancellationToken.None);

        world.Created.Should().ContainSingle("the inline image is filtered out, as before").Which.Name.Should().Be("photo.png");
        world.Drive.Paths.Should().Equal($"{EmlDocumentId:N}_photo.png");
        world.Drive.BytesOf(world.Created[0].FilePointer!.ItemId).Should().Equal(photo);
    }

    [Fact]
    public async Task FirstSave_ANameOnceThatASuffixWouldSpell_KeepsTodaysPath()
    {
        var literal = Bytes(3);
        var world = new World(
            Attachment("a1", "x.pdf", First), Attachment("a2", "x.pdf", Second), Attachment("a3", "x (2).pdf", literal));

        await world.Worker.ProcessAsync(world.Message(world.Payload(selection: null)), CancellationToken.None);

        world.Created.Should().HaveCount(3);
        world.Drive.BytesOf(world.Drive.ItemAt($"{EmlDocumentId:N}_x (2).pdf")!.Id).Should().Equal(literal,
            "a name present once keeps exactly its own path; the repeated name takes the next free suffix");
        world.Drive.BytesOf(world.Drive.ItemAt($"{EmlDocumentId:N}_x.pdf")!.Id).Should().Equal(First);
        world.Drive.BytesOf(world.Drive.ItemAt($"{EmlDocumentId:N}_x (3).pdf")!.Id).Should().Equal(Second);
    }

    // ── S8: an add never writes over a saved child's file ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Add_OfANameThatSanitizesToASavedChildsStoredName_NeverOverwritesThatChildsFile()
    {
        // Before task 145 the child "a:b.pdf" was stored at {eml:N}_ab.pdf, the path the once-named "ab.pdf" also maps to.
        var world = new World(Attachment("a1", "ab.pdf", First), Attachment("a2", "a:b.pdf", Second));
        world.SeedOldRuleChild("a:b.pdf", Second);
        var childItem = world.Drive.ItemAt($"{EmlDocumentId:N}_ab.pdf")!.Id;

        await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { "ab.pdf" }, attachmentsOnly: true)), CancellationToken.None);

        world.Drive.BytesOf(childItem).Should().Equal(Second, "the saved child's file is never written over");
        var created = world.Created.Should().ContainSingle().Subject;
        created.Name.Should().Be("ab.pdf");
        created.FilePointer!.ItemId.Should().NotBe(childItem);
        world.Drive.BytesOf(created.FilePointer.ItemId).Should().Equal(First);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    private static System.Text.Json.JsonElement AddOf(World world, List<SelectedAttachmentPayload> picks) =>
        world.Payload(new List<string> { SameName }, attachmentsOnly: true, selectedAttachments: picks);

    private static List<SelectedAttachmentPayload> Hashed(byte[] bytes) =>
        new() { new SelectedAttachmentPayload { FileName = SameName, ContentSha256 = EmlMimeParts.Sha256Hex(bytes) } };

    private static void ShouldEndNotAdded(World world, string name)
    {
        var last = world.JobUpdates.Last();
        last.Status.Should().Be(Failed, "an add that did not create every attachment does not end Completed");
        last.Stage.Should().Be(EmailAttachmentAddPlanner.AttachmentsIncompletePhase);
        last.ErrorMessage.Should().Contain(name);
    }

    /// <summary>The real Graph upload sends the stream in a request that disposes it: nothing may read it afterwards.</summary>
    private static void DisposeEveryUploadedStream(World world) =>
        world.Spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, Stream content, CancellationToken _) =>
            {
                var handle = world.Drive.Put(path, content);
                content.Dispose();
                return (FileHandleDto?)handle;
            });
}
