using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication.Membership;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.AccessControl;

/// <summary>
/// spaarkeai-word-add-in-r1 task 160 (uac-r2 review M4, R2-M2a/c/f): a document filed to a record an external caller reads,
/// whose FIRST communication link is a communication whose own Access Permission reads Restricted or unreadable, is hidden from
/// that caller. A contact is driven through the REAL external routes (list, download, versions); an external-flagged or internal
/// systemuser through <see cref="ExternalDataService.GetDocumentsAsync"/> directly, on a REAL data service whose identity
/// resolver answers the flag (the route host's own service has no resolver). Either way the REAL
/// <see cref="ExternalMultiRootRule"/> and <see cref="ExternalDocumentNarrowing"/> decide, over the in-memory Web API of
/// <see cref="ExternalRootEventReadTests.FakeDataverse"/>.
/// </summary>
/// <remarks>
/// Every case sets up the leg's ONE variable and nothing else: the document is filed to project <see cref="P"/> (the caller
/// reads it, Standard, not secure), its own Access Permission is null, and its communication is filed to an ordinary matter, is
/// NOT internal-only and sits on an EXPLICITLY Open thread. Only the communication's own <c>sprk_accesspermission</c> differs,
/// so a hidden case is hidden by the new leg alone.
/// </remarks>
[Trait("category", "external-access")]
[Trait("status", "new")]
public sealed class RestrictedCommunicationDocumentNarrowingTests : IClassFixture<ExternalMultiRootDocumentRouteTests.Fixture>
{
    private const int Standard = 100000000;
    private const int Limited = 100000001;
    private const int Restricted = 100000002;

    private static readonly Guid P = Guid.Parse("a1600000-0000-4000-8000-0000000000a1");
    private static readonly Guid O = Guid.Parse("a1600000-0000-4000-8000-0000000000e1");

    private readonly ExternalMultiRootDocumentRouteTests.Fixture _fixture;

    public RestrictedCommunicationDocumentNarrowingTests(ExternalMultiRootDocumentRouteTests.Fixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.Principal = Contact();
        _fixture.Data.AddOpenRoot(ExternalGrantRootType.Matter, O);
    }

    /// <summary>Must-fire: the communication's own value hides the document.</summary>
    public static TheoryData<string> HiddenCases => new()
    {
        "restricted",
        "unknown-option",
        "non-integer",
        "attachment-under-eml-linked-to-restricted",
    };

    /// <summary>Must-not-fire: the communication's own value narrows nothing (R2-M2a null; R2-M2f Limited).</summary>
    public static TheoryData<string> VisibleCases => new()
    {
        "standard",
        "null",
        "limited",
        "attachment-under-eml-linked-to-standard",
    };

    // ── Contacts: the list and the single-document routes ─────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(HiddenCases))]
    public async Task Contact_List_HidesTheDocument(string @case)
    {
        var plain = Doc("plain");
        Seed(@case);

        var body = await List();

        body.Value.Select(d => d.SprkDocumentid).Should().Equal(new[] { plain }, @case);
        body.Truncated.Should().BeFalse("a document the rule hides is a decision, not a cap");
    }

    [Theory]
    [MemberData(nameof(VisibleCases))]
    public async Task Contact_List_KeepsTheDocument(string @case)
    {
        var plain = Doc("plain");
        var visible = Seed(@case);

        (await List()).Value.Select(d => d.SprkDocumentid).Should().BeEquivalentTo(new[] { plain, visible }, @case);
    }

    /// <summary>The single-document routes (download and SPE version history), each with every case.</summary>
    public static TheoryData<string, string> HiddenCasesOnEachRoute => OnEachRoute(HiddenCases);

    public static TheoryData<string, string> VisibleCasesOnEachRoute => OnEachRoute(VisibleCases);

