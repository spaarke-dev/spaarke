using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Rules.Timeline;

/// <summary>Where a timeline entry comes from.</summary>
public static class TimelineSources
{
    /// <summary>A row the docket holds (an Action or a Task, <c>sprk_event</c>).</summary>
    public const string Actual = "Actual";

    /// <summary>Computed on read by the projection (task 114), never stored. Its <see cref="TimelineEntry.Status"/> is <c>Projected</c>.</summary>
    public const string Projected = "Projected";
}

/// <summary>
/// One entry of a timeline (task 420; FR-20, FR-37): a recorded Action or Task, or a projected item. Actual and projected entries share
/// the fields a list needs (<see cref="Source"/>, <see cref="Kind"/>, <see cref="Status"/>, <see cref="Date"/>); the projected item's own
/// canonical JSON (its trigger, derivation trace and renewal details) is <see cref="Projected"/>. A projected entry carries no event id and no
/// intent field: nothing in the response can be written back.
/// </summary>
public sealed record TimelineEntry
{
    /// <summary><see cref="TimelineSources.Actual"/> or <see cref="TimelineSources.Projected"/>.</summary>
    public required string Source { get; init; }

    /// <summary><c>Action</c>, <c>Task</c> or <c>Event</c> (a row of another or no catalog kind) for an actual entry; <c>Task</c> or <c>RenewalPeriod</c> for a projected one.</summary>
    public required string Kind { get; init; }

    /// <summary>The event's status for an actual entry (<c>Open</c>, <c>Completed</c>, ...); <c>Projected</c> for a projected one.</summary>
    public required string Status { get; init; }

    /// <summary>The right the entry is about.</summary>
    public required Guid RightId { get; init; }

    /// <summary>The date the entry sits at (<c>yyyy-MM-dd</c>): a Task's due date, an Action's base date; a projected item's date. Null when the row has none.</summary>
    public string? Date { get; init; }

    /// <summary>The event id, for an actual entry only.</summary>
    public Guid? EventId { get; init; }

    /// <summary>The Action or Task type code.</summary>
    public string? TypeCode { get; init; }

    /// <summary>The event's name, for an actual entry (the caller's own read of the row).</summary>
    public string? Name { get; init; }

    /// <summary>The rule that created the row, or that would create the projected item.</summary>
    public string? RuleKey { get; init; }

    /// <summary>The version of that rule.</summary>
    public int? RuleVersion { get; init; }

    /// <summary>The member key inside the rule.</summary>
    public string? MemberKey { get; init; }

    /// <summary>The base date of an actual entry.</summary>
    public string? BaseDate { get; init; }

    /// <summary>The due date of an actual entry.</summary>
    public string? DueDate { get; init; }

    /// <summary>The statutory bar of an actual entry, or of a projected Task when its rule names one.</summary>
    public string? FinalDueDate { get; init; }

    /// <summary>The completion date of an actual entry.</summary>
    public string? CompletedDate { get; init; }

    /// <summary>
    /// For a recorded completion Action of a renewal period only (task 405ad, rule 21): that its outcome was corrected afterwards, or that this could not be
    /// checked. Computed when it is read; the Action itself is unchanged. Null for every other entry.
    /// </summary>
    public TimelineDiagnostic? Correction { get; init; }

    /// <summary><c>Computed</c> or <c>Estimated</c>, for a projected entry (how firm its date is).</summary>
    public string? DateBasis { get; init; }

    /// <summary>The projected item as the projection serializes it (<c>TimelineJson</c>), for a projected entry.</summary>
    public JsonElement? Projected { get; init; }
}

/// <summary>
/// The projection of one right apart from its items (which are the projected <see cref="TimelineEntry"/> rows): the bounds it ran with, the
/// possible next steps and the diagnostics, each as <c>TimelineJson</c> wrote it (task 114).
/// </summary>
/// <param name="SchemaVersion">The projection schema version.</param>
/// <param name="AsOf">The as-of date the projection looked forward from.</param>
/// <param name="HorizonEnd">The last date an item may sit at.</param>
/// <param name="MaxSteps">The step limit it ran with.</param>
/// <param name="StepsTaken">The steps taken.</param>
/// <param name="StepLimitReached">True when it stopped at the step limit with a cycle that might have continued.</param>
/// <param name="Release">The release the rules come from.</param>
/// <param name="EngineVersion">The engine version.</param>
/// <param name="CalendarVersions">The calendar versions the dates were rolled with.</param>
/// <param name="NextSteps">The possible next steps of the right's open blocks (no dates; created only when an Action records the branch).</param>
/// <param name="Diagnostics">Why the projection shows less than the rules could produce.</param>
public sealed record TimelineProjectionView(
    string SchemaVersion,
    string AsOf,
    string HorizonEnd,
    int MaxSteps,
    int StepsTaken,
    bool StepLimitReached,
    string? Release,
    string EngineVersion,
    IReadOnlyList<string> CalendarVersions,
    JsonElement NextSteps,
    JsonElement Diagnostics);

