using System.Data;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>A workflow run to start over documents.</summary>
/// <param name="WorkflowKey">The workflow (<see cref="DurableWorkflowDefinition.Key"/>).</param>
/// <param name="StartedBy">The <c>systemuser</c> who starts it, from the server's own resolution of the caller.</param>
/// <param name="DocumentIds">Every document the run covers: 1 to <see cref="DurableRunState.MaxDocuments"/>, none twice.</param>
/// <param name="IdempotencyKey">The caller's own key: the same person's same key names the same run. Never stored.</param>
/// <param name="CorrelationId">End-to-end correlation id: a GUID, with or without dashes.</param>
public sealed record DurableDocumentRunStart(
    string WorkflowKey, Guid StartedBy, IReadOnlyList<Guid> DocumentIds, string IdempotencyKey, string CorrelationId);

/// <summary>What <see cref="DurableRunStore.RecordExternalResultAsync"/> did with an external step's result. The default is "try again".</summary>
public enum DurableExternalResultOutcome
{
    /// <summary>The result is not stored and the run goes on waiting: bring the same result again later.</summary>
    TryAgain = 0,

    /// <summary>The result is stored and the wait is over (also when the same dispatch had stored one before): send the run's job.</summary>
    Stored = 1,

    /// <summary>The run does not wait for this dispatch, has ended, or its cancel was asked for: nothing was written.</summary>
    NotApplicable = 2,

    /// <summary>The result is not stored, the wait is over and the run is held with a <see cref="DurableRunCodes"/> code.</summary>
    Held = 3,

    /// <summary>
    /// The result is not stored, the wait is over and the run ended Failed with <see cref="DurableRunCodes.AccessRefused"/>, unless a delivery
    /// took it over first: then that delivery asks the same question before its next step.
    /// </summary>
    Refused = 4,
}

/// <summary>
/// The rows of the workflow runs (<c>sprk_processingjob</c>, job type 7, harness key <c>wf:{key}</c>): the runner core's row store over
/// <see cref="DurableRunState"/>, the one create of a run over documents, and the one entry of an external step's result.
/// </summary>
/// <remarks>
/// <para><b>Owner.</b> A run over documents is always owned by the Secure Record owner team. The ownership resolver is asked over all its
/// documents first; when it refuses or cannot be asked, nothing is written. The team it answers is not used.</para>
/// <para><b>Columns.</b> The documents and the starter are in the run's state only. The row names no document, no service request and no
/// person, and holds no result or payload.</para>
/// <para><b>External results</b> enter through <see cref="RecordExternalResultAsync"/> only, after the access check. The row store's own method
/// for them, <see cref="RecordExternalStepResultAsync"/>, answers no caller here.</para>
/// <para>§11: <i>Existing</i> - <see cref="DurableRunRowStore{TState}.TryCreateRunAsync"/> owns a run from the one record it is filed under, a
/// service request. <i>Extension</i> - its parents are lookups of the row, and a run over documents has none. <i>Cost of doing nothing</i> -
/// no run over documents can be started.</para>
/// </remarks>
public class DurableRunStore : DurableRunRowStore<DurableRunState>
{
    /// <summary>The lookup of a run that is filed under a service request; empty on every workflow run. Read, so such a row is told apart.</summary>
    internal const string RequestColumn = "sprk_servicerequest";

    private readonly IGenericEntityService _entities;
    private readonly TimeProvider _time;
    private readonly DurableRunAccessCheck _access;
    private readonly DurableRunRecorder? _recorder;

    /// <param name="entities">The Dataverse boundary every read and write goes through.</param>
    /// <param name="time">The clock of claims, holds and ends.</param>
    /// <param name="access">Asked before an external result is stored.</param>
    /// <param name="recorder">The run record's writer, or null where it is not registered: then no end is recorded.</param>
    public DurableRunStore(
        IGenericEntityService entities, TimeProvider time, DurableRunAccessCheck access, DurableRunRecorder? recorder = null)
        : base(entities, time, DurableRunState.Codec, [RequestColumn])
    {
        _entities = entities;
        _time = time;
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _recorder = recorder;
    }

    /// <summary>The run that <paramref name="start"/> names: its workflow, its starter and the starter's own key.</summary>
    public static Guid RunIdFor(DurableDocumentRunStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentException.ThrowIfNullOrWhiteSpace(start.IdempotencyKey);
        return DurableRunIds.For(start.WorkflowKey, $"{start.StartedBy:N}|{start.IdempotencyKey}");
    }

