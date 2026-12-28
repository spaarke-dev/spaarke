using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 411b: the miss sweep as an ADR-036 scheduled job. Acceptance 5 of the POML: two instances under one lease run
/// an occurrence once and mark a Task once. The registration: every 15 minutes UTC, the scoped service, the flag bound from configuration.
/// </summary>
public sealed class MissSweepJobTests
{
    // 05:00 UTC on 2027-03-02: the next occurrence is 05:15, past 00:05 New York time, so the Task due 2027-03-01 is missed.
    private static readonly DateTimeOffset Start = new(2027, 3, 2, 5, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Occurrence = new(2027, 3, 2, 5, 15, 0, TimeSpan.Zero);
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(5);

    [Fact(DisplayName = "411 acceptance 5: two instances under one lease run the 15-minute occurrence once and mark the Task once")]
    public async Task TwoInstances_OneLease_OneRun_OneMark()
    {
        var world = new MissWorld();
        var task = world.AddTask(new DateOnly(2027, 3, 1));
        world.Assign(task, MissWorld.ContactA);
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
        world.Writes.Should().ContainSingle("the Task is marked once");
        world.Outbox.Should().ContainSingle("its assignee is told once (task 411d)");
        world.Status(task.Id).Should().Be(EventStatusCode.Closed);

        using var result = JsonDocument.Parse(settled.Single(r => r.Result is { Skipped: false }).Result!.ResultJson!);
        result.RootElement.GetProperty("marked").GetInt32().Should().Be(1);
        result.RootElement.GetProperty("counts").EnumerateObject().Should().BeEmpty();
    }

    [Fact(DisplayName = "411: a run with a write to retry reports Success = false; a switched-off run succeeds and says why")]
    public async Task TheRunResult_CarriesRetriesAndTheSwitch()
    {
        var world = new MissWorld();
        var task = world.AddTask(new DateOnly(2027, 3, 1));
        world.ChangeBeforeWrite = task.Id;
        var time = new FakeTimeProvider(Occurrence);
        var job = new MissSweepJob(Scopes(world, time), time);
        var context = new JobRunContext(Guid.NewGuid(), "corr-411", JobRunTrigger.Scheduled, new Dictionary<string, object>());

        var retry = await job.ExecuteAsync(context, CancellationToken.None);
        retry.Success.Should().BeFalse();
        retry.ErrorMessage.Should().StartWith("miss.retry");

        world.Enabled = false;
        var off = await job.ExecuteAsync(context, CancellationToken.None);
        off.Success.Should().BeTrue();
        off.ResultJson.Should().Contain(MissSweepSwitch.DeploymentOffCode);
    }

    [Fact(DisplayName = "411: the rules module registers the miss sweep every 15 minutes UTC, its scoped service, and the flag OFF by default")]
    public void TheRulesModule_RegistersTheSweep()
    {
        var services = new ServiceCollection();
        Sprk.Bff.Api.Infrastructure.DI.RulesModule.AddRulesModule(services);

        services.Single(d => d.ServiceType == typeof(MissSweepService)).Lifetime.Should().Be(ServiceLifetime.Scoped);
        services.Single(d => d.ServiceType == typeof(MissSweepJob)).Lifetime.Should().Be(ServiceLifetime.Singleton);
        MissSweepJob.DefaultCronSchedule.Should().Be("*/15 * * * *");
        new MissSweepOptions().Enabled.Should().BeFalse("ADR-018: the deployment flag defaults OFF");
        MissSweepOptions.SectionName.Should().Be("Rules:MissSweep");
    }

    private static (ScheduledJobHost Host, InMemoryBackgroundJobStore Store) Instance(MissWorld world, FakeTimeProvider time, IScheduledJobLease lease)
    {
        var registrations = new[] { new ScheduledJobRegistration(new MissSweepJob(Scopes(world, time), time), MissSweepJob.DefaultCronSchedule, Enabled: true) };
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

    private static IServiceScopeFactory Scopes(MissWorld world, TimeProvider time) =>
        new ServiceCollection().AddScoped(_ => world.Sweep(time.GetUtcNow())).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

    private static IEnumerable<InMemoryBackgroundJobStore.RunRecord> Settled(params InMemoryBackgroundJobStore[] stores) =>
        stores.SelectMany(s => s.RunRecords).Where(r => r.CompletedAtUtc is not null);
}
