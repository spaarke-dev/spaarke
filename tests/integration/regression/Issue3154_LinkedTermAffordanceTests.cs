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

    // ── part 4: the event canDelete affordances (the list and the single GET) ──────────────────────────────────────────
    // The event delete route asks Read on the row's roots (plus the creator stamp per row) behind its DeleteEvent ceiling
    // (Delete on sprk_event). For a licensed user whose Read on the matter is ONLY the linked contact's, a role without that
    // Delete binds the term away, so the route would refuse: neither the list nor the single GET may offer Delete.

    [Theory]
    [InlineData("linked-only, role lacks Delete on sprk_event", true, true, false)]  // must fire
    [InlineData("linked-only, role holds Delete on sprk_event", true, false, true)]  // must not: the contact could delete
    [InlineData("the user's own, role lacks Delete on sprk_event", false, true, true)] // must not: the ceiling never binds it
    public async Task EventCanDelete_OnTheListAndTheSingleGet_IsTheDeleteRoutesAnswer_ForTheLinkedTerm(
        string because, bool linkedOnly, bool roleLacksEventDelete, bool expected)
    {
        _fixture.Principal = LinkedUser(linkedOnly);
        if (roleLacksEventDelete)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.EventTable, AccessRights.Delete);
        OpenEventOnTheMatter();

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");
        using var get = await client.GetAsync($"/api/v1/external/events/{Event}");

        list.StatusCode.Should().Be(HttpStatusCode.OK, "the list's own ceiling (Read) is met: " + await list.Content.ReadAsStringAsync());
        get.StatusCode.Should().Be(HttpStatusCode.OK, "the GET's own ceiling (Read) is met: " + await get.Content.ReadAsStringAsync());
        (await Json(list)).GetProperty("canDelete").GetBoolean().Should().Be(expected, "the list: " + because);
        (await Json(get)).GetProperty("canDelete").GetBoolean().Should().Be(expected, "the single GET: " + because);
    }

    // ── part 5a: the single event GET — each parent under its events list's ceiling, the linked term bound to it ────────
    // The route binds the linked term to Event Read only, and the per-parent ReadEventsCeiling check always admits a systemuser.
    // A matter read ONLY through the linked contact is therefore readable here only where the role lets that contact read the
    // matter's events list; otherwise the GET is the same uniform 404 the contact gets (and an unknown id gets).

    [Theory]
    [InlineData("linked-only, role reads sprk_event but not sprk_matter", true, true, HttpStatusCode.NotFound)] // must fire
    [InlineData("linked-only, role holds the events list's ceiling", true, false, HttpStatusCode.OK)]           // must not
    [InlineData("the user's own, role lacks Read on sprk_matter", false, true, HttpStatusCode.OK)]              // must not
    public async Task GetEvent_AParentReadOnlyThroughTheLinkedTerm_FollowsTheEventsListCeiling(
        string because, bool linkedOnly, bool roleLacksMatterRead, HttpStatusCode expected)
    {
        _fixture.Principal = LinkedUser(linkedOnly);
        if (roleLacksMatterRead)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.MatterTable, AccessRights.Read);
        OpenEventOnTheMatter();

        using var client = _fixture.CreateAuthenticatedClient();
        using var get = await client.GetAsync($"/api/v1/external/events/{Event}");
        using var unknown = await client.GetAsync($"/api/v1/external/events/{Guid.Parse("a3154500-0000-4000-8000-0000000e0099")}");

        get.StatusCode.Should().Be(expected, because + ": " + await get.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.NotFound)
        {
            unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await ReasonCode(get)).Should().Be(
                await ReasonCode(unknown), "a denied id and an unknown id get the same answer")
                .And.Be(Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.RecordUnavailableReasonCode);
        }
        else
        {
            (await Json(get)).GetProperty("sprk_eventid").GetString().Should().Be(Event.ToString());
        }
    }

    // ── part 4: assignable-people — the create right and the edit right, each on its own route's binding ───────────────
    // The route admits a caller who may create an event on the record (CreateEventCeiling + Create) OR edit one there
    // (UpdateEvent + Write). Its own ceiling (Matter Read + Contact Read) is met in every case, so the linked term reaches the
    // handler; each half must then decide on the principal its write route would hand ITS handler.

    public static TheoryData<string, bool, AccessRights, HttpStatusCode> AssignablePeopleCases => new()
    {
        // must fire: neither the create route nor the PATCH would let the linked contact act
        { "linked-only, role lacks Create and Write on sprk_event", true, AccessRights.Create | AccessRights.Write, HttpStatusCode.Forbidden },
        // must not: the edit half alone admits
        { "linked-only, role lacks Create on sprk_event only", true, AccessRights.Create, HttpStatusCode.OK },
        // must not: the create half alone admits
        { "linked-only, role lacks Write on sprk_event only", true, AccessRights.Write, HttpStatusCode.OK },
        // must not: the role meets both sets
        { "linked-only, role holds both", true, AccessRights.None, HttpStatusCode.OK },
        // must not: the user's own rights are never ceiling-bound
        { "the user's own, role lacks Create and Write on sprk_event", false, AccessRights.Create | AccessRights.Write, HttpStatusCode.OK },
    };

    [Theory]
    [MemberData(nameof(AssignablePeopleCases))]
    public async Task AssignablePeople_TheCreateAndEditRights_FollowTheLinkedTermsBinding(
        string because, bool linkedOnly, AccessRights roleLacks, HttpStatusCode expected)
    {
        _fixture.Principal = LinkedUser(linkedOnly);
        _fixture.ContactAccess.Answer = Knows(Colleague);
        if (roleLacks != AccessRights.None)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.EventTable, roleLacks);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{Matter}/assignable-people");

        response.StatusCode.Should().Be(expected, because + ": " + await response.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.Forbidden)
        {
            (await ReasonCode(response)).Should().Be(ExternalProjectDataEndpoints.EventAssignDeniedReasonCode);
            _fixture.ContactAccess.Calls.Should().BeEmpty("no contact id is read for a caller the route refuses");
        }
        else
        {
            (await Json(response)).GetProperty("value").EnumerateArray()
                .Select(p => p.GetProperty("contactId").GetString()).Should().Equal(Colleague.ToString());
        }
    }

    // ── part 5b: a right Dataverse itself grants is never linked-only for the ceiling (review round 3) ─────────────────────
    // For a caller Dataverse decides, the user's own term enters the composition at Read only, so the linked contact's Write and
    // Create are recorded linked-only even where Dataverse grants them too. The Contact Read ceiling a reassign or an assignee on
    // create asks of the linked term is then asked only when the user WITHOUT the link (Dataverse's answer included) lacks the
    // right; otherwise the linked user keeps every action it has without the link. The role lacks Read on contact throughout.

    /// <summary>A Dataverse-decided licensed user: its own term is Read on the matter (Dataverse's read set). <paramref name="linked"/>:
    /// the linked contact's Collaborate grant on top, its Write and Create recorded linked-only (the realistic map). Dataverse answers
    /// Write and AppendTo on the matter and the event Create privilege when <paramref name="dataverseWrites"/>, else Read only; it
    /// gives Write on the event row and AppendTo on the Task type in every case.</summary>
    private void DataverseDecidedUser(bool linked, bool dataverseWrites)
    {
        _fixture.Principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = DerivedContact,
            SystemUserId = SystemUserId,
            Email = "pat.lawyer@customer.test",
            ProjectAccess = Array.Empty<CallerProjectAccess>(),
            MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = linked ? Collaborate : AccessRights.Read },
            WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
            DataverseConfirmsWrites = true,
            LinkedContactOnlyRights = linked
                ? new Dictionary<(ExternalGrantRootType, Guid), AccessRights>
                {
                    [(ExternalGrantRootType.Matter, Matter)] = AccessRights.Write | AccessRights.Create,
                }
                : new Dictionary<(ExternalGrantRootType, Guid), AccessRights>(),
            LinkedContactGrantsOpenRecords = linked,
        };
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter,
            dataverseWrites ? AccessRights.Read | AccessRights.Write | AccessRights.AppendTo : AccessRights.Read);
        if (dataverseWrites)
            _fixture.Probe.HoldsAppOnly(SystemUserId, Sprk.Bff.Api.Api.Events.EventEndpoints.CreateEventPrivilege);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_events", Event, AccessRights.Read | AccessRights.Write);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventTypeRef.EntitySet, EventTypeRef.Task, AccessRights.Read | AccessRights.AppendTo);
        _fixture.ContactAccess.Answer = Knows(Colleague);
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.ContactTable, AccessRights.Read);
    }

    [Theory]
    [InlineData("linked, and Dataverse grants Write too", true, true, true)]         // must not fire: the realistic shape
    [InlineData("no link, Dataverse grants Write", false, true, true)]                // control: the same user without the link
    [InlineData("linked, Dataverse grants no Write: linked-only", true, false, false)] // must fire
    public async Task Part5b_Reassign_AWriteDataverseGrants_IsNotLinkedOnly_AndCanReassignAgrees(
        string because, bool linked, bool dataverseWrites, bool expected)
    {
        DataverseDecidedUser(linked, dataverseWrites);
        OpenEventOnTheMatter();

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");
        using var get = await client.GetAsync($"/api/v1/external/events/{Event}");

        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        get.StatusCode.Should().Be(HttpStatusCode.OK, await get.Content.ReadAsStringAsync());
        var row = (await Json(list)).GetProperty("value")[0];
        row.GetProperty("canEdit").GetBoolean().Should().BeTrue("the edit right itself is not in question");
        row.GetProperty("canReassign").GetBoolean().Should().Be(expected, "the list: " + because);
        (await Json(get)).GetProperty("canReassign").GetBoolean().Should().Be(expected, "the single GET: " + because);

        using var patch = await client.PatchAsync($"/api/v1/external/events/{Event}",
            JsonContent.Create(new { assignedToContactId = Colleague }));
        if (expected)
        {
            patch.StatusCode.Should().Be(HttpStatusCode.NoContent, because + ": " + await patch.Content.ReadAsStringAsync());
            _fixture.Data.EventUpdates.Should().ContainSingle();
        }
        else
        {
            patch.StatusCode.Should().Be(HttpStatusCode.Forbidden, because + ": " + await patch.Content.ReadAsStringAsync());
            (await ReasonCode(patch)).Should().Be(ExternalProjectDataEndpoints.EventAssignDeniedReasonCode);
            _fixture.Data.EventUpdates.Should().BeEmpty("nothing is written");
        }

        _fixture.Probe.Calls.Should().BeEmpty("never OBO on the external plane");
    }

    [Theory]
    [InlineData("linked, and Dataverse grants Create too", true, true, HttpStatusCode.Created)]          // must not fire
    [InlineData("no link, Dataverse grants Create", false, true, HttpStatusCode.Created)]                 // control
    [InlineData("linked, Dataverse grants no Create: linked-only", true, false, HttpStatusCode.Forbidden)] // must fire
    public async Task Part5b_CreateEvent_WithAnAssignee_ACreateDataverseGrants_IsNotLinkedOnly(
        string because, bool linked, bool dataverseWrites, HttpStatusCode expected)
    {
        DataverseDecidedUser(linked, dataverseWrites);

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
