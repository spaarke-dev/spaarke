namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// What the runner core reads and writes in a durable run's stored state (task 063b; design <c>notes/task-063-design.md</c> §2.1). The
/// state's own type owns its JSON: intake's <c>IntakeRunState</c> implements this interface EXPLICITLY (task 063c), so System.Text.Json
/// never sees these members and the stored form stays byte-identical; the generic run's state (063h) does the same.
/// </summary>
/// <remarks>
/// Every member maps onto the state's own storage: setting <see cref="Claim"/> sets the state's claim, and <see cref="Markers"/> is the
/// state's own marker dictionary, so a change through this interface is the change the state's serializer writes.
/// </remarks>
public interface IDurableRunState
{
    /// <summary>The delivery that holds the run (the atomic receive-side claim, ADR-004 A1 §4); null when none does.</summary>
    DurableRunClaim? Claim { get; set; }

    /// <summary>Why the run stopped for an administrator; null when it is not held.</summary>
    DurableRunHold? Held { get; set; }

    /// <summary>The external step the run waits on; null when it waits on none.</summary>
    DurableRunAwaiting? Awaiting { get; set; }

    /// <summary>Markers written BEFORE a create or a send (FR-07): marker name → the deterministic key passed to the step.</summary>
    IDictionary<string, string> Markers { get; }

    /// <summary>The stages or steps whose result is stored, in the order they completed.</summary>
    IReadOnlyList<string> Completed { get; }

    /// <summary>The keys of the stored step results: a stored step never runs again.</summary>
    IReadOnlyCollection<string> Steps { get; }

    /// <summary>The dispatch attempt each external step was last started under, by step (#3353).</summary>
    IReadOnlyDictionary<string, int> DispatchAttempts { get; }

    /// <summary>Whether <paramref name="step"/> has a stored result (<see cref="Steps"/>, ordinal).</summary>
    bool HasStepResult(string step);
}

/// <summary>The delivery that holds a run: its owner (<c>{jobId:N}.{nonce:N}</c>, <see cref="DurableRunClaims.OwnerFor"/>) and when it last
/// wrote the claim.</summary>
public sealed record DurableRunClaim(string Owner, DateTimeOffset At);

/// <summary>Why a run stopped for an administrator: the stage shown, a closed code, and when.</summary>
public sealed record DurableRunHold(string Stage, string Code, DateTimeOffset At);

/// <summary>
/// An external step the run waits on. Written BEFORE the step is sent (marker before send); <see cref="Dispatched"/> is set once the send
/// returned, in the same write that records the dispatch's execution id.
/// </summary>
public sealed record DurableRunAwaiting(string Step, DateTimeOffset Since, bool Dispatched = false);
