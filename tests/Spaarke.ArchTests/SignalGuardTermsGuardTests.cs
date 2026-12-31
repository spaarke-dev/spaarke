using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 041: in <c>src/server</c> the Don't Monitor flag is read by one file,
/// <c>SignalGuardTerms.cs</c>, and that file's terms are used by the Signal compiler, evaluator and probe only.
/// </summary>
/// <remarks>
/// <para><b>What is enforced</b> (source scan, comments removed): the column's name and the two shared constants for it occur only in
/// the files of <see cref="NamesTheFlag"/>; <c>SignalGuardTerms</c> is named only in <see cref="UsesTheTerms"/>. Each allowed file
/// must still hold its reference, so a rename cannot leave the guard matching nothing.</para>
/// <para>That every evaluated query carries the terms is <see cref="PredicateCompilerCallerGuardTests"/>: one compiler, one run object,
/// one reader of the compiled query.</para>
/// </remarks>
public class SignalGuardTermsGuardTests
{
    private const string Signals = "src/server/api/Sprk.Bff.Api/Services/Signals/";

    private static readonly Regex Flag = new(@"MonitoringFlag(Column|Only)\b|sprk_dontmonitor", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Terms = new(@"\bSignalGuardTerms\b", RegexOptions.Compiled);

    /// <summary>The declaration, the write refusals, and the one reader.</summary>
    private static readonly string[] NamesTheFlag =
    [
        "src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordTableRules.cs",
        Signals + "SignalGuardTerms.cs",
        "src/server/shared/Spaarke.Dataverse/Invariants/RecordColumnSets.cs",
    ];

    private static readonly string[] UsesTheTerms =
    [
        Signals + "PredicateCompiler.cs",
        Signals + "SignalEvaluationRun.cs",
        Signals + "SignalEvaluator.cs",
        Signals + "SignalGuardTerms.cs",
    ];

    [Fact(DisplayName = "Onboarding 041: only the allowed files name the Don't Monitor flag, and only the Signal evaluation uses its terms")]
    public void OnlyTheAllowedFilesNameTheFlagOrUseTheTerms()
    {
        var files = SourceScan.ServerSourceFiles()
            .Select(f => (Path: SourceScan.Relative(f).Replace('\\', '/'), Text: SourceScan.ReadText(f)))
            .ToArray();

        Assert.Equal(NamesTheFlag.Order(StringComparer.Ordinal), FilesNaming(Flag, files));
        Assert.Equal(UsesTheTerms.Order(StringComparer.Ordinal), FilesNaming(Terms, files));
    }

    [Theory(DisplayName = "Onboarding 041: must fire on each way to name the flag")]
    [InlineData("var c = RecordColumnSets.MonitoringFlagColumn;")]
    [InlineData("foreach (var c in RecordColumnSets.MonitoringFlagOnly) { }")]
    [InlineData("var q = \"<condition attribute='sprk_dontmonitor' operator='null' />\";")]
    [InlineData("[JsonPropertyName(\"sprk_DontMonitor\")]")]
    public void TheFlagScanFires(string code) => Assert.Equal("a.cs", Assert.Single(FilesNaming(Flag, [("a.cs", code)])));

    [Fact(DisplayName = "Onboarding 041: must fire on a use of the terms")]
    public void TheTermsScanFires() =>
        Assert.Equal("a.cs", Assert.Single(FilesNaming(Terms, [("a.cs", "filter.Add(SignalGuardTerms.For(table, ids));")])));

    [Theory(DisplayName = "Onboarding 041: must not fire on a comment or another name")]
    [InlineData("// RecordColumnSets.MonitoringFlagColumn, sprk_dontmonitor, SignalGuardTerms")]
    [InlineData("/// <see cref=\"SignalGuardTerms\"/>")]
    [InlineData("var c = RecordColumnSets.MatterNumberColumn; var g = new SignalGuardTermsReport();")]
    public void NeitherScanFires(string code)
    {
        Assert.Empty(FilesNaming(Flag, [("a.cs", code)]));
        Assert.Empty(FilesNaming(Terms, [("a.cs", code)]));
    }

    private static string[] FilesNaming(Regex name, IEnumerable<(string Path, string Text)> files) =>
        files.Where(f => name.IsMatch(EventWriterOnlyColumnsRefusalOnlyGuardTests.CodeText(f.Text)))
            .Select(f => f.Path).Order(StringComparer.Ordinal).ToArray();
}
