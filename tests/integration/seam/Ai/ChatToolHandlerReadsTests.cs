using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Ai;

/// <summary>
/// Which tool handlers of a chat only read (<see cref="ChatToolHandlerReads"/>), and a tool that does not run without an answer of the
/// message check (<see cref="UnansweredCheckAIFunction"/>). The whole turn is in <c>ChatUnansweredCheckContractTests</c>.
/// </summary>
public sealed class ChatToolHandlerReadsTests
{
    private const string OnlyReads = "only reads";
    private const string DoesMore = "does more";
    private const string ByRow = "by row";

    /// <summary>
    /// Every tool handler that a chat can get, its class and the reason. A new one fails <see cref="EveryHandlerThatAChatCanGet_IsClassified"/>
    /// until it is listed here and in <see cref="ChatToolHandlerReads"/>. "Only reads": stores nothing and sends nothing outside the
    /// chat session, creates no notification, starts no playbook, run or job, and shows nothing that the page saves by itself.
    /// </summary>
    private static readonly Dictionary<string, (string Class, string Reason)> Classified = new()
    {
        ["AnalysisExecutionHandler"] = (DoesMore, "starts the playbook of the session, whose steps can write"),
        ["ClauseAnalyzerHandler"] = (OnlyReads, "the model finds clauses in the given text; the result is cached"),
        ["CodeInterpreterHandler"] = (DoesMore, "sends the text to the agent service and runs code there; the thread stays there"),
        ["DailyBriefingOverviewHandler"] = (OnlyReads, "reads the caller's portfolio figures; the briefing is cached"),
        ["DataverseCreateRecordHandler"] = (DoesMore, "creates a record"),
        ["DataverseDeleteRecordHandler"] = (DoesMore, "deletes a record"),
        ["DataverseDescribeHandler"] = (OnlyReads, "reads table metadata or one record as the caller"),
        ["DataverseReadQueryHandler"] = (OnlyReads, "runs a query as the caller"),
        ["DataverseSearchDataHandler"] = (OnlyReads, "runs a search as the caller; its POST holds the query"),
        ["DataverseUpdateRecordHandler"] = (DoesMore, "changes a record"),
        ["DateExtractorHandler"] = (OnlyReads, "computes the dates in the given text"),
        ["DocumentSearchHandler"] = (OnlyReads, "searches the document index, limited to what the caller can read"),
        ["EmailDraftToolHandler"] = (ByRow, "the draft row creates a draft record; the other rows read an email and return a text"),
        ["EntityExtractorHandler"] = (OnlyReads, "the model finds entities in the given text; the result is cached"),
        ["GridOverviewHandler"] = (OnlyReads, "reads the rows of a saved view as the caller"),
        ["InvoiceExtractionToolHandler"] = (OnlyReads, "the model finds invoice fields in the given text; it creates no invoice"),
        ["KnowledgeRetrievalHandler"] = (OnlyReads, "searches the knowledge index, limited to what the caller can read"),
        ["LegalResearchHandler"] = (DoesMore, "sends the question to the agent service, which searches the web; the thread stays there"),
        ["ManagePinnedContextHandler"] = (DoesMore, "stores or removes a pin of the user"),
        ["MemoryWriteHandler"] = (DoesMore, "stores a memory item"),
        ["RecallSessionFileHandler"] = (OnlyReads, "reads the files of this session, and can rebuild the session's own index of them"),
        ["RiskDetectorHandler"] = (OnlyReads, "the model finds risks in the given text; the result is cached"),
        ["SendWorkspaceArtifactHandler"] = (DoesMore, "opens a tab that can hold a drafted document, which the page saves when the tab is closed"),
        ["TextRefinementHandler"] = (OnlyReads, "the model rewrites the given text and returns it"),
        ["VerifyCitationsHandler"] = (OnlyReads, "looks the citations of the given text up in the internal index"),
        ["WebSearchHandler"] = (DoesMore, "sends the query to the public web search"),
    };

