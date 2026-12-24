using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Seam.Intake;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// The arrangement of the contract engine tests (specialist-legal-agents-contracts-r2 task 014 part B): intake's real dispatcher and staging over
/// its in-memory boundaries (<see cref="EngineBed"/>), our run store over <see cref="ContractRunDataverse"/>, and our three services with the
/// kill switch set by the test.
/// </summary>
internal sealed class ContractEngineRig
{
    public ContractEngineRig(
        bool enabled = true,
        bool engineConfigured = true,
        bool withRunStore = true,
        Action<ContractEngineRig, IServiceCollection>? configure = null,
        bool withReviewJobSender = true)
    {
        Bed = new EngineBed(engineConfigured);
        Options = new ContractEngineOptions { Enabled = enabled };
        var monitor = new Mock<IOptionsMonitor<ContractEngineOptions>>();
        monitor.SetupGet(m => m.CurrentValue).Returns(() => Options);
        Monitor = monitor.Object;
        Store = new PlaybookRunRecordStore(Dataverse);
        var services = new ServiceCollection();
        if (withRunStore)
        {
            services.AddSingleton(Store);
        }

        // Task 020: the review's one follow-up job. The sender is the real one over a doubled submission service that records what it is asked to
        // send (the engine bed's own doubled service is private and only sees the dispatcher's sends).
        var jobs = new Mock<JobSubmissionService>(
            MockBehavior.Loose,
            Microsoft.Extensions.Options.Options.Create(new ServiceBusOptions { QueueName = "sdap-jobs" }),
            NullLogger<JobSubmissionService>.Instance,
            new Mock<ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, CancellationToken _) =>
            {
                if (ReviewJobFault is { } fault)
                {
                    return Task.FromException(fault);
                }

                ReviewJobs.Add(job);
                return Task.CompletedTask;
            });
        Jobs = jobs;
        if (withReviewJobSender)
        {
            services.AddScoped(_ => new ContractReviewJobSender(jobs.Object, Bed.Run.Time, Bed.Run.Logs.CreateLogger<ContractReviewJobSender>()));
        }

        configure?.Invoke(this, services); // task 020: a review's completion also needs the profile resolver, the agreement AI and the staging
        Services = services.BuildServiceProvider();
        Dispatch = new ContractEngineDispatchService(
            Monitor, Bed.Dispatcher, Bed.Staging, Services, Bed.Run.Time, Bed.Run.Logs.CreateLogger<ContractEngineDispatchService>());
        Completion = new ContractEngineCompletionHandler(Monitor, Services, Bed.Run.Time, Bed.Run.Logs.CreateLogger<ContractEngineCompletionHandler>());
        Timeout = new ContractEngineTimeoutJobHandler(Services, Bed.Run.Time, Bed.Run.Logs.CreateLogger<ContractEngineTimeoutJobHandler>());
        ReviewJob = new ContractReviewJobHandler(Monitor, Services, Bed.Run.Time, Bed.Run.Logs.CreateLogger<ContractReviewJobHandler>());
    }

    /// <summary>The follow-up jobs of a general contract review that the completion handler sent (what the queue would deliver to <see cref="ReviewJob"/>).</summary>
    public List<JobContract> ReviewJobs { get; } = [];

    /// <summary>When set, the next sends of a review job throw it (a queue that is down).</summary>
    public Exception? ReviewJobFault { get; set; }

    /// <summary>The doubled submission service behind the review job sender (Verify what the BFF asked of the queue).</summary>
    public Mock<JobSubmissionService> Jobs { get; }

    public EngineBed Bed { get; }

    public ContractRunDataverse Dataverse { get; } = new();

    public PlaybookRunRecordStore Store { get; }

    public ContractEngineOptions Options { get; }

    public IOptionsMonitor<ContractEngineOptions> Monitor { get; }

    public IServiceProvider Services { get; }

    public ContractEngineDispatchService Dispatch { get; }

    public ContractEngineCompletionHandler Completion { get; }

    public ContractEngineTimeoutJobHandler Timeout { get; }

    public ContractReviewJobHandler ReviewJob { get; }

    /// <summary>A Running contract review run.</summary>
    public Guid NewRun(int state = 1) => Dataverse.SeedReviewRun(state: state);

    /// <summary>A request for <paramref name="operation"/> with the inputs it needs (a source for the source operations; the grid inputs for library-grid; the playbook and catalogue for export-playbook).</summary>
    public ContractEngineDispatchRequest Request(Guid runId, string operation, int attempt = 1)
    {
        var request = new ContractEngineDispatchRequest { RunId = runId, Operation = operation, DispatchAttempt = attempt, CorrelationId = "corr-1" };
        return operation switch
        {
            "library-grid" => request with
            {
                TopicsJson = Json("topics"),
                Reviews = [new ContractEngineInputFile("msa-a", Json("review a")), new ContractEngineInputFile("msa-b", Json("review b"))],
                Clauses = [new ContractEngineInputFile("msa-a", Json("clauses a"))],
            },
            "export-playbook" => request with { PlaybookJson = Json("playbook"), CatalogueJson = Json("catalogue") },
            _ => request with { OpenSource = Bed.Request(runId, operation, attempt).OpenSource },
        };
    }

    public static byte[] Json(string text) => System.Text.Encoding.UTF8.GetBytes($"{{\"x\":\"{text}\"}}");
}
