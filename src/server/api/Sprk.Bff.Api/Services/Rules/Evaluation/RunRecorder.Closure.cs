using System.Globalization;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// Task 405b: a closure record as one close read it: the stored state, and the row version its own write is conditional on. Another close that changes
/// the record in between makes that write fail.
/// </summary>
internal sealed record ClosureRecord(RulesRunState State, string RowVersion)
{
    /// <summary>The close the record is of (<see cref="RunRecorder.ReadClosureAsync"/> returns no record without one).</summary>
    public RunClosure Closure => State.Closure!;

    /// <summary>Whether the close it is of was written.</summary>
    public bool IsCompleted => State.Status == RulesRunStatus.Completed;
}

/// <summary>
/// spaarke-rules-engine-r1 task 405b (uac-r2 ruling 1, 2026-12-22): THAT a renewal due or grace Task was closed by the closure route, by whom and on
/// which date, recorded where a person cannot write. The Task row says none of it for certain: its status, outcome, run id and provenance can all be
/// set natively. The record is one <c>sprk_processingjob</c> row of the rules run kind, written by this application only.
/// </summary>
/// <remarks>
/// <para>§11: <i>Existing</i> - the confirmation record (<see cref="BeginConfirmationAsync"/>), this recorder's run row and its integrity proof.
/// <i>Extension</i> - the same shape for a close: no table or column, one more optional member of <see cref="RulesRunState"/>. The confirmation record
/// itself names an intent and its plan, and is looked up by intent, so it cannot stand for a close. <i>Cost of doing nothing</i> - IP would be told a
/// period was paid on the strength of the Task's own columns.</para>
/// <para><b>Key.</b> The Task alone (<see cref="ClosurePassKey"/>), within its own source Action and engine right, which never change. So one Task has one
/// record whatever it is closed as; the closer, date and outcome are in the record, for a reader to compare.</para>
/// <para><b>Order.</b> Opened InProgress before the close. The close and the record's completion are ONE Dataverse transaction
/// (<see cref="ClosureCompletion"/>, sent by <c>EngineEventWriter.CloseAsync</c>), so a Completed record says the Task was closed with what it holds. While
/// it is open, that same write may replace the closer, date and outcome (uac-r2 item 2, 2026-12-22): an unfinished close never holds an open Task.
/// It is conditional on the version that close read, so of two closes one is written and the other writes nothing.</para>
/// </remarks>
public partial class RunRecorder
{
    /// <summary>The name prefix of a closure record; the Task id follows.</summary>
    internal const string ClosureNamePrefix = "Rules closure ";

    /// <summary>The pass key of a closure record: the Task, nothing else.</summary>
    internal static string ClosurePassKey(Guid taskId) => $"closure|{taskId:N}";

    /// <summary>
    /// The Task's record, opened with <paramref name="closure"/> when it has none. An existing one is returned as it is stored, whoever opened it and
    /// whatever its status: the caller decides what it may do with it. Called BEFORE the Task is written.
    /// </summary>
    /// <exception cref="RulesRunOwnerRefusedException">No owner resolved for the Action; nothing was written.</exception>
    /// <exception cref="RulesRunRefusedException">The row at the record's id is not this application's closure record of this Task. It is left as it is.</exception>
    internal virtual async Task<ClosureRecord> OpenClosureAsync(Guid actionEventId, Guid rightId, RunClosure closure, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(closure);
        if (await ReadClosureAsync(actionEventId, rightId, closure.TaskId, ct).ConfigureAwait(false) is { } existing)
            return existing;

        var passKey = ClosurePassKey(closure.TaskId);
        var runId = RunIdFor(actionEventId, rightId, passKey);
        var now = _time.GetUtcNow();
        var seed = new RulesRunState
        {
            RunId = runId,
            ActionEventId = actionEventId,
            RightId = rightId,
            PassKey = passKey,
            AsOf = RulesRunState.FormatDate(NodaTime.LocalDate.FromDateTime(now.UtcDateTime)),
            EvaluatedAt = RulesRunState.FormatInstant(NodaTime.Instant.FromDateTimeOffset(now)),
            Closure = closure,
        };

        await StartAsync(seed, runId.ToString("N"), ct).ConfigureAwait(false);

        // Read back for its row version. Another close may have opened it first: then this is theirs, as stored.
        return await ReadClosureAsync(actionEventId, rightId, closure.TaskId, ct).ConfigureAwait(false)
               ?? throw new InvalidOperationException($"The closure record {runId} was opened and cannot be read.");
    }

    /// <summary>
    /// The write that makes <paramref name="read"/> the Completed record of <paramref name="closure"/>, replacing the close it was opened for when that is
    /// another. It applies only while the row is at the version read. Not sent here: it belongs in the Task close's own transaction.
    /// </summary>
    /// <exception cref="ArgumentException">The record is Completed (it is never rewritten), or of another Task.</exception>
    internal virtual UpdateRequest ClosureCompletion(ClosureRecord read, RunClosure closure)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(closure);
        if (read.IsCompleted || read.Closure.TaskId != closure.TaskId)
            throw new ArgumentException("Only an open record of the same Task is completed with a close.", nameof(read));

