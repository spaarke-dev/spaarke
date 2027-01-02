using System.Diagnostics;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using RuleFacts = Spaarke.Rules.Evaluation.FactSnapshot;
using ServedFacts = Sprk.Bff.Api.Services.Rules.Facts.FactSnapshot;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 405o: a check pass, an evaluation of an Action for ONE renewal period. Its pass key (<see cref="RenewalCheckPassKey"/>) names the period, the planner and
/// the fingerprint it was made for. It runs only while both are the right's now, evaluates from the pass's own facts (<see cref="RenewalInputsReader.CheckPassFactsAsync"/>), and applies
/// its period and nothing else (<see cref="PlanExecutionRequest.CheckPeriod"/>).
/// </summary>
/// <remarks>
/// <para><b>Not current is an answer, not computable is a fault.</b> A pass that finds other inputs applies nothing and completes with <see cref="CheckPassNotCurrentCode"/>. While it cannot
/// be told what the inputs are, the delivery is tried again. A pass that had begun is resumed with its stored plan and never asks: the comparison before each write (task 405n) does.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the job evaluates an Action, and the executor takes a check period. (2) Extension: this is a part of the
/// job; it reuses the reader's comparison. (3) Cost of doing nothing: a renewal period that was refused or never made could not be asked for again.</para>
/// </remarks>
public sealed partial class EvaluateActionJobHandler
{
    /// <summary>
    /// The execution code of a check pass that applied nothing, because its planner, period and fingerprint are not the right's now. No other run ever has it: attempts are counted by it
    /// (<see cref="RenewalAttemptRules.AppliedNothing"/>).
    /// </summary>
    internal const string CheckPassNotCurrentCode = "rules.run.check_pass_not_current";

    /// <summary>What a check pass runs with: the slot it is for, and the facts its plan is made from.</summary>
    private sealed record CheckPass(RunCheckPass Applies, RuleFacts Facts);

    /// <summary>
    /// The job of a check pass. The one way to make a pass key of the renewal check (<see cref="CreateJob"/> refuses it), for the check's own starter
    /// (<see cref="RenewalCheckStarter"/>): it is pinned that nothing else calls it (<c>EvaluateActionProducerGuardTests</c>).
    /// </summary>
    /// <param name="actionEventId">The Action the pass evaluates.</param>
    /// <param name="rightId">The Action's right.</param>
    /// <param name="familyId">The family the Action names; a record of the run.</param>
    /// <param name="key">The pass's key.</param>
    /// <param name="correlationId">The starter's correlation id.</param>
    internal static JobContract CreateCheckPassJob(Guid actionEventId, Guid rightId, Guid? familyId, RenewalCheckPassKey key, string correlationId)
    {
        ArgumentNullException.ThrowIfNull(key);
        return JobOf(new EvaluateActionPayload(actionEventId, rightId, familyId, key.ToString()), correlationId);
    }

