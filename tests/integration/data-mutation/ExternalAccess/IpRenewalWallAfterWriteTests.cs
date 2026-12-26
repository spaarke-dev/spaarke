// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/ExternalAccess/**`
//   - Justification: spaarke-ip-module-r1 task 063c (uac-r2 ruling 2026-12-17 (1), condition 1; secure-over-time). The must-not-fire
//     half: a renewal period row the W3 writer wrote under an ORDINARY family (owned by the IP owner team) keeps its owner when the
//     reconciler walks the family. The must-fire half (the family walled AFTER the write, the secure pass re-owns the row to the Secure
//     Record owner team) cannot run yet: the secure pass of an IP family throws (AssignCascadeChildOwners.TablesFor does not describe
//     sprk_ipfamily), because the family becomes a Make Secure root only in task 031. Recorded in notes/task-063-notes.md (063b and 063c).
//
// Doubles are module boundaries only (ADR-038 §4): the REAL reconciler and lineage over task 148's world (SecureChildShareWorld).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

[Trait("status", "task-063-ip-module-r1")]
public class IpRenewalWallAfterWriteTests
{
    private const string IpFamily = "sprk_ipfamily";
    private const string IpRight = "sprk_ipright";
    private const string IpRenewal = "sprk_iprenewal";

    private static readonly Guid IpTeam = Guid.Parse("0e5c0063-0000-4063-8063-0000000005a1");
    private static readonly Guid MembersTeam = Guid.Parse("0e5c0063-0000-4063-8063-0000000005a2");
    private static readonly Guid FamilyId = Guid.Parse("0e5c0063-0000-4063-8063-0000000005f1");
    private static readonly Guid RightId = Guid.Parse("0e5c0063-0000-4063-8063-0000000005f2");
    private static readonly Guid RenewalId = IpRenewalRowId.RowIdOf(RightId, null, 2);

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();
    private readonly SecureChildOrdinaryParentMoveTests.ConditionalOwnerWebApi _webApi;

    public IpRenewalWallAfterWriteTests() => _webApi = new SecureChildOrdinaryParentMoveTests.ConditionalOwnerWebApi(() => _world);

    /// <summary>
    /// The family, its right and the right's W3 renewal row for period 2, as W3 leaves them under an ORDINARY family: the right and the
    /// renewal owned by the IP owner team (the IP owner rule's answer), the renewal filed under the right with the family stamp.
    /// </summary>
    private void WrittenUnderAnOrdinaryFamily()
    {
        _world.Team(MembersTeam, SecureChildShareWorld.CustomerBu, Sprk.Bff.Api.Infrastructure.Dataverse.IpRecordOwnerTeam.DefaultMembersTeamName, isDefault: false, teamType: 0)
            .Add("teammembership", Guid.NewGuid(), ("teamid", MembersTeam), ("systemuserid", SecureChildShareWorld.SomeUser))
            .Team(IpTeam, SecureChildShareWorld.CustomerBu, Sprk.Bff.Api.Infrastructure.Dataverse.IpRecordOwnerTeam.DefaultOwnerTeamName, isDefault: false, teamType: 0)
            .Add(IpFamily, FamilyId, ("owningteam", new EntityReference("team", SecureChildShareWorld.CustomerTeam)), ("sprk_issecure", false))
            .Add(IpRight, RightId, ("owningteam", new EntityReference("team", IpTeam)),
                ("sprk_familyid", new EntityReference(IpFamily, FamilyId)), ("sprk_regardingipfamily", new EntityReference(IpFamily, FamilyId)),
                ("versionnumber", 1L))
            .Add(IpRenewal, RenewalId, ("owningteam", new EntityReference("team", IpTeam)),
                ("sprk_rightid", new EntityReference(IpRight, RightId)), ("sprk_regardingipfamily", new EntityReference(IpFamily, FamilyId)),
                ("sprk_periodnumber", 2), ("versionnumber", 1L));
    }

    [Fact(DisplayName = "063c must not fire: under a family that stays ordinary, the reconciler leaves the W3 renewal (and its right) on the IP owner team")]
    public async Task AW3Renewal_UnderAnOrdinaryFamily_KeepsItsOwner()
    {
        WrittenUnderAnOrdinaryFamily();

        var report = await SecureChildShareWorld.ReconcilerOver(() => _world, new FakeRecordShareTable(), _webApi)
            .ReconcileOrdinaryParentMoveAsync(IpFamily, FamilyId, SecureChildReconcileMode.Apply, maxWrites: 200, CancellationToken.None);

        report.Status.Should().Be(SecureChildReconcileStatus.Completed, report.Detail);
        report.Changes.Should().NotContain(c => c.Id == RenewalId, "it is where the IP owner rule puts it");

        _world.OwnerOf(IpRenewal, RenewalId).Should().Be(DataversePrincipalRef.Team(IpTeam));
        _world.OwnerOf(IpRight, RightId).Should().Be(DataversePrincipalRef.Team(IpTeam));
        _world.OwnerWrites.Should().NotContain(w => w.Id == RenewalId || w.Id == RightId);
    }
}