/// <summary>
/// A caveat of a timeline (task 420, uac-r2 pass 1), or of one entry (<see cref="TimelineEntry.Correction"/>): a <see cref="Code"/> and a fixed
/// <see cref="Message"/>, never built from what the caller cannot see.
/// </summary>
/// <param name="Code">The stable code (<see cref="TimelineCodes"/>).</param>
/// <param name="Message">The fixed sentence.</param>
public sealed record TimelineDiagnostic(string Code, string Message)
{
    /// <summary>
    /// The projection runs on the facts the CALLER can read, while the docket is set by the background run (which reads as the system). The sentence is a
    /// constant: whenever projected items are asked for, the response says it, whether or not anything is hidden from this caller, so it tells a caller
    /// nothing about records they cannot see. It is absent when projected items are not asked for.
    /// </summary>
    public static TimelineDiagnostic CallerScopedFacts { get; } = new(
        TimelineCodes.CallerScopedFacts, "Computed from the rights you can see; the docket is set by the background run.");

    /// <summary>The recorded outcome of the renewal period was corrected after this Action was recorded.</summary>
    public static TimelineDiagnostic ActionCorrected { get; } = new(
        TimelineCodes.ActionCorrected, "Corrected: the outcome of this renewal period was changed afterwards.");

    /// <summary>A read faulted, so it is not known whether the Action was corrected.</summary>
    public static TimelineDiagnostic CorrectionNotRead { get; } = new(
        TimelineCodes.CorrectionNotRead, "It could not be checked whether this Action was corrected. Try again.");

    /// <summary>The records do not say whether the Action was corrected; another read does not change that.</summary>
    public static TimelineDiagnostic CorrectionNotKnown { get; } = new(
        TimelineCodes.CorrectionNotKnown, "It could not be checked whether this Action was corrected.");

    /// <summary>An Action the caller sees could not be checked (its entry says so), so no projected item starts from it.</summary>
    public static TimelineDiagnostic NextDatesNotChecked { get; } = new(
        TimelineCodes.NextDatesNotChecked, "The next dates from an Action could not be checked, so they are not shown.");

    /// <summary>
    /// The caveats of a response when projected items were asked for, otherwise none: <see cref="CallerScopedFacts"/> always, and
    /// <see cref="NextDatesNotChecked"/> when an Action was left out of the projection because it could not be checked.
    /// </summary>
    public static IReadOnlyList<TimelineDiagnostic> For(bool includeProjected, bool nextDatesNotChecked = false) =>
        !includeProjected ? [] : nextDatesNotChecked ? [CallerScopedFacts, NextDatesNotChecked] : [CallerScopedFacts];
}

/// <summary>
/// A Task the rules would create for a recorded Action, and that a person left out when recording it (task 408b-2). Only for a reader who may see the Action and the right
/// (<see cref="Evaluation.LeftOutTaskVisibility"/>); for anybody else the timeline is the one without the choice.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="TimelineEntry"/>, a recorded row or a projected item. (2) Extension: a further source of entry
/// would be listed as a coming Task by a client that does not know it. (3) Cost of doing nothing: a reader does not see that a Task is missing on purpose.
/// </remarks>
/// <param name="ActionId">The recorded Action.</param>
/// <param name="RuleKey">The rule of the Task.</param>
/// <param name="RuleVersion">The version of that rule the date is from.</param>
/// <param name="MemberKey">The member key inside the rule.</param>
/// <param name="TypeCode">The Task type code.</param>
/// <param name="Date">The due date the rules give now (<c>yyyy-MM-dd</c>).</param>
/// <param name="SeenDate">The due date the person saw.</param>
/// <param name="LeftOutBy">The person (<c>systemuser</c>).</param>
/// <param name="LeftOutAt">When, in UTC.</param>
/// <param name="HasReason">Whether the person gave a reason.</param>
public sealed record TimelineLeftOutTask(
    Guid ActionId, string RuleKey, int RuleVersion, string MemberKey, string? TypeCode, string Date, string SeenDate, Guid LeftOutBy, string LeftOutAt, bool HasReason)
{
    /// <summary>The name of <see cref="LeftOutBy"/>, as the reader reads it. Absent when it could not be read.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LeftOutByName { get; init; }
}