    /// <summary>
    /// The pass <paramref name="key"/> names, when it is current: the slot of the release whose fingerprint for the key's period is the key's now. <c>IsCurrent</c> null: it cannot be told
    /// now. A read that faults is thrown.
    /// </summary>
    private static async Task<(bool? IsCurrent, CheckPass? Pass)> CheckPassNowAsync(
        RenewalCheckPassKey key, RenewalInputsReader inputs, CompiledRuleIndex index, ServedFacts snapshot, string actionTypeCode, LocalDate baseDate,
        Guid rightId, CancellationToken ct)
    {
        if (key.Planner != RenewalInputsFingerprint.PlannerNumber)
            return (false, null);

        // First: facts that do not agree with the right's rows give a fingerprint of neither.
        if (await inputs.CheckPassFactsAsync(snapshot, rightId, key.Period, ct).ConfigureAwait(false) is not { } facts)
            return (null, null);

        // The question of every later write, asked of the key: is this fingerprint the one of now? The Action's own date counts as in the run's record (RecordAsync), so a pass on an
        // Action with another date than the right's is not current.
        var content = index.Content;
        var now = await inputs.ReadWithFactsAsync(snapshot, index.Key.ContentHash, actionTypeCode, baseDate, rightId, ct).ConfigureAwait(false);
        var recordedFact = content.Catalog.FindActionType(actionTypeCode) is { Kind: CatalogActionKind.Milestone, RecordsFact: { Length: > 0 } fact } ? fact : null;
        var unknown = false;
        foreach (var slot in content.Rules.Where(r => r.Document.RuleType == RuleType.CycleSchedule).Select(r => r.Document.Slot).Distinct(StringComparer.Ordinal))
        {
            var ruleKeys = content.Rules.Where(r => string.Equals(r.Document.Slot, slot, StringComparison.Ordinal)).Select(r => r.Document.RuleKey).Distinct(StringComparer.Ordinal).ToList();
            var asked = new RenewalInputs(
                RenewalInputsFingerprint.TextFormat, key.Planner, actionTypeCode, LocalDatePattern.Iso.Format(baseDate), rightId, recordedFact,
                [new RenewalPeriodInput(ruleKeys[0], slot, key.Period, key.Fingerprint)]);
            switch (RenewalInputsReader.Compare(asked, ruleKeys[0], key.Period, rightId, now).Inputs)
            {
                case RenewalInputsAnswer.Equal:
                    return (true, new CheckPass(new RunCheckPass(slot, ruleKeys), facts));
                case RenewalInputsAnswer.Changed:
                    break;
                default:
                    unknown = true;
                    break;
            }
        }

        return (unknown ? null : false, null);
    }

    /// <summary>Ends a check pass that is not current: nothing is evaluated or applied, and the run says so with <see cref="CheckPassNotCurrentCode"/>.</summary>
    private async Task<JobOutcome> CheckPassNotCurrentAsync(JobContract job, RunRecorder recorder, RulesRunState state, Stopwatch stopwatch, CancellationToken ct)
    {
        state.Execution = new RunExecution(NothingToExecute, CheckPassNotCurrentCode);
        state.Status = RulesRunStatus.CompletedWithDiagnostics;
        if (await recorder.FinishAsync(state, ct).ConfigureAwait(false) == RunWriteOutcome.Written)
        {
            _logger.LogInformation(RulesEvaluationEvents.RunFinished,
                "[RULES-EVAL] run {RunId} finished {Status}: a check pass that is not current ({Code}).", state.RunId, state.Status, CheckPassNotCurrentCode);
        }

        return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
    }

    /// <summary>
    /// The period <paramref name="state"/>'s run is for, on its first delivery and when it is taken up again; null for a run that is no check pass. The period is the pass key's and the rule keys are
    /// those the run holds (<see cref="RulesRunState.CheckPass"/>), whatever its plan holds. A run that holds none applies nothing, never the whole plan.
    /// </summary>
    private static RenewalCheckPeriod? CheckPeriodOf(RulesRunState state) =>
        RenewalCheckPassKey.TryParse(state.PassKey) is { } key ? new RenewalCheckPeriod(CycleMemberKeys.Of(key.Period), state.CheckPass?.RuleKeys ?? []) : null;

    /// <summary>
    /// Whether a check pass recorded its period with another fingerprint than its key's: the right's rows changed after the key was compared. The next delivery compares it again. An entry with
    /// no fingerprint says itself why it has none, and the executor answers it.
    /// </summary>
    private static bool RecordedOtherInputs(RulesRunState state) =>
        state.CheckPass is { } pass && RenewalCheckPassKey.TryParse(state.PassKey) is { } key
        && state.RenewalInputs?.Periods.Any(p => p.Period == key.Period && string.Equals(p.Slot, pass.Slot, StringComparison.Ordinal)
                                                 && p.Fingerprint is { } recorded && !string.Equals(recorded, key.Fingerprint, StringComparison.Ordinal)) == true;
}
