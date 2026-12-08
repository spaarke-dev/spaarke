using System.Text.RegularExpressions;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Cli;

/// <summary>One rule file of the tree: where it is, its text, and its document when it parsed.</summary>
/// <param name="Source">The path relative to the content folder, with <c>/</c> separators.</param>
/// <param name="Json">The file text.</param>
/// <param name="Document">The parsed rule, or null when the file does not parse.</param>
/// <param name="ParseError">Why the file does not parse, or null when it does.</param>
internal sealed record RuleFile(string Source, string Json, RuleDocument? Document, RuleModelException? ParseError);

/// <summary>
/// The content folder read into the core's typed models (this is where the file I/O of the content tools lives; the core reads no
/// file, NFR-01). Layout (README "Folder map"): <c>catalog/*.json</c>, <c>signal-map/*.json</c>, <c>parameters/*.json</c>,
/// <c>calendars/**.json</c> and <c>rules/{JUR}/{AREA}/*.json</c>. Everything else (<c>schema</c>, <c>drafts</c>, <c>migration</c>,
/// <c>golden</c>, <c>releases</c>) is not release content and is not read here. A folder that does not exist is empty. Every
/// problem found while loading is in <see cref="Findings"/>; a file that does not load is left out of the typed parts, so checks
/// that need it are skipped and the load finding is what fails the run.
/// </summary>
internal sealed partial class ContentTree
{
    private ContentTree(string root)
    {
        Root = root;
    }

    /// <summary>The content folder.</summary>
    public string Root { get; }

    /// <summary>Every finding of the load, in the order found.</summary>
    public List<CliFinding> Findings { get; } = [];

    /// <summary>The catalogs, or null when none loaded.</summary>
    public CatalogSet? Catalog { get; private set; }

    /// <summary>The names of the catalog files, in the order of <see cref="CatalogSet.Documents"/>.</summary>
    public IReadOnlyList<string> CatalogNames { get; private set; } = [];

    /// <summary>The calendars, or null when none loaded.</summary>
    public CalendarSet? Calendars { get; private set; }

    /// <summary>The parameter sets that loaded.</summary>
    public IReadOnlyList<ParametersDocument> Parameters { get; private set; } = [];

    /// <summary>The signal maps that loaded, keyed by file.</summary>
    public IReadOnlyList<KeyValuePair<string, SignalMapDocument>> SignalMaps { get; private set; } = [];

    /// <summary>Every rule file, in ordinal path order.</summary>
    public IReadOnlyList<RuleFile> Rules { get; private set; } = [];

