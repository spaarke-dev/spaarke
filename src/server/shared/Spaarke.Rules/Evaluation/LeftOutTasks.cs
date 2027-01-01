using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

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

/// <summary>What leaving out Tasks of an Action's plan means for the later Tasks of ONE block the plan creates (<see cref="LeftOutTasks.LaterTasksOfPlan"/>).</summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="LaterTasksOfLeftOut"/>, which is a member here. (2) Extension: that one is made from a rule alone and
/// cannot say that nothing of the block is left, which only the plan tells. (3) Cost of doing nothing: a person is told that a later Task may come which never can.
/// </remarks>
public sealed class LaterTasksOfBlock
{
    /// <summary>The block.</summary>
    public required string BlockId { get; init; }

    /// <summary>True when every Task the plan creates in the block is left out: the block never opens and none of its later Tasks comes, whatever <see cref="Later"/> says of it.</summary>
    public required bool NeverOpens { get; init; }

    /// <summary>
    /// The later Tasks by what they need. The two that never come are followed through the rule: a member that starts on a member that never comes itself is named too.
    /// </summary>
    public required LaterTasksOfLeftOut Later { get; init; }
}

/// <summary>A later Task of a block and the Tasks of the plan it cannot come without.</summary>
/// <remarks><b>Component justification (CLAUDE.md section 11).</b> As for <see cref="LaterTaskRelations"/>.</remarks>
public sealed class LaterTaskRelation
{
    /// <summary>The later member, as the rule declares it.</summary>
    public required RuleTaskMember Member { get; init; }

    /// <summary>The Tasks of the plan (<see cref="PlanIntent.IntentId"/>) on whose miss or outcome it starts, at once or through other later Tasks.</summary>
    public required IReadOnlyList<string> OnMissOrOutcomeOf { get; init; }

    /// <summary>The Tasks of the plan whose completion date its date is calculated from, at once or through other later Tasks.</summary>
    public required IReadOnlyList<string> OnCompletionDateOf { get; init; }
}

/// <summary>
/// The later Tasks of one block a plan creates, for a reader who puts the answer for any set of left-out Tasks together without the rule: a later Task never comes when one of the
/// Tasks its relation names is left out, or when all of <see cref="TaskIds"/> are; when only others of them are, it comes only while another Task of the block is open.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="LeftOutTasks.LaterTasksOfPlan"/>, the answer for one set. (2) Extension: a person ticks Tasks one after the
/// other, and that would be a question to the server, and an evaluation, for each. (3) Cost of doing nothing: the preview cannot say what goes with a Task before it is left out.
/// </remarks>
public sealed class LaterTaskRelations
{
    /// <summary>Every Task the plan creates in the block (<see cref="PlanIntent.IntentId"/>), in plan order, also those that cannot be left out.</summary>
    public required IReadOnlyList<string> TaskIds { get; init; }

    /// <summary>The block's later Tasks, in declared order; at least one.</summary>
    public required IReadOnlyList<LaterTaskRelation> Later { get; init; }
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

