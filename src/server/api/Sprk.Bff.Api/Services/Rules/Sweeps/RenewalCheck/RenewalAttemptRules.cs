using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>When a renewal period whose attempt was refused is attempted again. Closed.</summary>
internal enum RenewalNextAttempt
{
    /// <summary>Not by the check: a person decides.</summary>
    ByAPerson = 0,

    /// <summary>On a later day, <see cref="RenewalAttemptRules.MaxRealAttempts"/> real attempts at most for one fingerprint.</summary>
    OnceADay,

    /// <summary>Once the right is open and active.</summary>
    WhenTheRightIsOpen,

    /// <summary>Once the period's fingerprint is another one.</summary>
    WhenTheInputsChange,

    /// <summary>Once the right's renewal scope is another one.</summary>
    WhenTheScopeChanges,

    /// <summary>Once more when a person has completed the finding.</summary>
    WhenTheFindingIsCompleted,
}

/// <summary>The attempts of one Action's period under one fingerprint, as their run rows tell them.</summary>
/// <param name="Highest">The highest attempt number that has a run; 0 when none has.</param>
/// <param name="Real">How many attempts were real: every one but those that applied nothing (<see cref="RenewalAttemptRules.AppliedNothing"/>) or ended because the right's family was not
/// known (<see cref="RenewalAttemptRules.EndedForTheFamily"/>).</param>
internal readonly record struct RenewalAttemptCount(int Highest, int Real)
{
    /// <summary>The number of the next attempt; null when all numbers are used, and then a person is told.</summary>
    internal int? Next => Highest < RenewalCheckPassKey.MaxAttempt ? Highest + 1 : null;
}

/// <summary>
/// spaarke-rules-engine-r1 task 405o: when a renewal period that was refused is attempted again, by its refusal code, and how attempts are counted. Pure: whether the right is
/// open, what day it is and what changed is the caller's to know.
/// </summary>
/// <remarks>
/// <para>The table says WHETHER and WHEN a refused period is attempted again. For a run that ended Failed the starter decides HOW: the same run sent again while its inputs are equal, else a
/// new pass.</para>
/// <para><b>The right's family.</b> A renewal decision needs it. A refusal with one of its two codes (<see cref="IsOfTheFamily"/>) uses up no attempt and shows nobody the period by itself: once
/// the family is known the period is attempted again, once a day at most, however often it was refused.</para>
/// <para>Component justification (CLAUDE.md section 11). (1) Existing: <see cref="RenewalComparison"/> says that the refusal code decides, and leaves the code to its caller. (2) Extension: IP's
/// codes say whether a write is retried at once, which is another question. (3) Cost of doing nothing: a refused period would be tried without end, or never again.</para>
/// </remarks>
internal static class RenewalAttemptRules
{
    /// <summary>The most real attempts the check makes for one fingerprint while the refusal is a passing one.</summary>
    internal const int MaxRealAttempts = 3;

