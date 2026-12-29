using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.Regression.Issue4817AccessWorld;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #4817, rule 1: a request that composes one root type answers for that type exactly as a request that composes all three, through the
/// REAL evaluator (<see cref="Issue4817AccessWorld"/>), and makes only the reads that type needs. Each composition runs in its own world
/// and its own request. In every case the rule under test acts on one record while an otherwise identical record keeps its access.
/// </summary>
[Trait("category", "external-access")]
public sealed class Issue4817_RealEvaluatorTests
{
    private static readonly ExternalGrantRootType[] Types = Enum.GetValues<ExternalGrantRootType>();

    /// <summary>The same user with <c>ExternalAccess:ImpersonatedRootSets:Enabled</c> off, its default: the membership walk decides its own records.</summary>
    private const string LicensedUserOff = "licensed user" + SettingOff;

    private static readonly string[] Callers = { "licensed user", LicensedUserOff, "contact", "partner" };

    /// <summary>What every grant row gives.</summary>
    private static readonly AccessRights Granted = ExternalAccessLevels.ToAccessRights(ExternalAccessLevel.FullAccess);

    /// <summary>What the membership walk gives on an open record (setting off).</summary>
    private const AccessRights Membership = AccessRights.Read | AccessRights.Write | AccessRights.Create;

    private static readonly Guid OtherRecordFirm = Id(0xf3);

    /// <summary>The record that keeps its access.</summary>
    private static Guid Kept(string entity) => Id(entity switch { Project => 0xa1, Matter => 0xb1, _ => 0xd1 });

    /// <summary>The record the rule under test acts on.</summary>
    private static Guid Judged(string entity) => Id(entity switch { Project => 0xa2, Matter => 0xb2, _ => 0xd2 });

    private static string EntityOf(ExternalGrantRootType type) => ExternalGrantRoot.LogicalNameFor(type);

    private static readonly string[] Entities = { Project, Matter, WorkAssignment };

    // ── the cases ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The kept and the judged record of each type, filed alike: the kept ones under the kept matter, the judged ones under the judged
    /// matter. Both are the licensed user's own in Dataverse, and both are granted to the contact, or to its organization.
    /// </summary>
    private static Issue4817AccessWorld World(
        bool grantJudged = true, bool throughOrganization = false, bool secureMatter = false, int permission = Open, Guid? judgedFirm = null,
        bool standing = true, bool onlyTheMatterNamesIt = false)
    {
        var world = new Issue4817AccessWorld();
        foreach (var entity in Entities)
        {
            Guid? Parent(Guid matter) => entity == Matter ? null : matter;
            world.Root(entity, Kept(entity), matter: Parent(Kept(Matter)));
            world.Root(entity, Judged(entity), secure: secureMatter && entity == Matter, permission: permission,
                firm: onlyTheMatterNamesIt && entity != Matter ? null : judgedFirm,
                matter: Parent(Judged(Matter)));

            Guid? grantee = throughOrganization ? null : Contact;
            world.Grant(entity, Kept(entity), grantee);
            if (grantJudged)
                world.Grant(entity, Judged(entity), grantee);

            foreach (var id in new[] { Kept(entity), Judged(entity) })
            {
                world.OwnRecords.Add((entity, id));
                if (standing)
                    world.StandingRecords.Add((entity, id));
            }
        }

        if (standing)
            world.Stand("contact", Contact, ExternalAccessLevel.Collaborate);
        return world;
    }

    private static Issue4817AccessWorld With(Issue4817AccessWorld world, Action<string> eachType)
    {
        foreach (var entity in Entities)
            eachType(entity);
        return world;
    }

    /// <summary>
    /// Each case's world, and what is left on the judged record for a licensed user: its own right, or nothing. With the setting off the own
    /// right is the membership term's, and on a secure record what Dataverse confirms (Read).
    /// </summary>
    private static (Issue4817AccessWorld World, AccessRights LicensedUserKeeps, AccessRights KeepsWithTheSettingOff) Case(string name)
    {
        Issue4817AccessWorld world;
        switch (name)
        {
            case "a revoked grant":
                world = World(grantJudged: false, standing: false);
                return (With(world, e => world.Grant(e, Judged(e), Contact, state: 1)), AccessRights.Read, Membership);
            case "an expired grant":
                world = World(grantJudged: false, standing: false);
                return (With(world, e => world.Grant(e, Judged(e), Contact, expires: "2001-01-01")), AccessRights.Read, Membership);
            case "a no-access entry for the contact":
                world = World();
                return (With(world, e => world.NoAccess(contact: Contact, record: Judged(e))), AccessRights.Read, Membership);
            case "a no-access entry for the contact's organization":
                world = World();
                return (With(world, e => world.NoAccess(organization: Firm, record: Judged(e))), AccessRights.Read, Membership);
            case "a no-access entry for an organization the record names":
                world = World(judgedFirm: OtherRecordFirm);
                world.NoAccess(contact: Contact, recordsOf: OtherRecordFirm);
                return (world, AccessRights.Read, Membership);
            case "a restricted record":
                return (World(permission: Restricted), AccessRights.Read, Membership);
            case "a secure matter above, held through the organization":
                return (World(throughOrganization: true, secureMatter: true), AccessRights.Read, AccessRights.Read);
            case "a no-access entry on the secure matter above":
                world = World(secureMatter: true, standing: false);
                world.NoAccess(contact: Contact, record: Judged(Matter));
                return (world, AccessRights.None, AccessRights.None);
            case "a no-access entry for an organization the secure matter above names":
                world = World(secureMatter: true, standing: false, judgedFirm: OtherRecordFirm, onlyTheMatterNamesIt: true);
                world.NoAccess(organization: Firm, recordsOf: OtherRecordFirm);
                return (world, AccessRights.None, AccessRights.None);
            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }
    }

