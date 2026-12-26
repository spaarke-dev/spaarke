using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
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
        RestrictedReadsOfTheFamily(world).Should().Be(1, "the two rights of one pass share the read");

        family[InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);
        var second = await world.RunAsync();

        LeftOut(second).Should().Be(2);
        RestrictedReadsOfTheFamily(world).Should().Be(2);
    }

    private static OdpWorld TwoRightsBelowOneFamily()
    {
        var world = TwoRights(second => second["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family));
        var third = RightRow(ThirdRight, ThirdNumber);
        third["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family);
        world.Rights.Add(third);
        return world;
    }

    /// <summary>The reads of the family the Restricted step makes: its Access Permission alone.</summary>
    private static int RestrictedReadsOfTheFamily(OdpWorld world) =>
        world.Rows.Mock.Invocations.Select(i => i.Arguments[0]).OfType<QueryExpression>().Count(q =>
            q.EntityName == "sprk_ipfamily" && q.ColumnSet.Columns.SequenceEqual([InheritedAccessPermission.Column]));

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
