using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Documents.DocumentEmailIdentitySavedAttachmentsContractTests;

namespace Sprk.Bff.Api.Tests.Api.Documents;

/// <summary>
/// spaarkeai-word-add-in-r1 task 146: an email whose two same-name attachments are saved as <c>exhibit1.pdf</c> and
/// <c>exhibit1 (2).pdf</c> (both filed <c>sprk_filename</c> = <c>exhibit1.pdf</c>) is answered exactly as task 145 answered it when
/// both were named <c>exhibit1.pdf</c>: <c>savedAttachmentNames</c> = [<c>exhibit1.pdf</c>] and <c>savedAttachmentCounts</c> =
/// {<c>exhibit1.pdf</c>: 2}. Rows written before this task (document name = file name, or any other document name) are answered
/// as before. The wire contract does not change.
/// </summary>
/// <remarks>The full pipeline through task 141's host (<see cref="DocumentEmailIdentitySavedAttachmentsContractTests"/>).</remarks>
[Trait("status", "task-146-word-add-in-r1")]
public class DocumentEmailIdentitySameNameDocumentNamesContractTests
    : SharedHostTest<DocumentEmailIdentityChildrenHost>, IClassFixture<DocumentEmailIdentityChildrenHost>
{
    // bff-test-host-sharing-r1 task 031: one host for the class (the saved-attachments host). Each test states the doubles it used to hand to a
    // host of its own (Host(Fixture, ..)); the fixture unsets them before the next test.
    public DocumentEmailIdentitySameNameDocumentNamesContractTests(DocumentEmailIdentityChildrenHost fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task ResolveEmail_ChildrenNamedPlainAndTwo_ListOneName_WithCountTwo()
    {
        var emlId = Guid.NewGuid();
        var first = Child("exhibit1.pdf", fileName: "exhibit1.pdf");
        var second = Child("exhibit1 (2).pdf", fileName: "exhibit1.pdf");

        var host = Host(Fixture, emlId, Readable(emlId, first, second), children: new[] { first, second });
        var body = await Resolve(host);

        Names(body).Should().Equal("exhibit1.pdf");
        Counts(body).Should().Equal(new Dictionary<string, int> { ["exhibit1.pdf"] = 2 });
    }

    [Fact]
    public async Task ResolveEmail_ThreeChildrenOfOneName_CountThree()
    {
        var emlId = Guid.NewGuid();
        var children = new[]
        {
            Child("exhibit1.pdf", fileName: "exhibit1.pdf"),
            Child("exhibit1 (2).pdf", fileName: "exhibit1.pdf"),
            Child("exhibit1 (3).pdf", fileName: "exhibit1.pdf"),
        };

        var host = Host(Fixture, emlId, Readable(emlId, children), children: children);
        var body = await Resolve(host);

        Names(body).Should().Equal("exhibit1.pdf");
        Counts(body).Should().Equal(new Dictionary<string, int> { ["exhibit1.pdf"] = 3 });
    }

    [Fact]
    public async Task ResolveEmail_TwoChildrenWithANameOverTwoHundredCharacters_CountUnderTheFullName()
    {
        // Review F1-b: such a name is stored truncated to 200 in sprk_documentname and whole in sprk_filename.
        var emlId = Guid.NewGuid();
        var own = new string('x', 246) + ".pdf";
        var first = Child(own[..200], fileName: own);
        var second = Child(own[..200], fileName: own);

        var host = Host(Fixture, emlId, Readable(emlId, first, second), children: new[] { first, second });
        var body = await Resolve(host);

        Names(body).Should().Contain(own);
        Counts(body).Should().Equal(new Dictionary<string, int> { [own] = 2 });
    }

    [Fact]
    public async Task ResolveEmail_LegacyRows_AreAnsweredAsBefore()
    {
        // An attachment really named "report (2).pdf" (both names equal), and a row whose document name was changed: neither
        // has the shape this task writes, so each keeps today's answer.
        var emlId = Guid.NewGuid();
        var literal = Child("report (2).pdf", fileName: "report (2).pdf");
        var renamed = Child("Settlement.pdf", fileName: "report.pdf");

        var host = Host(Fixture, emlId, Readable(emlId, literal, renamed), children: new[] { literal, renamed });
        var body = await Resolve(host);

        Names(body).Should().BeEquivalentTo(new[] { "report (2).pdf", "Settlement.pdf", "report.pdf" });
        Counts(body).Should().Equal(new Dictionary<string, int> { ["report (2).pdf"] = 1, ["Settlement.pdf"] = 1 });
    }

    private static Dictionary<Guid, AccessRights> Readable(Guid emlId, params DocumentEntity[] children)
    {
        var rights = new Dictionary<Guid, AccessRights> { [emlId] = AccessRights.Read };
        foreach (var child in children)
            rights[Guid.Parse(child.Id)] = AccessRights.Read;
        return rights;
    }

    private static List<string> Names(JsonElement body) =>
        body.GetProperty("savedAttachmentNames").EnumerateArray().Select(e => e.GetString()!).ToList();

    private static Dictionary<string, int> Counts(JsonElement body) =>
        body.GetProperty("savedAttachmentCounts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());
}
