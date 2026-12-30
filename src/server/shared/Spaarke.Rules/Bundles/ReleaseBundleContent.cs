using System.Globalization;
using System.Text;
using System.Text.Json;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Bundles;

/// <summary>
/// The loadable content of one rules release bundle (spaarke-rules-engine-r1 task 210, FR-13): every artifact the bundle carries, parsed
/// by the engine's own loaders. The calendars and the provisional days are the ones the BUNDLE's calendar artifacts carry; the
/// manifest's calendar list is never read here (wave 4a review K-4a-1: <c>ReleaseManifest.FindBundleMismatch</c> does not compare it, so
/// it is not trusted for roll behaviour until the bundle is signed, assumption A2).
/// </summary>
public sealed class ReleaseBundleContent
{
    /// <summary>The bundle's own release id (<c>release.id</c>).</summary>
    public required string ReleaseId { get; init; }

    /// <summary>The bundle's own version label (<c>release.versionLabel</c>).</summary>
    public required string VersionLabel { get; init; }

    /// <summary>Every rule version of the release, compiled (content hash stamped), in bundle order.</summary>
    public required IReadOnlyList<CompiledRule> Rules { get; init; }

    /// <summary>The release's calendars, from the bundle's calendar artifacts; null when it carries none.</summary>
    public required CalendarSet? Calendars { get; init; }

    /// <summary>The release's parameter sets, in bundle order.</summary>
    public required IReadOnlyList<ParametersDocument> Parameters { get; init; }

    /// <summary>The release's catalog (Action and Task types).</summary>
    public required CatalogSet Catalog { get; init; }

    /// <summary>The release's signal maps, in bundle order.</summary>
    public required IReadOnlyList<SignalMapDocument> SignalMaps { get; init; }
}

/// <summary>The outcome of <see cref="ReleaseBundleReader.Read"/>: the content, or no content and the reasons (never both).</summary>
public sealed class ReleaseBundleLoad
{
    private ReleaseBundleLoad(ReleaseBundleContent? content, IReadOnlyList<string> problems, bool holdsMarker)
    {
        Content = content;
        Problems = problems;
        HoldsMarker = holdsMarker;
    }

    /// <summary>The content; null whenever <see cref="Problems"/> is not empty.</summary>
    public ReleaseBundleContent? Content { get; }

    /// <summary>What is wrong, at most <see cref="ReleaseBundleReader.MaxProblems"/> entries: file, pointer and rule id only, never content.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>
    /// True when a rule of the bundle holds a marker (<see cref="RuleMarkers"/>): a domain or a trigger this build does not know, or a
    /// reserved name it does not evaluate. The release is then refused as a whole, never loaded without that rule (task 405ad, rule 18a).
    /// </summary>
    public bool HoldsMarker { get; }

    internal static ReleaseBundleLoad Of(ReleaseBundleContent content) => new(content, [], holdsMarker: false);

    internal static ReleaseBundleLoad Failed(IReadOnlyList<string> problems, bool holdsMarker = false) => new(null, problems, holdsMarker);
}

/// <summary>
/// Reads the artifacts of a release bundle with the engine's loaders (<c>CatalogSet</c>, <c>CalendarSet</c>, <c>ParametersLoader</c>,
/// <c>SignalMapLoader</c>, <c>RuleJson</c>). Pure: no I/O. It does NOT check the bundle against its manifest (that is
/// <c>ReleaseManifest.FindBundleMismatch</c>, run before this on import and on every load): it answers "can the engine load this?".
/// </summary>
/// <remarks>
/// Component justification (CLAUDE.md section 11). (1) Existing: the loaders in <c>Spaarke.Rules</c>; none opens a bundle file as a
/// whole. (2) Extension: it lives in the core since piece 414a, because the rules engine's job loads the same bundles as the BFF's importer
/// and store and must not reference the BFF (D-DK-19); one reader, never two. (3) Cost of doing nothing: an unloadable release would be
/// applied and every evaluation would fail at run time instead of the import being refused.
/// </remarks>
public static class ReleaseBundleReader
{
    /// <summary>The most problems one load reports.</summary>
    public const int MaxProblems = 20;

    /// <summary>Reads the bundle's artifacts. Never throws for a bad bundle: the reasons are in <see cref="ReleaseBundleLoad.Problems"/>.</summary>
    public static ReleaseBundleLoad Read(ReadOnlyMemory<byte> bundle)
    {
        var problems = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(bundle);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("release", out var release) || release.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("artifacts", out var artifacts) || artifacts.ValueKind != JsonValueKind.Array)
            {
                return ReleaseBundleLoad.Failed(["The bundle has no release or no artifact list."]);
            }

