using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 405d: how a person closes a notice on a right (<see cref="RightNotice"/>). It comes from code, so no release says how it is
/// closed: its kind does (<see cref="RightNoticeKind.Close"/>).
/// </summary>
/// <remarks>
/// <para><b>Which Task.</b> A verified row that is a notice of a listed kind (<see cref="RightNoticeKinds.KindOf"/>), after the close's own seal, origin,
/// access and right checks, which are the same for it. Every other Task goes on as before, one with a member no release knows included.</para>
/// <para><b>Order.</b> (1) The kind's close rule: a kind that waits for its statement (task 405ad) is asked whether the statement is still in force, and then
/// refuses every outcome; an outcome the kind does not allow is refused with its own code and fixed text. (2) A Task that is closed:
/// the same close again is answered as done, from its closure record. (3) The closure record is opened, or the open one taken over. (4) The Task and the
/// record are written in ONE transaction. Nothing is written on a refusal. The renewal switch is not asked: the record is made in both of its positions.
/// No completion Action is recorded, and the enqueuer is never called.</para>
/// </remarks>
internal sealed partial class ClosureService
{
    /// <summary>Test seam: the kinds of notice (production: <see cref="RightNoticeKinds.Declared"/>).</summary>
    internal RightNoticeKinds NoticeKinds { get; init; } = RightNoticeKinds.Declared;

    private async Task<ClosureResult> CloseNoticeAsync(
        RightNoticeKind kind, VerifiedEngineRow own, Guid action, Guid rightId, ContentCompletionOutcome outcome, DateOnly completedOn, DateOnly? asked,
        ClosureCaller caller, CancellationToken ct)
    {
        var taskId = own.EventId;
        if (kind.Close.WaitsForItsStatement && await WaitsAsync(kind, own, rightId, ct).ConfigureAwait(false) is { } waits)
            return waits;

        if (!kind.Close.Allowed.Contains(outcome))
        {
            _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: a notice {RuleKey} is not closed as {Outcome} here ({Code}); nothing written.",
                taskId, kind.RuleKey, outcome, kind.Close.RefusalCode);
            return ClosureResult.Refused(StatusCodes.Status409Conflict, kind.Close.RefusalCode, kind.Close.RefusalText);
        }

        var closure = ClosureOf(own, outcome, completedOn, caller);
        var choice = CompletionOutcomeChoice.Of(outcome);
        ClosureRecord record;
        try
        {
            if (own.Row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value is not { } status || !EventStatusCode.IsOpenWork(status))
                return NoticeClosedAlready(own, outcome, asked, await _runs.ReadClosureAsync(action, rightId, taskId, ct).ConfigureAwait(false));

            record = await _runs.OpenClosureAsync(action, rightId, closure, ct).ConfigureAwait(false);
        }
        catch (RulesRunRefusedException ex)
        {
            return RecordRefused(taskId, ex).Refusal!;
        }

