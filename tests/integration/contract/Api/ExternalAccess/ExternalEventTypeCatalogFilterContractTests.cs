using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// spaarke-rules-engine-r1 Q-301-1 (owner, 2026-12-09): a <c>sprk_eventtype_ref</c> row the rules catalog manages
/// (<c>sprk_catalogkind</c> set, task 301) is never offered to a person. On the external site that is the events lists'
/// <c>creatableEventTypes</c> and the event create's type check; a hand-maintained row (no catalog kind) is offered exactly as
/// before, the AppendTo question still decides a Dataverse-decided caller, and the PATCH's due-date rule still reads the event's
/// own type, catalog or not.
/// </summary>
/// <remarks>
/// Driven through the REAL routes, filters and handlers on <see cref="ExternalTodoScopeTestFixture"/>, as
/// <see cref="ExternalEventFormsContractTests"/> is; the type rows come from the data service's virtual read. The real read's
/// query and its mapping of <c>sprk_catalogkind</c> are pinned by <c>ExternalDataServiceEventTypeReadTests</c>. Placement:
/// <c>tests/integration/contract/**</c> (ADR-038, endpoint contract).
/// </remarks>
[Trait("category", "external-access")]
public sealed class ExternalEventTypeCatalogFilterContractTests : IClassFixture<ExternalTodoScopeTestFixture>
{
    private static readonly Guid Matter = Guid.Parse("a3010000-0000-4000-8000-00000000e002");
    private static readonly Guid Event = Guid.Parse("a3010000-0000-4000-8000-0000000e0001");
    private static readonly Guid SystemUserId = Guid.Parse("a3010000-0000-4000-8000-00000000e051");
    private static readonly Guid ContactId = Guid.Parse("a3010000-0000-4000-8000-00000000e0c1");

    /// <summary>A hand-maintained type (no catalog kind), active.</summary>
    private static readonly Guid Hearing = Guid.Parse("a3010000-0000-4000-8000-0000000071e1");

    /// <summary>A rules catalog Task type (catalog kind set), active.</summary>
    private static readonly Guid CatalogTask = Guid.Parse("a3010000-0000-4000-8000-0000000071c1");

    /// <summary>A rules catalog Action type that requires a due date, active.</summary>
    private static readonly Guid CatalogDueAction = Guid.Parse("a3010000-0000-4000-8000-0000000071c2");

    private const string EventCreatePrivilege = "prvCreatesprk_Event";

    private readonly ExternalTodoScopeTestFixture _fixture;

    public ExternalEventTypeCatalogFilterContractTests(ExternalTodoScopeTestFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.WorkforceCeiling.Reset();
        _fixture.Data.EventTypes.Add(new ExternalDataService.EventTypeOption(Hearing, "Hearing", RequiresDueDate: false, IsActive: true));
        _fixture.Data.EventTypes.Add(new ExternalDataService.EventTypeOption(
            CatalogTask, "Docket response", RequiresDueDate: false, IsActive: true, IsCatalog: true));
        _fixture.Data.EventTypes.Add(new ExternalDataService.EventTypeOption(
            CatalogDueAction, "Office action mailed", RequiresDueDate: true, IsActive: true, IsCatalog: true));
    }

    private static CallerPrincipal Contact(ExternalAccessLevel level) => new()
    {
        Plane = CallerPrincipalPlane.CiamContact,
        ContactId = ContactId,
        Email = "caller@outside.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = ExternalAccessLevels.ToAccessRights(level) },
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
    };

