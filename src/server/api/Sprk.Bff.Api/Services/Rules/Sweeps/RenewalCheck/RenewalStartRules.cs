using System.Globalization;
using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>What the renewal check decides for one slot of a right.</summary>
internal enum RenewalStartKind
{
    /// <summary>Nothing to start, and nothing to add to what the check says already.</summary>
    None = 0,

    /// <summary>The Action's own evaluation, which has not run yet.</summary>
    Evaluate,

    /// <summary>The Action's failed run once more: what its plan was made from is still so.</summary>
    Resend,

    /// <summary>A check pass of the period.</summary>
    CheckPass,

    /// <summary>Not now: it is decided again on a later day.</summary>
    Wait,

    /// <summary>A person looks at it. Nothing is started.</summary>
    Show,

    /// <summary>The check started it, and the run has not ended.</summary>
    Started,
}

/// <summary>A kind as the check's table keeps it. Nothing is kept of <see cref="RenewalStartKind.None"/>, and a decision that could not be made has a text of its own.</summary>
internal static class RenewalStartKinds
{
    private const string Unread = "unread";

    private static readonly IReadOnlyDictionary<RenewalStartKind, string> Codes = new Dictionary<RenewalStartKind, string>
    {
        [RenewalStartKind.Evaluate] = "evaluate",
        [RenewalStartKind.Resend] = "resend",
        [RenewalStartKind.CheckPass] = "check_pass",
        [RenewalStartKind.Wait] = "wait",
        [RenewalStartKind.Show] = "show",
        [RenewalStartKind.Started] = "started",
    };

    /// <summary>The ones a later tick acts on: the starts, what was started, and what could not be decided.</summary>
    internal static readonly IReadOnlyList<string> Due =
        [Codes[RenewalStartKind.Evaluate], Codes[RenewalStartKind.Resend], Codes[RenewalStartKind.CheckPass], Codes[RenewalStartKind.Started], Unread];

    internal static string? CodeOf(RenewalStartDecision? decision) => decision is null ? null : decision.IsUnread ? Unread : Codes.GetValueOrDefault(decision.Kind);

    internal static RenewalStartKind? Of(string? code) => code == Unread ? RenewalStartKind.Wait : Codes.Where(c => c.Value == code).Select(c => (RenewalStartKind?)c.Key).SingleOrDefault();
}

/// <summary>The decision about one slot. Ids and codes only.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Code">Why, for <see cref="RenewalStartKind.Wait"/> and <see cref="RenewalStartKind.Show"/>: a code of <see cref="RenewalStartCodes"/>, of the comparison or of the run.</param>
internal sealed record RenewalStartDecision(RenewalStartKind Kind, string? Code = null)
{
    internal static readonly RenewalStartDecision None = new(RenewalStartKind.None);

    /// <summary>The Action to run; set with a start only.</summary>
    public Guid? ActionId { get; init; }

    /// <summary>The pass key to run it with; set with a start only.</summary>
    public string? PassKey { get; init; }

    /// <summary>A start that a person is shown as well: the refusal is repeated.</summary>
    public bool IsShown { get; init; }

    /// <summary>What a person is shown beside the decision: <see cref="RenewalItemCodes.NotNeeded"/>, or null.</summary>
    public string? Beside { get; init; }

    internal bool Starts => Kind is RenewalStartKind.Evaluate or RenewalStartKind.Resend or RenewalStartKind.CheckPass;

    /// <summary>A start after a run that ended because the right's family was not known: it is not counted as made once more (<see cref="RenewalCheckStore.ClaimStartAsync"/>).</summary>
    public bool IsNotCounted { get; init; }

    /// <summary>It was not made, because a read it needs faulted or was not whole.</summary>
    internal bool IsUnread => this is { Kind: RenewalStartKind.Wait, Code: RenewalStartCodes.ReadUnavailable };

    /// <summary>It was not made because of the close records, which hold every right alike: they have the alert, and no right has a finding for it.</summary>
    internal bool IsOfCloseRecords { get; init; }

    /// <summary>A person is to know of it, and has to decide when it stays so. What passes by itself is not among them.</summary>
    internal bool NeedsPerson => Kind == RenewalStartKind.Show || (IsUnread && !IsOfCloseRecords);

    /// <summary>What is kept with the start as how often one was made once more for its inputs since <see cref="Mark"/> (<see cref="RenewalSlotRow.Attempts"/>), this one among them: 0 when a new count
    /// begins with it.</summary>
    public int Resent { get; init; }

    /// <summary>The last run that was applied to the period with other inputs when the start was decided (<see cref="MarkOf"/>). The count belongs to it: after another one it begins anew.</summary>
    public string Mark { get; init; } = NoMark;

    /// <summary>The mark when no run with other inputs was applied to the period.</summary>
    internal const string NoMark = "none";

    /// <summary>The mark of the run: the first 8 hex digits of its id.</summary>
    internal static string MarkOf(Guid? runId) => runId is { } id ? id.ToString("N")[..8] : NoMark;

    /// <summary>The run a start makes or takes up again; null for any other decision. Two decisions with one run are of the same Action and pass key.</summary>
    internal Guid? RunOf(Guid rightId) => ActionId is { } action && PassKey is { } key ? RunRecorder.RunIdFor(action, rightId, key) : null;
}

/// <summary>The codes of a decision that the comparison, a run or the executor does not give.</summary>
internal static class RenewalStartCodes
{
    /// <summary>The right has no Action that may be run for the slot.</summary>
    internal const string NoUsableAction = "rules.check.no_usable_action";

    /// <summary>It has more than one, and nothing says which of them is meant.</summary>
    internal const string SeveralActions = "rules.check.several_actions";

    /// <summary>The attempts for today's inputs are used up: three real ones, or all nine numbers.</summary>
    internal const string AttemptsUsed = "rules.check.attempts_used";

