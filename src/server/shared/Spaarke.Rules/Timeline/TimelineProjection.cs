using System.Text.Json.Serialization;
using NodaTime;

namespace Spaarke.Rules.Timeline;

/// <summary>What a <see cref="ProjectionDiagnostic"/> reports. Closed.</summary>
public enum ProjectionDiagnosticKind
{
    /// <summary>A fact a step needs is missing: nothing is projected from it, and nothing is guessed (FR-03). Names the facts.</summary>
    MissingFact,

    /// <summary>A Unique hit policy matched more than one rule in a simulated step.</summary>
    HitPolicyConflict,

    /// <summary>A date of a simulated step cannot be rolled because the calendar does not cover a day the roll judges: no due date is guessed. Reported even when the date lies beyond the horizon, because the roll is what finds out.</summary>
    OutsideCalendarCoverage,

    /// <summary>Content (or a setting, or a fact's code) cannot be evaluated as written. A period whose instruction code is not known is projected all the same.</summary>
    ContentDefect,

    /// <summary>An expected Action is dated before the as-of date: it should have happened and is not recorded, so its estimate is stale. Nothing is projected from it.</summary>
    ExpectedDateElapsed,

    /// <summary>The projection stopped at the step limit; later steps, or further periods of a cycle, may follow.</summary>
    StepLimitReached,

    /// <summary>An open block names a rule version that is not in the release: its next steps are not known.</summary>
    UnknownRule,

    /// <summary>A Task type of an open block is not in the catalog: the outcomes it can be closed with are not known.</summary>
    UnknownTaskType,

    /// <summary>There is no catalog, so the outcomes a Task can be closed with are not known.</summary>
    CatalogMissing,

    /// <summary>
    /// An expected milestone Action's date (its catalog <c>recordsFact</c>) is already recorded on the right: recorded data wins, so the
    /// Action is simulated on the recorded date and what it derives is <see cref="ProjectedDateBasis.Computed"/> (review R4b-2).
    /// </summary>
    ExpectedMilestoneRecorded,

    /// <summary>
    /// The right's first application is of a type the rule does not count from (<see cref="Plans.PlanDiagnosticKind.FirstApplicationTypeNotCounted"/>): nothing is
    /// projected from the rule. An earlier application may not be recorded.
    /// </summary>
    FirstApplicationTypeNotCounted,

    /// <summary>
    /// A renewal period of the right has no record and is not projected (<see cref="Plans.PlanDiagnosticKind.RenewalPeriodPassedOver"/>). It stands beside the
    /// projected periods and is not a reason for fewer of them.
    /// </summary>
    RenewalPeriodPassedOver,

    /// <summary>
    /// No renewal rule was found for the patent right (<see cref="Evaluation.Cycles.ExpectedRenewal.NoRuleApplies"/>, task 405am), so no renewal dates are projected.
    /// Information: whether the office asks for a fee is for a person to check.
    /// </summary>
    NoRenewalRule,
}

/// <summary>A reason the projection shows less than the rules could produce. Reported, never thrown.</summary>
public sealed class ProjectionDiagnostic
{
    /// <summary>What happened.</summary>
    public required ProjectionDiagnosticKind Kind { get; init; }

    /// <summary>A short explanation, in English, for a log or a preview.</summary>
    public required string Message { get; init; }

    /// <summary>The step of the simulation, when the diagnostic belongs to one (1 is the first).</summary>
    public int? Step { get; init; }

    /// <summary>The Action type code of the simulated Action the diagnostic belongs to, when it belongs to one.</summary>
    public string? ActionTypeCode { get; init; }

    /// <summary>The rule concerned, when one is.</summary>
    public string? RuleKey { get; init; }

    /// <summary>The member concerned, when one is.</summary>
    public string? MemberKey { get; init; }

    /// <summary>The missing facts for <see cref="ProjectionDiagnosticKind.MissingFact"/>, in the order they were asked for.</summary>
    public IReadOnlyList<string> MissingFacts { get; init; } = [];
}

/// <summary>
/// The projected timeline and the possible next steps of one right (design 8.8, spec FR-20, FR-37): computed on read from the right's
/// facts, the compiled rules and the calendars, bounded by a horizon and a step count, stored nowhere. Pure: the same inputs give
/// byte-identical <see cref="TimelineJson.Canonical"/> output.
/// </summary>
public sealed class TimelineProjection
{
    /// <summary>The projection schema version this code writes.</summary>
    public const string SupportedSchemaVersion = "1.0";

    /// <summary>The projection schema version. Always <see cref="SupportedSchemaVersion"/>.</summary>
    public string SchemaVersion => SupportedSchemaVersion;

    /// <summary>The as-of date the projection looks forward from.</summary>
    public required LocalDate AsOf { get; init; }

    /// <summary>The last date an item may sit at: the as-of date plus the horizon. Nothing is projected after it.</summary>
    public required LocalDate HorizonEnd { get; init; }

    /// <summary>The step limit the projection ran with.</summary>
    public required int MaxSteps { get; init; }

    /// <summary>The steps taken, at most <see cref="MaxSteps"/>.</summary>
    public required int StepsTaken { get; init; }

    /// <summary>True when the projection stopped at the step limit with a cycle that might have continued (a diagnostic says so).</summary>
    public required bool StepLimitReached { get; init; }

    /// <summary>The release the rules come from, when they come from one.</summary>
    public string? Release { get; init; }

    /// <summary>The engine version that produced the projection.</summary>
    public required string EngineVersion { get; init; }

    /// <summary>The calendar versions the dates were rolled with (<c>USPTO 2027.1</c>), ordinal order.</summary>
    public required IReadOnlyList<string> CalendarVersions { get; init; }

    /// <summary>The projected items, by date and then rule key, member key and step (ordinal). Each is typed <see cref="TimelineItemStatus.Projected"/>.</summary>
    public required IReadOnlyList<ProjectedItem> Items { get; init; }

    /// <summary>
    /// The Tasks a person left out (<see cref="ProjectionContext.TaskChoices"/>), in the order of <see cref="Items"/>; no item, and in no count. Not part of the serialized
    /// projection: the host says for whom they are.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<ProjectedLeftOutTask> LeftOut { get; init; } = [];

    /// <summary>The possible next steps of the right's open blocks: open block order, then the order of <see cref="NextStepKind"/> inside a block.</summary>
    public required IReadOnlyList<NextStep> NextSteps { get; init; }

    /// <summary>Why the projection shows less than the rules could produce, in the order found.</summary>
    public required IReadOnlyList<ProjectionDiagnostic> Diagnostics { get; init; }
}
