using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Tests.Seam.Intake;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// The arrangement of the contract engine tests (specialist-legal-agents-contracts-r2 task 014 part B): intake's real dispatcher and staging over
/// its in-memory boundaries (<see cref="EngineBed"/>), our run store over <see cref="ContractRunDataverse"/>, and our three services with the
/// kill switch set by the test.
/// </summary>
internal sealed class ContractEngineRig
{
    public ContractEngineRig(bool enabled = true, bool engineConfigured = true, bool withRunStore = true, Action<ContractEngineRig, IServiceCollection>? configure = null)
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

        configure?.Invoke(this, services); // task 020: a review's completion also needs the profile resolver, the agreement AI and the staging
        Services = services.BuildServiceProvider();
        Dispatch = new ContractEngineDispatchService(
            Monitor, Bed.Dispatcher, Bed.Staging, Services, Bed.Run.Time, Bed.Run.Logs.CreateLogger<ContractEngineDispatchService>());
        Completion = new ContractEngineCompletionHandler(Monitor, Services, Bed.Run.Time, Bed.Run.Logs.CreateLogger<ContractEngineCompletionHandler>());
        Timeout = new ContractEngineTimeoutJobHandler(Services, Bed.Run.Time, Bed.Run.Logs.CreateLogger<ContractEngineTimeoutJobHandler>());
    }

    public EngineBed Bed { get; }

    public ContractRunDataverse Dataverse { get; } = new();

    public PlaybookRunRecordStore Store { get; }

    public ContractEngineOptions Options { get; }

    public IOptionsMonitor<ContractEngineOptions> Monitor { get; }

    public IServiceProvider Services { get; }

    public ContractEngineDispatchService Dispatch { get; }

    public ContractEngineCompletionHandler Completion { get; }

    public ContractEngineTimeoutJobHandler Timeout { get; }

    /// <summary>A Running contract review run.</summary>
    public Guid NewRun(int state = 1) => Dataverse.SeedReviewRun(state: state);

    /// <summary>A request for <paramref name="operation"/> with the inputs it needs (a source for the source operations; the grid inputs for library-grid).</summary>
    public ContractEngineDispatchRequest Request(Guid runId, string operation, int attempt = 1)
    {
        var request = new ContractEngineDispatchRequest { RunId = runId, Operation = operation, DispatchAttempt = attempt, CorrelationId = "corr-1" };
        return operation == "library-grid"
            ? request with
            {
                TopicsJson = Json("topics"),
                Reviews = [new ContractEngineInputFile("msa-a", Json("review a")), new ContractEngineInputFile("msa-b", Json("review b"))],
                Clauses = [new ContractEngineInputFile("msa-a", Json("clauses a"))],
            }
            : request with
            {
                OpenSource = Bed.Request(runId, operation, attempt).OpenSource,
            };
    }

    public static byte[] Json(string text) => System.Text.Encoding.UTF8.GetBytes($"{{\"x\":\"{text}\"}}");
}
