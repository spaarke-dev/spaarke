using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>What the caller does with a result. Closed: there is no "close", because the renewal check never closes a renewal Task.</summary>
[Flags]
internal enum RenewalCheckNext
{
    /// <summary>Nothing: count it.</summary>
    None = 0,

    /// <summary>Show it to a person.</summary>
    Show = 1,

    /// <summary>Start an evaluation of the period.</summary>
    Start = 2,

    /// <summary>Look again on the next pass: a run is still working.</summary>
    LookAgain = 4,

    /// <summary>Start again or show, by <see cref="RenewalCheckResult.Reason"/>, the run's own refusal code (task 405o owns that table).</summary>
    ByRefusalCode = 8,

    /// <summary>Count it as a fault as well.</summary>
    CountAsFault = 16,
}

/// <summary>
/// The closed set of results of <see cref="RenewalComparison"/>, as stable codes (stored by 405l, worded by 405m, acted on by 405o). A code never
/// changes its text or its meaning; a new one is added here and to <see cref="NextOf"/>.
/// </summary>
internal static class RenewalCheckCodes
{
    /// <summary>What is stored agrees with the expected period.</summary>
    internal const string Equal = "equal";

    /// <summary>No period is expected and nothing is left over. The reason is an <see cref="ExpectedRenewalCodes"/> code, or <see cref="RenewalComparison.RightClosedReason"/>.</summary>
    internal const string NothingDue = "nothing_due";

    /// <summary>
    /// No renewal rule covers the right (<see cref="ExpectedRenewalCodes.NoRule"/>, the reason), and nothing is left over (task 405am). Counted per office, and neither a
    /// finding nor a Task. Said of the right as a whole: a slot by itself that has no rule, or whose rule does not match, is <see cref="NothingDue"/>.
    /// </summary>
    internal const string NoRenewalRule = "no_renewal_rule";

    /// <summary>
    /// IP has no row for the expected period, or the period was planned again and has no run yet, and no run explains it. It is never said of a period
    /// whose row is open in IP and one of whose Tasks is not there: that is <see cref="Deleted"/> or <see cref="TaskMissing"/>.
    /// </summary>
    internal const string Start = "start";

    /// <summary>The run of the period was refused, skipped or failed, was held while the switch was off, or never finished. The reason is its code.</summary>
    internal const string RunNotApplied = "run_not_applied";

    /// <summary>A run is in progress and may still create what is not there.</summary>
    internal const string LookAgain = "look_again";

    /// <summary>
    /// A Task or the row that should be there was deleted: the run recorded that it created it, and it is gone. One result for each. Said beside
    /// <see cref="NeedsConfirming"/> too: a Task that is gone is never taken as closed.
    /// </summary>
    internal const string Deleted = "deleted";

    /// <summary>
    /// A Task that should be there is not, while the period's row is open in IP: the period was planned. No run says that the Task was created, so
    /// whether it was deleted or never made is not known. One result for each Task; no member for a do-not-renew period, whose Task may be of either side.
    /// </summary>
    internal const string TaskMissing = "task_missing";

    /// <summary>The period's Tasks are closed, or its due Task was cancelled before its due date, and the period has no outcome in IP.</summary>
    internal const string NeedsConfirming = "needs_confirming";

    /// <summary>A close was refused because IP has no row for the period.</summary>
    internal const string CloseRefusedNoRow = "close_refused_no_row";

    /// <summary>The row or a Task has another due date than the expected one. Both dates are set.</summary>
    internal const string OtherDueDate = "other_due_date";

    /// <summary>
    /// The open row of the expected period covers more or fewer periods than the rules give now, for example after the grant date was corrected (task 405am): both last
    /// periods are set (<see cref="RenewalCheckResult.StoredThroughPeriod"/>, <see cref="RenewalCheckResult.ExpectedThroughPeriod"/>). A person checks the row. It is said
    /// instead of <see cref="OtherDueDate"/> for the period: it has both due dates of the row when they differ too, and its rows are the row and then the
    /// open Tasks with another due date than the expected one.
    /// </summary>
    internal const string OtherPeriodsCovered = "other_periods_covered";

    /// <summary>Two open Tasks of one member for the period: cancelling the extra one ends it.</summary>
    internal const string DuplicateTask = "duplicate_task";

    /// <summary>The row at the period's own id was not created by this application.</summary>
    internal const string RowIdTaken = "row_id_taken";

    /// <summary>An open Task that looks like the period's but was not created by this application, or does not carry the member its key binds.</summary>
    internal const string LookAlikeTask = "look_alike_task";

    /// <summary>An engine Task whose seal does not match: it was changed outside the system. Said of nothing else.</summary>
    internal const string TaskChangedOutside = "task_changed_outside";

    /// <summary>An engine Task with no seal, made before sealing started.</summary>
    internal const string TaskMadeBeforeSeal = "task_made_before_seal";

    /// <summary>An engine Task with no seal that should have one, or whose sealing start is not recorded.</summary>
    internal const string TaskHasNoSeal = "task_has_no_seal";

    /// <summary>A trusted renewal Task was completed without an engine outcome while its period has no outcome in IP.</summary>
    internal const string CompletedNatively = "completed_natively";

    /// <summary>
    /// Another period is expected than last time, and IP's trusted history does not record the earlier one as paid or decided. Its rows are the period's open
    /// Tasks. Not said of a period <see cref="PeriodPassedOver"/> names.
    /// </summary>
    internal const string PeriodMoved = "period_moved";

    /// <summary>
    /// Open Tasks of a period that is settled or no longer expected, those with no seal of a settled period among them; and every open engine Task, with
    /// a seal or without, of a right that is closed or whose planning is off. Said until they are closed. Not said of a period <see cref="PeriodPassedOver"/> or
    /// <see cref="PeriodMoved"/> names: that result carries the Tasks (task 405am).
    /// </summary>
    internal const string OpenTasksLeft = "open_tasks_left";

    /// <summary>
    /// The expected period could not be worked out, or not compared: never "equal". The reason is an <see cref="ExpectedRenewalCodes"/> code, or the code the
    /// evaluation gives for the same state: <see cref="ExecutorCodes.RenewalFactNotCounted"/> with the rule and the fact,
    /// <see cref="ExecutorCodes.PeriodOutcomeUnknown"/> or <see cref="ExecutorCodes.NeighbourOutcomeUnknown"/> with the ids of the rows (task 405n).
    /// The expected period's own cancelled row is said as <see cref="ExecutorCodes.PeriodOutcomeUnknown"/> too, beside what else is found, and a cancelled
    /// period before it that nothing settles (<see cref="RenewalInputsReader.CancelledBefore"/>) as <see cref="ExecutorCodes.NeighbourOutcomeUnknown"/>.
    /// </summary>
    internal const string CouldNotPlan = "could_not_plan";

    /// <summary>
    /// IP's row and the outcome the period's due or grace Task was closed with say opposite things: paid, and the Task was closed as not applicable,
    /// extended, waived or abandoned; or abandoned, not payable, cancelled or lapsed, and the Task was closed as completed or completed with no engine
    /// outcome, which may mean that the fee was paid. One result for the period. Nothing is started or changed.
    /// </summary>
    internal const string ContradictsPayment = "contradicts_payment";

    /// <summary>
    /// The right's renewal history, or the parent's where the plan needs it, cannot be relied on. The only result for the right: nothing is
    /// compared and nothing started. The row ids are those the source names.
    /// </summary>
    internal const string HistoryUnreadable = "history_unreadable";

    /// <summary>
    /// The right was closed or its renewal planning turned off since a period was last expected. Returned once, with its open Tasks; from the next
    /// pass on those are <see cref="OpenTasksLeft"/>.
    /// </summary>
    internal const string RightNotPlanned = "right_not_planned";

