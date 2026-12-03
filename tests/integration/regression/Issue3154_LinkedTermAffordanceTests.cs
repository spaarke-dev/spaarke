using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #3154 review round 2, part 2 (#3619 and owner decision B), driven through the REAL routes, their group filters and handlers
/// on <see cref="ExternalTodoScopeTestFixture"/>. A licensed user whose rights on the matter come ONLY from its linked
/// WorkforceHome contact's Collaborate grant:
/// <list type="bullet">
/// <item>is offered <c>canCreate</c> on the matter's events only when the role lets that contact create an event (#3619) —
/// the affordance is decided on the principal the create route would hand its handler;</item>
/// <item>naming an assignee on create, or reassigning by PATCH, also needs the Contact Read ceiling the contact would need
/// (decision B), and <c>canReassign</c> agrees with that PATCH.</item>
/// </list>
/// Each must-fire case has a control where the role holds the set, and one where the user holds the rights itself.
/// </summary>
[Trait("category", "external-access")]
public sealed class Issue3154_LinkedTermAffordanceTests : IClassFixture<ExternalTodoScopeTestFixture>
{
    private static readonly Guid Matter = Guid.Parse("a3154500-0000-4000-8000-00000000000a");
    private static readonly Guid Event = Guid.Parse("a3154500-0000-4000-8000-0000000e0001");
    private static readonly Guid SystemUserId = Guid.Parse("a3154500-0000-4000-8000-000000000051");
    private static readonly Guid DerivedContact = Guid.Parse("a3154500-0000-4000-8000-0000000000c1");
    private static readonly Guid Colleague = Guid.Parse("a3154500-0000-4000-8000-0000000000c2");

    private static readonly AccessRights Collaborate = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate);

    private readonly ExternalTodoScopeTestFixture _fixture;

    public Issue3154_LinkedTermAffordanceTests(ExternalTodoScopeTestFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.WorkforceCeiling.Reset();
    }

    /// <summary>A home-linked licensed user holding Collaborate on the matter; <paramref name="linkedOnly"/>: all of it only
    /// through the linked contact's grant (else none of it).</summary>
    private static CallerPrincipal LinkedUser(bool linkedOnly) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = DerivedContact,
        SystemUserId = SystemUserId,
        Email = "pat.lawyer@customer.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = Collaborate },
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
        LinkedContactOnlyRights = linkedOnly
            ? new Dictionary<(ExternalGrantRootType, Guid), AccessRights> { [(ExternalGrantRootType.Matter, Matter)] = Collaborate }
            : new Dictionary<(ExternalGrantRootType, Guid), AccessRights>(),
        LinkedContactGrantsOpenRecords = linkedOnly,
    };

    private static RecordContactAccess.Known Knows(Guid contact) => new(new[] { new RecordAccessContact(contact, "Person") });

    /// <summary>An open Task event filed under <see cref="Matter"/>, on the list and on the single read.</summary>
    private void OpenEventOnTheMatter()
    {
        _fixture.Data.EventTargets[Event] = new ExternalDataService.DeleteTarget(
            null, DerivedContact,
            new[] { new ExternalDataService.DeleteTargetParent(ExternalDataService.DocumentParentKind.Matter, Matter) },
            InvoiceLinks: Array.Empty<Guid>());
        var dto = new ExternalEventDto
        {
            SprkEventid = Event.ToString(),
            SprkName = "Hearing",
            SprkStatus = EventStatusCode.Open,
            EventTypeId = EventTypeRef.Task.ToString(),
            EventTypeName = "Task",
            Parents = new[] { new ExternalEventParent(ExternalDataService.TodoRootKind.Matter, Matter, "Matter name") },
            InvoiceLinks = Array.Empty<Guid>(),
        };
        _fixture.Data.EventsById[Event] = dto;
        _fixture.Data.Events.Add(dto);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    private static async Task<string?> ReasonCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("reasonCode", out var code) ? code.GetString() : null;
    }

    // ── #3619: canCreate on the matter's events list ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("linked-only, role lacks Create on sprk_event", true, true, false)]  // must fire
    [InlineData("linked-only, role holds the create set", true, false, true)]         // must not: the contact could create
    [InlineData("the user's own, role lacks Create on sprk_event", false, true, true)] // must not: the ceiling never binds it
    public async Task EventsList_CanCreate_IsTheCreateRoutesAnswer_ForTheLinkedTerm(
        string because, bool linkedOnly, bool roleLacksEventCreate, bool expected)
    {
        _fixture.Principal = LinkedUser(linkedOnly);
        if (roleLacksEventCreate)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.EventTable, AccessRights.Create);

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");
        using var create = await client.PostAsJsonAsync($"/api/v1/external/matters/{Matter}/events",
            new { sprk_name = "Hearing", sprk_duedate = "2026-12-01", eventType = "task" });

        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        (await Json(list)).GetProperty("canCreate").GetBoolean().Should().Be(expected, because);
        create.StatusCode.Should().Be(expected ? HttpStatusCode.Created : HttpStatusCode.Forbidden,
            "canCreate agrees with the create route for the same caller");
    }

    // ── decision B: naming an assignee on create ──────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("linked-only, role cannot read contacts", true, true, HttpStatusCode.Forbidden)]  // must fire
    [InlineData("linked-only, role reads contacts", true, false, HttpStatusCode.Created)]        // must not
    [InlineData("the user's own, role cannot read contacts", false, true, HttpStatusCode.Created)] // must not
    public async Task CreateEvent_WithAnAssignee_TheLinkedTermNeedsTheContactReadCeiling(
        string because, bool linkedOnly, bool roleLacksContactRead, HttpStatusCode expected)
    {
        _fixture.Principal = LinkedUser(linkedOnly);
        _fixture.ContactAccess.Answer = Knows(Colleague);
        if (roleLacksContactRead)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.ContactTable, AccessRights.Read);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.PostAsJsonAsync($"/api/v1/external/matters/{Matter}/events",
            new { sprk_name = "Hearing", sprk_duedate = "2026-12-01", eventType = "task", assignedToContactId = Colleague });

        response.StatusCode.Should().Be(expected, because + ": " + await response.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.Forbidden)
        {
            (await ReasonCode(response)).Should().Be(ExternalProjectDataEndpoints.EventAssignDeniedReasonCode);
            _fixture.Data.CreateEventCallCount.Should().Be(0, "nothing is written");
            _fixture.ContactAccess.Calls.Should().BeEmpty("the assignable set is not asked");
        }
        else
        {
            _fixture.Data.CreateEventCallCount.Should().Be(1);
        }
    }

    // ── decision B: the PATCH reassign, and canReassign on the list and the single read ────────────────────────────────

    [Theory]
    [InlineData("linked-only, role cannot read contacts", true, true, false)]  // must fire
    [InlineData("linked-only, role reads contacts", true, false, true)]        // must not
    [InlineData("the user's own, role cannot read contacts", false, true, true)] // must not
    public async Task Reassign_TheLinkedTermNeedsTheContactReadCeiling_AndCanReassignAgrees(
        string because, bool linkedOnly, bool roleLacksContactRead, bool expected)
    {
        _fixture.Principal = LinkedUser(linkedOnly);
        _fixture.ContactAccess.Answer = Knows(Colleague);
        if (roleLacksContactRead)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.ContactTable, AccessRights.Read);
        OpenEventOnTheMatter();

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");
        using var get = await client.GetAsync($"/api/v1/external/events/{Event}");

        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        get.StatusCode.Should().Be(HttpStatusCode.OK, await get.Content.ReadAsStringAsync());
        var row = (await Json(list)).GetProperty("value")[0];
        row.GetProperty("canEdit").GetBoolean().Should().BeTrue("the edit right itself is not in question");
        row.GetProperty("canReassign").GetBoolean().Should().Be(expected, because);
        (await Json(get)).GetProperty("canReassign").GetBoolean().Should().Be(expected, because);

        using var patch = await client.PatchAsync($"/api/v1/external/events/{Event}",
            JsonContent.Create(new { assignedToContactId = Colleague }));
        if (expected)
        {
            patch.StatusCode.Should().Be(HttpStatusCode.NoContent, await patch.Content.ReadAsStringAsync());
        }
        else
        {
            patch.StatusCode.Should().Be(HttpStatusCode.Forbidden, await patch.Content.ReadAsStringAsync());
            (await ReasonCode(patch)).Should().Be(ExternalProjectDataEndpoints.EventAssignDeniedReasonCode);
            _fixture.Data.EventUpdates.Should().BeEmpty("nothing is written");
        }
    }
}

