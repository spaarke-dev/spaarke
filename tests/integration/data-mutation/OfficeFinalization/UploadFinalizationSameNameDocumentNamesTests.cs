using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Workers.Office.Messages;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization.UploadFinalizationSameNameAttachmentsTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization;

/// <summary>
/// spaarkeai-word-add-in-r1 task 146 (owner 2026-11-30): an Outlook save of an email with two different attachments of one name
/// creates documents named <c>report.pdf</c> and <c>report (2).pdf</c> — the SAME " (n)" each stored file got from
/// <c>SpeUploadPath.UniqueFileName</c> — with <c>sprk_filename</c> the attachment's own name, so the saved-name matches (task 145)
/// still find both under <c>report.pdf</c>: an add of the second creates exactly one document, and a file already saved creates
/// nothing. A name that occurs once keeps exactly its own name; a retry writes the same names.
/// </summary>
/// <remarks>The real worker over a real <c>.eml</c>, with task 145's fixture (<see cref="UploadFinalizationSameNameAttachmentsTests"/>).</remarks>
[Trait("status", "task-146-word-add-in-r1")]
public class UploadFinalizationSameNameDocumentNamesTests
{
    [Fact]
    public async Task ProcessAsync_FirstSaveOfTwoAttachmentsWithOneName_NamesTheSecondWithItsStoredSuffix_AndFilesBothUnderTheOwnName()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName })), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        world.Children().Select(c => c.Name).Should().Equal(SameName, "report (2).pdf");
        world.Drive.BytesOf(world.Created[1].FilePointer!.ItemId).Should().Equal(Second, "the (2) document holds the second file");
        FileNamesWritten(world).Should().Equal(new[] { SameName, SameName }, "sprk_filename stays the attachment's own name");
        world.Drive.Paths.Should().BeEquivalentTo($"{EmlDocumentId:N}_{SameName}", $"{EmlDocumentId:N}_report (2).pdf");
    }

    [Fact]
    public async Task ProcessAsync_FirstSaveOfThreeAttachmentsWithOneName_NamesThemPlainThenTwoThenThree()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second), Attachment("a3", SameName, Bytes(3)));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(selection: null)), CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.Children().Select(c => c.Name).Should().Equal(SameName, "report (2).pdf", "report (3).pdf");
    }

    [Fact]
    public async Task ProcessAsync_WhenAnotherAttachmentIsNamedLikeTheSuffix_TheRepeatedNameTakesTheSuffixItsFileGot()
    {
        // "report (2).pdf" occurs once, so it keeps its own name and its stored name; the second report.pdf is stored, and named,
        // " (3)" — one decision, never a second numbering.
        var world = new World(
            Attachment("a1", SameName, First), Attachment("a2", SameName, Second), Attachment("a3", "report (2).pdf", Bytes(3)));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(selection: null)), CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.Children().Select(c => c.Name).Should().Equal(SameName, "report (3).pdf", "report (2).pdf");
        world.Drive.Paths.Should().BeEquivalentTo(
            $"{EmlDocumentId:N}_{SameName}", $"{EmlDocumentId:N}_report (3).pdf", $"{EmlDocumentId:N}_report (2).pdf");
    }

    [Fact]
    public async Task ProcessAsync_NamesThatOccurOnce_KeepTheirOwnNames_EvenWhenTheyShareAStoredName()
    {
        // "a?.pdf" sanitizes to "a.pdf": its stored file gets " (2)", but neither name repeats in the email.
        var world = new World(Attachment("a1", "a.pdf", First), Attachment("a2", "a?.pdf", Second), Attachment("a3", "brief.pdf", Bytes(3)));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(selection: null)), CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.Children().Select(c => c.Name).Should().Equal("a.pdf", "a?.pdf", "brief.pdf");
        world.Drive.Paths.Should().HaveCount(3, "the two names that sanitize to one are still stored apart");
    }

    [Fact]
    public async Task ProcessAsync_AddOfTheSecondAfterTheFirstWasSaved_CreatesOneDocumentNamedTwo_AndASavedFileCreatesNothing()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));

        // The first save ticked only the first file: one document, named report.pdf.
        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, selectedAttachments: Picks(world, "a1"))), CancellationToken.None))
            .IsSuccess.Should().BeTrue();
        world.Children().Should().ContainSingle().Which.Name.Should().Be(SameName);

        // The add of the second file.
        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, attachmentsOnly: true, selectedAttachments: Hashed(Second))), CancellationToken.None))
            .IsSuccess.Should().BeTrue();
        world.Created.Should().HaveCount(2, "exactly one document is added");
        world.Children()[1].Name.Should().Be("report (2).pdf");
        world.Drive.BytesOf(world.Created[1].FilePointer!.ItemId).Should().Equal(Second);

        // Adding either saved file again creates nothing (task 145's skip rule, by content).
        foreach (var bytes in new[] { First, Second })
        {
            (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, attachmentsOnly: true, selectedAttachments: Hashed(bytes))), CancellationToken.None))
                .IsSuccess.Should().BeTrue();
        }

        world.Created.Should().HaveCount(2, "a file whose bytes are already saved is never added again");
    }

    [Fact]
    public async Task ProcessAsync_AddByNameOfAnEmailWhoseFilesAreAllSaved_CreatesNothing()
    {
        // An older pane's add, by name only: both report.pdf documents (one named "report (2).pdf") count as saving report.pdf.
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName })), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, attachmentsOnly: true)), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        world.Created.Should().HaveCount(2);
    }

    [Fact]
    public async Task ProcessAsync_FirstSaveRetried_WritesTheSameDocumentNames_AndNoThirdDocument()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        var payload = world.Payload(new List<string> { SameName });

        (await world.Worker.ProcessAsync(world.Message(payload), CancellationToken.None)).IsSuccess.Should().BeTrue();
        (await world.Worker.ProcessAsync(world.Message(payload), CancellationToken.None)).Retryable.Should().BeTrue("#4848: delivered again");
        (await world.Worker.ProcessAsync(world.Message(payload) with { Attempt = 2 }, CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.Children().Select(c => c.Name).Should().Equal(SameName, "report (2).pdf");
        world.Drive.Paths.Should().HaveCount(2);
    }

    [Fact]
    public async Task ProcessAsync_WhenTheSecondChildsFollowUpUpdateFails_ItKeepsThePlainName_AndAnAddOfTheSecondFileCreatesNothing()
    {
        // Review F1-a: the create writes the document name, the update after it writes sprk_filename. When that update fails the
        // row must still be found as report.pdf (the pre-146 shape), or the add would not compare its bytes and would save the
        // second file again.
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.FailingUpdates.Add(1);

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName })), CancellationToken.None))
            .IsSuccess.Should().BeTrue();
        world.Children().Should().HaveCount(2);

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, attachmentsOnly: true, selectedAttachments: Hashed(Second))), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        world.Children().Should().HaveCount(2, "the second file is already saved, so the add creates no duplicate");
        world.Children()[1].Name.Should().Be(SameName, "a failed update leaves the create's own name (the pre-146 shape)");
        world.Children()[1].FileName.Should().BeNull();
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The <c>sprk_filename</c> each attachment's update wrote, in order.</summary>
    private static List<string?> FileNamesWritten(World world) => world.Documents.Invocations
        .Where(i => i.Method.Name == nameof(IDocumentDataverseService.UpdateDocumentAsync))
        .Select(i => ((UpdateDocumentRequest)i.Arguments[1]).FileName)
        .ToList();

    private static List<SelectedAttachmentPayload> Picks(World world, params string[] ids) =>
        EmailAttachmentAddPlanner.ResolveRequestPicks(world.EmailMetadata with
        {
            SelectedAttachments = ids.Select(id => new SelectedAttachmentReference { AttachmentId = id, FileName = SameName }).ToList(),
        })!;

    private static List<SelectedAttachmentPayload> Hashed(byte[] bytes) =>
        new() { new SelectedAttachmentPayload { FileName = SameName, ContentSha256 = EmlMimeParts.Sha256Hex(bytes) } };
}
