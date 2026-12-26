using System.Net;
using System.Text.Json;
using Azure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Rules.Evaluation;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Rules.Connectors.Odp;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp.OdpWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;

/// <summary>spaarke-rules-engine-r1 task 502 (FR-30): the ODP poll end to end. No test calls the office.</summary>
public class OdpPollerJobTests
{
    private static OdpWorld Answering(OdpWorld world, string body)
    {
        world.Office.Answer = _ => FakeOffice.Json(body);
        return world;
    }

    private static JsonElement Counts(JobRunResult result) => JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("counts");

    private static string? Code(JobRunResult result) => JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("code").GetString();

    // ── Acceptance criteria ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_fixture_event_for_a_watched_right_produces_one_yellow_candidate_with_the_resolved_code()
    {
        using var world = Answering(new OdpWorld(), Fixture("odp-response-transactions-synthetic.json"));

        var result = await world.RunAsync();

        result.Success.Should().BeTrue();
        var candidate = world.Store.All.Should().ContainSingle().Subject;
        candidate.RightId.Should().Be(Right);
        candidate.Band.Should().Be(ConfidenceBand.Yellow);
        candidate.Resolution.ActionTypeCode.Should().Be("US.PAT.OA.NONFINAL.MAILED");
        candidate.OfficeDate.Should().Be(new DateOnly(2026, 9, 30));
        candidate.Sources.Should().ContainSingle().Which.SignalRef.Should().NotContain(WatchedNumber);
        // CTNF (the unmailed rejection) is not in the signal map: counted, not submitted.
        Counts(result).GetProperty("unmapped").GetInt32().Should().Be(1);

        var sent = world.Office.Requests.Should().ContainSingle().Subject;
        sent.Method.Should().Be(HttpMethod.Get);
        sent.RequestUri!.AbsoluteUri.Should().Be($"https://api.uspto.gov/api/v1/patent/applications/{WatchedNumber}/transactions");
        sent.Headers.GetValues("X-API-KEY").Should().Equal(SentinelKey);
        sent.Headers.UserAgent.ToString().Should().Be("docketing-connector/1.0");
        world.Secrets.Verify(s => s.GetSecretAsync(SecretName, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Polling_the_same_events_again_produces_nothing_new()
    {
        using var world = Answering(new OdpWorld(), Fixture("odp-response-transactions-synthetic.json"));
        await world.RunAsync();
        var replaces = world.Store.Replaces;

        var again = await world.RunAsync();

        again.ProcessedItems.Should().Be(0);
        world.Store.All.Should().ContainSingle().Which.Sources.Should().ContainSingle();
        world.Store.Creates.Should().Be(1);
        world.Store.Replaces.Should().Be(replaces);
        Counts(again).GetProperty("unchanged").GetInt32().Should().Be(0, "a seen event is not even submitted");
    }

    [Fact]
    public async Task A_429_waits_Retry_After_retries_once_and_takes_the_answer()
    {
        using var world = new OdpWorld();
        var calls = 0;
        world.Office.Answer = _ => ++calls == 1
            ? FakeOffice.Status(HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(30))
            : FakeOffice.Json(Transactions(WatchedNumber, ("MCTNF", "2026-09-30")));

        var result = await world.RunAsync();

        result.Success.Should().BeTrue();
        world.Time.Delays.Should().Contain(TimeSpan.FromSeconds(30));
        world.Office.Requests.Should().HaveCount(2);
        world.Store.All.Should().ContainSingle();
    }

    [Fact]
    public async Task A_Retry_After_shorter_than_five_seconds_still_waits_five()
    {
        using var world = new OdpWorld();
        var calls = 0;
        world.Office.Answer = _ => ++calls == 1
            ? FakeOffice.Status(HttpStatusCode.TooManyRequests, TimeSpan.Zero)
            : FakeOffice.Json(Transactions(WatchedNumber, ("MCTNF", "2026-09-30")));

        await world.RunAsync();

        world.Time.Delays.Should().Contain(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_second_429_stops_the_run_and_a_later_run_retries_from_the_same_right()
    {
        using var world = new OdpWorld();
        world.Rights.Add(RightRow(SecondRight, "99000002"));
        var limited = true;
        world.Office.Answer = request => request.RequestUri!.AbsolutePath.Contains("99000002", StringComparison.Ordinal) && limited
            ? FakeOffice.Status(HttpStatusCode.TooManyRequests)
            : FakeOffice.Json(Transactions(request.RequestUri!.Segments[^2].TrimEnd('/'), ("MCTNF", "2026-09-30")));

        var stopped = await world.RunAsync();

        stopped.Success.Should().BeFalse();
        Code(stopped).Should().Be("connector.rate_limited");
        world.Time.Delays.Should().Contain(TimeSpan.FromSeconds(5), "with no Retry-After the wait is at least five seconds");
        world.Office.Numbers.Should().Equal(WatchedNumber, "99000002", "99000002");
        world.Store.All.Should().ContainSingle();

        limited = false;
        world.Time.Advance(TimeSpan.FromHours(4));
        var resumed = await world.RunAsync();

        resumed.Success.Should().BeTrue();
        world.Office.Numbers.Skip(3).First().Should().Be("99000002", "the next run starts where the last one stopped");
        world.Store.All.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_wait_too_long_for_a_run_is_honoured_by_the_next_one()
    {
        using var world = new OdpWorld();
        world.Office.Answer = _ => FakeOffice.Status(HttpStatusCode.TooManyRequests, TimeSpan.FromHours(1));
        await world.RunAsync();

        var early = await world.RunAsync();

        Code(early).Should().Be("connector.waiting");
        world.Office.Requests.Should().ContainSingle();
        world.Secrets.Verify(s => s.GetSecretAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);

        world.Time.Advance(TimeSpan.FromHours(1));
        await world.RunAsync();
        world.Office.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task An_event_for_an_unwatched_number_is_ignored()
    {
        using var world = Answering(new OdpWorld(), Transactions("99000777", ("MCTNF", "2026-09-30")));

        var result = await world.RunAsync();

        world.Store.All.Should().BeEmpty();
        Counts(result).GetProperty("events").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task With_the_flag_off_the_job_reads_nothing_fetches_no_key_and_sends_nothing()
    {
        using var world = new OdpWorld(enabled: false);
        var result = await world.RunAsync();

        result.Success.Should().BeTrue();
        Code(result).Should().Be("odp.switch.deployment_off");
        world.Rows.Queries.Should().BeEmpty();
        world.RightQueries.Should().BeEmpty();
        world.ReleaseLoads.Should().Be(0);
        world.Office.Requests.Should().BeEmpty();
        world.Secrets.Invocations.Should().BeEmpty();
        world.Store.All.Should().BeEmpty();
    }

    [Fact]
    public void The_poller_ships_off_and_its_schedule_disabled()
    {
        var options = new OdpPollerOptions();
        options.Enabled.Should().BeFalse();
        options.ApiKeySecretName.Should().BeNull();

        using var world = new OdpWorld();
        var registration = world.Services.GetServices<ScheduledJobRegistration>()
            .Single(r => r.Job.JobId == OdpPollerJob.JobIdConstant);
        registration.Enabled.Should().BeFalse();
    }

    [Theory]
    [InlineData("success")]
    [InlineData("secret read throws")]
    [InlineData("key the header would refuse")]
    [InlineData("transport throws")]
    [InlineData("handler throws unexpectedly")]
    [InlineData("key refused")]
    [InlineData("server error")]
    [InlineData("unreadable body")]
    public async Task The_key_value_never_appears_in_a_log_or_a_result(string path)
    {
        using var world = Answering(new OdpWorld(), Fixture("odp-response-transactions-synthetic.json"));
        switch (path)
        {
            case "secret read throws":
                world.Secrets.Setup(s => s.GetSecretAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new RequestFailedException(403, $"denied {SentinelKey}"));
                break;
            case "key the header would refuse":
                world.KeyValue = SentinelKey + "\r\ninjected";
                break;
            case "transport throws":
                world.Office.Answer = _ => throw new HttpRequestException($"failed with {SentinelKey}");
                break;
            case "handler throws unexpectedly":
                world.Office.Answer = _ => throw new InvalidOperationException($"failed with {SentinelKey}");
                break;
            case "key refused":
                world.Office.Answer = _ => FakeOffice.Status(HttpStatusCode.Forbidden);
                break;
            case "server error":
                world.Office.Answer = _ => FakeOffice.Status(HttpStatusCode.InternalServerError);
                break;
            case "unreadable body":
                world.Office.Answer = _ => FakeOffice.Json("<html>" + SentinelKey);
                break;
        }

        var result = await world.RunAsync();

        world.Log.Entries.Should().Contain(e => e.Contains("[RULES-ODP] heartbeat", StringComparison.Ordinal), "the sink saw the run");
        world.Log.Entries.Should().NotContain(e => e.Contains(SentinelKey, StringComparison.Ordinal));
        world.Log.Entries.Should().NotContain(e => e.Contains(WatchedNumber, StringComparison.Ordinal), "a number is client data");
        (result.ResultJson + result.ErrorMessage).Should().NotContain(SentinelKey).And.NotContain(WatchedNumber);
    }

    // ── Switches and configuration (fail closed) ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false, true, "odp.switch.engine_off")]
    [InlineData(true, false, "odp.switch.poller_off")]
    public async Task A_tenant_kill_switch_stops_the_poll_before_any_key_or_request(bool engine, bool poller, string code)
    {
        using var world = new OdpWorld(engineOn: engine, pollerOn: poller);

        var result = await world.RunAsync();

        Code(result).Should().Be(code);
        world.RightQueries.Should().BeEmpty();
        world.Secrets.Invocations.Should().BeEmpty();
        world.Office.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task With_no_secret_name_configured_no_key_is_fetched_and_nothing_is_sent()
    {
        using var world = new OdpWorld(settings: new Dictionary<string, string?> { ["Rules:Connectors:Odp:ApiKeySecretName"] = " " });

        var result = await world.RunAsync();

        result.Success.Should().BeFalse();
        Code(result).Should().Be("odp.key_not_configured");
        world.Secrets.Invocations.Should().BeEmpty();
        world.Office.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task With_no_signal_map_in_force_nothing_is_asked()
    {
        using var world = new OdpWorld
        {
            Release = new(Sprk.Bff.Api.Services.Rules.Store.RuleStoreLoadState.NoRelease, null, null),
        };

        var result = await world.RunAsync();

        Code(result).Should().Be("odp.no_signal_map");
        world.Secrets.Invocations.Should().BeEmpty();
        world.Office.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task With_nothing_to_watch_no_key_is_fetched()
    {
        using var world = new OdpWorld();
        world.Rights.Clear();

        var result = await world.RunAsync();

        result.Success.Should().BeTrue();
        world.Secrets.Invocations.Should().BeEmpty();
        world.Office.Requests.Should().BeEmpty();
    }

    // ── Cursor ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_unavailable_candidate_store_stops_the_run_and_the_cursor_does_not_move()
    {
        var cache = NewCache();
        var time = new InstantTime();
        var body = Transactions(WatchedNumber, ("MCTNF", "2026-09-30"));
        using var closed = Answering(new OdpWorld(candidates: new UnavailableCandidateStore(), cache: cache, time: time), body);
        closed.Rights.Add(RightRow(SecondRight, "99000002"));

        var result = await closed.RunAsync();

        result.Success.Should().BeFalse();
        Code(result).Should().Be("connector.store_unavailable");
        closed.Office.Requests.Should().ContainSingle("the run stops");

        using var open = Answering(new OdpWorld(cache: cache, time: time), body);
        await open.RunAsync();

        open.Store.All.Should().ContainSingle("the event is still new once the store is there");
    }

    [Fact]
    public async Task An_item_missing_a_required_field_is_counted_and_taken_once_it_is_readable()
    {
        using var world = Answering(new OdpWorld(), Fixture("odp-response-transactions-malformed-synthetic.json"));

        var result = await world.RunAsync();

        result.Success.Should().BeFalse();
        Counts(result).GetProperty("malformed").GetInt32().Should().Be(2);
        world.Store.All.Should().ContainSingle();
        world.Log.Entries.Should().Contain(e => e.Contains("2 item(s) skipped", StringComparison.Ordinal));

        world.Office.Answer = _ => FakeOffice.Json(Transactions(WatchedNumber, ("MCTNF", "2026-09-30"), ("MCTFR", "2026-09-30")));
        await world.RunAsync();

        world.Store.All.Should().HaveCount(2);
    }

    [Fact]
    public async Task An_event_older_than_the_first_window_is_never_submitted_and_a_late_one_inside_it_is()
    {
        using var world = Answering(new OdpWorld(), Transactions(WatchedNumber, ("MCTNF", "2026-01-05"), ("MCTFR", "2026-09-30")));
        await world.RunAsync();

        // The office records an event later, dated before the newest one already taken.
        world.Office.Answer = _ => FakeOffice.Json(Transactions(WatchedNumber, ("MCTNF", "2026-01-05"), ("MCTFR", "2026-09-30"), ("MCTRS", "2026-09-01")));
        await world.RunAsync();

        world.Store.All.Select(c => c.OfficeDate).Should().BeEquivalentTo([new DateOnly(2026, 9, 30), new DateOnly(2026, 9, 1)]);
    }

    [Fact]
    public async Task The_request_bound_leaves_the_rest_for_the_next_run()
    {
        using var world = new OdpWorld(settings: new Dictionary<string, string?> { ["Rules:Connectors:Odp:MaxRequestsPerRun"] = "1" });
        world.Rights.Add(RightRow(SecondRight, "99000002"));

        var first = await world.RunAsync();
        await world.RunAsync();
        await world.RunAsync();

        first.Success.Should().BeTrue();
        world.Office.Numbers.Should().Equal(WatchedNumber, "99000002", WatchedNumber);
    }

    [Fact]
    public async Task A_number_two_rights_hold_is_a_weak_match()
    {
        using var world = Answering(new OdpWorld(), Transactions(WatchedNumber, ("MCTNF", "2026-09-30")));
        world.Rights.Add(RightRow(SecondRight, WatchedNumber));

        await world.RunAsync();

        world.Store.All.Should().HaveCount(2).And.OnlyContain(c => c.RightMatch == RightMatch.Weak && c.Band == ConfidenceBand.Red);
    }

    [Fact]
    public async Task A_number_that_is_not_digits_only_is_never_sent_to_the_office()
    {
        using var world = new OdpWorld();
        world.Rights.Clear();
        world.Rights.Add(RightRow(Right, "PCT/XX0000/000000"));

        await world.RunAsync();

        world.Office.Requests.Should().BeEmpty();
        world.Secrets.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task Only_open_US_patents_and_designs_with_a_number_are_watched()
    {
        using var world = new OdpWorld();

        await world.RunAsync();

        var query = world.RightQueries.Should().ContainSingle().Subject;
        query.Criteria.Conditions.Should().Contain(c => c.AttributeName == "statecode" && Equals(c.Values[0], 0));
        query.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_applicationnumbernorm" && c.Operator == ConditionOperator.NotNull);
        query.Criteria.Conditions.Single(c => c.AttributeName == "sprk_iptype").Values.Should().BeEquivalentTo([659490000, 659490002]);
        query.Criteria.Filters.Single().Conditions.Should().Contain(c => c.Operator == ConditionOperator.NotEqual && Equals(c.Values[0], 659490003));
        query.LinkEntities.Single(l => l.LinkToEntityName == "sprk_countryregion_ref").LinkCriteria.Conditions
            .Should().ContainSingle().Which.Values.Should().Equal("US");
    }
}
