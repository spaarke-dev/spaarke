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
        var cache = new FaultableCache(new TenantCache(bytes, logs.CreateLogger<TenantCache>())) { AfterSet = ids.Add };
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

    // ── Asked again before a request ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_answer_counts_for_two_minutes_the_wait_before_sending_included()
    {
        var world = new PollerWorld(rights: 4);
        world.OnFetch = right =>
        {
            // 119 s + the 1 s interval still counts for right 2; right 3 comes a second later.
            world.Time.Advance(right == R(1) ? TimeSpan.FromSeconds(119) : TimeSpan.FromSeconds(1));
            return null;
        };

        await world.RunAsync();

        world.Fetched.Should().Equal(R(1), R(2), R(3), R(4));
        world.Rechecks.Select(g => g[0]).Should().Equal(R(1), R(3));
    }

    [Theory]
    [InlineData(1, 100, 30, 50)] // the largest group
    [InlineData(1, 7, 30, 7)] // the requests left in the run
    [InlineData(10, 100, 30, 11)] // what is reached in two minutes
    [InlineData(60, 100, 30, 1)] // the longest interval
    [InlineData(1, 100, 1, 50)]
    [InlineData(10, 100, 1, 5)] // the time left in the run
    public async Task A_group_holds_only_rights_the_run_can_reach_while_the_answer_counts(int interval, int requests, int runMinutes, int size)
    {
        var world = new PollerWorld(rights: 120)
        {
            MinRequestInterval = TimeSpan.FromSeconds(interval),
            MaxRequestsPerRun = requests,
            MaxRunTime = TimeSpan.FromMinutes(runMinutes),
        };

        await world.RunAsync();

        world.Rechecks[0].Should().HaveCount(size);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(60)]
    public async Task No_request_starts_more_than_two_minutes_after_the_check_whatever_the_interval(int interval)
    {
        var world = new PollerWorld(rights: 20) { MinRequestInterval = TimeSpan.FromSeconds(interval), MaxRunTime = TimeSpan.FromHours(1) };
        var checkedAt = world.Time.GetUtcNow();
        var oldest = TimeSpan.Zero;
        world.OnRecheck = next =>
        {
            checkedAt = world.Time.GetUtcNow();
            return new WatchedRights(next, 0, false);
        };
        world.OnFetch = _ =>
        {
            world.Time.Advance(TimeSpan.FromSeconds(interval)); // the client's wait before it sends
            var age = world.Time.GetUtcNow() - checkedAt;
            oldest = age > oldest ? age : oldest;
            world.Time.Advance(TimeSpan.FromSeconds(7));
            return null;
        };

        await world.RunAsync();

        world.Fetched.Should().HaveCount(20);
        oldest.Should().BeLessThanOrEqualTo(TimeSpan.FromMinutes(2));
    }

    [Theory]
    [InlineData(true)] // still counts after the wait
    [InlineData(false)]
    public async Task The_retry_after_a_429_is_covered_too(bool shortWait)
    {
        var world = new PollerWorld(rights: 2) { MinRequestInterval = TimeSpan.FromSeconds(shortWait ? 1 : 65) };
        world.OnFetch = right => right == R(1) && world.Fetched.Count == 1
            ? ConnectorFetch.Of(ConnectorFetchState.RateLimited, retryAfter: TimeSpan.FromSeconds(60))
            : null;
        world.OnRecheck = next => new WatchedRights([.. next.Where(a => a.RightId != R(1) || world.Fetched.Count == 0)], 0, false);

        var summary = await world.RunAsync();

        world.Fetched.Should().Equal(shortWait ? [R(1), R(1), R(2)] : [R(1), R(2)]);
        summary.LeftOut.Should().Be(shortWait ? 0 : 1);
        (await world.CursorOf(1) is null).Should().Be(!shortWait);
        summary.Success.Should().BeTrue();
    }

    [Theory]
    [InlineData("number")]
    [InlineData("type")]
    [InlineData("gone")]
    public async Task A_right_that_does_not_come_back_as_it_was_is_not_asked_about(string change)
    {
        var world = new PollerWorld(rights: 3);
        world.OnRecheck = next => new WatchedRights(
            [.. next.Where(a => change != "gone" || a.RightId != R(2)).Select(a => a.RightId != R(2) ? a : change switch
            {
                "number" => a with { Number = Number(9) },
                "type" => a with { IpType = ContentIpType.Design },
                _ => a,
            })],
            0,
            false);

        var summary = await world.RunAsync();

        world.Fetched.Should().Equal(R(1), R(3));
        summary.Watched.Should().Be(2);
        summary.LeftOut.Should().Be(1);
        summary.Success.Should().BeTrue();
        (await world.CursorOf(2)).Should().BeNull();
        world.Log.Entries.Should().NotContain(e => e.Contains(Number(2)) || e.Contains(Number(9)));
    }

    [Theory]
    [InlineData("faults")]
    [InlineData("timeout")]
    [InlineData("not made")]
    [InlineData("too slow")]
    public async Task A_check_that_cannot_be_made_asks_nothing_and_moves_no_cursor_and_the_next_run_takes_the_rights(string problem)
    {
        var world = new PollerWorld(rights: 3);
        world.OnRecheck = next =>
        {
            if (problem == "too slow")
                world.Time.Advance(TimeSpan.FromMinutes(3));
            return problem switch
            {
                "faults" => throw new InvalidOperationException($"right {next[0].Number} could not be read"),
                "timeout" => throw new TaskCanceledException(),
                _ => new WatchedRights(next, 0, problem == "not made"),
            };
        };

        var failed = await world.RunAsync();

        world.Fetched.Should().BeEmpty();
        world.Rechecks.Should().ContainSingle("a right whose check failed is not taken up again in the run");
        failed.Requests.Should().Be(0);
        failed.LeftOut.Should().Be(3);
        failed.StopCode.Should().Be(ConnectorPoller.SecureCheckFailedCode);
        failed.Success.Should().BeFalse();
        (await world.RunState()).ResumeAfter.Should().BeNull();
        foreach (var right in new[] { 1, 2, 3 })
            (await world.CursorOf(right)).Should().BeNull();
        world.Log.Entries.Should().NotContain(e => e.Contains(Number(1)));

        world.OnRecheck = next => new WatchedRights(next, 0, false);
        (await world.RunAsync()).Success.Should().BeTrue();
        world.Fetched.Should().Equal(R(1), R(2), R(3));
    }

    [Fact]
    public async Task After_a_check_that_failed_the_run_goes_on_with_the_next_group()
    {
        var world = new PollerWorld(rights: 110) { MaxRequestsPerRun = 60 };
        world.OnRecheck = next => world.Rechecks.Count == 1 ? new WatchedRights([], next.Count, true) : new WatchedRights(next, 0, false);

        var summary = await world.RunAsync();

        world.Fetched.Should().Equal(Enumerable.Range(51, 60).Select(R));
        summary.LeftOut.Should().Be(50);
        summary.StopCode.Should().Be(ConnectorPoller.SecureCheckFailedCode);
    }

    [Fact]
    public async Task A_check_that_failed_does_not_move_the_resume_point_so_the_next_run_begins_there()
    {
        var world = new PollerWorld(rights: 60);
        world.OnRecheck = next =>
        {
            if (world.Rechecks.Count == 1)
                return new WatchedRights(next, 0, false);
            world.Time.Advance(TimeSpan.FromMinutes(31));
            throw new TimeoutException();
        };

        var summary = await world.RunAsync();

        summary.StopCode.Should().Be(ConnectorPoller.SecureCheckFailedCode);
        (await world.RunState()).ResumeAfter.Should().Be(R(50));

        world.Fetched.Clear();
        world.OnRecheck = next => new WatchedRights(next, 0, false);
        await world.RunAsync();
        world.Fetched[0].Should().Be(R(51));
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
            Cache = new FaultableCache(FeedWorld.NewCache());
            Cursors = new ConnectorCursorStore(Cache);
        }

        internal LogSink Log { get; } = new();

        internal InstantTime Time { get; } = new();

        internal FaultableCache Cache { get; }

        internal ConnectorCursorStore Cursors { get; }

        internal RefusingStore Store { get; } = new();

        /// <summary>The notices and the register. Who is told of a decided candidate is in <c>CandidateNoticeTests.Joined.cs</c>.</summary>
        internal CandidateWorld Notices { get; } = new();

        internal Dictionary<Guid, OfficeEvent[]> Events { get; } = [];

        internal HashSet<Guid> Designs { get; } = [];

        internal List<Guid> Fetched { get; } = [];

        internal Func<Guid, ConnectorFetch?> OnFetch { get; set; } = _ => null;

        /// <summary>The groups asked about again, in order.</summary>
        internal List<Guid[]> Rechecks { get; } = [];

        internal Func<IReadOnlyList<WatchedAsset>, WatchedRights> OnRecheck { get; set; } = next => new WatchedRights(next, 0, false);

        internal TimeSpan MinRequestInterval { get; init; } = TimeSpan.FromSeconds(1);

        internal Action<Guid> OnMap { get; set; } = _ => { };

        internal Func<Guid, string?> ActionCode { get; set; } = _ => Action;

        internal int MaxRequestsPerRun { get; init; } = 100;

        internal TimeSpan MaxRunTime { get; init; } = TimeSpan.FromMinutes(30);

        internal Task<ConnectorPollSummary> RunAsync(CancellationToken ct = default)
        {
            var poller = new ConnectorPoller(
                Cursors, new CandidateIntake(Store, _logs.CreateLogger<CandidateIntake>()), Notices.Notifier(new FakeCandidateAccess()), Time,
                _logs.CreateLogger<ConnectorPoller>());
            var assets = Enumerable.Range(1, _rights).Select(Asset).ToList();

            return poller.RunAsync(
                Connector,
                assets,
                _ => Task.FromResult<string?>(null),
                (next, _) =>
                {
                    Rechecks.Add([.. next.Select(a => a.RightId)]);
                    return Task.FromResult(OnRecheck(next));
                },
                (asset, _) =>
                {
                    Fetched.Add(asset.RightId);
                    var events = Events.TryGetValue(asset.RightId, out var own) ? own : [Event("ABC", 30)];
                    return Task.FromResult(OnFetch(asset.RightId) ?? new ConnectorFetch(ConnectorFetchState.Ok, events));
                },
                (asset, officeEvent, source) =>
                {
                    OnMap(asset.RightId);
                    return ActionCode(asset.RightId) is not { } code
                        ? null
                        : new CandidateSignal
                        {
                            Source = source,
                            RightId = asset.RightId,
                            Resolution = new CandidateResolution(code, ResolutionMethod.Code),
                            OfficeDate = officeEvent.Date,
                        };
                },
                new ConnectorLimits(MaxRequestsPerRun, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60), 183, 3, MaxRunTime, MinRequestInterval),
                ct);
        }

        internal Dictionary<Guid, string> Numbers { get; } = [];

        private WatchedAsset Asset(int right) => new(
            R(right), Numbers.GetValueOrDefault(R(right), Number(right)), Designs.Contains(R(right)) ? ContentIpType.Design : ContentIpType.Patent, "UTIL", false);

        internal Task<ConnectorCursor?> CursorOf(int right) => Cursors.ReadAsync(Connector, Asset(right), CancellationToken.None);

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

    /// <summary>The real cache with faults by key, honouring a cancelled token as a networked one does.</summary>
    private sealed class FaultableCache(ITenantCache inner) : ITenantCache
    {
        internal Func<string, bool> FailGet { get; set; } = _ => false;

        internal Func<string, bool> FailSet { get; set; } = _ => false;

        internal Action<string> AfterSet { get; set; } = _ => { };

        public Task<T?> GetAsync<T>(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return FailGet(id) ? throw new TimeoutException() : inner.GetAsync<T>(tenantId, resource, id, version, cacheInstance, ct);
        }

        public async Task SetAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan? ttl = null,
            string cacheInstance = "default", CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (FailSet(id))
                throw new TimeoutException();
            await inner.SetAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);
            AfterSet(id);
        }

        public Task RemoveAsync(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.RemoveAsync(tenantId, resource, id, version, cacheInstance, ct);

        public Task<T> GetOrCreateAsync<T>(string tenantId, string resource, string id, int version, Func<CancellationToken, Task<T>> factory,
            TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.GetOrCreateAsync(tenantId, resource, id, version, factory, ttl, cacheInstance, ct);
    }
}
