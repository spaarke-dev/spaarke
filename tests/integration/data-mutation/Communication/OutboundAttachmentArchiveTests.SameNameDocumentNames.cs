using FluentAssertions;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 146 (owner 2026-11-30): the archived copies of two different attachments of one send that
/// share a name are named <c>scan.pdf</c> and <c>scan (2).pdf</c> — the SAME " (n)" their stored files got — while
/// <c>sprk_filename</c> stays the attachment's own name. A name that occurs once keeps exactly its own name.
/// </summary>
public partial class OutboundAttachmentArchiveTests
{
    [Fact]
    public async Task ArchiveOutboundAttachmentsAsync_ThreeAttachmentsWithOneName_NamesThemPlainThenTwoThenThree()
    {
        var first = Doc("drive-bu-north", "item-scan-1", "scan.pdf");
        var second = Doc("drive-bu-north", "item-scan-2", "scan.pdf");
        var third = Doc("drive-bu-south", "item-scan-3", "scan.pdf");
        var h = await BuildAsync(first, second, third);

        var response = await h.Sut.SendAsync(Request(SendMode.SharedMailbox, first, second, third));

        response.ArchivedDocumentId.Should().NotBeNull("(warning: {0})", response.ArchivalWarning);
        var rows = h.ArchivedAttachments.Select(a => a.Entity).ToList();
        rows.Select(r => r.GetAttributeValue<string>("sprk_documentname")).Should().Equal("scan.pdf", "scan (2).pdf", "scan (3).pdf");
        rows.Select(r => r.GetAttributeValue<string>("sprk_filename")).Should().Equal(new[] { "scan.pdf", "scan.pdf", "scan.pdf" },
            "sprk_filename stays the attachment's own name");
        AttachmentUploads(h, first, second, third).Select(u => u.Path).Should().BeEquivalentTo(
            $"{h.CommunicationId:N}_scan.pdf", $"{h.CommunicationId:N}_scan (2).pdf", $"{h.CommunicationId:N}_scan (3).pdf");
    }

    [Fact]
    public async Task ArchiveOutboundAttachmentsAsync_ARepeatedNameWhoseSuffixWouldPassTwoHundredCharacters_KeepsItsOwnName()
    {
        // Review F1-b: 198 characters + " (2)" is 202; truncating it would cut the suffix and leave a name no match recognises.
        var own = new string('s', 194) + ".pdf";
        var first = Doc("drive-bu-north", "item-long-1", own);
        var second = Doc("drive-bu-north", "item-long-2", own);
        var h = await BuildAsync(first, second);

        await h.Sut.SendAsync(Request(SendMode.SharedMailbox, first, second));

        h.ArchivedAttachments.Select(a => a.Entity.GetAttributeValue<string>("sprk_documentname"))
            .Should().Equal(new[] { own, own }, "past 200 characters the second copy keeps the pre-146 name");
    }

    [Fact]
    public async Task ArchiveOutboundAttachmentsAsync_NamesThatOccurOnce_KeepTheirOwnNames()
    {
        var contract = Doc("drive-bu-north", "item-contract", "contract.docx");
        var exhibit = Doc("drive-bu-south", "item-exhibit", "exhibit.pdf");
        var h = await BuildAsync(contract, exhibit);

        await h.Sut.SendAsync(Request(SendMode.SharedMailbox, contract, exhibit));

        h.ArchivedAttachments.Select(a => a.Entity.GetAttributeValue<string>("sprk_documentname"))
            .Should().Equal("contract.docx", "exhibit.pdf");
    }
}
