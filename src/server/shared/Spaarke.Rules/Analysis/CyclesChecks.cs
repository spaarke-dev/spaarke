using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

// SA221..SA223: cycles across rules (design 6.2 "chains are acyclic", 8.2 "loop control", 8.8, 13.3). The graph has one node per Action
// type code and one edge per way a rule triggered by one Action leads to another:
//   automatic: the rule records the Action itself, with no person involved (a CreateEvent outcome; a watch's lapse Action);
//   completion: the rule creates a Task (a member, a watch, a cycle's due or instruction Task) whose Task type, closed with some
//   outcome or settled as not payable, records that Action (the catalog's completionOutcomes and notPayableAction; needs the catalog).
// A cycle of automatic edges only is a loop the engine would run on its own (SA222). Any other cycle needs a Task to be closed on each
// round (SA223). Edges of a CycleSchedule rule are left out of SA223: a renewal chain (renewal filed -> next renewal Task -> renewal filed)
// is meant to repeat, and the CycleSchedule advances a period and stops at its `until` (design 8.8). A watch whose lapse Action is its
// own trigger is SA221 and is not repeated as SA222.
public static partial class DeepChecks
{
    private enum EdgeKind
    {
        Automatic,
        Completion,
    }

    private sealed record ActionEdge(string From, string To, EdgeKind Kind, DeepRule Rule, string Pointer)
    {
        internal bool ThroughCycleSchedule => Rule.Rule.RuleType == RuleType.CycleSchedule;
    }

    private static void CheckCycles(DeepContext context)
    {
        var edges = new List<ActionEdge>();
        foreach (var rule in context.Rules)
        {
            if (rule.Rule.Match.Trigger is ActionTypeTrigger trigger)
            {
                foreach (var code in trigger.Codes)
                {
                    CollectEdges(context, rule, code, edges);
                }
            }
        }

        // One edge per (rule, trigger, target, kind): four members of one Task type are one way back, reported once, at the first member.
        edges = edges.GroupBy(e => (e.Rule, e.From, e.To, e.Kind)).Select(g => g.First()).ToList();

        var automatic = Components(edges.Where(e => e.Kind == EdgeKind.Automatic));
        var onAutomaticCycle = new HashSet<ActionEdge>(edges.Where(e => e.Kind == EdgeKind.Automatic && SameComponent(automatic, e)));
        foreach (var edge in onAutomaticCycle)
        {
            context.Add(
                edge.Rule,
                AutomaticActionCycle,
                edge.Pointer,
                edge.Rule.Name + " records '" + edge.To + "' on '" + edge.From + "', and the rules that record Actions themselves lead from '" + edge.To + "' back to '" + edge.From
                + "': the engine would loop with no one involved",
                edge.To);
        }

        var chained = edges.Where(e => !e.ThroughCycleSchedule).ToList();
        var components = Components(chained);
        foreach (var edge in chained.Where(e => !onAutomaticCycle.Contains(e) && SameComponent(components, e)))
        {
            context.Add(
                edge.Rule,
                CompletionActionCycle,
                edge.Pointer,
                edge.Rule.Name + " leads from '" + edge.From + "' to '" + edge.To + "', and closing the Tasks on the way leads back to '" + edge.From
                + "' through no CycleSchedule: each close starts the chain again",
                edge.To);
        }
    }

