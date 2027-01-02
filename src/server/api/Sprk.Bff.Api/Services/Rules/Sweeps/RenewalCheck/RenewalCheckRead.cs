using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Timeline;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>Why nothing is concluded about a right in this tick. Each is stable, and each means that the right is read again.</summary>
internal static class RenewalReadCodes
{
    /// <summary>The right's renewal rows could not be read whole.</summary>
    internal const string RowsUnavailable = "renewal_check.rows_unavailable";

    /// <summary>The Tasks of the page could not be read whole: said of every right of it.</summary>
    internal const string TasksUnavailable = "renewal_check.tasks_unavailable";

    /// <summary>The right has a Task without a seal, and the start of sealing could not be read in this tick.</summary>
    internal const string SealUnavailable = "renewal_check.seal_unavailable";

    /// <summary>The right's facts could not be read.</summary>
    internal const string FactsUnavailable = "renewal_check.facts_unavailable";

    /// <summary>The right has no facts.</summary>
    internal const string FactsNotFound = "renewal_check.facts_not_found";

    /// <summary>The facts are not read from IP in this environment.</summary>
    internal const string FactsNotLive = "renewal_check.facts_not_live";

    /// <summary>The right's links are still being written.</summary>
    internal const string LinksPending = "renewal_check.links_pending";

    /// <summary>The facts and the renewal rows are not of one moment.</summary>
    internal const string RowsDiffer = "renewal_check.facts_and_rows_differ";

    /// <summary>The row of the family the right names is not found (<see cref="RenewalRightRead.WithoutFamily"/>).</summary>
    internal const string FamilyNotFound = "renewal_check.family_not_found";

    /// <summary>The attempts of the right could not be read.</summary>
    internal const string AttemptsUnavailable = "renewal_check.attempts_unavailable";

    /// <summary>The right's runs, or the Tasks they name, could not be read.</summary>
    internal const string RunsUnavailable = "renewal_check.runs_unavailable";

    /// <summary>A trusted run of a period does not hold its plan or all of its outcomes, so what it created cannot be told.</summary>
    internal const string RunIncomplete = "renewal_check.run_incomplete";

    /// <summary>The Actions of the page could not be read whole: said of every right of it.</summary>
    internal const string ActionsUnavailable = "renewal_check.actions_unavailable";

    /// <summary>What is stored about the ended periods of the right, or about their completion Actions, could not be read.</summary>
    internal const string CompletionsUnavailable = "renewal_check.completions_unavailable";
}

/// <summary>The reasons of the findings about ended periods and their completion Actions, as stable codes.</summary>
internal static class RenewalCompletionReasons
{
    /// <summary>A mark says that a person deleted the Action the period was raised under, or the period's completion Action.</summary>
    internal const string DeletedByPerson = "deleted_by_person";

    /// <summary>The period has a claim row, and it is not verified.</summary>
    internal const string ClaimNotVerified = "claim_not_verified";

    /// <summary>A row holds the key of the period's completion Action, and it is not verified.</summary>
    internal const string ActionNotVerified = "action_not_verified";

    /// <summary>A later period of the right stands (<see cref="RenewalCheckRight.StandsAfter"/>), so nothing waits for this one.</summary>
    internal const string LaterPeriodStands = "later_period_stands";

    /// <summary>The release of the period's rule does not say which Action the outcome records.</summary>
    internal const string ActionUnresolved = "action_unresolved";
}

/// <summary>One right of a page: exactly one of <paramref name="Code"/> and <paramref name="Right"/> is set.</summary>
/// <param name="RightId">The right.</param>
/// <param name="Code">"Could not check": one of <see cref="RenewalReadCodes"/>.</param>
/// <param name="Right">What was read.</param>
internal sealed record RenewalRightRead(Guid RightId, string? Code, RenewalCheckRight? Right)
{
    /// <summary>With <see cref="RenewalReadCodes.FamilyNotFound"/>: what was read of the right beside its facts; null with any other code.</summary>
    public RenewalRightWithoutFamily? WithoutFamily { get; init; }
}