    /// <summary>
    /// The right has more than one open period: rows of this application with no outcome or on hold, at different periods. A right has one open period
    /// at a time, so a person says which one stands. One result for the right, beside those of the expected period; its rows are the open ones, earliest
    /// period first, and its period is the earliest. Said on every pass until one is left, also of a right that is closed or whose planning is off: no
    /// other result names its open rows.
    /// </summary>
    internal const string TwoOpenPeriods = "two_open_periods";

    /// <summary>
    /// Periods of the right that have no record in IP and are not the expected one (task 405al): they can no longer be paid, or a later period is open or recorded. Their
    /// fees may be owed or may have been paid, so a person looks. Said of a rule that decides the right's first period by a date, one result for each run of consecutive
    /// periods (<see cref="RenewalCheckResult.ThroughPeriod"/>, task 405am), beside the results of the expected period or alone, until a trusted row covers them. Its rows
    /// are their open Tasks. <see cref="RenewalCheckResult.LastPayableDay"/> tells until when a single period could be paid.
    /// </summary>
    internal const string PeriodPassedOver = "period_passed_over";

    /// <summary>
    /// The period's row, or the last plan that was applied to it, holds another decision than the standing instruction makes of the period today, and a check pass brings the period up to
    /// date (task 405o). Its period is the expected one, or the newest one that stands abandoned under an instruction. Not said of a decision that IP keeps, nor of a person's.
    /// </summary>
    internal const string StandingDiffers = "standing_differs";

    /// <summary>What the caller does with each code. Every code is here.</summary>
    internal static IReadOnlyDictionary<string, RenewalCheckNext> NextOf { get; } = new Dictionary<string, RenewalCheckNext>(StringComparer.Ordinal)
    {
        [Equal] = RenewalCheckNext.None,
        [NothingDue] = RenewalCheckNext.None,
        [NoRenewalRule] = RenewalCheckNext.None,
        [Start] = RenewalCheckNext.Start,
        [RunNotApplied] = RenewalCheckNext.ByRefusalCode,
        [LookAgain] = RenewalCheckNext.LookAgain,
        [Deleted] = RenewalCheckNext.Show,
        [TaskMissing] = RenewalCheckNext.Show | RenewalCheckNext.Start,
        [NeedsConfirming] = RenewalCheckNext.Show,
        [CloseRefusedNoRow] = RenewalCheckNext.Show | RenewalCheckNext.Start,
        [OtherDueDate] = RenewalCheckNext.Show,
        [OtherPeriodsCovered] = RenewalCheckNext.Show,
        [DuplicateTask] = RenewalCheckNext.Show,
        [RowIdTaken] = RenewalCheckNext.Show,
        [LookAlikeTask] = RenewalCheckNext.Show,
        [TaskChangedOutside] = RenewalCheckNext.Show,
        [TaskMadeBeforeSeal] = RenewalCheckNext.Show,
        [TaskHasNoSeal] = RenewalCheckNext.Show | RenewalCheckNext.CountAsFault,
        [CompletedNatively] = RenewalCheckNext.Show,
        [PeriodMoved] = RenewalCheckNext.Show,
        [OpenTasksLeft] = RenewalCheckNext.Show,
        [CouldNotPlan] = RenewalCheckNext.Show,
        [ContradictsPayment] = RenewalCheckNext.Show,
        [HistoryUnreadable] = RenewalCheckNext.Show,
        [RightNotPlanned] = RenewalCheckNext.Show,
        [TwoOpenPeriods] = RenewalCheckNext.Show,
        [PeriodPassedOver] = RenewalCheckNext.Show,
        [StandingDiffers] = RenewalCheckNext.Start,
    };
}

/// <summary>The members of a renewal period (the part of the member key after <c>period:{N}</c>).</summary>
internal static class RenewalMembers
{
    /// <summary>The period's row in IP.</summary>
    internal const string Row = "row";

    internal const string Due = "due";
    internal const string Grace = "grace";
    internal const string Instruction = "instruction";
    internal const string DoNotPay = "do-not-pay";
}

/// <summary>What the seal of an engine Task says, as the reader worked it out. Null in a <see cref="RenewalTaskRow"/> means the seal cannot be asked yet.</summary>
internal enum RenewalTaskSeal
{
    /// <summary>The seal is there and matches.</summary>
    Verified,

    /// <summary>The seal is there and does not match.</summary>
    Mismatch,

    /// <summary>No seal, and the Task was created before the recorded start of sealing.</summary>
    MadeBeforeSeal,

    /// <summary>No seal on a newer Task, or no start of sealing is recorded.</summary>
    HasNoSeal,
}

/// <summary>Where a Task is.</summary>
internal enum RenewalTaskState
{
    Open,

    /// <summary>Closed, with an engine outcome or in any way but a native completion.</summary>
    Closed,

    /// <summary>Completed with no engine outcome.</summary>
    CompletedNatively,
}

/// <summary>
/// One Task that carries a renewal period's stamps, as the reader read it. The reader passes active and inactive rows alike: whether a Task is open
/// comes from its own status only, and an inactive row is never gone or deleted.
/// </summary>
internal sealed record RenewalTaskRow
{
    public required Guid Id { get; init; }

    public required string Slot { get; init; }

    public required int Period { get; init; }

    /// <summary>One of <see cref="RenewalMembers"/>.</summary>
    public required string Member { get; init; }

    /// <summary>This application created it and its intent key binds this member. False: a look-alike.</summary>
    public required bool AppCreated { get; init; }

    /// <summary>The seal's state; null when it cannot be asked, and then <see cref="AppCreated"/> alone decides.</summary>
    public required RenewalTaskSeal? Seal { get; init; }

    public required RenewalTaskState State { get; init; }

    /// <summary>The engine outcome it was closed with; null when it is open or has none. It never settles the period: only IP's outcome does.</summary>
    public required ContentCompletionOutcome? Outcome { get; init; }

    public required LocalDate? DueDate { get; init; }

    /// <summary>A person set the due date.</summary>
    public required bool DueDateSetByPerson { get; init; }

    /// <summary>The rule that made it, for a person to read. Never compared: a first rule and its -NEXT rule share the slot.</summary>
    public string? RuleKey { get; init; }

    /// <summary>It counts as the period's Task.</summary>
    internal bool Counts => AppCreated && Seal is null or RenewalTaskSeal.Verified;
}

/// <summary>One renewal row at a period's own id (<c>IpRenewalRowId.RowIdOf</c>), active or inactive alike: that state has no meaning here.</summary>
internal sealed record RenewalRowState
{
    public required Guid Id { get; init; }

    /// <summary>The period its id encodes.</summary>
    public required int Period { get; init; }

    /// <summary>How many periods it covers, as stored (<c>sprk_periodscovered</c>; null reads as 1).</summary>
    public required int? PeriodsCovered { get; init; }

    /// <summary>This application created it and it names the right at its own id (<c>IpRenewalRowReader.ReadForCheckAsync</c>).</summary>
    public required bool Trusted { get; init; }

    /// <summary>What it holds (<c>IpRenewalRowReader.OutcomeOf</c>); null for an outcome this build does not know.</summary>
    public required RenewalPeriodOutcome? Outcome { get; init; }

    public required LocalDate? DueDate { get; init; }
}

/// <summary>The trusted run that planned the expected period.</summary>
internal sealed record RenewalRunState
{
    /// <summary>The run is recorded as in progress.</summary>
    public required bool InProgress { get; init; }

    /// <summary>Its last write; null when it cannot be read (such a run is never taken as stopped).</summary>
    public DateTimeOffset? LastWrittenAt { get; init; }

    /// <summary>Why the period was not applied (refused, skipped, held or failed), as the run recorded it; null when it was applied.</summary>
    public string? RefusalCode { get; init; }

