using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>What the check remembers is kept for a right and slot. <paramref name="Slot"/> is null when no slot is expected for the right.</summary>
/// <param name="DesignItemId">The design item of the right; null when it is the right as a whole.</param>
internal sealed record RenewalCheckKey(Guid RightId, string? Slot, Guid? DesignItemId = null);

/// <summary>An inputs fingerprint as it was stored, with the planner number it was computed with: the two count only together.</summary>
internal sealed record RenewalStoredFingerprint(string Value, int PlannerNumber);

/// <summary>What a person acknowledged (written by task 405p). The right is the row's own.</summary>
internal sealed record RenewalAcknowledgement(int Period, Guid By, DateTimeOffset On, LocalDate? GraceDate);

/// <summary>The decision about a slot as its row keeps it (task 405o).</summary>
/// <param name="Kind">What was decided.</param>
/// <param name="Code">Why, as in <see cref="RenewalStartDecision.Code"/>.</param>
/// <param name="RunId">The run that a start would make or take up again: it stands for the Action and the pass key, from which it is computed.</param>
internal sealed record RenewalStoredStart(RenewalStartKind Kind, string? Code, Guid? RunId);

/// <summary>The last evaluation the check started for a slot.</summary>
/// <param name="RunId">Its run, which is there once the evaluation has begun.</param>
/// <param name="On">When it was started.</param>
internal sealed record RenewalLastStart(Guid RunId, DateTimeOffset On);

/// <summary>A slot that a later tick acts on: its start is made or still to be made, or could not be decided.</summary>
internal sealed record RenewalDueStart(RenewalCheckKey Key, RenewalStoredStart Start, RenewalLastStart? Last, LocalDate? DueDate)
{
    /// <summary>The version number of its row: of two rows the one with the lower number was written longer ago. 0 when it is not known.</summary>
    public long Version { get; init; }
}

/// <summary>The stored row of one right and slot.</summary>
internal sealed record RenewalSlotRow(Guid Id, RenewalCheckKey Key)
{
    public int? ExpectedPeriod { get; init; }

    public string? State { get; init; }

    public string? Reason { get; init; }

    /// <summary>The due date of the expected period.</summary>
    public LocalDate? DueDate { get; init; }

    /// <summary>The due date of the abandoned period the start decision is about; null when it is about the expected one. For the order of the starts only.</summary>
    public LocalDate? AskedDueDate { get; init; }

    public Guid? LastTaskId { get; init; }

    public RenewalStoredFingerprint? Fingerprint { get; init; }

    /// <summary>What the check decided to start for the slot (task 405o); null when nothing was decided, or nothing is to be started or said.</summary>
    public RenewalStoredStart? Start { get; init; }

    /// <summary>The last evaluation the check started for the slot; null when it started none.</summary>
    public RenewalLastStart? LastStart { get; init; }

    /// <summary>How often a start was made once more for the inputs <see cref="AttemptsOf"/>. Every other attempt is read from the runs.</summary>
    public int Attempts { get; init; }

    /// <summary>What <see cref="Attempts"/> counts for (<see cref="AttemptsOfText"/>).</summary>
    public string? AttemptsOf { get; init; }

    /// <summary>The count that is kept for these inputs and this Action, with its mark; null when the one that is kept is of others, or its text is of another form.</summary>
    internal RenewalKeptCount? CountFor(string? inputs) =>
        AttemptsOf?.LastIndexOf(':') is > 0 and { } at && string.Equals(AttemptsOf, AttemptsOfText(inputs, AttemptsOf[(at + 1)..]), StringComparison.Ordinal)
            ? new RenewalKeptCount(AttemptsOf[(at + 1)..], Attempts)
            : null;

    /// <summary>What a count is kept for: the inputs and the Action (<see cref="RenewalCheckRecord.StartInputsOf"/>; a fixed word when they cannot be written), and the run it is counted from
    /// (<see cref="RenewalStartDecision.Mark"/>). It has 88 characters at most.</summary>
    internal static string AttemptsOfText(string? inputs, string mark) => $"{inputs ?? "unwritten"}:{mark}";

    public RenewalAcknowledgement? Acknowledgement { get; init; }

    /// <summary>Of the row with no slot: the start of the first pass since the last complete check of the right that could not check it, later by every day on which the row of its family was not found; null when
    /// no other day is to be counted.</summary>
    public DateTimeOffset? NotCheckedSince { get; init; }
}

/// <summary>The stored states of a right's finding Task (task 405m).</summary>
internal static class RenewalFindingTaskStates
{
    /// <summary>A write of the Task has begun and nothing says yet that it is done.</summary>
    internal const string Making = "making";

    internal const string Made = "made";

    /// <summary>A person cancelled the Task, and the lines that were on it are quiet.</summary>
    internal const string Quieted = "quieted";

