// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/ExternalAccess/**`
//   - Justification: spaarke-ip-module-r1 task 038 (uac-r2 ruling 2026-12-11; notes/task-038-design.md §5a, §7 F5) — the
//     reconciler's side of the IP owner team. A non-secure IP row's answer is the memberless IP owner team of its record-first
//     unit ("Spaarke IP Record Owners"), never a default team. The ordinary pass (1) reports, and never moves, a user-owned or
//     non-default-team IP row when that team cannot be used (IpOwnerTeamUnresolved, the restricted-content branch), while a
//     default-team row is refused; (2) reports an IP row owned by any team other than the IP answer — "Spaarke IP Users"
//     included — or by a user, whatever its business unit (A-K1 keyed on the table, since the IP rule never sets
//     InPlaceOfDefaultTeamId); (3) is silent on a correctly owned IP row and moves a default-team one to the IP owner team.
//
// Doubles are module boundaries only (ADR-038 §4): the REAL reconciler and resolver over task 148's world (SecureChildShareWorld).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

[Trait("status", "task-038-ip-module-r1")]
public class IpOwnerTeamReconcileTests
{
    private const string IpFamily = "sprk_ipfamily";
    private const string IpRight = "sprk_ipright";
    private const string IpOwnership = "sprk_ipownership";

    private static readonly Guid CustomerBu = SecureChildShareWorld.CustomerBu;     // the IP top unit (a direct child of the root)
    private static readonly Guid CustomerTeam = SecureChildShareWorld.CustomerTeam; // its default team

    private static readonly Guid IpTeam = Guid.Parse("0e5c0038-0000-4038-8038-0000000005a1");
    private static readonly Guid MembersTeam = Guid.Parse("0e5c0038-0000-4038-8038-0000000005a2");
    private static readonly Guid FamilyId = Guid.Parse("0e5c0038-0000-4038-8038-0000000005f1");
    private static readonly Guid RightId = Guid.Parse("0e5c0038-0000-4038-8038-0000000005f2");
    private static readonly Guid OwnershipId = Guid.Parse("0e5c0038-0000-4038-8038-0000000005f3");
    private static readonly Guid Author = Guid.Parse("0e5c0038-0000-4038-8038-0000000005e1");

    private SecureChildShareWorld _world = null!;
    private readonly FakeRecordShareTable _shares = new();
    private readonly SecureChildOrdinaryParentMoveTests.ConditionalOwnerWebApi _webApi;

    public IpOwnerTeamReconcileTests() => _webApi = new SecureChildOrdinaryParentMoveTests.ConditionalOwnerWebApi(() => _world);

    /// <summary>The standard world plus "Spaarke IP Users" in the customer top unit (it has a member) and, unless
    /// <paramref name="withIpTeam"/> is false, the memberless IP owner team there (an access-team decoy of its name first); an
    /// ordinary family owned by the unit's default team; an author homed in the unit.</summary>
    private void World(bool withIpTeam = true)
    {
        _world = SecureChildShareWorld.Standard()
            .Team(MembersTeam, CustomerBu, IpRecordOwnerTeam.DefaultMembersTeamName, isDefault: false, teamType: 0)
            .Add("teammembership", Guid.NewGuid(), ("teamid", MembersTeam), ("systemuserid", SecureChildShareWorld.SomeUser))
            .User(Author, CustomerBu)
            .Add(IpFamily, FamilyId, ("owningteam", TeamRef(CustomerTeam)), ("sprk_issecure", false));
        _world.Team(Guid.NewGuid(), CustomerBu, IpRecordOwnerTeam.DefaultOwnerTeamName, isDefault: false, teamType: 1);
        if (withIpTeam)
            _world.Team(IpTeam, CustomerBu, IpRecordOwnerTeam.DefaultOwnerTeamName, isDefault: false, teamType: 0);
    }

    private SecureChildReconciler Reconciler() => SecureChildShareWorld.ReconcilerOver(() => _world, _shares, _webApi);

    private static EntityReference TeamRef(Guid id) => new("team", id);

    private static EntityReference UserRef(Guid id) => new("systemuser", id);

    /// <summary>An IP child of the family (the family lookup and the family stamp), owned by <paramref name="owner"/>.</summary>
    private void Child(string table, Guid id, EntityReference owner) =>
        _world.Add(table, id,
            (owner.LogicalName == "team" ? "owningteam" : "owninguser", owner),
            ("sprk_familyid", new EntityReference(IpFamily, FamilyId)),
            ("sprk_regardingipfamily", new EntityReference(IpFamily, FamilyId)),
            ("versionnumber", 1L));

    private Task<SecureChildReconcileReport> RunAsync() => Reconciler().ReconcileOrdinaryParentMoveAsync(
        IpFamily, FamilyId, SecureChildReconcileMode.Apply, maxWrites: 200, CancellationToken.None);

    // ── IpOwnerTeamUnresolved: reported, not moved (§5a, the restricted-content branch) ────────────────────────────

