extern alias OnboardingJobHost;

using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Onboarding;
using Xunit;
using JobStagingPaths = OnboardingJobHost::Sprk.Onboarding.Job.Staging.StagingPaths;
using JobStagingReportName = OnboardingJobHost::Sprk.Onboarding.Job.Staging.StagingReportName;
using JobValidationOptions = OnboardingJobHost::Sprk.Onboarding.Job.Stages.Validate.ValidationOptions;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 tasks 036c and 034 (uac-r2 rulings 2026-12-08 (b) and 2026-12-28 U3): the BFF reads a batch's validation report
/// at a path it builds itself (<see cref="OnboardingStagedReportReader.PathOf"/>), because it cannot reference the onboarding job. This pins
/// that path to the job's own rule (<c>StagingPaths.ValidationReport</c>), so a change on either side fails here. And no server code reads
/// <c>validation-latest.json</c>, the job's note for people: the job names it in its path rule and writes it in one place.
/// </summary>
/// <remarks>
/// <para><b>Signal of the second rule.</b> A scan of the syntax tree of every server source file for the member <c>ValidationLatest</c> and
/// for a string that holds <c>validation-latest</c>. Allowed are the job's path rule, and the first use as an argument of
/// <c>PutReportAsync</c> in the report's writer.</para>
/// <para><b>Known limits.</b> A name built from parts, a report name taken from all values of the enum, and scripts are not seen.
/// Enforced by: these tests (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class OnboardingStagedReportPathTests
{
    private const string JobFolder = "src/server/services/Sprk.Onboarding.Job/";
    private const string PathRule = JobFolder + "Staging/StagingPaths.cs";
    private const string Writer = JobFolder + "Stages/Validate/ValidationReportWriter.cs";
    private const string LatestName = "validation-latest";
    private const string Reader = "src/server/api/Sprk.Bff.Api/Services/Onboarding/OnboardingStagedReportReader.cs";

    private static readonly string Hash = string.Concat(Enumerable.Repeat("0123456789abcdef", 4));

    [Fact(DisplayName = "Tasks 036c, 034: the BFF's validation report path is the job's")]
    public void TheBffsReportPath_IsTheJobs()
    {
        foreach (var batch in new[] { Guid.Parse("0036c000-0000-4000-8000-0000000000b1"), Guid.NewGuid() })
        {
            Assert.Equal(JobStagingPaths.ValidationReport(batch, Hash), OnboardingStagedReportReader.PathOf(batch, Hash));
            Assert.NotEqual(JobStagingPaths.Report(batch, JobStagingReportName.ValidationLatest), OnboardingStagedReportReader.PathOf(batch, Hash));
            Assert.Equal(JobStagingPaths.PairsFile(batch, Hash), OnboardingStagedReportReader.PairsPathOf(batch, Hash));
            Assert.Equal(JobStagingPaths.Report(batch, JobStagingReportName.ExtractRefusal), OnboardingStagedReportReader.ExtractRefusalPathOf(batch));
        }
    }

    [Fact(DisplayName = "Tasks 034, 042: the BFF has three reads of onboarding staging, by name, and no other code opens that store")]
    public void TheBff_HasThreeReadsOfStaging()
    {
        var reads = typeof(OnboardingStagedReportReader)
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsPrivate && typeof(Task).IsAssignableFrom(method.ReturnType)).Select(method => method.Name).Order(StringComparer.Ordinal);
        Assert.Equal(
            [nameof(OnboardingStagedReportReader.ReadExtractRefusalAsync), nameof(OnboardingStagedReportReader.ReadPairsAsync), nameof(OnboardingStagedReportReader.ReadVerifiedAsync)],
            reads);

        var text = SourceScan.ReadText(Path.Combine(SourceScan.RepoRoot, Reader.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Equal(["GetPropertiesAsync", "OpenReadAsync"], GatewayCalls(text));

        var openers = SourceScan.ServerSourceFiles()
            .Where(file => SourceScan.ReadText(file).Contains(nameof(OnboardingAdminOptions.StagingContainer), StringComparison.Ordinal))
            .Select(file => SourceScan.Relative(file).Replace('\\', '/'))
            .Where(file => file.StartsWith("src/server/api/", StringComparison.Ordinal) && file.Contains("/Onboarding/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        Assert.Equal(["src/server/api/Sprk.Bff.Api/Services/Onboarding/OnboardingAdminOptions.cs", Reader], openers);
    }

    [Fact(DisplayName = "Task 042 slice 4: only the route that shows a report reads the hash of one that blocks; no approval does")]
    public void TheNoteOnABlockedReport_IsReadForShowingOnly()
    {
        const string Runs = "src/server/shared/Spaarke.Dataverse/Onboarding/ImportBatchStageRuns.cs";
        const string Stage = JobFolder + "Stages/Validate/ValidateStage.cs";
        Assert.Equal([ReportService, Runs], NamedIn(nameof(ImportBatchStageRuns.ReadBlockedReportHashAsync)));
        Assert.Equal([Stage, Runs], NamedIn(nameof(ImportBatchStageRuns.NoteBlockedReportAsync)));
        Assert.Equal([Runs], NamedIn("blockedReport"));

        static IEnumerable<string> NamedIn(string name) => SourceScan.ServerSourceFiles()
            .Where(file => SourceScan.ReadText(file).Contains(name, StringComparison.Ordinal))
            .Select(file => SourceScan.Relative(file).Replace('\\', '/')).Order(StringComparer.Ordinal);
    }

    [Fact(DisplayName = "Task 034 slice 10 guard control (must fire): another call of the gateway is seen")]
    public void Control_AnotherGatewayCall_IsSeen() =>
        Assert.Equal(["ListAsync", "OpenReadAsync"], GatewayCalls("class C { void M() { _gateway.OpenReadAsync(a); _gateway!.ListAsync(b); } }"));

    /// <summary>The members of <c>_gateway</c> that a source calls, each once, in ordinal order.</summary>
    private static IEnumerable<string> GatewayCalls(string source) =>
        CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot().DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Where(access => access.Expression.ToString().TrimEnd('!') == "_gateway").Select(access => access.Name.Identifier.ValueText)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    [Theory(DisplayName = "Task 034: the job and the BFF take the same texts for a report hash")]
    [InlineData("", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdeF", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\n", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde\u0661", false)]
    [InlineData("../3456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", false)]
    public void AReportHash_IsTheSameToBoth(string text, bool expected)
    {
        Assert.Equal(expected, JobStagingPaths.IsValidSha256(text));
        Assert.Equal(expected, OnboardingStagedReportReader.IsReportHash(text));
    }

    [Fact(DisplayName = "Task 034: the job stores no report by default that the BFF does not read by default, and both have one upper bound")]
    public void TheSizeLimits_AreTheSame()
    {
        Assert.Equal(OnboardingAdminOptions.DefaultMaxReportBytes, JobValidationOptions.DefaultMaxReportBytes);
        Assert.Equal(OnboardingAdminOptions.MaxMaxReportBytes, JobValidationOptions.MaxMaxReportBytes);
    }

    [Fact(DisplayName = "Task 034: no server code reads validation-latest.json")]
    public void NoServerCode_ReadsTheNoteOnTheLastValidation()
    {
        var findings = SourceScan.ServerSourceFiles()
            .SelectMany(file => Findings(SourceScan.Relative(file).Replace('\\', '/'), SourceScan.ReadText(file))).ToList();

        Assert.True(findings.Count == 0,
            "validation-latest.json is a note for people; a decision reads the report that the batch's own hash names:\n" + string.Join("\n", findings));
    }

    [Fact(DisplayName = "Task 034 guard: the scan reads the path rule and the writer, and each names the note")]
    public void TheScan_SeesTheTwoAllowedPlaces()
    {
        foreach (var file in new[] { PathRule, Writer })
        {
            var path = Path.Combine(SourceScan.RepoRoot, file.Replace('/', Path.DirectorySeparatorChar));
            Assert.Contains(path, SourceScan.ServerSourceFiles());
            Assert.NotEmpty(Findings("Other.cs", SourceScan.ReadText(path)));
        }
    }

    [Theory(DisplayName = "Task 034 guard control (must fire): a read of the note, by each spelling and in each file")]
    [InlineData("Stage.cs", "await staging.GetReportAsync(batch, StagingReportName.ValidationLatest, ct);")]
    [InlineData("Stage.cs", "await staging.PutReportAsync(batch, StagingReportName.ValidationLatest, content, true, ct);")]
    [InlineData("Stage.cs", "var name = nameof(StagingReportName.ValidationLatest);")]
    [InlineData("Stage.cs", "var path = $\"{batch:D}/reports/validation-latest.json\";")]
    [InlineData("Stage.cs", "var path = \"reports/Validation-Latest.json\";")]
    [InlineData("Stage.cs", "var path = \"\"\"validation-latest\"\"\";")]
    [InlineData(Writer, "await staging.GetReportAsync(batch, StagingReportName.ValidationLatest, ct);")]
    [InlineData(Writer, "var name = StagingReportName.ValidationLatest;")]
    [InlineData(Writer, "var path = \"validation-latest\";")]
    public void Control_ANamedNote_IsFound(string file, string line) => Assert.Single(Findings(file, Source(line)));

    [Theory(DisplayName = "Task 034 guard control (must not fire): the path rule, the writer's write, a comment and other reports")]
    [InlineData(PathRule, "var name = report switch { StagingReportName.ValidationLatest => \"validation-latest\", _ => \"load\" };")]
    [InlineData(Writer, "await staging.PutReportAsync(batch, StagingReportName.ValidationLatest, content, true, ct);")]
    [InlineData("Stage.cs", "// StagingReportName.ValidationLatest is \"validation-latest.json\"")]
    [InlineData("Stage.cs", "await staging.GetReportAsync(batch, StagingReportName.MappingSummary, ct);")]
    [InlineData("Stage.cs", "var path = $\"{batch:D}/reports/validation-{hash}.json\";")]
    public void Control_AnotherUse_IsNotFound(string file, string line) => Assert.Empty(Findings(file, Source(line)));

    private const string ReportService = "src/server/api/Sprk.Bff.Api/Services/Onboarding/OnboardingReportService.cs";
    private const string RefusalWriter = JobFolder + "Stages/Extract/ExtractRefusalReport.cs";

    [Fact(DisplayName = "Task 042 slice 4: one class writes and removes the note on a refused extract, and one method of the BFF reads it, for a person")]
    public void TheNoteOnARefusedExtract_HasOneWriterAndOneReader()
    {
        var sources = SourceScan.ServerSourceFiles().ToDictionary(file => SourceScan.Relative(file).Replace('\\', '/'), SourceScan.ReadText);

        Assert.Empty(sources.Where(source => source.Key != Reader).SelectMany(source => RefusalFindings(source.Key, source.Value)));
        Assert.Equal(2, RefusalFindings(Reader, sources[Reader]).Count); // its name in the path, and in the log
        Assert.Equal([ReportService], sources.Where(source => source.Key != Reader
            && source.Value.Contains(nameof(OnboardingStagedReportReader.ReadExtractRefusalAsync) + "(batchId, ct)", StringComparison.Ordinal)).Select(source => source.Key));
        Assert.NotEmpty(RefusalFindings("Other.cs", sources[RefusalWriter]));
        Assert.NotEmpty(RefusalFindings("Other.cs", sources[PathRule].Replace("StagingReportName.", "StagingReportName. ", StringComparison.Ordinal)));
    }

    [Theory(DisplayName = "Task 042 slice 4 guard control (must fire): a read of the note, or a write elsewhere")]
    [InlineData("Stage.cs", "await staging.GetReportAsync(batch, StagingReportName.ExtractRefusal, ct);")]
    [InlineData("Stage.cs", "await staging.PutReportAsync(batch, StagingReportName.ExtractRefusal, content, true, ct);")]
    [InlineData("Stage.cs", "var path = $\"{batch:D}/reports/extract-refusal.json\";")]
    [InlineData("Stage.cs", "var path = \"extract-refusal\" + extension;")]
    [InlineData("Stage.cs", "var path = $\"{batch:D}/reports/extract-refusal{extension}\";")]
    [InlineData(RefusalWriter, "await staging.GetReportAsync(batch, StagingReportName.ExtractRefusal, ct);")]
    [InlineData(RefusalWriter, "var name = StagingReportName.ExtractRefusal;")]
    public void Control_AReadOfTheRefusal_IsFound(string file, string line) => Assert.Single(RefusalFindings(file, Source(line)));

    [Theory(DisplayName = "Task 042 slice 4 guard control (must not fire): the path rule, the writer's write and removal, a comment")]
    [InlineData(PathRule, "var name = report switch { StagingReportName.ExtractRefusal => \"extract-refusal\", _ => \"load\" };")]
    [InlineData(RefusalWriter, "await staging.PutReportAsync(batch, StagingReportName.ExtractRefusal, content, true, ct);")]
    [InlineData(RefusalWriter, "await staging.RemoveReportAsync(batch, StagingReportName.ExtractRefusal, ct);")]
    [InlineData("Stage.cs", "// StagingReportName.ExtractRefusal is \"extract-refusal.json\"")]
    [InlineData("Endpoints.cs", "group.MapGet(\"/batches/{batchId:guid}/extract-refusal\", GetExtractRefusalAsync);")]
    public void Control_TheRefusalsOwnUses_AreNotFound(string file, string line) => Assert.Empty(RefusalFindings(file, Source(line)));

    private static List<string> RefusalFindings(string file, string source) =>
        Findings(file, source, nameof(JobStagingReportName.ExtractRefusal), NamesTheRefusal, RefusalWriter);

    private static string Source(string line) => $"class C {{ async Task M() {{\n{line}\n}} }}";

    /// <summary>The findings in one source file: each "file:line".</summary>
    private static List<string> Findings(string file, string source) =>
        Findings(file, source, nameof(JobStagingReportName.ValidationLatest), text => text.Contains(LatestName, StringComparison.OrdinalIgnoreCase), Writer);

    /// <summary>The note's name by itself, in its folder or with its extension; the route that shows it ends with the same word.</summary>
    private static bool NamesTheRefusal(string text) =>
        text.Equals("extract-refusal", StringComparison.OrdinalIgnoreCase) || text.Contains("reports/extract-refusal", StringComparison.OrdinalIgnoreCase)
        || text.Contains("extract-refusal.json", StringComparison.OrdinalIgnoreCase);

    private static List<string> Findings(string file, string source, string member, Func<string, bool> isNamed, string writer) => file == PathRule ? [] :
        [.. CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot().DescendantTokens()
            .Where(token => token.IsKind(SyntaxKind.IdentifierToken)
                ? token.ValueText == member && !(file == writer && IsWritten(token))
                : isNamed(token.ValueText))
            .Select(token => $"{file}:{token.GetLocation().GetLineSpan().StartLinePosition.Line + 1}")];

    private static bool IsWritten(SyntaxToken name) =>
        name.Parent?.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault()?.Expression
            is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "PutReportAsync" or "RemoveReportAsync" };
}
