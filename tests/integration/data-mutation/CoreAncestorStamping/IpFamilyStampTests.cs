using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;

/// <summary>
/// spaarke-ip-module-r1 task 030 (FR-09, FR-16; ADR-034 one hop): the IP family is a core record and the right an
/// intermediate. A right carries its family's stamp; every row filed under a right takes the right's family in one hop; a
/// right that moves to another family carries the new stamp to its rows through the existing restamper; a stamp that cannot
/// be derived refuses the write. And the access guard: a right (and a row on it) is owned as its family decides, never by the
/// caller, so a user who cannot reach the family cannot reach its rights.
/// </summary>
/// <remarks>
/// Over the in-memory Dataverse the restamper tests use (<see cref="StampWorld"/>, with the IP columns live in spaarkedev1 on
/// 2026-12-08) and the real ownership resolver over <see cref="OwnershipDirectory"/>. A document regarding a right is task
/// 032's (its link vocabulary, <c>DocumentLinkFields</c>).
/// </remarks>
public class IpFamilyStampTests
{
    private const string FamilyTable = "sprk_ipfamily";
    private const string RightTable = "sprk_ipright";
    private const string Stamp = "sprk_regardingipfamily";

    private static readonly Guid FamilyA = Guid.Parse("a0300000-0000-4000-8000-0000000000a1");
    private static readonly Guid FamilyB = Guid.Parse("a0300000-0000-4000-8000-0000000000b1");
    private static readonly Guid Right = Guid.Parse("a0300000-0000-4000-8000-000000000001");
    private static readonly Guid Row = Guid.Parse("a0300000-0000-4000-8000-000000000002");
    private static readonly Guid OtherRow = Guid.Parse("a0300000-0000-4000-8000-000000000003");

    /// <summary>Every table a row can be filed under a right by, with the lookup it names the right through.</summary>
    public static TheoryData<string, string> RowsOnARight => new()
    {
        { "sprk_event", "sprk_regardingipright" },
        { "sprk_communication", "sprk_regardingipright" },
        { "sprk_todo", "sprk_regardingipright" },
        { "sprk_memo", "sprk_regardingipright" },
        { "sprk_analysis", "sprk_regardingipright" },
        { "sprk_iprightlink", "sprk_fromrightid" },
        { "sprk_ipinventorlink", "sprk_rightid" },
        { "sprk_ipownership", "sprk_rightid" },
        { "sprk_iptrademarkclass", "sprk_rightid" },
        { "sprk_ipdesignitem", "sprk_rightid" },
        { "sprk_iprenewal", "sprk_rightid" },
    };

    /// <summary>A world whose tables have the IP columns (task 015's regarding lookups; task 012's IP tables).</summary>
    /// <param name="seam">Wraps the world's Dataverse (a counting seam); none by default.</param>
    internal static StampWorld World(Func<Spaarke.Dataverse.IGenericEntityService, Spaarke.Dataverse.IGenericEntityService>? seam = null)
    {
        var world = new StampWorld(seam: seam)
            .WithColumn(RightTable, "sprk_familyid").WithColumn(RightTable, Stamp).WithColumn(RightTable, "sprk_parentrightid")
            .WithColumn("sprk_iprightlink", "sprk_fromrightid").WithColumn("sprk_iprightlink", "sprk_torightid")
            .WithColumn("sprk_iprightlink", Stamp);
        foreach (var table in new[] { "sprk_iptrademarkclass", "sprk_ipdesignitem", "sprk_iprenewal" })
            world.WithColumn(table, "sprk_rightid").WithColumn(table, Stamp);
        foreach (var table in new[] { "sprk_ipinventorlink", "sprk_ipownership" })
            world.WithColumn(table, "sprk_rightid").WithColumn(table, "sprk_familyid").WithColumn(table, Stamp);
        foreach (var table in new[] { "sprk_event", "sprk_communication", "sprk_todo", "sprk_memo", "sprk_analysis" })
            world.WithColumn(table, "sprk_regardingipright").WithColumn(table, Stamp);
        return world;
    }