    [Fact(DisplayName = "038 F5 must fire (reported, not moved): no IP owner team — a user-owned right and a right owned by \"Spaarke IP Users\" are reported as IP-owner-team unusable, nothing written, the pass COMPLETES")]
    public async Task TheOrdinaryPass_WhenTheIpOwnerTeamIsUnresolved_ReportsRowsItNeverMoves()
    {
        World(withIpTeam: false);
        Child(IpRight, RightId, UserRef(Author));
        Child(IpOwnership, OwnershipId, TeamRef(MembersTeam));

        var report = await RunAsync();

        report.Status.Should().Be(SecureChildReconcileStatus.Completed, "a row this pass never moves is not work left undone");
        _world.OwnerWrites.Should().BeEmpty();
        _world.OwnerOf(IpRight, RightId).Should().Be(DataversePrincipalRef.User(Author));
        _world.OwnerOf(IpOwnership, OwnershipId).Should().Be(DataversePrincipalRef.Team(MembersTeam));
        report.Changes.Where(c => c.Id == RightId || c.Id == OwnershipId).Should().HaveCount(2).And.OnlyContain(c =>
            c.Outcome == SecureChildRowOutcome.Untouched
            && c.Detail!.Contains("the IP owner team its answer needs cannot be used")
            && c.Detail.Contains("reported, not moved"));
        report.Changes.Single(c => c.Id == RightId).Detail.Should().Contain("owned by a user");
        report.Changes.Single(c => c.Id == OwnershipId).Detail.Should().Contain("owned by a team that is not a business unit's default team");
    }

    [Fact(DisplayName = "038 F5 boundary: no IP owner team — a DEFAULT-team right is refused (never moved to a default team), the pass incomplete")]
    public async Task TheOrdinaryPass_WhenTheIpOwnerTeamIsUnresolved_RefusesADefaultTeamRight()
    {
        World(withIpTeam: false);
        Child(IpRight, RightId, TeamRef(CustomerTeam));

        var report = await RunAsync();

        report.Status.Should().Be(SecureChildReconcileStatus.Incomplete);
        _world.OwnerWrites.Should().BeEmpty();
        report.Changes.Should().ContainSingle(c => c.Id == RightId).Which.Should().Match<SecureChildRowChange>(c =>
            c.Outcome == SecureChildRowOutcome.Refused
            && c.Detail!.Contains(Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.IpOwnerTeamUnresolved));
    }

    // ── A-K1 keyed on the IP table (§5a) ──────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "038 F5 must fire (A-K1): an IP row owned by \"Spaarke IP Users\" and one owned by a user, both in the answer's own unit, are reported by id — never moved")]
    public async Task TheOrdinaryPass_ReportsIpRowsNotOwnedByTheIpOwnerTeam_InTheAnswersOwnUnit()
    {
        World();
        Child(IpRight, RightId, TeamRef(MembersTeam));
        Child(IpOwnership, OwnershipId, UserRef(Author));

        var report = await RunAsync();

        report.Status.Should().Be(SecureChildReconcileStatus.Completed, report.Detail);
        _world.OwnerWrites.Should().BeEmpty("the pass moves default teams only");
        report.Changes.Should().ContainSingle(c => c.Id == RightId).Which.Should().Match<SecureChildRowChange>(c =>
            c.Outcome == SecureChildRowOutcome.Untouched
            && c.Detail!.Contains($"an IP row owned by team {MembersTeam:D}, which is not the IP owner team ({IpTeam:D})")
            && !c.Detail.Contains(IpRecordOwnerTeam.DefaultMembersTeamName));
        report.Changes.Should().ContainSingle(c => c.Id == OwnershipId).Which.Should().Match<SecureChildRowChange>(c =>
            c.Outcome == SecureChildRowOutcome.Untouched
            && c.Detail!.Contains($"an IP row owned by a user, not the IP owner team ({IpTeam:D})"));
    }

    [Fact(DisplayName = "038 F5 must not fire: an IP row owned by the IP owner team is AlreadyCorrect — nothing written, nothing reported; a default-team row beside it moves to the IP owner team")]
    public async Task TheOrdinaryPass_LeavesACorrectlyOwnedIpRow_AndMovesADefaultTeamRowToTheIpOwnerTeam()
    {
        World();
        Child(IpRight, RightId, TeamRef(IpTeam));
        Child(IpOwnership, OwnershipId, TeamRef(CustomerTeam));

        var report = await RunAsync();

        report.Status.Should().Be(SecureChildReconcileStatus.Completed, report.Detail);
        _world.OwnerOf(IpRight, RightId).Should().Be(DataversePrincipalRef.Team(IpTeam));
        report.Changes.Should().NotContain(c => c.Id == RightId, "it is where the rule puts it");
        _world.OwnerOf(IpOwnership, OwnershipId).Should().Be(DataversePrincipalRef.Team(IpTeam), "never the unit's default team");
        _world.OwnerWrites.Select(w => w.Id).Should().Equal(OwnershipId);
        report.Changes.Should().ContainSingle(c => c.Id == OwnershipId).Which.Should().Match<SecureChildRowChange>(c =>
            c.Outcome == SecureChildRowOutcome.Changed && c.TargetTeamId == IpTeam);
    }
}
