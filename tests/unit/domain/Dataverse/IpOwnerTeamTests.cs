// spaarke-ip-module-r1 task 038 (uac-r2 ruling 2026-12-11; design notes/task-038-design.md §2, §2a option C, §4, §7): a non-secure
// IP row's owner is the memberless IP owner team of its record-first business unit, never that unit's default team (which holds
// no IP privilege, so Dataverse refuses it as the owner). A walled family's rows keep Secure Record Owners. FAIL CLOSED with
// record_owner_ip_owner_team_unresolved: no team in the answer unit, a team with a member or ambiguous, an answer outside the
// subtree of the unit holding "Spaarke IP Users", the root, a chain that cannot be read. The REAL resolver over the shared
// ownership directory.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using FakeDirectory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

[Trait("status", "task-038-ip-module-r1")]
public class IpOwnerTeamTests
{
    private static readonly Guid GeneralBu = FakeDirectory.GeneralBu;   // the root
    private static readonly Guid TopBu = FakeDirectory.ChildBu;         // the customer top unit holding "Spaarke IP Users"
    private static readonly Guid SubBu = FakeDirectory.CustomerChildBu; // a unit below it
    private static readonly Guid SecureBu = FakeDirectory.SecureBu;
    private static readonly Guid TopDefaultTeam = FakeDirectory.ChildTeam;
    private static readonly Guid SubDefaultTeam = FakeDirectory.CustomerChildTeam;
    private static readonly Guid SecureNamedTeam = FakeDirectory.SecureNamedTeam;
    private static readonly Guid RestrictedTeam = FakeDirectory.RestrictedContentTeam;

    private static readonly Guid IpTeam = Guid.Parse("0e5c0038-0000-4038-8038-0000000000a1");
    private static readonly Guid SubIpTeam = Guid.Parse("0e5c0038-0000-4038-8038-0000000000a2");
    private static readonly Guid MembersTeam = Guid.Parse("0e5c0038-0000-4038-8038-0000000000a3");
    private static readonly Guid SiblingBu = Guid.Parse("0e5c0038-0000-4038-8038-0000000000b1");
    private static readonly Guid SiblingDefaultTeam = Guid.Parse("0e5c0038-0000-4038-8038-0000000000b2");
    private static readonly Guid SiblingIpTeam = Guid.Parse("0e5c0038-0000-4038-8038-0000000000b3");

    private static readonly Guid Family = Guid.Parse("0e5c0038-0000-4038-8038-0000000000f1");
    private static readonly Guid SubFamily = Guid.Parse("0e5c0038-0000-4038-8038-0000000000f2");
    private static readonly Guid SecureFamily = Guid.Parse("0e5c0038-0000-4038-8038-0000000000f3");
    private static readonly Guid SiblingFamily = Guid.Parse("0e5c0038-0000-4038-8038-0000000000f4");
    private static readonly Guid Right = Guid.Parse("0e5c0038-0000-4038-8038-0000000000f5");
    private static readonly Guid OtherFamily = Guid.Parse("0e5c0038-0000-4038-8038-0000000000f6");

    private static readonly Guid TopUser = Guid.Parse("0e5c0038-0000-4038-8038-0000000000e1");
    private static readonly Guid TopUserOid = Guid.Parse("0e5c0038-0000-4038-8038-0000000000e2");
    private static readonly Guid SubUser = Guid.Parse("0e5c0038-0000-4038-8038-0000000000e3");
    private static readonly Guid SubUserOid = Guid.Parse("0e5c0038-0000-4038-8038-0000000000e4");

    /// <summary>The ten IP tables of design §1.</summary>
    public static readonly string[] AllIpTables =
    [
        "sprk_ipfamily", "sprk_ipright", "sprk_iprightlink", "sprk_ipinventor", "sprk_ipinventorlink", "sprk_ipownership",
        "sprk_iptrademarkclass", "sprk_ipdesignitem", "sprk_iprenewal", "sprk_ipwizardrun",
    ];

