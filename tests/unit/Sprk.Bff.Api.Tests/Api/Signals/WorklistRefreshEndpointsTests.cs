using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Api.Admin;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Signals;

/// <summary>
/// <c>POST</c> / <c>GET /api/v1/signals/worklist/refresh</c> (the Console Worklist's on-demand check for new work items) over the real
/// BFF bootstrap: the real authorization (any signed-in user, not only an admin), the real <see cref="ScheduledJobHost"/> and its lease,
/// and the distributed cache the job and the route share. The job under the id <c>signal-reevaluation</c> is a counting fake, so the
/// test proves what is started, never what the evaluator writes (that is <see cref="SignalReevaluationJob"/>'s own suite).
/// </summary>
public sealed class WorklistRefreshEndpointsTests : IClassFixture<AdminJobsTestFixture>
{
    private const string Route = "/api/v1/signals/worklist/refresh";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly AdminJobsTestFixture _fixture;

    public WorklistRefreshEndpointsTests(AdminJobsTestFixture fixture)
    {
        _fixture = fixture;
    }

    // ── Authorization ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_Returns401_WhenAnonymous()
    {
        using var client = _fixture.CreateUnauthenticatedClient();
        var job = await ResetAsync();

        var response = await client.PostAsync(Route, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        job.Runs.Should().Be(0, "an anonymous call starts nothing");
    }

    [Fact]
    public async Task Get_Returns401_WhenAnonymous()
    {
        using var client = _fixture.CreateUnauthenticatedClient();
        await ResetAsync();

        var response = await client.GetAsync(Route);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Post_NonAdminUser_StartsTheReevaluationJob()
    {
        using var client = _fixture.CreateNonAdminClient();
        var job = await ResetAsync();

        var response = await client.PostAsync(Route, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, "any signed-in Console user may ask (not only SystemAdmin)");
        var status = await ReadAsync(response);
        status.Started.Should().BeTrue();
        status.State.Should().Be(WorklistRefresh.Running);
        status.RunId.Should().NotBeNull();
        (await job.FirstRun.Task.WaitAsync(TimeSpan.FromSeconds(10))).Trigger.Should().Be(
            JobRunTrigger.ManualAdmin, "the route uses the admin trigger's path (TriggerNowAsync), the same lease and run record");
    }

    [Fact]
    public async Task Get_NonAdminUser_ReturnsIdleWithLastEvaluatedTime()
    {
        using var client = _fixture.CreateNonAdminClient();
        await ResetAsync();
        var evaluated = DateTimeOffset.UtcNow.AddHours(-3);
        await Cache.SetStringAsync(SignalReevaluationJob.LastSuccessCacheKey, evaluated.ToString("o", CultureInfo.InvariantCulture));

        var response = await client.GetAsync(Route);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var status = await ReadAsync(response);
        status.State.Should().Be(WorklistRefresh.Idle);
        status.Started.Should().BeFalse();
        status.LastEvaluatedOn.Should().BeCloseTo(evaluated, TimeSpan.FromMilliseconds(1));
        status.NextRefreshAvailableOn.Should().BeNull("nothing ran in the last 5 minutes");
    }

    // ── Cooldown ───────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_WithinCooldownAfterACompletedRun_ReturnsStateAndStartsNothing()
    {
        using var client = _fixture.CreateNonAdminClient();
        var job = await ResetAsync();
        var asked = DateTimeOffset.UtcNow.AddMinutes(-1);
        var finished = asked.AddSeconds(10);
        await SeedAsync(new WorklistRefresh.RefreshRequest(asked, asked, Guid.NewGuid()), new WorklistRefresh.LastRun(finished, true));

        var response = await client.PostAsync(Route, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK, "the cooldown holds: the current state, no new run");
        var status = await ReadAsync(response);
        status.Started.Should().BeFalse();
        status.State.Should().Be(WorklistRefresh.Completed);
        status.NextRefreshAvailableOn.Should().BeCloseTo(finished + WorklistRefresh.Cooldown, TimeSpan.FromMilliseconds(1));
        job.Runs.Should().Be(0);
    }

    [Fact]
    public async Task Post_Twice_SecondJoinsTheFirstRunInsteadOfQueuingAnother()
    {
        using var client = _fixture.CreateNonAdminClient();
        var release = new TaskCompletionSource();
        var job = await ResetAsync(release.Task);
        try
        {
            var first = await ReadAsync(await client.PostAsync(Route, content: null));
            await job.FirstRun.Task.WaitAsync(TimeSpan.FromSeconds(10));

            var second = await client.PostAsync(Route, content: null);

            second.StatusCode.Should().Be(HttpStatusCode.Accepted);
            var status = await ReadAsync(second);
            status.Started.Should().BeFalse("a run is in progress: a second click must not queue another");
            status.State.Should().Be(WorklistRefresh.Running);
            status.RunId.Should().Be(first.RunId, "the poll follows the run already started");
            job.Runs.Should().Be(1);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task Post_AfterTheCooldown_StartsANewRun()
    {
        using var client = _fixture.CreateNonAdminClient();
        var job = await ResetAsync();
        var asked = DateTimeOffset.UtcNow - WorklistRefresh.Cooldown - TimeSpan.FromMinutes(1);
        await SeedAsync(new WorklistRefresh.RefreshRequest(asked, asked, Guid.NewGuid()), new WorklistRefresh.LastRun(asked.AddSeconds(20), true));

        var response = await client.PostAsync(Route, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await ReadAsync(response)).Started.Should().BeTrue("the last run finished more than 5 minutes ago");
        await job.FirstRun.Task.WaitAsync(TimeSpan.FromSeconds(10));
        job.Runs.Should().Be(1);
    }

    [Fact]
    public async Task Post_AfterAFailedRunWithinCooldown_ReportsFailedAndStartsNothing()
    {
        using var client = _fixture.CreateNonAdminClient();
        var job = await ResetAsync();
        var asked = DateTimeOffset.UtcNow.AddMinutes(-2);
        await SeedAsync(new WorklistRefresh.RefreshRequest(asked, asked, Guid.NewGuid()), new WorklistRefresh.LastRun(asked.AddSeconds(5), false));

        var response = await client.PostAsync(Route, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var status = await ReadAsync(response);
        status.State.Should().Be(WorklistRefresh.Failed);
        status.Started.Should().BeFalse("a failed run still cost a full pass; the cooldown holds");
        job.Runs.Should().Be(0);
    }

    [Fact]
    public async Task Get_AfterTheRunFinishes_ReportsCompleted()
    {
        using var client = _fixture.CreateNonAdminClient();
        var job = await ResetAsync();
        var started = await ReadAsync(await client.PostAsync(Route, content: null));
        await job.FirstRun.Task.WaitAsync(TimeSpan.FromSeconds(10));

        (await ReadAsync(await client.GetAsync(Route))).State.Should().Be(WorklistRefresh.Running, "no finish is recorded yet");

        // What SignalReevaluationJob writes at the end of every full run.
        await WorklistRefresh.WriteLastRunAsync(Cache, new WorklistRefresh.LastRun(DateTimeOffset.UtcNow, true), CancellationToken.None);
        var done = await ReadAsync(await client.GetAsync(Route));

        done.State.Should().Be(WorklistRefresh.Completed);
        done.RequestedOn.Should().Be(started.RequestedOn);
        done.NextRefreshAvailableOn.Should().NotBeNull("the run just finished: the cooldown holds");
    }

    // ── The lease shared with the nightly run (ADR-036 A1 rule 1) ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_WhileTheNightlyRunHoldsTheLease_JoinsItAndStartsNothing()
    {
        using var client = _fixture.CreateNonAdminClient();
        var job = await ResetAsync();
        var lease = _fixture.Services.GetRequiredService<IScheduledJobLease>();
        // What a scheduled tick takes before it dispatches: the job's lease for its cron occurrence.
        var tick = await lease.TryAcquireAsync(
            WorklistRefresh.JobId, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2), CancellationToken.None);
        tick.Status.Should().Be(ScheduledJobLeaseStatus.Granted);
        try
        {
            var response = await client.PostAsync(Route, content: null);

            response.StatusCode.Should().Be(HttpStatusCode.Accepted);
            var status = await ReadAsync(response);
            status.Started.Should().BeFalse();
            status.State.Should().Be(WorklistRefresh.Running, "the ask joins the run in progress; the poll waits for its finish");
            job.Runs.Should().Be(0, "a job never runs twice at once, not even at a user's request");
        }
        finally
        {
            await lease.ReleaseAsync(WorklistRefresh.JobId, tick.Token!, CancellationToken.None);
        }
    }

    [Fact]
    public async Task Post_UserRunHoldsTheSameLeaseTheNightlyTickTakes()
    {
        using var client = _fixture.CreateNonAdminClient();
        var release = new TaskCompletionSource();
        var job = await ResetAsync(release.Task);
        var lease = _fixture.Services.GetRequiredService<IScheduledJobLease>();
        try
        {
            (await ReadAsync(await client.PostAsync(Route, content: null))).Started.Should().BeTrue();
            await job.FirstRun.Task.WaitAsync(TimeSpan.FromSeconds(10));

            var tick = await lease.TryAcquireAsync(
                WorklistRefresh.JobId, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2), CancellationToken.None);

            tick.Status.Should().Be(ScheduledJobLeaseStatus.HeldElsewhere, "the nightly tick would skip while the user's run holds the lease");
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task Post_StaleRunningAskWithNoRunHoldingTheLease_StartsANewRun()
    {
        using var client = _fixture.CreateNonAdminClient();
        var job = await ResetAsync();
        // A run that ended without a recorded finish (host restart, lost lease, MaxRunDuration): the ask still reads running.
        var asked = DateTimeOffset.UtcNow - WorklistRefresh.Cooldown - TimeSpan.FromMinutes(1);
        await WorklistRefresh.WriteRequestAsync(Cache, new WorklistRefresh.RefreshRequest(asked, asked, Guid.NewGuid()), CancellationToken.None);
        (await ReadAsync(await client.GetAsync(Route))).State.Should().Be(WorklistRefresh.Running, "precondition: the lost run reads running");

        var response = await client.PostAsync(Route, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var status = await ReadAsync(response);
        status.Started.Should().BeTrue("the lease is free, so the old run was lost: a new one starts");
        status.RunId.Should().NotBeNull();
        await job.FirstRun.Task.WaitAsync(TimeSpan.FromSeconds(10));
        job.Runs.Should().Be(1);
    }

    [Fact]
    public async Task Post_StaleRunningAskWhileARunHoldsTheLease_JoinsItAndStartsNothing()
    {
        using var client = _fixture.CreateNonAdminClient();
        var job = await ResetAsync();
        var asked = DateTimeOffset.UtcNow - WorklistRefresh.Cooldown - TimeSpan.FromMinutes(1);
        await WorklistRefresh.WriteRequestAsync(Cache, new WorklistRefresh.RefreshRequest(asked, asked, Guid.NewGuid()), CancellationToken.None);
        var lease = _fixture.Services.GetRequiredService<IScheduledJobLease>();
        var held = await lease.TryAcquireAsync(
            WorklistRefresh.JobId, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2), CancellationToken.None);
        held.Status.Should().Be(ScheduledJobLeaseStatus.Granted);
        try
        {
            var response = await client.PostAsync(Route, content: null);

            response.StatusCode.Should().Be(HttpStatusCode.Accepted);
            var status = await ReadAsync(response);
            status.Started.Should().BeFalse("a run really holds the lease: this ask joins it");
            status.State.Should().Be(WorklistRefresh.Running);
            job.Runs.Should().Be(0);
        }
        finally
        {
            await lease.ReleaseAsync(WorklistRefresh.JobId, held.Token!, CancellationToken.None);
        }
    }

    // ── Refusals ───────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_WhenAnAdminDisabledTheJob_Returns409AndStartsNothing()
    {
        using var client = _fixture.CreateNonAdminClient();
        var job = await ResetAsync();
        _fixture.Store.AddOrReplaceJob(new BackgroundJobDefinition(
            WorklistRefresh.JobId, "Signal Re-evaluation", "test", Enabled: false, CronSchedule: "30 2 * * *", ConfigJson: null));

        var response = await client.PostAsync(Route, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("reasonCode").GetString().Should().Be(WorklistRefresh.UnavailableReasonCode);
        job.Runs.Should().Be(0);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private IDistributedCache Cache => _fixture.Services.GetRequiredService<IDistributedCache>();

    /// <summary>Empties the registry, the run store and the three cache keys, and registers a counting fake as the job.</summary>
    private async Task<CountingJob> ResetAsync(Task? release = null)
    {
        var store = _fixture.Store;
        foreach (var name in new[] { "_runs", "_jobs" })
        {
            var field = typeof(InMemoryBackgroundJobStore).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var value = field!.GetValue(store);
            value!.GetType().GetMethod("Clear")!.Invoke(value, null);
        }

        var registryField = typeof(ScheduledJobRegistry).GetField("_jobs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var registryJobs = registryField!.GetValue(_fixture.Registry);
        registryJobs!.GetType().GetMethod("Clear")!.Invoke(registryJobs, null);

        // A run an earlier test released may still be finishing: wait until it has given the lease back.
        var lease = _fixture.Services.GetRequiredService<IScheduledJobLease>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var probe = await lease.TryAcquireAsync(WorklistRefresh.JobId, null, TimeSpan.FromSeconds(5), CancellationToken.None);
            if (probe.Status == ScheduledJobLeaseStatus.Granted)
            {
                await lease.ReleaseAsync(WorklistRefresh.JobId, probe.Token!, CancellationToken.None);
                break;
            }

            DateTime.UtcNow.Should().BeBefore(deadline, "an earlier test's run must release the lease");
            await Task.Delay(50);
        }

        await Cache.RemoveAsync(WorklistRefresh.RequestCacheKey);
        await Cache.RemoveAsync(WorklistRefresh.LastRunCacheKey);
        await Cache.RemoveAsync(SignalReevaluationJob.LastSuccessCacheKey);

        var job = new CountingJob(release ?? Task.CompletedTask);
        _fixture.Registry.Register(job);
        return job;
    }

    private async Task SeedAsync(WorklistRefresh.RefreshRequest request, WorklistRefresh.LastRun lastRun)
    {
        await WorklistRefresh.WriteRequestAsync(Cache, request, CancellationToken.None);
        await WorklistRefresh.WriteLastRunAsync(Cache, lastRun, CancellationToken.None);
    }

    private static async Task<WorklistRefreshStatus> ReadAsync(HttpResponseMessage response)
    {
        var status = await response.Content.ReadFromJsonAsync<WorklistRefreshStatus>(Json);
        status.Should().NotBeNull();
        return status!;
    }

    /// <summary>Stands in for <see cref="SignalReevaluationJob"/> under its id: counts runs and holds each until released.</summary>
    private sealed class CountingJob(Task release) : IScheduledJob
    {
        private int _runs;

        public TaskCompletionSource<JobRunContext> FirstRun { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Runs => Volatile.Read(ref _runs);

        public string JobId => WorklistRefresh.JobId;
        public string DisplayName => "Signal Re-evaluation (test)";
        public string Description => "Counts runs";

        public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _runs);
            FirstRun.TrySetResult(context);
            await release.WaitAsync(cancellationToken);
            return new JobRunResult(true, null, 0, TimeSpan.Zero);
        }
    }
}

/// <summary>The state rules of <see cref="WorklistRefresh.Describe"/> that the route tests do not reach.</summary>
public sealed class WorklistRefreshDescribeTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AnAskThatJoinedARun_IsAnsweredByAFinishJustBeforeIt()
    {
        var ask = new WorklistRefresh.RefreshRequest(Now, Now - WorklistRefresh.JoinGrace, RunId: null);
        var snapshot = new WorklistRefresh.Snapshot(ask, new WorklistRefresh.LastRun(Now.AddSeconds(-3), true), Now.AddSeconds(-3));

        WorklistRefresh.Describe(snapshot, Now.AddSeconds(1)).State.Should().Be(WorklistRefresh.Completed);
    }

    [Fact]
    public void AStartedRun_IsNotAnsweredByAnEarlierFinish()
    {
        var ask = new WorklistRefresh.RefreshRequest(Now, Now, Guid.NewGuid());
        var snapshot = new WorklistRefresh.Snapshot(ask, new WorklistRefresh.LastRun(Now.AddSeconds(-3), true), null);

        WorklistRefresh.Describe(snapshot, Now.AddSeconds(1)).State.Should().Be(WorklistRefresh.Running);
    }

    [Fact]
    public void AnAskWithNoFinish_IsIdleAfterTheRunningWindow_SoALostRunCannotBlockForever()
    {
        var ask = new WorklistRefresh.RefreshRequest(Now, Now, Guid.NewGuid());
        var snapshot = new WorklistRefresh.Snapshot(ask, null, null);

        var status = WorklistRefresh.Describe(snapshot, Now + WorklistRefresh.RunningWindow);

        status.State.Should().Be(WorklistRefresh.Idle);
        status.NextRefreshAvailableOn.Should().BeNull();
    }

    [Fact]
    public void ANightlyRunCountsTowardTheCooldown()
    {
        var snapshot = new WorklistRefresh.Snapshot(null, new WorklistRefresh.LastRun(Now.AddMinutes(-2), true), Now.AddMinutes(-2));

        var status = WorklistRefresh.Describe(snapshot, Now);

        status.State.Should().Be(WorklistRefresh.Idle);
        status.NextRefreshAvailableOn.Should().Be(Now.AddMinutes(-2) + WorklistRefresh.Cooldown);
    }

    [Fact]
    public void AFailedAttemptTheHostWillRetry_StillReadsRunning_NotFailed()
    {
        var ask = new WorklistRefresh.RefreshRequest(Now, Now, Guid.NewGuid());
        var snapshot = new WorklistRefresh.Snapshot(ask, new WorklistRefresh.LastRun(Now.AddSeconds(5), Success: false, Retrying: true), null);

        var status = WorklistRefresh.Describe(snapshot, Now.AddSeconds(10));

        status.State.Should().Be(WorklistRefresh.Running);
        status.RunId.Should().Be(ask.RunId);
    }

    [Fact]
    public void ARetryingFailureThatNeverLands_IsIdleAfterTheRunningWindow()
    {
        var ask = new WorklistRefresh.RefreshRequest(Now, Now, Guid.NewGuid());
        var snapshot = new WorklistRefresh.Snapshot(ask, new WorklistRefresh.LastRun(Now.AddSeconds(5), Success: false, Retrying: true), null);

        WorklistRefresh.Describe(snapshot, Now + WorklistRefresh.RunningWindow).State.Should().Be(WorklistRefresh.Idle);
    }

    [Fact]
    public void AFinalFailure_ReadsFailed()
    {
        var ask = new WorklistRefresh.RefreshRequest(Now, Now, Guid.NewGuid());
        var snapshot = new WorklistRefresh.Snapshot(ask, new WorklistRefresh.LastRun(Now.AddSeconds(5), Success: false, Retrying: false), null);

        WorklistRefresh.Describe(snapshot, Now.AddSeconds(10)).State.Should().Be(WorklistRefresh.Failed);
    }
}