        // A copy: what the caller read stays what was stored, whether or not the transaction is applied.
        var state = RulesRunState.TryParse(read.State.Serialize())!;
        state.Closure = closure;
        state.Status = RulesRunStatus.Completed;
        return (UpdateRequest)DataverseServiceClientImpl.BuildBulkUpdateTransaction(
            RunEntity, [(state.RunId, FinishFields(state))], [long.Parse(read.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture)]).Requests[0];
    }

    /// <summary>
    /// Whether <paramref name="write"/> has the shape <see cref="ClosureCompletion"/> gives it: an update of one run row that applies only at a named row
    /// version. Asked by the Task close's writer before it sends one beside its rows; this recorder stays the only type that knows the run table.
    /// </summary>
    internal static bool IsClosureCompletion(UpdateRequest write) =>
        write is { ConcurrencyBehavior: Microsoft.Xrm.Sdk.ConcurrencyBehavior.IfRowVersionMatches, Target: { } target }
        && string.Equals(target.LogicalName, RunEntity, StringComparison.Ordinal)
        && target.Id != Guid.Empty && !string.IsNullOrWhiteSpace(target.RowVersion);

    /// <summary>
    /// Completes an open record as it stands, for a Task that is already closed with exactly what the record holds (a repeat close). A Completed one is
    /// left as it is. <see cref="RunWriteOutcome.Written"/> only when this call completed it: on any other answer the stored record may be of another
    /// close, so the caller reads it again before it uses what the record says.
    /// </summary>
    internal virtual async Task<RunWriteOutcome> CompleteClosureAsync(ClosureRecord open, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(open);
        if (open.IsCompleted)
            return RunWriteOutcome.Superseded;

        var state = RulesRunState.TryParse(open.State.Serialize())!;
        state.Status = RulesRunStatus.Completed;
        return await FinishAsync(state, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The record of <paramref name="taskId"/>'s close, open or Completed, or null when there is none. It names that Task; the closer, date, outcome and
    /// member key are the caller's to compare. A fault is thrown.
    /// </summary>
    /// <exception cref="RulesRunRefusedException">The row at the record's id is not this application's closure record of this Task.</exception>
    internal virtual async Task<ClosureRecord?> ReadClosureAsync(Guid actionEventId, Guid rightId, Guid taskId, CancellationToken ct)
    {
        var passKey = ClosurePassKey(taskId);
        var runId = RunIdFor(actionEventId, rightId, passKey);
        if (await ReadAsync(runId, ct).ConfigureAwait(false) is not { } stored)
            return null;

        if (!IsTrustedRunOf(stored, actionEventId, rightId, passKey)
            || stored.State is not { Status: RulesRunStatus.InProgress or RulesRunStatus.Completed, Closure: { } closure } state
            || closure.TaskId != taskId)
        {
            throw new RulesRunRefusedException(runId, TamperedCode, "closure", markFailed: false);
        }

        return string.IsNullOrWhiteSpace(stored.RowVersion)
            ? throw new InvalidOperationException($"The closure record {runId} was read without a row version.")
            : new ClosureRecord(state, stored.RowVersion);
    }

    /// <summary>
    /// Task 405ad (slice 4): the records among <paramref name="tasks"/>' closes that are still open, each with its Task: the close was started and its record is not
    /// Completed. Each record is read by its own id (<see cref="ReadClosureAsync"/>), so a Task without one, or with a Completed one, is left out and nothing else is.
    /// The Tasks are the caller's: a renewal period's, of <paramref name="rightId"/>. A fault is thrown.
    /// </summary>
    /// <exception cref="RulesRunRefusedException">A record is not this application's closure record of its Task, or is of another member key than the Task's.</exception>
    /// <exception cref="InvalidOperationException">A Task names no source Action, so its record's id is not known.</exception>
    internal virtual async Task<IReadOnlyList<(VerifiedEngineRow Task, ClosureRecord Record)>> ReadOpenClosuresAsync(
        Guid rightId, IReadOnlyCollection<VerifiedEngineRow> tasks, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var open = new List<(VerifiedEngineRow, ClosureRecord)>();
        foreach (var task in tasks)
        {
            if (task.SourceActionId is not { } action || action == Guid.Empty)
                throw new InvalidOperationException($"Task {task.EventId} names no source Action, so its closure record cannot be looked up.");
            if (await ReadClosureAsync(action, rightId, task.EventId, ct).ConfigureAwait(false) is not { } record)
                continue;
            if (!string.Equals(record.Closure.MemberKey, task.MemberKey, StringComparison.Ordinal))
                throw new RulesRunRefusedException(record.State.RunId, TamperedCode, "closure_member", markFailed: false);
            if (!record.IsCompleted)
                open.Add((task, record));
        }

        return open;
    }
}
