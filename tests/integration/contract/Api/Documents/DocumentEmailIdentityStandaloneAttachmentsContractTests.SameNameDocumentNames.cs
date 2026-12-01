using FluentAssertions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Documents;

/// <summary>
/// spaarkeai-word-add-in-r1 task 146: the email's standalone attachment documents under the one saved-name rule
/// (<c>EmailAttachmentAddPlanner.AttachmentNameOf</c>). A mailbox-captured repeat is named <c>exhibit1 (2).pdf</c> and filed
/// <c>exhibit1.pdf</c>, so it counts under <c>exhibit1.pdf</c>; the pane's save-one row (task 143: shown under the attachment's own
/// name, stored under a hash-suffixed name) is still reported saved under its own name, with its count, exactly as before.
/// </summary>
public partial class DocumentEmailIdentityStandaloneAttachmentsContractTests
{
    [Fact]
    public async Task NoSavedEmail_ASaveOneRowAndACapturedRepeat_AreCountedUnderTheAttachmentsOwnName()
    {
        var saveOne = Document("exhibit1.pdf", fileName: "exhibit1_3f9a2c1b.pdf");
        var capturedRepeat = Document("exhibit1 (2).pdf", fileName: "exhibit1.pdf");
        using var host = Host(
            eml: null, children: null, standalone: new[] { saveOne, capturedRepeat }, rights: Readable(null, saveOne, capturedRepeat));

        var body = await Resolve(host);

        Names(body).Should().Contain("exhibit1.pdf").And.NotContain("exhibit1 (2).pdf");
        body.GetProperty("savedAttachmentCounts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32())
            .Should().Equal(new Dictionary<string, int> { ["exhibit1.pdf"] = 2 });
    }

    [Fact]
    public async Task NoSavedEmail_ASaveOneRow_IsReportedSavedUnderItsOwnName_WithItsCount()
    {
        var saveOne = Document("exhibit1.pdf", fileName: "exhibit1_3f9a2c1b.pdf");
        using var host = Host(eml: null, children: null, standalone: new[] { saveOne }, rights: Readable(null, saveOne));

        var body = await Resolve(host);

        Names(body).Should().BeEquivalentTo(new[] { "exhibit1.pdf", "exhibit1_3f9a2c1b.pdf" }, "the names are listed as before");
        body.GetProperty("savedAttachmentCounts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32())
            .Should().Equal(new Dictionary<string, int> { ["exhibit1.pdf"] = 1 });
    }
}
