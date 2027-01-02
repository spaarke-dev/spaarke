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
/// A run of <c>system-alert-sweep</c> over held e-mails, with the real <see cref="DeadLetterQueueService"/> and
/// <see cref="SystemAlertService"/> over a fake Service Bus and an in-memory table.
/// </summary>
internal sealed class HeldEmailSweepBed
{
    private const string JobsQueue = "sdap-jobs";
    private const string EmailQueue = "sdap-communication";
    private const string EnvironmentUrl = "https://org.example.test";

    public InMemoryDataverse Rows { get; } = new();
    public FakeDlqServiceBus Bus { get; } = new();
    public CapturingLoggerProvider Logs { get; } = new();
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 3, 4, 5, 30, 0, TimeSpan.Zero));

    /// <summary>The daily renewal check as the sweep asks it. The renewals are off unless a test switches them on.</summary>
    public RenewalCheckSource RenewalCheck { get; } = new();

    public ServiceBusReceivedMessage Hold(string mailboxMessageId, string reason = "Poisoned", string? secret = null,
        IReadOnlyDictionary<string, object>? extra = null, DateTimeOffset? enqueued = null) => Bus.AddDeadLetter(
        EmailQueue,
        new JobContract
        {
            JobType = IncomingCommunicationJobHandler.JobTypeName,
            SubjectId = mailboxMessageId,
            Payload = JsonSerializer.SerializeToDocument(
                new { Resource = $"users/{InboundMailWorld.Mailbox}/messages/{mailboxMessageId}", MessageId = mailboxMessageId }),
        },
        reason,
        secret: secret,
        extra: extra,
        enqueued: enqueued);

    public static ServiceBusOptions BusOptions(string communicationQueue) => new() { QueueName = JobsQueue, CommunicationQueueName = communicationQueue };

    public DeadLetterQueueService Queues(string communicationQueue = EmailQueue) => new(
        Bus.Client, new CommunicationTelemetry(), Options.Create(BusOptions(communicationQueue)), Logs.CreateLogger<DeadLetterQueueService>());

    public async Task<JobRunResult> RunAsync(string communicationQueue = EmailQueue)
    {
        using var services = new ServiceCollection().AddScoped(_ => Queues(communicationQueue)).AddScoped(_ => RenewalCheck.Question(Time)).BuildServiceProvider();
        var job = new SystemAlertSweepJob(
            services.GetRequiredService<IServiceScopeFactory>(), Alerts(), AlertsOn(), Time, Logs.CreateLogger<SystemAlertSweepJob>());

        return await job.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), Guid.NewGuid().ToString(), JobRunTrigger.Scheduled, new Dictionary<string, object>()),
            CancellationToken.None);
    }

    private static IOptionsMonitor<SystemAlertOptions> AlertsOn()
    {
        var on = new SystemAlertOptions { Enabled = true };
        return Mock.Of<IOptionsMonitor<SystemAlertOptions>>(monitor => monitor.CurrentValue == on);
    }

    public SystemAlertService Alerts()
    {
        var options = AlertsOn();
        return new SystemAlertService(
            Rows.Object,
            options,
            new SystemAlertRecipients(
                Rows.Object, new ConfigurationBuilder().Build(), options, Mock.Of<ISystemUserIdentityResolver>(),
                Mock.Of<IServiceScopeFactory>(), NullLogger<SystemAlertRecipients>.Instance),
            new NotificationService(Rows.Object, NullLogger<NotificationService>.Instance),
            Mock.Of<IServiceScopeFactory>(),
            Options.Create(new DataverseOptions { EnvironmentUrl = EnvironmentUrl }),
            Time,
            Logs.CreateLogger<SystemAlertService>());
    }
}
