// SHARED HARNESS for the run-status regression files (issues #3615 and #3178): the REAL PlaybookOrchestrationService over the REAL
// PlaybookRunRecordStore, with only the Dataverse seam doubled (the in-memory row store of PlaybookRunPersistenceTests) and the node
// executor, node and scope readers as module-boundary mocks. KEEP path: regression (a helper, not a test class).

using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Insights.Routing;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Tests.Integration.DataMutation.PlaybookRuns;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

internal sealed class PlaybookRunReadHarness
{
    public const string CallerOid = "0a5e3615-0000-4000-8000-000000000001";
    public const string OtherOid = "0b5e3615-0000-4000-8000-000000000002";
    public static readonly Guid CallerSystemUserId = Guid.Parse("5a5e3615-0000-4000-8000-000000000001");

    public static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public PlaybookRunPersistenceTests.InMemoryDataverse Dataverse { get; } = new();

    public Guid PlaybookId { get; } = Guid.NewGuid();

    private readonly Mock<INodeService> _nodeService = new();
    private readonly Mock<INodeExecutorRegistry> _executorRegistry = new();
    private readonly Mock<IScopeResolverService> _scopeResolver = new();
    private readonly Mock<IInsightsActionRouter> _insightsRouter = new();
    private readonly Mock<INodeExecutor> _executor = new();

    public PlaybookRunReadHarness()
    {
        _insightsRouter
            .Setup(r => r.ResolveLayer1ActionAsync(It.IsAny<string?>(), It.IsAny<AnalysisAction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? _, AnalysisAction action, CancellationToken _) => action);
        _insightsRouter
            .Setup(r => r.ResolveLayer2ActionAsync(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AnalysisAction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? _, string? __, AnalysisAction action, CancellationToken _) => InsightsLayer2RoutingResult.PassThrough(action));
        _executor.Setup(x => x.Validate(It.IsAny<NodeExecutionContext>())).Returns(NodeValidationResult.Success());
        _executorRegistry.Setup(x => x.GetExecutor(ExecutorType.AiAnalysis)).Returns(_executor.Object);

        // The caller's systemuser row: sprk_triggeredby -> azureactivedirectoryobjectid rehydrates the starter's oid.
        Dataverse.Seed(new Entity("systemuser", CallerSystemUserId) { ["azureactivedirectoryobjectid"] = Guid.Parse(CallerOid) });
    }

    /// <summary>A service for <paramref name="reader"/> (the caller whose request reads); a new instance has no in-memory runs, as after a restart.</summary>
    public PlaybookOrchestrationService NewService(string reader = CallerOid, TimeProvider? time = null) =>
        new(
            _nodeService.Object,
            _executorRegistry.Object,
            _scopeResolver.Object,
            Mock.Of<IAnalysisOrchestrationService>(),
            _insightsRouter.Object,
            new TemplateEngine(NullLogger<TemplateEngine>.Instance),
            NullLogger<PlaybookOrchestrationService>.Instance,
            contextEventEmitter: null,
            runRecordStore: new PlaybookRunRecordStore(Dataverse),
            httpContextAccessor: new HttpContextAccessor { HttpContext = CallerContext(reader) },
            timeProvider: time
);

    public static DefaultHttpContext CallerContext(string oid) => new()
    {
        TraceIdentifier = "trace-run-read",
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", oid)], "TestAuth")),
    };

    /// <summary>Runs a one-node playbook whose node returns <paramref name="output"/>; returns the run's id.</summary>
    public async Task<Guid> RunOneNodeAsync(Func<Guid, string, NodeOutput> output, PlaybookOrchestrationService? service = null)
    {
        var node = new PlaybookNodeDto
        {
            Id = Guid.NewGuid(),
            Name = "Extract",
            ActionId = Guid.NewGuid(),
            OutputVariable = "extract",
            ExecutionOrder = 1,
            DependsOn = [],
            IsActive = true,
            NodeType = NodeType.AIAnalysis,
            SprkExecutortype = ExecutorType.AiAnalysis,
        };
        _nodeService.Setup(x => x.GetNodesAsync(PlaybookId, It.IsAny<CancellationToken>())).ReturnsAsync([node]);
        _scopeResolver.Setup(x => x.ResolveNodeScopesAsync(node.Id, It.IsAny<CancellationToken>())).ReturnsAsync(new ResolvedScopes([], [], []));
        _scopeResolver.Setup(x => x.GetActionAsync(node.ActionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AnalysisAction { Id = node.ActionId, Name = node.Name, SystemPrompt = "Test." });
        _executor.Setup(x => x.ExecuteAsync(It.IsAny<NodeExecutionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((NodeExecutionContext ctx, CancellationToken _) => output(ctx.Node.Id, ctx.Node.OutputVariable));

        var request = new PlaybookRunRequest
        {
            PlaybookId = PlaybookId,
            DocumentIds = [Guid.NewGuid()],
            RunUserId = CallerSystemUserId,
            Parameters = new Dictionary<string, string>(),
        };

        Guid runId = Guid.Empty;
        await foreach (var evt in (service ?? NewService()).ExecuteAsync(request, CallerContext(CallerOid), CancellationToken.None))
        {
            if (evt.Type == PlaybookEventType.RunStarted)
            {
                runId = evt.RunId;
            }
        }

        return runId;
    }

    /// <summary>
    /// A stored run row as a run that was interrupted leaves it (#3178): <paramref name="status"/> (sprk_status option), the given times, and
    /// one node row per <paramref name="nodeCompletedOn"/>. Times may be null (an empty column). Started by <paramref name="systemUser"/>.
    /// </summary>
    public Guid SeedRun(
        int status, DateTime? startedOn, DateTime? modifiedOn = null, Guid? systemUser = null, string? errorCode = null, params DateTime[] nodeCompletedOn)
    {
        var runId = Guid.NewGuid();
        var run = new Entity("sprk_playbookrun", runId)
        {
            ["sprk_playbookid"] = new EntityReference("sprk_analysisplaybook", PlaybookId),
            ["sprk_status"] = new OptionSetValue(status),
            ["sprk_triggeredby"] = new EntityReference("systemuser", systemUser ?? CallerSystemUserId),
        };
        if (startedOn is { } started) { run["sprk_startedon"] = started; }
        if (modifiedOn is { } modified) { run["modifiedon"] = modified; }
        if (errorCode is not null) { run["sprk_errorcode"] = errorCode; }
        Dataverse.Seed(run);

        var sequence = 0;
        foreach (var completed in nodeCompletedOn)
        {
            Dataverse.Seed(new Entity("sprk_playbooknoderun", Guid.NewGuid())
            {
                ["sprk_name"] = "extract",
                ["sprk_playbookrunid"] = new EntityReference("sprk_playbookrun", runId),
                ["sprk_status"] = new OptionSetValue(2),
                ["sprk_sequence"] = sequence++,
                ["sprk_startedon"] = completed.AddSeconds(-5),
                ["sprk_completedon"] = completed,
            });
        }

        return runId;
    }

    /// <summary>The body the run status route writes (web JSON defaults, as <c>Results.Ok</c>).</summary>
    public static JsonElement Body(object status) => JsonSerializer.SerializeToElement(status, status.GetType(), WebJson);
}
