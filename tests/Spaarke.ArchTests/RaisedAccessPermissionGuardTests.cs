using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// data-onboarding task 015 slice 4d-3 (uac-r2 pass 1): a raised Access Permission gives its value only for the row version that was
/// judged (<c>RaisedAccessPermission.For</c>). <c>ForChecks</c> gives it without one, for the checks' working row, so only the
/// registry may call it. A source scan of <c>src/server/**</c> code text.
/// </summary>
public sealed class RaisedAccessPermissionGuardTests
{
    private const string DeclaringFile = "src/server/shared/Spaarke.Dataverse/Invariants/RaisedAccessPermission.cs";
    private const string Registry = "src/server/shared/Spaarke.Dataverse/Invariants/RecordInvariantRegistry.cs";

    private static readonly Regex Use = new(@"\bForChecks\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static int UsesIn(string source) => Use.Matches(SourceScan.CodeText(source.Split('\n'))).Count;

    [Fact(DisplayName = "4d-3: only the registry reads a raised Access Permission without its row version")]
    public void OnlyTheRegistry_CallsForChecks()
    {
        var uses = SourceScan.ServerSourceFiles()
            .Select(file => (File: SourceScan.Relative(file).Replace('\\', '/'), Count: UsesIn(SourceScan.ReadText(file))))
            .Where(f => f.Count > 0)
            .OrderBy(f => f.File, StringComparer.Ordinal)
            .ToList();

        Assert.Equal([(DeclaringFile, 1), (Registry, 1)], uses);
    }

    [Fact(DisplayName = "4d-3 guard controls: a call and a method group are counted; comments and For are not")]
    public void Controls()
    {
        Assert.Equal(1, UsesIn("void M()\n{\n    row[c] = raised.ForChecks();\n}\n"));
        Assert.Equal(1, UsesIn("void M()\n{\n    Func<OptionSetValue> f = raised.ForChecks;\n}\n"));
        Assert.Equal(0, UsesIn("void M()\n{\n    // raised.ForChecks();\n    row[c] = raised.For(version);\n}\n"));
    }
}
