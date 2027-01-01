using Spaarke.Dataverse;
using Spaarke.Rules.Canonical;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Recalculation;

/// <summary>What a change-set item does to the docket (task 413, <c>notes/task-413-design-escalation.md</c>, 413a decision 2).</summary>
internal enum ChangeSetItemKind
{
    /// <summary>A date of a matched Task moves. The only kind 413a applies.</summary>
    Changed = 1,

    /// <summary>A Task the new plan would create. Counted and listed, never applied until the status-field owner exists (Q-404-1/2).</summary>
    Created = 2,

    /// <summary>A matched Task the new plan no longer has. Counted and listed, never applied (Q-404-1/2).</summary>
    Superseded = 3,

    /// <summary>
    /// D10 / D12: a matched Task whose new-version intent id is not yet held and whose dates do not move under the new rule version: an open
    /// Task with no date move, a completed, closed or Pending one (never moved), or one that a later version of the rule made than the plan's (also an error,
    /// <see cref="RecalculationCodes.TaskOfLaterVersion"/>; its dates may differ from the plan's). Apply writes only the D7 claim for the new-version intent id, so a
    /// later <c>rules.evaluate</c> is AlreadyApplied instead of a duplicate; rollback leaves it alone (the claim is kept, D7). Never for a renewal period's
    /// Task (task 405n, <see cref="ChangeSetItem.IsGuardedPeriodTask"/>): the executor looks for that Task before every create, and a claim that outlives it
    /// would keep the period without a Task.
    /// </summary>
    ClaimOnly = 4,

    /// <summary>
    /// Task 405n: a date of a matched renewal Task that the plan leaves as it is, while a held change of that date is open. Apply writes nothing to the Task and
    /// closes the held changes the date no longer needs. Any other date that does not move is only counted. Rollback leaves it alone.
    /// </summary>
    Unchanged = 5,
}

/// <summary>
/// How a Task is matched across a rules change (413a decision 1): its source Action (<c>sprk_sourceaction</c>), its rule key
/// (<c>sprk_rulekey</c>) and its member key (<c>sprk_memberkey</c>). <c>sprk_intentkey</c> is never part of the match and never rewritten.
/// Values are taken as written (ordinal, no trimming), as <c>IntentId</c> takes them.
/// </summary>
internal sealed record ChangeSetMatchKey(Guid SourceActionId, string RuleKey, string MemberKey)
{
    /// <summary>Why the key cannot be used, or <see langword="null"/> when it can.</summary>
    internal string? Problem() =>
        SourceActionId == Guid.Empty
        || string.IsNullOrWhiteSpace(RuleKey) || RuleKey.Length > EngineEventColumns.RuleKeyMaxLength
        || string.IsNullOrWhiteSpace(MemberKey)
            ? "the source Action, the rule key (within its column length) and the member key are all required"
            : null;
}

/// <summary>
/// A Task's engine stamp before a recalculation changed it (task 413a-3, design escalation D8): the rule version, release and content hash it
/// carried, and its engine and calendar versions when set. Read at compute; rollback writes it back (FR-14). Ids and hashes only. The rule key
/// is the item's <see cref="ChangeSetMatchKey.RuleKey"/> (an identity stamp, never changed).
/// </summary>
internal sealed record ChangeSetStamp(string RuleVersion, string ReleaseId, string ContentHash)
{
    public string? EngineVersion { get; init; }

    public string? CalendarVersion { get; init; }

    /// <summary>The engine stamp this records, for the Task of <paramref name="ruleKey"/>.</summary>
    internal EngineEventStamp For(string ruleKey) =>
        new(ruleKey, RuleVersion, ReleaseId, ContentHash) { EngineVersion = EngineVersion, CalendarVersion = CalendarVersion };
}

/// <summary>
/// One line of a recalculation change set. Built only through <see cref="Changed"/>, <see cref="Created"/> and <see cref="Superseded"/>
/// (the constructor is private), so every item holds exactly the members its kind has.
/// </summary>
/// <remarks>
/// An item is always about a Task in the NON-secure partition. A secure partition has no item type at all: it is only ever the counts of
/// <see cref="SecureWaiting"/> (uac-r2 answer to D2, 2026-12-11: no ids, names or values, and nothing stored).
/// </remarks>
internal sealed record ChangeSetItem
{
    /// <summary>The date columns of a matched Task that an item may move: exactly the field members of <see cref="EngineEventUpdate"/>
    /// (its <c>Fields()</c>), the only columns the engine writer can change.</summary>
    internal static readonly IReadOnlySet<string> DateColumns =
        new HashSet<string>([EngineEventColumns.FinalDueDate, EngineEventColumns.BaseDate, EventStateColumns.DueDate], StringComparer.Ordinal);

