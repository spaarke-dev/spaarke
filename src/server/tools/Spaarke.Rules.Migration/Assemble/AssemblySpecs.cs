using System.Text.Json.Nodes;

namespace Spaarke.Rules.Migration.Assemble;

/// <summary>
/// One construct of the legacy rules that schema v1 cannot carry as written, or that the assembler had to
/// change or drop. <see cref="GapId"/> is an <c>MS-nn</c> id defined in <see cref="SpikeGaps"/> (listed in
/// <c>notes/migration-spike.md</c>, steps 4 to 7). <see cref="What"/> is a short authored tag, never legacy text.
/// An <see cref="Informational"/> finding is something a reviewer may want to know that changes nothing in the draft: it is
/// listed in the assembly report and not in the draft's own <c>gaps</c>.
/// </summary>
public sealed record GapFinding(string GapId, IReadOnlyList<long> RuleIds, string What, bool Informational = false);

/// <summary>The spike plan cannot assemble a family as specified (a missing rule, a broken subject chain, an unmapped signal or a legacy contradiction).</summary>
public sealed class AssemblyException(string message) : Exception(message);

/// <summary>
/// One member of a block: the legacy rule that creates its Task, its Task type code and the authored parts
/// the legacy data has no source for (class, close mode, roll). The offsets always come from the legacy outcome rows.
/// </summary>
/// <param name="Key">Member key (design 6.7).</param>
/// <param name="RuleId">The legacy rule that creates this member's Task.</param>
/// <param name="TaskType">Task type code.</param>
/// <param name="Class">Mandatory, Recommended or Optional (FR-26; authored).</param>
/// <param name="Group">Closure-group code.</param>
/// <param name="Roll">forward, none or backward (legacy has no roll: authored, [Counsel]).</param>
/// <param name="After">The member whose Task the legacy rule tests by subject (tier and follow-on rules). Null for the trigger rule.</param>
/// <param name="AnchorOnAfter">True when the legacy rule dates its Task from the <see cref="After"/> member's due date (T-CREATED).</param>
/// <param name="Terminal">The statutory bar of its group.</param>
/// <param name="CloseMode">quick, confirm or decision.</param>
public sealed record MemberSpec(
    string Key,
    long RuleId,
    string TaskType,
    string Class,
    string Group,
    string Roll,
    string? After = null,
    bool AnchorOnAfter = false,
    bool Terminal = false,
    string CloseMode = "confirm");

/// <summary>A closure group. Every group in a spike draft runs in Confirm (task 004 acceptance 6).</summary>
public sealed record GroupSpec(string Code, string Policy, bool Inferred);

/// <summary>A legacy rule that sets other Tasks to Completed or Closed. <see cref="Signals"/> maps each legacy trigger value (document code or Action name) to the Action type code that replaces it.</summary>
public sealed record ClosingSpec(long RuleId, IReadOnlyDictionary<string, string> Signals);

/// <summary>A legacy rule that repeats another member's rule (same trigger, same offsets) and is merged into it.</summary>
public sealed record DuplicateSpec(long RuleId, string Member);

/// <summary>One DeadlineFamily block of the spike (plan step 4 and the EP slice of step 7).</summary>
public sealed record BlockSpec(
    string File,
    string RuleKey,
    string Title,
    string Office,
    string Trigger,
    string Slot,
    string Calendar,
    string Confidence,
    IReadOnlyList<MemberSpec> Members,
    IReadOnlyList<GroupSpec> Groups,
    IReadOnlyList<ClosingSpec> Closings,
    IReadOnlyList<long> MissedRules,
    IReadOnlyList<DuplicateSpec> Duplicates,
    IReadOnlyList<GapFinding> KnownFindings,
    IReadOnlyList<string> SchemaGaps);

/// <summary>One CycleSchedule assembled from a first-period rule and its recurrence rule (plan step 5).</summary>
public sealed record CycleSpec(
    string File,
    string RuleKey,
    string Title,
    string Office,
    string Trigger,
    long FirstRuleId,
    long RecurrenceRuleId,
    string PeriodKind,
    JsonObject Base,
    string DueTaskType,
    string Calendar,
    Func<JsonArray> Tests,
    string Confidence,
    IReadOnlyList<GapFinding> KnownFindings,
    IReadOnlyList<string> SchemaGaps);

/// <summary>An assembled draft: where it goes, what it is, and what did not fit.</summary>
public sealed record AssembledDraft(
    string File,
    string Kind,
    string Key,
    IReadOnlyList<long> MigratedFrom,
    IReadOnlyList<GapFinding> Findings,
    JsonObject Document);
