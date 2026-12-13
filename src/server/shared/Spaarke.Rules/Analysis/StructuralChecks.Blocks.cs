using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

// SA121..SA128: task blocks (members, closure groups) and what closes them (design 6.2; FR-05, FR-08; SV-21).
//
// The validator (task 105) checks that a member names a group that exists and that a member key exists. Here: the structure of the
// block as a whole, and whether the Actions that close it can ever happen.
public static partial class StructuralChecks
{
    private static void CheckBlocks(RunContext context)
    {
        foreach (var rule in context.Rules)
        {
            if (rule.Rule.RuleType == RuleType.DeadlineFamily)
            {
                CheckBar(context, rule);
                CheckFinalDueMembers(context, rule);
                CheckMemberAnchors(context, rule);
                CheckMemberCycles(context, rule);
                CheckEmptyGroups(context, rule);
                CheckClosurePaths(context, rule);
            }

            CheckClosingActions(context, rule);
        }
    }

    /// <summary>SA121: the statutory bar of a group is its terminal member. A firstCompletes group has exactly one; no group has two.</summary>
    private static void CheckBar(RunContext context, RuleView rule)
    {
        var members = rule.Rule.Members ?? [];
        var groups = rule.Rule.ClosureGroups ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var g = 0; g < groups.Count; g++)
        {
            if (!seen.Add(groups[g].Code))
            {
                continue;
            }

            var terminals = Enumerable.Range(0, members.Count)
                .Where(m => members[m].Terminal && string.Equals(members[m].ClosureGroup, groups[g].Code, StringComparison.Ordinal))
                .ToList();
            var hasMembers = members.Any(m => string.Equals(m.ClosureGroup, groups[g].Code, StringComparison.Ordinal));
            if (groups[g].Policy == RuleClosurePolicy.FirstCompletes && hasMembers && terminals.Count == 0)
            {
                context.Add(rule, ClosureGroupBarCount, Item("/closureGroups", g), "the firstCompletes group '" + groups[g].Code + "' has no terminal member: it needs exactly one, the statutory bar", groups[g].Code);
            }

            foreach (var extra in terminals.Skip(1))
            {
                context.Add(
                    rule,
                    ClosureGroupBarCount,
                    Item("/members", extra) + "/terminal",
                    "the group '" + groups[g].Code + "' has a second terminal member ('" + members[extra].Key + "'): a group has one statutory bar",
                    members[extra].Key);
            }
        }
    }

    /// <summary>SA122: the member whose date a Task shows as its final due date must be the bar of the same group.</summary>
    private static void CheckFinalDueMembers(RunContext context, RuleView rule)
    {
        var members = rule.Rule.Members ?? [];
        for (var i = 0; i < members.Count; i++)
        {
            if (members[i].FinalDueMember is not { } key)
            {
                continue;
            }

            // A key that names no member is the validator's (RV060); say nothing twice.
            var target = FindMember(members, key);
            if (target is null)
            {
                continue;
            }

            if (!target.Terminal)
            {
                context.Add(rule, FinalDueMemberNotBar, Item("/members", i) + "/finalDueMember", "finalDueMember '" + key + "' is not a terminal member, so it is not the statutory bar", key);
            }
            else if (!string.Equals(target.ClosureGroup, members[i].ClosureGroup, StringComparison.Ordinal))
            {
                context.Add(rule, FinalDueMemberNotBar, Item("/members", i) + "/finalDueMember", "finalDueMember '" + key + "' is the bar of group '" + target.ClosureGroup + "', not of this member's group '" + members[i].ClosureGroup + "'", key);
            }
        }
    }

    /// <summary>SA123 (SV-21): a member date anchor on a member that is itself anchored on a member date. Every tier hangs from the same anchor (design 6.1: no chaining).</summary>
    private static void CheckMemberAnchors(RunContext context, RuleView rule)
    {
        var members = rule.Rule.Members ?? [];
        for (var i = 0; i < members.Count; i++)
        {
            for (var s = 0; s < members[i].Formula.Count; s++)
            {
                if (members[i].Formula[s] is not RuleDateRefStep { Kind: RuleDateRefKind.MemberDate, Member: { } key })
                {
                    continue;
                }

                var target = FindMember(members, key);
                if (target is not null && !ReferenceEquals(target, members[i]) && IsAnchoredOnMemberDate(target))
                {
                    context.Add(
                        rule,
                        ChainedMemberAnchor,
                        Item(Item("/members", i) + "/formula", s) + "/member",
                        "member '" + members[i].Key + "' takes a date from member '" + key + "', which is itself anchored on another member's date; anchor both on the same date instead",
                        key);
                }
            }
        }
    }

    private static bool IsAnchoredOnMemberDate(RuleTaskMember member) =>
        member.Formula.Count > 0 && member.Formula[0] is RuleDateRefStep { Kind: RuleDateRefKind.MemberDate };

    /// <summary>SA124: a member waits for another member's date, completion or miss. A circle of those waits can never start.</summary>
    private static void CheckMemberCycles(RunContext context, RuleView rule)
    {
        var members = rule.Rule.Members ?? [];
        var indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < members.Count; i++)
        {
            indexOf.TryAdd(members[i].Key, i);
        }

        var edges = new List<SortedSet<int>>();
        for (var i = 0; i < members.Count; i++)
        {
            var targets = new SortedSet<int>();
            foreach (var step in members[i].Formula)
            {
                if (step is RuleDateRefStep { Kind: RuleDateRefKind.MemberDate, Member: { } key } && indexOf.TryGetValue(key, out var anchor))
                {
                    targets.Add(anchor);
                }
            }

            var waitsFor = members[i].Activation switch
            {
                MissedActivation missed => missed.Member,
                OutcomeActivation outcome => outcome.Member,
                _ => null,
            };
            if (waitsFor is not null && indexOf.TryGetValue(waitsFor, out var waited))
            {
                targets.Add(waited);
            }

            edges.Add(targets);
        }

        foreach (var component in StronglyConnectedComponents(edges))
        {
            if (component.Count == 1 && !edges[component[0]].Contains(component[0]))
            {
                continue;
            }

            var keys = string.Join(", ", component.Select(i => members[i].Key));
            context.Add(
                rule,
                MemberDependencyCycle,
                Item("/members", component[0]) + "/key",
                component.Count == 1 ? "member '" + keys + "' depends on itself" : "members " + keys + " depend on each other in a circle, so none of them can start or be computed",
                keys);
        }
    }

    /// <summary>Tarjan's algorithm. Components come out with their indexes ascending, and in order of their lowest index, so the findings have a fixed order.</summary>
    private static List<List<int>> StronglyConnectedComponents(IReadOnlyList<SortedSet<int>> edges)
    {
        var index = new int[edges.Count];
        var lowLink = new int[edges.Count];
        var onStack = new bool[edges.Count];
        var visited = new bool[edges.Count];
        var stack = new Stack<int>();
        var next = 0;
        var components = new List<List<int>>();

        void Visit(int node)
        {
            visited[node] = true;
            index[node] = lowLink[node] = next++;
            stack.Push(node);
            onStack[node] = true;
            foreach (var target in edges[node])
            {
                if (!visited[target])
                {
                    Visit(target);
                    lowLink[node] = Math.Min(lowLink[node], lowLink[target]);
                }
                else if (onStack[target])
                {
                    lowLink[node] = Math.Min(lowLink[node], index[target]);
                }
            }

            if (lowLink[node] != index[node])
            {
                return;
            }

            var component = new List<int>();
            int member;
            do
            {
                member = stack.Pop();
                onStack[member] = false;
                component.Add(member);
            }
            while (member != node);
            component.Sort();
            components.Add(component);
        }

        for (var node = 0; node < edges.Count; node++)
        {
            if (!visited[node])
            {
                Visit(node);
            }
        }

        components.Sort((left, right) => left[0].CompareTo(right[0]));
        return components;
    }

    /// <summary>SA126: a group nobody belongs to.</summary>
    private static void CheckEmptyGroups(RunContext context, RuleView rule)
    {
        var members = rule.Rule.Members ?? [];
        var groups = rule.Rule.ClosureGroups ?? [];
        for (var g = 0; g < groups.Count; g++)
        {
            if (!members.Any(m => string.Equals(m.ClosureGroup, groups[g].Code, StringComparison.Ordinal)))
            {
                context.Add(rule, ClosureGroupEmpty, Item("/closureGroups", g), "no member belongs to the closure group '" + groups[g].Code + "', so its closing Actions close nothing", groups[g].Code);
            }
        }
    }

    /// <summary>SA125 and SA127 over every closing, block-closing and confirming Action of the rule.</summary>
    private static void CheckClosingActions(RunContext context, RuleView rule)
    {
        var trigger = (rule.Rule.Match.Trigger as ActionTypeTrigger)?.Code;
        foreach (var use in rule.Uses.Codes)
        {
            if (use.Role is not (CodeRole.ClosingAction or CodeRole.BlockClosingAction or CodeRole.WatchConfirmingAction))
            {
                continue;
            }

            if (trigger is not null && string.Equals(use.Code, trigger, StringComparison.Ordinal))
            {
                context.Add(rule, ClosingActionIsTrigger, use.Pointer, "'" + use.Code + "' is both the Action that creates the block and an Action that closes it: the block would close the moment it was created", use.Code);
            }

            if (context.Catalog?.FindActionType(use.Code) is { } action && context.IsNeverRecorded(action))
            {
                context.Add(rule, ClosingActionNeverRecorded, use.Pointer, "'" + use.Code + "' is a completion Action type that no Task type of the release records, so it never closes anything", use.Code);
            }
        }
    }

    /// <summary>SA128: a group that is closed by Actions, none of which can ever be recorded, and whose block has no recordable block-closing Action either.</summary>
    private static void CheckClosurePaths(RunContext context, RuleView rule)
    {
        if (context.Catalog is not { } catalog)
        {
            return;
        }

        var members = rule.Rule.Members ?? [];
        var groups = rule.Rule.ClosureGroups ?? [];
        bool IsDead(string code) => catalog.FindActionType(code) is { } action && context.IsNeverRecorded(action);

        var blockClosingDead = (rule.Rule.BlockClosingActions ?? []).All(a => IsDead(a.ActionTypeCode));
        for (var g = 0; g < groups.Count; g++)
        {
            var group = groups[g];
            var closing = group.ClosingActions ?? [];
            var groupMembers = members.Where(m => string.Equals(m.ClosureGroup, group.Code, StringComparison.Ordinal)).Select(m => m.Key).ToList();
            if (group.Policy == RuleClosurePolicy.ClosedByAction && groupMembers.Count > 0 && closing.Count > 0 && closing.All(a => IsDead(a.ActionTypeCode)) && blockClosingDead)
            {
                context.Add(
                    rule,
                    NoClosurePath,
                    Item("/closureGroups", g) + "/closingActions",
                    "the Tasks of '" + group.Code + "' (" + string.Join(", ", groupMembers) + ") close only on Actions that no Task type records, so nothing can ever close them automatically",
                    group.Code);
            }
        }
    }

    private static RuleTaskMember? FindMember(IReadOnlyList<RuleTaskMember> members, string key) =>
        members.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.Ordinal));
}
