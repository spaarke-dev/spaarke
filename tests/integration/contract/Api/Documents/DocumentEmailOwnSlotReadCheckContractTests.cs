using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.Services.Documents;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Documents;

/// <summary>
/// spaarkeai-word-add-in-r1 task 154 (R1): the identity route never shows a record name from an email document's own slot
/// to a caller who cannot read that record. An email document (one carrying <c>sprk_relatedcommunication</c>) is filed
/// and accessed through its communication, so the document's authorization does not cover the record in its slot; the
/// slot is shown only on the caller's own Read, like a record derived through the communication. The mirror itself
/// writes only <c>sprk_related*</c>, which the identity route never reads as the document's own.
/// </summary>
/// <remarks>Drives <c>GET /api/documents/{id}/identity</c> through <see cref="DocumentIdentityTestWebAppFactory"/>; the
/// URL and email routes share the same row-to-identity step.</remarks>
public class DocumentEmailOwnSlotReadCheckContractTests
    : SharedHostTest<DocumentEmailOwnSlotHost>, IClassFixture<DocumentEmailOwnSlotHost>
{
    // bff-test-host-sharing-r1 task 031: one host for the class (DocumentEmailOwnSlotHost, the shared mode of task 032's factory with a strict probe
    // slot: every test of this class replaced the probe). Each test states the doubles it used to hand to a host of its own (Fixture.Use(..) in
    // GetIdentity); the fixture unsets them before the next test, and a test that forgot the probe throws SlotNotSetException.
    public DocumentEmailOwnSlotReadCheckContractTests(DocumentEmailOwnSlotHost fixture)
        : base(fixture)
    {
    }

    private const string MatterNumber = "MAT-000042";

    public static TheoryData<AccessRights> RightsWithoutRead => new()
    {
        AccessRights.None,
        AccessRights.Write | AccessRights.AppendTo,
    };

    [Theory]
    [MemberData(nameof(RightsWithoutRead))]
    public async Task EmailDocumentOwnSlot_WhenTheCallerMayNotReadTheRecord_IsWithheld_WithNothingOfTheRecordInTheAnswer(
        AccessRights rights)
    {
        var documentId = Guid.NewGuid();
        var matterId = Guid.NewGuid();
        // STRICT: neither the communication nor the matter's display read is set up; neither may run.
        var entityService = Document(documentId, communicationId: Guid.NewGuid(), ("sprk_matter", Matter(matterId)));
        var probe = Probe();
        probe.Setup(p => p.GetCallerRightsAsync("test-token", "sprk_matters", matterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(rights);

        var response = await GetIdentity(documentId, entityService, probe);

        await ShouldBeWithheld(response, documentId, matterId);
    }

    [Fact]
    public async Task EmailDocumentOwnSlot_WhenTheAccessCheckFails_IsWithheld()
    {
        var documentId = Guid.NewGuid();
        var matterId = Guid.NewGuid();
        var entityService = Document(documentId, communicationId: Guid.NewGuid(), ("sprk_matter", Matter(matterId)));
        var probe = Probe();
        probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Dataverse is unreachable."));

        var response = await GetIdentity(documentId, entityService, probe);

        await ShouldBeWithheld(response, documentId, matterId);
    }

    [Fact]
    public async Task ADocumentSavedUnderAnArchive_WithOnlyAParentLink_WhenTheCallerMayNotReadTheRecord_IsWithheld()
    {
        // Review F1: an attachment saved under its .eml carries sprk_parentdocument and no sprk_relatedcommunication. The mirror
        // files it with its communication, so its own slot is Read-checked too. The document read answers ONLY the columns the
        // route asks for, so the route must ask for sprk_parentdocument.
        var documentId = Guid.NewGuid();
        var matterId = Guid.NewGuid();
        var stored = new Entity("sprk_document", documentId)
        {
            ["sprk_documentname"] = "Schedule.pdf",
            ["sprk_filename"] = "Schedule.pdf",
            ["sprk_parentdocument"] = new EntityReference("sprk_document", Guid.NewGuid()),
            ["sprk_matter"] = Matter(matterId),
        };
        var entityService = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entityService
            .Setup(e => e.RetrieveAsync("sprk_document", documentId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid _, string[] columns, CancellationToken _) =>
            {
                var answered = new Entity("sprk_document", documentId);
                foreach (var column in columns.Where(stored.Attributes.ContainsKey))
                    answered[column] = stored[column];
                return answered;
            });
        var probe = Probe();
        probe.Setup(p => p.GetCallerRightsAsync("test-token", "sprk_matters", matterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccessRights.None);

        var response = await GetIdentity(documentId, entityService, probe);

        await ShouldBeWithheld(response, documentId, matterId);
    }

    [Fact]
    public async Task NonEmailDocumentOwnSlot_IsShown_WithoutAskingTheProbe()
    {
        var documentId = Guid.NewGuid();
        var matterId = Guid.NewGuid();
        var entityService = Document(documentId, communicationId: null, ("sprk_matter", Matter(matterId)));
        MatterDisplay(entityService, matterId);
        // STRICT and EMPTY: a document's own slot is covered by the document's authorization.
        var probe = Probe();

        var response = await GetIdentity(documentId, entityService, probe);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("relatedRecord").GetProperty("id").GetString().Should().Be(matterId.ToString("D"));
        IdentityJson.RelatedRecordWithheld(body).Should().BeNull();
    }

    [Fact]
    public async Task EmailDocumentMirroredRelatedSlot_IsNeverReadAsItsOwn_TheCardComesFromTheCommunication()
    {
        var documentId = Guid.NewGuid();
        var communicationId = Guid.NewGuid();
        var matterId = Guid.NewGuid();
        var staleMatterId = Guid.NewGuid();
        var entityService = Document(
            documentId, communicationId, ("sprk_relatedmatter", new EntityReference("sprk_matter", staleMatterId) { Name = "MAT-999999" }));
        entityService
            .Setup(e => e.RetrieveAsync("sprk_communication", communicationId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_communication", communicationId) { ["sprk_regardingmatter"] = Matter(matterId) });
        MatterDisplay(entityService, matterId);
        // STRICT: only the communication's record may be asked about, never the related slot's.
        var probe = Probe();
        probe.Setup(p => p.GetCallerRightsAsync("test-token", "sprk_matters", matterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccessRights.Read);

        var response = await GetIdentity(documentId, entityService, probe);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var raw = await response.Content.ReadAsStringAsync();
        raw.Should().NotContain(staleMatterId.ToString("D")).And.NotContain("MAT-999999");
        using var json = JsonDocument.Parse(raw);
        json.RootElement.GetProperty("relatedRecord").GetProperty("id").GetString().Should().Be(matterId.ToString("D"));
    }

    // ── helpers ───────────────────────────────────────────────────────────────────────────────

    private static EntityReference Matter(Guid matterId) => new("sprk_matter", matterId) { Name = MatterNumber };

    private static async Task ShouldBeWithheld(HttpResponseMessage response, Guid documentId, Guid matterId)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, "a record the caller may not see never fails the answer");
        var raw = await response.Content.ReadAsStringAsync();
        raw.Should().NotContain(MatterNumber).And.NotContain(matterId.ToString("D"));
        using var json = JsonDocument.Parse(raw);
        var body = json.RootElement;
        body.GetProperty("documentId").GetString().Should().Be(documentId.ToString("D"));
        body.GetProperty("relatedRecord").ValueKind.Should().Be(JsonValueKind.Null);
        IdentityJson.RelatedRecordWithheld(body).Should().BeTrue("the document IS filed; the pane must not offer filing it again");
    }

    /// <summary>The by-id route's document read (STRICT), with the given lookups and an optional communication link.</summary>
    private static Mock<IGenericEntityService> Document(
        Guid documentId, Guid? communicationId, params (string Attribute, EntityReference Reference)[] lookups)
    {
        var row = new Entity("sprk_document", documentId)
        {
            ["sprk_documentname"] = "RE: Discovery schedule",
            ["sprk_filename"] = "RE_ Discovery schedule_a1b2.eml",
        };
        if (communicationId is { } communication)
            row["sprk_relatedcommunication"] = new EntityReference("sprk_communication", communication);
        foreach (var (attribute, reference) in lookups)
            row[attribute] = reference;

        var entityService = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entityService
            .Setup(e => e.RetrieveAsync("sprk_document", documentId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(row);
        return entityService;
    }

    private static void MatterDisplay(Mock<IGenericEntityService> entityService, Guid matterId)
        => entityService
            .Setup(e => e.RetrieveAsync(
                "sprk_matter", matterId, It.Is<string[]>(c => c.Length == 1 && c[0] == "sprk_mattername"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_matter", matterId) { ["sprk_mattername"] = "Acme v Globex" });

    /// <summary>A STRICT caller-rights probe: any question a test does not set up fails it.</summary>
    private static Mock<CallerRecordAccessProbe> Probe()
        => new(
            MockBehavior.Strict,
            new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);

    private async Task<HttpResponseMessage> GetIdentity(
        Guid documentId, Mock<IGenericEntityService> entityService, Mock<CallerRecordAccessProbe> probe)
    {
        var accessSource = new Mock<IAccessDataSource>();
        accessSource
            .Setup(a => a.GetUserAccessAsync(
                It.IsAny<string>(), documentId.ToString("D"), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessSnapshot
            {
                UserId = "caller",
                ResourceId = documentId.ToString("D"),
                AccessRights = AccessRights.Read,
            });

        var factory = Fixture.Use(
            // Placeholder: this route never reaches SharePoint Embedded.
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor("unused-drive", "unused-item")),
            entityService,
            accessSource,
            probe);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        var response = await client.GetAsync($"/api/documents/{documentId:D}/identity");
        await response.Content.LoadIntoBufferAsync();
        return response;
    }
}
