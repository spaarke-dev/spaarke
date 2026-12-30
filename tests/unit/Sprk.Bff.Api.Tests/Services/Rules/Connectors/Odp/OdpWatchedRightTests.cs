using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Connectors.Odp;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.FeedWorld;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp.OdpWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 502: the USPTO pollers may ask about every active right, and an answer is written only when the row's Access
/// Permission can be told. Over the real reader, resolver and intake.
/// </summary>
public sealed class OdpWatchedRightTests
{
    private const string OtherNumber = "99000002";
    private const string EventCode = "MCTNF";

    private static readonly Guid Family = Guid.Parse("50200000-0000-4000-8000-0000000000f1");

    [Theory]
    [InlineData("flag")]
    [InlineData("owner")]
    [InlineData("level")]
    [InlineData("level of the family")]
    public async Task Every_active_right_is_asked_about_and_its_event_is_taken(string what)
    {
        using var world = TwoRights(OtherNumber, second =>
        {
            if (what == "flag")
                second["sprk_issecure"] = true;
            else if (what == "owner")
                second["owningteam"] = new EntityReference("team", SecureTeam);
            else if (what == "level")
                second[InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);
            else
                second["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family);
        });
        world.Parents.Add(new Entity("sprk_ipfamily", Family) { [InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted) });

        var result = await world.RunAsync();

        result.Success.Should().BeTrue();
        world.Office.Numbers.Should().Equal(WatchedNumber, OtherNumber);
        world.Store.All.Select(c => c.RightId).Should().BeEquivalentTo([Right, SecondRight]);
        (Count(result, "watched"), Count(result, "waiting")).Should().Be((2, 0));
    }

    [Fact]
    public async Task While_the_access_permission_of_the_row_cannot_be_told_nothing_of_the_answer_is_written_and_a_later_run_takes_it()
    {
        using var world = TwoRights(OtherNumber, second => second["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family));

        var waits = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber, OtherNumber);
        world.Store.All.Should().ContainSingle().Which.RightId.Should().Be(Right);
        (Count(waits, "waiting"), Count(waits, "created"), Count(waits, "events"), waits.Success).Should().Be((1, 1, 1, true));
        world.Log.Entries.Should().Contain(e => e.Contains("heartbeat") && e.Contains("waiting=1"));
        world.Log.Entries.Should().NotContain(e => e.Contains(OtherNumber) || e.Contains(EventCode) || e.Contains("20260930"));
        waits.ResultJson.Should().NotContain(SecondRight.ToString()).And.NotContain(EventCode);

        world.Parents.Add(new Entity("sprk_ipfamily", Family));
        var taken = await world.RunAsync();

        (Count(taken, "waiting"), Count(taken, "created")).Should().Be((0, 1));
        world.Store.All.Select(c => c.RightId).Should().BeEquivalentTo([Right, SecondRight]);
    }

    /// <summary>The question of the right's filing cannot be asked, which is not "cannot be told": the run does not succeed.</summary>
    [Theory]
    [InlineData("the family's read faults", false)]
    [InlineData("the family's read faults", true)]
    [InlineData("the event table lacks the column", false)]
    [InlineData("the event table lacks the column", true)]
    public async Task A_filing_that_could_not_be_asked_about_is_a_failed_right_and_writes_nothing(string why, bool hasACursor)
    {
        const string text = "a-text-from-dataverse";
        using var world = new OdpWorld();
        world.Rights[0]["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family);
        world.Parents.Add(new Entity("sprk_ipfamily", Family));
        world.Office.Answer = _ => FakeOffice.Json(Transactions(WatchedNumber, (EventCode, "2026-09-29")));
        var number = new WatchedAsset(Right, WatchedNumber, null, null, false);
        var lists = new ConnectorCursorStore(world.Cache);
        if (hasACursor)
            await world.RunAsync();
        var (stored, cursor) = (world.Store.All.Count, await lists.ReadAsync(OdpPollerJob.Feed.ConnectorId, number, default));
        (stored, cursor is null).Should().Be(hasACursor ? (1, false) : (0, true));
        world.Office.Answer = _ => FakeOffice.Json(Transactions(WatchedNumber, (EventCode, "2026-09-29"), (EventCode, "2026-09-30")));
        world.Log.Entries.Clear();

        if (why == "the family's read faults")
            world.FamilyFault = new TimeoutException(text);
        else
            world.FilingColumns["sprk_event"].Remove(InheritedAccessPermission.Column);
        var failed = await world.RunAsync();

        (Count(failed, "failed"), Count(failed, "waiting"), Count(failed, "events"), failed.Success).Should().Be((1, 0, 0, false));
        world.Store.All.Should().HaveCount(stored);
        (await lists.ReadAsync(OdpPollerJob.Feed.ConnectorId, number, default)).Should().BeEquivalentTo(cursor);
        (await lists.ReadUnwrittenAsync(OdpPollerJob.Feed.ConnectorId, default)).Should().ContainSingle().Which.RightId.Should().Be(Right, "its answer waits");
        world.Log.Entries.Should().NotContain(e => e.Contains(text) || e.Contains(WatchedNumber) || e.Contains("20260930"));

        world.FamilyFault = null;
        world.FilingColumns["sprk_event"].Add(InheritedAccessPermission.Column);
        (Count(await world.RunAsync(), "created")).Should().Be(hasACursor ? 1 : 2);
        (await lists.ReadUnwrittenAsync(OdpPollerJob.Feed.ConnectorId, default)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_watched_rights_query_asks_for_the_number_and_the_type_only()
    {
        using var world = new OdpWorld();

        await world.RunAsync();

        world.RightQueries.Should().ContainSingle().Which.ColumnSet.Columns.Should().BeEquivalentTo(["sprk_applicationnumbernorm", "sprk_iptype"]);
    }

    /// <summary>The row of <paramref name="holder"/> is as it would be with any other right that holds the number, or with none that is shown.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Each_of_two_rights_with_one_number_gets_its_own_candidate_and_nothing_tells_of_the_other(bool isTheFirstRestricted)
    {
        using var alone = TwoRights(OtherNumber, _ => { });
        using var shared = TwoRights(WatchedNumber, _ => { });
        foreach (var world in new[] { alone, shared })
            world.Rights[isTheFirstRestricted ? 0 : 1][InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);

        await alone.RunAsync();
        var result = await shared.RunAsync();

        shared.Store.All.Select(c => c.RightId).Should().BeEquivalentTo([Right, SecondRight]);
        foreach (var (right, other) in new[] { (Right, SecondRight), (SecondRight, Right) })
        {
            var candidate = shared.Store.All.Single(c => c.RightId == right);
            candidate.BandReasons.Should().Contain(GateCodes.RightMatchWeak, "the reason is stored");
            var shown = Shown(candidate);
            shown.Should().NotContain(GateCodes.RightMatchWeak).And.NotContain(other.ToString()).And.NotContain(other.ToString("N"));
            candidate.Sources.Should().OnlyContain(s => !s.SignalRef.Contains(other.ToString("N")));
            if (right == Right)
                shown.Should().Be(Shown(alone.Store.All.Single(c => c.RightId == right)), "the card is the same when no other right holds the number");
        }

        shared.Log.Entries.Should().NotContain(e => e.Contains(WatchedNumber) || e.Contains(GateCodes.RightMatchWeak)
            || e.Contains(Right.ToString()) && e.Contains(SecondRight.ToString()));
        result.ResultJson.Should().NotContain(Right.ToString()).And.NotContain(SecondRight.ToString()).And.NotContain(WatchedNumber);
    }

    /// <summary>The queue row and the whole card of the candidate, every part visible, with its own id taken out.</summary>
    private static string Shown(DocketCandidate candidate)
    {
        var visible = new ReviewCardVisibility([.. candidate.Facts.Select(_ => true)], true, true, [.. candidate.Sources.Select(_ => true)]);
        var today = new DateOnly(2026, 10, 16);
        return JsonSerializer.Serialize(new { row = ReviewCardBuilder.Item(candidate, today), card = ReviewCardBuilder.Card(candidate, today, visible, ReviewReviewer.None) })
            .Replace(candidate.Id.ToString(), "{candidate}");
    }

    private static OdpWorld TwoRights(string number, Action<Entity> second)
    {
        var world = new OdpWorld();
        var row = RightRow(SecondRight, number);
        second(row);
        world.Rights.Add(row);
        world.Office.Answer = request => FakeOffice.Json(Transactions(FakeOffice.NumberIn(request), (EventCode, "2026-09-30")));
        return world;
    }

    private static int Count(JobRunResult result, string name) =>
        JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("counts").GetProperty(name).GetInt32();
}