    public static TheoryData<string, string, ExternalGrantRootType> Vetoes()
    {
        var data = new TheoryData<string, string, ExternalGrantRootType>();
        foreach (var name in new[]
                 {
                     "a revoked grant", "an expired grant", "a no-access entry for the contact",
                     "a no-access entry for the contact's organization", "a no-access entry for an organization the record names",
                     "a restricted record", "a secure matter above, held through the organization",
                     "a no-access entry on the secure matter above",
                     "a no-access entry for an organization the secure matter above names",
                 })
            foreach (var caller in Callers)
                foreach (var type in Types)
                    data.Add(name, caller, type);
        return data;
    }

    [Theory]
    [MemberData(nameof(Vetoes))]
    public async Task OneType_AnswersAsItDoesOverAllThree_WhenAVetoActs(string name, string caller, ExternalGrantRootType type)
    {
        var all = await Case(name).World.ComposeAsync(caller, types: null);
        var one = await Case(name).World.ComposeAsync(caller, ExternalRootTypes.Of(type));

        SameAnswer(one, all, type);

        // The rule acts: the judged record lost what the kept one has, in the full composition and in the narrow one.
        var entity = EntityOf(type);
        var (_, keeps, keepsWithTheSettingOff) = Case(name);
        var left = caller switch { "licensed user" => keeps, LicensedUserOff => keepsWithTheSettingOff, _ => AccessRights.None };
        foreach (var composed in new[] { all, one })
        {
            composed.Principal.RightsOn(type, Kept(entity)).Should().Be(Granted, "the kept record keeps its grant");
            composed.Principal.RightsOn(type, Judged(entity)).Should().Be(left);
            composed.SetFor(entity)!.Rights.ContainsKey(Judged(entity)).Should().Be(left != AccessRights.None);
        }
    }

    /// <summary>A project files a work assignment as a matter does: the secure project, not a matter, judges it.</summary>
    [Theory]
    [InlineData("licensed user")]
    [InlineData(LicensedUserOff)]
    [InlineData("contact")]
    [InlineData("partner")]
    public async Task AWorkAssignmentUnderASecureProject_AnswersAsItDoesOverAllThree(string caller)
    {
        static Issue4817AccessWorld New()
        {
            var world = new Issue4817AccessWorld();
            world.Root(Project, Kept(Project));
            world.Root(Project, Judged(Project), secure: true);
            foreach (var (id, project) in new[] { (Kept(WorkAssignment), Kept(Project)), (Judged(WorkAssignment), Judged(Project)) })
            {
                world.Root(WorkAssignment, id, project: project);
                world.Grant(WorkAssignment, id, contact: null);
                world.OwnRecords.Add((WorkAssignment, id));
            }

            return world;
        }

        var type = ExternalGrantRootType.WorkAssignment;
        var all = await New().ComposeAsync(caller, types: null);
        var one = await New().ComposeAsync(caller, ExternalRootTypes.Of(type));

        SameAnswer(one, all, type);
        one.Principal.RightsOn(type, Kept(WorkAssignment)).Should().Be(Granted);
        one.Principal.RightsOn(type, Judged(WorkAssignment)).Should().Be(caller.StartsWith("licensed user") ? AccessRights.Read : AccessRights.None);
    }

