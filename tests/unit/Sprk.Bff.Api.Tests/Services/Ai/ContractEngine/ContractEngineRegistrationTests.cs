using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Sprk.Bff.Api.Tests.Seam.Intake;
using Sprk.Bff.Api.Tests.Services.Intake.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// The wiring of the contract engine services (specialist-legal-agents-contracts-r2 task 014 part B): what the production registration claims,
/// that the startup routing check passes with intake's handler and ours, and that a fault building our handler leaves intake completions alone.
/// </summary>
public sealed class ContractEngineRegistrationTests
{
    private static readonly string[] ContractOperations = ["review-segment", "markup", "library-grid", "export-playbook"];

    internal static ServiceCollection ProductionServices(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?> { ["ServiceBus:IntakeEngineCompletionQueueName"] = "intake-engine-completions" };
        foreach (var (key, value) in extra ?? [])
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        var logging = new Mock<ILoggingBuilder>();
        logging.SetupGet(l => l.Services).Returns(services);
        Sprk.Bff.Api.Infrastructure.DI.JobProcessingModule.AddJobProcessingModule(services, configuration, logging.Object);
        return services;
    }

    [Fact]
    public void OurHandler_ClaimsExactlyTheFourContractOperations_AndIntakesClaimsAreUntouched()
    {
        var services = ProductionServices();

        var claims = services.Where(d => d.ServiceType == typeof(EngineCompletionClaim)).Select(d => (EngineCompletionClaim)d.ImplementationInstance!).ToList();

        claims.Should().BeEquivalentTo(new[]
        {
            new EngineCompletionClaim("segment", typeof(IntakeEngineCompletionJobHandler)),
            new EngineCompletionClaim("redline", typeof(IntakeEngineCompletionJobHandler)),
            new EngineCompletionClaim("review-segment", typeof(ContractEngineCompletionHandler)),
            new EngineCompletionClaim("markup", typeof(ContractEngineCompletionHandler)),
            new EngineCompletionClaim("library-grid", typeof(ContractEngineCompletionHandler)),
            new EngineCompletionClaim("export-playbook", typeof(ContractEngineCompletionHandler)),
        });
        ContractEngineCompletionHandler.ClaimedOperations.Should().BeEquivalentTo(ContractOperations);
    }

    [Fact]
    public void TheTimeoutHandler_IsAnIJobHandler_OfTheContractJobType_AndOurHandlerIsNever()
    {
        var services = ProductionServices();

        services.Should().Contain(d => d.ServiceType == typeof(IJobHandler) && d.ImplementationType == typeof(ContractEngineTimeoutJobHandler));
        services.Should().NotContain(d => d.ServiceType == typeof(IJobHandler) && d.ImplementationType == typeof(ContractEngineCompletionHandler));
        services.Should().NotContain(d => d.ServiceType == typeof(IEngineCompletionHandler), "claims are descriptors; nothing is registered under the interface");
        services.Should().Contain(d => d.ServiceType == typeof(ContractEngineCompletionHandler));
        services.Should().Contain(d => d.ServiceType == typeof(ContractEngineDispatchService));
        ContractEngineJobTypes.Timeout.Should().Be("ContractEngineTimeout");
    }

