using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Endpoints.Onboarding;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Models.Jobs;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Ai.Membership.Events;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Api.Admin;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Platform;

/// <summary>
/// Each Service Bus send site sends through <see cref="ServiceBusSenderCache"/>: a second send reuses the sender (one
/// <c>CreateSender</c> per queue or topic, not one per send) and the site never disposes a sender the cache owns. One test per site
/// family. The Office workers' retry sends (<c>ProfileSummaryWorker</c>, <c>UploadFinalizationWorker</c>) sit behind private paths that
/// need the whole worker pipeline; <c>ServiceBusSenderGuardTests</c> (ArchTests) pins that no site, those two included, calls
/// <c>CreateSender</c> itself.
/// </summary>
[Trait("status", "new")]
public class ServiceBusSenderCacheSitesTests
{
    private static (Mock<ServiceBusClient> Client, Dictionary<string, Mock<ServiceBusSender>> Senders) NewBus()
    {
        var senders = new Dictionary<string, Mock<ServiceBusSender>>(StringComparer.Ordinal);
        var client = new Mock<ServiceBusClient>();
        client.Setup(c => c.CreateSender(It.IsAny<string>())).Returns((string name) =>
        {
            var sender = new Mock<ServiceBusSender>();
            sender.Setup(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            sender.Setup(s => s.ScheduleMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(1L);
            senders[name] = sender;
            return sender.Object;
        });
        return (client, senders);
    }

    [Fact]
    public async Task JobSubmissionService_EverySendToAQueue_ReusesOneSender_AndNeverDisposesIt()
    {
        var (client, senders) = NewBus();
        await using var cache = new ServiceBusSenderCache(client.Object);
        var options = Options.Create(new ServiceBusOptions { QueueName = "jobs", CommunicationQueueName = "comms" });
        var service = new JobSubmissionService(options, NullLogger<JobSubmissionService>.Instance, cache);

        await service.SubmitJobAsync(new JobContract { JobType = "A" });
        await service.SubmitJobAsync(new JobContract { JobType = "B" });
        await service.ScheduleJobAsync(new JobContract { JobType = "C" }, new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        await service.SubmitCommunicationJobAsync(new JobContract { JobType = "D" });
        await service.SubmitToNamedQueueAsync(new JobContract { JobType = "E" }, "engine-requests");
        await service.SubmitToNamedQueueAsync(new JobContract { JobType = "F" }, "engine-requests");

        client.Verify(c => c.CreateSender("jobs"), Times.Once);
        client.Verify(c => c.CreateSender("comms"), Times.Once);
        client.Verify(c => c.CreateSender("engine-requests"), Times.Once);
        senders["jobs"].Verify(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        senders["jobs"].Verify(s => s.ScheduleMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Once);
        senders.Values.Should().OnlyContain(s => s.Invocations.All(i => i.Method.Name != nameof(ServiceBusSender.DisposeAsync)),
            "the cache owns the sender; the site must not close the link the next send reuses");
    }

    [Fact]
    public async Task JobSubmissionService_BuiltOverAClient_SendsThroughItsOwnCache()
    {
        var (client, _) = NewBus();
        var service = new JobSubmissionService(
            Options.Create(new ServiceBusOptions { QueueName = "jobs" }), NullLogger<JobSubmissionService>.Instance, client.Object);

        await service.SubmitJobAsync(new JobContract { JobType = "A" });
        await service.SubmitJobAsync(new JobContract { JobType = "B" });

        client.Verify(c => c.CreateSender("jobs"), Times.Once);
    }

    [Fact]
    public async Task JobSubmissionService_WhenTheSendFails_StillSurfacesTheFailure()
    {
        var sender = new Mock<ServiceBusSender>();
        sender.Setup(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("broker unavailable", ServiceBusFailureReason.ServiceCommunicationProblem));
        var client = new Mock<ServiceBusClient>();
        client.Setup(c => c.CreateSender("jobs")).Returns(sender.Object);
        await using var cache = new ServiceBusSenderCache(client.Object);
        var service = new JobSubmissionService(
            Options.Create(new ServiceBusOptions { QueueName = "jobs" }), NullLogger<JobSubmissionService>.Instance, cache);

        var submit = () => service.SubmitJobAsync(new JobContract { JobType = "A" });

        await submit.Should().ThrowAsync<ServiceBusException>();
    }

    [Fact]
    public async Task JobSubmissionService_WhenTheCachedSenderClosed_SendsOnAReplacement()
    {
        var closed = false;
        var first = new Mock<ServiceBusSender>();
        first.SetupGet(s => s.IsClosed).Returns(() => closed);
        var second = new Mock<ServiceBusSender>();
        var client = new Mock<ServiceBusClient>();
        client.SetupSequence(c => c.CreateSender("jobs")).Returns(first.Object).Returns(second.Object);
        await using var cache = new ServiceBusSenderCache(client.Object);
        var service = new JobSubmissionService(
            Options.Create(new ServiceBusOptions { QueueName = "jobs" }), NullLogger<JobSubmissionService>.Instance, cache);

        await service.SubmitJobAsync(new JobContract { JobType = "A" });
        closed = true;
        await service.SubmitJobAsync(new JobContract { JobType = "B" });

        first.Verify(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()), Times.Once);
        second.Verify(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task MembershipEventPublisher_EveryPublish_ReusesTheTopicSender()
    {
        var (client, senders) = NewBus();
        await using var cache = new ServiceBusSenderCache(client.Object);
        var publisher = new MembershipEventPublisher(
            client.Object,
            Options.Create(new MembershipEventPublisherOptions { Enabled = true, TopicName = "sprk-membership-changes" }),
            NullLogger<MembershipEventPublisher>.Instance,
            cache);

        await publisher.PublishAsync(Event(), CancellationToken.None);
        await publisher.PublishAsync(Event(), CancellationToken.None);

        client.Verify(c => c.CreateSender("sprk-membership-changes"), Times.Once);
        var sender = senders["sprk-membership-changes"];
        sender.Verify(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        sender.Verify(s => s.DisposeAsync(), Times.Never);
    }

    [Fact]
    public async Task MembershipEventPublisher_WhenTheSendFails_StaysFireAndForget()
    {
        var sender = new Mock<ServiceBusSender>();
        sender.Setup(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("broker unavailable"));
        var client = new Mock<ServiceBusClient>();
        client.Setup(c => c.CreateSender(It.IsAny<string>())).Returns(sender.Object);
        await using var cache = new ServiceBusSenderCache(client.Object);
        var publisher = new MembershipEventPublisher(
            client.Object, Options.Create(new MembershipEventPublisherOptions { Enabled = true }),
            NullLogger<MembershipEventPublisher>.Instance, cache);

        var publish = () => publisher.PublishAsync(Event(), CancellationToken.None);

        await publish.Should().NotThrowAsync("a membership publish never faults (FR-2P2.6)");
    }

    [Fact]
    public async Task OfficeJobQueue_EveryQueuedJob_ReusesTheFinalizationSender()
    {
        var (client, senders) = NewBus();
        await using var cache = new ServiceBusSenderCache(client.Object);
        var queue = new OfficeJobQueue(client.Object, Options.Create(new ServiceBusOptions()), NullLogger<OfficeJobQueue>.Instance, cache);

        await QueueOne(queue);
        await QueueOne(queue);

        client.Verify(c => c.CreateSender("office-upload-finalization"), Times.Once);
        var sender = senders["office-upload-finalization"];
        sender.Verify(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        sender.Verify(s => s.DisposeAsync(), Times.Never);
    }

    [Fact]
    public async Task OfficeJobQueue_BuiltOverAClient_SendsThroughItsOwnCache()
    {
        var (client, _) = NewBus();
        var queue = new OfficeJobQueue(client.Object, Options.Create(new ServiceBusOptions()), NullLogger<OfficeJobQueue>.Instance);

        await QueueOne(queue);
        await QueueOne(queue);

        client.Verify(c => c.CreateSender("office-upload-finalization"), Times.Once);
    }

    [Fact]
    public async Task DeadLetterQueueService_EveryRedrive_ReusesTheQueueSender()
    {
        const string jobsQueue = "jobs-queue";
        var bus = new FakeDlqServiceBus();
        await using var cache = new ServiceBusSenderCache(bus.Client);
        var service = new DeadLetterQueueService(
            bus.Client,
            new Sprk.Bff.Api.Telemetry.CommunicationTelemetry(),
            Options.Create(new ServiceBusOptions { QueueName = jobsQueue }),
            NullLogger<DeadLetterQueueService>.Instance,
            intakeOptions: null,
            senderCache: cache);
        var first = bus.AddDeadLetter(jobsQueue, new JobContract { JobType = "SendCommunication" }, "Poisoned");
        var second = bus.AddDeadLetter(jobsQueue, new JobContract { JobType = "SendCommunication" }, "Poisoned");

        var one = await service.RedriveMessagesAsync(new RedriveRequest { SequenceNumbers = [first.SequenceNumber] });
        var two = await service.RedriveMessagesAsync(new RedriveRequest { SequenceNumbers = [second.SequenceNumber] });

        one.SuccessCount.Should().Be(1);
        two.SuccessCount.Should().Be(1);
        bus.Sent.Should().HaveCount(2).And.OnlyContain(m => m.Queue == jobsQueue);
        Mock.Get(bus.Client).Verify(c => c.CreateSender(jobsQueue), Times.Once, "the re-drive sender is the shared one, not one per call");
    }

    [Fact]
    public async Task RetrySender_ForTheSameQueue_SharesTheCachesSender_AndNeverDisposesIt()
    {
        var (client, senders) = NewBus();
        await using var cache = new ServiceBusSenderCache(client.Object);
        var a = new JobMessageRetry.RetrySender(client.Object, "jobs", cache);
        var b = new JobMessageRetry.RetrySender(client.Object, "jobs", cache);

        a.Get().Should().BeSameAs(b.Get());
        a.Get().Should().BeSameAs(cache.Get("jobs"));

        client.Verify(c => c.CreateSender("jobs"), Times.Once);
        senders["jobs"].Verify(s => s.DisposeAsync(), Times.Never);
    }

    [Fact]
    public void RetrySender_BuiltOverAClient_CreatesTheSenderOnceAcrossRetries()
    {
        var (client, _) = NewBus();
        var retry = new JobMessageRetry.RetrySender(client.Object, "jobs");

        retry.Get();
        retry.Get();

        client.Verify(c => c.CreateSender("jobs"), Times.Once);
    }

    [Fact]
    public async Task ServiceBusProvisioningEnqueuer_EveryEnqueue_ReusesTheL2QueueSender()
    {
        var (client, senders) = NewBus();
        await using var cache = new ServiceBusSenderCache(client.Object);
        var enqueuer = new ServiceBusProvisioningEnqueuer(
            cache, Options.Create(new OnboardingOptions { QueueName = "sprk-provisioning-jobs" }), NullLogger<ServiceBusProvisioningEnqueuer>.Instance);

        await enqueuer.EnqueueAsync("handler", "run-1", "customer-1", "{\"a\":1}", CancellationToken.None);
        await enqueuer.EnqueueAsync("handler", "run-2", "customer-1", "{\"a\":2}", CancellationToken.None);

        client.Verify(c => c.CreateSender("sprk-provisioning-jobs"), Times.Once);
        senders["sprk-provisioning-jobs"].Verify(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task ServiceBusProvisioningEnqueuer_WhenTheSenderClosed_EnqueuesOnAReplacement()
    {
        var closed = false;
        var first = new Mock<ServiceBusSender>();
        first.SetupGet(s => s.IsClosed).Returns(() => closed);
        var second = new Mock<ServiceBusSender>();
        var client = new Mock<ServiceBusClient>();
        client.SetupSequence(c => c.CreateSender("sprk-provisioning-jobs")).Returns(first.Object).Returns(second.Object);
        await using var cache = new ServiceBusSenderCache(client.Object);
        var enqueuer = new ServiceBusProvisioningEnqueuer(
            cache, Options.Create(new OnboardingOptions { QueueName = "sprk-provisioning-jobs" }), NullLogger<ServiceBusProvisioningEnqueuer>.Instance);

        await enqueuer.EnqueueAsync("handler", "run-1", "customer-1", "{\"a\":1}", CancellationToken.None);
        closed = true; // a long-lived singleton used to keep the dead sender for the life of the process
        await enqueuer.EnqueueAsync("handler", "run-2", "customer-1", "{\"a\":2}", CancellationToken.None);

        second.Verify(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private static Task QueueOne(OfficeJobQueue queue) =>
        queue.QueueUploadFinalizationAsync(
            Guid.NewGuid(), "idem", "corr", "user",
            new SaveRequest { ContentType = SaveContentType.Document },
            "b!drive", "item", "file.docx", 10, Guid.NewGuid(), isVersionSave: false, owningTeamId: null, CancellationToken.None);

    private static MembershipChangedEvent Event() => new()
    {
        PersonId = Guid.NewGuid(),
        PersonIdType = PersonIdentityType.User,
        EntityLogicalName = "sprk_matter",
        EntityRecordId = Guid.NewGuid(),
        SourceField = "ownerid",
        Role = "owner",
        MutationType = MembershipMutationType.Added,
        CorrelationId = "corr-1",
        OccurredOnUtc = new DateTime(2026, 6, 22, 14, 30, 0, DateTimeKind.Utc),
    };
}