    private static CallerPrincipal SystemUser() => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = ContactId,
        SystemUserId = SystemUserId,
        Email = "caller@outside.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = AccessRights.Read },
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
        DataverseConfirmsWrites = true,
    };

    private int TypeRowProbes(Guid typeId) =>
        _fixture.Probe.AppOnlyCalls.Count(c => c.EntitySet == EventTypeRef.EntitySet && c.RecordId == typeId);

    private static async Task<List<Guid>> Offered(HttpResponseMessage list)
    {
        var body = await list.Content.ReadAsStringAsync();
        list.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("creatableEventTypes").EnumerateArray()
            .Select(t => Guid.Parse(t.GetProperty("id").GetString()!)).ToList();
    }

    private static async Task<string?> ErrorCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("errorCode", out var v) ? v.GetString() : null;
    }

    [Fact]
    public async Task List_ForACollaboratorContact_OffersTheHandMaintainedTypes_AndNoCatalogType()
    {
        _fixture.Principal = Contact(ExternalAccessLevel.Collaborate);

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        (await Offered(list)).Should().BeEquivalentTo(new[] { EventTypeRef.Task, Hearing },
            "a hand-maintained row is offered as before; a rules catalog row never is");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task List_ForASystemUser_AsksAppendToOnlyOnHandMaintainedTypes_AndOffersOnlyThoseItHoldsAppendToOn(bool onHearing)
    {
        _fixture.Principal = SystemUser();
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.AppendTo)
            .HoldsAppOnly(SystemUserId, EventCreatePrivilege);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventTypeRef.EntitySet, EventTypeRef.Task, AccessRights.Read | AccessRights.AppendTo);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventTypeRef.EntitySet, Hearing,
            onHearing ? AccessRights.Read | AccessRights.AppendTo : AccessRights.Read);
        // Even a catalog row the caller could append to is not offered (and so is not asked).
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventTypeRef.EntitySet, CatalogTask, AccessRights.Read | AccessRights.AppendTo);

        using var client = _fixture.CreateAuthenticatedClient();
        using var list = await client.GetAsync($"/api/v1/external/matters/{Matter}/events");

        var expected = new List<Guid> { EventTypeRef.Task };
        if (onHearing) expected.Add(Hearing);
        (await Offered(list)).Should().BeEquivalentTo(expected, "authorization still fails closed: no AppendTo, no offer");
        TypeRowProbes(Hearing).Should().Be(1);
        TypeRowProbes(CatalogTask).Should().Be(0, "a catalog row is never a candidate, so its AppendTo is never asked");
        TypeRowProbes(CatalogDueAction).Should().Be(0);
    }

    [Fact]
    public async Task Create_WithACatalogTypeId_Is400TypeNotAllowed_AndCreatesNothing()
    {
        _fixture.Principal = Contact(ExternalAccessLevel.Collaborate);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.PostAsJsonAsync($"/api/v1/external/matters/{Matter}/events",
            new { sprk_name = "x", eventTypeId = CatalogTask, sprk_duedate = "2026-12-01" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await ErrorCode(response)).Should().Be(ExternalDataService.EventTypeNotAllowedErrorCode);
        _fixture.Data.CreateEventCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Create_WithAHandMaintainedTypeId_Is201()
    {
        _fixture.Principal = Contact(ExternalAccessLevel.Collaborate);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.PostAsJsonAsync($"/api/v1/external/matters/{Matter}/events",
            new { sprk_name = "x", eventTypeId = Hearing });

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        _fixture.Data.CreateEventCallCount.Should().Be(1);
    }

    [Fact]
    public async Task Create_ByASystemUserWithoutAppendToOnAHandMaintainedType_Is403_AndCreatesNothing()
    {
        _fixture.Principal = SystemUser();
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.AppendTo)
            .HoldsAppOnly(SystemUserId, EventCreatePrivilege);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventTypeRef.EntitySet, Hearing, AccessRights.Read);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.PostAsJsonAsync($"/api/v1/external/matters/{Matter}/events",
            new { sprk_name = "x", eventTypeId = Hearing });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        _fixture.Data.CreateEventCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Patch_ClearingTheDueDate_OfAnEventWithACatalogTypeThatRequiresOne_IsStillRefused()
    {
        // Reads by id keep working: the event's own type decides the due-date rule, catalog row or not (uac-r2 Q3).
        _fixture.Principal = Contact(ExternalAccessLevel.Collaborate);
        _fixture.Data.EventTargets[Event] = new ExternalDataService.DeleteTarget(
            null, ContactId,
            new[] { new ExternalDataService.DeleteTargetParent(ExternalDataService.DocumentParentKind.Matter, Matter) },
            InvoiceLinks: Array.Empty<Guid>());
        _fixture.Data.EventsById[Event] = new ExternalEventDto
        {
            SprkEventid = Event.ToString(),
            SprkName = "Respond to office action",
            SprkStatus = EventStatusCode.Open,
            EventTypeId = CatalogDueAction.ToString(),
            EventTypeName = "Office action mailed",
            Parents = new[] { new ExternalEventParent(ExternalDataService.TodoRootKind.Matter, Matter, "Matter name") },
            InvoiceLinks = Array.Empty<Guid>(),
        };

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.PatchAsync($"/api/v1/external/events/{Event}",
            new StringContent("{\"sprk_duedate\":null}", Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await ErrorCode(response)).Should().Be(ExternalDataService.EventDueDateRequiredErrorCode);
        _fixture.Data.EventUpdates.Should().BeEmpty();
    }

    [Fact]
    public void CreatableEventTypes_LeavesOutCatalogRows_EvenWhenConfigurationAllowsThem_AndAppendToHolds()
    {
        var types = new[]
        {
            new ExternalDataService.EventTypeOption(EventTypeRef.Task, "Task", false, true),
            new ExternalDataService.EventTypeOption(CatalogTask, "Docket response", false, true, IsCatalog: true),
        };

        ExternalDataService.CreatableEventTypes(types, null, null).Select(t => t.Id).Should().Equal(EventTypeRef.Task);
        ExternalDataService.CreatableEventTypes(types, new HashSet<Guid> { CatalogTask }, null).Should().BeEmpty();
        ExternalDataService.CreatableEventTypes(types, null,
                new Dictionary<Guid, bool?> { [EventTypeRef.Task] = true, [CatalogTask] = true })
            .Select(t => t.Id).Should().Equal(EventTypeRef.Task);
    }
}
