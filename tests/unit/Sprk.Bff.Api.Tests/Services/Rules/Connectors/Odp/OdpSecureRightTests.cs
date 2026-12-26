using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.FeedWorld;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp.OdpWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 502: a right that is secure or Restricted, or whose state cannot be determined, is not named to the office.
/// Asserted on the HTTP handler, beside an ordinary right of the same page that is asked about.
/// </summary>
public sealed class OdpSecureRightTests
{
    private const string OtherNumber = "99000002";
    private const string ThirdNumber = "99000003";

    private static readonly Guid ThirdRight = Guid.Parse("50200000-0000-4000-8000-000000000003");
    private static readonly Guid Family = Guid.Parse("50200000-0000-4000-8000-0000000000f1");

    [Fact]
    public async Task A_right_that_is_secure_itself_is_not_asked_about_and_an_ordinary_one_is()
    {
        using var world = TwoRights(second => second["sprk_issecure"] = true);

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        LeftOut(result).Should().Be(1);
        result.Success.Should().BeTrue();
        EveryRightLeftOut(world).Should().BeEmpty();
        world.Log.Entries.Should().NotContain(e => e.Contains(OtherNumber) || e.Contains(SecondRight.ToString()));
    }

    [Theory]
    [InlineData("sprk_familyid")]
    [InlineData("sprk_regardingipfamily")]
    public async Task A_right_below_a_secure_root_is_left_out_though_its_own_flag_is_false(string lookup)
    {
        using var world = TwoRights(second => second[lookup] = new EntityReference("sprk_ipfamily", Family));
        world.Parents.Add(FamilyRow(SecureTeam, secure: true));

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        LeftOut(result).Should().Be(1);
    }