    /// <summary>The Action has as many runs as it can have.</summary>
    internal const string TooManyRuns = "rules.check.too_many_runs";

    /// <summary>A run that ended well was for the period, and what it should have made is not there.</summary>
    internal const string RunCompleted = "rules.check.run_completed";

    /// <summary>The period was planned again, and which Action its newest attempt runs is not known here.</summary>
    internal const string PlannedAgain = "rules.check.planned_again";

    /// <summary>The period and its inputs cannot be written as a pass key.</summary>
    internal const string NoPassKey = "rules.check.no_pass_key";

    /// <summary>A run that may still make what is not there is in progress.</summary>
    internal const string RunInProgress = "rules.check.run_in_progress";

    /// <summary>A check pass of the right has not ended.</summary>
    internal const string PassInProgress = "rules.check.pass_in_progress";

    /// <summary>The attempt of this day is made.</summary>
    internal const string TriedToday = "rules.check.tried_today";

    /// <summary>Another period of the right is due earlier and comes first.</summary>
    internal const string EarlierPeriodFirst = "rules.check.earlier_period_first";

    /// <summary>What a decision needs could not be read.</summary>
    internal const string ReadUnavailable = "rules.check.start_unavailable";

    /// <summary>Tasks were left out when the Action was recorded, and the row that says which ones is not there yet.</summary>
    internal const string TaskChoiceWaiting = "rules.check.task_choice_waiting";

    /// <summary>The record of a close of the right is not as this application wrote it, so which Tasks were left out is not known.</summary>
    internal const string TaskChoiceNotTrusted = "rules.check.task_choice_not_trusted";

    /// <summary>A run has been in progress for days and its last write is not known, so nobody can tell whether it works.</summary>
    internal const string RunLastWriteUnknown = "rules.check.run_last_write_unknown";

    /// <summary>A renewal decision needs the right's family, and it is not known. Once it is, the next pass decides again.</summary>
    internal const string FamilyUnknown = "rules.check.family_unknown";

    /// <summary>Today's instruction decides otherwise than the period's row, and IP keeps the decision the row holds: nothing but a person changes it.</summary>
    internal const string StandingKept = "rules.check.standing_kept";

    /// <summary>The period's row holds a decision, and whose it is can't be told.</summary>
    internal const string StandingNotTold = "rules.check.standing_not_told";

    /// <summary>The period stands abandoned under an instruction, and whether it has open work can't be told.</summary>
    internal const string OpenWorkNotTold = "rules.check.open_work_not_told";
}

/// <summary>What the comparison found for one slot, as the decision takes it.</summary>
internal sealed record RenewalStartSlot
{
    public required string? Slot { get; init; }

    /// <summary>The period the decision is about: the one that is expected, or the newest one that stands abandoned under an instruction (<see cref="IsAbandoned"/>); null when none is.</summary>
    public required int? Period { get; init; }

    /// <summary>The period stands abandoned under an instruction.</summary>
    public bool IsAbandoned { get; init; }

    /// <summary>The abandoned period has neither open work nor its closed record.</summary>
    public bool IsWithoutRecord { get; init; }

    /// <summary>As <see cref="RenewalCheckRecord.ForAPerson"/>.</summary>
    public string? ForAPerson { get; init; }

    /// <summary>As <see cref="RenewalCheckRecord.IsTakenOver"/>.</summary>
    public bool IsTakenOver { get; init; }

    public LocalDate? DueDate { get; init; }

    /// <summary>Today's plan says whether a period is expected. False: it could not be made.</summary>
    public bool IsPlanned { get; init; } = true;

    /// <summary>Today's fingerprint of the slot; null when it could not be computed.</summary>
    public string? Fingerprint { get; init; }

    public IReadOnlyList<RenewalCheckResult> Results { get; init; } = [];

    /// <summary>Why the period was not checked; null when it was.</summary>
    public string? NotChecked { get; init; }

    /// <summary>The period has a newest attempt (<see cref="RenewalCheckSlot.NewestAttempts"/>).</summary>
    public bool PlannedAgain { get; init; }

    /// <summary>The periods of the slot that have a pending held item.</summary>
    public IReadOnlyList<int> HeldPeriods { get; init; } = [];

    /// <summary>What the check started last for the slot; null when it started nothing.</summary>
    public RenewalLastStart? LastStart { get; init; }

    /// <summary>As <see cref="RenewalCheckRight.FamilyIsUnknown"/>.</summary>
    public bool FamilyIsUnknown { get; init; }
}

/// <summary>The Action that may be run for a slot, or why there is none. Exactly one of <paramref name="ActionId"/> and <paramref name="Code"/> is set.</summary>
/// <param name="ActionId">The Action.</param>
/// <param name="TypeCode">Its type.</param>
/// <param name="BaseDate">Its base date.</param>
/// <param name="Code">Why there is none.</param>
/// <param name="IsFault">It could not be read: decided again later.</param>
internal sealed record RenewalUsableAction(Guid? ActionId, string? TypeCode = null, LocalDate? BaseDate = null, string? Code = null, bool IsFault = false);

/// <summary>A run found at the computed id of an attempt.</summary>
/// <param name="Attempt">Its number, 1 to 9.</param>
/// <param name="IsTrusted">The row is this application's own run of that Action, right and pass key.</param>
/// <param name="IsNotReal">It is trusted and applied nothing (<see cref="RenewalAttemptRules.AppliedNothing"/>), or ended for the right's family (<see cref="RenewalAttemptRules.EndedForTheFamily"/>).</param>
internal readonly record struct RenewalAttemptRun(int Attempt, bool IsTrusted, bool IsNotReal);

/// <summary>The count of a slot row for one Action and its inputs: how often a start was made once more since the run <paramref name="Mark"/> names.</summary>
internal readonly record struct RenewalKeptCount(string Mark, int Times);

