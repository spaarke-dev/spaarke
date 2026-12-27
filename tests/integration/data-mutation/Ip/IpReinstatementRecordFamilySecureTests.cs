using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a (uac-r2 ruling, 2026-12-23): a reinstatement's Decision Record stays trusted when its right's family is made
/// secure and opened again. The REAL reconciler and ownership resolver over <see cref="SecureChildShareWorld"/>, which refuses any update of a row that
/// is not its owner alone; after each pass the rows it wrote carry the BFF's application user as last changer, as Dataverse stamps them. The pass is
/// the one below the right: the pass from the family itself is task 031's (DEF-31, #4398: <c>AssignCascadeChildOwners</c> does not describe a family
/// yet), so the family's and the right's own owner are set here. The record's owner write is the same one. KEEP path: tests/integration/data-mutation
/// (ADR-038).
/// </summary>
public sealed class IpReinstatementRecordFamilySecureTests
{
    private const string FamilyTable = "sprk_ipfamily";
    private const string RightTable = "sprk_ipright";
    private const string RecordTable = "sprk_decisionrecord";

    private static readonly Guid IpTeam = Guid.Parse("a064f000-0000-4000-8000-0000000000a1");
    private static readonly Guid MembersTeam = Guid.Parse("a064f000-0000-4000-8000-0000000000a2");
    private static readonly Guid Family = Guid.Parse("a064f000-0000-4000-8000-0000000000f1");
    private static readonly Guid Right = Guid.Parse("a064f000-0000-4000-8000-0000000000d1");
    private static readonly Guid Writer = Guid.Parse("a064f000-0000-4000-8000-0000000000b1");
    private static readonly Guid Bff = Guid.Parse("a064f000-0000-4000-8000-0000000000b2");
    private static readonly Guid BffApplication = Guid.Parse("a064f000-0000-4000-8000-0000000000b3");
    private static readonly Guid Person = Guid.Parse("a064f000-0000-4000-8000-0000000000b4");
    private static readonly Guid Record = IpReinstateDecisionKey.RecordIdOf(Right, "7");

    private static readonly IpReinstatementFacts Facts = new(Right, "7", "LAPSED", "GRANTED",
        new IpReinstatementAnswers(Guid.Parse("a064f000-0000-4000-8000-0000000000e1"), new DateOnly(2026, 12, 1), "NOT_APPLICABLE", null, null, null),
        LapsedPeriodOpen: null, HasDesignItemRows: false);

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();
    private readonly SecureChildReconciler _reconciler;

    public IpReinstatementRecordFamilySecureTests()
    {
        var family = new EntityReference(FamilyTable, Family);
        _world.Team(MembersTeam, SecureChildShareWorld.CustomerBu, IpRecordOwnerTeam.DefaultMembersTeamName, isDefault: false, teamType: 0)
            .Add("teammembership", Guid.NewGuid(), ("teamid", MembersTeam), ("systemuserid", SecureChildShareWorld.SomeUser))
            .Team(IpTeam, SecureChildShareWorld.CustomerBu, IpRecordOwnerTeam.DefaultOwnerTeamName, isDefault: false, teamType: 0)
            .Add("systemuser", Bff, ("businessunitid", new EntityReference("businessunit", SecureChildShareWorld.GeneralBu)), ("applicationid", BffApplication))
            .Add(FamilyTable, Family, ("owningteam", Team(IpTeam)), ("sprk_issecure", false))
            .Add(RightTable, Right, ("owningteam", Team(IpTeam)), ("sprk_familyid", family), ("sprk_regardingipfamily", family))
            .Add(RecordTable, Record,
                ("owningteam", Team(SecureChildShareWorld.CustomerTeam)), // a Decision Record is no IP row: its unit's own team, not the IP owner team
                ("sprk_regardingipright", new EntityReference(RightTable, Right)),
                ("sprk_regardingipfamily", family),
                ("sprk_actioncode", "ip-reinstate"),
                ("sprk_confirmedby", User(Person)),
                ("sprk_factsnapshot", JsonSerializer.Serialize(new { facts = Facts.ToFactValues() })),
                ("sprk_steps", "{\"resolvedSignalIds\":[]}"), // as the writer stores it for a reinstatement
                ("createdby", User(Writer)),
                ("modifiedby", User(Writer)),
                ("createdon", new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc)),
                ("modifiedon", new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc)));
        _reconciler = SecureChildShareWorld.ReconcilerOver(
            () => _world, new FakeRecordShareTable(), new SecureChildOrdinaryParentMoveTests.ConditionalOwnerWebApi(() => _world));
    }

    private static EntityReference Team(Guid id) => new("team", id);

    private static EntityReference User(Guid id) => new("systemuser", id);

    /// <summary>The family and its right take their owner, the real pass runs below the right, and Dataverse stamps each row it wrote.</summary>
    private async Task MoveAsync(bool secure)
    {
        var written = _world.OwnerWrites.Count;
        var owner = DataversePrincipalRef.Team(secure ? SecureChildShareWorld.SecureTeam : IpTeam);
        _world.MoveOwner(FamilyTable, Family, owner);
        _world.MoveOwner(RightTable, Right, owner);
        _world.Set(FamilyTable, Family, "sprk_issecure", secure);

        var report = await _reconciler.AfterRefileAsync(
            RightTable, Right, () => Task.FromResult(!secure), RefileThreadStep.Reconcile, CancellationToken.None);

        report!.Status.Should().Be(SecureChildReconcileStatus.Completed,
            string.Join("; ", report.Changes.Select(c => $"{c.Table}: {c.Outcome} {c.Detail}").Prepend(report.Detail)));

        _world.OwnerWrites.Skip(written).Should().ContainSingle(w => w.Id == Record, "the pass writes the record's owner once");
        _world.OwnerOf(RecordTable, Record).Should().Be(
            DataversePrincipalRef.Team(secure ? SecureChildShareWorld.SecureTeam : SecureChildShareWorld.CustomerTeam));
        foreach (var write in _world.OwnerWrites.Skip(written).ToList())
        {
            _world.Set(write.Table, write.Id, "modifiedby", User(Bff));
            _world.Set(write.Table, write.Id, "modifiedon", DateTime.UtcNow);
        }
    }

    private Task<IpReinstatementTrust> Read() => IpReinstatementRecord.ReadAsync(
        SecureChildShareWorld.EntitiesOver(() => _world).Object, _ => Task.FromResult(Writer), new HashSet<Guid> { BffApplication }, Record, Right, default);

    [Fact]
    public async Task TheRecordOfARight_StaysTrusted_WhenItsFamilyIsMadeSecure_AndOpenedAgain()
    {
        (await Read()).Should().Be(new IpReinstatementTrust.Trusted(Facts, Person), "the control: as it was written");

        await MoveAsync(secure: true);
        (await Read()).Should().Be(new IpReinstatementTrust.Trusted(Facts, Person));

        await MoveAsync(secure: false);
        (await Read()).Should().Be(new IpReinstatementTrust.Trusted(Facts, Person));
    }
}