/// <summary>
/// #3154 review round 2, part 2 (#3619): the documents list's <c>canCreate</c> and <c>canDelete</c> for a licensed user whose
/// project rights come only from its linked WorkforceHome contact's grant are the upload and delete routes' answers for that
/// term — on <see cref="ExternalRecordDocumentRoutesTests.Fixture"/>, through the REAL list route.
/// </summary>
[Trait("category", "external-access")]
public sealed class Issue3154_LinkedTermDocumentAffordanceTests : IClassFixture<ExternalRecordDocumentRoutesTests.Fixture>
{
    private static readonly Guid Project = Guid.Parse("a3154600-0000-4000-8000-00000000000a");
    private static readonly AccessRights Collaborate = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate);

    private readonly ExternalRecordDocumentRoutesTests.Fixture _fixture;

    public Issue3154_LinkedTermDocumentAffordanceTests(ExternalRecordDocumentRoutesTests.Fixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.WorkforceCeiling.Reset();
    }

    private static CallerPrincipal LinkedUser(bool linkedOnly) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = Guid.Parse("a3154600-0000-4000-8000-0000000000c1"),
        SystemUserId = Guid.Parse("a3154600-0000-4000-8000-000000000051"),
        Email = "pat.lawyer@customer.test",
        ProjectAccess = new[] { new CallerProjectAccess { ProjectId = Project, Rights = Collaborate } },
        LinkedContactOnlyRights = linkedOnly
            ? new Dictionary<(ExternalGrantRootType, Guid), AccessRights> { [(ExternalGrantRootType.Project, Project)] = Collaborate }
            : new Dictionary<(ExternalGrantRootType, Guid), AccessRights>(),
        LinkedContactGrantsOpenRecords = linkedOnly,
    };

    [Theory]
    [InlineData("linked-only, role lacks Create on sprk_document", true, AccessRights.Create, false, true)]  // must fire
    [InlineData("linked-only, role lacks Delete on sprk_document", true, AccessRights.Delete, true, false)]  // must fire
    [InlineData("linked-only, role holds both", true, AccessRights.None, true, true)]                        // must not
    [InlineData("the user's own, role lacks both", false, AccessRights.Create | AccessRights.Delete, true, true)] // must not
    public async Task DocumentsList_CanCreateAndCanDelete_AreTheWriteRoutesAnswers_ForTheLinkedTerm(
        string because, bool linkedOnly, AccessRights roleLacks, bool expectedCreate, bool expectedDelete)
    {
        _fixture.Principal = LinkedUser(linkedOnly);
        if (roleLacks != AccessRights.None)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.DocumentTable, roleLacks);

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/projects/{Project}/documents");

        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        var body = (await list.Content.ReadFromJsonAsync<ExternalDocumentListResponse>())!;
        body.CanCreate.Should().Be(expectedCreate, because);
        body.CanDelete.Should().Be(expectedDelete, because);
    }
}
