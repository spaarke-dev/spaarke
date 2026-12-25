using System.Text.Json.Nodes;

namespace Spaarke.Rules.Tests.Model;

/// <summary>
/// Reads the task-001 schema examples (<c>content/docketing/schema/examples</c>) for the catalog, signal-map and parameter tests, and
/// edits a copy of one in memory. The core never reads files (NFR-01); the test does, and hands the text over.
/// </summary>
internal static class CatalogExampleFiles
{
    private static readonly string ExamplesDirectory = FindExamplesDirectory();

    internal static string Read(string fileName) => File.ReadAllText(Path.Combine(ExamplesDirectory, fileName));

    /// <summary>File names of the examples of one kind, ordinal order: <c>catalog.valid.*</c>, <c>signal-map.invalid.*</c>, and so on.</summary>
    internal static IReadOnlyList<string> Names(string kind, string validity) =>
        Directory.GetFiles(ExamplesDirectory, kind + "." + validity + ".*.json")
            .Select(Path.GetFileName)
            .Select(n => n!)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>Parses <paramref name="json"/>, lets <paramref name="edit"/> change it, and returns the edited text.</summary>
    internal static string Edit(string json, Action<JsonObject> edit)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        edit(node);
        return node.ToJsonString();
    }

    private static string FindExamplesDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "content", "docketing", "schema", "examples");
            if (File.Exists(Path.Combine(candidate, "manifest.json")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("content/docketing/schema/examples/manifest.json was not found above " + AppContext.BaseDirectory);
    }
}
