// Planted controls for DurableWorkflowRoutingGuardTests (task 061, FR-26). Declared in the test assembly, so they are never in the
// BFF's census; the guard scans them with the BFF and this assembly as "same assembly" for the transitive call walk. Six must be
// reported (fan-out, a timer hidden behind a helper, a Service Bus scheduled message, WaitUntil in a request, a declared timer shape
// on the BFF runner, no declaration) and two must stay silent (fan-out declared on Durable Task, a sequential BFF-runner workflow).

using Azure.Messaging.ServiceBus;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Jobs;

namespace Spaarke.ArchTests.Fr26Planted;

internal abstract class PlantedWorkflowBase : IDurableWorkflow
{
    public DurableWorkflowDefinition Definition => throw new NotSupportedException("A planted control is scanned, never run.");

    public abstract Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken);
}

[WorkflowHost(WorkflowHost.BffRunner)]
internal sealed class PlantedBffFanOut : PlantedWorkflowBase
{
    public override Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken) =>
        Task.FromResult(DurableStepOutcome.FanOut(["a", "b"]));
}

[WorkflowHost(WorkflowHost.BffRunner)]
internal sealed class PlantedBffHiddenTimer(JobSubmissionService jobs) : PlantedWorkflowBase
{
    public override async Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken)
    {
        await PlantedTimerHelper.LaterAsync(jobs, cancellationToken);
        return DurableStepOutcome.Completed();
    }
}

/// <summary>The timer is two calls away from the workflow: the guard follows same-assembly calls.</summary>
internal static class PlantedTimerHelper
{
    public static Task LaterAsync(JobSubmissionService jobs, CancellationToken ct) => Inner(jobs, ct);

    private static Task Inner(JobSubmissionService jobs, CancellationToken ct) =>
        jobs.ScheduleJobAsync(new JobContract { JobType = "planted" }, DateTimeOffset.UtcNow.AddHours(1), ct);
}

[WorkflowHost(WorkflowHost.BffRunner)]
internal sealed class PlantedBffServiceBusTimer(ServiceBusSender sender) : PlantedWorkflowBase
{
    public override async Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken)
    {
        await sender.ScheduleMessageAsync(new ServiceBusMessage("planted"), DateTimeOffset.UtcNow.AddHours(1), cancellationToken);
        return DurableStepOutcome.Completed();
    }
}

[WorkflowHost(WorkflowHost.InRequest)]
internal sealed class PlantedInRequestWaitUntil : PlantedWorkflowBase
{
    public override Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken) =>
        Task.FromResult(DurableStepOutcome.WaitUntil(DateTimeOffset.UtcNow.AddDays(1)));
}

[WorkflowHost(WorkflowHost.BffRunner, Shape = WorkflowShape.DurableTimer)]
internal sealed class PlantedBffDeclaredTimer : PlantedWorkflowBase
{
    public override Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken) =>
        Task.FromResult(DurableStepOutcome.Completed());
}

internal sealed class PlantedUndeclared : PlantedWorkflowBase
{
    public override Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken) =>
        Task.FromResult(DurableStepOutcome.Completed());
}

[WorkflowHost(WorkflowHost.DurableTask, Shape = WorkflowShape.FanOut | WorkflowShape.DurableTimer)]
internal sealed class PlantedDurableTaskFanOut : PlantedWorkflowBase
{
    public override Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken) =>
        Task.FromResult(step.Name == "wait" ? DurableStepOutcome.WaitUntil(DateTimeOffset.UtcNow.AddDays(1)) : DurableStepOutcome.FanOut(["a", "b"]));
}

[WorkflowHost(WorkflowHost.BffRunner)]
internal sealed class PlantedBffSequential : PlantedWorkflowBase
{
    public override Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken) =>
        Task.FromResult(step.Kind == DurableStepKind.PersonDecision
            ? DurableStepOutcome.Waiting(DurableWaitKind.PersonDecision, context.RunId.ToString("D"))
            : DurableStepOutcome.Completed());
}