/// <summary>What was read for the decision about one slot.</summary>
internal sealed record RenewalStartReads
{
    public required Guid RightId { get; init; }

    public required RenewalUsableAction Action { get; init; }

    /// <summary>How many run rows the Action has, and whether one of them is not to be trusted.</summary>
    public RenewalActionRuns OfAction { get; init; } = RenewalActionRuns.None;

    /// <summary>Every trusted evaluation run of the right, in the order they were evaluated.</summary>
    public IReadOnlyList<RenewalKnownRun> Runs { get; init; } = [];

    /// <summary>The runs at the ids of attempts 1 to 9 of the period with today's inputs.</summary>
    public IReadOnlyList<RenewalAttemptRun> Attempts { get; init; } = [];

    /// <summary>How often a start of the Action was made once more for today's inputs, a failed run sent again or a start that left no run, and the mark it was counted from
    /// (<see cref="RenewalStartDecision.Mark"/>); null when no such count is kept.</summary>
    public RenewalKeptCount? Resent { get; init; }
}

/// <summary>
/// spaarke-rules-engine-r1 task 405o: what the renewal check would start for one slot of a right, and what it leaves for a later day or for a person. Pure: it reads nothing, writes
/// nothing and starts nothing.
/// </summary>
/// <remarks>
/// <para><b>Two questions.</b> <see cref="WithoutReads"/> answers all that the comparison decides by itself; only a slot it leaves open needs its Action and its attempts read, for
/// <see cref="Decide"/>. <see cref="OfRight"/> then lets at most one slot of the right start.</para>
/// <para><b>The refusal codes</b> are <see cref="RenewalAttemptRules"/>'s. Two answers of a run stand here, and each gets one check pass for today's inputs: an intent held because its
/// handler was off, which is on again when this is asked, and a period whose raise was left alone because the plan was not of the inputs or the planner of its time
/// (<see cref="OnePass"/>).</para>
/// <para><b>The last word on a period</b> is the newest run that names it, of whichever Action. A run that ended before it planned any period speaks for the periods of its own Action
/// only; while one works, every period of the right waits for it.</para>
/// <para><b>An item that waits for a person</b> answers for its period only when the newest run that speaks for the period ended, and nothing of the period was refused in it: with today's
/// inputs the item is left, otherwise one check pass plans it again. After any other run the code of that run decides, as if there were no item. A run that ended with an item that does not
/// wait any more is shown.</para>
/// <para><b>A row with another due date or other covered periods</b> is brought up to date by the check pass that finds it open (<see cref="IpRenewalPeriodWriter"/> updates an open row
/// and refuses a recorded one). So these two stop a period only after a run that ended well, or one whose recorded inputs are not known to be others than today's.
/// After a run that ended for the right's family they stop nothing.</para>
/// <para><b>A run that ended well</b> is followed by one check pass only when its recorded inputs are known to be others than today's and a Task of the period was never made or the
/// instruction decides otherwise now, or when the period stands abandoned under an instruction without its record. After that pass a person is shown what is still so, by the code the pass
/// itself left the period with when it has one (<see cref="RenewalKnownRun.Review"/>).</para>
/// <para><b>An attempt counts for one change of the inputs.</b> Once a run with other inputs was applied to the period, what was tried before it for today's inputs is done: the next pass has a number
/// that no run has. How often a start was made once more is kept with what it belongs to, today's inputs, the Action and that run (<see cref="RenewalStartDecision.Mark"/>), and counts only while all of
/// them are the same. So since that run there are never more than three. One count is kept for a slot: it ends also when a start for other inputs is made once more.</para>
/// <para><b>A run that made no record because of a row</b> (<see cref="RenewalRunPeriod.NoRecord"/>): while the row keeps the record from being made, nothing is started, no attempt is used, and a person
/// is shown the row's code; when that can't be told, a person is shown that. Once it is settled one pass a day is started, as long as an attempt is left. None of this is asked when today's
/// instruction decides otherwise than the row holds: then the record is not what is missing, and the changed instruction gets its one pass.</para>
/// <para><b>A decision that is not the check's to change</b> (<see cref="RenewalStartSlot.ForAPerson"/>) is shown, whatever else the period lacks.</para>
/// <para><b>What the check started</b> holds every other start of the right until its run has ended; with no run, or one that is not written, for <see cref="RenewalComparison.RunStoppedAfter"/>.
/// Then it counts as failed: the same run is started once more on a later day, and that is counted. A slot has one start a day at most.</para>
/// <para><b>In doubt nothing is started.</b> What could not be read or computed waits with its code; it is never taken for fresh and never for equal.</para>
/// <para><b>The right's family.</b> A renewal decision needs it: while it is not known every period that lacks something waits (<see cref="RenewalStartCodes.FamilyUnknown"/>), and no person is
/// shown that. A run that ended for it is taken up again under its own pass key, so it uses up neither a number nor an attempt, and the right has one such start a day at most.</para>
/// <para>Component justification (CLAUDE.md section 11). (1) Existing: <see cref="RenewalComparison"/> says what is there, and <see cref="RenewalAttemptRules"/> when a refused period is tried
/// again. (2) Extension: the first knows no Action and no attempts, the second no inputs and no failed run. (3) Cost of doing nothing: a missing period is counted and never made.</para>
/// </remarks>
internal static class RenewalStartRules
{
    /// <summary>What a result says that no start may follow, whatever else was found of the period: a thing that was made is gone, or a row or a Task cannot be trusted.</summary>
    private static readonly IReadOnlySet<string> NeverStarted = new HashSet<string>(StringComparer.Ordinal)
    {
        RenewalCheckCodes.Deleted, RenewalCheckCodes.RowIdTaken, RenewalCheckCodes.LookAlikeTask, RenewalCheckCodes.TaskChangedOutside, RenewalCheckCodes.TaskMadeBeforeSeal,
        RenewalCheckCodes.TaskHasNoSeal,
    };

