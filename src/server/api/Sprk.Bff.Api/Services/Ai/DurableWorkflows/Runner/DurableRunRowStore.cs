using System.Data;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// The runner core's reads, create and conditional writes of a durable run row (<c>sprk_processingjob</c>, job type 7, ADR-036): the claim, the
/// fenced write, the claim refresh and release, an external step's result, the stop of a wait, the continuation marker and the re-drive
/// marker (spaarke-ai-platform-consolidation-r1 task 063b; design <c>notes/task-063-design.md</c> §1, §2.1; FR-25). Extracted from
/// <c>IntakeRunStore</c>, whose behaviour it keeps exactly: the same reads (columns and their order), the same conditional writes (fields,
/// their order and values) and the same retry rules. Intake's store delegates to it since task 063c.
/// </summary>
/// <remarks>
/// <para><b>Atomic claim (ADR-004 A1 §4).</b> A delivery may write a run only while it holds the run's claim
/// (<see cref="IDurableRunState.Claim"/>), taken by a write conditional on the row version the delivery read
/// (<see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>), so of two deliveries that read the same version exactly one
/// claims it. The claim rules are <see cref="DurableRunClaims"/>.</para>
/// <para><b>Every later write is fenced.</b> <see cref="WriteFencedAsync"/> re-reads the row, refuses when the stored claim is no longer
/// this delivery's, applies the change to the state AS STORED (so a step result an external completion recorded meanwhile is kept) and
/// writes conditionally on the version it just read, at most <see cref="MaxConcurrencyRetries"/> times.</para>
/// <para><b>Generic.</b> The store never names a request or derives a run id; intake-specific facts (which dispatch a completion belongs
/// to) come in as predicates (<see cref="DurableRunDispatchRules{TState}"/>). The parent lookups a caller wants read (intake:
/// <c>sprk_servicerequest</c>) are configured, never assumed. The store <b>logs nothing</b>: it answers with outcomes, and each caller
/// keeps its own log lines and exceptions.</para>
/// <para><b>Creation</b> (task 063e): a run is always owned as a child of the parents its row names
/// (<see cref="RecordOwnershipContext.ForChild"/>), so there is no run without a parent and no second ownership rule. <b>Delivery</b> (re-read, terminal first, the #3688 claim and
/// retry) is task 063d.</para>
/// </remarks>
/// <typeparam name="TState">The run's state; its codec owns its JSON.</typeparam>
public class DurableRunRowStore<TState>
    where TState : class, IDurableRunState
{
    /// <summary>The durable run table.</summary>
    public const string RunEntity = "sprk_processingjob";

    public const string RunName = "sprk_name";
    public const string RunIdempotencyKey = "sprk_idempotencykey";
    public const string RunInitiatedBy = "sprk_initiatedby";
    public const string RunJobType = "sprk_jobtype";
    public const string RunStatus = "sprk_status";
    public const string RunCurrentStage = "sprk_currentstage";
    public const string RunState = "sprk_stagestatus";
    public const string RunStarted = "sprk_starteddate";
    public const string RunCompleted = "sprk_completeddate";
    public const string RunErrorCode = "sprk_errorcode";
    public const string RunErrorMessage = "sprk_errormessage";
    public const string RunCorrelation = "sprk_correlationid";
    public const string RunHarnessKey = "sprk_harnesskey";
    public const string RunEngineExecution = "sprk_engineexecutionid";
    public const string RunRedriveCount = "sprk_redrivecount";
    public const string RunLastRedrive = "sprk_lastredriveon";
    public const string RunCreatedOn = "createdon";
    public const string RunModifiedOn = "modifiedon";
    public const string RowVersionColumn = "versionnumber";

    /// <summary>A durable run row's job type: <see cref="ProcessingJobType.IntakeRun"/> (7), shared by intake and generic runs (ADR-036).</summary>
    public const int DurableRunJobType = (int)ProcessingJobType.IntakeRun;

    /// <summary>How many times a conditional write is tried before the change is given up on (or reported as lost).</summary>
    public const int MaxConcurrencyRetries = 3;

    /// <summary>The run read's own columns, after the configured parent lookups (the order intake's store read them in).</summary>
    private static readonly string[] RunColumns =
    [
        RunJobType, RunStatus, RunCurrentStage, RunState, RunCorrelation, RunHarnessKey, RunEngineExecution, RowVersionColumn,
    ];

    /// <summary>The re-drive read's own columns, after the parent lookups (intake's admin detail read, <c>AdminDetailColumns</c> order).</summary>
    private static readonly string[] RedriveColumns =
    [
        RunJobType, RunStatus, RunCurrentStage, RunHarnessKey, RunCorrelation, RunErrorCode, RunErrorMessage,
        RunStarted, RunCompleted, RunCreatedOn, RunRedriveCount, RunLastRedrive, RunModifiedOn, RunEngineExecution, RunState, RowVersionColumn,
    ];

    /// <summary>
    /// The records a durable run may be filed under, by lookup column: closed. A run is owned through them, so another column needs its
    /// ownership question answered first (unified-access-control-r2) and is refused until then.
    /// </summary>
    private static readonly string[] AcceptedParentColumns = ["sprk_servicerequest"];

    /// <summary>The refusal of a create that names a parent outside <see cref="AcceptedParentColumns"/>.</summary>
    public const string ParentNotAccepted = "durable_run_parent_not_accepted";

    private readonly IGenericEntityService _entities;
    private readonly TimeProvider _time;
    private readonly IDurableRunStateCodec<TState> _codec;
    private readonly string[] _parentColumns;
    private readonly string[] _runColumns;
    private readonly string[] _redriveColumns;

    /// <param name="entities">The Dataverse boundary every read and write goes through.</param>
    /// <param name="time">The clock of claims, holds and markers.</param>
    /// <param name="codec">The state's stored form.</param>
    /// <param name="parentLookups">
    /// Lookup columns to read before the run's own columns and expose as <see cref="DurableRunRow{TState}.Parents"/> (intake:
    /// <c>sprk_servicerequest</c>; a generic run: its subject's column). A run can be created only with parents named here.
    /// </param>
    public DurableRunRowStore(
        IGenericEntityService entities, TimeProvider time, IDurableRunStateCodec<TState> codec, IReadOnlyList<string>? parentLookups = null)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        _parentColumns = parentLookups?.ToArray() ?? [];
        if (_parentColumns.Any(string.IsNullOrWhiteSpace) || _parentColumns.Intersect(RedriveColumns, StringComparer.Ordinal).Any())
        {
            throw new ArgumentException("A parent lookup is a lookup column of the run row other than its own columns.", nameof(parentLookups));
        }

        _runColumns = [.. _parentColumns, .. RunColumns];
        _redriveColumns = [.. _parentColumns, .. RedriveColumns];
    }

    /// <summary>
    /// Creates the run row, Pending, owned as a child of <see cref="DurableRunCreate{TState}.Parents"/> (secure-if-any, unified-access-control-r2
    /// task 146). Idempotent on the run id: a row that is there already is reported, never written.
    /// </summary>
    /// <param name="ownership">Answers the owner team. A refusal (no parent named, a parent not accepted, no team) writes nothing.</param>
    /// <exception cref="ArgumentException">A parent column this store does not read: a replay could never recognise the run by it.</exception>
    public virtual async Task<DurableRunCreation> TryCreateRunAsync(
        DurableRunCreate<TState> create, IRecordOwnershipResolver ownership, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(ownership);
        if (create.Parents.Keys.Except(AcceptedParentColumns, StringComparer.Ordinal).Any())
        {
            return new(DurableRunCreateOutcome.OwnerRefused, ParentNotAccepted);
        }

        if (create.Parents.Keys.Except(_parentColumns, StringComparer.Ordinal).FirstOrDefault() is { } unread)
        {
            throw new ArgumentException($"The parent column {unread} is not one this store reads.", nameof(create));
        }

        var entity = new Entity(RunEntity, create.RunId)
        {
            [RunName] = create.Name,
            [RunJobType] = new OptionSetValue(DurableRunJobType),
            [RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Pending),
        };
        foreach (var (column, parent) in create.Parents)
        {
            entity[column] = parent;
        }

        entity[RunCorrelation] = create.CorrelationId;
        entity[RunIdempotencyKey] = create.IdempotencyKey;
        entity[RunState] = _codec.Serialize(create.State, create.RunId);
        if (create.HarnessKey is not null)
        {
            entity[RunHarnessKey] = create.HarnessKey;
        }

        if (create.InitiatedBy is { } user && user != Guid.Empty)
        {
            entity[RunInitiatedBy] = new EntityReference("systemuser", user);
        }

        var owner = await ownership.ResolveOwnerAsync(RecordOwnershipContext.ForChild(entity), ct).ConfigureAwait(false);
        if (!owner.IsOwned)
        {
            return new(DurableRunCreateOutcome.OwnerRefused, owner.RefusalCode);
        }

        entity["ownerid"] = new EntityReference("team", owner.OwningTeamId!.Value);
        owner.StampCreatorOn(entity);

        try
        {
            await _entities.CreateAsync(entity, ct).ConfigureAwait(false);
            return new(DurableRunCreateOutcome.Created);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A duplicate create (the caller retried) fails on the primary key: the run already exists. Anything else rethrows.
            if (await ExistingRunAsync(create.RunId, create.IsSameRun, ct).ConfigureAwait(false) is { } existing)
            {
                return existing;
            }

            throw;
        }
    }

    /// <summary>What a failed create of <paramref name="runId"/> comes to: the run is there already, or another row is; null when none is.</summary>
    protected async Task<DurableRunCreation?> ExistingRunAsync(Guid runId, Func<DurableRunRow<TState>, bool> isSameRun, CancellationToken ct) =>
        await ReadRunAsync(runId, ct).ConfigureAwait(false) is { } existing
            ? new(isSameRun(existing) ? DurableRunCreateOutcome.AlreadyExists : DurableRunCreateOutcome.AnotherRun)
            : null;

    /// <summary>Reads the run; null when it does not exist. A state column of another shape throws (the codec's exception).</summary>
    public virtual async Task<DurableRunRow<TState>?> ReadRunAsync(Guid runId, CancellationToken ct)
    {
        var row = await RetrieveOrNullAsync(runId, _runColumns, ct).ConfigureAwait(false);
        return row is null ? null : ToRow(row, _codec.Parse(row.GetAttributeValue<string>(RunState), row.Id));
    }

    /// <summary>
    /// True when <paramref name="run"/> carries a claim that <paramref name="owner"/> may not take over now: the refusal rule of
    /// <see cref="TryClaimAsync"/>, so a caller can tell a live claim from a row-version conflict (#3688).
    /// </summary>
    public bool IsClaimedByAnother(DurableRunRow<TState> run, string owner)
    {
        ArgumentNullException.ThrowIfNull(run);
        return run.State.Claim is { } held && !DurableRunClaims.CanTakeOver(held, owner, _time.GetUtcNow());
    }

    /// <summary>
    /// Takes the run's claim for <paramref name="owner"/> (step 0), conditional on <paramref name="run"/>'s row version. A held run that
    /// is delivered again is being worked on: its hold and attention text are cleared in the same write. Nothing is written unless the
    /// outcome is <see cref="DurableRunClaimOutcome.Claimed"/>.
    /// </summary>
    public virtual async Task<DurableRunClaimAttempt<TState>> TryClaimAsync(DurableRunRow<TState> run, string owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        var now = _time.GetUtcNow();
        if (run.State.Claim is { } held && !DurableRunClaims.CanTakeOver(held, owner, now))
        {
            return new(DurableRunClaimOutcome.ClaimedByAnother, null);
        }

        if (run.RowVersion is null)
        {
            // A conditional write needs the version it is conditional on: never claim unconditionally (fail closed).
            return new(DurableRunClaimOutcome.NoRowVersion, null);
        }

        var state = run.State;
        state.Claim = new DurableRunClaim(owner, now);
        var write = new Dictionary<string, object>();
        if (state.Held is not null)
        {
            // If the cause is still there, the delivery holds it again with fresh text.
            state.Held = null;
            write[RunErrorCode] = DBNull.Value;
            write[RunErrorMessage] = DBNull.Value;
        }

        write[RunState] = _codec.Serialize(state, run.RunId);
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, run.RunId, run.RowVersion, write, ct).ConfigureAwait(false);
            return new(DurableRunClaimOutcome.Claimed, state);
        }
        catch (DBConcurrencyException)
        {
            return new(DurableRunClaimOutcome.Changed, null);
        }
    }

    /// <summary>
    /// One fenced run write: re-read, refuse unless <paramref name="owner"/> still holds the claim, apply <paramref name="mutate"/> to the
    /// stored state, write the state and then <paramref name="fields"/> conditionally on the version just read. <paramref name="release"/>
    /// clears the claim in the same write (a delivery's last write); otherwise the claim's time is refreshed.
    /// </summary>
    /// <returns>The state as written, or <see cref="DurableRunFencedWrite{TState}.ClaimLost"/> (nothing was written).</returns>
    public virtual async Task<DurableRunFencedWrite<TState>> WriteFencedAsync(
        Guid runId,
        string owner,
        Action<TState>? mutate,
        IReadOnlyDictionary<string, object>? fields,
        bool release,
        CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (run is null || run.State.Claim?.Owner != owner || run.RowVersion is null)
            {
                return new(null);
            }

            var state = run.State;
            mutate?.Invoke(state);

            // Released in the last write; otherwise refreshed, so a takeover only happens after the holder fell silent.
            state.Claim = release ? null : new DurableRunClaim(owner, _time.GetUtcNow());

            var write = new Dictionary<string, object> { [RunState] = _codec.Serialize(state, runId) };
            if (fields is not null)
            {
                foreach (var (column, value) in fields)
                {
                    write[column] = value;
                }
            }

            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion, write, ct).ConfigureAwait(false);
                return new(state);
            }
            catch (DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
                // Another writer (an external completion) wrote in between; a takeover is caught by the claim check on the re-read.
            }
            catch (DBConcurrencyException)
            {
                return new(null);
            }
        }
    }

    /// <summary>
    /// The heartbeat (review F1): refreshes <paramref name="owner"/>'s claim time and nothing else, through the same fenced,
    /// row-version-conditional write as every other run write (<see cref="WriteFencedAsync"/>).
    /// </summary>
    /// <returns>False when the claim was lost (another delivery took the run over); nothing was written.</returns>
    public virtual async Task<bool> RefreshClaimAsync(Guid runId, string owner, CancellationToken ct) =>
        !(await WriteFencedAsync(runId, owner, mutate: null, fields: null, release: false, ct).ConfigureAwait(false)).ClaimLost;

    /// <summary>Clears this owner's claim, if it still holds it. Best effort: an unreleased claim expires after <see cref="DurableRunClaims.ClaimLease"/>.</summary>
    public virtual async Task ReleaseClaimAsync(Guid runId, string owner, CancellationToken ct)
    {
        var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
        if (run?.State.Claim?.Owner != owner || run.RowVersion is null)
        {
            return;
        }

        run.State.Claim = null;
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion,
                new Dictionary<string, object> { [RunState] = _codec.Serialize(run.State, run.RunId) }, ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            // Someone wrote since the read; the claim expires on its own.
        }
    }

    /// <summary>
    /// An external completion's write: records the result of the external step the run is awaiting (<paramref name="record"/> stores it in
    /// the state) and clears the wait, conditionally on the version read. The caller then continues the run. Never under a claim check:
    /// a completion does not claim, and a delivery's fenced write re-reads and keeps the result.
    /// </summary>
    /// <param name="expectedExecutionId">
    /// When set, the run's execution id must equal it AND belong to the step (<see cref="DurableRunDispatchRules{TState}.ExecutionBelongsToStep"/>),
    /// checked on the read the write is conditional on: a completion of an older dispatch never records against a newer one.
    /// </param>
    /// <param name="acceptUnrecordedExecution">
    /// True for a timeout that records a skip: a dispatch whose execution id was never recorded still applies, but only while the run's
    /// execution column is EMPTY and the dispatch is the step's current attempt. <paramref name="expectedExecutionId"/> is then required.
    /// </param>
    /// <returns>
    /// False (nothing written) when the run is gone, terminal, not awaiting <paramref name="step"/> as a DISPATCHED step, the step already
    /// has a result, or the execution id does not bind. A third concurrent change in a row throws <see cref="DBConcurrencyException"/>.
    /// </returns>
    public virtual async Task<bool> RecordExternalStepResultAsync(
        Guid runId,
        string step,
        Action<TState> record,
        DurableRunDispatchRules<TState> rules,
        CancellationToken ct,
        string? expectedExecutionId = null,
        bool acceptUnrecordedExecution = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(rules);
        for (var attempt = 1; ; attempt++)
        {
            var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (run is null || run.RowVersion is null || DurableRunClaims.IsTerminalStatus(run.Status))
            {
                return false;
            }

            var applies = acceptUnrecordedExecution && expectedExecutionId is not null
                ? AwaitsDispatch(run, step, expectedExecutionId, acceptUnrecordedExecution: true, rules)
                : run.State.Awaiting is { Dispatched: true } awaiting && awaiting.Step == step && !run.State.HasStepResult(step)
                    && (expectedExecutionId is null
                        || (run.EngineExecutionId == expectedExecutionId && rules.ExecutionBelongsToStep(run.State, step, expectedExecutionId)));
            if (!applies)
            {
                return false;
            }

            record(run.State);
            run.State.Awaiting = null;
            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion,
                    new Dictionary<string, object> { [RunState] = _codec.Serialize(run.State, run.RunId) }, ct).ConfigureAwait(false);
                return true;
            }
            catch (DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
            }
        }
    }

    /// <summary>
    /// Stops the run's wait on an external step without a result: the FENCE write. It clears the wait and the claim, holds the run with
    /// <paramref name="stop"/>'s stage, code and attention text, conditionally on the version read. Applies only while the run awaits
    /// <paramref name="step"/> as a dispatched step whose execution id is <paramref name="executionId"/> (or, with
    /// <paramref name="acceptUnrecordedExecution"/>, with no execution id recorded and the dispatch the step's current attempt), and is not
    /// already held. A run a live delivery holds is <see cref="DurableRunStopOutcome.Busy"/>, so this never writes under a delivery's
    /// claim. A fail's second half (the caller's own work, then <see cref="FailHeldRunAsync"/>) runs only after this returned
    /// <see cref="DurableRunStopOutcome.Held"/>, so the terminal status is written last.
    /// </summary>
    public virtual async Task<DurableRunStopResult<TState>> StopAwaitedStepAsync(
        Guid runId,
        string step,
        string executionId,
        bool acceptUnrecordedExecution,
        DurableRunStop stop,
        DurableRunDispatchRules<TState> rules,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        ArgumentException.ThrowIfNullOrWhiteSpace(executionId);
        ArgumentNullException.ThrowIfNull(stop);
        ArgumentNullException.ThrowIfNull(rules);
        for (var attempt = 1; ; attempt++)
        {
            var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (run is null || run.RowVersion is null || DurableRunClaims.IsTerminalStatus(run.Status) || run.State.Held is not null
                || !AwaitsDispatch(run, step, executionId, acceptUnrecordedExecution, rules))
            {
                return new(DurableRunStopOutcome.NotApplicable, null);
            }

            var now = _time.GetUtcNow();
            if (run.State.Claim is { } claim && now - claim.At < DurableRunClaims.ClaimLease)
            {
                return new(DurableRunStopOutcome.Busy, null);
            }

            run.State.Awaiting = null;
            run.State.Claim = null;
            run.State.Held = new DurableRunHold(stop.Stage, stop.Code, now);
            var fields = new Dictionary<string, object>
            {
                [RunCurrentStage] = stop.Stage,
                [RunErrorCode] = stop.Code,
                [RunErrorMessage] = stop.Message,
                [RunState] = _codec.Serialize(run.State, run.RunId),
            };
            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion, fields, ct).ConfigureAwait(false);
            }
            catch (DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
                // Changed since the read (a completion recorded, a claim taken): decide again on the new row. Nothing else was written.
                continue;
            }

            return new(DurableRunStopOutcome.Held, run);
        }
    }

    /// <summary>
    /// True when <paramref name="run"/> is held for a fail whose fence was written but whose second half did not complete: held with
    /// <paramref name="code"/> for the dispatch <paramref name="executionId"/>, awaiting nothing, not claimed, not terminal. The caller then
    /// finishes the fail (its own work, then <see cref="FailHeldRunAsync"/>).
    /// </summary>
    public static bool IsFencedForFail(DurableRunRow<TState>? run, string code, string executionId) =>
        run is not null && run.RowVersion is not null && !DurableRunClaims.IsTerminalStatus(run.Status) && run.State.Awaiting is null
        && run.State.Claim is null && run.State.Held?.Code == code && run.EngineExecutionId == executionId;

    /// <summary>
    /// The last write of a fail after its fence: ends the held run Failed (status, completed time, the hold cleared) conditionally on the
    /// version read, only while it is still held with <paramref name="code"/>, unclaimed and awaiting nothing. Anything else (a re-drive
    /// claimed it, a result was recorded, another hold) leaves the hold standing.
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <param name="code">The hold's code.</param>
    /// <param name="ct">The caller's cancellation.</param>
    /// <param name="endedAt">The completed time to write, for a caller that also passes it on; now when null.</param>
    public virtual async Task<DurableRunFailHeldOutcome> FailHeldRunAsync(
        Guid runId, string code, CancellationToken ct, DateTimeOffset? endedAt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        for (var attempt = 1; ; attempt++)
        {
            var held = await ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (held is null || held.RowVersion is null || DurableRunClaims.IsTerminalStatus(held.Status) || held.State.Claim is not null
                || held.State.Awaiting is not null || held.State.Held?.Code != code)
            {
                return DurableRunFailHeldOutcome.HoldStands;
            }

            held.State.Held = null;
            var terminal = new Dictionary<string, object>
            {
                [RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Failed),
                [RunCompleted] = (endedAt ?? _time.GetUtcNow()).UtcDateTime,
                [RunState] = _codec.Serialize(held.State, held.RunId),
            };
            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, held.RowVersion, terminal, ct).ConfigureAwait(false);
                return DurableRunFailHeldOutcome.Failed;
            }
            catch (DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
            }
        }
    }

    /// <summary>
    /// Records that a continuation was sent (<paramref name="marker"/> → <paramref name="key"/>), so a duplicate of what sent it sends
    /// nothing. Written AFTER the send (send-then-mark): a failure here costs one extra, harmless continuation on the duplicate, never a
    /// lost one. One marker, written once, on a run that is not terminal; a third concurrent change in a row throws.
    /// </summary>
    public virtual async Task MarkContinuationAsync(Guid runId, string marker, string key, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(marker);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        for (var attempt = 1; ; attempt++)
        {
            var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (run is null || run.RowVersion is null || DurableRunClaims.IsTerminalStatus(run.Status) || run.State.Markers.ContainsKey(marker))
            {
                return;
            }

            run.State.Markers[marker] = key;
            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, run.RowVersion,
                    new Dictionary<string, object> { [RunState] = _codec.Serialize(run.State, run.RunId) }, ct).ConfigureAwait(false);
                return;
            }
            catch (DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
            }
        }
    }

    /// <summary>
    /// The re-drive marker (FR-15 b): increments <c>sprk_redrivecount</c> (empty reads as 0) and stamps <c>sprk_lastredriveon</c>,
    /// conditional on the row version read, and BEFORE the run is re-driven, so a re-drive that then fails still shows that one was tried.
    /// A row that is not a durable run (job type 7), and a terminal run, are never marked; the checks are repeated on every re-read. Only
    /// those two columns are written, never the state, so a live delivery's claim is untouched.
    /// </summary>
    /// <param name="requireHeld">
    /// True for the run re-drive (#3353): the run must also be held, checked on every re-read; a state that cannot be read is not held.
    /// </param>
    public virtual async Task<DurableRunRedriveMark> RecordRedriveAsync(Guid runId, CancellationToken ct, bool requireHeld = false)
    {
        for (var attempt = 1; ; attempt++)
        {
            var row = await RetrieveOrNullAsync(runId, _redriveColumns, ct).ConfigureAwait(false);
            if (row is null || row.GetAttributeValue<OptionSetValue>(RunJobType)?.Value != DurableRunJobType)
            {
                return new(DurableRunRedriveOutcome.NotFound);
            }

            // Read as intake's admin view reads it: the state is parsed on every read, and an unreadable state is not held.
            var held = IsHeld(row);
            if (DurableRunClaims.IsTerminalStatus(row.GetAttributeValue<OptionSetValue>(RunStatus)?.Value))
            {
                return new(DurableRunRedriveOutcome.Terminal);
            }

            if (requireHeld && !held)
            {
                return new(DurableRunRedriveOutcome.NotHeld);
            }

            if (RowVersionOf(row) is not { } version)
            {
                // A conditional write needs the version it is conditional on: never mark unconditionally (fail closed).
                return new(DurableRunRedriveOutcome.Changed);
            }

            var next = (row.GetAttributeValue<int?>(RunRedriveCount) ?? 0) + 1;
            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, version,
                    new Dictionary<string, object>
                    {
                        [RunRedriveCount] = next,
                        [RunLastRedrive] = _time.GetUtcNow().UtcDateTime,
                    }, ct).ConfigureAwait(false);
                return new(DurableRunRedriveOutcome.Marked, next);
            }
            catch (DBConcurrencyException) when (attempt < MaxConcurrencyRetries)
            {
                // The live delivery or an external completion wrote in between: read again and decide again.
            }
            catch (DBConcurrencyException)
            {
                return new(DurableRunRedriveOutcome.Changed);
            }
        }
    }

    private bool IsHeld(Entity row)
    {
        try
        {
            return _codec.Parse(row.GetAttributeValue<string>(RunState), row.Id).Held is not null;
        }
        catch (System.Text.Json.JsonException)
        {
            return false; // unreadable: never taken as held
        }
    }

    /// <summary>
    /// The run awaits <paramref name="step"/> as a dispatched step whose execution id is <paramref name="executionId"/>; or, when
    /// <paramref name="acceptUnrecordedExecution"/>, awaits <paramref name="step"/> with no execution id recorded at all and the dispatch
    /// is the step's current attempt.
    /// </summary>
    private static bool AwaitsDispatch(
        DurableRunRow<TState> run, string step, string executionId, bool acceptUnrecordedExecution, DurableRunDispatchRules<TState> rules)
    {
        if (run.State.Awaiting is not { } awaiting || awaiting.Step != step || run.State.HasStepResult(step))
        {
            return false;
        }

        return rules.ExecutionBelongsToStep(run.State, step, executionId)
            && ((awaiting.Dispatched && run.EngineExecutionId == executionId)
                || (acceptUnrecordedExecution && string.IsNullOrEmpty(run.EngineExecutionId) && rules.IsCurrentAttempt(run.State, step, executionId)));
    }

    private DurableRunRow<TState> ToRow(Entity row, TState state)
    {
        var parents = new Dictionary<string, Guid?>(StringComparer.Ordinal);
        foreach (var column in _parentColumns)
        {
            parents[column] = row.GetAttributeValue<EntityReference>(column)?.Id;
        }

        return new DurableRunRow<TState>
        {
            RunId = row.Id,
            Parents = parents,
            JobType = row.GetAttributeValue<OptionSetValue>(RunJobType)?.Value,
            Status = row.GetAttributeValue<OptionSetValue>(RunStatus)?.Value,
            CurrentStage = row.GetAttributeValue<string>(RunCurrentStage),
            CorrelationId = row.GetAttributeValue<string>(RunCorrelation),
            HarnessKey = row.GetAttributeValue<string>(RunHarnessKey),
            EngineExecutionId = row.GetAttributeValue<string>(RunEngineExecution),
            State = state,
            RowVersion = RowVersionOf(row),
        };
    }

    private static string? RowVersionOf(Entity row) =>
        row.RowVersion ?? (row.Contains(RowVersionColumn) ? Convert.ToString(row[RowVersionColumn], CultureInfo.InvariantCulture) : null);

    private async Task<Entity?> RetrieveOrNullAsync(Guid id, string[] columns, CancellationToken ct)
    {
        try
        {
            return await _entities.RetrieveAsync(RunEntity, id, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    }
}
