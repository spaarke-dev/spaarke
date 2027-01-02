using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>spaarke-rules-engine-r1 task 500 (ADR-010, ADR-032): the Intake area registers its entry points and fail-closed defaults in <c>RulesModule.Intake.cs</c> only.</summary>
public sealed class CandidateRegistrationTests
{
    private static ServiceDescriptor Single(IServiceCollection services, Type serviceType) =>
        services.Where(d => d.ServiceType == serviceType).Should().ContainSingle().Subject;

    [Fact(DisplayName = "500: the module registers the intake and the dispositions, and the seams default to the fail-closed Null Objects")]
    public void AddRulesModule_RegistersTheIntakeArea()
    {
        var services = new ServiceCollection();

        services.AddRulesModule();

        Single(services, typeof(CandidateIntake)).ImplementationType.Should().Be<CandidateIntake>();
        Single(services, typeof(CandidateDispositions)).ImplementationType.Should().Be<CandidateDispositions>();
        Single(services, typeof(ICandidateStore)).Lifetime.Should().Be(ServiceLifetime.Scoped);
        Single(services, typeof(ICandidateActionRecorder)).Lifetime.Should().Be(ServiceLifetime.Scoped);
        Single(services, typeof(ICandidateAccess)).ImplementationType.Should().Be<FactResolverCandidateAccess>();
    }

    [Fact(DisplayName = "500: an adapter registered after the module replaces the Null Object (the last registration is the one resolved)")]
    public void AnAdapterRegisteredLater_Replaces_TheDefault()
    {
        var services = new ServiceCollection();
        services.AddRulesModule();

        services.AddScoped<ICandidateStore, InMemoryCandidateStore>();

        services.Last(d => d.ServiceType == typeof(ICandidateStore)).ImplementationType.Should().Be<InMemoryCandidateStore>();
    }

