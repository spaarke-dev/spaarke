using System.Text.Json;
using System.Text.Json.Nodes;

namespace Spaarke.Rules.Tests.Model;

/// <summary>
/// Finds the task 001 schema and its examples (content/docketing/schema) from the test output folder. Tests read files; the core
/// under test never does.
/// </summary>
internal static class RuleTestContent
{
    private static readonly Lazy<string> SchemaFolder = new(FindSchemaFolder);

    internal static string SchemaPath(string fileName) => Path.Combine(SchemaFolder.Value, fileName);

    internal static string ExamplePath(string fileName) => Path.Combine(SchemaFolder.Value, "examples", fileName);

    internal static string ReadExample(string fileName) => File.ReadAllText(ExamplePath(fileName));

    /// <summary>An example as a mutable JSON tree, for tests that change one thing and expect one result.</summary>
    internal static JsonNode LoadNode(string fileName) => JsonNode.Parse(ReadExample(fileName))!;

    /// <summary>Compact JSON text of a tree.</summary>
    internal static string Text(JsonNode node) => node.ToJsonString();

    /// <summary>The rule examples the manifest marks valid, or invalid, by file name.</summary>
    internal static IReadOnlyList<string> RuleExamples(string expect)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(ExamplePath("manifest.json")));
        return manifest.RootElement.GetProperty("examples").EnumerateArray()
            .Where(e => e.GetProperty("schema").GetString() == "rule" && e.GetProperty("expect").GetString() == expect)
            .Select(e => e.GetProperty("file").GetString()!)
            .ToList();
    }

    /// <summary>xUnit theory rows (one file name each) for the valid rule examples.</summary>
    public static IEnumerable<object[]> ValidRuleExampleRows() => RuleExamples("valid").Select(f => new object[] { f });

    private static string FindSchemaFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "content", "docketing", "schema");
            if (File.Exists(Path.Combine(candidate, "rule.schema.json")))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("content/docketing/schema was not found above " + AppContext.BaseDirectory);
    }
}