    /// <summary>
    /// The rules only the membership walk has (setting off), on a secure matter and what is filed under it: a record reached through a lookup
    /// is kept only when Dataverse confirms Read, one the user owns is kept as it is, and a user flagged external keeps no restricted record.
    /// </summary>
    [Theory]
    [InlineData("refused by Dataverse", AccessRights.None)]
    [InlineData("confirmed by Dataverse", AccessRights.Read)]
    [InlineData("owned", Membership)]
    [InlineData("restricted, for a user flagged external", AccessRights.None)]
    public async Task OneType_AnswersAsItDoesOverAllThree_ForAUsersOwnRecords_WithTheSettingOff(string name, AccessRights left)
    {
        Issue4817AccessWorld New()
        {
            var restricted = name.StartsWith("restricted");
            var world = World(throughOrganization: true, secureMatter: !restricted, permission: restricted ? Restricted : Open);
            world.ExternalUser = restricted;
            foreach (var entity in Entities)
            {
                if (name.StartsWith("refused"))
                    world.RefusedRecords.Add((entity, Judged(entity)));
                if (name == "owned")
                    world.OwnedRecords.Add((entity, Judged(entity)));
            }

            return world;
        }

        foreach (var type in Types)
        {
            var all = await New().ComposeAsync(LicensedUserOff, types: null);
            var one = await New().ComposeAsync(LicensedUserOff, ExternalRootTypes.Of(type));

            SameAnswer(one, all, type);
            foreach (var composed in new[] { all, one })
            {
                composed.Principal.RightsOn(type, Kept(EntityOf(type))).Should().Be(Granted);
                composed.Principal.RightsOn(type, Judged(EntityOf(type))).Should().Be(left, $"{type}, {name}");
            }
        }
    }

    // ── a licensed user with a separate linked home contact ──────────────────────────────────────────────────────────

    private static Issue4817AccessWorld LinkedWorld()
    {
        var world = new Issue4817AccessWorld();
        foreach (var entity in Entities)
        {
            world.Root(entity, Kept(entity));
            world.Root(entity, Judged(entity));
            world.Root(entity, Own(entity));
            world.Grant(entity, Kept(entity), LinkedContact);
            world.Grant(entity, Judged(entity), LinkedContact);
            world.NoAccess(contact: LinkedContact, record: Judged(entity));
            world.OwnRecords.Add((entity, Own(entity)));
        }

        return world;
    }

    private static Guid Own(string entity) => Id(entity switch { Project => 0xa3, Matter => 0xb3, _ => 0xd3 });

    [Theory]
    [InlineData("", ExternalGrantRootType.Project)]
    [InlineData("", ExternalGrantRootType.Matter)]
    [InlineData("", ExternalGrantRootType.WorkAssignment)]
    [InlineData(SettingOff, ExternalGrantRootType.Project)]
    [InlineData(SettingOff, ExternalGrantRootType.Matter)]
    [InlineData(SettingOff, ExternalGrantRootType.WorkAssignment)]
    public async Task OneType_AnswersAsItDoesOverAllThree_ForWhatALinkedContactsGrantsOpen(string setting, ExternalGrantRootType type)
    {
        var entity = EntityOf(type);
        var all = await LinkedWorld().ComposeAsync("linked user" + setting, types: null);
        var one = await LinkedWorld().ComposeAsync("linked user" + setting, ExternalRootTypes.Of(type));

        SameAnswer(one, all, type);
        all.Principal.LinkedContactOnlyRights.Should().HaveCount(3, "the linked contact opens one record of each type");
        one.Principal.LinkedContactOnlyRights.Should().Equal(
            new Dictionary<(ExternalGrantRootType, Guid), AccessRights> { [(type, Kept(entity))] = Granted });
        one.SetFor(entity)!.Rights.Should().BeEquivalentTo(
            new Dictionary<Guid, AccessRights> { [Kept(entity)] = Granted, [Own(entity)] = setting == SettingOff ? Membership : AccessRights.Read });

        // Without the link the same user holds only its own record.
        var unlinked = await LinkedWorld().ComposeAsync("licensed user" + setting, ExternalRootTypes.Of(type));
        unlinked.SetFor(entity)!.RecordIds.Should().Equal(Own(entity));
        unlinked.Principal.LinkedContactOnlyRights.Should().BeEmpty();
    }

    // ── a capped set ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A partner has no term that can be capped: only grants open its records.</summary>
    public static TheoryData<string, ExternalGrantRootType, ExternalGrantRootType> CappedSets()
    {
        var data = new TheoryData<string, ExternalGrantRootType, ExternalGrantRootType>();
        foreach (var caller in new[] { "licensed user", LicensedUserOff, "contact" })
            foreach (var capped in Types)
                foreach (var type in Types)
                    data.Add(caller, capped, type);
        return data;
    }

