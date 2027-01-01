using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>What <see cref="ClosureService.FinishCloseAsync"/> did with one close.</summary>
internal enum CloseFinishState
{
    /// <summary>Not known, or a part was not available: the same close may be tried again. The default on purpose.</summary>
    Again = 0,

    /// <summary>The completion Action of the close is recorded (<see cref="CloseFinishResult.ActionId"/>). Whether its evaluation was submitted by this call: <see cref="CloseFinishResult.Submitted"/>.</summary>
    Finished,

    /// <summary>Nothing is recorded by this close any more (<see cref="CloseFinishResult.Code"/>).</summary>
    Stopped,
}

/// <summary>The answer: ids and codes only. <paramref name="Listed"/>: a docketing administrator has to look at the Task; only with <see cref="CloseFinishState.Stopped"/>.</summary>
internal sealed record CloseFinishResult(CloseFinishState State, string? Code = null, bool Listed = false)
{
    /// <summary>The completion Action; only with <see cref="CloseFinishState.Finished"/>.</summary>
    internal Guid? ActionId { get; init; }

    /// <summary>
    /// Whether this call submitted the Action's evaluation. False with <see cref="CloseFinishState.Finished"/>: the Action was there and is not resumed (another recorder has it, or a person changed
    /// it), so nothing says here that it was evaluated.
    /// </summary>
    internal bool Submitted { get; init; }
}

/// <summary>Why a stored close is not finished: the stable codes of <see cref="CloseFinishResult.Code"/>, beside the ones the recorder refuses with.</summary>
internal static class CloseFinishCodes
{
    /// <summary>The Task is not there.</summary>
    internal const string TaskGone = "task_gone";

    /// <summary>The Task is open again.</summary>
    internal const string TaskOpen = "task_open";

    /// <summary>The Task has another close now.</summary>
    internal const string OtherClose = "other_close";

    /// <summary>The Task's marks of the close do not belong together, so it is not used as proof of one.</summary>
    internal const string MarksApart = "marks_apart";

    /// <summary>The Task names another source Action.</summary>
    internal const string ActionChanged = "action_changed";

    /// <summary>The Task, its Action and the close are not about the same right any more.</summary>
    internal const string RightChanged = "right_changed";

    /// <summary>The Task or its Action cannot be verified.</summary>
    internal const string NotVerified = "not_verified";

    /// <summary>A Task of a renewal period or a notice: its own way finishes it, never this one.</summary>
    internal const string NotOrdinary = "not_ordinary";

    /// <summary>The close records no Action in the release that applies now. Listed when Tasks were left out at the close: it recorded one then.</summary>
    internal const string NothingToRecord = "nothing_to_record";

    /// <summary>It was tried <see cref="TaskCloseFinisher.MaxTries"/> times.</summary>
    internal const string TriesSpent = "tries_spent";

    // ── Task 405as: a close that is found by its Task (TaskRowCloseSource) ──

    /// <summary>Its completion Action has its evaluation run: nothing is left to do.</summary>
    internal const string Finished = "finished";

    /// <summary>The Task's marks do not say who closed it, with which outcome or on which day.</summary>
    internal const string CloserUnknown = "closer_unknown";

    /// <summary>The release in force at the close and the one in force now do not declare the same Action.</summary>
    internal const string ReleaseChanged = "release_changed";

    /// <summary>The person who closed the Task does not hold Read and Write on its source Action now.</summary>
    internal const string CloserMayNot = "closer_may_not";

    /// <summary>Somebody else changed the Task after the close.</summary>
    internal const string ChangedSince = "changed_since";

    /// <summary>The completion Action is there without an evaluation run, and was not resumed.</summary>
    internal const string NotEvaluated = "not_evaluated";

    /// <summary>The Task names the record of its close and there is none. The close was finished without it, with every Task of the Action.</summary>
    internal const string CloseRecordGone = "close_record_gone";
}

