using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

// SA211, SA212, SA219: combinations no rule handles. A gap is judged inside what the rules of a slot handle between them, never against
// every value a fact could take: a slot whose rules all test asset.entitySize in [SMALL] or [MICRO] has no gap at LARGE (no rule claims
// it), but one whose rules handle US for small entities and EP for everything leaves EP covered and US-large open. Exactly:
//   the hull is, per fact, the values some rule of the slot accepts; for an ordered kind (integers, dates) it is the whole interval
//   between the least and the greatest such value, so a hole between two ranges is a gap;
//   the uncovered region is the hull minus every rule's box, computed by box subtraction over the value classes of ConditionSpace.
// The subtraction is exact; its size can grow with the number of rules and facts, so it stops at MaxUncoveredBoxes and says so (SA219)
// instead of reporting a guess.
public static partial class DeepChecks
{
    /// <summary>The most uncovered boxes the gap analysis of one slot keeps before it stops (SA219).</summary>
    internal const int MaxUncoveredBoxes = 4096;

    /// <summary>SA211 and SA219: the Unique and Priority slots shared by two or more rule keys with one trigger. A rule with a list of triggers takes part under each.</summary>
    private static void CheckGaps(DeepContext context)
    {
        foreach (var slot in context.Rules.GroupBy(r => r.Rule.Slot, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var policies = slot.Select(r => r.Rule.HitPolicy).Distinct().ToList();
            if (policies.Count != 1 || policies[0] == RuleHitPolicy.Collect)
            {
                // A Collect slot does not partition anything; a slot of mixed policies is SA203.
                continue;
            }

            var byTrigger = slot
                .SelectMany(r => r.Conditions.Select(c => (Rule: r, Condition: c)))
                .Where(r => !r.Condition.NeverApplies && r.Condition.Trigger is not null)
                .GroupBy(r => r.Condition.Trigger!, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal);
            foreach (var group in byTrigger)
            {
                var rules = group.ToList();
                if (rules.Select(r => r.Rule.Rule.RuleKey).Distinct(StringComparer.Ordinal).Count() < 2)
                {
                    continue;
                }

                CheckSlotGap(context, slot.Key, group.Key, rules);
            }
        }
    }

    private static void CheckSlotGap(DeepContext context, string slot, string trigger, IReadOnlyList<(DeepRule Rule, RuleCondition Condition)> rules)
    {
        var space = new ConditionSpace(rules.Select(r => r.Condition));
        if (space.IncompleteFacts.Count > 0)
        {
            context.Add(
                rules[0].Rule,
                GapAnalysisIncomplete,
                "/slot",
                "the gap analysis of slot '" + slot + "' (trigger " + trigger + ") did not enumerate the code-list fact " + string.Join(", ", space.IncompleteFacts)
                + ": its tests name more than " + Number(ConditionSpace.MaxListCodes) + " codes; the slot is not proved free of gaps",
                slot);
            return;
        }

        // Rules that read cycle dates computed from different cycle parameters (R3b-13): their windows are on different dates of one
        // right, and a hull over the cycle dimensions would invent gaps between them, so the slot is not judged.
        if (space.CycleDatesDiffer)
        {
            context.Add(
                rules[0].Rule,
                GapAnalysisIncomplete,
                "/slot",
                "the gap analysis of slot '" + slot + "' (trigger " + trigger + ") did not compare the windows of rules that read cycle dates computed from different cycle parameters"
                + ": they are different dates of one right; the slot is not proved free of gaps",
                slot);
            return;
        }

        // A rule whose box is empty on some fact matches no Action of this trigger (its tests contradict each other or the trigger): it
        // handles nothing, so its other tests must not widen the hull.
        var boxes = rules.Select(r => space.Accepts(r.Condition)).Where(box => !box.Any(b => b.IsEmpty)).ToList();
        if (boxes.Count < 2)
        {
            return;
        }

        var hull = Hull(space, boxes);
        if (hull.Any(h => h.IsEmpty))
        {
            return;
        }

        var uncovered = new List<Bits[]> { hull };
        foreach (var box in boxes)
        {
            uncovered = uncovered.SelectMany(u => Subtract(u, box)).ToList();
            if (uncovered.Count > MaxUncoveredBoxes)
            {
                context.Add(
                    rules[0].Rule,
                    GapAnalysisIncomplete,
                    "/slot",
                    "the gap analysis of slot '" + slot + "' (trigger " + trigger + ") stopped after " + Number(MaxUncoveredBoxes) + " uncovered regions; the slot is not proved free of gaps",
                    slot);
                return;
            }
        }

        if (uncovered.Count == 0)
        {
            return;
        }

        var witness = Witness(space, hull, uncovered[0]);
        context.Add(
            rules[0].Rule,
            CoverageGap,
            "/slot",
            "in slot '" + slot + "' no rule of " + string.Join(", ", rules.Select(r => r.Rule.Name).Distinct(StringComparer.Ordinal)) + " matches an Action " + trigger + " when " + witness
            + ", although the rules handle each of those values in other combinations",
            witness);
    }

    /// <summary>Per fact, the values some rule accepts; for integers and dates, every value between the least and the greatest of them.</summary>
    private static Bits[] Hull(ConditionSpace space, IReadOnlyList<Bits[]> boxes)
    {
        var hull = new Bits[space.Facts.Count];
        for (var d = 0; d < hull.Length; d++)
        {
            var union = Bits.None(space.Values[d].Count);
            foreach (var box in boxes)
            {
                union = union.Or(box[d]);
            }

            foreach (var kind in new[] { SpaceKind.Integer, SpaceKind.Date })
            {
                var indexes = Enumerable.Range(0, space.Values[d].Count).Where(i => space.Values[d][i].Kind == kind).ToList();
                var accepted = indexes.Where(union.Contains).ToList();
                if (accepted.Count > 1)
                {
                    foreach (var i in indexes.Where(i => i > accepted[0] && i < accepted[^1]))
                    {
                        union = union.With(i);
                    }
                }
            }

            hull[d] = union;
        }

        return hull;
    }

    /// <summary>The box <paramref name="u"/> minus the box <paramref name="b"/>, as disjoint boxes (empty when b covers u).</summary>
    private static IEnumerable<Bits[]> Subtract(Bits[] u, Bits[] b)
    {
        for (var d = 0; d < u.Length; d++)
        {
            if (u[d].And(b[d]).IsEmpty)
            {
                return [u];
            }
        }

        var pieces = new List<Bits[]>();
        var current = (Bits[])u.Clone();
        for (var d = 0; d < u.Length; d++)
        {
            var rest = current[d].AndNot(b[d]);
            if (!rest.IsEmpty)
            {
                var piece = (Bits[])current.Clone();
                piece[d] = rest;
                pieces.Add(piece);
            }

            current[d] = current[d].And(b[d]);
        }

        return pieces;
    }

    /// <summary>One point of <paramref name="box"/>, named by the facts on which the box is narrower than the hull (invariant text).</summary>
    private static string Witness(ConditionSpace space, Bits[] hull, Bits[] box)
    {
        var parts = new List<string>();
        for (var d = 0; d < box.Length; d++)
        {
            if (!box[d].Equals(hull[d]))
            {
                parts.Add(RuleCondition.DimensionName(space.Facts[d]) + "=" + ConditionSpace.Render(space.Values[d][box[d].First()]));
            }
        }

        if (parts.Count == 0)
        {
            for (var d = 0; d < box.Length; d++)
            {
                if (!string.Equals(space.Facts[d], Evaluation.FactReader.ActionTypeCode, StringComparison.Ordinal))
                {
                    parts.Add(RuleCondition.DimensionName(space.Facts[d]) + "=" + ConditionSpace.Render(space.Values[d][box[d].First()]));
                }
            }
        }

        return string.Join("; ", parts);
    }

    /// <summary>
    /// SA212: days between the first version's start and the last version's end that no version covers. The versions are read in order
    /// of their start; an open-ended version covers everything after it. Reported on the version that starts after the hole, with the
    /// first uncovered day as the value.
    /// </summary>
    private static void CheckVersionGaps(DeepContext context, IReadOnlyList<DeepRule> versions)
    {
        var ordered = versions.OrderBy(v => v.Rule.Effective.From).ThenBy(v => v.Rule.Version).ToList();
        var end = ordered[0].Rule.Effective.To;
        for (var i = 1; i < ordered.Count; i++)
        {
            if (end is not { } coveredTo)
            {
                return;
            }

            var next = ordered[i];
            if (coveredTo < NodaTime.LocalDate.MaxIsoValue && next.Rule.Effective.From > coveredTo.PlusDays(1))
            {
                var firstOpen = coveredTo.PlusDays(1);
                context.Add(
                    next,
                    VersionWindowGap,
                    "/effective/from",
                    "no version of " + next.Rule.RuleKey + " is in force from " + DeepText.Iso(firstOpen) + " to " + DeepText.Iso(next.Rule.Effective.From.PlusDays(-1))
                    + "; an Action governed by a date in that span matches no version",
                    DeepText.Iso(firstOpen));
            }

            end = next.Rule.Effective.To is not { } nextTo ? null : (nextTo > coveredTo ? nextTo : coveredTo);
        }
    }
}