    /// <summary>
    /// Every code the table names. <see cref="IpRenewalPeriodRules.ClosedPeriodReplannedCode"/> is not among them: it is a warning beside a period that was answered, never why
    /// one was refused.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, RenewalNextAttempt> ByCode = new Dictionary<string, RenewalNextAttempt>(StringComparer.Ordinal)
    {
        [IpRenewalPeriodRules.BusyCode] = RenewalNextAttempt.OnceADay,
        [IpRenewalPeriodRules.LeaseLostCode] = RenewalNextAttempt.OnceADay,
        [IpRenewalPeriodRules.ChangedCode] = RenewalNextAttempt.OnceADay,
        [IpRenewalPeriodRules.StandingPendingCode] = RenewalNextAttempt.OnceADay,
        [IpRenewalPeriodRules.UnavailableCode] = RenewalNextAttempt.OnceADay,
        [IpRenewalPeriodRules.FamilyUnknownCode] = RenewalNextAttempt.OnceADay,

        // A read or a claim that faulted: it passes too.
        [IpRenewalPeriodRules.ReinstatementUnavailableCode] = RenewalNextAttempt.OnceADay,
        [ExecutorCodes.RenewalLeaseUnavailable] = RenewalNextAttempt.OnceADay,
        [ExecutorCodes.RenewalInputsUnavailable] = RenewalNextAttempt.OnceADay,
        [ExecutorCodes.PeriodTasksUnread] = RenewalNextAttempt.OnceADay,
        [ExecutorCodes.TaskChoiceUnavailable] = RenewalNextAttempt.OnceADay,
        [ExecutorCodes.ClaimFault] = RenewalNextAttempt.OnceADay,
        [EvaluateActionJobHandler.FamilyUnreadableCode] = RenewalNextAttempt.OnceADay,
        [PlanExecutor.OfficeZoneCalendarsUnavailableCode] = RenewalNextAttempt.OnceADay,
        [RaiseRenewalHandler.Codes.RowUnavailable] = RenewalNextAttempt.OnceADay,
        [RaiseRenewalHandler.Codes.MistakeUnavailable] = RenewalNextAttempt.OnceADay,

        // A fault the evaluation job tries again itself, and ends the run Failed with on its last delivery.
        [EvaluateActionJobHandler.RunFaultCode] = RenewalNextAttempt.OnceADay,
        [EvaluateActionJobHandler.FactsFaultCode] = RenewalNextAttempt.OnceADay,
        [EvaluateActionJobHandler.SettingsUnavailableCode] = RenewalNextAttempt.OnceADay,
        [EvaluateActionJobHandler.SubjectStateUnavailableCode] = RenewalNextAttempt.OnceADay,
        [EvaluateActionJobHandler.BaseDateUnavailableCode] = RenewalNextAttempt.OnceADay,
        [EvaluateActionJobHandler.CandidateUnavailableCode] = RenewalNextAttempt.OnceADay,
        [EvaluateActionJobHandler.ReleaseNoneCode] = RenewalNextAttempt.OnceADay,
        [EvaluateActionJobHandler.ReleasePendingCode] = RenewalNextAttempt.OnceADay,
        [EvaluateActionJobHandler.ReleaseUnavailableCode] = RenewalNextAttempt.OnceADay,
        [ReleaseImportErrors.UnknownMarker] = RenewalNextAttempt.OnceADay,
        [TaskMissedRegardingCodes.Unavailable] = RenewalNextAttempt.OnceADay,
        [CompletionRegardingCodes.Unavailable] = RenewalNextAttempt.OnceADay,
        [EngineOpenBlockCodes.Unavailable] = RenewalNextAttempt.OnceADay,
        [EvaluateActionJobHandler.ExecutorFaultCode] = RenewalNextAttempt.OnceADay,
        [EvaluateActionJobHandler.ExecutorFailedCode] = RenewalNextAttempt.OnceADay,
        [EngineEventCreator.EventTypeReadFailedCode] = RenewalNextAttempt.OnceADay,

        [IpRenewalPeriodRules.RightClosedCode] = RenewalNextAttempt.WhenTheRightIsOpen,
        [EvaluateActionJobHandler.SubjectInactiveCode] = RenewalNextAttempt.WhenTheRightIsOpen,
        [IpRenewalPeriodRules.PeriodNotOpenCode] = RenewalNextAttempt.WhenTheInputsChange,
        [IpRenewalPeriodRules.ScopeOffCode] = RenewalNextAttempt.WhenTheScopeChanges,
        [IpRenewalPeriodRules.OwnerUnresolvedCode] = RenewalNextAttempt.WhenTheFindingIsCompleted,

        [IpRenewalPeriodRules.RightUnavailableCode] = RenewalNextAttempt.ByAPerson,
        [IpRenewalPeriodRules.PeriodRecordedCode] = RenewalNextAttempt.ByAPerson,
        [IpRenewalPeriodRules.AfterAbandonCode] = RenewalNextAttempt.ByAPerson,
        [IpRenewalPeriodRules.IdForeignCode] = RenewalNextAttempt.ByAPerson,
        [IpRenewalPeriodRules.PayloadInvalidCode] = RenewalNextAttempt.ByAPerson,
        [IpRenewalPeriodRules.DesignItemUnsupportedCode] = RenewalNextAttempt.ByAPerson,
        [ExecutorCodes.ClaimHolderUnverified] = RenewalNextAttempt.ByAPerson,
    };

