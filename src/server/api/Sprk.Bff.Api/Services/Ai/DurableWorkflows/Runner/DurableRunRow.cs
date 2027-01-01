using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// A durable run row (<c>sprk_processingjob</c>, job type 7) as one read returned it (task 063b; design <c>notes/task-063-design.md</c>
/// §2.1). Intake keeps its own <c>IntakeRunSnapshot</c> and maps from this (063c).
/// </summary>
/// <typeparam name="TState">The run's state.</typeparam>
public sealed record DurableRunRow<TState>
    where TState : class, IDurableRunState
{
    public required Guid RunId { get; init; }

    /// <summary>The parent lookups the store was configured to read (intake: <c>sprk_servicerequest</c>), by column; null when empty.</summary>
    public IReadOnlyDictionary<string, Guid?> Parents { get; init; } = new Dictionary<string, Guid?>(StringComparer.Ordinal);

    public int? JobType { get; init; }
    public int? Status { get; init; }
    public string? CurrentStage { get; init; }
    public string? CorrelationId { get; init; }
    public string? HarnessKey { get; init; }

    /// <summary>The external dispatch the run waits on (<c>sprk_engineexecutionid</c>); null before any dispatch was recorded.</summary>
    public string? EngineExecutionId { get; init; }

    public required TState State { get; init; }

    /// <summary>The row's <c>versionnumber</c> as read: every conditional write is conditional on it.</summary>
    public string? RowVersion { get; init; }

    /// <summary>The parent lookup <paramref name="column"/>'s id; null when it is empty or was not read.</summary>
    public Guid? Parent(string column) => Parents.TryGetValue(column, out var id) ? id : null;
}

/// <summary>
/// A run to create (task 063e; design §2.3). The caller derives the id and names the parents; the core derives neither.
/// </summary>
/// <param name="RunId">The run's deterministic id: the same start always names the same run.</param>
/// <param name="Parents">
/// The records the run is filed under, by lookup column (<c>sprk_servicerequest</c>, the only one accepted). The run's owner comes from
/// them: a run that names none, or another column, is refused.
/// </param>
/// <param name="InitiatedBy">The user who asked; not written when null or empty, and never an answer to who owns the run.</param>
/// <param name="IsSameRun">Asked with the row that already has <paramref name="RunId"/>: is it the run this create means?</param>
/// <param name="HarnessKey">Written on create when given (a generic run: <see cref="DurableRunIds.HarnessKeyFor"/>).</param>
public sealed record DurableRunCreate<TState>(
    Guid RunId,
    string Name,
    IReadOnlyDictionary<string, EntityReference> Parents,
    string CorrelationId,
    string IdempotencyKey,
    TState State,
    Guid? InitiatedBy,
    Func<DurableRunRow<TState>, bool> IsSameRun,
    string? HarnessKey = null)
    where TState : class, IDurableRunState;

/// <summary>What <see cref="DurableRunRowStore{TState}.TryCreateRunAsync"/> did.</summary>
public enum DurableRunCreateOutcome
{
    /// <summary>This call wrote the row.</summary>
    Created = 0,

    /// <summary>The run was there already (a retry, or a concurrent call created it first). It holds the other call's state.</summary>
    AlreadyExists = 1,

    /// <summary>A row with that id exists and is not the run the caller means: nothing was written.</summary>
    AnotherRun = 2,

    /// <summary>No owner team resolves for the run, or what it names is not accepted (the refusal code says which): nothing was written.</summary>
    OwnerRefused = 3,
}

/// <summary>A create: its outcome and, when <see cref="DurableRunCreateOutcome.OwnerRefused"/>, the stable refusal code (the resolver's, or
/// <see cref="DurableRunRowStore{TState}.ParentNotAccepted"/>, or a <see cref="DurableRunCodes"/> code of a run over documents).</summary>
public sealed record DurableRunCreation(DurableRunCreateOutcome Outcome, string? OwnerRefusal = null);

/// <summary>What <see cref="DurableRunRowStore{TState}.TryClaimAsync"/> found. Nothing was written unless <see cref="Claimed"/>.</summary>
public enum DurableRunClaimOutcome
{
    /// <summary>The claim was taken; the state carries it.</summary>
    Claimed = 0,

    /// <summary>Another live delivery holds the claim and may not be taken over yet.</summary>
    ClaimedByAnother = 1,

