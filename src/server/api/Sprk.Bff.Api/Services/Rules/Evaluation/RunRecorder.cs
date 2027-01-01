using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Data;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>What <see cref="RunRecorder.StartAsync"/> found or made.</summary>
/// <param name="RunId">The run's id.</param>
/// <param name="Created">True when this call wrote the row; false when the run already existed (a retry, a re-delivery or a re-drive).</param>
/// <param name="State">The state to work from: the stored one for an existing run (its as-of and instant are the first delivery's), the seed for a new one.</param>
/// <param name="PriorStatus">The status the row held when this call found it (<see cref="RulesRunStatus.InProgress"/> for a new row).</param>
public sealed record RunStart(Guid RunId, bool Created, RulesRunState State, RulesRunStatus PriorStatus);

/// <summary>Who wrote a run row, as its system columns say (uac-r2 access review F1). Only <see cref="Intact"/> is trusted.</summary>
public enum RunIntegrity
{
    /// <summary>The creator or last modifier could not be read: not trusted (fail closed).</summary>
    Unverified,

    /// <summary>Created and last modified by this application's own Dataverse identity, never on behalf of anyone.</summary>
    Intact,

    /// <summary>Created by another identity (or on its behalf): the row is not this application's run.</summary>
    ForeignCreated,

    /// <summary>Created by this application, then modified by another identity (or on its behalf).</summary>
    ForeignModified,
}

/// <summary>
/// A run row as stored: its status, its parsed result document (null when the stored text is not a rules run document), its row version (the
/// guard of every later write), who wrote it, and (task 412) when it was last written (<c>modifiedon</c>, set by Dataverse on every write; null
/// when the read did not return it).
/// </summary>
public sealed record StoredRun(RulesRunStatus Status, RulesRunState? State, string? RowVersion = null, RunIntegrity Integrity = RunIntegrity.Unverified, DateTime? ModifiedOn = null)
{
    /// <summary>True only when this application alone created and modified the row.</summary>
    public bool IsIntact => Integrity == RunIntegrity.Intact;

    /// <summary>True when this application marked the run tampered (<see cref="RunRecorder.TamperedCode"/>): it is never taken up again.</summary>
    public bool IsMarkedTampered => Status == RulesRunStatus.Failed && string.Equals(State?.ErrorCode, RunRecorder.TamperedCode, StringComparison.Ordinal);
}

/// <summary>A rules run row found by <see cref="RunRecorder.FindRunsOfActionAsync"/>: its row id and what it holds, judged on its own stamps.</summary>
public sealed record FoundRun(Guid RowId, StoredRun Run);

/// <summary>
/// The stored run cannot be trusted or disagrees with the job (uac-r2 access review F1). <see cref="MarkFailed"/>: the row is not this
/// application's work (a foreign writer, or a state no delivery of this run could have written), so the job writes it Failed with
/// <see cref="Code"/>; otherwise the row is left as it is (it is already marked, or it is a genuine run another job's payload disagrees with).
/// </summary>
public sealed class RulesRunRefusedException(Guid runId, string code, string reason, bool markFailed)
    : InvalidOperationException($"Rules run {runId} refused ({code}, {reason}).")
{
    /// <summary>The run.</summary>
    public Guid RunId { get; } = runId;

    /// <summary>The stable code (<see cref="RunRecorder.TamperedCode"/> or <see cref="RunRecorder.PayloadConflictCode"/>).</summary>
    public string Code { get; } = code;

    /// <summary>A short fixed word for the log (never content).</summary>
    public string Reason { get; } = reason;

    /// <summary>True when the job must write the run Failed with <see cref="Code"/>.</summary>
    public bool MarkFailed { get; } = markFailed;
}

/// <summary>What a guarded write of the run row did.</summary>
public enum RunWriteOutcome
{
    /// <summary>The row was updated.</summary>
    Written,

    /// <summary>
    /// Another delivery already took the run past this write (it is complete, or no longer open, or (#4382) another delivery began executing
    /// it); nothing was written.
    /// </summary>
    Superseded,
}

/// <summary>The run's owner could not be resolved (the resolver refused); no row was written.</summary>
public sealed class RulesRunOwnerRefusedException(Guid runId, string refusalCode)
    : InvalidOperationException($"Rules run {runId}: no owner team resolved ({refusalCode}); the run was not created.")
{
    /// <summary>The run.</summary>
    public Guid RunId { get; } = runId;

    /// <summary>The resolver's stable refusal code (<see cref="RecordOwnerRefusal"/>).</summary>
    public string RefusalCode { get; } = refusalCode;
}

