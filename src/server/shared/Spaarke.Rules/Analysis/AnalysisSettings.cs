using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

/// <summary>
/// The settings of a static-analysis run: the severity of each check, when it differs from the default, and the one list of facts
/// the checks need that is policy rather than content. The settings file itself (task 303) maps onto
/// <see cref="Create(IEnumerable{KeyValuePair{string, ContentSeverity}}, IEnumerable{string}?)"/>; this class is only the seam.
/// </summary>
/// <remarks>
/// <para>An override changes only the check it names. An id that is not a registered check is rejected with
/// <see cref="UnknownCheckId"/> and no settings are returned: a misspelled override that was ignored would leave a check at the
/// severity the author meant to change (spec FR-08 acceptance).</para>
/// </remarks>
public sealed class AnalysisSettings
{
    /// <summary>The content-diagnostic id for an override that names no registered check.</summary>
    public const string UnknownCheckId = "ANALYSIS-UNKNOWN-CHECK";

    /// <summary>The content-diagnostic id for a check overridden twice.</summary>
    public const string DuplicateOverride = "ANALYSIS-DUPLICATE-OVERRIDE";

    /// <summary>
    /// The asset-date facts assumed to exist when a right is created, so no milestone Action has to record them (SA131): the filing
    /// date and the earliest priority date. Every other date is treated as late-arriving (spec FR-04: published, granted, registered,
    /// designated). This is an assumption the IP module owner should confirm (task 110 notes, owner question OQ-110-2).
    /// </summary>
    public static IReadOnlyList<string> DefaultCreationTimeDateFacts { get; } = ["asset.dates.earliestPriority", "asset.dates.filing"];

    private readonly Dictionary<string, ContentSeverity> _overrides;

    private AnalysisSettings(Dictionary<string, ContentSeverity> overrides, IReadOnlyList<string> creationTimeDateFacts)
    {
        _overrides = overrides;
        CreationTimeDateFacts = creationTimeDateFacts;
    }

    /// <summary>The default settings: every check at its default severity.</summary>
    public static AnalysisSettings Default { get; } = new(new Dictionary<string, ContentSeverity>(StringComparer.Ordinal), DefaultCreationTimeDateFacts);

    /// <summary>The checks whose severity differs from the default, in check-id order.</summary>
    public IReadOnlyDictionary<string, ContentSeverity> SeverityOverrides =>
        _overrides.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    /// <summary>Asset-date facts known when a right is created (ordinal). SA131 does not ask a milestone Action for these.</summary>
    public IReadOnlyList<string> CreationTimeDateFacts { get; }

    /// <summary>The severity of <paramref name="checkId"/> under these settings: the override, else the registered default.</summary>
    /// <exception cref="ArgumentException"><paramref name="checkId"/> is not a registered check.</exception>
    public ContentSeverity SeverityOf(string checkId)
    {
        if (_overrides.TryGetValue(checkId, out var severity))
        {
            return severity;
        }

        return AnalysisChecks.Find(checkId)?.DefaultSeverity
               ?? throw new ArgumentException("'" + checkId + "' is not a registered analysis check.", nameof(checkId));
    }

    /// <summary>
    /// Builds settings from severity overrides. Returns no settings, and an error finding per problem, when an id is not a registered
    /// check or is given twice. The pointer of a finding is <c>/severityOverrides/{id}</c>.
    /// </summary>
    /// <param name="severityOverrides">Check id to severity.</param>
    /// <param name="creationTimeDateFacts">The facts known at creation; null keeps <see cref="DefaultCreationTimeDateFacts"/>.</param>
    public static ContentLoadResult<AnalysisSettings> Create(
        IEnumerable<KeyValuePair<string, ContentSeverity>> severityOverrides,
        IEnumerable<string>? creationTimeDateFacts = null)
    {
        ArgumentNullException.ThrowIfNull(severityOverrides);
        var overrides = new Dictionary<string, ContentSeverity>(StringComparer.Ordinal);
        var diagnostics = new List<ContentDiagnostic>();
        foreach (var (id, severity) in severityOverrides)
        {
            var pointer = "/severityOverrides/" + id;
            if (AnalysisChecks.Find(id) is null)
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentSeverity.Error, UnknownCheckId, "'" + id + "' is not a registered analysis check; an override of it would change nothing", string.Empty, pointer, id));
            }
            else if (!overrides.TryAdd(id, severity))
            {
                diagnostics.Add(new ContentDiagnostic(
                    ContentSeverity.Error, DuplicateOverride, "the severity of check '" + id + "' is set twice", string.Empty, pointer, id));
            }
        }

        if (diagnostics.Count > 0)
        {
            return new ContentLoadResult<AnalysisSettings>(null, diagnostics);
        }

        var facts = creationTimeDateFacts is null
            ? DefaultCreationTimeDateFacts
            : creationTimeDateFacts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return new ContentLoadResult<AnalysisSettings>(new AnalysisSettings(overrides, facts), diagnostics);
    }
}
