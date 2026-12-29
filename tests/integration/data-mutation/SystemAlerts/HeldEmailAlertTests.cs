using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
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
using Sprk.Bff.Api.Models.Jobs;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Services.SystemAlerts;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.Api.Admin;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SystemAlerts;

/// <summary>
/// The row <c>communications:held</c> (admin-monitoring-list-r1 FR-22): what a run of <c>system-alert-sweep</c> writes for the
/// communication queue, with the real <see cref="DeadLetterQueueService"/> and <see cref="SystemAlertService"/> over a fake Service Bus
/// and an in-memory table. The messages about an e-mail that left the mailbox come from the real queue job and its handler.
/// </summary>
public sealed class HeldEmailAlertTests
{
    private const string Table = "sprk_systemalert";
    private const string JobsQueue = "sdap-jobs";
    private const string EmailQueue = "sdap-communication";

    private const int Open = 100000000;
    private const int Closed = 100000002;

    private readonly InMemoryDataverse _rows = new();
    private readonly FakeDlqServiceBus _bus = new();
    private readonly CapturingLoggerProvider _logs = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 4, 5, 30, 0, TimeSpan.Zero));

    [Fact]
    public async Task Run_EmailsHeld_OpensOneCriticalRowWithTheNumberOfDifferentEmails()
    {
        const string Secret = "Kestrel exhibits from counsel@firm.example";
        Hold("mail-1", secret: Secret);
        Hold("mail-1", secret: Secret); // two sources queued the same e-mail
        Hold("MAIL-1", secret: Secret); // upper and lower case make a different id
        _bus.AddRaw(EmailQueue, $"not a job: {Secret}", "InvalidFormat");

        var result = await RunAsync();

        result.Success.Should().BeTrue();
        _rows.Writes.Should().ContainSingle("the queue has no other row").Which.Fields.Values.Should().NotContain(
            value => value is string && ((string)value).Contains("Kestrel"));
        var row = Row();
        StatusOf(row).Should().Be(Open);
        row.GetAttributeValue<int>("sprk_affected").Should().Be(3);
        row.GetAttributeValue<string>("sprk_key").Should().Be("communications:held");
        row.GetAttributeValue<OptionSetValue>("sprk_severity").Value.Should().Be((int)SystemAlertSeverity.Critical);
        _logs.AllText().Should().NotContain("Kestrel").And.NotContain("mail-1");
    }

    [Theory]
    [InlineData(99, 99)]
    [InlineData(150, 100)] // 100 means 100 or more, as the row's text says
    public async Task Run_ManyEmailsHeld_CountsUpTo100(int emails, int affected)
    {
        for (var i = 0; i < emails; i++)
        {
            Hold($"mail-{i}");
        }

        await RunAsync();

        Row().GetAttributeValue<int>("sprk_affected").Should().Be(affected);
        Row().GetAttributeValue<string>("sprk_whattodo").Should().Contain("100 means 100 or more");
    }

    [Fact]
    public async Task Run_NoneHeldAnyMore_ClosesTheRow()
    {
        Hold("mail-1");
        await RunAsync();
        _bus.Reset();

        (await RunAsync()).Success.Should().BeTrue();

        StatusOf(Row()).Should().Be(Closed);
    }

    [Fact]
    public async Task Run_RowClosedByAPersonWhileAnEmailIsHeld_OpensItAgain()
    {
        Hold("mail-1");
        await RunAsync();
        await _rows.Object.UpdateAsync(
            Table, RowId, new Dictionary<string, object> { ["sprk_alertstatus"] = new OptionSetValue(Closed) }, CancellationToken.None);

        await RunAsync();

        StatusOf(Row()).Should().Be(Open);
        Row().GetAttributeValue<int>("sprk_timesseen").Should().Be(1, "it is a new opening");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Run_NoneHeldIsNotCertain_NeitherRaisesNorResolves(bool unreadable, bool rowIsOpen)
    {
        if (rowIsOpen)
        {
            Hold("mail-1");
            await RunAsync();
            _bus.Reset();
        }

        var before = _rows.Writes.Count;
        for (var i = 0; i < 1000; i++)
        {
            Hold($"gone-{i}", DeadLetterQueueService.LeftMailboxReason);
        }

        Hold("mail-2"); // behind the first 1,000 messages
        _bus.ReceiverFault = queue => unreadable && queue == EmailQueue
            ? new ServiceBusException("unreachable", ServiceBusFailureReason.ServiceTimeout)
            : null;

        var result = await RunAsync();

        result.Success.Should().BeFalse("the queue was not read to its end");
        _rows.Writes.Should().HaveCount(before);
    }

    [Fact]
    public async Task Run_HeldEmailBehindTheFirstPage_IsFound()
    {
        for (var i = 0; i < 250; i++)
        {
            Hold($"gone-{i}", DeadLetterQueueService.LeftMailboxReason);
        }

        Hold("mail-1");

        await RunAsync();

        Row().GetAttributeValue<int>("sprk_affected").Should().Be(1);
    }

    [Theory]
    [InlineData(1, false, "LeftMailbox")]
    [InlineData(2, false, "Poisoned")] // an earlier delivery failed
    [InlineData(1, true, "Poisoned")] // an administrator sent it again
    public async Task Run_EmailThatLeftTheMailbox_CountsUnlessItWasGoneBeforeItsFirstDelivery(
        int delivery, bool sentAgain, string expectedReason)
    {
        var message = Hold(InboundMailWorld.GraphId);
        if (sentAgain)
        {
            await Queues().RedriveMessagesAsync(
                new RedriveRequest { SequenceNumbers = [message.SequenceNumber] }, CancellationToken.None, EmailQueue);
            message = Received(_bus.Sent.Should().ContainSingle().Which.Message, delivery);
        }
        else
        {
            message = Received(new ServiceBusMessage(message.Body), delivery);
        }

        _bus.Reset();

        var (reason, _) = await DeliverAsync(message, new InboundMailWorld { MessageGone = true });
        _bus.AddRaw(EmailQueue, message.Body.ToString(), reason);
        var result = await RunAsync();

        reason.Should().Be(expectedReason);
        result.Success.Should().BeTrue();
        _rows.Writes.Should().HaveCount(expectedReason == "Poisoned" ? 1 : 0);
    }

    // Beside the row: what the queue job leaves on the message for the list of held e-mails (task 023b).
    [Theory]
    [InlineData("file", "StorageIncomplete", true)]
    [InlineData("gone", "MessageGone", false)]
    [InlineData("payload", "InvalidPayload", false)]
    public async Task Delivery_EmailThatEndsHeld_LeavesItsReasonCodeAndCommunicationOnTheMessage(string failure, string expectedReason, bool filed)
    {
        var world = new InboundMailWorld { MessageGone = failure == "gone" };
        world.Fault = operation => failure == "file" && operation.StartsWith("upload", StringComparison.Ordinal) ? new InvalidOperationException("down") : null;
        var job = Hold(failure == "payload" ? "" : InboundMailWorld.GraphId);

        var (reason, properties) = await DeliverAsync(Received(new ServiceBusMessage(job.Body), JobContract.MaxDeliveryCount), world);
        _bus.Reset();
        _bus.AddDeadLetter(EmailQueue, JsonSerializer.Deserialize<JobContract>(job.Body, FakeDlqServiceBus.Json)!, reason, extra: properties.AsReadOnly());
        var (messages, _) = await Queues().ListCommunicationMessagesAsync(10);
        var email = HeldEmail.From(messages.Should().ContainSingle().Which, _time.GetUtcNow());

        email.ReasonCode.Should().Be(expectedReason);
        email.CommunicationId.Should().Be(filed ? world.Communication.Id : null);
    }

    // A test of its own for the settings: they decide which of the two codes a queue has.
    [Theory]
    [InlineData("")]
    [InlineData("SDAP-JOBS")]
    public async Task Run_NoCommunicationQueueOfItsOwn_WritesOnlyTheRowOfTheJobsQueue(string communicationQueue)
    {
        _bus.AddRaw(JobsQueue, "{}", "MaxRetriesExceeded");

        var result = await RunAsync(communicationQueue);

        result.Success.Should().BeTrue();
        _rows.Writes.Should().ContainSingle().Which.Fields["sprk_key"].Should().Be("queues:failed:" + JobsQueue);
    }

    private static Guid RowId { get; } = SystemAlertProblem.For(SystemAlertCode.CommunicationsHeld, null)!.RowId;

    private Entity Row() => _rows.Get(Table, RowId);

    private static int? StatusOf(Entity row) => row.GetAttributeValue<OptionSetValue>("sprk_alertstatus")?.Value;

    private ServiceBusReceivedMessage Hold(string mailboxMessageId, string reason = "Poisoned", string? secret = null) => _bus.AddDeadLetter(
        EmailQueue,
        new JobContract
        {
            JobType = IncomingCommunicationJobHandler.JobTypeName,
            SubjectId = mailboxMessageId,
            Payload = JsonSerializer.SerializeToDocument(
                new { Resource = $"users/{InboundMailWorld.Mailbox}/messages/{mailboxMessageId}", MessageId = mailboxMessageId }),
        },
        reason,
        secret: secret);

    private static ServiceBusReceivedMessage Received(ServiceBusMessage sent, int delivery) => ServiceBusModelFactory.ServiceBusReceivedMessage(
        body: sent.Body, messageId: "m", properties: sent.ApplicationProperties, deliveryCount: delivery);

    /// <summary>Delivers the message through the real queue job and handler; returns the dead-letter reason and the properties written with it.</summary>
    private async Task<(string Reason, IDictionary<string, object> Properties)> DeliverAsync(ServiceBusReceivedMessage message, InboundMailWorld world)
    {
        using var services = new ServiceCollection().AddScoped(_ => world.Handler).BuildServiceProvider();
        var ends = new List<(string, IDictionary<string, object>)>();
        var args = new Mock<ProcessMessageEventArgs>(message, Mock.Of<ServiceBusReceiver>(), CancellationToken.None);
        args.Setup(a => a.DeadLetterMessageAsync(
                message, It.IsAny<IDictionary<string, object>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((ServiceBusReceivedMessage _, IDictionary<string, object> properties, string reason, string _, CancellationToken _) =>
            {
                ends.Add((reason, properties));
                return Task.CompletedTask;
            });

        await new CommunicationJobProcessor(
            _bus.Client, services, NullLogger<CommunicationJobProcessor>.Instance, Options.Create(BusOptions(EmailQueue)), _time)
            .ProcessMessageAsync(args.Object);

        return ends.Should().ContainSingle().Which;
    }

    private static ServiceBusOptions BusOptions(string communicationQueue) => new() { QueueName = JobsQueue, CommunicationQueueName = communicationQueue };

    private DeadLetterQueueService Queues(string communicationQueue = EmailQueue) => new(
        _bus.Client, new CommunicationTelemetry(), Options.Create(BusOptions(communicationQueue)), _logs.CreateLogger<DeadLetterQueueService>());

    private async Task<JobRunResult> RunAsync(string communicationQueue = EmailQueue)
    {
        using var services = new ServiceCollection().AddScoped(_ => Queues(communicationQueue)).BuildServiceProvider();
        var on = new SystemAlertOptions { Enabled = true };
        var options = Mock.Of<IOptionsMonitor<SystemAlertOptions>>(monitor => monitor.CurrentValue == on);
        var alerts = new SystemAlertService(
            _rows.Object,
            options,
            new SystemAlertRecipients(
                _rows.Object, new ConfigurationBuilder().Build(), options, Mock.Of<ISystemUserIdentityResolver>(),
                Mock.Of<IServiceScopeFactory>(), NullLogger<SystemAlertRecipients>.Instance),
            new NotificationService(_rows.Object, NullLogger<NotificationService>.Instance),
            Mock.Of<IServiceScopeFactory>(),
            Options.Create(new DataverseOptions()),
            _time,
            _logs.CreateLogger<SystemAlertService>());
        var job = new SystemAlertSweepJob(
            services.GetRequiredService<IServiceScopeFactory>(), alerts, options, _time, _logs.CreateLogger<SystemAlertSweepJob>());

        return await job.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), Guid.NewGuid().ToString(), JobRunTrigger.Scheduled, new Dictionary<string, object>()),
            CancellationToken.None);
    }
}
