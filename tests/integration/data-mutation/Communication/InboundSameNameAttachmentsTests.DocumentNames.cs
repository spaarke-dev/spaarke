using FluentAssertions;
using Microsoft.Graph.Models;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 146 (owner 2026-11-30): two different attachments of one mailbox-captured email that share a
/// name become documents named <c>exhibit1.pdf</c> and <c>exhibit1 (2).pdf</c> — the SAME " (n)" their stored files got — while
/// <c>sprk_filename</c> and the <c>sprk_communicationattachment</c> name stay the attachment's own name. A name that occurs once
/// keeps exactly its own name.
/// </summary>
public partial class InboundSameNameAttachmentsTests
{
    [Fact]
    public async Task ProcessIncomingAttachmentsAsync_TwoAttachmentsWithOneName_NamesTheSecondDocumentWithItsStoredSuffix()
    {
        var world = new World();

        await Capture(world, File("exhibit1.pdf", Bytes(1)), File("exhibit1.pdf", Bytes(2)));

        var documents = world.Documents();
        documents.Select(d => (string)d["sprk_documentname"]).Should().Equal("exhibit1.pdf", "exhibit1 (2).pdf");
        documents.Select(d => (string)d["sprk_filename"]).Should().Equal(new[] { "exhibit1.pdf", "exhibit1.pdf" },
            "sprk_filename stays the attachment's own name");
        world.Drive.Paths.Should().BeEquivalentTo($"{CommunicationId:N}_exhibit1.pdf", $"{CommunicationId:N}_exhibit1 (2).pdf");
        world.Rows("sprk_communicationattachment").Select(r => (string)r["sprk_name"])
            .Should().Equal(new[] { "exhibit1.pdf", "exhibit1.pdf" }, "the attachment records list the email's attachments as it has them");
    }

    [Fact]
    public async Task ProcessIncomingAttachmentsAsync_ThreeAttachmentsWithOneName_NamesThemPlainThenTwoThenThree()
    {
        var world = new World();

        await Capture(world, File("Exhibit1.PDF", Bytes(1)), File("exhibit1.pdf", Bytes(2)), File("exhibit1.pdf", Bytes(3)));

        world.Documents().Select(d => (string)d["sprk_documentname"])
            .Should().Equal("Exhibit1.PDF", "exhibit1 (2).pdf", "exhibit1 (3).pdf");
    }

    [Fact]
    public async Task ProcessIncomingAttachmentsAsync_NamesThatOccurOnce_KeepTheirOwnNames_EvenWhenTheyShareAStoredName()
    {
        var world = new World();

        // "a?.pdf" sanitizes to "a.pdf", so its stored file gets " (2)", but neither name repeats in the email.
        await Capture(world, File("a.pdf", Bytes(1)), File("a?.pdf", Bytes(2)), File("brief.pdf", Bytes(3)));

        world.Documents().Select(d => (string)d["sprk_documentname"]).Should().Equal("a.pdf", "a?.pdf", "brief.pdf");
        world.Drive.Paths.Should().BeEquivalentTo(
            $"{CommunicationId:N}_a.pdf", $"{CommunicationId:N}_a (2).pdf", $"{CommunicationId:N}_brief.pdf");
    }

    [Fact]
    public async Task ProcessIncomingAttachmentsAsync_Retried_WritesTheSameDocumentNames()
    {
        var world = new World();
        var attachments = new[] { File("exhibit1.pdf", Bytes(1)), File("exhibit1.pdf", Bytes(2)) };

        await Capture(world, attachments);
        await Capture(world, attachments);

        // Production refuses a second document on one stored item (sprk_graphitemid_uk), which this double does not model: what a
        // retry must keep is the name each stored item's document is written with.
        world.Drive.Paths.Should().HaveCount(2, "a retry overwrites the same two items");
        world.Documents()
            .GroupBy(d => (string)d["sprk_graphitemid"])
            .Select(g => g.Select(d => (string)d["sprk_documentname"]).Distinct().Should().ContainSingle(
                "item {0} is named the same on the retry", g.Key).Subject)
            .Should().BeEquivalentTo("exhibit1.pdf", "exhibit1 (2).pdf");
    }

    [Fact]
    public async Task ProcessIncomingAttachmentsAsync_ARepeatedNameWhoseSuffixWouldPassTwoHundredCharacters_KeepsItsOwnName()
    {
        // Review F1-b: 198 characters + " (2)" is 202; truncating it would cut the suffix and leave a name no match recognises.
        var world = new World();
        var own = new string('e', 194) + ".pdf";

        await Capture(world, File(own, Bytes(1)), File(own, Bytes(2)));

        world.Documents().Select(d => (string)d["sprk_documentname"]).Should().Equal(new[] { own, own },
            "past 200 characters the second document keeps the pre-146 name");
        world.Documents().Select(d => (string)d["sprk_filename"]).Should().Equal(own, own);
    }

    private static Task Capture(World world, params FileAttachment[] attachments) =>
        world.Processor.ProcessIncomingAttachmentsAsync(
            attachments.Cast<Attachment>().ToList(),
            "intake@contoso.com", "graph-msg-146", CommunicationId,
            Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(RecordOwnershipResolverDouble.DefaultTeamId),
            CancellationToken.None);
}
