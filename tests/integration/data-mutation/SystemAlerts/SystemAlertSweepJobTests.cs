using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.SystemAlerts;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.Api.Admin;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SystemAlerts;

/// <summary>
/// What a run of <c>system-alert-sweep</c> writes for the queues (admin-monitoring-list-r1 FR-21), with the real
/// <see cref="DeadLetterQueueService"/> and <see cref="SystemAlertService"/> over a fake Service Bus and an in-memory table. The rules of
/// a row and of the bell have their own tests.
/// </summary>
public sealed class SystemAlertSweepJobTests : IClassFixture<SystemAlertSweepJobTests.SweepOnHost>
{
    private const string Table = "sprk_systemalert";
    private const string JobsQueue = "sdap-jobs";
    private const string OtherQueue = "intake-done";

    private const int Open = 100000000;
    private const int Closed = 100000002;

    private readonly SweepOnHost _app;
    private readonly InMemoryDataverse _rows = new();
    private readonly FakeDlqServiceBus _bus = new();
    private readonly CapturingLoggerProvider _logs = new();
    private readonly SystemAlertOptions _alertOptions = new() { Enabled = true };
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 4, 5, 30, 0, TimeSpan.Zero));

    public SystemAlertSweepJobTests(SweepOnHost app) => _app = app;

    [Theory]
    [InlineData(3, 3)]
    [InlineData(100, 100)]
    [InlineData(150, 100)] // the queue service looks at 100 at most
    public async Task Run_QueueWithFailedMessages_OpensItsRowWithTheNumber(int messages, int affected)
    {
        Fail(JobsQueue, messages);

        var result = await RunAsync();

        result.Success.Should().BeTrue();
        var row = Row(JobsQueue);
        StatusOf(row).Should().Be(Open);
        row.GetAttributeValue<int>("sprk_affected").Should().Be(affected);
        row.GetAttributeValue<string>("sprk_key").Should().Be("queues:failed:" + JobsQueue);
        row.GetAttributeValue<string>("sprk_name").Should().Contain(JobsQueue);
        row.GetAttributeValue<string>("sprk_whattodo").Should().Contain("100 or more");
        _rows.Writes.Should().ContainSingle("the queue without failed messages gets no row");
    }

    [Fact]
    public async Task Run_QueueWithoutFailedMessages_ClosesItsRow()
    {
        Fail(JobsQueue, 2);
        await RunAsync();
        _bus.Reset();

        var result = await RunAsync();

        result.Success.Should().BeTrue();
        StatusOf(Row(JobsQueue)).Should().Be(Closed);
        _rows.Writes.Should().HaveCount(2, "one opening and one closing; the queue that never had a row gets no write");
    }

    [Fact]
    public async Task Run_SecondTimeRightAfterTheFirst_ChangesOnlyTheCounterAndLastSeen()
    {
        Fail(JobsQueue, 2);
        await RunAsync();
        var first = Row(JobsQueue);
        _time.Advance(TimeSpan.FromSeconds(1));

        await RunAsync();

        var second = Row(JobsQueue);
        first.Attributes.Keys.Union(second.Attributes.Keys)
            .Where(column => column != "versionnumber")
            .Where(column => !Equals(first.GetAttributeValue<object>(column), second.GetAttributeValue<object>(column)))
            .Should().BeEquivalentTo("sprk_timesseen", "sprk_lastseen");
        second.GetAttributeValue<int>("sprk_timesseen").Should().Be(2);
    }

    [Fact]
    public async Task Run_OneQueueCannotBeRead_LeavesItsRowHandlesTheOthersAndIsNotSuccessful()
    {
        Fail(JobsQueue, 2);
        await RunAsync();
        var before = Row(JobsQueue);
        Fail(OtherQueue, 1);
        _bus.ReceiverFault = queue => queue == JobsQueue ? new ServiceBusException("unreachable", ServiceBusFailureReason.ServiceTimeout) : null;

        var result = await RunAsync();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("1 of 5 sources could not be read.");
        Row(JobsQueue).Attributes.Should().BeEquivalentTo(before.Attributes, "its row is neither raised nor resolved");
        StatusOf(Row(OtherQueue)).Should().Be(Open);
        Heartbeats().Should().Be(2, "one for each attempt");
    }

    [Fact]
    public async Task Run_AlertsOff_ReadsNothingAndIsSuccessful()
    {
        _alertOptions.Enabled = false;
        Fail(JobsQueue, 2);

        var result = await RunAsync();

        (result.Success, result.Skipped).Should().Be((true, false));
        _bus.ReceiverQueues.Should().BeEmpty();
        _rows.Mock.Invocations.Should().BeEmpty();
        Heartbeats().Should().Be(1);
    }

    [Fact]
    public async Task Host_Starts_WithTheSweepRegisteredEveryFifteenMinutes()
    {
        using var client = _app.CreateClient();
        (await client.GetAsync("/healthz")).IsSuccessStatusCode.Should().BeTrue();
        var written = new TaskCompletionSource<Entity>(TaskCreationOptions.RunContinuationsAsynchronously);
        Mock.Get(_app.Services.GetRequiredService<IDataverseService>())
            .Setup(s => s.CreateAsync(It.Is<Entity>(row => row.LogicalName == Table), It.IsAny<CancellationToken>()))
            .Returns((Entity row, CancellationToken _) => { written.TrySetResult(row); return Task.FromResult(row.Id); });
        _app.Bus.AddRaw(JobsQueue, "{}", "MaxRetriesExceeded");

        var jobs = await _app.Services.GetRequiredService<IBackgroundJobStore>().LoadJobsAsync(CancellationToken.None);
        await _app.Services.GetRequiredService<ScheduledJobHost>().TriggerNowAsync("system-alert-sweep", null, CancellationToken.None);

        jobs.Should().ContainSingle(job => job.JobId == "system-alert-sweep")
            .Which.Should().Match<BackgroundJobDefinition>(job => job.Enabled && job.CronSchedule == "*/15 * * * *");
        (await written.Task.WaitAsync(TimeSpan.FromSeconds(30))).GetAttributeValue<string>("sprk_key")
            .Should().Be("queues:failed:" + JobsQueue);
    }

    /// <summary>The test host with the alerts on and a fake Service Bus. Hosted services do not run in it.</summary>
    public sealed class SweepOnHost : CustomWebAppFactory
    {
        internal FakeDlqServiceBus Bus { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("SystemAlerts:Enabled", "true");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ServiceBusClient>();
                services.AddSingleton(Bus.Client);
            });
        }
    }

    private void Fail(string queue, int messages)
    {
        for (var i = 0; i < messages; i++)
        {
            _bus.AddRaw(queue, "{}", "MaxRetriesExceeded");
        }
    }

    private Entity Row(string queue) => _rows.Get(
        Table, SystemAlertProblem.For(SystemAlertCode.QueuesFailed, AlertSubject.Queue(queue, [queue]))!.RowId);

    private static int? StatusOf(Entity row) => row.GetAttributeValue<OptionSetValue>("sprk_alertstatus")?.Value;

    private int Heartbeats() => _logs.Entries.Count(entry => entry.Message.StartsWith("System alert sweep attempt", StringComparison.Ordinal));

    private async Task<JobRunResult> RunAsync()
    {
        using var services = new ServiceCollection()
            .AddScoped(_ => new DeadLetterQueueService(
                _bus.Client,
                new CommunicationTelemetry(),
                Options.Create(new ServiceBusOptions { QueueName = JobsQueue, IntakeEngineCompletionQueueName = OtherQueue }),
                NullLogger<DeadLetterQueueService>.Instance))
            .AddScoped(_ => new RenewalCheckSource().Question(_time))
            .BuildServiceProvider();
        var options = Mock.Of<IOptionsMonitor<SystemAlertOptions>>(monitor => monitor.CurrentValue == _alertOptions);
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
