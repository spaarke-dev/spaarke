using NodaTime;
using Spaarke.Rules.Bundles;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// What the check says beside <see cref="RenewalCheckCodes"/>, as stable codes kept in the same columns. The comparison never gives one of these: each is about something
/// it is not told.
/// </summary>
internal static class RenewalOwnCodes
{
    /// <summary>
    /// The state of a right that could not be checked, or of a slot whose period could not be; the reason says why. A right that could not be checked twice in a row has a
    /// finding with this code.
    /// </summary>
    internal const string CouldNotCheck = "could_not_check";

    /// <summary>An open renewal Task that names no source Action. Said beside what the Task's seal and period say.</summary>
    internal const string SourceActionEmpty = "source_action_empty";

    /// <summary>The plan of the expected period says something for review (<see cref="Spaarke.Rules.Evaluation.Cycles.ExpectedRenewalResult.Review"/>), for example an instruction code
    /// the engine does not know. The reason is the kind.</summary>
    internal const string PlanForReview = "plan_for_review";

    /// <summary>IP has the period as abandoned, and the engine has neither an open Task of it nor a closed record.</summary>
    internal const string AbandonedWithoutRecord = "abandoned_without_record";

    /// <summary>
    /// A period IP has as paid, not payable or abandoned, that the engine raised and of which no verified claim row is there, so its outcome cannot start what follows. Not once a later
    /// period stands. The reason, when one is known, is of <see cref="RenewalCompletionReasons"/>; so are those of the next four.
    /// </summary>
    internal const string NoPeriodClaim = "no_period_claim";

    /// <summary>A completion Action says that a period is paid or not payable, and IP's row of it is open.</summary>
    internal const string PeriodNotRecorded = "period_not_recorded";

    /// <summary>A period's completion Action of which no run is stored.</summary>
    internal const string CompletionActionWithoutRun = "completion_action_without_run";

    /// <summary>A period IP has as ended, with its claim, and no completion Action of that outcome.</summary>
    internal const string NoCompletionAction = "no_completion_action";

    /// <summary>The last run of a renewal period, or of an Action whose run planned none, failed, and <see cref="RenewalCheckCodes.RunNotApplied"/> does not say it. The reason is the run's own code.</summary>
    internal const string RenewalRunFailed = "renewal_run_failed";

    /// <summary>An open or abandoned period whose rule names an office calendar and whose row holds no office zone.</summary>
    internal const string PeriodWithoutOfficeZone = "period_without_office_zone";

    /// <summary>An open or abandoned period whose row holds an office zone that is none.</summary>
    internal const string PeriodOfficeZoneInvalid = "period_office_zone_invalid";

    /// <summary>
    /// A person decides about a period, because the check starts no evaluation for it (<see cref="RenewalStartDecision.NeedsPerson"/>), made one again that left no run, or holds an item of it that
    /// is not needed. The reason is the code of the decision; none for a start that was made again.
    /// </summary>
    internal const string StartNeedsPerson = "start_needs_person";

    /// <summary>A renewal decision needs the right's family, and it is not known, while a period of the right is expected or open. Said once for the right as a whole.</summary>
    internal const string RightFamilyUnknown = "right_family_unknown";

    internal static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        CouldNotCheck, SourceActionEmpty, PlanForReview, AbandonedWithoutRecord, NoPeriodClaim, PeriodNotRecorded, CompletionActionWithoutRun, NoCompletionAction, RenewalRunFailed,
        PeriodWithoutOfficeZone, PeriodOfficeZoneInvalid, StartNeedsPerson, RightFamilyUnknown,
    };
}

/// <summary>The reasons the service gives, beside those of <see cref="RenewalReadCodes"/>.</summary>
internal static class RenewalServiceReasons
{
    /// <summary>What the check remembers of the right could not be read, so nothing could be recorded either.</summary>
    internal const string MemoryUnavailable = "renewal_check.memory_unavailable";

    /// <summary>What the pass found about the right could not be kept.</summary>
    internal const string NotRecorded = "renewal_check.not_recorded";

