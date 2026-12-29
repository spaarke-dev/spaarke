using Spaarke.Rules.Model;

namespace Spaarke.Rules.Evaluation;

/// <summary>What leaving out Tasks of a block means for the block's later Tasks (<see cref="LeftOutTasks.LaterTasks"/>). Member keys, in declared order.</summary>
public sealed class LaterTasksOfLeftOut
{
    /// <summary>Later members that come only while another Task of the block is open. A member named in one of the other two lists is not here.</summary>
    public required IReadOnlyList<string> OnlyWhileAnotherIsOpen { get; init; }

    /// <summary>Later members that start on a miss or an outcome of a left-out member: they never come.</summary>
    public required IReadOnlyList<string> OnMissOrOutcome { get; init; }

    /// <summary>
    /// Later members whose date formula reads the completion date of a left-out member, which there never is. A member can be in
    /// <see cref="OnMissOrOutcome"/> too.
    /// </summary>
    public required IReadOnlyList<string> OnCompletionDate { get; init; }
}

/// <summary>
/// What a host says and asks when a person leaves out Tasks of an Action it is about to record. Pure: the rule document and the catalog's category
/// are the only inputs. How an evaluation reads the left-out Tasks afterwards is <see cref="EvaluationContext.LeftOut"/>.
/// </summary>
public static class LeftOutTasks
{
    /// <summary>
    /// The later members of <paramref name="rule"/> (not activated on the trigger) that depend on what is left out. Empty when no member of the rule is
    /// left out. A left-out member is not named itself.
    /// </summary>
    /// <param name="rule">The rule version that creates the block. A rule with no members has no later ones.</param>
    /// <param name="leftOut">The keys of the left-out members, as the rule spells them. A key the rule does not have is ignored.</param>
    public static LaterTasksOfLeftOut LaterTasks(RuleDocument rule, IReadOnlyCollection<string> leftOut)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(leftOut);

        var members = rule.Members ?? [];
        var absent = members.Select(member => member.Key).Where(key => leftOut.Contains(key, StringComparer.Ordinal)).ToHashSet(StringComparer.Ordinal);
        var later = absent.Count == 0 ? [] : members.Where(member => member.Activation is not TriggerActivation && !absent.Contains(member.Key)).ToList();

        var onMissOrOutcome = later.Where(StartsOnAbsent).Select(member => member.Key).ToList();
        var onCompletionDate = later.Where(ReadsCompletionOfAbsent).Select(member => member.Key).ToList();
        return new LaterTasksOfLeftOut
        {
            OnlyWhileAnotherIsOpen = later.Select(member => member.Key).Except(onMissOrOutcome, StringComparer.Ordinal).Except(onCompletionDate, StringComparer.Ordinal).ToList(),
            OnMissOrOutcome = onMissOrOutcome,
            OnCompletionDate = onCompletionDate,
        };

        bool StartsOnAbsent(RuleTaskMember member) => member.Activation switch
        {
            MissedActivation on => absent.Contains(on.Member),
            OutcomeActivation on => absent.Contains(on.Member),
            _ => false,
        };

        bool ReadsCompletionOfAbsent(RuleTaskMember member) => member.Formula.OfType<RuleDateRefStep>()
            .Any(step => step is { Kind: RuleDateRefKind.MemberDate, Date: RuleMemberDateKind.Completion, Member: { } read } && absent.Contains(read));
    }

    /// <summary>
    /// Whether a person must give a reason to leave the Task out: always for a Mandatory one; for a Recommended one when its Task type is a response, a
    /// filing or a fee of any kind; never for an Optional one. Whatever is not known (null, or a value outside the closed set) asks for a reason.
    /// </summary>
    /// <param name="taskClass">The class the rule gives the Task; null when it is not known.</param>
    /// <param name="category">The category of the Task type in the catalog of the same release; null when the catalog does not have the type.</param>
    public static bool NeedsReason(ContentTaskClass? taskClass, CatalogTaskCategory? category) => (taskClass, category) switch
    {
        (ContentTaskClass.Optional, { } known) when Enum.IsDefined(known) => false,
        (ContentTaskClass.Recommended, CatalogTaskCategory.Review or CatalogTaskCategory.Report or CatalogTaskCategory.Watch
            or CatalogTaskCategory.Decision or CatalogTaskCategory.Other) => false,
        _ => true,
    };
}