    private static StampWorld WithRightIn(StampWorld world, Guid family) =>
        world.Row(RightTable, Right, [("sprk_familyid", FamilyTable, family), (Stamp, FamilyTable, family)]);

    // ── A right carries its family ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ANewRight_IsStampedWithItsFamily_FromItsTypedFamilyLookup()
    {
        var world = World();
        var row = new Entity(RightTable, Right) { ["sprk_familyid"] = new EntityReference(FamilyTable, FamilyA) };

        var plan = await world.Restamper.PlanStampOfRowAsync(RightTable, row, CancellationToken.None);

        plan.Should().NotBeNull().And.ContainKey(Stamp);
        plan![Stamp].Should().BeOfType<EntityReference>().Which.Id.Should().Be(FamilyA);
        plan.Keys.Should().ContainSingle("a right carries the family stamp and no other root");
    }

    [Theory]
    [InlineData("sprk_ipinventorlink")]
    [InlineData("sprk_ipownership")]
    public async Task ARowNamingTheFamilyItself_IsStampedWithThatFamily(string table)
    {
        var world = World();
        var row = new Entity(table, Row) { ["sprk_familyid"] = new EntityReference(FamilyTable, FamilyA) };

        var plan = await world.Restamper.PlanStampOfRowAsync(table, row, CancellationToken.None);

        plan.Should().NotBeNull();
        ((EntityReference)plan![Stamp]).Id.Should().Be(FamilyA);
    }

    // ── One hop ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(RowsOnARight))]
    public async Task ARowOnARight_TakesTheRightsFamily_InOneHop(string table, string rightColumn)
    {
        var world = WithRightIn(World(), FamilyA).Row(table, Row, [(rightColumn, RightTable, Right)]);

        var report = await world.Restamper.RestampChildAsync(table, Row);

        report.Complete.Should().BeTrue();
        world.Lookup(table, Row, Stamp).Should().Be(FamilyA, "a row on a right reads the right's family stamp and stops (ADR-034)");
        world.PatchesTo(table, Row).SelectMany(p => p.Fields.Keys).Should().OnlyContain(c => c == Stamp,
            "the right's one root is its family: no other stamp column is written");
    }

    // ── A move ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task MovingARightToAnotherFamily_RestampsEveryRowFiledUnderIt_ThroughTheRestamper()
    {
        var world = WithRightIn(World(), FamilyA);
        var rows = new List<(string Table, Guid Id)>();
        foreach (var (table, column) in RowsOnARight.Select(r => ((string)r[0], (string)r[1])))
        {
            var id = Guid.NewGuid();
            world.Row(table, id, [(column, RightTable, Right), (Stamp, FamilyTable, FamilyA)]);
            rows.Add((table, id));
        }

        // A row on another right stays where it is.
        world.Row("sprk_event", OtherRow, [("sprk_regardingipright", RightTable, Guid.NewGuid()), (Stamp, FamilyTable, FamilyA)]);

        // The key-field change's one write: the family and its stamp together (IpKeyFieldChange; its own tests).
        WithRightIn(world, FamilyB);
        var report = await world.Restamper.AfterWriteAsync(RightTable, Right, ["sprk_familyid", Stamp]);

        report.Complete.Should().BeTrue();
        foreach (var (table, id) in rows)
        {
            world.Lookup(table, id, Stamp).Should().Be(FamilyB, $"the {table} on the moved right follows its family (FR-09)");
            world.PatchesTo(table, id).Should().ContainSingle().Which.Fields.Keys.Should().Equal([Stamp], "the cascade writes the stamp column and no other");
        }

        world.Lookup("sprk_event", OtherRow, Stamp).Should().Be(FamilyA);
    }

    [Fact]
    public void AWriteOfARightsFamily_IsOneTheRestamperCascades()
    {
        CoreAncestorRestamper.WriteCanMoveAStamp(RightTable, ["sprk_familyid"]).Should().BeTrue();
        CoreAncestorRestamper.WriteCanMoveAStamp(RightTable, ["sprk_FamilyId@odata.bind"]).Should().BeTrue();
        CoreAncestorRestamper.WriteCanMoveAStamp(RightTable, ["sprk_applicationnumber"]).Should().BeFalse();
    }

