using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Closures;

// What a close would bring (spaarke-rules-engine-r1 task 408b-2): the plan of the completion Action, for the person who is about to close the Task.
internal sealed partial class ClosureService
{
    /// <summary>
    /// What closing <paramref name="taskId"/> with that outcome and date would bring, as <paramref name="caller"/>: the preview, or the refusal; exactly one is set. The checks are those of a
    /// close with a list (<see cref="JudgeAsync"/>), in the same order and with the same answers. Writes nothing: no record, no claim, no run.
    /// </summary>
    internal async Task<(ClosureRefusal? Refusal, TaskChoicePreview? Preview)> PreviewAsync(Guid taskId, TaskClosePreviewRequest? request, ClosureCaller caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        try
        {
            var (refused, preview) = await PreviewCoreAsync(taskId, request, caller, ct).ConfigureAwait(false);
            return (refused?.Refusal, preview);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-CLOSE] Task {TaskId}: the preview of its close faulted ({ExceptionType}); answered unavailable.", taskId, ex.GetType().Name);
            return (NotShown().Refusal, null);
        }
    }

    private async Task<(ClosureResult? Refusal, TaskChoicePreview? Preview)> PreviewCoreAsync(Guid taskId, TaskClosePreviewRequest? request, ClosureCaller caller, CancellationToken ct)
    {
        if (ShapeOf(taskId, request?.Outcome, request?.RightId, request?.CompletedDate, caller, out var asked) is { } malformed)
            return (malformed, null);

        var judged = await JudgeAsync(taskId, asked, caller, bulk: false, withList: true, ct).ConfigureAwait(false);
        if (judged.Refusal is { } refused)
            return (refused, null);
        if (judged.State != TaskCloseState.Open)
            return (ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.AlreadyClosed, "This Task is already closed."), null);

        var (steps, action) = await NextStepsAsync(judged.Own!, asked.Outcome, asked.CompletedOn, judged.Release!.Catalog, ct).ConfigureAwait(false);
        switch (steps)
        {
            case NextSteps.Free:
                break;
            case NextSteps.Recorded:
                return (ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.LeaveOutTooLate, TooLateText), null);
            case NextSteps.None:
                // Known, and nothing: a close with this outcome records no Action.
                return (null, new TaskChoicePreview(CanLeaveOut: false, [], [], [], []));
            default:
                return (NotShown(), null);
        }

        if (caller.User is not { } user
            || await ChoiceDoor.PreviewClosingAsync(action!, asked.RightId, user, caller.SystemUserId, ct).ConfigureAwait(false) is not { } preview)
        {
            return (NotShown(), null);
        }

        // A list is kept under the owner of the next steps: while none is decided, a close with one is refused.
        if (preview.CanLeaveOut && !await _runs.CloseChoiceHasOwnerAsync(judged.Action, ct).ConfigureAwait(false))
            preview = preview with { CanLeaveOut = false };
        return (null, preview);
    }

    private static ClosureResult NotShown() =>
        ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.LeaveOutUnavailable, "What closing this Task would bring cannot be shown now. Nothing was changed. Try again.");
}
