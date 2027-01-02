// REGRESSION - issue #5051: a playbook with an AI analysis node always failed from spaarke_run_playbook and POST /api/ai/playbooks/{id}/execute
// ("AI analysis node requires document context"). Both passed the run's document ids and never its text.
//
// FIX: the run loads its one document's text itself, after it is accepted, when a node reads it (PlaybookRunRequest.LoadDocument,
// PlaybookDocumentNeed). Several documents for such a playbook are refused before anything starts. A document with no usable text fails the
// run as an input fault, a failed read as an unknown one (it may be an outage), and no node sees the loader's "could not be read" sentence as if it were the document.
//
// WHAT RUNS: the REAL DetachedPlaybookRunner, run authorization, PlaybookOrchestrationService, AnalysisDocumentLoader and
// AiAnalysisNodeExecutor.Validate (the check that failed). SUBSTITUTED: Dataverse rows, the SPE file store, the text extractor, the scope
// reader and the node's execution (the model call).
// KEEP path: regression (ADR-038): one file per past production bug.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Insights.Routing;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Api.Ai;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Ai.PlaybookRouteAuthorizationContractTests;

namespace Sprk.Bff.Api.Tests.Integration.Regression.Ai;

public sealed class Issue5051_PlaybookRunLoadsItsDocumentTests
{
    private const string DocumentText = "The Supplier shall indemnify the Customer.";
    private const string Handler = "GenericAnalysisHandler";
    private const string Drive = "b!drive";
    private const string Item = "item-1";

    private readonly Mock<IDocumentDataverseService> _documents = new();
    private readonly Mock<ISpeFileOperations> _files = new();
    private readonly Mock<ITextExtractor> _extractor = new();
    private readonly List<NodeExecutionContext> _executed = [];

    public Issue5051_PlaybookRunLoadsItsDocumentTests()
    {
        _files.Setup(f => f.DownloadFileAsync(Drive, Item, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes("file")));
        _extractor.Setup(e => e.IsSupported(".docx")).Returns(true);
        ExtractorAnswers(TextExtractionResult.Succeeded(DocumentText, TextExtractionMethod.Native));
    }

    [Fact(DisplayName = "5051: an AI analysis playbook started from Copilot gets its document's text and completes")]
    public async Task DetachedRun_AiAnalysisPlaybook_ReadsTheDocumentAndCompletes()
    {
        await using var world = await WorldAsync();
        var (playbookId, documentId) = Playbook(world, ExecutorType.AiAnalysis);

        var view = await RunAsync(world, playbookId, documentId);

        view.Phase.Should().Be(PlaybookRunPhase.Completed, string.Join(" | ", world.Logs.Entries));
        var document = _executed.Should().ContainSingle().Subject.Document!;
        document.DocumentId.Should().Be(documentId);
        document.ExtractedText.Should().Be(DocumentText);
        document.Metadata.Should().Contain("GraphDriveId", Drive).And.Contain("GraphItemId", Item);
    }

