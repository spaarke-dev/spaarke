using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;

namespace Sprk.Bff.Api.Services.Rules.Store;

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
/// The in-memory index of one applied rules release (FR-13; design 5.1): every compiled rule version, looked up by the keys a rule
/// declares (design: offices and IP types are the index keys, the trigger is the Action type code). Immutable after
/// <see cref="Build"/>; safe to share between requests. Rule-version selection by effective date stays in the evaluator (it reads
/// <c>Effective</c> and the governing date): the index returns every version of the matching rules, in bundle order.
/// </summary>
public sealed class CompiledRuleIndex
{
    private const string AnyOffice = "ANY";

    private readonly Dictionary<(string Trigger, string Office, ContentIpType IpType), List<int>> _byKey;

    private CompiledRuleIndex(CompiledIndexKey key, ReleaseBundleContent content, Dictionary<(string, string, ContentIpType), List<int>> byKey, int unindexed)
    {
        Key = key;
        Content = content;
        _byKey = byKey;
        UnindexedRules = unindexed;
    }

    /// <summary>What this index was built for.</summary>
    public CompiledIndexKey Key { get; }

    /// <summary>The release content the index was built from (rules, calendars from the bundle, parameters, catalog, signal maps).</summary>
    public ReleaseBundleContent Content { get; }

    /// <summary>Rules whose trigger is not an Action type code: they are in <see cref="ReleaseBundleContent.Rules"/> but no lookup returns them.</summary>
    public int UnindexedRules { get; }

    /// <summary>Builds the index. Pure.</summary>
    public static CompiledRuleIndex Build(CompiledIndexKey key, ReleaseBundleContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var byKey = new Dictionary<(string, string, ContentIpType), List<int>>();
        var unindexed = 0;
        for (var i = 0; i < content.Rules.Count; i++)
        {
            var document = content.Rules[i].Document;
            if (document.Match.Trigger is not ActionTypeTrigger trigger)
            {
                unindexed++;
                continue;
            }

            foreach (var office in document.Scope.Offices)
            {
                foreach (var ipType in document.Scope.IpTypes)
                {
                    var slot = (trigger.Code, office, ipType);
                    if (!byKey.TryGetValue(slot, out var list))
                    {
                        byKey[slot] = list = [];
                    }

                    list.Add(i);
                }
            }
        }

        return new CompiledRuleIndex(key, content, byKey, unindexed);
    }

    /// <summary>
    /// The rules of the release that apply to an Action of type <paramref name="triggerCode"/> on a right of <paramref name="ipType"/> in
    /// <paramref name="office"/> (a rule scoped to <c>ANY</c> office applies to every office), every version, in bundle order.
    /// </summary>
    public IReadOnlyList<CompiledRule> RulesFor(string triggerCode, string office, ContentIpType ipType)
    {
        ArgumentException.ThrowIfNullOrEmpty(triggerCode);
        ArgumentException.ThrowIfNullOrEmpty(office);
        _byKey.TryGetValue((triggerCode, office, ipType), out var exact);
        List<int>? any = null;
        if (!string.Equals(office, AnyOffice, StringComparison.Ordinal))
        {
            _byKey.TryGetValue((triggerCode, AnyOffice, ipType), out any);
        }

        if (exact is null && any is null)
        {
            return [];
        }

        var indexes = exact is null ? any! : any is null ? exact : exact.Concat(any).Distinct().Order().ToList();
        return indexes.Select(i => Content.Rules[i]).ToList();
    }
}