    /// <summary>The IP tables filed under a family (SecureChildLineage children, each with the family stamp).</summary>
    private static readonly HashSet<string> FamilyChildren = new(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_ipright", "sprk_iprightlink", "sprk_ipinventorlink", "sprk_ipownership", "sprk_iptrademarkclass",
        "sprk_ipdesignitem", "sprk_iprenewal",
    };

    public static TheoryData<string> Tables()
    {
        var data = new TheoryData<string>();
        foreach (var t in AllIpTables) data.Add(t);
        return data;
    }

    /// <summary>The standard world plus: "Spaarke IP Users" and the IP owner team in the top unit (with an Access-team decoy of
    /// the owner team's name inserted first), an IP owner team in the sub-unit, a sibling top unit with an IP owner team but no
    /// members' team, and families in each.</summary>
    private static FakeDirectory World(bool withIpTeam = true, bool withMembersTeam = true, bool withSubTeam = true)
    {
        var d = FakeDirectory.Standard()
            .WithTeam(Guid.NewGuid(), TopBu, isDefault: false, teamType: 1, IpRecordOwnerTeam.DefaultOwnerTeamName)
            .WithBusinessUnit(SiblingBu, "Customer Two", parent: GeneralBu)
            .WithTeam(SiblingDefaultTeam, SiblingBu, isDefault: true, teamType: 0, "Customer Two")
            .WithTeam(SiblingIpTeam, SiblingBu, isDefault: false, teamType: 0, IpRecordOwnerTeam.DefaultOwnerTeamName)
            .WithUser(TopUser, TopUserOid, TopBu)
            .WithUser(SubUser, SubUserOid, SubBu)
            .WithRecord("sprk_ipfamily", Family, TopBu, isSecure: false, owningTeam: IpTeam)
            .WithRecord("sprk_ipfamily", OtherFamily, TopBu, isSecure: false, owningTeam: IpTeam)
            .WithRecord("sprk_ipfamily", SubFamily, SubBu, isSecure: false, owningTeam: SubIpTeam)
            .WithRecord("sprk_ipfamily", SecureFamily, SecureBu, isSecure: true, owningTeam: SecureNamedTeam)
            .WithRecord("sprk_ipfamily", SiblingFamily, SiblingBu, isSecure: false, owningTeam: SiblingIpTeam)
            .WithRecord("sprk_ipright", Right, TopBu, owningTeam: IpTeam,
                extra: new() { ["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family), ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", Family) });
        if (withMembersTeam)
            d.WithTeam(MembersTeam, TopBu, isDefault: false, teamType: 0, IpRecordOwnerTeam.DefaultMembersTeamName);
        if (withIpTeam)
            d.WithTeam(IpTeam, TopBu, isDefault: false, teamType: 0, IpRecordOwnerTeam.DefaultOwnerTeamName);
        if (withSubTeam)
            d.WithTeam(SubIpTeam, SubBu, isDefault: false, teamType: 0, IpRecordOwnerTeam.DefaultOwnerTeamName);
        return d;
    }

    private static Entity Row(string table, params (string Column, string Target, Guid Id)[] lookups)
    {
        var row = new Entity(table, Guid.NewGuid());
        foreach (var (column, target, id) in lookups)
            row[column] = new EntityReference(target, id);
        return row;
    }

    /// <summary>The create question for <paramref name="table"/>: a family child under <paramref name="family"/>; a family, an
    /// inventor or a run (no lineage parent here) by <paramref name="callerOid"/>.</summary>
    private static RecordOwnershipContext Create(string table, Guid family, Guid callerOid)
    {
        if (string.Equals(table, "sprk_ipright", StringComparison.OrdinalIgnoreCase))
            return RecordOwnershipContext.ForChild(Row(table, ("sprk_familyid", "sprk_ipfamily", family), ("sprk_regardingipfamily", "sprk_ipfamily", family)));
        if (FamilyChildren.Contains(table))
            return RecordOwnershipContext.ForChild(Row(table, ("sprk_regardingipfamily", "sprk_ipfamily", family)));
        return RecordOwnershipContext.ForChild(Row(table)) with { CallerObjectId = callerOid };
    }

