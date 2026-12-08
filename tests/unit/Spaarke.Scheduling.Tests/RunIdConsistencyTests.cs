using Microsoft.Extensions.Logging;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Spaarke.Scheduling;
using Xunit;

namespace Spaarke.Scheduling.Tests;

/// <summary>
/// #3400: one run, one id. The id the store records is the one the admin jobs API returns, so it is also the id the
/// handler's <see cref="JobRunContext"/> and every host log line for the run must carry.
/// </summary>
public class RunIdConsistencyTests
{
    /// <summary>A store whose run-start id is a fixed value no host could generate, so a mix-up cannot pass by chance.</summary>
    private sealed class FixedRunIdStore(Guid runId, bool failRunStart = false) : IBackgroundJobStore
    {
        private readonly InMemoryBackgroundJobStore _inner = new();

        public List<Guid> StartedRunIds { get; } = new();

        public List<Guid> CompletedRunIds { get; } = new();

        public void AddOrReplaceJob(BackgroundJobDefinition d) => _inner.AddOrReplaceJob(d);

        public Task<IReadOnlyList<BackgroundJobDefinition>> LoadJobsAsync(CancellationToken ct) => _inner.LoadJobsAsync(ct);

        public Task<Guid> RecordRunStartAsync(string jobId, JobRunTrigger trigger, string correlationId, DateTimeOffset? scheduledFireUtc, CancellationToken ct)
        {
            if (failRunStart)
            {
                throw new InvalidOperationException("run-start persistence is down");
            }

            lock (StartedRunIds) StartedRunIds.Add(runId);
            return Task.FromResult(runId);
        }

        public Task RecordRunCompleteAsync(Guid id, JobRunResult result, CancellationToken ct)
        {
            lock (CompletedRunIds) CompletedRunIds.Add(id);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<BackgroundJobRunRecord>> GetRecentRunsAsync(string jobId, int limit, CancellationToken ct) =>
            _inner.GetRecentRunsAsync(jobId, limit, ct);

        public Task<bool> HasRunForScheduledTimeAsync(string jobId, DateTimeOffset scheduledFireUtc, CancellationToken ct) =>
            Task.FromResult(false);

        public Task<bool> SetEnabledAsync(string jobId, bool enabled, CancellationToken ct) => _inner.SetEnabledAsync(jobId, enabled, ct);
    }

    private static readonly Guid StoredRunId = Guid.Parse("c0ffee00-3400-4000-8000-000000000001");

    private static ScheduledJobHostOptions Options() => new()
    {
        RefreshInterval = TimeSpan.FromSeconds(30),
        ShutdownDrainTimeout = TimeSpan.FromSeconds(2),
        MaxLoopSleep = TimeSpan.FromMilliseconds(200),
    };

    private static BackgroundJobDefinition EverySecond(string jobId) =>
        new(jobId, $"Test {jobId}", $"Test job {jobId}", Enabled: true, CronSchedule: "* * * * * *", ConfigJson: null);

    private static async Task WaitAsync(Func<bool> predicate, string because)
    {
        for (var i = 0; i < 200; i++)
        {
            if (predicate()) return;
            await Task.Delay(25);
        }
        throw new TimeoutException(because);
    }

    [Fact]
    public async Task ManualTrigger_ReturnedRunId_IsTheHandlersRunId_AndTheLoggedRunId_3400()
    {
        var registry = new ScheduledJobRegistry();
        var fake = new FakeScheduledJob("manual-id");
        registry.Register(fake);
        var store = new FixedRunIdStore(StoredRunId);
        var log = new ListLogger<ScheduledJobHost>();
        var host = new ScheduledJobHost(registry, store, Options(), log);

        var result = await host.TriggerNowAsync("manual-id", parameters: null, CancellationToken.None);

        result.RunId.Should().Be(StoredRunId, "the API returns the id the store recorded");
        await WaitAsync(() => store.CompletedRunIds.Count == 1 && log.RunIdsOf("completed").Count == 1, "the run must finish");

        fake.LastContext!.RunId.Should().Be(result.RunId, "the handler must see the id the admin API returned");
        log.RunIdsOf("Manual admin trigger dispatched").Should().Equal(result.RunId);
        log.RunIdsOf("Dispatching").Should().ContainSingle().Which.Should().Be(result.RunId, "the dispatch line must carry the id the API returned");
        log.RunIdsOf("completed").Should().ContainSingle().Which.Should().Be(result.RunId, "the completion line must carry the id the API returned");
        store.CompletedRunIds.Should().Equal(result.RunId);
    }

    [Fact]
    public async Task ScheduledRun_HandlerAndLogLines_CarryTheIdTheStoreRecorded_3400()
    {
        var registry = new ScheduledJobRegistry();
        var fake = new FakeScheduledJob("sched-id");
        registry.Register(fake);
        var store = new FixedRunIdStore(StoredRunId);
        store.AddOrReplaceJob(EverySecond("sched-id"));
        var log = new ListLogger<ScheduledJobHost>();
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-08-28T12:00:00Z"));
        var host = new ScheduledJobHost(registry, store, Options(), log, time);

        await host.StartAsync(CancellationToken.None);
        for (var i = 0; i < 400 && store.CompletedRunIds.Count == 0; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(200));
            await Task.Delay(1);
        }
        await host.StopAsync(CancellationToken.None);