    [Fact]
    public async Task A_right_below_an_ordinary_family_is_asked_about()
    {
        using var world = TwoRights(second => second["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family));
        world.Parents.Add(FamilyRow(OrdinaryTeam, secure: false));

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber, OtherNumber);
        LeftOut(result).Should().Be(0);
    }

    [Fact]
    public async Task A_right_owned_by_the_secure_team_is_left_out()
    {
        using var world = TwoRights(second => second["owningteam"] = new EntityReference("team", SecureTeam));

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        LeftOut(result).Should().Be(1);
    }

    [Fact]
    public async Task A_page_is_judged_by_the_secure_team_it_was_read_with()
    {
        using var world = TwoRights(second => second["owningteam"] = new EntityReference("team", SecureTeam));
        world.AfterSecureTeamRead = world.SecureTeams.Clear;
        world.AfterFirstRead = () =>
        {
            world.AfterSecureTeamRead = null;
            world.SecureTeams.Add(new Entity("team", SecureTeam));
        };

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        LeftOut(result).Should().Be(1);
        world.RecheckQueries.Should().ContainSingle("the first read left the other right out already")
            .Which.Criteria.Conditions.Single(c => c.AttributeName == "sprk_iprightid").Values.Should().Equal(Right);
    }

    [Theory]
    [InlineData(InheritedAccessPermission.Restricted)]
    [InlineData(999)] // no known level: ranks as Restricted
    public async Task A_restricted_right_is_not_asked_about(int level)
    {
        using var world = TwoRights(second => second[InheritedAccessPermission.Column] = new OptionSetValue(level));

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        LeftOut(result).Should().Be(1);
        result.Success.Should().BeTrue();
    }

    [Theory]
    [InlineData("sprk_familyid", "sprk_ipfamily")]
    [InlineData("sprk_regardingipfamily", "sprk_ipfamily")]
    [InlineData("sprk_parentrightid", "sprk_ipright")]
    public async Task A_right_below_a_restricted_parent_is_not_asked_about(string lookup, string table)
    {
        using var world = TwoRights(second => second[lookup] = new EntityReference(table, Family));
        var parent = new Entity(table, Family)
        {
            ["owningteam"] = new EntityReference("team", OrdinaryTeam),
            ["sprk_issecure"] = false,
            [InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted),
        };
        world.Parents.Add(parent);

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        LeftOut(result).Should().Be(1);
        result.Success.Should().BeTrue();
    }

    // ── Parent rights above the parent right ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(2, OrdinaryFamily, true)]
    [InlineData(2, RestrictedFamily, false)]
    [InlineData(5, RestrictedFamily, false)]
    [InlineData(5, RestrictedRight, false)]
    [InlineData(2, MissingRight, false)]
    [InlineData(2, MissingFamily, false)]
    [InlineData(3, Loop, false)]
    [InlineData(WatchedRightReader.MaxParentRights, OrdinaryFamily, true)]
    [InlineData(WatchedRightReader.MaxParentRights, RestrictedFamily, false)]
    [InlineData(WatchedRightReader.MaxParentRights + 1, OrdinaryFamily, false)]
    public async Task A_right_is_asked_about_only_when_every_parent_right_up_to_the_top_is_known_and_unrestricted(int parents, string top, bool asked)
    {
        using var world = TwoRights(second => second["sprk_parentrightid"] = new EntityReference("sprk_ipright", ParentRight(1)));
        AddChain(world, parents, top);

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(asked ? [WatchedNumber, OtherNumber] : [WatchedNumber]);
        LeftOut(result).Should().Be(asked ? 0 : 1);
        result.Success.Should().BeTrue();
    }

    // ── The whole chain of parents is ordinary ───────────────────────────────────────────────────────────────────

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
            chains.Add(WatchedRightReader.MaxParentRights, SecureFamily, "sprk_familyid", secureUnit);
            chains.Add(WatchedRightReader.MaxParentRights, FlaggedRight, "sprk_familyid", secureUnit);
            chains.Add(WatchedRightReader.MaxParentRights + 1, FlaggedRight, "sprk_familyid", secureUnit);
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
    public async Task A_right_is_not_asked_about_when_a_parent_in_its_chain_is_not_ordinary(int parents, string top, string familyLookup, bool secureUnit)
    {
        using var world = TwoRights(second => second["sprk_parentrightid"] = new EntityReference("sprk_ipright", ParentRight(1)));
        if (!secureUnit)
            world.SecureUnits.Clear();
        AddChain(world, parents, top, familyLookup);

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        LeftOut(result).Should().Be(1);
        result.Success.Should().BeTrue();
        world.Log.Entries.Should().NotContain(e => e.Contains(OtherNumber) || e.Contains(SecondRight.ToString()));
    }

    [Theory]
    [InlineData(1, "sprk_familyid", true)]
    [InlineData(1, "sprk_regardingipfamily", true)]
    [InlineData(3, "sprk_familyid", true)]
    [InlineData(3, "sprk_regardingipfamily", true)]
    [InlineData(1, "sprk_familyid", false)]
    [InlineData(3, "sprk_regardingipfamily", false)]
    public async Task A_right_is_asked_about_when_its_whole_chain_of_parents_is_ordinary(int parents, string familyLookup, bool secureUnit)
    {
        using var world = TwoRights(second => second["sprk_parentrightid"] = new EntityReference("sprk_ipright", ParentRight(1)));
        if (!secureUnit)
            world.SecureUnits.Clear();
        AddChain(world, parents, OrdinaryFamily, familyLookup);

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber, OtherNumber);
        LeftOut(result).Should().Be(0);
    }

    [Theory]
    [InlineData("sprk_familyid", true)]
    [InlineData("sprk_familyid", false)]
    [InlineData("sprk_regardingipfamily", true)]
    [InlineData("sprk_regardingipfamily", false)]
    public async Task A_right_whose_own_family_is_flagged_is_not_asked_about(string familyLookup, bool secureUnit)
    {
        using var world = TwoRights(second => second[familyLookup] = new EntityReference("sprk_ipfamily", Family));
        if (!secureUnit)
            world.SecureUnits.Clear();
        world.Parents.Add(FamilyRow(OrdinaryTeam, secure: true));

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        LeftOut(result).Should().Be(1);
    }