/// <summary>
/// The rules run record (spaarke-rules-engine-r1 task 401, FR-17, ADR-017): one <c>sprk_processingjob</c> row of job type
/// <see cref="ProcessingJobType.RulesEvaluation"/> per evaluation of one Action. The one writer of that row (ADR-002: the BFF write
/// path; no plugin, no client path). The row's id is deterministic (<see cref="RunIdFor"/>), so a retried job finds its own run and never
/// makes a second one.
/// </summary>
/// <remarks>
/// <para><b>Columns used, none overloaded.</b> <c>sprk_name</c> (ids only), <c>sprk_jobtype</c> (9), <c>sprk_status</c>, <c>sprk_starteddate</c>,
/// <c>sprk_completeddate</c>, <c>sprk_progress</c>, <c>sprk_correlationid</c>, <c>sprk_idempotencykey</c>, <c>sprk_errorcode</c>,
/// <c>sprk_payload</c> (the ids the job carried) and <c>sprk_result</c> (the run's own JSON document, <see cref="RulesRunState"/>: release,
/// settings version, plan hash and plan, diagnostics, execution). The run records no initiator: the actor is the rules engine, never a
/// person, so it writes no <c>sprk_initiatedby</c> and no person stamp (uac-r2 engine identity conditions).</para>
/// <para><b>Owner.</b> The run is a content row of its source Action (<c>sprk_event</c>): it is owned through <see cref="IRecordOwnershipResolver"/>
/// with <see cref="RecordOwnershipContext.ContentOf"/>, asked at write time and never cached across runs: the Action's team when it is
/// team-owned (the Secure Record team when its record is secure), the teams of the records it is filed under when it kept a user or
/// application owner but is filed, and the creator (the application) only while the Action is an unfiled row (uac-r2 absent-record rule 2).
/// A run row has no lookup to its Action, so it cannot be asked through <c>ForChild</c> or <c>ForRow</c>. A refusal writes nothing
/// (<see cref="RulesRunOwnerRefusedException"/>).</para>
/// <para><b>Terminal status last.</b> The row is created InProgress; the terminal status and the result are one final update. A row left
/// InProgress or Failed by an earlier delivery is taken up again by <see cref="StartAsync"/> (same row, same id); a Completed row is
/// returned as it is and the handler does nothing more.</para>
/// <para><b>The row is not trusted (uac-r2 access review F1).</b> The owning team can create, write, delete and share run rows directly in
/// Dataverse, and the run id is predictable. So every read records who wrote the row (<see cref="RunIntegrity"/>: <c>createdby</c> and
/// <c>modifiedby</c> against this application's own identity, <see cref="IGenericEntityService.GetCurrentIdentityIdAsync"/>, and no
/// on-behalf-of writer). A run is taken up (<see cref="StartAsync"/>) only when the row is intact and its identity (run id, Action, right,
/// pass key) is the job's and, when the job names one, its as-of is the job's (<see cref="Verify"/>); every guarded write refuses a row that
/// is not intact. A refused row is written Failed <see cref="TamperedCode"/> (<see cref="MarkTamperedAsync"/>) and is never taken up or
/// completed again. A deleted row is re-created by the next delivery (the run id is deterministic): a new evaluation, never a pass.</para>
/// <para>§11: <i>Existing</i> - <c>IntakeRunStore</c> writes intake runs (job type 7) with a request lookup and a stage machine;
/// <c>IProcessingJobService</c> maps Office saves. <i>Extension</i> - neither can hold a rules run (no request, no stages, one JSON
/// result), and the Office service must not see these rows; the table is reused, not a new one. <i>Cost of doing nothing</i> - a retried
/// evaluation would have no run to find, so a duplicate delivery would evaluate and execute twice with nothing recorded.</para>
/// </remarks>
public partial class RunRecorder
{
    internal const string RunEntity = "sprk_processingjob";
    internal const string ActionEntity = "sprk_event";

    internal const string NameColumn = "sprk_name";
    internal const string JobTypeColumn = "sprk_jobtype";
    internal const string StatusColumn = "sprk_status";
    internal const string StartedColumn = "sprk_starteddate";
    internal const string CompletedColumn = "sprk_completeddate";
    internal const string ProgressColumn = "sprk_progress";
    internal const string CorrelationColumn = "sprk_correlationid";
    internal const string IdempotencyColumn = "sprk_idempotencykey";
    internal const string ErrorCodeColumn = "sprk_errorcode";
    internal const string ErrorMessageColumn = "sprk_errormessage";
    internal const string PayloadColumn = "sprk_payload";
    internal const string ResultColumn = "sprk_result";
    internal const string CreatedByColumn = "createdby";
    internal const string ModifiedByColumn = "modifiedby";
    internal const string CreatedOnBehalfByColumn = "createdonbehalfby";
    internal const string ModifiedOnBehalfByColumn = "modifiedonbehalfby";

    /// <summary>When the row was last written (Dataverse sets it on every write): task 412 reads it to tell a live InProgress run from a stale one.</summary>
    internal const string ModifiedOnColumn = "modifiedon";

    /// <summary>The run row is not this application's work (a foreign creator or modifier, or a state no delivery wrote): the run is Failed and never completed.</summary>
    public const string TamperedCode = "rules.run.tampered";

    /// <summary>The run row is genuine but the job names another as-of date: this delivery is refused and the row is left as it is.</summary>
    public const string PayloadConflictCode = "rules.run.payload_conflict";

    /// <summary>
    /// #4382 (uac-r2 pass 1 K-1): an intact run row whose stored result does not read as a run, met by a write that must read it (whether
    /// execution began there cannot be known): the write is not applied (Superseded) and this code is logged at Warning, ids only.
    /// </summary>
    public const string StateUnreadableCode = "rules.run.state_unreadable";

    /// <summary>The characters <c>sprk_correlationid</c> holds.</summary>
    private const int CorrelationMaxLength = 36;

    internal const string VersionNumberColumn = "versionnumber";

    /// <summary>How many times a guarded write re-reads and retries when another delivery changed the row between its read and its write.</summary>
    private const int ConflictAttempts = 3;

