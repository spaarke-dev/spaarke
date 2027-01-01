using Microsoft.Extensions.AI;
using Mono.Cecil;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The classes of <c>Sprk.Bff.Api</c> that ask a language model, listed. The scan finds them: a call of a chat or completion client, or
/// of a facade behind which there is one. A change of the list is a decision for the owner of access control (projects/INDEX.md,
/// unified-access-control-r2). Same IL scan as <see cref="SavedTextWriterGuardTests"/>.
/// </summary>
public sealed class ModelCallerGuardTests
{
    private const string Ai = "Sprk.Bff.Api.Services.Ai.";
    private const string Api = "Sprk.Bff.Api.Api.";
    private const string Services = "Sprk.Bff.Api.Services.";
    private const string Facades = Ai + "PublicContracts.";
    private const string Runner = Ai + "LinearConsumers.IActionRunner";

    private const string OnFailure =
        "A class that asks a language model is listed in ModelCallerGuardTests. Add it to the list (or remove a stale entry) and ask " +
        "the owner of access control (projects/INDEX.md, unified-access-control-r2) to look at the change.";

    /// <summary>The classes that ask a language model, and what each one is.</summary>
    private static readonly Dictionary<string, string> ModelCallers = new()
    {
        [Api + "Ai.AnalysisEndpoints"] = "document analysis endpoints",
        [Api + "Ai.ChatEndpoints"] = "chat session and message endpoints",
        [Api + "Ai.DailyBriefingEndpoints"] = "daily briefing endpoints",
        [Api + "CommunicationDraftEndpoints"] = "email drafting endpoint",
        [Api + "Insights.InsightEndpoints"] = "insights question endpoint",
        [Api + "Insights.InsightsAssistantEndpoint"] = "insights assistant tool-call endpoint",
        [Api + "Insights.InsightsSearchEndpoint"] = "insights retrieval endpoint",
        [Api + "Mcp.LegalOperations.Analysis.StartAnalysisTool"] = "MCP tool that starts an analysis",
        [Api + "Mcp.LegalOperations.MatterSummary.GetMatterSummaryTool"] = "MCP tool for a matter summary",
        [Api + "Mcp.LegalOperations.Playbooks.RunPlaybookTool"] = "MCP tool that starts a playbook run",
        [Api + "Workspace.WorkspaceFileEndpoints"] = "workspace file endpoints",
        [Api + "Workspace.WorkspaceMatterEndpoints"] = "create-matter wizard endpoints",
        ["Sprk.Bff.Api.Infrastructure.Diagnostics.KeylessProofService"] = "diagnostic call of each Azure service",
        [Ai + "AppOnlyAnalysisService"] = "document analysis with app-only authentication",
        [Ai + "Chat.AssistantSuggestionService"] = "suggestions for a chat session",
        [Ai + "Chat.ChatHistoryManager"] = "chat message history",
        [Ai + "Chat.RefusalCapabilityTool"] = "refusal outcome of the chat turn",
        [Ai + "Chat.SessionDispatchOrchestrator"] = "dispatch of a capability in a chat session",
        [Ai + "Chat.SprkChatAgent"] = "chat agent",
        [Ai + "ContractEngine.ContractRedlineContinuation"] = "continuation of a redline summary",
        [Ai + "ContractEngine.ContractReviewContinuation"] = "continuation of a contract review",
        [Ai + "EventRules.EventRulesService"] = "surface event rules",
        [Ai + "Handlers.AnalysisExecutionHandler"] = "chat tool for analysis runs",
        [Ai + "Handlers.ClauseAnalyzerHandler"] = "tool for contract clause structure",
        [Ai + "Handlers.EmailDraftToolHandler"] = "chat tool for email drafts",
        [Ai + "Handlers.EntityExtractorHandler"] = "tool for named entities",
        [Ai + "Handlers.GenericAnalysisHandler"] = "analysis tool configured in Dataverse",
        [Ai + "Handlers.InvoiceExtractionToolHandler"] = "tool for invoice fields",
        [Ai + "Handlers.RiskDetectorHandler"] = "tool for risk identification",
        [Ai + "Handlers.TextRefinementHandler"] = "tool for text refinement",
        [Ai + "Insights.Routing.InsightsIntentClassifier"] = "insights intent classifier",
        [Ai + "Memory.SummarizationCompressionService"] = "compression of older chat turns",
        [Ai + "Narrators.DailyBriefingNarrator"] = "daily briefing narrator",
        [Ai + "Nodes.AiCompletionNodeExecutor"] = "playbook node for completions",
        [Ai + "OpenAiClient"] = "client of Azure OpenAI",
        [Ai + "PublicContracts.DocketActionCall"] = "call path of the docketing facades",
        [Ai + "Sessions.SessionSummarizationService"] = "summaries of long chat sessions",
        [Ai + "Tools.DocumentClassifierHandler"] = "tool for document classification",
        [Ai + "Tools.SemanticSearchToolHandler"] = "tool for semantic search",
        [Ai + "Tools.SummaryHandler"] = "tool for document summaries",
        [Ai + "Workflows.MatterSummaryWorkflow"] = "coded workflow for a matter summary",
        [Services + "Communication.CommunicationCreateTaskApplyService"] = "creation of a task from a communication",
        [Services + "Communication.CommunicationEnrichmentService"] = "enrichment of communications",
        [Services + "Communication.CommunicationProposalApplyService"] = "application of a communication proposal",
        [Services + "Communication.Engine.Rungs.AiClassificationRung"] = "classification step of communication filing",
        [Services + "Compose.ComposeProfileDispatcher"] = "profile of an indexed document",
        [Services + "Finance.Coding.CodeSetProposalService"] = "code-set mapping proposals",
        [Services + "Finance.Coding.LineCodingService"] = "invoice line coding",
        [Services + "Finance.FirmNoticeComposer"] = "composer of the firm notice",
        [Services + "Intake.Harnesses.Nda.NdaIntakeHarness"] = "intake of a non-disclosure agreement",
        [Services + "Intake.IntakeSubjectClassifier"] = "classification of an intake document",
        [Services + "Jobs.Handlers.BillingRuleDraftJobHandler"] = "job handler for billing rule drafts",
        [Services + "Jobs.Handlers.InvoiceAttachmentClassificationJobHandler"] = "job handler for invoice candidates",
        [Services + "Jobs.Insights.InsightsIngestJobHandler"] = "job handler for insights ingest",
        [Services + "Rules.Intake.Extraction.DocketFieldExtractor"] = "docketing field extraction",
        [Services + "Workspace.BriefingService"] = "portfolio briefing",
        [Services + "Workspace.MatterPreFillService"] = "matter pre-fill",
        [Services + "Workspace.ProjectPreFillService"] = "project pre-fill",
        [Services + "Workspace.WorkspaceAiService"] = "workspace feed summaries",
    };

