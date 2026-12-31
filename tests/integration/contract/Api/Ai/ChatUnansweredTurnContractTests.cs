// Contract tests for POST /api/ai/chat/sessions/{sessionId}/messages when a turn is not answered: no model step runs
// after it (KEEP path: endpoint-contract, ADR-038 §2). The host is ChatMessageStreamingFixture's, with the prompt check
// switched on and faked; endpoint, agent factory, middleware, suggestion service and history manager are the production types.

using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Ai;

public sealed class ChatUnansweredTurnContractTests : SharedHostTest<ChatUnansweredTurnHost>, IClassFixture<ChatUnansweredTurnHost>
{
    private const string Marker = ChatUnansweredTurnHost.Marker;

    /// <summary>One per test: the message rate limit counts per caller.</summary>
    private readonly string _caller = Guid.NewGuid().ToString();

    public ChatUnansweredTurnContractTests(ChatUnansweredTurnHost host)
        : base(host)
    {
    }

    [Theory]
    [InlineData(Marker + " typed text", "An ordinary file.")]
    [InlineData("What does the file say?", "The first page. " + Marker)]
    public async Task ATurnThatIsNotAnswered_RunsNoModelStep_AndKeepsTheMessageAndTheReply(string message, string fileText)
    {
        var sessionId = await CreateSessionAsync();

        var events = await SendAsync(sessionId, message, fileText);

        events.Should().Equal("typing_start", "token", "typing_end", "done");
        Fixture.ChatCalls.Should().Be(0);
        Fixture.Actions.Invocations.Should().BeEmpty();
        Fixture.Completions.Invocations.Should().BeEmpty();

        var stored = await ReadSessionAsync(sessionId);
        stored!.Messages.Select(m => m.Content).Should().Equal(message, PromptShieldChatMiddleware.InjectionBlockedMessage);
        stored.Messages.Should().OnlyContain(m => m.Unanswered);
        stored.Title.Should().Be("New conversation");
    }

    [Fact]
    public async Task AnAnsweredTurn_GetsSuggestionsAndATitleFromTheModel()
    {
        var sessionId = await CreateSessionAsync();

        var events = await SendAsync(sessionId, "What does the file say?", "An ordinary file.");

        events.Should().Equal("typing_start", "token", "token", "typing_end", "suggestions", "done");
        Fixture.ChatCalls.Should().Be(1);
        Fixture.Actions.Invocations.Should().ContainSingle();
        Fixture.Completions.Invocations.Should().ContainSingle();
        (await ReadSessionAsync(sessionId))!.Title.Should().Be(ChatUnansweredTurnHost.ModelTitle);
    }

    [Fact]
    public async Task AnAttachedTextThatIsNotCheckedInFull_ReachesNoModelStep_AndTheUserIsTold()
    {
        var sessionId = await CreateSessionAsync();

        var events = await SendAsync(sessionId, "What does the file say?", new string('x', 700_000) + "THE-END");

        events.Should().EndWith("done").And.Contain("suggestions");
        Fixture.ChatCalls.Should().Be(1);
        string.Join("\n", Fixture.LastChatInput).Should().Contain("What does the file say?").And.Contain("file.txt")
            .And.NotContain("xxx").And.NotContain("THE-END");
        JsonSerializer.Serialize(Fixture.Actions.Invocations.Concat(Fixture.Completions.Invocations)
            .SelectMany(i => i.Arguments).Where(a => a is string or BoundInputs)).Should().NotContain("xxx");
        var lead = SessionFileTextCheck.NotInFullNote("file.txt") + "\n\n";
        var stored = (await ReadSessionAsync(sessionId))!.Messages;
        stored.Select(m => m.Content).Should().Equal("What does the file say?", lead + "An answer.");
        stored.Select(m => m.PlainLength).Should().Equal(0, lead.Length);

        // The note's token and the history say that the note is plain words; nothing else does.
        _lastFrames.Where(f => f.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("plainWords", out _))
            .Should().ContainSingle().Which.GetProperty("content").GetString().Should().Be(lead);
        using var client = SignedInClient();
        using var history = JsonDocument.Parse(await client.GetStringAsync($"/api/ai/chat/sessions/{sessionId}/history"));
        var messages = history.RootElement.GetProperty("messages").EnumerateArray().ToList();
        messages[0].TryGetProperty("plainLength", out _).Should().BeFalse();
        messages[1].GetProperty("plainLength").GetInt32().Should().Be(lead.Length);
        messages[1].GetProperty("content").GetString().Should().Be(lead + "An answer.");
    }

