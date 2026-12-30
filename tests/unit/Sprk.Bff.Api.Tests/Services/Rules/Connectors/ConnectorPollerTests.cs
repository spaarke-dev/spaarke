using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors;

/// <summary>spaarke-rules-engine-r1 task 502: the loop every office connector shares, with its own fetch and mapping. Numbers are invented.</summary>
public class ConnectorPollerTests
{
    private const string Connector = "test-feed";

    [Fact]
    public async Task One_right_the_store_cannot_take_does_not_stop_the_others_and_is_taken_later()
    {
        var world = new PollerWorld(rights: 4);
        world.Store.Refuses = id => id == R(2);
        world.Events[R(4)] = [];

        var first = await world.RunAsync();

        first.Requests.Should().Be(4);
        first.NotStored.Should().Be(1);
        first.Created.Should().Be(2);
        first.Success.Should().BeFalse();
        first.StopCode.Should().Be("connector.store_unavailable");
        (await world.CursorOf(2)).Should().BeNull("an event that was not stored is never marked as taken");
        (await world.CursorOf(3))!.Seen.Should().ContainSingle();
        (await world.CursorOf(4)).Should().NotBeNull("the store took events in this run, so a quiet right's window is fixed");
        (await world.RunState()).ResumeAfter.Should().BeNull("every right was tried");

        world.Store.Refuses = _ => false;
        var second = await world.RunAsync();

        second.Created.Should().Be(1);
        second.Success.Should().BeTrue();
    }