    [Theory]
    [MemberData(nameof(HiddenCasesOnEachRoute))]
    public async Task Contact_SingleDocumentRoute_RefusesTheDocument_AsNotUnderTheParent_AndReadsNothingFromSpe(string route, string @case)
    {
        var reference = await RefusalOf(route);
        var id = Seed(@case);
        _fixture.ResetCalls();

        using var response = await Get(id, route);

        (await Summarise(response)).Should().Be(reference, @case);
        _fixture.PointerResolutions.Should().Be(0, "nothing is read from SPE");
        _fixture.FileReads.Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(VisibleCasesOnEachRoute))]
    public async Task Contact_SingleDocumentRoute_ServesTheDocument(string route, string @case)
    {
        var id = Seed(@case);

        using var response = await Get(id, route);

        response.StatusCode.Should().Be(HttpStatusCode.OK, @case);
    }

    private static TheoryData<string, string> OnEachRoute(TheoryData<string> cases)
    {
        var data = new TheoryData<string, string>();
        foreach (var route in new[] { "content", "versions" })
            foreach (var @case in cases)
                data.Add(route, (string)@case[0]);
        return data;
    }

    // ── System users: an external-flagged one gets the same answers; an internal one is not narrowed ──────────────

    [Theory]
    [MemberData(nameof(HiddenCases))]
    public async Task ExternalFlaggedSystemUser_List_HidesTheDocument(string @case)
    {
        var plain = Doc("plain");
        Seed(@case);

        var body = await ListAsSystemUser(isExternal: true);

        body.Value.Select(d => d.SprkDocumentid).Should().Equal(new[] { plain }, @case);
    }

    [Theory]
    [MemberData(nameof(VisibleCases))]
    public async Task ExternalFlaggedSystemUser_List_KeepsTheDocument(string @case)
    {
        var plain = Doc("plain");
        var visible = Seed(@case);

        (await ListAsSystemUser(isExternal: true)).Value.Select(d => d.SprkDocumentid)
            .Should().BeEquivalentTo(new[] { plain, visible }, @case);
    }

    [Theory]
    [MemberData(nameof(HiddenCases))]
    public async Task InternalSystemUser_List_IsUnaffected(string @case)
    {
        var plain = Doc("plain");
        var id = Seed(@case);

        (await ListAsSystemUser(isExternal: false)).Value.Select(d => d.SprkDocumentid)
            .Should().BeEquivalentTo(new[] { plain, id }, "an internal systemuser is not narrowed (" + @case + ")");
    }

    // ── The read carries the value; no request is added ───────────────────────────────────────────────────────────

    [Fact]
    public async Task TheCommunicationRead_SelectsItsAccessPermission_InTheSameRequest()
    {
        Seed("standard");
        Seed("restricted");

        await List();

        // The narrowing's communication read is the 065 read (it selects the internal-only flag); the list's invoice-link walk
        // reads communications for another purpose and is not counted here.
        var narrowingReads = _fixture.Data.Urls
            .Where(u => u.Contains("/sprk_communications?", StringComparison.Ordinal) && u.Contains("sprk_isinternalonly", StringComparison.Ordinal))
            .ToList();
        narrowingReads.Should().ContainSingle("two documents' communications are one batched read")
            .Which.Should().Contain("sprk_accesspermission").And.Contain("_sprk_communicationthread_value");
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────────────────────────

    private string Seed(string @case) => @case switch
    {
        "restricted" => Doc(@case, communication: Communication(Restricted)),
        "unknown-option" => Doc(@case, communication: Communication(123)),
        "non-integer" => Doc(@case, communication: Communication("100000000")),
        "attachment-under-eml-linked-to-restricted" => Doc(@case, parent: Eml(Communication(Restricted))),
        "standard" => Doc(@case, communication: Communication(Standard)),
        "null" => Doc(@case, communication: Communication(null)),
        "limited" => Doc(@case, communication: Communication(Limited)),
        "attachment-under-eml-linked-to-standard" => Doc(@case, parent: Eml(Communication(Standard))),
        _ => throw new ArgumentOutOfRangeException(nameof(@case), @case, null),
    };

    /// <summary>A document filed to <see cref="P"/>, its own value null (no own narrowing).</summary>
    private string Doc(string name, Guid? communication = null, Guid? parent = null)
    {
        var links = new List<(string Column, Guid Value)>();
        if (communication is { } c) links.Add(("_sprk_relatedcommunication_value", c));
        if (parent is { } p) links.Add(("_sprk_parentdocument_value", p));
        return _fixture.Data.AddDocument("projects", P, name, links.ToArray());
    }

    /// <summary>An .eml (not on any list) linked to <paramref name="communication"/>, its own value null, filed under
    /// <see cref="P"/> so the root rule's live-parent walk passes it. Its attachment carries NO communication link.</summary>
    private Guid Eml(Guid communication)
    {
        var id = Guid.NewGuid();
        _fixture.Data.AddAncestorDocument(id, accessPermission: null, communication, parent: null);
        _fixture.Data.AddFilingRow("sprk_document", id, ("sprk_project", "sprk_project", P));
        return id;
    }

    /// <summary>
    /// A communication filed under ordinary matter <see cref="O"/>, not internal-only, on an EXPLICITLY Open thread, whose own
    /// <c>sprk_accesspermission</c> is <paramref name="access"/> as the Web API returns it (<c>null</c>: an explicit null).
    /// </summary>
    private Guid Communication(object? access)
    {
        var id = Guid.NewGuid();
        var thread = Guid.NewGuid();
        _fixture.Data.AddThread(thread, (int)ThreadPrivacyState.Open);
        _fixture.Data.AddCommunication(id, internalOnly: false, thread);
        _fixture.Data.SetColumn("sprk_communications", "sprk_communicationid", id.ToString(), "sprk_accesspermission", access);
        _fixture.Data.AddFilingRow("sprk_communication", id, ("sprk_regardingmatter", "sprk_matter", O));
        return id;
    }

    // ── Callers and routes ───────────────────────────────────────────────────────────────────────────────────────

    private async Task<ExternalDocumentListResponse> List()
    {
        using var client = _fixture.CreateAuthenticatedClient();
        return (await client.GetFromJsonAsync<ExternalDocumentListResponse>($"/api/v1/external/projects/{P}/documents"))!;
    }

    /// <summary>The same list read for a systemuser, through a REAL data service whose identity resolver says whether the
    /// systemuser is flagged external (the route host's own service has no resolver, so it narrows every caller).</summary>
    private async Task<ExternalCollectionResponse<ExternalDocumentDto>> ListAsSystemUser(bool isExternal)
    {
        var identity = new Mock<ISystemUserIdentityResolver>();
        identity.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(isExternal);
        return await _fixture.Data.NewService(identity: identity.Object)
            .GetDocumentsAsync(ExternalDataService.DocumentParentKind.Project, P, SystemUser());
    }

    private async Task<HttpResponseMessage> Get(string documentId, string route)
    {
        using var client = _fixture.CreateAuthenticatedClient();
        return await client.GetAsync($"/api/v1/external/projects/{P}/documents/{documentId}/{route}");
    }

    /// <summary>The route's answer for a document that is not under the parent at all (the reference refusal).</summary>
    private async Task<string> RefusalOf(string route)
    {
        var elsewhere = _fixture.Data.AddDocument("projects", Guid.NewGuid(), "Another record's");
        using var response = await Get(elsewhere, route);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        return await Summarise(response);
    }

    private static async Task<string> Summarise(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.Forbidden)
            return $"{(int)response.StatusCode}";

        using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return string.Join("|", new[] { "403" }.Concat(doc.RootElement.EnumerateObject()
            .Where(p => p.Name is not ("traceId" or "instance" or "correlationId" or "type"))
            .Select(p => $"{p.Name}={p.Value}")));
    }

    private static CallerPrincipal Contact() => new()
    {
        Plane = CallerPrincipalPlane.CiamContact,
        ContactId = Guid.NewGuid(),
        Email = "external.user@example.test",
        ProjectAccess = new[] { CallerProjectAccess.FromLevel(P, ExternalAccessLevel.ViewOnly) },
        MatterAccess = new Dictionary<Guid, AccessRights>(),
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
    };

    private static CallerPrincipal SystemUser() => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = Guid.NewGuid(),
        SystemUserId = Guid.NewGuid(),
        Email = "workforce.user@example.test",
        ProjectAccess = new[] { CallerProjectAccess.FromLevel(P, ExternalAccessLevel.ViewOnly) },
        MatterAccess = new Dictionary<Guid, AccessRights>(),
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
    };
}
