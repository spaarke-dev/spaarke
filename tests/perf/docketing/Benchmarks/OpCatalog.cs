using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;

namespace Docketing.Benchmarks;

/// <summary>
/// The operations measured. Each takes a running counter (which picks the input variant) and returns a count so nothing is optimised away.
/// "One Action" is one <see cref="Evaluator.Evaluate"/> call, which is what the BFF does per Action. "Asset, all triggers" evaluates every
/// candidate rule of the key once, one call per distinct trigger code (the strict reading of a single-asset evaluation against the key's rules).
/// </summary>
internal sealed class OpCatalog
{
    internal OpCatalog(Fixture fixture, KeyScenario key)
    {
        Fixture = fixture;
        Key = key;
    }

    internal Fixture Fixture { get; }

    internal KeyScenario Key { get; }

    /// <summary>
    /// The input of call <paramref name="i"/>: the variant cycles fastest, then the trigger, so a long run covers every (variant, trigger)
    /// pair of the key evenly (every Action type of the key is equally likely: the real mix of Action types is not known here).
    /// </summary>
    private (Variant Variant, string Trigger) Pick(int i)
    {
        var u = (uint)i;
        var variant = Key.Variants[(int)(u % (uint)Key.Variants.Length)];
        var trigger = Key.Triggers[(int)((u / (uint)Key.Variants.Length) % (uint)Key.Triggers.Count)].Trigger;
        return (variant, trigger);
    }

    private Variant PickVariant(int i) => Key.Variants[(int)((uint)i % (uint)Key.Variants.Length)];

    /// <summary>What the BFF does today: every rule of the release goes into the context, the evaluator groups and filters them itself. The Action type cycles over the key's triggers.</summary>
    internal int ProductionAllRules(int i)
    {
        var (v, trigger) = Pick(i);
        return Count(Evaluator.Evaluate(Fixture.Context(v, trigger, Fixture.Content.Rules)));
    }

    /// <summary>The index path: only the rules the index returns for (trigger, office, IP type).</summary>
    internal int IndexOneAction(int i)
    {
        var (v, trigger) = Pick(i);
        var rules = Fixture.Index.RulesFor(trigger, Key.Office, Key.IpType);
        return Count(Evaluator.Evaluate(Fixture.Context(v, trigger, rules)));
    }

    /// <summary>One Action evaluated against the key's whole candidate set (every trigger's rules), the volume model's "candidate set". The Action type cycles over the key's triggers.</summary>
    internal int CandidatesOneAction(int i)
    {
        var (v, trigger) = Pick(i);
        return Count(Evaluator.Evaluate(Fixture.Context(v, trigger, Key.Candidates)));
    }

    /// <summary>Every candidate rule of the key evaluated once: one call per distinct trigger code, rules from the index.</summary>
    internal int AssetAllTriggers(int i)
    {
        var v = PickVariant(i);
        var total = 0;
        foreach (var (trigger, _) in Key.Triggers)
        {
            var rules = Fixture.Index.RulesFor(trigger, Key.Office, Key.IpType);
            total += Count(Evaluator.Evaluate(Fixture.Context(v, trigger, rules)));
        }

        return total;
    }

    private static int Count(Spaarke.Rules.Plans.OutcomePlan plan) => plan.Intents.Count * 1000 + plan.Diagnostics.Count;

    /// <summary>What an evaluation produces over all the key's variants: a check that the benchmark exercises real work, not an empty path.</summary>
    internal (int Evaluations, double MeanIntents, double MeanDiagnostics, int WithIntents, int WithDiagnostics) Outcome(bool allTriggers)
    {
        var intents = 0;
        var diagnostics = 0;
        var withIntents = 0;
        var withDiagnostics = 0;
        var evaluations = 0;
        foreach (var v in Key.Variants)
        {
            foreach (var (trigger, _) in Key.Triggers)
            {
                var rules = allTriggers ? Fixture.Index.RulesFor(trigger, Key.Office, Key.IpType) : Key.Candidates;
                var plan = Evaluator.Evaluate(Fixture.Context(v, trigger, rules));
                evaluations++;
                intents += plan.Intents.Count;
                diagnostics += plan.Diagnostics.Count;
                withIntents += plan.Intents.Count > 0 ? 1 : 0;
                withDiagnostics += plan.Diagnostics.Count > 0 ? 1 : 0;
            }
        }

        return (evaluations, (double)intents / evaluations, (double)diagnostics / evaluations, withIntents, withDiagnostics);
    }
}