    [Theory]
    [MemberData(nameof(CappedSets))]
    public async Task OneType_AnswersAsItDoesOverAllThree_WhenOneSetIsCapped(
        string caller, ExternalGrantRootType capped, ExternalGrantRootType type)
    {
        Issue4817AccessWorld New()
        {
            var world = World();
            world.CappedEntity = EntityOf(capped);
            return world;
        }

        var all = await New().ComposeAsync(caller, types: null);
        var one = await New().ComposeAsync(caller, ExternalRootTypes.Of(type));

        SameAnswer(one, all, type);
        one.SetFor(EntityOf(type))!.RecordIds.Should().BeEquivalentTo(new[] { Kept(EntityOf(type)), Judged(EntityOf(type)) });
        all.Principal.IsRootSetTruncated(capped).Should().BeTrue();
        one.Principal.IsRootSetTruncated(type).Should().Be(type == capped, "only the capped type is marked");
    }

    // ── what "the same answer" is ────────────────────────────────────────────────────────────────────────────────────

    private static void SameAnswer(ContactPrincipalComposition one, ContactPrincipalComposition all, ExternalGrantRootType type)
    {
        all.Principal.ComposedRootTypes.Should().BeEquivalentTo(Types);
        one.Principal.ComposedRootTypes.Should().Equal(type);

        var (narrow, full) = (one.SetFor(EntityOf(type))!, all.SetFor(EntityOf(type))!);
        narrow.Rights.Should().BeEquivalentTo(full.Rights);
        narrow.RecordIds.Should().BeEquivalentTo(full.RecordIds);
        narrow.LinkedContactRecordIds.Should().BeEquivalentTo(full.LinkedContactRecordIds);
        narrow.LinkedContactOnlyRights.Should().BeEquivalentTo(full.LinkedContactOnlyRights);
        narrow.Capped.Should().Be(full.Capped);
        narrow.CapLimit.Should().Be(full.CapLimit);
        narrow.Sources.Should().Be(full.Sources);

        one.Principal.LinkedContactOnlyRights.Should().BeEquivalentTo(
            all.Principal.LinkedContactOnlyRights.Where(kv => kv.Key.RootType == type).ToDictionary(kv => kv.Key, kv => kv.Value));
        one.Principal.IsRootSetTruncated(type).Should().Be(all.Principal.IsRootSetTruncated(type));
        foreach (var id in full.RecordIds.Append(Kept(EntityOf(type))).Append(Judged(EntityOf(type))).Append(Own(EntityOf(type))))
            one.Principal.RightsOn(type, id).Should().Be(all.Principal.RightsOn(type, id));
    }

    // ── how many calls ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The calls of one request, per caller kind and statement: "cold" is the first request, "warm" the second one of the same caller, whose
    /// grant set, own-record sets and (setting off) confirmed rights, the only cached answers, are already cached. Two records of each type: one
    /// matter is secure, and one project and one work assignment are filed under it; the contact belongs to one organization and holds a
    /// standing grant. A call is one request at the Web API, the SDK, the identity store or the impersonated read; the membership resolver and
    /// the internal/external lookup count one per call of them.
    /// </summary>
    public static TheoryData<string, string, int, int> Counts() => new()
    {
        { "licensed user", "none", 0, 0 },
        { "licensed user", "P", 18, 14 },
        { "licensed user", "M", 14, 10 },
        { "licensed user", "W", 17, 13 },
        { "licensed user", "PMW", 29, 23 },
        { LicensedUserOff, "none", 0, 0 },
        { LicensedUserOff, "P", 20, 16 },
        { LicensedUserOff, "M", 16, 12 },
        { LicensedUserOff, "W", 19, 15 },
        { LicensedUserOff, "PMW", 35, 29 },
        { "contact", "none", 0, 0 },
        { "contact", "P", 17, 14 },
        { "contact", "M", 13, 10 },
        { "contact", "W", 16, 13 },
        { "contact", "PMW", 26, 23 },
        { "partner", "none", 0, 0 },
        { "partner", "P", 14, 11 },
        { "partner", "M", 10, 7 },
        { "partner", "W", 13, 10 },
        { "partner", "PMW", 21, 18 },
    };

    [Theory]
    [MemberData(nameof(Counts))]
    public async Task ARequest_MakesOnlyTheCallsItsRootTypesNeed(string caller, string types, int cold, int warm)
    {
        var statement = types == "none"
            ? ExternalRootTypes.None
            : ExternalRootTypes.Of(Types.Where(t => types.Contains(t.ToString()[0])).ToArray());
        var world = World(secureMatter: true);

        await world.ComposeAsync(caller, statement);
        var (first, firstTable) = (world.Profile.Count(CallBoundary.Dataverse), world.Profile.Table());
        world.Profile.Clear();
        await world.ComposeAsync(caller, statement);
        var (second, secondTable) = (world.Profile.Count(CallBoundary.Dataverse), world.Profile.Table());

        (first, second).Should().Be((cold, warm), $"\ncold\n{firstTable}\nwarm\n{secondTable}");
    }
}
