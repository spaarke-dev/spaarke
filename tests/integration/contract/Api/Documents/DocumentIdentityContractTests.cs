using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Tests.Services.Documents;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Documents;

/// <summary>
/// Contract coverage for <c>POST /api/documents/resolve-identity</c> (task 012, FR-01), added by task 016.
/// </summary>
/// <remarks>
/// <para><b>Scope, relative to the existing unit coverage.</b>
/// <see cref="Sprk.Bff.Api.Tests.Filters.DocumentUrlIdentityFilterTests"/> and
/// <see cref="DocumentUrlIdentityResolutionTests"/> already pin every Graph/Dataverse classification branch
/// (malformed URL, local file, not-resolvable, resolved, drive conflict) at the unit level, with a filter
/// invoked directly rather than through a real HTTP pipeline. <see cref="DocumentUrlIdentityFilterTests"/>'s
/// own type doc says the 403-with-no-metadata decision "is exercised end-to-end by the route's contract test
/// (task 016)" — this file is that test: it proves the FULL pipeline (real routing, both endpoint filters in
/// their registered order, real authentication, real JSON serialization) for the cases the acceptance criteria
/// name — not every branch a unit test already owns.</para>
/// <para><b>Fixture.</b> <see cref="DocumentIdentityTestWebAppFactory"/> inherits <see cref="CustomWebAppFactory"/>
/// (the project's general-purpose BFF test host — FakeAuthHandler, baseline boot config, stub token credential)
/// and layers three additional module-boundary doubles used ONLY by the two filters on this route: SpeFileStore
/// (ADR-007 seam, the established <c>Mock&lt;SpeFileStore&gt;</c> idiom — reusing
/// <see cref="DocumentUrlIdentityResolutionTests.Spe"/>/<see cref="DocumentUrlIdentityResolutionTests.ResolvedFor"/>
/// rather than a fourth copy, CLAUDE.md §11), <see cref="IGenericEntityService"/> (the Dataverse alternate-key
/// lookup), and <see cref="IAccessDataSource"/> (the authorization decision — same seam
/// <c>SearchIndexNameEndpointContractTests.PermissiveAccessDataSource</c> already established for a full/grant
/// answer; this file also needs a deny answer, so it uses <c>Mock&lt;IAccessDataSource&gt;</c> directly instead
/// of a second named fake class). None of these is <c>Mock&lt;HttpMessageHandler&gt;</c> (ADR-038 B1) — every
/// double sits at a module boundary the production code already names as a seam.</para>
/// <para><b>Auth.</b> <c>CustomWebAppFactory</c>'s <c>FakeAuthHandler</c> authenticates on the presence of ANY
/// <c>Authorization</c> header and fails (401) on its absence — so the unauthenticated case needs no separate
/// factory variant, just an unauthenticated client.</para>
/// </remarks>
public class DocumentIdentityContractTests
    : SharedHostTest<DocumentIdentitySharedHost>, IClassFixture<DocumentIdentitySharedHost>
{
    // bff-test-host-sharing-r1 task 032: one host for the class. Each test states the doubles it used to hand to a host of its own
    // (Fixture.Use(..)); the fixture unsets them before the next test, so a test never runs on the previous test's doubles.
    public DocumentIdentityContractTests(DocumentIdentitySharedHost fixture)
        : base(fixture)
    {
    }

    private const string DocumentUrl =
        "https://spaarke.sharepoint.com/contentstorage/CSP_585db4c8-8043-4676-965e-c92e45f07221/Document Library/Examiner report draft.docx";
    private const string DriveId = "b!yLMdWD2AdkaWXsktRe9yIW7Hn0uXvZVBnuXhwwvLvZWY-YU6-G3sQ7t6c1tKzXJM";
    private const string ItemId = "01BYE5RZ6QN3ZWBTUFOFD3GSPGOHDJD36K";

    [Fact]
    public async Task ResolveIdentity_ForASpaarkeDocumentTheCallerMayRead_Returns200WithIdentity()
    {
        var documentId = Guid.NewGuid();
        var entityService = ResolvingEntityService(documentId);
        var accessSource = GrantingAccessSource(documentId);

        var factory = Fixture.Use(
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor(DriveId, ItemId)),
            entityService,
            accessSource);
        var client = AuthenticatedClient(factory);

        var response = await client.PostAsJsonAsync(
            "/api/documents/resolve-identity", new { documentUrl = DocumentUrl });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("resolved").GetBoolean().Should().BeTrue();
        body.GetProperty("documentId").GetString().Should().Be(documentId.ToString("D"));
        body.GetProperty("documentName").GetString().Should().Be("Examiner report draft");
        body.GetProperty("fileName").GetString().Should().Be("Examiner report draft.docx");
        body.GetProperty("reason").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task ResolveIdentity_ForAFileNoSprkDocumentTracks_Returns200ResolvedFalse_NotA404OrError()
    {
        // The Graph side resolves (the file is real and the caller can reach it); Dataverse holds no
        // sprk_document for its item id — the "not_spaarke_document" answer, notes/012-identity-resolver-
        // decisions.md §2. A successful 200 — never a 404, never a ProblemDetails error.
        var entityService = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entityService
            .Setup(e => e.RetrieveByAlternateKeyAsync(
                "sprk_document", It.IsAny<KeyAttributeCollection>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(
                "Failed to retrieve sprk_document by alternate key: sprk_document not found with provided alternate key values."));

        var factory = Fixture.Use(
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor(DriveId, ItemId)),
            entityService,
            new Mock<IAccessDataSource>(MockBehavior.Strict)); // never reached — the filter short-circuits
        var client = AuthenticatedClient(factory);

        var response = await client.PostAsJsonAsync(
            "/api/documents/resolve-identity", new { documentUrl = DocumentUrl });

        response.StatusCode.Should().Be(HttpStatusCode.OK, "an unrecognized file is a SUCCESSFUL answer, not an error");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("resolved").GetBoolean().Should().BeFalse();
        body.GetProperty("reason").GetString().Should().Be("not_spaarke_document");
        body.GetProperty("documentId").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task ResolveIdentity_WhenUnauthenticated_Returns401()
    {
        var documentId = Guid.NewGuid();
        var factory = Fixture.Use(
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor(DriveId, ItemId)),
            ResolvingEntityService(documentId),
            GrantingAccessSource(documentId));
        // No Authorization header at all — FakeAuthHandler fails authentication, and the group's
        // RequireAuthorization() 401s before either endpoint filter runs.
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/documents/resolve-identity", new { documentUrl = DocumentUrl });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ResolveIdentity_WhenCallerLacksReadOnTheResolvedDocument_Returns403AndLeaksNoDocumentMetadata()
    {
        var documentId = Guid.NewGuid();
        var entityService = ResolvingEntityService(documentId);
        var accessSource = new Mock<IAccessDataSource>();
        accessSource
            .Setup(a => a.GetUserAccessAsync(
                It.IsAny<string>(), documentId.ToString("D"), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessSnapshot
            {
                UserId = "caller",
                ResourceId = documentId.ToString("D"),
                AccessRights = AccessRights.None, // resolvable, but the caller may not read the record
            });

        var factory = Fixture.Use(
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor(DriveId, ItemId)),
            entityService,
            accessSource);
        var client = AuthenticatedClient(factory);

        var response = await client.PostAsJsonAsync(
            "/api/documents/resolve-identity", new { documentUrl = DocumentUrl });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        // No document id, name or related record anywhere in the body — DocumentAuthorizationFilter denies
        // BEFORE the handler runs, and the handler is the only place document metadata enters a response
        // (notes/012-identity-resolver-decisions.md §4).
        var raw = await response.Content.ReadAsStringAsync();
        raw.Should().NotContain(documentId.ToString("D"));
        raw.Should().NotContain("Examiner report draft");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.TryGetProperty("documentId", out _).Should().BeFalse();
        body.TryGetProperty("documentName", out _).Should().BeFalse();
        body.TryGetProperty("relatedRecord", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-absolute-url")]
    public async Task ResolveIdentity_ForAMalformedOrEmptyUrl_Returns400ProblemDetails_NotA500(string url)
    {
        var documentId = Guid.NewGuid();
        // Neither mock is reached — DocumentUrlIdentityFilter's ParseDocumentUrl throws 400 before any
        // Graph or Dataverse call. Strict mocks make that provable: an unexpected call fails the test.
        var factory = Fixture.Use(
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor(DriveId, ItemId)),
            new Mock<IGenericEntityService>(MockBehavior.Strict),
            new Mock<IAccessDataSource>(MockBehavior.Strict));
        var client = AuthenticatedClient(factory);

        var response = await client.PostAsJsonAsync(
            "/api/documents/resolve-identity", new { documentUrl = url });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // FIXED 2026-09-17 (spaarkeai-word-add-in-r1 task 050, GitHub #975 / ISS-003): this assertion
        // was deliberately absent here (task 016) because MiddlewarePipelineExtensions.cs's global
        // exception handler served every SdapProblemException-driven response as "application/json"
        // instead of "application/problem+json" — contrary to ADR-019 (RFC 7807). Root cause + the
        // dedicated regression coverage: tests/integration/regression/Issue975_ProblemJsonContentTypeTests.cs.
        // Restored now that the header is fixed; the JSON body shape below is unchanged by that fix.
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("status").GetInt32().Should().Be(400);
        body.GetProperty("title").GetString().Should().NotBeNullOrEmpty();
        body.GetProperty("detail").GetString().Should().NotBeNullOrEmpty();
        body.GetProperty("type").GetString().Should().NotBeNullOrEmpty();
    }

    // ── Task 132 (review F4): the record a document is filed to THROUGH its communication ─────
    //
    // The email route's tests (DocumentEmailIdentityContractTests) pin the rule; these two prove the other routes that
    // share BuildIdentityResponseAsync apply it too, so the three cannot drift.

    [Fact]
    public async Task ResolveIdentity_ForAnArchiveWithNoSlot_ShowsTheCommunicationsRecord_WhenTheCallerMayReadIt()
    {
        var documentId = Guid.NewGuid();
        var communicationId = Guid.NewGuid();
        var matterId = Guid.NewGuid();
        var entityService = ResolvingEntityService(documentId, communicationId);
        FiledTo(entityService, communicationId, matterId);
        var probe = Probe(matterId, AccessRights.Read);

        var factory = Fixture.Use(
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor(DriveId, ItemId)),
            entityService, GrantingAccessSource(documentId), probe);
        var response = await AuthenticatedClient(factory).PostAsJsonAsync(
            "/api/documents/resolve-identity", new { documentUrl = DocumentUrl });

        await ShouldShowTheCard(response, documentId, matterId);
    }

    [Fact]
    public async Task ResolveIdentity_ForAnArchiveWithNoSlot_WhenTheCallerMayNotReadTheRecord_Returns200WithoutTheCard_AndSaysItIsWithheld()
    {
        var documentId = Guid.NewGuid();
        var communicationId = Guid.NewGuid();
        var matterId = Guid.NewGuid();
        // STRICT: no display read is set up for the matter — it must never run for a record the caller may not read.
        var entityService = ResolvingEntityService(documentId, communicationId);
        CommunicationFiledTo(entityService, communicationId, matterId);
        var probe = Probe(matterId, AccessRights.None);

        var factory = Fixture.Use(
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor(DriveId, ItemId)),
            entityService, GrantingAccessSource(documentId), probe);
        var response = await AuthenticatedClient(factory).PostAsJsonAsync(
            "/api/documents/resolve-identity", new { documentUrl = DocumentUrl });

        await ShouldBeWithheld(response, documentId, matterId);
    }

    [Fact]
    public async Task GetDocumentIdentity_ForAnArchiveWithNoSlot_ShowsTheCommunicationsRecord_WhenTheCallerMayReadIt()
    {
        var documentId = Guid.NewGuid();
        var communicationId = Guid.NewGuid();
        var matterId = Guid.NewGuid();
        var entityService = ByIdEntityService(documentId, communicationId);
        FiledTo(entityService, communicationId, matterId);
        var probe = Probe(matterId, AccessRights.Read);

        var factory = Fixture.Use(
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor(DriveId, ItemId)),
            entityService, GrantingAccessSource(documentId), probe);
        var response = await AuthenticatedClient(factory).GetAsync($"/api/documents/{documentId:D}/identity");

        await ShouldShowTheCard(response, documentId, matterId);
    }

    [Fact]
    public async Task GetDocumentIdentity_ForAnArchiveWithNoSlot_WhenTheCallerMayNotReadTheRecord_Returns200WithoutTheCard_AndSaysItIsWithheld()
    {
        var documentId = Guid.NewGuid();
        var communicationId = Guid.NewGuid();
        var matterId = Guid.NewGuid();
        var entityService = ByIdEntityService(documentId, communicationId);
        CommunicationFiledTo(entityService, communicationId, matterId);
        var probe = Probe(matterId, AccessRights.None);

        var factory = Fixture.Use(
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor(DriveId, ItemId)),
            entityService, GrantingAccessSource(documentId), probe);
        var response = await AuthenticatedClient(factory).GetAsync($"/api/documents/{documentId:D}/identity");

        await ShouldBeWithheld(response, documentId, matterId);
    }

    [Fact]
    public async Task ResolveIdentity_ForAnUnfiledDocumentWithNoCommunication_IsKnownUnfiled_NotWithheld()
    {
        var documentId = Guid.NewGuid();

        var factory = Fixture.Use(
            DocumentUrlIdentityResolutionTests.Spe(DocumentUrlIdentityResolutionTests.ResolvedFor(DriveId, ItemId)),
            ResolvingEntityService(documentId), GrantingAccessSource(documentId));
        var response = await AuthenticatedClient(factory).PostAsJsonAsync(
            "/api/documents/resolve-identity", new { documentUrl = DocumentUrl });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("relatedRecord").ValueKind.Should().Be(JsonValueKind.Null);
        IdentityJson.RelatedRecordWithheld(body).Should().BeNull("an unfiled document is KNOWN unfiled; the pane may offer filing");
    }

    // ── helpers ───────────────────────────────────────────────────────────────────────────────

    private static async Task ShouldShowTheCard(HttpResponseMessage response, Guid documentId, Guid matterId)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("documentId").GetString().Should().Be(documentId.ToString("D"));
        var related = body.GetProperty("relatedRecord");
        related.GetProperty("entityType").GetString().Should().Be("sprk_matter");
        related.GetProperty("id").GetString().Should().Be(matterId.ToString("D"));
        related.GetProperty("displayName").GetString().Should().Be("Acme v Globex");
        related.GetProperty("number").GetString().Should().Be("MAT-000042");
        IdentityJson.RelatedRecordWithheld(body).Should().BeNull();
    }

    private static async Task ShouldBeWithheld(HttpResponseMessage response, Guid documentId, Guid matterId)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, "a derived record the caller may not see never fails the answer");
        var raw = await response.Content.ReadAsStringAsync();
        raw.Should().NotContain("MAT-000042").And.NotContain(matterId.ToString("D"));
        using var json = JsonDocument.Parse(raw);
        var body = json.RootElement;
        body.GetProperty("resolved").GetBoolean().Should().BeTrue();
        body.GetProperty("documentId").GetString().Should().Be(documentId.ToString("D"));
        body.GetProperty("relatedRecord").ValueKind.Should().Be(JsonValueKind.Null);
        IdentityJson.RelatedRecordWithheld(body).Should().BeTrue(
            "the document IS filed; the pane must show the record as unknown, not offer filing a second one");
    }

    /// <summary>A STRICT caller-rights probe that answers <paramref name="rights"/> for the matter and nothing else.</summary>
    private static Mock<CallerRecordAccessProbe> Probe(Guid matterId, AccessRights rights)
    {
        var probe = new Mock<CallerRecordAccessProbe>(
            MockBehavior.Strict,
            new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), "sprk_matters", matterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(rights);
        return probe;
    }

    /// <summary>The communication's regarding read answers the matter.</summary>
    private static void CommunicationFiledTo(Mock<IGenericEntityService> entityService, Guid communicationId, Guid matterId)
        => entityService
            .Setup(e => e.RetrieveAsync("sprk_communication", communicationId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_communication", communicationId)
            {
                ["sprk_regardingmatter"] = new EntityReference("sprk_matter", matterId) { Name = "MAT-000042" },
            });

    /// <summary>The communication's regarding AND the matter's display read.</summary>
    private static void FiledTo(Mock<IGenericEntityService> entityService, Guid communicationId, Guid matterId)
    {
        CommunicationFiledTo(entityService, communicationId, matterId);
        entityService
            .Setup(e => e.RetrieveAsync(
                "sprk_matter", matterId, It.Is<string[]>(c => c.Length == 1 && c[0] == "sprk_mattername"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_matter", matterId) { ["sprk_mattername"] = "Acme v Globex" });
    }

    /// <summary>The URL route's lookup, answering an archive linked to a communication and carrying no direct slot.</summary>
    private static Mock<IGenericEntityService> ResolvingEntityService(Guid documentId, Guid communicationId)
    {
        var entityService = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entityService
            .Setup(e => e.RetrieveByAlternateKeyAsync(
                "sprk_document", It.IsAny<KeyAttributeCollection>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_document", documentId)
            {
                ["sprk_documentname"] = "Examiner report draft",
                ["sprk_filename"] = "Examiner report draft.docx",
                ["sprk_graphdriveid"] = DriveId,
                ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", communicationId),
            });
        return entityService;
    }

    /// <summary>The by-id route's lookup (<c>RetrieveAsync</c> on the document), same row shape.</summary>
    private static Mock<IGenericEntityService> ByIdEntityService(Guid documentId, Guid communicationId)
    {
        var entityService = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entityService
            .Setup(e => e.RetrieveAsync("sprk_document", documentId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_document", documentId)
            {
                ["sprk_documentname"] = "Examiner report draft",
                ["sprk_filename"] = "Examiner report draft.docx",
                ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", communicationId),
            });
        return entityService;
    }

    private static HttpClient AuthenticatedClient(DocumentIdentityTestWebAppFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        return client;
    }

    private static Mock<IGenericEntityService> ResolvingEntityService(Guid documentId)
    {
        var entityService = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entityService
            .Setup(e => e.RetrieveByAlternateKeyAsync(
                "sprk_document", It.IsAny<KeyAttributeCollection>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_document", documentId)
            {
                ["sprk_documentname"] = "Examiner report draft",
                ["sprk_filename"] = "Examiner report draft.docx",
                ["sprk_graphdriveid"] = DriveId,
            });
        return entityService;
    }

    private static Mock<IAccessDataSource> GrantingAccessSource(Guid documentId)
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
        return accessSource;
    }
}

/// <summary>Reads the optional <c>relatedRecordWithheld</c> field of an identity response (task 132, review F1).</summary>
internal static class IdentityJson
{
    /// <summary><c>true</c> when the field is present and true; <see langword="null"/> when it is absent or null.</summary>
    public static bool? RelatedRecordWithheld(JsonElement body)
        => body.TryGetProperty("relatedRecordWithheld", out var value) && value.ValueKind != JsonValueKind.Null
            ? value.GetBoolean()
            : null;
}

/// <summary>
/// Layers the three module-boundary doubles this route's two endpoint filters need on top of
/// <see cref="CustomWebAppFactory"/>'s general BFF test host (FakeAuthHandler, baseline boot config, stub
/// token credential, IDataverseService/IHostedService/IGraphClientFactory already handled there).
/// </summary>
/// <remarks>
/// <para><b>Two modes.</b> <c>new DocumentIdentityTestWebAppFactory(spe, entities, access[, probe])</c> is one host, one set of
/// doubles, per test (unchanged for every consumer that still builds one per test). The shared-host mode
/// (bff-test-host-sharing-r1 task 032) is one host per test class: a class takes <see cref="DocumentIdentitySharedHost"/> (or a
/// fixture derived from this factory through the protected <see cref="HostMode"/> constructor) as its <c>IClassFixture</c> and
/// derives from <c>SharedHostTest&lt;TFixture&gt;</c> (copy <c>DocumentIdentityContractTests</c>).</para>
/// <para><b>Shared mode.</b> The test states its doubles with <see cref="Use"/>, which takes what the per-test constructor took and
/// sets the slots. <see cref="Spe"/>, <see cref="Entities"/> and <see cref="AccessSource"/> are strict <see cref="Slot{T}"/>s: a
/// request that reaches one while the test has not set it throws <see cref="SlotNotSetException"/> instead of answering as the
/// previous test's double. <see cref="Probe"/> is an <b>optional override</b> (conversion-procedure section 2): unset, the host
/// resolves the caller-rights probe it registers itself (the per-test host left it so whenever no probe was passed), read from the
/// registration in place (<see cref="RegisteredDefault.Of{T}"/>). Nothing else is reset: this host keeps no state of its own that a
/// test writes (the route reads no cache; the caller's rights come from the doubles). A derived fixture registers the slots of the
/// seams it adds with <c>SharedHost.CreateSlot&lt;T&gt;()</c>, as <c>OfficeVersionSaveNarrowingHost</c> does.</para>
/// <para>A shared host is built once; <c>WithWebHostBuilder</c> on it throws. Vary the configuration with a fixture of its own.</para>
/// </remarks>
public class DocumentIdentityTestWebAppFactory : CustomWebAppFactory, ISharedHostFixture
{
    /// <summary>Selects the shared-host mode in the protected constructor.</summary>
    public enum HostMode
    {
        /// <summary>One host for a test class; every test states its own doubles (see the type remarks).</summary>
        Shared,
    }

    // Per-test mode: the doubles the constructor was given. Null in shared mode.
    private readonly Mock<SpeFileStore>? _speFileStoreMock;
    private readonly Mock<IGenericEntityService>? _entityServiceMock;
    private readonly Mock<IAccessDataSource>? _accessDataSourceMock;
    private readonly Mock<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>? _callerAccessProbeMock;

    private readonly bool _shared;
    private bool _hostBuilt;

    /// <param name="speFileStoreMock">The SharePoint Embedded double the URL route's filter reads through.</param>
    /// <param name="entityServiceMock">The Dataverse alternate-key and retrieve double.</param>
    /// <param name="accessDataSourceMock">The authorization decision.</param>
    /// <param name="callerAccessProbeMock">
    /// Task 132: the caller-rights probe the identity handler asks about a record derived through the document's
    /// communication. Optional: without it the host's own probe runs, which has no OBO configuration here and so
    /// answers no rights (fail closed).
    /// </param>
    public DocumentIdentityTestWebAppFactory(
        Mock<SpeFileStore> speFileStoreMock,
        Mock<IGenericEntityService> entityServiceMock,
        Mock<IAccessDataSource> accessDataSourceMock,
        Mock<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>? callerAccessProbeMock = null)
        : this()
    {
        _speFileStoreMock = speFileStoreMock;
        _entityServiceMock = entityServiceMock;
        _accessDataSourceMock = accessDataSourceMock;
        _callerAccessProbeMock = callerAccessProbeMock;
    }

    /// <summary>
    /// The shared-host mode (see the type remarks): one host for every test of the class that takes the fixture. The constructor of
    /// a fixture derived from this factory calls it.
    /// </summary>
    protected DocumentIdentityTestWebAppFactory(HostMode mode)
        : this()
    {
        if (mode != HostMode.Shared)
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "The shared-host constructor takes HostMode.Shared.");
        }

        _shared = true;
    }

    private DocumentIdentityTestWebAppFactory()
    {
        SharedHost = new SharedHostFixture(GetType());
        Spe = SharedHost.CreateSlot<SpeFileStore>();
        Entities = SharedHost.CreateSlot<IGenericEntityService>();
        AccessSource = SharedHost.CreateSlot<IAccessDataSource>();
        Probe = SharedHost.CreateSlot<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>();
    }

    /// <summary>The reset registry and overlap guard; used only in the shared-host mode.</summary>
    public SharedHostFixture SharedHost { get; }

    /// <summary>Shared-host mode: the SharePoint Embedded double of the current test (strict: unset throws).</summary>
    public Slot<SpeFileStore> Spe { get; }

    /// <summary>Shared-host mode: the Dataverse alternate-key and retrieve double of the current test (strict: unset throws).</summary>
    public Slot<IGenericEntityService> Entities { get; }

    /// <summary>Shared-host mode: the authorization decision of the current test (strict: unset throws).</summary>
    public Slot<IAccessDataSource> AccessSource { get; }

    /// <summary>Shared-host mode, override: the caller-rights probe of the current test (unset = the host's own, as registered).</summary>
    public Slot<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe> Probe { get; }

    /// <summary>
    /// Shared-host mode: states the doubles of the current test, as the per-test constructor takes them, and returns the host. The
    /// probe is set only when given; without it the host's own probe answers, as it did on a per-test host built without one.
    /// </summary>
    public DocumentIdentityTestWebAppFactory Use(
        Mock<SpeFileStore> speFileStoreMock,
        Mock<IGenericEntityService> entityServiceMock,
        Mock<IAccessDataSource> accessDataSourceMock,
        Mock<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>? callerAccessProbeMock = null)
    {
        if (!_shared)
        {
            throw new InvalidOperationException("Use(..) is for the shared-host mode; a per-test host takes its doubles in the constructor.");
        }

        Spe.Set(speFileStoreMock.Object);
        Entities.Set(entityServiceMock.Object);
        AccessSource.Set(accessDataSourceMock.Object);
        if (callerAccessProbeMock is not null)
        {
            Probe.Set(callerAccessProbeMock.Object);
        }

        return this;
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // A shared host is built once. WithWebHostBuilder on it would run CreateHost/ConfigureWebHost again on this instance;
        // vary the configuration with a fixture of its own instead.
        if (_shared && _hostBuilt)
        {
            throw new InvalidOperationException(
                $"{GetType().Name} is a shared host and is built once; use a separate fixture instead of WithWebHostBuilder.");
        }

        var host = base.CreateHost(builder);
        _hostBuilt = true;
        return host;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            if (_shared)
            {
                // What the caller-rights probe resolved to without a swap, read from the registration in place before it is replaced.
                var defaultProbe = RegisteredDefault.Of<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>(services);

                services.RemoveAll<SpeFileStore>();
                services.AddScoped(_ => Spe.Current);

                services.RemoveAll<IGenericEntityService>();
                services.AddSingleton(Entities.Proxy);

                services.RemoveAll<IAccessDataSource>();
                services.AddSingleton(AccessSource.Proxy);

                services.RemoveAll<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>();
                services.AddScoped(sp => Probe.IsSet ? Probe.Current : defaultProbe(sp));
                return;
            }

            services.RemoveAll<SpeFileStore>();
            services.AddScoped(_ => _speFileStoreMock!.Object);

            services.RemoveAll<IGenericEntityService>();
            services.AddSingleton(_entityServiceMock!.Object);

            services.RemoveAll<IAccessDataSource>();
            services.AddSingleton(_accessDataSourceMock!.Object);

            if (_callerAccessProbeMock is not null)
            {
                services.RemoveAll<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>();
                services.AddSingleton(_callerAccessProbeMock.Object);
            }
        });
    }
}

/// <summary>
/// The class fixture of a test class that needs nothing beyond <see cref="DocumentIdentityTestWebAppFactory"/>'s shared-host mode.
/// xUnit builds a class fixture through its only public constructor, and the factory keeps its public per-test constructor for the
/// consumers that still build one host per test, so the shared mode is this type (or a derived fixture) — the same split as
/// <c>OfficeVersionSaveSharedHost</c>.
/// </summary>
public sealed class DocumentIdentitySharedHost : DocumentIdentityTestWebAppFactory
{
    public DocumentIdentitySharedHost()
        : base(HostMode.Shared)
    {
    }
}
