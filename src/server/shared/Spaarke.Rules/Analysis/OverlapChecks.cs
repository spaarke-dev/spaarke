using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

// SA201..SA205: rules that compete for one output slot and can match the same Action, and versions of one rule key that are in force
// together. Both are exact on the normal form (RuleCondition): two rules overlap when they share a trigger and, fact by fact, some value
// of the shared value space passes the tests of both. Rules that share two triggers are judged, and reported, under each.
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

            if (first.Rule.GoverningDate.Kind == RuleGoverningDateKind.CycleDate)
            {
                CheckCycleVersions(context, versions);
            }

            CheckVersionGaps(context, versions);
        }
    }

    /// <summary>
    /// SA204 for cycleDate versions (R3b-3): each version is chosen on its OWN cycle date (task 109, <c>CycleGoverning</c>), so the
    /// windows partition the dates only when every version computes the same date. When two versions compute it differently, a right
    /// can have both in force on their own dates (nothing is chosen) or neither (nothing is planned), however the windows meet: v1 to
    /// 2025-12-31 with no grace and v2 from 2026-01-01 with a grace of P6M give v1 a date in 2026 and v2 a date in 2025 for one right.
    /// Reported on the later version at the first differing <c>cycle</c> member, with the earlier version as the value.
    /// </summary>
    private static void CheckCycleVersions(DeepContext context, IReadOnlyList<DeepRule> versions)
    {
        for (var i = 0; i < versions.Count; i++)
        {
            for (var j = i + 1; j < versions.Count; j++)
            {
                if (versions[i].Rule.Cycle is not { } earlier || versions[j].Rule.Cycle is not { } later
                    || CycleDateParameters.FirstDifference(earlier, later) is not { } member)
                {
                    continue;
                }

                var rule = versions[j];
                context.Add(
                    rule,
                    VersionWindowsOverlap,
                    "/cycle/" + member,
                    "versions " + Number(versions[i].Rule.Version) + " and " + Number(rule.Rule.Version) + " of " + rule.Rule.RuleKey + " compute their cycle dates differently ('"
                    + member + "'), and each is chosen on its own cycle date, so for some rights both versions or neither are in force",
                    Number(versions[i].Rule.Version));
            }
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

                foreach (var (left, right) in SharedTriggers(a, b))
                {
                    var overlap = Overlaps(left, right, out var witness);
                    if (overlap is null)
                    {
                        AddOverlapIncomplete(context, a, b, witness);
                        continue;
                    }

                    if (overlap == false)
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
                            self.Name + " and " + other.Name + " both match an Action " + left.Trigger + " when " + witness + "; " + what + slot.Key + "' then plans nothing",
                            other.Rule.RuleKey);
                    }
                }
            }
        }
    }

    /// <summary>The normal forms of the two rules under each trigger they share, in the order <paramref name="a"/> names the triggers.</summary>
    private static List<(RuleCondition A, RuleCondition B)> SharedTriggers(DeepRule a, DeepRule b) =>
        a.Conditions
            .Where(left => left.Trigger is not null)
            .SelectMany(left => b.Conditions.Where(right => string.Equals(left.Trigger, right.Trigger, StringComparison.Ordinal)).Select(right => (A: left, B: right)))
            .ToList();

    /// <summary>
    /// True when one Action of the trigger both normal forms are under (<see cref="SharedTriggers"/>) can match both rules: for every fact either reads, a value both accept. <paramref name="witness"/>
    /// names one such value per fact the rules test (invariant text; for messages only). Null when no enumerated fact separates the rules
    /// but a code-list fact was not enumerated (<see cref="ConditionSpace.IncompleteFacts"/>): then <paramref name="witness"/> names that fact.
    /// Also null, with no such fact, when the rules read cycle dates computed from different cycle parameters (<see cref="ConditionSpace.CycleDatesDiffer"/>):
    /// each reads its own date of the right, so the two windows say nothing about each other, and no other fact separates the rules.
    /// </summary>
    private static bool? Overlaps(RuleCondition a, RuleCondition b, out string witness)
    {
        witness = string.Empty;
        if (a.NeverApplies || b.NeverApplies)
        {
            return false;
        }

        var space = new ConditionSpace([a, b]);
        var left = space.Accepts(a);
        var right = space.Accepts(b);
        var parts = new List<string>();
        for (var d = 0; d < space.Facts.Count; d++)
        {
            // A code-list fact that was not enumerated, and the cycle dates of two different cycle parameters (R3b-13), cannot be compared.
            if (space.IsIncomplete(d) || (space.CycleDatesDiffer && space.CycleDateFacts.Contains(space.Facts[d], StringComparer.Ordinal)))
            {
                continue;
            }

            var both = left[d].And(right[d]);
            if (both.IsEmpty)
            {
                return false;
            }

            if (!string.Equals(space.Facts[d], Evaluation.FactReader.ActionTypeCode, StringComparison.Ordinal))
            {
                parts.Add(RuleCondition.DimensionName(space.Facts[d]) + " = " + ConditionSpace.Render(space.Values[d][both.First()]));
            }
        }

        if (space.IncompleteFacts.Count > 0 || space.CycleDatesDiffer)
        {
            witness = string.Join(", ", space.IncompleteFacts);
            return null;
        }

        witness = parts.Count == 0 ? "any facts" : string.Join("; ", parts);
        return true;
    }

    /// <summary>SA209 on both rules: the same finding whichever check asked (slot overlap or field writes), so the report holds it once.</summary>
    private static void AddOverlapIncomplete(DeepContext context, DeepRule a, DeepRule b, string facts)
    {
        var reasons = new List<string>();
        if (facts.Length > 0)
        {
            reasons.Add("test the code-list fact " + facts + " with more than " + Number(ConditionSpace.MaxListCodes) + " codes between them");
        }

        if (a.CycleDate is { } left && b.CycleDate is { } right && !string.Equals(left, right, StringComparison.Ordinal))
        {
            reasons.Add("read cycle dates computed from different cycle parameters, which are different dates of one right");
        }

        foreach (var (self, other) in new[] { (a, b), (b, a) })
        {
            context.Add(
                self,
                OverlapAnalysisIncomplete,
                "/match",
                self.Name + " and " + other.Name + " " + string.Join(", and ", reasons) + ", so whether one Action matches both was not decided",
                other.Rule.RuleKey);
        }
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
