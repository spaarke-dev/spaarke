// Contract tests for POST /api/ai/chat/sessions/{sessionId}/messages when the message check gives no answer and the model calls
// capabilities and tools (KEEP path: endpoint-contract, ADR-038 §2). The host is ChatMessageStreamingFixture's, with the check switched on and
// faked; endpoint, agent factory, middleware, tool loop, capability tool, tool adapter, orchestrator and history
// manager are the production types.

using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Sprk.Bff.Api.Tests.Api.Ai;

public sealed class ChatUnansweredCheckContractTests : SharedHostTest<ChatUnansweredCheckHost>, IClassFixture<ChatUnansweredCheckHost>
{
    private const string Line = PromptShieldChatMiddleware.NotStartedMessage;

    private static readonly ChatUnansweredCheckHost.Call Reads = Capability(ChatUnansweredCheckHost.Reads);
    private static readonly ChatUnansweredCheckHost.Call Writes = Capability(ChatUnansweredCheckHost.Writes);

    /// <summary>One per test: the message rate limit counts per caller.</summary>
    private readonly string _caller = Guid.NewGuid().ToString();

    public ChatUnansweredCheckContractTests(ChatUnansweredCheckHost host)
        : base(host)
    {
    }

    [Fact]
    public async Task ACapabilityThatWrites_IsNotStarted_AndThePersonIsToldWhateverTheModelSays()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script("Let me do that.", [Writes], "All done.");

