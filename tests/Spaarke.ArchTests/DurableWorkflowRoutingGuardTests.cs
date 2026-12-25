using System.Reflection;
using Azure.Messaging.ServiceBus;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// FR-26 ROUTING GUARD (spaarke-ai-platform-consolidation-r1 task 061; ADR-052; notes/task-061-design.md §6). Every workflow declares
/// the host it runs on, and a workflow that needs fan-out or a durable timer routes to Durable Task, never to the BFF runner or a
/// request. A workflow is a non-abstract class of <c>Sprk.Bff.Api</c> implementing <see cref="ICodedWorkflow"/> or
/// <see cref="IDurableWorkflow"/>. It fails when:
/// <list type="number">
/// <item>(a) it has no <see cref="WorkflowHostAttribute"/>;</item>
/// <item>(b) its host is not <see cref="WorkflowHost.DurableTask"/> and its declared shape is not <see cref="WorkflowShape.Sequential"/>;</item>
/// <item>(c) its host is not <see cref="WorkflowHost.DurableTask"/> and its compiled code — its own bodies (closures and state machines
/// included) and, transitively, the same-assembly methods they call, to <see cref="MaxDepth"/> calls deep — references a fan-out or
/// timer primitive: <see cref="DurableStepOutcome.FanOut"/>, <see cref="DurableStepOutcome.WaitUntil"/>,
/// <see cref="JobSubmissionService.ScheduleJobAsync"/>, or a <see cref="ServiceBusSender"/> <c>ScheduleMessage(s)Async</c>.</item>
/// </list>
/// <para><b>Limits, stated exactly.</b> Calls are followed through concrete methods of the scanned assemblies only, not through an
/// interface or abstract member, a delegate built elsewhere, reflection or another assembly, and not past <see cref="MaxDepth"/>. A timer
/// built from another primitive (a <c>Task.Delay</c> loop, a hosted service) is not seen. These are deliberate bypasses in our own repo
/// (K1); the planted controls below prove the scan sees the shapes it claims, including one hidden behind a helper.</para>
/// <para><b>Seeding proof</b> (task notes): marking <c>MatterSummaryWorkflow</c> <c>[WorkflowHost(BffRunner, Shape = FanOut)]</c>
/// turned <see cref="EveryBffWorkflow_DeclaresItsHost_AndRoutesFanOutAndTimersToDurableTask"/> red; reverted.</para>
/// </summary>
public sealed class DurableWorkflowRoutingGuardTests
{
    /// <summary>How many calls deep (c) follows same-assembly methods from a workflow's own bodies.</summary>
    private const int MaxDepth = 4;

    /// <summary>The workflows that run today (task 061 census): all in the request.</summary>
    private static readonly IReadOnlyDictionary<string, WorkflowHost> Census = new Dictionary<string, WorkflowHost>(StringComparer.Ordinal)
    {
        ["Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingCollector"] = WorkflowHost.InRequest,
        ["Sprk.Bff.Api.Services.Ai.Narrators.DailyBriefingNarrator"] = WorkflowHost.InRequest,
        ["Sprk.Bff.Api.Services.Ai.Workflows.MatterSummaryWorkflow"] = WorkflowHost.InRequest,
        ["Sprk.Bff.Api.Services.Ai.Workflows.SendUploadNotificationWorkflow"] = WorkflowHost.InRequest,
        // The AI-off stand-ins (subclasses; the attribute is not inherited, so each declares its host).
        ["Sprk.Bff.Api.Services.Ai.Narrators.NullDailyBriefingCollector"] = WorkflowHost.InRequest,
        ["Sprk.Bff.Api.Services.Ai.Narrators.NullDailyBriefingNarrator"] = WorkflowHost.InRequest,
        ["Sprk.Bff.Api.Services.Ai.Workflows.NullMatterSummaryWorkflow"] = WorkflowHost.InRequest,
    };

    private static IEnumerable<Type> WorkflowsIn(Assembly assembly) =>
        assembly.GetTypes().Where(t =>
            t is { IsClass: true, IsAbstract: false }
            && (typeof(ICodedWorkflow).IsAssignableFrom(t) || typeof(IDurableWorkflow).IsAssignableFrom(t)));

    [Fact]
    public void EveryBffWorkflow_DeclaresItsHost_AndRoutesFanOutAndTimersToDurableTask()
    {
        var bff = typeof(Program).Assembly;
        var workflows = WorkflowsIn(bff).ToList();

        var violations = workflows.SelectMany(w => Violations(w, [bff])).ToList();

        Assert.True(violations.Count == 0, "FR-26 (ADR-052): " + string.Join("; ", violations));
        Assert.NotEmpty(workflows);
    }

