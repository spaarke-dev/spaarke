using System.Diagnostics;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// The evaluation of a confirmed docket candidate's Action that is not what was confirmed, or whose candidate cannot be read (spaarke-rules-engine-r1 task 500b;
/// <see cref="CandidateActionCheck"/>). Nothing is evaluated or planned; the Tasks that are there stay.
/// </summary>
public sealed partial class EvaluateActionJobHandler
{
    /// <summary>The Action's right, type or date is not the confirmed one, or its candidate is not a person's confirmation of it. Failed, never retried.</summary>
    internal const string CandidateMismatchCode = "rules.evaluate.candidate_mismatch";

    /// <summary>The candidate could not be read for the comparison, or the difference could not be recorded in its register entry. Retried.</summary>
    internal const string CandidateUnavailableCode = "rules.evaluate.candidate_unavailable";

    /// <summary>The candidate codes, for the length test (each fits <c>sprk_errorcode</c>, 50).</summary>
    internal static readonly IReadOnlyList<string> CandidateCodes = [CandidateMismatchCode, CandidateUnavailableCode];

    /// <summary>Why, on the run's review item: the Action is about another right than the one it was confirmed for.</summary>
    internal const string CandidateMovedReason = "moved";

    /// <summary>Why, on the run's review item: any other difference.</summary>
    internal const string CandidateNotAsConfirmedReason = "not_as_confirmed";

    /// <summary>What <see cref="CandidateMismatchCode"/> says to a person when the Action was moved.</summary>
    internal const string CandidateMovedText =
        "This Action is not on the right it was confirmed for, so no Tasks were made or changed. Move the Action back, and record a new Action on the right it belongs to.";

    /// <summary>What <see cref="CandidateMismatchCode"/> says to a person otherwise.</summary>
    internal const string CandidateNotAsConfirmedText =
        "This Action is not as it was confirmed, so no Tasks were made or changed. Delete the Action (its Tasks are deleted with it) and record it by hand.";

    /// <summary>The words of <see cref="CandidateMismatchCode"/> for the reason on the review item.</summary>
    internal static string CandidateMismatchText(string? reason) => reason == CandidateMovedReason ? CandidateMovedText : CandidateNotAsConfirmedText;

    private async Task<JobOutcome> CandidateActionRefusedAsync(
        JobContract job, RunRecorder recorder, RulesRunState state, Entity action, IpBaseDateResult check, Stopwatch stopwatch, CancellationToken ct)
    {
        if (check.Check == IpBaseDateCheck.Unavailable)
        {
            _logger.LogWarning(RulesEvaluationEvents.BaseDateUnavailable,
                "[RULES-EVAL] run {RunId}: Action {ActionEventId}: its docket candidate could not be read ({FaultType}, {Code}); nothing evaluated; retried.",
                state.RunId, state.ActionEventId, check.FaultType, CandidateUnavailableCode);
            return await FailAsync(job, recorder, state, CandidateUnavailableCode, retryable: true, stopwatch, ct).ConfigureAwait(false);
        }

        var reason = check.Candidate == CandidateActionVerdict.Moved ? CandidateMovedReason : CandidateNotAsConfirmedReason;
        if (!await RecordChangedActionAsync(recorder, state, action, reason, ct).ConfigureAwait(false))
            return await FailAsync(job, recorder, state, CandidateUnavailableCode, retryable: true, stopwatch, ct).ConfigureAwait(false);

        state.Diagnostics = [RunDiagnostics.CandidateActionChanged(state.ActionEventId, reason)];
        _logger.LogWarning(RulesEvaluationEvents.BaseDateRefused,
            "[RULES-EVAL] run {RunId}: Action {ActionEventId}: it is not what its docket candidate was confirmed as ({Code}, {Reason}); nothing evaluated; not retried.",
            state.RunId, state.ActionEventId, CandidateMismatchCode, reason);
        return await FailAsync(job, recorder, state, CandidateMismatchCode, retryable: false, stopwatch, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Keeps the difference on the candidate's register entry, so that a docketing administrator sees it at once and <see cref="CandidateRegisterCheck"/> tells the
    /// people. False when the write faulted. An entry that is not there or not trusted is logged: this review item is then all there is.
    /// </summary>
    private async Task<bool> RecordChangedActionAsync(RunRecorder recorder, RulesRunState state, Entity action, string reason, CancellationToken ct)
    {
        if (CandidateActionRecorder.CandidateOfClaim(action.GetAttributeValue<string>(Execution.EngineEventColumns.IntentKey)) is not { } candidateId)
            return true; // not reached: the claim is part of the proof that gave the difference

        try
        {
            if (!await recorder.ChangeCandidateAsync(candidateId, entry => entry with { ActionMismatch = reason }, ct).ConfigureAwait(false))
                _logger.LogError("[RULES-EVAL] run {RunId}: candidate {CandidateId} has no register entry that can be used; the change of its Action is not on the list.", state.RunId, candidateId);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EVAL] run {RunId}: the change of candidate {CandidateId}'s Action was not recorded ({ExceptionType}); retried.", state.RunId, candidateId, ex.GetType().Name);
            return false;
        }
    }
}
