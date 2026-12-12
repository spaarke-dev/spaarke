using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse.FetchXml;
using Sprk.Bff.Api.Services.Dataverse.Models;
using Sprk.Bff.Api.Services.Dataverse.Privileges;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #3154 part 5a (F1): the module-data seam (<c>POST /data/fetch</c>, <c>GET /data/record/{entity}/{id}</c>) binds a licensed
/// user's A9-linked WorkforceHome contact term to the module's OWN table, as that contact signing in itself is refused by
/// <c>ReadModuleRecords(module.RecordEntity)</c>. The route filter binds that term per ROOT table only, so before this a matter
/// held only through the linked contact still returned its document rows where the role reads <c>sprk_matter</c> but not
/// <c>sprk_document</c>.
/// <para>Driven through <see cref="ExternalModuleDataEndpoints.WithWorkforceCeilingAsync"/> — the handlers' whole pre-read
/// step (deny, bind, then the pipeline on the bound principal) — and the REAL module pipelines with the app-only reads replaced.
/// Each must-fire case has a control where the role holds the table, and one where the user holds the rights itself.</para>
/// </summary>
[Trait("category", "external-access")]
public sealed class Issue3154_LinkedTermModuleDataTests
{
    internal static readonly Guid Matter = Guid.Parse("a3154700-0000-4000-8000-00000000000a");
    private static readonly AccessRights Collaborate = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate);

    internal const string DocumentFetch =
        "<fetch><entity name='sprk_document'><attribute name='sprk_documentid'/><attribute name='sprk_documentname'/>" +
        "<attribute name='sprk_matter'/></entity></fetch>";

    /// <summary>A home-linked licensed user holding Collaborate on the matter; <paramref name="linkedOnly"/>: all of it only
    /// through the linked contact's grant (else none of it).</summary>
    internal static CallerPrincipal LinkedUser(bool linkedOnly) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = Guid.Parse("a3154700-0000-4000-8000-0000000000c1"),
        SystemUserId = Guid.Parse("a3154700-0000-4000-8000-000000000051"),
        Email = "pat.lawyer@customer.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = Collaborate },
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
        LinkedContactOnlyRights = linkedOnly
            ? new Dictionary<(ExternalGrantRootType, Guid), AccessRights> { [(ExternalGrantRootType.Matter, Matter)] = Collaborate }
            : new Dictionary<(ExternalGrantRootType, Guid), AccessRights>(),
        LinkedContactGrantsOpenRecords = linkedOnly,
    };

    private static ExternalModuleRegistry Registry()
    {
        var registry = new ExternalModuleRegistry();
        // A documents module scoped through its typed root lookups, as the production one is (ExternalAccessModule).
        registry.Register(new ExternalModuleDescriptor
        {
            Name = "documents",
            RecordEntity = "sprk_document",
            PrimaryNameAttribute = "sprk_documentname",
            ScopeDimensions = new[]
            {
                new ScopeDimension { Attribute = "sprk_project", AccessibleIds = p => p.GetAccessibleProjectIds().ToHashSet() },
                new ScopeDimension { Attribute = "sprk_matter", AccessibleIds = p => p.GetAccessibleMatterIds() },
                new ScopeDimension { Attribute = "sprk_workassignment", AccessibleIds = p => p.GetAccessibleWorkAssignmentIds() },
            },
            ReadableColumns = new HashSet<string> { "sprk_documentid", "sprk_documentname", "sprk_project", "sprk_matter", "sprk_workassignment" },
        });
        // The matters module, scoped by the matter's own id, as the production one is.
        registry.Register(new ExternalModuleDescriptor
        {
            Name = "matters",
            RecordEntity = "sprk_matter",
            RecordIdAttribute = "sprk_matterid",
            AccessibleRecordIds = p => p.GetAccessibleMatterIds(),
            PrimaryNameAttribute = "sprk_matternumber",
            ReadableColumns = new HashSet<string> { "sprk_matterid", "sprk_mattername", "sprk_matternumber" },
        });
        return registry;
    }

    private static readonly NonSecureRootReader NoFlags = (_, _) =>
        Task.FromResult(new NonSecureRootsRead(new HashSet<(ExternalGrantRootType Root, Guid Id)>()));

    /// <summary>The REAL document narrowing; these rows carry nothing it would read for, so a read is a surprise.</summary>
    private static readonly DocumentNarrower Narrow = (_, rows, ct) =>
        ExternalDocumentNarrowing.DecideAsync(
            rows, (entitySet, _, _) => throw new InvalidOperationException($"unexpected narrowing read of {entitySet}"), ct);

    private static IReadOnlyDictionary<string, object?> DocumentOnTheMatter() =>
        new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_documentid"] = Guid.Parse("a3154700-0000-4000-8000-0000000d0001"),
            ["sprk_documentname"] = "Engagement letter.docx",
            ["sprk_matter"] = new EntityReference("sprk_matter", Matter),
            ["@logicalName"] = "sprk_document",
        };

    private static async Task<(IResult Result, int FetchCalls)> FetchDocumentsAsync(CallerPrincipal caller, WorkforceRoleCeiling ceiling)
    {
        var calls = 0;
        var registry = Registry();
        var result = await ExternalModuleDataEndpoints.WithWorkforceCeilingAsync(
            "sprk_document", caller, registry, new WorkforceCeilingDouble { Ceiling = ceiling }, NullLogger.Instance,
            CancellationToken.None,
            bound => ExternalModuleDataEndpoints.ExecuteScopedFetchCoreAsync(
                new FetchRequestDto("sprk_document", DocumentFetch, PagingCookie: null), bound, registry, new FetchXmlEntityExtractor(),
                (_, _) =>
                {
                    calls++;
                    return Task.FromResult(new FetchResponseDto(new[] { DocumentOnTheMatter() }, MoreRecords: false, PagingCookie: null));
                },
                NoFlags, Narrow, NullLogger.Instance, CancellationToken.None));
        return (result, calls);
    }

    private static async Task<(IResult Result, int Reads)> ReadMatterRecordAsync(CallerPrincipal caller, WorkforceRoleCeiling ceiling)
    {
        var reads = 0;
        var registry = Registry();
        var result = await ExternalModuleDataEndpoints.WithWorkforceCeilingAsync(
            "sprk_matter", caller, registry, new WorkforceCeilingDouble { Ceiling = ceiling }, NullLogger.Instance,
            CancellationToken.None,
            bound => ExternalModuleDataEndpoints.GetScopedRecordCoreAsync(
                "sprk_matter", Matter, select: null, bound, registry,
                (_, id, _, _) =>
                {
                    reads++;
                    return Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["id"] = id,
                        ["sprk_matterid"] = id,
                        ["sprk_matternumber"] = "MAT-0042",
                    });
                },
                NullLogger.Instance, CancellationToken.None));
        return (result, reads);
    }

    private static readonly WorkforceRoleCeiling Full = WorkforceRoleCeiling.Available(WorkforceCeilingDouble.OwnerPrerequisite);

    // ── /fetch: the documents module under a matter ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("linked-only, role reads sprk_matter but not sprk_document", true, true, 0)]  // must fire
    [InlineData("linked-only, role holds Read on sprk_document", true, false, 1)]           // must not: the contact reads them
    [InlineData("the user's own, role lacks Read on sprk_document", false, true, 1)]        // must not: the ceiling never binds it
    public async Task Fetch_DocumentsOfALinkedOnlyMatter_FollowTheModuleTablesCeiling(
        string because, bool linkedOnly, bool roleLacksDocumentRead, int expectedRows)
    {
        var ceiling = roleLacksDocumentRead ? CeilingRouteTestData.Without(WorkforceRoleCeilingGate.DocumentTable, AccessRights.Read) : Full;

        var (result, calls) = await FetchDocumentsAsync(LinkedUser(linkedOnly), ceiling);

        var body = result.Should().BeOfType<Ok<FetchResponseDto>>(because).Subject.Value!;
        body.Entities.Should().HaveCount(expectedRows, because);
        calls.Should().Be(expectedRows == 0 ? 0 : 1, "nothing is read for a caller left with no accessible matter");
    }

    // ── /record: the matters module ──────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("linked-only, role lacks Read on sprk_matter", true, true, StatusCodes.Status403Forbidden)] // must fire
    [InlineData("linked-only, role holds Read on sprk_matter", true, false, StatusCodes.Status200OK)]     // must not
    [InlineData("the user's own, role lacks Read on sprk_matter", false, true, StatusCodes.Status200OK)]  // must not
    public async Task Record_ALinkedOnlyMatter_FollowsTheModuleTablesCeiling(
        string because, bool linkedOnly, bool roleLacksMatterRead, int expectedStatus)
    {
        var ceiling = roleLacksMatterRead ? CeilingRouteTestData.Without(WorkforceRoleCeilingGate.MatterTable, AccessRights.Read) : Full;

        var (result, reads) = await ReadMatterRecordAsync(LinkedUser(linkedOnly), ceiling);

        ((IStatusCodeHttpResult)result).StatusCode.Should().Be(expectedStatus, because);
        reads.Should().Be(expectedStatus == StatusCodes.Status200OK ? 1 : 0, "a refused record is never read");
    }

    // ── a workforce CONTACT is still refused by the ceiling's own 403, before any read (unchanged) ─────────────────────

    [Fact]
    public async Task AWorkforceContact_WithoutTheModuleTable_IsStillTheCeilings403_AndNothingIsRead()
    {
        var contact = CeilingRouteTestData.WorkforceContact(Guid.Parse("a3154700-0000-4000-8000-0000000000c9"));

        var (result, calls) = await FetchDocumentsAsync(
            contact, CeilingRouteTestData.Without(WorkforceRoleCeilingGate.DocumentTable, AccessRights.Read));

        ((IStatusCodeHttpResult)result).StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        calls.Should().Be(0);
    }
}

