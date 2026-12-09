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

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>What <see cref="RunRecorder.StartAsync"/> found or made.</summary>
/// <param name="RunId">The run's id.</param>
/// <param name="Created">True when this call wrote the row; false when the run already existed (a retry, a re-delivery or a re-drive).</param>
/// <param name="State">The state to work from: the stored one for an existing run (its as-of and instant are the first delivery's), the seed for a new one.</param>
/// <param name="PriorStatus">The status the row held when this call found it (<see cref="RulesRunStatus.InProgress"/> for a new row).</param>
public sealed record RunStart(Guid RunId, bool Created, RulesRunState State, RulesRunStatus PriorStatus);

/// <summary>A run row as stored: its status, its parsed result document (null when the stored text is not a rules run document) and its row version (the guard of every later write).</summary>
public sealed record StoredRun(RulesRunStatus Status, RulesRunState? State, string? RowVersion = null);

/// <summary>What a guarded write of the run row did.</summary>
public enum RunWriteOutcome
{
    /// <summary>The row was updated.</summary>
    Written,

    /// <summary>Another delivery already took the run past this write (it is complete, or no longer open); nothing was written.</summary>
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
/// <para><b>Columns used, none overloaded.</b> <c>sprk_name</c> (ids only), <c>sprk_jobtype</c> (8), <c>sprk_status</c>, <c>sprk_starteddate</c>,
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
/// <para>§11: <i>Existing</i> - <c>IntakeRunStore</c> writes intake runs (job type 7) with a request lookup and a stage machine;
/// <c>IProcessingJobService</c> maps Office saves. <i>Extension</i> - neither can hold a rules run (no request, no stages, one JSON
/// result), and the Office service must not see these rows; the table is reused, not a new one. <i>Cost of doing nothing</i> - a retried
/// evaluation would have no run to find, so a duplicate delivery would evaluate and execute twice with nothing recorded.</para>
/// </remarks>
public class RunRecorder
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

    /// <summary>The characters <c>sprk_correlationid</c> holds.</summary>
    private const int CorrelationMaxLength = 36;

    private const string VersionNumberColumn = "versionnumber";

    /// <summary>How many times a guarded write re-reads and retries when another delivery changed the row between its read and its write.</summary>
    private const int ConflictAttempts = 3;

