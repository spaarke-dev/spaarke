using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// The stored name of an Office email save (spaarkeai-word-add-in-r1 task 046 (b); owner decision 2026-09-15, B2).
/// </summary>
/// <remarks>
/// <para><b>The failure mode.</b> The <c>.eml</c> name was <c>{yyyy-MM-dd}_{subject}.eml</c>, and the create upload
/// is PATH-keyed under <c>Replace</c>. So a second email with the same subject and date, filed into the same container,
/// landed on the first email's item and silently replaced its file.</para>
/// <para><b>The rule.</b> A SYSTEM-DERIVED name (the email's own subject) is stored with a short unique suffix. A name
/// the user TYPED in the pane's Document Name box is never changed, and neither is an older client's name, which may
/// have been typed. <c>sprk_documentname</c> keeps the readable name in every case; only the stored file (the SPE item
/// and <c>sprk_filename</c>) carries the suffix.</para>
/// <para>Module-boundary doubles only (ADR-038 §4): the real route and <c>OfficeService</c> over
/// <see cref="OfficeVersionSaveWorld"/>, whose drive is path-keyed exactly as the facade is.</para>
/// </remarks>
[Trait("status", "repaired")]
public class OfficeEmailSaveNamingTests
    : SharedHostTest<OfficeVersionSaveSharedHost>, IClassFixture<OfficeVersionSaveSharedHost>
{
    // bff-test-host-sharing-r1 task 012: one host for the class; each test takes a fresh world (Fixture.UseNewWorld()), and the
    // fixture empties the distributed and memory caches between tests, so no idempotency replay or finalization mark leaks.
    public OfficeEmailSaveNamingTests(OfficeVersionSaveSharedHost fixture)
        : base(fixture)
    {
    }

    /// <summary>The readable name for subject "Re: Filing" sent 2026-09-14 (':' is stripped by the sanitizer).</summary>
    private const string ReadableName = "2026-09-14_Re Filing.eml";

    private const string SuffixedNamePattern = @"^2026-09-14_Re Filing_[0-9a-f]{8}\.eml$";

    private static readonly DateTimeOffset Sent = new(2026, 9, 14, 9, 30, 0, TimeSpan.Zero);

    private static SaveEntityReference NewRecord() => new() { EntityType = "matter", EntityId = Guid.NewGuid() };

    private static SaveRequest EmailSave(SaveEntityReference record, string messageId, string body, bool systemNamed) => new()
    {
        ContentType = SaveContentType.Email,
        TargetEntity = record,
        Email = new EmailMetadata
        {
            Subject = "Re: Filing",
            SenderEmail = "counsel@test.com",
            SentDate = Sent,
            InternetMessageId = messageId,
            Body = body,
            IsNameSystemDerived = systemNamed,
        },
    };

    private static List<OfficeVersionSaveWorld.SpeItem> EmlItems(OfficeVersionSaveWorld world) =>
        world.SpeItems.Values.Where(i => i.Name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)).ToList();

    [Fact]
    public async Task TwoSystemNamedEmailSaves_WithTheSameSubjectAndDate_ToTheSameContainer_ProduceTwoDistinctFiles()
    {
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var record = NewRecord();

        (await client.PostAsJsonAsync("/api/office/save", EmailSave(record, "<first@test.com>", "First reply.", systemNamed: true)))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await client.PostAsJsonAsync("/api/office/save", EmailSave(record, "<second@test.com>", "Second reply.", systemNamed: true)))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);

        var items = EmlItems(world);
        items.Should().HaveCount(2, "two different emails are two files");
        items.Should().OnlyContain(i => i.Versions.Count == 1, "neither save wrote over the other's file");
        items.Should().ContainSingle(i => Encoding.UTF8.GetString(i.Versions[0]).Contains("First reply."));
        items.Should().ContainSingle(i => Encoding.UTF8.GetString(i.Versions[0]).Contains("Second reply."));
        items.Select(i => i.Name).Should().OnlyContain(n => System.Text.RegularExpressions.Regex.IsMatch(n, SuffixedNamePattern));
        world.Documents.Values.Select(r => r.ItemId).Should().BeEquivalentTo(
            items.Select(i => i.Id), "each email's document points at its own file");
    }

    [Theory]
    [InlineData(false)] // the pane, when the user typed the Document Name
    [InlineData(null)]  // an older client that does not send the flag
    public async Task EmailSave_WhoseNameIsNotSystemDerived_IsStoredUnderTheReadableNameUnchanged(bool? flag)
    {
        var world = Fixture.UseNewWorld();
        var body = JsonSerializer.SerializeToNode(
            EmailSave(NewRecord(), "<typed@test.com>", "Typed.", systemNamed: false),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        if (flag is null)
        {
            body["email"]!.AsObject().Remove("isNameSystemDerived").Should().BeTrue(
                "precondition: the older client's body carries no flag at all");
        }

        var response = await Fixture.CreateClient().PostAsync(
            "/api/office/save", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        EmlItems(world).Should().ContainSingle().Which.Name.Should().Be(
            ReadableName, "a name the user typed is never changed automatically");
        world.CreatedDocumentNames.Should().ContainSingle().Which.Should().Be(ReadableName);
        world.DocumentUpdates.Where(u => u.Update.FileName is not null)
            .Should().ContainSingle().Which.Update.FileName.Should().Be(ReadableName);
    }

    [Fact]
    public async Task EmailSave_WithATypedDocumentName_NamesTheFileOnly_AndKeepsTheEmailsOwnSubject_Issue2416()
    {
        // #2416 (owner's Outlook check on dev, 2026-10-28): the typed Document Name used to travel as the subject, so it
        // replaced the email's subject in the .eml header, sprk_emailsubject and the communication.
        var world = Fixture.UseNewWorld();
        var request = EmailSave(NewRecord(), "<named@test.com>", "Named.", systemNamed: false);
        request = request with { Email = request.Email! with { DocumentName = "  Email Saved 10-28  " } };

        var response = await Fixture.CreateClient().PostAsJsonAsync("/api/office/save", request);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        const string typedName = "2026-09-14_Email Saved 10-28.eml";
        var stored = EmlItems(world).Should().ContainSingle().Subject;
        stored.Name.Should().Be(typedName, "the typed name names the file, unchanged");
        world.CreatedDocumentNames.Should().ContainSingle().Which.Should().Be(typedName);
        Encoding.UTF8.GetString(stored.Versions[0]).Should().Contain("Subject: Re: Filing", "the saved email keeps its own subject")
            .And.NotContain("Email Saved 10-28\r\n");
        world.DocumentUpdates.Where(u => u.Update.EmailSubject is not null)
            .Should().ContainSingle().Which.Update.EmailSubject.Should().Be("Re: Filing");
        world.CreatedDocumentDescriptions.Should().ContainSingle().Which.Should().Be(
            "Re: Filing", "sprk_documentdescription is the email's subject, not the typed name");
    }

    [Fact]
    public async Task EmailSave_WithABlankTypedDocumentName_FallsBackToTheSubject_WithTheUniqueSuffix_Issue2416()
    {
        // A whitespace-only typed name is no name: the file is named from the subject, so it is system-derived and
        // must carry the suffix, or a second same-subject, same-date email would be refused as a collision.
        var world = Fixture.UseNewWorld();
        var request = EmailSave(NewRecord(), "<blank@test.com>", "Blank.", systemNamed: false);
        request = request with { Email = request.Email! with { DocumentName = "   " } };

        var response = await Fixture.CreateClient().PostAsJsonAsync("/api/office/save", request);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        EmlItems(world).Should().ContainSingle().Which.Name.Should().MatchRegex(SuffixedNamePattern);
        world.CreatedDocumentNames.Should().ContainSingle().Which.Should().Be(ReadableName);
    }

    [Fact]
    public async Task IdlessEmailSaves_UnderTwoTypedNames_AreTwoOperations_AndARetryIsStillOne_Issue2416()
    {
        // A draft has no Message-ID, so the idempotency key falls back to the subject. Before #2416 the typed name WAS
        // the subject; now it travels separately and must stay in the key, or the second save is answered "Duplicate".
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var record = NewRecord();
        SaveRequest Named(string name)
        {
            var r = EmailSave(record, null!, "Draft.", systemNamed: false);
            return r with { Email = r.Email! with { DocumentName = name } };
        }

        (await client.PostAsJsonAsync("/api/office/save", Named("First copy"))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await client.PostAsJsonAsync("/api/office/save", Named("Second copy"))).StatusCode.Should().Be(
            HttpStatusCode.Accepted, "a different typed name is a different operation");
        (await client.PostAsJsonAsync("/api/office/save", Named("Second copy"))).StatusCode.Should().Be(
            HttpStatusCode.OK, "the identical retry is answered as a duplicate");

        world.Jobs.Select(j => j.IdempotencyKey).Distinct().Should().HaveCount(2,
            "two typed names are two operations; the identical retry de-duplicates");
    }

    [Fact]
    public async Task SystemNamedEmailSave_SuffixesOnlyTheStoredFile_AndKeepsTheDocumentNameReadable()
    {
        var world = Fixture.UseNewWorld();

        var response = await Fixture.CreateClient().PostAsJsonAsync(
            "/api/office/save", EmailSave(NewRecord(), "<only@test.com>", "Only.", systemNamed: true));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var stored = EmlItems(world).Should().ContainSingle().Subject;
        stored.Name.Should().MatchRegex(SuffixedNamePattern, "the stored file carries the unique suffix");
        world.CreatedDocumentNames.Should().ContainSingle().Which.Should().Be(
            ReadableName, "sprk_documentname is the readable name, with no suffix");
        world.DocumentUpdates.Where(u => u.Update.FileName is not null)
            .Should().ContainSingle().Which.Update.FileName.Should().Be(
                stored.Name, "sprk_filename is the stored file's own name");
    }
}