/// <summary>
/// #3154 part 5a, review finding K2: the same cases as <see cref="Issue3154_LinkedTermModuleDataTests"/>, driven through the REAL
/// <c>POST /api/v1/external/api/dataverse/fetch</c> and <c>GET …/record/{entity}/{id}</c> routes on
/// <see cref="ExternalTodoScopeTestFixture"/>, so the handlers' own wiring is under test: each must hand its pipeline the
/// principal <see cref="ExternalModuleDataEndpoints.WithWorkforceCeilingAsync"/> bound, not the one it captured. The tests above
/// supply their own pipeline lambda, so a handler that passed the captured principal would leave them green.
/// <para>The app-only reads are offline here. <c>FetchService</c> needs a live ServiceClient, so a fetch that gets past the
/// ceiling and the Tier-2 scope reaches the read and answers <c>DV_FETCH_INTERNAL_ERROR</c>, while a caller left with no
/// accessible matter is answered 200 with no rows and no read. The record read goes through the fixture's
/// <see cref="IDataverseService"/> mock, which answers, so the record route returns 200 and its reads are counted.</para>
/// </summary>
[Trait("category", "external-access")]
public sealed class Issue3154_LinkedTermModuleDataRouteTests : IClassFixture<ExternalTodoScopeTestFixture>
{
    private const string Base = "/api/v1/external/api/dataverse";