    /// <summary>
    /// Creates the run row, Pending, or says why not. Idempotent on <see cref="RunIdFor"/>: a row that is there already is reported, never
    /// written. In this order, each step only after the one before it: the start is valid; the documents are accepted; the owner team is
    /// one; the create.
    /// </summary>
    /// <returns>
    /// <see cref="DurableRunCreateOutcome.OwnerRefused"/> with <see cref="DurableRunCodes.StartInvalid"/>,
    /// <see cref="DurableRunCodes.DocumentsNotAccepted"/> or <see cref="DurableRunCodes.OwnerUnavailable"/>: nothing was written.
    /// </returns>
    public virtual async Task<DurableRunCreation> TryCreateDocumentRunAsync(
        DurableDocumentRunStart start, IRecordOwnershipResolver ownership, IConfiguration configuration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(configuration);
        if (start.StartedBy == Guid.Empty || !DurableRunState.AreAccepted(start.DocumentIds)
            || !RunArgumentNames.IsWellFormed(start.WorkflowKey) || string.IsNullOrWhiteSpace(start.IdempotencyKey)
            || !IsCorrelationId(start.CorrelationId))
        {
            return Refused(DurableRunCodes.StartInvalid);
        }

        if (!await AreDocumentsAcceptedAsync(start.DocumentIds, ownership, ct).ConfigureAwait(false))
        {
            return Refused(DurableRunCodes.DocumentsNotAccepted);
        }

        var runId = RunIdFor(start);
        var state = new DurableRunState(runId, start.StartedBy, start.DocumentIds);
        try
        {
            return await OpenDocumentRunRowAsync(runId, state, start, ProcessingJobType.IntakeRun, configuration, ct).ConfigureAwait(false)
                ? new(DurableRunCreateOutcome.Created)
                : Refused(DurableRunCodes.OwnerUnavailable);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (await ExistingRunAsync(runId, row => IsSameRun(row, start), ct).ConfigureAwait(false) is { } existing)
            {
                return existing;
            }

            throw;
        }
    }