    /// <summary>The states of a line: it is on the Task, or quiet after a cancel. A line that is gone has none.</summary>
    internal const string LineShown = "shown";

    internal const string LineQuiet = "quiet";
}

/// <summary>What is stored of the one Task that shows a right's findings (task 405m).</summary>
/// <param name="TaskId">The Task.</param>
/// <param name="Generation">1, and one more each time a person deleted the Task.</param>
/// <param name="State">One of <see cref="RenewalFindingTaskStates"/>.</param>
internal sealed record RenewalFindingTaskRow(Guid TaskId, int Generation, string State)
{
    /// <summary>The hash of the text that was written last.</summary>
    public string? TextHash { get; init; }

    /// <summary>The contact the check assigned the Task to; null when it assigned nobody.</summary>
    public Guid? Assigned { get; init; }

    /// <summary>The contact the last answer is about; null when there is no answer.</summary>
    public Guid? Asked { get; init; }
}

/// <summary>What is stored of one line of that Task: a period and which of its Tasks, both null for the line about the right as a whole.</summary>
/// <param name="Period">The period.</param>
/// <param name="Member">Which Task of it: <see cref="RenewalMembers.Due"/>, <see cref="RenewalMembers.Grace"/> or <see cref="RenewalMembers.Instruction"/>.</param>
/// <param name="ShownDate">The date the line shows.</param>
/// <param name="QuietUntil">The day a quiet line comes back; null: it is on the Task.</param>
internal sealed record RenewalFindingLineRow(int? Period, string? Member, LocalDate? ShownDate, LocalDate? QuietUntil = null)
{
    internal bool IsQuiet => QuietUntil is not null;
}

/// <summary>A stored finding that the last pass saw.</summary>
internal sealed record RenewalFindingRow(Guid Id, RenewalCheckKey Key, string Code)
{
    public int? Period { get; init; }

    public int? ThroughPeriod { get; init; }

    public int? StoredThroughPeriod { get; init; }

    public int? ExpectedThroughPeriod { get; init; }

    public string? Member { get; init; }

    /// <summary>The Task or renewal row, for a code that is said once for each.</summary>
    public Guid? RowId { get; init; }

    public string? Reason { get; init; }

    public LocalDate? DueDate { get; init; }

    public LocalDate? StoredDate { get; init; }

    /// <summary>The start of the pass that first saw it.</summary>
    public required DateTimeOffset FirstSeenOn { get; init; }

    /// <summary>1, or 2 once a pass that started at least <see cref="RenewalCheckStore.BetweenPasses"/> later saw it too. Not counted further.</summary>
    public required int PassesSeen { get; init; }

    /// <summary>A date this many days away, or nearer, is shown at once.</summary>
    internal const int DueSoonDays = 30;

    /// <summary>
    /// It may be shown: two passes saw it, or its due date is within <see cref="DueSoonDays"/> of <paramref name="today"/> or past. That a Task has no seal needs no second
    /// pass. Worked out from what is stored; nobody is told here.
    /// </summary>
    internal bool IsReadyToShow(LocalDate today) => IsReadyToShow(today, DueDate);

    /// <summary>The same for a line that shows <paramref name="due"/>: that date counts, and not the one of the finding (task 405m).</summary>
    internal bool IsReadyToShow(LocalDate today, LocalDate? due) =>
        PassesSeen >= RenewalCheckStore.EnoughPasses || IsDueSoon(today, due) || Code is RenewalCheckCodes.TaskMadeBeforeSeal or RenewalCheckCodes.TaskHasNoSeal;

    internal bool IsDueSoon(LocalDate today) => IsDueSoon(today, DueDate);

    private static bool IsDueSoon(LocalDate today, LocalDate? due) => due <= today.PlusDays(DueSoonDays);

    /// <summary>
    /// It is shown one by one. While the alert about missing seals is open (<see cref="RenewalPassState.MissingSealAlertRaised"/>), a missing seal is part of the alert, unless its
    /// period is due soon. Every other finding is always shown by itself.
    /// </summary>
    internal bool IsShownByItself(LocalDate today, bool alertOpen) => IsShownByItself(today, alertOpen, DueDate);

    /// <summary>The same for a line that shows <paramref name="due"/> (task 405m).</summary>
    internal bool IsShownByItself(LocalDate today, bool alertOpen, LocalDate? due) => !alertOpen || !RenewalMissingSeal.Is(Code) || IsDueSoon(today, due);
}

/// <summary>The codes of a Task whose seal is missing. A seal that does not match is not one of them.</summary>
internal static class RenewalMissingSeal
{
    internal static bool Is(string code) => code is RenewalCheckCodes.TaskMadeBeforeSeal or RenewalCheckCodes.TaskHasNoSeal;
}

