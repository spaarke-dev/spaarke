using System.Reflection;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// =====================================================================================================================
// spaarke-ai-platform-consolidation-r1 task 061 (spec FR-24, FR-26; design §5.6 conditions 1 and 4; notes/task-061-design.md §1).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: IIntakeHarness (Services/Intake/Harnesses) — named steps, an external-job wait, result references, a held outcome; its
//     runner (IntakeRunJobHandler) adds the approval wait. ICodedWorkflow is the authoring shape of a coded workflow (one call).
//   Extension: IIntakeHarness is intake-specific (request stages, persist hook, CanHandle) and intake-r1's; these types take its step,
//     wait and result shape host-neutral, so the rules engine's Durable Task host (rules engine project) and the BFF runner (task 063)
//     implement one contract. Intake moves onto it in task 063 through an adapter in Services/Intake; nothing in intake changes here.
//   Cost of doing nothing: no workflow declares its host, so FR-26's routing rule cannot be checked; each host would define its own steps.
//
// In PublicContracts (intake-r1 2026-12-10, ADR-013): Services/Intake references these types from task 063 and reaches the AI layer only
// through the facade. ADR-052: no fan-out, durable timer or new wait kind for a BFF-hosted workflow (DurableWorkflowRoutingGuardTests);
// no Durable Task package in Sprk.Bff.Api (these are plain types).
// =====================================================================================================================

/// <summary>Where a workflow runs (FR-26, the ADR-052 2026-12-08 amendment: two durable hosts, one contract).</summary>
public enum WorkflowHost
{
    /// <summary>Inside the caller's request (or one detached caller run), with no durability: today's coded workflows.</summary>
    InRequest = 0,

    /// <summary>The BFF runner (intake's, extracted in task 063): sequential steps, waits of any length, no fan-out, no durable timers.</summary>
    BffRunner = 1,

    /// <summary>Azure Durable Task, in the rules engine project's host: fan-out, durable timers and high volume.</summary>
    DurableTask = 2,
}

/// <summary>The shape features a workflow uses. Only <see cref="WorkflowHost.DurableTask"/> may declare any (FR-26).</summary>
[Flags]
public enum WorkflowShape
{
    /// <summary>Steps run one after another.</summary>
    Sequential = 0,

    /// <summary>Several steps or branches run at once and are joined.</summary>
    FanOut = 1,

    /// <summary>The run waits until a point in time (a durable timer).</summary>
    DurableTimer = 2,
}

/// <summary>
/// A workflow's declared host and shape (FR-26). Every <c>ICodedWorkflow</c> and every <see cref="IDurableWorkflow"/> in the BFF carries
/// exactly one; <c>DurableWorkflowRoutingGuardTests</c> reads it without creating the workflow, and <see cref="DurableWorkflowDefinition"/>
/// takes its host and shape from it, so the declaration has one source.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class WorkflowHostAttribute(WorkflowHost host) : Attribute
{
    /// <summary>The declared host.</summary>
    public WorkflowHost Host { get; } = host;

    /// <summary>The declared shape (default <see cref="WorkflowShape.Sequential"/>).</summary>
    public WorkflowShape Shape { get; set; } = WorkflowShape.Sequential;
}

/// <summary>What a run can wait on (FR-24). A closed list: ADR-052 allows no new kind for a BFF-hosted workflow.</summary>
public enum DurableWaitKind
{
    /// <summary>An external job (an engine job): its completion records the step's result and resumes the run.</summary>
    ExternalJob = 0,

    /// <summary>A person's decision (an approval). The wait's external id is the request or run it is about, not a job.</summary>
    PersonDecision = 1,
}

/// <summary>What one step does.</summary>
public enum DurableStepKind
{
    /// <summary>Runs in the host and completes (or holds).</summary>
    Inline = 0,

    /// <summary>Starts an external job and waits for it (<see cref="DurableWaitKind.ExternalJob"/>).</summary>
    ExternalJob = 1,

