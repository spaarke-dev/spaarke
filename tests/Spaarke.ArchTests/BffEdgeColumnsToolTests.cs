using System.Text.Json;
using BffEdgeColumns;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Guards tools/BffEdgeColumns — the tool scripts/Deploy-BffApi.ps1 runs on the publish folder to learn which Dataverse
/// columns the BFF build selects for its record-family edges, before it checks the target environment has them.
/// </summary>
/// <remarks>
/// The rule the deploy enforces: an edge present in the build => its column is live on the target. The list is read from the
/// build itself (<c>RecordFamilyEdges.All</c> in the DLL), never from a committed copy. These tests prove the tool reads that
/// list faithfully: its output for the freshly built BFF equals <c>RecordFamilyEdges.All</c> projected to (table, column),
/// and it FAILS, with a non-zero exit and nothing on stdout, whenever it cannot read a list (the deploy then stops).
/// The tool's source is compiled into this project (csproj <c>Compile Include</c>), so it is the code the deploy runs.
/// Pester covers the probe itself: tests/scripts/Test-BffEdgeColumns.Tests.ps1.
/// </remarks>
public sealed class BffEdgeColumnsToolTests : IDisposable
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), "bff-edge-columns-tests-" + Guid.NewGuid().ToString("N"));

    public BffEdgeColumnsToolTests() => Directory.CreateDirectory(_work);

    public void Dispose()
    {
        // A DLL the tool loaded stays locked until this process ends, so the cleanup is best effort (a few KB in %TEMP%).
        try { Directory.Delete(_work, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static (int Exit, string Out, string Err) RunTool(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = EdgeColumnsCli.Run(args, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    /// <summary>The columns the family reader selects, straight from the registry this test project can see:
    /// every edge's lookup, plus the pair id and type columns of a Pair edge's child table.</summary>
    private static List<string> ExpectedFromRegistry()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in RecordFamilyEdges.All)
        {
            set.Add($"{e.ChildTable}.{e.LookupColumn}");
            if (e.EdgeKind == RecordFamilyEdges.EdgeKind.Pair)
            {
                set.Add($"{e.ChildTable}.{RecordFamilyEdges.PairIdColumn}");
                set.Add($"{e.ChildTable}.{RecordFamilyEdges.PairTypeColumn}");
            }
        }
        return set.OrderBy(s => s, StringComparer.Ordinal).ToList();
    }

    private static List<string> ParseTool(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("columns").EnumerateArray()
            .Select(c => $"{c.GetProperty("table").GetString()}.{c.GetProperty("column").GetString()}")
            .ToList();
    }

    private static string Differences(IReadOnlyCollection<string> expected, IReadOnlyCollection<string> actual)
    {
        var missing = expected.Except(actual, StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
        var extra = actual.Except(expected, StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
        return missing.Count == 0 && extra.Count == 0
            ? string.Empty
            : $"tool output is missing {missing.Count}: [{string.Join(", ", missing)}]; has {extra.Count} not in RecordFamilyEdges.All: [{string.Join(", ", extra)}]";
    }

    [Fact]
    public void ToolOutputForTheBuiltBffEqualsRecordFamilyEdgesAll()
    {
        // The test host's own folder holds the freshly built Sprk.Bff.Api.dll and its dependencies (the project reference).
        var outFile = Path.Combine(_work, "columns.json");
        var (exit, stdout, stderr) = RunTool(AppContext.BaseDirectory, "--out", outFile);

        Assert.True(exit == 0, $"BffEdgeColumns exited {exit} on the built BFF: {stderr}");
        var actual = ParseTool(File.ReadAllText(outFile));
        var expected = ExpectedFromRegistry();

        // Non-vacuous: the registry has many edges, and the pair type column must be in the output.
        Assert.True(expected.Count > 50, $"RecordFamilyEdges.All projected to only {expected.Count} columns; the comparison would prove nothing.");
        Assert.Contains($"sprk_project.{RecordFamilyEdges.PairTypeColumn}", expected);

        Assert.True(Differences(expected, actual).Length == 0, Differences(expected, actual));
        Assert.Equal(expected, actual);
        Assert.Equal(string.Empty, stdout);
    }

    [Fact]
    public void ToolWritesTheSameJsonToStdoutWithoutOut()
    {
        var (exit, stdout, stderr) = RunTool(AppContext.BaseDirectory);
        Assert.True(exit == 0, stderr);
        Assert.Equal(ExpectedFromRegistry(), ParseTool(stdout));
    }

    [Fact]
    public void ComparisonReportsAMissingAndAnExtraEntry()
    {
        // Must-fire control for the comparison above: a list with one entry removed, and one with one added, are reported.
        var expected = ExpectedFromRegistry();
        var withOneRemoved = expected.Skip(1).ToList();
        var withOneAdded = expected.Append("sprk_not_a_table.sprk_not_a_column").ToList();

        Assert.Contains(expected[0], Differences(expected, withOneRemoved));
        Assert.Contains("sprk_not_a_table.sprk_not_a_column", Differences(expected, withOneAdded));
        Assert.Equal(string.Empty, Differences(expected, expected));
    }

    [Fact]
    public void ToolFailsOnAFolderWithoutTheDll()
    {
        var empty = Path.Combine(_work, "empty");
        Directory.CreateDirectory(empty);

        var (exit, stdout, stderr) = RunTool(empty);

        Assert.Equal(EdgeColumnReader.ExitFolderOrDllMissing, exit);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("Sprk.Bff.Api.dll not found", stderr);
    }

    [Fact]
    public void ToolFailsOnAFolderThatDoesNotExist()
    {
        var (exit, stdout, stderr) = RunTool(Path.Combine(_work, "does-not-exist"));

        Assert.Equal(EdgeColumnReader.ExitFolderOrDllMissing, exit);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("not found", stderr);
    }

    [Fact]
    public void ToolFailsWhenTheDllHasNoRecordFamilyEdges()
    {
        // A real assembly under the BFF's file name that does not hold the type: the tool must not answer an empty list.
        var folder = Path.Combine(_work, "wrong-dll");
        Directory.CreateDirectory(folder);
        File.Copy(typeof(FactAttribute).Assembly.Location, Path.Combine(folder, EdgeColumnReader.AssemblyFileName));

        var (exit, stdout, stderr) = RunTool(folder);

        Assert.Equal(EdgeColumnReader.ExitTypeOrMemberMissing, exit);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("RecordFamilyEdges", stderr);
    }

    [Fact]
    public void ToolFailsOnAnUnreadableDll()
    {
        var folder = Path.Combine(_work, "garbage-dll");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, EdgeColumnReader.AssemblyFileName), "not an assembly");

        var (exit, stdout, _) = RunTool(folder);

        Assert.NotEqual(0, exit);
        Assert.Equal(string.Empty, stdout);
    }

    [Fact]
    public void ToolFailsWithoutAFolderArgument()
    {
        var (exit, stdout, stderr) = RunTool();

        Assert.Equal(EdgeColumnsCli.ExitUsage, exit);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("usage", stderr);
    }
}
