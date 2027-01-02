using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
/// <para>The Signal writer's connection asks for the run's proof before every write it sends (<see cref="WritesWithoutTheProof"/>). A write is
/// a create, update, delete, associate or disassociate call, or an execute call in a method that names no request or one that is not a read
/// (<see cref="ReadRequests"/>).</para>
/// </remarks>
public class SignalGuardTermsGuardTests
{
    private const string Signals = "src/server/api/Sprk.Bff.Api/Services/Signals/";

    private static readonly Regex Flag = new(@"MonitoringFlag(Column|Only)\b|sprk_dontmonitor", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Terms = new(@"\bSignalGuardTerms\b", RegexOptions.Compiled);

    /// <summary>The declaration, the write refusals, field mapping's list of source columns it never reads past the caller, the one
    /// reader of the Signal evaluation, the service that sets and clears the flag, the provisioning step that reads its profiles, and the bulk writer with its helper, which creates rows with
    /// it (<see cref="BulkRecordWriterSendGuardTests"/> holds where).</summary>
    private static readonly string[] NamesTheFlag =
    [
        "src/server/api/Sprk.Bff.Api/Services/Monitoring/DontMonitorService.cs",
        "src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordTableRules.cs",
        Signals + "SignalGuardTerms.cs",
        "src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/SecureRecordSetup/MonitoringFlagProfilesSetup.cs",
        "src/server/shared/Spaarke.Dataverse/Bulk/BulkRecordWriter.cs",
        "src/server/shared/Spaarke.Dataverse/Bulk/DontMonitorStamp.cs",
        "src/server/shared/Spaarke.Dataverse/FieldMapping/AccessModelSourceColumns.cs",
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

    [Fact(DisplayName = "Onboarding 043: no source of the external SPA and no external grid configuration names the Don't Monitor flag")]
    public void NothingOfTheExternalSpaNamesTheFlag()
    {
        // The server side (the external projection, its allow-list, the invoice services) is part of the scan above. A comment counts here.
        var files = Directory.EnumerateFiles(Path.Combine(SourceScan.RepoRoot, "src", "client", "external-spa", "src"), "*", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(SourceScan.RepoRoot, "config"), "external-*.json"))
            .Select(f => (Path: SourceScan.Relative(f).Replace('\\', '/'), Text: File.ReadAllText(f)))
            .ToArray();

        Assert.Contains(files, f => f.Path == "src/client/external-spa/src/components/record/sections/InvoicesSection.tsx");
        Assert.Contains(files, f => f.Path == "config/external-record-invoices.gridconfiguration.json");
        Assert.Empty(files.Where(f => Flag.IsMatch(f.Text)).Select(f => f.Path));
    }

    [Theory(DisplayName = "Onboarding 043: must fire on the flag in a column list or a grid configuration; must not fire on another column")]
    [InlineData("const INVOICE_COLUMNS = ['sprk_invoiceid', 'sprk_dontmonitor'];", true)]
    [InlineData("{ \"fetchXml\": \"<attribute name='sprk_DontMonitor'/>\" }", true)]
    [InlineData("const INVOICE_COLUMNS = ['sprk_invoiceid', 'sprk_invoicedate'];", false)]
    public void TheExternalScanFires(string text, bool fires) => Assert.Equal(fires, Flag.IsMatch(text));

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

    private const string WriterConnection = Signals + "OntologyWriterDataverseClient.cs";

    private static readonly Regex WriteCall = new(@"^(Create|Update|Upsert|Delete|Associate|Disassociate)(Async)?$", RegexOptions.Compiled);
    private static readonly string[] ReadRequests = ["WhoAmIRequest", "RetrieveRequest"];

    [Fact(DisplayName = "Onboarding 041: every write of the Signal writer's connection asks for the run's proof first")]
    public void EveryWriteOfTheWritersConnectionAsksForTheProof()
    {
        var source = SourceScan.ReadText(SourceScan.ServerSourceFiles().Single(f => SourceScan.Relative(f).Replace('\\', '/') == WriterConnection));

        Assert.Empty(WritesWithoutTheProof(source));
        // Without the calls to the proof the scan finds each write, so it recognises them all.
        Assert.Equal(
            new[] { "AssignAsync", "CreateAsync", "ExecuteTransactionAsync", "UpdateAsync", "UpdateIfRowVersionMatchesAsync" },
            WritesWithoutTheProof(source.Replace("SignalEvaluationRun.BeforeWriteAsync", "Other.Call", StringComparison.Ordinal)));
    }

    [Theory(DisplayName = "Onboarding 041: must fire on a write without the proof before it")]
    [InlineData("public Task A() => S().DeleteAsync(\"t\", id, ct);")]
    [InlineData("public Task A() => S().ExecuteAsync(new UpsertRequest(), ct);")]
    [InlineData("public Task A(OrganizationRequest r) => S().ExecuteAsync(r, ct);")]
    [InlineData("public async Task A() { await S().UpdateAsync(e, ct); await SignalEvaluationRun.BeforeWriteAsync(ct); }")]
    [InlineData("public async Task A() { _ = SignalEvaluationRun.BeforeWriteAsync(ct); await S().UpdateAsync(e, ct); }")]
    [InlineData("public async Task A() { if (x) { await SignalEvaluationRun.BeforeWriteAsync(ct); } await S().UpdateAsync(e, ct); }")]
    [InlineData("public async Task A() { /* await SignalEvaluationRun.BeforeWriteAsync(ct); */ await S().CreateAsync(e, ct); }")]
    public void TheWriteScanFires(string method) => Assert.Equal("A", Assert.Single(WritesWithoutTheProof($"class C {{ {method} }}")));

    [Theory(DisplayName = "Onboarding 041: must not fire on a read, or on a write with the proof before it")]
    [InlineData("public Task A() => S().RetrieveMultipleAsync(q, ct);")]
    [InlineData("public async Task A() { var r = new RetrieveRequest(); await S().ExecuteAsync(r, ct); }")]
    [InlineData("public async Task A() { await SignalEvaluationRun.BeforeWriteAsync(ct).ConfigureAwait(false); await S().UpdateAsync(e, ct); }")]
    [InlineData("static ServiceClient A() { var c = OntologyWriterCredentialFactory.Create(configuration); return Build(c); }")]
    public void TheWriteScanDoesNotFire(string method) => Assert.Empty(WritesWithoutTheProof($"class C {{ {method} }}"));

    /// <summary>The methods that send a write with no awaited proof as an earlier statement of their own body.</summary>
    private static string[] WritesWithoutTheProof(string source) =>
        CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(method =>
            {
                var requests = method.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
                    .Select(c => c.Type.ToString().Split('.')[^1]).Where(t => t.EndsWith("Request", StringComparison.Ordinal)).ToArray();
                var readsOnly = requests.Length > 0 && requests.All(ReadRequests.Contains);
                var write = method.DescendantNodes().OfType<InvocationExpressionSyntax>().FirstOrDefault(call =>
                    call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name }
                    && call.Expression.ToString() != "OntologyWriterCredentialFactory.Create" // builds the connection, sends nothing
                    && (WriteCall.IsMatch(name) || (name is "Execute" or "ExecuteAsync" && !readsOnly)));
                return write is not null && method.Body?.Statements.Any(s =>
                    s.Span.End <= write.SpanStart
                    && s is ExpressionStatementSyntax { Expression: AwaitExpressionSyntax awaited }
                    && awaited.Expression.ToString().StartsWith("SignalEvaluationRun.BeforeWriteAsync(", StringComparison.Ordinal)) != true;
            })
            .Select(method => method.Identifier.ValueText).Order(StringComparer.Ordinal).ToArray();

    private static string[] FilesNaming(Regex name, IEnumerable<(string Path, string Text)> files) =>
        files.Where(f => name.IsMatch(EventWriterOnlyColumnsRefusalOnlyGuardTests.CodeText(f.Text)))
            .Select(f => f.Path).Order(StringComparer.Ordinal).ToArray();
}
