using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Timeline;

/// <summary>What a possible next step does.</summary>
public enum NextStepKind
{
    /// <summary>A person closes an open Task with an outcome the Task type declares (catalog <c>completionOutcomes</c>): Completed, Extended, Abandoned and so on. The outcome records an Action, or starts nothing.</summary>
    CompleteTask,

    /// <summary>Recording the Action closes the open members of a closure group (a <c>closingActions</c> entry of the rule).</summary>
    ClosesGroup,

    /// <summary>Recording the Action closes every open member of the block (a <c>blockClosingActions</c> entry of the rule, for example abandonment).</summary>
    ClosesBlock,

    /// <summary>Recording the Action adds a remedy member to the block (a member with <c>activation.on: action</c>).</summary>
    AddsMemberOnAction,

    /// <summary>Missing a member's date adds a remedy member to the block (a member with <c>activation.on: missed</c>).</summary>
    AddsMemberOnMiss,

    /// <summary>Recording the Action closes an open watch item as confirmed.</summary>
    ConfirmsWatch,

    /// <summary>With no confirming Action by its date, an open watch item closes as lapsed and records the rule's lapse Action when it has one.</summary>
    LapsesWatch,
}

/// <summary>
/// A branch of the right's future that depends on what happens, not on a date (design 8.8, category 3): "possible next steps", with
/// what would trigger each. It has no date and creates nothing: it is created, if at all, when an Action records the branch. Never
/// stored and never written, like a <see cref="ProjectedItem"/>.
/// </summary>
/// <remarks>
/// The same Action can appear twice for one block: as the outcome of a Task (<see cref="NextStepKind.CompleteTask"/>, the person
/// completing the Task records it) and as a closing Action of the rule (<see cref="NextStepKind.ClosesGroup"/>, it arrives from
/// outside). They are two ways to the same event, and a view that lists Actions groups them by <see cref="ActionTypeCode"/>.
/// </remarks>
public sealed class NextStep
{
    /// <summary>What the step does.</summary>
    public required NextStepKind Kind { get; init; }

    /// <summary>The open block the step is about (the host's block id).</summary>
    public required string BlockId { get; init; }

    /// <summary>The rule version of the block.</summary>
    public required PlanRuleReference Rule { get; init; }

    /// <summary>The open members of the block the step concerns (the members it closes, or whose outcome it is), member key order (ordinal).</summary>
    public IReadOnlyList<string> MemberKeys { get; init; } = [];

    /// <summary>The Task type code, for <see cref="NextStepKind.CompleteTask"/>.</summary>
    public string? TaskTypeCode { get; init; }

    /// <summary>
    /// The outcome the step records: the Task's outcome (<see cref="NextStepKind.CompleteTask"/>), or the outcome the closing Action
    /// gives the members it closes.
    /// </summary>
    public ContentCompletionOutcome? Outcome { get; init; }

    /// <summary>
    /// The Action type code. For <see cref="NextStepKind.CompleteTask"/> it is the completion Action the outcome records, null when the
    /// outcome starts nothing (abandonment records no Action); for the other kinds it is the Action that triggers the step, null for a
    /// lapse with no lapse Action or a miss.
    /// </summary>
    public string? ActionTypeCode { get; init; }

    /// <summary>The closure group of <see cref="NextStepKind.ClosesGroup"/>.</summary>
    public string? ClosureGroup { get; init; }

    /// <summary>Which open members of the group close, for <see cref="NextStepKind.ClosesGroup"/>.</summary>
    public RuleClosingTarget? Target { get; init; }

    /// <summary>The member whose miss triggers <see cref="NextStepKind.AddsMemberOnMiss"/>.</summary>
    public string? SourceMemberKey { get; init; }

    /// <summary>The remedy members the step adds to the block, member key order (ordinal). Empty when it adds none.</summary>
    public IReadOnlyList<string> ActivatesMemberKeys { get; init; } = [];
}
