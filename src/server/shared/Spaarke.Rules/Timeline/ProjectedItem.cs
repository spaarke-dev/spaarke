using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Timeline;

// What the projected timeline holds (design 8.8, spec FR-20, FR-37). None of these types is, contains or converts to a plan intent:
// a projected item has no IntentId, no gate and no executor path, so nothing can write it. The only way a Task comes to exist is the
// evaluator's plan for a recorded Action. Every type that holds a date is a sealed class, never a record: a record's synthesized
// PrintMembers would box the LocalDate and print it with the thread culture (RulesPurityTests).

/// <summary>
/// The status of a timeline item. This assembly only ever produces <see cref="Projected"/>: stored Tasks are the host's, and the
/// host's merged timeline gives them their own status. The enum exists so the serialized item says so ("status": "Projected") and so a
/// consumer cannot mistake an item of this projection for a Task.
/// </summary>
public enum TimelineItemStatus
{
    /// <summary>Computed on read, never stored: no Task exists for this item and none is ever created from it (design 8.8, categories 2 and 3).</summary>
    Projected,
}

/// <summary>What a projected item is.</summary>
public enum ProjectedItemKind
{
    /// <summary>A Task the rules would create: its type, due date and the rule version that creates it.</summary>
    Task,

    /// <summary>A renewal period of a cycle (a W3 renewal row, IP fact contract 1.2.0): its due date, grace end, instruction deadline and window opening.</summary>
    RenewalPeriod,
}

/// <summary>How firm the date of a projected item is.</summary>
public enum ProjectedDateBasis
{
    /// <summary>The date counts from facts the right holds (a grant date, a recorded Action): the rules compute it, a later period too.</summary>
    Computed,

    /// <summary>The date depends on an Action that has not happened: an expected Action and its date come from the host's settings (<see cref="ExpectedActionSpec"/>), so the date is an estimate.</summary>
    Estimated,
}

/// <summary>What creates a projected item.</summary>
public enum ProjectedTriggerOrigin
{
    /// <summary>An Action the profile expects (<see cref="ExpectedActionSpec"/>); it has not happened.</summary>
    ExpectedAction,

    /// <summary>An Action already recorded on the right that starts a cycle (<see cref="ProjectionContext.RecordedActions"/>).</summary>
    RecordedAction,

    /// <summary>The completion of the previous period of the cycle: a cycle's next period is created by the previous period's completion Action (design 8.8), never earlier.</summary>
    PreviousPeriod,
}

/// <summary>"Created when ...": what has to happen for the item to become real (FR-37, design 8.8).</summary>
public sealed class ProjectedTrigger
{
    /// <summary>What creates the item.</summary>
    public required ProjectedTriggerOrigin Origin { get; init; }

    /// <summary>
    /// The Action type code: the expected or recorded Action itself, or, for <see cref="ProjectedTriggerOrigin.PreviousPeriod"/>, the
    /// completion Action the previous period's Task type records for the outcome Completed (the catalog's). Null when the catalog does
    /// not say.
    /// </summary>
    public string? ActionTypeCode { get; init; }

    /// <summary>The date of the expected or recorded Action. Null for <see cref="ProjectedTriggerOrigin.PreviousPeriod"/>.</summary>
    public LocalDate? ActionDate { get; init; }

    /// <summary>The period whose completion creates the item (<see cref="ProjectedTriggerOrigin.PreviousPeriod"/>); for a block of terms, its last term.</summary>
    public int? PreviousPeriodNumber { get; init; }
}

/// <summary>The renewal-period part of a <see cref="ProjectedItemKind.RenewalPeriod"/> item (W3 fields, <see cref="RaiseRenewalIntent"/>).</summary>
public sealed class ProjectedRenewal
{
    /// <summary>The last term the period pays when it pays several together (a block, accumulated terms); absent for one term.</summary>
    public int? ThroughPeriodNumber { get; init; }

    /// <summary>The W3 <c>periodKind</c>, when the rule sets one.</summary>
    public ParametersCyclePeriodKind? PeriodKind { get; init; }

    /// <summary>The date the period is counted from.</summary>
    public required LocalDate BasisDate { get; init; }

    /// <summary>The W3 <c>basisDateKind</c> of <see cref="BasisDate"/>, when it is an asset date.</summary>
    public string? BasisDateKind { get; init; }

    /// <summary>The last day of the grace period (rolled), when there is one.</summary>
    public LocalDate? GraceEnd { get; init; }

    /// <summary>The date by which the client must instruct (rolled), when the rule sets one.</summary>
    public LocalDate? InstructionDeadline { get; init; }

    /// <summary>The earliest payable date (computed, never rolled), when the rule sets a window. Read from the plan's trace fact <c>cycle.windowOpen</c>: <see cref="RaiseRenewalIntent"/> has no field for it.</summary>
    public LocalDate? WindowOpen { get; init; }