    [Fact]
    public async Task ATypedMessageThatIsNotCheckedInFull_IsNotAnswered()
    {
        var sessionId = await CreateSessionAsync();

        (await SendAsync(sessionId, new string('x', 700_000), "An ordinary file.")).Should().NotContain("suggestions");

        Fixture.ChatCalls.Should().Be(0);
        var stored = await ReadSessionAsync(sessionId);
        stored!.Messages.Should().OnlyContain(m => m.Unanswered);
        stored.Messages[^1].Content.Should().Be(PromptShieldChatMiddleware.MessageTooLongMessage);
    }

    [Fact]
    public async Task AnAnsweredTurnAfterOneThatIsNot_GetsSuggestions()
    {
        var sessionId = await CreateSessionAsync();
        await SendAsync(sessionId, Marker, "An ordinary file.");

        var events = await SendAsync(sessionId, "What does the file say?", "An ordinary file.");

        events.Should().Contain("suggestions");
        Fixture.Actions.Invocations.Should().ContainSingle();
    }

    [Fact]
    public async Task ALaterTurn_SendsTheAnsweredTurnsToTheModel_AndNotTheOthers()
    {
        var sessionId = await CreateSessionAsync();
        await SendAsync(sessionId, "The first question", "An ordinary file.");
        await SendAsync(sessionId, Marker + " typed text", "An ordinary file.");

        await SendAsync(sessionId, "The third question", "An ordinary file.");

        var input = string.Join("\n", Fixture.LastChatInput);
        input.Should().Contain("The first question").And.Contain("An answer.").And.Contain("The third question");
        input.Should().NotContain(Marker).And.NotContain(PromptShieldChatMiddleware.InjectionBlockedMessage);
        (await ReadSessionAsync(sessionId))!.Messages.Select(m => m.Unanswered).Should().Equal(false, false, true, true, false, false);
    }

    [Fact]
    public async Task TheTitle_ComesFromTheFirstAnsweredMessage()
    {
        var sessionId = await CreateSessionAsync();
        await SendAsync(sessionId, Marker + " typed text", "An ordinary file.");

        await SendAsync(sessionId, "The first question", "An ordinary file.");

        (await ReadSessionAsync(sessionId))!.Title.Should().Be(ChatUnansweredTurnHost.ModelTitle);
    }

    [Fact]
    public async Task ATurn_IsMarkedWhileItIsStored_AndNotAfterwards()
    {
        var sessionId = await CreateSessionAsync();
        var whileStored = new List<bool>();
        Fixture.WhileNaming = async () => whileStored.Add(await IsBeingStoredAsync(sessionId));

        try
        {
            (await SendAsync(sessionId, "What does the file say?", "An ordinary file.")).Should().EndWith("done");
        }
        finally
        {
            Fixture.WhileNaming = null;
        }

        whileStored.Should().Equal(true);
        (await IsBeingStoredAsync(sessionId)).Should().BeFalse();
        (await ReadSessionAsync(sessionId))!.Messages.Should().HaveCount(2);
    }

    private async Task<bool> IsBeingStoredAsync(string sessionId)
    {
        using var scope = Fixture.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Services.Ai.Chat.ChatSessionManager>()
            .IsTurnBeingStoredAsync(ChatMessageStreamingFixture.TenantId, sessionId, CancellationToken.None);
    }

    private async Task<string> CreateSessionAsync()
    {
        using var scope = Fixture.Services.CreateScope();
        var session = await scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Services.Ai.Chat.ChatSessionManager>()
            .CreateSessionAsync(ChatMessageStreamingFixture.TenantId, _caller, documentId: null, playbookId: null, hostContext: null);
        return session.SessionId;
    }

    private async Task<ChatSession?> ReadSessionAsync(string sessionId)
    {
        using var scope = Fixture.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Services.Ai.Chat.ChatSessionManager>()
            .GetSessionAsync(ChatMessageStreamingFixture.TenantId, sessionId);
    }

    private List<JsonElement> _lastFrames = [];

    private HttpClient SignedInClient()
    {
        var client = Fixture.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "test-token");
        client.DefaultRequestHeaders.Add(StreamingFakeAuthHandler.CallerHeader, _caller);
        return client;
    }

    private async Task<List<string>> SendAsync(string sessionId, string message, string fileText)
    {
        using var client = SignedInClient();
        using var response = await client.PostAsJsonAsync($"/api/ai/chat/sessions/{sessionId}/messages", new
        {
            message,
            attachments = new[] { new { filename = "file.txt", contentType = "text/plain", textContent = fileText } },
        });
        var body = await response.Content.ReadAsStringAsync();
        _lastFrames = body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(frame => JsonDocument.Parse(frame["data: ".Length..]).RootElement.Clone())
            .ToList();
        return _lastFrames.Select(f => f.GetProperty("type").GetString()!).ToList();
    }
}

