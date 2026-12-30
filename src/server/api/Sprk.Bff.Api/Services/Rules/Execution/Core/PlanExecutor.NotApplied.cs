using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>
/// What an open renewal Task that is there already says about an instruction that was not applied to its period (spaarke-rules-engine-r1 task 405ap). A new Task says it from its create
/// (<see cref="ClaimOf"/>), a held item when it is planned again (<see cref="UpdateHeldItemAsync"/>).
/// </summary>
internal sealed partial class PlanExecutor
{
    /// <summary>
    /// After a plan that owes nothing: every open Task (instruction, due, grace) of a period the plan raises, of the raise's own rule, says that an instruction was not applied exactly when the
    /// walk of that period ended at a related level (<see cref="InstructionWalk.EndedAtRelatedLevel"/>). A Task whose text says so already is not asked about further. Returns the code when
    /// something could not be read or written now: the run is retried.
    /// </summary>
    /// <remarks>
    /// <b>Asked of the raise, not of the plan's Tasks:</b> under an instruction that covers the period the plan holds no instruction Task, and the one that is there loses the sentence too.
    /// Nothing is changed for a period that has an outcome, whose abandonment IP confirmed, or whose raise did not go through (<paramref name="isEnded"/>, <see cref="EndedForHeldItem"/>).
    /// </remarks>
    private async Task<string?> TellOpenTasksAsync(
        PlanExecutionRequest request, EngineRunRoute route, RenewalRightGuard.Session renewals, IReadOnlyDictionary<(string RuleKey, string Period), PeriodChoice> choices,
        Func<RaiseRenewalIntent, bool> isEnded, List<RunDiagnostic> reviews, CancellationToken ct)
    {
        var raises = request.Plan.Intents.OfType<RaiseRenewalIntent>().Where(r => request.CheckPeriod?.Covers(r) != false && !isEnded(r)).ToList();
        if (raises.Count == 0)
            return null;

        IReadOnlyList<VerifiedEngineRow> tasks;
        try
        {
            tasks = await _periodTasks.FindOpenAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: the right's open Tasks could not be read after the plan ({ExceptionType}).", request.RunId, ex.GetType().Name);
            return ExecutorCodes.PeriodTasksUnread;
        }

        string? owed = null;
        foreach (var raise in raises)
        {
            var applies = InstructionWalk.EndedAtRelatedLevel(raise);
            foreach (var task in tasks.Where(t => string.Equals(t.RuleKey, raise.Rule.RuleKey, StringComparison.Ordinal) && RenewalTaskMember.TaskPeriodOf(t.MemberKey) == raise.PeriodNumber))
            {
                var stored = task.Row.GetAttributeValue<string>(DescriptionColumn);
                if (!string.Equals(NotAppliedSentence.TextOf(stored, applies), stored, StringComparison.Ordinal))
                    owed = await TellTaskAsync(request, route, renewals, raise, task, applies, choices.GetValueOrDefault((raise.Rule.RuleKey, raise.MemberKey)), reviews, ct).ConfigureAwait(false) ?? owed;
            }
        }

        return owed;
    }

    /// <summary>
    /// One open Task gets or loses the sentence: a pass that reads its version under the lease, the proof, the period's row once more, then the one conditional write
    /// (<see cref="EngineEventWriter.SetNotAppliedTextAsync"/>). As for a held item, only from a plan of now and of the running planner (<see cref="NotOfNow"/>): an older plan that is
    /// delivered again changes no text. A text without room is shown. The code when it is to be tried again; else null.
    /// </summary>
    private async Task<string?> TellTaskAsync(
        PlanExecutionRequest request, EngineRunRoute route, RenewalRightGuard.Session renewals, RaiseRenewalIntent raise, VerifiedEngineRow task, bool applies, PeriodChoice? choice,
        List<RunDiagnostic> reviews, CancellationToken ct)
    {
        var (rule, id) = (raise.Rule.RuleKey, task.EventId);
        EngineEventWriteResult written;
        try
        {
            var pass = await renewals.PassAsync(rule, raise.PeriodNumber, [id], raises: false, ct).ConfigureAwait(false);
            if (pass.Now.ActionCode is not null || pass.Proof is not { } proof || NotOfNow(request, pass.Inputs) is not null
                || EndedForHeldItem(request, rule, raise.MemberKey, choice, pass.Row) is not null)
            {
                return null;
            }

            _ = await proof.SpendAsync(request.RightId, request.RunId, rule, raise.PeriodNumber, ct).ConfigureAwait(false);
            if (EndedForHeldItem(request, rule, raise.MemberKey, choice, await proof.ReadPeriodRowAsync(ct).ConfigureAwait(false)) is not null)
                return null;
            written = await _writer.SetNotAppliedTextAsync(route, new EngineEventNotAppliedText(
                id, rule, task.SourceActionId!.Value, request.RightId, task.MemberKey!, proof.VersionOf(id), applies), ct).ConfigureAwait(false);
        }
        catch (RenewalGuardUnavailableException unavailable)
        {
            return unavailable.Code;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: writing the text of Task {EventId} faulted ({ExceptionType}).", request.RunId, id, ex.GetType().Name);
            return ExecutorCodes.ClaimFault;
        }

        if (written.ReasonCode == EngineEventWriter.DescriptionFullCode)
            AddOnce(reviews, Shown(task, ExecutorCodes.PeriodTaskTextFull));
        return written.Outcome == EngineEventWriteOutcome.Conflict ? ExecutorCodes.PeriodTasksUnread : null;
    }
}