/// <summary>A stored finding about one open engine Task that belongs to no right's findings. It names the Task and no right.</summary>
internal sealed record RenewalTaskFindingRow(Guid Id, Guid TaskId, string Code)
{
    /// <summary>The start of the pass that first saw it with this code.</summary>
    public required DateTimeOffset FirstSeenOn { get; init; }

    public required int PassesSeen { get; init; }

    /// <summary>The start of the last pass that saw it.</summary>
    public DateTimeOffset? LastSeenOn { get; init; }

    /// <summary>As <see cref="RenewalFindingRow.IsReadyToShow"/>. The period of the Task is not known, so no date makes it ready earlier.</summary>
    internal bool IsReadyToShow => PassesSeen >= RenewalCheckStore.EnoughPasses || RenewalMissingSeal.Is(Code);

    /// <summary>As <see cref="RenewalFindingRow.IsShownByItself"/>.</summary>
    internal bool IsShownByItself(bool alertOpen) => !alertOpen || !RenewalMissingSeal.Is(Code);
}

/// <summary>What the walk over the open engine Tasks saw of one Task whose seal is not verified.</summary>
/// <param name="TaskId">The Task.</param>
/// <param name="Code">What its seal says; null when it could not be asked, and what is stored of the Task then stays.</param>
internal readonly record struct RenewalTaskSeen(Guid TaskId, string? Code);

/// <summary>A right that could not be checked when a pass asked last.</summary>
/// <param name="RightId">The right.</param>
/// <param name="FindingSince">The start of the pass that first had it as a finding; null while it failed once only.</param>
internal readonly record struct RenewalNotChecked(Guid RightId, DateTimeOffset? FindingSince)
{
    /// <summary>Why the pass could not check it when it asked last.</summary>
    public string? Reason { get; init; }

    /// <summary>As <see cref="RenewalSlotRow.NotCheckedSince"/>.</summary>
    public DateTimeOffset? Since { get; init; }
}

/// <summary>For one log entry: the first ids of the rows a pass replaced, and of those that are still not this application's own.</summary>
internal sealed record RenewalRowsNotOwn(IReadOnlyList<Guid> Replaced, IReadOnlyList<Guid> Left);

/// <summary>A row that was not used, because this application did not create it or did not modify it last, or because it is not at its own id.</summary>
internal sealed record RenewalRowNotUsed(Guid Id, RunIntegrity Integrity);

/// <summary>What one pass found for one right and slot.</summary>
internal sealed record RenewalCheckRecord(RenewalCheckKey Key, RenewalComparisonOutcome Outcome)
{
    /// <summary>When the pass started: the first-seen time of a new finding.</summary>
    public required DateTimeOffset PassStartedOn { get; init; }

    /// <summary>The period that is expected, and its due date; null when none is.</summary>
    public int? Period { get; init; }

    public LocalDate? DueDate { get; init; }

    /// <summary>The fingerprint of today's inputs. Null when it was not computed, or when the tick decides nothing (<see cref="RenewalCheckTick.StartActions"/>): the stored one then stays as it is, so a
    /// change stays a change until a tick decided about it.</summary>
    public RenewalStoredFingerprint? Fingerprint { get; init; }

    /// <summary>The Task last seen for the slot.</summary>
    public Guid? LastTaskId { get; init; }

    /// <summary>The due dates IP has for other periods, for a finding about one of them.</summary>
    public IReadOnlyDictionary<int, LocalDate> DueDates { get; init; } = new Dictionary<int, LocalDate>();

    /// <summary>The findings of the check itself, beside those of <see cref="Outcome"/>. They are not the state of the slot.</summary>
    public IReadOnlyList<RenewalOwnFinding> Own { get; init; } = [];

    /// <summary>
    /// The codes that here are about the right as a whole. Such a result is kept with no slot, once for the right: every slot's comparison says it, and the first record
    /// that has it gives its period and reason.
    /// </summary>
    public IReadOnlySet<string> OfTheRight { get; init; } = new HashSet<string>();

    /// <summary>Why the expected period could not be checked, when that is so: it is then the state, and <see cref="Outcome"/> holds the results that stand.</summary>
    public string? NotChecked { get; init; }

    /// <summary>
    /// A part of the right was not compared: a period that was not checked, a history that cannot be relied on, or a plan that could not be made. That nothing was found there
    /// does not say that nothing is left.
    /// </summary>
    internal bool IsNotCompared => NotChecked is not null || Outcome.Results.Any(r => r.Code is RenewalCheckCodes.HistoryUnreadable or RenewalCheckCodes.CouldNotPlan);

    /// <summary>What the check would start for the slot (task 405o); null when the tick decides nothing, and nothing is then kept of an earlier decision.</summary>
    public RenewalStartDecision? Start { get; init; }

    /// <summary>The newest period that stands abandoned under an instruction, as a check pass of it is planned, when the decision is about that one; null when it is about the expected one.</summary>
    public RenewalSlotPlan? Abandoned { get; init; }