    [Theory(DisplayName = "5051: a document with no usable text fails the run as input, a failed read as unknown (it may be an outage), and no node runs on the reason text")]
    [InlineData("no row", PlaybookFailureCategories.Input)]
    [InlineData("no file", PlaybookFailureCategories.Input)]
    [InlineData("unsupported", PlaybookFailureCategories.Input)]
    [InlineData("image", PlaybookFailureCategories.Input)]
    [InlineData("empty", PlaybookFailureCategories.Input)]
    [InlineData("download fails", PlaybookFailureCategories.Unknown)]
    [InlineData("nothing downloaded", PlaybookFailureCategories.Unknown)]
    [InlineData("extraction fails", PlaybookFailureCategories.Unknown)]
    public async Task DetachedRun_UnreadableDocument_FailsWithItsCategory_AndNoNodeRuns(string why, string category)
    {
        await using var world = await WorldAsync();
        var (playbookId, documentId) = Playbook(world, ExecutorType.AiAnalysis);
        switch (why)
        {
            case "no row": _documents.Setup(d => d.GetDocumentAsync(documentId.ToString(), It.IsAny<CancellationToken>())).ReturnsAsync((DocumentEntity?)null); break;
            case "no file": DocumentRow(documentId, drive: null); break;
            case "unsupported": DocumentRow(documentId, fileName: "contract.xyz"); break;
            case "download fails": _files.Setup(f => f.DownloadFileAsync(Drive, Item, It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("storage")); break;
            case "nothing downloaded": _files.Setup(f => f.DownloadFileAsync(Drive, Item, It.IsAny<CancellationToken>())).ReturnsAsync((Stream?)null); break;
            case "extraction fails": ExtractorAnswers(TextExtractionResult.Failed("bad file", TextExtractionMethod.Native)); break;
            case "image": ExtractorAnswers(TextExtractionResult.RequiresVision()); break;
            case "empty": ExtractorAnswers(TextExtractionResult.Succeeded("  ", TextExtractionMethod.Native)); break;
        }

        var view = await RunAsync(world, playbookId, documentId);

        view.Phase.Should().Be(PlaybookRunPhase.Failed);
        view.FailureCategory.Should().Be(category);
        _executed.Should().BeEmpty();
    }

    [Theory(DisplayName = "5051: the start answers while the text is still being read; the starter's cancel, the time cap and a shutdown then end the run as they always do")]
    [InlineData("starter", PlaybookRunPhase.Cancelled, null)]
    [InlineData("cap", PlaybookRunPhase.Failed, PlaybookRunReasonCodes.TimeLimit)]
    [InlineData("shutdown", PlaybookRunPhase.Cancelled, PlaybookRunReasonCodes.HostStopping)]
    public async Task DetachedRun_StoppedWhileTheTextIsRead_EndsAsStopped(string stop, PlaybookRunPhase phase, string? reasonCode)
    {
        await using var world = await WorldAsync();
        var (playbookId, documentId) = Playbook(world, ExecutorType.AiAnalysis);
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ExtractorRuns(async ct =>
        {
            reading.SetResult();
            await release.Task.WaitAsync(ct);
            return TextExtractionResult.Failed("the service stopped answering", TextExtractionMethod.DocumentIntelligence);
        });

        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);

        started.Outcome.Should().Be(PlaybookRunStartOutcome.Started, "the text is read inside the run, not before the start answers");
        started.Run!.Phase.Should().Be(PlaybookRunPhase.Running);
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(15));
        switch (stop)
        {
            case "starter":
                (await PlaybookRunRecordStore.RequestCancelAsync(world.CallerContext(), started.Run.RunId, CancellationToken.None)).Should().BeTrue();
                release.SetResult();
                break;
            case "cap": world.Time.Advance(PlaybookRunLimits.MaxRunDuration); break;
            case "shutdown": world.Lifetime.StopApplication(); break;
        }

        var ended = await world.ReadFinishedAsync(started.Run.RunId);

        ended.Phase.Should().Be(phase);
        if (reasonCode is not null)
        {
            ended.ReasonCode.Should().Be(reasonCode);
        }

