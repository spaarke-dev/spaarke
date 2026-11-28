using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Azure.Core;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Email;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Workers.Office.Messages;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization.UploadFinalizationSameNameAttachmentsTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization;

/// <summary>
/// spaarkeai-word-add-in-r1 task 145 (D3 selection, D4 skip rule): with two different attachments of one name, a save selects
/// either or both by the request's own identity (the Office attachment id, turned by the server into the attachment's name and
/// the SHA-256 of the bytes the <c>.eml</c> carries), and an add to a saved <c>.eml</c> adds only the one no child holds the
/// bytes of. A name that occurs once behaves exactly as before; nothing is ever guessed.
/// </summary>
/// <remarks>The real worker over a real <c>.eml</c> (the save's builder, the worker's converter), as
/// <see cref="UploadFinalizationSameNameAttachmentsTests"/>, whose fixture this suite uses.</remarks>
[Trait("status", "task-145-word-add-in-r1")]
public class UploadFinalizationSameNameSelectionTests
{
    private static readonly byte[] ForwardedEml = System.Text.Encoding.ASCII.GetBytes(
        "From: a@example.com\r\nTo: b@example.com\r\nSubject: forwarded\r\nMessage-ID: <fwd-145@example.com>\r\n\r\n"
        + new string('x', 12_000) + "\r\n");

    private static readonly byte[] InlineImage = Bytes(9);

    [Fact]
    public void Selection_ByAttachmentId_RoundTripsThroughTheRealEmlBuilderAndParser_ToTheTickedParts()
    {
        // The request order is NOT the .eml order: the builder writes the inline image into the related body ahead of every
        // regular attachment, and leaves out an attachment with no bytes. Positions would therefore select the wrong part;
        // the content hash selects exactly the ticked one.
        var email = Email(new[]
        {
            Attachment("a1", SameName, First),
            Attachment("a-missing", "missing.pdf", Array.Empty<byte>()) with { ContentBase64 = null },
            Inline("a-inline", "photo.png", InlineImage),
            Attachment("a2", SameName, Second),
            Attachment("a-item", "Forwarded.eml", ForwardedEml, contentType: "application/octet-stream"),
        }) with
        {
            SelectedAttachments = new List<SelectedAttachmentReference>
            {
                new() { AttachmentId = "a2", FileName = SameName },
                new() { AttachmentId = "a-item", FileName = "Forwarded.eml" },
            },
        };

        var picks = EmailAttachmentAddPlanner.ResolveRequestPicks(email)!;
        using var eml = OfficeEmailEnricher.BuildEmlFromMetadata(email);
        var parts = Converter().ExtractAttachments(eml);

        parts.Select(p => p.FileName).Should().Equal(new[] { "photo.png", SameName, SameName, "Forwarded.eml" },
            "the .eml order differs from the request order, so a position is not an identity");
        var (matched, unmatched) = EmailAttachmentAddPlanner.MatchPicks(parts, parts, picks);
        unmatched.Should().BeEmpty();
        matched.Select(Read).Should().BeEquivalentTo(new[] { Second, ForwardedEml }, o => o.WithStrictOrdering(),
            "the second same-name file and the converted item attachment, byte for byte");
    }