        if (record.IsCompleted)
        {
            // The record is completed in the write that closes the Task, and the Task was read before it: read again, it says which of the two this is.
            var reopened = await ReadTaskAsync(taskId, ct).ConfigureAwait(false) is { } current && IsOpen(current);
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: its closure record is completed already ({Code}); nothing written.",
                taskId, reopened ? ClosureCodes.ClosedTaskReopened : ClosureCodes.RowChanged);
            return reopened
                ? Conflict(ClosureCodes.ClosedTaskReopened, "The Task was closed before and has been opened again. Someone must check it before it can be closed.").Refusal!
                : Conflict(ClosureCodes.RowChanged, "The Task changed while it was closed. Try again.").Refusal!;
        }

        // From here on the request's own token is not used, as in every close.
        ct.ThrowIfCancellationRequested();
        using var closing = new CancellationTokenSource(AfterWriteLimit);
        EngineEventWriteResult written;
        try
        {
            written = await _writer.CloseAsync(
                new EngineRunRoute(EngineRunKind.Closure, ClosureRunId.For(taskId, choice)), [Close(own, action, rightId, choice, completedOn, caller.SystemUserId)],
                _runs.ClosureCompletion(record, closure), closing.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError("[RULES-CLOSE] Task {TaskId}: the close's write ended without an answer ({ExceptionType}, {Code}); the same close again finds out.",
                taskId, ex.GetType().Name, ClosureCodes.CloseUnconfirmed);
            return ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.CloseUnconfirmed,
                "We couldn't confirm that the task was closed. Try again; it won't be closed twice.");
        }

        switch (written.Outcome)
        {
            case EngineEventWriteOutcome.Written:
                _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: a notice {RuleKey} closed ({Outcome}); no completion Action.", taskId, kind.RuleKey, outcome);
                return NoticeClosed(own, outcome, repeated: false);
            case EngineEventWriteOutcome.NotFound:
                return ClosureResult.Refused(ClosureRefusal.NotFound);
            case EngineEventWriteOutcome.Conflict:
            case EngineEventWriteOutcome.Refused when written.ReasonCode is EngineEventWriter.MatchKeyChangedCode or EngineEventWriter.NotOpenCode:
                return Conflict(ClosureCodes.RowChanged, "The Task changed while it was closed. Try again.").Refusal!;
            default:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: the close was refused ({ReasonCode}); nothing written.", taskId, written.ReasonCode);
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.WriteRefused,
                    written.ReasonCode == ExecutorCodes.SealRefused ? CloseNotVerifiedText : "The Task cannot be closed.", written.ReasonCode);
        }
    }

    /// <summary>
    /// Task 405ad (rule 11): the refusal of a Task whose statement is in force, for every outcome, first close and repeat; the 503 of an unreadable renewal when
    /// that cannot be told; null when the statement has ended.
    /// </summary>
    private async Task<ClosureResult?> WaitsAsync(RightNoticeKind kind, VerifiedEngineRow own, Guid rightId, CancellationToken ct)
    {
        var state = Guid.TryParseExact(RightNotice.SubjectOf(kind, own.MemberKey), "D", out var statement)
            ? await Statements().OfStatementAsync(rightId, statement, ct).ConfigureAwait(false)
            : RenewalMistake.CannotTell;
        if (state == RenewalMistake.CannotTell)
            return StateUnavailable(own.EventId).Refusal;
        if (state == RenewalMistake.NotStated)
            return null;

        _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: a notice {RuleKey} whose statement is in force ({Code}); nothing written.",
            own.EventId, kind.RuleKey, kind.Close.RefusalCode);
        return ClosureResult.Refused(StatusCodes.Status409Conflict, kind.Close.RefusalCode, kind.Close.RefusalText);
    }

    /// <summary>The answer for a notice that is closed: done again when <paramref name="record"/> is of this very close, else already closed.</summary>
    private ClosureResult NoticeClosedAlready(VerifiedEngineRow own, ContentCompletionOutcome outcome, DateOnly? asked, ClosureRecord? record)
    {
        if (record is not { IsCompleted: true } || !IsSameClose(record.Closure, own.MemberKey, outcome.ToString()))
            return Conflict(ClosureCodes.AlreadyClosed, "The Task is already closed. This attempt changed nothing.").Refusal!;

        var closedOn = DateOnly.ParseExact(record.Closure.CompletedOn, RecordDateFormat, System.Globalization.CultureInfo.InvariantCulture);
        return CloseDateRefusal(own.EventId, closedOn, asked) ?? NoticeClosed(own, outcome, repeated: true);
    }

    private static ClosureResult NoticeClosed(VerifiedEngineRow own, ContentCompletionOutcome outcome, bool repeated) => ClosureResult.Ok(new TaskCloseResponse(
        own.EventId, outcome.ToString(), EventStatusCode.GetDisplayName(EngineEventWriter.ClosureStatusFor(CompletionOutcomeChoice.Of(outcome))), 0, 0,
        nameof(CompletionRecordState.NothingToRecord), null, repeated));
}