        var answer = await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer + " please file this");

        Fixture.Writing.Runs.Should().Be(0);
        Fixture.Model.Results.Should().Equal(BindingCapabilityTool.NotStarted);
        answer.Should().Be("Let me do that.\n\n" + Line + "\n\nAll done.");
        var stored = await ReadSessionAsync(sessionId);
        stored!.Messages[^1].Content.Should().Be(answer);
        (stored.Outputs ?? []).Should().BeEmpty();
        (stored.Gates ?? []).Should().BeEmpty();
    }

    [Fact]
    public async Task SeveralCapabilitiesThatAreNotStarted_GiveOneLine()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Writes, Writes], "All done.");

        var answer = await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);

        Fixture.Writing.Runs.Should().Be(0);
        Fixture.Model.Results.Should().HaveCount(2).And.AllBe(BindingCapabilityTool.NotStarted);
        answer.Should().Be(Line + "\n\nAll done.");
    }

    [Fact]
    public async Task AModelThatSaysNothing_LeavesTheLine()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Writes], null);

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Trim().Should().Be(Line);

        (await ReadSessionAsync(sessionId))!.Messages[^1].Content.Trim().Should().Be(Line);
    }

    [Fact]
    public async Task ACallInALaterRoundOfTheTurn_IsNotStartedEither_AndTheLineIsSaidOnce()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.ScriptRounds(null, [[Writes], [Writes]], "All done.");

        var answer = await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);

        Fixture.Writing.Runs.Should().Be(0);
        Fixture.Model.Rounds.Should().Be(3, "two rounds with a call, and the answer");
        Fixture.Model.Results.Should().HaveCount(2).And.AllBe(BindingCapabilityTool.NotStarted);
        answer.Should().Be(Line + "\n\nAll done.");
        (await ReadSessionAsync(sessionId))!.Messages[^1].Content.Should().Be(answer);
    }

    [Fact]
    public async Task OneThatReadsAndOneThatWrites_TheFirstRuns_AndTheLineIsSaidOnce()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Reads, Writes], "All done.");

        var answer = await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);

        Fixture.Reading.Runs.Should().Be(1);
        Fixture.Writing.Runs.Should().Be(0);
        Fixture.Model.Results.Should().HaveCount(2).And.ContainSingle(r => r == BindingCapabilityTool.NotStarted);
        answer.Should().Be(Line + "\n\nAll done.");
    }

    [Fact]
    public async Task AToolThatStoresAPin_StoresNothing_UntilTheCheckAnswers()
    {
        var sessionId = await CreateSessionAsync();
        var pin = Tool(ChatUnansweredCheckHost.PinTool, new() { ["action"] = "create", ["pinType"] = "user-preference", ["title"] = "Short answers" });
        Fixture.Model.Script(null, [pin], "Saved.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be(Line + "\n\nSaved.");
        Fixture.Model.Results.Should().Equal(BindingCapabilityTool.NotStarted);
        PinsStored().Should().Be(0);

        Fixture.CheckAnswers = true;
        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("Saved.");
        PinsStored().Should().Be(1);

        int PinsStored() => Fixture.Pins.Invocations.Count(i => i.Method.Name == nameof(IPinnedContextRepository.CreateAsync));
    }

    [Fact]
    public async Task AToolThatRunsThePlaybook_DoesNotRun_UntilTheCheckAnswers()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Tool(ChatUnansweredCheckHost.RerunTool)], "Done.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be(Line + "\n\nDone.");
        Fixture.Model.Results.Should().Equal(BindingCapabilityTool.NotStarted);

        Fixture.CheckAnswers = true;
        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("Done.");
        Fixture.Model.Results[^1].Should().Contain("no playbook context", "the handler ran, and this session has no playbook");
    }

    [Fact]
    public async Task AToolWhoseHandlerIsNotClassified_RunsOnlyWhenTheCheckAnswers()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Tool(ChatUnansweredCheckHost.UnlistedTool)], "Done.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be(Line + "\n\nDone.");
        Fixture.Handler.Runs.Should().Be(0);

        Fixture.CheckAnswers = true;
        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("Done.");
        Fixture.Handler.Runs.Should().Be(1);
    }

    [Fact]
    public async Task AToolThatOnlyReads_Runs()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(
            null, [Tool(ChatUnansweredCheckHost.DatesTool, new() { ["text"] = "The lease ends on March 3, 2027." })], "On March 3.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("On March 3.");

        Fixture.Model.Results.Should().ContainSingle().Which.Should().Contain("2027-03-03");
    }

    [Fact]
    public async Task AToolWhoseRowWrites_AsksForAConfirmation()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Tool(ChatUnansweredCheckHost.GatedTool)], "Please confirm.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("Please confirm.");

        Fixture.Handler.Runs.Should().Be(0);
        Fixture.Model.Results.Should().ContainSingle().Which.Should().NotBe(BindingCapabilityTool.NotStarted);
        (await ReadSessionAsync(sessionId))!.Gates.Should().ContainSingle(g => g.Status == PendingPlanManager.GateStatusPending);
    }

    [Fact]
    public async Task ACapabilityThatOnlyReads_Runs_AndThePersonIsToldNothing()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Reads], "Here it is.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("Here it is.");

        Fixture.Reading.Runs.Should().Be(1);
    }

    [Fact]
    public async Task TheSameMessageSentAgain_RunsWhenTheCheckAnswers()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Writes], "All done.");
        var message = ChatUnansweredCheckHost.NoAnswer + " please file this";
        await SendAsync(sessionId, message);
        Fixture.Writing.Runs.Should().Be(0);

        Fixture.CheckAnswers = true;
        (await SendAsync(sessionId, message)).Should().Be("All done.");

        Fixture.Writing.Runs.Should().Be(1);
    }

    private static ChatUnansweredCheckHost.Call Capability(string name) => Tool(BindingCapabilityTool.BuildFunctionName(name));

    private static ChatUnansweredCheckHost.Call Tool(string name, Dictionary<string, object?>? arguments = null) => new(name, arguments);

    private async Task<string> CreateSessionAsync()
    {
        using var scope = Fixture.Services.CreateScope();
        var session = await scope.ServiceProvider.GetRequiredService<ChatSessionManager>()
            .CreateSessionAsync(ChatMessageStreamingFixture.TenantId, _caller, documentId: null, playbookId: null, hostContext: null);
        return session.SessionId;
    }

    private async Task<ChatSession?> ReadSessionAsync(string sessionId)
    {
        using var scope = Fixture.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ChatSessionManager>()
            .GetSessionAsync(ChatMessageStreamingFixture.TenantId, sessionId);
    }

    /// <summary>Sends a message and returns the text of the answer's tokens.</summary>
    private async Task<string> SendAsync(string sessionId, string message)
    {
        using var client = Fixture.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "test-token");
        client.DefaultRequestHeaders.Add(StreamingFakeAuthHandler.CallerHeader, _caller);
        using var response = await client.PostAsJsonAsync($"/api/ai/chat/sessions/{sessionId}/messages", new { message });
        var frames = (await response.Content.ReadAsStringAsync()).Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(frame => JsonDocument.Parse(frame["data: ".Length..]).RootElement.Clone())
            .ToList();
        frames[^1].GetProperty("type").GetString().Should().Be("done");
        return string.Concat(frames.Where(f => f.GetProperty("type").GetString() == "token")
            .Select(f => f.GetProperty("content").GetString()));
    }
}

