using System.Diagnostics;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// Task 405a (owner decision Q-IP-4043, 2026-12-10; task 401's constraint, never built until now): a right that is Closed triggers no rule.
/// </summary>
/// <remarks>
/// <para><b>The rule.</b> "If record is inactive (meaning closed and no further work) then do not trigger rules." Inactive is the right's
/// lifecycle Closed (<c>sprk_ipright.sprk_lifecycle</c> = <see cref="IpStatus.ClosedLifecycle"/>, which IP derives from its stage), read
/// app-only when the job runs, so the Action that closes a right also triggers nothing. Known limit (task 405a notes, K): the column is not
/// field-secured today and IP User holds Write, so a person can edit it natively; the engine's dependency on it is listed for DEF-40 (#4405). Never <c>statecode</c>: an IP close
/// leaves a right Active. Planned, Pending and In force evaluate as before; so does a right with no lifecycle (no stage yet) and a row that does
/// not exist (the facts read then reports the facts unavailable and nothing is planned).</para>
/// <para><b>Skipped.</b> The run finishes with execution state <see cref="SkippedExecution"/> and code <see cref="SubjectInactiveCode"/>, and
/// the run-level diagnostic <see cref="RunDiagnostics.SubjectInactiveKind"/> (information only, so the status is Completed): no facts are read,
/// nothing is evaluated, no plan exists and the executor is never called, so no Task, signal, Decision Record or IP renewal row results.</para>
/// <para><b>A resumed run (405a review F1).</b> A redelivery of a run whose earlier delivery began executing is a rule job running too, so its
/// stored plan is checked the same way before it goes to the executor again: Closed completes the run without executing anything more. The
/// stored execution state is kept as it is (effects of the earlier delivery may exist, and <see cref="RunRecorder.MayOverwriteBegunRun"/> keeps
/// holding for this delivery's own write); the diagnostic is added to the stored ones, never dropped by their cap. A read that faults is
/// retried, as before an evaluation.</para>
/// <para><b>Fail closed.</b> A read that faults is not an answer: the delivery fails retryably with <see cref="SubjectStateUnavailableCode"/>
/// (and the final delivery writes the run Failed). It is never evaluated as active.</para>
/// <para><b>Not covered.</b> The interactive commit, unreachable while RightSource is unset (uac-r2 condition e). An intent the executor is
/// applying when the right closes completes: the check is made once per delivery, before execution.</para>
/// </remarks>
public sealed partial class EvaluateActionJobHandler
{
    /// <summary>The code of a run Skipped because its right is Closed (Q-IP-4043).</summary>
    internal const string SubjectInactiveCode = "rules.subject.inactive";

    /// <summary>The right's lifecycle could not be read: retried, never evaluated as active (Q-IP-4043, fail closed).</summary>
    internal const string SubjectStateUnavailableCode = "rules.subject.unavailable";

    /// <summary>The Q-IP-4043 codes, for the length test (each fits <c>sprk_errorcode</c>, 50).</summary>
    internal static readonly IReadOnlyList<string> SubjectCodes = [SubjectInactiveCode, SubjectStateUnavailableCode];

    /// <summary>The run's execution state when the run was Skipped before evaluation (its right is Closed): nothing was evaluated or executed.</summary>
    internal const string SkippedExecution = "Skipped";

    /// <summary>What the lifecycle read answered.</summary>
    internal enum SubjectState
    {
        /// <summary>Not Closed (Planned, Pending, In force, no lifecycle yet) or no such row: evaluated as before.</summary>
        Evaluate,

        /// <summary>Closed: the run is Skipped.</summary>
        Closed,

        /// <summary>The read faulted: retried.</summary>
        Unavailable,
    }

