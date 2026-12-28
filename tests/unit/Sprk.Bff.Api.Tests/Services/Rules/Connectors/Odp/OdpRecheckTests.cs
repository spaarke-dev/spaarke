using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Tests.Services.Rules.Connectors.Tsdr;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.FeedWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 tasks 502 and 503: the poller asks again shortly before a request whether the right is still ordinary, with the
/// decision of the first read. Asserted on the HTTP handler, over the real reader.
/// </summary>
public sealed class OdpRecheckTests
{
    private const string OtherNumber = "99000002";
    private const string ThirdNumber = "99000003";

    private static readonly Guid ThirdRight = Guid.Parse("50200000-0000-4000-8000-000000000003");
    private static readonly Guid Parent = Guid.Parse("50200000-0000-4000-8000-0000000000f1");

    public static TheoryData<string, bool> Changes()
    {
        var data = new TheoryData<string, bool>();
        foreach (var change in new[] { "secure", "restricted", "owner", "family", "parent right", "closed", "number" })
        {
            data.Add(change, true);
            data.Add(change, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task A_right_that_changed_since_the_first_read_is_not_asked_about_and_the_one_before_it_is(string change, bool beforeTheFirstRequest)
    {
        using var world = new OdpWorld();
        await A_right_that_changed_is_not_asked_about(world, 659490000, change, beforeTheFirstRequest);
    }

    [Fact]
    public async Task The_trademark_poller_asks_again_too()
    {
        using var world = new TsdrWorld();
        await A_right_that_changed_is_not_asked_about(world, TsdrWorld.Trademark, "secure", beforeTheFirstRequest: false);
    }

    private static async Task A_right_that_changed_is_not_asked_about(FeedWorld world, int ipType, string change, bool beforeTheFirstRequest)
    {
        world.Rights.Add(RightRow(SecondRight, OtherNumber, ipType));
        world.Rights.Add(RightRow(ThirdRight, ThirdNumber, ipType));
        if (beforeTheFirstRequest)
        {
            world.AfterFirstRead = () => Change(world, change);
        }
        else
        {
            world.Office.Answer = request =>
            {
                if (FakeOffice.NumberIn(request) == WatchedNumber)
                {
                    Change(world, change);
                    world.Time.Advance(ConnectorPoller.RecheckLife);
                }

                return FakeOffice.Status(System.Net.HttpStatusCode.NotFound);
            };
        }

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber, ThirdNumber);
        result.Success.Should().BeTrue();
        Count(result, "leftOut").Should().Be(1);
        Count(result, "watched").Should().Be(2);
        world.Log.Entries.Should().NotContain(e => e.Contains(OtherNumber) || e.Contains(SecondRight.ToString()));
    }

    [Fact]
    public async Task A_check_that_faults_asks_nothing_moves_no_cursor_and_the_next_run_takes_the_rights()
    {
        using var world = new OdpWorld();
        world.Office.Answer = _ => FakeOffice.Json(OdpWorld.Transactions(WatchedNumber, ("MCTNF", "2026-09-30")));
        world.BeforeRecheck = () => throw new InvalidOperationException($"right {WatchedNumber} could not be read");

        var result = await world.RunAsync();

        world.Office.Requests.Should().BeEmpty();
        world.Store.All.Should().BeEmpty();
        result.Success.Should().BeFalse();
        Code(result).Should().Be("connector.secure_check_failed");
        Count(result, "leftOut").Should().Be(1);
        world.Log.Entries.Should().NotContain(e => e.Contains(WatchedNumber));

        world.BeforeRecheck = null;
        var next = await world.RunAsync();

        next.Success.Should().BeTrue();
        world.Store.All.Should().ContainSingle();
    }

    [Fact]
    public async Task Asking_again_uses_the_query_of_the_first_read_for_the_named_rights_only()
    {
        using var world = new OdpWorld();

        await world.RunAsync();

        var first = world.RightQueries.Should().ContainSingle().Subject;
        var again = world.RecheckQueries.Should().ContainSingle().Subject;
        var ids = again.Criteria.Conditions.Single(c => c.AttributeName == "sprk_iprightid");
        ids.Operator.Should().Be(ConditionOperator.In);
        ids.Values.Should().Equal(Right);
        again.Criteria.Conditions.Remove(ids);
        again.Should().BeEquivalentTo(first);
    }

    /// <summary>Each of the 100 rights has an own family and an own parent right.</summary>
    [Theory]
    [InlineData(false, 3, 6)]
    [InlineData(true, 7, 14)]
    public async Task The_reads_for_a_hundred_ordinary_rights_are_bounded(bool withParents, int first, int again)
    {
        using var world = new OdpWorld();
        world.Rights.Clear();
        for (var i = 1; i <= 100; i++)
        {
            var row = RightRow(Id('1', i), $"9900{i:D4}");
            world.Rights.Add(row);
            if (!withParents)
                continue;
            row["sprk_familyid"] = new EntityReference("sprk_ipfamily", Id('2', i));
            row["sprk_parentrightid"] = new EntityReference("sprk_ipright", Id('3', i));
            world.Parents.Add(OrdinaryRow("sprk_ipfamily", Id('2', i)));
            world.Parents.Add(OrdinaryRow("sprk_ipright", Id('3', i)));
        }

        var readsAtFirst = 0;
        world.AfterFirstRead = () => readsAtFirst = Reads(world);

        var result = await world.RunAsync();

        Count(result, "requests").Should().Be(100);
        world.RecheckQueries.Should().HaveCount(2, "two groups of 50");
        readsAtFirst.Should().Be(first);
        (Reads(world) - readsAtFirst).Should().Be(again);

        static Guid Id(char kind, int i) => Guid.Parse($"5020000{kind}-0000-4000-8000-{i:D12}");
    }

    /// <summary>The reads of rights, their parents, the business unit and its team.</summary>
    private static int Reads(FeedWorld world) => world.Rows.Mock.Invocations.Select(i => i.Arguments[0]).OfType<QueryExpression>()
        .Count(q => q.EntityName is "sprk_ipright" or "sprk_ipfamily" or "businessunit" or "team");

    private static void Change(FeedWorld world, string change)
    {
        var second = world.Rights[1];
        switch (change)
        {
            case "secure":
                second["sprk_issecure"] = true;
                break;
            case "restricted":
                second[InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);
                break;
            case "owner":
                second["owningteam"] = new EntityReference("team", SecureTeam);
                break;
            case "family":
            case "parent right":
                var (lookup, table) = change == "family" ? ("sprk_familyid", "sprk_ipfamily") : ("sprk_parentrightid", "sprk_ipright");
                var parent = OrdinaryRow(table, Parent);
                parent["sprk_issecure"] = true;
                world.Parents.Add(parent);
                second[lookup] = new EntityReference(table, Parent);
                break;
            case "closed":
                world.Rights.RemoveAt(1);
                break;
            default:
                second["sprk_applicationnumbernorm"] = "99000009";
                break;
        }
    }

    private static Entity OrdinaryRow(string table, Guid id) => new(table, id)
    {
        ["owningteam"] = new EntityReference("team", OrdinaryTeam),
        ["sprk_issecure"] = false,
    };

    private static string? Code(JobRunResult result)
    {
        using var json = JsonDocument.Parse(result.ResultJson!);
        return json.RootElement.GetProperty("code").GetString();
    }

    private static int Count(JobRunResult result, string name)
    {
        using var json = JsonDocument.Parse(result.ResultJson!);
        return json.RootElement.GetProperty("counts").GetProperty(name).GetInt32();
    }
}