    private ChangeSetItem(ChangeSetItemKind kind, ChangeSetMatchKey key)
    {
        Kind = kind;
        Key = key;
    }

    public ChangeSetItemKind Kind { get; }

    /// <summary>The matching key of the Task (or, for <see cref="ChangeSetItemKind.Created"/>, of the Task the plan would create).</summary>
    public ChangeSetMatchKey Key { get; }

    /// <summary>The matched Task (<c>sprk_event</c> id). <see langword="null"/> for <see cref="ChangeSetItemKind.Created"/>.</summary>
    public Guid? TaskId { get; private init; }

    /// <summary><see cref="ChangeSetItemKind.Changed"/>: the date column that moves; <see cref="ChangeSetItemKind.Unchanged"/>: the one that stands (one of
    /// <see cref="DateColumns"/>).</summary>
    public string? Column { get; private init; }

    /// <summary><see cref="ChangeSetItemKind.Changed"/> only: the value read when the change set was computed (<see langword="null"/>: empty).
    /// Apply expects it (413a decision 3, <c>ExpectedFieldValue</c>). On an <see cref="ChangeSetItemKind.Unchanged"/> item it is <see cref="After"/>.</summary>
    public DateOnly? Before { get; private init; }

    /// <summary>The new date: required for <see cref="ChangeSetItemKind.Changed"/> (the writer cannot clear a date), optional for
    /// <see cref="ChangeSetItemKind.Created"/> (the planned due date), never set for <see cref="ChangeSetItemKind.Superseded"/>.</summary>
    public DateOnly? After { get; private init; }

    /// <summary>
    /// The NEW-version intent id (<c>Spaarke.Rules.Plans.IntentId</c>, <c>sha256:</c> and 64 hex digits). For
    /// <see cref="ChangeSetItemKind.Changed"/>, apply writes the executor claim for this id pointing at the matched Task, so a later
    /// <c>rules.evaluate</c> of the same Action gets AlreadyApplied instead of a duplicate (413a decision 1), except for a renewal period's Task
    /// (<see cref="IsGuardedPeriodTask"/>). For
    /// <see cref="ChangeSetItemKind.Created"/>, the intent the new plan would create. Never set for <see cref="ChangeSetItemKind.Superseded"/>.
    /// </summary>
    public string? NewIntentId { get; private init; }

    /// <summary><see cref="ChangeSetItemKind.Changed"/> only (D8): the new rule version apply stamps (with the set's
    /// <see cref="RecalculationChangeSet.ReleaseId"/> and <see cref="NewContentHash"/>).</summary>
    public string? NewRuleVersion { get; private init; }

    /// <summary><see cref="ChangeSetItemKind.Changed"/> only (D8): the new rule's content hash apply stamps.</summary>
    public string? NewContentHash { get; private init; }

    /// <summary><see cref="ChangeSetItemKind.Changed"/> and <see cref="ChangeSetItemKind.ClaimOnly"/> (D11): the engine version current at compute,
    /// which apply stamps; <see langword="null"/> when the plan named none.</summary>
    public string? NewEngineVersion { get; private init; }

    /// <summary><see cref="ChangeSetItemKind.Changed"/> and <see cref="ChangeSetItemKind.ClaimOnly"/> (D11): the calendar version current at compute,
    /// which apply stamps; <see langword="null"/> when the plan named none.</summary>
    public string? NewCalendarVersion { get; private init; }

    /// <summary><see cref="ChangeSetItemKind.Changed"/> only (D8): the Task's stamp before the change, read at compute; rollback writes it back.</summary>
    public ChangeSetStamp? BeforeStamp { get; private init; }

