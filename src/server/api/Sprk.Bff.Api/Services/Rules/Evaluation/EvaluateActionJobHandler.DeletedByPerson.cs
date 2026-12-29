using System.Diagnostics;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>Task 405an: a delivery whose Action is gone, and a person deleted it.</summary>
/// <remarks>
/// <para>Asked only when the Action does not exist (<c>RunAsync</c>, step 1), of the mark that was written with the delete (<see cref="RunRecorder.ReadDeletedActionsAsync"/>).
/// Found: the delivery ends well and creates nothing; a run that an earlier delivery left open ends Completed, Skipped, with <see cref="ActionDeletedByPersonCode"/>, or keeps
/// what it had begun to execute. No run row is made for it. Not found: the Action is gone and nobody said why, which is a failure as before.
/// Cannot tell: retried, never taken for either.</para>
/// </remarks>
public sealed partial class EvaluateActionJobHandler
{
    /// <summary>The code of a run whose Action a person deleted.</summary>
    internal const string ActionDeletedByPersonCode = "rules.action.deleted_by_person";

    /// <summary>The Action is gone, and whether a person deleted it could not be read: retried.</summary>
    internal const string ActionDeletedUnreadableCode = "rules.action.deleted_unreadable";

    /// <summary>The codes of this part, for the length test (each fits <c>sprk_errorcode</c>, 50).</summary>
    internal static readonly IReadOnlyList<string> DeletedCodes = [ActionDeletedByPersonCode, ActionDeletedUnreadableCode];

    /// <summary>How a delivery for an Action that is gone ends, or null when there is no mark and it goes on as before.</summary>
    private async Task<JobOutcome?> EndDeletedByPersonAsync(
        JobContract job, RunRecorder recorder, IGenericEntityService entities, EvaluateActionPayload payload, string passKey, LocalDate? asOfDate, Guid runId, Stopwatch stopwatch,
        CancellationToken ct)
    {
        var answer = (await RunRecorder.ReadDeletedActionsAsync(entities, [payload.ActionEventId], ct).ConfigureAwait(false))[payload.ActionEventId];
        if (answer.State == ActionDeletedState.NotFound)
            return null;
        if (answer.State != ActionDeletedState.Found)
        {
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] job {JobId}: Action {ActionEventId} does not exist, and whether a person deleted it cannot be told ({Code}, {Reason}); nothing evaluated; retried.",
                job.JobId, payload.ActionEventId, ActionDeletedUnreadableCode, answer.Reason);

            // The last delivery: a run an earlier one left open is written Failed, as when the Action is gone. The job itself is never ended as done.
            if (job.IsFinalDelivery && await FailOpenRunAsync(job, recorder, payload, passKey, asOfDate, runId, ActionDeletedUnreadableCode, stopwatch, ct).ConfigureAwait(false) is { } done)
                return done;
            return JobOutcome.Failure(job.JobId, JobType, ActionDeletedUnreadableCode, job.Attempt, stopwatch.Elapsed);
        }

        try
        {
            if (await recorder.ReadAsync(runId, ct).ConfigureAwait(false) is { } stored)
            {
                RunRecorder.Verify(runId, stored, SeedOf(payload, passKey, asOfDate, runId), asOfFromJob: asOfDate is not null);
                if (!RunRecorder.IsComplete(stored.Status))
                    await FinishDeletedAsync(job, recorder, stored.State!, stopwatch, ct).ConfigureAwait(false);
            }
        }
        catch (RulesRunRefusedException refused)
        {
            return await RefusedAsync(job, payload, passKey, asOfDate, refused, stopwatch, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCancellationOf(ex, ct))
        {
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId}: a person deleted Action {ActionEventId} ({Code}) and the run could not be ended ({ExceptionType}); the delivery will be retried.",
                runId, payload.ActionEventId, ActionDeletedByPersonCode, ex.GetType().Name);
            return JobOutcome.Failure(job.JobId, JobType, ActionDeletedByPersonCode, job.Attempt, stopwatch.Elapsed);
        }

        _logger.LogInformation(RulesEvaluationEvents.RunSkipped,
            "[RULES-EVAL] job {JobId}: a person deleted Action {ActionEventId} ({Code}); nothing evaluated or executed.", job.JobId, payload.ActionEventId, ActionDeletedByPersonCode);
        return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
    }

    /// <summary>
    /// Ends an open run. What an earlier delivery had begun to execute stays recorded as it is, with a review item that names the right, because a Task made after the delete was
    /// prepared did not go with it; nothing more is executed.
    /// </summary>
    private Task<JobOutcome> FinishDeletedAsync(JobContract job, RunRecorder recorder, RulesRunState state, Stopwatch stopwatch, CancellationToken ct)
    {
        if (RunRecorder.ExecutionBegan(state))
        {
            state.Diagnostics = WithLast(state.Diagnostics, RunDiagnostics.ActionDeletedWhileRunning(state.RightId), state);
        }
        else
        {
            state.Diagnostics = [RunDiagnostics.ActionDeleted()];
            state.Execution = new RunExecution(SkippedExecution, ActionDeletedByPersonCode);
        }

        return CompleteAsync(job, recorder, state, stopwatch, ct);
    }
}
