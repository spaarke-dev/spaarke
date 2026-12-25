using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ISS-010 (#3184), field-mapping-r1 review K2: <c>CallerMetadataReadMemo.RequestScope.Of(httpContext)</c> is called from exactly
/// the production files listed here: <c>Api/ChildRecordEndpoints.cs</c> (the child-records route's <c>CreateAsync</c>, and since
/// spaarkeai-word-add-in-r1 task 166 its <c>UpdateAsync</c> for <c>PATCH /api/communications/{id}/filing</c>: the request's own
/// caller and client in both) and, since
/// bff-performance-r1 task 011 (FR-07), <c>Services/Ai/Handlers/Dataverse/ChatToolMetadataReads.cs</c> (the one call the
/// <c>dataverse.*</c> chat tool handlers share: they run inside the chat request, and their <c>DataverseUserClient</c> takes its
/// bearer token from that same request, so the request is one caller) and, since spaarkeai-mcp-bff-api-r3 task 041,
/// <c>Services/Records/RecordUpdateService.cs</c> (the update the chat tool and the Copilot record tools share; one request, one
/// caller: both run inside the caller's own request over the scoped <c>DataverseUserClient</c>). The chat helper is itself called
/// only from the chat tool handlers' folder, <c>Services/Ai/Handlers/</c> (second test below).
/// </summary>
/// <remarks>
/// <para><b>Why.</b> The request-scoped table-metadata store is shared by the reads of one request over one caller's
/// <c>DataverseUserClient</c>: the child-records route's creates and the listed chat tool handlers' metadata reads. It is safe
/// only because each opted-in caller is one request, one caller, one bearer token. A
/// second caller of <c>RequestScope.Of</c> (a job, a background service, a handler running across callers) could hand one
/// caller's metadata answers to another or keep them past the request. A new caller is therefore a deliberate edit of this guard
/// with a reason, not an accident.</para>
/// <para><b>Signal and limits.</b> A source scan of <c>src/server/**</c> code text for the call shape
/// <c>RequestScope.Of(</c> (qualified by <c>CallerMetadataReadMemo.</c> or not). Line comments (<c>//</c>, so XML docs too)
/// and block comments are stripped first, so a <c>&lt;see cref="RequestScope.Of"/&gt;</c> or prose mention is not a call. The
/// definition in <c>CallerMetadataReadMemo.cs</c> (<c>RequestScope? Of(HttpContext? request)</c>) is not the call shape, so that
/// file needs no exclusion (the must-not-fire control pins this). A call through reflection, a <c>using static</c>, a method group
/// built elsewhere or a string literal that contains the text is not seen or is over-counted; none exists today. Enforced by:
/// this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class RequestMetadataScopeCallerGuardTests
{
    private const string AllowedCaller = "src/server/api/Sprk.Bff.Api/Api/ChildRecordEndpoints.cs";

    /// <summary>bff-performance-r1 task 011 (FR-07): the chat tool handlers' one call (see the class summary for why it is one caller).</summary>
    private const string ChatToolsCaller = "src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/Dataverse/ChatToolMetadataReads.cs";

    /// <summary>
    /// spaarkeai-mcp-bff-api-r3 task 041 (FR-13): the chat update tool's metadata read moved, with its call, into the update service
    /// shared with the Copilot record tools. It cannot call <c>ChatToolMetadataReads.For</c> (that helper is the chat handlers' folder's
    /// alone, and ADR-013 keeps CRUD services off <c>Services.Ai.Handlers.Dataverse</c>), so it opens the scope itself, exactly as the
    /// helper does. Still one request, one caller: both its callers run inside the caller's own request (the chat request or confirm;
    /// the MCP request) over the scoped <c>DataverseUserClient</c> that takes its bearer token from that request; with no request
    /// (<c>HttpContext</c> null) <c>RequestScope.Of</c> returns no scope and the memo is the call's own.
    /// </summary>
    private const string RecordUpdateCaller = "src/server/api/Sprk.Bff.Api/Services/Records/RecordUpdateService.cs";

    private static readonly string[] AllowedCallers = [AllowedCaller, ChatToolsCaller, RecordUpdateCaller];

    private static readonly Regex ScopeCall = new(
        @"\bRequestScope\s*\.\s*Of\s*\(", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// <c>ChatToolMetadataReads.For</c> is <c>internal static</c>, so without this second scan any file of the BFF could open the
    /// request's store through it and the <c>RequestScope.Of</c> scan above would not fire (the one call sits in the allowed file).
    /// Only the chat tool handlers' folder may call it.
    /// </summary>
    private const string ChatToolsFolder = "src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/";

    private static readonly Regex ChatToolsCall = new(
        @"\bChatToolMetadataReads\s*\.\s*For\s*\(", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BlockComment = new(@"/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>The number of <c>ChatToolMetadataReads.For(</c> calls in <paramref name="source"/>'s code (comments excluded).</summary>
    internal static int ChatToolCalls(string source) =>
        ChatToolsCall.Matches(SourceScan.CodeText(BlockComment.Replace(source, " ").Split('\n'))).Count;

    /// <summary>The number of <c>RequestScope.Of(</c> calls in <paramref name="source"/>'s code (comments excluded).</summary>
    internal static int ScopeCalls(string source) =>
        ScopeCall.Matches(SourceScan.CodeText(BlockComment.Replace(source, " ").Split('\n'))).Count;

    [Fact(DisplayName = "ISS-010 K2: RequestScope.Of is called from ChildRecordEndpoints.cs, ChatToolMetadataReads.cs and RecordUpdateService.cs and nowhere else")]
    public void OnlyTheListedCallers_OpenARequestMetadataScope()
    {
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            var calls = ScopeCalls(SourceScan.ReadText(file));
            if (calls == 0)
                continue;

            seen.Add(relative);
            if (!AllowedCallers.Contains(relative, StringComparer.Ordinal))
                problems.Add($"{relative}: {calls} call(s) of CallerMetadataReadMemo.RequestScope.Of outside the listed callers");
        }

        foreach (var allowed in AllowedCallers.Where(a => !seen.Contains(a)))
            problems.Add($"{allowed}: listed but calls RequestScope.Of nowhere: the scan lost its signal or the caller no longer opts in");

        Assert.True(problems.Count == 0,
            "The request-scoped metadata store is shared across every read of one request, so only a listed caller "
            + "(one request, one caller) may open it (ISS-010, #3184; bff-performance-r1 task 011):\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "bff-performance-r1 011: ChatToolMetadataReads.For is called only from Services/Ai/Handlers/")]
    public void OnlyTheChatToolHandlers_CallChatToolMetadataReads()
    {
        var problems = new List<string>();
        var callers = 0;
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            var calls = ChatToolCalls(File.ReadAllText(file));
            if (calls == 0)
                continue;

            callers++;
            if (!relative.StartsWith(ChatToolsFolder, StringComparison.Ordinal))
                problems.Add($"{relative}: {calls} call(s) of ChatToolMetadataReads.For outside {ChatToolsFolder}");
        }

        if (callers == 0)
            problems.Add("no file calls ChatToolMetadataReads.For: the scan lost its signal or the helper is unused");

        Assert.True(problems.Count == 0,
            "ChatToolMetadataReads.For opens the request-scoped metadata store; only the chat tool handlers (one request, one "
            + "caller) may call it (bff-performance-r1 task 011):\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "bff-performance-r1 011 guard control (must fire): a call outside the handlers' folder is counted and rejected")]
    public void Control_AChatToolsCallElsewhere_IsCountedAndOutsideTheFolder()
    {
        Assert.Equal(1, ChatToolCalls("var metadata = ChatToolMetadataReads.For(_dataverse, _requests);"));
        Assert.Equal(1, ChatToolCalls("var m = Handlers.Dataverse.ChatToolMetadataReads\n    .For (client, accessor);"));

        // The scan is over a file's text, so the same text in a file outside the folder is a violation of the real scan.
        var relative = "src/server/api/Sprk.Bff.Api/Services/Jobs/SomeJob.cs";
        Assert.False(relative.StartsWith(ChatToolsFolder, StringComparison.Ordinal));
        Assert.True(ChatToolCalls("class SomeJob { void Run() { var m = ChatToolMetadataReads.For(c, a); } }") > 0);
        Assert.StartsWith(ChatToolsFolder, "src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/DataverseDeleteRecordHandler.cs", StringComparison.Ordinal);
    }

    [Fact(DisplayName = "bff-performance-r1 011 guard control (must not fire): the definition, a comment, an XML doc and another name are not calls")]
    public void Control_ChatToolsNonCalls_AreNotCounted()
    {
        // The definition inside ChatToolMetadataReads.cs.
        Assert.Equal(0, ChatToolCalls("    internal static CallerMetadataReadMemo For(IDataverseUserClient caller, IHttpContextAccessor? requests) =>"));
        // The type named in a doc, a comment, a cref.
        Assert.Equal(0, ChatToolCalls("/// <see cref=\"ChatToolMetadataReads.For\"/> opens the scope"));
        Assert.Equal(0, ChatToolCalls("// var m = ChatToolMetadataReads.For(_dataverse, _requests);"));
        Assert.Equal(0, ChatToolCalls("/* var m = ChatToolMetadataReads.For(c, a); */ var x = 1;"));
        // Another name.
        Assert.Equal(0, ChatToolCalls("var m = OtherChatToolMetadataReads.For(c, a); var n = ChatToolMetadataReadsX.For(c, a); var o = ChatToolMetadataReads.Format(c);"));
    }

    [Fact(DisplayName = "ISS-010 K2 guard control (must fire): a call from any other file is counted")]
    public void Control_ACallElsewhere_IsCounted()
    {
        Assert.Equal(1, ScopeCalls("MetadataReads = CallerMetadataReadMemo.RequestScope.Of(httpContext),"));
        Assert.Equal(1, ScopeCalls("var scope = RequestScope.Of(ctx);"));
        Assert.Equal(1, ScopeCalls("var scope = CallerMetadataReadMemo.RequestScope\n    .Of (ctx);"));

        // The scan is over a file's text, so the same text in a file named otherwise is a violation of the real scan.
        var relative = "src/server/api/Sprk.Bff.Api/Services/Jobs/SomeJob.cs";
        Assert.NotEqual(AllowedCaller, relative);
        Assert.True(ScopeCalls("class SomeJob { void Run() { var s = CallerMetadataReadMemo.RequestScope.Of(http); } }") > 0);
    }

    [Fact(DisplayName = "ISS-010 K2 guard control (must not fire): the definition, a comment, an XML doc and another name are not calls")]
    public void Control_NonCalls_AreNotCounted()
    {
        // The definition inside CallerMetadataReadMemo.cs.
        Assert.Equal(0, ScopeCalls("        internal static RequestScope? Of(HttpContext? request)"));
        // The type used as a parameter or property, as RecordCreationService and the request record do.
        Assert.Equal(0, ScopeCalls("public CallerMetadataReadMemo.RequestScope? MetadataReads { get; init; }"));
        Assert.Equal(0, ScopeCalls("internal static CallerMetadataReadMemo For(IDataverseUserClient inner, RequestScope? requestReads) =>"));
        // Line comment, XML doc, block comment.
        Assert.Equal(0, ScopeCalls("// MetadataReads = CallerMetadataReadMemo.RequestScope.Of(httpContext),"));
        Assert.Equal(0, ScopeCalls("/// <see cref=\"CallerMetadataReadMemo.RequestScope.Of(HttpContext)\"/> opens the scope"));
        Assert.Equal(0, ScopeCalls("/* var s = RequestScope.Of(ctx); */ var x = 1;"));
        Assert.Equal(0, ScopeCalls("/*\n RequestScope.Of(ctx)\n*/"));
        // Another name.
        Assert.Equal(0, ScopeCalls("var s = OtherRequestScope.Of(ctx); var t = RequestScopes.Of(ctx); var u = RequestScope.Offer(ctx);"));
    }
}
