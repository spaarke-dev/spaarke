using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Seam.Ai;

/// <summary>
/// The model client's own retries, over the wire (specialist-legal-agents-contracts-r2, dev run of 2026-12-30: one plan call took 516 s and left no trace of its second attempt). A timed-out
/// attempt is repeated and logged, and a caller's deadline ends the attempts that would follow.
/// </summary>
/// <remarks>
/// The circuit breaker: a caller's deadline during the first attempt is not a failure to it. One during a later attempt is, because the library then throws an <see cref="AggregateException"/>
/// (the timed-out attempt really did fail); the circuit opens when at least five calls were made within a minute and at least half of them failed, so one slow call alone cannot open it.
/// </remarks>
public sealed class OpenAiClientRetrySeamTests : IDisposable
{
    private const string Deployment = "reasoning-deployment";
    private const string Prompt = "PROMPT-TEXT-THAT-MUST-NOT-BE-LOGGED";
    private const int ShortAttempt = 2; // seconds; only where an attempt must time out
    private static readonly TimeSpan TooSlow = TimeSpan.FromSeconds(20);

    private readonly WireMockServer _server = WireMockServer.Start();
    private readonly Lines _log = new();

    public void Dispose() => _server.Dispose();

    private OpenAiClient Client(int attemptSeconds = 60) => new(
        Options.Create(new DocumentIntelligenceOptions
        {
            OpenAiEndpoint = _server.Urls[0],
            OpenAiKey = "test-api-key",
            SummarizeModel = Deployment,
            MaxOutputTokens = 100,
            OpenAiNetworkTimeoutSeconds = attemptSeconds,
        }),
        _log);

    private static IResponseBuilder Answer() => Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody(new JsonObject
    {
        ["id"] = "c1",
        ["object"] = "chat.completion",
        ["created"] = 1,
        ["model"] = "answering-model",
        ["choices"] = new JsonArray(new JsonObject
        {
            ["index"] = 0,
            ["finish_reason"] = "stop",
            ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = "answered" },
        }),
        ["usage"] = new JsonObject { ["prompt_tokens"] = 1, ["completion_tokens"] = 1, ["total_tokens"] = 2 },
    }.ToJsonString());

    private void FirstAttemptThen(IResponseBuilder first)
    {
        _server.Given(Request.Create().UsingPost()).InScenario("retry").WillSetStateTo("second").RespondWith(first);
        _server.Given(Request.Create().UsingPost()).InScenario("retry").WhenStateIs("second").RespondWith(Answer());
    }

    private IEnumerable<string> Retries => _log.All.Where(l => l.Level == LogLevel.Warning && l.Text.StartsWith("OpenAI call retried", StringComparison.Ordinal)).Select(l => l.Text);

    [Fact]
    public async Task ATimedOutAttempt_IsRepeatedByTheLibrary_AndTheRetryIsLogged_WithoutContent()
    {
        // By count, not by WireMock scenario: a scenario moves on only when the slow answer is sent, so every attempt would time out.
        var attempts = 0;
        _server.Given(Request.Create().UsingPost().WithBody((string? _) => Interlocked.Increment(ref attempts) == 1)).AtPriority(1).RespondWith(Answer().WithDelay(TooSlow));
        _server.Given(Request.Create().UsingPost()).AtPriority(2).RespondWith(Answer());

        var answer = await Client(ShortAttempt).GetCompletionAsync(Prompt);

        answer.Should().Be("answered");
        attempts.Should().BeGreaterThanOrEqualTo(2);
        var line = Retries.First();
        line.Should().Contain($"deployment {Deployment},").And.Contain("attempt 2,").And.Contain("CanceledException");
        line.Should().NotContain(Prompt).And.NotContain("http").And.NotContain("test-api-key");
    }

    [Fact]
    public async Task ARefusedAttempt_IsLoggedWithItsStatus()
    {
        FirstAttemptThen(Response.Create().WithStatusCode(503));

        (await Client().GetCompletionAsync(Prompt)).Should().Be("answered");

        Retries.Should().ContainSingle().Which.Should().Contain("status 503");
    }

    [Fact]
    public async Task AnAnswerOnTheFirstAttempt_LogsNoRetry_MustNotFire()
    {
        _server.Given(Request.Create().UsingPost()).RespondWith(Answer());

        await Client().GetCompletionAsync(Prompt);

        Retries.Should().BeEmpty();
    }

    [Fact]
    public async Task ACallersDeadline_EndsTheLibrarysRetriesToo()
    {
        _server.Given(Request.Create().UsingPost()).RespondWith(Answer().WithDelay(TooSlow));
        // The deadline falls in the second attempt: the first has timed out by itself, and two more would follow.
        using var deadline = new CancellationTokenSource();
        var call = Client(ShortAttempt).GetCompletionAsync(Prompt, cancellationToken: deadline.Token);
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!Retries.Any() && waited.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(20);
        }

        Retries.Should().NotBeEmpty("the first attempt timed out and was repeated");

        await deadline.CancelAsync();
        var made = Retries.Count();

        // Not an OperationCanceledException: callers must look at their own token, as ContractReviewContinuation does.
        var thrown = await Record.ExceptionAsync(() => call.WaitAsync(TimeSpan.FromSeconds(10)));
        thrown.Should().BeOfType<AggregateException>().Which.InnerExceptions.Should().AllBeAssignableTo<OperationCanceledException>();
        await Task.Delay(TimeSpan.FromSeconds(ShortAttempt + 2)); // longer than an attempt and the wait before the next
        Retries.Should().HaveCount(made, "no further attempt was made");
    }

    [Fact]
    public async Task CallersDeadlines_InTheFirstAttempt_DoNotOpenTheCircuitForTheOtherCallers()
    {
        _server.Given(Request.Create().UsingPost()).RespondWith(Answer().WithDelay(TooSlow));
        var client = Client();
        for (var i = 0; i < 8; i++)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            await FluentActions.Awaiting(() => client.GetCompletionAsync(Prompt, cancellationToken: deadline.Token)).Should().ThrowAsync<OperationCanceledException>();
        }

        _server.Reset();
        _server.Given(Request.Create().UsingPost()).RespondWith(Answer());

        (await client.GetCompletionAsync(Prompt)).Should().Be("answered");
    }

    [Fact]
    public async Task RealFailures_DoOpenTheCircuit_MustFire()
    {
        _server.Given(Request.Create().UsingPost()).RespondWith(Response.Create().WithStatusCode(400));
        var client = Client();
        for (var i = 0; i < 8; i++)
        {
            await FluentActions.Awaiting(() => client.GetCompletionAsync(Prompt)).Should().ThrowAsync<Exception>();
        }

        await FluentActions.Awaiting(() => client.GetCompletionAsync(Prompt)).Should().ThrowAsync<OpenAiCircuitBrokenException>();
    }

    private sealed class Lines : ILogger<OpenAiClient>
    {
        private readonly List<(LogLevel Level, string Text)> _lines = [];

        public IReadOnlyList<(LogLevel Level, string Text)> All
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lines)
            {
                _lines.Add((logLevel, formatter(state, exception)));
            }
        }
    }
}