/// <summary>A right whose family's row is not found, so that it has no facts and the rules were not asked.</summary>
/// <param name="Right">Its Tasks, rows, claims and Actions. It has no slots, and nothing that only facts say.</param>
/// <param name="IsManaged">It is not closed, and its own renewal scope is not off.</param>
internal sealed record RenewalRightWithoutFamily(RenewalCheckRight Right, bool IsManaged)
{
    /// <summary>
    /// The due date, where one is known, of each sign that a period of the right is not settled: a slot's expected period as the last check remembers it, an open row, an open Task, and an
    /// evaluation that ended because the family was not known and that nothing followed. Without facts the rules cannot say what is expected. Empty when the engine does not manage the right.
    /// </summary>
    internal IReadOnlyList<LocalDate?> Unsettled(RenewalCheckRows stored, RenewalCheckRuns runs)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(runs);
        if (!IsManaged)
            return [];
        var remembered = stored.SlotsOf(Right.RightId).Select(slot => stored.Slot(new RenewalCheckKey(Right.RightId, slot))).OfType<RenewalSlotRow>();
        var ended = runs.Known.GroupBy(r => r.ActionId).Select(r => r.Last()).Where(r => RenewalAttemptRules.IsOfTheFamily(r.FailedWith));
        return
        [
            .. remembered.Where(s => s.ExpectedPeriod is { } period && !Right.IsEnded(period)).Select(s => s.DueDate),
            .. Right.Rows.Where(r => r is { Trusted: true, Outcome: { } outcome } && RenewalCheckRight.EndOf(outcome) == RenewalPeriodEnd.None && !Right.IsEnded(r.Period)).Select(r => r.DueDate),
            .. Right.Tasks.Where(t => t.Row.Counts && !t.IsUnverified && t.Row.State == RenewalTaskState.Open && !Right.IsEnded(t.Row.Period)).Select(t => t.Row.DueDate),
            .. ended.Where(r => !Right.StandsAfter(Right.Completions.FirstOrDefault(a => a.Id == r.ActionId)?.Period ?? 0)).Select(_ => (LocalDate?)null),
        ];
    }
}

/// <summary>What became of the inputs of a stored fingerprint.</summary>
internal enum RenewalStoredInputs
{
    /// <summary>No fingerprint is stored.</summary>
    NoneStored,

    Equal,

    Changed,

    /// <summary>It was made by another planner, earlier or later: nobody can say whether the inputs changed.</summary>
    NotComparable,

    /// <summary>Today's inputs have no fingerprint.</summary>
    NotComputed,
}

/// <summary>One Task of the check, with what the comparison does not take.</summary>
/// <param name="Row">The Task for the comparison. Its slot is <see cref="NoSlot"/> when its rule is in no slot, or in more than one, of the running release.</param>
/// <param name="RightId">The right it names now; null: none. Trusted only when its seal is verified.</param>
/// <param name="SourceActionId">The Action it names now; null: none.</param>
/// <param name="RunId">The run it names; null: none that is an id.</param>
/// <param name="IntentKey">The key it names.</param>
internal sealed record RenewalCheckTask(RenewalTaskRow Row, Guid? RightId, Guid? SourceActionId, Guid? RunId, string? IntentKey)
{
    /// <summary>The slot of a Task whose slot is not known. No slot of a release has this name.</summary>
    internal const string NoSlot = "";

    /// <summary>It holds a status that is none of <see cref="EventStatusCode.All"/>: whether it is open work can't be told.</summary>
    public bool StatusIsUnknown { get; init; }

    /// <summary>The Task names no source Action.</summary>
    internal bool SourceActionEmpty => SourceActionId is null;

    /// <summary>This application created it and its seal is not verified: its own stamps are not evidence of the right it belongs to.</summary>
    internal bool IsUnverified => Row.AppCreated && Row.Seal != RenewalTaskSeal.Verified;
}

/// <summary>One slot of a right: what is expected, today's inputs, and the newest attempt of each period that was planned again.</summary>
internal sealed record RenewalCheckSlot(RenewalSlotPlan Plan, IReadOnlyDictionary<int, RenewalAttempt> NewestAttempts)
{
    /// <summary>Today's inputs against a stored fingerprint. Another planner's is never compared.</summary>
    internal RenewalStoredInputs InputsAgainst(RenewalStoredFingerprint? stored) =>
        stored is null ? RenewalStoredInputs.NoneStored
        : stored.PlannerNumber != RenewalInputsFingerprint.PlannerNumber ? RenewalStoredInputs.NotComparable
        : Plan.Fingerprint is not { } now ? RenewalStoredInputs.NotComputed
        : string.Equals(now, stored.Value, StringComparison.Ordinal) ? RenewalStoredInputs.Equal
        : RenewalStoredInputs.Changed;
}