    /// <summary>
    /// <see cref="ChangeSetItemKind.Changed"/> and <see cref="ChangeSetItemKind.ClaimOnly"/> (task 411c S2, uac-r2 F2 of ruling C): the right of the
    /// source Action's own trusted evaluate run at compute (<c>ActionTrustedRight.RightId</c>). Apply and rollback write nothing to, and create
    /// nothing for, a Task whose own K3-checked engine right (a Task's own, the one its stamps name) is another right. <see langword="null"/> (a set that did not carry it) is
    /// refused there, never trusted. An id only.
    /// </summary>
    public Guid? ActionRightId { get; private init; }

    /// <summary>
    /// Task 405ad (rule 22a): the Action whose plan gives this date, when the Task's source Action (<see cref="Key"/>) was corrected and another completion Action of
    /// the same period answers. <see langword="null"/>: the source Action's own plan. The Task keeps its source Action, its key and its seal's right and period. A
    /// build that does not know the member refuses the stored set. An id only.
    /// </summary>
    public Guid? AnsweringActionId { get; private init; }

    /// <summary>The Action whose plan, recorded inputs and facts the date goes by.</summary>
    internal Guid PlannedByActionId => AnsweringActionId ?? Key.SourceActionId;

    /// <summary>A date change of <paramref name="column"/> on the matched Task <paramref name="taskId"/>.</summary>
    internal static ChangeSetItem Changed(
        Guid taskId, string column, DateOnly? before, DateOnly after, ChangeSetMatchKey key, string newIntentId,
        string newRuleVersion, string newContentHash, ChangeSetStamp beforeStamp, string? newEngineVersion = null, string? newCalendarVersion = null,
        Guid? actionRightId = null) =>
        new(ChangeSetItemKind.Changed, key)
        {
            TaskId = taskId,
            Column = column,
            Before = before,
            After = after,
            NewIntentId = newIntentId,
            NewRuleVersion = newRuleVersion,
            NewContentHash = newContentHash,
            BeforeStamp = beforeStamp,
            NewEngineVersion = newEngineVersion,
            NewCalendarVersion = newCalendarVersion,
            ActionRightId = actionRightId,
        };

    /// <summary>The stamp apply writes (<see cref="ChangeSetItemKind.Changed"/> and <see cref="ChangeSetItemKind.ClaimOnly"/>): the new rule
    /// version and hash under the set's release, and the engine and calendar versions current at compute (D11).</summary>
    internal EngineEventStamp NewStamp(string releaseId) =>
        new(Key.RuleKey, NewRuleVersion!, releaseId, NewContentHash!) { EngineVersion = NewEngineVersion, CalendarVersion = NewCalendarVersion };

    /// <summary>The stamp rollback writes back (<see cref="ChangeSetItemKind.Changed"/> only): the Task's stamp before the change.</summary>
    internal EngineEventStamp EarlierStamp() => BeforeStamp!.For(Key.RuleKey);

    /// <summary>A Task the new plan would create (listed, never applied in 413a).</summary>
    internal static ChangeSetItem Created(ChangeSetMatchKey key, string newIntentId, DateOnly? dueDate) =>
        new(ChangeSetItemKind.Created, key) { NewIntentId = newIntentId, After = dueDate };

    /// <summary>A matched Task the new plan no longer has (listed, never applied in 413a).</summary>
    internal static ChangeSetItem Superseded(Guid taskId, ChangeSetMatchKey key) =>
        new(ChangeSetItemKind.Superseded, key) { TaskId = taskId };

    /// <summary>D10: the new-version claim for the matched Task <paramref name="taskId"/>, whose dates apply does not move.</summary>
    internal static ChangeSetItem ClaimOnly(
        Guid taskId, ChangeSetMatchKey key, string newIntentId, string newRuleVersion, string newContentHash, string? newEngineVersion,
        string? newCalendarVersion, Guid? actionRightId = null) =>
        new(ChangeSetItemKind.ClaimOnly, key)
        {
            TaskId = taskId,
            NewIntentId = newIntentId,
            NewRuleVersion = newRuleVersion,
            NewContentHash = newContentHash,
            NewEngineVersion = newEngineVersion,
            NewCalendarVersion = newCalendarVersion,
            ActionRightId = actionRightId,
        };