        return ByWhatTheyNeed(later, absent);
    }

    /// <summary>
    /// For each block that <paramref name="plan"/> creates and that has later Tasks and a Task in <paramref name="leftOut"/>: what becomes of the later ones. Block id order. A Task the plan
    /// adds to a block of another Action is not looked at: whether that block stays open is not in the plan.
    /// </summary>
    /// <param name="plan">The plan of the Action.</param>
    /// <param name="rules">The rules it was made with.</param>
    /// <param name="leftOut">The left-out Tasks (<see cref="PlanIntent.IntentId"/>). An id the plan does not have is ignored.</param>
    public static IReadOnlyList<LaterTasksOfBlock> LaterTasksOfPlan(OutcomePlan plan, IReadOnlyList<CompiledRule> rules, IReadOnlyCollection<string> leftOut)
    {
        ArgumentNullException.ThrowIfNull(leftOut);
        var answer = new List<LaterTasksOfBlock>();
        foreach (var (blockId, tasks, later) in BlocksOf(plan, rules))
        {
            var left = tasks.Where(task => leftOut.Contains(task.IntentId, StringComparer.Ordinal)).ToList();
            if (left.Count == 0)
            {
                continue;
            }

            var absent = left.Select(task => task.MemberKey).ToHashSet(StringComparer.Ordinal);
            while (later.Find(member => !absent.Contains(member.Key) && (StartsOn(member, absent) || ReadsCompletionOf(member, absent))) is { } never)
            {
                absent.Add(never.Key);
            }

            answer.Add(new LaterTasksOfBlock { BlockId = blockId, NeverOpens = left.Count == tasks.Count, Later = ByWhatTheyNeed(later, absent) });
        }

        return answer;
    }

    /// <summary>The relations <see cref="LaterTasksOfPlan"/> follows, of every block that <paramref name="plan"/> creates and that has later Tasks. Block id order.</summary>
    /// <param name="plan">The plan of the Action.</param>
    /// <param name="rules">The rules it was made with.</param>
    public static IReadOnlyList<LaterTaskRelations> RelationsOfPlan(OutcomePlan plan, IReadOnlyList<CompiledRule> rules)
    {
        var relations = new List<LaterTaskRelations>();
        foreach (var (_, tasks, later) in BlocksOf(plan, rules))
        {
            // One Task at a time: what never comes without a set of Tasks is what never comes without one of them (LaterTasksOfPlan), but for the whole block.
            var without = tasks.Select(task => (task.IntentId, LaterTasksOfPlan(plan, rules, [task.IntentId])[0].Later)).ToList();
            relations.Add(new LaterTaskRelations
            {
                TaskIds = tasks.Select(task => task.IntentId).ToList(),
                Later = later.Select(member => new LaterTaskRelation
                {
                    Member = member,
                    OnMissOrOutcomeOf = without.Where(one => one.Later.OnMissOrOutcome.Contains(member.Key, StringComparer.Ordinal)).Select(one => one.IntentId).ToList(),
                    OnCompletionDateOf = without.Where(one => one.Later.OnCompletionDate.Contains(member.Key, StringComparer.Ordinal)).Select(one => one.IntentId).ToList(),
                }).ToList(),
            });
        }

        return relations;
    }

    /// <summary>The blocks the plan creates whose rule has later members: the plan's Tasks in the block, and the later members, in declared order.</summary>
    private static List<(string BlockId, List<CreateTaskIntent> Tasks, List<RuleTaskMember> Later)> BlocksOf(OutcomePlan plan, IReadOnlyList<CompiledRule> rules)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(rules);
        var blocks = new List<(string BlockId, List<CreateTaskIntent> Tasks, List<RuleTaskMember> Later)>();
        foreach (var block in plan.Intents.OfType<CreateTaskIntent>().Where(task => task.BlockId is not null).GroupBy(task => task.BlockId!, StringComparer.Ordinal)
                     .OrderBy(block => block.Key, StringComparer.Ordinal))
        {
            var rule = block.First().Rule;
            if (!string.Equals(block.Key, BlockKeys.BlockId(plan.Source.ActionId, rule.RuleKey, rule.Version), StringComparison.Ordinal))
            {
                continue;
            }

            var document = rules.First(r => string.Equals(r.Document.RuleKey, rule.RuleKey, StringComparison.Ordinal) && r.Document.Version == rule.Version).Document;
            var later = (document.Members ?? []).Where(member => member.Activation is not TriggerActivation).ToList();
            if (later.Count > 0)
            {
                blocks.Add((block.Key, block.ToList(), later));
            }
        }

        return blocks;
    }

    private static LaterTasksOfLeftOut ByWhatTheyNeed(List<RuleTaskMember> later, HashSet<string> absent)
    {
        var onMissOrOutcome = later.Where(member => StartsOn(member, absent)).Select(member => member.Key).ToList();
        var onCompletionDate = later.Where(member => ReadsCompletionOf(member, absent)).Select(member => member.Key).ToList();
        return new LaterTasksOfLeftOut
        {
            OnlyWhileAnotherIsOpen = later.Select(member => member.Key).Except(onMissOrOutcome, StringComparer.Ordinal).Except(onCompletionDate, StringComparer.Ordinal).ToList(),
            OnMissOrOutcome = onMissOrOutcome,
            OnCompletionDate = onCompletionDate,
        };
    }

    private static bool StartsOn(RuleTaskMember member, HashSet<string> absent) => member.Activation switch
    {
        MissedActivation on => absent.Contains(on.Member),
        OutcomeActivation on => absent.Contains(on.Member),
        _ => false,
    };

    private static bool ReadsCompletionOf(RuleTaskMember member, HashSet<string> absent) => member.Formula.OfType<RuleDateRefStep>()
        .Any(step => step is { Kind: RuleDateRefKind.MemberDate, Date: RuleMemberDateKind.Completion, Member: { } read } && absent.Contains(read));

    /// <summary>
    /// Whether <paramref name="rule"/> has a later member at all (not activated on the trigger). A block of a rule without one is over once it is created, so no later
    /// evaluation needs to know what was left out of it.
    /// </summary>
    public static bool HasLaterTasks(RuleDocument rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return (rule.Members ?? []).Any(member => member.Activation is not TriggerActivation);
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