    /// <summary>
    /// The one way a run gets the result of a step that ran outside it. In this order: the run waits for <paramref name="executionId"/> as
    /// <paramref name="step"/>; its stored state is sound; <paramref name="result"/> is a reference a run may store; the person who started the
    /// run may read every document of it now (<see cref="DurableRunAccessCheck"/>); the write. The caller sends the run's job after
    /// <see cref="DurableExternalResultOutcome.Stored"/>.
    /// </summary>
    /// <remarks>
    /// Every write is conditional on the row version just read, and only while the run still waits for the same dispatch, with no cancel asked
    /// for and the starter and documents the access question named. A stop or a fail goes through the row store's own writes
    /// (<see cref="DurableRunRowStore{TState}.StopAwaitedStepAsync"/>, <see cref="DurableRunRowStore{TState}.FailHeldRunAsync"/>); a fail whose
    /// second write did not happen is finished when the same result is brought again. Neither stops a run that a delivery holds or that is held
    /// for an administrator: try again. The value of a result that is not stored is in no answer, exception or log.
    /// </remarks>
    /// <param name="runId">The run.</param>
    /// <param name="step">The awaited step.</param>
    /// <param name="executionId">The id the step answered when it began to wait.</param>
    /// <param name="result">Where the result is.</param>
    /// <param name="ct">The caller's cancellation.</param>
    public virtual async Task<DurableExternalResultOutcome> RecordExternalResultAsync(
        Guid runId, string step, string executionId, StepResultReference result, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        ArgumentException.ThrowIfNullOrWhiteSpace(executionId);
        ArgumentNullException.ThrowIfNull(result);
        try
        {
            var run = await ReadRunAsync(runId, ct).ConfigureAwait(false);
            if (run is null || !IsWorkflowRun(run) || DurableRunClaims.IsTerminalStatus(run.Status))
            {
                return DurableExternalResultOutcome.NotApplicable;
            }

            if (IsFencedForFail(run, DurableRunCodes.AccessRefused, executionId))
            {
                return await EndRefusedAsync(run, ct).ConfigureAwait(false);
            }

            var state = run.State;
            if (state.CancelRequestedOn is not null)
            {
                return DurableExternalResultOutcome.NotApplicable;
            }

            if (state.Awaiting is { Dispatched: false } starting && starting.Step == step)
            {
                return DurableExternalResultOutcome.TryAgain; // the step is being started: its wait is not stored yet
            }

            if (run.EngineExecutionId == executionId && state.IsCompleted(step))
            {
                return DurableExternalResultOutcome.Stored;
            }

            if (run.EngineExecutionId != executionId || state.Awaiting?.Step != step)
            {
                return DurableExternalResultOutcome.NotApplicable;
            }

            // Asked on every read a write is conditional on.
            var sameRun = new DurableRunDispatchRules<DurableRunState>(
                (now, _, _) => now.CancelRequestedOn is null && now.StartedBy == state.StartedBy && now.DocumentIds.SequenceEqual(state.DocumentIds),
                (_, _, _) => false);
            if (!state.IsSound)
            {
                return await StopWaitAsync(run, step, executionId, DurableRunCodes.StateNotSound, sameRun, ct).ConfigureAwait(false);
            }

            if (!DurableRunResultPointer.Accepts(runId, step, result, state.DocumentIds))
            {
                return await StopWaitAsync(run, step, executionId, DurableRunCodes.ResultNotAccepted, sameRun, ct).ConfigureAwait(false);
            }

            switch (await _access.CheckAsync(runId, state.StartedBy, state.DocumentIds, ct).ConfigureAwait(false))
            {
                case DurableRunAccess.Allowed:
                    return await base.RecordExternalStepResultAsync(
                        runId, step, now => now.RecordResult(step, result), sameRun, ct, executionId).ConfigureAwait(false)
                        ? DurableExternalResultOutcome.Stored
                        : DurableExternalResultOutcome.NotApplicable;
                case DurableRunAccess.Refused:
                    return await StopWaitAsync(run, step, executionId, DurableRunCodes.AccessRefused, sameRun, ct).ConfigureAwait(false);
                default:
                    return DurableExternalResultOutcome.TryAgain;
            }
        }
        catch (DBConcurrencyException)
        {
            // The row was written between the read and the write every time.
            return DurableExternalResultOutcome.TryAgain;
        }
    }

