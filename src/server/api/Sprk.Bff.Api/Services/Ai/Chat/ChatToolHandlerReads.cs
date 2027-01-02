using Sprk.Bff.Api.Services.Ai.Handlers;

namespace Sprk.Bff.Api.Services.Ai.Chat;

/// <summary>
/// Whether the tools of each handler that a chat can get only read, by <see cref="IToolHandler.HandlerId"/>: they store nothing and send
/// nothing outside this chat session, create no notification, and start no playbook, run or job. A cached read, a call of the model, and
/// what a handler shows on the page or keeps with the session do not count, except what the page saves by itself. A text that goes to a
/// service outside the platform counts.
/// </summary>
/// <remarks>
/// It is a statement about the code of the handler, not about the catalog row: <see cref="AnalysisTool.SideEffectClass"/> and the row's
/// risk decide what asks for a confirmation (<see cref="SideEffectGateAIFunction"/>), this list decides what starts without one in a turn
/// whose message check gave no answer (that gate, and <see cref="UnansweredCheckAIFunction"/> for the rows that it does not wrap). A handler that is not in the list counts as one that does not only read.
/// Enforced by: <c>ChatToolHandlerReadsTests</c>, which fails for a handler with chat support that is not listed.
/// </remarks>
internal static class ChatToolHandlerReads
{
    private static readonly Func<AnalysisTool, bool> Reads = _ => true;
    private static readonly Func<AnalysisTool, bool> DoesMore = _ => false;

    internal static readonly IReadOnlyDictionary<string, Func<AnalysisTool, bool>> Handlers =
        new Dictionary<string, Func<AnalysisTool, bool>>(StringComparer.OrdinalIgnoreCase)
        {
            // Reads records as the caller.
            [nameof(DataverseDescribeHandler)] = Reads,
            [nameof(DataverseReadQueryHandler)] = Reads,
            [nameof(DataverseSearchDataHandler)] = Reads, // a POST that holds the query
            [nameof(GridOverviewHandler)] = Reads,
            [nameof(DailyBriefingOverviewHandler)] = Reads, // the portfolio figures and a narrative, kept in a cache

            // Searches the platform's own indexes.
            [nameof(DocumentSearchHandler)] = Reads,
            [nameof(KnowledgeRetrievalHandler)] = Reads,
            [nameof(VerifyCitationsHandler)] = Reads, // looks citations up in the internal index
            [nameof(RecallSessionFileHandler)] = Reads, // can rebuild this session's own file index

            // Works on the text that it is given, with the model or without, and returns the result.
            [nameof(ClauseAnalyzerHandler)] = Reads,
            [nameof(DateExtractorHandler)] = Reads,
            [nameof(EntityExtractorHandler)] = Reads,
            [nameof(InvoiceExtractionToolHandler)] = Reads, // returns the fields; creates no invoice
            [nameof(RiskDetectorHandler)] = Reads,
            [nameof(TextRefinementHandler)] = Reads,

            // One row writes a new draft record; the others read an email and return a text.
            [nameof(EmailDraftToolHandler)] = EmailDraftToolHandler.OnlyReads,

            // Writes records.
            [nameof(DataverseCreateRecordHandler)] = DoesMore,
            [nameof(DataverseUpdateRecordHandler)] = DoesMore,
            [nameof(DataverseDeleteRecordHandler)] = DoesMore,

            // Opens a tab on the page. The tab can hold a drafted document, which the page saves when the tab is closed.
            [nameof(SendWorkspaceArtifactHandler)] = DoesMore,

            // Stores or removes what later sessions of the user get.
            [nameof(MemoryWriteHandler)] = DoesMore,
            [nameof(ManagePinnedContextHandler)] = DoesMore, // its two actions create and delete a pin

            // Runs the playbook of the session, whose steps can write.
            [nameof(AnalysisExecutionHandler)] = DoesMore,

            // Sends a text to a service outside the platform.
            [nameof(CodeInterpreterHandler)] = DoesMore, // runs code in a sandbox of the agent service, where the thread stays
            [nameof(LegalResearchHandler)] = DoesMore, // a web search by the agent service, where the thread stays
            [nameof(WebSearchHandler)] = DoesMore, // a query to the public web search
        };

    /// <summary>Whether the tool of this row only reads.</summary>
    public static bool OnlyReads(AnalysisTool tool) =>
        tool.HandlerClass is { } handler && Handlers.TryGetValue(handler, out var onlyReads) && onlyReads(tool);
}