internal sealed partial class ClosureService
{
    /// <summary>
    /// Task 408b-2: finishes a stored close whose completion Action is not submitted yet, as a person's repeat of it does and with the same checks of the server (origin, seal, source Action, right,
    /// release), through <see cref="CompletionActionEnqueuer.RecordAsync"/>. The day comes from <paramref name="close"/>, never from the caller, and no person is taken for the application. The Task is
    /// judged as it is now: when it does not have this very close any more, nothing is recorded. Never throws but for the caller's own cancellation.
    /// </summary>
    internal async Task<CloseFinishResult> FinishCloseAsync(TaskCloseRecord close, Guid sourceAction, Guid rightId, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(close);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        try
        {
            return await FinishCoreAsync(close, sourceAction, rightId, correlationId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: a try to finish its close faulted ({ExceptionType}).", close.TaskId, ex.GetType().Name);
            return new CloseFinishResult(CloseFinishState.Again);
        }
    }

    private async Task<CloseFinishResult> FinishCoreAsync(TaskCloseRecord close, Guid sourceAction, Guid rightId, string correlationId, CancellationToken ct)
    {
        var task = await ReadTaskAsync(close.TaskId, ct).ConfigureAwait(false);
        if (task is null)
            return new CloseFinishResult(CloseFinishState.Stopped, CloseFinishCodes.TaskGone);
        if (IsOpen(task))
            return new CloseFinishResult(CloseFinishState.Stopped, CloseFinishCodes.TaskOpen);

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (await LoadReleaseAsync(ct).ConfigureAwait(false) is not { } release)
            return new CloseFinishResult(CloseFinishState.Again, ClosureCodes.ReleaseUnavailable);
        var now = TaskCloseRecord.Of(task);
        var own = EngineRowSeal.Verify(task, app).Verified;

        // Somebody changed one of the two marks of this close: whatever is recorded for the Task, what was left out at the close does not count for it.
        if (close.CloseId is { } id && now != close
            && TaskCloseRecord.IsRun(task, id) != (FieldProvenance.CloseIdOf(task.GetAttributeValue<string>(EngineEventColumns.FieldProvenance)) == id))
        {
            return new CloseFinishResult(CloseFinishState.Stopped, CloseFinishCodes.MarksApart, Listed: true);
        }

        if (now != close)
            return await StoppedAsync(CloseFinishCodes.OtherClose).ConfigureAwait(false);
        if (task.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id != sourceAction)
            return await StoppedAsync(CloseFinishCodes.ActionChanged).ConfigureAwait(false);
        if (!EngineEventColumns.IsEngineStamped(task) || await EngineTaskOrigin.RefusalAsync(_dataverse, task, sourceAction, app, ct).ConfigureAwait(false) is not null || own is null)
            return await StoppedAsync(CloseFinishCodes.NotVerified).ConfigureAwait(false);
        switch (await RightSource(task, sourceAction, rightId, app, ct).ConfigureAwait(false))
        {
            case ClosureRightCheck.Matches:
                break;
            case ClosureRightCheck.Unavailable:
                return new CloseFinishResult(CloseFinishState.Again);
            default:
                return await StoppedAsync(CloseFinishCodes.RightChanged).ConfigureAwait(false);
        }

        if (NoticeKinds.KindOf(own) is not null || RenewalPeriodOf(own.BlockId, own.MemberKey) is not null)
            return new CloseFinishResult(CloseFinishState.Stopped, CloseFinishCodes.NotOrdinary, Listed: true);

        var recorded = await _completions.RecordAsync(
            new RecordedTaskOutcome(rightId, close.TaskId, close.Outcome, LocalDate.FromDateOnly(close.ClosedOn), CompletionCause.Person)
            { ExpectedSourceAction = sourceAction, ExpectedClose = close }, release.Catalog, correlationId, ct).ConfigureAwait(false);
        return recorded switch
        {
            { State: CompletionRecordState.Enqueued or CompletionRecordState.AlreadyRecorded } =>
                new CloseFinishResult(CloseFinishState.Finished) { ActionId = recorded.ActionEventId, Submitted = recorded.State == CompletionRecordState.Enqueued },
            { State: CompletionRecordState.NothingToRecord } => new CloseFinishResult(CloseFinishState.Stopped, CloseFinishCodes.NothingToRecord, Listed: close.CloseId is not null),
            { State: CompletionRecordState.Refused, Code: CompletionCodes.DeletedByPerson } => new CloseFinishResult(CloseFinishState.Stopped, CompletionCodes.DeletedByPerson),

            // The Task changed since it was read above: the next try reads it again and says how.
            { State: CompletionRecordState.Refused, Code: CompletionCodes.OtherClose } => new CloseFinishResult(CloseFinishState.Again, CompletionCodes.OtherClose),
            { State: CompletionRecordState.Refused, Code: not (null or ExecutorCodes.ClaimHolderUnverified) and var code } => new CloseFinishResult(CloseFinishState.Stopped, code, Listed: true),
            _ => new CloseFinishResult(CloseFinishState.Again, recorded.Code),
        };

        // A closed Task without a completion Action: a person has to look. One whose Action is there and was evaluated, or was deleted by a person, needs nothing, and one that records none only when it is still the
        // close at which Tasks were left out.
        async Task<CloseFinishResult> StoppedAsync(string code)
        {
            if (own is null)
                return new CloseFinishResult(CloseFinishState.Stopped, code, Listed: true);
            var ahead = await _completions.LookAheadAsync(own, now?.Outcome ?? close.Outcome, LocalDate.FromDateOnly(now?.ClosedOn ?? close.ClosedOn), release.Catalog, ct).ConfigureAwait(false);
            // An Action without its first run may still be waiting for it: looked at again, and on the list when the tries are spent.
            var waits = ahead.RecordedId is { } actionId
                && await _runs.ReadAsync(RunRecorder.RunIdFor(actionId, own.RightId ?? rightId, EvaluateActionJobHandler.DefaultPassKey), ct).ConfigureAwait(false) is null;
            return waits || ahead.Standing == CompletionStanding.Unavailable
                ? new CloseFinishResult(CloseFinishState.Again, code)
                : new CloseFinishResult(CloseFinishState.Stopped, code, Listed: ahead.Standing is CompletionStanding.Free or CompletionStanding.HeldUnverified
                    || ahead.Standing == CompletionStanding.NothingToRecord && close.CloseId is not null && now == close);
        }
    }
}
