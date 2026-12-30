using Spaarke.Rules.Model;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

/// <summary>The stable codes of the Task-close decisions (ADR-015). Each fits <c>sprk_errorcode</c> (50 characters).</summary>
internal static class CloseCodes
{
    /// <summary>The Task type is not in the release's catalog, so no outcome of it can be recorded.</summary>
    internal const string TaskTypeNotInCatalog = "rules.close.task_type_not_in_catalog";

    /// <summary>The Task type's catalog entry does not declare the outcome.</summary>
    internal const string OutcomeNotInCatalog = "rules.close.outcome_not_in_catalog";

    /// <summary>Every code, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All = [TaskTypeNotInCatalog, OutcomeNotInCatalog];
}

/// <summary>
/// <c>sprk_completionoutcome</c> (task 300 script: values from 100000000 in the order Completed, Extended, Waived, Abandoned, Missed, Closed
/// by block, Not applicable). The catalog's <see cref="ContentCompletionOutcome"/> numbers differ (Not applicable is 5 there), so the mapping
/// is explicit, never a cast.
/// </summary>
internal static class CompletionOutcomeChoice
{
    /// <summary>Closed by block: a sibling of its <c>firstCompletes</c> group completed (design 6.2). Not a catalog outcome.</summary>
    internal const int ClosedByBlock = 100000005;

    /// <summary>The choice value of a catalog outcome.</summary>
    internal static int Of(ContentCompletionOutcome outcome) => outcome switch
    {
        ContentCompletionOutcome.Completed => 100000000,
        ContentCompletionOutcome.Extended => 100000001,
        ContentCompletionOutcome.Waived => 100000002,
        ContentCompletionOutcome.Abandoned => 100000003,
        ContentCompletionOutcome.Missed => 100000004,
        ContentCompletionOutcome.NotApplicable => 100000006,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not a catalog completion outcome."),
    };
}

/// <summary>One member of a block as stored: its row, its closure group and whether it is still open.</summary>
/// <param name="EventId">The member's <c>sprk_event</c> row.</param>
/// <param name="BlockId">The block id stamped on it (<c>sprk_blockid</c>).</param>
/// <param name="ClosureGroup">The closure group stamped on it (<c>sprk_closuregroup</c>).</param>
/// <param name="Open">Whether the member is still open.</param>
internal sealed record StoredBlockMember(Guid EventId, string BlockId, string? ClosureGroup, bool Open);

/// <summary>
/// The closure-group and outcome decisions of a Task close (spaarke-rules-engine-r1 task 403; design 6.2 "Task blocks", 8.7; FR-05). Pure:
/// it decides WHICH rows close with WHICH outcome; it writes nothing.
/// </summary>
/// <remarks>
/// <para><b>Closure groups (decided at execution time, task 106: never a plan intent).</b> A member of a <c>firstCompletes</c> group that is
/// completed closes every other open member of the same block and group, each with outcome Closed by block
/// (<see cref="CompletionOutcomeChoice.ClosedByBlock"/>), never Missed or Waived. An <c>each</c> group leaves its siblings open. A
/// <c>closedByAction</c> group is closed by a later Action's close intent, never by a sibling. Only a Completed outcome cascades: Extended,
/// Waived, Abandoned and Not applicable close the one member (Extended makes the next tier the working date, design 6.2). A member closed by
/// its group never cascades again (<c>CompletionCause.ClosureGroup</c> records nothing).</para>
/// <para><b>Outcomes from the catalog.</b> A close records an outcome the release's catalog declares for the Task's type; any other is refused
/// (<see cref="CloseCodes"/>).</para>
/// <para><b>The write is not here.</b> Closing writes the status triple (<c>statecode</c>, <c>statuscode</c>, <c>sprk_completeddate</c>), which
/// has one owner since issue #3933 (PR #4009, <c>EventStateColumns</c>). The engine's close write, and so the CloseTask handler, wait on owner
/// question Q-404-1 (which open Tasks a CloseTask closes, the statuscode per outcome, the claim row; <c>notes/owner-questions.md</c>); until
/// then the executor holds CloseTask intents (<c>HeldNoHandler</c>), writing nothing.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>BlockKeys</c> (the key scheme, task 107) and
/// <c>CompletionActions.Decide</c> (what a close records); neither decides siblings. (2) Extension: both are pure core in
/// <c>Spaarke.Rules</c>, which has no stored row; this is the host-side decision over stored members. (3) Cost of doing nothing: a
/// <c>firstCompletes</c> group's other deadlines stay open after the response is filed and become false misses (FR-05).</para>
/// </remarks>
internal static class ClosureGroupDecision
{
    /// <summary>
    /// The rows that close with <see cref="CompletionOutcomeChoice.ClosedByBlock"/> when <paramref name="closed"/> is closed with
    /// <paramref name="outcome"/> under <paramref name="policy"/>: its open siblings of one block and group, in the order given; none otherwise.
    /// </summary>
    internal static IReadOnlyList<Guid> SiblingsClosedBy(
        RuleClosurePolicy policy, ContentCompletionOutcome outcome, StoredBlockMember closed, IEnumerable<StoredBlockMember> members)
    {
        ArgumentNullException.ThrowIfNull(closed);
        ArgumentNullException.ThrowIfNull(members);
        if (!ClosesSiblings(policy, outcome, closed.ClosureGroup))
            return [];

        return members
            .Where(m => m.Open
                        && m.EventId != closed.EventId
                        && string.Equals(m.BlockId, closed.BlockId, StringComparison.Ordinal)
                        && string.Equals(m.ClosureGroup, closed.ClosureGroup, StringComparison.Ordinal))
            .Select(m => m.EventId)
            .Distinct()
            .ToList();
    }

    /// <summary>Whether a close with <paramref name="outcome"/> closes the other open members of <paramref name="closureGroup"/>, however many there are.</summary>
    internal static bool ClosesSiblings(RuleClosurePolicy policy, ContentCompletionOutcome outcome, string? closureGroup) =>
        policy == RuleClosurePolicy.FirstCompletes && outcome == ContentCompletionOutcome.Completed && !string.IsNullOrWhiteSpace(closureGroup);

    /// <summary>Why <paramref name="outcome"/> cannot be recorded on a Task of <paramref name="taskTypeCode"/>, or <see langword="null"/>.</summary>
    internal static string? OutcomeRefusal(CatalogSet catalog, string? taskTypeCode, ContentCompletionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (catalog.FindTaskType(taskTypeCode) is not { } taskType)
            return CloseCodes.TaskTypeNotInCatalog;
        return taskType.FindOutcome(outcome) is null ? CloseCodes.OutcomeNotInCatalog : null;
    }
}
