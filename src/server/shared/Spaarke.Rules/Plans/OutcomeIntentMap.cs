using Spaarke.Rules.Model;

namespace Spaarke.Rules.Plans;

/// <summary>
/// Which intent kind each rule outcome becomes (design 8.1). The evaluator asks it instead of switching on outcome types, and a test
/// walks every outcome type the rule model registers, so a new outcome type cannot be added without a decision here.
/// </summary>
/// <remarks>
/// <para><b>Task members</b> are not outcomes: a <see cref="RuleTaskMember"/> becomes <see cref="IntentKind.CreateTask"/> with
/// <see cref="PlanEventKind.Task"/> (<see cref="TaskMemberKind"/>). The <c>CreateEvent</c> outcome records a system Action, which is the same
/// kind with <see cref="PlanEventKind.SystemAction"/>.</para>
/// <para><b>Reserved outcome types</b> (<c>UpdateRecordFamily</c>: R2; <c>CalendarEntry</c>: Phase 4; <c>CreateTodo</c>: the to-do
/// domain) have no intent kind in R1. They load so a document that uses one is reported precisely (task 105), and are never planned.</para>
/// <para><see cref="IntentKind.RaiseRenewal"/> and <see cref="IntentKind.HoldChange"/> have no outcome: the first comes from a
/// <c>CycleSchedule</c> rule (task 109), the second from a recalculation over a Task a person edited (FR-17).</para>
/// </remarks>
public static class OutcomeIntentMap
{
    /// <summary>The kind a block member (a Task) becomes.</summary>
    public const IntentKind TaskMemberKind = IntentKind.CreateTask;

    /// <summary>
    /// The intent kind of an outcome, or null when the outcome type is reserved in R1 (it is never planned).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The outcome is of a type this map does not know: a new outcome type needs a decision here.</exception>
    public static IntentKind? KindOf(RuleOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        return outcome switch
        {
            CreateEventOutcome => IntentKind.CreateTask,
            CloseEventOutcome => IntentKind.CloseTask,
            SupersedeEventOutcome => IntentKind.CloseTask,
            UpdateFieldOutcome => IntentKind.UpdateField,
            CreateRecordOutcome => IntentKind.CreateRecord,
            CreateFamilyMembersOutcome => IntentKind.CreateFamilyMembers,
            NotifyOutcome => IntentKind.Notify,
            EmailOutcome => IntentKind.EmailDraft,
            RuleReservedOutcome => null,
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome.GetType().Name, "No intent kind is decided for this outcome type."),
        };
    }
}