    // ── Fail closed ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARowOnARightWithNoFamily_IsRefused_NotWrittenUnstamped()
    {
        var world = World().Row(RightTable, Right);
        var row = new Entity("sprk_event", Row) { ["sprk_regardingipright"] = new EntityReference(RightTable, Right) };

        var plan = () => world.Restamper.PlanStampOfRowAsync("sprk_event", row, CancellationToken.None);

        (await plan.Should().ThrowAsync<CoreAncestorStampUnderivableException>(
            "a right always has a family: a row on one whose family cannot be read is refused, never written unstamped"))
            .Which.IsPermanent.Should().BeTrue();
    }

    [Fact]
    public async Task ARightOnATableWithoutTheStampColumn_IsRefused()
    {
        var world = World().WithoutColumn(RightTable, Stamp);
        var row = new Entity(RightTable, Right) { ["sprk_familyid"] = new EntityReference(FamilyTable, FamilyA) };

        var plan = () => world.Restamper.PlanStampOfRowAsync(RightTable, row, CancellationToken.None);

        await plan.Should().ThrowAsync<CoreAncestorStampUnderivableException>();
    }

    [Fact]
    public async Task ARowNamingItsFamilyAndARightOfThatFamily_TakesTheRightsFamily()
    {
        // Must-not-fire control for the refusal below: a row whose two families agree is stamped (the disagreeing case is the
        // one that proves the right's family is what is derived).
        var world = WithRightIn(World(), FamilyA);
        var row = new Entity("sprk_ipownership", Row)
        {
            ["sprk_rightid"] = new EntityReference(RightTable, Right),
            ["sprk_familyid"] = new EntityReference(FamilyTable, FamilyA),
        };

        var plan = await world.Restamper.PlanStampOfRowAsync("sprk_ipownership", row, CancellationToken.None);

        plan![Stamp].Should().BeOfType<EntityReference>().Which.Id.Should().Be(FamilyA);
    }

    [Fact]
    public async Task ARowNamingOneFamilyButARightOfAnother_IsRefused_NeverStampedEitherWay()
    {
        // Review pass 1 (F2): the create plan, the restamper and the owner must agree; a row that names two families is a
        // derivation error, refused before anything is written.
        var world = WithRightIn(World(), FamilyA);
        var row = new Entity("sprk_ipinventorlink", Row)
        {
            ["sprk_rightid"] = new EntityReference(RightTable, Right),
            ["sprk_familyid"] = new EntityReference(FamilyTable, FamilyB),
        };

        var plan = () => world.Restamper.PlanStampOfRowAsync("sprk_ipinventorlink", row, CancellationToken.None);

        (await plan.Should().ThrowAsync<CoreAncestorStampUnderivableException>()).Which.IsPermanent.Should().BeTrue();
    }
    // ── The access guard: no family access, no right access ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ARightUnderASecureFamily_IsOwnedByTheSecureTeam_NeverByTheCallerOrItsUnit()
    {
        var directory = OwnershipDirectory.Standard()
            .WithRecord(FamilyTable, FamilyA, OwnershipDirectory.SecureBu, isSecure: true, owningTeam: OwnershipDirectory.SecureNamedTeam);

        var owner = await directory.Resolver().ResolveOwnerAsync(RightUnder(FamilyA), CancellationToken.None);

        owner.IsOwned.Should().BeTrue(owner.Reason);
        owner.OwningTeamId.Should().Be(OwnershipDirectory.SecureNamedTeam,
            "a user who cannot reach the secure family's team cannot read its rights (the family is a secure root)");
    }

