using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// spaarke-SPA-external-access-platform-r4 task 014b (FR-35, FR-36, FR-37; owner Q-1–Q-7, S-1–S-4; uac-r2 review of task 014,
/// Q1–Q6, and its conditions of 2026-11-16): the event forms' BFF — the creatable event types on the event lists, the create's new
/// fields and rules, the per-row edit affordances, <c>GET</c> and <c>PATCH /api/v1/external/events/{id}</c>, and
/// <c>GET /api/v1/external/{root}/{id}/assignable-people</c>.
/// </summary>
/// <remarks>
/// Driven through the REAL routes, filters and handlers on <see cref="ExternalTodoScopeTestFixture"/>, as
/// <see cref="ExternalRootEventCreateContractTests"/> is. Doubles sit at module boundaries only: the principal, the data service's
/// virtual reads and writes (<c>CreateEventCallCount</c> and <c>EventUpdates</c> are the load-bearing "nothing written"), the
/// owner resolver, the caller's own Dataverse access probe (which records every question, so "asked once" and "not asked" are
/// asserted) and <see cref="RecordContactAccessService"/> (its rules — Restricted, Secure, the deny list, removed and inactive
/// contacts, a read fault — are pinned by <c>RecordContactAccessServiceTests</c>). Placement: <c>tests/integration/contract/**</c>
/// (ADR-038, endpoint contract).
/// </remarks>
[Trait("category", "external-access")]
public sealed class ExternalEventFormsContractTests : IClassFixture<ExternalTodoScopeTestFixture>
{
    private static readonly Guid Matter = Guid.Parse("a0140000-0000-4000-8000-00000000e002");
    private static readonly Guid OtherMatter = Guid.Parse("a0140000-0000-4000-8000-00000000e012");
    private static readonly Guid Project = Guid.Parse("a0140000-0000-4000-8000-00000000e001");
    private static readonly Guid Event = Guid.Parse("a0140000-0000-4000-8000-0000000e0001");
    private static readonly Guid UnknownEvent = Guid.Parse("a0140000-0000-4000-8000-0000000e00ff");
    private static readonly Guid SystemUserId = Guid.Parse("a0140000-0000-4000-8000-00000000e051");
    private static readonly Guid ContactId = Guid.Parse("a0140000-0000-4000-8000-00000000e0c1");
    private static readonly Guid Colleague = Guid.Parse("a0140000-0000-4000-8000-00000000e0c2");
    private static readonly Guid Stranger = Guid.Parse("a0140000-0000-4000-8000-00000000e0c3");

    private static readonly Guid Reminder = Guid.Parse("a0140000-0000-4000-8000-0000000071e1");
    private static readonly Guid Retired = Guid.Parse("a0140000-0000-4000-8000-0000000071e2");
    private static readonly Guid Invoice = Guid.Parse("a0140000-0000-4000-8000-00000000f1e1");

    private const string EventCreatePrivilege = "prvCreatesprk_Event";
    private const string EventSet = "sprk_events";
    private const string RecordUnavailable = "sdap.access.deny.record_unavailable";

    private readonly ExternalTodoScopeTestFixture _fixture;

    public ExternalEventFormsContractTests(ExternalTodoScopeTestFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.WorkforceCeiling.Reset();
        _fixture.Data.EventTypes.Add(new ExternalDataService.EventTypeOption(Reminder, "Reminder", RequiresDueDate: true, IsActive: true));
        _fixture.Data.EventTypes.Add(new ExternalDataService.EventTypeOption(Retired, "Retired", RequiresDueDate: false, IsActive: false));
    }

    // ── principals and records ───────────────────────────────────────────────────────────────────────────────────────

    private static CallerPrincipal Contact(params (Guid Matter, ExternalAccessLevel Level)[] matters) => new()
    {
        Plane = CallerPrincipalPlane.CiamContact,
        ContactId = ContactId,
        Email = "caller@outside.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = matters.ToDictionary(m => m.Matter, m => ExternalAccessLevels.ToAccessRights(m.Level)),
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
    };

