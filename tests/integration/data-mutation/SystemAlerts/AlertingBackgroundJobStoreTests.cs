using System.Net;
using System.Threading.Channels;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.SystemAlerts;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SystemAlerts;

/// <summary>
/// What a completed job run does to the alert of its job (admin-monitoring-list-r1 FR-07 to FR-10), with a real <see cref="ScheduledJobHost"/>
/// and a test job registered through <c>AddScheduledJob</c>. The rules of a row and of the bell have their own tests.
/// </summary>
public sealed class AlertingBackgroundJobStoreTests :
    IClassFixture<AlertingBackgroundJobStoreTests.JobOnHost>, IAsyncLifetime
{
    private const string Table = "sprk_systemalert";
    private const string JobId = "alert-test-job";
    private const string Key = "jobs:failed:" + JobId;

    private const int Open = 100000000;
    private const int Closed = 100000002;

    /// <summary>Only so that a broken test fails instead of blocking the run. No test waits for it.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private static readonly DateTimeOffset Start = new(2026, 3, 4, 5, 29, 50, TimeSpan.Zero);

    private static readonly Guid RowId = SystemAlertProblem.For(
        SystemAlertCode.JobsFailed, AlertSubject.Job(new BackgroundJobDefinition(JobId, "Alert Test Job", "Test", true, "30 5 * * *", null)))!.RowId;

    private readonly JobOnHost _app;
    private readonly InMemoryDataverse _rows = new();
    private readonly CapturingLoggerProvider _logs = new();
    private readonly TestJob _job = new();
    private readonly TestLease _lease = new();
    private readonly SystemAlertOptions _alertOptions = new() { Enabled = true };
    private readonly ScheduledJobHostOptions _hostOptions = new();

    /// <summary>The scheduler's clock. The alert service has its own, so that moving this one never ends an alert write.</summary>
    private readonly FakeTimeProvider _hostTime = new(Start);
    private readonly FakeTimeProvider _alertTime = new(Start);

    private readonly InMemoryBackgroundJobStore _inner;
    private readonly AlertingBackgroundJobStore _store;
    private readonly ObservedStore _observed;
    private readonly ScheduledJobHost _host;

    public AlertingBackgroundJobStoreTests(JobOnHost app)
    {
        _app = app;

        using var services = new ServiceCollection().AddSingleton(_job).AddScheduledJob<TestJob>("30 5 * * *").BuildServiceProvider();
        var registrations = services.GetServices<ScheduledJobRegistration>().ToList();

        _inner = new InMemoryBackgroundJobStore(registrations);
        _store = new AlertingBackgroundJobStore(_inner, Alerts(), _logs.CreateLogger<AlertingBackgroundJobStore>());
        _observed = new ObservedStore(_store);
        _host = new ScheduledJobHost(
            new ScheduledJobRegistry(registrations), _observed, _hostOptions, NullLogger<ScheduledJobHost>.Instance, _hostTime, _lease);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _host.StopAsync(CancellationToken.None).WaitAsync(Guard);
        _host.Dispose();
    }

    // ── What each outcome does ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Run_FailsThenSucceeds_OpensTheRowWithTheRunsCorrelationIdThenClosesIt()
    {
        _job.Run = (_, _) => throw new InvalidOperationException("job-fault");
        await RunByHandAsync();

        _job.Attempts.Should().Be(3, "the alert follows the last attempt, not each one");
        var row = _rows.Get(Table, RowId);
        StatusOf(row).Should().Be(Open);
        row.GetAttributeValue<int>("sprk_timesseen").Should().Be(1);
        row.GetAttributeValue<string>("sprk_name").Should().Contain("Alert Test Job");
        row.GetAttributeValue<string>("sprk_correlationid").Should().Be(_inner.RunRecords.Single().CorrelationId);
        row.Attributes.Values.OfType<string>().Should().NotContain(text => text.Contains("job-fault"));

        _job.Run = (_, _) => Task.FromResult(Result(success: true));
        await RunByHandAsync();

        StatusOf(_rows.Get(Table, RowId)).Should().Be(Closed);
    }

    [Fact]
    public async Task Run_JobReturnsNotSuccessful_CountsEachRunOnTheRow()
    {
        _job.Run = (_, _) => Task.FromResult(Result(success: false));

        await RunByHandAsync();
        await RunByHandAsync();

        _rows.Get(Table, RowId).GetAttributeValue<int>("sprk_timesseen").Should().Be(2);
    }

    [Theory]
    [InlineData("job fails", true)]
    [InlineData("lease store unreachable", true)]
    [InlineData("another server has it", false)] // recorded as skipped
    public async Task ScheduledRun_RaisesOnlyWhenItFailed(string outcome, bool raises)
    {
        _job.Run = (_, _) => Task.FromResult(Result(success: false));
        _lease.Acquire = outcome switch
        {
            "job fails" => TestLease.Granted,
            "lease store unreachable" => () => throw new ScheduledJobLeaseUnavailableException("lease store is down"),
            _ => () => ScheduledJobLeaseGrant.Held,
        };

        // Loaded before the clock moves, so the 05:30 run is pending however late the host's own loop gets to run.
        await _host.RefreshDefinitionsAsync(CancellationToken.None);
        await _host.StartAsync(CancellationToken.None);
        await MoveTimeUntilARunIsSettledAsync();

        _inner.RunRecords.Should().ContainSingle().Which.Trigger.Should().Be(JobRunTrigger.Scheduled);
        _rows.Writes.Should().HaveCount(raises ? 1 : 0);
        if (!raises)
        {
            _rows.Mock.Invocations.Should().BeEmpty("a skipped run does not resolve either, so Dataverse is not even read");
        }
    }

    [Theory]
    [InlineData("host shutdown", false)]
    [InlineData("lost lease", false)]
    [InlineData("lost lease", true)] // the job catches the cancellation and returns a success
    public async Task Run_StoppedBeforeItEnded_NeitherRaisesNorResolves(string cause, bool jobReturnsSuccess)
    {
        var running = NewSignal();
        _job.Run = async (_, ct) =>
        {
            running.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException) when (jobReturnsSuccess)
            {
            }

            return Result(success: true);
        };
        await _host.TriggerNowAsync(JobId, null, CancellationToken.None);
        await running.Task.WaitAsync(Guard);

        if (cause == "host shutdown")
        {
            await _host.StopAsync(CancellationToken.None).WaitAsync(Guard);
            await _observed.NextSettledAsync();
        }
        else
        {
            _lease.Acquire = () => ScheduledJobLeaseGrant.Held;
            _lease.Renewable = false;
            await MoveTimeUntilARunIsSettledAsync();
        }

        _inner.RunRecords.Should().ContainSingle().Which.Result!.Cancelled.Should().BeTrue();
        _rows.Mock.Invocations.Should().BeEmpty("Dataverse is not even read");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)] // the job catches the cancellation and returns its own result
    [InlineData(true)]
    public async Task Run_LongerThanTheMaximum_CountsAsAFailedRun(bool? jobReturns)
    {
        _hostOptions.MaxRunDuration = TimeSpan.FromMinutes(1);
        _job.Run = async (_, ct) =>
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException) when (jobReturns is not null)
            {
            }

            return Result(jobReturns ?? false);
        };

        await RunByHandAsync();

        var result = _inner.RunRecords.Should().ContainSingle().Which.Result!;
        (result.Success, result.Cancelled).Should().Be((false, false));
        result.ErrorMessage.Should().NotBeNullOrEmpty();
        StatusOf(_rows.Get(Table, RowId)).Should().Be(Open);
    }

    // ── The run is never touched ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Run_AlertWriteThrows_RecordsTheRunUnchanged()
    {
        _rows.Mock.Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("dataverse-fault"));
        var result = Result(success: false);
        _job.Run = (_, _) => Task.FromResult(result);

        (await RunByHandAsync()).Should().BeNull("no exception reaches the scheduler");

        _inner.RunRecords.Should().ContainSingle().Which.Result.Should().BeSameAs(result);
        _logs.Entries.Should().ContainSingle().Which.Message.Should().Contain(Key).And.Contain("not raised");
    }

    [Fact]
    public async Task Run_FailsWhileTheSettingIsOff_IsRecordedUnchangedWithoutADataverseCall()
    {
        _alertOptions.Enabled = false;
        _alertOptions.AdministratorTeamId = Guid.NewGuid();
        var result = Result(success: false);
        _job.Run = (_, _) => Task.FromResult(result);

        (await RunByHandAsync()).Should().BeNull();

        _inner.RunRecords.Should().ContainSingle().Which.Result.Should().BeSameAs(result);
        _rows.Mock.Invocations.Should().BeEmpty("no row and no bell");
    }

    [Fact]
    public async Task Run_AlertWriteNeverAnswers_IsRecordedBeforeItAndEndsAtTheLimit()
    {
        var writing = NewSignal();
        _rows.Mock.Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns(() => { writing.SetResult(); return new TaskCompletionSource<Guid>().Task; });
        var result = Result(success: false);
        _job.Run = (_, _) => Task.FromResult(result);

        await _host.TriggerNowAsync(JobId, null, CancellationToken.None);
        await writing.Task.WaitAsync(Guard);

        _inner.RunRecords.Should().ContainSingle().Which.Result.Should().BeSameAs(result, "the run is recorded first");
        _alertTime.Advance(SystemAlertService.RowTimeLimit);
        (await _observed.NextSettledAsync()).Should().BeNull();
    }

    [Fact]
    public async Task RecordRunCompleteAsync_InnerStoreThrows_PassesTheExceptionOnAndWritesNoAlert()
    {
        var fault = new InvalidOperationException("store-fault");
        var inner = new Mock<IBackgroundJobStore>();
        inner.Setup(s => s.RecordRunStartAsync(JobId, JobRunTrigger.Scheduled, "run-1", null, CancellationToken.None)).ReturnsAsync(Guid.NewGuid());
        inner.Setup(s => s.RecordRunCompleteAsync(It.IsAny<Guid>(), It.IsAny<JobRunResult>(), CancellationToken.None)).ThrowsAsync(fault);
        var store = new AlertingBackgroundJobStore(inner.Object, Alerts(), _logs.CreateLogger<AlertingBackgroundJobStore>());
        var runId = await store.RecordRunStartAsync(JobId, JobRunTrigger.Scheduled, "run-1", null, CancellationToken.None);

        var thrown = await FluentActions.Awaiting(() => store.RecordRunCompleteAsync(runId, Result(success: false), CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();

        thrown.Which.Should().BeSameAs(fault);
        _rows.Mock.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task RecordRunCompleteAsync_JobDefinitionsCannotBeRead_ReturnsAndLogsTheRun()
    {
        var runId = Guid.NewGuid();
        var inner = new Mock<IBackgroundJobStore>();
        inner.Setup(s => s.RecordRunStartAsync(JobId, JobRunTrigger.Scheduled, "run-1", null, CancellationToken.None)).ReturnsAsync(runId);
        inner.Setup(s => s.LoadJobsAsync(CancellationToken.None)).ThrowsAsync(new InvalidOperationException("store-fault"));
        var store = new AlertingBackgroundJobStore(inner.Object, Alerts(), _logs.CreateLogger<AlertingBackgroundJobStore>());
        await store.RecordRunStartAsync(JobId, JobRunTrigger.Scheduled, "run-1", null, CancellationToken.None);

        await store.RecordRunCompleteAsync(runId, Result(success: false), CancellationToken.None);

        _logs.Entries.Should().ContainSingle().Which.Message.Should().Contain(runId.ToString()).And.Contain("no system alert raised or resolved")
            .And.NotContain("store-fault", "the message of an exception stays out of the log");
    }

    // ── Two runs of one job close together ──────────────────────────────────────────────────────────

    [Fact]
    public async Task RecordRunCompleteAsync_LaterRunSucceedsWhileTheAlertOfAFailedOneIsWritten_LeavesTheRowClosed()
    {
        var (writing, answer) = (NewSignal(), NewSignal());
        _rows.Mock.Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns(async (Entity row, CancellationToken _) =>
            {
                writing.SetResult();
                await answer.Task;
                _rows.Seed(row);
                return row.Id;
            });
        var (failed, succeeded) = (await StartRunAsync("run-1"), await StartRunAsync("run-2"));

        var first = _store.RecordRunCompleteAsync(failed, Result(success: false), CancellationToken.None);
        await writing.Task.WaitAsync(Guard);
        var second = _store.RecordRunCompleteAsync(succeeded, Result(success: true), CancellationToken.None);
        await Task.WhenAny(second, Task.Delay(200)); // Without the order the second run finds no row in this time and is done.
        second.IsCompleted.Should().BeFalse();
        answer.SetResult();

        await Task.WhenAll(first, second).WaitAsync(Guard);
        StatusOf(_rows.Get(Table, RowId)).Should().Be(Closed);
    }

    [Fact]
    public async Task RecordRunCompleteAsync_OlderRunCompletesLast_LeavesTheRowOfTheLaterRun()
    {
        var (succeeded, failed) = (await StartRunAsync("run-1"), await StartRunAsync("run-2"));

        await _store.RecordRunCompleteAsync(failed, Result(success: false), CancellationToken.None);
        await _store.RecordRunCompleteAsync(succeeded, Result(success: true), CancellationToken.None);

        StatusOf(_rows.Get(Table, RowId)).Should().Be(Open);
    }

    // ── The memory of started runs ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RecordRunStartAsync_MoreRunsThanAreRemembered_ForgetsTheOldestOnly()
    {
        var runs = new List<Guid>();
        for (var i = 0; i <= AlertingBackgroundJobStore.MaxRunsRemembered; i++)
        {
            runs.Add(await StartRunAsync($"run-{i}"));
        }

        await _store.RecordRunCompleteAsync(runs[0], Result(success: false), CancellationToken.None);
        _rows.Writes.Should().BeEmpty();
        _logs.Entries.Should().ContainSingle().Which.Message.Should().Contain(runs[0].ToString()).And.Contain("without a known start");

        await _store.RecordRunCompleteAsync(runs[1], Result(success: false), CancellationToken.None);
        _rows.Get(Table, RowId).GetAttributeValue<string>("sprk_correlationid").Should().Be("run-1");

        await _store.RecordRunCompleteAsync(runs[1], Result(success: false), CancellationToken.None);
        _logs.Entries.Last().Message.Should().Contain(runs[1].ToString()).And.Contain("without a known start", "a completed run is forgotten");
    }

    // ── The whole application ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Host_WithAJobAddedThroughAddScheduledJob_StartsAndWritesTheAlertOfItsFailedRun()
    {
        using var client = _app.CreateClient();
        (await client.GetAsync("/healthz")).StatusCode.Should().Be(HttpStatusCode.OK);
        var written = new TaskCompletionSource<Entity>(TaskCreationOptions.RunContinuationsAsynchronously);
        Mock.Get(_app.Services.GetRequiredService<IDataverseService>())
            .Setup(s => s.CreateAsync(It.Is<Entity>(row => row.LogicalName == Table), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken _) => { written.TrySetResult(row); return Task.FromResult(row.Id); });
        _app.Job.Run = (_, _) => Task.FromResult(Result(success: false));

        await _app.Services.GetRequiredService<ScheduledJobHost>().TriggerNowAsync(JobId, null, CancellationToken.None);

        (await written.Task.WaitAsync(Guard)).GetAttributeValue<string>("sprk_key").Should().Be(Key);
    }

    /// <summary>The test host with the alerts on and one more job. Hosted services do not run in it, so the job runs only when a test starts it.</summary>
    public sealed class JobOnHost : CustomWebAppFactory
    {
        internal TestJob Job { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("SystemAlerts:Enabled", "true");
            builder.ConfigureTestServices(services => services.AddSingleton(Job).AddScheduledJob<TestJob>("30 5 * * *"));
        }
    }

    // ── Doubles ─────────────────────────────────────────────────────────────────────────────────────

    private static JobRunResult Result(bool success) => new(success, success ? null : "not finished", ProcessedItems: 1, Duration: TimeSpan.Zero);

    private static int? StatusOf(Entity row) => row.GetAttributeValue<OptionSetValue>("sprk_alertstatus")?.Value;

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task<Guid> StartRunAsync(string correlationId) =>
        _store.RecordRunStartAsync(JobId, JobRunTrigger.Scheduled, correlationId, null, CancellationToken.None);

    /// <summary>A manual run to its end, the alert included. Returns the exception the store threw, or null.</summary>
    private async Task<Exception?> RunByHandAsync()
    {
        await _host.TriggerNowAsync(JobId, null, CancellationToken.None);
        return await MoveTimeUntilARunIsSettledAsync();
    }

    /// <summary>Moves the scheduler's clock in small steps (its waits start at moments a test cannot see) until a run was recorded.</summary>
    private async Task<Exception?> MoveTimeUntilARunIsSettledAsync()
    {
        var settled = _observed.NextSettledAsync();
        while (!settled.IsCompleted)
        {
            _hostTime.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(settled, Task.Delay(1));
        }

        return await settled;
    }

    /// <summary>The alert service over the in-memory table. No administrator group is set, so no bell is sent.</summary>
    private SystemAlertService Alerts()
    {
        var options = Mock.Of<IOptionsMonitor<SystemAlertOptions>>(monitor => monitor.CurrentValue == _alertOptions);
        return new(
            _rows.Object,
            options,
            new SystemAlertRecipients(
                _rows.Object, new ConfigurationBuilder().Build(), options, Mock.Of<ISystemUserIdentityResolver>(),
                Mock.Of<IServiceScopeFactory>(), NullLogger<SystemAlertRecipients>.Instance),
            new NotificationService(_rows.Object, NullLogger<NotificationService>.Instance),
            Mock.Of<IServiceScopeFactory>(),
            Options.Create(new DataverseOptions()),
            _alertTime,
            _logs.CreateLogger<SystemAlertService>());
    }

    internal sealed class TestJob : IScheduledJob
    {
        private int _attempts;

        public Func<JobRunContext, CancellationToken, Task<JobRunResult>> Run { get; set; } = (_, _) => Task.FromResult(Result(success: true));

        public int Attempts => _attempts;

        public string JobId => AlertingBackgroundJobStoreTests.JobId;

        public string DisplayName => "Alert Test Job";

        public string Description => "Test";

        public Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attempts);
            return Run(context, cancellationToken);
        }
    }

    private sealed class TestLease : IScheduledJobLease
    {
        public static readonly Func<ScheduledJobLeaseGrant> Granted = () => ScheduledJobLeaseGrant.Granted("token");

        public Func<ScheduledJobLeaseGrant> Acquire { get; set; } = Granted;

        public bool Renewable { get; set; } = true;

        public bool IsDistributed => true;

        public Task<ScheduledJobLeaseGrant> TryAcquireAsync(string jobId, DateTimeOffset? occurrenceUtc, TimeSpan duration, CancellationToken cancellationToken) =>
            Task.FromResult(Acquire());

        public Task<bool> RenewAsync(string jobId, string token, TimeSpan duration, CancellationToken cancellationToken) => Task.FromResult(Renewable);

        public Task ReleaseAsync(string jobId, string token, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Passes every call on and says when a completion has returned, with the exception it threw: what the scheduler sees.</summary>
    private sealed class ObservedStore(IBackgroundJobStore store) : IBackgroundJobStore
    {
        private readonly Channel<Exception?> _settled = Channel.CreateUnbounded<Exception?>();

        public Task<Exception?> NextSettledAsync() => _settled.Reader.ReadAsync().AsTask().WaitAsync(Guard);

        public async Task RecordRunCompleteAsync(Guid runId, JobRunResult result, CancellationToken cancellationToken)
        {
            Exception? thrown = null;
            try
            {
                await store.RecordRunCompleteAsync(runId, result, cancellationToken);
            }
            catch (Exception ex)
            {
                thrown = ex;
                throw;
            }
            finally
            {
                _settled.Writer.TryWrite(thrown);
            }
        }

        public Task<IReadOnlyList<BackgroundJobDefinition>> LoadJobsAsync(CancellationToken cancellationToken) => store.LoadJobsAsync(cancellationToken);

        public Task<Guid> RecordRunStartAsync(string jobId, JobRunTrigger trigger, string correlationId, DateTimeOffset? scheduledFireUtc, CancellationToken cancellationToken) =>
            store.RecordRunStartAsync(jobId, trigger, correlationId, scheduledFireUtc, cancellationToken);

        public Task<bool> HasRunForScheduledTimeAsync(string jobId, DateTimeOffset scheduledFireUtc, CancellationToken cancellationToken) =>
            store.HasRunForScheduledTimeAsync(jobId, scheduledFireUtc, cancellationToken);

        public Task<IReadOnlyList<BackgroundJobRunRecord>> GetRecentRunsAsync(string jobId, int limit, CancellationToken cancellationToken) =>
            store.GetRecentRunsAsync(jobId, limit, cancellationToken);

        public Task<bool> SetEnabledAsync(string jobId, bool enabled, CancellationToken cancellationToken) => store.SetEnabledAsync(jobId, enabled, cancellationToken);
    }
}