    /// <summary>The fetch route's answer when the scoped query was executed (offline, it cannot be).</summary>
    private const string FetchReachedTheRead = "DV_FETCH_INTERNAL_ERROR";

    private static readonly Guid Matter = Issue3154_LinkedTermModuleDataTests.Matter;

    private readonly ExternalTodoScopeTestFixture _fixture;

    public Issue3154_LinkedTermModuleDataRouteTests(ExternalTodoScopeTestFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.WorkforceCeiling.Reset();
        DataverseMock.Invocations.Clear();
    }

    private Moq.Mock<IDataverseService> DataverseMock =>
        Moq.Mock.Get(_fixture.Services.GetRequiredService<IDataverseService>());

    /// <summary>The app-only record reads of <paramref name="entity"/> the host made.</summary>
    private int RecordReads(string entity) => DataverseMock.Invocations
        .Count(i => i.Method.Name == nameof(IDataverseService.RetrieveAsync) && i.Arguments.Count > 0 && Equals(i.Arguments[0], entity));

    private static async Task<string?> ErrorCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var json = System.Text.Json.JsonDocument.Parse(body);
        return json.RootElement.TryGetProperty("errorCode", out var code) ? code.GetString() : null;
    }

    // ── POST /fetch: the documents module under a matter ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Fetch_DocumentsOfALinkedOnlyMatter_RoleReadsMatterButNotDocument_Is200WithNoRows_AndNothingIsRead()
    {
        // Must fire: the role reads sprk_matter (the root) but not sprk_document (the module's table).
        _fixture.Principal = Issue3154_LinkedTermModuleDataTests.LinkedUser(linkedOnly: true);
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.DocumentTable, AccessRights.Read);

        using var client = _fixture.CreateAuthenticatedClient();
        using var fetch = await client.PostAsync($"{Base}/fetch",
            JsonContent.Create(new FetchRequestDto("sprk_document", Issue3154_LinkedTermModuleDataTests.DocumentFetch, null)));

        fetch.StatusCode.Should().Be(HttpStatusCode.OK,
            "the bound principal holds no matter, so the route answers without a query: " + await fetch.Content.ReadAsStringAsync());
        var body = await fetch.Content.ReadFromJsonAsync<FetchResponseDto>();
        body!.Entities.Should().BeEmpty("the matter's documents are not returned when the role cannot read sprk_document");
    }

    [Theory]
    [InlineData("linked-only, role holds Read on sprk_document", true, false)]   // must not: the contact reads them
    [InlineData("the user's own, role lacks Read on sprk_document", false, true)] // must not: the ceiling never binds it
    public async Task Fetch_DocumentsOfTheMatter_TheCallerKeepsTheMatter_TheScopedQueryRuns(
        string because, bool linkedOnly, bool roleLacksDocumentRead)
    {
        _fixture.Principal = Issue3154_LinkedTermModuleDataTests.LinkedUser(linkedOnly);
        if (roleLacksDocumentRead)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.DocumentTable, AccessRights.Read);

        using var client = _fixture.CreateAuthenticatedClient();
        using var fetch = await client.PostAsync($"{Base}/fetch",
            JsonContent.Create(new FetchRequestDto("sprk_document", Issue3154_LinkedTermModuleDataTests.DocumentFetch, null)));

        // Past the ceiling and the Tier-2 scope (the matter is kept), the scoped query is executed; offline it cannot answer.
        fetch.StatusCode.Should().Be(HttpStatusCode.InternalServerError, because + ": " + await fetch.Content.ReadAsStringAsync());
        (await ErrorCode(fetch)).Should().Be(FetchReachedTheRead, because);
    }

    // ── GET /record: the matters module ──────────────────────────────────────────────────────────────────────────────
    // The route's answer for the same caller. It does NOT pin the record handler's wiring: every module /record serves by
    // id is a root table (project, matter, work assignment) or reads no linked root (grid configuration, service requests),
    // so the group filter's per-table binding (WorkforceRoleCeilingGate.BindLinkedContactTermPerTableAsync) already drops a
    // linked-only matter whose table the role cannot Read, and the handler's own binding adds nothing a request can observe.
    // The fetch must-fire above is the case that fails when a handler passes the captured principal.

    [Theory]
    [InlineData("linked-only, role lacks Read on sprk_matter", true, true, HttpStatusCode.Forbidden)] // must fire
    [InlineData("linked-only, role holds Read on sprk_matter", true, false, HttpStatusCode.OK)]     // must not
    [InlineData("the user's own, role lacks Read on sprk_matter", false, true, HttpStatusCode.OK)]  // must not
    public async Task Record_ALinkedOnlyMatter_FollowsTheModuleTablesCeiling(
        string because, bool linkedOnly, bool roleLacksMatterRead, HttpStatusCode expected)
    {
        _fixture.Principal = Issue3154_LinkedTermModuleDataTests.LinkedUser(linkedOnly);
        if (roleLacksMatterRead)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.MatterTable, AccessRights.Read);

        using var client = _fixture.CreateAuthenticatedClient();
        using var record = await client.GetAsync($"{Base}/record/sprk_matter/{Matter}?$select=sprk_matternumber");

        record.StatusCode.Should().Be(expected, because + ": " + await record.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.Forbidden)
        {
            (await CeilingRouteTestData.ReasonCode(record)).Should().Be(ExternalModuleDataEndpoints.DenyRecordNotAccessible);
            RecordReads("sprk_matter").Should().Be(0, "a refused record is never read");
        }
        else
        {
            RecordReads("sprk_matter").Should().Be(1);
        }
    }
}