    /// <summary>The period <see cref="Abandoned"/> is of has neither open work nor its closed record (<see cref="RenewalOwnCodes.AbandonedWithoutRecord"/>).</summary>
    public bool IsWithoutRecord { get; init; }

    /// <summary>Why a person decides about the period and nothing is started for it, by what its row or its Tasks hold: a code of <see cref="RenewalStartCodes"/>, or null.</summary>
    public string? ForAPerson { get; init; }

    /// <summary>A later period stands after the one that is expected, so the decision its row holds is nobody's to change any more: nothing is started for it and nobody is shown it.</summary>
    public bool IsTakenOver { get; init; }

    /// <summary>The period the decision is about; null when none is.</summary>
    internal int? AskedPeriod => Abandoned is { } plan ? plan.Expected.Period : Period;

    /// <summary>The due date the slot is taken by: of the period the decision is about, as its row has it, else the one of the expected period.</summary>
    internal LocalDate? AskedDueDate => Abandoned?.Expected.Period is { } period && DueDates.TryGetValue(period, out var due) ? due : DueDate;

    /// <summary>What a start of <paramref name="actionId"/> for the slot is counted by: the inputs and the Action; null when the inputs cannot be written.</summary>
    internal string? StartInputsOf(Guid actionId)
    {
        (int planner, string? value) = Abandoned is { } plan ? (RenewalInputsFingerprint.PlannerNumber, plan.Fingerprint) : (Fingerprint?.PlannerNumber ?? 0, Fingerprint?.Value);
        return AskedPeriod is { } period && value is not null && RenewalCheckPassKey.InputsOf(planner, period, value) is { } inputs ? $"{inputs}:{actionId:N}" : null;
    }

    /// <summary>What is kept as the state: the result that asks for nothing, a start or another look, else the first finding.</summary>
    internal (string Code, string? Reason) State
    {
        get
        {
            if (NotChecked is { } why)
                return (RenewalOwnCodes.CouldNotCheck, why);
            var says = Outcome.Results.FirstOrDefault(IsState) ?? Outcome.Results[0];
            return (says.Code, says.Reason);
        }
    }

    /// <summary>A result that says how the slot stands and is no finding.</summary>
    internal static bool IsState(RenewalCheckResult result) =>
        result.Next is RenewalCheckNext.None or RenewalCheckNext.Start or RenewalCheckNext.LookAgain;

    /// <summary>
    /// With no slot in <see cref="Key"/>: the slot of each Task that was compared, by its id. A finding is then kept under the slot of its own
    /// rows, so the same period of two slots is two findings.
    /// </summary>
    public IReadOnlyDictionary<Guid, string> RowSlots { get; init; } = new Dictionary<Guid, string>();
}

/// <summary>What came of a write.</summary>
internal enum RenewalWriteOutcome
{
    /// <summary>Everything is stored as it is already; nothing was written.</summary>
    Unchanged,

    Written,

    /// <summary>A row changed after it was read; nothing was written, and the next pass reads it again.</summary>
    Conflict,

    /// <summary>Who wrote a row, or its version, is not known; nothing was written, and the next pass reads it again.</summary>
    WriterUnknown,
}

/// <param name="Replaced">The ids of the rows that were not this application's own and were replaced.</param>
internal sealed record RenewalWriteResult(RenewalWriteOutcome Outcome, IReadOnlyList<Guid> Replaced)
{
    /// <summary>Everything is stored as it was to be.</summary>
    internal bool IsKept => Outcome is RenewalWriteOutcome.Unchanged or RenewalWriteOutcome.Written;

    /// <summary>The findings that were recorded, as they are stored now; empty when nothing was kept.</summary>
    public IReadOnlyList<RenewalRecordedFinding> Findings { get; init; } = [];
}

/// <summary>One walk of the pass. <paramref name="Position"/>: the last id it has done, null at its beginning. <paramref name="DoneOn"/>: null while it is not complete.</summary>
internal readonly record struct RenewalWalk(Guid? Position, DateTimeOffset? DoneOn);

/// <summary>What the pass has counted so far.</summary>
internal sealed record RenewalPassCounts
{
    public int Planned { get; init; }

    public int Equal { get; init; }

    public int ToStart { get; init; }

    public int ToShow { get; init; }

    public int CouldNotPlan { get; init; }

    public int CouldNotCheck { get; init; }

    /// <summary>Rights no rule covers. A right of a type that has no renewal fee is not among them.</summary>
    public int NoRule { get; init; }

    public int RowsIgnored { get; init; }

    public int RowsReplaced { get; init; }

    public int CompletedNatively { get; init; }

    public int Acknowledged { get; init; }

    public int SealMismatch { get; init; }

    public int MadeBeforeSeal { get; init; }