    /// <summary>
    /// The classes that ask the prompt check itself: the chat endpoints, the dispatch, and the middleware of the chat agent.
    /// </summary>
    private static readonly string[] AskThePromptCheckItself =
    [
        Api + "Ai.ChatEndpoints",
        Ai + "Chat.SessionDispatchOrchestrator",
        Ai + "Chat.Middleware.PromptShieldChatMiddleware",
    ];

    private static readonly Lazy<HashSet<string>> FacadeMethods = new(() =>
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        return FindFacadeMethods(module);
    });

    [Fact(DisplayName = "Every class that asks a language model is listed, and no entry is stale")]
    public void EveryClassIsListed()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        var found = FindModelCallers(module.Types);

        Assert.True(found.ToHashSet().SetEquals(ModelCallers.Keys),
            OnFailure + "\nNot listed: " + string.Join(", ", found.Except(ModelCallers.Keys)) +
            "\nStale: " + string.Join(", ", ModelCallers.Keys.Except(found)));
    }

    [Fact(DisplayName = "Every class that asks the prompt check itself asks it")]
    public void TheClassesThatAskThePromptCheckAskIt()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

        Assert.Empty(AskThePromptCheckItself.Except(ClassesThat(module.Types, IsCheck)));
    }

    [Theory(DisplayName = "The scan finds a call of a client and of a facade, also in a lambda, and nothing else")]
    [InlineData(typeof(AsksAClient), true)]
    [InlineData(typeof(AsksACompletionInALambda), true)]
    [InlineData(typeof(AsksAFacade), true)]
    [InlineData(typeof(OnlyHoldsAClient), false)]
    [InlineData(typeof(EmbedsOnly), false)]
    [InlineData(typeof(ReadsACatalog), false)]
    public void Controls(Type control, bool found)
    {
        using var here = ModuleDefinition.ReadModule(control.Assembly.Location);

        Assert.Equal(found, FindModelCallers([here.GetType(control.FullName)]).Count == 1);
    }

    [Fact(DisplayName = "A check is found where it is asked, and not where it is only held")]
    public void CheckControls()
    {
        using var here = ModuleDefinition.ReadModule(typeof(AsksTheCheck).Assembly.Location);

        Assert.Equal(
            [typeof(AsksTheCheck).FullName!],
            ClassesThat([here.GetType(typeof(AsksTheCheck).FullName), here.GetType(typeof(OnlyHoldsACheck).FullName)], IsCheck));
    }

    private static bool IsModelCall(MethodReference m) => m.DeclaringType.FullName switch
    {
        "Microsoft.Extensions.AI.IChatClient" or "Microsoft.Extensions.AI.ChatClientExtensions"
            or "Microsoft.Extensions.AI.ChatClientStructuredOutputExtensions" => m.Name.Contains("Response", StringComparison.Ordinal),
        Ai + "IOpenAiClient" or Ai + "OpenAiClient" => m.Name.Contains("Completion", StringComparison.Ordinal),
        "OpenAI.Chat.ChatClient" => m.Name.StartsWith("Complete", StringComparison.Ordinal),
        _ => false,
    };

    private static bool IsCheck(MethodReference m) => (m.DeclaringType.FullName, m.Name) is
        (Ai + "Safety.SentTextCheck", "CheckAsync") or (Ai + "Safety.IPromptShieldService", "ScanAsync");

    /// <summary>The classes that ask a client or a facade. A class behind a facade is counted at its callers.</summary>
    private static List<string> FindModelCallers(IEnumerable<TypeDefinition> types) =>
        ClassesThat(types.Where(t => !t.Interfaces.Any(i => IsFacade(i.InterfaceType))), m => IsModelCall(m) || FacadeMethods.Value.Contains(Node(m)));

    private static List<string> ClassesThat(IEnumerable<TypeDefinition> types, Func<MethodReference, bool> calls) =>
        types.Where(t => SavedTextWriterGuardTests.AllMethods(t).Any(m => Called(m).Any(calls)))
            .Select(t => t.FullName).Order(StringComparer.Ordinal).ToList();

    private static bool IsFacade(TypeReference type) =>
        type.FullName == Runner || (type.Namespace + "." == Facades && type.Name.StartsWith('I'));

    /// <summary>
    /// The methods of the facades behind which a model is asked, however many classes lie between: walked back from the model calls over the
    /// calls of the assembly, an interface method or an overridden one standing for each method that implements it.
    /// </summary>
    private static HashSet<string> FindFacadeMethods(ModuleDefinition module)
    {
        var types = module.Types.SelectMany(WithNested).ToList();
        var methods = types.SelectMany(t => t.Methods).ToList();
        var callers = methods.SelectMany(m => Called(m).Select(c => (From: SavedTextWriterGuardTests.NameOf(m), To: Node(c))))
            .Concat(types.SelectMany(Implementations))
            .ToLookup(e => e.To, e => e.From);

        var reaching = methods.Where(m => Called(m).Any(IsModelCall)).Select(SavedTextWriterGuardTests.NameOf).ToHashSet();
        var open = new Queue<string>(reaching);
        while (open.TryDequeue(out var node))
        {
            foreach (var caller in callers[node].Where(reaching.Add))
            {
                open.Enqueue(caller);
            }
        }

        return types.Where(t => t.IsInterface && IsFacade(t)).SelectMany(t => t.Methods).Select(Node).Where(reaching.Contains).ToHashSet();
    }

    /// <summary>From each method that the type implements or overrides to the type's own.</summary>
    private static IEnumerable<(string From, string To)> Implementations(TypeDefinition type)
    {
        for (var ancestor = type; ancestor is not null; ancestor = ancestor.BaseType?.GetElementType() as TypeDefinition)
        {
            var contracts = ancestor.Interfaces.Select(i => i.InterfaceType.GetElementType()).OfType<TypeDefinition>();
            foreach (var declared in (ancestor == type ? contracts : contracts.Append(ancestor)).SelectMany(c => c.Methods))
            {
                foreach (var own in type.Methods.Where(m => m.Name.Split('.')[^1] == declared.Name))
                {
                    yield return (Node(declared), Node(own));
                }
            }
        }
    }

    private static IEnumerable<TypeDefinition> WithNested(TypeDefinition type) => type.NestedTypes.SelectMany(WithNested).Prepend(type);

    private static IEnumerable<MethodReference> Called(MethodDefinition method) =>
        method.HasBody ? method.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>() : [];

    private static string Node(MethodReference method) =>
        method.DeclaringType.GetElementType() is TypeDefinition type && type.Methods.FirstOrDefault(m => m.Name == method.Name) is { } own
            ? SavedTextWriterGuardTests.NameOf(own)
            : method.DeclaringType.GetElementType().FullName + "." + method.Name;
}