    /// <summary>Of <see cref="NeverStarted"/>, what is said of a Task that cannot be trusted. It does not keep an abandonment from being taken back: the pass decides, under its lock.</summary>
    private static readonly IReadOnlySet<string> OfATask = new HashSet<string>(StringComparer.Ordinal)
    {
        RenewalCheckCodes.LookAlikeTask, RenewalCheckCodes.TaskChangedOutside, RenewalCheckCodes.TaskMadeBeforeSeal, RenewalCheckCodes.TaskHasNoSeal,
    };

    /// <summary>What is said of an open row that a check pass brings up to date.</summary>
    private static readonly IReadOnlySet<string> Updated = new HashSet<string>(StringComparer.Ordinal) { RenewalCheckCodes.OtherDueDate, RenewalCheckCodes.OtherPeriodsCovered };

    /// <summary>The answers of a run that a check pass with today's inputs can change, once.</summary>
    private static readonly IReadOnlySet<string> OnePass = new HashSet<string>(StringComparer.Ordinal)
    {
        ExecutorCodes.HandlerNotAvailable, RaiseRenewalHandler.Codes.SwitchedOff,
        ExecutorCodes.RenewalSuperseded, ExecutorCodes.RenewalPlannerTooOld, ExecutorCodes.RenewalInputsNotComparable,
    };

    /// <summary>What a slot waits for that passes by itself, so that a later period of the right waits behind it. A closed right, a scope and other inputs do not.</summary>
    private static readonly IReadOnlySet<string> PassesByItself = new HashSet<string>(StringComparer.Ordinal)
    {
        RenewalStartCodes.RunInProgress, RenewalStartCodes.PassInProgress, RenewalStartCodes.TriedToday, RenewalStartCodes.ReadUnavailable, RenewalStartCodes.EarlierPeriodFirst,
        RenewalStartCodes.TaskChoiceWaiting, ExecutorCodes.RenewalInputsUnavailable,
    };

    /// <summary>A run in progress whose last write is not known is shown once it was evaluated this long ago.</summary>
    internal static readonly TimeSpan UnknownWriteIsShownAfter = TimeSpan.FromDays(3);

    private const RenewalCheckNext StartNext = RenewalCheckNext.Start | RenewalCheckNext.ByRefusalCode;

    /// <summary>The decision that needs nothing more to be read; null when the slot's Action, runs and attempts are needed.</summary>
    internal static RenewalStartDecision? WithoutReads(RenewalStartSlot slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        return OfPeriod(slot) is { } decision ? WithHeld(decision, slot) : null;
    }

    private static RenewalStartDecision? OfPeriod(RenewalStartSlot slot)
    {
        if (slot.NotChecked is { } notChecked)
            return Wait(notChecked);
        if (slot.Period is not { } period || slot.IsTakenOver)
            return RenewalStartDecision.None;
        if (slot.ForAPerson is { } code)
            return Show(code);

        var missing = slot.IsWithoutRecord || slot.Results.Any(r => r.Period == period && (r.Next & StartNext) != 0);
        var stops = slot.Results.Where(r => (r.Period is null || r.Period == period || r.Code == RenewalCheckCodes.TwoOpenPeriods)
            && r.Next.HasFlag(RenewalCheckNext.Show) && (r.Next & StartNext) == 0
            && !(slot.IsAbandoned && (r.Code == RenewalCheckCodes.OpenTasksLeft || (Differs(slot) && r.Period == period && OfATask.Contains(r.Code)))))
            .ToList(); // the pass decides what becomes of the open Tasks of an abandoned period
        if ((stops.Find(r => NeverStarted.Contains(r.Code)) ?? (missing ? stops.Find(r => !Updated.Contains(r.Code)) : null)) is { } stop)
            return Show(stop.Code);
        if (slot.Results.Any(r => r.Period == period && r.Next.HasFlag(RenewalCheckNext.LookAgain)))
            return Wait(RenewalStartCodes.RunInProgress);
        if (!missing)
            return RenewalStartDecision.None;
        if (slot.FamilyIsUnknown)
            return Wait(RenewalStartCodes.FamilyUnknown);
        if (slot.PlannedAgain)
            return Show(RenewalStartCodes.PlannedAgain);
        return slot.Fingerprint is null ? Wait(ExecutorCodes.RenewalInputsUnavailable) : null;
    }

    /// <summary>An item held for a period that today's plan does not have is shown: alone, or beside the decision about the period that is expected.</summary>
    private static RenewalStartDecision WithHeld(RenewalStartDecision decision, RenewalStartSlot slot) =>
        !slot.IsPlanned || slot.NotChecked is not null || slot.HeldPeriods.All(p => p == slot.Period) ? decision
        : decision.Kind == RenewalStartKind.None ? Show(RenewalItemCodes.NotNeeded)
        : decision with { Beside = RenewalItemCodes.NotNeeded };

    /// <summary>The decision about a slot that <see cref="WithoutReads"/> left open.</summary>
    internal static RenewalStartDecision Decide(RenewalStartSlot slot, RenewalStartReads reads, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(reads);
        if (WithoutReads(slot) is { } decided)
            return decided;
        return WithHeld(new Question(slot, reads, now).Answer(), slot);
    }