/// <summary>How a period's row says that the period ended, as the lists about ended periods take it.</summary>
internal enum RenewalPeriodEnd
{
    /// <summary>It did not: no outcome, or on hold.</summary>
    None,

    /// <summary>Paid, by whatever channel.</summary>
    Paid,

    NotPayable,

    /// <summary>Abandoned by a person's own decision.</summary>
    Abandoned,

    /// <summary>Abandoned under the client's standing instruction: its do-not-pay Task is the record, and no completion Action is recorded.</summary>
    AbandonedByInstruction,

    /// <summary>It ended in a way that no completion Action is recorded for.</summary>
    WithoutCompletion,
}

/// <summary>A verified completion Action of one of the right's renewal periods.</summary>
/// <param name="Id">The Action.</param>
/// <param name="Period">The period its key names.</param>
/// <param name="TypeCode">Its type.</param>
/// <param name="Key">Its key (<c>CompletionActionKey</c>).</param>
/// <param name="Stamp">The rule and release it was recorded with.</param>
/// <param name="Status">Its <c>statuscode</c>; null when the row was read without one.</param>
internal sealed record RenewalCompletionAction(Guid Id, int Period, string TypeCode, string Key, EngineEventStamp Stamp, int? Status);

/// <summary>A verified item of a renewal period that waits for a person: the row of a Task that has no type yet.</summary>
/// <param name="Id">The item.</param>
/// <param name="Slot">The slot of its rule.</param>
/// <param name="Period">The period it was made for.</param>
internal sealed record RenewalHeldItem(Guid Id, string Slot, int Period);

/// <summary>Everything that was read of one right in one tick, but its runs (<see cref="RenewalCheckRuns"/>) and what is read of its ended periods (<see cref="RenewalCheckCompletions"/>).</summary>
internal sealed record RenewalCheckRight
{
    public required Guid RightId { get; init; }

    /// <summary>The right is closed, by its facts' lifecycle.</summary>
    public required bool Closed { get; init; }

    /// <summary>The right names no family, or that family's row is not found. A renewal decision needs the right's family, so nothing is started.</summary>
    public bool FamilyIsUnknown { get; init; }

    /// <summary>One entry for each slot, never empty. A right no slot covers has one entry whose slot is null.</summary>
    public required IReadOnlyList<RenewalCheckSlot> Slots { get; init; }

    /// <summary>What the rules give the newest period that stands abandoned under an instruction (<see cref="RenewalRightPlan.OfAbandoned"/>).</summary>
    public IReadOnlyList<RenewalSlotPlan> OfAbandoned { get; init; } = [];

    /// <summary>What <see cref="Slots"/> were planned with, to ask the rules for the dates of another period (<see cref="ExpectedRenewal.OfPeriod"/>).</summary>
    public ProjectionContext? AskedWith { get; init; }

    /// <summary>The Tasks with a renewal member, of every slot and period, open and closed, active and inactive.</summary>
    public required IReadOnlyList<RenewalCheckTask> Tasks { get; init; }

    /// <summary>The verified items of the right's periods that wait for a person. The comparison does not take them for Tasks.</summary>
    public IReadOnlyList<RenewalHeldItem> HeldItems { get; init; } = [];

    /// <summary>The keys of the verified items of the right's periods that a person closed without confirming them.</summary>
    public IReadOnlySet<string> KeysOfClosedItems { get; init; } = new HashSet<string>();

    /// <summary>The rows at periods' own ids, trusted or not.</summary>
    public required IReadOnlyList<RenewalRowState> Rows { get; init; }

    /// <summary>The same rows with what the comparison does not take: the stored outcome, the decision, the rule and the office zone.</summary>
    public IReadOnlyList<IpRenewalPeriodRow> PeriodRows { get; init; } = [];

    /// <summary>The verified claim of each period: the row that says under which Action the engine raised it.</summary>
    public IReadOnlyDictionary<int, IpRenewalCompletionIntake.PeriodClaim> Claims { get; init; } = new Dictionary<int, IpRenewalCompletionIntake.PeriodClaim>();

    /// <summary>The verified completion Actions of the right's periods.</summary>
    public IReadOnlyList<RenewalCompletionAction> Completions { get; init; } = [];

    /// <summary>The Actions that a verified row of the right was made from by a run: its key is that Action's.</summary>
    public IReadOnlySet<Guid> ActionsWithRows { get; init; } = new HashSet<Guid>();

