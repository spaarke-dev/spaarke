using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Metering;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Tests.TestSupport;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Ai.ChatContextAuthorizationContractTests;
using static Sprk.Bff.Api.Tests.Api.Ai.PlaybookRouteAuthorizationContractTests;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Sprk.Bff.Api.Tests.Api.Ai;

/// <summary>The host of <see cref="ChatRefineTextCheckContractTests"/>: the real chat routes, a recording model and a recording check.</summary>
public sealed class ChatRefineTextCheckFixture : IAsyncLifetime
{
    internal ChatAuthHost Host { get; private set; } = null!;

    internal FakeFileCheck Shield { get; private set; } = new();

    internal List<IReadOnlyList<AiChatMessage>> ModelCalls { get; } = [];

    internal Mock<IAiSpendLedger> Spend { get; } = new();

    /// <summary>What the dispatch of the gate route answers to a check of its arguments.</summary>
    internal ScriptedOrchestrator Dispatch { get; } = new();

    public async Task InitializeAsync()
    {
        var model = new Mock<IChatClient>();
        model.Setup(m => m.GetStreamingResponseAsync(It.IsAny<IEnumerable<AiChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .Returns((IEnumerable<AiChatMessage> messages, ChatOptions? _, CancellationToken _) =>
            {
                ModelCalls.Add([.. messages]);
                return Answer();
            });
        Host = await ChatAuthHost.StartAsync(services: (_, services) =>
        {
            services.AddSingleton(model.Object);
            services.AddScoped(_ => FakeFileCheck.BuildSent(Shield));
            services.AddSingleton(Spend.Object);
            services.AddSingleton<SessionDispatchOrchestrator>(Dispatch);
            services.Configure<AiSpendLimitOptions>(o => o.MonthlyLimitUsd = 10m);
        });
        Reset();
    }

    public async Task DisposeAsync() => await Host.DisposeAsync();

    internal void Reset()
    {
        Shield = new FakeFileCheck();
        ModelCalls.Clear();
        Dispatch.Use = SentTextUse.Allowed;
        Dispatch.Dispatched = 0;
        SpentUsd(0m);
    }

    internal void SpentUsd(decimal spent) =>
        Spend.Setup(l => l.GetMonthToDateUsdAsync(It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(spent);

    private static async IAsyncEnumerable<ChatResponseUpdate> Answer()
    {
        await Task.Yield();
        yield return new ChatResponseUpdate(ChatRole.Assistant, "Refined.");
    }

    internal sealed class ScriptedOrchestrator()
        : SessionDispatchOrchestrator(Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionDispatchOrchestrator>.Instance)
    {
        public SentTextUse Use { get; set; }

        public int Dispatched { get; set; }

        public override Task<SentTextUse> CheckTextsAsync(
            Guid bindingId, JsonElement? args, CancellationToken cancellationToken) => Task.FromResult(Use);

        public override Task<SentTextUse> CheckStoredTextsAsync(JsonElement? args, CancellationToken cancellationToken) => Task.FromResult(Use);

        public override async IAsyncEnumerable<AnalysisChunk> DispatchAsync(
            SessionDispatchRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Dispatched++;
            await Task.Yield();
            yield return AnalysisChunk.Completed("done");
        }
    }
}

/// <summary>
/// <c>POST /api/ai/chat/sessions/{sessionId}/refine</c>: the lengths and the check of its three texts are answered before the stream
/// starts. And the yes to a waiting capability (<c>gates/{gateId}/resolve</c>), whose arguments are checked before it is resolved.
/// </summary>
public sealed class ChatRefineTextCheckContractTests : IClassFixture<ChatRefineTextCheckFixture>
{
    private const string CallerOid = "6f0c1a52-0000-4000-8000-000000000a01";

    private readonly ChatRefineTextCheckFixture _fx;

    public ChatRefineTextCheckContractTests(ChatRefineTextCheckFixture fx)
    {
        _fx = fx;
        _fx.Reset();
    }

    [Fact]
    public async Task AllowedTexts_AreCheckedAsOneText_InTheOrderOfThePrompt_ThenRefined()
    {
        var response = await RefineAsync("the passage", "shorter", "the text around it");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        (await response.Content.ReadAsStringAsync()).Should().Contain("Refined.");
        _fx.Shield.Checked.Should().Equal("shorter\nthe text around it\nthe passage");

        // The order is the one of the prompt itself.
        var prompt = string.Concat(_fx.ModelCalls.Should().ContainSingle().Which.Select(m => m.Text));
        prompt.IndexOf("shorter", StringComparison.Ordinal).Should().BeLessThan(prompt.IndexOf("the text around it", StringComparison.Ordinal));
        prompt.IndexOf("the text around it", StringComparison.Ordinal).Should().BeLessThan(prompt.IndexOf("the passage", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("refused", HttpStatusCode.UnprocessableEntity, ChatEndpoints.RefineTextRefusedCode, SentTextCheck.RefusedDetail)]
    [InlineData("not in full", HttpStatusCode.UnprocessableEntity, ChatEndpoints.RefineTextNotInFullCode, SentTextCheck.NotInFullDetail)]
    [InlineData("no answer", HttpStatusCode.ServiceUnavailable, ChatEndpoints.RefineTextNotCheckedCode, SentTextCheck.NoAnswerDetail)]
    public async Task AnyOtherAnswer_IsAProblem_AndNothingIsStreamed(string answer, HttpStatusCode status, string code, string detail)
    {
        _fx.Shield.Answer = answer switch
        {
            "refused" => new PromptShieldResult(true, PromptShieldBlockReason.DocumentInjection, "DocumentAttack", [0], 1),
            "not in full" => PromptShieldResult.FailOpenInputNotAccepted(1),
            _ => PromptShieldResult.FailOpen(1),
        };

        await ShouldBeProblemAsync(await RefineAsync("the passage", "shorter"), status, code, detail);
        _fx.ModelCalls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ChatEndpoints.MaxRefineTextChars + 1, 1, 0, "selected text")]
    [InlineData(1, ChatEndpoints.MaxRefineInstructionChars + 1, 0, "instruction")]
    [InlineData(1, 1, ChatEndpoints.MaxRefineTextChars + 1, "text around the selection")]
    public async Task ATextOverItsLength_Is400_BeforeTheCheck(int text, int instruction, int context, string named)
    {
        var response = await RefineAsync(new string('a', text), new string('b', instruction), new string('c', context));

        await ShouldBeProblemAsync(response, HttpStatusCode.BadRequest, ChatEndpoints.RefineTextTooLongCode, named);
        _fx.Shield.Checked.Should().BeEmpty();
        _fx.ModelCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task TextsOfTheirFullLength_AreCheckedAndSentInFull()
    {
        var text = new string('a', ChatEndpoints.MaxRefineTextChars);

        (await RefineAsync(text, new string('b', ChatEndpoints.MaxRefineInstructionChars), new string('c', ChatEndpoints.MaxRefineTextChars)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        _fx.ModelCalls.Should().ContainSingle().Which.Should().Contain(m => m.Text.Contains(text));
    }

    [Theory]
    [InlineData(null, "shorter")]
    [InlineData("the passage", null)]
    public async Task WithoutATextOrAnInstruction_Is400(string? text, string? instruction)
    {
        await ShouldBeProblemAsync(
            await RefineAsync(text, instruction), HttpStatusCode.BadRequest, ChatEndpoints.RefineTextMissingCode, "Select a text");
        _fx.ModelCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ASessionOfSomebodyElse_IsAnsweredBeforeTheTexts()
    {
        var session = _fx.Host.SeedSession(ownerOid: Guid.NewGuid().ToString());

        (await RefineAsync(new string('a', ChatEndpoints.MaxRefineTextChars + 1), "shorter", session: session))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        _fx.Shield.Checked.Should().BeEmpty();
    }

    [Fact]
    public async Task OverTheSpendLimit_NothingIsChecked()
    {
        _fx.SpentUsd(11m);

        // This small host has no exception handler: the exception of the limit reaches the caller of the test server.
        var refine = () => RefineAsync("the passage", "shorter");

        await refine.Should().ThrowAsync<AiSpendLimitExceededException>();
        _fx.Shield.Checked.Should().BeEmpty();
    }

    [Theory]
    [InlineData(SentTextUse.Refused, HttpStatusCode.UnprocessableEntity, SessionDispatchOrchestrator.TextRefusedErrorCode)]
    [InlineData(SentTextUse.NotInFull, HttpStatusCode.UnprocessableEntity, SessionDispatchOrchestrator.TextNotInFullErrorCode)]
    [InlineData(SentTextUse.NoAnswer, HttpStatusCode.ServiceUnavailable, SessionDispatchOrchestrator.TextNotCheckedErrorCode)]
    public async Task AYesToAWaitingCapability_WhoseTextsDoNotGoOn_LeavesItWaiting(SentTextUse use, HttpStatusCode status, string code)
    {
        var session = _fx.Host.SeedSession(ownerOid: CallerOid);
        var gate = await _fx.Host.SuspendAsync(session);
        _fx.Dispatch.Use = use;

        await ShouldBeProblemAsync(await PostAsync($"{session}/gates/{gate}/resolve", new { approved = true }), status, code, SentTextCheck.DetailOf(use));
        _fx.Dispatch.Dispatched.Should().Be(0);
        (await _fx.Host.IsPendingAsync(session, gate)).Should().BeTrue();

        _fx.Dispatch.Use = SentTextUse.Allowed;
        (await PostAsync($"{session}/gates/{gate}/resolve", new { approved = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        _fx.Dispatch.Dispatched.Should().Be(1);
    }

    private Task<HttpResponseMessage> RefineAsync(string? text, string? instruction, string? context = null, string? session = null) =>
        PostAsync($"{session ?? _fx.Host.SeedSession(ownerOid: CallerOid)}/refine", new { selectedText = text, instruction, surroundingContext = context });

    private Task<HttpResponseMessage> PostAsync(string path, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/ai/chat/sessions/{path}") { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new("Bearer", "caller-token");
        request.Headers.Add(PlaybookAuthzTestAuthHandler.CallerHeader, CallerOid);
        return _fx.Host.SendAsync(request);
    }

    private static async Task ShouldBeProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code, string detail)
    {
        response.StatusCode.Should().Be(status);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(code);
        problem.RootElement.GetProperty("detail").GetString().Should().Contain(detail);
        problem.RootElement.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
    }
}