    /// <summary>
    /// The decisions of one right together: while a check pass of the right, or anything the check started, has not ended no other start is made, and of several starts only the one due
    /// first stands. A start also
    /// waits for an earlier period that waits for something that passes by itself (<see cref="PassesByItself"/>); one that waits for anything else, or is shown to a person, does not hold a
    /// later one back. What waits for a run in progress whose last write is not known for too long is shown, and nothing else is changed by that.
    /// </summary>
    /// <param name="slots">The slots, each with its own decision.</param>
    /// <param name="runs">The runs of the right; null when nothing differs and none were read: then nothing can be started and nothing is waited for.</param>
    /// <param name="now">The time of the check.</param>
    internal static IReadOnlyDictionary<string, RenewalStartDecision> OfRight(
        IReadOnlyCollection<(RenewalStartSlot Slot, RenewalStartDecision Decision)> slots, IReadOnlyList<RenewalKnownRun>? runs, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(slots);
        bool IsOfOut(RenewalStartSlot slot) => runs is not null && slot.LastStart is { } last && IsOut(last, OfStart(runs, last), now);
        var passRuns = runs?.Any(r => RenewalCheckPassKey.IsClaimedBy(r.State?.PassKey) && IsWorking(r, now)) == true;
        var isOut = slots.Any(s => IsOfOut(s.Slot));
        var isOfToday = runs?.Any(r => IsOfTheFamilyToday(r, slots.Any(s => s.Slot.LastStart?.RunId == r.State?.RunId), now)) == true;
        var isUnknown = runs?.Any(r => IsUnknownForLong(r, now)) == true;
        var waitsFor = passRuns ? RenewalStartCodes.PassInProgress : isOut ? RenewalStartCodes.RunInProgress : isOfToday ? RenewalStartCodes.TriedToday : null;
        var isFirst = true;
        var answers = new Dictionary<string, RenewalStartDecision>(StringComparer.Ordinal);
        foreach (var (slot, decision) in slots.OrderBy(s => s.Slot.DueDate ?? LocalDate.MaxIsoValue).ThenBy(s => s.Slot.Slot, StringComparer.Ordinal))
        {
            var answer = !decision.Starts || (isFirst && waitsFor is null)
                ? decision
                : Wait(waitsFor ?? RenewalStartCodes.EarlierPeriodFirst) with { Beside = decision.Beside };
            if (isUnknown && answer is { Kind: RenewalStartKind.Wait, Code: RenewalStartCodes.RunInProgress or RenewalStartCodes.PassInProgress })
                answer = Show(RenewalStartCodes.RunLastWriteUnknown) with { Beside = decision.Beside };
            else if (answer.Kind != RenewalStartKind.Show && IsOfOut(slot))
                answer = new RenewalStartDecision(RenewalStartKind.Started) { Beside = decision.Beside };
            answers[slot.Slot ?? string.Empty] = answer;
            if (slot.Period is not null && (decision.Starts || (decision.Kind == RenewalStartKind.Wait && PassesByItself.Contains(decision.Code!))))
                isFirst = false;
        }

        return answers;
    }

    /// <summary>Today's instruction decides otherwise of the period than its row holds.</summary>
    private static bool Differs(RenewalStartSlot slot) => slot.Results.Any(r => r.Period == slot.Period && r.Code == RenewalCheckCodes.StandingDiffers);

    private static RenewalStartDecision Wait(string code) => new(RenewalStartKind.Wait, code);

    private static RenewalStartDecision Show(string code) => new(RenewalStartKind.Show, code);

    /// <summary>The run is in progress and was written within the time a run may take. One whose last write is not known is taken for working.</summary>
    private static bool IsWorking(RenewalKnownRun run, DateTimeOffset now) => IsInProgress(run) && !(run.LastWrittenAt is { } written && now - written >= RenewalComparison.RunStoppedAfter);

    private static bool IsInProgress(RenewalKnownRun run) => run.State?.Status == RulesRunStatus.InProgress;

    /// <summary>The run was made by the check, a check pass or what it started for a slot, and it ended today because the right's family was not known.</summary>
    private static bool IsOfTheFamilyToday(RenewalKnownRun run, bool isLastStart, DateTimeOffset now) =>
        RenewalAttemptRules.IsOfTheFamily(run.FailedWith) && (isLastStart || RenewalCheckPassKey.TryParse(run.State?.PassKey) is not null)
        && run.LastWrittenAt is { } written && written.UtcDateTime.Date >= now.UtcDateTime.Date;

    private static bool IsUnknownForLong(RenewalKnownRun run, DateTimeOffset now) => IsInProgress(run) && run.LastWrittenAt is null
        && !(DateTimeOffset.TryParse(run.StartedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var evaluated) && now - evaluated < UnknownWriteIsShownAfter);

    private static (bool InProgress, DateTimeOffset? LastWrittenAt)? OfStart(IReadOnlyList<RenewalKnownRun> runs, RenewalLastStart last) =>
        runs.FirstOrDefault(r => r.State?.RunId == last.RunId) is { } run ? (IsInProgress(run), run.LastWrittenAt) : null;

    /// <summary>
    /// What the check started has not ended, as far as its <paramref name="run"/> says; null: there is no such run. A run in progress is out as long as it is taken for working. Until
    /// <see cref="RenewalComparison.RunStoppedAfter"/> after the start, so is one that is not there, or that was not written since.
    /// </summary>
    internal static bool IsOut(RenewalLastStart last, (bool InProgress, DateTimeOffset? LastWrittenAt)? run, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(last);
        if (run is { InProgress: true } of && !(of.LastWrittenAt is { } at && now - at >= RenewalComparison.RunStoppedAfter))
            return true;
        return now - last.On < RenewalComparison.RunStoppedAfter && !(run is { LastWrittenAt: { } written } && written >= last.On);
    }

    /// <summary>One slot whose expected period lacks something, with everything that was read for it.</summary>
    private sealed class Question(RenewalStartSlot slot, RenewalStartReads reads, DateTimeOffset now)
    {
        private RenewalAttemptCount _attempts;

        /// <summary>The last run that was applied to the period with other inputs, as the count is marked with it (<see cref="RenewalStartDecision.MarkOf"/>).</summary>
        private string _mark = RenewalStartDecision.NoMark;

        /// <summary>How often a start was made once more for today's inputs since that run.</summary>
        private int _resent;

        private string Slot => slot.Slot!;

        private int Period => slot.Period!.Value;