    /// <summary>The right's Actions that have a run recorded as failed. It leads to the runs and proves nothing.</summary>
    public IReadOnlySet<Guid> ActionsWithFailedRun { get; init; } = new HashSet<Guid>();

    /// <summary>How many renewal rows of the right are a design item's. They are not compared.</summary>
    public required int DesignItemRowsNotCompared { get; init; }

    /// <summary>The right's own renewal history cannot be relied on, as its facts say. They name no row.</summary>
    public required bool HistoryUnreadable { get; init; }

    /// <summary>The same for its parent's.</summary>
    public required bool ParentHistoryUnreadable { get; init; }

    public required int? LastRecordedPeriod { get; init; }

    public required int? ParentLastPaidPeriod { get; init; }

    public required int? SkippedThroughPeriod { get; init; }

    /// <summary>The office of the right, as its facts say; null when they do not. For the count of rights no rule covers.</summary>
    public string? OfficeCode { get; init; }

    /// <summary>The type of the right's filing; null when it is not known.</summary>
    public string? FilingTypeCode { get; init; }

    /// <summary>Whether a Task of the right is not verified, so that its run is asked (<see cref="RenewalCheckReader.ReadRunsAsync"/>).</summary>
    internal bool HasUnverifiedTask => Tasks.Any(t => t.IsUnverified);

    /// <summary>What today's answers say about the right as a whole, which is then the answer for every slot; null when they are each about a slot.</summary>
    internal ExpectedRenewalResult? OfTheWhole => Slots.Select(s => s.Plan.Expected).FirstOrDefault(e =>
        e.Slot is null || e.Code is ExpectedRenewalCodes.ScopeOff or ExpectedRenewalCodes.ScopeNotKnown or ExpectedRenewalCodes.ReinstatementNotTrusted);

    /// <summary>Whether anything is said about the right's ended periods, zones and runs: its history can be relied on, and the engine manages its renewals.</summary>
    internal bool IsJudged => !HistoryUnreadable && Slots.All(s => s.Plan.Expected.Code != ExpectedRenewalCodes.ScopeOff);

    /// <summary>
    /// A period after <paramref name="period"/> stands: a trusted row of another period that is or covers a later one, a verified claim or a Task that counts. That the plan expects
    /// one is not enough.
    /// </summary>
    internal bool StandsAfter(int period) =>
        PeriodRows.Any(r => r.Trusted && r.Period != period && IpFactCodes.LastPeriodCovered(r.Period, r.PeriodsCovered) > period)
        || Claims.Keys.Any(p => p > period) || Tasks.Any(t => t.Row.Counts && t.Row.Period > period);

    /// <summary>A row that has ended covers <paramref name="period"/>: the period's own row, or the row of a block that was recorded at an earlier period.</summary>
    internal bool IsEnded(int period) => OwnRows.Any(r => r.Period <= period && Covers(r, period) && EndOf(r) != RenewalPeriodEnd.None);

    /// <summary>A block that was recorded at an earlier period and has ended covers <paramref name="period"/>, whatever the period's own row holds.</summary>
    internal bool IsInAnEndedBlock(int period) => OwnRows.Any(r => r.Period < period && Covers(r, period) && EndOf(r) != RenewalPeriodEnd.None);

    private static bool Covers(IpRenewalPeriodRow row, int period) => period <= IpFactCodes.LastPeriodCovered(row.Period, row.PeriodsCovered);

    /// <summary>Today's plan says that the series is complete, with nothing for review, and no other slot's rules apply to the right. False when it cannot be told.</summary>
    internal bool SeriesIsComplete => Slots.Any(s => s.Plan.Expected.Code == ExpectedRenewalCodes.SeriesComplete)
        && Slots.All(s => s.Plan.Expected is { Code: ExpectedRenewalCodes.SeriesComplete or ExpectedRenewalCodes.RuleNotMatched or ExpectedRenewalCodes.NoRule, Review.Count: 0 });

    /// <summary>The trusted rows that the right's reinstatements do not leave behind, by period.</summary>
    internal IEnumerable<IpRenewalPeriodRow> OwnRows => PeriodRows.Where(r => r.Trusted
        && !IpRenewalHistory.IsSkipped(new IpRenewalDecisionRow { Id = r.Id, PeriodNumber = r.Period, PeriodsCovered = r.PeriodsCovered }, SkippedThroughPeriod)).OrderBy(r => r.Period);