    [Fact]
    public async Task A_right_that_names_itself_as_its_parent_is_not_asked_about()
    {
        using var world = TwoRights(second => second["sprk_parentrightid"] = new EntityReference("sprk_ipright", SecondRight));
        world.Parents.Add(world.Rights[1]);

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        LeftOut(result).Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_page_of_a_thousand_rights_reads_their_parents_in_batches(bool secureUnit)
    {
        using var world = new OdpWorld();
        if (!secureUnit)
            world.SecureUnits.Clear();
        world.Rights.Clear();
        for (var i = 1; i <= WatchedRightReader.PageSize; i++)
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

        var result = await world.RunAsync();

        LeftOut(result).Should().Be(0);
        Count(result, "watched").Should().Be(WatchedRightReader.PageSize);
        var reads = world.Rows.Mock.Invocations.Select(i => i.Arguments[0]).OfType<QueryExpression>()
            .Where(q => q.EntityName is "sprk_ipfamily" or "sprk_ipright" && q.LinkEntities.Count == 0).ToList();
        reads.Count(q => q.ColumnSet.Columns.Contains(InheritedAccessPermission.Column)).Should().Be(
            15 + 12, "three sets of 1000 parents, 200 a read; then, for the 200 requests of the run, three sets for each group of 50");
        reads.Should().HaveCountLessThan(90, "the secure walk reads in batches too");

        static Guid Id(char kind, int i) => Guid.Parse($"5020000{kind}-0000-4000-8000-{i:D12}");
    }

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

    [Fact]
    public async Task When_data_alone_leaves_every_right_out_the_run_succeeds_and_warns_once_with_the_count()
    {
        using var world = TwoRights(second => second.Attributes.Remove("sprk_issecure"));
        world.Rights[0].Attributes.Remove("sprk_issecure");

        var result = await world.RunAsync();

        result.Success.Should().BeTrue();
        world.Office.Requests.Should().BeEmpty();
        EveryRightLeftOut(world).Should().ContainSingle().Which.Should().Contain(" Warning ").And.Contain("Count=2");
    }

    [Theory]
    [InlineData("empty flag")]
    [InlineData("no owner column")]
    [InlineData("family does not exist")]
    [InlineData("family flagged secure but not isolated")]
    public async Task A_right_whose_state_cannot_be_determined_is_left_out(string what)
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

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        LeftOut(result).Should().Be(1);
    }

    [Fact]
    public async Task When_the_secure_team_cannot_be_told_nothing_is_asked()
    {
        using var world = TwoRights(_ => { });
        world.SecureTeams.Add(new Entity("team", Guid.NewGuid()));

        var result = await world.RunAsync();

        world.Office.Requests.Should().BeEmpty();
        world.Secrets.Invocations.Should().BeEmpty();
        LeftOut(result).Should().Be(2);
        result.Success.Should().BeFalse();
        Code(result).Should().Be("connector.secure_check_failed");
        EveryRightLeftOut(world).Should().BeEmpty();
    }

    [Fact]
    public async Task With_no_secure_business_unit_the_own_flag_still_leaves_a_right_out()
    {
        using var world = TwoRights(second => second["sprk_issecure"] = true);
        world.SecureUnits.Clear();

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        LeftOut(result).Should().Be(1);
    }

