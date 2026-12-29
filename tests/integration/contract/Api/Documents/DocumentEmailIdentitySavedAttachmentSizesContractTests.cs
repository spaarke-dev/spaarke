using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Tests.Services.Documents;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Documents;

/// <summary>
/// spaarkeai-word-add-in-r1 task 157a (uac-r2 review S17): <c>POST /api/documents/resolve-email-identity</c>'s
/// <c>savedAttachmentFiles</c> gives, for each saved attachment document <c>savedAttachmentNames</c> already covers (so only documents
/// that passed the caller's <c>read</c> check), its attachment name and its file size, so the pane skips an attachment only when a
/// readable saved one has the same name and size.
/// </summary>
[Trait("status", "task-157a-word-add-in-r1")]
public sealed class DocumentEmailIdentitySavedAttachmentSizesContractTests
    : SharedHostTest<DocumentEmailIdentityChildrenHost>, IClassFixture<DocumentEmailIdentityChildrenHost>
{
    public DocumentEmailIdentitySavedAttachmentSizesContractTests(DocumentEmailIdentityChildrenHost fixture)
        : base(fixture)
    {
    }

    private const string Route = "/api/documents/resolve-email-identity";
    private const string MessageId = "<CAF0-157-sizes@mail.example.com>";

    // ── Must fire ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SavedEmail_ListsEachReadableChild_WithItsNameAndSize()
    {
        var emlId = Guid.NewGuid();
        var first = Child("Settlement terms.pdf", size: 48213);
        var second = Child("Settlement terms.pdf", size: 1024);
        var host = Host(eml: emlId, children: new[] { first, second }, standalone: Array.Empty<Entity>(),
            readable: new[] { emlId, Guid.Parse(first.Id), Guid.Parse(second.Id) });

        var body = await Resolve(host);

        Files(body).Should().BeEquivalentTo(new[] { ("Settlement terms.pdf", (long?)48213), ("Settlement terms.pdf", (long?)1024) });
    }

    [Fact]
    public async Task NoSavedEmail_ListsTheReadableStandaloneAttachment_WithTheSizeTheLookupReads()
    {
        var standalone = Standalone("Exhibit A.pdf", size: 77777);
        QueryExpression? captured = null;
        var host = Host(eml: null, children: null, standalone: new[] { standalone }, readable: new[] { standalone.Id },
            onStandaloneQuery: q => captured = q);

        var body = await Resolve(host);

        body.GetProperty("reason").GetString().Should().Be("not_saved");
        Files(body).Should().Equal(("Exhibit A.pdf", (long?)77777));
        captured!.ColumnSet.Columns.Should().Contain("sprk_filesize");
    }

    [Fact]
    public async Task ADocumentWithNoRecordedSize_IsListed_WithoutASize()
    {
        var standalone = Standalone("Exhibit A.pdf", size: null);
        var host = Host(eml: null, children: null, standalone: new[] { standalone }, readable: new[] { standalone.Id });

        var body = await Resolve(host);

        var entry = body.GetProperty("savedAttachmentFiles").EnumerateArray().Should().ContainSingle().Subject;
        entry.GetProperty("name").GetString().Should().Be("Exhibit A.pdf");
        entry.TryGetProperty("size", out _).Should().BeFalse();
    }

    // ── Task 171: a document the email was sent with is already saved, though it is no child of the .eml ─────────────────

    [Fact]
    public async Task T171_SavedEmail_ListsTheDocumentItWasSentWith_UnderTheAttachmentsName_AfterTheChildren()
    {
        var emlId = Guid.NewGuid();
        var child = Child("Exhibit A.pdf", size: 1024);
        var sent = Guid.NewGuid();
        QueryExpression? captured = null;
        var host = Host(eml: emlId, children: new[] { child }, standalone: Array.Empty<Entity>(),
            readable: new[] { emlId, Guid.Parse(child.Id), sent },
            sentWith: new[] { SentWith(sent, "Timesheet.docx", 53797), SentWith(Guid.Parse(child.Id), "Exhibit A.pdf", 1024) },
            onSentWithQuery: q => captured = q);

        var body = await Resolve(host);

        Files(body).Should().BeEquivalentTo(new[] { ("Exhibit A.pdf", (long?)1024), ("Timesheet.docx", (long?)53797) });
        captured!.Criteria.Conditions.Should().ContainSingle(c => c.AttributeName == "sprk_communication")
            .Which.Values.Should().Equal(SentC);
    }

    [Fact]
    public async Task T171_TheArchivedCopyOfAnAttachment_AndTheDocumentItWasSentFrom_CountOnce()
    {
        // Two different files named report.pdf were sent; the caller reads the copy and the source of the first only.
        var emlId = Guid.NewGuid();
        var copy = Standalone("report.pdf", size: null);
        var source = Guid.NewGuid();
        var host = Host(eml: emlId, children: Array.Empty<DocumentEntity>(), standalone: new[] { copy },
            readable: new[] { emlId, copy.Id, source },
            sentWith: new[] { SentWith(source, "report.pdf", 500), SentWith(Guid.NewGuid(), "report.pdf", 900) });

        var body = await Resolve(host);

        body.GetProperty("savedAttachmentFiles").GetArrayLength().Should().Be(1, "the second report.pdf is not known to be saved");
    }

    [Theory]
    [InlineData(null, 1)] // the archived copy, which records no size: the same attachment
    [InlineData(500, 1)] // a saved attachment of the source's size: the same file
    [InlineData(501, 2)] // another file (the source changed since, and the sent file was then added): both are saved
    public async Task T171_ASavedAttachment_StandsForTheDocumentItWasSentFrom_UnlessItsSizeDiffers(int? savedSize, int expected)
    {
        var emlId = Guid.NewGuid();
        var saved = Child("report.pdf", savedSize);
        var source = Guid.NewGuid();
        var host = Host(eml: emlId, children: new[] { saved }, standalone: Array.Empty<Entity>(),
            readable: new[] { emlId, Guid.Parse(saved.Id), source }, sentWith: new[] { SentWith(source, "report.pdf", 500) });

        var body = await Resolve(host);

        body.GetProperty("savedAttachmentFiles").GetArrayLength().Should().Be(expected);
    }

    [Fact]
    public async Task T171_ADocumentSentWithTheEmail_ThatTheCallerMayNotRead_OrWithNoSize_IsNotListed()
    {
        var emlId = Guid.NewGuid();
        var unsized = Guid.NewGuid();
        var host = Host(eml: emlId, children: Array.Empty<DocumentEntity>(), standalone: Array.Empty<Entity>(),
            readable: new[] { emlId, unsized },
            sentWith: new[] { SentWith(Guid.NewGuid(), "Hidden.docx", 10), SentWith(unsized, "Unsized.docx", null) });

        var raw = await RawResolve(host);

        raw.Should().NotContain("Hidden.docx").And.NotContain("Unsized.docx");
    }

    [Fact]
    public async Task T171_TheDocumentsTheEmailWasSentWithCannotBeRead_TheNamesAndSizesAreOmitted()
    {
        var emlId = Guid.NewGuid();
        var child = Child("Exhibit A.pdf", size: 1024);
        var host = Host(eml: emlId, children: new[] { child }, standalone: Array.Empty<Entity>(),
            readable: new[] { emlId, Guid.Parse(child.Id) }, sentWith: null, hasCommunication: true);

        var body = await Resolve(host);

        body.TryGetProperty("savedAttachmentNames", out _).Should().BeFalse();
        body.TryGetProperty("savedAttachmentFiles", out _).Should().BeFalse();
    }

    // ── Must not fire ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ADocumentTheCallerMayNotRead_IsNotListed_SoItCannotSkipASave()
    {
        var readable = Standalone("Exhibit A.pdf", size: 100);
        var hidden = Standalone("Exhibit A.pdf", size: 200);
        var host = Host(eml: null, children: null, standalone: new[] { readable, hidden }, readable: new[] { readable.Id });

        var raw = await RawResolve(host);

        Files(JsonDocument.Parse(raw).RootElement).Should().Equal(("Exhibit A.pdf", (long?)100));
    }

    [Fact]
    public async Task WhenTheAttachmentsCannotBeRead_TheSizesAreOmitted_WithTheNames()
    {
        var host = Host(eml: null, children: null, standalone: null, readable: Array.Empty<Guid>());

        var body = await Resolve(host);

        body.TryGetProperty("savedAttachmentNames", out _).Should().BeFalse();
        body.TryGetProperty("savedAttachmentFiles", out _).Should().BeFalse();
    }

    [Fact]
    public async Task NoSavedAttachment_TheNotSavedAnswer_CarriesNoSizes()
    {
        var host = Host(eml: null, children: null, standalone: Array.Empty<Entity>(), readable: Array.Empty<Guid>());

        var raw = await RawResolve(host);

        raw.Should().NotContain("savedAttachmentFiles");
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    private static DocumentEntity Child(string name, long? size, string? fileName = null) => new()
    {
        Id = Guid.NewGuid().ToString("D"),
        Name = name,
        FileName = fileName ?? name,
        FileSize = size,
    };

    private static readonly Guid SentC = Guid.Parse("17100000-0000-4000-8000-0000000000c1");

    /// <summary>An attachment row of the email, joined to the document it was sent from.</summary>
    private static Entity SentWith(Guid document, string name, int? size)
    {
        var row = new Entity("sprk_communicationattachment", Guid.NewGuid())
        {
            ["sprk_name"] = name,
            ["sprk_document"] = new EntityReference("sprk_document", document),
        };
        if (size is { } bytes)
            row["doc.sprk_filesize"] = new AliasedValue("sprk_document", "sprk_filesize", bytes);
        return row;
    }

    private static Entity Standalone(string name, int? size)
    {
        var row = new Entity("sprk_document", Guid.NewGuid()) { ["sprk_documentname"] = name, ["sprk_filename"] = name };
        if (size is { } bytes)
            row["sprk_filesize"] = bytes;
        return row;
    }

    private static List<(string Name, long? Size)> Files(JsonElement body) =>
        body.GetProperty("savedAttachmentFiles").EnumerateArray()
            .Select(e => (e.GetProperty("name").GetString()!, e.TryGetProperty("size", out var s) ? s.GetInt64() : (long?)null))
            .ToList();

    /// <param name="sentWith">Task 171: the email's attachment rows; <see langword="null"/> with <paramref name="hasCommunication"/> = the read throws.</param>
    /// <param name="standalone">The standalone lookup's answer; <see langword="null"/> = the read throws.</param>
    private WebApplicationFactory<Program> Host(
        Guid? eml, DocumentEntity[]? children, Entity[]? standalone, IEnumerable<Guid> readable,
        Action<QueryExpression>? onStandaloneQuery = null, Entity[]? sentWith = null, bool hasCommunication = false,
        Action<QueryExpression>? onSentWithQuery = null)
    {
        hasCommunication |= sentWith is not null;
        var entityService = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entityService
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsArchiveLookup(q)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(eml is { } emlId
                ? new List<Entity>
                {
                    hasCommunication
                        ? DocumentEmailIdentityResolutionTests.Row(
                            emlId, ("sprk_relatedcommunication", new EntityReference("sprk_communication", SentC)))
                        : DocumentEmailIdentityResolutionTests.Row(emlId),
                }
                : new List<Entity>()));
        var standaloneRead = entityService
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsStandaloneLookup(q)), It.IsAny<CancellationToken>()))
            .Callback((QueryExpression q, CancellationToken _) => onStandaloneQuery?.Invoke(q));
        if (standalone is null)
            standaloneRead.ThrowsAsync(new HttpRequestException("Dataverse unavailable"));
        else
            standaloneRead.ReturnsAsync(new EntityCollection(standalone.ToList()));
        entityService
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());

        if (hasCommunication)
        {
            var sentWithRead = entityService
                .Setup(e => e.RetrieveMultipleAsync(
                    It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationattachment"), It.IsAny<CancellationToken>()))
                .Callback((QueryExpression q, CancellationToken _) => onSentWithQuery?.Invoke(q));
            if (sentWith is null)
                sentWithRead.ThrowsAsync(new HttpRequestException("Dataverse unavailable"));
            else
                sentWithRead.ReturnsAsync(new EntityCollection(sentWith.ToList()));
        }

        var allowed = readable.ToHashSet();
        var accessSource = new Mock<IAccessDataSource>();
        accessSource
            .Setup(a => a.GetUserAccessAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string user, string resourceId, string? _, CancellationToken _) => new AccessSnapshot
            {
                UserId = user,
                ResourceId = resourceId,
                AccessRights = allowed.Contains(Guid.Parse(resourceId)) ? AccessRights.Read : AccessRights.None,
            });

        var documents = new Mock<IDataverseService>();
        if (eml is { } parent)
        {
            documents
                .Setup(d => d.GetDocumentsByParentAsync(parent, It.IsAny<CancellationToken>()))
                .ReturnsAsync((children ?? Array.Empty<DocumentEntity>()).ToList());
        }

        Fixture.Dataverse.Set(documents.Object);
        Fixture.Narrowing.Reset();

        return Fixture.Use(
            // Placeholder: this route never reaches SharePoint Embedded.
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor("unused-drive", "unused-item")),
            entityService,
            accessSource);
    }

    private static bool IsArchiveLookup(QueryExpression q) =>
        q.EntityName == "sprk_document"
        && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_isemailarchive" && c.Operator == ConditionOperator.Equal
            && Equals(c.Values.SingleOrDefault(), true));

    private static bool IsStandaloneLookup(QueryExpression q) =>
        q.EntityName == "sprk_document"
        && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_parentdocument" && c.Operator == ConditionOperator.Null);

    private static async Task<string> RawResolve(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        var response = await client.PostAsJsonAsync(Route, new { internetMessageId = MessageId });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<JsonElement> Resolve(WebApplicationFactory<Program> host) =>
        JsonDocument.Parse(await RawResolve(host)).RootElement.Clone();
}