    /// <summary>Task 405n: the plan leaves <paramref name="column"/> of the matched renewal Task <paramref name="taskId"/> at <paramref name="date"/>.</summary>
    internal static ChangeSetItem Unchanged(
        Guid taskId, string column, DateOnly date, ChangeSetMatchKey key, string newRuleVersion, string newContentHash, string? newEngineVersion,
        string? newCalendarVersion, Guid? actionRightId = null) =>
        new(ChangeSetItemKind.Unchanged, key)
        {
            TaskId = taskId,
            Column = column,
            Before = date,
            After = date,
            NewRuleVersion = newRuleVersion,
            NewContentHash = newContentHash,
            NewEngineVersion = newEngineVersion,
            NewCalendarVersion = newCalendarVersion,
            ActionRightId = actionRightId,
        };

    /// <summary>
    /// Task 405n (slice 2g): the item is about a renewal period's Task that the executor looks for before every create, under any key
    /// (<c>RenewalPeriodTaskGuard.FindAsync</c>), so the next evaluation makes no second one and no claim-only row is written for it. Which members those are is
    /// <see cref="RenewalTaskMember.GuardedTaskPeriodOf"/>, the reading the executor uses too.
    /// </summary>
    /// <remarks>
    /// The executor asks for a planned Task only, never for a system Action, and an item stores no event kind. An item that moves the base date is a system
    /// Action's (a Task's dates are the other two), so it is not one. An item that names no date is judged by its member key alone, which is enough: only
    /// <c>CycleScheduleEvaluator</c> plans these keys, always for a Task, and a member key a rule's author writes is letters and digits only, never with a colon
    /// or a slash. If a system Action ever had such a key, its claim-only item would be refused, not written: compute counts it as an error.
    /// </remarks>
    internal bool IsGuardedPeriodTask() => Column != EngineEventColumns.BaseDate && RenewalTaskMember.GuardedTaskPeriodOf(Key.MemberKey) is not null;

    /// <summary>The same item, naming <paramref name="actionRightId"/> as its source Action's right (a test of a set that carries another).</summary>
    internal ChangeSetItem WithActionRight(Guid? actionRightId) => this with { ActionRightId = actionRightId };

    /// <summary>The same item with <paramref name="answeringActionId"/> as the Action whose plan gives its date (null: the source Action's own).</summary>
    internal ChangeSetItem AnsweredBy(Guid? answeringActionId) => this with { AnsweringActionId = answeringActionId };

    /// <summary>Why the item cannot be stored or applied, or <see langword="null"/> when it can.</summary>
    internal string? Problem()
    {
        if (Key is null)
            return "the matching key is required";
        if (Key.Problem() is { } keyProblem)
            return keyProblem;
        if (AnsweringActionId is { } answering
            && (answering == Guid.Empty || answering == Key.SourceActionId || Kind is not (ChangeSetItemKind.Changed or ChangeSetItemKind.Unchanged) || !IsGuardedPeriodTask()))
            return "only a date of a renewal period's Task names another Action that answers";

        switch (Kind)
        {
            case ChangeSetItemKind.Changed:
                if (TaskId is not { } task || task == Guid.Empty)
                    return "a changed item names its Task";
                if (Column is null || !DateColumns.Contains(Column))
                    return "a changed item moves one of the engine's date columns";
                if (ActionRightId == Guid.Empty)
                    return "a changed item names its Action's right, or none";
                if (After is null)
                    return "a changed item has a new date";
                if (Before == After)
                    return "a changed item changes its date";
                if (!ContentHash.IsWellFormed(NewIntentId))
                    return "a changed item carries the new version's intent id";
                if (BeforeStamp is null)
                    return "a changed item carries the Task's stamp before the change";
                if (BeforeStamp.For(Key.RuleKey).Problem() is not null)
                    return "the Task's earlier stamp is not a writable engine stamp";
                return NewStampProblem() is null ? null : "a changed item carries the new rule version and content hash";
            case ChangeSetItemKind.ClaimOnly:
                if (TaskId is not { } claimed || claimed == Guid.Empty)
                    return "a claim-only item names its Task";
                if (ActionRightId == Guid.Empty)
                    return "a claim-only item names its Action's right, or none";
                if (Column is not null || Before is not null || After is not null || BeforeStamp is not null)
                    return "a claim-only item moves no date and carries no earlier stamp";
                if (IsGuardedPeriodTask())
                    return "a renewal period's Task has no claim-only item: calculate the change set again";
                if (!ContentHash.IsWellFormed(NewIntentId))
                    return "a claim-only item carries the new version's intent id";
                return NewStampProblem() is null ? null : "a claim-only item carries the new rule version and content hash";
            case ChangeSetItemKind.Unchanged:
                if (TaskId is not { } standing || standing == Guid.Empty)
                    return "an unchanged item names its Task";
                if (Column is null || !DateColumns.Contains(Column) || RenewalTaskMember.AnyPeriodOf(Key.MemberKey) is null)
                    return "an unchanged item names one of the engine's date columns of a renewal Task";
                if (ActionRightId == Guid.Empty)
                    return "an unchanged item names its Action's right, or none";
                if (After is null || Before != After)
                    return "an unchanged item has one date";
                if (NewIntentId is not null || BeforeStamp is not null)
                    return "an unchanged item carries no intent id and no earlier stamp";
                return NewStampProblem() is null ? null : "an unchanged item carries the rule version and content hash of the plan";
            case ChangeSetItemKind.Created:
                if (TaskId is not null || Column is not null || Before is not null || HasStamps() || ActionRightId is not null)
                    return "a created item names no Task, column, earlier date or stamp";
                return ContentHash.IsWellFormed(NewIntentId) ? null : "a created item carries its intent id";
            case ChangeSetItemKind.Superseded:
                if (TaskId is not { } superseded || superseded == Guid.Empty)
                    return "a superseded item names its Task";
                return Column is null && Before is null && After is null && NewIntentId is null && !HasStamps() && ActionRightId is null
                    ? null
                    : "a superseded item carries no column, date, intent id or stamp";
            default:
                return "unknown item kind";
        }
    }

