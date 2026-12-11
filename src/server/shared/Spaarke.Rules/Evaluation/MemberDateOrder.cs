using Spaarke.Rules.Model;

namespace Spaarke.Rules.Evaluation;

/// <summary>
/// The order in which the trigger members of a DeadlineFamily block are dated (review R3b-7): a member whose formula reads another
/// trigger member's date (<c>memberDate</c>, as its anchor or as a bound) is dated after that member, whatever the declared order, so a
/// <c>whenNull: ignore</c> bound is never skipped only because its member is declared later. Members that read each other's dates, in a
/// cycle, cannot be ordered: the evaluator reports them as a content defect and the validator rejects them (RV066).
/// </summary>
internal static class MemberDateOrder
{
    /// <summary>The member keys a formula reads with <c>memberDate</c>, first-use order, each once.</summary>
    internal static IReadOnlyList<string> References(IReadOnlyList<RuleStep> formula) =>
        formula.OfType<RuleDateRefStep>()
            .Where(step => step.Kind == RuleDateRefKind.MemberDate && step.Member is not null)
            .Select(step => step.Member!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// <paramref name="members"/> in dependency order (a member after every member of the list it reads; ties keep the declared order),
    /// and the members that cannot be placed because they are on a cycle or read a member that is (declared order).
    /// </summary>
    internal static (IReadOnlyList<RuleTaskMember> Ordered, IReadOnlyList<RuleTaskMember> Unordered) Order(IReadOnlyList<RuleTaskMember> members)
    {
        var keys = members.Select(member => member.Key).ToHashSet(StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<RuleTaskMember>();
        var remaining = members.ToList();
        while (remaining.Count > 0)
        {
            var next = remaining.FirstOrDefault(member => References(member.Formula).Where(keys.Contains).All(done.Contains));
            if (next is null)
            {
                break;
            }

            ordered.Add(next);
            done.Add(next.Key);
            remaining.Remove(next);
        }

        return (ordered, remaining);
    }

    /// <summary>The keys of the members of <paramref name="members"/> that read their own date through a chain of memberDate references, declared order.</summary>
    internal static IReadOnlyList<string> OnACycle(IReadOnlyList<RuleTaskMember> members)
    {
        var edges = members
            .GroupBy(member => member.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.SelectMany(member => References(member.Formula)).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

        bool Reaches(string from, string target)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>(edges.TryGetValue(from, out var first) ? first : []);
            while (stack.Count > 0)
            {
                var key = stack.Pop();
                if (string.Equals(key, target, StringComparison.Ordinal))
                {
                    return true;
                }

                if (seen.Add(key) && edges.TryGetValue(key, out var next))
                {
                    foreach (var reference in next)
                    {
                        stack.Push(reference);
                    }
                }
            }

            return false;
        }

        return members.Select(member => member.Key).Distinct(StringComparer.Ordinal).Where(key => Reaches(key, key)).ToList();
    }
}