    private static async Task<(RecordOwnerResolution Resolution, List<QueryExpression> DefaultTeamReads)> AskAsync(
        FakeDirectory directory, RecordOwnershipContext context)
    {
        var defaultReads = new List<QueryExpression>();
        directory.BeforeAnswer = q =>
        {
            if (q.EntityName == "team" && q.Criteria.Conditions.Any(c =>
                    c.AttributeName == "isdefault" && c.Values.Count == 1 && c.Values[0] is true))
                defaultReads.Add(q);
        };
        var resolution = await directory.Resolver().ResolveOwnerAsync(context, CancellationToken.None);
        return (resolution, defaultReads);
    }

    // ── The set ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheIpSet_IsTheTenTables_CaseInsensitiveAndTrimmed_AndDisjoint()
    {
        RecordOwnershipResolver.IpOwnerTables.Should().BeEquivalentTo(AllIpTables);
        RecordOwnershipResolver.IsIpOwnerTable(" SPRK_IpRight ").Should().BeTrue("K5: ReparentAsync passes the table as given");
        RecordOwnershipResolver.IsIpOwnerTable("sprk_ipstage_ref").Should().BeFalse("a reference table is organisation-owned");
        RecordOwnershipResolver.IsIpOwnerTable(null).Should().BeFalse();
        RecordOwnershipResolver.IpOwnerTables.Intersect(RecordOwnershipResolver.RestrictedContentTables, StringComparer.OrdinalIgnoreCase).Should().BeEmpty();
    }

    // ── N1 / F4: the IP owner team, never the default team ───────────────────────────────────────────────────────────

    [Theory(DisplayName = "N1 + F4 (a, b, d): a non-secure IP create is owned by the IP owner team of its unit, and no default team is read")]
    [MemberData(nameof(Tables))]
    public async Task ANonSecureIpCreate_IsOwnedByTheIpOwnerTeam_AndNeverReadsADefaultTeam(string table)
    {
        var (resolution, defaultReads) = await AskAsync(World(), Create(table, Family, TopUserOid));

        resolution.IsOwned.Should().BeTrue(resolution.Reason);
        resolution.OwningTeamId.Should().Be(IpTeam);
        resolution.OwningTeamId.Should().NotBe(TopDefaultTeam);
        resolution.IsSecureOwner.Should().BeFalse();
        resolution.InPlaceOfDefaultTeamId.Should().BeNull("the IP rule never reads, so never replaces, a default team");
        defaultReads.Should().BeEmpty("F4: no isdefault = true team query on a non-secure IP path");
    }

    [Theory(DisplayName = "N1 (option C): a sub-unit family's rows and a sub-unit user's family take the IP owner team OF THAT UNIT")]
    [MemberData(nameof(Tables))]
    public async Task ASubUnitIpCreate_IsOwnedByTheSubUnitsIpOwnerTeam(string table)
    {
        var (resolution, defaultReads) = await AskAsync(World(), Create(table, SubFamily, SubUserOid));

        resolution.OwningTeamId.Should().Be(SubIpTeam, "the record-first unit itself, never a walk up to the top unit");
        defaultReads.Should().BeEmpty();
    }

    // ── F1 / F2: fail closed ─────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "F1 must fire: no IP owner team in the answer unit refuses with the IP code, never the default team")]
    [MemberData(nameof(Tables))]
    public async Task NoIpOwnerTeam_Refuses(string table)
    {
        var (resolution, defaultReads) = await AskAsync(World(withIpTeam: false), Create(table, Family, TopUserOid));

        resolution.IsRefused.Should().BeTrue();
        resolution.RefusalCode.Should().Be(RecordOwnerRefusal.IpOwnerTeamUnresolved);
        resolution.OwningTeamId.Should().BeNull();
        defaultReads.Should().BeEmpty();
    }

