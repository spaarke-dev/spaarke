using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Finance;

/// <summary>
/// <see cref="InvoiceChangeJobs"/> (ebilling-r1 task 203): the one best-effort producer queues the invoice's re-index AND its parent roll-up for
/// every committed change, each independently, and never throws to the caller.
/// </summary>
/// <remarks>
/// Maintain-class (ADR-038): a helper that queued only the re-index (the state before task 203), or let one failed enqueue stop the other, leaves
/// the Financials or the search index stale with nothing to say so. The queue is a Moq double of <see cref="JobSubmissionService"/>.
/// </remarks>
public sealed class InvoiceChangeJobsTests
{
    private static readonly Guid InvoiceId = Guid.Parse("20300000-0000-4000-8000-000000000001");

    private readonly List<JobContract> _sent = [];

    private static Mock<JobSubmissionService> Queue() => new(
        Microsoft.Extensions.Options.Options.Create(new ServiceBusOptions { QueueName = "q", CommunicationQueueName = "c" }),
        Mock.Of<ILogger<JobSubmissionService>>(),
        new Mock<ServiceBusClient>().Object);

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
        return jobs.Object;
    }

    [Fact(DisplayName = "203: the helper submits exactly one re-index job and one roll-up job, both for the invoice with the same change")]
    public async Task Queues_OneIndexJob_AndOneRollupJob_WithTheSameChange()
    {
        await InvoiceChangeJobs.TryEnqueueAsync(QueueThatFailsFor(null), NullLogger.Instance, InvoiceId, "v7");

        _sent.Should().HaveCount(2);
        var index = _sent.Should().ContainSingle(j => j.JobType == InvoiceIndexingJobHandler.JobTypeName).Subject;
        var rollup = _sent.Should().ContainSingle(j => j.JobType == InvoiceParentRollupJobHandler.JobTypeName).Subject;
        index.IdempotencyKey.Should().Be($"invoice-index-{InvoiceId:N}-v7");
        rollup.IdempotencyKey.Should().Be($"invoice-rollup-{InvoiceId:N}-v7");
        index.SubjectId.Should().Be(InvoiceId.ToString());
        rollup.SubjectId.Should().Be(InvoiceId.ToString());
        rollup.Payload!.RootElement.GetProperty("InvoiceId").GetGuid().Should().Be(InvoiceId);
        rollup.Payload.RootElement.GetProperty("Change").GetString().Should().Be("v7");
    }

    [Fact(DisplayName = "203: a throwing re-index submit still queues the roll-up, and the caller does not see the fault")]
    public async Task FailedIndexSubmit_StillQueuesTheRollup()
    {
        var act = () => InvoiceChangeJobs.TryEnqueueAsync(QueueThatFailsFor(InvoiceIndexingJobHandler.JobTypeName), NullLogger.Instance, InvoiceId, "v7");

        await act.Should().NotThrowAsync();
        _sent.Should().ContainSingle().Which.JobType.Should().Be(InvoiceParentRollupJobHandler.JobTypeName);
    }

    [Fact(DisplayName = "203: a throwing roll-up submit leaves the re-index queued, and the caller does not see the fault")]
    public async Task FailedRollupSubmit_StillQueuesTheIndex()
    {
        var act = () => InvoiceChangeJobs.TryEnqueueAsync(QueueThatFailsFor(InvoiceParentRollupJobHandler.JobTypeName), NullLogger.Instance, InvoiceId, "v7");

        await act.Should().NotThrowAsync();
        _sent.Should().ContainSingle().Which.JobType.Should().Be(InvoiceIndexingJobHandler.JobTypeName);
    }

    [Fact(DisplayName = "203: both submits throwing is logged (ids and exception type only) and never thrown to the caller")]
    public async Task BothSubmitsFail_AreLoggedAndNotThrown()
    {
        var jobs = Queue();
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("secret detail"));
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

    [Fact(DisplayName = "203: the helper ignores the caller's cancellation - it submits with CancellationToken.None")]
    public async Task Submits_WithNoCancellation()
    {
        var tokens = new List<CancellationToken>();
        var jobs = Queue();
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, CancellationToken>((_, ct) => tokens.Add(ct))
            .Returns(Task.CompletedTask);

        await InvoiceChangeJobs.TryEnqueueAsync(jobs.Object, NullLogger.Instance, InvoiceId, "v7");

        tokens.Should().HaveCount(2).And.OnlyContain(t => t == CancellationToken.None);
    }
}
