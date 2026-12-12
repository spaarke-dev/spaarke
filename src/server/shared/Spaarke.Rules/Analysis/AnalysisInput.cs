using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Analysis;

/// <summary>One loaded rule document and the name of the file it came from (used in findings).</summary>
/// <param name="Source">The file name, or any label; may be empty.</param>
/// <param name="Document">The loaded rule (<see cref="RuleJson.Parse(string)"/>).</param>
public sealed record AnalysisRuleFile(string Source, RuleDocument Document);

/// <summary>One loaded signal map and the name of the file it came from.</summary>
/// <param name="Source">The file name, or any label; may be empty.</param>
/// <param name="Map">The loaded signal map (<see cref="SignalMapLoader"/>).</param>
public sealed record AnalysisSignalMapFile(string Source, SignalMapDocument Map);

/// <summary>The kinds of IP reference code a rule can name (design 13.3; IP OQ-9 adds stage and closed reason).</summary>
public enum IpReferenceKind
{
    /// <summary>A stage code (<c>asset.status.stageCode</c>).</summary>
    Stage = 0,

    /// <summary>A closed-reason code (<c>asset.status.closedReasonCode</c>).</summary>
    ClosedReason = 1,

    /// <summary>A filing-type code (<c>asset.filingType.code</c>, or a CreateRecord or CreateFamilyMembers filing type).</summary>
    FilingType = 2,

    /// <summary>A route code (<c>asset.filingType.routeCode</c>).</summary>
    Route = 3,

    /// <summary>A filing-kind code (<c>asset.filingType.filingKindCode</c>).</summary>
    FilingKind = 4,

    /// <summary>A subtype code (<c>asset.filingType.subtypeCode</c>).</summary>
    Subtype = 5,

    /// <summary>A link-type code (the <c>linkTypeCode</c> of a linkDate reference).</summary>
    LinkType = 6,
}

/// <summary>
/// The code lists of one IP reference-data release (<c>referenceRelease</c> of the IP fact contract), as the caller loaded them. The
/// core reads no file (NFR-01). A kind with no list is not checked, except at the publish stage, where it is reported
/// (<see cref="StructuralChecks.ReferenceDataUnavailable"/>). Stage and closed-reason lists default to the catalogs' mirror
/// (<see cref="CatalogDocument.ReferenceCodes"/>) when this release gives none.
/// </summary>
public sealed class IpReferenceCodes
{
    private readonly Dictionary<IpReferenceKind, HashSet<string>> _lists = [];

    /// <summary>Builds the lists of release <paramref name="release"/>.</summary>
    /// <param name="release">The reference release id (for example <c>ip-ref-2027.1</c>).</param>
    /// <param name="lists">The code list of each kind the release publishes. A kind left out is unchecked.</param>
    public IpReferenceCodes(string release, IReadOnlyDictionary<IpReferenceKind, IReadOnlyCollection<string>> lists)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(lists);
        Release = release;
        foreach (var (kind, codes) in lists)
        {
            _lists[kind] = new HashSet<string>(codes, StringComparer.Ordinal);
        }
    }

    /// <summary>The release the lists belong to.</summary>
    public string Release { get; }

    /// <summary>True when the release publishes a list for <paramref name="kind"/>.</summary>
    public bool Has(IpReferenceKind kind) => _lists.ContainsKey(kind);

    /// <summary>True when <paramref name="code"/> is in the list of <paramref name="kind"/> (ordinal). False when there is no list.</summary>
    public bool Contains(IpReferenceKind kind, string code) => _lists.TryGetValue(kind, out var list) && list.Contains(code);
}

/// <summary>
/// What a static-analysis run reads: the release's rules, catalogs and signal maps, as the caller loaded them. The core reads no
/// file and no clock (NFR-01). Every part but <see cref="Rules"/> is optional: a check that needs a missing part is skipped while
/// loading and reported (<see cref="StructuralChecks.ReferenceDataUnavailable"/>) at the publish stage, so a pipeline cannot publish
/// by forgetting to pass the catalog.
/// </summary>
public sealed class AnalysisInput
{
    /// <summary>The rules of the release. Order does not matter: the report is ordered by itself.</summary>
    public required IReadOnlyList<AnalysisRuleFile> Rules { get; init; }

    /// <summary>The release's catalogs (Action types, Task types, IP reference codes).</summary>
    public CatalogSet? Catalog { get; init; }

    /// <summary>
    /// The names of the catalog files, in the order of <see cref="CatalogSet.Documents"/>, for findings about a catalog. When null or
    /// short, the catalog id names the file.
    /// </summary>
    public IReadOnlyList<string>? CatalogNames { get; init; }

    /// <summary>
    /// The release's signal maps. Supply them when the catalog has Action types that only a signal map maps to: without them,
    /// <see cref="StructuralChecks.UnusedActionType"/> reports each such Action type as unused (a signal map is how an Action
    /// type gets recorded when no rule triggers on it).
    /// </summary>
    public IReadOnlyList<AnalysisSignalMapFile>? SignalMaps { get; init; }

    /// <summary>The IP reference-data release the rules are tested against.</summary>
    public IpReferenceCodes? IpReferenceCodes { get; init; }

    /// <summary>Load (authoring, review, CI) or publish (a release). Default <see cref="RuleValidationStage.Load"/>.</summary>
    public RuleValidationStage Stage { get; init; } = RuleValidationStage.Load;
}