    private bool HasStamps() =>
        NewRuleVersion is not null || NewContentHash is not null || BeforeStamp is not null || NewEngineVersion is not null || NewCalendarVersion is not null;

    // The new stamp's release is the set's: checked here with a placeholder release, and whole in RecalculationChangeSet.Problem.
    private string? NewStampProblem() =>
        NewRuleVersion is null || NewContentHash is null ? "no new stamp" : NewStamp("release").Problem();
}

/// <summary>Why a change set was computed (task 405n, slice 2b): what its rollback does with a renewal date depends on it.</summary>
internal enum ChangeSetOrigin
{
    /// <summary>Another rules release was applied.</summary>
    Release = 1,

    /// <summary>A person corrected a date the plans are made from. Its renewal dates are changed back by correcting that date again, not by a rollback.</summary>
    CorrectedDate = 2,
}

/// <summary>
/// The secure partitions of a change set that wait for 413c (uac-r2 answer to D2, 2026-12-11): COUNTS ONLY. There is deliberately no
/// member that could hold an id, a name or a value; a secure Task cannot be expressed as a <see cref="ChangeSetItem"/>. Never stored:
/// the <c>sprk_rulesimulation</c> counts and the report exclude secure events with no aggregate for them (303 condition b, owner decision
/// U-22), so the store writes nothing of this.
/// </summary>
/// <param name="Partitions">How many secure families have items waiting.</param>
/// <param name="Items">How many items wait in them.</param>
internal sealed record SecureWaiting(int Partitions, int Items)
{
    internal static SecureWaiting None { get; } = new(0, 0);

    internal string? Problem() =>
        Partitions < 0 || Items < 0 || (Partitions == 0) != (Items == 0) || Items < Partitions
            ? "secure waiting counts are non-negative, and a waiting partition has at least one item"
            : null;
}

/// <summary>A Task of a plan that a person left out when recording its Action (task 408b-2), and the date the plan gives it: ids, keys and dates, never who or why.</summary>
/// <param name="Key">The Action, the rule and the member.</param>
/// <param name="RightId">The Action's own right, which the Task would be on.</param>
/// <param name="Before">The date that was stored for the Task when the set was calculated.</param>
/// <param name="After">The date the plan gives; the same as <paramref name="Before"/> when it did not move.</param>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="ChangeSetItem"/>, a Task that is there or is to be created. (2) Extension: a further kind of item
/// is counted and shown with the others, and this one must be in no count. (3) Cost of doing nothing: an apply has no plan any more, so a left-out Task keeps an old date, and
/// the later Tasks that are calculated from it are wrong.
/// </remarks>
internal sealed record LeftOutTaskDate(ChangeSetMatchKey Key, Guid RightId, DateOnly Before, DateOnly After)
{
    /// <summary>
    /// True when <see cref="Before"/> was the date the person saw: no run had given another one. False with no <see cref="BeforeRunId"/>: the set does not say where the date
    /// was from (one stored before it was kept), and a rollback leaves the date.
    /// </summary>
    public bool BeforeIsSeenDate { get; init; }