        private string Fingerprint => slot.Fingerprint!;

        /// <summary>The real attempts for today's inputs, a run that was sent again among them.</summary>
        private int Real => _attempts.Real + _resent;

        /// <summary>No run was made with today's inputs: none was tried, or what was started left none.</summary>
        private bool NothingRan => _attempts.Real == 0
            && (_resent == 0 || (slot.LastStart is { } last && OfStart(reads.Runs, last) is null) || (!IsLastOfToday && !reads.Runs.Any(r => r.ActionId == reads.Action.ActionId && IsSamePlan(r))));

        internal RenewalStartDecision Answer()
        {
            // The runs up to the last one that was applied to the period with other inputs: what they tried is done. Their numbers stay used.
            var before = reads.Runs.Take(1 + reads.Runs.Select((run, at) => (run, at)).Where(r => IsAppliedWithOtherInputs(r.run)).Select(r => r.at).DefaultIfEmpty(-1).Max()).ToList();
            var done = before.Select(AttemptOf).OfType<int>().ToHashSet();
            _attempts = RenewalAttemptRules.Count(reads.Attempts.Select(a => (a.Attempt, a.IsNotReal || done.Contains(a.Attempt))));
            _mark = RenewalStartDecision.MarkOf(before.LastOrDefault()?.State?.RunId);
            _resent = reads.Resent is { } kept && kept.Mark == _mark ? kept.Times : 0;
            return Counted(OnceADay(OfTheSlot()));
        }

        /// <summary>The start with its count. A check pass that left no run is an attempt too, and the Action's own evaluation is none, as when it ran; after three no other one is made. Started again
        /// with no run to show for it, it is shown. A start after a run that ended for the right's family is not counted.</summary>
        private RenewalStartDecision Counted(RenewalStartDecision decision)
        {
            if (!decision.Starts)
                return decision;
            if (decision.IsNotCounted)
                return decision with { Resent = _resent, Mark = _mark };
            var isResend = decision.Kind == RenewalStartKind.Resend;
            var leftNoRun = !isResend && LeftNoRun(decision);
            if ((decision.Kind == RenewalStartKind.Evaluate ? _resent : Real + (leftNoRun ? 1 : 0)) >= RenewalAttemptRules.MaxRealAttempts)
                return Show(RenewalStartCodes.AttemptsUsed);
            return decision with { IsShown = decision.IsShown || leftNoRun, Resent = _resent + (isResend || leftNoRun ? 1 : 0), Mark = _mark };
        }

        /// <summary>The start was made before and left no run: it is the last one, or a count is kept for today's inputs and the last one was for others, so that nothing says what was counted. A count
        /// that is kept from another mark says that the last one was made before this mark.</summary>
        private bool LeftNoRun(RenewalStartDecision decision) =>
            slot.LastStart is { } last && !(reads.Resent is { } kept && kept.Mark != _mark) && (decision.RunOf(reads.RightId) == last.RunId || (decision.Kind == RenewalStartKind.CheckPass && _resent > 0 && !IsLastOfToday));

        /// <summary>What was started last is the Action's own evaluation, or a check pass of the period for today's inputs.</summary>
        private bool IsLastOfToday => slot.LastStart is { } last && reads.Action.ActionId is { } action && Enumerable.Range(1, RenewalCheckPassKey.MaxAttempt)
            .Select(n => RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber, Period, Fingerprint, n)?.ToString()).OfType<string>().Append(EvaluateActionJobHandler.DefaultPassKey)
            .Any(key => RunRecorder.RunIdFor(action, reads.RightId, key) == last.RunId);

        /// <summary>The run was applied to the period, and its inputs are known to be others than today's.</summary>
        private bool IsAppliedWithOtherInputs(RenewalKnownRun run) => run.Applied && run.Periods.ContainsKey((Slot, Period)) && !IsNotCurrent(run) && LeavesItToTheItem(run) && IsChanged(run);

        /// <summary>The number of the attempt the run is for today's inputs; null when it is none.</summary>
        private int? AttemptOf(RenewalKnownRun run) => run.ActionId == reads.Action.ActionId && IsPassOfToday(run) ? RenewalCheckPassKey.TryParse(run.State?.PassKey)!.Attempt : null;

        /// <summary>On the day of the last start no other one is made for the slot: whether today's inputs were tried on that day too is not kept.</summary>
        private RenewalStartDecision OnceADay(RenewalStartDecision decision) =>
            decision.Starts && slot.LastStart is { } last && last.On.UtcDateTime.Date >= now.UtcDateTime.Date ? Wait(RenewalStartCodes.TriedToday) : decision;

        private RenewalStartDecision OfTheSlot()
        {
            var decision = OfTheRuns();
            if (slot.Results.FirstOrDefault(r => r.Period == Period && Updated.Contains(r.Code)) is not { } row)
                return decision;

            // One pass brings the row up to date, when a run that did not end well for the period had other inputs, or ended for the right's family. Else a person looks at the row.
            if (RenewalAttemptRules.IsOfTheFamily(Last?.FailedWith))
                return decision;
            if (NothingRan && Last is { } last && CodeOf(last) is not null && IsChanged(last))
                return decision;
            return decision is { Kind: RenewalStartKind.Wait, Code: RenewalStartCodes.RunInProgress or RenewalStartCodes.ReadUnavailable } ? decision : Show(row.Code);
        }

