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
/// The contract agents' engine operations on the intake engine plumbing (specialist-legal-agents-contracts-r2 task 014 part A), as the
/// additive seams <see cref="IntakeEngineDispatchSeamTests"/> does not cover: the completion processor routes by OPERATION through
/// <see cref="IEngineCompletionHandler"/>, the dispatcher takes a closed-set <c>TimeoutJobType</c> and an <c>OpenSource</c> that only
/// <c>library-grid</c> may omit. Intake's own seam tests are not edited and stay green beside this file.
/// </summary>
public sealed class ContractEngineOperationsSeamTests
{
    private const string Segment = IntakeEngineOperations.Segment;
    private const string Redline = IntakeEngineOperations.Redline;

    // ---------------------------------------------------------------------------------------------------------------------------
    // Completion routing
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void IntakesHandler_ClaimsSegmentAndRedlineOnly()
    {
        new EngineBed().Completion.Operations.Should().BeEquivalentTo(Segment, Redline);
    }

    [Theory]
    [InlineData("review-segment")]
    [InlineData("markup")]
    [InlineData("library-grid")]
    public async Task Processor_ACompletionOfAContractOperationReachesTheHandlerThatClaimsItAndIsCompleted(string operation)
    {
        var bed = new EngineBed();
        var contract = new StubEngineCompletionHandler("review-segment", "markup", "library-grid");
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
        var contract = new StubEngineCompletionHandler("review-segment", "markup", "library-grid");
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

    [Fact]
    public async Task Processor_WithNoHandlerAtAll_DeadLettersAContractOperationToo()
    {
        var bed = new EngineBed();
        var provider = new ServiceCollection().BuildServiceProvider();

        var (args, _) = await ProcessAsync(provider, bed.CompletionJob(Guid.NewGuid(), "library-grid", 1));

        args.Verify(a => a.DeadLetterMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), EngineCompletionRouting.NoHandlerReason, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("export-playbook")]
    [InlineData("summarise")]
    public async Task Processor_AnOperationOutsideTheUnion_StaysPoisoned_AsToday(string operation)
    {
        var bed = new EngineBed();
        var runId = await bed.StartAsync();
        var contract = new StubEngineCompletionHandler("review-segment", "markup", "library-grid");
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
        var provider = new ServiceCollection().AddScoped<IEngineCompletionHandler>(_ => failing).BuildServiceProvider();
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
        var provider = Provider(bed, new StubEngineCompletionHandler("review-segment", "markup", "library-grid"));

        CreateProcessor(provider).ValidateRouting();
    }

    [Fact]
    public void ValidateRouting_Passes_ForTheConcreteOnlyRegistrationOfAHostThatPredatesTheMap()
    {
        var bed = new EngineBed();
        var provider = new ServiceCollection().AddScoped<IntakeEngineCompletionJobHandler>(_ => bed.Completion).BuildServiceProvider();

        CreateProcessor(provider).ValidateRouting();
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
        var provider = Provider(bed, new StubEngineCompletionHandler("export-playbook"));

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
    public void Registration_IntakesHandlerIsAnIEngineCompletionHandler_AndStillNeverAnIJobHandler()
    {
        var settings = new Dictionary<string, string?> { ["ServiceBus:IntakeEngineCompletionQueueName"] = "intake-engine-completions" };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        var logging = new Mock<Microsoft.Extensions.Logging.ILoggingBuilder>();
        logging.SetupGet(l => l.Services).Returns(services);
        Sprk.Bff.Api.Infrastructure.DI.JobProcessingModule.AddJobProcessingModule(services, configuration, logging.Object);

        services.Should().ContainSingle(d => d.ServiceType == typeof(IEngineCompletionHandler));
        services.Should().NotContain(d => d.ServiceType == typeof(IJobHandler) && d.ImplementationType == typeof(IntakeEngineCompletionJobHandler));
        services.Should().Contain(d => d.ServiceType == typeof(IntakeEngineCompletionJobHandler), "the concrete registration stays");
    }

    [Fact]
    public async Task IntakesHandler_GivenAContractOperation_ChangesNoIntakeRun_AndAsksForARetryNotASuccess()
    {
        // Defence in depth only: the routing map never sends a contract operation to intake's handler (it claims segment and redline
        // alone; see Processor_ACompletionOfAContractOperation...). If one were handed over directly anyway, the handler treats it as a
        // dispatch the run never recorded: the outcome is the retryable "not recorded yet" failure (the message is never completed as
        // handled, never poisoned) and no intake run's state changes.
        var bed = new EngineBed();
        var runId = await bed.StartAsync();

        foreach (var operation in new[] { "review-segment", "markup", "library-grid" })
        {
            var outcome = await bed.Completion.ProcessAsync(bed.CompletionJob(runId, operation, 1), CancellationToken.None);

            outcome.Status.Should().Be(JobStatus.Failed, operation);
            outcome.ErrorMessage.Should().Contain("not recorded", operation);
        }

        bed.Run.Run(runId).State.Steps.Should().BeEmpty();
        bed.Continuations.Should().BeEmpty();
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

    [Fact]
    public async Task Dispatch_LibraryGrid_MayOmitOpenSource_AndStagesNoSource()
    {
        var bed = new EngineBed();
        var runId = Guid.NewGuid();
        var request = bed.Request(runId, "library-grid", 1) with { OpenSource = null, TimeoutJobType = ContractEngineJobTypes.Timeout };

        await bed.Dispatcher.DispatchAsync(request, CancellationToken.None);

        bed.SourceOpens.Should().Be(0);
        bed.Blobs.Names.Select(n => n.Name).Should().NotContain(n => n.EndsWith(".docx"), "no source is staged");
        bed.Blobs.Names.Select(n => n.Name).Should().OnlyContain(n => n.StartsWith($"{runId:D}/in/dispatch/"), "only the dispatch marker is written");
        var (job, _) = bed.Requests.Should().ContainSingle().Which;
        job.IdempotencyKey.Should().Be($"IntakeEngine:{runId:D}:library-grid:1");
        using var body = JsonDocument.Parse(EngineBed.Wire(job));
        body.RootElement.GetProperty("payload").GetProperty("operation").GetString().Should().Be("library-grid");
        bed.Timeouts.Should().ContainSingle().Which.Job.JobType.Should().Be("ContractEngineTimeout");
    }

    [Theory]
    [InlineData("review-segment")]
    [InlineData("markup")]
    [InlineData("library-grid")]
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
        var request = bed.Request(Guid.NewGuid(), "export-playbook", 1);

        var act = () => bed.Dispatcher.DispatchAsync(request, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        bed.Requests.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>The production registration shape: intake's handler as the concrete type and as the interface, plus the given handlers.</summary>
    private static ServiceProvider Provider(EngineBed bed, params IEngineCompletionHandler[] others)
    {
        var services = new ServiceCollection()
            .AddScoped<IntakeEngineCompletionJobHandler>(_ => bed.Completion)
            .AddScoped<IEngineCompletionHandler>(sp => sp.GetRequiredService<IntakeEngineCompletionJobHandler>());
        foreach (var other in others)
        {
            services.AddScoped<IEngineCompletionHandler>(_ => other);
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
}