    /// <summary>The run that had given <see cref="Before"/>; null when none had, and when it is not known.</summary>
    public Guid? BeforeRunId { get; init; }

    internal string? Problem() =>
        Key is null ? "a left-out Task names its key"
        : RightId == Guid.Empty ? "a left-out Task names its right"
        : BeforeRunId == Guid.Empty || (BeforeIsSeenDate && BeforeRunId is not null) ? "the date of a left-out Task was the seen one or a run's, not both"
        : Key.Problem();
}

/// <summary>
/// A recalculation change set (task 413a-2): the per-Task before and after values of one run, over the non-secure partition only. The
/// per-line diff is stored as a Stored File and the <c>sprk_rulesimulation</c> row carries counts and statuses only
/// (<see cref="ChangeSetStore"/>; 413a decision 4).
/// </summary>
/// <param name="RunId">The recalculation run. The simulation row id and the report file id are derived from it.</param>
/// <param name="Items">The listed lines: changed, created, superseded, claim-only and (task 405n) unchanged with an open held change. At most <see cref="MaxItems"/>.</param>
internal sealed record RecalculationChangeSet(Guid RunId, IReadOnlyList<ChangeSetItem> Items)
{
    /// <summary>413a decision 4: at most 5,000 items per change set; above that the store refuses (<see cref="ChangeSetStoreCodes.TooLarge"/>).</summary>
    internal const int MaxItems = 5000;

    /// <summary>D8: the release the change set was computed under, which apply stamps on every Task it changes.</summary>
    public required string ReleaseId { get; init; }

    /// <summary>Matched Tasks found unchanged (counted; listed only for <see cref="ChangeSetItemKind.Unchanged"/>).</summary>
    public int UnchangedCount { get; init; }

    /// <summary>Changes held for a person to accept (FR-17; counted, not listed).</summary>
    public int HeldCount { get; init; }

    /// <summary>What the run could not evaluate or a person must look at (counted, not listed; a Task that a later version of the rule made than the plan's may also
    /// have a claim-only item).</summary>
    public int ErrorCount { get; init; }

    /// <summary>
    /// uac-r2 K3 ruling (413a-3): of <see cref="ErrorCount"/>, the typed engine rows under an Action that were not selected because they are
    /// not a plan's Task this application created (<c>rules.recalc.row_not_selected</c>). The stored error count holds them, and the report
    /// carries this count as <c>notSelectedCount</c> (task 413a-4; non-secure rows only, as a count, like the error count), so a set read back
    /// from the store has it. Never more than <see cref="ErrorCount"/>.
    /// </summary>
    public int NotSelectedCount { get; init; }

    /// <summary>
    /// Task 405n: why the set was computed. <see langword="null"/>: the set does not say (a report stored before it did), and its rollback then treats its
    /// renewal dates as those of a corrected date.
    /// </summary>
    public ChangeSetOrigin? Origin { get; init; }

    /// <summary>
    /// Task 405n: what the renewal dates of the set were made from, one entry per source Action with a changed (or listed unchanged) renewal date, each with the periods of
    /// those dates only. An Action without an entry recorded none: that is never "the same as now". Read through <see cref="RenewalOf"/>.
    /// </summary>
    public IReadOnlyList<ActionRenewalInputs> Renewals { get; init; } = [];

    /// <summary>
    /// Task 405ad: the Actions the set leaves out because it could not be told whether they were corrected, each once, none of them held as secure. Part of
    /// <see cref="ErrorCount"/>. With any, the set is incomplete (<see cref="RecalculationCodes.IncompleteText"/>), and applying it does not settle them.
    /// </summary>
    public IReadOnlyList<OmittedAction> Omitted { get; init; } = [];

    /// <summary>
    /// Task 405ad: the Actions the set does not calculate because it cannot be told which right they are about, or because their source Action was deleted, counted by reason, in the order of the codes. Not part of
    /// <see cref="ErrorCount"/> and not in <see cref="SecureWaiting"/>. The report carries it; a set stored before it did has none.
    /// </summary>
    public IReadOnlyList<NotCalculatedActions> NotCalculated { get; init; } = [];

