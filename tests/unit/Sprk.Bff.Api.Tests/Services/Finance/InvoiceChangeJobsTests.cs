using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Finance;

/// <summary>
/// <see cref="InvoiceChangeJobs"/> (ebilling-r1 task 203): the one best-effort producer queues the invoice's re-index (sent at once) AND its
/// parent roll-up (scheduled <see cref="InvoiceParentRollupJobHandler.EnqueueDelay"/> ahead) for every committed change, each independently
/// and concurrently, and never throws to the caller.
/// </summary>
/// <remarks>
/// Maintain-class (ADR-038): a helper that queued only the re-index (the state before task 203), let one failed enqueue stop the other, or sent
/// the roll-up at once (so it can read an approval before its Decision Record exists and overwrite the inline refresh's figures) leaves the
/// Financials or the search index stale or wrong with nothing to say so. The queue is a Moq double of <see cref="JobSubmissionService"/>.
/// </remarks>
public sealed class InvoiceChangeJobsTests
{
    private static readonly Guid InvoiceId = Guid.Parse("20300000-0000-4000-8000-000000000001");

    private readonly List<JobContract> _sent = [];
    private readonly List<(JobContract Job, DateTimeOffset EnqueueAt)> _scheduled = [];

    private static Mock<JobSubmissionService> Queue() => new(
        Microsoft.Extensions.Options.Options.Create(new ServiceBusOptions { QueueName = "q", CommunicationQueueName = "c" }),
        Mock.Of<ILogger<JobSubmissionService>>(),
        new Mock<ServiceBusClient>().Object);

