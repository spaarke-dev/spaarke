// Contract tests for POST /api/ai/chat/sessions/{sessionId}/messages when the message check gives no answer and the model calls
// capabilities (KEEP path: endpoint-contract, ADR-038 §2). The host is ChatMessageStreamingFixture's, with the check switched on and
// faked; endpoint, agent factory, middleware, tool loop, capability tool, orchestrator and history manager are the production types.

using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Sprk.Bff.Api.Tests.Api.Ai;

public sealed class ChatUnansweredCheckContractTests : SharedHostTest<ChatUnansweredCheckHost>, IClassFixture<ChatUnansweredCheckHost>
{
    private const string Line = PromptShieldChatMiddleware.NotStartedMessage;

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
        Fixture.Model.Script("Let me do that.", [ChatUnansweredCheckHost.Writes], "All done.");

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
        Fixture.Model.Script(null, [ChatUnansweredCheckHost.Writes, ChatUnansweredCheckHost.Writes], "All done.");

        var answer = await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);

        Fixture.Writing.Runs.Should().Be(0);
        Fixture.Model.Results.Should().HaveCount(2).And.AllBe(BindingCapabilityTool.NotStarted);
        answer.Should().Be(Line + "\n\nAll done.");
    }

    [Fact]
    public async Task AModelThatSaysNothing_LeavesTheLine()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [ChatUnansweredCheckHost.Writes], null);

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Trim().Should().Be(Line);

        (await ReadSessionAsync(sessionId))!.Messages[^1].Content.Trim().Should().Be(Line);
    }

    [Fact]
    public async Task ACapabilityThatOnlyReads_Runs_AndThePersonIsToldNothing()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [ChatUnansweredCheckHost.Reads], "Here it is.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("Here it is.");

        Fixture.Reading.Runs.Should().Be(1);
    }

    [Fact]
    public async Task TheSameMessageSentAgain_RunsWhenTheCheckAnswers()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [ChatUnansweredCheckHost.Writes], "All done.");
        var message = ChatUnansweredCheckHost.NoAnswer + " please file this";
        await SendAsync(sessionId, message);
        Fixture.Writing.Runs.Should().Be(0);

        Fixture.CheckAnswers = true;
        (await SendAsync(sessionId, message)).Should().Be("All done.");

        Fixture.Writing.Runs.Should().Be(1);
    }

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

/// <summary>One host for the class, with the message check switched on and two coded capabilities in the catalog.</summary>
public sealed class ChatUnansweredCheckHost : ISharedHostFixture, IDisposable
{
    /// <summary>In a message: the check gives no answer, unless <see cref="CheckAnswers"/>.</summary>
    public const string NoAnswer = "WITHOUT-AN-ANSWER";

    public const string Reads = "reads-double";
    public const string Writes = "writes-double";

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
            });
        });

        SharedHost = new SharedHostFixture(GetType());
        SharedHost.Register(() =>
        {
            Reading.Runs = 0;
            Writing.Runs = 0;
            CheckAnswers = false;
            Model.Results.Clear();
        });
    }

    public SharedHostFixture SharedHost { get; }

    public ToolCallingModel Model { get; } = new();

    public WorkflowDouble Reading { get; } = new(Reads, onlyReads: true);

    public WorkflowDouble Writing { get; } = new(Writes, onlyReads: false);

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

    /// <summary>A model that calls the scripted capabilities, and answers when it has their results.</summary>
    public sealed class ToolCallingModel : IChatClient
    {
        private string? _before;
        private string[] _capabilities = [];
        private string? _after;

        /// <summary>What the capabilities returned to the model.</summary>
        public List<string> Results { get; } = [];

        public void Script(string? before, string[] capabilities, string? after) =>
            (_before, _capabilities, _after) = (before, capabilities, after);

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<AiChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            var results = messages.Last().Contents.OfType<FunctionResultContent>().ToList();
            if (results.Count > 0)
            {
                Results.AddRange(results.Select(r => r.Result!.ToString()!));
                if (_after is not null)
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, _after);
                }

                yield break;
            }

            if (_before is not null)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, _before);
            }

            yield return new ChatResponseUpdate(ChatRole.Assistant,
                [.. _capabilities.Select((c, i) => (AIContent)new FunctionCallContent($"call-{i}", BindingCapabilityTool.BuildFunctionName(c)))]);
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