/// <summary>One host for the class, with the message check switched on, and two coded capabilities and some tools in the catalog.</summary>
public sealed class ChatUnansweredCheckHost : ISharedHostFixture, IDisposable
{
    /// <summary>In a message: the check gives no answer, unless <see cref="CheckAnswers"/>.</summary>
    public const string NoAnswer = "WITHOUT-AN-ANSWER";

    public const string Reads = "reads-double";
    public const string Writes = "writes-double";

    public const string PinTool = "manage_pinned_context";
    public const string RerunTool = "analysis_rerun";
    public const string DatesTool = "extract_dates";
    public const string UnlistedTool = "unlisted_tool";
    public const string GatedTool = "gated_tool";

    private readonly ChatMessageStreamingFixture _base = new();
    private readonly WebApplicationFactory<Program> _host;

    public ChatUnansweredCheckHost()
    {
        Binding[] bindings = [BindingOf(Reads), BindingOf(Writes)];
        _host = _base.WithWebHostBuilder(builder =>
        {
            builder.UseSetting(PromptShieldChatMiddleware.ChatPipelineEnabledConfigKey, "true");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPromptShieldService>();
                services.AddSingleton<IPromptShieldService>(new Shield(this));
                services.RemoveAll<IChatClient>();
                services.AddSingleton<IChatClient>(new ChatClientBuilder(Model).UseFunctionInvocation().Build());
                services.AddScoped<ICodedWorkflow>(_ => Reading);
                services.AddScoped<ICodedWorkflow>(_ => Writing);

                var scopes = new Mock<IScopeResolverService>(MockBehavior.Loose);
                scopes.Setup(s => s.GetActionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((Guid id, CancellationToken _) => new AnalysisAction { Id = id, Name = "Coded double" });
                services.RemoveAll<IScopeResolverService>();
                services.AddSingleton(scopes.Object);

                var routing = new Mock<IConsumerRoutingService>(MockBehavior.Loose);
                routing.Setup(r => r.ListTextProjectableBindingsAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(bindings);
                routing.Setup(r => r.GetBindingByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((Guid id, CancellationToken _) => bindings.SingleOrDefault(b => b.BindingId == id));
                services.RemoveAll<IConsumerRoutingService>();
                services.AddSingleton(routing.Object);

                services.AddScoped<IToolHandler>(_ => Handler);
                services.RemoveAll<IPinnedContextRepository>();
                services.AddSingleton(Pins.Object);
                var tools = new Mock<AnalysisToolService>(
                    MockBehavior.Loose,
                    new HttpClient { BaseAddress = new Uri("https://test.crm.dynamics.com/api/data/v9.2/") },
                    new ConfigurationBuilder().AddInMemoryCollection(
                        new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com" }).Build(),
                    Mock.Of<TokenCredential>(),
                    Mock.Of<ILogger<AnalysisToolService>>());
                tools.Setup(s => s.ListToolsAsync(It.IsAny<ScopeListOptions>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new ScopeListResult<AnalysisTool>
                    {
                        Items =
                        [
                            Row(PinTool, nameof(ManagePinnedContextHandler)),
                            Row(RerunTool, nameof(AnalysisExecutionHandler), ToolSideEffectClass.Read) with { Configuration = """{"method":"rerun"}""" },
                            Row(DatesTool, nameof(DateExtractorHandler)),
                            Row(UnlistedTool, HandlerDouble.Id, ToolSideEffectClass.Read),
                            Row(GatedTool, HandlerDouble.Id, ToolSideEffectClass.Write),
                        ],
                    });
                services.RemoveAll<AnalysisToolService>();
                services.AddScoped(_ => tools.Object);
            });
        });

        SharedHost = new SharedHostFixture(GetType());
        SharedHost.Register(() =>
        {
            Reading.Runs = 0;
            Writing.Runs = 0;
            CheckAnswers = false;
            Handler.Runs = 0;
            Pins.Invocations.Clear();
            Model.Results.Clear();
            Model.Rounds = 0;
        });
    }

    public SharedHostFixture SharedHost { get; }

    public ToolCallingModel Model { get; } = new();

    public WorkflowDouble Reading { get; } = new(Reads, onlyReads: true);

    public WorkflowDouble Writing { get; } = new(Writes, onlyReads: false);

    /// <summary>A tool handler that <see cref="ChatToolHandlerReads"/> does not list.</summary>
    public HandlerDouble Handler { get; } = new();

    public Mock<IPinnedContextRepository> Pins { get; } = new();

    public bool CheckAnswers { get; set; }

    public IServiceProvider Services => _host.Services;

    public HttpClient CreateClient() => _host.CreateClient();

    public void Dispose()
    {
        _host.Dispose();
        _base.Dispose();
    }

    private static Binding BindingOf(string name) => new()
    {
        BindingId = Guid.NewGuid(),
        ConsumerType = name,
        ActionId = Guid.NewGuid(),
        ActionKind = ActionKind.Coded,
        WorkflowClass = name,
        Disposition = BindingDisposition.Informational,
        ToolDescription = "A capability of the test.",
    };

    private static AnalysisTool Row(string name, string handler, ToolSideEffectClass? sideEffectClass = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Description = "A tool of the test.",
        HandlerClass = handler,
        AvailableInContexts = ToolAvailabilityContext.Chat,
        JsonSchema = """{"type":"object","properties":{"text":{"type":"string"}}}""",
        OwnerType = ScopeOwnerType.System,
        SideEffectClass = sideEffectClass,
    };

    private sealed class Shield(ChatUnansweredCheckHost host) : IPromptShieldService
    {
        public Task<PromptShieldResult> ScanAsync(PromptShieldRequest request, CancellationToken ct = default) =>
            Task.FromResult(!host.CheckAnswers && request.UserMessage.Contains(NoAnswer, StringComparison.Ordinal)
                ? PromptShieldResult.FailOpen(1)
                : PromptShieldResult.Safe(1));
    }

    public sealed class WorkflowDouble(string classRef, bool onlyReads) : ICodedWorkflow
    {
        public int Runs { get; set; }

        public string WorkflowClassRef => classRef;

        public bool PutsArgumentsInPrompt => false;

        public bool OnlyReads => onlyReads;

        public Task<object?> ExecuteAsync(CodedWorkflowContext context, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult<object?>(new { ok = true });
        }
    }

    public sealed class HandlerDouble : IToolHandler
    {
        public const string Id = "HandlerOfTheTest";

        public int Runs { get; set; }

        public string HandlerId => Id;

        public ToolHandlerMetadata Metadata { get; } = new("Handler of the test", "Counts its runs.", "1.0.0", ["text/plain"], []);

        public IReadOnlyList<ToolType> SupportedToolTypes { get; } = [ToolType.Custom];

        public InvocationContextKind SupportedInvocationContexts => InvocationContextKind.Chat;

        public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool) => ToolValidationResult.Failure("Chat only.");

        public Task<ToolResult> ExecuteAsync(ToolExecutionContext context, AnalysisTool tool, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ToolValidationResult ValidateChat(ChatInvocationContext context, AnalysisTool tool) => ToolValidationResult.Success();

        public Task<ToolResult> ExecuteChatAsync(ChatInvocationContext context, AnalysisTool tool, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult(ToolResult.Ok(HandlerId, tool.Id, tool.Name, new { ok = true }, "Ran."));
        }
    }

    /// <summary>One call of the model: the name of a function, and its arguments.</summary>
    public sealed record Call(string Name, Dictionary<string, object?>? Arguments);

    /// <summary>A model that makes the scripted calls, round by round, and answers when it has the results of the last.</summary>
    public sealed class ToolCallingModel : IChatClient
    {
        private string? _before;
        private Call[][] _rounds = [];
        private string? _after;

        /// <summary>What the calls returned to the model.</summary>
        public List<string> Results { get; } = [];

        /// <summary>How often the model was asked.</summary>
        public int Rounds { get; set; }

        public void Script(string? before, Call[] calls, string? after) => ScriptRounds(before, [calls], after);

        public void ScriptRounds(string? before, Call[][] rounds, string? after) => (_before, _rounds, _after) = (before, rounds, after);

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<AiChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            Rounds++;
            var results = messages.Reverse().TakeWhile(m => m.Role != ChatRole.User).Where(m => m.Role == ChatRole.Tool).ToList();
            if (results.Count > 0)
            {
                Results.AddRange(results[0].Contents.OfType<FunctionResultContent>().Select(r => r.Result!.ToString()!));
            }

            var text = results.Count == 0 ? _before : results.Count == _rounds.Length ? _after : null;
            if (text is not null)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, text);
            }

            if (results.Count < _rounds.Length)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant,
                    [.. _rounds[results.Count].Select((c, n) => (AIContent)new FunctionCallContent($"call-{results.Count}-{n}", c.Name, c.Arguments))]);
            }
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<AiChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("A turn streams its answer.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
