using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Timeline;

/// <summary>
/// Everything a projection reads (design 8.8, spec FR-20, FR-37): the right's facts, the release's rules, calendars, parameters and
/// catalog, the right's open blocks and recorded Actions, and the as-of date. Like <see cref="EvaluationContext"/> it is values the host
/// builds: nothing here reads a clock, a file or a store, and the projection never changes it.
/// </summary>
public sealed class ProjectionContext
{
    /// <summary>The right's facts as they are now (<c>asset.*</c>, <c>derived.*</c>), including its renewal state (<c>asset.renewal.*</c>, IP fact contract 1.3.0).</summary>
    public required FactSnapshot Facts { get; init; }

    /// <summary>The compiled rules of the release, every version. Input order does not matter.</summary>
    public required IReadOnlyList<CompiledRule> Rules { get; init; }

    /// <summary>The release's calendars; null when the release has none (a roll on a calendar is then reported as a content defect).</summary>
    public CalendarSet? Calendars { get; init; }

    /// <summary>The release's parameter sets, for <c>{op: plus, param: CODE}</c> steps.</summary>
    public IReadOnlyList<ParametersDocument> Parameters { get; init; } = [];

    /// <summary>The engine version and release the projection is stamped with.</summary>
    public required EvaluationSettings Settings { get; init; }

    /// <summary>The as-of date: the projection looks forward from it, and an expected Action dated before it is reported, not projected.</summary>
    public required LocalDate AsOf { get; init; }

    /// <summary>The bitemporal as-of instant of every calendar lookup (NFR-05): closed days recorded later are invisible.</summary>
    public required Instant CalendarKnownAt { get; init; }

    /// <summary>
    /// The release's catalog. It supplies the milestone dates an expected Action records (<c>recordsFact</c>), the outcomes a Task type
    /// can be closed with (the next steps), and the Action that completing a cycle's Task records (the trigger of its next period).
    /// Null: no milestone overlay, no Task-outcome next steps, and a later period has no named trigger.
    /// </summary>
    public CatalogSet? Catalog { get; init; }

    /// <summary>
    /// The blocks that are open on the docket now (design 6.2), the input of the next steps. The projection lists what could close or
    /// extend them and what could be added to them; it never reads a Task status. Empty when none.
    /// </summary>
    public IReadOnlyList<OpenBlock> OpenBlocks { get; init; } = [];

    /// <summary>
    /// Actions already recorded on the right that start a cycle (the grant of a patent, the registration of a mark), as the docket
    /// holds them. Only they are read, and only for the cycles they start: the rest of what a recorded Action triggered already exists
    /// as real Tasks. This is how a right already in force has its later fee periods projected without an expected Action.
    /// </summary>
    public IReadOnlyList<EvaluationAction> RecordedActions { get; init; } = [];

    /// <summary>
    /// What a person left out when recording some of <see cref="RecordedActions"/> (task 408b-2), each entry one the reader of the timeline may see; empty: none. A Task they leave
    /// out is one of <see cref="TimelineProjection.LeftOut"/> and no item. A host that may not show an entry does not give it: the projection is then the one without it.
    /// </summary>
    public IReadOnlyList<TaskChoice> TaskChoices { get; init; } = [];

    /// <summary>The right, spelled as <see cref="TaskChoiceEntry.RightId"/>. Read only with <see cref="TaskChoices"/>.</summary>
    public string? RightId { get; init; }
}
