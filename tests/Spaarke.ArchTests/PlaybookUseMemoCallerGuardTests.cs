using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #3731 review pass 2 (K1): the playbook-use decisions read the playbook row through a per-request memo
/// (<c>PlaybookAuthorizationFilter.PlaybookUseReads</c>). That is sound only because every decision of a request runs BEFORE any
/// playbook write of that request (endpoint filters, and the MCP start's run and create decisions before its create), and no
/// long-lived context (a detached run, a stream) makes decisions over time. A new caller of a decision entry point is therefore a
/// deliberate edit of this guard, with a check that it decides before any write in its request.
/// </summary>
/// <remarks>
/// <para><b>Signal and limits.</b> A source scan of <c>src/server/**</c> code text (comments stripped) for a call of
/// <c>AuthorizePlaybookRunAsync(</c>, <c>AuthorizeAnalysisCreateAsync(</c>, <c>IsPlaybookUseAllowedForCallerAsync(</c>,
/// <c>BuildPlaybookUseCheckAsync(</c> or <c>EvaluatePlaybookUseAsync(</c>. The files that define them, and the callers known on
/// 2026-12-05, are allowed. A definition line counts as a match too, which is why the defining files are on the list. A call through
/// reflection, a delegate built elsewhere or a <c>using static</c> alias is not seen; none exists today. Enforced by: this guard
/// (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class PlaybookUseMemoCallerGuardTests
{
    private static readonly HashSet<string> AllowedFiles = new(StringComparer.Ordinal)
    {
        // The definitions and their own filter modes (decide in an endpoint filter, before the handler).
        "src/server/api/Sprk.Bff.Api/Api/Filters/PlaybookAuthorizationFilter.cs",
        "src/server/api/Sprk.Bff.Api/Api/Filters/AnalysisAuthorizationFilter.cs",
        // Chat-context check, in its endpoint filter (several ids per request; the memo is keyed by id).
        "src/server/api/Sprk.Bff.Api/Api/Filters/AiAuthorizationFilter.cs",
        // The MCP start: the run decision, then the create decision, both before the create (DetachedPlaybookRunner.StartReservedAsync).
        "src/server/api/Sprk.Bff.Api/Services/Ai/PlaybookRuns/DetachedPlaybookRunner.cs",
        "src/server/api/Sprk.Bff.Api/Services/Ai/AnalysisStartService.cs",
        // GET analysis chat context (#4309): one read-only decision per request, after the resolver; the request writes no
        // playbook and is not long-lived.
        "src/server/api/Sprk.Bff.Api/Api/Ai/AnalysisChatContextEndpoints.cs",
    };

    private static readonly Regex DecisionCall = new(
        @"\b(AuthorizePlaybookRunAsync|AuthorizeAnalysisCreateAsync|IsPlaybookUseAllowedForCallerAsync|BuildPlaybookUseCheckAsync|EvaluatePlaybookUseAsync)\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BlockComment = new(@"/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);

    internal static int DecisionCalls(string source) =>
        DecisionCall.Matches(SourceScan.CodeText(BlockComment.Replace(source, " ").Split('\n'))).Count;

    [Fact(DisplayName = "#3731 K1: playbook-use decisions (memoised per request) are reached only from the known callers")]
    public void PlaybookUseDecisions_AreReachedOnlyFromKnownCallers()
    {
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            var calls = DecisionCalls(SourceScan.ReadText(file));
            if (calls == 0)
                continue;

            seen.Add(relative);
            if (!AllowedFiles.Contains(relative))
                problems.Add($"{relative}: {calls} call(s) of a playbook-use decision outside the known callers");
        }

        foreach (var allowed in AllowedFiles.Where(a => !seen.Contains(a)))
            problems.Add($"{allowed}: listed but makes no playbook-use decision call: the scan lost its signal or the list is stale");

        Assert.True(problems.Count == 0,
            "A playbook-use decision reads the playbook through a per-request memo, which is sound only when every decision of the "
            + "request runs before any playbook write in it and the request is not long-lived (#3731). Check the new caller decides "
            + "first, then add it here with the reason:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "#3731 K1 guard control (must fire): a decision call in any file is counted")]
    public void Control_ADecisionCall_IsCounted()
    {
        Assert.Equal(1, DecisionCalls("var run = await PlaybookAuthorizationFilter.AuthorizePlaybookRunAsync(http, id, docs, null, ct);"));
        Assert.Equal(1, DecisionCalls("var c = await AnalysisAuthorizationFilter.AuthorizeAnalysisCreateAsync (http, req, ct);"));
        Assert.Equal(1, DecisionCalls("if (await PlaybookAuthorizationFilter.IsPlaybookUseAllowedForCallerAsync(http, id, \"s\", ct)) { }"));
        Assert.Equal(1, DecisionCalls("var check = await BuildPlaybookUseCheckAsync(http, id, \"s\", ct);"));
        Assert.DoesNotContain("src/server/api/Sprk.Bff.Api/Services/Ai/PlaybookRuns/SomeNodeExecutor.cs", AllowedFiles);
    }

    [Fact(DisplayName = "#3731 K1 guard control (must not fire): comments, XML docs and other names are not calls")]
    public void Control_NonCalls_AreNotCounted()
    {
        Assert.Equal(0, DecisionCalls("// var run = await AuthorizePlaybookRunAsync(http, id, docs, null, ct);"));
        Assert.Equal(0, DecisionCalls("/// <see cref=\"PlaybookAuthorizationFilter.AuthorizePlaybookRunAsync(HttpContext, Guid)\"/>"));
        Assert.Equal(0, DecisionCalls("/* BuildPlaybookUseCheckAsync(http) */ var x = 1;"));
        Assert.Equal(0, DecisionCalls("var y = AuthorizePlaybookRunAsyncCore(x); var z = nameof(AuthorizeAnalysisCreateAsync);"));
    }
}