    /// <summary>
    /// The members of the period recorded as created, <see cref="RenewalMembers.Row"/> among them: by this run or by any earlier trusted run of the
    /// period (of the attempt, for a <see cref="RenewalAttempt"/>), so a Task a later run only found there still counts. It tells a deleted Task
    /// from one that was never made.
    /// </summary>
    public IReadOnlyCollection<string> Created { get; init; } = [];
}

/// <summary>
/// The newest attempt of a period that was planned again (task 405s): only its Tasks, run and closures judge the period. Closed Tasks of earlier
/// attempts give no result, and an earlier one that is still open is returned as a duplicate.
/// </summary>
internal sealed record RenewalAttempt
{
    /// <summary>The Tasks the attempt's own Action made; empty when it made none yet.</summary>
    public required IReadOnlyCollection<Guid> TaskIds { get; init; }

    /// <summary>The attempt's trusted run; null when it has none.</summary>
    public required RenewalRunState? Run { get; init; }

    /// <summary>A close of one of the attempt's Tasks was refused because IP had no row.</summary>
    public required bool CloseRefusedNoRow { get; init; }
}

/// <summary>A due date a person set on a Task that was shown, with the expected date it was shown against.</summary>
internal sealed record RenewalShownDate(Guid TaskId, LocalDate? Stored, LocalDate Expected);

/// <summary>What the check remembers of one right and slot from its last pass.</summary>
internal sealed record RenewalMemory
{
    /// <summary>Nothing remembered.</summary>
    internal static RenewalMemory None { get; } = new();

    /// <summary>
    /// The period last expected, or the earliest period passed since then that IP has no outcome for; null when none. The caller stores the
    /// value it is given and never works it out itself.
    /// </summary>
    public int? ExpectedPeriod { get; init; }

    /// <summary>The due dates set by a person that were shown and are accepted.</summary>
    public IReadOnlyList<RenewalShownDate> ShownDates { get; init; } = [];
}

/// <summary>Everything the comparison reads: plain values the caller has already read.</summary>
internal sealed record RenewalComparisonInput
{
    /// <summary>
    /// What is expected for the slot (<see cref="ExpectedRenewal"/>); for a closed right only its slot is read. With no slot (no rule covers the right,
    /// or its country or type is not known) the Tasks of all slots are compared.
    /// </summary>
    public required ExpectedRenewalResult Expected { get; init; }

    /// <summary>The right is closed, by its facts' lifecycle: nothing is planned for it. Whether its record is active is not asked.</summary>
    public required bool RightClosed { get; init; }

    /// <summary>The right's Tasks with renewal stamps, of every slot, open and closed. Those of another slot than the expected one are left out here.</summary>
    public required IReadOnlyList<RenewalTaskRow> Tasks { get; init; }

    /// <summary>The right's rows at periods' own ids, trusted or not.</summary>
    public required IReadOnlyList<RenewalRowState> Rows { get; init; }

    /// <summary>
    /// Set when the source says the right's renewal history cannot be relied on (<c>unavailableFacts</c>): the ids of the rows it names, empty when
    /// it names none. Null when the history is readable, an empty one included.
    /// </summary>
    public required IReadOnlyList<Guid>? UnreadableHistory { get; init; }

    /// <summary>The same for the parent's payment history. It matters only where the plan needs it.</summary>
    public required IReadOnlyList<Guid>? UnreadableParentHistory { get; init; }

    /// <summary>The last recorded period of the trusted history (<c>IpRenewalHistory.LastRecordedPeriod</c>); null when none.</summary>
    public required int? LastRecordedPeriod { get; init; }

    /// <summary>The last period paid at the parent right (the fact <c>asset.parent.lastPaidPeriod</c>); null when none.</summary>
    public required int? ParentLastPaidPeriod { get; init; }

    /// <summary>
    /// The skip limit of the right's reinstatements (<c>renewal.reinstatement.skippedThroughPeriod</c>); null when there is none (task 405d). A period at or below
    /// it is history: it is settled, no row of it is open, and nothing about it is compared. Its open Tasks are still said
    /// (<see cref="RenewalComparison.LapsedPeriodReason"/>).
    /// </summary>
    public required int? SkippedThroughPeriod { get; init; }

    /// <summary>
    /// The trusted run that planned the expected period; null only when there is none. A run whose Action is gone is still passed: without it a
    /// period with no row reads as never planned.
    /// </summary>
    public required RenewalRunState? Run { get; init; }

    /// <summary>A close of the expected period's Task was refused because IP had no row.</summary>
    public required bool CloseRefusedNoRow { get; init; }

    /// <summary>
    /// The newest attempt of each period that was planned again; empty when none was. For such a period it replaces <see cref="Run"/> and
    /// <see cref="CloseRefusedNoRow"/>.
    /// </summary>
    public required IReadOnlyDictionary<int, RenewalAttempt> NewestAttempts { get; init; }

    /// <summary>What the last pass remembered.</summary>
    public required RenewalMemory Remembered { get; init; }

    /// <summary>The period of which the caller found that today's standing instruction decides otherwise than what is stored (<see cref="RenewalCheckCodes.StandingDiffers"/>); null when none.</summary>
    public int? StandingDiffersAt { get; init; }
}

/// <summary>One result: a code of <see cref="RenewalCheckCodes"/> and what it is about.</summary>
internal sealed record RenewalCheckResult(string Code)
{
    /// <summary>What the caller does with it.</summary>
    public RenewalCheckNext Next => RenewalCheckCodes.NextOf[Code];

    /// <summary>The period it is about, the first one when it is about several; null when none.</summary>
    public int? Period { get; init; }

    /// <summary>For <see cref="RenewalCheckCodes.PeriodPassedOver"/>: the last of the consecutive periods it is about; null when it is about one.</summary>
    public int? ThroughPeriod { get; init; }

    /// <summary>For <see cref="RenewalCheckCodes.OtherPeriodsCovered"/>: the last period the row covers, <see cref="Period"/> itself when it covers one; null otherwise.</summary>
    public int? StoredThroughPeriod { get; init; }

    /// <summary>For <see cref="RenewalCheckCodes.OtherPeriodsCovered"/>: the last period the rules give now, <see cref="Period"/> itself when they give one; null otherwise.</summary>
    public int? ExpectedThroughPeriod { get; init; }

    /// <summary>The member it is about (<see cref="RenewalMembers"/>); null when it is the whole period.</summary>
    public string? Member { get; init; }

    /// <summary>The rows it is about: Tasks, or the renewal row.</summary>
    public IReadOnlyList<Guid> RowIds { get; init; } = [];

    /// <summary>For closed Tasks: the engine outcome each of <see cref="RowIds"/> was closed with, in that order; null for one that has none.</summary>
    public IReadOnlyList<ContentCompletionOutcome?> TaskOutcomes { get; init; } = [];

    /// <summary>A stable code that says more: why nothing is due or could not be planned, or the run's refusal code.</summary>
    public string? Reason { get; init; }

    /// <summary>The facts that are missing, or the one the inputs fingerprint does not count, when that is the reason.</summary>
    public IReadOnlyList<string> MissingFacts { get; init; } = [];

    /// <summary>The rule that reads the fact that is not counted; null otherwise.</summary>
    public string? RuleKey { get; init; }

    public LocalDate? StoredDate { get; init; }

    public LocalDate? ExpectedDate { get; init; }

    /// <summary>
    /// For <see cref="RenewalCheckCodes.PeriodPassedOver"/>: the last day the period could be paid, or still can be. Null when the result is about several periods with a
    /// day each, and when that day is not known exactly (no calendar covers it): a reader must then not say that it has passed.
    /// </summary>
    public LocalDate? LastPayableDay { get; init; }
}

/// <summary>The results for one right and slot, never empty, and what to remember once they are recorded.</summary>
internal sealed record RenewalComparisonOutcome(IReadOnlyList<RenewalCheckResult> Results, RenewalMemory Remember);