    /// <summary>
    /// The right's lifecycle, read app-only through <paramref name="entities"/> (the job's service, the BFF's managed identity). Closed only for
    /// <see cref="IpStatus.ClosedLifecycle"/>; a fault is <see cref="SubjectState.Unavailable"/> (its type name is returned for the log).
    /// Cancellation of the job is rethrown.
    /// </summary>
    internal static async Task<(SubjectState State, string? FaultType)> SubjectStateOfAsync(IGenericEntityService entities, Guid rightId, CancellationToken ct)
    {
        Entity row;
        try
        {
            row = await entities.RetrieveAsync(IpCreatingActionColumns.RightTable, rightId, [IpStatus.LifecycleColumn], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return (SubjectState.Evaluate, null);
        }
        catch (Exception ex) when (!IsCancellationOf(ex, ct))
        {
            return (SubjectState.Unavailable, ex.GetType().Name);
        }

        return row.GetAttributeValue<OptionSetValue>(IpStatus.LifecycleColumn)?.Value == IpStatus.ClosedLifecycle
            ? (SubjectState.Closed, null)
            : (SubjectState.Evaluate, null);
    }

    /// <summary>
    /// Q-IP-4043: checks the run's right before anything is read or evaluated, or (<paramref name="resumesStoredPlan"/>) before a stored begun
    /// plan is executed again. Null when the run goes on; otherwise how the delivery ended (complete without executing, or a retryable failure).
    /// </summary>
    private async Task<JobOutcome?> SkipInactiveSubjectAsync(
        JobContract job, RunRecorder recorder, RulesRunState state, IGenericEntityService entities, Guid rightId, bool resumesStoredPlan,
        Stopwatch stopwatch, CancellationToken ct)
    {
        var (subject, faultType) = await SubjectStateOfAsync(entities, rightId, ct).ConfigureAwait(false);
        switch (subject)
        {
            case SubjectState.Evaluate:
                return null;

            case SubjectState.Unavailable:
                _logger.LogWarning(RulesEvaluationEvents.SubjectStateUnavailable,
                    "[RULES-EVAL] run {RunId}: the lifecycle of right {RightId} could not be read ({ExceptionType}, {Code}); nothing evaluated; retried.",
                    state.RunId, rightId, faultType, SubjectStateUnavailableCode);
                return await FailAsync(job, recorder, state, SubjectStateUnavailableCode, retryable: true, stopwatch, ct).ConfigureAwait(false);

            case SubjectState.Closed when resumesStoredPlan:
                // The stored Execution stays (the earlier delivery's effects may exist; MayOverwriteBegunRun holds for this write).
                state.Diagnostics = WithSubjectInactive(state.Diagnostics, state);
                _logger.LogInformation(RulesEvaluationEvents.SubjectInactive,
                    "[RULES-EVAL] run {RunId}: right {RightId} is Closed ({Code}); the stored plan {PlanHash} is not executed again.",
                    state.RunId, rightId, SubjectInactiveCode, state.PlanHash);
                return await CompleteAsync(job, recorder, state, stopwatch, ct).ConfigureAwait(false);

            case SubjectState.Closed:
                state.Diagnostics = [RunDiagnostics.SubjectInactive()];
                state.Execution = new RunExecution(SkippedExecution, SubjectInactiveCode);
                _logger.LogInformation(RulesEvaluationEvents.SubjectInactive,
                    "[RULES-EVAL] run {RunId}: right {RightId} is Closed ({Code}); the run is Skipped: nothing evaluated or executed.",
                    state.RunId, rightId, SubjectInactiveCode);
                return await CompleteAsync(job, recorder, state, stopwatch, ct).ConfigureAwait(false);

            default:
                throw new UnreachableException();
        }
    }

    /// <summary>
    /// The stored diagnostics with <see cref="RunDiagnostics.SubjectInactive"/> added. Room is kept for it under
    /// <see cref="RulesRunState.MaxDiagnostics"/> (the stored ones are review-first, so the last one dropped is the least important), so a
    /// resumed run that stopped always says why.
    /// </summary>
    internal static IReadOnlyList<RunDiagnostic> WithSubjectInactive(IReadOnlyList<RunDiagnostic>? stored, RulesRunState state) =>
        WithLast(stored, RunDiagnostics.SubjectInactive(), state);

    /// <summary><see cref="WithSubjectInactive"/> for any diagnostic that says why a run ended (task 405an).</summary>
    private static IReadOnlyList<RunDiagnostic> WithLast(IReadOnlyList<RunDiagnostic>? stored, RunDiagnostic last, RulesRunState state)
    {
        var kept = RunDiagnostics.ReviewFirst(stored ?? []);
        if (kept.Count >= RulesRunState.MaxDiagnostics)
        {
            kept = kept.Take(RulesRunState.MaxDiagnostics - 1).ToList();
            state.DiagnosticsTruncated = true;
        }

        return [.. kept, last];
    }
}
