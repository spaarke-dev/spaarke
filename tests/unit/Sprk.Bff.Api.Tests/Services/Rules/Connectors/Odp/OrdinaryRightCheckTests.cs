using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip.Reading;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.FeedWorld;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp.OdpWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 511: <see cref="OrdinaryRightCheck.OrdinaryAsync"/> for rights named by id: which are
/// ordinary in their whole chain of parents, which are read, and what a failed check does.
/// </summary>
public sealed class OrdinaryRightCheckTests
{
    private const string OtherNumber = "99000002";
    private const string ThirdNumber = "99000003";

    private static readonly Guid ThirdRight = Guid.Parse("50200000-0000-4000-8000-000000000003");
    private static readonly Guid Family = Guid.Parse("50200000-0000-4000-8000-0000000000f1");
    private static readonly Guid OwnFamily = Guid.Parse("50200000-0000-4000-8000-0000000000f2");
    private static readonly Guid Closed = Guid.Parse("50200000-0000-4000-8000-0000000000c1");

    private static OrdinaryRightCheck Check(OdpWorld world, bool hasSettings = true) => new(
        world.Rows.Mock.Object,
        new SecureChildShareSynchronizer(
            world.Rows.Mock.Object, Mock.Of<IDataverseRecordShareService>(MockBehavior.Strict), null!,
            hasSettings ? SecureChildShareWorld.Configuration() : new ConfigurationBuilder().Build(),
            NullLogger<SecureChildShareSynchronizer>.Instance),
        world.Log.CreateLogger("check"));

    [Fact]
    public async Task Ordinary_rights_are_named_also_when_they_are_inactive_and_a_protected_or_missing_one_is_not()
    {
        using var world = World();
        var closed = RightRow(Closed, "99000003");
        closed["statecode"] = new OptionSetValue(1);
        var secure = RightRow(SecondRight, "99000002");
        secure["sprk_issecure"] = true;
        world.Rights.AddRange([Filed(closed), Filed(secure)]);

        var ordinary = await Check(world).OrdinaryAsync([Right, Closed, SecondRight, Guid.NewGuid(), Right], CancellationToken.None);

        ordinary.Should().BeEquivalentTo([Right, Closed]);
    }

