using System.Net.Http.Json;
using Grpc.Core;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Client;
using Microsoft.DurableTask.Client.AzureManaged;
using Microsoft.DurableTask.Worker;
using Microsoft.DurableTask.Worker.AzureManaged;
using Spaarke.DurableHost.Trial;

// TRIAL ONLY, never deployed: no authentication, and HTTP on localhost stands in for the two Service Bus queues of the real design.
var builder = WebApplication.CreateBuilder(args);
var scheduler = builder.Configuration["SCHEDULER"] ?? throw new InvalidOperationException("SCHEDULER is not set");
var bff = builder.Configuration["BFF_URL"] ?? throw new InvalidOperationException("BFF_URL is not set");
builder.Services.AddDurableTaskWorker(b => { b.AddTasks(HostTasks.Register); b.UseDurableTaskScheduler(scheduler); });
builder.Services.AddDurableTaskClient(b => b.UseDurableTaskScheduler(scheduler));
builder.Services.AddSingleton<Ingress>();
builder.Services.AddSingleton<IBffQueue>(new HttpBffQueue(new HttpClient { BaseAddress = new Uri(bff) }));
var app = builder.Build();
app.MapGet("/healthz", () => "ok");
app.MapPost("/start", async (StartRun run, Ingress ingress) => await ingress.StartAsync(run) ? Results.Ok() : Results.BadRequest());
app.MapPost("/signal/{runId:guid}", async (Guid runId, Signal signal, Ingress ingress) => await ingress.SignalAsync(runId, signal) ? Results.Ok() : Results.BadRequest());
app.Run();

namespace Spaarke.DurableHost.Trial
{
    public static class HostTasks
    {
        public static void Register(DurableTaskRegistry r) =>
            r.AddOrchestrator<RunOrchestrator>().AddActivity<SendStepActivity>().AddActivity<SendNoticeActivity>();
    }

    /// <summary>The way in: refuses anything that is not a token before the scheduler can store it.</summary>
    public sealed class Ingress(DurableTaskClient client, ILogger<Ingress> logger)
    {
        /// <summary>False: refused (dead-letter it). Starting the same run twice is one run.</summary>
        public async Task<bool> StartAsync(StartRun run)
        {
            if (!Tokens.IsClean(run))
            {
                logger.LogWarning("A start message was refused: not in the allowed form");
                return false;
            }

            var id = RunOrchestrator.InstanceId(run.RunId);
            if (await client.GetInstanceAsync(id) is null)
            {
                try
                {
                    await client.ScheduleNewOrchestrationInstanceAsync(nameof(RunOrchestrator), run, new StartOrchestrationOptions(id));
                }
                catch (RpcException e) when (e.StatusCode == StatusCode.AlreadyExists)
                {
                    logger.LogInformation("Run {RunId} was already started", run.RunId);
                }
            }

            return true;
        }

        public async Task<bool> SignalAsync(Guid runId, Signal signal)
        {
            if (!Tokens.IsClean(signal))
            {
                logger.LogWarning("A message for run {RunId} was refused: it carries text that is not a code or an id", runId);
                var isWaitEnd = signal.Kind == SignalKind.WaitEnded;
                if (signal.Kind is SignalKind.StepEnded or SignalKind.WaitEnded
                    && (!Tokens.IsStep(signal.Step) || !Tokens.IsBranchOrNull(signal.Branch) || (isWaitEnd && !Tokens.IsToken(signal.ExternalId))))
                {
                    return false;
                }

                // The step or wait did end, or the person did decide: pass that on with a code, or the run would wait for ever.
                signal = signal.Kind is SignalKind.Cancel or SignalKind.Redrive
                    ? new Signal(signal.Kind)
                    : new Signal(signal.Kind, signal.Step, signal.Branch, signal.Attempt, OutcomeKind.Held, "refused_not_a_code", isWaitEnd ? signal.ExternalId : null);
            }

            // An event for a run that does not exist yet is lost without an error, so a cancel that overtakes its start must be delivered again.
            if (signal.Kind == SignalKind.Cancel && await client.GetInstanceAsync(RunOrchestrator.InstanceId(runId)) is null)
            {
                throw new InvalidOperationException("run_not_started");
            }

            try
            {
                await client.RaiseEventAsync(RunOrchestrator.InstanceId(runId), RunOrchestrator.Event, signal);
            }
            catch (RpcException e) when (e.StatusCode is StatusCode.NotFound or StatusCode.FailedPrecondition)
            {
                logger.LogInformation("A late message for run {RunId} was dropped", runId);
            }

            return true;
        }
    }

    internal sealed class HttpBffQueue(HttpClient http) : IBffQueue
    {
        public Task SendStepAsync(StepMessage message) => PostAsync("/steps", message);

        public Task SendNoticeAsync(RunNotice notice) => PostAsync("/notices", notice);

        private async Task PostAsync<T>(string path, T body)
        {
            using var response = await http.PostAsJsonAsync(path, body);
            response.EnsureSuccessStatusCode();
        }
    }
}