    [Fact]
    public async Task ARightUnderAnOrdinaryFamily_IsOwnedByTheIpOwnerTeamOfTheFamilysUnit_NotTheCallersOrTheDefaultTeam()
    {
        // The caller sits in the general unit; the family in the child unit.
        // Task 038a: a non-secure IP row is owned by the IP owner team of its record-first unit, never that unit's default team.
        var directory = OwnershipDirectory.Standard().WithIpOwnerTeams()
            .WithRecord(FamilyTable, FamilyA, OwnershipDirectory.ChildBu, isSecure: false, owningTeam: OwnershipDirectory.IpOwnerTeam);

        var owner = await directory.Resolver().ResolveOwnerAsync(RightUnder(FamilyA), CancellationToken.None);

        owner.OwningTeamId.Should().Be(OwnershipDirectory.IpOwnerTeam,
            "task 038a, I-6: a child of an ordinary IP family is owned by the IP owner team of that family's unit; the caller's unit would show it to the wrong users, and the unit's default team holds no IP privilege");
    }

    [Theory]
    [InlineData("sprk_ipinventorlink")]
    [InlineData("sprk_iprenewal")]
    public async Task ARowOnARightUnderASecureFamily_IsOwnedByTheSecureTeam(string table)
    {
        var directory = OwnershipDirectory.Standard()
            .WithRecord(FamilyTable, FamilyA, OwnershipDirectory.SecureBu, isSecure: true, owningTeam: OwnershipDirectory.SecureNamedTeam)
            .WithRecord(RightTable, Right, OwnershipDirectory.SecureBu, owningTeam: OwnershipDirectory.SecureNamedTeam, extra: new()
            {
                ["sprk_familyid"] = new EntityReference(FamilyTable, FamilyA),
                [Stamp] = new EntityReference(FamilyTable, FamilyA),
            });

        var owner = await directory.Resolver().ResolveOwnerAsync(
            RecordOwnershipContext.ForRow(table,
                // The right alone (no family stamp passed): the right must itself be an ownership parent (review pass 1, F3).
                [KeyValuePair.Create("sprk_rightid", (RecordOwnershipParent?)new RecordOwnershipParent(RightTable, Right))],
                callerObjectId: OwnershipDirectory.CallerOid, callerSystemUserId: OwnershipDirectory.CallerUserId),
            CancellationToken.None);

        owner.OwningTeamId.Should().Be(OwnershipDirectory.SecureNamedTeam);
    }

    [Theory]
    [InlineData("sprk_ipownership")]
    [InlineData("sprk_iprenewal")]
    public async Task ARowOnARightUnderAnOrdinaryFamily_IsOwnedByTheIpOwnerTeamOfTheRightsUnit_ThroughTheRightAlone(string table)
    {
        var directory = OwnershipDirectory.Standard().WithIpOwnerTeams()
            .WithRecord(FamilyTable, FamilyA, OwnershipDirectory.ChildBu, isSecure: false, owningTeam: OwnershipDirectory.IpOwnerTeam)
            .WithRecord(RightTable, Right, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.IpOwnerTeam, extra: new()
            {
                ["sprk_familyid"] = new EntityReference(FamilyTable, FamilyA),
                [Stamp] = new EntityReference(FamilyTable, FamilyA),
            });

        var owner = await directory.Resolver().ResolveOwnerAsync(
            RecordOwnershipContext.ForRow(table,
                [KeyValuePair.Create("sprk_rightid", (RecordOwnershipParent?)new RecordOwnershipParent(RightTable, Right))],
                callerObjectId: OwnershipDirectory.CallerOid, callerSystemUserId: OwnershipDirectory.CallerUserId),
            CancellationToken.None);

        owner.OwningTeamId.Should().Be(OwnershipDirectory.IpOwnerTeam, "task 038a: the IP owner team of the right's unit, never the caller's or the unit's default team");
    }
    /// <summary>
    /// spaarke-ip-module-r1 task 051 (uac-r2 K2): a design item's representation document is a citation. An item under an ordinary
    /// right that cites a Secure document is owned like its right (the right's unit team), never by the Secure Record Owners team the
    /// document is held by. Fails (the Secure team owns the item) if the lookup is left out of the citation list.
    /// </summary>
    [Fact]
    public async Task ADesignItemUnderAnOrdinaryRight_CitingASecureDocument_IsOwnedLikeItsRight_NotBySecureRecordOwners()
    {
        var secureDocument = Guid.Parse("a0510000-0000-4000-8000-0000000000d1");
        var directory = OwnershipDirectory.Standard().WithIpOwnerTeams()
            .WithRecord(FamilyTable, FamilyA, OwnershipDirectory.ChildBu, isSecure: false, owningTeam: OwnershipDirectory.IpOwnerTeam)
            .WithRecord(RightTable, Right, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.IpOwnerTeam, extra: new()
            {
                ["sprk_familyid"] = new EntityReference(FamilyTable, FamilyA),
                [Stamp] = new EntityReference(FamilyTable, FamilyA),
            })
            .WithRecord("sprk_document", secureDocument, OwnershipDirectory.SecureBu, isSecure: true, owningTeam: OwnershipDirectory.SecureNamedTeam);

        var owner = await directory.Resolver().ResolveOwnerAsync(
            RecordOwnershipContext.ForRow("sprk_ipdesignitem",
            [
                KeyValuePair.Create("sprk_rightid", (RecordOwnershipParent?)new RecordOwnershipParent(RightTable, Right)),
                KeyValuePair.Create("sprk_representationdocumentid", (RecordOwnershipParent?)new RecordOwnershipParent("sprk_document", secureDocument)),
            ],
            callerObjectId: OwnershipDirectory.CallerOid, callerSystemUserId: OwnershipDirectory.CallerUserId),
            CancellationToken.None);

        owner.OwningTeamId.Should().Be(OwnershipDirectory.IpOwnerTeam, "the IP owner team of the right's unit (task 038a); the cited document does not decide the item's owner");
    }

