using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;

namespace Sprk.Bff.Api.Tests.Services.Finance;

/// <summary>
/// ebilling-r1 task 152: a <see cref="JobSubmissionService"/> double for the producers of an invoice's re-index (line decisions, adjustments,
/// corrections, overrides). It records the jobs submitted and can fault, so a producer's test proves the key it queues under and that a failed
/// enqueue never fails the change it follows. Task 203: the producers now queue the parent roll-up beside the re-index; <see cref="Sent"/> keeps
/// the re-index jobs only (what these tests were written about) and <see cref="RollupSent"/> holds the roll-up jobs.
/// </summary>
public sealed class IndexQueueDouble
{
    public IndexQueueDouble()
    {
        var jobs = new Mock<JobSubmissionService>(
            Microsoft.Extensions.Options.Options.Create(new ServiceBusOptions { QueueName = "q", CommunicationQueueName = "c" }),
            Mock.Of<ILogger<JobSubmissionService>>(),
            new Mock<ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, CancellationToken _) =>
            {
                if (Fault is { } fault)
                {
                    throw fault;
                }

                // A roll-up job must be SCHEDULED (below); one sent at once is recorded apart so a test can assert there is none.
                (job.JobType == InvoiceParentRollupJobHandler.JobTypeName ? RollupSentImmediately : Sent).Add(job);
                return Task.CompletedTask;
            });
        jobs.Setup(j => j.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, DateTimeOffset enqueueAt, CancellationToken _) =>
            {
                if (Fault is { } fault)
                {
                    throw fault;
                }

                RollupSent.Add(job);
                RollupEnqueueAt.Add(enqueueAt);
                return Task.CompletedTask;
            });
        Submitter = jobs.Object;
    }

    /// <summary>The re-index jobs the producer queued, in order.</summary>
    public List<JobContract> Sent { get; } = [];

    /// <summary>The parent roll-up jobs the producer scheduled (task 203; scheduled, not sent at once), in order.</summary>
    public List<JobContract> RollupSent { get; } = [];

    /// <summary>The delivery time of each job in <see cref="RollupSent"/>, same order.</summary>
    public List<DateTimeOffset> RollupEnqueueAt { get; } = [];

    /// <summary>Roll-up jobs that were sent at once instead of scheduled (must stay empty).</summary>
    public List<JobContract> RollupSentImmediately { get; } = [];

    /// <summary>When set, every submit throws it (a Service Bus outage).</summary>
    public Exception? Fault { get; set; }

    public JobSubmissionService Submitter { get; }
}