        _executed.Should().BeEmpty();
    }

    [Fact(DisplayName = "5051: a playbook whose nodes read no document never gets one (an AI completion node refuses a run with a document)")]
    public async Task DetachedRun_PlaybookThatReadsNoDocument_LoadsNothing()
    {
        await using var world = await WorldAsync();
        var (playbookId, documentId) = Playbook(world, ExecutorType.AiCompletion);

        var view = await RunAsync(world, playbookId, documentId);

        view.Phase.Should().Be(PlaybookRunPhase.Completed, view.ReasonCode);
        _executed.Should().ContainSingle().Which.Document.Should().BeNull();
        _documents.VerifyNoOtherCalls();
        _files.VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "5051: several documents for a playbook that reads one are refused with the reason, and nothing starts")]
    public async Task Tool_SeveralDocuments_ForAPlaybookThatReadsOne_IsRefused()
    {
        await using var world = await WorldAsync();
        var (playbookId, first) = Playbook(world, ExecutorType.AiAnalysis);

        var result = await world.RunToolAsync(
            world.CallerContext(), new { playbookId, documentIds = new[] { first, world.Host.ReadableDocument() }, idempotencyKey = "two-docs" });

        result.IsError.Should().BeTrue();
        JsonSerializer.Serialize(result).Should().Contain(PlaybookAuthorizationFilter.SingleDocumentRequiredReasonCode).And.Contain("one run for each document");
        world.Calls.Should().BeEmpty();
        world.Analyses.Verify(
            a => a.StartAsCallerAsync(It.IsAny<HttpContext?>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact(DisplayName = "5051: the refusal of several documents is logged with the caller and the count")]
    public async Task Authorization_SeveralDocuments_IsSingleDocumentRequired_AndLogged()
    {
        await using var world = await WorldAsync();
        var (playbookId, first) = Playbook(world, ExecutorType.AiAnalysis);

        var decision = await PlaybookAuthorizationFilter.AuthorizePlaybookRunAsync(
            world.CallerContext(), playbookId, [first, world.Host.ReadableDocument()], null, CancellationToken.None);

        decision.Outcome.Should().Be(PlaybookRunAuthorizationOutcome.SingleDocumentRequired);
        world.Logs.Entries.Should().ContainSingle(e => e.Contains(
            $"Playbook run REFUSED for caller {PlaybookRunWorld.CallerOid}: the playbook reads one document and 2 were given"));
    }

    [Theory(DisplayName = "5051: the same document twice, and several documents for a playbook that reads none, are still allowed")]
    [InlineData(ExecutorType.AiAnalysis, true)]
    [InlineData(ExecutorType.AiCompletion, false)]
    public async Task Authorization_OneDistinctDocument_OrNoDocumentRead_IsAllowed(ExecutorType type, bool sameDocument)
    {
        await using var world = await WorldAsync();
        var (playbookId, first) = Playbook(world, type);
        var second = sameDocument ? first : world.Host.ReadableDocument();

        var decision = await PlaybookAuthorizationFilter.AuthorizePlaybookRunAsync(
            world.CallerContext(), playbookId, [first, second], null, CancellationToken.None);

        decision.IsAllowed.Should().BeTrue(decision.ReasonCode);
    }

    [Fact(DisplayName = "5051: a document the caller may not read is still the uniform refusal, before the one-document rule")]
    public async Task Authorization_UnreadableSecondDocument_IsRecordAccessDenied()
    {
        await using var world = await WorldAsync();
        var (playbookId, first) = Playbook(world, ExecutorType.AiAnalysis);

        var decision = await PlaybookAuthorizationFilter.AuthorizePlaybookRunAsync(
            world.CallerContext(), playbookId, [first, Guid.NewGuid()], null, CancellationToken.None);

        decision.Outcome.Should().Be(PlaybookRunAuthorizationOutcome.RecordAccessDenied);
    }

    [Fact(DisplayName = "5051 REST: execute asks the run to load the document, and answers 400 for several documents")]
    public async Task RestExecute_AsksForTheDocument_AndRefusesSeveral()
    {
        await using var host = await PlaybookAuthHost.StartAsync();
        var playbookId = host.ReadOnlyPublicPlaybook();
        var documentId = host.ReadableDocument();
        host.RunSucceeds();

        var one = await host.SendAsync(Execute(playbookId, documentId));
        var two = await host.SendAsync(Execute(playbookId, documentId, host.ReadableDocument()));

        one.StatusCode.Should().Be(HttpStatusCode.OK);
        two.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        two.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = await two.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("errorCode").GetString().Should().Be(PlaybookAuthorizationFilter.SingleDocumentRequiredReasonCode);
        problem.GetProperty("title").GetString().Should().Be("Bad Request");
        problem.GetProperty("detail").GetString().Should().Be("This playbook analyzes one document at a time. Start one run for each document.");
        problem.GetProperty("type").GetString().Should().Be("https://tools.ietf.org/html/rfc7231#section-6.5.1");
        problem.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
        host.Orchestration.Verify(o => o.ExecuteAsync(
            It.Is<PlaybookRunRequest>(r => r.LoadDocument && r.DocumentIds.Single() == documentId), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()), Times.Once());
        host.Orchestration.Verify(o => o.ExecuteAsync(
            It.IsAny<PlaybookRunRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()), Times.Once());
    }

    [Theory(DisplayName = "5051: which nodes read the run's document")]
    [InlineData(ExecutorType.AiAnalysis, null, true, true)]
    [InlineData(ExecutorType.AiAnalysis, null, false, false)]
    [InlineData(ExecutorType.AiCompletion, null, true, false)]
    [InlineData(ExecutorType.DeliverToIndex, "{}", true, true)]
    [InlineData(ExecutorType.DeliverToIndex, """{"source":"document"}""", true, true)]
    [InlineData(ExecutorType.DeliverToIndex, """{"source":"content","contentVariable":"x"}""", true, false)]
    public void ReadsTheDocument_FollowsTheExecutorsOwnValidate(ExecutorType type, string? config, bool active, bool expected) =>
        PlaybookDocumentNeed.ReadsTheDocument([new PlaybookNodeDto { SprkExecutortype = type, ConfigJson = config, IsActive = active }])
            .Should().Be(expected);

    // ---- arrangement ---------------------------------------------------------------------------------------------------------------

    private static HttpRequestMessage Execute(Guid playbookId, params Guid[] documentIds)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/ai/playbooks/{playbookId}/execute")
        {
            Content = JsonContent.Create(new { documentIds }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        request.Headers.Add(PlaybookAuthzTestAuthHandler.CallerHeader, PlaybookRunWorld.CallerOid);
        return request;
    }

    private static async Task<PlaybookRunView> RunAsync(PlaybookRunWorld world, Guid playbookId, Guid documentId)
    {
        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        started.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        await world.ReadFinishedAsync(started.Run!.RunId);
        return (await world.Runs.ReadAsCallerAsync(world.CallerContext(), started.Run.RunId, CancellationToken.None))!;
    }

    /// <summary>The run world with the REAL engine behind the real runner; the detached run's services also hold the real document loader.</summary>
    private async Task<PlaybookRunWorld> WorldAsync()
    {
        var world = await PlaybookRunWorld.StartAsync();
        var loader = new AnalysisDocumentLoader(
            Mock.Of<IAnalysisDataverseService>(), _documents.Object, _files.Object, TestRecordContainerResolver.ForBusinessUnitContainers(_ => true),
            _extractor.Object, Mock.Of<ITenantCache>(), world.Accessor, Logger<AnalysisDocumentLoader>(world));
        var runServices = new ServiceCollection().AddSingleton(loader).AddSingleton<ITenantCache>(world.Cache).BuildServiceProvider();
        var engine = NewEngine(world);
        world.Engine
            .Setup(e => e.ExecuteAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .Returns((PlaybookRunRequest request, HttpContext http, CancellationToken ct) =>
            {
                http.RequestServices = runServices;
                return engine.ExecuteAsync(request, http, ct);
            });
        return world;
    }

    private PlaybookOrchestrationService NewEngine(PlaybookRunWorld world)
    {
        var handlers = new Mock<IToolHandlerRegistry>();
        handlers.Setup(r => r.GetHandler(Handler)).Returns(Mock.Of<IToolHandler>());
        var analysis = new AiAnalysisNodeExecutor(
            new ServiceCollection().AddSingleton(handlers.Object).BuildServiceProvider(), null!, Mock.Of<IRagService>(),
            NullLogger<AiAnalysisNodeExecutor>.Instance);

        var executors = new Mock<INodeExecutorRegistry>();
        executors.Setup(r => r.GetExecutor(ExecutorType.AiAnalysis)).Returns(Executor(analysis.Validate));
        executors.Setup(r => r.GetExecutor(ExecutorType.AiCompletion)).Returns(Executor(_ => NodeValidationResult.Success()));

        var scopes = new Mock<IScopeResolverService>();
        scopes.Setup(s => s.ResolveNodeScopesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResolvedScopes([], [], [new AnalysisTool { Id = Guid.NewGuid(), Name = "Analyze", Type = ToolType.Custom, HandlerClass = Handler }]));
        scopes.Setup(s => s.GetActionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => new AnalysisAction { Id = id, Name = "Analyze", SystemPrompt = "Test." });

        var insights = new Mock<IInsightsActionRouter>();
        insights.Setup(r => r.ResolveLayer1ActionAsync(It.IsAny<string?>(), It.IsAny<AnalysisAction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? _, AnalysisAction action, CancellationToken _) => action);
        insights.Setup(r => r.ResolveLayer2ActionAsync(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AnalysisAction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? _, string? _, AnalysisAction action, CancellationToken _) => InsightsLayer2RoutingResult.PassThrough(action));

        return new PlaybookOrchestrationService(
            world.Host.Nodes.Object, executors.Object, scopes.Object, Mock.Of<IAnalysisOrchestrationService>(), insights.Object,
            new TemplateEngine(NullLogger<TemplateEngine>.Instance), Logger<PlaybookOrchestrationService>(world));
    }

    private static ILogger<T> Logger<T>(PlaybookRunWorld world) => LoggerFactory.Create(b => b.AddProvider(world.Logs)).CreateLogger<T>();

    private INodeExecutor Executor(Func<NodeExecutionContext, NodeValidationResult> validate)
    {
        var executor = new Mock<INodeExecutor>();
        executor.Setup(x => x.Validate(It.IsAny<NodeExecutionContext>())).Returns(validate);
        executor.Setup(x => x.ExecuteAsync(It.IsAny<NodeExecutionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((NodeExecutionContext context, CancellationToken _) =>
            {
                _executed.Add(context);
                return new NodeOutput
                {
                    NodeId = context.Node.Id,
                    OutputVariable = context.Node.OutputVariable,
                    Success = true,
                    TextContent = "done",
                    Metrics = new NodeExecutionMetrics(),
                };
            });
        return executor.Object;
    }

    /// <summary>A public one-node playbook and a document the caller may read, with a .docx file behind it.</summary>
    private (Guid PlaybookId, Guid DocumentId) Playbook(PlaybookRunWorld world, ExecutorType type)
    {
        var playbookId = world.Host.ReadOnlyPublicPlaybook();
        world.Host.Nodes.Setup(n => n.GetNodesAsync(playbookId, It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new PlaybookNodeDto
            {
                Id = Guid.NewGuid(), PlaybookId = playbookId, Name = "Analyze", ActionId = Guid.NewGuid(), ToolIds = [Guid.NewGuid()],
                OutputVariable = "analysis", ExecutionOrder = 1, DependsOn = [], NodeType = NodeType.AIAnalysis, SprkExecutortype = type,
            },
        ]);
        var documentId = world.Host.ReadableDocument();
        DocumentRow(documentId);
        return (playbookId, documentId);
    }

    private void DocumentRow(Guid id, string? drive = Drive, string fileName = "contract.docx") =>
        _documents.Setup(d => d.GetDocumentAsync(id.ToString(), It.IsAny<CancellationToken>())).ReturnsAsync(new DocumentEntity
        {
            Id = id.ToString(),
            Name = "Contract",
            FileName = fileName,
            GraphDriveId = drive,
            GraphItemId = Item,
            Status = DocumentStatus.Active,
        });

    private void ExtractorAnswers(TextExtractionResult result) => ExtractorRuns(_ => Task.FromResult(result));

    private void ExtractorRuns(Func<CancellationToken, Task<TextExtractionResult>> extract) =>
        _extractor.Setup(e => e.ExtractAsync(
                It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((Stream _, string _, string? _, string? _, string? _, CancellationToken ct) => extract(ct));
}