    [Fact]
    public void Census_EveryWorkflowIsListed_WithItsHost()
    {
        var found = WorkflowsIn(typeof(Program).Assembly)
            .ToDictionary(t => t.FullName!, t => t.GetCustomAttribute<WorkflowHostAttribute>(inherit: false)?.Host);

        // A new workflow is added here with its host (a review point for FR-26); a removed one is removed.
        Assert.Equal(Census.Keys.Order(StringComparer.Ordinal), found.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, host) in Census)
        {
            Assert.Equal(host, found[name]);
        }
    }

    [Theory]
    [InlineData(typeof(Fr26Planted.PlantedBffFanOut), "DurableStepOutcome.FanOut")]
    [InlineData(typeof(Fr26Planted.PlantedBffHiddenTimer), "JobSubmissionService.ScheduleJobAsync")]
    [InlineData(typeof(Fr26Planted.PlantedBffServiceBusTimer), "ServiceBusSender.ScheduleMessageAsync")]
    [InlineData(typeof(Fr26Planted.PlantedInRequestWaitUntil), "DurableStepOutcome.WaitUntil")]
    [InlineData(typeof(Fr26Planted.PlantedBffDeclaredTimer), "DurableTimer")]
    [InlineData(typeof(Fr26Planted.PlantedUndeclared), "[WorkflowHost]")]
    public void PlantedViolation_IsReported(Type planted, string expected)
    {
        var violations = Violations(planted, [typeof(Program).Assembly, typeof(DurableWorkflowRoutingGuardTests).Assembly]);

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal) && v.Contains(planted.Name, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(Fr26Planted.PlantedDurableTaskFanOut))]
    [InlineData(typeof(Fr26Planted.PlantedBffSequential))]
    public void PlantedCompliant_IsSilent(Type planted)
    {
        var violations = Violations(planted, [typeof(Program).Assembly, typeof(DurableWorkflowRoutingGuardTests).Assembly]);

        Assert.Empty(violations);
    }

    private static List<string> Violations(Type workflow, IReadOnlyCollection<Assembly> scanned)
    {
        var violations = new List<string>();
        var declaration = workflow.GetCustomAttribute<WorkflowHostAttribute>(inherit: false);
        if (declaration is null)
        {
            violations.Add($"{workflow.FullName} declares no [WorkflowHost]");
            return violations;
        }

        if (declaration.Host == WorkflowHost.DurableTask)
        {
            return violations;
        }

        if (declaration.Shape != WorkflowShape.Sequential)
        {
            violations.Add($"{workflow.FullName} is {declaration.Host} with {declaration.Shape}: route it to Durable Task");
        }

        foreach (var (primitive, path) in ForbiddenReferences(workflow, scanned))
        {
            violations.Add($"{workflow.FullName} ({declaration.Host}) reaches {primitive} via {path}: route it to Durable Task");
        }

        return violations;
    }

    private static IEnumerable<(string Primitive, string Path)> ForbiddenReferences(Type workflow, IReadOnlyCollection<Assembly> scanned)
    {
        var visited = new HashSet<MethodBase>();
        var frontier = IlCallScan.WithNested(workflow)
            .SelectMany(IlCallScan.DeclaredBodies)
            .Select(b => (Body: b, Path: IlCallScan.Describe(b)))
            .ToList();
        var reported = new HashSet<string>(StringComparer.Ordinal);

        for (var depth = 0; depth <= MaxDepth && frontier.Count > 0; depth++)
        {
            var next = new List<(MethodBase Body, string Path)>();
            foreach (var (body, path) in frontier)
            {
                if (!visited.Add(body) || body.GetMethodBody() is null)
                {
                    continue;
                }

                foreach (var target in IlCallScan.ReferencedMethods(body))
                {
                    if (Forbidden(target) is { } primitive)
                    {
                        if (reported.Add(primitive + path))
                        {
                            yield return (primitive, path);
                        }

                        continue;
                    }

                    if (target.IsAbstract || target.DeclaringType is null || !scanned.Contains(target.DeclaringType.Assembly))
                    {
                        continue;
                    }

                    var compiled = target is MethodInfo info ? IlCallScan.CompiledBody(info) : target;
                    next.Add((compiled, path + " -> " + IlCallScan.Describe(target)));
                }
            }

            frontier = next;
        }
    }

    private static string? Forbidden(MethodBase target)
    {
        var type = target.DeclaringType;
        if (type == typeof(DurableStepOutcome) && target.Name is nameof(DurableStepOutcome.FanOut) or nameof(DurableStepOutcome.WaitUntil))
        {
            return $"DurableStepOutcome.{target.Name}";
        }

        if (type is not null && typeof(JobSubmissionService).IsAssignableFrom(type) && target.Name == nameof(JobSubmissionService.ScheduleJobAsync))
        {
            return "JobSubmissionService.ScheduleJobAsync";
        }

        if (type is not null && typeof(ServiceBusSender).IsAssignableFrom(type) && target.Name.StartsWith("ScheduleMessage", StringComparison.Ordinal))
        {
            return $"ServiceBusSender.{target.Name}";
        }

        return null;
    }
}