    /// <summary>A Task that may be of the expected period is not placed: no trusted run gives its right, or its slot is not known. The period is not called absent.</summary>
    internal const string TaskNotPlaced = "renewal_check.task_not_placed";

    /// <summary>
    /// The reasons for which one period is left out and the rest of the right is checked. A person is told of such a period by the finding of its Task. Any other reason, also one that is not known
    /// here, is said of the whole right, which then counts as not checked.
    /// </summary>
    internal static readonly IReadOnlySet<string> OfOnePeriod = new HashSet<string>(StringComparer.Ordinal) { TaskNotPlaced };

    /// <summary>Why nothing is due for a slot the check remembers: the rules expect nothing of it for this right any more.</summary>
    internal const string SlotNotExpected = "renewal_check.slot_not_expected";
}

/// <summary>A finding of the check itself (<see cref="RenewalOwnCodes"/>).</summary>
/// <param name="Code">What it says.</param>
internal sealed record RenewalOwnFinding(string Code)
{
    public int? Period { get; init; }

    public string? Member { get; init; }

    /// <summary>The Task or row it is about, which is part of which finding it is; null when it is about the period.</summary>
    public Guid? RowId { get; init; }

    /// <summary>The rows it names, for a person to open.</summary>
    public IReadOnlyList<Guid> RowIds { get; init; } = [];

    public string? Reason { get; init; }

    /// <summary>It is about the right as a whole, whatever slot it was found with.</summary>
    public bool OfTheRight { get; init; }

    /// <summary>It is kept with no due date: what it says can be so for a moment, and a near or past date would have it shown after one pass (<see cref="RenewalFindingRow.IsReadyToShow"/>).</summary>
    public bool WithoutDueDate { get; init; }
}

/// <summary>What is the same for every page of one tick. The caller, a job, makes each of them.</summary>
/// <param name="Release">The running release, the same for the whole pass.</param>
/// <param name="Identity">The tick's answer about this application's identity; only "not changed" is accepted.</param>
/// <param name="Seal">The tick's seal check.</param>
/// <param name="Caller">The background run to read the facts as.</param>
/// <param name="PassStartedOn">When the pass started, not the tick: two sightings count when their passes started far enough apart.</param>
internal sealed record RenewalCheckTick(
    CompiledRuleIndex Release, RenewalIdentityAnswer Identity, RenewalTaskSealCheck Seal, FactCaller Caller, DateTimeOffset PassStartedOn)
{
    /// <summary>Keeps the Task that shows a right's findings; null: nothing is shown to anybody, and only <c>sprk_renewalcheck</c> is written.</summary>
    public RenewalFindingTasks? FindingTasks { get; init; }

    /// <summary>Decides what each slot would start (task 405o); null: nothing is decided, and nothing is read for it.</summary>
    public RenewalStartActions? StartActions { get; init; }

    /// <summary>The alert about missing seals is open and stands for those findings (<see cref="RenewalFindingRow.IsShownByItself"/>).</summary>
    public bool MissingSealAlertOpen { get; init; }
}

/// <summary>What one page gave. Ids, codes, dates and counts only.</summary>
internal sealed record RenewalPageResult
{
    /// <summary>One entry for each right of the page, in its order.</summary>
    public required IReadOnlyList<RenewalRightResult> Rights { get; init; }

    /// <summary>What the page adds to the counts of the pass.</summary>
    public required RenewalPassCounts Counts { get; init; }

    /// <summary>The rights no rule covers, by office code; those of a type that has no renewal fee are not among them.</summary>
    public required IReadOnlyDictionary<string, int> NoRuleByOffice { get; init; }

    /// <summary>The earliest due date among the periods with a Task whose seal is missing.</summary>
    public required LocalDate? MissingSealEarliestDue { get; init; }

    /// <summary>The renewal rows of design items, which are not compared.</summary>
    public required int DesignItemRowsNotCompared { get; init; }

