using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Documents.DocumentEmailIdentitySavedAttachmentsContractTests;

namespace Sprk.Bff.Api.Tests.Api.Documents;

/// <summary>
/// spaarkeai-word-add-in-r1 task 145 (D5): <c>POST /api/documents/resolve-email-identity</c> also answers
/// <c>savedAttachmentCounts</c> — per attachment name, how many of the saved attachment documents it already lists carry it — so
/// the pane can tell "1 of 2 files named report.pdf is saved" from "saved". Same documents, same <c>read</c> check and same fault
/// rule as <c>savedAttachmentNames</c>, whose meaning does not change; present exactly when it is.
/// </summary>
/// <remarks>The full pipeline through task 141's host (<see cref="DocumentEmailIdentitySavedAttachmentsContractTests"/>).</remarks>
[Trait("status", "task-145-word-add-in-r1")]
public class DocumentEmailIdentitySavedAttachmentCountsContractTests
    : SharedHostTest<DocumentEmailIdentityChildrenHost>, IClassFixture<DocumentEmailIdentityChildrenHost>
{
    // bff-test-host-sharing-r1 task 031: one host for the class (the saved-attachments host). Each test states the doubles it used to hand to a
    // host of its own (Host(Fixture, ..)); the fixture unsets them before the next test.
    public DocumentEmailIdentitySavedAttachmentCountsContractTests(DocumentEmailIdentityChildrenHost fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task ResolveEmail_CountsTheSavedDocumentsOfEachName_AndKeepsTheNamesAsBefore()
    {
        var emlId = Guid.NewGuid();
        var first = Child("report.pdf", fileName: "report.pdf");
        var second = Child("report.pdf", fileName: "report.pdf");
        var brief = Child("brief.pdf", fileName: "brief.pdf");

        var host = Host(Fixture, emlId, Readable(emlId, first, second, brief), children: new[] { first, second, brief });
        var body = await Resolve(host);

        Names(body).Should().BeEquivalentTo(new[] { "report.pdf", "brief.pdf" }, "savedAttachmentNames keeps its exact meaning");
        Counts(body).Should().BeEquivalentTo(new Dictionary<string, int> { ["report.pdf"] = 2, ["brief.pdf"] = 1 });
    }

    [Fact]
    public async Task ResolveEmail_CountKeys_AreCaseInsensitive_OnePerName_InTheFirstSpellingSeen()
    {
        var emlId = Guid.NewGuid();
        var upper = Child("Report.PDF", fileName: "Report.PDF");
        var lower = Child("report.pdf", fileName: "report.pdf");

        var host = Host(Fixture, emlId, Readable(emlId, upper, lower), children: new[] { upper, lower });

        Counts(await Resolve(host)).Should().Equal(new Dictionary<string, int> { ["Report.PDF"] = 2 });
    }

    [Fact]
    public async Task ResolveEmail_DoesNotCountADocumentTheCallerMayNotRead()
    {
        var emlId = Guid.NewGuid();
        var readable = Child("report.pdf");
        var hidden = Child("report.pdf");
        var rights = Readable(emlId, readable);
        rights[Guid.Parse(hidden.Id)] = AccessRights.None;

        var host = Host(Fixture, emlId, rights, children: new[] { readable, hidden });

        Counts(await Resolve(host)).Should().Equal(new Dictionary<string, int> { ["report.pdf"] = 1 });
    }

    [Fact]
    public async Task ResolveEmail_WithNoSavedChildren_AnswersAnEmptyObject()
    {
        var emlId = Guid.NewGuid();

        var host = Host(Fixture, emlId, new() { [emlId] = AccessRights.Read }, children: Array.Empty<DocumentEntity>());
        var body = await Resolve(host);

        body.GetProperty("savedAttachmentCounts").EnumerateObject().Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveEmail_WhenTheChildReadFails_OmitsTheCountsWithTheNames()
    {
        var emlId = Guid.NewGuid();

        var host = Host(Fixture, emlId, new() { [emlId] = AccessRights.Read }, children: null);
        var body = await Resolve(host);

        body.TryGetProperty("savedAttachmentNames", out _).Should().BeFalse();
        body.TryGetProperty("savedAttachmentCounts", out _).Should().BeFalse("present exactly when savedAttachmentNames is");
    }

    [Fact]
    public async Task ResolveEmail_WhenAChildsCheckFaults_OmitsTheCounts()
    {
        var emlId = Guid.NewGuid();
        var readable = Child("report.pdf");
        var faulting = Child("report.pdf");

        var host = Host(Fixture, emlId, Readable(emlId, readable), children: new[] { readable, faulting }, faultFor: Guid.Parse(faulting.Id));
        var response = await Client(host).PostAsJsonAsync(Route, new { internetMessageId = MessageId });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        body.TryGetProperty("savedAttachmentCounts", out _).Should().BeFalse("a check that did not decide says nothing");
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