/// <summary>Why a person left out one Task (task 408b-2), for one reader (<see cref="Evaluation.LeftOutTaskVisibility.ReasonAsync"/>).</summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="TimelineLeftOutTask.HasReason"/> says that there is one, and <see cref="Evaluation.LeftOutReason"/>
/// is the answer inside the server. (2) Extension: the timeline is read for a whole right or family, and a reason is read for one Task on request. (3) Cost of doing nothing: a reason
/// that was asked for and stored is shown to nobody.
/// </remarks>
/// <param name="State">One of the constants of this type.</param>
/// <param name="Reason">The text as the person typed it; only with <see cref="Shown"/>.</param>
public sealed record LeftOutReasonResponse(string State, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null)
{
    /// <summary>The reason is in <see cref="Reason"/>.</summary>
    public const string Shown = "shown";

    /// <summary>No reason was given.</summary>
    public const string None = "none";

    /// <summary>A reason was given and cannot be shown now.</summary>
    public const string CannotBeShown = "cannotBeShown";

    // The text is not printed.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("State = ").Append(State);
        return true;
    }
}

/// <summary>The timeline of one right.</summary>
/// <param name="RightId">The right.</param>
/// <param name="AsOf">The date the timeline was read for (<c>yyyy-MM-dd</c>).</param>
/// <param name="IncludeProjected">Whether projected items were asked for.</param>
/// <param name="Entries">The actual Actions and Tasks, and the projected items, in date order (an entry with no date last).</param>
/// <param name="SuppressedProjected">Projected items left out because a real Task of the same rule and member exists (the real one wins).</param>
/// <param name="Projection">The projection's bounds, next steps and diagnostics; null when projected items were not asked for.</param>
/// <param name="Diagnostics">The caveats (<see cref="TimelineDiagnostic.For"/>) when projected items were asked for; empty otherwise.</param>
public sealed record RightTimelineResponse(
    Guid RightId,
    string AsOf,
    bool IncludeProjected,
    IReadOnlyList<TimelineEntry> Entries,
    int SuppressedProjected,
    TimelineProjectionView? Projection,
    IReadOnlyList<TimelineDiagnostic> Diagnostics)
{
    /// <summary>The Tasks a person left out, by date; in no count. Absent when there are none for this reader.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TimelineLeftOutTask>? LeftOutByPerson { get; init; }
}

/// <summary>One member of a family timeline: the right and its own next steps and diagnostics.</summary>
/// <param name="RightId">The member right.</param>
/// <param name="SuppressedProjected">Projected items of this member left out because a real Task exists.</param>
/// <param name="Projection">The member's projection view; null when projected items were not asked for.</param>
public sealed record FamilyTimelineMember(Guid RightId, int SuppressedProjected, TimelineProjectionView? Projection)
{
    /// <summary>As <see cref="RightTimelineResponse.LeftOutByPerson"/>, for this member.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TimelineLeftOutTask>? LeftOutByPerson { get; init; }
}

/// <summary>The timeline of a family: its members' timelines merged in date order.</summary>
/// <param name="FamilyId">The family.</param>
/// <param name="AsOf">The date the timeline was read for (<c>yyyy-MM-dd</c>).</param>
/// <param name="IncludeProjected">Whether projected items were asked for.</param>
/// <param name="Members">The members the caller may read and that contributed, in right id order.</param>
/// <param name="Entries">Every member's entries merged in date order; each entry names its right.</param>
/// <param name="Diagnostics">The caveats (<see cref="TimelineDiagnostic.For"/>) when projected items were asked for; empty otherwise.</param>
public sealed record FamilyTimelineResponse(
    Guid FamilyId,
    string AsOf,
    bool IncludeProjected,
    IReadOnlyList<FamilyTimelineMember> Members,
    IReadOnlyList<TimelineEntry> Entries,
    IReadOnlyList<TimelineDiagnostic> Diagnostics);