    [Theory(DisplayName = "500b: the store and the recorder are the Dataverse ones only while the flag is on; every part can be made; the resumer's schedule is disabled in both states")]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("false", false)]
    [InlineData("1", false)]
    [InlineData("yes", false)]
    public void TheFlag_DecidesTheStoreAndTheRecorderTogether(string? configured, bool on)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(Flag(configured));
        services.AddRulesModule();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new Mock<IGenericEntityService>().Object);
        services.AddSingleton(new Mock<IRecordOwnershipResolver>().Object);
        services.AddSingleton(new Mock<IScheduledJobLease>().Object);
        services.AddSingleton((RecordCreationService)RuntimeHelpers.GetUninitializedObject(typeof(RecordCreationService)));
        services.AddSingleton((JobSubmissionService)RuntimeHelpers.GetUninitializedObject(typeof(JobSubmissionService)));
        services.AddSingleton(new Mock<ISystemUserIdentityResolver>().Object);
        services.AddSingleton((ContactUserRepresentation)RuntimeHelpers.GetUninitializedObject(typeof(ContactUserRepresentation)));
        services.AddSingleton((OutboxService)RuntimeHelpers.GetUninitializedObject(typeof(OutboxService)));
        services.AddSingleton((SignalRDeliveryService)RuntimeHelpers.GetUninitializedObject(typeof(SignalRDeliveryService)));
        services.AddSingleton<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>(new TestInfrastructure.CallerRecordAccessProbeDouble()); // the external access module's
        services.AddSingleton(new Mock<Sprk.Bff.Api.Infrastructure.Cache.ITenantCache>().Object);
        services.AddSingleton((Sprk.Bff.Api.Services.Finance.Files.StoredFileService)RuntimeHelpers.GetUninitializedObject(typeof(Sprk.Bff.Api.Services.Finance.Files.StoredFileService))); // the finance module's

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var (store, recorder) = (scope.ServiceProvider.GetRequiredService<ICandidateStore>(), scope.ServiceProvider.GetRequiredService<ICandidateActionRecorder>());
        store.Should().BeOfType(on ? typeof(DataverseCandidateStore) : typeof(UnavailableCandidateStore));
        recorder.Should().BeOfType(on ? typeof(CandidateActionRecorder) : typeof(UnavailableCandidateActionRecorder));
        ReferenceEquals(store, scope.ServiceProvider.GetRequiredService<DataverseCandidateStore>()).Should().Be(on);
        ReferenceEquals(recorder, scope.ServiceProvider.GetRequiredService<CandidateActionRecorder>()).Should().Be(on);
        scope.ServiceProvider.GetRequiredService<CandidateDispositions>().Should().BeOfType<CandidateDispositions>();
        scope.ServiceProvider.GetRequiredService<CandidateDefaultReviewer>().Should().BeOfType<CandidateDefaultReviewer>();
        scope.ServiceProvider.GetRequiredService<CandidateNotifier>().Should().BeOfType<CandidateNotifier>();
        scope.ServiceProvider.GetRequiredService<CandidateResumer>().Should().BeOfType<CandidateResumer>();
        scope.ServiceProvider.GetRequiredService<CandidateRegisterCheck>().Should().BeOfType<CandidateRegisterCheck>();
        var schedule = provider.GetServices<ScheduledJobRegistration>().Should().ContainSingle(r => r.Job is CandidateResumeJob).Subject;
        schedule.Enabled.Should().BeFalse();
        schedule.CronSchedule.Should().Be(CandidateResumeJob.DefaultCronSchedule);

        // Task 408b-2: the finisher of closes is there in both states of the flag, with its two sources and a schedule of its own, switched off.
        services.Should().ContainSingle(d => d.ServiceType == typeof(Sprk.Bff.Api.Services.Rules.Closures.TaskCloseFinisher));
        scope.ServiceProvider.GetServices<Sprk.Bff.Api.Services.Rules.Closures.ITaskCloseSource>().Select(s => s.GetType()).Should().Equal(
            typeof(Sprk.Bff.Api.Services.Rules.Closures.ListedCloseSource), typeof(Sprk.Bff.Api.Services.Rules.Closures.TaskRowCloseSource));
        var finish = provider.GetServices<ScheduledJobRegistration>().Should().ContainSingle(r => r.Job is Sprk.Bff.Api.Services.Rules.Closures.TaskCloseFinishJob).Subject;
        (finish.Enabled, finish.CronSchedule).Should().Be((false, "12,27,42,57 * * * *"));
        scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Services.Rules.Evaluation.TaskChoiceDoor>().Should().Match<Sprk.Bff.Api.Services.Rules.Evaluation.TaskChoiceDoor>(d => !d.ClosingTakesAList && !d.IsOpen);
    }

    private static IConfiguration Flag(string? value) =>
        new ConfigurationBuilder().AddInMemoryCollection([new(RulesModule.DocketCandidatesEnabledKey, value)]).Build();

    [Theory(DisplayName = "500b: while the flag is off a run of the resumer's job makes no part of it, however it was started")]
    [InlineData(null)]
    [InlineData("false")]
    public async Task TheResumeJob_DoesNothing_WhileTheFlagIsOff(string? configured)
    {
        // Only the configuration is registered: a run that asked for the resumer or the register check would throw.
        using var provider = new ServiceCollection().AddSingleton(Flag(configured)).BuildServiceProvider();
        var job = new CandidateResumeJob(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);

        var result = await job.ExecuteAsync(new JobRunContext(Guid.NewGuid(), "corr", JobRunTrigger.ManualAdmin, new Dictionary<string, object>()), CancellationToken.None);

        (result.Success, result.ProcessedItems, result.ResultJson).Should().Be((true, 0, "{\"enabled\":false}"));
    }

    [Theory(DisplayName = "500b: the resumer's job reports a run with candidates to try again as not successful, and a run that cannot list throws")]
    [InlineData("nothing to do")]
    [InlineData("the register cannot be read")]
    [InlineData("a notice faults")]
    [InlineData("a try fails")]
    [InlineData("cannot list")]
    public async Task TheResumeJob_ReportsItsRun(string how)
    {
        var world = new CandidateWorld();
        if (how == "cannot list")
            world.Metadata = () => throw new TimeoutException("down");
        var services = new ServiceCollection();
        services.AddSingleton(Flag("true"));
        var recorder = new CandidateActionRecorder(
            (RecordCreationService)RuntimeHelpers.GetUninitializedObject(typeof(RecordCreationService)), world.Mock.Object, world.Store(), world.Register,
            (JobSubmissionService)RuntimeHelpers.GetUninitializedObject(typeof(JobSubmissionService)), world.Lease, TimeProvider.System, NullLogger<CandidateActionRecorder>.Instance);
        services.AddScoped(_ => new CandidateResumer(
            world.Store(), new CandidateDispositions(world.Store(), new FakeCandidateAccess(), recorder, ClosedDoor.New(), TimeProvider.System, NullLogger<CandidateDispositions>.Instance),
            recorder, world.Notifier(new FakeCandidateAccess()), TimeProvider.System, NullLogger<CandidateResumer>.Instance));
        services.AddScoped(_ => new CandidateRegisterCheck(
            world.Store(), world.Register, recorder, new FakeCandidateAccess(), world.Notifier(new FakeCandidateAccess()), world.Mock.Object, TimeProvider.System,
            NullLogger<CandidateRegisterCheck>.Instance));
        using var provider = services.BuildServiceProvider();
        var job = new CandidateResumeJob(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        var run = () => job.ExecuteAsync(new JobRunContext(Guid.NewGuid(), "corr", JobRunTrigger.Scheduled, new Dictionary<string, object>()), CancellationToken.None);

        if (how == "cannot list")
        {
            await run.Should().ThrowAsync<Exception>();
            return;
        }

        if (how == "the register cannot be read")
            world.OnRegister = _ => throw new TimeoutException("down");
        if (how == "a notice faults")
        {
            world.Seed(Cand.Candidate() with
            {
                State = CandidateState.Confirmed,
                DispositionedBy = Cand.Person,
                DispositionedAt = world.Clock.GetUtcNow(),
                FinishTries = CandidateResumer.MaxTries + 1,
                StopReason = CandidateStop.RightClosed,
            });
            world.OutboxLookupFaults = true;
        }

        if (how == "a try fails")
        {
            world.Mock.Setup(d => d.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_ipright"), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("down"));
            world.Seed(Cand.Candidate() with { State = CandidateState.Confirmed, DispositionedBy = Cand.Person, DispositionedAt = DateTimeOffset.UtcNow.AddHours(-1) });
        }

        var result = await run();
        (result.Success, result.ProcessedItems).Should().Be((how == "nothing to do", 0));
        (result.ErrorMessage is null).Should().Be(result.Success);
        result.ResultJson.Should().Be(how switch
        {
            "a notice faults" => "{\"finishing\":1,\"finished\":0,\"stopped\":0,\"failed\":0,\"leftOut\":false,\"overdue\":1,\"noticeFaults\":1}",
            "a try fails" => "{\"finishing\":1,\"finished\":0,\"stopped\":0,\"failed\":1,\"leftOut\":false,\"overdue\":0,\"noticeFaults\":0}",
            _ => "{\"finishing\":0,\"finished\":0,\"stopped\":0,\"failed\":0,\"leftOut\":false,\"overdue\":0,\"noticeFaults\":0}",
        });
    }
}
