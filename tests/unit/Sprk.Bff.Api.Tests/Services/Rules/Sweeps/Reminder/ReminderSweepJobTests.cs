using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Reminder;

/// <summary>
/// spaarke-rules-engine-r1 task 412: the reminder sweep as an ADR-036 scheduled job, the same three cases as <c>MissSweepJobTests</c> and a
/// fault in one Task.
/// </summary>
public sealed class ReminderSweepJobTests
{
    // Midnight in New York on 2027-03-04 is 05:00 UTC, when the 7-day reminder of a Task due 2027-03-11 starts; the next occurrence is 05:15.
    private static readonly DateTimeOffset Start = new(2027, 3, 4, 5, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Occurrence = new(2027, 3, 4, 5, 15, 0, TimeSpan.Zero);
    private static readonly DateOnly Due = new(2027, 3, 11);
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(5);
    private static readonly JobRunContext Context = new(Guid.NewGuid(), "corr-412", JobRunTrigger.Scheduled, new Dictionary<string, object>());

    [Fact(DisplayName = "412: two instances under one lease run the 15-minute occurrence once and queue the reminder once")]
    public async Task TwoInstances_OneLease_OneRun_OneReminder()
    {
        var world = new ReminderWorld();
        world.AddTask(Due);
        var time = new FakeTimeProvider(Start);
        var lease = new ProcessLocalScheduledJobLease();
        var (hostA, storeA) = Instance(world, time, lease);
        var (hostB, storeB) = Instance(world, time, lease);

        await hostA.StartAsync(CancellationToken.None);
        await hostB.StartAsync(CancellationToken.None);
        for (var step = 0; step < 2000 && Settled(storeA, storeB).Count(r => r.ScheduledFireUtc == Occurrence) < 2; step++)
        {
            time.Advance(Step);
            await Task.Delay(1);
        }

        await hostA.StopAsync(CancellationToken.None);
        await hostB.StopAsync(CancellationToken.None);

        var settled = Settled(storeA, storeB).Where(r => r.ScheduledFireUtc == Occurrence).ToList();
        settled.Should().HaveCount(2, "both instances settle the 05:15 occurrence");
        settled.Count(r => r.Result is { Skipped: false, Success: true }).Should().Be(1, "exactly one instance runs it");
        settled.Count(r => r.Result is { Skipped: true }).Should().Be(1, "the other records it skipped");
        world.Base.Submitted.Should().ContainSingle("the reminder is queued once");
        using var result = JsonDocument.Parse(settled.Single(r => r.Result is { Skipped: false }).Result!.ResultJson!);
        result.RootElement.GetProperty("queued").GetInt32().Should().Be(1);
    }

    [Fact(DisplayName = "412: a run with a fault, unreadable settings or no table reports Success = false and why; a switched-off run succeeds and says why")]
    public async Task TheRunResult_CarriesFaultsAndTheSwitch()
    {
        var world = new ReminderWorld();
        world.AddTask(Due);
        var time = new FakeTimeProvider(Occurrence);
        var job = new ReminderSweepJob(world.Scopes(time), time);

        world.Base.FailSubmit = true;
        var retry = await job.ExecuteAsync(Context, CancellationToken.None);
        retry.Success.Should().BeFalse();
        retry.ErrorMessage.Should().StartWith("reminder.retry");

        world.TableMissing = true;
        var noTable = await job.ExecuteAsync(Context, CancellationToken.None);
        noTable.Success.Should().BeFalse();
        noTable.ErrorMessage.Should().StartWith(ReminderStore.TableMissingCode);

        world.SettingsBody = "{}";
        var unreadable = await job.ExecuteAsync(Context, CancellationToken.None);
        unreadable.Success.Should().BeFalse();
        unreadable.ErrorMessage.Should().StartWith(ReminderSwitch.SettingsUnavailableCode);

        world.SettingsBody = ReminderWorld.Body(sweep: false);
        var off = await job.ExecuteAsync(Context, CancellationToken.None);
        off.Success.Should().BeTrue();
        off.ResultJson.Should().Contain(ReminderSwitch.ReminderSweepOffCode);
    }

    [Fact(DisplayName = "412: one Task whose reminder cannot be queued is counted, does not stop the next Task, and is queued by the next run")]
    public async Task OneTasksFault_DoesNotStopTheOthers()
    {
        var world = new ReminderWorld();
        var first = world.AddTask(Due);
        var second = world.AddTask(Due);
        world.Base.FailSubmitOf = first.Id;

        var run = await world.SweepAsync(Occurrence);
        run.Failed.Should().Be(1);
        run.Counts.Should().Contain(ReminderSweepService.RowFaultCode, 1);
        world.Base.Submitted.Select(j => j.SubjectId).Should().Equal(second.Id.ToString("D"));

        world.Base.FailSubmitOf = null;
        (await world.SweepAsync(Occurrence.AddMinutes(15))).Failed.Should().Be(0);
        world.Base.Submitted.Select(j => j.SubjectId).Should().Contain(first.Id.ToString("D"));
    }

    [Fact(DisplayName = "412: the rules module registers the reminder sweep every 15 minutes UTC, its scoped services, its job handler, and the flag OFF by default")]
    public void TheRulesModule_RegistersTheSweep()
    {
        var services = new ServiceCollection();
        Sprk.Bff.Api.Infrastructure.DI.RulesModule.AddRulesModule(services);

        foreach (var scoped in new[] { typeof(ReminderSweepService), typeof(ReminderPlanner), typeof(ReminderStore), typeof(ReminderNotifier), typeof(ReminderSettingsSource) })
            services.Single(d => d.ServiceType == scoped).Lifetime.Should().Be(ServiceLifetime.Scoped, scoped.Name);
        services.Single(d => d.ServiceType == typeof(ReminderSweepJob)).Lifetime.Should().Be(ServiceLifetime.Singleton);
        services.Should().ContainSingle(d => d.ServiceType == typeof(IJobHandler) && d.ImplementationType == typeof(ReminderDeliveryJobHandler));
        ReminderSweepJob.DefaultCronSchedule.Should().Be("*/15 * * * *");
        new ReminderSweepOptions().Enabled.Should().BeFalse("ADR-018: the deployment flag defaults OFF");
        ReminderSweepOptions.SectionName.Should().Be("Rules:ReminderSweep");
    }

    private static (ScheduledJobHost Host, InMemoryBackgroundJobStore Store) Instance(ReminderWorld world, FakeTimeProvider time, IScheduledJobLease lease)
    {
        var registrations = new[] { new ScheduledJobRegistration(new ReminderSweepJob(world.Scopes(time), time), ReminderSweepJob.DefaultCronSchedule, Enabled: true) };
        var store = new InMemoryBackgroundJobStore(registrations);
        var host = new ScheduledJobHost(
            new ScheduledJobRegistry(registrations), store,
            new ScheduledJobHostOptions
            {
                RefreshInterval = TimeSpan.FromHours(1),
                ShutdownDrainTimeout = TimeSpan.FromSeconds(2),
                MaxLoopSleep = Step,
                LeaseDuration = TimeSpan.FromMinutes(5),
                RunScheduledJobs = true,
            },
            NullLogger<ScheduledJobHost>.Instance, time, lease);
        return (host, store);
    }

    private static IEnumerable<InMemoryBackgroundJobStore.RunRecord> Settled(params InMemoryBackgroundJobStore[] stores) =>
        stores.SelectMany(s => s.RunRecords).Where(r => r.CompletedAtUtc is not null);
}