    [Theory(DisplayName = "F1 must fire: an answer in a unit below the IP top unit with no team (R1, Q6) refuses")]
    [MemberData(nameof(Tables))]
    public async Task ASubUnitWithoutATeam_Refuses(string table)
    {
        var (resolution, _) = await AskAsync(World(withSubTeam: false), Create(table, SubFamily, SubUserOid));

        resolution.RefusalCode.Should().Be(RecordOwnerRefusal.IpOwnerTeamUnresolved);
        resolution.Reason.Should().Contain("OwnerTeamNotFound");
    }

    [Theory(DisplayName = "F1 must fire: an answer in a sibling top unit that HAS an IP owner team but no members' team refuses")]
    [MemberData(nameof(Tables))]
    public async Task ASiblingTopUnitWithoutTheMembersTeam_Refuses(string table)
    {
        var directory = World().WithUser(Guid.NewGuid(), Guid.Parse("0e5c0038-0000-4038-8038-0000000000e9"), SiblingBu);
        var (resolution, _) = await AskAsync(directory, Create(table, SiblingFamily, Guid.Parse("0e5c0038-0000-4038-8038-0000000000e9")));

        resolution.RefusalCode.Should().Be(RecordOwnerRefusal.IpOwnerTeamUnresolved);
        resolution.Reason.Should().Contain(nameof(IpMembersTeamStatus.MembersTeamNotFound));
        resolution.OwningTeamId.Should().NotBe(SiblingIpTeam);
    }

    [Fact(DisplayName = "F2 must fire: a team with a member, two teams, a missing or ambiguous members' team, the root, an unreadable chain")]
    public async Task EachUnusableShape_Refuses()
    {
        async Task<RecordOwnerResolution> Ask(FakeDirectory d, Guid family) =>
            (await AskAsync(d, Create("sprk_ipright", family, TopUserOid))).Resolution;

        var member = await Ask(World().WithTeamMember(IpTeam, TopUser), Family);
        member.RefusalCode.Should().Be(RecordOwnerRefusal.IpOwnerTeamUnresolved);
        member.Reason.Should().Contain("OwnerTeamHasMembers");

        var two = await Ask(World().WithTeam(Guid.NewGuid(), TopBu, isDefault: false, teamType: 0, IpRecordOwnerTeam.DefaultOwnerTeamName), Family);
        two.Reason.Should().Contain("OwnerTeamAmbiguous");

        var noMembers = await Ask(World(withMembersTeam: false), Family);
        noMembers.Reason.Should().Contain(nameof(IpMembersTeamStatus.MembersTeamNotFound));

        var twoMembers = await Ask(World().WithTeam(Guid.NewGuid(), TopBu, isDefault: false, teamType: 0, IpRecordOwnerTeam.DefaultMembersTeamName), Family);
        twoMembers.Reason.Should().Contain(nameof(IpMembersTeamStatus.MembersTeamAmbiguous));

        var rootFamily = Guid.NewGuid();
        var root = await Ask(World().WithRecord("sprk_ipfamily", rootFamily, GeneralBu, isSecure: false, owningTeam: FakeDirectory.GeneralTeam), rootFamily);
        root.Reason.Should().Contain("AnswerIsRootBusinessUnit");

        var orphanBu = Guid.NewGuid();
        var orphanFamily = Guid.NewGuid();
        var orphan = await Ask(World().WithRecord("sprk_ipfamily", orphanFamily, orphanBu, isSecure: false), orphanFamily);
        orphan.Reason.Should().Contain("ParentChainUnreadable");

        foreach (var r in new[] { member, two, noMembers, twoMembers, root, orphan })
        {
            r.IsRefused.Should().BeTrue();
            r.RefusalCode.Should().Be(RecordOwnerRefusal.IpOwnerTeamUnresolved);
        }
    }