    /// <summary>When a period refused with <paramref name="refusalCode"/> is attempted again. A code the table does not name, and none, is for a person.</summary>
    internal static RenewalNextAttempt NextOf(string? refusalCode) => refusalCode is null ? RenewalNextAttempt.ByAPerson : ByCode.GetValueOrDefault(refusalCode, RenewalNextAttempt.ByAPerson);

    /// <summary>The refusal says that the right's family is not known: IP's own, or that of an evaluation whose facts could not be read for it.</summary>
    internal static bool IsOfTheFamily(string? refusalCode) => refusalCode is IpRenewalPeriodRules.FamilyUnknownCode or EvaluateActionJobHandler.FamilyUnreadableCode;

    /// <summary>Whether a person is shown the period after <paramref name="realAttempts"/> real attempts, the last refused with <paramref name="refusalCode"/>: a passing refusal from
    /// its first repeat, a closed right, changed inputs, a scope that is off and a family that is not known not.</summary>
    internal static bool IsShown(string? refusalCode, int realAttempts) => NextOf(refusalCode) switch
    {
        RenewalNextAttempt.OnceADay => realAttempts > 1 && !IsOfTheFamily(refusalCode),
        RenewalNextAttempt.WhenTheRightIsOpen or RenewalNextAttempt.WhenTheInputsChange or RenewalNextAttempt.WhenTheScopeChanges => false,
        _ => true,
    };

    /// <summary>Whether the check may make another real attempt for the same fingerprint, on a later day. After a refusal for the family it always may.</summary>
    internal static bool MayRepeat(string? refusalCode, int realAttempts) =>
        NextOf(refusalCode) == RenewalNextAttempt.OnceADay && (realAttempts < MaxRealAttempts || IsOfTheFamily(refusalCode));

    /// <summary>
    /// Whether <paramref name="run"/> is a check pass that applied nothing because it was not current when it ran. Told only by its own code
    /// (<see cref="EvaluateActionJobHandler.CheckPassNotCurrentCode"/>) on a trusted, finished run of <paramref name="key"/>; never by Tasks that are not there, or by time.
    /// </summary>
    internal static bool AppliedNothing(StoredRun run, Guid actionEventId, Guid rightId, RenewalCheckPassKey key)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(key);
        return run.Status == RulesRunStatus.CompletedWithDiagnostics
               && RunRecorder.IsTrustedRunOf(run, actionEventId, rightId, key.ToString())
               && run.State!.Execution is { State: EvaluateActionJobHandler.NothingToExecute, Code: EvaluateActionJobHandler.CheckPassNotCurrentCode };
    }

    /// <summary>Whether <paramref name="run"/> is a check pass of <paramref name="key"/> that ended Failed because the right's family was not known: told by its code on a trusted run only.</summary>
    internal static bool EndedForTheFamily(StoredRun run, Guid actionEventId, Guid rightId, RenewalCheckPassKey key)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(key);
        return run.Status == RulesRunStatus.Failed
               && RunRecorder.IsTrustedRunOf(run, actionEventId, rightId, key.ToString())
               && IsOfTheFamily(run.State!.ErrorCode ?? run.State.Execution?.Code);
    }

    /// <summary>The count of the runs found under attempts 1 to 9, each with whether it is no real attempt. A number without a run below one that has is used all the same.</summary>
    internal static RenewalAttemptCount Count(IEnumerable<(int Attempt, bool IsNotReal)> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var (highest, real) = (0, 0);
        foreach (var (attempt, isNotReal) in runs)
        {
            highest = Math.Max(highest, attempt);
            real += isNotReal ? 0 : 1;
        }

        return new RenewalAttemptCount(highest, real);
    }
}