/// <summary>
/// Compares the renewal period a right should have with what is stored for it (task 405k), for one right and slot. Pure and static: the
/// caller reads the rows, the Tasks and the run, and passes the time in.
/// </summary>
/// <remarks>
/// <para><b>Key.</b> Right + slot + period number, never the rule: the first rule of a series and its -NEXT rule share the slot, and either may
/// have made a period's Tasks.</para>
/// <para><b>Trust.</b> Only a Task this application created counts, and with a verified seal where the seal can be asked. The others are
/// returned with their own codes. A Task with a seal that does not match is left out and the rest of its period is compared without it. For a Task
/// with no seal, made before sealing or not, that code is the only one of its period. In each case nothing is started or called deleted for the
/// period: the Task is still there, at the id a new one would need. For a right that is closed or whose planning is off, a Task with no seal is one
/// of its open Tasks, and one with a seal that does not match has its own code. A look-alike holds nothing back. A closed Task never means the period was
/// paid: only IP's row and history settle a period.</para>
/// <para><b>A Task that is gone.</b> A person may delete a Task. In a period that is open it is a result of its own
/// (<see cref="RenewalCheckCodes.Deleted"/> by the run's record, else <see cref="RenewalCheckCodes.TaskMissing"/>): never agreement, never a closed
/// Task and never a period that was not planned.</para>
/// <para><b>Nothing is closed.</b> No result asks for a close (<see cref="RenewalCheckNext"/> has none).</para>
/// <para><b>Memory.</b> The results that depend on the last pass (<see cref="RenewalCheckCodes.PeriodMoved"/>,
/// <see cref="RenewalCheckCodes.RightNotPlanned"/>, an accepted due date) are returned until the caller stores
/// <see cref="RenewalComparisonOutcome.Remember"/>, and it stores it once it has recorded them.</para>
/// </remarks>
internal static class RenewalComparison
{
    private const string ParentPaidFact = "asset.parent.lastPaidPeriod";

    /// <summary>The reason of <see cref="RenewalCheckCodes.NothingDue"/> for a closed right.</summary>
    internal const string RightClosedReason = "right_closed";

    /// <summary>The reason of <see cref="RenewalCheckCodes.RunNotApplied"/> for a run still in progress after <see cref="RunStoppedAfter"/>.</summary>
    internal const string RunNotFinishedReason = "run_not_finished";

    /// <summary>The reason of <see cref="RenewalCheckCodes.Equal"/> when IP's own row already decides the period (not payable, not paid): nothing is expected at it.</summary>
    internal const string PeriodDecidedReason = "period_decided";

    /// <summary>The reason of <see cref="RenewalCheckCodes.OpenTasksLeft"/> when the right's reinstatements leave the period behind.</summary>
    internal const string LapsedPeriodReason = "lapsed_period";

    /// <summary>How long after its last write a run in progress may still be working: 90 minutes, the bound a repeated raise uses.</summary>
    internal static readonly TimeSpan RunStoppedAfter = IpActionEntry.InProgressStaleAfter;

    /// <summary>
    /// The results for one right and slot. <paramref name="now"/> is compared with the run's last write, and its UTC date with the due date of a
    /// cancelled due Task.
    /// </summary>
    internal static RenewalComparisonOutcome Compare(RenewalComparisonInput input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.RightClosed)
        {
            return new Slot(input, now).NotPlanned(RightClosedReason);
        }

        var expected = input.Expected;
        if (expected.Code == ExpectedRenewalCodes.ScopeOff)
        {
            return new Slot(input, now).NotPlanned(ExpectedRenewalCodes.ScopeOff);
        }

        // The only result for the right: nothing is compared, whatever is stored. The parent's history matters only to a plan that needs it.
        if ((input.UnreadableHistory ?? (expected.MissingFacts.Contains(ParentPaidFact) ? input.UnreadableParentHistory : null)) is { } unreadable)
        {
            return new RenewalComparisonOutcome(
                [new RenewalCheckResult(RenewalCheckCodes.HistoryUnreadable) { RowIds = unreadable, MissingFacts = expected.MissingFacts }], input.Remembered);
        }

        // Task 405d: the same while the right's latest reinstatement is not trusted. The limit is then not known, so no period can be told from history.
        if (expected.Code == ExpectedRenewalCodes.ReinstatementNotTrusted)
        {
            return new RenewalComparisonOutcome([new RenewalCheckResult(RenewalCheckCodes.CouldNotPlan) { Reason = expected.Code }], input.Remembered);
        }

        // Task 405n (uac-r2 2026-12-23): the same for an outcome this build does not know. Such a row says neither open nor settled, so the period is not known
        // either; the evaluation answers with the same code. The period is compared again once the outcome is known.
        if (input.Rows.Where(r => r is { Trusted: true, Outcome: null }).OrderBy(r => r.Period).ToList() is { Count: > 0 } unknown)
        {
            var own = unknown.Where(r => r.Period == expected.Period).ToList();
            return new RenewalComparisonOutcome(
                [
                    new RenewalCheckResult(RenewalCheckCodes.CouldNotPlan)
                    {
                        Reason = own.Count > 0 ? ExecutorCodes.PeriodOutcomeUnknown : ExecutorCodes.NeighbourOutcomeUnknown,
                        Period = expected.Period,
                        RowIds = (own.Count > 0 ? own : unknown).Select(r => r.Id).ToList(),
                    },
                ], input.Remembered);
        }

        var slot = new Slot(input, now);
        slot.TwoOpenPeriods();
        slot.Seals();
        slot.WithoutOutcome();
        slot.ContradictsPayment();