    [Fact]
    public async Task A_page_whose_check_faults_is_left_out_and_the_next_page_is_asked_about()
    {
        using var world = new OdpWorld();
        var first = RightRow(Right, WatchedNumber);
        first["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family);
        var page = 0;
        world.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipright" && q.LinkEntities.Count > 0), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++page == 1
                ? new EntityCollection([first]) { MoreRecords = true, PagingCookie = "next" }
                : new EntityCollection([RightRow(SecondRight, OtherNumber)]));
        world.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipfamily"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the family could not be read"));

        var result = await world.RunAsync();

        result.Success.Should().BeFalse();
        Code(result).Should().Be("connector.secure_check_failed");
        world.Office.Numbers.Should().Equal(OtherNumber);
        LeftOut(result).Should().Be(1);
    }

    [Fact]
    public async Task A_right_left_out_keeps_its_cursor()
    {
        using var world = new OdpWorld();
        world.Office.Answer = _ => FakeOffice.Json(Transactions(WatchedNumber, ("MCTNF", "2026-09-30")));
        await world.RunAsync();
        world.Store.All.Should().ContainSingle();

        world.Rights[0]["sprk_issecure"] = true;
        world.Office.Requests.Clear();
        var leftOut = await world.RunAsync();

        world.Office.Requests.Should().BeEmpty();
        LeftOut(leftOut).Should().Be(1);
        Count(leftOut, "failed").Should().Be(0);

        world.Rights[0]["sprk_issecure"] = false;
        var back = await world.RunAsync();

        Count(back, "unchanged").Should().Be(0, "the cursor still holds the event, so it is not offered again");
        Count(back, "created").Should().Be(0);
        world.Office.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_right_left_out_does_not_count_towards_all_no_record()
    {
        using var world = new OdpWorld();
        for (var i = 2; i <= 5; i++)
            world.Rights.Add(RightRow(Guid.Parse($"50200000-0000-4000-8000-{i:D12}"), $"9900000{i}"));
        world.Rights[4]["sprk_issecure"] = true;

        var result = await world.RunAsync();

        result.Success.Should().BeTrue("four requests were answered, not five");
        Count(result, "requests").Should().Be(4);
        Count(result, "noRecord").Should().Be(4);
        Count(result, "failed").Should().Be(0);
        LeftOut(result).Should().Be(1);
    }

    [Fact]
    public async Task The_watched_rights_query_reads_every_column_the_restricted_check_reads()
    {
        using var world = new OdpWorld();

        await world.RunAsync();

        var lineage = SecureChildLineage.Children["sprk_ipright"];
        var helper = UpdateFieldHandler.RestrictedColumns(lineage);
        helper.Should().BeEquivalentTo([InheritedAccessPermission.Column, .. lineage.Lookups.Keys]);
        world.RightQueries.Should().ContainSingle().Which.ColumnSet.Columns.Should().Contain(helper).And.OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // no walk then: the Restricted step's "undetermined" alone leaves them out
    public async Task Rights_below_a_parent_not_found_are_counted_as_left_out_and_no_id_is_logged(bool secureUnit)
    {
        using var world = TwoRightsBelowOneFamily();
        if (!secureUnit)
            world.SecureUnits.Clear();

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        LeftOut(result).Should().Be(2);
        result.Success.Should().BeTrue();
        world.Log.Entries.Should().NotContain(e => e.Contains(OtherNumber) || e.Contains(ThirdNumber)
            || e.Contains(SecondRight.ToString()) || e.Contains(ThirdRight.ToString()) || e.Contains(Family.ToString()));
    }

    [Fact]
    public async Task Each_pass_reads_a_shared_parent_again()
    {
        using var world = TwoRightsBelowOneFamily();
        var family = FamilyRow(OrdinaryTeam, secure: false);
        world.Parents.Add(family);

        var first = await world.RunAsync();

        LeftOut(first).Should().Be(0);
        RestrictedReadsOfTheFamily(world).Should().Be(2, "the two rights share the read in the first pass and in the one before their requests");

        family[InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);
        var second = await world.RunAsync();

        LeftOut(second).Should().Be(2);
        RestrictedReadsOfTheFamily(world).Should().Be(3);
    }

    private static OdpWorld TwoRightsBelowOneFamily()
    {
        var world = TwoRights(second => second["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family));
        var third = RightRow(ThirdRight, ThirdNumber);
        third["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family);
        world.Rights.Add(third);
        return world;
    }

    /// <summary>The reads of the family the watched-rights read makes itself: the ones with its Access Permission.</summary>
    private static int RestrictedReadsOfTheFamily(OdpWorld world) =>
        world.Rows.Mock.Invocations.Select(i => i.Arguments[0]).OfType<QueryExpression>().Count(q =>
            q.EntityName == "sprk_ipfamily" && q.ColumnSet.Columns.Contains(InheritedAccessPermission.Column));

    private static OdpWorld TwoRights(Action<Entity> second)
    {
        var world = new OdpWorld();
        var row = RightRow(SecondRight, OtherNumber);
        second(row);
        world.Rights.Add(row);
        return world;
    }

    private static Entity FamilyRow(Guid team, bool secure) => new("sprk_ipfamily", Family)
    {
        ["owningteam"] = new EntityReference("team", team),
        ["sprk_issecure"] = secure,
    };

    private static IEnumerable<string> EveryRightLeftOut(OdpWorld world) =>
        world.Log.Entries.Where(e => e.Contains("every watched right"));

    private static string? Code(JobRunResult result)
    {
        using var json = JsonDocument.Parse(result.ResultJson!);
        return json.RootElement.GetProperty("code").GetString();
    }

    private static int LeftOut(JobRunResult result) => Count(result, "leftOut");

    private static int Count(JobRunResult result, string name)
    {
        using var json = JsonDocument.Parse(result.ResultJson!);
        return json.RootElement.GetProperty("counts").GetProperty(name).GetInt32();
    }
}