    // ── F3: walled family ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "F3: a walled family's child resolves to Secure Record Owners, never the IP owner team")]
    [InlineData("sprk_ipright")]
    [InlineData("sprk_iprightlink")]
    [InlineData("sprk_ipinventorlink")]
    [InlineData("sprk_ipownership")]
    [InlineData("sprk_iptrademarkclass")]
    [InlineData("sprk_ipdesignitem")]
    [InlineData("sprk_iprenewal")]
    public async Task AWalledFamilysChild_IsOwnedBySecureRecordOwners(string table)
    {
        var (resolution, _) = await AskAsync(World(), Create(table, SecureFamily, TopUserOid));

        resolution.OwningTeamId.Should().Be(SecureNamedTeam);
        resolution.IsSecureOwner.Should().BeTrue();
    }

    // ── The wizard run row (task 037b's writer shape, design §1) ────────────────────────────────────────────────────

    /// <summary>The run row exactly as <c>IpWizardRunWriter.StartRowAsync</c> asks about it: <c>ForChild(row)</c> over the family
    /// stamp (<c>sprk_regardingipfamily</c>) and the basis right (<c>sprk_basisrightid</c>, a citation), with the starter as
    /// RequestedBy only.</summary>
    private static RecordOwnershipContext RunRow(Guid family)
    {
        var row = Row("sprk_ipwizardrun", ("sprk_regardingipfamily", "sprk_ipfamily", family), ("sprk_basisrightid", "sprk_ipright", Right));
        return RecordOwnershipContext.ForChild(row) with { RequestedBy = RecordRequester.Of(TopUser) };
    }

    [Fact(DisplayName = "Run row (option C): a non-secure family's run is owned by the IP owner team of the family's unit, no default team read")]
    public async Task ARunRow_OfANonSecureFamily_IsOwnedByTheIpOwnerTeamOfTheFamilysUnit()
    {
        var (top, topDefaultReads) = await AskAsync(World(), RunRow(Family));
        top.IsOwned.Should().BeTrue(top.Reason);
        top.OwningTeamId.Should().Be(IpTeam);
        top.IsSecureOwner.Should().BeFalse();
        top.InPlaceOfDefaultTeamId.Should().BeNull();
        topDefaultReads.Should().BeEmpty();

        var (sub, _) = await AskAsync(World(), RunRow(SubFamily));
        sub.OwningTeamId.Should().Be(SubIpTeam, "the family's own unit, never the starter's or the top unit's");
    }

    [Fact(DisplayName = "Run row: a walled family's run is owned by Secure Record Owners")]
    public async Task ARunRow_OfAWalledFamily_IsOwnedBySecureRecordOwners()
    {
        var (resolution, _) = await AskAsync(World(), RunRow(SecureFamily));

        resolution.IsOwned.Should().BeTrue(resolution.Reason);
        resolution.OwningTeamId.Should().Be(SecureNamedTeam);
        resolution.IsSecureOwner.Should().BeTrue();
    }

    [Fact(DisplayName = "Run row must fire: no IP owner team in the family's unit refuses with the IP code, never the default team")]
    public async Task ARunRow_WithNoIpOwnerTeam_Refuses()
    {
        var (resolution, defaultReads) = await AskAsync(World(withIpTeam: false), RunRow(Family));

        resolution.IsOwned.Should().BeFalse("the run writer writes only an Owned answer");
        resolution.IsRefused.Should().BeTrue();
        resolution.RefusalCode.Should().Be(RecordOwnerRefusal.IpOwnerTeamUnresolved);
        resolution.OwningTeamId.Should().BeNull();
        defaultReads.Should().BeEmpty();
    }

    // ── N2 / N3: other tables unchanged ──────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "N3: a memo about a non-secure family (and one in a sub-unit) takes the default team of the family's own unit")]
    public async Task AMemoAboutAFamily_KeepsTheFamilysUnitsDefaultTeam()
    {
        var top = await AskAsync(World(), RecordOwnershipContext.ForChild(Row("sprk_memo", ("sprk_regardingipfamily", "sprk_ipfamily", Family))));
        var sub = await AskAsync(World(), RecordOwnershipContext.ForChild(Row("sprk_memo", ("sprk_regardingipfamily", "sprk_ipfamily", SubFamily))));

        top.Resolution.OwningTeamId.Should().Be(TopDefaultTeam);
        sub.Resolution.OwningTeamId.Should().Be(SubDefaultTeam, "option C: the family's own unit, never the top unit's default team");
    }