    public int HasNoSeal { get; init; }

    /// <summary>Among the Tasks whose seal is missing: the periods due within 30 days, and the Tasks whose period is not known.</summary>
    public int MissingSealDueSoon { get; init; }

    public int MissingSealNoPeriod { get; init; }

    /// <summary>The Tasks that show a right's findings (task 405m), counted only when the check keeps them.</summary>
    public int FindingTasksMade { get; init; }

    public int FindingTasksReopened { get; init; }

    public int FindingTasksClosed { get; init; }

    public int FindingTasksNotOwn { get; init; }

    public int FindingTasksWithoutOwner { get; init; }

    public int FindingTasksNotDone { get; init; }

    public int FindingLinesQuiet { get; init; }

    public int FindingAssigneesNone { get; init; }

    public int FindingAssigneesRefused { get; init; }

    public int FindingAssigneesNotAnswered { get; init; }

    /// <summary>The open finding Tasks that are assigned to nobody after this pass, whoever or whatever left them so. The three counts above say why the check itself named nobody.</summary>
    public int FindingTasksUnassigned { get; init; }

    /// <summary>The engine Tasks whose seal is missing, both kinds together.</summary>
    internal int MissingSeals => MadeBeforeSeal + HasNoSeal;

    internal RenewalPassCounts Plus(RenewalPassCounts more) => new()
    {
        Planned = Planned + more.Planned,
        Equal = Equal + more.Equal,
        ToStart = ToStart + more.ToStart,
        ToShow = ToShow + more.ToShow,
        CouldNotPlan = CouldNotPlan + more.CouldNotPlan,
        CouldNotCheck = CouldNotCheck + more.CouldNotCheck,
        NoRule = NoRule + more.NoRule,
        RowsIgnored = RowsIgnored + more.RowsIgnored,
        RowsReplaced = RowsReplaced + more.RowsReplaced,
        CompletedNatively = CompletedNatively + more.CompletedNatively,
        Acknowledged = Acknowledged + more.Acknowledged,
        SealMismatch = SealMismatch + more.SealMismatch,
        MadeBeforeSeal = MadeBeforeSeal + more.MadeBeforeSeal,
        HasNoSeal = HasNoSeal + more.HasNoSeal,
        MissingSealDueSoon = MissingSealDueSoon + more.MissingSealDueSoon,
        MissingSealNoPeriod = MissingSealNoPeriod + more.MissingSealNoPeriod,
        FindingTasksMade = FindingTasksMade + more.FindingTasksMade,
        FindingTasksReopened = FindingTasksReopened + more.FindingTasksReopened,
        FindingTasksClosed = FindingTasksClosed + more.FindingTasksClosed,
        FindingTasksNotOwn = FindingTasksNotOwn + more.FindingTasksNotOwn,
        FindingTasksWithoutOwner = FindingTasksWithoutOwner + more.FindingTasksWithoutOwner,
        FindingTasksNotDone = FindingTasksNotDone + more.FindingTasksNotDone,
        FindingLinesQuiet = FindingLinesQuiet + more.FindingLinesQuiet,
        FindingAssigneesNone = FindingAssigneesNone + more.FindingAssigneesNone,
        FindingAssigneesRefused = FindingAssigneesRefused + more.FindingAssigneesRefused,
        FindingAssigneesNotAnswered = FindingAssigneesNotAnswered + more.FindingAssigneesNotAnswered,
        FindingTasksUnassigned = FindingTasksUnassigned + more.FindingTasksUnassigned,
    };
}

/// <summary>The state of the pass: one row at a fixed id, and one row for each office with rights no rule covers.</summary>
internal sealed record RenewalPassState
{
    public required DateTimeOffset PassStartedOn { get; init; }

    /// <summary>Null while the pass is not complete.</summary>
    public DateTimeOffset? PassEndedOn { get; init; }

    /// <summary>When the first try since the last complete pass started: a pass that starts again keeps it. Null when the pass is complete.</summary>
    public DateTimeOffset? FirstTryOn { get; init; }

    /// <summary>The walk over the rights, by right id.</summary>
    public RenewalWalk Rights { get; init; }

    /// <summary>The walk over the open engine Tasks for the seal check, by row id.</summary>
    public RenewalWalk Tasks { get; init; }

    /// <summary>The walk over the Actions, by row id. Kept for task 405aj; nothing walks them yet.</summary>
    public RenewalWalk Actions { get; init; }

    public RenewalPassCounts Counts { get; init; } = new();

    /// <summary>False once the seal of a Task could not be asked in this pass.</summary>
    public bool SealChecked { get; init; }

    /// <summary>The alert that stands for the missing seals. Its numbers are those of <see cref="Counts"/> and <see cref="MissingSealEarliestDue"/>, as far as this pass counted.</summary>
    public bool MissingSealAlertRaised { get; init; }