/// <summary>Why a timeline call ended without an answer: the HTTP status, the stable code and a fixed detail (ADR-019; no content, ADR-015).</summary>
/// <param name="Status">The HTTP status.</param>
/// <param name="ErrorCode">The stable code (<see cref="TimelineCodes"/>).</param>
/// <param name="Detail">A fixed sentence; never built from rule, fact or document content.</param>
/// <param name="UniformNotFound">True when the answer is the uniform "not found" (an absent record and one the caller may not read are one answer).</param>
public sealed record TimelineRefusal(int Status, string ErrorCode, string Detail, bool UniformNotFound = false)
{
    /// <summary>The uniform not-found: the same answer for an absent right or family and one the caller may not read.</summary>
    public static TimelineRefusal NotFound { get; } = new(404, TimelineCodes.NotFound, "The requested record was not found.", UniformNotFound: true);
}

/// <summary>A timeline answer: the value, or the refusal. Exactly one is set.</summary>
public sealed record TimelineResult<T>(T? Value, TimelineRefusal? Refusal) where T : class
{
    /// <summary>An answer.</summary>
    public static TimelineResult<T> Ok(T value) => new(value, null);

    /// <summary>A refusal.</summary>
    public static TimelineResult<T> Refused(TimelineRefusal refusal) => new(null, refusal);
}

/// <summary>The stable error codes of the timeline routes (ADR-019).</summary>
public static class TimelineCodes
{
    /// <summary>The projection is computed from the facts the caller can read (the constant caveat of every projected timeline).</summary>
    public const string CallerScopedFacts = "rules.timeline.caller_scoped_facts";

    /// <summary>The Action's outcome was corrected afterwards (on its entry).</summary>
    public const string ActionCorrected = "rules.timeline.action_corrected";

    /// <summary>Whether the Action was corrected could not be read now (on its entry).</summary>
    public const string CorrectionNotRead = "rules.timeline.correction_not_read";

    /// <summary>Whether the Action was corrected cannot be told from the records (on its entry).</summary>
    public const string CorrectionNotKnown = "rules.timeline.correction_not_known";

    /// <summary>The projection leaves out an Action that could not be checked.</summary>
    public const string NextDatesNotChecked = "rules.timeline.next_dates_not_checked";

    /// <summary>The right or family is absent or not readable by the caller (the uniform 404).</summary>
    public const string NotFound = "rules.timeline.not_found";

    /// <summary>The caller has no delegated user context, so nothing can be read as them (403).</summary>
    public const string UserContextRequired = "rules.timeline.user_context_required";

    /// <summary>The caller may not read events in Dataverse (403).</summary>
    public const string EventsForbidden = "rules.timeline.events_forbidden";

    /// <summary>The recorded Actions and Tasks cannot be read now (503).</summary>
    public const string ActualUnavailable = "rules.timeline.actual_unavailable";

    /// <summary>More events are readable than one timeline covers (422).</summary>
    public const string ActualTooLarge = "rules.timeline.actual_too_large";

    /// <summary>The fact source cannot be read by this build (MAJOR contract version, 503).</summary>
    public const string FactsContractVersion = "rules.timeline.facts_contract_version";

    /// <summary>A right's family cannot be read now: try again (503). Only for a caller who may read the right and its family; anyone else gets the uniform "not found".</summary>
    public const string FamilyUnreadable = "rules.timeline.family_unreadable";

    /// <summary>No rules release is available (503).</summary>
    public const string ReleaseUnavailable = "rules.timeline.release_unavailable";

    /// <summary>The projection settings cannot be read or are not usable (503).</summary>
    public const string SettingsUnavailable = "rules.timeline.settings_unavailable";

    /// <summary>The family source is not available in this environment (503).</summary>
    public const string FamilyUnavailable = "rules.timeline.family_unavailable";

    /// <summary>The family has more members than one timeline covers (422).</summary>
    public const string FamilyTooLarge = "rules.timeline.family_too_large";

    /// <summary>The projection failed (500).</summary>
    public const string EngineFault = "rules.timeline.engine_fault";

    /// <summary>The timeline service cannot be built in this environment (503).</summary>
    public const string NotConfigured = "rules.timeline.not_configured";

    /// <summary>The query names no Task: the right, the rule key or the member key is missing or malformed (400).</summary>
    public const string LeftOutTaskInvalid = "rules.timeline.left_out_task_invalid";

    /// <summary>What was left out of the Action cannot be read now (503).</summary>
    public const string LeftOutUnavailable = "rules.timeline.left_out_unavailable";
}
