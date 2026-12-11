using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse.Privileges;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// #3154 review round 2: the ONE <see cref="WorkforceCeilingEndpointFilter"/> binds a linked user's linked-contact term on
/// every kind of endpoint before its handler runs — route-level on a declared set (all of it, Read included, when the role
/// misses the set), per table on the in-handler and exempt routes (owner decision A), and all of it on an undeclared route
/// (fail closed). The filter is invoked directly over a minimal HTTP context; the handler records the principal it saw.
/// </summary>
public sealed class WorkforceCeilingFilterLinkedTermTests
{
    private static readonly Guid Matter = Guid.Parse("a3154400-0000-4000-8000-00000000000a");
    private static readonly Guid Project = Guid.Parse("a3154400-0000-4000-8000-00000000000b");
    private static readonly AccessRights Collaborate = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.Collaborate);

    private static CallerPrincipal LinkedUser() => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = Guid.Parse("a3154400-0000-4000-8000-0000000000c1"),
        SystemUserId = Guid.Parse("a3154400-0000-4000-8000-000000000051"),
        Email = "pat@customer.test",
        ProjectAccess = new[] { new CallerProjectAccess { ProjectId = Project, Rights = Collaborate } },
        MatterAccess = new Dictionary<Guid, AccessRights> { [Matter] = Collaborate },
        LinkedContactGrantsOpenRecords = true,
        LinkedContactOnlyRights = new Dictionary<(ExternalGrantRootType, Guid), AccessRights>
        {
            [(ExternalGrantRootType.Matter, Matter)] = Collaborate,
            [(ExternalGrantRootType.Project, Project)] = Collaborate,
        },
    };

    private static WorkforceRoleCeiling Without(string table, AccessRights removed)
    {
        var map = WorkforceCeilingDouble.OwnerPrerequisite.ToDictionary(kv => kv.Key, kv => kv.Value);
        map[table] &= ~removed;
        return WorkforceRoleCeiling.Available(map);
    }

    private static WorkforceCeilingMetadata Declared(string coverage) => WorkforceCeilingMetadata.Declared(
        coverage == "exempt" ? WorkforceCeilingCoverage.Exempt : WorkforceCeilingCoverage.InHandler, "test");

    private static readonly WorkforceRoleCeiling Full = WorkforceRoleCeiling.Available(WorkforceCeilingDouble.OwnerPrerequisite);

    /// <summary>Runs the filter for an endpoint carrying <paramref name="declaration"/> (none when null); returns the
    /// principal the handler saw.</summary>
    private static async Task<CallerPrincipal> HandlerSeesAsync(WorkforceCeilingMetadata? declaration, WorkforceRoleCeiling ceiling)
    {
        var privileges = new Mock<IDataversePrivilegeChecker>(MockBehavior.Strict);
        privileges.Setup(p => p.GetWorkforceRoleCeilingAsync(It.IsAny<CancellationToken>())).ReturnsAsync(ceiling);
        var services = new ServiceCollection()
            .AddSingleton(privileges.Object)
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .BuildServiceProvider();

        var http = new DefaultHttpContext { RequestServices = services };
        var metadata = declaration is null ? new EndpointMetadataCollection() : new EndpointMetadataCollection(declaration);
        http.SetEndpoint(new Endpoint(_ => Task.CompletedTask, metadata, "test endpoint"));
        http.Items[CallerPrincipal.HttpContextItemsKey] = LinkedUser();

        CallerPrincipal? seen = null;
        await new WorkforceCeilingEndpointFilter().InvokeAsync(
            new DefaultEndpointFilterInvocationContext(http),
            ctx =>
            {
                seen = (CallerPrincipal)ctx.HttpContext.Items[CallerPrincipal.HttpContextItemsKey]!;
                return ValueTask.FromResult<object?>(Results.Ok());
            });
        return seen!;
    }

    private static readonly IReadOnlyList<WorkforceCeilingRequirement> CreateMatterEvent = new[]
    {
        new WorkforceCeilingRequirement(WorkforceRoleCeilingGate.EventTable, AccessRights.Create),
        new WorkforceCeilingRequirement(WorkforceRoleCeilingGate.MatterTable, AccessRights.AppendTo),
    };

    [Fact]
    public async Task DeclaredRoute_RoleMissesTheSet_TheHandlerSeesNoLinkedOnlyRight_ReadIncluded()
    {
        var seen = await HandlerSeesAsync(WorkforceCeilingMetadata.ForRoute(CreateMatterEvent),
            Without(WorkforceRoleCeilingGate.EventTable, AccessRights.Create));

        seen.MatterAccess.Should().NotContainKey(Matter);
        seen.ReadableProjects.Should().BeEmpty();
    }

    [Fact]
    public async Task DeclaredRoute_RoleMeetsTheSet_TheHandlerSeesThePrincipalUnchanged()
    {
        var seen = await HandlerSeesAsync(WorkforceCeilingMetadata.ForRoute(CreateMatterEvent), Full);

        seen.MatterAccess[Matter].Should().Be(Collaborate);
        seen.LinkedContactGrantsOpenRecords.Should().BeTrue();
    }

    [Theory]
    [InlineData("in-handler")]
    [InlineData("exempt")]
    public async Task InHandlerOrExemptRoute_RoleCannotReadTheMatterTable_OnlyTheLinkedOnlyMatterGoes(string coverage)
    {
        var seen = await HandlerSeesAsync(Declared(coverage),
            Without(WorkforceRoleCeilingGate.MatterTable, AccessRights.Read));

        seen.MatterAccess.Should().NotContainKey(Matter, "the contact's own sign-in could not read sprk_matter either");
        seen.ProjectAccess.Should().ContainSingle(p => p.ProjectId == Project, "the role reads sprk_project: kept");
        seen.LinkedContactGrantsOpenRecords.Should().BeTrue("the role reads sprk_workassignment, the record tabs' table");
    }

    [Theory]
    [InlineData("in-handler")]
    [InlineData("exempt")]
    public async Task InHandlerOrExemptRoute_RoleReadsEveryTable_TheHandlerSeesThePrincipalUnchanged(string coverage)
    {
        var seen = await HandlerSeesAsync(Declared(coverage), Full);

        seen.MatterAccess[Matter].Should().Be(Collaborate);
        seen.ProjectAccess.Should().ContainSingle();
        seen.LinkedContactGrantsOpenRecords.Should().BeTrue();
    }

    [Fact]
    public async Task InHandlerRoute_RoleCannotReadTheTabTable_TheRecordTabsTheLinkedGrantsOpenGo()
    {
        var seen = await HandlerSeesAsync(WorkforceCeilingMetadata.Declared(WorkforceCeilingCoverage.InHandler, "test"),
            Without(WorkforceRoleCeilingGate.WorkAssignmentTable, AccessRights.Read));

        seen.LinkedContactGrantsOpenRecords.Should().BeFalse();
        seen.MatterAccess.Should().ContainKey(Matter);
    }

    [Fact]
    public async Task UndeclaredRoute_TheHandlerSeesNoLinkedOnlyRight_EvenWithAFullRole()
    {
        var seen = await HandlerSeesAsync(declaration: null, Full);

        seen.MatterAccess.Should().NotContainKey(Matter);
        seen.ProjectAccess.Should().BeEmpty();
        seen.LinkedContactGrantsOpenRecords.Should().BeFalse();
    }
}
