using Microsoft.Xrm.Sdk;
using NodaTime;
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

/// <summary>The stored row of one right and slot.</summary>
internal sealed record RenewalSlotRow(Guid Id, RenewalCheckKey Key)
{
    public int? ExpectedPeriod { get; init; }

    public string? State { get; init; }

    public string? Reason { get; init; }

    public LocalDate? DueDate { get; init; }

    public Guid? LastTaskId { get; init; }

    public RenewalStoredFingerprint? Fingerprint { get; init; }

    /// <summary>The fingerprint at the last cancel of the period (task 405o).</summary>
    public RenewalStoredFingerprint? CancelFingerprint { get; init; }

    /// <summary>For display (task 405o): the attempts that decide are read from the runs.</summary>
    public int Attempts { get; init; }

    public DateTimeOffset? LastAttemptOn { get; init; }

    /// <summary>The Task that shows the findings, and how often it had to be made again (task 405m).</summary>
    public Guid? FindingTaskId { get; init; }

    public int FindingGeneration { get; init; }

    public int NoticesDue { get; init; }

    public int NoticesSent { get; init; }

    public RenewalAcknowledgement? Acknowledgement { get; init; }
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
    internal bool IsReadyToShow(LocalDate today) =>
        PassesSeen >= RenewalCheckStore.EnoughPasses || IsDueSoon(today) || Code is RenewalCheckCodes.TaskMadeBeforeSeal or RenewalCheckCodes.TaskHasNoSeal;

    internal bool IsDueSoon(LocalDate today) => DueDate is { } due && due <= today.PlusDays(DueSoonDays);

    /// <summary>
    /// It is shown one by one. While the alert about missing seals is open (<see cref="RenewalPassState.MissingSealAlertRaised"/>), a missing seal is part of the alert, unless its
    /// period is due soon. Every other finding is always shown by itself.
    /// </summary>
    internal bool IsShownByItself(LocalDate today, bool alertOpen) => !alertOpen || !RenewalMissingSeal.Is(Code) || IsDueSoon(today);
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
internal readonly record struct RenewalNotChecked(Guid RightId, DateTimeOffset? FindingSince);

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

    /// <summary>The fingerprint of today's inputs. Null when it was not computed: the stored one then stays as it is.</summary>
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
    };
}

/// <summary>The state of the pass: one row at a fixed id, and one row for each office with rights no rule covers.</summary>
internal sealed record RenewalPassState
{
    public required DateTimeOffset PassStartedOn { get; init; }

    /// <summary>Null while the pass is not complete.</summary>
    public DateTimeOffset? PassEndedOn { get; init; }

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

    public RenewalCheckMode Mode { get; init; }

    public string? ReleaseId { get; init; }

    /// <summary>Rights no rule covers, by office code.</summary>
    public IReadOnlyDictionary<string, int> NoRuleByOffice { get; init; } = new Dictionary<string, int>();
}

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
            LastTaskId = Column.IdIn(row, Column.TaskId),
            Fingerprint = FingerprintIn(row, Column.Fingerprint, Column.FingerprintPlanner),
            CancelFingerprint = FingerprintIn(row, Column.CancelFingerprint, Column.CancelFingerprintPlanner),
            Attempts = Column.CountIn(row, Column.Attempts),
            LastAttemptOn = Column.InstantIn(row, Column.LastAttemptOn),
            FindingTaskId = Column.IdIn(row, Column.FindingTaskId),
            FindingGeneration = Column.CountIn(row, Column.FindingGeneration),
            NoticesDue = Column.CountIn(row, Column.NoticesDue),
            NoticesSent = Column.CountIn(row, Column.NoticesSent),
            Acknowledgement = row.GetAttributeValue<int?>(Column.AckPeriod) is { } period && Column.IdIn(row, Column.AckBy) is { } by
                    && Column.InstantIn(row, Column.AckOn) is { } on
                ? new RenewalAcknowledgement(period, by, on, Column.DateIn(row, Column.AckGraceDate))
                : null,
        };
    }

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