/// <summary>Controls for <see cref="ModelCallerGuardTests"/>; never called.</summary>
internal static class AsksAClient
{
    internal static async Task<string> Run(IChatClient client) => (await client.GetResponseAsync("t")).Text;
}

internal static class AsksACompletionInALambda
{
    internal static Func<Task<string>> Run(IOpenAiClient client) => async () => await client.GetCompletionAsync("t");
}

internal static class AsksAFacade
{
    internal static async Task Run(IEmailDraftAi drafts, EmailDraftAiRequest request) => await drafts.DraftAsync(request, default);
}

internal sealed class OnlyHoldsAClient(IChatClient client)
{
    internal bool Has => client is not null;
}

internal static class EmbedsOnly
{
    internal static async Task Run(IOpenAiClient client) => await client.GenerateEmbeddingAsync("t");
}

internal static class ReadsACatalog
{
    internal static async Task Run(IConsumerRoutingService catalog) => await catalog.GetBindingByIdAsync(Guid.Empty, default);
}

internal static class AsksTheCheck
{
    internal static async Task Run(Sprk.Bff.Api.Services.Ai.Safety.SentTextCheck check) =>
        await check.CheckAsync(Sprk.Bff.Api.Services.Ai.Safety.SentTextRoute.Refine, ["t"], default);
}

internal sealed class OnlyHoldsACheck(Sprk.Bff.Api.Services.Ai.Safety.SentTextCheck check)
{
    internal bool Has => check is not null;
}