    /// <summary>True when the period is due before the renewal service start date and is paid by another channel (no Task).</summary>
    public bool PaidOtherChannel { get; init; }
}

/// <summary>A Task the rules would create for a recorded Action, and that a person left out when recording it (task 408b-2). It is no projected item.</summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="ProjectedItem"/>, which says what will come; <see cref="LeftOutTask"/>, whose Task is a plan
/// intent, which no type of the timeline holds. (2) Extension: a mark on the item would be shown as a projected Task by every reader that does not know the mark. (3) Cost of
/// doing nothing: the timeline cannot say that a person left the Task out.
/// </remarks>
public sealed class ProjectedLeftOutTask
{
    /// <summary>What the item would have been.</summary>
    public required ProjectedItem Item { get; init; }

    /// <summary>The recorded Action, spelled as in <see cref="ProjectionContext.RecordedActions"/>.</summary>
    public required string ActionId { get; init; }

    /// <summary>The entry of that Action's choice.</summary>
    public required TaskChoiceEntry Entry { get; init; }
}

/// <summary>
/// One item of the projected timeline: a Task or a renewal period the rules would create if the expected Actions happened and the
/// cycles ran on. Always <see cref="TimelineItemStatus.Projected"/>, never stored, never written.
/// </summary>
/// <remarks>
/// <para>The host identifies the Task a projected item becomes by the rule key and member key (<c>US-PAT-OA-NONFINAL</c> and <c>ssp</c>,
/// <c>US-PAT-MAINTENANCE</c> and <c>period:2/due</c>): the stamps every created row carries. A host that lists real and projected
/// items together drops a projected one for which a real Task has the same key.</para>
/// <para><see cref="Trace"/> is the derivation the evaluator gave the intent this item reads: the rule version and hash, the operator
/// steps and the facts read, so every item links to its provenance (FR-37). It is data about the item, not the intent.</para>
/// </remarks>
public sealed class ProjectedItem
{
    /// <summary>Always <see cref="TimelineItemStatus.Projected"/>.</summary>
    public TimelineItemStatus Status => TimelineItemStatus.Projected;

    /// <summary>What the item is.</summary>
    public required ProjectedItemKind Kind { get; init; }

    /// <summary>The rule version that creates it (key, version and content hash).</summary>
    public required PlanRuleReference Rule { get; init; }

    /// <summary>The member key inside the rule (<c>ssp</c>, <c>period:2/due</c>, <c>period:2</c> for a renewal period).</summary>
    public required string MemberKey { get; init; }

    /// <summary>The Task type code of a <see cref="ProjectedItemKind.Task"/>; null for a renewal period.</summary>
    public string? TypeCode { get; init; }

    /// <summary>The date the item sits at: the due date (rolled) of a Task, the due date of a renewal period.</summary>
    public required LocalDate Date { get; init; }

    /// <summary>The computed (unrolled) due date of a Task, when it has one.</summary>
    public LocalDate? ComputedDate { get; init; }

    /// <summary>Why the due date differs from, or equals, the computed one.</summary>
    public string? RollReason { get; init; }

    /// <summary>The statutory bar the Task's due date sits under, when the rule names one.</summary>
    public LocalDate? FinalDueDate { get; init; }

    /// <summary>Mandatory, Recommended or Optional, for a Task.</summary>
    public ContentTaskClass? TaskClass { get; init; }

    /// <summary>The closure group of a block member, for a Task.</summary>
    public string? ClosureGroup { get; init; }

    /// <summary>
    /// The outcome of a Task that is created already closed (<see cref="CreateTaskIntent.ClosedOutcome"/>, a renewal's do-not-pay record): not
    /// work that will come due. Null for every other item.
    /// </summary>
    public ContentCompletionOutcome? ClosedOutcome { get; init; }

    /// <summary>
    /// The side of a Task of a period the client does not renew (<see cref="CreateTaskIntent.Alternative"/>): both sides are listed, and one
    /// execution makes one of them real at most. Null for every other item.
    /// </summary>
    public PlanAlternative? Alternative { get; init; }

    /// <summary>The renewal period this item belongs to (a renewal period, and the Tasks of a cycle); null for any other Task.</summary>
    public int? PeriodNumber { get; init; }

    /// <summary>The renewal-period details of a <see cref="ProjectedItemKind.RenewalPeriod"/>; null for a Task.</summary>
    public ProjectedRenewal? Renewal { get; init; }

    /// <summary>How firm <see cref="Date"/> is.</summary>
    public required ProjectedDateBasis DateBasis { get; init; }

    /// <summary>What has to happen for the item to become real.</summary>
    public required ProjectedTrigger Trigger { get; init; }

    /// <summary>The step of the simulation that produced the item (1 is the first). A step is one Action simulated or one further period of a cycle.</summary>
    public required int Step { get; init; }

    /// <summary>Where the item came from: the rule version, the operator steps and the facts (FR-09, FR-37).</summary>
    public required DerivationTrace Trace { get; init; }
}