    [Fact]
    public void TheReviewFollowUpJob_IsAnIJobHandlerOfItsOwnType_RegisteredNextToTheTimeoutHandler_WithTheSenderBeside_AndItClaimsNoEngineOperation()
    {
        var services = ProductionServices();

        services.Should().ContainSingle(d => d.ServiceType == typeof(IJobHandler) && d.ImplementationType == typeof(ContractReviewJobHandler));
        services.Where(d => d.ServiceType == typeof(IJobHandler) && d.ImplementationType == typeof(ContractReviewJobHandler))
            .Should().OnlyContain(d => d.Lifetime == ServiceLifetime.Scoped);
        services.Should().ContainSingle(d => d.ServiceType == typeof(ContractReviewJobSender) && d.Lifetime == ServiceLifetime.Scoped);
        services.Should().Contain(d => d.ServiceType == typeof(IJobHandler) && d.ImplementationType == typeof(ContractEngineTimeoutJobHandler), "the timeout handler is untouched");
        services.Should().NotContain(
            d => d.ServiceType == typeof(IJobHandler) && d.ImplementationType == typeof(ContractReviewJobSender),
            "the sender is not a job handler");
        ContractReviewJob.JobType.Should().Be("ContractReview").And.NotBe(ContractEngineJobTypes.Timeout);

        // Nothing is claimed under the engine-completion seam for it: its job is a queue message, not an engine completion.
        services.Where(d => d.ServiceType == typeof(EngineCompletionClaim)).Select(d => ((EngineCompletionClaim)d.ImplementationInstance!).HandlerType)
            .Should().NotContain(typeof(ContractReviewJobHandler));
    }

    [Fact]
    public void TheKillSwitch_DefaultsOff_AndIsBoundFromItsOwnSection()
    {
        new ContractEngineOptions().Enabled.Should().BeFalse();
        ContractEngineOptions.SectionName.Should().Be("ContractAgents:EngineOperations");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ContractAgents:EngineOperations:Enabled"] = "true" }).Build();
        var options = new ContractEngineOptions();
        configuration.GetSection(ContractEngineOptions.SectionName).Bind(options);
        options.Enabled.Should().BeTrue();
    }

    [Fact]
    public void ValidateRouting_PassesAtStartup_WithIntakesHandlerAndOurs()
    {
        var bed = new EngineBed();
        var provider = Provider(bed);

        var act = () => CreateProcessor(provider).ValidateRouting();

        act.Should().NotThrow();
    }

    [Fact]
    public void ValidateRouting_FailsAtStartup_IfIntakeStartsToClaimOneOfOurOperations()
    {
        var bed = new EngineBed();
        var services = new ServiceCollection().AddIntakeEngineCompletionHandler(_ => bed.Completion);
        AddOurs(services);
        services.AddSingleton(new EngineCompletionClaim("markup", typeof(IntakeEngineCompletionJobHandler)));

        var act = () => CreateProcessor(services.BuildServiceProvider()).ValidateRouting();

        act.Should().Throw<InvalidOperationException>().WithMessage("*'markup'*claimed by both*");
    }