    /// <summary>The start of sealing that the check saw last. A pass begins with the one of the pass before it.</summary>
    public DateTimeOffset? SealStart { get; init; }

    /// <summary>Both walks are done and every seal was asked. The alert's numbers are complete only then.</summary>
    internal bool IsComplete => PassEndedOn is not null && SealChecked;

    public LocalDate? MissingSealEarliestDue { get; init; }

    /// <summary>Of the rights this pass could not check, the one that is a finding for longest.</summary>
    public Guid? OldestUncheckedRight { get; init; }

    /// <summary>The rights this pass could not check and of which it could not keep that either, so that no row of them says it. Null: the row holds something else in its place
    /// (<see cref="OtherReason"/>), so how many they are can't be told.</summary>
    public int? RightsNotKept { get; init; } = 0;

    /// <summary>What the row holds where the number of <see cref="RightsNotKept"/> belongs, when it is not that number. It stays as it is, and it is no reason of anything the check says.</summary>
    public string? OtherReason { get; init; }

    public RenewalCheckMode Mode { get; init; }

    public string? ReleaseId { get; init; }

    /// <summary>Rights no rule covers, by office code.</summary>
    public IReadOnlyDictionary<string, int> NoRuleByOffice { get; init; } = new Dictionary<string, int>();
}

/// <summary>When the check last ran to its end and began to try again, as far as the run-state row says so (task 405m).</summary>
/// <param name="IsTrusted">False: there is a row, and it is not one this application wrote. The times are then empty.</param>
/// <param name="LastCompletedOn">When the last complete pass ended. Null when there is none, and while a pass is open: a first try is always later than the pass before it.</param>
/// <param name="FirstTryOn">When the first try since then started. Null when there was none.</param>
internal readonly record struct RenewalPassTimes(bool IsTrusted, DateTimeOffset? LastCompletedOn, DateTimeOffset? FirstTryOn);

/// <summary>A row as it was read, with who wrote it. Only an <see cref="RunIntegrity.Intact"/> row at its own id is ever used.</summary>
internal sealed record StoredCheckRow(Entity Row, RunIntegrity Integrity)
{
    internal Guid Id => Row.Id;

    internal RenewalCheckRowKind? Kind { get; } = KindIn(Row);

    /// <summary>The key columns, when the row is at the id they give; null otherwise.</summary>
    internal IReadOnlyDictionary<string, object?>? Key { get; } = KindIn(Row) is { } kind ? Column.KeyOf(Row, kind) : null;

    /// <summary>The version a conditional write names; null when the read gave none.</summary>
    internal string? Version => Row.RowVersion is { Length: > 0 } version
        ? version
        : Row.GetAttributeValue<long?>(RunRecorder.VersionNumberColumn)?.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal bool Used => Integrity == RunIntegrity.Intact && (Id == Column.RunStateId || Key is not null);

    private static RenewalCheckRowKind? KindIn(Entity row) =>
        row.GetAttributeValue<OptionSetValue>(Column.Kind)?.Value is { } value && Enum.IsDefined((RenewalCheckRowKind)value) ? (RenewalCheckRowKind)value : null;
}

/// <summary>The rows of a page of rights as one read gave them.</summary>
internal sealed class RenewalCheckRows
{
    private readonly Dictionary<Guid, StoredCheckRow> _rows;

    internal RenewalCheckRows(IEnumerable<StoredCheckRow> rows) => _rows = rows.ToDictionary(r => r.Id);

    internal IReadOnlyDictionary<Guid, StoredCheckRow> ById => _rows;

    /// <summary>The rows that were not used, for the count of the pass.</summary>
    internal IReadOnlyList<RenewalRowNotUsed> NotUsed => [.. _rows.Values.Where(r => !r.Used).Select(r => new RenewalRowNotUsed(r.Id, r.Integrity))];

