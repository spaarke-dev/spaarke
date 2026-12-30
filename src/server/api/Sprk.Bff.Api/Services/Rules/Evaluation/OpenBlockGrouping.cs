using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// One recorded block member, as <see cref="OpenBlockGrouping.Group"/> reads it: the block stamps of an engine Task, its status and dates, and the
/// Action whose base date is the block's (<paramref name="CreatingActionId"/>).
/// </summary>
/// <param name="EventId">The Task's row id (the member order's tie-break).</param>
/// <param name="BlockId">The block id the member is grouped by.</param>
/// <param name="RuleKey">The rule key that created the block.</param>
/// <param name="RuleVersion">The rule version that created the block.</param>
/// <param name="MemberKey">The member key (bare, or the remedy form <c>{blockId}/{member}</c>).</param>
/// <param name="StatusCode">The Task's status reason; null when it was not read (then the member does not make the block open).</param>
/// <param name="DueDate">The due date the Task shows.</param>
/// <param name="CompletedDate">The completion date.</param>
/// <param name="CreatingActionId">
/// The Action whose base date may be the block's. The timeline passes each row's own source Action, as it always has; the engine's reader
/// (<see cref="EngineOpenBlockReader"/>) passes the block's creating Action.
/// </param>
internal sealed record OpenBlockRow(
    Guid EventId,
    string BlockId,
    string RuleKey,
    int RuleVersion,
    string MemberKey,
    int? StatusCode,
    LocalDate? DueDate,
    LocalDate? CompletedDate,
    Guid? CreatingActionId);

/// <summary>
/// Which blocks are open on the docket, from their recorded members (task 420's rule, extracted unchanged from <c>TimelineService.OpenBlocksOf</c>
/// for task 411c R3 S3 so the timeline and the engine's open-block reader group by ONE rule): a block is open when at least one member's status
/// is known and is not Completed, Closed, Cancelled, Transferred or No Further Action. The evaluator reads no status (design 8.8); the host
/// decides which blocks are open. A block's base date is the first base date <c>baseDateOf</c> knows among its members' creating Actions.
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>TimelineService.OpenBlocksOf</c> (the timeline's grouping over
/// caller-read rows). (2) Extension: it is that method's body, moved here and called by it, so the timeline's answer is unchanged; the engine's
/// reader cannot call the timeline (its rows are app-only, never <c>ActualEvent</c>s shown to a caller). (3) Cost of doing nothing: a second copy
/// of the grouping in the engine reader, free to drift from the timeline's.</para>
/// </remarks>
internal static class OpenBlockGrouping
{
    /// <summary>The statuses that end a member: a block whose every known member status is one of these is not open.</summary>
    internal static readonly IReadOnlySet<int> NotOpenStatuses = new HashSet<int>
    {
        EventStatusCode.Completed, EventStatusCode.Closed, EventStatusCode.Cancelled, EventStatusCode.Transferred, EventStatusCode.NoFurtherAction,
    };

    /// <summary>
    /// The open blocks among <paramref name="rows"/>, block id, rule key and version order; members in member key then row id order.
    /// <paramref name="baseDateOf"/> answers an Action's base date, or null when it is not known.
    /// </summary>
    internal static IReadOnlyList<OpenBlock> Group(IEnumerable<OpenBlockRow> rows, Func<Guid, LocalDate?> baseDateOf)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(baseDateOf);
        return rows
            .GroupBy(e => (e.BlockId, e.RuleKey, Version: e.RuleVersion))
            .Where(g => g.Any(e => e.StatusCode is { } status && !NotOpenStatuses.Contains(status)))
            .OrderBy(g => g.Key.BlockId, StringComparer.Ordinal)
            .ThenBy(g => g.Key.RuleKey, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Version)
            .Select(g => new OpenBlock
            {
                BlockId = g.Key.BlockId,
                RuleKey = g.Key.RuleKey,
                RuleVersion = g.Key.Version,
                BaseDate = g.Select(e => e.CreatingActionId).OfType<Guid>().Select(baseDateOf).FirstOrDefault(d => d is not null),
                Members = g
                    .OrderBy(e => e.MemberKey, StringComparer.Ordinal)
                    .ThenBy(e => e.EventId)
                    .Select(e => new OpenBlockMember { MemberKey = e.MemberKey, DueDate = e.DueDate, CompletionDate = e.CompletedDate })
                    .ToList(),
            })
            .ToList();
    }
}