    [Fact(DisplayName = "N2: a restricted-content row keeps the restricted-content team")]
    public async Task ARestrictedContentRow_IsUnchanged()
    {
        var (resolution, _) = await AskAsync(World(), RecordOwnershipContext.ForChild(Row("sprk_policy")) with { CallerObjectId = TopUserOid });

        resolution.OwningTeamId.Should().Be(RestrictedTeam);
        resolution.InPlaceOfDefaultTeamId.Should().Be(TopDefaultTeam);
    }

    // ── F7: per-pass cache keys ──────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "F7 must fire: one pass, one unit holding both teams, one row of each kind in both orders — each row its own rule's team")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnePass_TheTwoRules_NeverShareATeam(bool ipFirst)
    {
        var directory = World();
        var cache = new RecordOwnerLookupCache();
        var ip = Create("sprk_ipright", Family, TopUserOid) with { LookupCache = cache };
        var restricted = RecordOwnershipContext.ForChild(Row("sprk_policy")) with { CallerObjectId = TopUserOid, LookupCache = cache };

        RecordOwnerResolution ipAnswer, restrictedAnswer;
        if (ipFirst)
        {
            ipAnswer = (await AskAsync(directory, ip)).Resolution;
            restrictedAnswer = (await AskAsync(directory, restricted)).Resolution;
        }
        else
        {
            restrictedAnswer = (await AskAsync(directory, restricted)).Resolution;
            ipAnswer = (await AskAsync(directory, ip)).Resolution;
        }

        ipAnswer.OwningTeamId.Should().Be(IpTeam);
        restrictedAnswer.OwningTeamId.Should().Be(RestrictedTeam);
        cache.RestrictedContentOwnerTeams.Select(t => t.OwnerTeamId).Should().NotContain(IpTeam,
            "IP outcomes stay out of the restricted-content report");
    }

    // ── F6 / F4 (h): ReparentAsync, any casing ───────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "F6 + F4 (h): a right's family move through ReparentAsync, the table in any casing, takes the IP rule")]
    [InlineData("sprk_ipright")]
    [InlineData("SPRK_IPRIGHT")]
    [InlineData(" sprk_ipright ")]
    public async Task ARightsFamilyMove_TakesTheIpRule_InAnyCasing(string table)
    {
        // The fake keys rows by the name as given (Dataverse reads names case-insensitively), so the right is seeded under it.
        var directory = World().WithRecord(table, Right, TopBu, owningTeam: IpTeam,
            extra: new() { ["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family), ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", Family) });
        var defaultReads = new List<QueryExpression>();
        directory.BeforeAnswer = q =>
        {
            if (q.EntityName == "team" && q.Criteria.Conditions.Any(c => c.AttributeName == "isdefault" && c.Values[0] is true))
                defaultReads.Add(q);
        };
        var request = new RecordReparent
        {
            EntityLogicalName = table,
            RecordId = Right,
            ParentChanges = new Dictionary<string, EntityReference?>
            {
                ["sprk_familyid"] = new EntityReference("sprk_ipfamily", SubFamily),
                ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", SubFamily),
            },
            CallerObjectId = TopUserOid,
        };

        var resolution = await directory.Resolver().ReparentAsync(
            request,
            _ =>
            {
                directory.Write(table, Right, new Dictionary<string, object?>
                {
                    ["sprk_familyid"] = new EntityReference("sprk_ipfamily", SubFamily),
                    ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", SubFamily),
                });
                return Task.CompletedTask;
            },
            CancellationToken.None);

        resolution.OwningTeamId.Should().Be(SubIpTeam, resolution.Reason);
        defaultReads.Should().BeEmpty();
    }
}
