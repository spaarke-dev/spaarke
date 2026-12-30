using System.Text.Json;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

// SA231: two rules that both apply to one Action and write the same asset field with different values (design 13.3 "two rules writing
// the same field under overlapping conditions"). Both apply when they share a trigger, their conditions overlap (exact, on the normal
// form) and the hit policy does not pick one of them: rules of one Unique or Priority slot never both apply (one wins, or the slot plans
// nothing and SA201/SA202 say so), rules of one Collect slot or of different slots do. Two outcomes of one rule version always apply
// together. Two writes of the same literal, or of the same date formula, agree and are not a conflict.
public static partial class DeepChecks
{
    private readonly record struct FieldWrite(DeepRule Rule, int Index, UpdateFieldOutcome Outcome)
    {
        internal string Pointer => Item("/outcomes", Index) + "/field";
    }

    private static void CheckFieldWrites(DeepContext context)
    {
        var writes = new List<FieldWrite>();
        foreach (var rule in context.Rules)
        {
            for (var i = 0; i < (rule.Rule.Outcomes?.Count ?? 0); i++)
            {
                if (rule.Rule.Outcomes![i] is UpdateFieldOutcome update)
                {
                    writes.Add(new FieldWrite(rule, i, update));
                }
            }
        }

        foreach (var field in writes.GroupBy(w => w.Outcome.Field, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var list = field.ToList();
            for (var i = 0; i < list.Count; i++)
            {
                for (var j = i + 1; j < list.Count; j++)
                {
                    var (a, b) = (list[i], list[j]);

                    // Two outcomes of one version both apply whenever the version does (R3b-5). Two versions of one key never both
                    // apply (one is in force on a date; SA204 says when that fails), and two documents of one version are SA105's.
                    var sameVersion = ReferenceEquals(a.Rule, b.Rule);
                    if ((!sameVersion && string.Equals(a.Rule.Rule.RuleKey, b.Rule.Rule.RuleKey, StringComparison.Ordinal))
                        || (!sameVersion && OnePolicyPicks(a.Rule, b.Rule))
                        || SameValue(a.Outcome, b.Outcome))
                    {
                        continue;
                    }

                    foreach (var (left, right) in SharedTriggers(a.Rule, b.Rule))
                    {
                        var overlap = Overlaps(left, right, out var witness);
                        if (overlap is null)
                        {
                            AddOverlapIncomplete(context, a.Rule, b.Rule, witness);
                            continue;
                        }

                        if (overlap == false)
                        {
                            continue;
                        }

                        foreach (var (self, other) in new[] { (a, b), (b, a) })
                        {
                            context.Add(
                                self.Rule,
                                FieldWriteConflict,
                                self.Pointer,
                                self.Rule.Name + " and " + other.Rule.Name + " both apply to an Action " + left.Trigger + " when " + witness + ", and write different values to '" + field.Key + "'",
                                field.Key);
                        }
                    }
                }
            }
        }
    }

    /// <summary>True when the two rules share a Unique or Priority slot (or a slot of mixed policies, SA203): at most one of them applies.</summary>
    private static bool OnePolicyPicks(DeepRule a, DeepRule b) =>
        string.Equals(a.Rule.Slot, b.Rule.Slot, StringComparison.Ordinal)
        && !(a.Rule.HitPolicy == RuleHitPolicy.Collect && b.Rule.HitPolicy == RuleHitPolicy.Collect);

    /// <summary>The same value kind and the same literal, or the same date formula (compared as the rule JSON writes it).</summary>
    private static bool SameValue(UpdateFieldOutcome a, UpdateFieldOutcome b)
    {
        if (a.ValueKind != b.ValueKind || a.Value != b.Value)
        {
            return false;
        }

        if (a.Formula is null || b.Formula is null)
        {
            return a.Formula is null && b.Formula is null;
        }

        return string.Equals(JsonSerializer.Serialize(a.Formula, RuleJson.Options), JsonSerializer.Serialize(b.Formula, RuleJson.Options), StringComparison.Ordinal);
    }
}