    /// <summary>
    /// Waits for a person's decision (<see cref="DurableWaitKind.PersonDecision"/>). Skippable: a step that needs no decision for this run
    /// answers <see cref="DurableStepOutcome.Completed"/> without waiting (intake: <c>ApprovalRequired = false</c>).
    /// </summary>
    PersonDecision = 2,
}

/// <summary>One named step of a workflow (from <c>IntakeHarnessStep</c>).</summary>
/// <param name="Name">A token, unique within the workflow and stable across releases: stored results are found by it on resume.</param>
/// <param name="Kind">What the step does.</param>
/// <param name="Group">Optional display group (intake: the stage, <c>Analyse</c> or <c>Build</c>); not used for routing.</param>
public sealed record DurableStepDefinition(string Name, DurableStepKind Kind = DurableStepKind.Inline, string? Group = null);

/// <summary>A step's result, by reference (ADR-015, ADR-004 claim-check; from <c>IntakeHarnessResultReference</c>).</summary>
/// <param name="Kind">A workflow-defined kind token (e.g. <c>segmentation</c>, <c>edit-plan</c>).</param>
/// <param name="Reference">Where the result lives: a staging blob path or a record id. Never content.</param>
/// <remarks>
/// A reference is a pointer, not a right: a later step that follows a record id checks first that the record belongs to this run. The BFF
/// runner stores only the kinds and forms of <c>DurableRunResultPointer</c>.
/// </remarks>
public sealed record StepResultReference(string Kind, string Reference);

/// <summary>How a step ended.</summary>
public enum DurableStepOutcomeKind
{
    /// <summary>The step's result exists (<see cref="DurableStepOutcome.Result"/>), or the step needed no wait for this run.</summary>
    Completed = 0,

    /// <summary>The run waits (<see cref="DurableStepOutcome.WaitKind"/>, <see cref="DurableStepOutcome.ExternalId"/>).</summary>
    Waiting = 1,

    /// <summary>The run cannot continue without an administrator (<see cref="DurableStepOutcome.HoldCode"/>).</summary>
    Held = 2,

    /// <summary><see cref="WorkflowHost.DurableTask"/> only: start several branches and join them.</summary>
    FanOut = 3,

    /// <summary><see cref="WorkflowHost.DurableTask"/> only: wait until <see cref="DurableStepOutcome.WaitUntilAt"/> (a durable timer).</summary>
    WaitUntil = 4,
}

/// <summary>The answer of <see cref="IDurableWorkflow.RunStepAsync"/> (from <c>IntakeHarnessStepOutcome</c>).</summary>
public sealed record DurableStepOutcome
{
    private DurableStepOutcome(DurableStepOutcomeKind kind) => Kind = kind;

    /// <summary>How the step ended.</summary>
    public DurableStepOutcomeKind Kind { get; }

    /// <summary>The step's result (<see cref="DurableStepOutcomeKind.Completed"/>; null when the step completed with nothing to store).</summary>
    public StepResultReference? Result { get; private init; }

    /// <summary>What the run waits on (<see cref="DurableStepOutcomeKind.Waiting"/>).</summary>
    public DurableWaitKind? WaitKind { get; private init; }

    /// <summary>The wait's external id: the engine execution id for a job, the request or run id for a decision.</summary>
    public string? ExternalId { get; private init; }

    /// <summary>A closed reason code (<see cref="DurableStepOutcomeKind.Held"/>). Never content.</summary>
    public string? HoldCode { get; private init; }

    /// <summary>The branch names (<see cref="DurableStepOutcomeKind.FanOut"/>).</summary>
    public IReadOnlyList<string>? Branches { get; private init; }

    /// <summary>The time the run waits for (<see cref="DurableStepOutcomeKind.WaitUntil"/>).</summary>
    public DateTimeOffset? WaitUntilAt { get; private init; }

    /// <summary>The step completed; <paramref name="result"/> is null for a step with nothing to store (a skipped decision).</summary>
    public static DurableStepOutcome Completed(StepResultReference? result = null) =>
        new(DurableStepOutcomeKind.Completed) { Result = result };