    /// <summary>
    /// The periods whose row holds the outcome paid, paid by another channel, not payable or abandoned. Of a closed right only the abandoned ones: no next period is due of it. A row that
    /// says it is abandoned by its decision alone holds no outcome yet. Not a period inside an ended block.
    /// </summary>
    internal IEnumerable<IpRenewalPeriodRow> EndedPeriods => OwnRows.Where(r => !IpFactCodes.IsOpenOutcome(r.StoredOutcome) && !IsInAnEndedBlock(r.Period) && EndOf(r) switch
    {
        RenewalPeriodEnd.Abandoned or RenewalPeriodEnd.AbandonedByInstruction => true,
        RenewalPeriodEnd.Paid or RenewalPeriodEnd.NotPayable => !Closed,
        _ => false,
    });

    /// <summary>How the period of <paramref name="row"/> ended; null for an outcome this build does not know.</summary>
    internal static RenewalPeriodEnd? EndOf(IpRenewalPeriodRow row) => row.Outcome is { } outcome ? EndOf(outcome) : null;

#pragma warning disable CS8524 // Unnamed enum values only, which IpRenewalRowReader.OutcomeOf never gives. A new member does not build (CS8509) until it is named here (task 405ah).
    internal static RenewalPeriodEnd EndOf(RenewalPeriodOutcome outcome) => outcome switch
    {
        RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.OnHold => RenewalPeriodEnd.None,
        RenewalPeriodOutcome.Paid or RenewalPeriodOutcome.PaidOtherChannel or RenewalPeriodOutcome.PaidOtherChannelAtCreation => RenewalPeriodEnd.Paid,
        RenewalPeriodOutcome.NotPayable => RenewalPeriodEnd.NotPayable,
        RenewalPeriodOutcome.Abandoned => RenewalPeriodEnd.Abandoned,
        RenewalPeriodOutcome.StandingAbandoned => RenewalPeriodEnd.AbandonedByInstruction,
        RenewalPeriodOutcome.Lapsed or RenewalPeriodOutcome.Cancelled or RenewalPeriodOutcome.NotPaid => RenewalPeriodEnd.WithoutCompletion,
    };
#pragma warning restore CS8524

    /// <summary>
    /// The input of the comparison for one slot. Without <paramref name="runs"/> no run of the period is known, which the comparison takes for "there is none":
    /// a result other than equal then needs the runs, and the comparison is asked again with them.
    /// </summary>
    /// <param name="slot">What is expected of the slot.</param>
    /// <param name="remembered">What the last pass remembered.</param>
    /// <param name="runs">The right's runs, once they were read.</param>
    /// <param name="tasks">The Tasks to compare, when the caller has placed them; null: all of the right, with those the runs name.</param>
    /// <remarks>
    /// <para><see cref="RenewalComparisonInput.CloseRefusedNoRow"/> is false: a refused close is stored nowhere, so there is nothing to read it from.</para>
    /// <para>The facts name no row of a history that cannot be relied on. The ids given with it are those of the rows at periods' own ids that are not this application's
    /// own or hold an outcome this build does not know; a row at any other id, a design item's and the parent's rows are not named.</para>
    /// </remarks>
    internal RenewalComparisonInput InputFor(
        RenewalCheckSlot slot, RenewalMemory remembered, RenewalCheckRuns? runs = null, IReadOnlyList<RenewalCheckTask>? tasks = null)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(remembered);
        if (runs is { Code: { } code })
            throw new InvalidOperationException(code);

        var expected = slot.Plan.Expected;
        return new RenewalComparisonInput
        {
            Expected = expected,
            RightClosed = Closed,
            Tasks = [.. (tasks ?? TasksWith(runs)).Select(t => t.Row)],
            Rows = Rows,
            UnreadableHistory = HistoryUnreadable ? [.. Rows.Where(r => !r.Trusted || r.Outcome is null).OrderBy(r => r.Period).Select(r => r.Id)] : null,
            UnreadableParentHistory = ParentHistoryUnreadable ? [] : null,
            LastRecordedPeriod = LastRecordedPeriod,
            ParentLastPaidPeriod = ParentLastPaidPeriod,
            SkippedThroughPeriod = SkippedThroughPeriod,
            Run = expected is { Slot: { } name, Period: { } period } ? runs?.RunOf(name, period) : null,
            CloseRefusedNoRow = false,
            NewestAttempts = slot.NewestAttempts,
            Remembered = remembered,
        };
    }

    /// <summary>The right's Tasks; with <paramref name="runs"/>, with what they planned them as and the Tasks they name.</summary>
    internal IReadOnlyList<RenewalCheckTask> TasksWith(RenewalCheckRuns? runs) => runs is null ? Tasks : [.. runs.WithPlan(Tasks), .. runs.Tasks];
}

