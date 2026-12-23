using System.Text.Json;
using Spaarke.Rules.Evaluation;

namespace Docketing.Benchmarks;

/// <summary>The real content the benchmark runs on: the task 213 full-draft release bundle (task 203's migrated rules plus curated rules) and the task 011 golden fact fixtures.</summary>
internal static class RepoContent
{
    internal const string ReleaseFolder = "2027.Q1-full-draft2";

    private static readonly Lazy<string> RootPath = new(FindRoot);

    internal static string Root => RootPath.Value;

    internal static string ResultsFolder => Path.Combine(Root, "tests", "perf", "docketing", "Benchmarks", "results");

    internal static string BundlePath => Path.Combine(Root, "content", "docketing", "releases", ReleaseFolder, "bundle.json");

    internal static byte[] BundleBytes() => File.ReadAllBytes(BundlePath);

    /// <summary>The golden fact fixtures as snapshots, read by the engine's one document reader (the reader the BFF resolver uses).</summary>
    internal static IReadOnlyList<(string Name, FactSnapshot Facts)> GoldenFacts()
    {
        var folder = Path.Combine(Root, "content", "docketing", "golden", "facts");
        var result = new List<(string, FactSnapshot)>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            result.Add((Path.GetFileNameWithoutExtension(path), IpFactDocument.Read(document.RootElement).Facts));
        }

        return result;
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "content", "docketing", "releases", ReleaseFolder, "bundle.json")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (content/docketing/releases/" + ReleaseFolder + ") was not found above " + AppContext.BaseDirectory);
    }
}