    /// <summary>A queue whose re-index goes through SubmitJobAsync and whose roll-up goes through ScheduleJobAsync; the named job type fails.</summary>
    private JobSubmissionService QueueThatFailsFor(string? failingJobType)
    {
        var jobs = Queue();
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, CancellationToken _) =>
            {
                if (job.JobType == failingJobType)
                {
                    throw new InvalidOperationException("queue unavailable");
                }

                _sent.Add(job);
                return Task.CompletedTask;
            });
        jobs.Setup(j => j.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, DateTimeOffset enqueueAt, CancellationToken _) =>
            {
                if (job.JobType == failingJobType)
                {
                    throw new InvalidOperationException("queue unavailable");
                }

                _scheduled.Add((job, enqueueAt));
                return Task.CompletedTask;
            });
        return jobs.Object;
    }

    [Fact(DisplayName = "203: the helper sends one re-index job and schedules one roll-up job, both for the invoice with the same change")]
    public async Task Queues_OneIndexJob_AndOneScheduledRollupJob_WithTheSameChange()
    {
        await InvoiceChangeJobs.TryEnqueueAsync(QueueThatFailsFor(null), NullLogger.Instance, InvoiceId, "v7");

        var index = _sent.Should().ContainSingle().Subject;
        var rollup = _scheduled.Should().ContainSingle().Subject.Job;
        index.JobType.Should().Be(InvoiceIndexingJobHandler.JobTypeName);
        rollup.JobType.Should().Be(InvoiceParentRollupJobHandler.JobTypeName);
        index.IdempotencyKey.Should().Be($"invoice-index-{InvoiceId:N}-v7");
        rollup.IdempotencyKey.Should().Be($"invoice-rollup-{InvoiceId:N}-v7");
        index.SubjectId.Should().Be(InvoiceId.ToString());
        rollup.SubjectId.Should().Be(InvoiceId.ToString());
        rollup.Payload!.RootElement.GetProperty("InvoiceId").GetGuid().Should().Be(InvoiceId);
        rollup.Payload.RootElement.GetProperty("Change").GetString().Should().Be("v7");
    }

    [Fact(DisplayName = "203: the roll-up is scheduled EnqueueDelay (60 s) after the clock's now, never sent at once; the re-index is not scheduled")]
    public async Task Rollup_IsScheduledAfterTheDelay_NotSentAtOnce()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-09T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

        await InvoiceChangeJobs.TryEnqueueAsync(QueueThatFailsFor(null), NullLogger.Instance, InvoiceId, "v7", clock);

        InvoiceParentRollupJobHandler.EnqueueDelay.Should().Be(TimeSpan.FromSeconds(60));
        _scheduled.Should().ContainSingle().Which.EnqueueAt.Should().Be(clock.GetUtcNow() + TimeSpan.FromSeconds(60));
        _sent.Should().ContainSingle().Which.JobType.Should().Be(InvoiceIndexingJobHandler.JobTypeName, "no roll-up job went through the immediate send");
    }

    [Fact(DisplayName = "203: without a clock the roll-up is scheduled at least the delay after the call started")]
    public async Task Rollup_WithTheSystemClock_IsScheduledAtLeastTheDelayAhead()
    {
        var before = DateTimeOffset.UtcNow;

        await InvoiceChangeJobs.TryEnqueueAsync(QueueThatFailsFor(null), NullLogger.Instance, InvoiceId, "v7");

        _scheduled.Should().ContainSingle().Which.EnqueueAt.Should().BeOnOrAfter(before + InvoiceParentRollupJobHandler.EnqueueDelay);
    }

    [Fact(DisplayName = "203: a throwing re-index submit still schedules the roll-up, and the caller does not see the fault")]
    public async Task FailedIndexSubmit_StillSchedulesTheRollup()
    {
        var act = () => InvoiceChangeJobs.TryEnqueueAsync(QueueThatFailsFor(InvoiceIndexingJobHandler.JobTypeName), NullLogger.Instance, InvoiceId, "v7");

        await act.Should().NotThrowAsync();
        _sent.Should().BeEmpty();
        _scheduled.Should().ContainSingle().Which.Job.JobType.Should().Be(InvoiceParentRollupJobHandler.JobTypeName);
    }

    [Fact(DisplayName = "203: a throwing roll-up schedule leaves the re-index queued, and the caller does not see the fault")]
    public async Task FailedRollupSchedule_StillQueuesTheIndex()
    {
        var act = () => InvoiceChangeJobs.TryEnqueueAsync(QueueThatFailsFor(InvoiceParentRollupJobHandler.JobTypeName), NullLogger.Instance, InvoiceId, "v7");

        await act.Should().NotThrowAsync();
        _scheduled.Should().BeEmpty();
        _sent.Should().ContainSingle().Which.JobType.Should().Be(InvoiceIndexingJobHandler.JobTypeName);
    }

    [Fact(DisplayName = "203: both enqueues throwing is logged once each (ids and exception type only) and never thrown to the caller")]
    public async Task BothSubmitsFail_AreLoggedAndNotThrown()
    {
        var jobs = Queue();
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("secret detail"));
        jobs.Setup(j => j.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("secret detail"));
        var log = new Mock<ILogger>();
        log.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);

        await InvoiceChangeJobs.TryEnqueueAsync(jobs.Object, log.Object, InvoiceId, "v7");

        log.Invocations.Count(i => i.Method.Name == nameof(ILogger.Log) && (LogLevel)i.Arguments[0] == LogLevel.Warning).Should().Be(2);
        log.Invocations.Select(i => i.Arguments.ElementAtOrDefault(2)?.ToString() ?? "").Should().NotContain(s => s.Contains("secret detail"));
    }

    [Fact(DisplayName = "203: a null submitter does nothing and does not throw")]
    public async Task NullSubmitter_DoesNothing()
    {
        var act = () => InvoiceChangeJobs.TryEnqueueAsync(null, NullLogger.Instance, InvoiceId, "v7");

        await act.Should().NotThrowAsync();
    }

    [Fact(DisplayName = "203: the helper ignores the caller's cancellation - it submits and schedules with CancellationToken.None")]
    public async Task Submits_WithNoCancellation()
    {
        var tokens = new List<CancellationToken>();
        var jobs = Queue();
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, CancellationToken>((_, ct) => tokens.Add(ct))
            .Returns(Task.CompletedTask);
        jobs.Setup(j => j.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, DateTimeOffset, CancellationToken>((_, _, ct) => tokens.Add(ct))
            .Returns(Task.CompletedTask);

        await InvoiceChangeJobs.TryEnqueueAsync(jobs.Object, NullLogger.Instance, InvoiceId, "v7");

        tokens.Should().HaveCount(2).And.OnlyContain(t => t == CancellationToken.None);
    }

    [Fact(DisplayName = "203 F3: both enqueues are started before either completes (the re-index waiting on the roll-up proves they are not awaited one after the other)")]
    public async Task BothEnqueues_AreStartedTogether()
    {
        // The re-index submit does not complete until the roll-up schedule has been called. A helper that awaits the submit before it starts the
        // schedule never calls it, and the WaitAsync below times out.
        var rollupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobs = Queue();
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract _, CancellationToken _) => rollupStarted.Task);
        jobs.Setup(j => j.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract _, DateTimeOffset _, CancellationToken _) =>
            {
                rollupStarted.SetResult();
                return Task.CompletedTask;
            });

        var run = InvoiceChangeJobs.TryEnqueueAsync(jobs.Object, NullLogger.Instance, InvoiceId, "v7");

        await run.WaitAsync(TimeSpan.FromSeconds(10));
        rollupStarted.Task.IsCompletedSuccessfully.Should().BeTrue();
    }
}