        // One period, one statement (task 405am): passed over, else moved, else open Tasks left. The one that is said carries the period's open Tasks.
        var passedOver = slot.PassedOver();
        var (moved, remember) = slot.Moved(passedOver);
        List<RenewalCheckResult> said = [.. passedOver, .. moved];
        slot.LeftOver(said);
        said.ForEach(slot.Add);
        switch (expected.Status)
        {
            case ExpectedRenewalStatus.Planned:
                slot.Expected();
                slot.StandingDiffers();
                return slot.Outcome(slot.Agrees(expected.Period!.Value), remember);

            case ExpectedRenewalStatus.NothingDue:
                slot.StandingDiffers();
                // With no slot this is the only result of the right. With one, a rule of another slot may apply.
                var noRule = expected.Slot is null && ExpectedRenewal.NoRuleApplies([expected]);
                return slot.Outcome(new RenewalCheckResult(noRule ? RenewalCheckCodes.NoRenewalRule : RenewalCheckCodes.NothingDue) { Reason = expected.Code }, remember);

            default:
                var notCounted = expected.Code == ExpectedRenewalCodes.FactNotCounted;
                slot.Add(new RenewalCheckResult(RenewalCheckCodes.CouldNotPlan)
                {
                    Reason = notCounted ? ExecutorCodes.RenewalFactNotCounted : expected.Code,
                    MissingFacts = expected.MissingFacts,
                    RuleKey = notCounted ? expected.RuleKey : null,
                });
                return new RenewalComparisonOutcome(slot.Results, input.Remembered); // not known, so what was remembered stands
        }
    }

    /// <summary>The Task is of the slot that is compared; with no slot, every Task is.</summary>
    private static bool InSlot(RenewalComparisonInput input, RenewalTaskRow task) =>
        input.Expected.Slot is not { } slot || string.Equals(task.Slot, slot, StringComparison.Ordinal);

    private sealed class Slot(RenewalComparisonInput input, DateTimeOffset now)
    {
        private readonly LocalDate _today = LocalDate.FromDateTime(now.UtcDateTime);
        private readonly List<RenewalCheckResult> _results = [];
        private readonly List<RenewalShownDate> _accepted = [];
        private readonly List<RenewalTaskRow> _tasks = input.Tasks
            .Where(t => InSlot(input, t))
            .Where(t => t.State == RenewalTaskState.Open || !IsEarlier(input, t))
            .OrderBy(t => t.Slot, StringComparer.Ordinal).ThenBy(t => t.Period).ThenBy(t => t.Member, StringComparer.Ordinal).ThenBy(t => t.Id)
            .ToList();

        internal IReadOnlyList<RenewalCheckResult> Results => _results;

        internal void Add(RenewalCheckResult result) => _results.Add(result);

        internal RenewalComparisonOutcome Outcome(RenewalCheckResult whenNone, int? period) =>
            new(_results.Count > 0 ? _results : [whenNone], new RenewalMemory { ExpectedPeriod = period, ShownDates = _accepted });

        /// <summary>
        /// A closed right, or one whose planning is off: said once when a period was remembered, with the Tasks still open. After that, and with nothing
        /// remembered, those Tasks are said on every pass until they are closed. A changed Task has its own code and is not among them.
        /// </summary>
        internal RenewalComparisonOutcome NotPlanned(string reason)
        {
            TwoOpenPeriods();
            foreach (var task in _tasks.Where(t => t.AppCreated && t.Seal == RenewalTaskSeal.Mismatch))
            {
                Add(Of(RenewalCheckCodes.TaskChangedOutside, task));
            }

            if (input.Remembered.ExpectedPeriod is { } period)
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.RightNotPlanned) { Period = period, Reason = reason, RowIds = _tasks.Where(IsOpenEngine).Select(t => t.Id).ToList() });
            }
            else
            {
                OpenTasksLeft(_tasks.Where(IsOpenEngine));
            }

            return new(_results.Count > 0 ? _results : [new RenewalCheckResult(RenewalCheckCodes.NothingDue) { Reason = reason }], RenewalMemory.None);
        }

        internal RenewalCheckResult Agrees(int period) =>
            new(RenewalCheckCodes.Equal) { Period = period, Reason = Settled(period) ? PeriodDecidedReason : null };

        /// <summary>
        /// IP has settled the period: the trusted row at its own id says so. While that row has no outcome or is on hold the period is open, whatever
        /// later period is recorded. Only a period with no such row (a block payment covers it) is settled by the trusted history. A period that the right's
        /// reinstatements leave behind is settled in both cases.
        /// </summary>
        private bool Settled(int period)
        {
            var own = input.Rows.Where(r => r.Period == period && r.Trusted).ToList();
            return own.Count > 0 ? own.All(r => !IsOpenRow(r)) : period <= input.LastRecordedPeriod || IsLeftBehind(period);
        }

        /// <summary>The row has no outcome or is on hold (as <c>IpFactCodes.IsOpenOutcome</c> counts it), and the right's reinstatements do not leave it behind.</summary>
        private bool IsOpenRow(RenewalRowState row) => row.Outcome is { } outcome && IsOpen(outcome) && !IsLeftBehind(row);

#pragma warning disable CS8524 // Unnamed enum values only, which IpRenewalRowReader.OutcomeOf never gives. A new member does not build (CS8509) until it is named here (task 405ah).
        private static bool IsOpen(RenewalPeriodOutcome outcome) => outcome switch
        {
            RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.OnHold => true,
            RenewalPeriodOutcome.Paid or RenewalPeriodOutcome.PaidOtherChannel or RenewalPeriodOutcome.PaidOtherChannelAtCreation or RenewalPeriodOutcome.NotPayable
                or RenewalPeriodOutcome.Abandoned or RenewalPeriodOutcome.StandingAbandoned or RenewalPeriodOutcome.Lapsed or RenewalPeriodOutcome.Cancelled
                or RenewalPeriodOutcome.NotPaid => false,
        };

        private static bool IsNotPayable(RenewalPeriodOutcome outcome) => outcome switch
        {
            RenewalPeriodOutcome.NotPayable => true,
            RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.OnHold or RenewalPeriodOutcome.Paid or RenewalPeriodOutcome.PaidOtherChannel
                or RenewalPeriodOutcome.PaidOtherChannelAtCreation or RenewalPeriodOutcome.Abandoned or RenewalPeriodOutcome.StandingAbandoned
                or RenewalPeriodOutcome.Lapsed or RenewalPeriodOutcome.Cancelled or RenewalPeriodOutcome.NotPaid => false,
        };
