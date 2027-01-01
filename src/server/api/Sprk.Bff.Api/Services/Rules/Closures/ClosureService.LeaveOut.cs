using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Closures;

// A close with a list (spaarke-rules-engine-r1 task 408b-2): the Tasks of the completion Action's plan that the person leaves out.
internal sealed partial class ClosureService
{
    /// <summary>The door of the closings. Built only for a request with a list, which is the only one that needs it.</summary>
    private TaskChoiceDoor ChoiceDoor => _services.GetRequiredService<TaskChoiceDoor>();

    private static ClosureResult LeaveOutNotAccepted(string detail) =>
        ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.LeaveOutNotAccepted, detail + " Send it without leaveOut. Nothing was stored.");

    private const string BulkTakesNoList = "This request does not take leaveOut.";

    /// <summary>
    /// Everything a list needs before the Task is closed: the completion Action must still be free, the list must be one its plan can take, checked as the person, and the record of the close is
    /// opened. Nothing but that record is written, and an open one is used for nothing. The caller's rights were checked before.
    /// </summary>
    private async Task<(ClosureResult? Refusal, StoredCloseChoice? Opened)> BeginLeaveOutAsync(
        VerifiedEngineRow own, Guid action, Guid rightId, ContentCompletionOutcome outcome, DateOnly completedOn, IReadOnlyList<LeaveOutRequest> asked, CatalogSet catalog,
        ClosureCaller caller, CancellationToken ct)
    {
        var (steps, ahead) = await NextStepsAsync(own, outcome, completedOn, catalog, ct).ConfigureAwait(false);
        switch (steps)
        {
            case NextSteps.Free:
                break;
            case NextSteps.Recorded:
                return No(StatusCodes.Status409Conflict, ClosureCodes.LeaveOutTooLate, TooLateText);
            case NextSteps.None:
                return No(StatusCodes.Status409Conflict, ClosureCodes.LeaveOutNotAsPlanned, NotAsPlannedText);
            default:
                return No(StatusCodes.Status503ServiceUnavailable, ClosureCodes.LeaveOutUnavailable, UnavailableText);
        }

        if (caller.User is not { } user)
            return No(StatusCodes.Status503ServiceUnavailable, ClosureCodes.LeaveOutUnavailable, UnavailableText);
        var answer = await ChoiceDoor.CheckClosingAsync(asked, ahead!, rightId, user, caller.SystemUserId, ct).ConfigureAwait(false);
        switch (answer.Outcome)
        {
            case TaskChoiceDoorOutcome.Accepted:
                break;
            case TaskChoiceDoorOutcome.NotAvailable:
                return (LeaveOutNotAvailable(), null);
            case TaskChoiceDoorOutcome.Invalid:
                return No(StatusCodes.Status400BadRequest, ClosureCodes.LeaveOutInvalid,
                    $"leaveOut names at most {TaskChoiceDoor.MaxTasks} Tasks, each with its taskId and dueDate and with a reason of at most {TaskChoiceDoor.MaxReasonLength} characters.");
            case TaskChoiceDoorOutcome.NotAsPlanned:
                return No(StatusCodes.Status409Conflict, ClosureCodes.LeaveOutNotAsPlanned, NotAsPlannedText);
            case TaskChoiceDoorOutcome.ReasonNeeded:
                return No(StatusCodes.Status422UnprocessableEntity, ClosureCodes.LeaveOutReasonNeeded, "A Task in leaveOut can only be left out with a reason.");
            case TaskChoiceDoorOutcome.Duplicate:
                return No(StatusCodes.Status400BadRequest, ClosureCodes.LeaveOutDuplicate, "leaveOut names a Task twice.");
            case TaskChoiceDoorOutcome.TooLarge:
                return No(StatusCodes.Status422UnprocessableEntity, ClosureCodes.LeaveOutTooLarge, TooLargeText);
            default:
                return No(StatusCodes.Status503ServiceUnavailable, ClosureCodes.LeaveOutUnavailable, UnavailableText);
        }

        var opened = await _runs.OpenCloseChoiceAsync(
            new RunCloseChoice
            {
                CloseId = Guid.NewGuid(),
                TaskId = own.EventId,
                SourceActionId = action,
                Outcome = outcome.ToString(),
                ClosedOn = completedOn.ToString(EngineEventWriter.ClosedOnFormat, System.Globalization.CultureInfo.InvariantCulture),
                ClosedBy = caller.SystemUserId,
                PlannedActionId = Guid.ParseExact(ahead!.ActionId, "D"),
            },
            rightId, ahead.TypeCode, answer.Entries, ct).ConfigureAwait(false);
        return opened.Outcome switch
        {
            TaskChoiceWriteOutcome.Stored => (null, opened.Opened),
            TaskChoiceWriteOutcome.OwnerUndecided => No(StatusCodes.Status422UnprocessableEntity, ClosureCodes.LeaveOutOwnerNotDecided,
                "It is not decided who will own the next steps, so what is left out could not be kept."),
            TaskChoiceWriteOutcome.TooLarge => No(StatusCodes.Status422UnprocessableEntity, ClosureCodes.LeaveOutTooLarge, TooLargeText),
            _ => No(StatusCodes.Status503ServiceUnavailable, ClosureCodes.LeaveOutUnavailable, UnavailableText),
        };

        (ClosureResult?, StoredCloseChoice?) No(int status, string code, string detail)
        {
            _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: its close with a list was refused ({Code}); it was not closed.", own.EventId, code);
            return (ClosureResult.Refused(status, code, detail + " The Task was not closed."), null);
        }
    }

    /// <summary>What stands where the completion Action of a Task would be recorded, as a list and a preview take it.</summary>
    private enum NextSteps
    {
        /// <summary>It cannot be told now.</summary>
        NotKnown = 0,

        /// <summary>Nothing: the Action would be recorded, and is given.</summary>
        Free,

        /// <summary>An Action, or one that a person deleted, or a row that is not verified.</summary>
        Recorded,

        /// <summary>The outcome records no Action.</summary>
        None,
    }

    /// <summary>Whether the completion Action of the Task is still to be recorded, and it. Writes nothing.</summary>
    private async Task<(NextSteps Steps, EvaluationAction? Action)> NextStepsAsync(
        VerifiedEngineRow own, ContentCompletionOutcome outcome, DateOnly completedOn, CatalogSet catalog, CancellationToken ct)
    {
        var ahead = await _completions.LookAheadAsync(own, outcome, LocalDate.FromDateOnly(completedOn), catalog, ct).ConfigureAwait(false);
        return ahead.Standing switch
        {
            CompletionStanding.Free => (NextSteps.Free, ahead.Action!),
            CompletionStanding.Recorded or CompletionStanding.HeldUnverified or CompletionStanding.DeletedByPerson => (NextSteps.Recorded, null),
            CompletionStanding.NothingToRecord => (NextSteps.None, null),
            _ => (NextSteps.NotKnown, null),
        };
    }

    /// <summary>The one answer to a list for a Task that is closed already with the same outcome.</summary>
    internal const string AlreadyClosedTakesNoListText = "This Task was already closed, so this selection changed nothing.";

    private const string TooLateText = "The next steps of this Task are already recorded.";
    private const string NotAsPlannedText = "The Tasks in leaveOut are not in the plan as it is now. Look at the plan again.";
    private const string UnavailableText = "What leaveOut asks for cannot be checked or kept now. Try again.";
    private const string TooLargeText = "leaveOut names more than can be kept.";

    private static ClosureResult LeaveOutNotAvailable() => ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.LeaveOutNotAvailable,
        "Tasks cannot be left out here yet. Send the request without leaveOut. Nothing was stored.");
}