/// <summary>What one trusted run says about one period of one slot.</summary>
/// <param name="RefusalCode">Why it was not applied; null when it was, or when the run is not finished.</param>
/// <param name="Created">The members it created.</param>
internal sealed record RenewalRunPeriod(string? RefusalCode, IReadOnlyCollection<string> Created)
{
    /// <summary>
    /// Why the run left the period's own row alone: the code of a raise that ended <see cref="IntentState.NotChosen"/>. For the decision about another attempt only (task 405o); the
    /// comparison is not told. Null when the raise ended otherwise, had no code, or was not of the pass's period.
    /// </summary>
    public string? NotRaised { get; init; }

    /// <summary>
    /// The code of the first part of the period that was refused or not reached, or of a run that was not executed. Unlike <see cref="RefusalCode"/> it is never the answer of a part that
    /// waits for a person. For the decision only. Null: nothing of the period was refused.
    /// </summary>
    public string? Refused { get; init; }

    /// <summary>What the instruction decided of the period in the plan whose raise was applied (<see cref="InstructionWalk.DecisionOf"/>); null when it was not, or the plan does not say.</summary>
    public string? StandingDecision { get; init; }

    /// <summary>Why the run made no do-not-pay record of the period, and what is so of it today; null when nothing says it.</summary>
    public RenewalNoRecord? NoRecord { get; init; }
}

/// <summary>Why a run made no do-not-pay record of a period, because of the period's open work or of a row that keeps the record's place, and what is so of it today.</summary>
/// <param name="Code">The code the record was left out with; null when the run says none.</param>
/// <param name="Stands">The code of a row that keeps the record from being made today; null when none does.</param>
/// <param name="IsNotTold">Of a row the run named it can't be told whether it still does.</param>
internal sealed record RenewalNoRecord(string? Code, string? Stands = null, bool IsNotTold = false)
{
    /// <summary>The rows the run named, each with its code.</summary>
    public IReadOnlyList<(Guid RowId, string Code)> Rows { get; init; } = [];

    /// <summary>The keys of the plan's own open side: an item that a person closed keeps its key.</summary>
    public IReadOnlySet<string> OwnKeys { get; init; } = new HashSet<string>();

    /// <summary>The run named a reason, and it is settled.</summary>
    internal bool IsSettled => Code is not null && Stands is null && !IsNotTold;
}

/// <summary>One trusted run of a right.</summary>
/// <param name="RunId">The run.</param>
/// <param name="StartedAt">When it was evaluated, in the one stored form, which sorts by time; empty when not recorded.</param>
/// <param name="InProgress">It is recorded as in progress.</param>
/// <param name="LastWrittenAt">Its last write; null when it was not answered.</param>
/// <param name="RefusalCode">For a run without <paramref name="Periods"/>: why it planned nothing; null while it is in progress.</param>
/// <param name="Periods">The periods it planned. Empty: it ended, or stands, before it planned any, so it speaks for every period of the right.</param>
internal sealed record RenewalRunEvidence(
    Guid RunId, string StartedAt, bool InProgress, DateTimeOffset? LastWrittenAt, string? RefusalCode,
    IReadOnlyDictionary<(string Slot, int Period), RenewalRunPeriod> Periods);

/// <summary>One trusted run of a right, as the look for failed runs takes it. Unlike <see cref="RenewalRunEvidence"/> it is there for every run, whatever it planned.</summary>
/// <param name="ActionId">The Action it evaluated.</param>
/// <param name="StartedAt">As <see cref="RenewalRunEvidence.StartedAt"/>.</param>
/// <param name="LastWrittenAt">As <see cref="RenewalRunEvidence.LastWrittenAt"/>.</param>
/// <param name="FailedWith">The code it ended with; null when it did not end Failed.</param>
/// <param name="Applied">It is finished and was neither refused nor skipped, and is no check pass that was not current.</param>
/// <param name="HasPlan">Its plan is known.</param>
/// <param name="Periods">The renewal periods it planned, each with whether that period was applied.</param>
internal sealed record RenewalKnownRun(
    Guid ActionId, string StartedAt, DateTimeOffset? LastWrittenAt, string? FailedWith, bool Applied, bool HasPlan, IReadOnlyDictionary<(string Slot, int Period), bool> Periods)
{
    /// <summary>What the run stored, for the decision about another attempt (task 405o).</summary>
    public RulesRunState? State { get; init; }

    /// <summary>The run as the comparison takes it: why each period was not applied.</summary>
    public RenewalRunEvidence? Evidence { get; init; }

    /// <summary>For a check pass: why it left its own period for a person to look at, by the code of its review item about the period as a whole; null when it has none.</summary>
    public string? Review { get; init; }
}