#pragma warning restore CS8524

        /// <summary>IP's own rule about a row (<see cref="IpRenewalHistory.IsSkipped"/>), with the last period it covers.</summary>
        private bool IsLeftBehind(RenewalRowState row) => IsLeftBehind(row.Id, row.Period, row.PeriodsCovered);

        private bool IsLeftBehind(Guid row, int period, int? periodsCovered) => IpRenewalHistory.IsSkipped(
            new IpRenewalDecisionRow { Id = row, PeriodNumber = period, PeriodsCovered = periodsCovered }, input.SkippedThroughPeriod);

        /// <summary>The same for a period: by its trusted row, else by its number.</summary>
        private bool IsLeftBehind(int period) => input.Rows.Where(r => r.Period == period && r.Trusted).ToList() is { Count: > 0 } own
            ? own.All(IsLeftBehind)
            : IsLeftBehind(Guid.Empty, period, periodsCovered: 1);

        /// <summary>More than one open period: IP's own rows alone decide it, whatever the Tasks say.</summary>
        internal void TwoOpenPeriods()
        {
            var open = input.Rows.Where(r => r.Trusted && IsOpenRow(r)).OrderBy(r => r.Period).ThenBy(r => r.Id).ToList();
            if (open.Select(r => r.Period).Distinct().Count() > 1)
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.TwoOpenPeriods) { Period = open[0].Period, RowIds = open.Select(r => r.Id).ToList() });
            }
        }

        /// <summary>The period has an engine Task with no seal and no outcome: its seal code is the only result it gets (in its slot, when one is named).</summary>
        private bool OnlySeal(int period, string? slot = null) =>
            _tasks.Any(t => t.AppCreated && t.Period == period && (slot is null || string.Equals(t.Slot, slot, StringComparison.Ordinal))
                && t.Seal is RenewalTaskSeal.MadeBeforeSeal or RenewalTaskSeal.HasNoSeal) && !Settled(period);

        private bool OnlySeal(RenewalTaskRow task) => OnlySeal(task.Period, task.Slot);

        /// <summary>The period was planned again and the Task is not the newest attempt's.</summary>
        private static bool IsEarlier(RenewalComparisonInput input, RenewalTaskRow task) =>
            task.AppCreated && input.NewestAttempts.TryGetValue(task.Period, out var newest) && !newest.TaskIds.Contains(task.Id);

        /// <summary>An open engine Task, with a seal or without; one that was changed has its own code.</summary>
        private static bool IsOpenEngine(RenewalTaskRow task) =>
            task.AppCreated && task.Seal is not RenewalTaskSeal.Mismatch && task.State == RenewalTaskState.Open;

        private static bool IsWork(RenewalTaskRow task) => task.Member is RenewalMembers.Due or RenewalMembers.Grace;

        /// <summary>Engine Tasks that are not verified. A changed one is always returned; one with no seal until its period has an outcome.</summary>
        internal void Seals()
        {
            foreach (var task in _tasks.Where(t => t.AppCreated))
            {
                var code = task.Seal switch
                {
                    RenewalTaskSeal.Mismatch => RenewalCheckCodes.TaskChangedOutside,
                    RenewalTaskSeal.MadeBeforeSeal when !Settled(task.Period) => RenewalCheckCodes.TaskMadeBeforeSeal,
                    RenewalTaskSeal.HasNoSeal when !Settled(task.Period) => RenewalCheckCodes.TaskHasNoSeal,
                    _ => null,
                };
                if (code is not null)
                {
                    Add(Of(code, task));
                }
            }
        }

        /// <summary>Completed with no engine outcome, and every closed period but the expected one that IP has no outcome for.</summary>
        internal void WithoutOutcome()
        {
            foreach (var task in _tasks.Where(t => t.Counts && t.State == RenewalTaskState.CompletedNatively && !Settled(t.Period) && !OnlySeal(t)))
            {
                Add(Of(RenewalCheckCodes.CompletedNatively, task));
            }

            foreach (var period in _tasks.Where(t => t.Counts && t.Period != input.Expected.Period && !Settled(t.Period) && !OnlySeal(t)).GroupBy(t => (t.Slot, t.Period))
                .Where(p => IsClosed([.. p.Where(t => !IsHistory(t))], doNotRenew: false)))
            {
                Add(NeedsConfirming(period.Key.Period, period));
            }
        }

        /// <summary>
        /// The closed do-not-pay record of a period whose trusted row is open: the decision it records does not stand, so it is neither the period's Task nor a closed one.
        /// </summary>
        private bool IsHistory(RenewalTaskRow task) =>
            task is { Member: RenewalMembers.DoNotPay, State: not RenewalTaskState.Open } && input.Rows.Any(r => r.Trusted && r.Period == task.Period && IsOpenRow(r));

        /// <summary>
        /// The Tasks of the period say it is dealt with. The outcome a due or grace Task was closed with does not matter: none of them settles the
        /// period, also while another Task is open. One closed as Missed by the sweep, or cancelled (no outcome) and past its due date, leaves it to the
        /// Tasks still open: a due date that passed is not a person's answer, and the open grace Task is the period's work. A due Task cancelled
        /// before its due date leaves the period with no Task for that date, so it is not accepted, unless another due Task is open.
        /// </summary>
        private bool IsClosed(List<RenewalTaskRow> tasks, bool doNotRenew)
        {
            var work = tasks.Where(IsWork).ToList();
            return work.Any(t => t.State == RenewalTaskState.CompletedNatively
                    || (t.State == RenewalTaskState.Closed && t.Outcome is not (null or ContentCompletionOutcome.Missed)))
                || (work.Any(t => t.Member == RenewalMembers.Due && t.State == RenewalTaskState.Closed && t.Outcome is null && !(t.DueDate < _today))
                    && !work.Any(t => t.Member == RenewalMembers.Due && t.State == RenewalTaskState.Open))
                || (work.All(t => t.State != RenewalTaskState.Open)
                    && (work.Count > 0 || (!doNotRenew && tasks.Any(t => t.Member == RenewalMembers.DoNotPay && t.State != RenewalTaskState.Open))));
        }

        /// <summary>
        /// IP's row and the outcomes the period's due and grace Tasks were closed with say opposite things: one result for the period. Not for a period that the
        /// right's reinstatements leave behind.
        /// </summary>
        internal void ContradictsPayment()
        {
            foreach (var row in input.Rows.Where(r => r.Trusted && !IsLeftBehind(r)))
            {
                var against = _tasks.Where(t => t.Counts && t.Period == row.Period && IsWork(t)).GroupBy(t => t.Slot)
                    .SelectMany(work => row.Outcome is { } outcome ? Against(outcome, [.. work]) : []).ToList();
                if (against.Count > 0)
                {
                    Add(OfClosed(RenewalCheckCodes.ContradictsPayment, row.Period, against));
                }
            }
        }

        /// <summary>
        /// The closed Tasks that contradict the row's outcome. Paid: those closed as not applicable, extended, waived or abandoned, unless another one was
        /// completed, which explains the payment. Abandoned, not payable, cancelled, lapsed or not paid: those closed as completed, and those completed with no
        /// engine outcome, because the fee may have been paid. An open Task claims nothing.
        /// </summary>
        private static IEnumerable<RenewalTaskRow> Against(RenewalPeriodOutcome outcome, List<RenewalTaskRow> work)
        {
            var closed = work.Where(t => t.State == RenewalTaskState.Closed);
#pragma warning disable CS8524 // Unnamed enum values only, which IpRenewalRowReader.OutcomeOf never gives. A new member does not build (CS8509) until it is named here (task 405ah).
            return outcome switch
            {
                // As IpFactCodes.IsPaidOutcome counts it.
                RenewalPeriodOutcome.Paid or RenewalPeriodOutcome.PaidOtherChannel or RenewalPeriodOutcome.PaidOtherChannelAtCreation =>
                    work.Any(t => t.State == RenewalTaskState.CompletedNatively || t.Outcome == ContentCompletionOutcome.Completed)
                        ? []
                        : closed.Where(t => t.Outcome is ContentCompletionOutcome.NotApplicable or ContentCompletionOutcome.Extended
                            or ContentCompletionOutcome.Waived or ContentCompletionOutcome.Abandoned),
                RenewalPeriodOutcome.Abandoned or RenewalPeriodOutcome.StandingAbandoned or RenewalPeriodOutcome.NotPayable or RenewalPeriodOutcome.Cancelled
                    or RenewalPeriodOutcome.Lapsed or RenewalPeriodOutcome.NotPaid =>
                    work.Where(t => t.State == RenewalTaskState.CompletedNatively || (t.State == RenewalTaskState.Closed && t.Outcome == ContentCompletionOutcome.Completed)),
                RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.OnHold => [],
            };
#pragma warning restore CS8524
        }

        /// <summary>The period is known, or it is known that none is expected.</summary>
        private bool Decided => input.Expected.Status != ExpectedRenewalStatus.CouldNotPlan;

        /// <summary>
        /// Open Tasks of a settled period, and of a period that is not the expected one when that is known. One with no seal is among them once its
        /// period is settled (before that its seal code is said); one that was changed always has its own code. Those of a period <paramref name="said"/> names are
        /// with that result.
        /// </summary>
        internal void LeftOver(IReadOnlyList<RenewalCheckResult> said) =>
            OpenTasksLeft(_tasks.Where(t => IsLeft(t) && (Settled(t.Period) || (Decided && t.Period != input.Expected.Period)) && !IsSaid(said, t.Period)));

        /// <summary>An open engine Task that no seal code speaks for.</summary>
        private bool IsLeft(RenewalTaskRow task) => IsOpenEngine(task) && !OnlySeal(task);

        private static bool IsSaid(IReadOnlyList<RenewalCheckResult> said, int period) =>
            said.Any(r => r.Period <= period && period <= (r.ThroughPeriod ?? r.Period));

        /// <summary>The open Tasks of the periods, for the one result that names them.</summary>
        private List<Guid> OpenTasksOf(int from, int through) =>
            _tasks.Where(t => from <= t.Period && t.Period <= through && IsLeft(t)).Select(t => t.Id).ToList();

        /// <summary>One result for each slot and period, with the reason when the right's reinstatements leave the period behind.</summary>
        private void OpenTasksLeft(IEnumerable<RenewalTaskRow> open)
        {
            foreach (var period in open.GroupBy(t => (t.Slot, t.Period)))
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.OpenTasksLeft)
                {
                    Period = period.Key.Period,
                    RowIds = period.Select(t => t.Id).ToList(),
                    Reason = IsLeftBehind(period.Key.Period) ? LapsedPeriodReason : null,
                });
            }
        }

        /// <summary>
        /// The periods of the series but the expected one that no trusted row covers, also below the last recorded one: one result for each run of consecutive periods
        /// (task 405am). IP's own row speaks for the periods it covers, open or settled, but for a cancelled one of a complete series. Not named: a period the
        /// right's reinstatements leave behind, and one of which the code of a seal is the only result. Of a rule with no <see cref="ExpectedRenewalResult.Series"/>
        /// only the periods of cancelled rows are named, once its series is complete.
        /// </summary>
        internal List<RenewalCheckResult> PassedOver()
        {
            var runs = new List<List<(int Term, RenewalPeriodPassedOver? Of)>>();
            var ofSeries = input.Expected.Series.Where(p => p.Period != input.Expected.Period && !OnlySeal(p.Period))
                .SelectMany(p => Enumerable.Range(p.Period, p.ThroughPeriod - p.Period + 1).Select(term => (Term: term, Of: (RenewalPeriodPassedOver?)p)));
            foreach (var (term, period) in (input.Expected.Series.Count > 0 ? ofSeries : OfCancelledRows()).Where(t => !IsCovered(t.Term) && !IsLeftBehind(t.Term) && !OnlySeal(t.Term)))
            {
                if (runs.Count == 0 || runs[^1][^1].Term != term - 1)
                {
                    runs.Add([]);
                }

                runs[^1].Add((term, period));
            }

            return runs.Select(run =>
            {
                var (from, through, of) = (run[0].Term, run[^1].Term, run[0].Of);
                return new RenewalCheckResult(RenewalCheckCodes.PeriodPassedOver)
                {
                    Period = from,
                    ThroughPeriod = through == from ? null : through,
                    RowIds = OpenTasksOf(from, through),
                    LastPayableDay = of is null || of.NotRolled || run[^1].Of != of ? null : of.LastPayableDay, // terms paid together have one day
                };
            }).ToList();
        }

        /// <summary>
        /// A trusted row covers the term, whatever it holds; but a cancelled row covers nothing once the series is complete. It says neither paid nor decided, and
        /// with no later period to hold back no other code speaks of it.
        /// </summary>
        private bool IsCovered(int term) =>
            input.Rows.Any(r => r.Trusted && !(SeriesIsComplete && IsCancelled(r)) && r.Period <= term && term <= IpFactCodes.LastPeriodCovered(r.Period, r.PeriodsCovered));

        /// <summary>The terms of the trusted cancelled rows of a complete series, for a rule that gives no <see cref="ExpectedRenewalResult.Series"/>; their last payable day is not known here.</summary>
        private IEnumerable<(int Term, RenewalPeriodPassedOver? Of)> OfCancelledRows() => !SeriesIsComplete ? [] : input.Rows.Where(r => r.Trusted && IsCancelled(r))
            .SelectMany(r => Enumerable.Range(r.Period, IpFactCodes.LastPeriodCovered(r.Period, r.PeriodsCovered) - r.Period + 1))
            .Distinct().Order().Select(term => (term, (RenewalPeriodPassedOver?)null));

        private bool SeriesIsComplete => input.Expected.Code == ExpectedRenewalCodes.SeriesComplete;

        private static bool IsCancelled(RenewalRowState row) => row.Outcome is { } outcome && RenewalInputsReader.IsCancelled(outcome);

        /// <summary>
        /// The periods passed since the one last expected that IP has no outcome for, and the period to remember: the earliest of them, so it is said
        /// again until it has one. A period that is no longer reached (an earlier one is expected again, or the right was abandoned) is said once. One that
        /// <paramref name="passedOver"/> names has no second result, and is remembered all the same.
        /// </summary>
        internal (List<RenewalCheckResult> Results, int? Remember) Moved(IReadOnlyList<RenewalCheckResult> passedOver)
        {
            var expected = input.Expected.Period;
            if (!Decided || input.Remembered.ExpectedPeriod is not { } before || before == expected)
            {
                return ([], expected);
            }

            var passed = expected > before ? Enumerable.Range(before, expected.Value - before) : [before];
            var open = passed.Where(p => !Settled(p)).ToList();
            var results = open.Where(p => !OnlySeal(p) && !IsSaid(passedOver, p)).Select(period => new RenewalCheckResult(RenewalCheckCodes.PeriodMoved)
            {
                Period = period,
                RowIds = OpenTasksOf(period, period),
                Reason = input.Expected.Code,
                ExpectedDate = input.Expected.DueDate,
            }).ToList();

            return (results, open.Count == 0 || expected < before || input.Expected.Code == ExpectedRenewalCodes.Abandoned ? expected : open[0]);
        }

        /// <summary>
        /// The cancelled periods that hold the expected one back, by the evaluation's rule (<see cref="RenewalInputsReader.CancelledBefore"/>); null when
        /// none does, and when the expected period's own row is cancelled, which is said by itself.
        /// </summary>
        private List<Guid>? CancelledBefore(int period)
        {
            var rows = input.Rows.Where(r => r.Trusted).ToList();
            if (rows.Any(r => r.Period == period && r.Outcome is { } outcome && RenewalInputsReader.IsCancelled(outcome)))
            {
                return null;
            }

            var notPayable = rows.Where(r => r.Outcome is { } outcome && IsNotPayable(outcome)).Max(r => (int?)IpFactCodes.LastPeriodCovered(r.Period, r.PeriodsCovered));
            return RenewalInputsReader.CancelledBefore(
                period,
                rows.Select(r => (r.Id, r.Period, r.PeriodsCovered, r.Outcome)),
                new[] { input.LastRecordedPeriod, input.ParentLastPaidPeriod, notPayable }.Max(),
                input.SkippedThroughPeriod);
        }

        /// <summary>
        /// Another decision than today's instruction makes: the state of the slot, so it is left to what else says how the slot stands. Not said of a period with a Task that has no seal,
        /// whose code is then the only one.
        /// </summary>
        internal void StandingDiffers()
        {
            if (input.StandingDiffersAt is { } period && !OnlySeal(period) && !_results.Exists(RenewalCheckRecord.IsState))
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.StandingDiffers) { Period = period });
            }
        }

        internal void Expected()
        {
            var expected = input.Expected;
            var period = expected.Period!.Value;
            if (CancelledBefore(period) is { } cancelled)
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.CouldNotPlan) { Reason = ExecutorCodes.NeighbourOutcomeUnknown, Period = period, RowIds = cancelled });
            }

            if (OnlySeal(period))
            {
                _accepted.AddRange(input.Remembered.ShownDates); // not compared, so nothing is forgotten
                return;
            }

            var own = _tasks.Where(t => t.Period == period).ToList();
            foreach (var task in own.Where(t => !t.AppCreated && t.State == RenewalTaskState.Open))
            {
                Add(Of(RenewalCheckCodes.LookAlikeTask, task));
            }

            var stored = input.Rows.FirstOrDefault(r => r.Period == period);
            var idTaken = stored is { Trusted: false };
            if (idTaken)
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.RowIdTaken) { Period = period, Member = RenewalMembers.Row, RowIds = [stored!.Id] });
            }

            if (Settled(period))
            {
                // A cancelled period is finished, but it has no agreed meaning for the next one: a person is shown it, as by the evaluation.
                if (stored is { Trusted: true, Outcome: { } outcome } && RenewalInputsReader.IsCancelled(outcome))
                {
                    Add(new RenewalCheckResult(RenewalCheckCodes.CouldNotPlan) { Reason = ExecutorCodes.PeriodOutcomeUnknown, Period = period, RowIds = [stored.Id] });
                }

                return; // a dead row (not payable, cancelled): nothing is expected at this id; open Tasks were returned as left over
            }

            var row = idTaken ? null : stored;
            var counted = own.Where(t => t.Counts).ToList();
            foreach (var member in counted.Where(t => t.State == RenewalTaskState.Open).GroupBy(t => t.Member)
                .Where(g => g.Count() > 1 || g.Any(t => IsEarlier(input, t))))
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.DuplicateTask) { Period = period, Member = member.Key, RowIds = member.Select(t => t.Id).ToList() });
            }

            var tasks = counted.Where(t => !IsEarlier(input, t)).ToList(); // the newest attempt alone judges the period
            var attempt = input.NewestAttempts.GetValueOrDefault(period);
            PeriodsAndDueDates(expected, row, tasks);

            // Either side of a do-not-renew period is accepted, so its closed record is not "a closed Task" while the instruction stands.
            var doNotRenew = expected.Tasks.Any(t => t.Alternative == PlanAlternative.DoNotPayRecord);
            var recordIsHistory = tasks.RemoveAll(IsHistory) > 0;
            var closed = IsClosed(tasks, doNotRenew);
            if (closed)
            {
                Add(NeedsConfirming(period, tasks));
            }

            if ((attempt?.CloseRefusedNoRow ?? input.CloseRefusedNoRow) && row is null && !idTaken)
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.CloseRefusedNoRow) { Period = period, Member = RenewalMembers.Row });
                return; // it starts the period too
            }

            if (idTaken || own.Any(t => t.Seal == RenewalTaskSeal.Mismatch && t.AppCreated))
            {
                return; // the id a new row or Task needs is held by one nothing is done with
            }

            Absent(period, attempt, row, Missing(expected, row, tasks, doNotRenew), closed, recordIsHistory);
        }

        /// <summary>
        /// The row covers the expected periods, and the row and the open Tasks have the expected due dates. When the periods differ that is the one result (task 405am):
        /// the dates may be right while the amount is not, and a date that differs too belongs to the same correction, so it is said with it.
        /// </summary>
        private void PeriodsAndDueDates(ExpectedRenewalResult expected, RenewalRowState? row, List<RenewalTaskRow> tasks)
        {
            int? storedThrough = row is null ? null : IpFactCodes.LastPeriodCovered(row.Period, row.PeriodsCovered);
            var expectedThrough = expected.ThroughPeriod ?? expected.Period; // null: the rules give one period
            var otherPeriods = row is not null && storedThrough != expectedThrough;
            var otherDate = row is not null && row.DueDate != expected.DueDate;
            var ofTasks = OtherDatesOfTasks(expected, tasks, accept: !otherPeriods);
            if (otherPeriods || otherDate)
            {
                Add(new RenewalCheckResult(otherPeriods ? RenewalCheckCodes.OtherPeriodsCovered : RenewalCheckCodes.OtherDueDate)
                {
                    Period = expected.Period,
                    Member = RenewalMembers.Row,
                    RowIds = otherPeriods ? [row!.Id, .. ofTasks.SelectMany(t => t.RowIds)] : [row!.Id],
                    StoredThroughPeriod = otherPeriods ? storedThrough : null,
                    ExpectedThroughPeriod = otherPeriods ? expectedThrough : null,
                    StoredDate = otherDate ? row.DueDate : null,
                    ExpectedDate = otherDate ? expected.DueDate : null,
                });
            }

            if (!otherPeriods)
            {
                ofTasks.ForEach(Add);
            }
        }

        /// <summary>
        /// One result for each open Task with another due date than the expected one, but for a person's date that is accepted. With <paramref name="accept"/> false a
        /// person's date that was not shown yet is not accepted either: it is shown with both dates once the periods agree.
        /// </summary>
        private List<RenewalCheckResult> OtherDatesOfTasks(ExpectedRenewalResult expected, List<RenewalTaskRow> tasks, bool accept)
        {
            var results = new List<RenewalCheckResult>();
            foreach (var task in tasks.Where(t => t.State == RenewalTaskState.Open))
            {
                if (expected.Tasks.FirstOrDefault(t => MemberOf(t.MemberKey) == task.Member) is not { } plan || task.DueDate == plan.DueDate)
                {
                    continue;
                }

                var shown = new RenewalShownDate(task.Id, task.DueDate, plan.DueDate);
                if (task.DueDateSetByPerson)
                {
                    var before = input.Remembered.ShownDates.Contains(shown);
                    if (before || accept)
                    {
                        _accepted.Add(shown);
                    }

                    if (before)
                    {
                        continue; // shown once against this expected date
                    }
                }

                results.Add(Of(RenewalCheckCodes.OtherDueDate, task) with { StoredDate = task.DueDate, ExpectedDate = plan.DueDate });
            }

            return results;
        }

        /// <summary>The parts of the period that are not there.</summary>
        private static List<string> Missing(ExpectedRenewalResult expected, RenewalRowState? row, List<RenewalTaskRow> tasks, bool doNotRenew)
        {
            var missing = new List<string>();
            if (row is null)
            {
                missing.Add(RenewalMembers.Row);
            }

            if (!(doNotRenew && tasks.Any(t => t.Member == RenewalMembers.DoNotPay)))
            {
                missing.AddRange(expected.Tasks
                    .Where(t => t.Alternative != PlanAlternative.DoNotPayRecord)
                    .Select(t => MemberOf(t.MemberKey))
                    .Where(member => tasks.All(t => t.Member != member)));
            }

            return missing;
        }

        private void Absent(int period, RenewalAttempt? attempt, RenewalRowState? row, List<string> missing, bool closed, bool recordIsHistory)
        {
            var run = attempt is null ? input.Run : attempt.Run;
            if (closed)
            {
                // Nothing is made again where the Tasks are closed, but one that was created and is gone is not one of the closed ones.
                missing.RemoveAll(member => member != RenewalMembers.Row && !(run?.Created.Contains(member) ?? false));
            }

            if (missing.Count == 0)
            {
                return;
            }

            var stopped = run is { InProgress: true, LastWrittenAt: { } written } && now - written >= RunStoppedAfter;
            if (run is { InProgress: true } && !stopped)
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.LookAgain) { Period = period });
                return;
            }

            // A do-not-renew period's one Task may have been its record.
            var eitherSide = !recordIsHistory && missing.Contains(RenewalMembers.Due) && input.Expected.Tasks.Any(t => t.Alternative == PlanAlternative.DoNotPayRecord);
            var gone = run is null ? [] : missing.Where(run.Created.Contains).ToList();
            if (run is not null && eitherSide && !gone.Contains(RenewalMembers.Due) && run.Created.Contains(RenewalMembers.DoNotPay))
            {
                gone.Add(RenewalMembers.DoNotPay);
            }

            foreach (var member in gone)
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.Deleted) { Period = period, Member = member });
            }

            if (gone.Count > 0 || closed)
            {
                return; // a person decides first: what was deleted, or what the closed Tasks mean
            }

            if (stopped || run?.RefusalCode is not null)
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.RunNotApplied) { Period = period, Reason = run!.RefusalCode ?? RunNotFinishedReason });
                return;
            }

            if (row is null || attempt is { Run: null, TaskIds.Count: 0 })
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.Start) { Period = period });
                return;
            }

            // IP holds the period's open row, so it was planned: only Tasks are not there.
            IEnumerable<string?> members = eitherSide ? new string?[] { null } : missing;
            foreach (var member in members)
            {
                Add(new RenewalCheckResult(RenewalCheckCodes.TaskMissing) { Period = period, Member = member });
            }
        }

        private static RenewalCheckResult NeedsConfirming(int period, IEnumerable<RenewalTaskRow> tasks) => OfClosed(
            RenewalCheckCodes.NeedsConfirming, period, tasks.Where(t => t.State != RenewalTaskState.Open && t.Member != RenewalMembers.Instruction));

        private static RenewalCheckResult OfClosed(string code, int period, IEnumerable<RenewalTaskRow> tasks)
        {
            var closed = tasks.ToList();
            return new RenewalCheckResult(code) { Period = period, RowIds = closed.Select(t => t.Id).ToList(), TaskOutcomes = closed.Select(t => t.Outcome).ToList() };
        }

        private static RenewalCheckResult Of(string code, RenewalTaskRow task) => new(code) { Period = task.Period, Member = task.Member, RowIds = [task.Id] };

        private static string MemberOf(string memberKey) => memberKey[(memberKey.IndexOf('/', StringComparison.Ordinal) + 1)..];
    }
}
