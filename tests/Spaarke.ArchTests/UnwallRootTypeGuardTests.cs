using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 038 (design notes/task-038-design.md §4 "What the census catches", §7, K4; uac-r2 pass 2, F4-6): the
/// wall, un-wall and grant endpoints accept a root type and, on an un-wall, write that root's new owner as a USER (the request's
/// nominee, configuration or the caller). The owner census cannot see a new root type there, because the endpoint writes the owner
/// of <c>root.LogicalName</c>, a runtime value already censused once. So this guard pins the accepted root types: their logical names
/// (<see cref="SecureRecordRoot.All"/> and <see cref="ExternalGrantRoot.LogicalNameFor"/> over every
/// <see cref="ExternalGrantRootType"/>) share NO table with <see cref="RecordOwnershipResolver.IpOwnerTables"/>. An IP row's owner is
/// the resolver's IP answer (the IP owner team, or Secure Record Owners), never a user.
/// Enforced by: this guard (Stop hook and CI), with a must-fire control (the same check over the list with <c>sprk_ipfamily</c> added
/// reports it) and a must-not-fire control (the live list passes).
/// <para><b>Maintenance (task 031).</b> When task 031 adds the IP family to the accepted root types, this test fails ON PURPOSE.
/// Task 031 then changes it: an IP-set root becomes allowed only when the un-wall's owner of that root comes from the resolver
/// (a caller pin like <see cref="IpOwnerRuleCallerGuardTests"/>), never from the user-nominee path — design K4.</para>
/// </summary>
public class UnwallRootTypeGuardTests
{
    /// <summary>The logical names of every root type the wall, un-wall and grant endpoints accept.</summary>
    internal static IReadOnlyList<string> AcceptedRootTables() =>
        SecureRecordRoot.All.Select(r => r.LogicalName)
            .Concat(Enum.GetValues<ExternalGrantRootType>().Select(ExternalGrantRoot.LogicalNameFor))
            .Select(t => t.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>The accepted root types that are IP owner tables (empty when the guard holds).</summary>
    internal static IReadOnlyList<string> IpRootTypes(IEnumerable<string> acceptedRootTables) =>
        acceptedRootTables.Where(RecordOwnershipResolver.IsIpOwnerTable).ToArray();

    [Fact(DisplayName = "Task 038 (F4-6): no root type the wall, un-wall or grant endpoints accept is an IP owner table")]
    public void NoAcceptedRootType_IsAnIpOwnerTable()
    {
        var accepted = AcceptedRootTables();
        Assert.Equal(new[] { "sprk_matter", "sprk_project", "sprk_workassignment" }, accepted); // non-vacuity: the list is read
        var ip = IpRootTypes(accepted);
        Assert.True(ip.Count == 0,
            "An IP owner table is now an accepted root type of the wall / un-wall / grant endpoints: "
            + string.Join(", ", ip) + ". The un-wall writes the root's owner as a user, and an IP row's owner must be the resolver's "
            + "IP answer (task 038 K4). Task 031 changes this guard into the resolver pin when it adds the family.");
    }

    [Fact(DisplayName = "Task 038 (F4-6) must fire: the same check over the list with sprk_ipfamily added reports it")]
    public void TheCheck_MustFire_OnTheFamily()
    {
        var seeded = AcceptedRootTables().Append("sprk_ipfamily").ToArray();
        Assert.Equal(new[] { "sprk_ipfamily" }, IpRootTypes(seeded));
        Assert.Equal(new[] { " SPRK_IPFAMILY " }, IpRootTypes([" SPRK_IPFAMILY ", "sprk_matter"])); // K5: any casing, trimmed
    }
}