    /// <summary>
    /// The handlers of the server that a chat can get. Both properties are read without running a constructor, as
    /// AnalysisToolSeedRowHandlerGuardTests reads them.
    /// </summary>
    private static IReadOnlyList<string> ChatHandlers { get; } =
        [.. typeof(IToolHandler).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IToolHandler).IsAssignableFrom(t))
            .Select(t => (IToolHandler)RuntimeHelpers.GetUninitializedObject(t))
            .Where(h => h.SupportedInvocationContexts.HasFlag(InvocationContextKind.Chat))
            .Select(h => h.HandlerId)];

    [Fact]
    public void EveryHandlerThatAChatCanGet_IsClassified()
    {
        NotClassified(ChatHandlers).Should().BeEmpty("each handler is listed with its class and a reason");
        Classified.Keys.Should().BeEquivalentTo(ChatHandlers, "the list names only handlers that a chat can get");
        Classified.Should().OnlyContain(c => c.Value.Reason.Length > 0);

        NotClassified([.. ChatHandlers, "AnotherHandler"]).Should().Equal("AnotherHandler");

        static IEnumerable<string> NotClassified(IEnumerable<string> handlers) => handlers.Where(h => !Classified.ContainsKey(h));
    }

    [Fact]
    public void TheServersList_SaysTheSame()
    {
        ChatToolHandlerReads.Handlers.Keys.Should().BeEquivalentTo(Classified.Keys);
        foreach (var (handler, (kind, reason)) in Classified.Where(c => c.Value.Class != ByRow))
        {
            ChatToolHandlerReads.OnlyReads(Row(handler)).Should().Be(kind == OnlyReads, $"{handler} {reason}");
        }
    }

    [Theory]
    [InlineData("""{"method":"reply"}""", true)]
    [InlineData("""{"method":"forward"}""", true)]
    [InlineData("""{"method":"summarize_thread"}""", true)]
    [InlineData("""{"method":"draft"}""", false)]
    [InlineData("""{"method":"another"}""", false)]
    [InlineData("not json", false)]
    [InlineData(null, false)]
    public void TheEmailHandler_OnlyReads_ExceptForTheRowThatWritesADraft(string? configuration, bool onlyReads) =>
        ChatToolHandlerReads.OnlyReads(Row("EmailDraftToolHandler") with { Configuration = configuration }).Should().Be(onlyReads);

    [Theory]
    [InlineData("AnotherHandler")]
    [InlineData("")]
    [InlineData(null)]
    public void AHandlerThatIsNotListed_DoesNotOnlyRead(string? handler) =>
        ChatToolHandlerReads.OnlyReads(Row(handler)).Should().BeFalse();

    [Fact]
    public async Task TheAnswer_IsReadAtEachCall_AndTheToolLooksLikeTheInnerOne()
    {
        var runs = 0;
        var inner = AIFunctionFactory.Create((string note) => ++runs, "keep_note", "Keeps a note.");
        var signal = new SafetyPerimeterSignal();
        var logger = new Mock<ILogger>();
        var tool = new UnansweredCheckAIFunction(inner, signal, "the-session", logger.Object);
        var arguments = new AIFunctionArguments { ["note"] = "the text of the note" };

        tool.Name.Should().Be(inner.Name);
        tool.Description.Should().Be(inner.Description);
        tool.JsonSchema.GetRawText().Should().Be(inner.JsonSchema.GetRawText());

        signal.Set(true);
        (await tool.InvokeAsync(arguments)).Should().Be(BindingCapabilityTool.NotStarted);
        runs.Should().Be(0);
        signal.NotStarted.Should().BeTrue("the person is told");
        logger.Invocations.Where(i => i.Method.Name == nameof(ILogger.Log)).Select(i => i.Arguments[2].ToString())
            .Should().ContainSingle().Which.Should().Contain("keep_note").And.Contain("the-session").And.NotContain("the text of the note");

        signal.Set(false);
        await tool.InvokeAsync(arguments);
        runs.Should().Be(1);
        signal.NotStarted.Should().BeFalse();
    }

    private static AnalysisTool Row(string? handler) => new() { Name = "a tool", HandlerClass = handler };
}
