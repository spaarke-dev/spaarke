using System.Net;
using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Xunit;
using static Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalDataService;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #3154 review round 2 (F1): delete-own asks only Read on the row's parents plus the creator stamp, so the linked
/// WorkforceHome contact's term must be bound by the route's ceiling INCLUDING Read: a licensed user who reaches the
/// project only through that contact's grant deletes nothing when the Workforce role lacks Delete on the table, as the
/// contact signing in itself would be refused. Driven through the REAL <c>DELETE /api/v1/external/documents/{id}</c> route,
/// its group filters and handler on <see cref="ExternalDeleteOwnTests.Fixture"/>.
/// </summary>
[Trait("category", "external-access")]
public sealed class Issue3154_LinkedTermDeleteOwnTests : IClassFixture<ExternalDeleteOwnTests.Fixture>
{
    private static readonly Guid CallerContact = Guid.Parse("a3154300-0000-4000-8000-0000000000c1");
    private static readonly Guid CallerUser = Guid.Parse("a3154300-0000-4000-8000-000000000051");
    private static readonly Guid Project = Guid.Parse("a3154300-0000-4000-8000-00000000000a");

    private readonly ExternalDeleteOwnTests.Fixture _fixture;

    public Issue3154_LinkedTermDeleteOwnTests(ExternalDeleteOwnTests.Fixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.WorkforceCeiling.Reset();
    }

    /// <summary>A licensed user whose ONLY right on the project is its linked WorkforceHome contact's Collaborate grant.</summary>
    private static CallerPrincipal LinkedOnlyOnTheProject() => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        SystemUserId = CallerUser,
        ContactId = CallerContact,
        Email = "licensed@customer.test",
        ProjectAccess = new[] { CallerProjectAccess.FromLevel(Project, ExternalAccessLevel.Collaborate) },
        LinkedContactOnlyRights = new Dictionary<(ExternalGrantRootType, Guid), AccessRights>
        {
            [(ExternalGrantRootType.Project, Project)] = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate),
        },
        LinkedContactGrantsOpenRecords = true,
    };

    private async Task<HttpResponseMessage> DeleteDocumentAsync(Guid id)
    {
        using var client = _fixture.CreateAuthenticatedClient();
        return await client.DeleteAsync($"/api/v1/external/documents/{id}");
    }

    [Fact]
    public async Task DeleteDocument_ProjectReachedOnlyThroughTheLinkedContact_RoleLacksDocumentDelete_Is403_AndDeletesNothing()
    {
        var id = _fixture.Seed(DeletableKind.Document, contact: CallerContact,
            parents: new DeleteTargetParent(DocumentParentKind.Project, Project));
        _fixture.Principal = LinkedOnlyOnTheProject();
        _fixture.WorkforceCeiling.Ceiling = CeilingRouteTestData.Without(WorkforceRoleCeilingGate.DocumentTable, AccessRights.Delete);

        using var response = await DeleteDocumentAsync(id);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
        JsonDocument.Parse(body).RootElement.GetProperty("reasonCode").GetString().Should().Be("sdap.access.deny.delete_own");
        _fixture.Exists(DeletableKind.Document, id).Should().BeTrue("nothing is deleted");
    }

    [Fact]
    public async Task DeleteDocument_ProjectReachedOnlyThroughTheLinkedContact_RoleHoldsDocumentDelete_Is204()
    {
        var id = _fixture.Seed(DeletableKind.Document, contact: CallerContact,
            parents: new DeleteTargetParent(DocumentParentKind.Project, Project));
        _fixture.Principal = LinkedOnlyOnTheProject();

        using var response = await DeleteDocumentAsync(id);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        _fixture.Exists(DeletableKind.Document, id).Should().BeFalse();
    }
}
