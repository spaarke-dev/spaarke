using System.Security.Claims;
using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Rules.Admin;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Admin;

/// <summary>
/// spaarke-rules-engine-r1 task 418, uac-r2 K4 (413a-2b review): the docketing administrator privilege counts only when a role assigned to the
/// caller's own systemuser grants it. A privilege inherited through a team (the restricted-content owner team, or any team) is NotHeld.
/// </summary>
public class DocketingAdminRoleGrantTests
{
    private static readonly Guid Caller = Guid.Parse("70000418-0000-4000-8000-0000000000c1");
    private static readonly ClaimsPrincipal Principal = new(new ClaimsIdentity([new Claim("oid", Guid.NewGuid().ToString())], "test"));

    private static Task<CallerPrivilegeAnswer> AskAsync(DocketingRoleWorld world, Guid? caller = null) =>
        world.Grant(() => caller ?? Caller).AskAsync(Principal, CancellationToken.None);

    [Fact]
    public async Task A_privilege_inherited_only_through_the_restricted_content_team_is_not_held()
    {
        var world = new DocketingRoleWorld().Join(Caller, DocketingRoleWorld.RestrictedContentTeam);

        (await AskAsync(world)).Should().Be(CallerPrivilegeAnswer.NotHeld);
        world.Queries.Should().Be(1);
    }

    [Fact]
    public async Task The_docketing_role_given_to_a_team_does_not_make_its_member_an_administrator()
    {
        var world = new DocketingRoleWorld();
        var team = Guid.NewGuid();
        world.Join(Caller, team).AddTeamRole(team, DocketingRoleWorld.DocketingRootRole);

        (await AskAsync(world)).Should().Be(CallerPrivilegeAnswer.NotHeld);
    }

    [Theory(DisplayName = "uac-r2 pass 2 K-3 (must fire): a role held DIRECTLY that grants the privilege below Organization is not an administrator")]
    [InlineData("restricted-content owner role, Read at Basic")]
    [InlineData("a role holding it at Deep")]
    public async Task A_direct_holder_below_Organization_is_not_an_administrator(string which)
    {
        var role = which.StartsWith("restricted", StringComparison.Ordinal) ? DocketingRoleWorld.RestrictedContentRole : DocketingRoleWorld.DeepReaderRole;

        (await AskAsync(new DocketingRoleWorld().Assign(Caller, role))).Should().Be(CallerPrivilegeAnswer.NotHeld, which);
    }

    [Fact]
    public async Task The_direct_holder_of_the_docketing_role_is_an_administrator()
    {
        (await AskAsync(new DocketingRoleWorld().Assign(Caller, DocketingRoleWorld.DocketingRootRole))).Should().Be(CallerPrivilegeAnswer.Held);
    }

    [Fact]
    public async Task A_direct_holder_of_the_roles_child_business_unit_copy_is_an_administrator()
    {
        // Only the root copy carries privileges; the copy reaches them through parentrootroleid.
        (await AskAsync(new DocketingRoleWorld().Assign(Caller, DocketingRoleWorld.DocketingChildCopy))).Should().Be(CallerPrivilegeAnswer.Held);
    }

    [Fact]
    public async Task A_direct_role_without_the_privilege_and_another_users_grant_are_not_held()
    {
        var world = new DocketingRoleWorld()
            .Assign(Caller, DocketingRoleWorld.OrdinaryRole)
            .Assign(Guid.NewGuid(), DocketingRoleWorld.DocketingRootRole);

        (await AskAsync(world)).Should().Be(CallerPrivilegeAnswer.NotHeld);
    }

    [Fact]
    public async Task An_unresolved_caller_is_a_fault_and_nothing_is_asked()
    {
        var world = new DocketingRoleWorld().Assign(Caller, DocketingRoleWorld.DocketingRootRole);

        (await world.Grant(() => null).AskAsync(Principal, CancellationToken.None)).Should().Be(CallerPrivilegeAnswer.Faulted);
        world.Queries.Should().Be(0);
    }

    [Fact]
    public void The_query_reads_the_users_own_role_assignments_and_never_a_team()
    {
        var query = DocketingAdminRoleGrant.DirectGrantQuery(Caller, DocketingAdminMarker.PrivilegeName);

        query.EntityName.Should().Be("role");
        query.LinkEntities.Single(l => l.LinkToEntityName == "roleprivileges").LinkCriteria.Conditions
            .Should().ContainSingle(c => c.AttributeName == "privilegedepthmask").Which.Values.Should().Equal(DocketingAdminRoleGrant.OrganizationDepthMask);
        DocketingAdminRoleGrant.OrganizationDepthMask.Should().Be(8, "Dataverse's privilegedepthmask for Organization (Global)");
        query.LinkEntities.Select(l => l.LinkToEntityName).Should().BeEquivalentTo("systemuserroles", "roleprivileges");
        Flatten(query.LinkEntities).Select(l => l.LinkToEntityName).Should().NotContain(["teamroles", "teammembership", "team"]);
    }

    private static IEnumerable<Microsoft.Xrm.Sdk.Query.LinkEntity> Flatten(IEnumerable<Microsoft.Xrm.Sdk.Query.LinkEntity> links) =>
        links.SelectMany(l => new[] { l }.Concat(Flatten(l.LinkEntities)));
}
