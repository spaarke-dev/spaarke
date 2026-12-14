using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 411b (FR-21, NFR-05): the miss sweep over the in-memory store with a fake clock. Acceptance 1 (marking), 2, 3
/// and 5 of the POML; the switches (deployment flag AND tenant kill switches); the K3 trust rule and the zone skip by reason code (never UTC);
/// watch items counted and left alone; idempotence and the bounded, keyset-paged M6 query.
/// </summary>
public sealed class MissSweepServiceTests
{
    // 00:05 office-local in New York on 2027-03-02 is 05:05 UTC (EST, UTC-5).
    internal static readonly DateTimeOffset NewYorkFiveAfterMidnight = new(2027, 3, 2, 5, 5, 0, TimeSpan.Zero);
    private static readonly DateOnly Yesterday = new(2027, 3, 1);
    private static readonly DateOnly Today = new(2027, 3, 2);

    private readonly MissWorld _world = new();

    [Fact(DisplayName = "411 acceptance 1 (must fire): at 00:05 office-local, a Task due the previous day is marked missed")]
    public async Task ATaskDueYesterday_IsMarkedMissed()
    {
        var task = _world.AddTask(Yesterday);

        var run = await _world.Sweep(NewYorkFiveAfterMidnight).RunAsync("corr-1", CancellationToken.None);

        run.Should().BeEquivalentTo(new { Ran = true, Marked = 1, Failed = 0 }, o => o.ExcludingMissingMembers());
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
        _world.Outcome(task.Id).Should().Be(100000004);
        _world.Rows[task.Id].GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(MissRunId.For(task.Id, Yesterday).ToString("D"));
    }

