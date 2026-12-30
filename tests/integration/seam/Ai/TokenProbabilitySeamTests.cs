using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Seam.Ai;

/// <summary>
/// spaarke-rules-engine-r1 task 509: the token-probability read, from the Action runner to the wire and back. The scored run adds one option to
/// the request and sends the same prompt from every system; every existing caller keeps sending what it sent.
/// </summary>
public sealed class TokenProbabilitySeamTests : IDisposable
{
    private const string Json = """{"note":"actionTypeCode","actionTypeCode":"US.A","confidence":1}""";
    private readonly WireMockServer _server = WireMockServer.Start();

    private static readonly AnalysisAction Action = new()
    {
        Name = "Docket Interpret",
        SystemPrompt = "Read the item.",
        OutputSchemaJson = """{"type":"object","properties":{"actionTypeCode":{"type":"string"}},"required":["actionTypeCode"],"additionalProperties":false}""",
        ModelTier = AiModelTier.Fast,
    };

    private static readonly BoundInputs Inputs = new()
    {
        Context = ContextEnvelopeReferenceProducer.Assemble(),
        Operand = new ResolvedOperand { Channel = OperandChannel.Input, Kind = OperandKind.PreResolved, Input = JsonDocument.Parse("""{"a":1}""").RootElement },
    };

    private static readonly LinearRunContext Context = new() { ConsumerType = "docket-interpret" };

    private ActionRunner Runner(string? reasoningModel = null)
    {
        var options = Options.Create(new DocumentIntelligenceOptions
        {
            OpenAiEndpoint = _server.Urls[0],
            OpenAiKey = "test-api-key",
            SummarizeModel = "fast-model",
            FastModel = "fast-model",
            ReasoningModel = reasoningModel,
            MaxOutputTokens = 1000,
        });
        return new(
            new OpenAiClient(options, NullLogger<OpenAiClient>.Instance), new PromptSchemaRenderer(NullLogger<PromptSchemaRenderer>.Instance),
            NullLogger<ActionRunner>.Instance, options);
    }

    private void ServiceReturns(params (string Token, double LogProb)[] tokens)
    {
        var choice = new JsonObject
        {
            ["index"] = 0,
            ["finish_reason"] = "stop",
            ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = Json },
        };
        if (tokens.Length > 0)
        {
            choice["logprobs"] = new JsonObject
            {
                ["content"] = new JsonArray(tokens.Select(t => (JsonNode)new JsonObject
                {
                    ["token"] = t.Token,
                    ["logprob"] = t.LogProb,
                    ["bytes"] = new JsonArray(Encoding.UTF8.GetBytes(t.Token).Select(b => (JsonNode)JsonValue.Create((int)b)).ToArray()),
                    ["top_logprobs"] = new JsonArray(),
                }).ToArray()),
            };
        }

