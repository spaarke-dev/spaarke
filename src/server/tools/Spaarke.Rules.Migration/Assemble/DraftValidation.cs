using Spaarke.Rules.Migration.Taxonomy;
using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Migration.Assemble;

/// <summary>
/// The repeatable schema check of the migrated drafts (task 004 hand-off to task 005; extended to the full tree by task 203). Rule
/// drafts go through the content validator of the core (<see cref="RuleValidator"/>: the strict schema v1 load, then every conditional
/// rule the model leaves to the validator); signal-map drafts through <see cref="SignalMapLoader"/>. When the drafts carry a catalog
/// (<c>catalog/*.json</c>, the task 203 content root) it is loaded and release-checked, every rule is validated against it and the
/// office calendars, and the signal maps get the cross-file release check (one tree for <c>signal-map/</c>, another for
/// <c>_deferred/signal-map/</c>). On top of schema v1 it holds the migration invariants: every draft is <c>migrated-draft</c> (or
/// <c>helios-draft</c>), never anything else, a migrated rule names the legacy rules it came from, and every closure group closes in
/// <c>Confirm</c> mode (design 12.1: an inferred group is Confirm until a reviewer marks it reviewed). Errors only: warnings (for
/// example "a migrated draft without citations", which every migrated draft is) are not failures at the load stage.
/// </summary>
public static class DraftValidation
{
    /// <summary>The folder (relative to the drafts root) whose files are signal maps; everything else is a rule.</summary>
    public const string SignalMapFolder = "signal-map/";

    /// <summary>The folder (relative to the drafts root) of the draft catalog (task 203).</summary>
    public const string CatalogFolder = "catalog/";

    /// <summary>Every error in the drafts, as <c>path#pointer [code] message</c>, in path order. Empty when every draft validates.</summary>
    /// <param name="drafts">Draft path (relative to the drafts root, <c>/</c>-separated) to JSON text.</param>
    public static IReadOnlyList<string> Errors(IEnumerable<KeyValuePair<string, string>> drafts) =>
        Errors(drafts, json => RuleJson.TryParse(json, out var document, out _) ? document : null);

    /// <summary>As <see cref="Errors(IEnumerable{KeyValuePair{string, string}})"/>, with the model parser given (a seam for tests).</summary>
    /// <param name="drafts">Draft path to JSON text.</param>
    /// <param name="parse">Parses a rule the validator accepted; null means it does not parse (an error).</param>
    public static IReadOnlyList<string> Errors(IEnumerable<KeyValuePair<string, string>> drafts, Func<string, RuleDocument?> parse)
    {
        var errors = new List<string>();
        var ordered = drafts.OrderBy(d => d.Key, StringComparer.Ordinal).ToArray();

        CatalogSet? catalog = null;
        var catalogFiles = ordered.Where(d => IsCatalog(d.Key)).ToArray();
        if (catalogFiles.Length > 0)
        {
            var loaded = CatalogSet.Load(catalogFiles.Select(f => new CatalogSource(f.Key, f.Value)));
            errors.AddRange(loaded.Errors.Select(e => e.ToString()));
            catalog = loaded.Value;
            if (catalog is not null)
            {
                errors.AddRange(ContentReleaseValidator.CheckCatalog(catalog, CatalogFolder).Errors.Select(e => e.ToString()));
            }
        }

        var calendars = catalog is null ? null : OfficeTaxonomy.Calendars.Values.ToArray();
        var maps = new Dictionary<string, List<KeyValuePair<string, SignalMapDocument>>>(StringComparer.Ordinal);
        foreach (var (path, json) in ordered)
        {
            if (IsCatalog(path))
            {
                continue;
            }

            if (IsSignalMap(path))
            {
                var loaded = SignalMapLoader.Load(json, path);
                errors.AddRange(loaded.Errors.Select(e => e.ToString()));
                if (loaded.Value is { } map)
                {
                    if (!IsDraft(map.Assurance))
                    {
                        errors.Add(path + "#/assurance [migration] a migrated signal map must be migrated-draft or helios-draft");
                    }

                    var tree = path[..path.IndexOf(SignalMapFolder, StringComparison.Ordinal)];
                    if (!maps.TryGetValue(tree, out var list))
                    {
                        maps[tree] = list = [];
                    }

                    list.Add(KeyValuePair.Create(path, map));
                }

                continue;
            }

            var report = RuleValidator.Validate(json, new RuleValidationContext { Source = path, Catalog = catalog, CalendarIds = calendars });
            errors.AddRange(report.Errors.Select(e => e.ToString()));
            if (report.HasErrors)
            {
                continue;
            }

            // Fail closed: a draft the validator accepts but the model cannot parse is never written unchecked.
            if (parse(json) is not { } rule)
            {
                errors.Add(path + "# [migration] the draft passed the validator but does not parse as a rule, so the migration invariants cannot be checked");
                continue;
            }

            if (!IsDraft(rule.Assurance))
            {
                errors.Add(path + "#/assurance [migration] a migrated rule must be migrated-draft or helios-draft");
            }

            if (rule.Assurance == ContentAssurance.MigratedDraft && (rule.MigratedFrom is null || rule.MigratedFrom.Count == 0))
            {
                errors.Add(path + "#/migratedFrom [migration] a migrated rule names the legacy rules it came from");
            }

            var groups = rule.ClosureGroups ?? [];
            for (var i = 0; i < groups.Count; i++)
            {
                if (groups[i].CloseGate != ContentGate.Confirm)
                {
                    errors.Add(path + "#/closureGroups/" + i + "/closeGate [migration] a migrated closure group closes in Confirm mode until reviewed");
                }
            }
        }

        if (catalog is not null)
        {
            foreach (var tree in maps.Keys.Order(StringComparer.Ordinal))
            {
                errors.AddRange(ContentReleaseValidator.CheckSignalMaps(catalog, maps[tree]).Errors.Select(e => e.ToString()));
            }
        }

        return errors;
    }

    private static bool IsCatalog(string path) => path.StartsWith(CatalogFolder, StringComparison.Ordinal);

    private static bool IsSignalMap(string path) =>
        path.StartsWith(SignalMapFolder, StringComparison.Ordinal) || path.Contains("/" + SignalMapFolder, StringComparison.Ordinal);

    private static bool IsDraft(ContentAssurance assurance) => assurance is ContentAssurance.MigratedDraft or ContentAssurance.HeliosDraft;
}
