using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Sprk.Bff.Api.Tests.Services.Intake.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Intake;

/// <summary>
/// The contract agents' engine operations on the intake engine plumbing (specialist-legal-agents-contracts-r2 task 014 parts A and C), as the
/// additive seams <see cref="IntakeEngineDispatchSeamTests"/> does not cover: the completion processor routes by OPERATION through
/// <see cref="IEngineCompletionHandler"/>, the dispatcher takes a closed-set <c>TimeoutJobType</c> and an <c>OpenSource</c> that only
/// <c>library-grid</c> and <c>export-playbook</c> may omit. Intake's own seam tests only call the shared registration helper
/// (<see cref="EngineCompletionTestRegistration"/>) and stay green beside this file.
/// </summary>
public sealed class ContractEngineOperationsSeamTests
{
    private const string Segment = IntakeEngineOperations.Segment;
    private const string Redline = IntakeEngineOperations.Redline;

    // ---------------------------------------------------------------------------------------------------------------------------
    // Completion routing
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("review-segment")]
    [InlineData("markup")]
    [InlineData("library-grid")]
    [InlineData("export-playbook")]
    public async Task Processor_ACompletionOfAContractOperationReachesTheHandlerThatClaimsItAndIsCompleted(string operation)
    {
        var bed = new EngineBed();
        var contract = new StubEngineCompletionHandler("review-segment", "markup", "library-grid", "export-playbook");
        var provider = Provider(bed, contract);
        var runId = Guid.NewGuid();

        var (args, _) = await ProcessAsync(provider, bed.CompletionJob(runId, operation, 1));

        contract.Handled.Should().ContainSingle().Which.Dispatch.Should().Be(new IntakeEngineDispatchId(runId, operation, 1));
        args.Verify(a => a.CompleteMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<CancellationToken>()), Times.Once);
        args.Verify(a => a.DeadLetterMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(Segment)]
    [InlineData(Redline)]
    public async Task Processor_SegmentAndRedlineStillReachIntakesHandler_NotAContractOne(string operation)
    {
        var bed = new EngineBed();
        var runId = await bed.StartAsync();
        var contract = new StubEngineCompletionHandler("review-segment", "markup", "library-grid", "export-playbook");
        var provider = Provider(bed, contract);

        var (args, _) = await ProcessAsync(provider, bed.CompletionJob(runId, operation, 1, check: operation == Redline ? "passed" : null));

        contract.Handled.Should().BeEmpty("a contract handler never sees an intake operation");
        if (operation == Segment)
        {
            bed.Run.Run(runId).State.Steps.Should().ContainKey("segment", "intake's handler recorded the result as before");
            bed.Continuations.Should().ContainSingle();
        }

        args.Verify(a => a.DeadLetterMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), EngineCompletionRouting.NoHandlerReason, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("review-segment")]
    [InlineData("markup")]
    [InlineData("library-grid")]
    [InlineData("export-playbook")]
    public async Task Processor_AnOperationInTheUnionWithNoRegisteredHandler_IsDeadLetteredWithTheClosedReason_NeverRetried(string operation)
    {
        var bed = new EngineBed();
        var runId = await bed.StartAsync();
        var provider = Provider(bed); // intake's handler only: nothing claims the contract operations
        var scheduled = new List<ServiceBusMessage>();

        var (args, _) = await ProcessAsync(provider, bed.CompletionJob(runId, operation, 1), scheduled);

        args.Verify(a => a.DeadLetterMessageAsync(
            It.IsAny<ServiceBusReceivedMessage>(), EngineCompletionRouting.NoHandlerReason, EngineCompletionRouting.NoHandlerDescription, It.IsAny<CancellationToken>()), Times.Once);
        args.Verify(a => a.CompleteMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<CancellationToken>()), Times.Never);
        args.Verify(a => a.AbandonMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<IDictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
        scheduled.Should().BeEmpty("no retry copy is scheduled: a retry could not find a handler either");
        bed.Run.Run(runId).State.Steps.Should().BeEmpty("intake's handler never saw it");
        bed.Run.Logs.AllText().Should().NotContain("CONFIDENTIAL");
    }

    [Theory]
    [InlineData("export_playbook")]
    [InlineData("summarise")]
    public async Task Processor_AnOperationOutsideTheUnion_StaysPoisoned_AsToday(string operation)
    {
        var bed = new EngineBed();
        var runId = await bed.StartAsync();
        var contract = new StubEngineCompletionHandler("review-segment", "markup", "library-grid", "export-playbook");
        var provider = Provider(bed, contract);

        var (args, _) = await ProcessAsync(provider, bed.CompletionJob(runId, operation, 1));

        args.Verify(a => a.DeadLetterMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), "Poisoned", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        contract.Handled.Should().BeEmpty();
        bed.Run.Run(runId).State.Steps.Should().BeEmpty();
    }

    [Fact]
    public async Task Processor_AContractHandlersRetryableOutcome_IsRetriedThroughTheSharedRules()
    {
        var bed = new EngineBed();
        var failing = new FailingStub("markup");
        var services = new ServiceCollection().AddIntakeEngineCompletionHandler(_ => bed.Completion);
        services.AddScoped(_ => failing);
        services.AddSingleton(new EngineCompletionClaim("markup", typeof(FailingStub)));
        var provider = services.BuildServiceProvider();
        var scheduled = new List<ServiceBusMessage>();

        var (args, _) = await ProcessAsync(provider, bed.CompletionJob(Guid.NewGuid(), "markup", 1), scheduled);

        failing.Calls.Should().Be(1);
        scheduled.Should().ContainSingle("a copy is scheduled on the completion queue for the back-off");
        args.Verify(a => a.DeadLetterMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void ValidateRouting_Passes_ForIntakesHandlerRegisteredAsTheInterfaceAndAsTheConcreteTypeAndForAContractHandler()
    {
        var bed = new EngineBed();
        var provider = Provider(bed, new StubEngineCompletionHandler("review-segment", "markup", "library-grid", "export-playbook"));

        CreateProcessor(provider).ValidateRouting();
    }

    [Fact]
    public void ValidateRouting_FailsAtStartup_WhenIntakesHandlerIsRegisteredWithoutItsClaim_NoFallback()
    {
        var bed = new EngineBed();
        var provider = new ServiceCollection().AddScoped<IntakeEngineCompletionJobHandler>(_ => bed.Completion).BuildServiceProvider();

        var act = () => CreateProcessor(provider).ValidateRouting();

        act.Should().Throw<InvalidOperationException>().WithMessage("*'segment'*not claimed by any handler*");
    }

    [Theory]
    [InlineData(Segment)]
    [InlineData(Redline)]
    public void ValidateRouting_FailsAtStartup_WhenSegmentOrRedlineIsUnclaimed(string claimed)
    {
        var bed = new EngineBed();
        var services = new ServiceCollection();
        services.AddScoped<IntakeEngineCompletionJobHandler>(_ => bed.Completion);
        services.AddSingleton(new EngineCompletionClaim(claimed, typeof(IntakeEngineCompletionJobHandler)));
        var other = claimed == Segment ? Redline : Segment;

        var act = () => CreateProcessor(services.BuildServiceProvider()).ValidateRouting();

        act.Should().Throw<InvalidOperationException>().WithMessage($"*'{other}'*not claimed by any handler*");
    }

    [Fact]
    public void ValidateRouting_FailsAtStartup_WhenNothingAtAllIsClaimed()
    {
        var act = () => CreateProcessor(new ServiceCollection().BuildServiceProvider()).ValidateRouting();

        act.Should().Throw<InvalidOperationException>().WithMessage("*not claimed by any handler*");
    }

    [Fact]
    public void ValidateRouting_FailsAtStartup_WhenAClaimNamesATypeThatIsNotAHandler()
    {
        var bed = new EngineBed();
        var services = new ServiceCollection().AddIntakeEngineCompletionHandler(_ => bed.Completion);
        services.AddSingleton(new EngineCompletionClaim("markup", typeof(string)));

        var act = () => CreateProcessor(services.BuildServiceProvider()).ValidateRouting();

        act.Should().Throw<InvalidOperationException>().WithMessage("*not an IEngineCompletionHandler*");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Isolation: a handler is constructed only for the operations it claims
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Segment)]
    [InlineData(Redline)]
    public async Task Processor_AContractHandlerWhoseConstructorThrows_DoesNotAffectAnIntakeCompletion(string operation)
    {
        var bed = new EngineBed();
        var runId = await bed.StartAsync();
        ThrowingHandler.Constructed = 0;
        var services = new ServiceCollection().AddIntakeEngineCompletionHandler(_ => bed.Completion);
        services.AddScoped<ThrowingHandler>();
        services.AddSingleton(new EngineCompletionClaim("markup", typeof(ThrowingHandler)));
        var provider = services.BuildServiceProvider();
        var scheduled = new List<ServiceBusMessage>();

        CreateProcessor(provider).ValidateRouting(); // the map is built from the claims alone: nothing is constructed
        var (args, _) = await ProcessAsync(provider, bed.CompletionJob(runId, operation, 1, check: operation == Redline ? "passed" : null), scheduled);

        ThrowingHandler.Constructed.Should().Be(0, "the faulty handler is never constructed for an intake completion");
        args.Verify(a => a.DeadLetterMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        if (operation == Segment)
        {
            // the same outcome as without the faulty handler: the result is recorded, the continuation sent, the message completed
            bed.Run.Run(runId).State.Steps.Should().ContainKey("segment");
            bed.Continuations.Should().ContainSingle();
            args.Verify(a => a.CompleteMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<CancellationToken>()), Times.Once);
            scheduled.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Processor_AContractCompletionWhoseHandlerConstructorThrows_FollowsTheNormalErrorHandling_AndLeavesIntakeAlone()
    {
        var bed = new EngineBed();
        var runId = await bed.StartAsync();
        ThrowingHandler.Constructed = 0;
        var services = new ServiceCollection().AddIntakeEngineCompletionHandler(_ => bed.Completion);
        services.AddScoped<ThrowingHandler>();
        services.AddSingleton(new EngineCompletionClaim("markup", typeof(ThrowingHandler)));
        var provider = services.BuildServiceProvider();
        var scheduled = new List<ServiceBusMessage>();

        var (args, _) = await ProcessAsync(provider, bed.CompletionJob(Guid.NewGuid(), "markup", 1), scheduled);

        ThrowingHandler.Constructed.Should().Be(1);
        scheduled.Should().ContainSingle("the unexpected-error path schedules a retry copy on the completion queue, as for any handler fault");
        args.Verify(a => a.DeadLetterMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        bed.Run.Run(runId).State.Steps.Should().BeEmpty("no intake run is touched");

        // and an intake completion through the same host still settles normally afterwards
        var (intakeArgs, _) = await ProcessAsync(provider, bed.CompletionJob(runId, Segment, 1));
        intakeArgs.Verify(a => a.CompleteMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<CancellationToken>()), Times.Once);
        bed.Run.Run(runId).State.Steps.Should().ContainKey("segment");
    }

    [Fact]
    public void ValidateRouting_FailsAtStartup_OnADuplicateClaim()
    {
        var bed = new EngineBed();
        var provider = Provider(bed, new StubEngineCompletionHandler("markup", "segment")); // segment is intake's

        var act = () => CreateProcessor(provider).ValidateRouting();

        act.Should().Throw<InvalidOperationException>().WithMessage("*'segment'*claimed by both*");
    }

    [Fact]
    public void ValidateRouting_FailsAtStartup_OnAClaimOutsideTheUnion()
    {
        var bed = new EngineBed();
        var provider = Provider(bed, new StubEngineCompletionHandler("export_playbook"));

        var act = () => CreateProcessor(provider).ValidateRouting();

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotStartReceiving_WhenTheRoutingIsInvalid()
    {
        var bed = new EngineBed();
        var provider = Provider(bed, new StubEngineCompletionHandler("segment"));
        var client = new Mock<ServiceBusClient>();
        var processor = CreateProcessor(provider, client);

        // ExecuteAsync validates before it creates the Service Bus processor; its task faults, which stops the host.
        try
        {
            await processor.StartAsync(CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            // the runtime may surface the synchronous fault from StartAsync itself
        }

        processor.ExecuteTask.Should().NotBeNull();
        var execute = async () => await processor.ExecuteTask!;
        await execute.Should().ThrowAsync<InvalidOperationException>().WithMessage("*'segment'*claimed by both*");
        client.Verify(c => c.CreateProcessor(It.IsAny<string>(), It.IsAny<ServiceBusProcessorOptions>()), Times.Never);
    }

    [Fact]
    public void Registration_IntakesHandlerClaimsSegmentAndRedlineOnly_AndStillNeverAnIJobHandler()
    {
        var settings = new Dictionary<string, string?> { ["ServiceBus:IntakeEngineCompletionQueueName"] = "intake-engine-completions" };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        var logging = new Mock<Microsoft.Extensions.Logging.ILoggingBuilder>();
        logging.SetupGet(l => l.Services).Returns(services);
        Sprk.Bff.Api.Infrastructure.DI.JobProcessingModule.AddJobProcessingModule(services, configuration, logging.Object);

        var claims = services.Where(d => d.ServiceType == typeof(EngineCompletionClaim)).Select(d => (EngineCompletionClaim)d.ImplementationInstance!)
            .Where(c => c.HandlerType == typeof(IntakeEngineCompletionJobHandler)).ToList(); // the contract agents' own claims are covered in ContractEngineRegistrationTests
        claims.Should().BeEquivalentTo(new[]
        {
            new EngineCompletionClaim(Segment, typeof(IntakeEngineCompletionJobHandler)),
            new EngineCompletionClaim(Redline, typeof(IntakeEngineCompletionJobHandler)),
        });
        services.Should().NotContain(d => d.ServiceType == typeof(IEngineCompletionHandler), "claims are descriptors; nothing is registered under the interface");
        services.Should().NotContain(d => d.ServiceType == typeof(IJobHandler) && d.ImplementationType == typeof(IntakeEngineCompletionJobHandler));
        services.Should().Contain(d => d.ServiceType == typeof(IntakeEngineCompletionJobHandler), "the concrete registration stays");
    }

    [Fact]
    public async Task IntakesCompletionHandler_GivenAContractOperation_RefusesItPoisoned_BeforeAnyRunRead_AndChangesNothing()
    {
        // Defence in depth: the routing map never sends a contract operation to intake's handler (it claims segment and redline alone),
        // but the envelope accepts the whole union. Handed one directly, the handler poisons it with the closed code and reads no run.
        var bed = new EngineBed();
        var runId = await bed.StartAsync();
        var reads = 0;
        bed.Run.Dataverse.RunReadGate = () =>
        {
            reads++;
            return Task.CompletedTask;
        };

        foreach (var operation in new[] { "review-segment", "markup", "library-grid", "export-playbook" })
        {
            var outcome = await bed.Completion.ProcessAsync(bed.CompletionJob(runId, operation, 1), CancellationToken.None);

            outcome.Status.Should().Be(JobStatus.Poisoned, operation);
            outcome.ErrorMessage.Should().Be(IntakeEngineCodes.NotAnIntakeOperation, operation);
        }

        reads.Should().Be(0, "the refusal comes before any run-store read");
        bed.Run.Dataverse.RunReadGate = null;
        bed.Run.Run(runId).State.Steps.Should().BeEmpty();
        bed.Continuations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("review-segment")]
    [InlineData("markup")]
    [InlineData("library-grid")]
    [InlineData("export-playbook")]
    public async Task IntakesTimeoutHandler_GivenAContractOperation_RefusesItPoisoned_BeforeAnyRunRead_AndHoldsNoRun(string operation)
    {
        var bed = new EngineBed();
        var runId = await bed.StartAsync();
        var reads = 0;
        bed.Run.Dataverse.RunReadGate = () =>
        {
            reads++;
            return Task.CompletedTask;
        };
        var job = IntakeEngineTimeoutJobHandler.CreateJob(new IntakeEngineDispatchId(runId, operation, 1), IntakeRunTestBed.CorrelationId, bed.Run.Time.GetUtcNow());

        var outcome = await bed.Timeout.ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(IntakeEngineCodes.NotAnIntakeOperation);
        reads.Should().Be(0, "the refusal comes before any run-store read");
        bed.Run.Dataverse.RunReadGate = null;
        bed.Run.Run(runId).State.Held.Should().BeNull("a contract timeout never holds an intake run");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Dispatcher seams
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Dispatch_TheDefaultTimeoutJobType_IsIntakes_AsBefore()
    {
        var bed = new EngineBed();
        var runId = Guid.NewGuid();
        var request = bed.Request(runId, Segment, 1);

        request.TimeoutJobType.Should().Be(IntakeEngineJobTypes.Timeout);
        await bed.Dispatcher.DispatchAsync(request, CancellationToken.None);

        var timeout = bed.Timeouts.Should().ContainSingle().Which.Job;
        timeout.JobType.Should().Be("IntakeEngineTimeout");
        timeout.IdempotencyKey.Should().Be(new IntakeEngineDispatchId(runId, Segment, 1).TimeoutKey);
    }

    [Theory]
    [InlineData("review-segment")]
    [InlineData("markup")]
    public async Task Dispatch_TheContractTimeoutJobType_IsCarriedByTheScheduledMessage(string operation)
    {
        var bed = new EngineBed();
        var runId = Guid.NewGuid();
        var request = bed.Request(runId, operation, 1) with { TimeoutJobType = ContractEngineJobTypes.Timeout };

        var outcome = await bed.Dispatcher.DispatchAsync(request, CancellationToken.None);

        outcome.Should().NotBeNull();
        var timeout = bed.Timeouts.Should().ContainSingle().Which.Job;
        timeout.JobType.Should().Be("ContractEngineTimeout");
        timeout.IdempotencyKey.Should().Be($"ContractEngineTimeout:{runId:D}:{operation}:1");
        using var payload = JsonDocument.Parse(EngineBed.Wire(timeout));
        payload.RootElement.GetProperty("payload").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("operation", "runId", "dispatchAttempt");

        // the request to the engine is unchanged in shape: the same job type and key, the operation named in the payload
        var (job, queue) = bed.Requests.Should().ContainSingle().Which;
        queue.Should().Be("intake-engine-requests");
        job.JobType.Should().Be("IntakeEngineRun");
        job.IdempotencyKey.Should().Be($"IntakeEngine:{runId:D}:{operation}:1");
        bed.Blobs.Names.Select(n => n.Name).Should().Contain($"{runId:D}/in/source.docx");
    }

    [Fact]
    public async Task Dispatch_ARepeatOfAContractDispatch_SchedulesTheSameTimeoutJobTypeAgain()
    {
        var bed = new EngineBed();
        var runId = Guid.NewGuid();
        var request = bed.Request(runId, "markup", 1) with { TimeoutJobType = ContractEngineJobTypes.Timeout };

        await bed.Dispatcher.DispatchAsync(request, CancellationToken.None);
        await bed.Dispatcher.DispatchAsync(request, CancellationToken.None);

        bed.Timeouts.Should().HaveCount(2).And.OnlyContain(t => t.Job.JobType == "ContractEngineTimeout");
        bed.Requests.Should().ContainSingle("the repeat sends nothing");
    }

    [Theory]
    [InlineData("IntakeEngineRun")]
    [InlineData("IntakeEngineCompleted")]
    [InlineData("IntakeRun")]
    [InlineData("contractenginetimeout")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Dispatch_AnyOtherTimeoutJobType_IsAnArgumentException_AndNothingIsStagedOrSent(string? jobType)
    {
        var bed = new EngineBed();
        var request = bed.Request(Guid.NewGuid(), "markup", 1) with { TimeoutJobType = jobType! };

        var act = () => bed.Dispatcher.DispatchAsync(request, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        bed.Blobs.Names.Should().BeEmpty();
        bed.Requests.Should().BeEmpty();
        bed.Timeouts.Should().BeEmpty();
    }

    [Theory]
    [InlineData(Segment)]
    [InlineData(Redline)]
    [InlineData("review-segment")]
    [InlineData("markup")]
    public async Task Dispatch_ForAnOperationThatNeedsASource_AMissingOpenSource_IsAnArgumentException_AndNothingIsStagedOrSent(string operation)
    {
        var bed = new EngineBed();
        var request = bed.Request(Guid.NewGuid(), operation, 1) with { OpenSource = null };

        var act = () => bed.Dispatcher.DispatchAsync(request, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*OpenSource*");
        bed.Blobs.Names.Should().BeEmpty();
        bed.Requests.Should().BeEmpty();
        bed.Timeouts.Should().BeEmpty();
    }

    [Theory]
    [InlineData("library-grid")]
    [InlineData("export-playbook")]
    public async Task Dispatch_AnOperationWithNoSourceDocument_MayOmitOpenSource_AndStagesNoSource(string operation)
    {
        var bed = new EngineBed();
        var runId = Guid.NewGuid();
        var request = bed.Request(runId, operation, 1) with { OpenSource = null, TimeoutJobType = ContractEngineJobTypes.Timeout };

        await bed.Dispatcher.DispatchAsync(request, CancellationToken.None);

        bed.SourceOpens.Should().Be(0);
        bed.Blobs.Names.Select(n => n.Name).Should().NotContain(n => n.EndsWith(".docx"), "no source is staged");
        bed.Blobs.Names.Select(n => n.Name).Should().OnlyContain(n => n.StartsWith($"{runId:D}/in/dispatch/"), "only the dispatch marker is written");
        var (job, _) = bed.Requests.Should().ContainSingle().Which;
        job.IdempotencyKey.Should().Be($"IntakeEngine:{runId:D}:{operation}:1");
        using var body = JsonDocument.Parse(EngineBed.Wire(job));
        body.RootElement.GetProperty("payload").GetProperty("operation").GetString().Should().Be(operation);
        bed.Timeouts.Should().ContainSingle().Which.Job.JobType.Should().Be("ContractEngineTimeout");
    }

    [Theory]
    [InlineData("review-segment")]
    [InlineData("markup")]
    [InlineData("library-grid")]
    [InlineData("export-playbook")]
    public async Task Dispatch_AContractOperationWithTheDefaultIntakeTimeoutType_IsAnArgumentException_AndNothingIsStagedOrSent(string operation)
    {
        var bed = new EngineBed();
        var request = bed.Request(Guid.NewGuid(), operation, 1); // TimeoutJobType left at its default: intake's

        request.TimeoutJobType.Should().Be(IntakeEngineJobTypes.Timeout);
        var act = () => bed.Dispatcher.DispatchAsync(request, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*timeout job type*");
        bed.Blobs.Names.Should().BeEmpty();
        bed.Requests.Should().BeEmpty();
        bed.Timeouts.Should().BeEmpty();
    }

    [Theory]
    [InlineData(Segment)]
    [InlineData(Redline)]
    public async Task Dispatch_AnIntakeOperationWithTheContractTimeoutType_IsAnArgumentException_AndNothingIsStagedOrSent(string operation)
    {
        var bed = new EngineBed();
        var request = bed.Request(Guid.NewGuid(), operation, 1) with { TimeoutJobType = ContractEngineJobTypes.Timeout };

        var act = () => bed.Dispatcher.DispatchAsync(request, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*timeout job type*");
        bed.Blobs.Names.Should().BeEmpty();
        bed.Requests.Should().BeEmpty();
        bed.Timeouts.Should().BeEmpty();
    }

    [Fact]
    public async Task Dispatch_AnUnknownOperationIsStillAnArgumentException()
    {
        var bed = new EngineBed();
        var request = bed.Request(Guid.NewGuid(), "export_playbook", 1);

        var act = () => bed.Dispatcher.DispatchAsync(request, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        bed.Requests.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>The production registration shape: intake's handler (the concrete type and its claim), plus the given stubs, each registered as its type and claiming its operations.</summary>
    private static ServiceProvider Provider(EngineBed bed, params StubEngineCompletionHandler[] others)
    {
        var services = new ServiceCollection().AddIntakeEngineCompletionHandler(_ => bed.Completion);
        foreach (var other in others)
        {
            services.AddScoped(_ => other);
            foreach (var operation in other.Operations)
            {
                services.AddSingleton(new EngineCompletionClaim(operation, typeof(StubEngineCompletionHandler)));
            }
        }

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

    private sealed class FailingStub(params string[] operations) : IEngineCompletionHandler
    {
        public int Calls;

        public IReadOnlyCollection<string> Operations { get; } = operations;

        public Task<JobOutcome> HandleAsync(JobContract job, IntakeEngineCompletion completion, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(JobOutcome.Failure(job.JobId, job.JobType, "the run has not recorded this dispatch yet", job.Attempt, TimeSpan.Zero));
        }
    }

    /// <summary>A contract handler whose construction faults: its claim must not reach any message but its own.</summary>
    private sealed class ThrowingHandler : IEngineCompletionHandler
    {
        public static int Constructed;

        public ThrowingHandler()
        {
            Constructed++;
            throw new InvalidOperationException("construction fault");
        }

        public Task<JobOutcome> HandleAsync(JobContract job, IntakeEngineCompletion completion, CancellationToken ct) =>
            throw new InvalidOperationException("never reached");
    }
}