        var body = new JsonObject
        {
            ["id"] = "c1",
            ["object"] = "chat.completion",
            ["created"] = 1,
            ["model"] = "answering-model-2025-04-14", // The service names the model behind the deployment, not the deployment.
            ["choices"] = new JsonArray(choice),
            ["usage"] = new JsonObject { ["prompt_tokens"] = 1, ["completion_tokens"] = 1, ["total_tokens"] = 2 },
        };
        _server.Given(Request.Create().UsingPost()).RespondWith(
            Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody(body.ToJsonString()));
    }

    private JsonObject Sent() => JsonNode.Parse(_server.LogEntries.Last().RequestMessage!.Body!)!.AsObject();

    private string SentPrompt() => string.Concat(Sent()["messages"]!.AsArray().Select(m => m!["content"]!.GetValue<string>()));

    private static readonly (string, double)[] Tokens =
        [("{\"note\":\"actionTypeCode\",\"actionTypeCode\":\"", -5), ("US", -0.1), (".A", -0.2), ("\",\"", -0.3), ("confidence\":1}", -7)];

    /// <summary>Both calls send the shared ceiling unless the run's context asks for another limit (contracts-r2 task 043: a whole position plan).</summary>
    [Theory]
    [InlineData(null, ActionRunner.MaxOutputTokensCeiling)]
    [InlineData(16000, 16000)]
    public async Task TheOutputLimit_IsTheSharedCeiling_UnlessTheRunAsksForAnother(int? asked, int sent)
    {
        ServiceReturns(Tokens);
        var context = Context with { MaxOutputTokens = asked };

        await Runner().RunAsync(Action, Inputs, context, CancellationToken.None);
        Limit().Should().Be(sent);
        await Runner().RunScoredAsync(Action, Inputs, "actionTypeCode", context, CancellationToken.None);
        Limit().Should().Be(sent);

        int Limit()
        {
            var body = Sent();
            return (body["max_completion_tokens"] ?? body["max_tokens"])!.GetValue<int>();
        }
    }

    [Fact]
    public async Task AScoredRun_ReturnsTheProbabilityOfTheFieldsValueAndItsClosingQuote()
    {
        ServiceReturns(Tokens);

        var result = await Runner().RunScoredAsync(Action, Inputs, "actionTypeCode", Context, CancellationToken.None);

        result.Output.GetProperty("actionTypeCode").GetString().Should().Be("US.A");
        result.Probability.Should().BeApproximately(Math.Exp(-0.6), 1e-6);
        result.Model.Should().Be("answering-model-2025-04-14");
        Sent()["model"]!.GetValue<string>().Should().Be("fast-model");
    }

    [Fact]
    public async Task AnOrdinaryRun_DoesNotAskForProbabilities_AndAScoredRunAddsOnlyThat()
    {
        ServiceReturns(Tokens);
        var runner = Runner();

        var plain = await runner.RunAsync(Action, Inputs, Context, CancellationToken.None);
        var sentPlain = Sent();
        await runner.RunScoredAsync(Action, Inputs, "actionTypeCode", Context, CancellationToken.None);
        var sentScored = Sent();

        plain.GetRawText().Should().Be(Json);
        sentPlain.ContainsKey("logprobs").Should().BeFalse();
        sentScored["logprobs"]!.GetValue<bool>().Should().BeTrue();
        sentScored.Remove("logprobs");
        JsonNode.DeepEquals(sentPlain, sentScored).Should().BeTrue();
    }

    /// <summary>A threshold holds for one request, so the prompt may not depend on the line endings of the system that built it (#4774).</summary>
    [Fact]
    public async Task AScoredRun_SendsLinuxLineEndings_AndAnOrdinaryRunSendsItsPromptUnchanged()
    {
        ServiceReturns(Tokens);
        var action = Action with { SystemPrompt = "Read\r\nthe item." };
        var inputs = Inputs with { Operand = Inputs.Operand with { Input = JsonDocument.Parse("""{"text":"first\r\nsecond"}""").RootElement } };

        await Runner().RunAsync(action, inputs, Context, CancellationToken.None);
        var ordinary = SentPrompt();
        await Runner().RunScoredAsync(action, inputs, "actionTypeCode", Context, CancellationToken.None);
        var scored = SentPrompt();

        ordinary.Should().Contain("Read\r\nthe item.");
        scored.Should().Contain("Read\nthe item.").And.NotContain("\r");
        scored.Should().Contain("""first\r\nsecond""", "a line break of the document is escaped in the input and stays as it is");
        scored.Should().Be(ordinary.Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task AReasoningDeployment_IsNotAsked_AndGivesNoProbability()
    {
        ServiceReturns();

        var result = await Runner(reasoningModel: "fast-model").RunScoredAsync(Action, Inputs, "actionTypeCode", Context, CancellationToken.None);

        Sent().ContainsKey("logprobs").Should().BeFalse();
        result.Probability.Should().BeNull();
    }

    public void Dispose() => _server.Dispose();
}