    /// <summary>The rows of the check's table that were not used.</summary>
    public required IReadOnlyList<RenewalRowNotUsed> RowsNotUsed { get; init; }

    /// <summary>For the administrator's list: the Tasks that are not verified and that no trusted run places at the right they name. They are findings of no right here.</summary>
    public required IReadOnlyList<RenewalUnplacedTask> UnplacedTasks { get; init; }
}

/// <summary>A Task that is not verified and was not compared with the right it names.</summary>
/// <param name="TaskId">The Task.</param>
/// <param name="Code">What its seal says: a code of <see cref="RenewalCheckCodes"/>.</param>
/// <param name="RightId">The right a trusted run gives it, another than the one it names; null when no trusted run names it.</param>
internal sealed record RenewalUnplacedTask(Guid TaskId, string Code, Guid? RightId);

/// <summary>What happened with one right.</summary>
internal sealed record RenewalRightResult(Guid RightId)
{
    /// <summary>Why it could not be checked, or not be recorded; null when it was. It is checked again.</summary>
    public string? Code { get; init; }

    /// <summary>With a <see cref="Code"/>: the right's own row says it, so the next tick finds the right again. False: only this answer and the log do.</summary>
    public bool CodeIsKept { get; init; }

    /// <summary>How each slot stands; empty when the right could not be checked.</summary>
    public IReadOnlyList<RenewalSlotResult> Slots { get; init; } = [];

    /// <summary>The findings as they are stored now.</summary>
    public IReadOnlyList<RenewalRecordedFinding> Findings { get; init; } = [];

    /// <summary>The rows of the check that were replaced.</summary>
    public IReadOnlyList<Guid> Replaced { get; init; } = [];

    /// <summary>The periods of which something is counted and not shown, because nobody could settle it.</summary>
    public IReadOnlyList<RenewalLeftOut> LeftOut { get; init; } = [];
}

/// <summary>
/// A period whose kept decision differs from today's instruction, or that was abandoned and has no record, and that is neither a finding nor a line of the Task: a later period took it over, or a reinstatement
/// of the right left it behind, and nobody can change its decision any more. Of a period that was left behind with a payment under way no instruction is asked, so it is one whatever today's decides.
/// </summary>
/// <param name="Period">The period.</param>
/// <param name="Why"><see cref="IpRenewalKept.LaterPeriod"/> or <see cref="IpRenewalKept.LeftBehind"/>.</param>
internal readonly record struct RenewalLeftOut(int Period, IpRenewalKept Why);

/// <summary>How one slot of a right stands.</summary>
/// <param name="Slot">The slot; null for the right as a whole.</param>
/// <param name="State">The code that is kept as its state.</param>
/// <param name="Reason">The code that says more.</param>
/// <param name="Period">The period that is expected.</param>
/// <param name="Inputs">Today's inputs against the ones stored by the last pass.</param>
/// <param name="ToStart">The period would be started.</param>
internal sealed record RenewalSlotResult(string? Slot, string State, string? Reason, int? Period, RenewalStoredInputs Inputs, bool ToStart)
{
    /// <summary>What the check would start for the slot (task 405o); null when the tick decides nothing. It is kept on the row of the slot; <see cref="RenewalCheckStarter"/> starts it.</summary>
    public RenewalStartDecision? Start { get; init; }
}

/// <summary>What one right would start, decided again (task 405o).</summary>
/// <param name="Code">Why it could not be decided; null when it was.</param>
/// <param name="Records">One record for each slot, with its decision.</param>
/// <param name="Stored">The check's rows as they were read before anything else: a write about the decision is conditional on them.</param>
internal sealed record RenewalDecidedAgain(string? Code, IReadOnlyList<RenewalCheckRecord> Records, RenewalCheckRows Stored);

/// <summary>One finding as it is stored, with what the table does not hold.</summary>
/// <param name="Row">The stored finding.</param>
/// <param name="RowIds">The Tasks and renewal rows it is about.</param>
internal sealed record RenewalRecordedFinding(RenewalFindingRow Row, IReadOnlyList<Guid> RowIds);