    [Fact]
    public async Task A_check_that_cannot_be_made_throws_and_names_no_right()
    {
        using var world = World();
        world.AfterSecureTeamRead = () => throw new TimeoutException();

        var check = () => Check(world).OrdinaryAsync([Right], CancellationToken.None);

        await check.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public async Task Secure_settings_that_find_no_unit_or_team_leave_every_right_out_as_a_failed_check(bool hasSettings, bool hasUnit, bool isCleared)
    {
        using var world = World();
        world.SecureTeams.Clear();
        if (!hasUnit)
            world.SecureUnits.Clear();

        var (cleared, failed) = await Check(world, hasSettings).ClearedAsync([Filed(RightRow(Right, WatchedNumber))], CancellationToken.None);

        failed.Should().Be(!isCleared);
        cleared.Should().BeEquivalentTo(isCleared ? new[] { Right } : []);
    }

    [Fact]
    public async Task No_right_asks_nothing()
    {
        using var world = new OdpWorld();
        world.Rows.Mock.Invocations.Clear();

        (await Check(world).OrdinaryAsync([], CancellationToken.None)).Should().BeEmpty();

        world.Rows.Mock.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task A_right_that_is_secure_itself_is_not_ordinary_and_the_one_beside_it_is()
    {
        using var world = TwoRights(second => second["sprk_issecure"] = true);

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo([Right]);
        world.Log.Entries.Should().NotContain(e => e.Contains(OtherNumber) || e.Contains(SecondRight.ToString()));
    }

    [Theory]
    [InlineData("sprk_familyid")]
    [InlineData("sprk_regardingipfamily")]
    public async Task A_right_below_a_secure_root_is_not_ordinary_though_its_own_flag_is_false(string lookup)
    {
        using var world = TwoRights(second => second[lookup] = new EntityReference("sprk_ipfamily", Family));
        world.Parents.Add(FamilyRow(SecureTeam, secure: true));

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo([Right]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_right_without_a_family_is_not_ordinary_and_one_below_it_is_not_either(bool theParent)
    {
        using var world = TwoRights(second => second["sprk_parentrightid"] = new EntityReference("sprk_ipright", ParentRight(1)));
        var parent = Filed(OrdinaryRow("sprk_ipright", ParentRight(1)));
        world.Parents.Add(parent);
        (await OrdinaryAsync(world)).Should().BeEquivalentTo([Right, SecondRight], "each names its family");

        (theParent ? parent : world.Rights[1]).Attributes.Remove("sprk_familyid");

        (await OrdinaryAsync(world)).Should().BeEquivalentTo([Right]);
    }

    [Fact]
    public async Task A_right_below_an_ordinary_family_is_ordinary()
    {
        using var world = TwoRights(second => second["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family));
        world.Parents.Add(FamilyRow(OrdinaryTeam, secure: false));

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo([Right, SecondRight]);
    }

    [Fact]
    public async Task A_right_owned_by_the_secure_team_is_not_ordinary()
    {
        using var world = TwoRights(second => second["owningteam"] = new EntityReference("team", SecureTeam));

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo([Right]);
    }

    [Theory]
    [InlineData(InheritedAccessPermission.Restricted)]
    [InlineData(999)] // no known level: ranks as Restricted
    public async Task A_restricted_right_is_not_ordinary(int level)
    {
        using var world = TwoRights(second => second[InheritedAccessPermission.Column] = new OptionSetValue(level));

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo([Right]);
    }

    [Theory]
    [InlineData("sprk_familyid", "sprk_ipfamily")]
    [InlineData("sprk_regardingipfamily", "sprk_ipfamily")]
    [InlineData("sprk_parentrightid", "sprk_ipright")]
    public async Task A_right_below_a_restricted_parent_is_not_ordinary(string lookup, string table)
    {
        using var world = TwoRights(second => second[lookup] = new EntityReference(table, Family));
        var parent = new Entity(table, Family)
        {
            ["owningteam"] = new EntityReference("team", OrdinaryTeam),
            ["sprk_issecure"] = false,
            [InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted),
        };
        if (table == "sprk_ipright")
            Filed(parent);
        world.Parents.Add(parent);

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo([Right]);
    }

    [Theory]
    [InlineData(2, OrdinaryFamily, true)]
    [InlineData(2, RestrictedFamily, false)]
    [InlineData(5, RestrictedFamily, false)]
    [InlineData(5, RestrictedRight, false)]
    [InlineData(2, MissingRight, false)]
    [InlineData(2, MissingFamily, false)]
    [InlineData(3, Loop, false)]
    [InlineData(IpRightParents.MaxParentRights, OrdinaryFamily, true)]
    [InlineData(IpRightParents.MaxParentRights, RestrictedFamily, false)]
    [InlineData(IpRightParents.MaxParentRights + 1, OrdinaryFamily, false)]
    public async Task A_right_is_ordinary_only_when_every_parent_right_up_to_the_top_is_known_and_unrestricted(int parents, string top, bool isOrdinary)
    {
        using var world = TwoRights(second => second["sprk_parentrightid"] = new EntityReference("sprk_ipright", ParentRight(1)));
        AddChain(world, parents, top);

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo(isOrdinary ? [Right, SecondRight] : new[] { Right });
    }

    [Fact]
    public async Task The_rights_are_judged_by_one_read_of_the_secure_team()
    {
        using var world = TwoRights(second => second["owningteam"] = new EntityReference("team", SecureTeam));
        world.AfterSecureTeamRead = world.SecureTeams.Clear;

        (await OrdinaryAsync(world)).Should().BeEquivalentTo([Right]);
    }

    /// <summary>Every parent right has an ordinary flag, permission and owner but for what is told of the last one.</summary>
    public static TheoryData<int, string, string, bool> ChainsThatAreNotOrdinary()
    {
        var chains = new TheoryData<int, string, string, bool>();
        foreach (var secureUnit in new[] { true, false })
        {
            foreach (var parents in new[] { 1, 2, 3 })
            {
                foreach (var top in new[] { SecureFamily, FlaggedFamily, UnreadableFamily })
                {
                    chains.Add(parents, top, "sprk_familyid", secureUnit);
                    chains.Add(parents, top, "sprk_regardingipfamily", secureUnit);
                }

                foreach (var top in new[] { SecureRight, FlaggedRight, UnreadableRight })
                    chains.Add(parents, top, "sprk_familyid", secureUnit);
            }

            chains.Add(3, FlaggedLoop, "sprk_familyid", secureUnit);
            chains.Add(IpRightParents.MaxParentRights, SecureFamily, "sprk_familyid", secureUnit);
            chains.Add(IpRightParents.MaxParentRights, FlaggedRight, "sprk_familyid", secureUnit);
            chains.Add(IpRightParents.MaxParentRights + 1, FlaggedRight, "sprk_familyid", secureUnit);
        }

        // Known by the owner alone, so only where there is a Secure Record business unit.
        foreach (var parents in new[] { 1, 2, 3 })
        {
            chains.Add(parents, SecureTeamFamily, "sprk_familyid", true);
            chains.Add(parents, SecureTeamFamily, "sprk_regardingipfamily", true);
            chains.Add(parents, SecureTeamRight, "sprk_familyid", true);
        }

        return chains;
    }

    [Theory]
    [MemberData(nameof(ChainsThatAreNotOrdinary))]
    public async Task A_right_is_not_ordinary_when_a_parent_in_its_chain_is_not_ordinary(int parents, string top, string familyLookup, bool secureUnit)
    {
        using var world = TwoRights(second => second["sprk_parentrightid"] = new EntityReference("sprk_ipright", ParentRight(1)));
        if (!secureUnit)
            world.SecureUnits.Clear();
        AddChain(world, parents, top, familyLookup);

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo([Right]);
        world.Log.Entries.Should().NotContain(e => e.Contains(OtherNumber) || e.Contains(SecondRight.ToString()));
    }

    [Theory]
    [InlineData(1, "sprk_familyid", true)]
    [InlineData(1, "sprk_regardingipfamily", true)]
    [InlineData(3, "sprk_familyid", true)]
    [InlineData(3, "sprk_regardingipfamily", true)]
    [InlineData(1, "sprk_familyid", false)]
    [InlineData(3, "sprk_regardingipfamily", false)]
    public async Task A_right_is_ordinary_when_its_whole_chain_of_parents_is_ordinary(int parents, string familyLookup, bool secureUnit)
    {
        using var world = TwoRights(second => second["sprk_parentrightid"] = new EntityReference("sprk_ipright", ParentRight(1)));
        if (!secureUnit)
            world.SecureUnits.Clear();
        AddChain(world, parents, OrdinaryFamily, familyLookup);

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo([Right, SecondRight]);
    }

    [Theory]
    [InlineData("sprk_familyid", true)]
    [InlineData("sprk_familyid", false)]
    [InlineData("sprk_regardingipfamily", true)]
    [InlineData("sprk_regardingipfamily", false)]
    public async Task A_right_whose_own_family_is_flagged_is_not_ordinary(string familyLookup, bool secureUnit)
    {
        using var world = TwoRights(second => second[familyLookup] = new EntityReference("sprk_ipfamily", Family));
        if (!secureUnit)
            world.SecureUnits.Clear();
        world.Parents.Add(FamilyRow(OrdinaryTeam, secure: true));

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo([Right]);
    }

    [Fact]
    public async Task A_right_that_names_itself_as_its_parent_is_not_ordinary()
    {
        using var world = TwoRights(second => second["sprk_parentrightid"] = new EntityReference("sprk_ipright", SecondRight));
        world.Parents.Add(world.Rights[1]);

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo([Right]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_thousand_rights_read_their_parents_in_batches(bool secureUnit)
    {
        const int Rights = 1000;
        using var world = new OdpWorld();
        if (!secureUnit)
            world.SecureUnits.Clear();
        world.Rights.Clear();
        for (var i = 1; i <= Rights; i++)
        {
            var row = RightRow(Id('1', i), $"9900{i:D4}");
            row["sprk_familyid"] = new EntityReference("sprk_ipfamily", Id('2', i));
            row["sprk_parentrightid"] = new EntityReference("sprk_ipright", Id('3', i));
            world.Rights.Add(row);
            world.Parents.Add(OrdinaryRow("sprk_ipfamily", Id('2', i)));
            var parent = OrdinaryRow("sprk_ipright", Id('3', i));
            parent["sprk_familyid"] = new EntityReference("sprk_ipfamily", Id('4', i));
            world.Parents.Add(parent);
            world.Parents.Add(OrdinaryRow("sprk_ipfamily", Id('4', i)));
        }

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().HaveCount(Rights);
        var reads = world.Rows.Mock.Invocations.Select(i => i.Arguments[0]).OfType<QueryExpression>()
            .Where(q => q.EntityName is "sprk_ipfamily" or "sprk_ipright").ToList();
        reads.Count(q => q.ColumnSet.Columns.Contains(InheritedAccessPermission.Column)).Should().Be(1 + 15, "the rights, and three sets of 1000 parents, 200 a read");
        reads.Should().HaveCountLessThan(45, "the secure walk reads in batches too");

        static Guid Id(char kind, int i) => Guid.Parse($"5020000{kind}-0000-4000-8000-{i:D12}");
    }

    [Theory]
    [InlineData("empty flag")]
    [InlineData("no owner column")]
    [InlineData("family does not exist")]
    [InlineData("family flagged secure but not isolated")]
    public async Task A_right_whose_state_cannot_be_determined_is_not_ordinary(string what)
    {
        using var world = TwoRights(second =>
        {
            if (what == "empty flag")
                second.Attributes.Remove("sprk_issecure");
            else if (what == "no owner column")
                second.Attributes.Remove("owningteam");
            else
                second["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family);
        });
        if (what == "family flagged secure but not isolated")
            world.Parents.Add(FamilyRow(OrdinaryTeam, secure: true));

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo([Right]);
    }

    [Theory]
    [InlineData("sprk_familyid", "sprk_ipfamily", true)]
    [InlineData("sprk_familyid", "sprk_ipfamily", false)]
    [InlineData("sprk_parentrightid", "sprk_ipright", true)]
    [InlineData("sprk_parentrightid", "sprk_ipright", false)]
    public async Task A_right_below_a_parent_whose_owner_cannot_be_read_is_not_ordinary(string lookup, string table, bool secureUnit)
    {
        using var world = TwoRights(second => second[lookup] = new EntityReference(table, Family));
        if (!secureUnit)
            world.SecureUnits.Clear();
        var parent = OrdinaryRow(table, Family);
        if (table == "sprk_ipright")
            Filed(parent);
        world.Parents.Add(parent);
        (await OrdinaryAsync(world)).Should().BeEquivalentTo([Right, SecondRight], "the parent has an owner");

        parent.Attributes.Remove("owningteam");

        (await OrdinaryAsync(world)).Should().BeEquivalentTo([Right]);
    }

    [Fact]
    public async Task When_the_secure_team_cannot_be_told_the_check_throws()
    {
        using var world = TwoRights(_ => { });
        world.SecureTeams.Add(new Entity("team", Guid.NewGuid()));

        await FluentActions.Awaiting(() => OrdinaryAsync(world)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task A_parent_that_cannot_be_read_makes_the_check_throw_and_no_message_of_it_is_logged()
    {
        using var world = TwoRights(second => second["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family));
        world.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipfamily"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException($"family {Family} could not be read"));

        await FluentActions.Awaiting(() => OrdinaryAsync(world)).Should().ThrowAsync<InvalidOperationException>();

        world.Log.Entries.Should().ContainSingle(e => e.Contains(nameof(TimeoutException))).Which.Should().NotContain(Family.ToString());
    }

    [Fact]
    public async Task With_no_secure_business_unit_the_own_flag_still_counts()
    {
        using var world = TwoRights(second => second["sprk_issecure"] = true);
        world.SecureUnits.Clear();

        var ordinary = await OrdinaryAsync(world);

        ordinary.Should().BeEquivalentTo([Right]);
    }

    [Fact]
    public async Task The_rights_query_reads_every_column_the_restricted_check_reads()
    {
        using var world = TwoRights(_ => { });

        await OrdinaryAsync(world);

        var lineage = SecureChildLineage.Children["sprk_ipright"];
        var helper = UpdateFieldHandler.RestrictedColumns(lineage);
        helper.Should().BeEquivalentTo([InheritedAccessPermission.Column, .. lineage.Lookups.Keys]);
        world.Rows.Mock.Invocations.Select(i => i.Arguments[0]).OfType<QueryExpression>().First(q => q.EntityName == "sprk_ipright")
            .ColumnSet.Columns.Should().Contain(helper).And.Contain(lineage.LineageColumns, "the secure-root walk reads them").And.OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // no walk then: the Restricted step's "undetermined" alone leaves them out
    public async Task Rights_below_a_parent_not_found_are_not_ordinary_and_no_id_is_logged(bool secureUnit)
    {
        using var world = TwoRightsBelowOneFamily();
        if (!secureUnit)
            world.SecureUnits.Clear();

        (await OrdinaryAsync(world)).Should().BeEquivalentTo([Right]);

        world.Log.Entries.Should().NotContain(e => e.Contains(OtherNumber) || e.Contains(ThirdNumber)
            || e.Contains(SecondRight.ToString()) || e.Contains(ThirdRight.ToString()) || e.Contains(Family.ToString()));
    }

    [Fact]
    public async Task Each_check_reads_a_shared_parent_once_and_again_the_next_time()
    {
        using var world = TwoRightsBelowOneFamily();
        var family = FamilyRow(OrdinaryTeam, secure: false);
        world.Parents.Add(family);

        (await OrdinaryAsync(world)).Should().BeEquivalentTo([Right, SecondRight, ThirdRight]);
        RestrictedReadsOfTheFamily(world).Should().Be(1);

        family[InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);

        (await OrdinaryAsync(world)).Should().BeEquivalentTo([Right]);
        RestrictedReadsOfTheFamily(world).Should().Be(2);
    }

    /// <summary>The ordinary ones of the world's rights. An environment with no Secure Record business unit has no settings for one either.</summary>
    private static Task<IReadOnlySet<Guid>> OrdinaryAsync(OdpWorld world) =>
        Check(world, hasSettings: world.SecureUnits.Count > 0).OrdinaryAsync([.. world.Rights.Select(r => r.Id)], CancellationToken.None);

    private const string OrdinaryFamily = "ordinary family";
    private const string RestrictedFamily = "restricted family";
    private const string RestrictedRight = "restricted right";
    private const string MissingRight = "right not found";
    private const string MissingFamily = "family not found";
    private const string Loop = "loop";
    private const string SecureFamily = "secure family";
    private const string FlaggedFamily = "family flagged, ordinary owner";
    private const string UnreadableFamily = "family with an empty flag";
    private const string SecureTeamFamily = "family owned by the secure team, not flagged";
    private const string SecureRight = "secure right";
    private const string FlaggedRight = "right flagged, ordinary owner";
    private const string UnreadableRight = "right with an empty flag";
    private const string SecureTeamRight = "right owned by the secure team, not flagged";
    private const string FlaggedLoop = "loop with a flagged right";

    private static Guid ParentRight(int number) => Guid.Parse($"50200000-0000-4000-8000-0000000{number:D3}a1");

    /// <summary>Parent rights 1 to <paramref name="count"/>, each filed under the next, every one with an ordinary owner; the last ends as told.</summary>
    private static void AddChain(OdpWorld world, int count, string top, string familyLookup = "sprk_familyid")
    {
        var restricted = new OptionSetValue(InheritedAccessPermission.Restricted);
        for (var i = 1; i <= count; i++)
        {
            var row = OrdinaryRow("sprk_ipright", ParentRight(i));
            if (i < count)
                row["sprk_parentrightid"] = new EntityReference("sprk_ipright", ParentRight(i + 1));
            else if (top is Loop or FlaggedLoop)
                row["sprk_parentrightid"] = new EntityReference("sprk_ipright", ParentRight(1));
            else if (top == RestrictedRight)
                row[InheritedAccessPermission.Column] = restricted;
            else if (top == MissingRight)
                row["sprk_parentrightid"] = new EntityReference("sprk_ipright", ParentRight(count + 1));
            else
                row[familyLookup] = new EntityReference("sprk_ipfamily", Family);
            Filed(row);
            if (i == count)
                Mark(row, top, SecureRight, top == FlaggedLoop ? FlaggedLoop : FlaggedRight, UnreadableRight, SecureTeamRight);
            world.Parents.Add(row);
        }

        if (top == MissingFamily)
            return;
        var family = OrdinaryRow("sprk_ipfamily", Family);
        if (top == RestrictedFamily)
            family[InheritedAccessPermission.Column] = restricted;
        Mark(family, top, SecureFamily, FlaggedFamily, UnreadableFamily, SecureTeamFamily);
        world.Parents.Add(family);
    }

    /// <summary>Makes the row what <paramref name="top"/> says, when it is one of the four.</summary>
    private static void Mark(Entity row, string top, string secure, string flagged, string unreadable, string secureTeam)
    {
        if (top == secure || top == flagged)
            row["sprk_issecure"] = true;
        if (top == unreadable)
            row.Attributes.Remove("sprk_issecure");
        if (top == secure || top == secureTeam)
            row["owningteam"] = new EntityReference("team", SecureTeam);
    }

    private static Entity OrdinaryRow(string table, Guid id) => new(table, id)
    {
        ["owningteam"] = new EntityReference("team", OrdinaryTeam),
        ["sprk_issecure"] = false,
    };

    private static OdpWorld TwoRightsBelowOneFamily()
    {
        var world = TwoRights(second => second["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family));
        var third = RightRow(ThirdRight, ThirdNumber);
        third["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family);
        world.Rights.Add(third);
        return world;
    }

    /// <summary>The reads of the family the check makes itself: the ones with its Access Permission.</summary>
    private static int RestrictedReadsOfTheFamily(OdpWorld world) =>
        world.Rows.Mock.Invocations.Select(i => i.Arguments[0]).OfType<QueryExpression>().Count(q =>
            q.EntityName == "sprk_ipfamily" && q.ColumnSet.Columns.Contains(InheritedAccessPermission.Column));

    private static OdpWorld TwoRights(Action<Entity> second)
    {
        var world = World();
        var row = RightRow(SecondRight, OtherNumber);
        second(row);
        world.Rights.Add(Filed(row));
        return world;
    }

    /// <summary>The world with its right filed under an ordinary family.</summary>
    private static OdpWorld World()
    {
        var world = new OdpWorld();
        Filed(world.Rights[0]);
        world.Parents.Add(OrdinaryRow("sprk_ipfamily", OwnFamily));
        return world;
    }

    /// <summary>Files a right that names no family under the ordinary one.</summary>
    private static Entity Filed(Entity right)
    {
        if (!right.Contains("sprk_familyid"))
            right["sprk_familyid"] = new EntityReference("sprk_ipfamily", OwnFamily);
        return right;
    }

    private static Entity FamilyRow(Guid team, bool secure) => new("sprk_ipfamily", Family)
    {
        ["owningteam"] = new EntityReference("team", team),
        ["sprk_issecure"] = secure,
    };
}
