using System.Diagnostics;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>Task 405h (uac-r2, 2026-12-23): the evaluation of a renewal period's completion Action whose source Action was deleted.</summary>
/// <remarks>
/// <para><b>The answer.</b> The Action's right is read as always (<see cref="ActionRightOfAsync"/>). Only when that is refused for the seal, and the row is one
/// the question is for (<see cref="SourceDeletedAction.IsAbout"/>), is <see cref="SourceDeletedAction.AskOfPeriodActionAsync"/> asked. Its answer gives the run the
/// Action's right and nothing else: every later check of the Action (right, key, date: <c>CompletionRegarding.ResolveAsync</c>) is made on it, and the Action
/// is not changed, linked or sealed. A completion Action of no renewal period stays refused and plans nothing
/// (<see cref="SourceDeletedAction.SourceLinkEmpty"/>; uac-r2, 2026-12-24): the wider question is the closure right check's alone.</para>
/// <para><b>Never silent.</b> When such an Action stays refused, or its source Action could not be read on the last delivery, its run is written Failed with
/// one review item (<see cref="RunDiagnostics.CompletionActionUnprovenKind"/>). The run id is the one of (Action, right, pass key), so a repeat finds the same
/// item: it adds no second one and does not close it. Only a delivery that has the Action verified takes the run up again. The right of that run comes from a
/// stamp that is not proven, and the item says so (<see cref="RunDiagnostic.RightUnproven"/>).</para>
/// </remarks>
public sealed partial class EvaluateActionJobHandler
{
    /// <summary>Whether the source Action exists could not be read: retried, never taken for deleted.</summary>
    internal const string SourceActionUnreadableCode = "rules.action.source_unreadable";

    /// <summary>The Action's right for a run about it, and what the question about its deleted source Action answered (null: it was not asked).</summary>
    internal sealed record RunActionRight(ActionRight Right, SourceDeletedAnswer? SourceDeleted);

    /// <summary>
    /// <see cref="ActionRightOfAsync"/> for the evaluation of the Action itself: the run, and the check just before each write of its plan (<see cref="RenewalInputsReader.ReadRunActionAsync"/>). Called by
    /// those two alone (ArchTest <c>EngineRowSealGuardTests</c>). The two right checks that also ask <see cref="SourceDeletedAction"/> have a call of
    /// their own; every other reader keeps the refusal.
    /// </summary>
    internal static async Task<RunActionRight> ActionRightInRunAsync(IGenericEntityService entities, Entity action, Guid rightId, CancellationToken ct)
    {
        var right = await ActionRightOfAsync(entities, action, ct).ConfigureAwait(false);
        if (right.Code != ExecutorCodes.SealRefused || !SourceDeletedAction.IsAbout(action, rightId))
            return new RunActionRight(right, null);

        var answer = await SourceDeletedAction.AskOfPeriodActionAsync(entities, action, ct).ConfigureAwait(false);
        return new RunActionRight(answer.Action?.RightId is { } own ? new ActionRight(own, null) : right, answer);
    }

    /// <summary>
    /// Ends a delivery whose completion Action stays refused (<paramref name="answer"/>). Not read yet and not the last delivery: retried. Otherwise the review
    /// item is on the run, once, before the delivery ends. A run that is already complete did its work: nothing is written.
    /// </summary>
    private async Task<JobOutcome> SourceDeletedRefusedAsync(
        JobContract job, RunRecorder recorder, RulesRunState seed, SourceDeletedAnswer answer, bool asOfFromJob, string correlationId, Stopwatch stopwatch, CancellationToken ct)
    {
        var retried = answer.Reason == SourceDeletedAction.Unreadable;
        var code = retried ? SourceActionUnreadableCode : ExecutorCodes.SealRefused;
        if (retried && !job.IsFinalDelivery)
        {
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId}: whether the source Action of completion or passed-date Action {ActionEventId} exists could not be read ({Code}, {ExceptionType}); nothing evaluated; retried.",
                seed.RunId, seed.ActionEventId, code, answer.FaultType);
            return JobOutcome.Failure(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);
        }

        try
        {
            var stored = await recorder.ReadAsync(seed.RunId, ct).ConfigureAwait(false);
            if (stored is not null)
                RunRecorder.Verify(seed.RunId, stored, seed, asOfFromJob);
            if (stored is not null && RunRecorder.IsComplete(stored.Status))
            {
                _logger.LogInformation(RulesEvaluationEvents.RunAlreadyDone,
                    "[RULES-EVAL] job {JobId}: run {RunId} was already complete; Action {ActionEventId} cannot be evaluated now ({Code}); nothing was done.",
                    job.JobId, seed.RunId, seed.ActionEventId, code);
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }

            var item = RunDiagnostics.CompletionActionUnproven(seed.ActionEventId, answer.Reason!);
            var known = stored is { Status: RulesRunStatus.Failed, State.Diagnostics: { } diagnostics } && diagnostics.Any(d => d.Kind == item.Kind && d.Code == item.Code);
            if (!known)
            {
                var state = stored?.State ?? (await recorder.StartAsync(seed, correlationId, asOfFromJob, ct).ConfigureAwait(false)).State;
                state.Diagnostics = RunDiagnostics.Capped([item, .. (state.Diagnostics ?? []).Where(d => d.Kind != item.Kind)], out var leftOut);
                state.DiagnosticsTruncated |= leftOut;
                if (await FinishFailedAsync(recorder, state, code, ct).ConfigureAwait(false) == RunWriteOutcome.Superseded)
                {
                    _logger.LogInformation(RulesEvaluationEvents.RunSuperseded,
                        "[RULES-EVAL] run {RunId}: the failure ({Code}) was not written; another delivery completed the run or began executing it.", seed.RunId, code);
                    return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
                }
            }
        }
        catch (Exception ex) when (ex is not RulesRunRefusedException && !IsCancellationOf(ex, ct))
        {
            // Never ended without the item: the delivery fails retryably, and the next one refuses again and writes it.
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId}: Action {ActionEventId} cannot be evaluated ({Code}) and its review item could not be written ({ExceptionType}); the delivery will be retried.",
                seed.RunId, seed.ActionEventId, code, ex.GetType().Name);
            return JobOutcome.Failure(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);
        }

        _logger.LogError(RulesEvaluationEvents.ActionRightRefused,
            "[RULES-EVAL] job {JobId}: completion or passed-date Action {ActionEventId}: refused ({Code}, {Reason}); nothing was evaluated; run {RunId} holds the review item.",
            job.JobId, seed.ActionEventId, code, answer.Reason, seed.RunId);
        return retried
            ? JobOutcome.Failure(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed)
            : JobOutcome.Poisoned(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);
    }
}