            var releaseId = TextOf(release, "id");
            var versionLabel = TextOf(release, "versionLabel");
            if (releaseId is null || versionLabel is null)
            {
                return ReleaseBundleLoad.Failed(["The bundle's release has no id or version label."]);
            }

            var rules = new List<CompiledRule>();
            var calendars = new List<CatalogSource>();
            var catalogs = new List<CatalogSource>();
            var parameters = new List<ParametersDocument>();
            var signalMaps = new List<SignalMapDocument>();
            var holdsMarker = false;
            foreach (var artifact in artifacts.EnumerateArray())
            {
                var kind = TextOf(artifact, "kind");
                var path = TextOf(artifact, "path") ?? string.Empty;
                if (!artifact.TryGetProperty("content", out var content))
                {
                    Add(problems, path + ": the artifact has no content.");
                    continue;
                }

                var json = content.GetRawText();
                switch (kind)
                {
                    case ReleaseArtifactKinds.Rule:
                        holdsMarker |= ReadRule(rules, problems, path, json);
                        break;
                    case ReleaseArtifactKinds.Calendar:
                        calendars.Add(new CatalogSource(path, json));
                        break;
                    case ReleaseArtifactKinds.Catalog:
                        catalogs.Add(new CatalogSource(path, json));
                        break;
                    case ReleaseArtifactKinds.Parameters:
                        Collect(ParametersLoader.Load(json, path), parameters, problems);
                        break;
                    case ReleaseArtifactKinds.SignalMap:
                        Collect(SignalMapLoader.Load(json, path), signalMaps, problems);
                        break;
                    default:
                        Add(problems, path + ": unknown artifact kind.");
                        break;
                }
            }

            CalendarSet? calendarSet = null;
            if (calendars.Count > 0)
            {
                var loaded = CalendarSet.Load(calendars);
                calendarSet = loaded.Value;
                ReportErrors(loaded.Errors, problems);
            }

            var catalogLoad = CatalogSet.Load(catalogs);
            ReportErrors(catalogLoad.Errors, problems);

            if (problems.Count > 0 || catalogLoad.Value is not { } catalog)
            {
                return ReleaseBundleLoad.Failed(problems.Count > 0 ? problems : ["The bundle's catalog did not load."], holdsMarker);
            }

            return ReleaseBundleLoad.Of(new ReleaseBundleContent
            {
                ReleaseId = releaseId,
                VersionLabel = versionLabel,
                Rules = rules,
                Calendars = calendarSet,
                Parameters = parameters,
                Catalog = catalog,
                SignalMaps = signalMaps,
            });
        }
        catch (JsonException ex)
        {
            return ReleaseBundleLoad.Failed(["The bundle is not valid JSON (" + ex.GetType().Name + ")."]);
        }
    }

    /// <summary>
    /// Reads one rule. True when it holds a marker: a rule this build cannot evaluate would be left out of every plan without a word, so the
    /// marker is a problem of the release.
    /// </summary>
    private static bool ReadRule(List<CompiledRule> rules, List<string> problems, string path, string json)
    {
        try
        {
            var document = RuleJson.Parse(Encoding.UTF8.GetBytes(json));
            var markers = RuleMarkers.Find(document);
            foreach (var marker in markers)
            {
                Add(problems, path + ": rule " + document.RuleKey + " v" + document.Version.ToString(CultureInfo.InvariantCulture) + " holds " + marker.Kind + " at " + marker.Pointer + ", which this build does not evaluate.");
            }

            rules.Add(CompiledRule.Compile(document));
            return markers.Count > 0;
        }
        catch (RuleModelException ex)
        {
            Add(problems, path + ": " + ex.Message);
            return false;
        }
    }

    private static void Collect<T>(ContentLoadResult<T> result, List<T> into, List<string> problems)
        where T : class
    {
        ReportErrors(result.Errors, problems);
        if (result.Value is { } value)
        {
            into.Add(value);
        }
    }

    private static void ReportErrors(IEnumerable<ContentDiagnostic> errors, List<string> problems)
    {
        foreach (var error in errors)
        {
            Add(problems, error.ToString());
        }
    }

    private static void Add(List<string> problems, string problem)
    {
        if (problems.Count < MaxProblems)
        {
            problems.Add(problem);
        }
    }

    private static string? TextOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
