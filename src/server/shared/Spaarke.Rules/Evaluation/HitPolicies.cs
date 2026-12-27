using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation;

/// <summary>What a slot's hit policy decided: the rules whose outcomes are planned, in order, and the reasons for any it could not decide.</summary>
internal sealed class SlotResult
{
    internal required string Slot { get; init; }

    internal required IReadOnlyList<RuleDecision> Winners { get; init; }

    internal required IReadOnlyList<PlanDiagnostic> Diagnostics { get; init; }
}

/// <summary>
/// The per-slot hit policies (FR-01, design 6): <c>Unique</c>, <c>Priority</c> and <c>Collect</c>. A slot whose result depends on a
/// rule that could not be decided plans nothing for the uncertain part and says why (FR-03): a missing fact never lets a rule win by
/// default. Rules of one slot with different policies are a conflict.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Unique</b>: exactly one hit, and no undecided rule, gives that rule. Two or more hits are a conflict with no intents. One hit
/// beside an undecided rule plans nothing: the undecided rule might also hit.</item>
/// <item><b>Priority</b>: the hit with the highest priority wins. A tie at the top is a conflict (no tie-break is defined). An undecided
/// rule of the same or a higher priority makes the winner uncertain, so nothing is planned; a lower one cannot change the result.</item>
/// <item><b>Collect</b>: every hit, in rule key order (ordinal), then version. Undecided rules are reported; the hits still apply.</item>
/// </list>
/// </remarks>
internal static class HitPolicies
{
    /// <summary>
    /// The decisions grouped by slot, slot order (ordinal), each resolved by its policy. Rules that do not apply are dropped; when the Action
    /// triggers CycleSchedule rules and none applies, each says so for information (task 405k: a renewal plan is never empty without a reason).
    /// In a slot where no rule applies, a rule that no value of the right rules out is undecided: a renewal may be owed, so it is said for review,
    /// or, when the state of the right decides it all the same, for information (<see cref="RuleDecision.NotCertain"/>, task 405al).
    /// </summary>
    internal static IReadOnlyList<SlotResult> Resolve(IReadOnlyList<RuleDecision> matched)
    {
        var decisions = matched.GroupBy(decision => decision.Slot, StringComparer.Ordinal)
            .SelectMany(slot => slot.All(decision => decision.Kind == DecisionKind.NotHit) ? slot.Select(OrUndecided) : slot)
            .ToList();
        var cycles = decisions.Where(decision => decision.Rule.Document.RuleType == RuleType.CycleSchedule).ToList();
        var noCycleApplies = cycles.All(decision => decision.Kind == DecisionKind.NotHit);
        return decisions
            .Where(decision => decision.Kind != DecisionKind.NotHit || (noCycleApplies && cycles.Contains(decision)))
            .GroupBy(decision => decision.Slot, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => ResolveApplying(group.Key, group.OrderBy(d => d.RuleKey, StringComparer.Ordinal).ThenBy(d => d.Rule.Document.Version).ToList()))
            .ToList();
    }

    private static RuleDecision OrUndecided(RuleDecision decision) => decision.NotCertain.Count == 0
        ? decision
        : new RuleDecision { Kind = DecisionKind.Undecided, Rule = decision.Rule, Run = decision.Run, Diagnostics = decision.NotCertain };

    private static SlotResult ResolveApplying(string slot, IReadOnlyList<RuleDecision> decisions)
    {
        var applying = decisions.Where(decision => decision.Kind != DecisionKind.NotHit).ToList();
        return applying.Count > 0
            ? ResolveSlot(slot, applying)
            : new SlotResult
            {
                Slot = slot,
                Winners = [],
                Diagnostics = decisions.Select(decision => Diagnostics.RuleNotMatched(decision.RuleKey, decision.NotHitReason!)).ToList(),
            };
    }

    private static SlotResult ResolveSlot(string slot, IReadOnlyList<RuleDecision> decisions)
    {
        var policies = decisions.Select(decision => decision.Rule.Document.HitPolicy).Distinct().ToList();
        if (policies.Count > 1)
        {
            return Nothing(slot, Diagnostics.Conflict(
                "The rules " + Names(decisions) + " share the slot " + slot + " but declare different hit policies; nothing is planned for the slot.",
                null));
        }

        var hits = decisions.Where(decision => decision.Kind == DecisionKind.Hit).ToList();
        var undecided = decisions.Where(decision => decision.Kind == DecisionKind.Undecided).ToList();
        return policies[0] switch
        {
            RuleHitPolicy.Unique => Unique(slot, hits, undecided),
            RuleHitPolicy.Priority => Priority(slot, hits, undecided),
            RuleHitPolicy.Collect => new SlotResult { Slot = slot, Winners = hits, Diagnostics = undecided.SelectMany(d => d.Diagnostics).ToList() },
            _ => Nothing(slot, Diagnostics.Conflict("The slot " + slot + " has a hit policy this engine does not know.", null)),
        };
    }

    private static SlotResult Unique(string slot, IReadOnlyList<RuleDecision> hits, IReadOnlyList<RuleDecision> undecided)
    {
        if (hits.Count > 1)
        {
            return Nothing(slot, Diagnostics.Conflict(
                "The Unique slot " + slot + " matched " + Diagnostics.Number(hits.Count) + " rules (" + Names(hits) + "); one is allowed, so nothing is planned for the slot.",
                hits[0].RuleKey));
        }

        if (undecided.Count > 0)
        {
            return new SlotResult { Slot = slot, Winners = [], Diagnostics = undecided.SelectMany(d => d.Diagnostics).ToList() };
        }

        return new SlotResult { Slot = slot, Winners = hits, Diagnostics = [] };
    }

    private static SlotResult Priority(string slot, IReadOnlyList<RuleDecision> hits, IReadOnlyList<RuleDecision> undecided)
    {
        if (hits.Count == 0)
        {
            return new SlotResult { Slot = slot, Winners = [], Diagnostics = undecided.SelectMany(d => d.Diagnostics).ToList() };
        }

        var top = hits.Max(PriorityOf);
        var winners = hits.Where(hit => PriorityOf(hit) == top).ToList();
        if (winners.Count > 1)
        {
            return Nothing(slot, Diagnostics.Conflict(
                "The Priority slot " + slot + " matched " + Names(winners) + " at the same priority " + Diagnostics.Number(top)
                + "; no tie-break is defined, so nothing is planned for the slot.",
                winners[0].RuleKey));
        }

        var contenders = undecided.Where(decision => PriorityOf(decision) >= top).ToList();
        return contenders.Count > 0
            ? new SlotResult { Slot = slot, Winners = [], Diagnostics = contenders.SelectMany(d => d.Diagnostics).ToList() }
            : new SlotResult { Slot = slot, Winners = winners, Diagnostics = [] };
    }

    // A Priority rule without a priority is refused by the validator (RV); read here as the lowest, so it never wins by default.
    private static int PriorityOf(RuleDecision decision) => decision.Rule.Document.Priority ?? int.MinValue;

    private static SlotResult Nothing(string slot, PlanDiagnostic diagnostic) => new() { Slot = slot, Winners = [], Diagnostics = [diagnostic] };

    private static string Names(IEnumerable<RuleDecision> decisions) =>
        string.Join(", ", decisions.Select(d => d.RuleKey + " v" + Diagnostics.Number(d.Rule.Document.Version)));
}