    [Fact(DisplayName = "411 acceptance 2 (must not fire): a Task due today is not marked")]
    public async Task ATaskDueToday_IsNotMarked()
    {
        var task = _world.AddTask(Today);

        var run = await _world.Sweep(NewYorkFiveAfterMidnight).RunAsync("corr-1", CancellationToken.None);

        run.Marked.Should().Be(0);
        run.Counts.Should().Contain(MissDecision.NotYetDueCode, 1);
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
        _world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "411 acceptance 3 (must not fire): a Task in another zone whose local day has not yet ended is not marked")]
    public async Task ATaskInAZoneNotYetPast_IsNotMarked()
    {
        // 05:05 UTC on 2027-03-02 is 21:05 on 2027-03-01 in Los Angeles: its due date has not passed there.
        var losAngeles = _world.AddTask(Yesterday, zone: "America/Los_Angeles");
        var newYork = _world.AddTask(Yesterday);

        var run = await _world.Sweep(NewYorkFiveAfterMidnight).RunAsync("corr-1", CancellationToken.None);

        _world.Status(losAngeles.Id).Should().Be(EventStatusCode.Open);
        _world.Status(newYork.Id).Should().Be(EventStatusCode.Closed);
        run.Marked.Should().Be(1);
        run.Counts.Should().Contain(MissDecision.NotYetDueCode, 1);
    }

    [Fact(DisplayName = "411 (FR-21): a Task due 'today' in Tokyo is missed at Tokyo midnight, while it is still that day in UTC")]
    public async Task Tokyo_IsMissedAtTokyoMidnight_NotUtcMidnight()
    {
        var tokyo = _world.AddTask(Yesterday, zone: MissWorld.Tokyo);
        var utcOffice = _world.AddTask(Yesterday, zone: "Europe/London");

        // 15:05 UTC on 2027-03-01 is 00:05 on 2027-03-02 in Tokyo.
        await _world.Sweep(new DateTimeOffset(2027, 3, 1, 15, 5, 0, TimeSpan.Zero)).RunAsync("corr-1", CancellationToken.None);

        _world.Status(tokyo.Id).Should().Be(EventStatusCode.Closed);
        _world.Status(utcOffice.Id).Should().Be(EventStatusCode.Open, "London's 2027-03-01 has not ended");
    }

    [Fact(DisplayName = "411 acceptance 4 (marking): running twice marks once; the second run writes nothing")]
    public async Task RunningTwice_MarksOnce()
    {
        _world.AddTask(Yesterday);
        var sweep = _world.Sweep(NewYorkFiveAfterMidnight);

        (await sweep.RunAsync("corr-1", CancellationToken.None)).Marked.Should().Be(1);
        var second = await sweep.RunAsync("corr-2", CancellationToken.None);

        second.Marked.Should().Be(0);
        second.Read.Should().Be(0, "a marked Task is Closed and leaves the query");
        _world.Writes.Should().ContainSingle();
    }

    public static TheoryData<string, string> ZoneSkips() => new()
    {
        { "missing", EngineEventColumns.OfficeZoneMissingCode },
        { "invalid", EngineEventColumns.OfficeZoneInvalidCode },
        { "unknown", EngineEventColumns.OfficeZoneUnknownCode },
        { "person-made", EngineEventColumns.OfficeZoneNotEngineTaskCode },
        { "made-for-a-person", EngineEventColumns.OfficeZoneNotEngineTaskCode },
        { "made-on-a-persons-behalf", EngineEventColumns.OfficeZoneNotEngineTaskCode },
    };

    [Theory(DisplayName = "411 (uac-r2 must fire): a row with no trusted zone is skipped and counted by its reason code: no miss, never UTC")]
    [MemberData(nameof(ZoneSkips))]
    public async Task ARowWithNoTrustedZone_IsSkipped_AndCounted(string @case, string code)
    {
        // Due long ago: under any fallback zone (UTC, the server's) it would be missed.
        var due = new DateOnly(2026, 1, 1);
        var task = @case switch
        {
            "missing" => _world.AddTask(due, zone: null),
            "invalid" => _world.AddTask(due, zone: " America/New_York"),
            "unknown" => _world.AddTask(due, zone: "UTC+01"),
            "person-made" => _world.AddTask(due, creator: MissWorld.Person),
            "made-for-a-person" => _world.AddTask(due, forPerson: true),
            _ => _world.AddTask(due, onBehalf: true),
        };

        var run = await _world.Sweep(NewYorkFiveAfterMidnight).RunAsync("corr-1", CancellationToken.None);

        run.Marked.Should().Be(0);
        run.Counts.Should().Equal(new Dictionary<string, int> { [code] = 1 });
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
        _world.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "411 (owner 2026-12-14): a watch item past its date is not marked and emits nothing; it is counted watch_pending")]
    public async Task AWatchItem_IsCountedAndLeftAlone()
    {
        var watch = _world.AddTask(Yesterday, member: "watch");
        var deadline = _world.AddTask(Yesterday, member: "watchful");

        var run = await _world.Sweep(NewYorkFiveAfterMidnight).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Contain(MissDecision.WatchPendingCode, 1);
        _world.Status(watch.Id).Should().Be(EventStatusCode.Open);
        _world.Status(deadline.Id).Should().Be(EventStatusCode.Closed, "only the exact member key 'watch' is a watch item");
    }

    [Fact(DisplayName = "411 (must fire): a Task held for confirmation (Pending) is not marked")]
    public async Task APendingItem_IsNotMarked()
    {
        var held = _world.AddTask(Yesterday);
        held[EngineEventColumns.ConfirmationState] = new Microsoft.Xrm.Sdk.OptionSetValue((int)EngineConfirmationState.Pending);

        var run = await _world.Sweep(NewYorkFiveAfterMidnight).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Contain(MissDecision.NotOpenWorkCode, 1);
        _world.Writes.Should().BeEmpty();
    }

    public static TheoryData<string, string?> Switches() => new()
    {
        { "deployment-off", MissSweepSwitch.DeploymentOffCode },
        { "not-seeded", MissSweepSwitch.SettingsNotSeededCode },
        { "unavailable", MissSweepSwitch.SettingsUnavailableCode },
        { "engine-off", MissSweepSwitch.EngineOffCode },
        { "miss-sweep-off", MissSweepSwitch.MissSweepOffCode },
        { "no-switches", MissSweepSwitch.SettingsUnavailableCode },
        { "string-true", MissSweepSwitch.MissSweepOffCode },
    };

    [Theory(DisplayName = "411 (ADR-018, must fire): the sweep runs only when the deployment flag AND the tenant kill switches allow it; otherwise nothing is read")]
    [MemberData(nameof(Switches))]
    public async Task EitherSwitchOff_StopsTheRun(string @case, string? code)
    {
        var task = _world.AddTask(Yesterday);
        _world.Enabled = @case != "deployment-off";
        _world.Settings = @case switch
        {
            "not-seeded" => new CurrentSettingsRead(CurrentSettingsState.NotSeeded),
            "unavailable" => new CurrentSettingsRead(CurrentSettingsState.Unavailable, Reason: "two-policies"),
            "engine-off" => MissWorld.SettingsWith("""{"killSwitches":{"engine":false,"missSweep":true}}"""),
            "miss-sweep-off" => MissWorld.SettingsWith("""{"killSwitches":{"engine":true,"missSweep":false}}"""),
            "no-switches" => MissWorld.SettingsWith("""{"gateOverrides":[]}"""),
            "string-true" => MissWorld.SettingsWith("""{"killSwitches":{"engine":true,"missSweep":"true"}}"""),
            _ => _world.Settings,
        };

        var run = await _world.Sweep(NewYorkFiveAfterMidnight).RunAsync("corr-1", CancellationToken.None);

        run.Ran.Should().BeFalse();
        run.SwitchCode.Should().Be(code);
        _world.Queries.Should().BeEmpty("nothing is read");
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "411 (must not fire): with both switches on, the sweep runs")]
    public async Task BothSwitchesOn_Runs()
    {
        _world.AddTask(Yesterday);

        var run = await _world.Sweep(NewYorkFiveAfterMidnight).RunAsync("corr-1", CancellationToken.None);

        run.Ran.Should().BeTrue();
        run.SwitchCode.Should().BeNull();
        run.Marked.Should().Be(1);
    }

    [Fact(DisplayName = "411 (M6 shape): each page is bounded, filtered on origin, state, open statuses and due date, and keyset-paged on the id")]
    public async Task TheQuery_IsBoundedAndKeysetPaged()
    {
        for (var i = 0; i < 5; i++)
            _world.AddTask(Yesterday);
        _world.PageSize = 2;

        var run = await _world.Sweep(NewYorkFiveAfterMidnight).RunAsync("corr-1", CancellationToken.None);

        run.Marked.Should().Be(5);
        var pages = _world.Queries.Where(q => q.Criteria.Conditions.Any(c => c.Operator == ConditionOperator.OnOrBefore)).ToList();
        pages.Should().OnlyContain(q => q.TopCount == 2);
        pages.Should().HaveCount(3);
        var first = pages[0].Criteria.Conditions;
        first.Should().Contain(c => c.AttributeName == EngineEventColumns.Source && c.Operator == ConditionOperator.Equal);
        first.Should().Contain(c => c.AttributeName == EventStateColumns.StateCode && c.Operator == ConditionOperator.Equal);
        first.Should().Contain(c => c.AttributeName == EventStateColumns.StatusCode && c.Operator == ConditionOperator.In);
        first.Should().Contain(c => c.AttributeName == EventStateColumns.DueDate && c.Operator == ConditionOperator.OnOrBefore
            && (DateTime)c.Values.Single() == new DateTime(2027, 3, 2));
        first.Should().NotContain(c => c.Operator == ConditionOperator.GreaterThan);
        pages[1].Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_eventid" && c.Operator == ConditionOperator.GreaterThan);
        MissQuery.Page(Today, null, MissSweepOptions.MaxPageSize).TopCount.Should().Be(MissSweepOptions.MaxPageSize);
        FluentActions.Invoking(() => MissQuery.Page(Today, null, MissSweepOptions.MaxPageSize + 1)).Should().Throw<ArgumentOutOfRangeException>();
        new MissSweepOptions { PageSize = 1_000_000 }.EffectivePageSize.Should().Be(MissSweepOptions.MaxPageSize);
    }

    [Fact(DisplayName = "411: past the page budget the run stops, says so, and the next run continues")]
    public async Task PastThePageBudget_TheNextRunContinues()
    {
        for (var i = 0; i < 5; i++)
            _world.AddTask(Yesterday);
        _world.PageSize = 2;
        _world.MaxPages = 1;
        var sweep = _world.Sweep(NewYorkFiveAfterMidnight);

        var first = await sweep.RunAsync("corr-1", CancellationToken.None);
        first.MoreRows.Should().BeTrue();
        first.Marked.Should().Be(2);

        (await sweep.RunAsync("corr-2", CancellationToken.None)).Marked.Should().Be(2);
        (await sweep.RunAsync("corr-3", CancellationToken.None)).Marked.Should().Be(1);
    }

    [Fact(DisplayName = "411 (retry-safe): a write that meets a changed row is counted for retry, and the next run marks it")]
    public async Task AConflict_IsRetriedByTheNextRun()
    {
        var task = _world.AddTask(Yesterday);
        _world.ChangeBeforeWrite = task.Id;
        var sweep = _world.Sweep(NewYorkFiveAfterMidnight);

        var first = await sweep.RunAsync("corr-1", CancellationToken.None);
        first.Failed.Should().Be(1);
        first.Counts.Should().Contain(MissSweepService.WriteConflictCode, 1);

        (await sweep.RunAsync("corr-2", CancellationToken.None)).Marked.Should().Be(1);
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "411: an unreadable application identity fails the run; nothing is decided")]
    public async Task NoApplicationIdentity_FailsTheRun()
    {
        _world.AddTask(Yesterday);
        _world.AppIdentity = Guid.Empty;

        await FluentActions.Awaiting(() => _world.Sweep(NewYorkFiveAfterMidnight).RunAsync("corr-1", CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("miss.app_identity_unknown*");
        _world.Writes.Should().BeEmpty();
    }
}