    /// <summary>The run waits on <paramref name="kind"/>; <paramref name="externalId"/> is what the wait's end is matched by.</summary>
    public static DurableStepOutcome Waiting(DurableWaitKind kind, string? externalId) =>
        new(DurableStepOutcomeKind.Waiting) { WaitKind = kind, ExternalId = externalId };

    /// <summary>The run stops for an administrator with <paramref name="holdCode"/>.</summary>
    public static DurableStepOutcome Held(string holdCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(holdCode);
        return new(DurableStepOutcomeKind.Held) { HoldCode = holdCode };
    }

    /// <summary><see cref="WorkflowHost.DurableTask"/> only (FR-26; the routing guard fails a BFF-hosted workflow that references it).</summary>
    public static DurableStepOutcome FanOut(IReadOnlyList<string> branches)
    {
        ArgumentNullException.ThrowIfNull(branches);
        return new(DurableStepOutcomeKind.FanOut) { Branches = branches };
    }

    /// <summary><see cref="WorkflowHost.DurableTask"/> only (FR-26; the routing guard fails a BFF-hosted workflow that references it).</summary>
    public static DurableStepOutcome WaitUntil(DateTimeOffset at) =>
        new(DurableStepOutcomeKind.WaitUntil) { WaitUntilAt = at };
}

/// <summary>
/// Who a run is for, set by the server only (FR-24a): never from an argument. <see cref="OnBehalfOf"/> is recorded in task 062's column
/// and grants no token and no data access by itself.
/// </summary>
/// <param name="StartedBy">The systemuser who started the run; null for a run no person started.</param>
/// <param name="OnBehalfOf">The systemuser the run acts on behalf of (the schedule's owner, the requesting attorney, the caller).</param>
public sealed record RunIdentity(Guid? StartedBy, Guid? OnBehalfOf);

/// <summary>What a step is called with.</summary>
public sealed record DurableStepContext
{
    /// <summary>The run.</summary>
    public required Guid RunId { get; init; }

    /// <summary>The documents the run covers, in the order it was started with; empty for a run without documents.</summary>
    public IReadOnlyList<Guid> DocumentIds { get; init; } = [];

    /// <summary>The run's arguments, validated against <see cref="DurableWorkflowDefinition.Arguments"/> at start.</summary>
    public required RunArguments Arguments { get; init; }

    /// <summary>The stored results of the steps before this one, by step name.</summary>
    public IReadOnlyDictionary<string, StepResultReference> CompletedSteps { get; init; } =
        new Dictionary<string, StepResultReference>(StringComparer.Ordinal);

    /// <summary>Who the run is for (server-set).</summary>
    public RunIdentity Identity { get; init; } = new(null, null);

    /// <summary>End-to-end correlation id.</summary>
    public string? CorrelationId { get; init; }

    /// <summary>Which of the run's subjects this call is about, 0 first. Subjects run one after another (sequential, not fan-out).</summary>
    public int Subject { get; init; }

    /// <summary>For an external step: the dispatch attempt (1 the first time; one higher after a re-drive).</summary>
    public int Attempt { get; init; } = 1;

    /// <summary>True on the last delivery the broker will make: a step with a defined way to end takes it now.</summary>
    public bool IsFinalDelivery { get; init; }
}

/// <summary>When a run may be cancelled. One mode: between steps (a step in flight finishes and its result is dropped; FR-04).</summary>
public enum DurableCancelMode
{
    /// <summary>Checked before each step.</summary>
    BetweenSteps = 0,
}