    /// <summary>The row of the slot; null when there is none this application wrote.</summary>
    internal RenewalSlotRow? Slot(RenewalCheckKey key)
    {
        var id = Column.IdOf(RenewalCheckRowKind.Slot, RenewalCheckStore.KeyValues(key));
        if (!_rows.TryGetValue(id, out var stored) || !stored.Used)
            return null;
        var row = stored.Row;
        return new RenewalSlotRow(id, key)
        {
            ExpectedPeriod = row.GetAttributeValue<int?>(Column.Period),
            State = Column.CodeIn(row, Column.CheckState),
            Reason = Column.CodeIn(row, Column.ReasonCode),
            DueDate = Column.DateIn(row, Column.DueDate),
            AskedDueDate = Column.DateIn(row, Column.StoredDate),
            LastTaskId = Column.IdIn(row, Column.TaskId),
            Fingerprint = FingerprintIn(row, Column.Fingerprint, Column.FingerprintPlanner),
            Start = RenewalStartKinds.Of(Column.CodeIn(row, Column.StartKind)) is { } start
                ? new RenewalStoredStart(start, Column.CodeIn(row, Column.StartCode), Column.IdIn(row, Column.StartRunId))
                : null,
            LastStart = Column.IdIn(row, Column.LastRunId) is { } run && Column.InstantIn(row, Column.LastAttemptOn) is { } started ? new RenewalLastStart(run, started) : null,
            Attempts = Column.CountIn(row, Column.Attempts),
            AttemptsOf = Column.CodeIn(row, Column.AttemptsOf),
            Acknowledgement = row.GetAttributeValue<int?>(Column.AckPeriod) is { } period && Column.IdIn(row, Column.AckBy) is { } by
                    && Column.InstantIn(row, Column.AckOn) is { } on
                ? new RenewalAcknowledgement(period, by, on, Column.DateIn(row, Column.AckGraceDate))
                : null,
            NotCheckedSince = Column.InstantIn(row, Column.FirstSeenOn),
        };
    }

    /// <summary>What is stored of the right's finding Task; null when there is no row of it this application wrote.</summary>
    internal RenewalFindingTaskRow? FindingTask(Guid rightId) =>
        OfRight(rightId, RenewalCheckRowKind.FindingTask).Select(r => r.Row).SingleOrDefault() is { } row
        && Column.IdIn(row, Column.FindingTaskId) is { } task && Column.CodeIn(row, Column.CheckState) is { } state
            ? new RenewalFindingTaskRow(task, Column.CountIn(row, Column.FindingGeneration), state)
            {
                TextHash = Column.CodeIn(row, Column.Fingerprint),
                Assigned = Column.IdIn(row, Column.FindingAssignee),
                Asked = Column.IdIn(row, Column.FindingAsked),
            }
            : null;

    /// <summary>The lines of the right's finding Task that are on it or quiet.</summary>
    internal IReadOnlyList<RenewalFindingLineRow> FindingLines(Guid rightId) =>
    [
        .. OfRight(rightId, RenewalCheckRowKind.FindingLine).Where(r => Column.CodeIn(r.Row, Column.CheckState) is not null).OrderBy(r => r.Id)
            .Select(r => new RenewalFindingLineRow(
                r.Row.GetAttributeValue<int?>(Column.Period), Column.CodeIn(r.Row, Column.Member), Column.DateIn(r.Row, Column.DueDate), Column.DateIn(r.Row, Column.QuietUntil))),
    ];

    /// <summary>There is a row at the id of the right's one row of that kind, this application's own or not.</summary>
    internal bool HasRowOf(RenewalCheckRowKind kind, Guid rightId) =>
        _rows.ContainsKey(Column.IdOf(kind, new Dictionary<string, object?>(StringComparer.Ordinal) { [Column.RightId] = Column.ValueOf(Column.RightId, rightId) }));

    /// <summary>The used rows of a kind whose key has the right and no slot.</summary>
    internal IEnumerable<StoredCheckRow> OfRight(Guid rightId, RenewalCheckRowKind kind) =>
        _rows.Values.Where(r => r.Kind == kind && r.Used && Column.IdIn(r.Row, Column.RightId) == rightId);

    /// <summary>What <see cref="RenewalComparison"/> is given as remembered; <see cref="RenewalMemory.None"/> when no row of this application holds anything.</summary>
    internal RenewalMemory Memory(RenewalCheckKey key) => new()
    {
        ExpectedPeriod = Slot(key)?.ExpectedPeriod,
        ShownDates =
        [
            .. AcceptedDates(key).Select(r =>
                new RenewalShownDate(Column.IdIn(r.Row, Column.TaskId)!.Value, Column.DateIn(r.Row, Column.StoredDate), Column.DateIn(r.Row, Column.DueDate)!.Value)),
        ],
    };

    /// <summary>The rows that hold an accepted date, one for each Task: of two rows of one Task, the one that names a slot, then the one with the lowest id.</summary>
    internal IReadOnlyList<StoredCheckRow> AcceptedDates(RenewalCheckKey key) =>
    [
        .. Of(key, RenewalCheckRowKind.AcceptedDate).Where(r => r.Used && Column.DateIn(r.Row, Column.DueDate) is not null)
            .GroupBy(r => Column.IdIn(r.Row, Column.TaskId)!.Value)
            .Select(g => g.OrderBy(r => r.Key![Column.Slot] is null).ThenBy(r => r.Id).First())
            .OrderBy(r => r.Id),
    ];

    /// <summary>The findings the last pass saw.</summary>
    internal IReadOnlyList<RenewalFindingRow> Findings(RenewalCheckKey key) =>
    [
        .. Of(key, RenewalCheckRowKind.Finding).Where(r => r.Used && Column.InstantIn(r.Row, Column.FirstSeenOn) is not null).OrderBy(r => r.Id).Select(r => FindingOf(key, r.Row)),
    ];