    [Theory]
    [InlineData("segment")]
    [InlineData("redline")]
    public async Task AFaultConstructingOurHandler_LeavesAnIntakeCompletionSettling(string operation)
    {
        var bed = new EngineBed();
        var runId = await bed.StartAsync();
        var services = new ServiceCollection().AddIntakeEngineCompletionHandler(_ => bed.Completion);
        services.AddScoped<ContractEngineCompletionHandler>(); // no options, provider or clock registered: constructing it throws
        foreach (var operation2 in ContractOperations)
        {
            services.AddSingleton(new EngineCompletionClaim(operation2, typeof(ContractEngineCompletionHandler)));
        }

        var provider = services.BuildServiceProvider();
        var scheduled = new List<ServiceBusMessage>();

        CreateProcessor(provider).ValidateRouting();
        var (args, _) = await ProcessAsync(provider, bed.CompletionJob(runId, operation, 1, check: operation == "redline" ? "passed" : null), scheduled);

        args.Verify(a => a.DeadLetterMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        if (operation == "segment")
        {
            bed.Run.Run(runId).State.Steps.Should().ContainKey("segment", "intake's completion still records its result");
            args.Verify(a => a.CompleteMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<CancellationToken>()), Times.Once);
            scheduled.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task AContractCompletion_ReachesTheRealHandler_ThroughTheProcessor_AndIsSettled()
    {
        var bed = new EngineBed();
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        (await rig.Dispatch.DispatchAsync(rig.Request(runId, "markup"), CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);
        var provider = Provider(bed, rig);

        var (args, _) = await ProcessAsync(provider, bed.CompletionJob(runId, "markup", 1));

        args.Verify(a => a.CompleteMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<CancellationToken>()), Times.Once);
        rig.Dataverse.NodeRows(runId).Single().GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("sprk_status").Value.Should().Be(2);
    }

    [Fact]
    public async Task AContractCompletionForAnIntakeProcessingJob_IsDeadLetteredAsPoisoned_ByTheProcessor()
    {
        var bed = new EngineBed();
        var rig = new ContractEngineRig();
        var intakeId = Guid.NewGuid();
        rig.Dataverse.Seed(new Microsoft.Xrm.Sdk.Entity("sprk_processingjob", intakeId));
        var provider = Provider(bed, rig);

        var (args, _) = await ProcessAsync(provider, bed.CompletionJob(intakeId, "review-segment", 1));

        args.Verify(a => a.DeadLetterMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), "Poisoned", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------------------------

    private static void AddOurs(IServiceCollection services, ContractEngineRig? rig = null)
    {
        if (rig is null)
        {
            services.AddSingleton(Options.Create(new ContractEngineOptions()));
            services.AddSingleton<IOptionsMonitor<ContractEngineOptions>>(new OptionsMonitorStub(new ContractEngineOptions { Enabled = true }));
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
            services.AddScoped<ContractEngineCompletionHandler>();
        }
        else
        {
            services.AddScoped(_ => rig.Completion);
        }

        foreach (var operation in ContractOperations)
        {
            services.AddSingleton(new EngineCompletionClaim(operation, typeof(ContractEngineCompletionHandler)));
        }
    }

    /// <summary>The production shape: intake's handler (the concrete type and its claim) plus ours, each claiming its operations.</summary>
    private static ServiceProvider Provider(EngineBed bed, ContractEngineRig? rig = null)
    {
        var services = new ServiceCollection().AddIntakeEngineCompletionHandler(_ => bed.Completion);
        AddOurs(services, rig);
        return services.BuildServiceProvider();
    }

    private static IntakeEngineCompletionProcessor CreateProcessor(IServiceProvider provider, Mock<ServiceBusClient>? client = null) =>
        new(
            (client ?? new Mock<ServiceBusClient>()).Object,
            provider,
            NullLogger<IntakeEngineCompletionProcessor>.Instance,
            Options.Create(new ServiceBusOptions { IntakeEngineCompletionQueueName = "intake-engine-completions", MaxConcurrentCalls = 2 }));

    private static async Task<(Mock<ProcessMessageEventArgs> Args, IntakeEngineCompletionProcessor Processor)> ProcessAsync(
        IServiceProvider provider, JobContract job, List<ServiceBusMessage>? scheduled = null)
    {
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString(EngineBed.Wire(job)),
            messageId: job.IdempotencyKey,
            correlationId: job.CorrelationId,
            subject: job.JobType,
            contentType: "application/json",
            deliveryCount: 1);
        var args = new Mock<ProcessMessageEventArgs>(message, new Mock<ServiceBusReceiver>().Object, CancellationToken.None);
        args.Setup(a => a.CompleteMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        args.Setup(a => a.DeadLetterMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var sender = new Mock<ServiceBusSender>();
        sender.Setup(s => s.ScheduleMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Returns((ServiceBusMessage m, DateTimeOffset _, CancellationToken _) =>
            {
                scheduled?.Add(m);
                return Task.FromResult(42L);
            });
        var client = new Mock<ServiceBusClient>();
        client.Setup(c => c.CreateSender(It.IsAny<string>())).Returns(sender.Object);
        var processor = CreateProcessor(provider, client);
        await processor.ProcessMessageAsync(args.Object);
        return (args, processor);
    }

    private sealed class OptionsMonitorStub(ContractEngineOptions value) : IOptionsMonitor<ContractEngineOptions>
    {
        public ContractEngineOptions CurrentValue => value;

        public ContractEngineOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<ContractEngineOptions, string?> listener) => null;
    }
}