/// <summary>The run rows of one Action, whatever they are of.</summary>
/// <param name="Count">How many there are.</param>
/// <param name="HasUntrusted">One of them is not this application's own, was marked, or is not the run its id names.</param>
internal sealed record RenewalActionRuns(int Count, bool HasUntrusted)
{
    internal static readonly RenewalActionRuns None = new(0, false);
}

/// <summary>
/// The trusted runs of one right, and what they say about Tasks: read by <see cref="RenewalCheckReader.ReadRunsAsync"/> for a right that differs or has a Task that is
/// not verified.
/// </summary>
internal sealed record RenewalCheckRuns
{
    /// <summary>"Could not check": one of <see cref="RenewalReadCodes"/>; null when the runs were read. With a code, nothing else here is set.</summary>
    public string? Code { get; init; }

    public IReadOnlyList<RenewalRunEvidence> Runs { get; init; } = [];

    /// <summary>
    /// Every trusted run of the right, in the order they were evaluated, those of completion Actions that no renewal rule answers included. The comparison is not told of these.
    /// </summary>
    public IReadOnlyList<RenewalKnownRun> Known { get; init; } = [];

    /// <summary>The run rows of each Action whose runs were read, by the Action.</summary>
    public IReadOnlyDictionary<Guid, RenewalActionRuns> OfActions { get; init; } = new Dictionary<Guid, RenewalActionRuns>();

    /// <summary>The rows of the Actions about the right, active and inactive, of a type that a renewal rule answers. Nothing is proven of them yet.</summary>
    public IReadOnlyList<Entity> ActionRows { get; init; } = [];

    /// <summary>
    /// The Tasks a trusted run of the right names that the right's own Tasks do not hold, read by their id: they are there, and name something else now. Slot, period,
    /// member and rule are the ones of the run's plan, so none of them reads as deleted.
    /// </summary>
    public IReadOnlyList<RenewalCheckTask> Tasks { get; init; } = [];

    /// <summary>The right of a Task that is not verified, by its id, as a trusted run gives it. A Task that no trusted run names is not here: nobody knows its right.</summary>
    public IReadOnlyDictionary<Guid, Guid> RightOfUnverified { get; init; } = new Dictionary<Guid, Guid>();

    /// <summary>What the trusted runs of the right planned the Tasks they name as, by the Task's id.</summary>
    public IReadOnlyDictionary<Guid, RenewalPlannedTask> PlannedAs { get; init; } = new Dictionary<Guid, RenewalPlannedTask>();

    /// <summary>The date the newest trusted run of the right that planned a period gave its payment, its last day of grace and its instruction.</summary>
    public IReadOnlyDictionary<(int Period, string Member), LocalDate> PlannedDates { get; init; } = new Dictionary<(int Period, string Member), LocalDate>();

    internal static RenewalCheckRuns NotRead(string code) => new() { Code = code };

    /// <summary>What the instruction decided of the period in the last plan that was applied to it (<see cref="RenewalRunPeriod.StandingDecision"/>); null when no run says it.</summary>
    internal string? DecisionOf(string slot, int period) =>
        Known.Select(r => r.Evidence?.Periods.GetValueOrDefault((slot, period))?.StandingDecision).LastOrDefault(d => d is not null);

