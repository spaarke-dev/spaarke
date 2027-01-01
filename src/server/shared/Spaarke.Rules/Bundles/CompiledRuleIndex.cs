using Spaarke.Rules.Evaluation;

namespace Spaarke.Rules.Bundles;

/// <summary>
/// What one compiled index is valid for: the tenant, the release (its id and canonical content hash, so a re-imported release with
/// other content is a different key) and the version of the docketing settings the index was built under. A change of any part is a
/// different key, and the cache then builds anew and drops the old index.
/// </summary>
/// <param name="Tenant">The tenant (environment) key the caller evaluates for.</param>
/// <param name="ReleaseId">The applied release's id.</param>
/// <param name="ContentHash">The applied release's canonical bundle hash.</param>
/// <param name="SettingsVersion">The opaque version of the docketing settings the caller evaluates under (task 303's settings policy version).</param>
public readonly record struct CompiledIndexKey(string Tenant, string ReleaseId, string ContentHash, string SettingsVersion);

/// <summary>
/// The in-memory index of one applied rules release (FR-13; design 5.1): its content, and the rules each Action type can reach. Immutable
/// after <see cref="Build"/>; safe to share between requests.
/// </summary>
/// <remarks>
/// A host evaluates an Action with <see cref="RulesForAction"/>, never with all of <see cref="ReleaseBundleContent.Rules"/> (issue #4435):
/// the plan is the same and the cost no longer grows with the release. The timeline projector gets the whole list and narrows it itself. Here and not in the BFF because the rules engine's job evaluates the
/// same releases and must not reference the BFF (D-DK-19, notes/rules-job-replan.md piece 414a).
/// </remarks>
public sealed class CompiledRuleIndex
{
    private readonly ActionRuleLookup _lookup;

    private CompiledRuleIndex(CompiledIndexKey key, ReleaseBundleContent content)
    {
        Key = key;
        Content = content;
        _lookup = ActionRuleLookup.Build(content.Rules);
    }

    /// <summary>What this index was built for.</summary>
    public CompiledIndexKey Key { get; }

    /// <summary>The release content the index was built from (rules, calendars from the bundle, parameters, catalog, signal maps).</summary>
    public ReleaseBundleContent Content { get; }

    /// <summary>Builds the index. Pure.</summary>
    public static CompiledRuleIndex Build(CompiledIndexKey key, ReleaseBundleContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new CompiledRuleIndex(key, content);
    }

    /// <summary>
    /// The rules to evaluate an Action of type <paramref name="actionTypeCode"/> with, given the open blocks and the left-out Tasks the
    /// evaluation gets, an empty list when it gets none (<see cref="ActionRuleLookup.For"/>): the same plan as with every rule of the release.
    /// </summary>
    public IReadOnlyList<CompiledRule> RulesForAction(string actionTypeCode, IReadOnlyList<OpenBlock> openBlocks, IReadOnlyList<LeftOutBlock> leftOut) =>
        _lookup.For(actionTypeCode, openBlocks, leftOut);
}