        private RenewalStartDecision OfTheRuns()
        {
            var isAnswered = slot.HeldPeriods.Contains(Period) && (Last is not { } newest || LeavesItToTheItem(newest));
            if (reads.Action.ActionId is not { } action)
                return reads.Action.IsFault ? Wait(reads.Action.Code!) : isAnswered && IsItemOfToday() ? RenewalStartDecision.None : Show(reads.Action.Code!);

            var own = reads.Runs.Where(r => r.ActionId == action).ToList();
            if (reads.OfAction.HasUntrusted || reads.Attempts.Any(a => !a.IsTrusted))
                return Show(RunRecorder.TamperedCode);
            if (own.Exists(r => r.State is { PlanStored: true } state && EvaluateActionJobHandler.StoredPlanOf(state) is null))
                return Show(EvaluateActionJobHandler.PlanLostCode);
            if (reads.Runs.Any(r => IsWorking(r, now) && (r.ActionId == action || NamesThePeriod(r) || EndedBeforeAnyPeriod(r))))
                return Wait(RenewalStartCodes.RunInProgress);
            if (isAnswered)
                return IsItemOfToday() ? RenewalStartDecision.None : OnlyOnce(Show(ExecutorCodes.HeldItemNotUpdated)) ?? Start(action, own, null);

            if (Last is not { } last)
                return NothingRan ? Start(action, own, null) : Show(RenewalStartCodes.RunCompleted);

            if (CodeOf(last) is not { } code)
            {
                var isLeftToAPass = slot.Results.Any(r => r.Period == Period && r.Code is RenewalCheckCodes.TaskMissing or RenewalCheckCodes.StandingDiffers);
                var said = Show(last.Review ?? RenewalStartCodes.RunCompleted);
                if (slot.IsWithoutRecord && !Differs(slot) && last.Evidence?.Periods.GetValueOrDefault((Slot, Period))?.NoRecord is { } why)
                {
                    if (why.Stands is { } row)
                        return Show(row);
                    if (why.IsNotTold)
                        return Show(RenewalStartCodes.OpenWorkNotTold);
                    if (why.IsSettled && !IsChanged(last))
                    {
                        return Real >= RenewalAttemptRules.MaxRealAttempts ? Show(RenewalStartCodes.AttemptsUsed)
                            : IsAnAttempt(last) && IsOfThisDay(last) ? Wait(RenewalStartCodes.TriedToday)
                            : Start(action, own, null);
                    }
                }

                return slot.IsWithoutRecord || (isLeftToAPass && IsChanged(last)) ? OnlyOnce(said) ?? Start(action, own, null) : said;
            }

            var ended = last.FailedWith is not null || IsInProgress(last);
            return Refusal(last, code) ?? Start(action, own, ended ? last : null) with { IsShown = IsPassing(last, code) && RenewalAttemptRules.IsShown(CountedAs(last, code), Real) };
        }

        /// <summary>The newest run that speaks for the period: one that names it, of whichever Action, or one of the usable Action that ended before it planned any. A pass that applied nothing
        /// says nothing of the period.</summary>
        private RenewalKnownRun? Last => reads.Runs.LastOrDefault(r => (NamesThePeriod(r) || (r.ActionId == reads.Action.ActionId && EndedBeforeAnyPeriod(r))) && !IsNotCurrent(r));

        /// <summary>Why the run did not end well for the period; null when it did.</summary>
        private string? CodeOf(RenewalKnownRun run) => IsInProgress(run) ? RenewalComparison.RunNotFinishedReason : run.FailedWith ?? RefusalOf(run);

        /// <summary>The run ended, and nothing of the period was refused in it: its parts were made, were there, or wait for a person.</summary>
        private bool LeavesItToTheItem(RenewalKnownRun run) => !IsInProgress(run) && run.FailedWith is null
            && (run.Evidence is not { } said || (said.Periods.TryGetValue((Slot, Period), out var of) ? (of.NotRaised ?? of.Refused) is null : said.RefusalCode is null));

        /// <summary>The newest inputs that a run recorded for the period are today's, under today's planner: so is the item that waits for a person.</summary>
        private bool IsItemOfToday() => reads.Runs.LastOrDefault(r => r.State?.RenewalInputs?.Periods.Any(IsOfThePeriod) == true) is { } run && IsOfToday(InputsOf(run));

        /// <summary>Why the period is not started after <paramref name="last"/>, which ended with <paramref name="code"/>; null when it is.</summary>
        private RenewalStartDecision? Refusal(RenewalKnownRun last, string code)
        {
            if (OnePass.Contains(code))
                return OnlyOnce(Show(code));
            if (IsPassing(last, code))
            {
                return !RenewalAttemptRules.MayRepeat(CountedAs(last, code), Real) ? Show(RenewalStartCodes.AttemptsUsed)
                    : IsAnAttempt(last) && IsOfThisDay(last) ? Wait(RenewalStartCodes.TriedToday)
                    : null;
            }

            return RenewalAttemptRules.NextOf(code) switch
            {
                RenewalNextAttempt.WhenTheRightIsOpen or RenewalNextAttempt.WhenTheScopeChanges => OnlyOnce(Wait(code)), // both are so today, or no period would be expected
                RenewalNextAttempt.WhenTheInputsChange => IsChanged(last) ? OnlyOnce(Wait(code)) : Wait(code),
                _ => Show(code),
            };
        }

        /// <summary>One real attempt for today's inputs, and <paramref name="otherwise"/> once it is made.</summary>
        private RenewalStartDecision? OnlyOnce(RenewalStartDecision otherwise) =>
            NothingRan ? null : Real >= RenewalAttemptRules.MaxRealAttempts ? Show(RenewalStartCodes.AttemptsUsed) : otherwise;

        /// <summary>The refusal passes by itself, or the run stopped before it ended.</summary>
        private static bool IsPassing(RenewalKnownRun last, string code) => RenewalAttemptRules.NextOf(CountedAs(last, code)) == RenewalNextAttempt.OnceADay;

        /// <summary>The refusal code the attempts are counted by. A run that stopped before it ended has none, and counts as one whose lease ended.</summary>
        private static string CountedAs(RenewalKnownRun last, string code) => IsInProgress(last) ? IpRenewalPeriodRules.LeaseLostCode : code;