    private static readonly string[] ReadColumns = [JobTypeColumn, StatusColumn, ResultColumn, VersionNumberColumn];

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
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"rules-run|{actionEventId:N}|{rightId:N}|{passKey}"));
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
    public virtual async Task<RunStart> StartAsync(RulesRunState seed, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(seed);
        var runId = seed.RunId;

        var existing = await ReadAsync(runId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return await ResumeAsync(runId, existing, seed, ct).ConfigureAwait(false);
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

        var now = _time.GetUtcNow().UtcDateTime;
        seed.Status = RulesRunStatus.InProgress;
        var row = new Entity(RunEntity, runId)
        {
            [NameColumn] = $"Rules evaluation {runId:N}",
            [JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation),
            [StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.InProgress),
            [StartedColumn] = now,
            [CorrelationColumn] = correlationId.Length > CorrelationMaxLength ? correlationId[..CorrelationMaxLength] : correlationId,
            [IdempotencyColumn] = KeyFor(runId),
            [PayloadColumn] = PayloadOf(seed),
            [ResultColumn] = seed.Serialize(),
        };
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

            return await ResumeAsync(runId, raced, seed, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes the run's final state: the terminal status last, with the result document. <see cref="RulesRunStatus.Failed"/> is a
    /// failed pipeline status; the other terminal statuses are Completed (the coarse <c>sprk_status</c> does not tell them apart; the
    /// result's <see cref="RulesRunState.Status"/> does). <b>Guarded:</b> the update is conditional on the row version just read, and a run
    /// another delivery already completed is never overwritten (<see cref="RunWriteOutcome.Superseded"/>: nothing written, the caller does
    /// nothing more for the run).
    /// </summary>
    public virtual async Task<RunWriteOutcome> FinishAsync(RulesRunState state, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Status == RulesRunStatus.InProgress)
        {
            throw new ArgumentException("A finished run is Completed, CompletedWithDiagnostics or Failed.", nameof(state));
        }

        var failed = state.Status == RulesRunStatus.Failed;
        return await WriteGuardedAsync(
            state.RunId,
            stored => !IsComplete(stored.Status),
            () => new Dictionary<string, object>
            {
                [ResultColumn] = state.Serialize(),
                [ProgressColumn] = failed ? 0 : 100,
                [CompletedColumn] = _time.GetUtcNow().UtcDateTime,
                [ErrorCodeColumn] = state.ErrorCode is { } code ? code : DBNull.Value,
                [StatusColumn] = new OptionSetValue((int)(failed ? ProcessingJobStatus.Failed : ProcessingJobStatus.Completed)),
            },
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves <paramref name="state"/> and <paramref name="errorCode"/> on the still-open run when this delivery did not finish: the run stays
    /// InProgress (nothing terminal is written) and a later delivery takes it up. The code is stable text, never a message built from content.
    /// Guarded like <see cref="FinishAsync"/>: only an open (InProgress) row is written, never a run another delivery completed or failed.
    /// </summary>
    public virtual async Task<RunWriteOutcome> NoteAttemptFailureAsync(RulesRunState state, string errorCode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.ErrorCode = errorCode;
        return await WriteGuardedAsync(
            state.RunId,
            stored => stored.Status == RulesRunStatus.InProgress,
            () => new Dictionary<string, object>
            {
                [ResultColumn] = state.Serialize(),
                [ErrorCodeColumn] = errorCode,
            },
            ct).ConfigureAwait(false);
    }

    /// <summary>True when the run ended with a plan recorded (Completed or CompletedWithDiagnostics): the one state no later write may change.</summary>
    internal static bool IsComplete(RulesRunStatus status) => status is RulesRunStatus.Completed or RulesRunStatus.CompletedWithDiagnostics;

    /// <summary>
    /// Reads the run, asks <paramref name="mayWrite"/> of what is stored, and updates it conditional on the row version that was read
    /// (<c>UpdateIfRowVersionMatchesAsync</c>, as task 305's <c>EngineEventWriter</c> does). A version mismatch (another delivery wrote between
    /// the read and the write) re-reads and asks again, up to <see cref="ConflictAttempts"/> times; a refusal is
    /// <see cref="RunWriteOutcome.Superseded"/>.
    /// </summary>
    private async Task<RunWriteOutcome> WriteGuardedAsync(
        Guid runId, Func<StoredRun, bool> mayWrite, Func<Dictionary<string, object>> fields, CancellationToken ct)
    {
        for (var attempt = 0; attempt < ConflictAttempts; attempt++)
        {
            var stored = await ReadAsync(runId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Rules run {runId} no longer exists.");
            if (!mayWrite(stored))
            {
                _logger.LogInformation(RulesEvaluationEvents.RunSuperseded,
                    "[RULES-EVAL] run {RunId} is already {Status}; this delivery's write was not applied.", runId, stored.Status);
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

        if (row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value != (int)ProcessingJobType.RulesEvaluation)
        {
            throw new InvalidOperationException($"Row {runId} exists in {RunEntity} but is not a rules run.");
        }

        var state = RulesRunState.TryParse(row.GetAttributeValue<string>(ResultColumn));
        var status = state?.Status ?? StatusOfRow(row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value);
        var version = row.RowVersion
            ?? (row.GetAttributeValue<long?>(VersionNumberColumn) is { } number ? number.ToString(CultureInfo.InvariantCulture) : null);
        return new StoredRun(status, state, version);
    }

    private async Task<RunStart> ResumeAsync(Guid runId, StoredRun existing, RulesRunState seed, CancellationToken ct)
    {
        for (var attempt = 0; attempt < ConflictAttempts; attempt++)
        {
            var (status, stored, version) = existing;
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