/// <summary>
/// A workflow's declaration (FR-24): its key, host and shape (from its <see cref="WorkflowHostAttribute"/>), its named steps, its
/// arguments, the waits its steps use and its cancel. Construction refuses a definition that breaks the contract: no host attribute,
/// duplicate or malformed step names, or a BFF-hosted workflow with fan-out or a durable timer (the runtime twin of the routing guard).
/// </summary>
public sealed record DurableWorkflowDefinition
{
    /// <summary>Declares <paramref name="workflowType"/>'s contract.</summary>
    /// <param name="workflowType">The workflow class; its <see cref="WorkflowHostAttribute"/> gives the host and shape.</param>
    /// <param name="key">The workflow key (intake: the harness key; a coded workflow: its class ref).</param>
    /// <param name="steps">The steps, in the order they run.</param>
    /// <param name="arguments">The declared arguments; <see cref="RunArgumentSchema.Undeclared"/> when it takes none.</param>
    /// <exception cref="ArgumentException">The definition breaks the contract (see the type remarks).</exception>
    public DurableWorkflowDefinition(Type workflowType, string key, IReadOnlyList<DurableStepDefinition> steps, RunArgumentSchema arguments)
    {
        ArgumentNullException.ThrowIfNull(workflowType);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(arguments);

        var declaration = workflowType.GetCustomAttribute<WorkflowHostAttribute>(inherit: false)
            ?? throw new ArgumentException($"{workflowType.Name} declares no [WorkflowHost] (FR-26: every workflow declares its host).", nameof(workflowType));
        if (declaration.Host != WorkflowHost.DurableTask && declaration.Shape != WorkflowShape.Sequential)
        {
            throw new ArgumentException(
                $"{workflowType.Name} is hosted {declaration.Host} with {declaration.Shape}: fan-out and durable timers need Durable Task (FR-26, ADR-052).",
                nameof(workflowType));
        }

        if (steps.Count == 0)
        {
            throw new ArgumentException("A workflow has at least one step.", nameof(steps));
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            ArgumentNullException.ThrowIfNull(step);
            if (!RunArgumentNames.IsWellFormed(step.Name) || !names.Add(step.Name))
            {
                throw new ArgumentException($"Step names are unique tokens; '{step.Name}' is not.", nameof(steps));
            }
        }

        WorkflowType = workflowType;
        Key = key;
        Host = declaration.Host;
        Shape = declaration.Shape;
        Steps = steps;
        Arguments = arguments;
        Waits = steps
            .Select(s => s.Kind switch
            {
                DurableStepKind.ExternalJob => (DurableWaitKind?)DurableWaitKind.ExternalJob,
                DurableStepKind.PersonDecision => DurableWaitKind.PersonDecision,
                _ => null,
            })
            .OfType<DurableWaitKind>()
            .ToHashSet();
    }

    /// <summary>The workflow class.</summary>
    public Type WorkflowType { get; }

    /// <summary>The workflow key.</summary>
    public string Key { get; }

    /// <summary>The declared host.</summary>
    public WorkflowHost Host { get; }

    /// <summary>The declared shape.</summary>
    public WorkflowShape Shape { get; }

    /// <summary>The steps, in order.</summary>
    public IReadOnlyList<DurableStepDefinition> Steps { get; }

    /// <summary>The declared arguments.</summary>
    public RunArgumentSchema Arguments { get; }

    /// <summary>The kinds of wait the steps use.</summary>
    public IReadOnlySet<DurableWaitKind> Waits { get; }

    /// <summary>When the run may be cancelled.</summary>
    public DurableCancelMode Cancel { get; } = DurableCancelMode.BetweenSteps;
}

/// <summary>
/// A durable workflow (FR-24): a declaration and a step function that either host runs. A workflow that also runs in a request implements
/// <c>ICodedWorkflow</c> too (the authoring shape stays the coded workflow). It never writes the run record: the host does (FR-14).
/// </summary>
public interface IDurableWorkflow
{
    /// <summary>The workflow's declaration.</summary>
    DurableWorkflowDefinition Definition { get; }

    /// <summary>
    /// Runs one step. Called again for the same step only when no result was stored (a crash, a redelivery), so a dispatch must be
    /// idempotent on the run id.
    /// </summary>
    Task<DurableStepOutcome> RunStepAsync(DurableStepDefinition step, DurableStepContext context, CancellationToken cancellationToken);
}
