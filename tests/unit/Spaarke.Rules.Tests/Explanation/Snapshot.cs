using Xunit;

namespace Spaarke.Rules.Tests.Explanation;

/// <summary>
/// Snapshot comparison for the explanation renderer. A snapshot is a text file next to the tests
/// (<c>Explanation/Snapshots/{name}.txt</c>, line feeds, one trailing line feed); reviewing a snapshot change is part of review.
/// </summary>
/// <remarks>
/// A missing or different snapshot FAILS the test. Nothing is ever written during a normal run. To bless a change, run the tests
/// once with the environment variable <c>SPAARKE_RULES_UPDATE_SNAPSHOTS=1</c>: each snapshot that differs is rewritten and the test
/// passes, and the diff is then read in the pull request like any other change.
/// </remarks>
internal static class Snapshot
{
    private const string UpdateVariable = "SPAARKE_RULES_UPDATE_SNAPSHOTS";

    private static readonly Lazy<string> Folder = new(FindFolder);

    internal static string PathOf(string name) => Path.Combine(Folder.Value, name + ".txt");

    internal static void Assert(string name, string actual)
    {
        var path = PathOf(name);
        var actualText = Normalize(actual);

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            if (!File.Exists(path) || Normalize(File.ReadAllText(path)) != actualText)
            {
                File.WriteAllText(path, actualText + "\n");
            }

            return;
        }

        Xunit.Assert.True(
            File.Exists(path),
            "Snapshot '" + name + "' is missing (" + path + "). Run the tests once with " + UpdateVariable + "=1, then review the new file.");
        var expected = Normalize(File.ReadAllText(path));
        Xunit.Assert.True(
            expected == actualText,
            "Snapshot '" + name + "' differs.\n--- expected (" + path + ")\n" + expected + "\n--- actual\n" + actualText
            + "\nIf the change is intended, run with " + UpdateVariable + "=1 and review the diff.");
    }

    /// <summary>The snapshot with the file's line endings made line feeds and the closing line feed removed.</summary>
    private static string Normalize(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n');

    private static string FindFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var project = Path.Combine(directory.FullName, "tests", "unit", "Spaarke.Rules.Tests", "Spaarke.Rules.Tests.csproj");
            if (File.Exists(project))
            {
                var folder = Path.Combine(directory.FullName, "tests", "unit", "Spaarke.Rules.Tests", "Explanation", "Snapshots");
                Directory.CreateDirectory(folder);
                return folder;
            }
        }

        throw new DirectoryNotFoundException("tests/unit/Spaarke.Rules.Tests was not found above " + AppContext.BaseDirectory);
    }
}