    /// <summary>No row version was read, so the claim cannot be taken atomically (fail closed).</summary>
    NoRowVersion = 2,

    /// <summary>The row was written since it was read (the conditional write was refused).</summary>
    Changed = 3,
}

/// <summary>A claim attempt: its outcome, and the state with the claim when it was <see cref="DurableRunClaimOutcome.Claimed"/>.</summary>
public sealed record DurableRunClaimAttempt<TState>(DurableRunClaimOutcome Outcome, TState? State)
    where TState : class, IDurableRunState;

/// <summary>A fenced write: the state as written, or <see cref="ClaimLost"/> (nothing was written).</summary>
public sealed record DurableRunFencedWrite<TState>(TState? State)
    where TState : class, IDurableRunState
{
    /// <summary>The run is gone, or another delivery holds it (or took it over during the retries). Nothing was written.</summary>
    public bool ClaimLost => State is null;
}

/// <summary>
/// The intake- or workflow-specific facts that bind an external result or a stop to the dispatch the run is waiting on (design §2.4: the
/// core takes them as predicates, never as an intake type). Each is asked with the stored state, the awaited step and the execution id.
/// </summary>
/// <param name="ExecutionBelongsToStep">The execution id is a dispatch the step runs (intake: <c>IntakeEngineDispatchId</c> parsing).</param>
/// <param name="IsCurrentAttempt">With no execution id recorded, the dispatch is the step's CURRENT attempt (#3353).</param>
public sealed record DurableRunDispatchRules<TState>(
    Func<TState, string, string, bool> ExecutionBelongsToStep,
    Func<TState, string, string, bool> IsCurrentAttempt)
    where TState : class, IDurableRunState
{
    /// <summary>No shape rule: any execution id belongs to the step and is its current attempt (only the exact-match checks apply).</summary>
    public static DurableRunDispatchRules<TState> Any { get; } = new((_, _, _) => true, (_, _, _) => true);
}

/// <summary>How an external wait ends without a result: the stage shown, a closed code and admin-attention text (ids and codes only).</summary>
public sealed record DurableRunStop(string Stage, string Code, string Message);

/// <summary>What <see cref="DurableRunRowStore{TState}.StopAwaitedStepAsync"/> did.</summary>
public enum DurableRunStopOutcome
{
    /// <summary>The fence write held the run (the wait cleared, the claim cleared, the hold and attention text written).</summary>
    Held = 0,

    /// <summary>The run is gone, terminal, already held, or not awaiting that dispatch: nothing was written.</summary>
    NotApplicable = 1,

    /// <summary>A live delivery holds the run: nothing was written, the caller retries later.</summary>
    Busy = 2,
}

/// <summary>A stop: its outcome and, when <see cref="DurableRunStopOutcome.Held"/>, the row as read before the fence write.</summary>
public sealed record DurableRunStopResult<TState>(DurableRunStopOutcome Outcome, DurableRunRow<TState>? Fenced)
    where TState : class, IDurableRunState;

/// <summary>What <see cref="DurableRunRowStore{TState}.FailHeldRunAsync"/> did.</summary>
public enum DurableRunFailHeldOutcome
{
    /// <summary>The held run was ended Failed (its terminal status written last).</summary>
    Failed = 0,

    /// <summary>The run changed since it was held (a re-drive claimed it, a result was recorded, another hold): the hold stands.</summary>
    HoldStands = 1,
}

/// <summary>What <see cref="DurableRunRowStore{TState}.RecordRedriveAsync"/> did.</summary>
public enum DurableRunRedriveOutcome
{
    /// <summary>The re-drive was recorded; the caller re-drives the run now.</summary>
    Marked = 0,

    /// <summary>No durable run row (job type 7) has that id.</summary>
    NotFound = 1,

    /// <summary>The run is Completed, Failed or Cancelled: nothing to re-drive.</summary>
    Terminal = 2,

    /// <summary>The run changed on every try, or no row version was read: nothing was written.</summary>
    Changed = 3,

    /// <summary>A held run was required (the run re-drive, #3353) and the run is not held (or its state cannot be read).</summary>
    NotHeld = 4,
}

/// <summary>A re-drive mark: its outcome and, when <see cref="DurableRunRedriveOutcome.Marked"/>, the run's re-drive count now (0 otherwise).</summary>
public sealed record DurableRunRedriveMark(DurableRunRedriveOutcome Outcome, int RedriveCount = 0);
