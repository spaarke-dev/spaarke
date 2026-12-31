using Spaarke.Rules.Model;

namespace Spaarke.Rules.Evaluation;

/// <summary>
/// The rules one evaluation can read, found without a scan of the whole release (issue #4435). Built once per rule list, immutable, and
/// safe to share between threads.
/// </summary>
/// <remarks>
/// <para><b>Exact, not approximate.</b> <see cref="Evaluator.Evaluate"/> gives the byte-identical plan for <see cref="For"/>'s rules and for
/// the whole list. The evaluator reads its rule list in two places only: <see cref="RuleMatcher"/> decides each rule key that has a version
/// triggered by the Action, over ALL versions of that key; and each open block, and each block with a left-out member, is read with the rule
/// version that created it. Those are the rules returned. Checked over every golden case and every fact fixture by <c>rules-cli golden</c>.</para>
/// <para><b>Not narrowed by office or IP type.</b> A rule whose governing date fact is missing is reported before its scope is looked at, and
/// versions of one key may differ in scope, so leaving out-of-scope rules out would change plans.</para>
/// </remarks>
public sealed class ActionRuleLookup
{
    private readonly IReadOnlyList<CompiledRule> _rules;
    private readonly Dictionary<string, int[]> _byKey;
    private readonly Dictionary<string, int[]> _byTrigger;
    private readonly Dictionary<string, IReadOnlyList<CompiledRule>> _rulesByTrigger;

    private ActionRuleLookup(IReadOnlyList<CompiledRule> rules, Dictionary<string, int[]> byKey, Dictionary<string, int[]> byTrigger)
    {
        _rules = rules;
        _byKey = byKey;
        _byTrigger = byTrigger;
        _rulesByTrigger = byTrigger.ToDictionary(t => t.Key, t => (IReadOnlyList<CompiledRule>)Array.AsReadOnly(t.Value.Select(i => rules[i]).ToArray()), StringComparer.Ordinal);
    }

    /// <summary>Builds the lookup over <paramref name="rules"/> (every version). Pure.</summary>
    public static ActionRuleLookup Build(IReadOnlyList<CompiledRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var byKey = Enumerable.Range(0, rules.Count)
            .GroupBy(i => rules[i].Document.RuleKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        // A key is under every trigger any of its versions declares, with all its versions: the matcher picks the version in force first
        // and looks at that version's trigger after.
        var byTrigger = byKey.Values
            .SelectMany(versions => versions
                .Select(i => rules[i].Document.Match.Trigger).OfType<ActionTypeTrigger>().SelectMany(t => t.Codes).Distinct(StringComparer.Ordinal)
                .Select(code => (Code: code, Versions: versions)))
            .GroupBy(t => t.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.SelectMany(t => t.Versions).Order().ToArray(), StringComparer.Ordinal);

        return new ActionRuleLookup(rules, byKey, byTrigger);
    }

    /// <summary>
    /// The rules an evaluation of an Action of type <paramref name="actionTypeCode"/> with <paramref name="openBlocks"/> reads, in the order
    /// of the list the lookup was built over. Pass the open blocks the <see cref="EvaluationContext"/> gets: a block whose rule is left out
    /// would be reported as content the release does not have. Pass <see cref="EvaluationContext.LeftOut"/> as <paramref name="leftOut"/> too: without its rule
    /// a block that is not open is not reported at all. There is no default: a caller whose evaluation gets no left-out Tasks says so with an empty list.
    /// </summary>
    public IReadOnlyList<CompiledRule> For(string actionTypeCode, IReadOnlyList<OpenBlock> openBlocks, IReadOnlyList<LeftOutBlock> leftOut)
    {
        ArgumentException.ThrowIfNullOrEmpty(actionTypeCode);
        ArgumentNullException.ThrowIfNull(openBlocks);
        ArgumentNullException.ThrowIfNull(leftOut);
        if (openBlocks.Count == 0 && leftOut.Count == 0)
        {
            return _rulesByTrigger.TryGetValue(actionTypeCode, out var triggered) ? triggered : [];
        }

        var indexes = new SortedSet<int>(_byTrigger.TryGetValue(actionTypeCode, out var own) ? own : []);
        foreach (var ruleKey in openBlocks.Select(block => block.RuleKey).Concat(leftOut.Select(block => block.RuleKey)))
        {
            if (_byKey.TryGetValue(ruleKey, out var versions))
            {
                indexes.UnionWith(versions);
            }
        }

        return indexes.Select(i => _rules[i]).ToList();
    }
}
