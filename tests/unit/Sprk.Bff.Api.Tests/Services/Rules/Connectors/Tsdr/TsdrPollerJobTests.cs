using System.Net;
using System.Text.Json;
using Azure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Connectors.Tsdr;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.FeedWorld;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.Tsdr.TsdrWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Tsdr;

/// <summary>spaarke-rules-engine-r1 task 503 (FR-30): the TSDR poll end to end. No test calls the office. The run itself is the shared code the
/// ODP tests and <see cref="ConnectorPollerTests"/> cover in more detail.</summary>
public class TsdrPollerJobTests
{
    private static TsdrWorld Answering(TsdrWorld world, string body)
    {
        world.Office.Answer = _ => FakeOffice.Json(body);
        return world;
    }

    private static JsonElement Counts(JobRunResult result) => JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("counts");

    private static int Count(JobRunResult result, string name) => Counts(result).GetProperty(name).GetInt32();

    private static string? Code(JobRunResult result) => JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("code").GetString();

    private static string OneAction(string number) => Status(number, ("SYN2", "2026-09-30", OfficeAction));

    // ── Acceptance criteria ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_status_change_of_a_watched_trademark_produces_one_yellow_candidate_with_the_mapped_code()
    {
        using var world = Answering(new TsdrWorld(), Fixture("tsdr-response-status-synthetic.json"));

        var result = await world.RunAsync();

        result.Success.Should().BeTrue();
        var candidate = world.Store.All.Should().ContainSingle().Subject;
        candidate.RightId.Should().Be(Right);
        candidate.Band.Should().Be(ConfidenceBand.Yellow);
        candidate.Resolution.Should().Be(new CandidateResolution("US.TM.OA.ISSUED", ResolutionMethod.Title));
        candidate.OfficeDate.Should().Be(new DateOnly(2026, 9, 30));
        candidate.Sources.Should().ContainSingle().Which.SignalRef.Should().StartWith("uspto-tsdr:").And.NotContain(WatchedNumber);
        // The two entries the signal map does not place are counted, not submitted.
        Count(result, "unmapped").Should().Be(2);

        var sent = world.Office.Requests.Should().ContainSingle().Subject;
        sent.Method.Should().Be(HttpMethod.Get);
        sent.RequestUri!.AbsoluteUri.Should().Be($"https://tsdrapi.uspto.gov/ts/cd/casestatus/sn{WatchedNumber}/info");
        sent.Headers.GetValues("USPTO-API-KEY").Should().Equal(SentinelKey);
        sent.Headers.Accept.ToString().Should().Be("application/json");
        sent.Headers.UserAgent.ToString().Should().Be("docketing-connector/1.0");
        world.Secrets.Verify(s => s.GetSecretAsync(SecretName, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Polling_the_same_history_again_produces_nothing_new()
    {
        using var world = Answering(new TsdrWorld(), Fixture("tsdr-response-status-synthetic.json"));
        await world.RunAsync();
        var replaces = world.Store.Replaces;

        var again = await world.RunAsync();

        again.ProcessedItems.Should().Be(0);
        world.Store.All.Should().ContainSingle().Which.Sources.Should().ContainSingle();
        world.Store.Creates.Should().Be(1);
        world.Store.Replaces.Should().Be(replaces);
        Count(again, "unchanged").Should().Be(0, "a seen entry is not even submitted");
    }

    [Fact]
    public async Task With_the_flag_off_the_job_reads_nothing_fetches_no_key_and_sends_nothing()
    {
        using var world = new TsdrWorld(enabled: false);

        var result = await world.RunAsync();

        result.Success.Should().BeTrue();
        Code(result).Should().Be("tsdr.switch.deployment_off");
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
        var options = new TsdrPollerOptions();
        options.Enabled.Should().BeFalse();
        options.ApiKeySecretName.Should().BeNull();

        using var world = new TsdrWorld();
        world.Services.GetServices<ScheduledJobRegistration>().Single(r => r.Job.JobId == TsdrPollerJob.JobIdConstant)
            .Enabled.Should().BeFalse();
    }

    [Theory]
    [InlineData(false, true, "tsdr.switch.engine_off")]
    [InlineData(true, false, "tsdr.switch.poller_off")]
    public async Task A_tenant_kill_switch_stops_the_poll_before_any_key_or_request(bool engine, bool poller, string code)
    {
        using var world = new TsdrWorld(engineOn: engine, pollerOn: poller);

        var result = await world.RunAsync();

        Code(result).Should().Be(code);
        world.RightQueries.Should().BeEmpty();
        world.Secrets.Invocations.Should().BeEmpty();
        world.Office.Requests.Should().BeEmpty();
    }

    // ── Settings are checked at startup (ADR-018) ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("ApiKeySecretName", " ")]
    [InlineData("MaxRequestsPerRun", "0")]
    [InlineData("MinRequestIntervalMilliseconds", "1")]
    [InlineData("MinRetryDelaySeconds", "1")]
    [InlineData("MaxInlineRetryWaitSeconds", "601")]
    [InlineData("InitialLookbackDays", "0")]
    [InlineData("MaxConsecutiveFailures", "101")]
    [InlineData("MaxRunMinutes", "120")]
    public void An_enabled_connector_with_a_bad_setting_stops_the_startup(string setting, string value)
    {
        using var world = new TsdrWorld(settings: new Dictionary<string, string?> { [$"Rules:Connectors:Tsdr:{setting}"] = value });

        var start = () => world.Services.GetRequiredService<IStartupValidator>().Validate();

        start.Should().Throw<OptionsValidationException>().Which.Message.Should().Contain($"Rules:Connectors:Tsdr:{setting}");
    }

    [Theory]
    [InlineData("MaxRequestsPerRun", "0")]
    [InlineData("MaxRunMinutes", "not a number")]
    public void A_connector_that_is_off_never_stops_the_startup(string setting, string value)
    {
        using var world = new TsdrWorld(enabled: false, settings: new Dictionary<string, string?>
        {
            ["Rules:Connectors:Tsdr:ApiKeySecretName"] = null,
            [$"Rules:Connectors:Tsdr:{setting}"] = value,
        });

        var start = () => world.Services.GetRequiredService<IStartupValidator>().Validate();

        start.Should().NotThrow();
    }

    [Fact]
    public void The_default_settings_pass_the_startup_check()
    {
        using var world = new TsdrWorld();

        var start = () => world.Services.GetRequiredService<IStartupValidator>().Validate();

        start.Should().NotThrow();
    }

    // ── What is asked ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Only_open_US_trademarks_with_a_number_are_watched()
    {
        using var world = new TsdrWorld();

        await world.RunAsync();

        var query = world.RightQueries.Should().ContainSingle().Subject;
        query.Criteria.Conditions.Should().Contain(c => c.AttributeName == "statecode" && Equals(c.Values[0], 0));
        query.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_applicationnumbernorm" && c.Operator == ConditionOperator.NotNull);
        query.Criteria.Conditions.Single(c => c.AttributeName == "sprk_iptype").Values.Should().Equal(Trademark);
        query.Criteria.Filters.Single().Conditions.Should().Contain(c => c.Operator == ConditionOperator.NotEqual && Equals(c.Values[0], 659490003));
        query.LinkEntities.Single(l => l.LinkToEntityName == "sprk_countryregion_ref").LinkCriteria.Conditions
            .Should().ContainSingle().Which.Values.Should().Equal("US");
    }

    [Fact]
    public async Task A_number_that_is_not_digits_only_is_never_sent_to_the_office()
    {
        using var world = new TsdrWorld();
        world.Rights.Clear();
        world.Rights.Add(RightRow(Right, "IR0000000", Trademark));

        await world.RunAsync();

        world.Office.Requests.Should().BeEmpty();
        world.Secrets.Invocations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("secure")]
    [InlineData("restricted")]
    [InlineData("below a restricted family")]
    [InlineData("undetermined")]
    public async Task A_trademark_that_is_secure_restricted_or_undetermined_is_not_asked_about(string what)
    {
        using var world = new TsdrWorld();
        world.Office.Answer = request => FakeOffice.Json(OneAction(FakeOffice.NumberIn(request)));
        var second = RightRow(SecondRight, "99000002", Trademark);
        world.Rights.Add(second);
        var restricted = new OptionSetValue(InheritedAccessPermission.Restricted);
        switch (what)
        {
            case "secure":
                second["sprk_issecure"] = true;
                break;
            case "restricted":
                second[InheritedAccessPermission.Column] = restricted;
                break;
            default:
                var family = Guid.NewGuid();
                second["sprk_familyid"] = new EntityReference("sprk_ipfamily", family);
                if (what != "undetermined")
                    world.Parents.Add(new Entity("sprk_ipfamily", family) { ["sprk_issecure"] = false, [InheritedAccessPermission.Column] = restricted });
                break;
        }

        var result = await world.RunAsync();

        world.Office.Numbers.Should().Equal(WatchedNumber);
        Count(result, "leftOut").Should().Be(1);
        world.Store.All.Should().ContainSingle().Which.RightId.Should().Be(Right);
    }

    // ── Rate limits ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_429_waits_Retry_After_retries_once_and_takes_the_answer()
    {
        using var world = new TsdrWorld();
        var calls = 0;
        world.Office.Answer = _ => ++calls == 1
            ? FakeOffice.Status(HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(30))
            : FakeOffice.Json(OneAction(WatchedNumber));

        var result = await world.RunAsync();

        result.Success.Should().BeTrue();
        world.Time.Delays.Should().Contain(TimeSpan.FromSeconds(30));
        world.Office.Requests.Should().HaveCount(2);
        world.Store.All.Should().ContainSingle();
    }

    [Fact]
    public async Task A_second_429_stops_the_run_and_a_later_run_goes_on_from_the_same_right()
    {
        using var world = new TsdrWorld();
        world.Rights.Add(RightRow(SecondRight, "99000002", Trademark));
        var limited = true;
        world.Office.Answer = request => FakeOffice.NumberIn(request) == "99000002" && limited
            ? FakeOffice.Status(HttpStatusCode.TooManyRequests)
            : FakeOffice.Json(OneAction(FakeOffice.NumberIn(request)));

        var stopped = await world.RunAsync();

        stopped.Success.Should().BeFalse();
        Code(stopped).Should().Be("connector.rate_limited");
        world.Time.Delays.Should().Contain(TimeSpan.FromSeconds(5), "with no Retry-After the wait is at least five seconds");
        world.Office.Numbers.Should().Equal(WatchedNumber, "99000002", "99000002");

        limited = false;
        world.Time.Advance(TimeSpan.FromHours(4));
        await world.RunAsync();

        world.Office.Numbers.Skip(3).First().Should().Be("99000002");
        world.Store.All.Should().HaveCount(2);
    }

    // ── The key, the number and the parties stay out of logs and results ─────────────────────────────────────────

    [Theory]
    [InlineData("success")]
    [InlineData("secret read throws")]
    [InlineData("key the header would refuse")]
    [InlineData("transport throws")]
    [InlineData("handler throws unexpectedly")]
    [InlineData("key refused")]
    [InlineData("server error")]
    [InlineData("unreadable body")]
    public async Task The_key_the_number_and_the_parties_never_appear_in_a_log_or_a_result(string path)
    {
        using var world = Answering(new TsdrWorld(), Fixture("tsdr-response-status-synthetic.json"));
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

        world.Log.Entries.Should().Contain(e => e.Contains("[RULES-TSDR] heartbeat", StringComparison.Ordinal), "the sink saw the run");
        world.Log.Entries.Should().NotContain(e => e.Contains(SentinelKey, StringComparison.Ordinal)
            || e.Contains(WatchedNumber, StringComparison.Ordinal) || e.Contains("SYNTHETIC", StringComparison.Ordinal));
        (result.ResultJson + result.ErrorMessage).Should()
            .NotContain(SentinelKey).And.NotContain(WatchedNumber).And.NotContain("SYNTHETIC");
    }

    // ── Entries ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Two_entries_of_one_code_and_day_are_told_apart_by_their_wording()
    {
        using var world = Answering(new TsdrWorld(), Status(WatchedNumber,
            ("SYN6", "2026-09-30", "ABANDONMENT NOTICE E-MAILED - FAILURE TO RESPOND"),
            ("SYN6", "2026-09-30", "ABANDONMENT NOTICE MAILED - FAILURE TO RESPOND")));

        var first = await world.RunAsync();
        var second = await world.RunAsync();

        world.Store.All.Should().ContainSingle().Which.Resolution.ActionTypeCode.Should().Be("US.TM.ABANDONED.NOTICE");
        Count(first, "unmapped").Should().Be(1);
        Count(second, "unmapped").Should().Be(1, "the entry the map does not place is still offered");
        Count(second, "unchanged").Should().Be(0);
    }

    [Theory]
    [InlineData("Non-Final Action E-Mailed")] // the same phrase, written differently
    [InlineData("OFFC ACTION OUTGOING")] // another phrase of the same action
    public async Task An_entry_whose_wording_the_office_changes_brings_no_second_candidate(string changed)
    {
        using var world = Answering(new TsdrWorld(), OneAction(WatchedNumber));
        await world.RunAsync();
        var before = world.Store.All.Should().ContainSingle().Subject;

        world.Time.Advance(TimeSpan.FromDays(1));
        world.Office.Answer = _ => FakeOffice.Json(Status(WatchedNumber, ("SYN2", "2026-09-30", changed)));
        var result = await world.RunAsync();

        result.Success.Should().BeTrue();
        Count(result, "created").Should().Be(0);
        Count(result, "merged").Should().Be(1, "the changed entry is read and joins the candidate");
        var after = world.Store.All.Should().ContainSingle().Subject;
        after.Id.Should().Be(before.Id);
        after.Resolution.Should().Be(new CandidateResolution("US.TM.OA.ISSUED", ResolutionMethod.Title));
        after.OfficeDate.Should().Be(new DateOnly(2026, 9, 30));
        after.Band.Should().Be(ConfidenceBand.Yellow);

        (await world.RunAsync()).ProcessedItems.Should().Be(0);
    }

    [Fact]
    public async Task An_unplaced_entry_is_listed_by_its_code_and_its_wording_is_not_logged()
    {
        const string wording = "SYNTHETIC PROCEEDING NO. 91999999 INSTITUTED";
        using var world = Answering(new TsdrWorld(), Status(WatchedNumber, ("SYN7", "2026-09-30", wording)));

        var result = await world.RunAsync();

        world.Store.All.Should().BeEmpty();
        using var scope = world.Services.CreateScope();
        var listed = await scope.ServiceProvider.GetRequiredService<ConnectorCursorStore>().ReadUnmappedAsync("uspto-tsdr", CancellationToken.None);
        listed.Should().ContainSingle().Which.Code.Should().Be("SYN7");
        JsonSerializer.Serialize(listed).Should().NotContain("91999999");
        world.Log.Entries.Should().NotContain(e => e.Contains("91999999", StringComparison.Ordinal));
        result.ResultJson.Should().Contain("SYN7").And.NotContain("91999999");
    }

    [Fact]
    public async Task An_entry_missing_a_required_field_is_counted_and_taken_once_it_is_readable()
    {
        using var world = Answering(new TsdrWorld(), Fixture("tsdr-response-status-malformed-synthetic.json"));

        var result = await world.RunAsync();

        result.Success.Should().BeFalse();
        Count(result, "malformed").Should().Be(3);
        world.Store.All.Should().ContainSingle();

        world.Office.Answer = _ => FakeOffice.Json(Status(WatchedNumber,
            ("SYN2", "2026-09-30", OfficeAction), ("SYN5", "2026-09-30", "PUBLISHED FOR OPPOSITION")));
        await world.RunAsync();

        world.Store.All.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_serial_number_two_rights_hold_is_a_weak_match_and_red()
    {
        using var world = Answering(new TsdrWorld(), OneAction(WatchedNumber));
        world.Rights.Add(RightRow(SecondRight, WatchedNumber, Trademark));

        await world.RunAsync();

        world.Store.All.Should().HaveCount(2).And.OnlyContain(c => c.RightMatch == RightMatch.Weak && c.Band == ConfidenceBand.Red);
    }

    [Fact]
    public async Task An_unavailable_candidate_store_stops_the_run_and_the_cursor_does_not_move()
    {
        var cache = NewCache();
        var time = new InstantTime();
        using var closed = Answering(new TsdrWorld(candidates: new UnavailableCandidateStore(), cache: cache, time: time), OneAction(WatchedNumber));

        var result = await closed.RunAsync();

        result.Success.Should().BeFalse();
        Code(result).Should().Be("connector.store_unavailable");

        using var open = Answering(new TsdrWorld(cache: cache, time: time), OneAction(WatchedNumber));
        await open.RunAsync();

        open.Store.All.Should().ContainSingle("the entry is still new once the store is there");
    }
}
