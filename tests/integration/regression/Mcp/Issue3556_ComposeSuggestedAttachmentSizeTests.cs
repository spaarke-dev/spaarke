// Regression test for GitHub #3556 (found on dev during the spaarkeai-mcp-bff-api-r2 049 test, 2026-12-02).
//
// spaarke_compose_email mapped each kept document to { id, name } and dropped the size, so the email compose widget listed a suggested
// attachment as "0 B" and left it out of the composer's 35 MB attachment budget. The size is now carried in the STRUCTURED draft
// (suggestedDocuments[].sizeBytes), omitted when unknown, and never added to the model-visible text (ADR-015: the text names documents only).
//
// WHAT RUNS: the tool's RunAsync over the REAL matter-document read on the send route's contract host (EmailToolsWorld).

using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Tests.Api.Communication;
using Sprk.Bff.Api.Tests.Integration.Auth.Mcp.Email;
using Xunit;

namespace Sprk.Bff.Api.Tests.Regression.Mcp;

public sealed class Issue3556_ComposeSuggestedAttachmentSizeTests : IClassFixture<CommunicationRecordAuthorizationHost>
{
    private static readonly Guid Matter = Guid.Parse("35563556-0000-4000-8000-0000000000a1");
    private static readonly Guid Sized = Guid.Parse("35563556-0000-4000-8000-0000000000b1");
    private static readonly Guid Unsized = Guid.Parse("35563556-0000-4000-8000-0000000000b2");

    private readonly EmailToolsWorld _world;

    public Issue3556_ComposeSuggestedAttachmentSizeTests(CommunicationRecordAuthorizationHost host) => _world = new EmailToolsWorld(host);

    private async Task<CallToolResult> ComposeAsync()
    {
        _world.CallerMay(Matter, AccessRights.Read);
        _world.MatterHasDocuments(Matter, (Sized, "Brightwater Mutual NDA WP3.docx", 30_286L), (Unsized, "Unsized note.txt", null));
        return await _world.ComposeAsync(_world.CallerContext(), new
        {
            matterId = Matter.ToString("D"),
            subject = "NDA",
            suggestedDocumentIds = new[] { Sized.ToString("D"), Unsized.ToString("D") },
        });
    }

    [Fact]
    public async Task ComposeEmail_SuggestedDocumentWithAStoredSize_CarriesSizeBytesInTheStructuredDraft()
    {
        var result = await ComposeAsync();

        result.IsError.Should().NotBe(true);
        var documents = result.StructuredContent!.Value.GetProperty("draft").GetProperty("suggestedDocuments").EnumerateArray().ToList();
        documents.Should().HaveCount(2);
        documents[0].GetProperty("name").GetString().Should().Be("Brightwater Mutual NDA WP3.docx");
        documents[0].GetProperty("sizeBytes").GetInt64().Should().Be(30_286L);
    }

    [Fact]
    public async Task ComposeEmail_SuggestedDocumentWithNoStoredSize_OmitsSizeBytes()
    {
        var result = await ComposeAsync();

        var unsized = result.StructuredContent!.Value.GetProperty("draft").GetProperty("suggestedDocuments").EnumerateArray().Last();
        unsized.GetProperty("name").GetString().Should().Be("Unsized note.txt");
        unsized.TryGetProperty("sizeBytes", out _).Should().BeFalse("an unknown size is omitted, not zero");
    }

    [Fact]
    public async Task ComposeEmail_ModelVisibleText_NamesDocumentsAndNeverTheirSizes()
    {
        var result = await ComposeAsync();

        result.Content.OfType<TextContentBlock>().Single().Text.Should().Be(
            "Draft email opened for the user to review and send in the Spaarke email window. It has not been sent."
            + "\nSubject: NDA"
            + "\nSuggested attachments:"
            + "\n- Brightwater Mutual NDA WP3.docx"
            + "\n- Unsized note.txt");
    }
}