        private RenewalStartDecision Start(Guid action, List<RenewalKnownRun> own, RenewalKnownRun? ended)
        {
            // One more run would be one too many to read, and then nothing could be said of the right.
            if (reads.OfAction.Count >= RunRecorder.MaxRunsOfAction)
                return Show(RenewalStartCodes.TooManyRuns);
            if (own.Count == 0 && !slot.IsAbandoned)
                return new(RenewalStartKind.Evaluate) { ActionId = action, PassKey = EvaluateActionJobHandler.DefaultPassKey };
            var isOfTheFamily = ended is not null && RenewalAttemptRules.IsOfTheFamily(ended.FailedWith);
            if (_attempts.Next is null && !isOfTheFamily)
                return Show(RenewalStartCodes.AttemptsUsed);
            if (ended is { State: { } state } && ended.ActionId == action && (IsSamePlan(ended) || (isOfTheFamily && IsUnplannedPassOfToday(ended)))
                && (state.PassKey == EvaluateActionJobHandler.DefaultPassKey || RenewalCheckPassKey.TryParse(state.PassKey) is not null))
            {
                return new(RenewalStartKind.Resend) { ActionId = action, PassKey = state.PassKey, IsNotCounted = isOfTheFamily };
            }

            if (_attempts.Next is not { } next)
                return Show(RenewalStartCodes.AttemptsUsed);
            return RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber, Period, Fingerprint, next) is { } key
                ? new(RenewalStartKind.CheckPass) { ActionId = action, PassKey = key.ToString() }
                : Show(RenewalStartCodes.NoPassKey);
        }

        private bool IsOfThisDay(RenewalKnownRun run) => run.LastWrittenAt is { } written && written.UtcDateTime.Date >= now.UtcDateTime.Date;

        /// <summary>The run is a check pass of the period for today's inputs and planner that planned nothing: it is evaluated from the beginning when it is taken up again.</summary>
        private bool IsUnplannedPassOfToday(RenewalKnownRun run) => !run.HasPlan && IsPassOfToday(run);

        /// <summary>The run is a check pass of the period for today's inputs and planner.</summary>
        private bool IsPassOfToday(RenewalKnownRun run) => RenewalCheckPassKey.TryParse(run.State?.PassKey) is { } key
            && key.Planner == RenewalInputsFingerprint.PlannerNumber && key.Period == Period && string.Equals(key.Fingerprint, Fingerprint, StringComparison.Ordinal);

        /// <summary>The run planned the period, or is a check pass of it.</summary>
        private bool NamesThePeriod(RenewalKnownRun run) =>
            RenewalCheckPassKey.TryParse(run.State?.PassKey) is { } key
                ? key.Period == Period && (run.State!.CheckPass is not { } pass || pass.Slot == Slot)
                : run.Periods.ContainsKey((Slot, Period));

        /// <summary>The run, which is no check pass, ended or stands before it planned any period.</summary>
        private bool EndedBeforeAnyPeriod(RenewalKnownRun run) =>
            RenewalCheckPassKey.TryParse(run.State?.PassKey) is null && run.Periods.Count == 0 && !run.HasPlan
            && (run.FailedWith is not null || IsInProgress(run) || RefusalOf(run) is not null);

        /// <summary>Why the run did not make the period: the code its raise was left alone with, else the one the comparison is told. Beside an item that waits, what was refused comes before
        /// what waits.</summary>
        private string? RefusalOf(RenewalKnownRun run) =>
            run.Evidence is not { } said ? null
            : !said.Periods.TryGetValue((Slot, Period), out var of) ? said.RefusalCode
            : of.NotRaised ?? (slot.HeldPeriods.Contains(Period) ? of.Refused : null) ?? of.RefusalCode;

        private static bool IsNotCurrent(RenewalKnownRun run) => run.State?.Execution?.Code == EvaluateActionJobHandler.CheckPassNotCurrentCode;

        private bool IsAnAttempt(RenewalKnownRun run) => _resent > 0 || (slot.LastStart is { } last && last.RunId == run.State?.RunId) || RenewalCheckPassKey.TryParse(run.State?.PassKey) is not null;

        /// <summary>What the run recorded for the period; null when it recorded nothing a fingerprint can be compared with.</summary>
        private (RenewalInputs Inputs, string Fingerprint)? InputsOf(RenewalKnownRun run) =>
            run.State?.RenewalInputs is { } inputs && RenewalInputsReader.IsComparable(inputs)
            && inputs.Periods.FirstOrDefault(p => IsOfThePeriod(p))?.Fingerprint is { } recorded
                ? (inputs, recorded)
                : null;

        /// <summary>The same facts under the same planner. Equal facts under another planner are not the same plan.</summary>
        private bool IsOfToday((RenewalInputs Inputs, string Fingerprint)? recorded) =>
            recorded is { } of && of.Inputs.PlannerNumber == RenewalInputsFingerprint.PlannerNumber && string.Equals(of.Fingerprint, Fingerprint, StringComparison.Ordinal);

        /// <summary>Today's inputs are known to be others than the run's. Without inputs on the run nobody can say so.</summary>
        private bool IsChanged(RenewalKnownRun run) => InputsOf(run) is { } inputs && !IsOfToday(inputs);

        private bool IsOfThePeriod(RenewalPeriodInput input) => input.Period == Period && string.Equals(input.Slot, Slot, StringComparison.Ordinal);

        /// <summary>The run's plan was made from what is so today, and its Action is as it was.</summary>
        private bool IsSamePlan(RenewalKnownRun run) =>
            InputsOf(run) is { } recorded && IsOfToday(recorded)
            && recorded.Inputs.ActionTypeCode == reads.Action.TypeCode && recorded.Inputs.ActionRightId == reads.RightId
            && reads.Action.BaseDate is { } date && recorded.Inputs.ActionBaseDate == NodaTime.Text.LocalDatePattern.Iso.Format(date);
    }
}