    /// <summary>The finding a row of it holds.</summary>
    internal static RenewalFindingRow FindingOf(RenewalCheckKey key, Entity row) =>
        new(row.Id, key with { Slot = Column.CodeIn(row, Column.Slot) }, Column.CodeIn(row, Column.FindingCode)!)
        {
            Period = row.GetAttributeValue<int?>(Column.Period),
            ThroughPeriod = row.GetAttributeValue<int?>(Column.ThroughPeriod),
            StoredThroughPeriod = row.GetAttributeValue<int?>(Column.StoredThroughPeriod),
            ExpectedThroughPeriod = row.GetAttributeValue<int?>(Column.ExpectedThroughPeriod),
            Member = Column.CodeIn(row, Column.Member),
            RowId = Column.IdIn(row, Column.TaskId),
            Reason = Column.CodeIn(row, Column.ReasonCode),
            DueDate = Column.DateIn(row, Column.DueDate),
            StoredDate = Column.DateIn(row, Column.StoredDate),
            FirstSeenOn = Column.InstantIn(row, Column.FirstSeenOn)!.Value,
            PassesSeen = Column.CountIn(row, Column.PassesSeen),
        };

    /// <summary>The findings of rights that say something of the seal of one Task, by the Task. A finding the last pass of its right did not see is not among them.</summary>
    internal ILookup<Guid, RenewalFindingRow> SealFindings() => _rows.Values
        .Where(r => r is { Kind: RenewalCheckRowKind.Finding, Used: true } && Column.InstantIn(r.Row, Column.FirstSeenOn) is not null && Column.IdIn(r.Row, Column.RightId) is not null)
        .Select(r => FindingOf(new RenewalCheckKey(Column.IdIn(r.Row, Column.RightId)!.Value, null, Column.IdIn(r.Row, Column.DesignItemId)), r.Row))
        .Where(f => f.RowId is not null && (f.Code == RenewalCheckCodes.TaskChangedOutside || RenewalMissingSeal.Is(f.Code)))
        .ToLookup(f => f.RowId!.Value);

    /// <summary>The findings about single Tasks that belong to no right's findings.</summary>
    internal IReadOnlyList<RenewalTaskFindingRow> TaskFindings() =>
    [
        .. _rows.Values.Where(r => r is { Kind: RenewalCheckRowKind.TaskFinding, Used: true } && Column.InstantIn(r.Row, Column.FirstSeenOn) is not null).OrderBy(r => r.Id).Select(r =>
            new RenewalTaskFindingRow(r.Id, Column.IdIn(r.Row, Column.TaskId)!.Value, Column.CodeIn(r.Row, Column.FindingCode) ?? Column.NotACode)
            {
                FirstSeenOn = Column.InstantIn(r.Row, Column.FirstSeenOn)!.Value,
                PassesSeen = Column.CountIn(r.Row, Column.PassesSeen),
                LastSeenOn = Column.InstantIn(r.Row, Column.PassStartedOn),
            }),
    ];

    /// <summary>The slots the check has a row for, whoever wrote it, for the right as a whole; null among them for a row with no slot.</summary>
    internal IReadOnlyList<string?> SlotsOf(Guid rightId) =>
        [.. Of(new RenewalCheckKey(rightId, null), RenewalCheckRowKind.Slot).Select(r => r.Key![Column.Slot] as string).OrderBy(s => s, StringComparer.Ordinal)];

    /// <summary>
    /// The rows of one kind that belong to the key, used or not, each at its own id. A key with no slot is the right as a whole: its findings and
    /// accepted dates are those of every slot. A finding kept with no slot was about the right as a whole, so it belongs to every slot's key.
    /// </summary>
    internal IEnumerable<StoredCheckRow> Of(RenewalCheckKey key, RenewalCheckRowKind kind)
    {
        var wanted = RenewalCheckStore.KeyValues(key);
        return _rows.Values.Where(r => r.Kind == kind && r.Key is { } own
            && Column.Same(own[Column.RightId], wanted[Column.RightId])
            && Column.Same(own[Column.DesignItemId], wanted[Column.DesignItemId])
            && (key.Slot is null || own[Column.Slot] is null || Column.Same(own[Column.Slot], wanted[Column.Slot])));
    }

    private static RenewalStoredFingerprint? FingerprintIn(Entity row, string value, string planner) =>
        Column.CodeIn(row, value) is { } text && row.GetAttributeValue<int?>(planner) is { } number ? new(text, number) : null;
}

/// <summary>The state of the pass as one read gave it.</summary>
/// <param name="State">Null when no row this application wrote holds it: the pass then starts from the beginning.</param>
internal sealed record RenewalPassStateRead(RenewalPassState? State, RenewalCheckRows Rows);