    /// <summary>
    /// spaarke-ip-module-r1 task 051 (uac-r2 K5): the other side of the citation. A design item under a SECURE right that cites an
    /// ORDINARY document is owned by the right's secure team, as its right is; the document (a citation, never a parent) does not
    /// pull the item to the document's unit.
    /// </summary>
    [Fact]
    public async Task ADesignItemUnderASecureRight_CitingAnOrdinaryDocument_IsOwnedBySecureTeam_LikeItsRight()
    {
        var ordinaryDocument = Guid.Parse("a0510000-0000-4000-8000-0000000000d2");
        var directory = OwnershipDirectory.Standard()
            .WithRecord(FamilyTable, FamilyA, OwnershipDirectory.SecureBu, isSecure: true, owningTeam: OwnershipDirectory.SecureNamedTeam)
            .WithRecord(RightTable, Right, OwnershipDirectory.SecureBu, owningTeam: OwnershipDirectory.SecureNamedTeam, extra: new()
            {
                ["sprk_familyid"] = new EntityReference(FamilyTable, FamilyA),
                [Stamp] = new EntityReference(FamilyTable, FamilyA),
            })
            .WithRecord("sprk_document", ordinaryDocument, OwnershipDirectory.ChildBu, isSecure: false, owningTeam: OwnershipDirectory.ChildTeam);

        var owner = await directory.Resolver().ResolveOwnerAsync(
            RecordOwnershipContext.ForRow("sprk_ipdesignitem",
            [
                KeyValuePair.Create("sprk_rightid", (RecordOwnershipParent?)new RecordOwnershipParent(RightTable, Right)),
                KeyValuePair.Create("sprk_representationdocumentid", (RecordOwnershipParent?)new RecordOwnershipParent("sprk_document", ordinaryDocument)),
            ],
            callerObjectId: OwnershipDirectory.CallerOid, callerSystemUserId: OwnershipDirectory.CallerUserId),
            CancellationToken.None);

        owner.OwningTeamId.Should().Be(OwnershipDirectory.SecureNamedTeam, "the right's secure team; the ordinary document does not decide the item's owner");
    }
    private static RecordOwnershipContext RightUnder(Guid family) =>
        RecordOwnershipContext.ForRow(RightTable,
            [KeyValuePair.Create("sprk_familyid", (RecordOwnershipParent?)new RecordOwnershipParent(FamilyTable, family)),
             KeyValuePair.Create(Stamp, (RecordOwnershipParent?)new RecordOwnershipParent(FamilyTable, family))],
            callerObjectId: OwnershipDirectory.CallerOid, callerSystemUserId: OwnershipDirectory.CallerUserId);
}