    /// <summary>Not for a workflow run: its external results enter through <see cref="RecordExternalResultAsync"/>.</summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override Task<bool> RecordExternalStepResultAsync(
        Guid runId,
        string step,
        Action<DurableRunState> record,
        DurableRunDispatchRules<DurableRunState> rules,
        CancellationToken ct,
        string? expectedExecutionId = null,
        bool acceptUnrecordedExecution = false) =>
        throw new NotSupportedException($"A workflow run takes an external result through {nameof(RecordExternalResultAsync)}.");

    /// <summary>The run's id, its step and the code; nothing else.</summary>
    internal static string AttentionText(Guid runId, string stage, string code) => $"Workflow run {runId:D} stopped at {stage} ({code}).";

    /// <summary>The end of run <paramref name="runId"/> as its record gets it.</summary>
    internal static DurableRunEnd EndOf(Guid runId, DurableRunState state, PlaybookRunState end, string? code, DateTimeOffset endedAt) => new()
    {
        RunId = runId,
        TriggerSource = PlaybookRunTriggerSource.Person,
        State = end,
        CompletedAt = endedAt,
        ErrorCode = code,
        StartedAt = endedAt, // used only for a record that does not exist, and none is made here
        Regarding = new PlaybookRunRegarding(RunOnBehalfOfResolver.DocumentEntity, state.DocumentIds[0]),
        SubjectDocumentIds = state.DocumentIds,
        OnlyWhenRecorded = true,
    };

    /// <summary>The row is a workflow's run: of job type 7, with no service request and a readable state.</summary>
    internal static bool IsWorkflowRun(DurableRunRow<DurableRunState> run) =>
        run.JobType == DurableRunJobType && run.Parent(RequestColumn) is null && !run.State.IsUnreadable;

    private static bool IsCorrelationId(string? correlationId) =>
        (Guid.TryParseExact(correlationId, "D", out var id) || Guid.TryParseExact(correlationId, "N", out id)) && id != Guid.Empty;

    /// <summary>Ends the wait without a result: the run is held with <paramref name="code"/>, and then ended when the code is a refusal.</summary>
    private async Task<DurableExternalResultOutcome> StopWaitAsync(
        DurableRunRow<DurableRunState> run, string step, string executionId, string code, DurableRunDispatchRules<DurableRunState> sameRun,
        CancellationToken ct)
    {
        if (run.State.Held is not null)
        {
            return DurableExternalResultOutcome.TryAgain;
        }

        var stop = new DurableRunStop(step, code, AttentionText(run.RunId, step, code));
        var stopped = await StopAwaitedStepAsync(run.RunId, step, executionId, acceptUnrecordedExecution: false, stop, sameRun, ct).ConfigureAwait(false);
        return stopped.Outcome switch
        {
            DurableRunStopOutcome.Held when code == DurableRunCodes.AccessRefused => await EndRefusedAsync(run, ct).ConfigureAwait(false),
            DurableRunStopOutcome.Held => DurableExternalResultOutcome.Held,
            DurableRunStopOutcome.Busy => DurableExternalResultOutcome.TryAgain,
            _ => DurableExternalResultOutcome.NotApplicable,
        };
    }

    /// <summary>The second half of a refusal: the held run ends Failed. Its record follows, only when this call ended the run.</summary>
    private async Task<DurableExternalResultOutcome> EndRefusedAsync(DurableRunRow<DurableRunState> run, CancellationToken ct)
    {
        var endedAt = _time.GetUtcNow();
        if (await FailHeldRunAsync(run.RunId, DurableRunCodes.AccessRefused, ct, endedAt).ConfigureAwait(false) == DurableRunFailHeldOutcome.Failed
            && _recorder is not null)
        {
            await _recorder.RecordEndAsync(EndOf(run.RunId, run.State, PlaybookRunState.Failed, DurableRunCodes.AccessRefused, endedAt)).ConfigureAwait(false);
        }

        return DurableExternalResultOutcome.Refused;
    }

    private static DurableRunCreation Refused(string code) => new(DurableRunCreateOutcome.OwnerRefused, code);

    /// <summary>Whether the ownership resolver answers an owner for a row filed under every one of <paramref name="documentIds"/>.</summary>
    private static async Task<bool> AreDocumentsAcceptedAsync(
        IReadOnlyList<Guid> documentIds, IRecordOwnershipResolver ownership, CancellationToken ct)
    {
        try
        {
            var parents = documentIds.Select(id => (RecordOwnershipParent?)new RecordOwnershipParent(RunOnBehalfOfResolver.DocumentEntity, id));
            return (await ownership.ResolveOwnerAsync(RecordOwnershipContext.ForParents(parents), ct).ConfigureAwait(false)).IsOwned;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>The run's row, owned by the Secure Record owner team. False, and nothing written, when there is not exactly one such team.</summary>
    private async Task<bool> OpenDocumentRunRowAsync(
        Guid runId, DurableRunState state, DurableDocumentRunStart start, ProcessingJobType jobType, IConfiguration configuration, CancellationToken ct)
    {
        var (teamId, _) = await SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync(_entities, configuration, ct).ConfigureAwait(false);
        if (teamId is not { } ownerTeamId || ownerTeamId == Guid.Empty)
            return false;

        var harnessKey = DurableRunIds.HarnessKeyFor(start.WorkflowKey);
        var row = new Entity(RunEntity, runId)
        {
            [RunJobType] = new OptionSetValue((int)jobType),
            ["ownerid"] = new EntityReference("team", ownerTeamId),
            [RunName] = $"{harnessKey} {runId:D}",
            [RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Pending),
            [RunCorrelation] = start.CorrelationId,
            [RunIdempotencyKey] = runId.ToString("N"),
            [RunHarnessKey] = harnessKey,
            [RunState] = DurableRunState.Codec.Serialize(state, runId),
        };

        // a row of the application's own store, created before the work it records
        await _entities.CreateAsync(row, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>The row is the run <paramref name="start"/> means: its workflow, its starter and its whole document list.</summary>
    private static bool IsSameRun(DurableRunRow<DurableRunState> row, DurableDocumentRunStart start) =>
        row.JobType == DurableRunJobType
        && row.Parent(RequestColumn) is null
        && row.HarnessKey == DurableRunIds.HarnessKeyFor(start.WorkflowKey)
        && !row.State.IsUnreadable
        && row.State.StartedBy == start.StartedBy
        && row.State.DocumentIds.SequenceEqual(start.DocumentIds);
}