    private static void CollectEdges(DeepContext context, DeepRule rule, string trigger, List<ActionEdge> edges)
    {
        var document = rule.Rule;
        for (var i = 0; i < (document.Outcomes?.Count ?? 0); i++)
        {
            if (document.Outcomes![i] is CreateEventOutcome create)
            {
                edges.Add(new ActionEdge(trigger, create.ActionTypeCode, EdgeKind.Automatic, rule, Item("/outcomes", i) + "/actionTypeCode"));
            }
        }

        if (document.Watch is { } watch)
        {
            if (watch.LapseAction is { } lapse)
            {
                if (string.Equals(lapse, trigger, StringComparison.Ordinal))
                {
                    context.Add(rule, WatchLapseIsTrigger, "/watch/lapseAction", "the watch lapses by recording '" + lapse + "', its own trigger, so every lapse starts the same watch again", lapse);
                }
                else
                {
                    edges.Add(new ActionEdge(trigger, lapse, EdgeKind.Automatic, rule, "/watch/lapseAction"));
                }
            }

            AddCompletionEdges(context, rule, trigger, watch.TaskType, "/watch/taskType", edges);
        }

        for (var i = 0; i < (document.Members?.Count ?? 0); i++)
        {
            AddCompletionEdges(context, rule, trigger, document.Members![i].TaskType, Item("/members", i) + "/taskType", edges);
        }

        if (document.Cycle is { } cycle)
        {
            AddCompletionEdges(context, rule, trigger, cycle.DueTaskType, "/cycle/dueTaskType", edges);
            if (cycle.InstructionTaskType is { } instruction)
            {
                AddCompletionEdges(context, rule, trigger, instruction, "/cycle/instructionTaskType", edges);
            }
        }
    }

    private static void AddCompletionEdges(DeepContext context, DeepRule rule, string trigger, string taskTypeCode, string pointer, List<ActionEdge> edges)
    {
        if (context.Catalog?.FindTaskType(taskTypeCode) is not { } taskType)
        {
            return;
        }

        foreach (var code in taskType.RecordedActionCodes.Order(StringComparer.Ordinal))
        {
            edges.Add(new ActionEdge(trigger, code, EdgeKind.Completion, rule, pointer));
        }
    }

    private static bool SameComponent(IReadOnlyDictionary<string, int> components, ActionEdge edge) =>
        components.TryGetValue(edge.From, out var from) && components.TryGetValue(edge.To, out var to) && from == to;

    /// <summary>
    /// The strongly connected component of every node of <paramref name="edges"/> (Kosaraju, iterative, nodes and successors in ordinal
    /// order, so the numbering is the same for the same graph). An edge lies on a cycle exactly when both its ends are in one component
    /// (a self-loop included).
    /// </summary>
    private static IReadOnlyDictionary<string, int> Components(IEnumerable<ActionEdge> edges)
    {
        var list = edges.ToList();
        var nodes = list.SelectMany(e => new[] { e.From, e.To }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var forward = nodes.ToDictionary(n => n, _ => new SortedSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        var backward = nodes.ToDictionary(n => n, _ => new SortedSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var edge in list)
        {
            forward[edge.From].Add(edge.To);
            backward[edge.To].Add(edge.From);
        }

        // Pass 1: finish order on the forward graph.
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var finished = new List<string>();
        foreach (var start in nodes)
        {
            if (!visited.Add(start))
            {
                continue;
            }

            var stack = new Stack<(string Node, IEnumerator<string> Next)>();
            stack.Push((start, forward[start].GetEnumerator()));
            while (stack.Count > 0)
            {
                var (node, next) = stack.Peek();
                if (next.MoveNext())
                {
                    if (visited.Add(next.Current))
                    {
                        stack.Push((next.Current, forward[next.Current].GetEnumerator()));
                    }
                }
                else
                {
                    stack.Pop();
                    finished.Add(node);
                }
            }
        }

        // Pass 2: components on the reversed graph, in reverse finish order.
        var component = new Dictionary<string, int>(StringComparer.Ordinal);
        var id = 0;
        for (var f = finished.Count - 1; f >= 0; f--)
        {
            var root = finished[f];
            if (component.ContainsKey(root))
            {
                continue;
            }

            var stack = new Stack<string>();
            stack.Push(root);
            component[root] = id;
            while (stack.Count > 0)
            {
                foreach (var previous in backward[stack.Pop()])
                {
                    if (component.TryAdd(previous, id))
                    {
                        stack.Push(previous);
                    }
                }
            }

            id++;
        }

        return component;
    }
}