    /// <summary>The relative path of a file under <paramref name="root"/>, with <c>/</c> separators.</summary>
    public static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    /// <summary>
    /// The default content folder: <c>content/docketing</c> under the repository root, found by walking up from the current folder
    /// (then from the tool) to <c>Spaarke.sln</c>. Null when there is none.
    /// </summary>
    public static string? FindDefaultRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Spaarke.sln")))
                {
                    var candidate = Path.Combine(directory.FullName, "content", "docketing");
                    return Directory.Exists(candidate) ? candidate : null;
                }
            }
        }

        return null;
    }

    /// <summary>Reads the whole tree under <paramref name="root"/> (which must exist).</summary>
    public static ContentTree Load(string root)
    {
        var tree = new ContentTree(Path.GetFullPath(root));
        tree.LoadCalendars();
        tree.LoadCatalogs();
        tree.LoadParameters();
        tree.LoadSignalMaps();
        tree.LoadRules();
        return tree;
    }

    private IReadOnlyList<(string Source, string Path)> Files(string folder, SearchOption option)
    {
        var directory = Path.Combine(Root, folder);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return Directory.EnumerateFiles(directory, "*.json", option)
            .Select(path => (Source: Relative(Root, path), Path: path))
            .OrderBy(file => file.Source, StringComparer.Ordinal)
            .ToList();
    }

    private void LoadCalendars()
    {
        var files = Files("calendars", SearchOption.AllDirectories);
        if (files.Count == 0)
        {
            return;
        }

        var result = CalendarSet.Load(files.Select(file => new CatalogSource(file.Source, File.ReadAllText(file.Path))));
        Findings.AddRange(result.Diagnostics.Select(CliFinding.From));
        Calendars = result.Value;
    }

    private void LoadCatalogs()
    {
        var files = Files("catalog", SearchOption.TopDirectoryOnly);
        if (!files.Any(file => string.Equals(Path.GetFileName(file.Path), "GENERIC.json", StringComparison.Ordinal)))
        {
            Findings.Add(CliFinding.Layout("LAYOUT-CATALOG-GENERIC", "catalog/GENERIC.json", "The shared catalog catalog/GENERIC.json is missing."));
        }

        if (files.Count == 0)
        {
            return;
        }

        var result = CatalogSet.Load(files.Select(file => new CatalogSource(file.Source, File.ReadAllText(file.Path))));
        Findings.AddRange(result.Diagnostics.Select(CliFinding.From));
        Catalog = result.Value;
        CatalogNames = files.Select(file => file.Source).ToList();

        // catalog/{catalogId}.json: the file name is the catalog id (README), so no two content tasks name one file differently.
        if (Catalog is not null)
        {
            for (var i = 0; i < Catalog.Documents.Count && i < files.Count; i++)
            {
                var stem = Path.GetFileNameWithoutExtension(files[i].Path);
                if (!string.Equals(stem, Catalog.Documents[i].CatalogId, StringComparison.Ordinal))
                {
                    Findings.Add(CliFinding.Layout(
                        "LAYOUT-CATALOG-NAME",
                        files[i].Source,
                        "The file is named '" + stem + "' but its catalogId is '" + Catalog.Documents[i].CatalogId + "': a catalog file is catalog/{catalogId}.json."));
                }
            }
        }
    }

    private void LoadParameters()
    {
        var loaded = new List<ParametersDocument>();
        foreach (var (source, path) in Files("parameters", SearchOption.TopDirectoryOnly))
        {
            var result = ParametersLoader.Load(File.ReadAllText(path), source);
            Findings.AddRange(result.Diagnostics.Select(CliFinding.From));
            if (result.Value is not null)
            {
                loaded.Add(result.Value);
            }
        }

        Parameters = loaded;
    }

    private void LoadSignalMaps()
    {
        var loaded = new List<KeyValuePair<string, SignalMapDocument>>();
        foreach (var (source, path) in Files("signal-map", SearchOption.TopDirectoryOnly))
        {
            var stem = Path.GetFileNameWithoutExtension(path);
            if (!SignalMapFileName().IsMatch(stem))
            {
                Findings.Add(CliFinding.Layout("LAYOUT-SIGNALMAP-NAME", source, "A signal-map file is signal-map/{JUR}-{AREA}.json (upper-case, hyphenated); '" + stem + "' is not."));
            }

            var result = SignalMapLoader.Load(File.ReadAllText(path), source);
            Findings.AddRange(result.Diagnostics.Select(CliFinding.From));
            if (result.Value is not null)
            {
                loaded.Add(new KeyValuePair<string, SignalMapDocument>(source, result.Value));
            }
        }

        SignalMaps = loaded;
    }

    private void LoadRules()
    {
        var loaded = new List<RuleFile>();
        foreach (var (source, path) in Files("rules", SearchOption.AllDirectories))
        {
            // rules/{JUR}/{AREA}/{file}.json: exactly four segments.
            if (source.Split('/').Length != 4)
            {
                Findings.Add(CliFinding.Layout("LAYOUT-RULE-PATH", source, "A rule file is rules/{JUR}/{AREA}/{file}.json."));
            }

            var json = File.ReadAllText(path);
            loaded.Add(RuleJson.TryParse(json, out var document, out var error)
                ? new RuleFile(source, json, document, null)
                : new RuleFile(source, json, null, error));
        }

        Rules = loaded;
    }

    [GeneratedRegex("^[A-Z][A-Z0-9]*(-[A-Z0-9]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex SignalMapFileName();
}
