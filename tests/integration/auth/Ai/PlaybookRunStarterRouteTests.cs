// Every route for a playbook run asks for its starter (ADR-008): the run routes over a run that is still running in the engine's memory.
//
// WHAT IS REAL: the run routes (MapPlaybookRunEndpoints), PlaybookOrchestrationService, PlaybookRunRecordStore (the one read decision) and
// DetachedPlaybookRunner (the cancel route's facade). The host holds ONE engine instance, so a run started here is in memory for every request.
// SUBSTITUTED at the boundaries only: the Dataverse seam (InMemoryDataverse), the shared cache, the node and scope readers and the node executor.
// KEEP path: auth (who may read or stop a run).

using System.Net;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Insights.Routing;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Api.Ai;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Xunit;
using InMemoryDataverse = Sprk.Bff.Api.Tests.Integration.DataMutation.PlaybookRuns.PlaybookRunPersistenceTests.InMemoryDataverse;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

/// <summary>Every route for a playbook run asks for its starter: status, stream, detail and cancel, for a run in memory.</summary>
public sealed class PlaybookRunStarterRouteTests
{
    private const string StarterOid = "0a5e0408-0000-4000-8000-000000000001";
    private const string OtherOid = "0a5e0408-0000-4000-8000-000000000002";
    private const string AdminOid = "0a5e0408-0000-4000-8000-000000000003";
    private static readonly Guid StarterSystemUserId = Guid.Parse("5a5e0408-0000-4000-8000-000000000001");
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    /// <summary>The four run routes: method, and the path after the run id.</summary>
    public static TheoryData<string, string, bool> RunRoutes()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var stored in new[] { false, true })
        {
            data.Add("GET", "", stored);
            data.Add("GET", "/stream", stored);
            data.Add("GET", "/detail", stored);
            data.Add("POST", "/cancel", stored);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RunRoutes))]
    public async Task RunRoute_AnotherPersonsRunningRun_AnswersAsAnUnknownRunId(string method, string suffix, bool stored)
    {
        await using var world = await StarterWorld.StartAsync(stored);
        var runId = await world.StartPersonRunAsync();

        await AssertAnswersAsUnknownAsync(world, method, suffix, runId, OtherOid);

        world.Cache.Writes.Should().BeEmpty("no stop is recorded for a run the caller did not start");
        (await world.SendAsync("GET", runId, "", StarterOid)).Body.Should().Contain("\"runId\"", "the run is still its starter's");
    }

    [Theory]
    [MemberData(nameof(RunRoutes))]
    public async Task RunRoute_TheStartersOwnRunningRun_Answers(string method, string suffix, bool stored)
    {
        await using var world = await StarterWorld.StartAsync(stored);
        var runId = await world.StartPersonRunAsync();

        var (status, body) = await world.SendAsync(method, runId, suffix, StarterOid);

        status.Should().Be(HttpStatusCode.OK);
        if (suffix == "/cancel")
        {
            body.Should().Contain("\"cancelled\":true");
            world.Cache.Writes.Should().ContainSingle().Which.Should().Contain(runId.ToString("D"));
        }
        else
        {
            body.Should().Contain(runId.ToString("D")).And.Contain(world.PlaybookId.ToString("D"));
        }
    }

    [Theory]
    [MemberData(nameof(RunRoutes))]
    public async Task RunRoute_ARunNoPersonStarted_AnswersEveryCallerAsAnUnknownRunId(string method, string suffix, bool stored)
    {
        // The run targets the starter's systemuser, but no person started it, and its row is not recorded (the System-run switch is off).
        await using var world = await StarterWorld.StartAsync(stored);
        var runId = await world.StartSystemRunAsync();

        await AssertAnswersAsUnknownAsync(world, method, suffix, runId, StarterOid);
        await AssertAnswersAsUnknownAsync(world, method, suffix, runId, OtherOid);
    }

    [Fact]
    public async Task RunRoutes_AnAdministrator_ReadsARunningRunByTheStoredRunRule_AndNeverCancelsIt()
    {
        await using var world = await StarterWorld.StartAsync(stored: true);
        var runId = await world.StartPersonRunAsync();

        (await world.SendAsync("GET", runId, "", AdminOid)).Status.Should().Be(HttpStatusCode.OK);
        (await world.SendAsync("GET", runId, "/detail", AdminOid)).Status.Should().Be(HttpStatusCode.OK);

        await AssertAnswersAsUnknownAsync(world, "POST", "/cancel", runId, AdminOid);
        world.Cache.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task RunRoutes_AnAdministrator_OfARunningRunWithNoStoredRow_AnswerAsAnUnknownRunId()
    {
        await using var world = await StarterWorld.StartAsync(stored: false);
        var runId = await world.StartPersonRunAsync();

        await AssertAnswersAsUnknownAsync(world, "GET", "", runId, AdminOid);
        await AssertAnswersAsUnknownAsync(world, "GET", "/detail", runId, AdminOid);
    }

    [Theory]
    [InlineData(OtherOid)]
    [InlineData(null)]
    public async Task Engine_CancelAsync_ByAnyoneButTheStarter_IsTheUnknownRunAnswer_AndTheRunGoesOn(string? callerOid)
    {
        await using var world = await StarterWorld.StartAsync(stored: false);
        var runId = await world.StartPersonRunAsync();
        var accessor = new HttpContextAccessor { HttpContext = callerOid is null ? null : StarterWorld.CallerContext(callerOid) };

        (await world.Engine.CancelAsync(runId, CancellationToken.None)).Should().BeFalse();
        world.RunToken.IsCancellationRequested.Should().BeFalse();

        accessor.HttpContext = StarterWorld.CallerContext(StarterOid);
        (await world.Engine.CancelAsync(runId, CancellationToken.None)).Should().BeTrue("the starter stops their own run");
        world.RunToken.IsCancellationRequested.Should().BeTrue();
    }

    [Theory]
    [InlineData(StarterOid, 1)]
    [InlineData(OtherOid, 0)]
    [InlineData(null, 0)]
    public async Task Engine_GetRunHistoryAsync_ListsTheRunsTheCallerStarted(string? callerOid, int expected)
    {
        await using var world = await StarterWorld.StartAsync(stored: false);
        await world.StartPersonRunAsync();
        new HttpContextAccessor().HttpContext = callerOid is null ? null : StarterWorld.CallerContext(callerOid);

        var history = await world.Engine.GetRunHistoryAsync(world.PlaybookId);

        history.Items.Should().HaveCount(expected);
        history.TotalCount.Should().Be(expected);
    }

    [Fact]
    public async Task Engine_TheRunNamesItsStarter_FromTheFirstMomentItCanBeFound()
    {
        await using var world = await StarterWorld.StartAsync(stored: false);
        var accessor = new HttpContextAccessor();
        PlaybookRunStatus? starters = null;
        PlaybookRunStatus? others = null;
        var looked = false;

        // The node read is the engine's first step after the run enters its run map, before any event names the run.
        world.OnFirstStep = async () =>
        {
            accessor.HttpContext = StarterWorld.CallerContext(StarterOid);
            var history = await world.Engine.GetRunHistoryAsync(world.PlaybookId);
            var runId = history.Items.Should().ContainSingle().Subject.RunId;
            starters = await world.Engine.GetRunStatusAsync(runId, CancellationToken.None);
            accessor.HttpContext = StarterWorld.CallerContext(OtherOid);
            others = await world.Engine.GetRunStatusAsync(runId, CancellationToken.None);
            looked = true;
        };

        await world.StartPersonRunAsync();

        looked.Should().BeTrue();
        starters.Should().NotBeNull();
        starters!.StartedByOid.Should().Be(StarterOid);
        starters.State.Should().Be(PlaybookRunState.Pending, "the look is before the run's first event");
        others.Should().BeNull();
    }

    /// <summary>The same status, content type and body as an id no run has, once each answer's own run id is taken out.</summary>
    private static async Task AssertAnswersAsUnknownAsync(StarterWorld world, string method, string suffix, Guid runId, string callerOid)
    {
        var unknownId = Guid.NewGuid();
        var unknown = await world.SendAsync(method, unknownId, suffix, callerOid);
        var answer = await world.SendAsync(method, runId, suffix, callerOid);

        unknown.Status.Should().Be(HttpStatusCode.NotFound);
        answer.Status.Should().Be(unknown.Status);
        Comparable(answer.Body, runId).Should().Be(Comparable(unknown.Body, unknownId));
        Comparable(answer.Body, runId).Should().Contain("Run {run} not found");
    }

    /// <summary>A problem body without the run id and the per-request trace id.</summary>
    private static string Comparable(string body, Guid runId)
    {
        var problem = JsonSerializer.Deserialize<SortedDictionary<string, JsonElement>>(body)!;
        problem.Remove("traceId");
        return JsonSerializer.Serialize(problem).Replace(runId.ToString("D"), "{run}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>One host over the run routes with one engine, and a run parked inside its only node.</summary>
    private sealed class StarterWorld : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource<(Guid RunId, CancellationToken Token)> _nodeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private PlaybookRouteAuthorizationContractTests.PlaybookAuthHost _host = null!;
        private Task _run = Task.CompletedTask;

        public Guid PlaybookId { get; } = Guid.NewGuid();

        public PlaybookRunWorld.RecordingTenantCache Cache { get; } = new();

        public PlaybookOrchestrationService Engine { get; private set; } = null!;

        public CancellationToken RunToken { get; private set; }

        /// <summary>Runs inside the engine's first step of a run (the node read).</summary>
        public Func<Task>? OnFirstStep { get; set; }

        public static async Task<StarterWorld> StartAsync(bool stored)
        {
            var world = new StarterWorld();
            var rows = new InMemoryDataverse();
            rows.Seed(new Entity(PlaybookRunRecordStore.SystemUserEntity, StarterSystemUserId)
            {
                [PlaybookRunRecordStore.SystemUserOidColumn] = Guid.Parse(StarterOid),
            });

            var accessor = new HttpContextAccessor();
            var store = stored ? new PlaybookRunRecordStore(rows, httpContextAccessor: accessor) : null;
            world.Engine = world.NewEngine(store, accessor);
            world._host = await PlaybookRouteAuthorizationContractTests.PlaybookAuthHost.StartAsync(services =>
            {
                services.AddHttpContextAccessor();
                services.AddAuthorization(o => o.AddPolicy(PlaybookRunRecordStore.AdminPolicy, p => p.RequireClaim("oid", AdminOid)));
                services.AddSingleton<IPlaybookOrchestrationService>(world.Engine);
                if (store is not null)
                {
                    services.AddSingleton(store);
                }

                services.AddSingleton<ITenantCache>(world.Cache);
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton(Mock.Of<IAnalysisStartAi>());
                services.AddSingleton<IPlaybookRunAi, DetachedPlaybookRunner>();
            });
            return world;
        }

        private PlaybookOrchestrationService NewEngine(PlaybookRunRecordStore? store, IHttpContextAccessor accessor)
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
            var action = new AnalysisAction { Id = node.ActionId, Name = node.Name, SystemPrompt = "Test." };

            var nodes = new Mock<INodeService>();
            nodes.Setup(n => n.GetNodesAsync(PlaybookId, It.IsAny<CancellationToken>())).Returns(async () =>
            {
                if (OnFirstStep is { } look)
                {
                    await look();
                }

                return new[] { node };
            });
            var scopes = new Mock<IScopeResolverService>();
            scopes.Setup(s => s.ResolveNodeScopesAsync(node.Id, It.IsAny<CancellationToken>())).ReturnsAsync(new ResolvedScopes([], [], []));
            scopes.Setup(s => s.GetActionAsync(node.ActionId, It.IsAny<CancellationToken>())).ReturnsAsync(action);
            var router = new Mock<IInsightsActionRouter>();
            router.Setup(r => r.ResolveLayer1ActionAsync(It.IsAny<string?>(), It.IsAny<AnalysisAction>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string? _, AnalysisAction a, CancellationToken _) => a);
            router.Setup(r => r.ResolveLayer2ActionAsync(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AnalysisAction>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string? _, string? _, AnalysisAction a, CancellationToken _) => InsightsLayer2RoutingResult.PassThrough(a));

            // The node never finishes on its own, so the run stays Running until the test (or the run's own stop) ends it.
            var executor = new Mock<INodeExecutor>();
            executor.Setup(x => x.Validate(It.IsAny<NodeExecutionContext>())).Returns(NodeValidationResult.Success());
            executor.Setup(x => x.ExecuteAsync(It.IsAny<NodeExecutionContext>(), It.IsAny<CancellationToken>()))
                .Returns(async (NodeExecutionContext ctx, CancellationToken ct) =>
                {
                    _nodeStarted.TrySetResult((ctx.RunId, ct));
                    await Task.Delay(Timeout.Infinite, ct);
                    return NodeOutput.Ok(ctx.Node.Id, ctx.Node.OutputVariable, data: null);
                });
            var registry = new Mock<INodeExecutorRegistry>();
            registry.Setup(r => r.GetExecutor(ExecutorType.AiAnalysis)).Returns(executor.Object);

            return new PlaybookOrchestrationService(
                nodes.Object,
                registry.Object,
                scopes.Object,
                Mock.Of<IAnalysisOrchestrationService>(),
                router.Object,
                new TemplateEngine(NullLogger<TemplateEngine>.Instance),
                NullLogger<PlaybookOrchestrationService>.Instance,
                contextEventEmitter: null,
                runRecordStore: store,
                httpContextAccessor: accessor);
        }

        /// <summary>Starts a run as <see cref="StarterOid"/> and returns once its node is running.</summary>
        public Task<Guid> StartPersonRunAsync()
        {
            var caller = CallerContext(StarterOid);
            caller.RequestAborted = _stop.Token;
            return StartAsync(Engine.ExecuteAsync(
                new PlaybookRunRequest { PlaybookId = PlaybookId, DocumentIds = [Guid.NewGuid()], RunUserId = StarterSystemUserId }, caller, _stop.Token));
        }

        /// <summary>Starts a run as a job does (no person, no request) and returns once its node is running.</summary>
        public Task<Guid> StartSystemRunAsync() =>
            StartAsync(Engine.ExecuteAppOnlyAsync(
                new PlaybookRunRequest
                {
                    PlaybookId = PlaybookId,
                    DocumentIds = [],
                    StartedBy = PlaybookRunStartedBy.System,
                    Parameters = new Dictionary<string, string> { ["userId"] = StarterSystemUserId.ToString("D") },
                },
                "tenant-408",
                _stop.Token));

        private async Task<Guid> StartAsync(IAsyncEnumerable<PlaybookStreamEvent> events)
        {
            _run = Task.Run(async () =>
            {
                await foreach (var _ in events)
                {
                }
            });
            var first = await Task.WhenAny(_nodeStarted.Task, _run).WaitAsync(HangGuard);
            first.Should().BeSameAs(_nodeStarted.Task, "the run parks in its node");
            (var runId, RunToken) = await _nodeStarted.Task;
            return runId;
        }

        public async Task<(HttpStatusCode Status, string Body)> SendAsync(string method, Guid runId, string suffix, string callerOid)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), $"/api/ai/playbooks/runs/{runId:D}{suffix}");
            request.Headers.Add(PlaybookAuthzTestAuthHandler.CallerHeader, callerOid);
            using var response = await _host.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        public static DefaultHttpContext CallerContext(string oid) => new()
        {
            TraceIdentifier = "trace-run-starter",
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", oid)], "TestAuth")),
        };

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try
            {
                await _run.WaitAsync(HangGuard);
            }
            catch (OperationCanceledException)
            {
                // The test ended the parked run.
            }

            await _host.DisposeAsync();
            _stop.Dispose();
        }
    }
}