    /// <summary>
    /// Task 408b-2: the Tasks of the plans that a person left out when recording their Action, each with the date it had and the date the plan gives. They are no items and are in
    /// no count. Applying the set stores the date with the choice and creates nothing. An output that shows them asks <c>LeftOutTaskVisibility</c> for each one first.
    /// </summary>
    public IReadOnlyList<LeftOutTaskDate> LeftOutByPerson { get; init; } = [];

    /// <summary>The text a person reads for <see cref="NotCalculated"/>; null when there are none.</summary>
    internal string? NotCalculatedText => NotCalculatedActions.TextOf(NotCalculated);

    /// <summary>
    /// What the date of <paramref name="item"/> (its Task, column and <see cref="ChangeSetItem.After"/>) was made from: the entry of the Action whose plan gives it
    /// (<see cref="ChangeSetItem.PlannedByActionId"/>), or <see langword="null"/> when none was recorded.
    /// </summary>
    internal ActionRenewalInputs? RenewalOf(ChangeSetItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Renewals.FirstOrDefault(r => r.ActionId == item.PlannedByActionId);
    }

    /// <summary>
    /// The secure partitions waiting for 413c, as counts. <see langword="null"/> when not known: a change set read back from the store,
    /// because nothing about secure partitions is ever stored.
    /// </summary>
    public SecureWaiting? SecureWaiting { get; init; }

    /// <summary>The distinct Tasks with at least one changed date (<c>sprk_changedcount</c>).</summary>
    public int ChangedTaskCount => Items.Where(i => i.Kind == ChangeSetItemKind.Changed).Select(i => i.TaskId).Distinct().Count();

    /// <summary>The Tasks the new plan would create (<c>sprk_createdcount</c>).</summary>
    public int CreatedCount => Items.Count(i => i.Kind == ChangeSetItemKind.Created);

    /// <summary>The Tasks the new plan no longer has (<c>sprk_supersededcount</c>).</summary>
    public int SupersededCount => Items.Count(i => i.Kind == ChangeSetItemKind.Superseded);

    /// <summary>D10: the matched Tasks whose dates apply does not move but whose new-version claim it writes (counted in the report).</summary>
    public int ClaimOnlyCount => Items.Count(i => i.Kind == ChangeSetItemKind.ClaimOnly);

    /// <summary>True when the change set has more than <see cref="MaxItems"/> items.</summary>
    public bool IsTooLarge => Items.Count > MaxItems || LeftOutByPerson.Count > MaxItems;

