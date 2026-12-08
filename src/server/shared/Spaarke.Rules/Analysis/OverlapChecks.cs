using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

// SA201..SA205: rules that compete for one output slot and can match the same Action, and versions of one rule key that are in force
// together. Both are exact on the normal form (RuleCondition): two rules overlap when their triggers are equal and, fact by fact, some
// value of the shared value space passes the tests of both.
public static partial class DeepChecks
{
    /// <summary>SA204 and SA205 (and SA212, the gaps between versions): the versions of each rule key, judged by their governing date.</summary>
    private static void CheckVersions(DeepContext context)
    {
        foreach (var group in context.Rules.GroupBy(r => r.Rule.RuleKey, StringComparer.Ordinal))
        {
            // One document per version: a second document with the same version is SA105's.
            var versions = group.GroupBy(r => r.Rule.Version).Select(g => g.First()).OrderBy(r => r.Rule.Version).ToList();
            if (versions.Count < 2)
            {
                continue;
            }

            var first = versions[0];
            var mismatched = versions.Where(r => r.Rule.GoverningDate != first.Rule.GoverningDate).ToList();
            foreach (var rule in mismatched)
            {
                context.Add(
                    rule,
                    VersionGoverningDateMismatch,
                    "/governingDate",
                    "version " + Number(rule.Rule.Version) + " of " + rule.Rule.RuleKey + " is selected by " + GoverningName(rule.Rule.GoverningDate) + " but version "
                    + Number(first.Rule.Version) + " by " + GoverningName(first.Rule.GoverningDate) + ", so no version can be chosen",
                    GoverningName(rule.Rule.GoverningDate));
            }

            if (mismatched.Count > 0)
            {
                // The windows are read against different dates, so comparing them says nothing.
                continue;
            }

            for (var i = 0; i < versions.Count; i++)
            {
                for (var j = i + 1; j < versions.Count; j++)
                {
                    if (WindowsMeet(versions[i].Rule.Effective, versions[j].Rule.Effective))
                    {
                        var later = versions[j];
                        context.Add(
                            later,
                            VersionWindowsOverlap,
                            "/effective",
                            "versions " + Number(versions[i].Rule.Version) + " and " + Number(later.Rule.Version) + " of " + later.Rule.RuleKey
                            + " are both in force from " + DeepText.Iso(Max(versions[i].Rule.Effective.From, later.Rule.Effective.From)) + ", so on those days no version can be chosen",
                            Number(versions[i].Rule.Version));
                    }
                }
            }

            CheckVersionGaps(context, versions);
        }
    }

    /// <summary>SA201, SA202, SA203: the rules of each output slot under its hit policy.</summary>
    private static void CheckSlots(DeepContext context)
    {
        foreach (var slot in context.Rules.GroupBy(r => r.Rule.Slot, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var rules = slot.ToList();
            var policies = rules.Select(r => r.Rule.HitPolicy).Distinct().Order().ToList();
            if (policies.Count > 1)
            {
                var names = string.Join(", ", policies.Select(p => p.ToString()));
                foreach (var rule in rules)
                {
                    context.Add(rule, SlotPolicyMismatch, "/hitPolicy", "the rules of slot '" + slot.Key + "' declare different hit policies (" + names + "), so the slot plans nothing when two of them match", slot.Key);
                }

                continue;
            }

            if (policies[0] == RuleHitPolicy.Collect)
            {
                continue;
            }

            foreach (var (a, b) in Pairs(rules))
            {
                if (policies[0] == RuleHitPolicy.Priority && PriorityOf(a) != PriorityOf(b))
                {
                    continue;
                }

                if (!Overlaps(a, b, out var witness))
                {
                    continue;
                }

                var (check, pointer) = policies[0] == RuleHitPolicy.Unique ? (UniqueOverlap, "/match") : (PriorityTie, "/priority");
                var what = policies[0] == RuleHitPolicy.Unique ? "the Unique slot '" : "the Priority slot '";
                foreach (var (self, other) in new[] { (a, b), (b, a) })
                {
                    context.Add(
                        self,
                        check,
                        pointer,
                        self.Name + " and " + other.Name + " both match an Action " + self.Trigger + " when " + witness + "; " + what + slot.Key + "' then plans nothing",
                        other.Rule.RuleKey);
                }
            }
        }
    }

    /// <summary>
    /// True when one Action can match both rules: equal triggers and, for every fact either reads, a value both accept. <paramref name="witness"/>
    /// names one such value per fact the rules test (invariant text; for messages only).
    /// </summary>
    private static bool Overlaps(DeepRule a, DeepRule b, out string witness)
    {
        witness = string.Empty;
        if (a.Condition.NeverApplies || b.Condition.NeverApplies || a.Trigger is null || !string.Equals(a.Trigger, b.Trigger, StringComparison.Ordinal))
        {
            return false;
        }

        var space = new ConditionSpace([a.Condition, b.Condition]);
        var left = space.Accepts(a.Condition);
        var right = space.Accepts(b.Condition);
        var parts = new List<string>();
        for (var d = 0; d < space.Facts.Count; d++)
        {
            var both = left[d].And(right[d]);
            if (both.IsEmpty)
            {
                return false;
            }

            if (!string.Equals(space.Facts[d], Evaluation.FactReader.ActionTypeCode, StringComparison.Ordinal))
            {
                parts.Add(space.Facts[d] + " = " + ConditionSpace.Render(space.Values[d][both.First()]));
            }
        }

        witness = parts.Count == 0 ? "any facts" : string.Join("; ", parts);
        return true;
    }

    /// <summary>Every unordered pair of rules with different rule keys (versions of one key never compete: one is in force on a date).</summary>
    /// <remarks>A list, not an iterator: a compiled iterator reads the managed thread id, which the purity guard (NFR-01) refuses.</remarks>
    private static List<(DeepRule A, DeepRule B)> Pairs(IReadOnlyList<DeepRule> rules)
    {
        var pairs = new List<(DeepRule A, DeepRule B)>();
        for (var i = 0; i < rules.Count; i++)
        {
            for (var j = i + 1; j < rules.Count; j++)
            {
                if (!string.Equals(rules[i].Rule.RuleKey, rules[j].Rule.RuleKey, StringComparison.Ordinal))
                {
                    pairs.Add((rules[i], rules[j]));
                }
            }
        }

        return pairs;
    }

    // As the evaluator reads it (task 107): a Priority rule without a priority (RV024) is the lowest.
    private static int PriorityOf(DeepRule rule) => rule.Rule.Priority ?? int.MinValue;

    private static bool WindowsMeet(RuleEffective a, RuleEffective b) =>
        (b.To is not { } bTo || a.From <= bTo) && (a.To is not { } aTo || b.From <= aTo);

    private static NodaTime.LocalDate Max(NodaTime.LocalDate a, NodaTime.LocalDate b) => a > b ? a : b;

    private static string GoverningName(RuleGoverningDate governing) => governing.Kind switch
    {
        RuleGoverningDateKind.ActionBaseDate => "actionBaseDate",
        RuleGoverningDateKind.CycleDate => "cycleDate",
        _ => "assetDate:" + (governing.Fact ?? string.Empty),
    };
}