    /// <summary>
    /// What the runs say about one period: whether it is being applied, or why it was not, from the newest run that speaks for it; what was created, from all of
    /// them. Null when none speaks for it.
    /// </summary>
    internal RenewalRunState? RunOf(string slot, int period)
    {
        var own = Runs.Where(r => r.Periods.Count == 0 || r.Periods.ContainsKey((slot, period))).OrderBy(r => r.StartedAt, StringComparer.Ordinal).ThenBy(r => r.LastWrittenAt).ToList();
        if (own.Count == 0)
            return null;

        var newest = own[^1];
        return new RenewalRunState
        {
            InProgress = newest.InProgress,
            LastWrittenAt = newest.LastWrittenAt,
            RefusalCode = newest.Periods.TryGetValue((slot, period), out var planned) ? planned.RefusalCode : newest.RefusalCode,
            Created = own.SelectMany(r => r.Periods.TryGetValue((slot, period), out var of) ? of.Created : []).ToHashSet(StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// <paramref name="tasks"/> with what a trusted run of the right planned them as. A Task that is not verified gets all of it, because its own stamps may have been changed:
    /// it is compared where it was planned, and does not read as deleted there. A verified one gets the slot only, and only when the running release gives none.
    /// </summary>
    internal IEnumerable<RenewalCheckTask> WithPlan(IEnumerable<RenewalCheckTask> tasks) => tasks.Select(t =>
        !PlannedAs.TryGetValue(t.Row.Id, out var planned) ? t
        : t.IsUnverified ? t with { Row = t.Row with { Slot = planned.Slot, Period = planned.Period, Member = planned.Member, RuleKey = planned.RuleKey } }
        : t.Row.Slot == RenewalCheckTask.NoSlot ? t with { Row = t.Row with { Slot = planned.Slot } }
        : t);
}

/// <summary>What a trusted run's plan says a Task is.</summary>
internal sealed record RenewalPlannedTask(string Slot, int Period, string Member, string RuleKey);

/// <summary>
/// What is stored about the right's ended periods and their completion Actions, where something is not there: read by <see cref="RenewalCheckReader.ReadCompletionsAsync"/>. Of a right
/// with everything there it is empty, and nothing was read.
/// </summary>
internal sealed record RenewalCheckCompletions
{
    /// <summary>"Could not check": one of <see cref="RenewalReadCodes"/>; null when all of it was read. With a code, nothing else here is set.</summary>
    public string? Code { get; init; }

    /// <summary>The ended periods with no verified claim, each with its reason; null: none is known.</summary>
    public IReadOnlyDictionary<int, string?> WithoutClaim { get; init; } = new Dictionary<int, string?>();

    /// <summary>The ended periods with a verified claim and no completion Action of their outcome, each with its reason.</summary>
    public IReadOnlyDictionary<int, string?> WithoutAction { get; init; } = new Dictionary<int, string?>();

    /// <summary>The verified completion Actions that say a period is paid or not payable while its row is open, each with its reason.</summary>
    public IReadOnlyList<(RenewalCompletionAction Action, string? Reason)> BesideAnOpenRow { get; init; } = [];

    /// <summary>The verified completion Actions of which no trusted run is stored.</summary>
    public IReadOnlyList<RenewalCompletionAction> WithoutRun { get; init; } = [];

    /// <summary>Of <see cref="RenewalPeriodQuestions.AbandonedWithoutRecord"/>, the periods the engine never raised.</summary>
    public IReadOnlySet<int> NeverRaised { get; init; } = new HashSet<int>();

    /// <summary>Of <see cref="RenewalPeriodQuestions.AbandonedWithoutRecord"/>, the periods that a person abandoned with a checked Decision Record of that decision, which is then the record.</summary>
    public IReadOnlySet<int> WithPersonsRecord { get; init; } = new HashSet<int>();

    /// <summary>Of <see cref="RenewalPeriodQuestions.RuleNotRunning"/>, the periods that need an office zone.</summary>
    public IReadOnlySet<int> NeedsZone { get; init; } = new HashSet<int>();
}

/// <summary>What would be said of a right's periods and only a read settles.</summary>
/// <param name="AbandonedWithoutRecord">The periods that would be said as abandoned without a record.</param>
/// <param name="RuleNotRunning">The rows without an office zone whose rule, in their version, the running release does not hold.</param>
internal sealed record RenewalPeriodQuestions(IReadOnlyCollection<int> AbandonedWithoutRecord, IReadOnlyList<IpRenewalPeriodRow> RuleNotRunning)
{
    internal static RenewalPeriodQuestions None { get; } = new([], []);
}

/// <summary>An open engine Task as the walk over all of them reads it: its id and what its seal says, and nothing of what it is about.</summary>
/// <param name="TaskId">The Task.</param>
/// <param name="Seal">What its seal says; null for a row this application did not create.</param>
internal readonly record struct RenewalOpenTask(Guid TaskId, RenewalSealState? Seal);