        store.StartedRunIds.Should().NotBeEmpty("a scheduled run must record its start");
        fake.LastContext!.RunId.Should().Be(StoredRunId, "the handler must see the id the store recorded");
        log.RunIdsOf("Dispatching").Should().NotBeEmpty().And.OnlyContain(id => id == StoredRunId);
        log.RunIdsOf("completed").Should().NotBeEmpty().And.OnlyContain(id => id == StoredRunId);
        store.CompletedRunIds.Should().OnlyContain(id => id == StoredRunId);
    }

    [Fact]
    public async Task ScheduledRun_WhenRunStartCannotBePersisted_StillRuns_WithOneConsistentId_3400()
    {
        var registry = new ScheduledJobRegistry();
        var fake = new FakeScheduledJob("sched-nostore");
        registry.Register(fake);
        var store = new FixedRunIdStore(StoredRunId, failRunStart: true);
        store.AddOrReplaceJob(EverySecond("sched-nostore"));
        var log = new ListLogger<ScheduledJobHost>();
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-08-28T12:00:00Z"));
        var host = new ScheduledJobHost(registry, store, Options(), log, time);

        await host.StartAsync(CancellationToken.None);
        for (var i = 0; i < 400 && log.RunIdsOf("completed").Count == 0; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(200));
            await Task.Delay(1);
        }
        await host.StopAsync(CancellationToken.None);

        fake.InvocationCount.Should().BeGreaterThan(0, "a run-start persistence failure must not stop the run");
        var handlerRunId = fake.LastContext!.RunId;
        handlerRunId.Should().NotBe(Guid.Empty).And.NotBe(StoredRunId);
        log.RunIdsOf("Dispatching").Should().NotBeEmpty().And.OnlyContain(id => id == handlerRunId);
        log.RunIdsOf("completed").Should().NotBeEmpty().And.OnlyContain(id => id == handlerRunId);
        store.CompletedRunIds.Should().BeEmpty("a run with no stored start has no completion record to write");
    }

    private static ScheduledJobHostOptions RetryOptions() => new()
    {
        RefreshInterval = TimeSpan.FromSeconds(30),
        ShutdownDrainTimeout = TimeSpan.FromSeconds(2),
        MaxLoopSleep = TimeSpan.FromMilliseconds(200),
        RetryPolicy = new JobRetryPolicy { MaxAttempts = 3, BaseDelay = TimeSpan.FromMilliseconds(5), MaxDelay = TimeSpan.FromMilliseconds(20) },
    };

    private static async Task WaitAsync(Func<bool> predicate)
    {
        for (var i = 0; i < 400; i++)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException();
    }

    [Fact]
    public async Task ManualRun_ThatFailsEveryAttempt_LogsOneIdOnEveryLine_AndGivesItToEveryAttempt_3400()
    {
        var registry = new ScheduledJobRegistry();
        var seen = new List<Guid>();
        var fake = new FakeScheduledJob("p1", (c, _) => { lock (seen) seen.Add(c.RunId); throw new InvalidOperationException("boom"); });
        registry.Register(fake);
        var store = new InMemoryBackgroundJobStore();
        var log = new ListLogger<ScheduledJobHost>();
        var host = new ScheduledJobHost(registry, store, RetryOptions(), log);
        var r = await host.TriggerNowAsync("p1", null, CancellationToken.None);
        await WaitAsync(() => store.RunRecords.Any(x => x.RunId == r.RunId && x.CompletedAtUtc is not null));
        seen.Should().HaveCount(3).And.OnlyContain(id => id == r.RunId);
        var all = log.Structured.Where(e => e.Values.ContainsKey("RunId")).Select(e => (e.Message, Id: (Guid)e.Values["RunId"]!)).ToList();
        all.Should().HaveCount(1 + 3 + 3);
        all.Should().OnlyContain(e => e.Id == r.RunId);
        store.RunRecords.Should().ContainSingle();
    }

    [Fact]
    public async Task ManualRun_CancelledByShutdown_LogsOneId_AndDrains_3400()
    {
        var registry = new ScheduledJobRegistry();
        var fake = new FakeScheduledJob("p2", async (c, ct) => { await Task.Delay(Timeout.Infinite, ct); return new JobRunResult(true, null, 0, TimeSpan.Zero); });
        registry.Register(fake);
        var store = new InMemoryBackgroundJobStore();
        var log = new ListLogger<ScheduledJobHost>();
        var host = new ScheduledJobHost(registry, store, RetryOptions(), log);
        var r = await host.TriggerNowAsync("p2", null, CancellationToken.None);
        await WaitAsync(() => fake.InvocationCount == 1);
        await host.StopAsync(CancellationToken.None);
        log.Count(LogLevel.Information, "all in-flight jobs drained").Should().Be(1);
        var all = log.Structured.Where(e => e.Values.ContainsKey("RunId")).Select(e => (e.Message, Id: (Guid)e.Values["RunId"]!)).ToList();
        all.Should().Contain(e => e.Message.Contains("cancelled on attempt"));
        all.Should().OnlyContain(e => e.Id == r.RunId);
        store.RunRecords.Single().Result!.Success.Should().BeFalse();
        fake.LastContext!.RunId.Should().Be(r.RunId);
    }
}