    [Fact]
    public async Task FirstSave_OnlyTheSecondTicked_CreatesExactlyOneDocument_HoldingTheSecondFilesBytes()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        var picks = Picks(world, "a2");

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, selectedAttachments: picks)), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        var created = world.Created.Should().ContainSingle("only the ticked file becomes a document").Subject;
        created.Name.Should().Be(SameName);
        world.Drive.BytesOf(created.FilePointer!.ItemId).Should().Equal(Second);
    }

    [Fact]
    public async Task FirstSave_BothTicked_ById_CreatesTwoDocuments_EachWithItsOwnBytes()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, selectedAttachments: Picks(world, "a1", "a2"))), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        world.Created.Select(c => world.Drive.BytesOf(c.FilePointer!.ItemId))
            .Should().BeEquivalentTo(new[] { First, Second }, o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task FirstSave_AnUnknownAttachmentId_SavesNothing_NeverAnotherFile()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, selectedAttachments: Picks(world, "a-unknown"))), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        world.Created.Should().BeEmpty("an id the request has no attachment for is not matched, and never guessed");
    }

    [Fact]
    public async Task FirstSave_AnEmptySelectedAttachments_SelectsNone_WhateverTheNamesSay()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", "brief.pdf", Second));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName, "brief.pdf" }, selectedAttachments: new List<SelectedAttachmentPayload>())), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        world.Created.Should().BeEmpty("SelectedAttachments present IS the selection; empty means none");
    }

    [Fact]
    public async Task FirstSave_WithoutSelectedAttachments_ANameThatOccursOnce_IsSelectedByName_AsBefore()
    {
        var world = new World(Attachment("a1", "brief.pdf", First), Attachment("a2", "memo.pdf", Second));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { "memo.pdf" })), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        world.Created.Should().ContainSingle().Which.Name.Should().Be("memo.pdf");
        world.Drive.Paths.Should().Equal($"{EmlDocumentId:N}_memo.pdf");
    }

    [Fact]
    public async Task Add_AfterOneIsSaved_CreatesExactlyTheOther_AndAddingTheSavedOneAgainCreatesNothing()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.SeedOldRuleChild(SameName, First);

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, attachmentsOnly: true, selectedAttachments: Hashed(Second))), CancellationToken.None))
            .IsSuccess.Should().BeTrue();
        var created = world.Created.Should().ContainSingle("only the file no child holds is added").Subject;
        world.Drive.BytesOf(created.FilePointer!.ItemId).Should().Equal(Second);

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, attachmentsOnly: true, selectedAttachments: Hashed(First))), CancellationToken.None))
            .IsSuccess.Should().BeTrue();
        world.Created.Should().HaveCount(1, "the saved file is found by its bytes and not added again");
    }

    [Fact]
    public async Task Add_WhenAnOldRuleChildHoldsTheOtherFile_StoresTheNewOneUnderAFreeName_AndNeverOverwritesTheChild()
    {
        // Before task 145 every child was stored at {eml:N}_{name}: here that item holds the SECOND file (the first was lost).
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.SeedOldRuleChild(SameName, Second);
        var oldItem = world.Drive.ItemAt($"{EmlDocumentId:N}_{SameName}")!.Id;

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, attachmentsOnly: true, selectedAttachments: Hashed(First))), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        world.Drive.BytesOf(oldItem).Should().Equal(Second, "the saved child's file is never written over");
        var created = world.Created.Should().ContainSingle().Subject;
        created.FilePointer!.ItemId.Should().NotBe(oldItem);
        world.Drive.BytesOf(created.FilePointer.ItemId).Should().Equal(First);
    }

    [Fact]
    public async Task Add_Retried_CreatesNoThirdFileAndNoSecondDocument()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.SeedOldRuleChild(SameName, First);
        var payload = world.Payload(new List<string> { SameName }, attachmentsOnly: true, selectedAttachments: Hashed(Second));

        (await world.Worker.ProcessAsync(world.Message(payload), CancellationToken.None)).IsSuccess.Should().BeTrue();
        var paths = world.Drive.Paths.ToList();
        (await world.Worker.ProcessAsync(world.Message(payload), CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.Created.Should().HaveCount(1);
        world.Drive.Paths.Should().BeEquivalentTo(paths);
    }

    [Fact]
    public async Task Add_FromAnOlderPane_ByNameOnly_CreatesOnlyTheFileNoChildHolds()
    {
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.SeedOldRuleChild(SameName, First);

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, attachmentsOnly: true)), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        var created = world.Created.Should().ContainSingle("a name the .eml has twice is saved only when a child holds the bytes").Subject;
        world.Drive.BytesOf(created.FilePointer!.ItemId).Should().Equal(Second);
    }

    [Fact]
    public async Task Add_WhenTheSavedChildCannotBeRead_CreatesASecondCopy_AndNeverOverwritesTheChild()
    {
        // The read-fault direction (ExcludeAlreadySavedAsync): "not saved", because the copy goes under a free name.
        var world = new World(Attachment("a1", SameName, First), Attachment("a2", SameName, Second));
        world.SeedOldRuleChild(SameName, First);
        var oldItem = world.Drive.ItemAt($"{EmlDocumentId:N}_{SameName}")!.Id;
        world.UnreadableItems.Add(oldItem);

        (await world.Worker.ProcessAsync(world.Message(world.Payload(new List<string> { SameName }, attachmentsOnly: true, selectedAttachments: Hashed(First))), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        world.UnreadableItems.Clear();
        world.Drive.BytesOf(oldItem).Should().Equal(First, "the unreadable child's file is not written over");
        var created = world.Created.Should().ContainSingle().Subject;
        world.Drive.BytesOf(created.FilePointer!.ItemId).Should().Equal(First);
    }

    [Fact]
    public async Task FirstSave_ASignatureImageTheFilterDrops_ShiftsNoSelection_AndIsStillNotSaved()
    {
        // Owner decision 2026-11-28: signature images and other non-substantive files stay unsaved. The filter drops
        // image001.png ahead of the two same-name files; the selection is by content, so the dropped part moves nothing, and
        // a tick on the image itself (which the pane does not offer) still saves nothing.
        var world = new World(
            Attachment("a-sig", "image001.png", Bytes(7), contentType: "image/png"),
            Attachment("a1", SameName, First),
            Attachment("a2", SameName, Second));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(
                new List<string> { SameName, "image001.png" }, selectedAttachments: Picks(world, "a-sig", "a2"))), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        var created = world.Created.Should().ContainSingle("the filtered image is not saved; only the ticked same-name file is").Subject;
        created.Name.Should().Be(SameName);
        world.Drive.BytesOf(created.FilePointer!.ItemId).Should().Equal(Second, "the second file's own bytes, not the first's");
    }

    [Fact]
    public void MatchPicks_ARepeatedNameWithNoHashOrAnUnknownHash_SelectsNothing_ANameOnceIsMatchedByName()
    {
        var parts = new[] { Part(SameName, First), Part(SameName, Second), Part("brief.pdf", First) };

        var (matched, unmatched) = EmailAttachmentAddPlanner.MatchPicks(parts, parts, new[]
        {
            new SelectedAttachmentPayload { FileName = SameName },
            new SelectedAttachmentPayload { FileName = SameName, ContentSha256 = new string('0', 64) },
            new SelectedAttachmentPayload { FileName = "BRIEF.PDF" },
        });

        matched.Should().ContainSingle().Which.FileName.Should().Be("brief.pdf");
        unmatched.Select(u => u.FileName).Should().Equal(SameName, SameName);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    private static AttachmentReference Inline(string id, string name, byte[] bytes) =>
        Attachment(id, name, bytes, contentType: "image/png") with { IsInline = true, ContentId = "photo@145" };

    private static List<SelectedAttachmentPayload> Picks(World world, params string[] ids) =>
        EmailAttachmentAddPlanner.ResolveRequestPicks(world.EmailMetadata with
        {
            SelectedAttachments = ids.Select(id => new SelectedAttachmentReference { AttachmentId = id, FileName = SameName }).ToList(),
        })!;

    private static List<SelectedAttachmentPayload> Hashed(byte[] bytes) =>
        new() { new SelectedAttachmentPayload { FileName = SameName, ContentSha256 = EmlMimeParts.Sha256Hex(bytes) } };

    private static EmailAttachmentInfo Part(string name, byte[] bytes) => new()
    {
        AttachmentId = Guid.NewGuid(),
        FileName = name,
        MimeType = "application/pdf",
        Content = new MemoryStream(bytes),
        SizeBytes = bytes.Length,
    };

    private static byte[] Read(EmailAttachmentInfo part)
    {
        using var copy = new MemoryStream();
        part.Content!.Position = 0;
        part.Content.CopyTo(copy);
        return copy.ToArray();
    }

    private static EmailToEmlConverter Converter() => new(
        new HttpClient(),
        Options.Create(new EmailProcessingOptions()),
        new ConfigurationBuilder().Build(),
        Mock.Of<TokenCredential>(),
        NullLogger<EmailToEmlConverter>.Instance);
}
