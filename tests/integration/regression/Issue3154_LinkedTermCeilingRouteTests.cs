using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #3154 review round 1 (F1): the rights a licensed user holds ONLY through its linked WorkforceHome contact's grants are
/// bound by the workforce role ceiling, as if that contact had signed in itself; the user's own Dataverse answer is not.
/// Driven through the REAL <c>POST /api/v1/external/matters/{id}/events</c> route, its group filters (the shared
/// <see cref="WorkforceCeilingEndpointFilter"/>) and handler on <see cref="ExternalTodoScopeTestFixture"/>; the load-bearing
/// count is <c>CreateEventCallCount</c> (a 403 alone would pass even had the write been issued).
/// </summary>
[Trait("category", "external-access")]
public sealed class Issue3154_LinkedTermCeilingRouteTests : IClassFixture<ExternalTodoScopeTestFixture>
{
    private static readonly Guid Matter = Guid.Parse("a3154100-0000-4000-8000-00000000000a");
    private static readonly Guid SystemUserId = Guid.Parse("a3154100-0000-4000-8000-000000000051");
    private static readonly Guid DerivedContact = Guid.Parse("a3154100-0000-4000-8000-0000000000c1");

    private const string EventCreatePrivilege = "prvCreatesprk_Event";
    private const string InsufficientRights = "sdap.access.deny.insufficient_rights";

    private static readonly AccessRights Collaborate = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate);

    private readonly ExternalTodoScopeTestFixture _fixture;

    public Issue3154_LinkedTermCeilingRouteTests(ExternalTodoScopeTestFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.WorkforceCeiling.Reset();
    }

    private static object ValidEvent() => new { sprk_name = "Hearing", sprk_duedate = "2026-12-01", eventType = "task" };

    /// <summary>A home-linked licensed user holding Collaborate on the matter; <paramref name="linkedOnly"/>: the rights only
    /// the linked contact's grant gives (all of them, or none; for a caller Dataverse decides, all but the Read its own
    /// Dataverse answer gives).</summary>
    private static CallerPrincipal LinkedUser(bool linkedOnly, bool dataverseDecides = false) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = DerivedContact,
        SystemUserId = SystemUserId,
        Email = "pat.lawyer@customer.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = Collaborate },
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
        DataverseConfirmsWrites = dataverseDecides,
        LinkedContactOnlyRights = linkedOnly
            ? new Dictionary<(ExternalGrantRootType, Guid), AccessRights> { [(ExternalGrantRootType.Matter, Matter)] = dataverseDecides ? Collaborate & ~AccessRights.Read : Collaborate }
            : new Dictionary<(ExternalGrantRootType, Guid), AccessRights>(),
    };

    private static async Task<string?> ReasonCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var json = JsonDocument.Parse(body);
        return json.RootElement.TryGetProperty("reasonCode", out var code) ? code.GetString() : null;
    }

    private async Task<HttpResponseMessage> CreateEventAsync()
    {
        using var client = _fixture.CreateAuthenticatedClient();
        return await client.PostAsJsonAsync($"/api/v1/external/matters/{Matter}/events", ValidEvent());
    }

    // (i) must fire: the role lacks Create on sprk_event; Create comes only from the linked contact's Collaborate grant.
    [Fact]
    public async Task CreateEvent_RightsOnlyTheLinkedContactGives_RoleLacksEventCreate_Is403_AndWritesNothing()
    {
        _fixture.Principal = LinkedUser(linkedOnly: true);
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.EventTable, AccessRights.Create);

        using var response = await CreateEventAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        (await ReasonCode(response)).Should().Be(InsufficientRights,
            "the handler decides on the principal without the linked-only Create; the ceiling itself never refuses a systemuser");
        _fixture.Data.CreateEventCallCount.Should().Be(0, "nothing is POSTed");
    }

    // Control for (i): the same rights held by the user itself (not linked-only) are not ceiling-bound.
    [Fact]
    public async Task CreateEvent_TheSameRightsHeldByTheUserItself_RoleLacksEventCreate_Is201()
    {
        _fixture.Principal = LinkedUser(linkedOnly: false);
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.EventTable, AccessRights.Create);

        using var response = await CreateEventAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        _fixture.Data.CreateEventCallCount.Should().Be(1);
    }

    // (ii) must not fire: the role holds the route's pair, so the linked contact's grant creates as its own sign-in would.
    [Fact]
    public async Task CreateEvent_RightsOnlyTheLinkedContactGives_RoleHoldsThePair_Is201()
    {
        _fixture.Principal = LinkedUser(linkedOnly: true);

        using var response = await CreateEventAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        _fixture.Data.CreateEventCallCount.Should().Be(1);
    }

    // (iii) the user's own Dataverse answer grants the create: allowed whatever the ceiling.
    [Fact]
    public async Task CreateEvent_TheUsersOwnDataverseAnswerGrantsCreate_RoleLacksEventCreate_Is201()
    {
        _fixture.Principal = LinkedUser(linkedOnly: true, dataverseDecides: true);
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.EventTable, AccessRights.Create);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.AppendTo)
            .HoldsAppOnly(SystemUserId, EventCreatePrivilege);
        _fixture.Probe.AnswerAppOnly(SystemUserId, EventTypeRef.EntitySet, EventTypeRef.Task, AccessRights.Read | AccessRights.AppendTo);

        using var response = await CreateEventAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        _fixture.Data.CreateEventCallCount.Should().Be(1);
    }

    // Control for (iii): the same flag-on caller whose Dataverse answer does NOT grant the create is refused.
    [Fact]
    public async Task CreateEvent_FlagOn_DataverseGivesNoEventPrivilege_RoleLacksEventCreate_Is403_AndWritesNothing()
    {
        _fixture.Principal = LinkedUser(linkedOnly: true, dataverseDecides: true);
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.EventTable, AccessRights.Create);
        _fixture.Probe.AnswerAppOnly(SystemUserId, "sprk_matters", Matter, AccessRights.Read | AccessRights.AppendTo);

        using var response = await CreateEventAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        (await ReasonCode(response)).Should().Be(InsufficientRights);
        _fixture.Data.CreateEventCallCount.Should().Be(0);
    }

    // ── review round 2 (K1): a READ route whose ceiling the role does not meet serves no linked-only record ──────────────

    [Fact]
    public async Task ListMatterTodos_MatterReachedOnlyThroughTheLinkedContact_RoleLacksTodoRead_Is403_AndReadsNothing()
    {
        _fixture.Principal = LinkedUser(linkedOnly: true);
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.TodoTable, AccessRights.Read);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{Matter}/todos");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        _fixture.Data.ListCallCount.Should().Be(0, "the linked-only matter is not served");
    }

    [Fact]
    public async Task ListMatterTodos_MatterReachedOnlyThroughTheLinkedContact_RoleHoldsThePair_Is200()
    {
        _fixture.Principal = LinkedUser(linkedOnly: true);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{Matter}/todos");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _fixture.Data.ListCallCount.Should().Be(1);
    }

    [Fact]
    public async Task ListMatterTodos_TheUsersOwnMatter_RoleLacksTodoRead_Is200()
    {
        _fixture.Principal = LinkedUser(linkedOnly: false);
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.TodoTable, AccessRights.Read);

        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/matters/{Matter}/todos");

        response.StatusCode.Should().Be(HttpStatusCode.OK, "the ceiling never binds what the user holds itself");
        _fixture.Data.ListCallCount.Should().Be(1);
    }
}