    /// <summary>
    /// The most run rows <see cref="FindRunsOfActionAsync"/> reads for one Action. One right gives one run per pass (its id is derived), so
    /// more means rows no delivery wrote; the query asks for one more, so a caller can tell "more than this" and refuse.
    /// </summary>
    internal const int MaxRunsOfAction = 50;

    private static readonly string[] ReadColumns =
        [JobTypeColumn, StatusColumn, ResultColumn, VersionNumberColumn, CreatedByColumn, ModifiedByColumn, CreatedOnBehalfByColumn, ModifiedOnBehalfByColumn, ModifiedOnColumn];

    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _owners;
    private readonly TimeProvider _time;
    private readonly ILogger<RunRecorder> _logger;

    /// <summary>Creates the recorder.</summary>
    public RunRecorder(IGenericEntityService entities, IRecordOwnershipResolver owners, TimeProvider time, ILogger<RunRecorder> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _owners = owners ?? throw new ArgumentNullException(nameof(owners));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The deterministic run id of one pass over one Action of one right: the same three values always name the same run (a name-based
    /// Guid, version 5 layout). A retry of a job, a duplicate delivery of it and a re-drive from the dead-letter queue all find the same row.
    /// </summary>
    public static Guid RunIdFor(Guid actionEventId, Guid rightId, string passKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(passKey);
        return NameBasedId($"rules-run|{actionEventId:N}|{rightId:N}|{passKey}");
    }

    /// <summary>The id a text names: the same text always gives the same id (a name-based Guid, version 5 layout).</summary>
    internal static Guid NameBasedId(string name)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    /// <summary>The idempotency key (<c>sprk_idempotencykey</c>, 64 characters at most) of a run: derived from its id, so it holds no pass key text.</summary>
    public static string KeyFor(Guid runId) => $"rules-run-{runId:N}";

    /// <summary>
    /// Finds the run or creates it. A new row is InProgress, owned through the resolver over the Action, and holds <paramref name="seed"/>.
    /// An existing row is reused: a Failed one goes back to InProgress (a retry or a re-drive), an InProgress or Completed one is left as
    /// it is; the returned <see cref="RunStart.State"/> is the stored one, so the as-of and instant of the first delivery stand.
    /// </summary>
    /// <exception cref="RulesRunOwnerRefusedException">No owner resolved for the Action; nothing was written.</exception>
    /// <exception cref="InvalidOperationException">A row with the run's id exists and is not a rules run.</exception>
    /// <exception cref="RulesRunRefusedException">The existing row is not trusted or disagrees with <paramref name="seed"/> (<see cref="Verify"/>).</exception>
    public virtual Task<RunStart> StartAsync(RulesRunState seed, string correlationId, CancellationToken ct) =>
        StartAsync(seed, correlationId, asOfFromJob: false, ct);

    /// <summary>
    /// <see cref="StartAsync(RulesRunState, string, CancellationToken)"/>, where <paramref name="asOfFromJob"/> says the seed's as-of came
    /// from the job (the payload named one), so an existing run must hold that same as-of.
    /// </summary>
    public virtual async Task<RunStart> StartAsync(RulesRunState seed, string correlationId, bool asOfFromJob, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(seed);
        var runId = seed.RunId;

        var existing = await ReadAsync(runId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return await ResumeAsync(runId, existing, seed, asOfFromJob, ct).ConfigureAwait(false);
        }

        var owner = await _owners.ResolveOwnerAsync(
            RecordOwnershipContext.ContentOf(ActionEntity, seed.ActionEventId), ct).ConfigureAwait(false);
        if (owner.IsRefused)
        {
            _logger.LogWarning(RulesEvaluationEvents.RunOwnerRefused,
                "Rules run {RunId} not created: no owner resolved for Action {ActionEventId} ({ReasonCode}).",
                runId, seed.ActionEventId, owner.RefusalCode);
            throw new RulesRunOwnerRefusedException(runId, owner.RefusalCode ?? RecordOwnerRefusal.NoOwnerSource);
        }

        var row = new Entity(RunEntity, runId) { [JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation) };
        FillNewRow(row, seed, seed.Confirmation is { } confirmation ? ConfirmationNamePrefix + confirmation.IntentId
            : seed.Closure is { } closure ? $"{ClosureNamePrefix}{closure.TaskId:N}"
            : $"Rules evaluation {runId:N}", correlationId);
        if (owner.IsOwned)
        {
            row["ownerid"] = new EntityReference("team", owner.OwningTeamId!.Value);
        }

        try
        {
            await _entities.CreateAsync(row, ct).ConfigureAwait(false);
            return new RunStart(runId, Created: true, seed, RulesRunStatus.InProgress);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A duplicate create (another delivery of the same job created it first) fails on the primary key: the run exists, so use it.
            var raced = await ReadAsync(runId, ct).ConfigureAwait(false);
            if (raced is null)
            {
                throw;
            }

            return await ResumeAsync(runId, raced, seed, asOfFromJob, ct).ConfigureAwait(false);
        }
    }

    /// <summary>What a new, open row of this recorder holds, named <paramref name="name"/>, but for its job type and its owner: every create names those itself.</summary>
    private void FillNewRow(Entity row, RulesRunState seed, string name, string correlationId)
    {
        seed.Status = RulesRunStatus.InProgress;
        row[NameColumn] = name;
        row[StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.InProgress);
        row[StartedColumn] = _time.GetUtcNow().UtcDateTime;
        row[CorrelationColumn] = correlationId.Length > CorrelationMaxLength ? correlationId[..CorrelationMaxLength] : correlationId;
        row[IdempotencyColumn] = KeyFor(seed.RunId);
        row[PayloadColumn] = PayloadOf(seed);
        row[ResultColumn] = seed.Serialize();
    }

    /// <summary>
    /// Writes the run's final state: the terminal status last, with the result document. <see cref="RulesRunStatus.Failed"/> is a
    /// failed pipeline status; the other terminal statuses are Completed (the coarse <c>sprk_status</c> does not tell them apart; the
    /// result's <see cref="RulesRunState.Status"/> does). <b>Guarded:</b> the update is conditional on the row version just read, and a run
    /// another delivery already completed is never overwritten (<see cref="RunWriteOutcome.Superseded"/>: nothing written, the caller does
    /// nothing more for the run). Nor is a run whose execution began, unless <paramref name="state"/> carries that same begun plan
    /// (<see cref="MayOverwriteBegunRun"/>, #4382).
    /// </summary>
    public virtual async Task<RunWriteOutcome> FinishAsync(RulesRunState state, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Status == RulesRunStatus.InProgress)
        {
            throw new ArgumentException("A finished run is Completed, CompletedWithDiagnostics or Failed.", nameof(state));
        }

        await EngineSealRefusals.CountAsync(state, _logger, ct).ConfigureAwait(false);
        return await WriteGuardedAsync(
            state.RunId,
            stored => !IsComplete(stored.Status) && MayOverwriteBegunRun(stored.State!, state),
            () => FinishFields(state),
            trustedOnly: true,
            readsState: true,
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the run Failed with <see cref="TamperedCode"/> (uac-r2 access review F1), whatever the row holds: the status a foreign writer
    /// set (Completed included) is overwritten, and the result is <paramref name="seed"/> (built from the job's payload), never the stored
    /// state. Conditional on the row version read, like every write. A marked run is never taken up again (<see cref="Verify"/>).
    /// </summary>
    public virtual async Task<RunWriteOutcome> MarkTamperedAsync(RulesRunState seed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(seed);
        seed.ResetForAttempt();
        seed.Status = RulesRunStatus.Failed;
        seed.ErrorCode = TamperedCode;
        return await WriteGuardedAsync(seed.RunId, _ => true, () => FinishFields(seed), trustedOnly: false, readsState: false, ct).ConfigureAwait(false);
    }

    private Dictionary<string, object> FinishFields(RulesRunState state)
    {
        var failed = state.Status == RulesRunStatus.Failed;
        return new Dictionary<string, object>
        {
            [ResultColumn] = state.Serialize(),
            [ProgressColumn] = failed ? 0 : 100,
            [CompletedColumn] = _time.GetUtcNow().UtcDateTime,
            [ErrorCodeColumn] = state.ErrorCode is { } code ? code : DBNull.Value,
            [StatusColumn] = new OptionSetValue((int)(failed ? ProcessingJobStatus.Failed : ProcessingJobStatus.Completed)),
        };
    }

    /// <summary>
    /// Saves <paramref name="state"/> and <paramref name="errorCode"/> on the still-open run when this delivery did not finish: the run stays
    /// InProgress (nothing terminal is written) and a later delivery takes it up. The code is stable text, never a message built from content.
    /// Guarded like <see cref="FinishAsync"/>: only an open (InProgress) row is written, never a run another delivery completed or failed,
    /// and never a run whose execution began unless <paramref name="state"/> carries that same begun plan (<see cref="MayOverwriteBegunRun"/>,
    /// #4382): a delivery that read the run before another one began executing it never erases that delivery's plan and execution state.
    /// </summary>
    public virtual async Task<RunWriteOutcome> NoteAttemptFailureAsync(RulesRunState state, string errorCode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.ErrorCode = errorCode;
        await EngineSealRefusals.CountAsync(state, _logger, ct).ConfigureAwait(false);
        return await WriteGuardedAsync(
            state.RunId,
            stored => stored.Status == RulesRunStatus.InProgress && MayOverwriteBegunRun(stored.State!, state),
            () => new Dictionary<string, object>
            {
                [ResultColumn] = state.Serialize(),
                [ErrorCodeColumn] = errorCode,
            },
            trustedOnly: true,
            readsState: true,
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves <paramref name="state"/> on the still-open run just before its plan goes to the executor: the plan, its hash, the release, the
    /// settings version and the execution-started marker. A later delivery of the run then executes this plan, never a re-evaluated one
    /// (the executor's claims are keyed on the plan's intent ids). Guarded like <see cref="NoteAttemptFailureAsync"/>: only an open
    /// (InProgress) row is written; a run another delivery completed or failed is <see cref="RunWriteOutcome.Superseded"/> and the caller
    /// does not execute. The caller checks first that the plan fits the row (<see cref="RulesRunState.Serialize"/> drops a plan that does not).
    /// </summary>
    /// <remarks>
    /// <b>One execution start per run (#4382).</b> The stored row decides, read under the same row-version guard as the write: a run whose
    /// stored state shows execution began (<see cref="ExecutionBegan"/>) is <see cref="RunWriteOutcome.Superseded"/>, so a second live delivery
    /// that evaluated before the first one wrote its marker never overwrites the first one's plan and never executes. The one exception is
    /// <paramref name="resumesStoredPlan"/>: a delivery that took the run up after execution began and resumes the stored plan itself (the job's
    /// redelivery after a crash or a failed execution) is written only while the stored plan hash is still the one
    /// it resumes. A stored state that does not read as a run (no execution can be ruled out) is Superseded: fail closed, nothing written,
    /// logged at Warning with <see cref="StateUnreadableCode"/>.
    /// </remarks>
    /// <param name="state">The run state to store, with the plan and the execution-started marker.</param>
    /// <param name="resumesStoredPlan">True only when <paramref name="state"/> was taken up from a run whose execution had begun and its plan is that stored plan.</param>
    /// <param name="ct">The cancellation token.</param>
    public virtual async Task<RunWriteOutcome> NoteExecutionStartedAsync(RulesRunState state, bool resumesStoredPlan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        await EngineSealRefusals.CountAsync(state, _logger, ct).ConfigureAwait(false);
        return await WriteGuardedAsync(
            state.RunId,
            stored => stored.Status == RulesRunStatus.InProgress && MayStartExecution(stored.State!, state, resumesStoredPlan),
            () => new Dictionary<string, object> { [ResultColumn] = state.Serialize() },
            trustedOnly: true,
            readsState: true,
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// #4382: true when the stored state allows <paramref name="state"/>'s execution start: execution has not begun on the stored run, or this
    /// delivery resumes the very plan stored there.
    /// </summary>
    private static bool MayStartExecution(RulesRunState stored, RulesRunState state, bool resumesStoredPlan) =>
        !ExecutionBegan(stored)
        || (resumesStoredPlan && stored.PlanHash is { } storedHash && string.Equals(storedHash, state.PlanHash, StringComparison.Ordinal));

    /// <summary>
    /// #4382 (uac-r2 pass 1 F1): true when <paramref name="state"/> may replace the stored state of a run: execution has not begun there, or
    /// <paramref name="state"/> is that begun run's own (execution began in it too, with the stored plan hash: the executing delivery's own
    /// writes, a resume's, a run failed with its stored state). A delivery that read the run before another one began executing it (its
    /// state reset, nothing executed, or nothing to execute) is refused, so it never erases the plan, hash and execution state of the run.
    /// </summary>
    internal static bool MayOverwriteBegunRun(RulesRunState stored, RulesRunState state) =>
        !ExecutionBegan(stored)
        || (ExecutionBegan(state) && string.Equals(state.PlanHash, stored.PlanHash, StringComparison.Ordinal));

    /// <summary>
    /// True when a delivery of the run began executing its plan: the execution-started marker, or any stored execution result but
    /// "nothing to execute" (<see cref="EvaluateActionJobHandler.NothingToExecute"/>) and "skipped" (task 405a, Q-IP-4043:
    /// <see cref="EvaluateActionJobHandler.SkippedExecution"/>, a Closed right, nothing evaluated). Effects may exist, so the run's plan is fixed.
    /// </summary>
    internal static bool ExecutionBegan(RulesRunState state) =>
        state.Execution is { State: var executionState }
        && !string.Equals(executionState, EvaluateActionJobHandler.NothingToExecute, StringComparison.Ordinal)
        && !string.Equals(executionState, EvaluateActionJobHandler.SkippedExecution, StringComparison.Ordinal);

    /// <summary>True when the run ended with a plan recorded (Completed or CompletedWithDiagnostics): the one state no later write may change.</summary>
    internal static bool IsComplete(RulesRunStatus status) => status is RulesRunStatus.Completed or RulesRunStatus.CompletedWithDiagnostics;

    /// <summary>
    /// Reads the run, asks <paramref name="mayWrite"/> of what is stored, and updates it conditional on the row version that was read
    /// (<c>UpdateIfRowVersionMatchesAsync</c>, as task 305's <c>EngineEventWriter</c> does). A version mismatch (another delivery wrote between
    /// the read and the write) re-reads and asks again, up to <see cref="ConflictAttempts"/> times; a refusal is
    /// <see cref="RunWriteOutcome.Superseded"/>. <paramref name="trustedOnly"/>: a row that is not intact, or that this application marked
    /// tampered, is refused (<see cref="RulesRunRefusedException"/>) before <paramref name="mayWrite"/> is asked, so a status a foreign writer
    /// set never decides a write and a marked run is never completed. <paramref name="readsState"/>: <paramref name="mayWrite"/> reads the
    /// stored state (never null when it is asked); a stored result that does not read as a run is Superseded, logged at Warning with
    /// <see cref="StateUnreadableCode"/> (fail closed: whether execution began there cannot be known).
    /// </summary>
    private async Task<RunWriteOutcome> WriteGuardedAsync(
        Guid runId, Func<StoredRun, bool> mayWrite, Func<Dictionary<string, object>> fields, bool trustedOnly, bool readsState, CancellationToken ct)
    {
        for (var attempt = 0; attempt < ConflictAttempts; attempt++)
        {
            var stored = await ReadAsync(runId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Rules run {runId} no longer exists.");
            if (trustedOnly)
            {
                EnsureWritable(runId, stored);
            }

            if (readsState && stored.State is null)
            {
                _logger.LogWarning(RulesEvaluationEvents.RunStateUnreadable,
                    "[RULES-EVAL] run {RunId}: its stored state does not read as a run ({Code}); this delivery's write was not applied.", runId, StateUnreadableCode);
                return RunWriteOutcome.Superseded;
            }

            if (!mayWrite(stored))
            {
                _logger.LogInformation(RulesEvaluationEvents.RunSuperseded,
                    "[RULES-EVAL] run {RunId} ({Status}) does not take this delivery's write (completed, failed, or executing under another delivery); it was not applied.",
                    runId, stored.Status);
                return RunWriteOutcome.Superseded;
            }

            if (string.IsNullOrWhiteSpace(stored.RowVersion))
            {
                throw new InvalidOperationException($"Rules run {runId} was read without a row version; the write is refused.");
            }

            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, stored.RowVersion, fields(), ct).ConfigureAwait(false);
                return RunWriteOutcome.Written;
            }
            catch (DBConcurrencyException)
            {
                // Another delivery wrote the row between our read and write: read it again and decide on what is there now.
            }
        }

        throw new InvalidOperationException($"Rules run {runId} kept changing under this delivery; the write was not applied.");
    }

    /// <summary>The run's stored state and status; null when there is no such row. A row of another job type is a fault, not a run.</summary>
    /// <exception cref="InvalidOperationException">A row with this id exists and is not a rules run.</exception>
    /// <exception cref="RulesRunRefusedException">A row with this id is not a rules run and was not written by this application alone (left as it is).</exception>
    public virtual async Task<StoredRun?> ReadAsync(Guid runId, CancellationToken ct)
    {
        Entity row;
        try
        {
            row = await _entities.RetrieveAsync(RunEntity, runId, ReadColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }

        var integrity = IntegrityOf(row, await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false));
        if (row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value != (int)ProcessingJobType.RulesEvaluation)
        {
            // A person's row (or edit) at the run's id is tampering, not a fault a retry can clear; it is not ours to write either.
            throw integrity == RunIntegrity.Intact
                ? new InvalidOperationException($"Row {runId} exists in {RunEntity} but is not a rules run.")
                : new RulesRunRefusedException(runId, TamperedCode, "job_type", markFailed: false);
        }

        return StoredOf(row, integrity);
    }

    /// <summary>
    /// The rules run rows whose payload names <paramref name="actionEventId"/>, every pass (task 413a-4; uac-r2 2026-12-12 ruling (b)). A run
    /// row has no lookup to its Action, so it is found by the payload's first member, the Action id (<see cref="PayloadOf"/>), with a
    /// begins-with condition (no leading wildcard). The payload is text, so a row found here is only a candidate: each comes with its own
    /// integrity, and a reader trusts only what <see cref="IsTrustedRunOf"/> accepts. At most <see cref="MaxRunsOfAction"/> + 1 rows. Reads only.
    /// </summary>
    public virtual async Task<IReadOnlyList<FoundRun>> FindRunsOfActionAsync(Guid actionEventId, CancellationToken ct)
    {
        if (actionEventId == Guid.Empty)
            return [];

        var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(RunEntity)
        {
            ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet(ReadColumns),
            TopCount = MaxRunsOfAction + 1,
        };
        query.Criteria.AddCondition(JobTypeColumn, Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, (int)ProcessingJobType.RulesEvaluation);
        query.Criteria.AddCondition(PayloadColumn, Microsoft.Xrm.Sdk.Query.ConditionOperator.BeginsWith, PayloadPrefixOf(actionEventId));
        var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        return rows.Entities.Select(row => new FoundRun(row.Id, StoredOf(row, IntegrityOf(row, app)))).ToList();
    }

    /// <summary>
    /// The run rows at <paramref name="runIds"/>, in one query by their primary key (task 405o); an id without a row is not in the answer. Each is judged on its own stamps, and none is left
    /// out for them: the caller asks <see cref="IsTrustedRunOf"/>. A fault, and no answer, are thrown. Reads only.
    /// </summary>
    /// <remarks>
    /// Component justification (CLAUDE.md section 11). (1) Existing: <see cref="ReadAsync"/>, one run by its id, and <see cref="FindRunsOfActionAsync"/>, the runs of an Action by their
    /// payloads. (2) Extension: the first throws for a row that is not trusted and asks one id, the second does not find a row whose payload names another Action. (3) Cost of doing nothing:
    /// the nine attempts of a check pass take nine reads, and one that is not trusted is not counted.
    /// </remarks>
    internal async Task<IReadOnlyList<FoundRun>> ReadRunsAsync(IReadOnlyCollection<Guid> runIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runIds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(runIds.Count, MaxRunsOfAction, nameof(runIds));
        if (runIds.Count == 0)
            return [];

        var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(RunEntity) { ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet(ReadColumns), TopCount = runIds.Count };
        query.Criteria.AddCondition(RunIdColumn, Microsoft.Xrm.Sdk.Query.ConditionOperator.In, [.. runIds.Cast<object>()]);
        var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The read of the runs answered no result.");
        var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        return [.. rows.Entities.Select(row => new FoundRun(row.Id, StoredOf(row, IntegrityOf(row, app))))];
    }

    /// <summary>
    /// Which of <paramref name="actionIds"/> have a run row with the status Failed (task 405l): the rows are found by their payloads, as <see cref="FindRunsOfActionAsync"/> finds
    /// them, <see cref="ActionsPerRunQuery"/> Actions in one query. A row found here proves nothing: the caller asks the runs of the Action themselves. A fault, no answer, and more
    /// rows than those Actions can have are thrown. Reads only.
    /// </summary>
    /// <remarks>
    /// Component justification (CLAUDE.md section 11). (1) Existing: <see cref="FindRunsOfActionAsync"/>, which reads whole runs of one Action, and
    /// <see cref="IsEvaluationRunningAsync"/>, the same query for a run in progress. (2) Extension: the first asks one Action, the second answers yes or no. (3) Cost of doing nothing:
    /// every right of the daily check has all its runs read, each day.
    /// </remarks>
    internal async Task<IReadOnlySet<Guid>> FindActionsWithFailedRunAsync(IReadOnlyCollection<Guid> actionIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actionIds);
        var failed = new HashSet<Guid>();
        foreach (var some in actionIds.Where(a => a != Guid.Empty).Distinct().Order().Chunk(ActionsPerRunQuery))
        {
            var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(RunEntity)
            {
                ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet(PayloadColumn),
                TopCount = (some.Length * MaxRunsOfAction) + 1,
            };
            query.Criteria.AddCondition(JobTypeColumn, Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, (int)ProcessingJobType.RulesEvaluation);
            query.Criteria.AddCondition(StatusColumn, Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, (int)ProcessingJobStatus.Failed);
            var ofAny = query.Criteria.AddFilter(Microsoft.Xrm.Sdk.Query.LogicalOperator.Or);
            foreach (var actionId in some)
                ofAny.AddCondition(PayloadColumn, Microsoft.Xrm.Sdk.Query.ConditionOperator.BeginsWith, PayloadPrefixOf(actionId));
            var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                       ?? throw new InvalidOperationException("The read of the failed runs answered no result.");
            if (rows.Entities.Count >= query.TopCount)
                throw new InvalidOperationException("The Actions have more failed runs than one read gives.");
            var payloads = rows.Entities.Select(r => r.GetAttributeValue<string>(PayloadColumn) ?? string.Empty).ToList();
            failed.UnionWith(some.Where(a => payloads.Exists(p => p.StartsWith(PayloadPrefixOf(a), StringComparison.OrdinalIgnoreCase))));
        }

        return failed;
    }

    /// <summary>How every payload <see cref="PayloadOf"/> writes for <paramref name="actionEventId"/> begins.</summary>
    internal static string PayloadPrefixOf(Guid actionEventId) =>
        $"{{\"actionEventId\":\"{actionEventId.ToString("D", CultureInfo.InvariantCulture)}\"";

    private static StoredRun StoredOf(Entity row, RunIntegrity integrity)
    {
        var state = RulesRunState.TryParse(row.GetAttributeValue<string>(ResultColumn));
        var status = state?.Status ?? StatusOfRow(row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value);
        var version = row.RowVersion
            ?? (row.GetAttributeValue<long?>(VersionNumberColumn) is { } number ? number.ToString(CultureInfo.InvariantCulture) : null);
        return new StoredRun(status, state, version, integrity, row.GetAttributeValue<DateTime?>(ModifiedOnColumn));
    }

    /// <summary>Who wrote <paramref name="row"/>, against <paramref name="app"/> (this application's own systemuser). Fail closed.</summary>
    internal static RunIntegrity IntegrityOf(Entity row, Guid app)
    {
        var createdBy = row.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id;
        var modifiedBy = row.GetAttributeValue<EntityReference>(ModifiedByColumn)?.Id;
        if (app == Guid.Empty || createdBy is not { } creator || creator == Guid.Empty || modifiedBy is not { } modifier || modifier == Guid.Empty)
        {
            return RunIntegrity.Unverified;
        }

        if (creator != app || row.GetAttributeValue<EntityReference>(CreatedOnBehalfByColumn) is not null)
        {
            return RunIntegrity.ForeignCreated;
        }

        return modifier != app || row.GetAttributeValue<EntityReference>(ModifiedOnBehalfByColumn) is not null
            ? RunIntegrity.ForeignModified
            : RunIntegrity.Intact;
    }

    /// <summary>
    /// Task 405a (uac-r2 ruling on modifiedby): whether this application created <paramref name="row"/>, never on anyone's behalf. The last
    /// modifier is not read: this is for engine claim holders, which people legitimately edit (<c>EngineEventCreator.HolderOf</c>). Run rows keep
    /// <see cref="IntegrityOf"/>. Fail closed: an unknown application or an unreadable creator is false.
    /// </summary>
    internal static bool CreatedByApp(Entity row, Guid app) =>
        app != Guid.Empty
        && row.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id == app
        && row.GetAttributeValue<EntityReference>(CreatedOnBehalfByColumn) is null;

    /// <summary>
    /// Refuses a stored run this delivery may not take up (uac-r2 access review F1). Not intact, unreadable, an identity (run id, Action,
    /// right, pass key) other than <paramref name="expected"/>'s, or an as-of or instant that does not parse: <see cref="TamperedCode"/>, and
    /// the row is to be marked. Already marked tampered: <see cref="TamperedCode"/>, left as it is. A genuine run whose as-of differs from the
    /// one the job names (<paramref name="asOfFromJob"/>): <see cref="PayloadConflictCode"/>, left as it is.
    /// </summary>
    /// <exception cref="RulesRunRefusedException">The run is refused.</exception>
    internal static void Verify(Guid runId, StoredRun stored, RulesRunState expected, bool asOfFromJob)
    {
        EnsureWritable(runId, stored);
        if (stored.State is not { } state)
        {
            throw new RulesRunRefusedException(runId, TamperedCode, "unreadable", markFailed: true);
        }

        if (!IsIdentityOf(state, runId, expected.ActionEventId, expected.RightId, expected.PassKey))
        {
            throw new RulesRunRefusedException(runId, TamperedCode, "identity", markFailed: true);
        }

        if (state.AsOf is not { } asOf || !NodaTime.Text.LocalDatePattern.Iso.Parse(asOf).Success
            || state.EvaluatedAt is not { } at || !NodaTime.Text.InstantPattern.ExtendedIso.Parse(at).Success)
        {
            throw new RulesRunRefusedException(runId, TamperedCode, "instant", markFailed: true);
        }

        if (asOfFromJob && !string.Equals(asOf, expected.AsOf, StringComparison.Ordinal))
        {
            throw new RulesRunRefusedException(runId, PayloadConflictCode, "as_of", markFailed: false);
        }
    }

    /// <summary>Refuses a row that is not intact (to be marked) or that is already marked tampered (left as it is).</summary>
    /// <exception cref="RulesRunRefusedException">The run is refused.</exception>
    internal static void EnsureWritable(Guid runId, StoredRun stored)
    {
        if (!stored.IsIntact)
        {
            throw new RulesRunRefusedException(runId, TamperedCode, stored.Integrity.ToString(), markFailed: true);
        }

        if (stored.IsMarkedTampered)
        {
            throw new RulesRunRefusedException(runId, TamperedCode, "marked", markFailed: false);
        }
    }

    /// <summary>
    /// True when <paramref name="stored"/> is intact, not marked tampered, and is the run of this Action, right and pass key: the only run a
    /// reader may take a status from (<c>UndoService</c>).
    /// </summary>
    internal static bool IsTrustedRunOf(StoredRun stored, Guid actionEventId, Guid rightId, string passKey) =>
        stored.IsIntact && !stored.IsMarkedTampered && stored.State is { } state
        && IsIdentityOf(state, RunIdFor(actionEventId, rightId, passKey), actionEventId, rightId, passKey);

    private static bool IsIdentityOf(RulesRunState state, Guid runId, Guid actionEventId, Guid rightId, string passKey) =>
        state.RunId == runId && state.ActionEventId == actionEventId && state.RightId == rightId
        && string.Equals(state.PassKey, passKey, StringComparison.Ordinal);

    private async Task<RunStart> ResumeAsync(Guid runId, StoredRun existing, RulesRunState seed, bool asOfFromJob, CancellationToken ct)
    {
        for (var attempt = 0; attempt < ConflictAttempts; attempt++)
        {
            // The stored state is used only when this application wrote it and it is this job's run (uac-r2 access review F1).
            Verify(runId, existing, seed, asOfFromJob);
            var (status, stored, version, _, _) = existing;
            if (status != RulesRunStatus.Failed)
            {
                return new RunStart(runId, Created: false, stored ?? seed, status);
            }

            // A re-delivery after a final failure, or a re-drive from the dead-letter queue: the same row goes back to work. The update is
            // conditional on the version read, so a delivery that completed the run in between is not turned back into an open one.
            if (string.IsNullOrWhiteSpace(version))
            {
                throw new InvalidOperationException($"Rules run {runId} was read without a row version; the write is refused.");
            }

            var state = stored ?? seed;
            state.Status = RulesRunStatus.InProgress;
            state.ErrorCode = null;
            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(RunEntity, runId, version, new Dictionary<string, object>
                {
                    [StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.InProgress),
                    [ResultColumn] = state.Serialize(),
                    [ErrorCodeColumn] = DBNull.Value,
                    [CompletedColumn] = DBNull.Value,
                }, ct).ConfigureAwait(false);
                return new RunStart(runId, Created: false, state, RulesRunStatus.Failed);
            }
            catch (DBConcurrencyException)
            {
                existing = await ReadAsync(runId, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"Rules run {runId} no longer exists.");
            }
        }

        throw new InvalidOperationException($"Rules run {runId} kept changing under this delivery; it was not taken up.");
    }
    private static string PayloadOf(RulesRunState seed) =>
        JsonSerializer.Serialize(new
        {
            actionEventId = seed.ActionEventId.ToString("D", CultureInfo.InvariantCulture),
            rightId = seed.RightId.ToString("D", CultureInfo.InvariantCulture),
            familyId = seed.FamilyId?.ToString("D", CultureInfo.InvariantCulture),
            passKey = seed.PassKey,
        });

    private static RulesRunStatus StatusOfRow(int? status) => status switch
    {
        (int)ProcessingJobStatus.Completed => RulesRunStatus.Completed,
        (int)ProcessingJobStatus.Failed or (int)ProcessingJobStatus.Cancelled => RulesRunStatus.Failed,
        _ => RulesRunStatus.InProgress,
    };
}