    private static CallerPrincipal SystemUser(AccessRights onMatter) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = ContactId,
        SystemUserId = SystemUserId,
        Email = "caller@outside.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = onMatter },
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
        DataverseConfirmsWrites = true,
    };

    /// <summary>The event, filed under <paramref name="matters"/>, readable by the single read with the given type and status.</summary>
    private void EventFiledUnder(Guid typeId, int status, params Guid[] matters)
    {
        _fixture.Data.EventTargets[Event] = new ExternalDataService.DeleteTarget(
            null, ContactId,
            matters.Select(m => new ExternalDataService.DeleteTargetParent(ExternalDataService.DocumentParentKind.Matter, m)).ToList(),
            InvoiceLinks: Array.Empty<Guid>());
        _fixture.Data.EventsById[Event] = Dto(typeId, status, matters);
    }

    private static ExternalEventDto Dto(Guid typeId, int status, params Guid[] matters) => new()
    {
        SprkEventid = Event.ToString(),
        SprkName = "Hearing",
        SprkStatus = status,
        EventTypeId = typeId.ToString(),
        EventTypeName = typeId == Reminder ? "Reminder" : "Task",
        Parents = matters.Select(m => new ExternalEventParent(ExternalDataService.TodoRootKind.Matter, m, "Matter name")).ToList(),
        InvoiceLinks = Array.Empty<Guid>(), // links to no invoice (the list hides a row whose links were not read)
        DeleteTarget = TargetOf(null, null, false, matters), // unstamped: nobody's to delete
    };

    /// <summary>D-58 (#3744): a list row's delete-own facts, as the real list read parses them from its own columns.</summary>
    private static ExternalDataService.DeleteTarget TargetOf(
        Guid? createdByPerson, Guid? createdByContact, bool unreadableLink, IEnumerable<Guid> matters) =>
        new(createdByPerson, createdByContact,
            matters.Select(m => new ExternalDataService.DeleteTargetParent(ExternalDataService.DocumentParentKind.Matter, m)).ToList(),
            unreadableLink, Array.Empty<Guid>());

    /// <summary>The event under <see cref="Matter"/>, linked to <paramref name="invoice"/> (review pass 2, F1).</summary>
    private static ExternalEventDto DtoLinkedTo(Guid invoice) => new()
    {
        SprkEventid = Event.ToString(),
        SprkName = "Hearing",
        SprkStatus = EventStatusCode.Open,
        EventTypeId = EventTypeRef.Task.ToString(),
        EventTypeName = "Task",
        Parents = new[] { new ExternalEventParent(ExternalDataService.TodoRootKind.Matter, Matter, "Matter name") },
        InvoiceLinks = new[] { invoice },
    };

    /// <summary>Another event under <see cref="Matter"/> (and <paramref name="alsoUnder"/>), numbered <paramref name="n"/> (review
    /// pass 2, F3). <paramref name="unreadableLink"/>: one of its root lookups could not be read (D-58).</summary>
    private static ExternalEventDto Row(
        int n, Guid? createdByPerson = null, Guid? createdByContact = null, Guid? alsoUnder = null, bool unreadableLink = false,
        ChildRowRoots ruleRoots = default)
    {
        var matters = alsoUnder is { } other ? new[] { Matter, other } : new[] { Matter };
        return new()
        {
            SprkEventid = RowId(n).ToString(),
            SprkCreatedbypersonValue = createdByPerson?.ToString(),
            SprkCreatedbycontactValue = createdByContact?.ToString(),
            SprkName = $"Row {n}",
            SprkStatus = EventStatusCode.Open,
            EventTypeId = EventTypeRef.Task.ToString(),
            EventTypeName = "Task",
            Parents = matters.Select(m => new ExternalEventParent(ExternalDataService.TodoRootKind.Matter, m, "Matter name")).ToList(),
            InvoiceLinks = Array.Empty<Guid>(),
            DeleteTarget = TargetOf(createdByPerson, createdByContact, unreadableLink, matters),
            RuleRoots = ruleRoots, // D-58 review F1: decided on only when the delete principal is narrower (default: withheld)
        };
    }

    private static Guid RowId(int n) => Guid.Parse($"a0140000-0000-4000-8000-0000{n:D8}");

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    private static async Task<string?> Code(HttpResponseMessage response, string name = "errorCode")
    {
        var body = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty(name, out var v) ? v.GetString() : null;
    }

    private static Task<HttpResponseMessage> Patch(HttpClient client, Guid id, object body) =>
        client.PatchAsync($"/api/v1/external/events/{id}", JsonContent.Create(body));

    private static Task<HttpResponseMessage> Create(HttpClient client, object body) =>
        client.PostAsJsonAsync($"/api/v1/external/matters/{Matter}/events", body);

    private int TypeRowProbes(Guid typeId) =>
        _fixture.Probe.AppOnlyCalls.Count(c => c.EntitySet == EventTypeRef.EntitySet && c.RecordId == typeId);

    // =====================================================================
    // FR-35: creatableEventTypes on the event lists
    // =====================================================================

    [Fact]
    public async Task List_ForACollaboratorContact_OffersEveryActiveType_WithItsDueDateRule_AndNoInactiveOne()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        var types = (await Json(list)).GetProperty("creatableEventTypes").EnumerateArray()
            .Select(t => (Id: Guid.Parse(t.GetProperty("id").GetString()!), Due: t.GetProperty("requiresDueDate").GetBoolean()))
            .ToList();
        types.Should().BeEquivalentTo(new[] { (EventTypeRef.Task, false), (Reminder, true) });
        _fixture.Probe.AppOnlyCalls.Should().BeEmpty("a contact is not asked: an event type confers no access");
    }

    [Fact]
    public async Task List_ForAViewOnlyContact_OffersNoType_AndReadsNoTypeRow()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.ViewOnly));

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        var json = await Json(list);
        json.GetProperty("canCreate").GetBoolean().Should().BeFalse();
        json.GetProperty("creatableEventTypes").GetArrayLength().Should().Be(0);
        _fixture.Data.EventTypeReads.Should().Be(0);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task List_ForASystemUser_OffersOnlyTheTypesItHoldsAppendToOn_AskingEachRowOncePerRequest(bool onTask, bool onReminder)
    {
        _fixture.Principal = SystemUser(AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.AppendTo)
            .HoldsAppOnly(SystemUserId, EventCreatePrivilege);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventTypeRef.EntitySet, EventTypeRef.Task,
            onTask ? AccessRights.Read | AccessRights.AppendTo : AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventTypeRef.EntitySet, Reminder,
            onReminder ? AccessRights.Read | AccessRights.AppendTo : AccessRights.Read);

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        var json = await Json(list);
        var offered = json.GetProperty("creatableEventTypes").EnumerateArray()
            .Select(t => Guid.Parse(t.GetProperty("id").GetString()!)).ToList();
        var expected = new List<Guid>();
        if (onTask) expected.Add(EventTypeRef.Task);
        if (onReminder) expected.Add(Reminder);
        offered.Should().BeEquivalentTo(expected);
        json.GetProperty("canCreateTask").GetBoolean().Should().Be(onTask, "canCreateTask is the Task row's place in the same set");

        // The call-count pin: ONE type read, each candidate row asked ONCE, the inactive row never.
        _fixture.Data.EventTypeReads.Should().Be(1);
        TypeRowProbes(EventTypeRef.Task).Should().Be(1);
        TypeRowProbes(Reminder).Should().Be(1);
        TypeRowProbes(Retired).Should().Be(0);
        _fixture.Probe.Calls.Should().BeEmpty("never OBO on the external plane");
    }

    [Fact]
    public async Task List_WhenTheTypeRowsCannotBeRead_OffersNoCreate_AndStill200()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.Data.EventTypesFault = true;

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        list.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await Json(list);
        json.GetProperty("canCreate").GetBoolean().Should().BeFalse("no type set, no create offered");
        json.GetProperty("creatableEventTypes").GetArrayLength().Should().Be(0);
    }

    // =====================================================================
    // FR-35/FR-36: the create's type, priority, description, due-date and assignee rules
    // =====================================================================

    [Fact]
    public async Task Create_WithAnActiveTypeId_Is201_AndWritesTheTypePriorityDescriptionAndFirstAssignee()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.Answer = new RecordContactAccess.Known(new[] { new RecordAccessContact(Colleague, "Col League") });

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Create(client, new
        {
            sprk_name = "Call back",
            sprk_duedate = "2026-12-01",
            eventTypeId = Reminder,
            sprk_description = "Ask about the draft",
            assignedToContactId = Colleague,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var args = _fixture.Data.LastCreateEventArgs!.Value;
        var payload = ExternalDataService.BuildEventCreatePayload(args.Kind, args.RootId, args.Request, args.OwningTeamId, "Root", null);
        payload["sprk_EventType_Ref@odata.bind"].Should().Be($"/sprk_eventtype_refs({Reminder})");
        payload["sprk_priority"].Should().Be(100000001, "Normal when not sent");
        payload["sprk_description"].Should().Be("Ask about the draft");
        payload["sprk_AssignedTo@odata.bind"].Should().Be($"/contacts({Colleague})");
        _fixture.ContactAccess.Calls.Should().Equal(new[] { (ExternalGrantRootType.Matter, Matter) }, "the ROUTE's record");
    }

    [Theory]
    [InlineData("retired")]
    [InlineData("unknown")]
    public async Task Create_WithATypeOutsideTheActiveSet_Is400TypeNotAllowed_AndCreatesNothing(string which)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        var typeId = which == "retired" ? Retired : Guid.NewGuid();

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Create(client, new { sprk_name = "x", eventTypeId = typeId });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Code(response)).Should().Be("sdap.event.type_not_allowed");
        _fixture.Data.CreateEventCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Create_TaskAndADifferentTypeId_Is400_AndCreatesNothing()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Create(client, new { sprk_name = "x", eventType = "task", eventTypeId = Reminder, sprk_duedate = "2026-12-01" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Code(response)).Should().Be("sdap.event.type_not_allowed");
        _fixture.Data.CreateEventCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Create_ATypeThatRequiresADueDate_WithoutOne_Is400_WithOne_Is201()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));

        using var client = _fixture.CreateAuthenticatedClient();
        using var without = await Create(client, new { sprk_name = "x", eventTypeId = Reminder });
        without.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Code(without)).Should().Be("sdap.event.due_date_required");
        _fixture.Data.CreateEventCallCount.Should().Be(0);

        using var with = await Create(client, new { sprk_name = "x", eventTypeId = Reminder, sprk_duedate = "2026-12-01" });
        with.StatusCode.Should().Be(HttpStatusCode.Created, await with.Content.ReadAsStringAsync());

        // Must-not-fire: a type that does not require one creates without it.
        using var task = await Create(client, new { sprk_name = "x", eventTypeId = EventTypeRef.Task });
        task.StatusCode.Should().Be(HttpStatusCode.Created, await task.Content.ReadAsStringAsync());
        _fixture.Data.CreateEventCallCount.Should().Be(2);
    }

    [Fact]
    public async Task Create_ABadPriorityOrALongDescription_Is400_AndCreatesNothing()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));

        using var client = _fixture.CreateAuthenticatedClient();
        using var priority = await Create(client, new { sprk_name = "x", eventType = "task", sprk_priority = 3 });
        using var description = await Create(client, new { sprk_name = "x", eventType = "task", sprk_description = new string('d', 2001) });
        using var atTheLimit = await Create(client, new { sprk_name = "x", eventType = "task", sprk_priority = 100000003, sprk_description = new string('d', 2000) });

        (await Code(priority)).Should().Be("sdap.event.priority_invalid");
        (await Code(description)).Should().Be("sdap.event.description_too_long");
        atTheLimit.StatusCode.Should().Be(HttpStatusCode.Created, "2,000 characters and Urgent are allowed");
        _fixture.Data.CreateEventCallCount.Should().Be(1);
    }

    [Fact]
    public async Task Create_AnAssigneeOutsideTheAssignableSet_Is400_AndCreatesNothing()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.Answer = new RecordContactAccess.Known(new[] { new RecordAccessContact(Colleague, "Col League") });

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Create(client, new { sprk_name = "x", eventType = "task", assignedToContactId = Stranger });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Code(response)).Should().Be("sdap.event.assignee_not_allowed");
        _fixture.Data.CreateEventCallCount.Should().Be(0);
        _fixture.Ownership.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_WhenTheAssignableSetIsUnknown_Is503_AndCreatesNothing()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.Answer = new RecordContactAccess.Unknown(RecordContactAccessUnknownReason.GrantsUnreadable);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Create(client, new { sprk_name = "x", eventType = "task", assignedToContactId = Colleague });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await Code(response, "reasonCode")).Should().Be("sdap.event.assignees_unavailable");
        _fixture.Data.CreateEventCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Create_WithoutAnAssignee_DoesNotAskForTheAssignableSet()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Create(client, new { sprk_name = "x", eventType = "task" });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        _fixture.ContactAccess.Calls.Should().BeEmpty();
        var args = _fixture.Data.LastCreateEventArgs!.Value;
        ExternalDataService.BuildEventCreatePayload(args.Kind, args.RootId, args.Request, args.OwningTeamId, "Root", null)
            .Should().NotContainKey("sprk_AssignedTo@odata.bind");
    }

    [Fact]
    public async Task Create_WhenTheTypeRowsCannotBeRead_Is503_AndCreatesNothing()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.Data.EventTypesFault = true;

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Create(client, new { sprk_name = "x", eventType = "task" });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await Code(response, "reasonCode")).Should().Be("sdap.event.types_unavailable");
        _fixture.Data.CreateEventCallCount.Should().Be(0);
    }

    // LEGACY-EVENT-CREATE-R4 (CreateExternalEventRequest.IsLegacyUntypedCreate): the SPA deployed before task 015 sends no type for
    // an "Event". Its bodies keep creating an untyped event, exactly as before 014b, for one release; a NEW-shape body (one that sends
    // eventTypeId, sprk_priority, sprk_description or assignedToContactId, an explicit null included) must name its type.

    [Theory]
    [InlineData("{\"sprk_name\":\"Hearing\"}")]
    [InlineData("{\"sprk_name\":\"Hearing\",\"sprk_duedate\":\"2026-12-01\"}")]
    [InlineData("{\"sprk_name\":\"Hearing\",\"sprk_status\":1}")]
    [InlineData("{\"sprk_name\":\"Hearing\",\"eventType\":null}")]
    public async Task Create_ALegacyUntypedBody_Is201_Untyped_ExactlyAsBefore014b(string body)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.Data.EventTypesFault = true; // a type read would be a 503: the legacy body must not read the types at all

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.PostAsync($"/api/v1/external/matters/{Matter}/events",
            new StringContent(body, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        _fixture.Data.EventTypeReads.Should().Be(0);
        _fixture.ContactAccess.Calls.Should().BeEmpty();
        var args = _fixture.Data.LastCreateEventArgs!.Value;
        var payload = ExternalDataService.BuildEventCreatePayload(args.Kind, args.RootId, args.Request, args.OwningTeamId, "Root", Guid.Parse("7a1d0000-0000-0000-0000-000000000077"));
        payload.Keys.Should().NotContain(new[] { "sprk_EventType_Ref@odata.bind", "sprk_priority", "sprk_description", "sprk_AssignedTo@odata.bind" },
            "the pre-014b payload: no type, no priority, no description, no assignee");
        payload.Keys.Count(k => k.EndsWith("@odata.bind", StringComparison.Ordinal)).Should().Be(3, "the root, the owner and the record-type ref (task 077): no event-type or assignee bind");
        payload.Keys.Should().Contain(new[] { "sprk_regardingrecordid", "sprk_regardingrecordname", "sprk_regardingrecordurl" },
            "every event create, legacy body included, writes the ADR-024 resolver fields (task 077)");
    }

    [Theory]
    [InlineData("{\"sprk_name\":\"x\",\"eventTypeId\":null}")]
    [InlineData("{\"sprk_name\":\"x\",\"eventTypeId\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{\"sprk_name\":\"x\",\"sprk_priority\":100000002}")]
    [InlineData("{\"sprk_name\":\"x\",\"sprk_priority\":null}")]
    [InlineData("{\"sprk_name\":\"x\",\"sprk_description\":\"d\"}")]
    [InlineData("{\"sprk_name\":\"x\",\"assignedToContactId\":\"a0140000-0000-4000-8000-00000000e0c2\"}")]
    public async Task Create_ANewShapeBodyWithoutAType_Is400TypeRequired_AndReadsAndCreatesNothing(string body)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.Answer = new RecordContactAccess.Known(new[] { new RecordAccessContact(Colleague, "Col League") });

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.PostAsync($"/api/v1/external/matters/{Matter}/events",
            new StringContent(body, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Code(response)).Should().Be("sdap.event.type_required");
        _fixture.Data.EventTypeReads.Should().Be(0);
        _fixture.ContactAccess.Calls.Should().BeEmpty();
        _fixture.Data.CreateEventCallCount.Should().Be(0);
        _fixture.Ownership.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_TheTaskAlias_StillBindsTheTaskRow()
    {
        // LEGACY-EVENT-CREATE-R4, its other half: "task" alone maps to the Task row (and is typed: the creatable rules apply).
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Create(client, new { sprk_name = "x", eventType = "task" });

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var args = _fixture.Data.LastCreateEventArgs!.Value;
        ExternalDataService.BuildEventCreatePayload(args.Kind, args.RootId, args.Request, args.OwningTeamId, "Root", null)
            ["sprk_EventType_Ref@odata.bind"].Should().Be($"/sprk_eventtype_refs({EventTypeRef.Task})");
    }

    [Theory]
    [InlineData(true, HttpStatusCode.Created)]
    [InlineData(false, HttpStatusCode.Forbidden)]
    public async Task Create_ByASystemUser_NeedsAppendToOnTheChosenTypeRow(bool holds, HttpStatusCode expected)
    {
        _fixture.Principal = SystemUser(AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.AppendTo)
            .HoldsAppOnly(SystemUserId, EventCreatePrivilege);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventTypeRef.EntitySet, Reminder,
            holds ? AccessRights.Read | AccessRights.AppendTo : AccessRights.Read);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Create(client, new { sprk_name = "x", eventTypeId = Reminder, sprk_duedate = "2026-12-01" });

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        TypeRowProbes(Reminder).Should().Be(1);
        TypeRowProbes(EventTypeRef.Task).Should().Be(0, "only the chosen row is asked");
        _fixture.Data.CreateEventCallCount.Should().Be(holds ? 1 : 0);
    }

    // =====================================================================
    // FR-36 / owner Q-7: GET /events/{id} — Read on EVERY parent, else the uniform 404
    // =====================================================================

    [Theory]
    [InlineData(ExternalAccessLevel.ViewOnly, false)]
    [InlineData(ExternalAccessLevel.Collaborate, true)]
    [InlineData(ExternalAccessLevel.FullAccess, true)]
    public async Task Get_AReadableEvent_Is200_WithItsRegarding_AndTheEditAffordancesOfThePatch(ExternalAccessLevel level, bool canEdit)
    {
        _fixture.Principal = Contact((Matter, level));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/events/{Event}");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var json = await Json(response);
        json.GetProperty("regarding").GetProperty("kind").GetString().Should().Be("matter");
        json.GetProperty("regarding").GetProperty("id").GetString().Should().Be(Matter.ToString());
        json.GetProperty("canEdit").GetBoolean().Should().Be(canEdit);
        json.GetProperty("canChangeStatus").GetBoolean().Should().Be(canEdit);
        var allowed = json.GetProperty("allowedStatuses").EnumerateArray().Select(s => s.GetInt32()).ToList();
        if (canEdit)
            allowed.Should().NotContain(EventStatusCode.Open).And.Contain(EventStatusCode.Completed);
        else
            allowed.Should().BeEmpty();

        // canEdit agrees with the PATCH.
        using var patch = await Patch(client, Event, new { sprk_priority = 100000002 });
        patch.StatusCode.Should().Be(canEdit ? HttpStatusCode.NoContent : HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Get_AnUnknownId_AndAnEventWithOneUnreadableParent_AreTheSameUniform404()
    {
        // uac-r2 Q6: denied and not-found cannot be told apart.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter, OtherMatter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var denied = await client.GetAsync($"/api/v1/external/events/{Event}");
        using var unknown = await client.GetAsync($"/api/v1/external/events/{UnknownEvent}");

        denied.StatusCode.Should().Be(HttpStatusCode.NotFound);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await ShouldBeTheSame404(denied, unknown);
    }

    [Fact]
    public async Task Get_WhenEveryParentIsReadable_ButTheReadWithholdsTheEvent_IsTheUniform404()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.Data.EventsById.Clear(); // the list rules (visibility, invoice chain) hide it

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/events/{Event}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Code(response, "reasonCode")).Should().Be(RecordUnavailable);
    }

    // Review pass 2 (F1): the GET applies the lists' invoice hiding itself — the read only reads the links. These go through the
    // REAL hiding path (the route's HideInvoiceLinkedAsync over the host's ExternalInvoiceHiding seam), not a stub that drops the row.

    [Fact]
    public async Task Get_AnEventLinkedToAnInvoiceTheCallerMayNotSee_IsTheUniform404_TheSameAsAnUnknownId()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.Data.EventsById[Event] = DtoLinkedTo(Invoice);
        _fixture.InvoiceHiding = InvoiceHidingStub.Hiding(Invoice);

        using var client = _fixture.CreateAuthenticatedClient();
        using var hidden = await client.GetAsync($"/api/v1/external/events/{Event}");
        using var unknown = await client.GetAsync($"/api/v1/external/events/{UnknownEvent}");

        hidden.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await ShouldBeTheSame404(hidden, unknown);
        _fixture.InvoiceHiding.Calls.Should().ContainSingle().Which.Should().Equal(Invoice);
    }

    [Fact]
    public async Task Get_AnEventLinkedToAnInvoiceTheCallerMaySee_Is200()
    {
        // Must-not-fire: the same event, the invoice visible.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.Data.EventsById[Event] = DtoLinkedTo(Invoice);
        _fixture.InvoiceHiding = InvoiceHidingStub.NoneHidden();

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/events/{Event}");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _fixture.InvoiceHiding.Calls.Should().ContainSingle().Which.Should().Equal(Invoice);
    }

    [Fact]
    public async Task Get_WhenTheInvoiceDecisionFaults_Is503_NotA404()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.Data.EventsById[Event] = DtoLinkedTo(Invoice);
        _fixture.InvoiceHiding = InvoiceHidingStub.Faulting();

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/events/{Event}");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await Code(response, "reasonCode")).Should().Be("sdap.event.unavailable");
    }

    [Fact]
    public async Task Get_WhenTheEventRowCannotBeRead_Is503_NotA404()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.Data.EventTargetFault = true;

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/events/{Event}");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await Code(response, "reasonCode")).Should().Be("sdap.event.unavailable");
    }

    // uac-r2 gate (PR #2869) F1: the GET applies the parent table's workforce ceiling (Read on the parent table and on sprk_event),
    // as the event lists do — the route's own ceiling is sprk_event Read only. Refused is the uniform 404, the same as an unknown id.

    /// <summary>A workforce contact (no systemuser, so the role ceiling applies) holding <paramref name="level"/> on <see cref="Matter"/>.</summary>
    private static CallerPrincipal WorkforceContact(ExternalAccessLevel level) => new()
    {
        Plane = CallerPrincipalPlane.Workforce, // no SystemUserId: the role ceiling applies (CeilingRouteTestData.WorkforceContact)
        ContactId = ContactId,
        Email = "staff@customer.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = ExternalAccessLevels.ToAccessRights(level) },
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
    };

    [Fact]
    public async Task Get_AWorkforceContactWhoseRoleCannotReadTheParentTable_IsTheUniform404_TheSameAsAnUnknownId()
    {
        _fixture.Principal = WorkforceContact(ExternalAccessLevel.FullAccess);
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.MatterTable, AccessRights.Read);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var refused = await client.GetAsync($"/api/v1/external/events/{Event}");
        using var unknown = await client.GetAsync($"/api/v1/external/events/{UnknownEvent}");

        refused.StatusCode.Should().Be(HttpStatusCode.NotFound, await refused.Content.ReadAsStringAsync());
        await ShouldBeTheSame404(refused, unknown);
    }

    [Fact]
    public async Task Get_AWorkforceContactWhoseRoleReadsTheParentTable_Is200()
    {
        // Must-not-fire: the owner's prerequisite role.
        _fixture.Principal = WorkforceContact(ExternalAccessLevel.FullAccess);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/events/{Event}");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    // uac-r2 gate F2: the row served must be the row checked — its parents set-equal to the parents the read gate checked.

    [Theory]
    [InlineData(true)]  // the served row names a parent the gate never checked
    [InlineData(false)] // the served row drops a parent the gate checked
    public async Task Get_WhenTheServedRowsParentsDifferFromTheCheckedParents_IsTheUniform404(bool extra)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess), (OtherMatter, ExternalAccessLevel.FullAccess));
        if (extra)
        {
            EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
            _fixture.Data.EventsById[Event] = Dto(EventTypeRef.Task, EventStatusCode.Open, Matter, OtherMatter);
        }
        else
        {
            EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter, OtherMatter);
            _fixture.Data.EventsById[Event] = Dto(EventTypeRef.Task, EventStatusCode.Open, Matter);
        }

        using var client = _fixture.CreateAuthenticatedClient();
        using var mismatched = await client.GetAsync($"/api/v1/external/events/{Event}");
        using var unknown = await client.GetAsync($"/api/v1/external/events/{UnknownEvent}");

        mismatched.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await ShouldBeTheSame404(mismatched, unknown);
    }

    [Fact]
    public async Task Get_WhenTheServedRowsParentsMatchTheCheckedParents_InAnyOrder_Is200()
    {
        // Must-not-fire: the same set, listed in another order.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess), (OtherMatter, ExternalAccessLevel.FullAccess));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter, OtherMatter);
        _fixture.Data.EventsById[Event] = Dto(EventTypeRef.Task, EventStatusCode.Open, OtherMatter, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/events/{Event}");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    // uac-r2 gate F3: naming an assignee reads contacts, so the create needs the contact table's Read on the workforce role
    // ceiling — checked BEFORE the assignable set is read.

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Create_ByAWorkforceContactWhoseRoleCannotReadContacts_WithAnAssignee_Is403_AndReadsNoAssignableSet(bool inTheSet)
    {
        _fixture.Principal = WorkforceContact(ExternalAccessLevel.Collaborate);
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.ContactTable, AccessRights.Read);
        _fixture.ContactAccess.Answer = new RecordContactAccess.Known(new[] { new RecordAccessContact(Colleague, "Col League") });

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Create(client, new { sprk_name = "x", eventType = "task", assignedToContactId = inTheSet ? Colleague : Stranger });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        (await Code(response, "reasonCode")).Should().Be(ExternalProjectDataEndpoints.EventAssignDeniedReasonCode);
        _fixture.ContactAccess.Calls.Should().BeEmpty("the ceiling refuses before the assignable set is read");
        _fixture.Data.CreateEventCallCount.Should().Be(0);
        _fixture.Ownership.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]  // must not fire: the owner's prerequisite role, an assignee in the set
    [InlineData(false)] // must not fire: no Read on contacts, but no assignee named
    public async Task Create_ByAWorkforceContact_WithoutTheContactCheckApplying_Is201(bool withAssignee)
    {
        _fixture.Principal = WorkforceContact(ExternalAccessLevel.Collaborate);
        if (!withAssignee)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.ContactTable, AccessRights.Read);
        _fixture.ContactAccess.Answer = new RecordContactAccess.Known(new[] { new RecordAccessContact(Colleague, "Col League") });

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = withAssignee
            ? await Create(client, new { sprk_name = "x", eventType = "task", assignedToContactId = Colleague })
            : await Create(client, new { sprk_name = "x", eventType = "task" });

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        _fixture.Data.CreateEventCallCount.Should().Be(1);
        _fixture.ContactAccess.Calls.Should().HaveCount(withAssignee ? 1 : 0);
    }

    private static async Task ShouldBeTheSame404(HttpResponseMessage a, HttpResponseMessage b)
    {
        static async Task<string> Shape(HttpResponseMessage r)
        {
            var json = await Json(r);
            return string.Join("|", json.EnumerateObject()
                .Where(p => p.Name is not ("correlationId" or "traceId"))
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => $"{p.Name}={p.Value}"));
        }

        (await Shape(a)).Should().Be(await Shape(b));
        (await Code(a, "reasonCode")).Should().Be(RecordUnavailable);
    }

    // =====================================================================
    // FR-36: PATCH /events/{id} — the edit right, re-checked every time (uac-r2 Q1)
    // =====================================================================

    [Fact]
    public async Task Patch_ByAViewOnlyReader_Is403EventUpdate_AndWritesNothing()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.ViewOnly));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_name = "Renamed" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Code(response, "reasonCode")).Should().Be("sdap.access.deny.event_update");
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ExternalAccessLevel.Collaborate)]
    [InlineData(ExternalAccessLevel.FullAccess)]
    public async Task Patch_ByAnEditor_Is204_AndWritesOnlyTheSentFields(ExternalAccessLevel level)
    {
        _fixture.Principal = Contact((Matter, level));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_name = "Renamed", sprk_priority = 100000003 });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        _fixture.Data.EventUpdates.Should().ContainSingle().Which.Payload.Should().BeEquivalentTo(
            new Dictionary<string, object?> { ["sprk_eventname"] = "Renamed", ["sprk_priority"] = 100000003 });
    }

    [Theory]
    [InlineData(EventStatusCode.Completed)]
    [InlineData(EventStatusCode.Cancelled)]
    [InlineData(EventStatusCode.OnHold)]
    [InlineData(EventStatusCode.Draft)]
    public async Task Patch_AnyStatus_IsWrittenWithItsStatecode(int status)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_status = status });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        var payload = _fixture.Data.EventUpdates.Single().Payload;
        payload["statuscode"].Should().Be(status);
        payload["statecode"].Should().Be(EventStatusCode.GetStateCode(status));
    }

    [Theory(DisplayName = "405b (#4428): the external PATCH cannot complete a renewal due or grace Task (409) and writes nothing; another status, and another engine Task's completion, is written")]
    [InlineData("period:3/due", EventStatusCode.Completed, HttpStatusCode.Conflict)]
    [InlineData("period:3/grace", EventStatusCode.Completed, HttpStatusCode.Conflict)]
    [InlineData("period:3/due", EventStatusCode.OnHold, HttpStatusCode.NoContent)]
    [InlineData("period:3/instruction", EventStatusCode.Completed, HttpStatusCode.NoContent)]
    [InlineData("response", EventStatusCode.Completed, HttpStatusCode.NoContent)]
    public async Task Patch_ARenewalTask_IsNotCompletedHere(string member, int status, HttpStatusCode expected)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.RenewalStamps.MemberKeys[Event] = member;

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_status = status });

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.NoContent)
        {
            _fixture.Data.EventUpdates.Should().ContainSingle();
            return;
        }

        (await Code(response, "errorCode")).Should().Be("rules.close.use_closure_route");
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Theory(DisplayName = "405d must-fire: the external PATCH cannot complete a notice on a right: 409 under its own code and words, which do not speak of a renewal; nothing is written")]
    [InlineData(false, "This task cannot be completed here. It is completed inside Spaarke, in the docket task list, with Close.")]
    [InlineData(true, "This task no longer names the Action it came from (deleted or removed). It can't be closed any more; someone who may delete records can delete it.")]
    public async Task Patch_ARightNotice_IsNotCompletedHere(bool actionGone, string expected)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.RenewalStamps.MemberKeys[Event] = "notice:sample-a:s1";
        if (actionGone)
            _fixture.RenewalStamps.ActionGone.Add(Event);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_status = EventStatusCode.Completed });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Code(response, "errorCode")).Should().Be("rules.close.use_closure_route.notice");
        (await Code(response, "title")).Should().Be("Task closed in the docket");
        (await Code(response, "detail")).Should().Be(expected);
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Theory(DisplayName = "405b (uac-r2, 2026-12-23): the external 409 says where a renewal Task is completed, or, when its Action was deleted, that it can't be closed any more and who can delete it")]
    [InlineData(false, "This renewal task cannot be completed here. It is completed inside Spaarke, in the docket task list, with Close.")]
    [InlineData(true, "This renewal task no longer names the Action it came from (deleted or removed). It can't be closed any more; someone who may delete records can delete it.")]
    public async Task Patch_ARenewalTask_SaysWhatWorks(bool actionGone, string expected)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.RenewalStamps.MemberKeys[Event] = "period:3/due";
        if (actionGone)
            _fixture.RenewalStamps.ActionGone.Add(Event);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_status = EventStatusCode.Completed });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Code(response, "detail")).Should().Be(expected);
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Theory(DisplayName = "#4428 must-fire: the external PATCH cannot complete an engine Task whose type records an Action, in both positions of the renewals switch: 409 with words that name no screen, no Action and no renewal; nothing is written")]
    [InlineData(Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RecordsAnAction, false, true, "This task can't be completed here. Ask the team you work with to close it for you.")]
    [InlineData(Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RecordsAnAction, false, false, "This task can't be completed here. Ask the team you work with to close it for you.")]
    [InlineData(Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RecordsAnAction, true, true, "This task no longer names the Action it came from (deleted or removed). It can't be closed any more; someone who may delete records can delete it.")]
    [InlineData(null, false, true, "This task has no task type, so it can't be completed.")]
    public async Task Patch_ATaskThatRecordsAnAction_IsNotCompletedHere(string? type, bool actionGone, bool renewalsOn, string expected)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.RenewalStamps.MemberKeys[Event] = "response";
        _fixture.RenewalStamps.TypeCodes[Event] = type;
        _fixture.RenewalStamps.RenewalsOn = renewalsOn;
        if (actionGone)
            _fixture.RenewalStamps.ActionGone.Add(Event);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_status = EventStatusCode.Completed });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Code(response, "errorCode")).Should().Be("rules.close.use_closure_route");
        (await Code(response, "title")).Should().Be("Task can't be completed here");
        (await Code(response, "detail")).Should().Be(expected);
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Theory(DisplayName = "#4428 fail closed: the external PATCH of an engine Task to Completed with no release in force, or when its read faults, is 503 and writes nothing")]
    [InlineData(Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.None)]
    [InlineData(Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.Faults)]
    public async Task Patch_Completed_WithoutARelease_Is503(Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead release)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.RenewalStamps.MemberKeys[Event] = "response";
        _fixture.RenewalStamps.Release = release;

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_status = EventStatusCode.Completed });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("secret-detail").And.NotContain("rules.");
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b: the external PATCH declares the statuses it answers a renewal Task with")]
    public void Patch_DeclaresItsRenewalAnswers()
    {
        using var client = _fixture.CreateAuthenticatedClient();
        var patch = _fixture.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .Single(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IEndpointNameMetadata>()?.EndpointName == "UpdateExternalEvent");

        patch.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Http.Metadata.IProducesResponseTypeMetadata>().Select(m => m.StatusCode)
            .Should().Contain([409, 503]);
    }

    [Fact(DisplayName = "405b switch off: the external PATCH completes a renewal Task as before; its stamps are read once, for whether it is a notice on a right (task 405d)")]
    public async Task Patch_ARenewalTask_WhileRenewalsAreOff_IsCompleted()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.RenewalStamps.MemberKeys[Event] = "period:3/due";
        _fixture.RenewalStamps.RenewalsOn = false;

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_status = EventStatusCode.Completed });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        _fixture.Data.EventUpdates.Should().ContainSingle();
        _fixture.RenewalStamps.Asked.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b fail closed: the external PATCH to Completed whose stamp read faults is 503 and writes nothing")]
    public async Task Patch_Completed_WhenTheStampsCannotBeRead_Is503()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.RenewalStamps.Fault = new TimeoutException("down");

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_status = EventStatusCode.Completed });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Theory(DisplayName = "405b access first (and #4428): a view-only reader's PATCH of a Task that is completed elsewhere is the same 403 as any event's, and neither its stamps nor the release are read")]
    [InlineData("period:3/due")]
    [InlineData("response")]
    public async Task Patch_ARenewalTask_ByAViewOnlyReader_IsTheUsual403(string member)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.ViewOnly));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.RenewalStamps.MemberKeys[Event] = member;
        _fixture.RenewalStamps.TypeCodes[Event] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RecordsAnAction;

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_status = EventStatusCode.Completed });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Code(response, "reasonCode")).Should().Be("sdap.access.deny.event_update");
        _fixture.RenewalStamps.Asked.Should().BeEmpty();
        _fixture.RenewalStamps.ReleaseReads.Should().Be(0);
    }

    [Fact]
    public async Task Patch_ABodyThatSetsNothingEditable_Is400UpdateEmpty_AndReadsNothing()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.PatchAsync($"/api/v1/external/events/{Event}",
            new StringContent("{\"sprk_issecure\":true}", Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Code(response)).Should().Be("sdap.event.update_empty");
        _fixture.Data.EventTargetReads.Should().BeEmpty();
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Fact]
    public async Task Patch_AnUndefinedStatus_Is400_AndWritesNothing()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_status = 42 });

        (await Code(response)).Should().Be("sdap.event.status_invalid");
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Fact]
    public async Task Patch_WithAnEventTypeId_Is400TypeImmutable_BeforeAnyRead_AndWritesNothing()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_name = "x", eventTypeId = Reminder });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Code(response)).Should().Be("sdap.event.type_immutable");
        _fixture.Data.EventTargetReads.Should().BeEmpty("a body refused on its shape reads nothing");
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    // =====================================================================
    // R4 task 014c: PATCH reassigns as the internal reassign does (owner option (a); uac-r2 conditions G5, ceiling, every
    // parent, allow-list, fail closed). Column parity with EventDueAssigneeWrite.BuildPatchJson.
    // =====================================================================

    private static RecordContactAccess.Known Knows(params Guid[] contacts) =>
        new(contacts.Select(c => new RecordAccessContact(c, "Person")).ToArray());

    /// <summary>The reassign columns' shape: the assignee bind, the reassigned date (UTC, seconds) within the request window.</summary>
    private static void ShouldCarryTheReassign(IReadOnlyDictionary<string, object?> payload, Guid assignee, DateTimeOffset before, DateTimeOffset after)
    {
        payload["sprk_AssignedTo@odata.bind"].Should().Be($"/contacts({assignee:D})");
        var stamped = DateTimeOffset.ParseExact((string)payload["sprk_reassigneddate"]!, "yyyy-MM-ddTHH:mm:ssZ",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal);
        stamped.Should().BeOnOrAfter(before.AddSeconds(-1)).And.BeOnOrBefore(after);
    }

    [Fact]
    public async Task Patch_AReassignByACollaborator_OnOpenWork_Is204_AndWritesTheInternalReassignColumns()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.Answer = Knows(Colleague);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        var before = DateTimeOffset.UtcNow;
        using var response = await Patch(client, Event, new { assignedToContactId = Colleague });
        var after = DateTimeOffset.UtcNow;

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        var payload = _fixture.Data.EventUpdates.Single().Payload;
        payload.Keys.Should().BeEquivalentTo(
            "sprk_AssignedTo@odata.bind", "statuscode", "sprk_reassigneddate", "sprk_ReassignedBy@odata.bind");
        ShouldCarryTheReassign(payload, Colleague, before, after);
        payload["statuscode"].Should().Be(EventStatusCode.Reassigned);
        payload.Should().NotContainKey("statecode", "Reassigned is Active and the event is open work: the state stays Active");
        payload["sprk_ReassignedBy@odata.bind"].Should().Be($"/contacts({ContactId:D})", "the caller's own contact");
        _fixture.ContactAccess.Calls.Should().Equal(new[] { (ExternalGrantRootType.Matter, Matter) });
    }

    [Fact]
    public async Task Patch_WithoutAnAssignee_WritesNoReassignColumn_AndAsksNoAssignableSet()
    {
        // Must-not-fire for the reassign: an edit naming no assignee, or an explicit null (internal: null is "no reassign").
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var plain = await Patch(client, Event, new { sprk_name = "x" });
        using var withNull = await client.PatchAsync($"/api/v1/external/events/{Event}",
            new StringContent("{\"sprk_name\":\"y\",\"assignedToContactId\":null}", Encoding.UTF8, "application/json"));
        using var onlyNull = await client.PatchAsync($"/api/v1/external/events/{Event}",
            new StringContent("{\"assignedToContactId\":null}", Encoding.UTF8, "application/json"));

        plain.StatusCode.Should().Be(HttpStatusCode.NoContent);
        withNull.StatusCode.Should().Be(HttpStatusCode.NoContent);
        onlyNull.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Code(onlyNull)).Should().Be("sdap.event.update_empty");
        _fixture.Data.EventUpdates.Select(u => u.Payload.Keys.ToList()).Should().BeEquivalentTo(
            new[] { new List<string> { "sprk_eventname" }, new List<string> { "sprk_eventname" } });
        _fixture.ContactAccess.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Patch_AnEmptyAssigneeId_Is400AssigneeNotAllowed_BeforeAnyRead()
    {
        // Internal ShapeProblem: "The assignee must be a contact id." — refused on its shape, no I/O.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { assignedToContactId = Guid.Empty });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Code(response)).Should().Be("sdap.event.assignee_not_allowed");
        _fixture.Data.EventTargetReads.Should().BeEmpty();
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(EventStatusCode.Completed)]
    [InlineData(EventStatusCode.Cancelled)]
    [InlineData(EventStatusCode.OnHold)]
    public async Task Patch_AReassignWithAnExplicitStatus_TheStatusWins_WithItsStatecode(int status)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.Answer = Knows(Colleague);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        var before = DateTimeOffset.UtcNow;
        using var response = await Patch(client, Event, new { assignedToContactId = Colleague, sprk_status = status });
        var after = DateTimeOffset.UtcNow;

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        var payload = _fixture.Data.EventUpdates.Single().Payload;
        payload["statuscode"].Should().Be(status, "an explicit status in the same PATCH wins over Reassigned");
        payload["statecode"].Should().Be(EventStatusCode.GetStateCode(status));
        ShouldCarryTheReassign(payload, Colleague, before, after);
        payload["sprk_ReassignedBy@odata.bind"].Should().Be($"/contacts({ContactId:D})");
    }

    [Theory]
    [InlineData(EventStatusCode.Completed)]
    [InlineData(EventStatusCode.Closed)]
    [InlineData(EventStatusCode.Cancelled)]
    [InlineData(EventStatusCode.Transferred)]
    [InlineData(EventStatusCode.NoFurtherAction)]
    public async Task Patch_AReassignOfAnEventThatIsNotOpenWork_Is400ReassignNotOpen_AndWritesNothing(int current)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.Answer = Knows(Colleague);
        EventFiledUnder(EventTypeRef.Task, current, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { assignedToContactId = Colleague });
        // The CURRENT status decides (the internal gate reads the row before its write); reopening in the same PATCH does not help.
        using var reopening = await Patch(client, Event, new { assignedToContactId = Colleague, sprk_status = EventStatusCode.Open });

        foreach (var r in new[] { response, reopening })
        {
            r.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await Code(r)).Should().Be("sdap.event.reassign_not_open");
        }

        _fixture.Data.EventUpdates.Should().BeEmpty();

        // Must-not-fire: the open-work rule is the reassign's only — a plain edit of the same event is written.
        using var plain = await Patch(client, Event, new { sprk_name = "x" });
        plain.StatusCode.Should().Be(HttpStatusCode.NoContent, await plain.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(EventStatusCode.Draft)]
    [InlineData(EventStatusCode.Open)]
    [InlineData(EventStatusCode.OnHold)]
    [InlineData(EventStatusCode.Reassigned)]
    public async Task Patch_AReassignOfOpenWork_IsWritten(int current)
    {
        // Must-not-fire for reassign_not_open: EventStatusCode.IsOpenWork (owner decision A: Draft, Open, On Hold, Reassigned).
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.Answer = Knows(Colleague);
        EventFiledUnder(EventTypeRef.Task, current, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { assignedToContactId = Colleague });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        _fixture.Data.EventUpdates.Single().Payload["statuscode"].Should().Be(EventStatusCode.Reassigned);
    }

    [Fact]
    public async Task Patch_AnAssigneeWithoutAccessToOneOfTwoParents_Is400AssigneeNotAllowed_AndWritesNothing()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate), (OtherMatter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.AnswersByRecord[Matter] = Knows(Colleague);
        _fixture.ContactAccess.AnswersByRecord[OtherMatter] = Knows(Stranger);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter, OtherMatter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { assignedToContactId = Colleague });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await Code(response)).Should().Be("sdap.event.assignee_not_allowed");
        _fixture.Data.EventUpdates.Should().BeEmpty();
        _fixture.ContactAccess.Calls.Should().Contain((ExternalGrantRootType.Matter, OtherMatter), "EVERY parent is asked");
    }

    [Fact]
    public async Task Patch_AnAssigneeWithAccessToEveryParent_IsWritten_AndEveryParentIsAsked()
    {
        // Must-not-fire for assignee_not_allowed on a multi-parent event.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate), (OtherMatter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.AnswersByRecord[Matter] = Knows(Colleague);
        _fixture.ContactAccess.AnswersByRecord[OtherMatter] = Knows(Stranger, Colleague);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter, OtherMatter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { assignedToContactId = Colleague });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        _fixture.ContactAccess.Calls.Should().BeEquivalentTo(new[]
        {
            (ExternalGrantRootType.Matter, Matter), (ExternalGrantRootType.Matter, OtherMatter),
        });
        _fixture.Data.EventUpdates.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    // Review F2: the other parent is Known WITHOUT the assignee — Unknown still wins (503), in either order, never the 400.
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Patch_WhenOneParentsAssignableSetIsUnknown_Is503_AndWritesNothing(bool unknownFirst, bool otherHasAssignee)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate), (OtherMatter, ExternalAccessLevel.Collaborate));
        var unknown = new RecordContactAccess.Unknown(RecordContactAccessUnknownReason.GrantsUnreadable);
        var known = otherHasAssignee ? Knows(Colleague) : Knows(Stranger);
        _fixture.ContactAccess.AnswersByRecord[Matter] = unknownFirst ? unknown : known;
        _fixture.ContactAccess.AnswersByRecord[OtherMatter] = unknownFirst ? known : unknown;
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter, OtherMatter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { assignedToContactId = Colleague });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, await response.Content.ReadAsStringAsync());
        (await Code(response, "reasonCode")).Should().Be("sdap.event.assignees_unavailable");
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Patch_AReassignByAWorkforceContactWhoseRoleCannotReadContacts_Is403EventAssign_AndAsksNoSet(bool inTheSet)
    {
        _fixture.Principal = WorkforceContact(ExternalAccessLevel.Collaborate);
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.ContactTable, AccessRights.Read);
        _fixture.ContactAccess.Answer = Knows(Colleague);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { assignedToContactId = inTheSet ? Colleague : Stranger });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        (await Code(response, "reasonCode")).Should().Be(ExternalProjectDataEndpoints.EventAssignDeniedReasonCode);
        _fixture.ContactAccess.Calls.Should().BeEmpty("the ceiling refuses before the assignable set is read");
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]  // must not fire: the role reads contacts, an assignee in the set
    [InlineData(false)] // must not fire: no Read on contacts, but no assignee named
    public async Task Patch_ByAWorkforceContact_WithoutTheContactCeilingApplying_Is204(bool withAssignee)
    {
        _fixture.Principal = WorkforceContact(ExternalAccessLevel.Collaborate);
        if (!withAssignee)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.ContactTable, AccessRights.Read);
        _fixture.ContactAccess.Answer = Knows(Colleague);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = withAssignee
            ? await Patch(client, Event, new { assignedToContactId = Colleague })
            : await Patch(client, Event, new { sprk_name = "x" });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        _fixture.Data.EventUpdates.Should().ContainSingle();
        _fixture.ContactAccess.Calls.Should().HaveCount(withAssignee ? 1 : 0);
    }

    [Fact]
    public async Task Patch_AReassignByAViewOnlyReader_Is403EventUpdate_AndReadsNothingPastTheRightCheck()
    {
        // uac-r2 G5: the caller's right first; no app-only read of the event's fields, no assignable set, no write.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.ViewOnly));
        _fixture.ContactAccess.Answer = Knows(Colleague);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { assignedToContactId = Colleague });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Code(response, "reasonCode")).Should().Be("sdap.access.deny.event_update");
        _fixture.Data.EventByIdReads.Should().Be(0, "the open-work status is read only after the right check");
        _fixture.ContactAccess.Calls.Should().BeEmpty();
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Fact]
    public async Task Patch_AReassignByACollaborator_ReadsTheStatusOnlyAfterTheRightCheck()
    {
        // Must-not-fire pair of the G5 test: the same reassign by an editor reads the status once, then writes.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.Answer = Knows(Colleague);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { assignedToContactId = Colleague });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        _fixture.Data.EventByIdReads.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Patch_AReassignByASystemUser_ReassignedByIsItsLinkedContact_OrOmittedWithoutOne(bool linked)
    {
        // Internal (EventEndpoints.UpdateDueAssigneeAsync): reassigned-by is the systemuser's linked contact, and with none
        // (callerContactId null) BuildPatchJson leaves sprk_ReassignedBy out — the reassign itself is still written.
        _fixture.Principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = linked ? ContactId : Guid.Empty,
            SystemUserId = SystemUserId,
            Email = "caller@outside.test",
            ProjectAccess = Array.Empty<CallerProjectAccess>(),
            MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = AccessRights.Read },
            WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
            DataverseConfirmsWrites = true,
        };
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, Event, AccessRights.Read | AccessRights.Write);
        _fixture.ContactAccess.Answer = Knows(Colleague);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { assignedToContactId = Colleague });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        var payload = _fixture.Data.EventUpdates.Single().Payload;
        payload["statuscode"].Should().Be(EventStatusCode.Reassigned);
        if (linked)
            payload["sprk_ReassignedBy@odata.bind"].Should().Be($"/contacts({ContactId:D})");
        else
            payload.Should().NotContainKey("sprk_ReassignedBy@odata.bind");
        _fixture.Probe.Calls.Should().BeEmpty("never OBO on the external plane");
    }

    /// <summary>A Dataverse-decided systemuser with Write on <see cref="Matter"/> and the event row; its linked contact as given.</summary>
    private void SystemUserWhoseContactIs(Guid contactId, bool unreadable)
    {
        _fixture.Principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = contactId,
            ContactUnreadable = unreadable,
            SystemUserId = SystemUserId,
            Email = "caller@outside.test",
            ProjectAccess = Array.Empty<CallerProjectAccess>(),
            MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = AccessRights.Read },
            WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
            DataverseConfirmsWrites = true,
        };
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, Event, AccessRights.Read | AccessRights.Write);
    }

    [Fact]
    public async Task Patch_AReassignByASystemUserWhoseLinkedContactCouldNotBeRead_Is503_AndWritesNothing()
    {
        // Review K4: an UNREADABLE linked contact is unknown, not absent (CallerPrincipal.ContactUnreadable) — writing the reassign
        // without sprk_ReassignedBy would lose the audit column for good on a transient fault. The retry-able 503 instead.
        SystemUserWhoseContactIs(Guid.Empty, unreadable: true);
        _fixture.ContactAccess.Answer = Knows(Colleague);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { assignedToContactId = Colleague });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, await response.Content.ReadAsStringAsync());
        (await Code(response, "reasonCode")).Should().Be("sdap.event.unavailable");
        _fixture.Data.EventUpdates.Should().BeEmpty();
        _fixture.ContactAccess.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("no-linked-contact")] // must not fire: read and found absent — the internal behaviour, reassigned-by left out
    [InlineData("unreadable-no-reassign")] // must not fire: the rule is the reassign path's only
    public async Task Patch_ByASystemUserWithoutAReadableContact_IsWritten_WhenTheUnreadableRuleDoesNotApply(string fixture)
    {
        SystemUserWhoseContactIs(Guid.Empty, unreadable: fixture == "unreadable-no-reassign");
        _fixture.ContactAccess.Answer = Knows(Colleague);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = fixture == "no-linked-contact"
            ? await Patch(client, Event, new { assignedToContactId = Colleague })
            : await Patch(client, Event, new { sprk_name = "x" });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        var payload = _fixture.Data.EventUpdates.Single().Payload;
        payload.Should().NotContainKey("sprk_ReassignedBy@odata.bind");
        if (fixture == "no-linked-contact")
            payload["statuscode"].Should().Be(EventStatusCode.Reassigned);
    }

    [Fact]
    public void ReassignColumns_AreTheInternalReassignsColumns_AndAllowListed()
    {
        // Parity: the external reassign's columns are exactly the ones the internal BuildPatchJson emits for an assignee.
        var request = JsonSerializer.Deserialize<UpdateExternalEventRequest>(
            $"{{\"assignedToContactId\":\"{Colleague}\"}}")!;
        var now = new DateTimeOffset(2026, 11, 16, 9, 30, 15, TimeSpan.Zero);

        var external = ExternalProjectDataEndpoints.BuildEventUpdateWithReassign(request, ContactId, now);
        var internalJson = Sprk.Bff.Api.Api.Events.EventDueAssigneeWrite.BuildPatchJson(
            new Sprk.Bff.Api.Api.Events.UpdateEventDueAssigneeRequest(null, Colleague), ContactId, now);

        JsonSerializer.Serialize(external).Should().Be(internalJson, "the same columns and values, in the same order");
        external.Keys.Should().BeSubsetOf(ExternalDataService.EventUpdateColumns);
    }

    [Fact]
    public void EventDueAssigneeWrite_BuildPatchJson_IsByteIdentical_ToItsPre014cOutput()
    {
        // The internal reassign's output, pinned before 014c extracted its column logic (byte-for-byte, both callers).
        var now = new DateTimeOffset(2026, 11, 16, 9, 30, 15, TimeSpan.FromHours(2));
        var both = new Sprk.Bff.Api.Api.Events.UpdateEventDueAssigneeRequest(new DateOnly(2026, 12, 1), Colleague);

        Sprk.Bff.Api.Api.Events.EventDueAssigneeWrite.BuildPatchJson(both, ContactId, now).Should().Be(
            "{\"sprk_duedate\":\"2026-12-01\",\"sprk_rescheduleddate\":\"2026-11-16T07:30:15Z\","
            + "\"sprk_RescheduledBy@odata.bind\":\"/contacts(a0140000-0000-4000-8000-00000000e0c1)\","
            + "\"sprk_AssignedTo@odata.bind\":\"/contacts(a0140000-0000-4000-8000-00000000e0c2)\",\"statuscode\":659490007,"
            + "\"sprk_reassigneddate\":\"2026-11-16T07:30:15Z\","
            + "\"sprk_ReassignedBy@odata.bind\":\"/contacts(a0140000-0000-4000-8000-00000000e0c1)\"}");
        Sprk.Bff.Api.Api.Events.EventDueAssigneeWrite.BuildPatchJson(both, null, now).Should().Be(
            "{\"sprk_duedate\":\"2026-12-01\",\"sprk_rescheduleddate\":\"2026-11-16T07:30:15Z\","
            + "\"sprk_AssignedTo@odata.bind\":\"/contacts(a0140000-0000-4000-8000-00000000e0c2)\",\"statuscode\":659490007,"
            + "\"sprk_reassigneddate\":\"2026-11-16T07:30:15Z\"}");
    }

    [Fact]
    public async Task Patch_AnUnknownId_AndAnEventWithOneUnreadableParent_AreTheSameUniform404_AndWriteNothing()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter, OtherMatter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var denied = await Patch(client, Event, new { sprk_name = "x" });
        using var unknown = await Patch(client, UnknownEvent, new { sprk_name = "x" });

        denied.StatusCode.Should().Be(HttpStatusCode.NotFound);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await ShouldBeTheSame404(denied, unknown);
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Fact]
    public async Task Patch_WriteOnOneParent_ReadOnTheOther_Is403_AndWritesNothing()
    {
        // Every parent the event is filed under, not just one (uac-r2 Q1).
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess), (OtherMatter, ExternalAccessLevel.ViewOnly));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter, OtherMatter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_name = "x" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Code(response, "reasonCode")).Should().Be("sdap.access.deny.event_update");
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Fact]
    public async Task Patch_HiddenByTheExternalVisibilityPredicate_IsTheUniform404_AndUndecided_Is503()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        _fixture.Data.ExternalVisibility = ExternalDataService.LiveParentDecision.Withheld;
        using var hidden = await Patch(client, Event, new { sprk_name = "x" });
        _fixture.Data.ExternalVisibility = ExternalDataService.LiveParentDecision.Unavailable;
        using var undecided = await Patch(client, Event, new { sprk_name = "x" });

        hidden.StatusCode.Should().Be(HttpStatusCode.NotFound);
        undecided.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(429, HttpStatusCode.ServiceUnavailable)]
    [InlineData(503, HttpStatusCode.ServiceUnavailable)]
    [InlineData(500, HttpStatusCode.ServiceUnavailable)]
    [InlineData(412, HttpStatusCode.ServiceUnavailable)]
    [InlineData(404, HttpStatusCode.NotFound)]
    [InlineData(204, HttpStatusCode.NoContent)]
    public async Task Patch_WhenDataverseAnswersTheWriteWithAFailure_IsNeverASuccess(int dataverseStatus, HttpStatusCode expected)
    {
        // uac-r2 (the Dataverse read gate retries GET/HEAD only and hands a throttled PATCH back as 429/503): the REAL
        // UpdateEventAsync over a transport answering the PATCH; any non-success is the retry-able 503, a gone row the uniform 404.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        var transport = new PatchStatusHandler((HttpStatusCode)dataverseStatus);
        _fixture.Data.UpdateEventTransport = transport;

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_name = "x" });

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.ServiceUnavailable)
            (await Code(response, "reasonCode")).Should().Be("sdap.event.unavailable");
        transport.Requests.Should().Equal(new[] { $"PATCH https://org.test/api/data/v9.2/{EventSet}({Event})" }, "sent once, never retried here");
    }

    /// <summary>Answers every request with <paramref name="status"/> and records it (ADR-038 B1: a hand-written handler).</summary>
    private sealed class PatchStatusHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add($"{request.Method} {request.RequestUri}");
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    [Theory]
    [InlineData(AccessRights.Read | AccessRights.Write, HttpStatusCode.NoContent)]
    [InlineData(AccessRights.Read, HttpStatusCode.Forbidden)]
    [InlineData(AccessRights.None, HttpStatusCode.NotFound)] // review pass 2 (F4): Dataverse gives no Read on the row: can't read, the uniform 404
    [InlineData(null, HttpStatusCode.ServiceUnavailable)]
    public async Task Patch_ByASystemUserWithParentWrite_AlsoNeedsDataverseWriteOnTheEventRow(AccessRights? onRow, HttpStatusCode expected)
    {
        _fixture.Principal = SystemUser(AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, Event, onRow);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_name = "x" });

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.NotFound)
            (await Code(response, "reasonCode")).Should().Be(RecordUnavailable, "the SAME uniform 404 as a missing id");
        _fixture.Data.EventUpdates.Should().HaveCount(expected == HttpStatusCode.NoContent ? 1 : 0);
        _fixture.Probe.AppOnlyCalls.Should().Contain((SystemUserId, EventSet, Event), "the ROW is asked, app-only");
        _fixture.Probe.Calls.Should().BeEmpty("never OBO on the external plane");
    }

    [Fact]
    public async Task Patch_ByASystemUserWithoutParentWrite_Is403_AndTheRowIsNotAsked()
    {
        _fixture.Principal = SystemUser(AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, Event, AccessRights.Read | AccessRights.Write);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_name = "x" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _fixture.Probe.AppOnlyCalls.Should().NotContain(c => c.EntitySet == EventSet, "row Write never stands in for the parents");
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Fact]
    public async Task Patch_ABodyCarryingOwnershipOrSecurityColumns_WritesOnlyTheAllowListedOnes()
    {
        // uac-r2 2026-11-16 condition 3: ownership, the ancestor stamp, sprk_accesspermission and sprk_issecure are never written.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.PatchAsync($"/api/v1/external/events/{Event}", new StringContent(
            "{\"sprk_name\":\"x\",\"ownerid@odata.bind\":\"/teams(00000000-0000-0000-0000-000000000001)\",\"sprk_issecure\":true," +
            "\"sprk_accesspermission\":1,\"sprk_coreancestor\":\"y\",\"statecode\":1}", Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        _fixture.Data.EventUpdates.Single().Payload.Keys.Should().Equal("sprk_eventname");
    }

    [Theory]
    [InlineData(true, HttpStatusCode.BadRequest)]
    [InlineData(false, HttpStatusCode.NoContent)]
    public async Task Patch_ClearingTheDueDate_IsRefusedOnlyWhenTheEventsTypeRequiresOne(bool requiring, HttpStatusCode expected)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(requiring ? Reminder : EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.PatchAsync($"/api/v1/external/events/{Event}",
            new StringContent("{\"sprk_duedate\":null}", Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        if (requiring)
        {
            (await Code(response)).Should().Be("sdap.event.due_date_required");
            _fixture.Data.EventUpdates.Should().BeEmpty();
        }
        else
        {
            _fixture.Data.EventUpdates.Single().Payload.Should().ContainKey("sprk_duedate").WhoseValue.Should().BeNull();
        }
    }

    // =====================================================================
    // R4 review F1 (FR-06/07): event Delete is offered only where DELETE /events/{id} could admit the caller. The lists carry
    // `canDelete` (the documents list's D-27 rule: the route's ceiling, and the sprk_event Delete privilege for a Dataverse-decided
    // caller) and GET /events/{id} carries it on the row; the creator stamp stays per row on the client.
    // =====================================================================

    private const string EventDeletePrivilege = "prvDeletesprk_Event";

    /// <summary>A workforce contact (no systemuser, Dataverse does not decide) holding Collaborate on the matter.</summary>
    private static CallerPrincipal WorkforceContact() => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = ContactId,
        Email = "caller@outside.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate) },
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
    };

    private async Task<(bool? List, bool? Get)> CanDeleteAnswersAsync(HttpClient client)
    {
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");
        list.StatusCode.Should().Be(HttpStatusCode.OK, "the list's own ceiling needs Read only");
        using var get = await client.GetAsync($"/api/v1/external/events/{Event}");
        get.StatusCode.Should().Be(HttpStatusCode.OK, "the single read's ceiling needs Read only");
        static bool? Of(JsonElement json) => json.TryGetProperty("canDelete", out var v) ? v.GetBoolean() : null;
        return (Of(await Json(list)), Of(await Json(get)));
    }

    [Theory]
    [InlineData(false)] // must fire: the role keeps everything but Delete on sprk_event -> not offered
    [InlineData(true)]  // must not fire: the role holds it -> offered
    public async Task CanDelete_ForAWorkforceContact_FollowsTheDeleteRoutesCeiling_AndTheRouteAgrees(bool roleHoldsEventDelete)
    {
        _fixture.Principal = WorkforceContact();
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        if (!roleHoldsEventDelete)
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.EventTable, AccessRights.Delete);

        using var client = _fixture.CreateAuthenticatedClient();
        var (list, get) = await CanDeleteAnswersAsync(client);

        list.Should().Be(roleHoldsEventDelete);
        get.Should().Be(roleHoldsEventDelete);
        if (!roleHoldsEventDelete)
        {
            // The route refuses the same caller on its own, in its ceiling filter, before the handler: the list's "no" is its answer.
            using var delete = await client.DeleteAsync($"/api/v1/external/events/{Event}");
            await CeilingRouteTestData.ShouldBeCeilingDenial(delete, WorkforceRoleCeilingGate.DenyBaselinePrivilegeMissing);
        }
    }

    [Fact]
    public async Task CanDelete_ReadsTheEventDeleteCeiling_NotAnotherTablesDelete()
    {
        // Must not fire: losing Delete on documents, to-dos or the matter leaves event Delete offered (the route's own ceiling is asked).
        _fixture.Principal = WorkforceContact();
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.DocumentTable, AccessRights.Delete);

        using var client = _fixture.CreateAuthenticatedClient();
        var (list, get) = await CanDeleteAnswersAsync(client);

        list.Should().BeTrue();
        get.Should().BeTrue();
    }

    [Theory]
    [InlineData(ExternalAccessLevel.ViewOnly)]
    [InlineData(ExternalAccessLevel.Collaborate)]
    public async Task CanDelete_ForACiamContact_IsTrue_TheCreatorStampBeingTheClientsPerRowHalf(ExternalAccessLevel level)
    {
        // Must not fire: nothing here refuses a partner (the ceiling does not apply, Dataverse does not decide).
        _fixture.Principal = Contact((Matter, level));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        var (list, get) = await CanDeleteAnswersAsync(client);

        list.Should().BeTrue();
        get.Should().BeTrue();
    }

    [Theory]
    [InlineData(true, true)]   // must not fire: Dataverse says the systemuser holds sprk_event Delete
    [InlineData(false, false)] // must fire: it does not
    public async Task CanDelete_ForADataverseDecidedCaller_AsksTheEventDeletePrivilege(bool holds, bool expected)
    {
        _fixture.Principal = SystemUser(AccessRights.Read);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write);
        // #3433: the GET also asks Dataverse's Delete on the row; it is granted here, so only the privilege decides.
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, Event, AccessRights.Read | AccessRights.Write | AccessRights.Delete);
        if (holds)
            _fixture.Probe.HoldsAppOnly(SystemUserId, EventDeletePrivilege);

        using var client = _fixture.CreateAuthenticatedClient();
        var (list, get) = await CanDeleteAnswersAsync(client);

        list.Should().Be(expected);
        get.Should().Be(expected);
        _fixture.Probe.AppOnlyPrivilegeCalls.Should().Contain((SystemUserId, EventDeletePrivilege));
        _fixture.Probe.Calls.Should().BeEmpty("never OBO on the external plane");
    }

    [Fact]
    public async Task CanDelete_ForADataverseDecidedCaller_WhenThePrivilegeQuestionIsUnanswered_IsFalse_AndStillLists()
    {
        _fixture.Principal = SystemUser(AccessRights.Read);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, Event, AccessRights.Read | AccessRights.Write);
        _fixture.Probe.PrivilegeUnansweredAppOnly(SystemUserId, EventDeletePrivilege);

        using var client = _fixture.CreateAuthenticatedClient();
        var (list, get) = await CanDeleteAnswersAsync(client);

        list.Should().BeFalse("an unanswered question offers no Delete");
        get.Should().BeFalse();
    }

    [Fact]
    public async Task CanDelete_IsAbsentFromEveryOtherList_AndEveryEventRowCarriesItsOwn()
    {
        // Must not fire: the field belongs to the event lists' envelope and rows and GET /events/{id}'s row, nowhere else.
        // D-58 (#3744): every event row carries the route's own row answer; this unstamped event is nobody's to delete.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.Data.Events.Add(Dto(EventTypeRef.Task, EventStatusCode.Open, Matter));

        using var client = _fixture.CreateAuthenticatedClient();
        using var todos = await client.GetAsync($"/api/v1/external/matters/{Matter}/todos");
        using var events = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        (await Json(todos)).TryGetProperty("canDelete", out _).Should().BeFalse();
        var envelope = await Json(events);
        envelope.GetProperty("canDelete").GetBoolean().Should().BeTrue();
        envelope.GetProperty("value")[0].GetProperty("canDelete").GetBoolean().Should().BeFalse("an unstamped event matches nobody");
    }

    // =====================================================================
    // #3433: the sprk_event Delete privilege's depth is judged against each row's owner, so the list-level answer can say yes where
    // the delete route's own row check (Dataverse's Delete on the ROW, delete-own step 2b) says no. For a Dataverse-decided caller
    // each event row the caller created carries that row answer, and GET /events/{id} ANDs it into its canDelete.
    // =====================================================================

    private async Task<(bool? Envelope, Dictionary<Guid, bool?> Rows)> EventListCanDeleteAsync(HttpClient client)
    {
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");
        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        var json = await Json(list);
        static bool? Of(JsonElement e) => e.TryGetProperty("canDelete", out var v) ? v.GetBoolean() : null;
        return (Of(json), json.GetProperty("value").EnumerateArray()
            .ToDictionary(r => Guid.Parse(r.GetProperty("sprk_eventid").GetString()!), Of));
    }

    [Fact]
    public async Task RowCanDelete_ForADataverseDecidedCaller_IsTheDeleteRoutesOwnRowAnswer_OnEachEventItCreated()
    {
        _fixture.Principal = SystemUser(AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write)
            .HoldsAppOnly(SystemUserId, EventDeletePrivilege);
        _fixture.Data.Events.Add(Row(1, SystemUserId));
        _fixture.Data.Events.Add(Row(2, SystemUserId));
        _fixture.Data.Events.Add(Row(3, SystemUserId));
        _fixture.Data.Events.Add(Row(4));
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, RowId(1), AccessRights.Read | AccessRights.Write | AccessRights.Delete)
            .AnswerAppOnly(SystemUserId, EventSet, RowId(2), AccessRights.Read | AccessRights.Write)
            .AnswerAppOnly(SystemUserId, EventSet, RowId(3), null)
            .AnswerAppOnly(SystemUserId, EventSet, RowId(4), AccessRights.Read | AccessRights.Write | AccessRights.Delete);

        using var client = _fixture.CreateAuthenticatedClient();
        var (envelope, rows) = await EventListCanDeleteAsync(client);

        envelope.Should().BeTrue("the privilege is held: the list-level answer is unchanged");
        rows[RowId(1)].Should().BeTrue("Dataverse grants the caller Delete on this row");
        rows[RowId(2)].Should().BeFalse("the privilege's depth does not reach this row: the route would answer 403");
        rows[RowId(3)].Should().BeFalse("an unanswered question offers no Delete (the route would answer 503)");
        rows[RowId(4)].Should().BeFalse("a row the caller did not create is never theirs to delete");
        foreach (var answered in new[] { RowId(1), RowId(2), RowId(4) })
            _fixture.Probe.AppOnlyCalls.Count(c => c.EntitySet == EventSet && c.RecordId == answered).Should().Be(1,
                "the edit and delete affordances share one remembered row question");
        _fixture.Probe.Calls.Should().BeEmpty("never OBO on the external plane");
    }

    [Fact]
    public async Task RowCanDelete_ForADataverseDecidedCaller_WithoutThePrivilege_IsFalseOnEveryRow()
    {
        // The row answer never widens the list-level answer.
        _fixture.Principal = SystemUser(AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write);
        _fixture.Data.Events.Add(Row(1, SystemUserId));
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, RowId(1), AccessRights.Read | AccessRights.Write | AccessRights.Delete);

        using var client = _fixture.CreateAuthenticatedClient();
        var (envelope, rows) = await EventListCanDeleteAsync(client);

        envelope.Should().BeFalse();
        rows[RowId(1)].Should().BeFalse();
    }

    [Fact]
    public async Task RowCanDelete_ForAContact_ItsOwnEventFiledOnlyOnARootItReads_IsTrue_SomeoneElsesIsFalse_AndDataverseIsAskedNothing()
    {
        // Must not fire (D-58, #3744): a contact's own event under only the matter it reads offers Delete; a row it did not create
        // does not. Its rows' parents are roots, decided from its rights: Dataverse is asked nothing.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.Data.Events.Add(Row(1, createdByContact: ContactId));
        _fixture.Data.Events.Add(Row(2, createdByContact: Stranger));

        using var client = _fixture.CreateAuthenticatedClient();
        var (envelope, rows) = await EventListCanDeleteAsync(client);

        envelope.Should().BeTrue();
        rows[RowId(1)].Should().BeTrue("the caller created it and reads every root it is filed under");
        rows[RowId(2)].Should().BeFalse("a row the caller did not create is never theirs to delete");
        _fixture.Probe.AppOnlyCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task RowCanDelete_ForAContact_ItsOwnEventAlsoFiledUnderARecordItCannotRead_IsFalse()
    {
        // Must fire (D-58, #3744): the delete route needs Read on EVERY root the event is filed under; the creator stamp alone
        // never offers Delete. The list still shows the event (the second matter is not secure) and stays 200.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.Data.Events.Add(Row(1, createdByContact: ContactId, alsoUnder: OtherMatter));
        _fixture.Data.Events.Add(Row(2, createdByContact: ContactId));

        using var client = _fixture.CreateAuthenticatedClient();
        var (envelope, rows) = await EventListCanDeleteAsync(client);

        envelope.Should().BeTrue();
        rows[RowId(1)].Should().BeFalse("the caller cannot read the other matter the event is filed under");
        rows[RowId(2)].Should().BeTrue("control: the same caller's event under only the matter it reads");
    }

    [Fact]
    public async Task RowCanDelete_AnEventWhoseRootLinkCouldNotBeRead_IsFalse_AndOnlyThatRow_AndTheListIs200()
    {
        // Must fire (D-58, #3744): an event's parents are roots, decided from the principal's rights, so there is no parent read
        // to fault; the parent fact that can fail is the row's own lookup (a column not returned, or not a GUID). That row is
        // false (the route refuses it), the others keep their answer, and the list is still 200.
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.Data.Events.Add(Row(1, createdByContact: ContactId, unreadableLink: true));
        _fixture.Data.Events.Add(Row(2, createdByContact: ContactId));

        using var client = _fixture.CreateAuthenticatedClient();
        var (envelope, rows) = await EventListCanDeleteAsync(client);

        envelope.Should().BeTrue();
        rows[RowId(1)].Should().BeFalse("a root link that could not be read is never \"not filed there\"");
        rows[RowId(2)].Should().BeTrue();
    }

    [Fact]
    public async Task RowCanDelete_ForADataverseDecidedCaller_ItsOwnEventAlsoFiledUnderARecordItCannotRead_IsFalse_WithoutAskingTheRow()
    {
        // Must fire (D-58, #3744): the parents are decided before the row's own Delete, so Dataverse is not asked about this row.
        _fixture.Principal = SystemUser(AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read)
            .HoldsAppOnly(SystemUserId, EventDeletePrivilege);
        _fixture.Data.Events.Add(Row(1, SystemUserId, alsoUnder: OtherMatter));
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, RowId(1), AccessRights.Read | AccessRights.Write | AccessRights.Delete);

        using var client = _fixture.CreateAuthenticatedClient();
        var (envelope, rows) = await EventListCanDeleteAsync(client);

        envelope.Should().BeTrue();
        rows[RowId(1)].Should().BeFalse("the caller holds nothing on the other matter the event is filed under");
        _fixture.Probe.AppOnlyCalls.Should().NotContain(c => c.EntitySet == EventSet && c.RecordId == RowId(1),
            "a row whose parents already refuse is not asked about (the matter grants Read only, so the edit decision does not ask either)");
    }

    [Fact]
    public async Task RowCanDelete_AboveTheRowLimit_IsFalseOnTheCallersRows_WithoutAskingAnyRow()
    {
        // D-58 (#3744): above the limit the caller's own rows cannot be answered, so they are false (fail closed, accepted by the
        // owner for documents and events alike); the route still decides a delete. A row they did not create stays false.
        var count = Sprk.Bff.Api.Api.ExternalAccess.ExternalProjectDataEndpoints.RowDeleteAffordanceRowLimit + 1;
        _fixture.Principal = SystemUser(AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write)
            .HoldsAppOnly(SystemUserId, EventDeletePrivilege);
        for (var n = 1; n <= count; n++)
        {
            _fixture.Data.Events.Add(Row(n, SystemUserId));
            _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, RowId(n), AccessRights.Read | AccessRights.Write | AccessRights.Delete);
        }
        var notMine = count + 1;
        _fixture.Data.Events.Add(Row(notMine));

        using var client = _fixture.CreateAuthenticatedClient();
        var (envelope, rows) = await EventListCanDeleteAsync(client);

        envelope.Should().BeTrue();
        rows.Should().HaveCount(count + 1);
        rows.Where(r => r.Key != RowId(notMine)).Select(r => r.Value).Should().OnlyContain(v => v == false,
            "above the limit the caller's own rows cannot be answered, so they offer no Delete; the route decides");
        rows[RowId(notMine)].Should().BeFalse("a row the caller did not create is never theirs to delete");
        _fixture.Probe.AppOnlyCalls.Should().NotContain(c => c.EntitySet == EventSet, "no row is asked above the limit");
    }

    // ---------------------------------------------------------------------
    // D-58 review F1 (item 1), events: the delete route's principal can be narrower than the list's (#3154: the Workforce role
    // lacks Delete on sprk_event, so the linked contact's linked-only rights are dropped). The route then decides its live-parent
    // step for that principal, so an event the list shows only through the linked contact is not offered for Delete.
    // ---------------------------------------------------------------------

    private static readonly Guid LinkedOnlyMatter = Guid.Parse("a0140000-0000-4000-8000-00000000e0e1");

    /// <summary>A licensed user on <see cref="Matter"/> by its own grant, reading the secure <see cref="LinkedOnlyMatter"/> only
    /// through its linked contact; the role lacks Delete on sprk_event.</summary>
    private CallerPrincipal UserReachingTheMatterOnlyThroughTheLinkedContact()
    {
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(
            Sprk.Bff.Api.Api.ExternalAccess.WorkforceRoleCeilingGate.EventTable, AccessRights.Delete);
        _fixture.Data.NonSecureRoots = new HashSet<(ExternalGrantRootType, Guid)>(); // every root secure
        var collaborate = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate);
        return new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = ContactId,
            SystemUserId = SystemUserId,
            Email = "caller@outside.test",
            ProjectAccess = Array.Empty<CallerProjectAccess>(),
            MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = collaborate, [LinkedOnlyMatter] = collaborate },
            WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
            LinkedContactOnlyRights = new Dictionary<(ExternalGrantRootType, Guid), AccessRights>
            {
                [(ExternalGrantRootType.Matter, LinkedOnlyMatter)] = collaborate,
            },
            LinkedContactGrantsOpenRecords = true,
        };
    }

    /// <summary>The production multi-root rule input of an event on <see cref="Matter"/>, regarding <paramref name="invoice"/>
    /// (when given) whose live root is <see cref="LinkedOnlyMatter"/>.</summary>
    private static ChildRowRoots EventRuleRoots(Guid? invoice)
    {
        var nil = JsonSerializer.SerializeToElement<string?>(null);
        var row = ExternalMultiRootRule.LiveParentSelect("sprk_event").ToDictionary(c => c, _ => nil);
        var live = new Dictionary<(string, Guid), IReadOnlyList<(ExternalGrantRootType, Guid)>>();
        if (invoice is { } i)
        {
            row["_sprk_regardinginvoice_value"] = JsonSerializer.SerializeToElement(i.ToString("D"));
            live[("sprk_invoice", i)] = new[] { (ExternalGrantRootType.Matter, LinkedOnlyMatter) };
        }

        return ChildRowRoots.Of("sprk_event", row, ExternalMultiRootRule.Stamps(null, Matter.ToString("D"), null),
            new LiveParentRoots(live, isComplete: true, faulted: false));
    }

    [Fact]
    public async Task RowCanDelete_ANarrowerDeletePrincipal_AnEventWhoseLiveRootItReachesOnlyThroughTheLinkedContact_IsFalse()
    {
        // Must fire: the caller's own event on Matter, regarding an invoice whose live root is the secure matter the caller reads
        // only through its linked contact. Must not fire: the caller's own event on Matter alone.
        _fixture.Principal = UserReachingTheMatterOnlyThroughTheLinkedContact();
        _fixture.Data.Events.Add(Row(1, SystemUserId, ruleRoots: EventRuleRoots(Invoice)));
        _fixture.Data.Events.Add(Row(2, SystemUserId, ruleRoots: EventRuleRoots(null)));

        using var client = _fixture.CreateAuthenticatedClient();
        var (envelope, rows) = await EventListCanDeleteAsync(client);

        envelope.Should().BeTrue("the caller's own grant on Matter holds Delete");
        rows[RowId(1)].Should().BeFalse("its live root is readable only through the linked contact the delete route drops");
        rows[RowId(2)].Should().BeTrue("filed only on the matter the caller holds by its own grant");
    }

    [Theory]
    [InlineData(true, false)]  // must fire: the event's live root is the linked-only secure matter
    [InlineData(false, true)]  // must not fire: the event is on Matter alone
    public async Task Get_ANarrowerDeletePrincipal_CanDelete_FollowsTheEventsLiveRoots(bool regardingTheInvoice, bool expected)
    {
        _fixture.Principal = UserReachingTheMatterOnlyThroughTheLinkedContact();
        _fixture.Data.EventTargets[Event] = new ExternalDataService.DeleteTarget(
            SystemUserId, null,
            new[] { new ExternalDataService.DeleteTargetParent(ExternalDataService.DocumentParentKind.Matter, Matter) },
            InvoiceLinks: Array.Empty<Guid>());
        _fixture.Data.EventsById[Event] = new ExternalEventDto
        {
            SprkEventid = Event.ToString(),
            SprkName = "Hearing",
            SprkStatus = EventStatusCode.Open,
            EventTypeId = EventTypeRef.Task.ToString(),
            EventTypeName = "Task",
            Parents = new[] { new ExternalEventParent(ExternalDataService.TodoRootKind.Matter, Matter, "Matter name") },
            InvoiceLinks = Array.Empty<Guid>(),
            DeleteTarget = TargetOf(SystemUserId, null, false, new[] { Matter }),
            RuleRoots = EventRuleRoots(regardingTheInvoice ? Invoice : null),
        };

        using var client = _fixture.CreateAuthenticatedClient();
        using var get = await client.GetAsync($"/api/v1/external/events/{Event}");

        get.StatusCode.Should().Be(HttpStatusCode.OK, await get.Content.ReadAsStringAsync());
        (await Json(get)).GetProperty("canDelete").GetBoolean().Should().Be(expected);
    }

    [Theory]
    [InlineData("granted", true)]
    [InlineData("denied", false)]     // must fire: the privilege is held, but its depth does not reach this row
    [InlineData("unanswered", false)] // must fire: an unanswered question offers no Delete
    public async Task Get_ForADataverseDecidedCaller_CanDelete_AndsTheRowsOwnDelete(string rowAnswer, bool expected)
    {
        _fixture.Principal = SystemUser(AccessRights.Read);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write)
            .HoldsAppOnly(SystemUserId, EventDeletePrivilege)
            .AnswerAppOnly(SystemUserId, EventSet, Event, rowAnswer switch
            {
                "granted" => AccessRights.Read | AccessRights.Write | AccessRights.Delete,
                "denied" => AccessRights.Read | AccessRights.Write,
                _ => null,
            });

        using var client = _fixture.CreateAuthenticatedClient();
        using var get = await client.GetAsync($"/api/v1/external/events/{Event}");

        get.StatusCode.Should().Be(HttpStatusCode.OK, await get.Content.ReadAsStringAsync());
        (await Json(get)).GetProperty("canDelete").GetBoolean().Should().Be(expected);
    }

    [Fact]
    public async Task Get_ForADataverseDecidedCaller_AnEventItDidNotCreate_IsFalse_WithoutAskingTheRow()
    {
        // Must fire: the delete route refuses an event the caller did not create (its step 1), so the GET answers false without
        // asking Dataverse about the row, as the lists do. Everything else would say yes: the privilege is held and Dataverse
        // would grant Delete on the row. The matter grants Read only, so the edit decision does not ask the row either.
        _fixture.Principal = SystemUser(AccessRights.Read);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.Data.EventTargets[Event] = new ExternalDataService.DeleteTarget(
            null, Stranger,
            new[] { new ExternalDataService.DeleteTargetParent(ExternalDataService.DocumentParentKind.Matter, Matter) },
            InvoiceLinks: Array.Empty<Guid>());
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read)
            .HoldsAppOnly(SystemUserId, EventDeletePrivilege)
            .AnswerAppOnly(SystemUserId, EventSet, Event, AccessRights.Read | AccessRights.Write | AccessRights.Delete);

        using var client = _fixture.CreateAuthenticatedClient();
        using var get = await client.GetAsync($"/api/v1/external/events/{Event}");

        get.StatusCode.Should().Be(HttpStatusCode.OK, await get.Content.ReadAsStringAsync());
        (await Json(get)).GetProperty("canDelete").GetBoolean().Should().BeFalse("the caller did not create this event");
        _fixture.Probe.AppOnlyCalls.Should().NotContain(c => c.EntitySet == EventSet && c.RecordId == Event,
            "no row-rights question is asked about an event the caller did not create");
    }

    [Fact]
    public async Task Get_ForADataverseDecidedCaller_AnEventItCreated_AsksTheRow()
    {
        // Must not fire (control for the test above): the same set-up, stamped by the caller's linked contact, asks the row once
        // and answers true.
        _fixture.Principal = SystemUser(AccessRights.Read);
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read)
            .HoldsAppOnly(SystemUserId, EventDeletePrivilege)
            .AnswerAppOnly(SystemUserId, EventSet, Event, AccessRights.Read | AccessRights.Write | AccessRights.Delete);

        using var client = _fixture.CreateAuthenticatedClient();
        using var get = await client.GetAsync($"/api/v1/external/events/{Event}");

        get.StatusCode.Should().Be(HttpStatusCode.OK, await get.Content.ReadAsStringAsync());
        (await Json(get)).GetProperty("canDelete").GetBoolean().Should().BeTrue();
        _fixture.Probe.AppOnlyCalls.Count(c => c.EntitySet == EventSet && c.RecordId == Event).Should().Be(1);
    }

    // =====================================================================
    // FR-36: the list's per-row affordances agree with the PATCH
    // =====================================================================

    [Theory]
    [InlineData(ExternalAccessLevel.ViewOnly, false)]
    [InlineData(ExternalAccessLevel.Collaborate, true)]
    public async Task List_CanEditPerRow_AgreesWithThePatch(ExternalAccessLevel level, bool canEdit)
    {
        _fixture.Principal = Contact((Matter, level));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);
        _fixture.Data.Events.Add(Dto(EventTypeRef.Task, EventStatusCode.Open, Matter));

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");
        var row = (await Json(list)).GetProperty("value")[0];
        row.GetProperty("canEdit").GetBoolean().Should().Be(canEdit);
        row.GetProperty("canChangeStatus").GetBoolean().Should().Be(canEdit);
        row.GetProperty("allowedStatuses").GetArrayLength().Should().Be(canEdit ? EventStatusCode.All.Count - 1 : 0);

        using var patch = await Patch(client, Event, new { sprk_status = EventStatusCode.Completed });
        patch.StatusCode.Should().Be(canEdit ? HttpStatusCode.NoContent : HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task List_CanEdit_ForARowAlsoFiledUnderARecordTheCallerOnlyReads_IsFalse()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.FullAccess), (OtherMatter, ExternalAccessLevel.ViewOnly));
        _fixture.Data.Events.Add(Dto(EventTypeRef.Task, EventStatusCode.Open, Matter, OtherMatter));

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        (await Json(list)).GetProperty("value")[0].GetProperty("canEdit").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task List_CanEdit_ForASystemUserRowDataverseGivesNoRead_IsFalse_AndAnEditableRowIsTrue()
    {
        // Review pass 2 (F4): the list agrees with the PATCH's 404 for a row Dataverse says the systemuser cannot read.
        _fixture.Principal = SystemUser(AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, RowId(1), AccessRights.None);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, RowId(2), AccessRights.Read | AccessRights.Write);
        _fixture.Data.Events.Add(Row(1));
        _fixture.Data.Events.Add(Row(2));

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        var rows = (await Json(list)).GetProperty("value");
        CanEditOf(rows, RowId(1)).Should().BeFalse();
        CanEditOf(rows, RowId(2)).Should().BeTrue();
    }

    // R4 task 014c review: canReassign = canEdit && the row's CURRENT status is open work && the Contact Read ceiling — the
    // PATCH's own predicates, so the SPA (task 015) hides Reassign rather than re-deriving IsOpenWork on the client.

    [Theory]
    [InlineData("open-collaborate", true)]   // must fire
    [InlineData("completed", false)]         // must not: not open work
    [InlineData("ceiling-refused", false)]   // must not: the role cannot read contacts
    [InlineData("view-only", false)]         // must not: no edit right
    public async Task CanReassign_OnTheListAndGet_AgreesWithThePatchReassign(string fixture, bool expected)
    {
        var status = fixture == "completed" ? EventStatusCode.Completed : EventStatusCode.Open;
        _fixture.Principal = fixture switch
        {
            "view-only" => Contact((Matter, ExternalAccessLevel.ViewOnly)),
            "ceiling-refused" => WorkforceContact(ExternalAccessLevel.Collaborate),
            _ => Contact((Matter, ExternalAccessLevel.Collaborate)),
        };
        if (fixture == "ceiling-refused")
            _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.ContactTable, AccessRights.Read);
        _fixture.ContactAccess.Answer = Knows(Colleague);
        EventFiledUnder(EventTypeRef.Task, status, Matter);
        _fixture.Data.Events.Add(Dto(EventTypeRef.Task, status, Matter));

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");
        using var get = await client.GetAsync($"/api/v1/external/events/{Event}");

        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        get.StatusCode.Should().Be(HttpStatusCode.OK, await get.Content.ReadAsStringAsync());
        (await Json(list)).GetProperty("value")[0].GetProperty("canReassign").GetBoolean().Should().Be(expected);
        (await Json(get)).GetProperty("canReassign").GetBoolean().Should().Be(expected);

        // The same fixture through the PATCH: canReassign true ⇔ the right, ceiling and open-work checks pass.
        using var patch = await Patch(client, Event, new { assignedToContactId = Colleague });
        if (expected)
        {
            patch.StatusCode.Should().Be(HttpStatusCode.NoContent, await patch.Content.ReadAsStringAsync());
        }
        else
        {
            var (code, name) = fixture switch
            {
                "completed" => ("sdap.event.reassign_not_open", "errorCode"),
                "ceiling-refused" => (ExternalProjectDataEndpoints.EventAssignDeniedReasonCode, "reasonCode"),
                _ => ("sdap.access.deny.event_update", "reasonCode"),
            };
            (await Code(patch, name)).Should().Be(code);
            _fixture.Data.EventUpdates.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task CanReassign_ForASystemUser_FollowsTheRowsEditAnswer_AndEachRowsStatus()
    {
        // Per row: an editable open row true, an editable closed row false, a row without Dataverse Write false.
        _fixture.Principal = SystemUser(AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, RowId(1), AccessRights.Read | AccessRights.Write);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, RowId(2), AccessRights.Read | AccessRights.Write);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, RowId(3), AccessRights.Read);
        _fixture.Data.Events.Add(Row(1));
        _fixture.Data.Events.Add(new ExternalEventDto
        {
            SprkEventid = RowId(2).ToString(),
            SprkName = "Done",
            SprkStatus = EventStatusCode.Closed,
            EventTypeId = EventTypeRef.Task.ToString(),
            EventTypeName = "Task",
            Parents = new[] { new ExternalEventParent(ExternalDataService.TodoRootKind.Matter, Matter, "Matter name") },
            InvoiceLinks = Array.Empty<Guid>(),
        });
        _fixture.Data.Events.Add(Row(3));

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        var rows = (await Json(list)).GetProperty("value");
        bool CanReassignOf(Guid id) => rows.EnumerateArray()
            .Single(r => r.GetProperty("sprk_eventid").GetString() == id.ToString()).GetProperty("canReassign").GetBoolean();
        CanReassignOf(RowId(1)).Should().BeTrue();
        CanReassignOf(RowId(2)).Should().BeFalse();
        CanReassignOf(RowId(3)).Should().BeFalse();
    }

    private static bool CanEditOf(JsonElement rows, Guid id) =>
        rows.EnumerateArray().Single(r => r.GetProperty("sprk_eventid").GetString() == id.ToString()).GetProperty("canEdit").GetBoolean();

    // Review pass 2 (F3): the list's per-row question for a systemuser is bounded — fanned out, remembered, capped.

    [Fact]
    public async Task List_ForASystemUser_AsksEachRowOnce_AtMostTheConcurrencyLimitAtATime_AndEachRootOnce()
    {
        const int rows = 12;
        _fixture.Principal = SystemUser(AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write);
        for (var n = 1; n <= rows; n++)
        {
            _fixture.Data.Events.Add(Row(n));
            _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, RowId(n), AccessRights.Read | AccessRights.Write);
        }

        _fixture.Probe.AppOnlyAnswerDelay = TimeSpan.FromMilliseconds(25);

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        var rowCalls = _fixture.Probe.AppOnlyCalls.Where(c => c.EntitySet == EventSet).Select(c => c.RecordId).ToList();
        rowCalls.Should().HaveCount(rows).And.OnlyHaveUniqueItems("each row asked once");
        _fixture.Probe.MaxAppOnlyInFlight.Should().BeInRange(2, 4, "the row questions fan out, bounded by the limit");
        _fixture.Probe.AppOnlyCalls.Count(c => c.EntitySet == "sprk_matters").Should().BeLessThanOrEqualTo(2,
            "the root is decided once for the edit affordances (and at most once more by the list's create gate)");
        (await Json(list)).GetProperty("value").EnumerateArray().Should().OnlyContain(r => r.GetProperty("canEdit").GetBoolean());
    }

    [Fact]
    public async Task List_AboveTheRowLimit_ASystemUserIsNotAskedAboutAnyRow_AndEveryCanEditIsFalse_WhileThePatchStillDecides()
    {
        var rows = Sprk.Bff.Api.Api.ExternalAccess.ExternalProjectDataEndpoints.EventEditAffordanceRowLimit + 1;
        _fixture.Principal = SystemUser(AccessRights.Read);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.Write);
        for (var n = 1; n <= rows; n++)
        {
            _fixture.Data.Events.Add(Row(n));
            _fixture.Probe.AnswerAppOnly(SystemUserId, EventSet, RowId(n), AccessRights.Read | AccessRights.Write);
        }

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        var value = (await Json(list)).GetProperty("value");
        value.GetArrayLength().Should().Be(rows);
        value.EnumerateArray().Should().OnlyContain(r => !r.GetProperty("canEdit").GetBoolean() && !r.GetProperty("canChangeStatus").GetBoolean());
        _fixture.Probe.AppOnlyCalls.Should().NotContain(c => c.EntitySet == EventSet, "no row is asked above the limit");
    }

    [Fact]
    public async Task List_AboveTheRowLimit_AContactIsUnaffected()
    {
        // Must-not-fire: a contact asks Dataverse nothing for canEdit, so the limit does not apply to it.
        var rows = Sprk.Bff.Api.Api.ExternalAccess.ExternalProjectDataEndpoints.EventEditAffordanceRowLimit + 1;
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        for (var n = 1; n <= rows; n++)
            _fixture.Data.Events.Add(Row(n));

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        (await Json(list)).GetProperty("value").EnumerateArray().Should().OnlyContain(r => r.GetProperty("canEdit").GetBoolean());
        _fixture.Probe.AppOnlyCalls.Should().BeEmpty();
    }

    // Review pass 2 (K2): sprk_name longer than sprk_eventname (850) is a stable 400, on create and on PATCH.

    [Theory]
    [InlineData(850, HttpStatusCode.Created)]
    [InlineData(851, HttpStatusCode.BadRequest)]
    public async Task Create_ANameLongerThanTheColumn_Is400NameTooLong(int length, HttpStatusCode expected)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));

        using var client = _fixture.CreateAuthenticatedClient();
        using var typed = await Create(client, new { sprk_name = new string('n', length), eventType = "task" });
        using var legacy = await Create(client, new { sprk_name = new string('n', length) });

        typed.StatusCode.Should().Be(expected, await typed.Content.ReadAsStringAsync());
        legacy.StatusCode.Should().Be(expected, await legacy.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.BadRequest)
        {
            (await Code(typed)).Should().Be("sdap.event.name_too_long");
            (await Code(legacy)).Should().Be("sdap.event.name_too_long");
        }

        _fixture.Data.CreateEventCallCount.Should().Be(expected == HttpStatusCode.Created ? 2 : 0);
    }

    [Theory]
    [InlineData(850, HttpStatusCode.NoContent)]
    [InlineData(851, HttpStatusCode.BadRequest)]
    public async Task Patch_ANameLongerThanTheColumn_Is400NameTooLong_AndReadsNothing(int length, HttpStatusCode expected)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        EventFiledUnder(EventTypeRef.Task, EventStatusCode.Open, Matter);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await Patch(client, Event, new { sprk_name = new string('n', length) });

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.BadRequest)
        {
            (await Code(response)).Should().Be("sdap.event.name_too_long");
            _fixture.Data.EventTargetReads.Should().BeEmpty();
        }

        _fixture.Data.EventUpdates.Should().HaveCount(expected == HttpStatusCode.NoContent ? 1 : 0);
    }

    // =====================================================================
    // FR-37 / owner Q-5: GET /{root}/{id}/assignable-people
    // =====================================================================

    [Fact]
    public async Task AssignablePeople_Known_Is200_NamesOnly_WithIsMe()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.Answer = new RecordContactAccess.Known(new[]
        {
            new RecordAccessContact(ContactId, "Me Myself"),
            new RecordAccessContact(Colleague, "Col League"),
        });

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{Matter}/assignable-people");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var people = (await Json(response)).GetProperty("value").EnumerateArray().ToList();
        people.Select(p => (p.GetProperty("contactId").GetString(), p.GetProperty("name").GetString(), p.GetProperty("isMe").GetBoolean()))
            .Should().Equal((ContactId.ToString(), "Me Myself", true), (Colleague.ToString(), "Col League", false));
        people.Should().OnlyContain(p => p.EnumerateObject().Select(x => x.Name).SequenceEqual(new[] { "contactId", "name", "isMe" }),
            "names only — never an email");
        _fixture.ContactAccess.Calls.Should().Equal(new[] { (ExternalGrantRootType.Matter, Matter) });
    }

    [Fact]
    public async Task AssignablePeople_KnownEmpty_Is200Empty()
    {
        // A Restricted record (RecordContactAccessServiceTests pins that it is Known with nobody).
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{Matter}/assignable-people");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(response)).GetProperty("value").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task AssignablePeople_Unknown_Is503_NeverAnEmptyList()
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.Collaborate));
        _fixture.ContactAccess.Answer = new RecordContactAccess.Unknown(RecordContactAccessUnknownReason.GrantsUnreadable);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{Matter}/assignable-people");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await Code(response, "reasonCode")).Should().Be("sdap.event.assignees_unavailable");
    }

    [Theory]
    [InlineData("view-only")]
    [InlineData("outside")]
    public async Task AssignablePeople_WithoutTheCreateOrEditRight_Is403_AndAsksNothing(string who)
    {
        _fixture.Principal = Contact((Matter, ExternalAccessLevel.ViewOnly));
        var record = who == "outside" ? OtherMatter : Matter;

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{record}/assignable-people");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        if (who == "view-only")
            (await Code(response, "reasonCode")).Should().Be("sdap.access.deny.event_assign");
        _fixture.ContactAccess.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AssignablePeople_OnAProject_AsksForTheProjectsSet()
    {
        _fixture.Principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.CiamContact,
            ContactId = ContactId,
            Email = "caller@outside.test",
            ProjectAccess = new[]
            {
                new CallerProjectAccess
                {
                    ProjectId = Project, Rights = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate),
                },
            },
            MatterAccess = new Dictionary<Guid, AccessRights>(),
            WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
        };

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/projects/{Project}/assignable-people");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _fixture.ContactAccess.Calls.Should().Equal(new[] { (ExternalGrantRootType.Project, Project) });
    }

    // =====================================================================
    // Pure: the payload builders, the read columns and the type set
    // =====================================================================

    [Fact]
    public void BuildEventUpdatePayload_EmitsOnlyTheSentAllowListedColumns()
    {
        var request = JsonSerializer.Deserialize<UpdateExternalEventRequest>(
            "{\"sprk_name\":\"x\",\"sprk_description\":\"\",\"sprk_status\":659490002,\"sprk_duedate\":\"2026-12-01\","
            + "\"ownerid\":\"o\",\"sprk_issecure\":true}")!;

        var now = new DateTimeOffset(2026, 11, 16, 9, 30, 15, TimeSpan.Zero);
        var payload = ExternalDataService.BuildEventUpdatePayload(request, now, ContactId);

        payload.Keys.Should().BeSubsetOf(ExternalDataService.EventUpdateColumns);
        payload.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["sprk_eventname"] = "x",
            ["sprk_description"] = null,
            ["statuscode"] = EventStatusCode.Completed,
            ["statecode"] = EventStatusCode.GetStateCode(EventStatusCode.Completed),
            // #3933: the owner's reschedule stamps of a due date. A move to Completed carries no completion date from the builder:
            // the route adds it on the transition only (Issue3933_EventStateOneOwnerTests).
            ["sprk_duedate"] = "2026-12-01",
            ["sprk_rescheduleddate"] = "2026-11-16T09:30:15Z",
            ["sprk_RescheduledBy@odata.bind"] = $"/contacts({ContactId:D})",
        });
        // R4 task 014c: + the three reassign columns, named exactly as EventDueAssigneeWrite.BuildPatchJson emits them (uac-r2
        // condition: ONLY these; never ownership, the core-ancestor stamp, sprk_accesspermission or sprk_issecure). #3933: + the
        // owner's completion date and reschedule stamps (date and audit columns only).
        ExternalDataService.EventUpdateColumns.Should().BeEquivalentTo(
            "sprk_eventname", "sprk_duedate", "sprk_priority", "sprk_description", "statuscode", "statecode",
            "sprk_AssignedTo@odata.bind", "sprk_reassigneddate", "sprk_ReassignedBy@odata.bind",
            "sprk_completeddate", "sprk_rescheduleddate", "sprk_RescheduledBy@odata.bind");
        ExternalDataService.EventUpdateColumns.Should().NotContain(c =>
            c.Contains("owner", StringComparison.OrdinalIgnoreCase) || c.Contains("ancestor", StringComparison.OrdinalIgnoreCase)
            || c.Contains("accesspermission", StringComparison.OrdinalIgnoreCase) || c.Contains("issecure", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildEventUpdatePayload_NeverEmitsTheAssignee_TheRouteAddsTheReassignColumns()
    {
        // The 014b builder stays the non-assignee fields only; the reassign columns come from EventDueAssigneeWrite (task 014c).
        var request = JsonSerializer.Deserialize<UpdateExternalEventRequest>(
            "{\"sprk_name\":\"x\",\"assignedToContactId\":\"a0140000-0000-4000-8000-00000000e0c2\"}")!;

        ExternalDataService.BuildEventUpdatePayload(request, DateTimeOffset.UnixEpoch).Keys.Should().Equal("sprk_eventname");
    }

    [Theory]
    [InlineData("{\"eventTypeId\":\"a0140000-0000-4000-8000-0000000071e1\"}")]
    [InlineData("{\"sprk_name\":\" \"}")]
    [InlineData("{\"sprk_priority\":7}")]
    [InlineData("{\"sprk_status\":42}")]
    public void BuildEventUpdatePayload_RefusesWhatTheRouteRefuses(string body)
    {
        var request = JsonSerializer.Deserialize<UpdateExternalEventRequest>(body)!;

        var act = () => ExternalDataService.BuildEventUpdatePayload(request, DateTimeOffset.UnixEpoch);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void EventReadColumns_AddTheFormFields_AndNoSecurityOrPersonColumn()
    {
        // The read allow-list (sprk_event has no external module, so its columns are pinned here — uac-r2 review C, Q5).
        var select = ExternalDataService.EventSelect().Split(',');

        select.Should().Contain(new[] { "sprk_description", "sprk_priority", "_sprk_assignedto_value", "_sprk_eventtype_ref_value" });
        select.Where(c => c.Contains("email", StringComparison.OrdinalIgnoreCase)).Should().BeEmpty();
        select.Should().NotContain(new[] { "sprk_issecure", "sprk_accesspermission", "_ownerid_value" });
        ExternalDataService.BuildEventByIdQuery(Event).Should().Contain(Uri.EscapeDataString($"sprk_eventid eq {Event} and (sprk_eventtypecode eq null or sprk_eventtypecode ne 'SYS.DOCKET_CANDIDATE')"));
    }

    [Fact]
    public void CreatableEventTypes_IsActiveOnly_NarrowedByConfiguration_AndByAppendTo()
    {
        var types = new[]
        {
            new ExternalDataService.EventTypeOption(EventTypeRef.Task, "Task", false, true),
            new ExternalDataService.EventTypeOption(Reminder, "Reminder", true, true),
            new ExternalDataService.EventTypeOption(Retired, "Retired", false, false),
        };

        ExternalDataService.CreatableEventTypes(types, null, null).Select(t => t.Id)
            .Should().Equal(EventTypeRef.Task, Reminder);
        ExternalDataService.CreatableEventTypes(types, new HashSet<Guid> { Reminder, Retired }, null).Select(t => t.Id)
            .Should().Equal(Reminder);
        ExternalDataService.CreatableEventTypes(types, null, new Dictionary<Guid, bool?> { [EventTypeRef.Task] = null, [Reminder] = true })
            .Select(t => t.Id).Should().Equal(new[] { Reminder }, "an unanswered row is left out");
    }

    [Fact]
    public void AllowedEventTypeIds_IsNullWhenUnset_AndFailsClosedOnBadEntries()
    {
        static IConfiguration Config(params string[] values) => new ConfigurationBuilder().AddInMemoryCollection(
            values.Select((v, i) => new KeyValuePair<string, string?>($"ExternalAccess:EventTypes:Allowed:{i}", v))).Build();

        ExternalDataService.AllowedEventTypeIds(Config()).Should().BeNull();
        ExternalDataService.AllowedEventTypeIds(Config(Reminder.ToString(), "not-a-guid")).Should().BeEquivalentTo(new[] { Reminder });
        ExternalDataService.AllowedEventTypeIds(Config("not-a-guid")).Should().BeEmpty("a list of only bad entries allows nothing");
    }
}