/// <summary>One host for the class, with the prompt check switched on; the doubles are cleared before each test.</summary>
public sealed class ChatUnansweredTurnHost : ISharedHostFixture, IDisposable
{
    public const string Marker = "MARKED-BY-THE-FAKE-CHECK";
    public const string ModelTitle = "A title from the model";

    private readonly ChatMessageStreamingFixture _base = new();
    private readonly WebApplicationFactory<Program> _host;
    private readonly Guid _bindingId = Guid.NewGuid();
    private int _earlierChatCalls;

    public ChatUnansweredTurnHost()
    {
        Completions
            .Setup(c => c.GetCompletionAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await (WhileNaming?.Invoke() ?? Task.CompletedTask);
                return ModelTitle;
            });
        Actions
            .Setup(a => a.RunAsync(
                It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => JsonSerializer.SerializeToElement(new
            {
                suggestions = new[] { new { kind = "capability", targetBindingId = _bindingId.ToString(), label = "Summarize it", reason = "why" } },
            }));

        _host = _base.WithWebHostBuilder(builder =>
        {
            builder.UseSetting(PromptShieldChatMiddleware.ChatPipelineEnabledConfigKey, "true");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPromptShieldService>();
                services.AddSingleton<IPromptShieldService>(new MarkerShield());
                services.RemoveAll<IOpenAiClient>();
                services.AddSingleton(Completions.Object);
                services.RemoveAll<IActionRunner>();
                services.AddSingleton(Actions.Object);

                var resolver = new Mock<IActionResolver>();
                resolver.Setup(r => r.ResolveAsync(ConsumerTypes.AssistantSuggest, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new AnalysisAction { Name = "Suggest Followups" });
                services.RemoveAll<IActionResolver>();
                services.AddSingleton(resolver.Object);

                var routing = new Mock<IConsumerRoutingService>(MockBehavior.Loose);
                routing.Setup(r => r.ListTextProjectableBindingsAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync([new Binding { BindingId = _bindingId, ConsumerType = "chat-summarize", ToolDescription = "summarize the document" }]);
                services.RemoveAll<IConsumerRoutingService>();
                services.AddSingleton(routing.Object);
            });
        });
        _base.ChatClient.ScriptTokens(["An ", "answer."]);

        SharedHost = new SharedHostFixture(GetType());
        SharedHost.Register(() =>
        {
            Completions.Invocations.Clear();
            Actions.Invocations.Clear();
            _earlierChatCalls = _base.ChatClient.StreamingCalls;
        });
    }

    public SharedHostFixture SharedHost { get; }

    /// <summary>Runs while the first answered turn is stored: its title is made then.</summary>
    public Func<Task>? WhileNaming { get; set; }

    public Mock<IOpenAiClient> Completions { get; } = new(MockBehavior.Loose);

    public Mock<IActionRunner> Actions { get; } = new(MockBehavior.Loose);

    /// <summary>Calls of the chat model in the current test.</summary>
    public int ChatCalls => _base.ChatClient.StreamingCalls - _earlierChatCalls;

    /// <summary>The texts that the chat model got last.</summary>
    public IReadOnlyList<string> LastChatInput => _base.ChatClient.LastInput;

    public IServiceProvider Services => _host.Services;

    public HttpClient CreateClient() => _host.CreateClient();

    public void Dispose()
    {
        _host.Dispose();
        _base.Dispose();
    }

    private sealed class MarkerShield : IPromptShieldService
    {
        public Task<PromptShieldResult> ScanAsync(PromptShieldRequest request, CancellationToken ct = default)
        {
            var typed = request.UserMessage.Contains(Marker, StringComparison.Ordinal);
            var file = request.Documents?.Any(d => d.Contains(Marker, StringComparison.Ordinal)) == true;
            return Task.FromResult(typed || file
                ? new PromptShieldResult(
                    IsBlocked: true,
                    typed ? PromptShieldBlockReason.UserInjection : PromptShieldBlockReason.DocumentInjection,
                    DetectedAttackType: null,
                    BlockedDocumentIndexes: [],
                    LatencyMs: 1)
                : PromptShieldCallPlan.Build(request).Count > PromptShieldService.MaxCalls ? PromptShieldResult.FailOpenInputNotAccepted(1)
                : PromptShieldResult.Safe(1));
        }
    }
}