    /// <summary>Why the change set cannot be stored (size aside: <see cref="IsTooLarge"/>), or <see langword="null"/> when it can.</summary>
    internal string? Problem()
    {
        if (RunId == Guid.Empty)
            return "a change set names its run";
        if (string.IsNullOrWhiteSpace(ReleaseId) || ReleaseId.Length > EngineEventColumns.ReleaseIdMaxLength)
            return "a change set names its release, within its column length";
        if (Items is null)
            return "a change set has an item list";
        if (UnchangedCount < 0 || HeldCount < 0 || ErrorCount < 0 || NotSelectedCount < 0)
            return "counts are never negative";
        if (NotSelectedCount > ErrorCount)
            return "the rows not selected are part of the error count";
        if (SecureWaiting?.Problem() is { } secureProblem)
            return secureProblem;
        if (Origin is { } origin && !Enum.IsDefined(origin))
            return "a change set names a known origin, or none";
        if (Renewals is null || Renewals.Any(r => r is null) || Renewals.GroupBy(r => r.ActionId).Any(g => g.Count() > 1))
            return "a change set keeps one entry of renewal inputs per Action";
        if (Renewals.Select(r => r.Problem()).FirstOrDefault(p => p is not null) is { } renewalProblem)
            return renewalProblem;

        if (Omitted is null || Omitted.Any(o => o is null || o.Problem() is not null) || Omitted.DistinctBy(o => o.ActionId).Count() != Omitted.Count)
            return "a change set names each omitted Action once, with its code";
        if (NotCalculated is null || NotCalculated.Any(n => n is null || n.Problem() is not null) || NotCalculated.DistinctBy(n => n.Code).Count() != NotCalculated.Count)
            return "a change set counts the Actions it does not calculate once per known reason";
        if (LeftOutByPerson is null || LeftOutByPerson.Any(l => l is null || l.Problem() is not null) || LeftOutByPerson.DistinctBy(l => l.Key).Count() != LeftOutByPerson.Count)
            return "a change set names each left-out Task once, with its right";
        if (NotSelectedCount + Omitted.Count > ErrorCount)
            return "the omitted Actions are part of the error count";

        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i] is null)
                return $"item {i} is missing";
            if (Items[i].Problem() is { } itemProblem)
                return $"item {i}: {itemProblem}";
        }

        // One line per change: a Task's column moves once, a Task is superseded once, and an intent is planned once.
        if (Items.Where(i => i.Kind is ChangeSetItemKind.Changed or ChangeSetItemKind.Unchanged).GroupBy(i => (i.TaskId, i.Column)).Any(g => g.Count() > 1))
            return "a Task's column appears in more than one changed or unchanged item";
        if (Items.Where(i => i.Kind is ChangeSetItemKind.Changed or ChangeSetItemKind.Unchanged).GroupBy(i => i.TaskId)
            .Any(g => g.Select(i => (i.Key, i.AnsweringActionId, i.NewRuleVersion, i.NewContentHash)).Distinct().Count() > 1))
            return "the changed and unchanged items of one Task disagree on its key or stamp";

        // D8: one row has one stamp, so every changed item of a Task carries the same key, intent, new stamp and earlier stamp.
        if (Items.Where(i => i.Kind == ChangeSetItemKind.Changed).GroupBy(i => i.TaskId)
            .Any(g => g.Select(i => (i.Key, i.NewIntentId, i.NewRuleVersion, i.NewContentHash, i.NewEngineVersion, i.NewCalendarVersion, i.BeforeStamp, i.ActionRightId)).Distinct().Count() > 1))
            return "the changed items of one Task disagree on its key, intent or stamps";
        // Task 411c S2 (uac-r2 pass 2 F4, defence in depth): one Action has one trusted run right, so every Changed, ClaimOnly and Unchanged item under it names the
        // same one (or none: a report stored before it carried the right, which apply refuses).
        if (Items.Where(i => i.Kind is ChangeSetItemKind.Changed or ChangeSetItemKind.ClaimOnly or ChangeSetItemKind.Unchanged).GroupBy(i => i.Key.SourceActionId)
            .Any(g => g.Select(i => i.ActionRightId).Distinct().Count() > 1))
            return "the items of one source Action name more than one Action right";
        if (Items.Any(i => (i.Kind is ChangeSetItemKind.Changed or ChangeSetItemKind.ClaimOnly or ChangeSetItemKind.Unchanged) && i.NewStamp(ReleaseId).Problem() is not null))
            return "an item's new stamp is not a writable engine stamp";
        if (Items.Where(i => i.Kind == ChangeSetItemKind.ClaimOnly).GroupBy(i => i.TaskId).Any(g => g.Count() > 1))
            return "a Task is claimed more than once";
        if (Items.Where(i => i.Kind == ChangeSetItemKind.Superseded).GroupBy(i => i.TaskId).Any(g => g.Count() > 1))
            return "a Task is superseded more than once";
        if (Items.Where(i => i.Kind == ChangeSetItemKind.Created).GroupBy(i => i.NewIntentId, StringComparer.Ordinal).Any(g => g.Count() > 1))
            return "an intent is created more than once";
        var changedTasks = Items.Where(i => i.Kind is ChangeSetItemKind.Changed or ChangeSetItemKind.Unchanged).Select(i => i.TaskId).ToHashSet();
        var claimedTasks = Items.Where(i => i.Kind == ChangeSetItemKind.ClaimOnly).Select(i => i.TaskId).ToHashSet();
        if (Items.Any(i => (i.Kind is ChangeSetItemKind.Changed or ChangeSetItemKind.Superseded) && claimedTasks.Contains(i.TaskId)))
            return "a claim-only Task is also changed or superseded";
        return Items.Any(i => i.Kind == ChangeSetItemKind.Superseded && changedTasks.Contains(i.TaskId))
            ? "a Task is both changed (or listed unchanged) and superseded"
            : null;
    }
}