    [Fact]
    public async Task A_corrected_number_starts_its_own_cursor_and_its_events_reach_the_intake()
    {
        var world = new PollerWorld(rights: 1);
        await world.RunAsync();
        (await world.RunAsync()).Unchanged.Should().Be(0, "the same number's event is known and not submitted again");
        world.Store.All.Single().Sources.Should().ContainSingle();

        world.Numbers[R(1)] = "99990001";
        var corrected = await world.RunAsync();

        corrected.Merged.Should().Be(1, "the same code and date of another application is an event of its own");
        var sources = world.Store.All.Single().Sources;
        sources.Should().HaveCount(2);
        sources.Should().OnlyContain(s => !s.SignalRef.Contains("99990001") && !s.SignalRef.Contains(Number(1)));
        world.Store.All.Single().State.Should().Be(CandidateState.Pending, "a person still decides");
        corrected.Success.Should().BeTrue();
        Taken(await world.RunAsync()).Should().Be(0);

        world.Numbers.Clear();
        var setBack = await world.RunAsync();
        setBack.Unchanged.Should().Be(1, "a number set back starts a new window, and the candidate already cites the event");
        (setBack.Created, setBack.Merged, setBack.Success).Should().Be((0, 0, true));
        world.Store.All.Should().ContainSingle().Which.Sources.Should().HaveCount(2);
        Taken(await world.RunAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(nameof(CandidateState.Dismissed), false)]
    [InlineData(nameof(CandidateState.Corrected), true)]
    [InlineData(nameof(CandidateState.Confirmed), false)]
    public async Task A_number_set_back_brings_no_second_candidate_and_no_new_report_for_a_decided_one(string state, bool otherDate)
    {
        var world = new PollerWorld(rights: 1);
        await world.RunAsync();
        world.Numbers[R(1)] = "99990001";
        await world.RunAsync();
        var held = world.Store.All.Single();
        await world.Store.ReplaceAsync(
            held with
            {
                State = Enum.Parse<CandidateState>(state),
                OfficeDate = otherDate ? held.OfficeDate.AddDays(-1) : held.OfficeDate,
                Original = otherDate ? held : null,
            },
            held.Version,
            CancellationToken.None);

        world.Numbers.Clear();
        var setBack = await world.RunAsync();

        setBack.Unchanged.Should().Be(1);
        setBack.DecidedForEarlierNumber.Should().Be(0);
        setBack.Success.Should().BeTrue();
        world.Store.All.Should().ContainSingle().Which.State.ToString().Should().Be(state);
    }

    [Fact]
    public async Task Cache_keys_and_the_cache_s_own_log_hold_the_right_and_no_hash_of_its_number()
    {
        var kept = new Microsoft.Extensions.Caching.Memory.MemoryDistributedCacheOptions();
        var bytes = new Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache(Microsoft.Extensions.Options.Options.Create(kept));
        using var log = new LogSink();
        using var logs = new LoggerFactory([log]);
        var ids = new List<string>();
        var cache = new FaultableTenantCache(new TenantCache(bytes, logs.CreateLogger<TenantCache>())) { AfterSet = ids.Add };
        var store = new ConnectorCursorStore(cache);
        var asset = new WatchedAsset(R(1), Number(1), null, null, false);

        await store.WriteAsync(Connector, asset, new ConnectorCursor(asset.NumberHash, new DateOnly(2026, 1, 1), []), CancellationToken.None);
        await store.WriteCountedAsync(Connector, asset, ["ABC|20260930"], CancellationToken.None);
        // A value of another shape under the same keys: the cache logs the whole key and answers "nothing".
        foreach (var id in ids.ToList())
            await cache.SetAsync(EvaluateActionJobHandler.TenantKey, ConnectorCursorStore.Resource, id, ConnectorCursorStore.Version, "unreadable");

        (await store.ReadAsync(Connector, asset, CancellationToken.None)).Should().BeNull();
        (await store.ReadCountedAsync(Connector, asset, CancellationToken.None)).Should().BeEmpty();
        log.Entries.Where(e => e.Contains(R(1).ToString("N"), StringComparison.Ordinal)).Should().HaveCount(2);
        log.Entries.Concat(ids).Should().NotContain(e => e.Contains(asset.NumberHash, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(nameof(CandidateState.Dismissed), false, 1)]
    [InlineData(nameof(CandidateState.Corrected), true, 1)]
    [InlineData(nameof(CandidateState.Confirmed), false, 0)]
    public async Task An_event_of_a_corrected_number_that_joins_a_decided_candidate_is_reported_once(
        string state, bool otherDate, int reported)
    {
        var world = new PollerWorld(rights: 1);
        await world.RunAsync();
        var held = world.Store.All.Single();
        await world.Store.ReplaceAsync(
            held with
            {
                State = Enum.Parse<CandidateState>(state),
                OfficeDate = otherDate ? held.OfficeDate.AddDays(-1) : held.OfficeDate,
                Original = otherDate ? held : null,
            },
            held.Version,
            CancellationToken.None);

        world.Numbers[R(1)] = "99990001";
        var corrected = await world.RunAsync();

        corrected.DecidedForEarlierNumber.Should().Be(reported);
        corrected.Success.Should().Be(reported == 0);
        world.Log.Entries.Count(e => e.Contains(held.Id.ToString(), StringComparison.Ordinal) && e.Contains("earlier number", StringComparison.Ordinal))
            .Should().Be(reported);
        world.Log.Entries.Should().NotContain(e => e.Contains("99990001", StringComparison.Ordinal));
        (await world.RunAsync()).Success.Should().BeTrue();
    }

    [Fact]
    public void The_feed_key_differs_per_right_and_number_and_names_no_number()
    {
        var one = new WatchedAsset(R(1), Number(1), null, null, false);
        var sameNumber = one with { RightId = R(2) };

        one.FeedKey.Should().NotContain(Number(1)).And.NotBe((one with { Number = Number(2) }).FeedKey);
        sameNumber.FeedKey.Split('.')[1].Should().NotBe(one.FeedKey.Split('.')[1]);
    }

    [Fact]
    public async Task An_unmapped_event_of_a_corrected_number_is_counted_for_it()
    {
        var world = new PollerWorld(rights: 1) { ActionCode = _ => null };
        await world.RunAsync();
        await world.RunAsync();
        (await world.Unmapped()).Single().Count.Should().Be(1);

        world.Numbers[R(1)] = "99990001";
        await world.RunAsync();

        (await world.Unmapped()).Single().Count.Should().Be(2);
    }

    [Fact]
    public async Task Rights_the_store_cannot_take_end_the_run_at_the_limit_and_the_next_begins_after_the_last_one_tried()
    {
        var world = new PollerWorld(rights: 5);
        world.Store.Refuses = _ => true;

        var first = await world.RunAsync();

        first.StopCode.Should().Be("connector.store_unavailable");
        first.NotStored.Should().Be(3);
        world.Fetched.Should().Equal(R(1), R(2), R(3));
        (await world.RunState()).ResumeAfter.Should().Be(R(3));

        world.Fetched.Clear();
        await world.RunAsync();

        world.Fetched.Should().Equal(R(4), R(5), R(1));
    }

    [Fact]
    public async Task With_no_store_quiet_rights_do_not_reset_the_count_and_no_first_window_is_fixed()
    {
        var world = new PollerWorld(rights: 7);
        world.Store.Refuses = _ => true;
        foreach (var quiet in new[] { 1, 3, 5 })
            world.Events[R(quiet)] = [];

        var summary = await world.RunAsync();

        summary.StopCode.Should().Be("connector.store_unavailable");
        summary.Requests.Should().Be(6, "the third right that cannot be stored is the sixth");
        for (var right = 1; right <= 7; right++)
            (await world.CursorOf(right)).Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_exception_for_one_right_is_counted_and_the_run_goes_on(bool fromFetch)
    {
        var world = new PollerWorld(rights: 5);
        var message = $"failed for {Number(2)}";
        if (fromFetch)
            world.OnFetch = id => id == R(2) ? throw new InvalidOperationException(message) : null;
        else
            world.OnMap = id => { if (id == R(2)) throw new InvalidOperationException(message); };

        var summary = await world.RunAsync();

        summary.Failed.Should().Be(1);
        summary.Created.Should().Be(4);
        summary.Success.Should().BeFalse();
        (await world.CursorOf(2)).Should().BeNull();
        var warning = world.Log.Entries.Where(e => e.Contains(R(2).ToString(), StringComparison.Ordinal) && e.Contains("Warning", StringComparison.Ordinal));
        warning.Should().ContainSingle().Which.Should().Contain("InvalidOperationException");
        world.Log.Entries.Should().NotContain(e => e.Contains(Number(2), StringComparison.Ordinal), "a message can quote the number");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Failures_in_a_row_end_the_run_and_the_next_goes_on_after_the_last_one(bool throwing)
    {
        var world = new PollerWorld(rights: 5);
        world.OnFetch = _ => throwing
            ? throw new InvalidOperationException("boom")
            : ConnectorFetch.Of(ConnectorFetchState.Failed, "test.failed");

        var summary = await world.RunAsync();

        summary.StopCode.Should().Be("connector.too_many_failures");
        summary.Failed.Should().Be(3);
        summary.Requests.Should().Be(3);

        world.OnFetch = _ => null;
        world.Fetched.Clear();
        await world.RunAsync();

        world.Fetched.Should().Equal(R(4), R(5), R(1), R(2), R(3));
    }

    [Fact]
    public async Task The_resume_point_is_saved_after_every_right()
    {
        var world = new PollerWorld(rights: 3);
        var seen = new List<Guid?>();
        world.OnFetch = _ =>
        {
            seen.Add(world.RunState().GetAwaiter().GetResult().ResumeAfter);
            return null;
        };

        await world.RunAsync();

        seen.Should().Equal(null, R(1), R(2));
        (await world.RunState()).ResumeAfter.Should().BeNull("a run that got round them all starts from the beginning");
    }

    [Fact]
    public async Task A_cancelled_run_saves_where_it_got_to_under_a_token_that_is_not_cancelled()
    {
        var world = new PollerWorld(rights: 4);
        using var stop = new CancellationTokenSource();
        world.Cache.AfterSet = id => { if (id.Contains($":right:{R(2):N}", StringComparison.Ordinal)) stop.Cancel(); };

        await FluentActions.Awaiting(() => world.RunAsync(stop.Token)).Should().ThrowAsync<OperationCanceledException>();

        (await world.RunState()).ResumeAfter.Should().Be(R(2));
        world.Fetched.Should().Equal(R(1), R(2));
    }

    [Fact]
    public async Task A_run_cancelled_during_a_429_wait_keeps_the_wait()
    {
        var world = new PollerWorld(rights: 2);
        using var stop = new CancellationTokenSource();
        world.OnFetch = _ =>
        {
            stop.Cancel();
            return ConnectorFetch.Of(ConnectorFetchState.RateLimited, retryAfter: TimeSpan.FromSeconds(30));
        };
        var now = world.Time.GetUtcNow();
        world.Time.Frozen = true;

        await FluentActions.Awaiting(() => world.RunAsync(stop.Token)).Should().ThrowAsync<OperationCanceledException>();

        (await world.RunState()).NotBefore.Should().Be(now.AddSeconds(30));
    }

    [Fact]
    public async Task A_run_ends_at_its_time_limit_and_the_next_goes_on()
    {
        var world = new PollerWorld(rights: 4) { MaxRunTime = TimeSpan.FromMinutes(10) };
        world.OnFetch = _ =>
        {
            world.Time.Advance(TimeSpan.FromMinutes(6));
            return null;
        };

        var first = await world.RunAsync();

        first.StopCode.Should().Be("connector.time_limit");
        first.Success.Should().BeTrue();
        first.Requests.Should().Be(2);

        world.Fetched.Clear();
        await world.RunAsync();

        world.Fetched.Should().Equal(R(3), R(4));
    }

    [Theory]
    [InlineData(5, 0, "connector.all_no_record")]
    [InlineData(4, 0, null)]
    [InlineData(5, 1, null)]
    public async Task A_run_where_every_one_of_five_or_more_requests_is_no_record_does_not_succeed(int rights, int found, string? code)
    {
        var world = new PollerWorld(rights);
        world.OnFetch = id => id == R(1) && found == 1 ? null : ConnectorFetch.Of(ConnectorFetchState.NoRecord);

        var summary = await world.RunAsync();

        summary.StopCode.Should().Be(code);
        summary.Success.Should().Be(code is null);
        (await world.RunState()).ResumeAfter.Should().BeNull();
    }

    [Theory]
    [InlineData(10 * 24 * 60, 24 * 60, true)]
    [InlineData(120, 120, true)]
    [InlineData(30, 30, false)]
    public async Task The_wait_kept_after_a_429_is_at_most_a_day_and_a_long_one_is_a_warning(int askedMinutes, int keptMinutes, bool warned)
    {
        var world = new PollerWorld(rights: 1);
        world.OnFetch = _ => ConnectorFetch.Of(ConnectorFetchState.RateLimited, retryAfter: TimeSpan.FromMinutes(askedMinutes));
        var now = world.Time.GetUtcNow();

        await world.RunAsync();

        (await world.RunState()).NotBefore.Should().Be(now.AddMinutes(keptMinutes));
        world.Log.Entries.Any(e => e.Contains("Warning", StringComparison.Ordinal) && e.Contains("asked for a wait", StringComparison.Ordinal))
            .Should().Be(warned);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("write")]
    public async Task A_cursor_store_fault_ends_the_run_and_it_does_not_succeed(string fault)
    {
        var world = new PollerWorld(rights: 3);
        bool OfRight2(string id) => id.Contains($":right:{R(2):N}", StringComparison.Ordinal);
        if (fault == "read")
            world.Cache.FailGet = OfRight2;
        else
            world.Cache.FailSet = OfRight2;

        var summary = await world.RunAsync();

        summary.StopCode.Should().Be("connector.cursor_unavailable");
        summary.Success.Should().BeFalse();
        world.Fetched.Should().NotContain(R(3));
        (await world.RunState()).ResumeAfter.Should().Be(R(1));
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("unmapped")]
    public async Task An_event_refused_or_unmapped_is_offered_again_and_taken_when_it_maps(string first)
    {
        var world = new PollerWorld(rights: 1);
        world.ActionCode = _ => first == "refused" ? "not a code" : null;

        var before = await world.RunAsync();

        before.Created.Should().Be(0);
        (first == "refused" ? before.Refused : before.Unmapped).Should().Be(1);
        (await world.CursorOf(1))!.Seen.Should().BeEmpty();

        world.ActionCode = _ => PollerWorld.Action;
        var after = await world.RunAsync();

        after.Created.Should().Be(1);
        (await world.CursorOf(1))!.Seen.Should().ContainSingle();
    }

    // ── The unmapped list ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_unmapped_code_is_listed_with_each_event_counted_once_and_no_right_or_number()
    {
        var world = new PollerWorld(rights: 2) { ActionCode = _ => null };
        world.Events[R(1)] = [Event("XYZ", 1), Event("XYZ", 2)];
        world.Events[R(2)] = [Event("XYZ", 1)];
        var day = DateOnly.FromDateTime(world.Time.GetUtcNow().UtcDateTime);

        await world.RunAsync();
        world.Time.Advance(TimeSpan.FromDays(1));
        await world.RunAsync();

        var listed = (await world.Unmapped()).Should().ContainSingle().Subject;
        listed.Code.Should().Be("XYZ");
        listed.Count.Should().Be(3);
        listed.FirstSeen.Should().Be(day);
        listed.LastSeen.Should().Be(day.AddDays(1));
        world.Log.Entries.Where(e => e.Contains("new to the unmapped list", StringComparison.Ordinal))
            .Should().ContainSingle().Which.Should().Contain("Warning").And.Contain("XYZ");
        var text = JsonSerializer.Serialize(await world.Unmapped());
        text.Should().NotContain(R(1).ToString()).And.NotContain(R(1).ToString("N")).And.NotContain(Number(1));
    }

    [Fact]
    public async Task A_code_leaves_the_list_once_it_maps()
    {
        var world = new PollerWorld(rights: 1) { ActionCode = _ => null };
        await world.RunAsync();
        (await world.Unmapped()).Should().ContainSingle();

        world.ActionCode = _ => PollerWorld.Action;
        await world.RunAsync();

        (await world.Unmapped()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_code_that_maps_for_one_kind_of_right_stays_listed_for_the_kind_it_does_not()
    {
        var world = new PollerWorld(rights: 2) { MaxRequestsPerRun = 1 };
        world.Designs.Add(R(2));
        world.ActionCode = id => id == R(2) ? null : PollerWorld.Action;

        await world.RunAsync(); // the patent
        await world.RunAsync(); // the design
        world.Events[R(1)] = [Event("ABC", 30), Event("ABC", 29)];
        await world.RunAsync(); // the patent again, with a new event of the code

        (await world.Unmapped()).Should().ContainSingle().Which.Count.Should().Be(1);
        world.Log.Entries.Count(e => e.Contains("new to the unmapped list", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public async Task A_code_one_right_places_and_another_of_its_kind_does_not_stays_listed()
    {
        var world = new PollerWorld(rights: 2);
        world.ActionCode = id => id == R(1) ? null : PollerWorld.Action;

        await world.RunAsync();

        (await world.Unmapped()).Should().ContainSingle().Which.Code.Should().Be("ABC");
    }

    [Fact]
    public async Task The_unmapped_list_holds_at_most_200_codes()
    {
        var world = new PollerWorld(rights: 1) { ActionCode = _ => null };
        world.Events[R(1)] = [.. Enumerable.Range(1, 205).Select(i => Event($"C{i:D3}", 1))];

        await world.RunAsync();

        (await world.Unmapped()).Should().HaveCount(200);
        world.Log.Entries.Count(e => e.Contains("unmapped list is full", StringComparison.Ordinal)).Should().Be(1);
    }

    // ── An answer is written only when the row's Access Permission can be told ─────────────────────────────────────

    [Fact]
    public async Task While_the_access_permission_cannot_be_told_nothing_of_the_answer_is_kept_or_logged_and_a_later_run_takes_it()
    {
        var world = new PollerWorld(rights: 3) { ActionCode = id => id == R(2) ? null : PollerWorld.Action, CanBeTold = id => id != R(2) };
        world.OnFetch = id => id == R(2)
            ? new ConnectorFetch(ConnectorFetchState.Ok, [Event("XYZ", 30), Event("XYZ", 29)], Malformed: 1)
            : null;

        var first = await world.RunAsync();

        (first.Waiting, first.Created, first.Polled, first.Failed, first.Success).Should().Be((1, 2, 2, 0, true));
        (first.Events, first.Unmapped, first.Malformed, first.UnmappedCodes.Count).Should().Be((2, 0, 0, 0), "nothing of the answer that waits is counted");
        world.Fetched.Should().Equal(R(1), R(2), R(3));
        (await world.CursorOf(2)).Should().BeNull();
        (await world.Counted(2)).Should().BeEmpty();
        (await world.Unmapped()).Should().BeEmpty();
        world.Store.All.Should().NotContain(c => c.RightId == R(2));
        world.Log.Entries.Should().NotContain(e => e.Contains("XYZ") || e.Contains("20260930") || e.Contains(R(2).ToString()) || e.Contains(Number(2)));

        world.CanBeTold = _ => true;
        world.ActionCode = _ => PollerWorld.Action;
        var second = await world.RunAsync();

        (second.Waiting, second.Created, second.Malformed).Should().Be((0, 2, 1));
        (await world.CursorOf(2))!.Seen.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_right_with_a_cursor_keeps_it_while_a_new_event_waits()
    {
        var world = new PollerWorld(rights: 1);
        await world.RunAsync();
        var before = await world.CursorOf(1);
        world.Events[R(1)] = [Event("ABC", 30), Event("ABC", 29)];
        world.CanBeTold = _ => false;

        (await world.RunAsync()).Waiting.Should().Be(1);

        (await world.CursorOf(1)).Should().BeEquivalentTo(before);
        world.CanBeTold = _ => true;
        (await world.RunAsync()).Created.Should().Be(1);
    }

    [Theory]
    [InlineData("nothing", false)]
    [InlineData("a known event", false)]
    [InlineData("an event before the window", false)]
    [InlineData("a new event", true)]
    [InlineData("an item that cannot be read", true)]
    public async Task The_question_is_asked_only_when_the_answer_brings_something(string brings, bool isAsked)
    {
        var world = new PollerWorld(rights: 1);
        await world.RunAsync();
        world.Questions.Should().Equal([R(1)], "a right with no cursor gets its first window");
        world.Questions.Clear();
        world.OnFetch = _ => brings switch
        {
            "nothing" => new ConnectorFetch(ConnectorFetchState.Ok, []),
            "a known event" => new ConnectorFetch(ConnectorFetchState.Ok, [Event("ABC", 30)]),
            "an event before the window" => new ConnectorFetch(ConnectorFetchState.Ok, [new OfficeEvent("ABC", new DateOnly(2020, 1, 1))]),
            "a new event" => new ConnectorFetch(ConnectorFetchState.Ok, [Event("ABC", 29)]),
            _ => new ConnectorFetch(ConnectorFetchState.Ok, [], Malformed: 1),
        };

        await world.RunAsync();

        world.Questions.Should().HaveCount(isAsked ? 1 : 0);
    }

    [Fact]
    public async Task Rights_that_wait_neither_end_the_run_nor_keep_a_quiet_right_from_its_turn()
    {
        var world = new PollerWorld(rights: 6) { CanBeTold = id => id == R(6), MaxRequestsPerRun = 5 };

        var first = await world.RunAsync();

        (first.Waiting, first.Failed, first.NotStored, first.StopCode, first.Success).Should().Be((5, 0, 0, "connector.request_limit", true));
        (await world.RunState()).ResumeAfter.Should().Be(R(5), "the resume point goes on");

        (await world.RunAsync()).Created.Should().Be(1);
        world.Fetched[5].Should().Be(R(6));
    }

    [Fact]
    public async Task A_right_that_waits_is_no_failure_between_two_that_fail()
    {
        var world = new PollerWorld(rights: 4) { CanBeTold = _ => false };
        world.OnFetch = id => id == R(3) ? null : ConnectorFetch.Of(ConnectorFetchState.Failed, "test.failed");

        var summary = await world.RunAsync();

        (summary.Requests, summary.Failed, summary.Waiting, summary.StopCode).Should().Be((4, 3, 1, null));
    }

    [Fact]
    public async Task A_question_that_faults_counts_as_a_right_that_could_not_be_read()
    {
        var world = new PollerWorld(rights: 5) { CanBeTold = _ => throw new InvalidOperationException($"no answer for {Number(1)}") };

        var summary = await world.RunAsync();

        (summary.StopCode, summary.Failed, summary.Waiting, summary.Success).Should().Be(("connector.too_many_failures", 3, 0, false));
        world.Store.All.Should().BeEmpty();
        (await world.CursorOf(1)).Should().BeNull();
        world.Log.Entries.Should().NotContain(e => e.Contains(Number(1)) || e.Contains("ABC"));
    }

    [Fact]
    public async Task An_answer_the_store_cannot_take_leaves_nothing_of_itself_either()
    {
        var world = new PollerWorld(rights: 1);
        world.Events[R(1)] = [Event("XYZ", 1), Event("ABC", 30)];
        world.CodeOf = e => e.Code == "XYZ" ? null : PollerWorld.Action;
        world.Store.Refuses = _ => true;

        var refused = await world.RunAsync();

        (refused.NotStored, refused.Events, refused.Unmapped, refused.UnmappedCodes.Count).Should().Be((1, 0, 0, 0));
        (await world.Unmapped()).Should().BeEmpty();
        (await world.Counted(1)).Should().BeEmpty();
        world.Log.Entries.Should().NotContain(e => e.Contains("XYZ"));

        world.Store.Refuses = _ => false;
        await world.RunAsync();

        (await world.Unmapped()).Should().ContainSingle().Which.Code.Should().Be("XYZ");
        (await world.Counted(1)).Should().ContainSingle();
    }

    // ── Rights whose answer could not be written ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_right_whose_answer_could_not_be_written_is_listed_from_the_first_day_until_an_answer_is_written()
    {
        var world = new PollerWorld(rights: 2) { CanBeTold = id => id != R(2) };
        var first = world.Today;
        await world.RunAsync();
        world.Time.Advance(TimeSpan.FromDays(3));
        world.CanBeTold = _ => true;
        world.Store.Refuses = id => id == R(2);
        await world.RunAsync();

        (await world.Unwritten()).Should().Equal(world.Listed(2, first));
        JsonSerializer.Serialize(await world.Unwritten()).Should().NotContain(Number(2), "a right and a day, no number and no reason");

        world.Store.Refuses = _ => false;
        await world.RunAsync();
        (await world.Unwritten()).Should().BeEmpty();

        world.Events[R(2)] = [Event("ABC", 30), Event("ABC", 29)];
        world.CanBeTold = _ => false;
        await world.RunAsync();
        (await world.Unwritten()).Should().Equal([world.Listed(2, first.AddDays(3))], "a new wait has a new first day");
    }

    [Theory]
    [InlineData("not read", true)]
    [InlineData("no record", true)]
    [InlineData("nothing new", false)]
    public async Task Only_an_answer_with_nothing_left_to_write_takes_a_right_off_the_list(string next, bool isListed)
    {
        var world = new PollerWorld(rights: 1);
        await world.RunAsync();
        world.Events[R(1)] = [Event("ABC", 29)];
        world.CanBeTold = _ => false;
        await world.RunAsync();
        world.OnFetch = _ => next switch
        {
            "not read" => ConnectorFetch.Of(ConnectorFetchState.Failed, "test.failed"),
            "no record" => ConnectorFetch.Of(ConnectorFetchState.NoRecord),
            _ => new ConnectorFetch(ConnectorFetchState.Ok, []),
        };

        await world.RunAsync();

        (await world.Unwritten()).Should().HaveCount(isListed ? 1 : 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // nothing is watched any more
    public async Task A_right_that_is_no_longer_watched_leaves_the_list_at_the_start_of_the_next_run(bool all)
    {
        var world = new PollerWorld(rights: 2) { CanBeTold = _ => false };
        await world.RunAsync();
        (await world.Unwritten()).Should().HaveCount(2);

        world.Gone.UnionWith(all ? [R(1), R(2)] : [R(1)]);
        await world.RunAsync();

        (await world.Unwritten()).Select(e => e.RightId).Should().Equal(all ? [] : [R(2)]);
    }

    [Fact]
    public async Task The_list_holds_at_most_2000_rights_the_oldest_stay_and_a_run_that_leaves_rights_out_says_so_once()
    {
        const int most = 2_000;
        var world = new PollerWorld(rights: most + 3) { CanBeTold = _ => false, MaxRequestsPerRun = most + 3 };
        await world.ListAsync(Enumerable.Range(1, most - 1));
        const string limit = "(2000)";

        world.OnFetch = id => id.CompareTo(R(most)) > 0 ? new ConnectorFetch(ConnectorFetchState.Ok, []) : null;
        await world.RunAsync();
        (await world.Unwritten()).Should().HaveCount(most);
        world.Log.Entries.Should().NotContain(e => e.Contains(limit), "no right was left out");

        world.OnFetch = _ => null;
        world.Events[R(most + 1)] = world.Events[R(most + 2)] = world.Events[R(most + 3)] = [Event("ABC", 30), Event("ABC", 29)];
        await world.RunAsync();

        (await world.Unwritten()).Select(e => e.RightId).Should().Equal(Enumerable.Range(1, most).Select(R));
        world.Log.Entries.Should().ContainSingle(e => e.Contains(limit)).Which.Should().NotContain("50200000-", "the connector and the limit only");
    }

    [Theory]
    [InlineData("cannot be told")]
    [InlineData("not stored")]
    [InlineData("the question faults")]
    [InlineData("not mapped")]
    public async Task A_right_with_no_cursor_keeps_the_window_of_the_day_its_answer_first_could_not_be_written(string why)
    {
        var world = new PollerWorld(rights: 1);
        var first = world.Today;
        world.Events[R(1)] = [new OfficeEvent("ABC", first.AddDays(-180)), new OfficeEvent("ABC", first.AddDays(-184))];
        world.CanBeTold = _ => why == "the question faults" ? throw new InvalidOperationException("no answer") : why != "cannot be told";
        world.CodeOf = _ => why == "not mapped" ? throw new InvalidOperationException("no map") : PollerWorld.Action;
        world.Store.Refuses = _ => why == "not stored";
        await world.RunAsync();
        world.Time.Advance(TimeSpan.FromDays(8));
        await world.RunAsync();
        (await world.Unwritten()).Should().Equal([world.Listed(1, first)], "it is listed from the first day, whatever the reason");
        world.CanBeTold = _ => true;
        world.CodeOf = _ => PollerWorld.Action;
        world.Store.Refuses = _ => false;

        (await world.RunAsync()).Created.Should().Be(1, "the event was in the window on the first day");

        world.Store.All.Should().ContainSingle().Which.OfficeDate.Should().Be(first.AddDays(-180));
        (await world.CursorOf(1))!.Since.Should().Be(first.AddDays(-183), "the cursor keeps that start");
        (await world.Unwritten()).Should().BeEmpty();
    }

    [Fact]
    public async Task While_a_first_window_is_held_the_right_stays_on_the_list_and_keeps_its_start()
    {
        var world = new PollerWorld(rights: 2) { CanBeTold = id => id != R(1), CodeOf = e => e.Code == "XYZ" ? null : PollerWorld.Action };
        var first = world.Today;
        world.Events[R(1)] = [new OfficeEvent("XYZ", first.AddDays(-180))];
        world.Store.Refuses = _ => true;
        await world.RunAsync();

        // The store takes nothing in the whole run, so no first window is written: not the one of the unplaced event either.
        world.Time.Advance(TimeSpan.FromDays(5));
        world.CanBeTold = _ => true;
        await world.RunAsync();
        (await world.CursorOf(1)).Should().BeNull();
        (await world.Unwritten()).Should().Contain(world.Listed(1, first));

        world.Store.Refuses = _ => false;
        world.CodeOf = _ => PollerWorld.Action;
        (await world.RunAsync()).Created.Should().Be(2);
        (await world.CursorOf(1))!.Since.Should().Be(first.AddDays(-183));
        (await world.Unwritten()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_right_leaves_the_list_with_the_first_window_that_is_written_at_the_end_of_the_run()
    {
        var world = new PollerWorld(rights: 1) { CanBeTold = _ => false };
        var first = world.Today;
        await world.RunAsync();
        world.Time.Advance(TimeSpan.FromDays(5));
        world.Events[R(1)] = [];

        await world.RunAsync();

        (await world.CursorOf(1))!.Since.Should().Be(first.AddDays(-183));
        (await world.Unwritten()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("nothing", false)]
    [InlineData("an event", true)]
    [InlineData("an item that cannot be read", true)]
    public async Task A_right_with_no_cursor_waits_only_for_an_answer_that_holds_something(string holds, bool waits)
    {
        var world = new PollerWorld(rights: 1) { CanBeTold = _ => false };
        world.OnFetch = _ => holds switch
        {
            "nothing" => new ConnectorFetch(ConnectorFetchState.Ok, []),
            "an event" => new ConnectorFetch(ConnectorFetchState.Ok, [Event("ABC", 30)]),
            _ => new ConnectorFetch(ConnectorFetchState.Ok, [], Malformed: 1),
        };

        var summary = await world.RunAsync();

        summary.Waiting.Should().Be(waits ? 1 : 0);
        (await world.Unwritten()).Should().HaveCount(waits ? 1 : 0);
        (await world.CursorOf(1) is null).Should().Be(waits, "an empty answer fixes the first window as before");
    }

    [Fact]
    public async Task A_corrected_number_takes_the_right_off_the_list_and_starts_a_day_of_its_own()
    {
        var world = new PollerWorld(rights: 2) { CanBeTold = _ => false };
        var first = world.Today;
        await world.RunAsync();
        world.Time.Advance(TimeSpan.FromDays(3));
        world.OnFetch = _ => ConnectorFetch.Of(ConnectorFetchState.NoRecord);
        await world.RunAsync();
        (await world.Unwritten()).Should().Equal([world.Listed(1, first), world.Listed(2, first)], "no record for an unchanged number changes nothing");

        world.Numbers[R(1)] = "99990001";
        await world.RunAsync();
        (await world.Unwritten()).Should().Equal([world.Listed(2, first)], "the entry was of the earlier number");

        world.OnFetch = _ => null;
        await world.RunAsync();
        (await world.Unwritten()).Should().Equal(world.Listed(2, first), world.Listed(1, first.AddDays(3)));
        JsonSerializer.Serialize(await world.Unwritten()).Should().NotContain("99990001");
    }

    [Theory]
    [InlineData("read")]
    [InlineData("write")]
    public async Task A_fault_of_the_list_ends_the_run_and_it_does_not_succeed(string fault)
    {
        var world = new PollerWorld(rights: 2) { CanBeTold = _ => false };
        static bool OfTheList(string id) => id.EndsWith(":unwritten", StringComparison.Ordinal);
        if (fault == "read")
            world.Cache.FailGet = OfTheList;
        else
            world.Cache.FailSet = OfTheList;

        var summary = await world.RunAsync();

        (summary.StopCode, summary.Success).Should().Be(("connector.cursor_unavailable", false));
        world.Fetched.Should().HaveCount(fault == "read" ? 0 : 1);
    }

    // ── Support ──────────────────────────────────────────────────────────────────────────────────────────────────

    private static int Taken(ConnectorPollSummary summary) => summary.Created + summary.Merged + summary.Unchanged;

    private static Guid R(int right) => Guid.Parse($"50200000-0000-4000-8000-{right:D12}");

    private static string Number(int right) => $"9900{right:D4}";

    private static OfficeEvent Event(string code, int day) => new(code, new DateOnly(2026, 9, day));

    private sealed class PollerWorld
    {
        internal const string Action = "US.PAT.OA.NONFINAL.MAILED";

        private readonly int _rights;
        private readonly LoggerFactory _logs;

        internal PollerWorld(int rights)
        {
            _rights = rights;
            _logs = new LoggerFactory([Log]);
            Cache = new FaultableTenantCache(FeedWorld.NewCache());
            Cursors = new ConnectorCursorStore(Cache);
        }

        internal LogSink Log { get; } = new();

        internal InstantTime Time { get; } = new();

        internal FaultableTenantCache Cache { get; }

        internal ConnectorCursorStore Cursors { get; }

        internal RefusingStore Store { get; } = new();

        /// <summary>The notices and the register. Who is told of a decided candidate is in <c>CandidateNoticeTests.Joined.cs</c>.</summary>
        internal CandidateWorld Notices { get; } = new();

        internal Dictionary<Guid, OfficeEvent[]> Events { get; } = [];

        internal HashSet<Guid> Designs { get; } = [];

        internal List<Guid> Fetched { get; } = [];

        internal Func<Guid, ConnectorFetch?> OnFetch { get; set; } = _ => null;

        /// <summary>The rights whose Access Permission was asked for, in order.</summary>
        internal List<Guid> Questions { get; } = [];

        internal Func<Guid, bool> CanBeTold { get; set; } = _ => true;

        internal Action<Guid> OnMap { get; set; } = _ => { };

        internal Func<Guid, string?> ActionCode { get; set; } = _ => Action;

        /// <summary>The Action type by event; when set, instead of <see cref="ActionCode"/>.</summary>
        internal Func<OfficeEvent, string?>? CodeOf { get; set; }

        internal int MaxRequestsPerRun { get; init; } = 100;

        internal TimeSpan MaxRunTime { get; init; } = TimeSpan.FromMinutes(30);

        internal Task<ConnectorPollSummary> RunAsync(CancellationToken ct = default)
        {
            var poller = new ConnectorPoller(
                Cursors, new CandidateIntake(Store, _logs.CreateLogger<CandidateIntake>()), Notices.Notifier(new FakeCandidateAccess()), Time,
                _logs.CreateLogger<ConnectorPoller>());
            var assets = Enumerable.Range(1, _rights).Select(Asset).Where(a => !Gone.Contains(a.RightId)).ToList();

            return poller.RunAsync(
                Connector,
                assets,
                _ => Task.FromResult<string?>(null),
                (asset, _) =>
                {
                    Fetched.Add(asset.RightId);
                    var events = Events.TryGetValue(asset.RightId, out var own) ? own : [Event("ABC", 30)];
                    return Task.FromResult(OnFetch(asset.RightId) ?? new ConnectorFetch(ConnectorFetchState.Ok, events));
                },
                (asset, _) =>
                {
                    Questions.Add(asset.RightId);
                    return Task.FromResult(CanBeTold(asset.RightId));
                },
                (asset, officeEvent, source) =>
                {
                    OnMap(asset.RightId);
                    return (CodeOf is null ? ActionCode(asset.RightId) : CodeOf(officeEvent)) is not { } code
                        ? null
                        : new CandidateSignal
                        {
                            Source = source,
                            RightId = asset.RightId,
                            Resolution = new CandidateResolution(code, ResolutionMethod.Code),
                            OfficeDate = officeEvent.Date,
                        };
                },
                new ConnectorLimits(MaxRequestsPerRun, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60), 183, 3, MaxRunTime),
                ct);
        }

        internal Dictionary<Guid, string> Numbers { get; } = [];

        /// <summary>Rights that are not watched any more.</summary>
        internal HashSet<Guid> Gone { get; } = [];

        internal DateOnly Today => DateOnly.FromDateTime(Time.GetUtcNow().UtcDateTime);

        internal Task<IReadOnlyList<ConnectorUnwritten>> Unwritten() => Cursors.ReadUnwrittenAsync(Connector, CancellationToken.None);

        /// <summary>The list's entry of a right, for its present number.</summary>
        internal ConnectorUnwritten Listed(int right, DateOnly since) => new(R(right), Asset(right).NumberHash, since);

        internal Task ListAsync(IEnumerable<int> rights) =>
            Cursors.WriteUnwrittenAsync(Connector, [.. rights.Select(r => Listed(r, Today.AddDays(-1)))], CancellationToken.None);

        private WatchedAsset Asset(int right) => new(
            R(right), Numbers.GetValueOrDefault(R(right), Number(right)), Designs.Contains(R(right)) ? ContentIpType.Design : ContentIpType.Patent, "UTIL", false);

        internal Task<ConnectorCursor?> CursorOf(int right) => Cursors.ReadAsync(Connector, Asset(right), CancellationToken.None);

        internal Task<IReadOnlyList<string>> Counted(int right) => Cursors.ReadCountedAsync(Connector, Asset(right), CancellationToken.None);

        internal Task<ConnectorRunState> RunState() => Cursors.ReadRunStateAsync(Connector, CancellationToken.None);

        internal Task<IReadOnlyList<UnmappedCode>> Unmapped() => Cursors.ReadUnmappedAsync(Connector, CancellationToken.None);
    }

    /// <summary>A candidate store that cannot take the rows of some rights.</summary>
    private sealed class RefusingStore : ICandidateStore
    {
        private readonly InMemoryCandidateStore _inner = new();

        internal Func<Guid, bool> Refuses { get; set; } = _ => false;

        internal IReadOnlyList<DocketCandidate> All => _inner.All;

        public Task<DocketCandidate?> FindAsync(Guid id, CancellationToken ct) => _inner.FindAsync(id, ct);

        public Task<DocketCandidate?> FindByKeyAsync(CandidateKey key, CancellationToken ct) => _inner.FindByKeyAsync(key, ct);

        public Task<CandidateStoreResult> CreateAsync(DocketCandidate candidate, CancellationToken ct) =>
            Refuses(candidate.RightId) ? throw new TimeoutException() : _inner.CreateAsync(candidate, ct);

        public Task<CandidateStoreResult> ReplaceAsync(DocketCandidate candidate, int expectedVersion, CancellationToken ct) =>
            _inner.ReplaceAsync(candidate, expectedVersion, ct);

        public Task<CandidatePage> QueryAsync(CandidateQuery query, CancellationToken ct) => _inner.QueryAsync(query, ct);

        public Task<CandidateCases> CasesAsync(CancellationToken ct) => _inner.CasesAsync(ct);
    }
}
