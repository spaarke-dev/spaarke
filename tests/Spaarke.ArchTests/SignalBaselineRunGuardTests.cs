using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 041: in <c>src/server</c> only <c>SignalBaseline.cs</c> starts a run of Signal evaluation that counts a batch
/// which has not ended, or a record although it is flagged. In any other run those rows would raise Signals. And only the write of a baseline
/// pass sets <c>SignalWriteRequest.Baselined</c>: any other Signal created that way would be closed before anyone saw it.
/// </summary>
/// <remarks>
/// <para><b>What is enforced</b> (syntax scan): a call of <c>BeginRunAsync</c> with anything but a cancellation token as its first argument, or
/// a use of the method that is not a call, occurs in that one file only. That file must still hold such a call, so a rename cannot leave the
/// guard matching nothing. That the pass names its own batch and record is tested in <c>SignalBaselineTests</c>.</para>
/// <para><c>Baselined</c> is set in an initializer (it is init-only). One of a named type other than the request is skipped; a <c>with</c> and
/// a <c>new()</c> do not say their type, so each method that has one is listed in <see cref="SetsBaselined"/>.</para>
/// </remarks>
public class SignalBaselineRunGuardTests
{
    private const string Baseline = "src/server/api/Sprk.Bff.Api/Services/Signals/SignalBaseline.cs";

    [Fact(DisplayName = "Onboarding 041: only SignalBaseline counts an open batch or a flagged record in a run")]
    public void OnlyTheBaselinePassCountsMore()
    {
        var files = SourceScan.ServerSourceFiles()
            .Select(f => (Path: SourceScan.Relative(f).Replace('\\', '/'), Text: SourceScan.ReadText(f)))
            .Where(f => f.Text.Contains("BeginRunAsync", StringComparison.Ordinal))
            .ToArray();

        Assert.True(files.Length > 1, "The plain runs of the job must be in the scan too.");
        Assert.Equal(new[] { Baseline }, files.Where(f => CountsMore(f.Text)).Select(f => f.Path));
    }

    [Theory(DisplayName = "Onboarding 041: must fire on each way to count more")]
    [InlineData("await _evaluator.BeginRunAsync(ct, alsoCounted: batchId);")]
    [InlineData("await _evaluator.BeginRunAsync(alsoCounted: batchId);")]
    [InlineData("await _evaluator.BeginRunAsync(ct, batchId).ConfigureAwait(false);")]
    [InlineData("await _evaluator?.BeginRunAsync(ct, batchId);")]
    [InlineData("await _evaluator.BeginRunAsync(ct, despiteFlag: (table, id));")]
    [InlineData("await BeginRunAsync(despiteFlag: record, ct: ct);")]
    [InlineData("var begin = _evaluator.BeginRunAsync;")]
    [InlineData("var begin = nameof(SignalEvaluator.BeginRunAsync);")]
    public void TheScanFires(string statement) => Assert.True(CountsMore($"class C {{ async Task M() {{ {statement} }} }}"));

    [Theory(DisplayName = "Onboarding 041: must not fire on a plain run, a comment or the declaration")]
    [InlineData("await _evaluator.BeginRunAsync(ct).ConfigureAwait(false);")]
    [InlineData("await _evaluator.BeginRunAsync();")]
    [InlineData("await _evaluator.BeginRunAsync(ct: ct);")]
    [InlineData("// _evaluator.BeginRunAsync(ct, alsoCounted: batchId)")]
    [InlineData("await _evaluator.BeginOtherRunAsync(ct, alsoCounted: batchId);")]
    [InlineData("Task<Run> BeginRunAsync(CancellationToken ct = default, Guid? alsoCounted = null) => _probe.BeginAsync(alsoCounted, ct);")]
    public void TheScanDoesNotFire(string statement) => Assert.False(CountsMore($"class C {{ async Task M() {{ {statement} }} }}"));

    /// <summary>The methods with an initializer that sets <c>Baselined</c> on what may be a write request.</summary>
    private static readonly string[] SetsBaselined =
    {
        Baseline + ":PassAsync", // the count of its own result
        "src/server/api/Sprk.Bff.Api/Services/Signals/SignalReevaluationJob.cs:BaselinePolicyAsync", // the write
    };

    [Fact(DisplayName = "Onboarding 041: only the baseline pass asks the writer for a Baselined Signal")]
    public void OnlyTheBaselinePassWritesBaselined()
    {
        var found = SourceScan.ServerSourceFiles()
            .Select(f => (Path: SourceScan.Relative(f).Replace('\\', '/'), Text: SourceScan.ReadText(f)))
            .Where(f => f.Text.Contains("Baselined", StringComparison.Ordinal))
            .SelectMany(f => MethodsThatSetBaselined(f.Text).Select(method => $"{f.Path}:{method}"))
            .Distinct().OrderBy(site => site, StringComparer.Ordinal);

        Assert.Equal(SetsBaselined, found);
    }

    [Theory(DisplayName = "Onboarding 041: must fire on each way to ask for a Baselined Signal")]
    [InlineData("await _writer.WriteAsync(BuildRequest(policy, spec, hit, 1) with { Baselined = true }, ct);")]
    [InlineData("var r = request with { Episode = 2, Baselined = isOld };")]
    [InlineData("var r = new SignalWriteRequest(a, b) { Baselined = true };")]
    [InlineData("var r = new Signals.SignalWriteRequest(a, b) { Baselined = true };")]
    [InlineData("SignalWriteRequest r = new(a, b) { Baselined = true };")]
    [InlineData("SignalWriteRequest Local() => new(a, b) { Baselined = true };")]
    public void TheWriteScanFires(string statement) =>
        Assert.Equal(new[] { "M" }, MethodsThatSetBaselined($"class C {{ async Task M() {{ {statement} }} }}"));

    [Theory(DisplayName = "Onboarding 041: must not fire on a read, another type, a comment or the declaration")]
    [InlineData("void M() { if (request.Baselined) return; }")]
    [InlineData("void M() { var counts = new MonitoringCounts { Baselined = 3 }; }")]
    [InlineData("void M() { var r = request with { Episode = 2 }; }")]
    [InlineData("void M() { /* request with { Baselined = true } */ }")]
    [InlineData("public bool Baselined { get; init; }")]
    public void TheWriteScanDoesNotFire(string member) => Assert.Empty(MethodsThatSetBaselined($"class C {{ {member} }}"));

    private static IEnumerable<string> MethodsThatSetBaselined(string source) =>
        CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot().DescendantNodes()
            .OfType<AssignmentExpressionSyntax>()
            .Where(set => set.Left is IdentifierNameSyntax { Identifier.ValueText: "Baselined" }
                && set.Parent is InitializerExpressionSyntax initializer
                && (initializer.Parent is not ObjectCreationExpressionSyntax { Type: var type }
                    || type.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(name => name.Identifier.ValueText == "SignalWriteRequest")))
            .Select(set => set.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText ?? "");

    private static bool CountsMore(string source) =>
        CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot().DescendantNodes()
            .OfType<IdentifierNameSyntax>().Where(name => name.Identifier.ValueText == "BeginRunAsync")
            .Any(name =>
            {
                var called = name.Parent is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax ? name.Parent : name;
                return called.Parent is not InvocationExpressionSyntax call || call.Expression != called
                    || call.ArgumentList.Arguments is not ([] or [{ NameColon: null or { Name.Identifier.ValueText: "ct" } }]);
            });
}
