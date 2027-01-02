using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.EventRules;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Ai.Workflows;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.TestSupport;
using Xunit;
using ChatMessage = Sprk.Bff.Api.Models.Ai.Chat.ChatMessage;

namespace Sprk.Bff.Api.Tests.Integration.Seam.Ai;

/// <summary>
/// The texts of a dispatch's arguments are checked before the capability runs, and before they are stored to wait: through the real
/// orchestrator, binder, prompt renderer, router, pending store, capability tool and confirmation gate, with doubles for the model, the
/// catalog and the check service.
/// </summary>
public sealed class DispatchSentTextSeamTests
{
    private const string TenantId = "tenant-sent-text";
    private const string SessionId = "session-sent-text";
    private static readonly Guid BindingId = Guid.Parse("7c0d9d3e-0000-4000-8000-000000000001");
    private static readonly Guid ActionId = Guid.Parse("7c0d9d3e-0000-4000-8000-000000000002");

    /// <summary>An operand (<c>selectionText</c>), two companions, one of them structured, and one required field.</summary>
    private const string Schema = """
        {
          "type": "object",
          "properties": {
            "instruction":   { "type": "string" },
            "selectionText": { "type": "string" },
            "options":       { "type": "object" }
          },
          "required": ["selectionText"]
        }
        """;

    public static TheoryData<string, string, string> Unanswered => new()
    {
        { "refused", SessionDispatchOrchestrator.TextRefusedErrorCode, SentTextCheck.RefusedDetail },
        { "not in full", SessionDispatchOrchestrator.TextNotInFullErrorCode, SentTextCheck.NotInFullDetail },
        { "no answer", SessionDispatchOrchestrator.TextNotCheckedErrorCode, SentTextCheck.NoAnswerDetail },
    };

    [Fact]
    public async Task AllowedTexts_AreCheckedAsOneText_InTheOrderOfThePrompt()
    {
        var h = await Harness.CreateAsync();

        var chunks = await h.DispatchAsync(new
        {
            instruction = "make it shorter",
            undeclared = "not in the schema",
            options = new { tone = "formal", keep = new[] { "names", "dates" }, depth = 3 },
            selectionText = "the clause",
        });

        chunks.Should().NotContain(c => c.Type == "error");
        var text = h.Shield.Checked.Should().ContainSingle().Which;
        text.Split('\n').Should().BeEquivalentTo("the clause", "make it shorter", "tone", "formal", "keep", "names", "dates", "depth");
        text.Should().NotContain("not in the schema");
        InOrderOf(h.Prompts.Should().ContainSingle().Which, text.Split('\n').Where(t => t is "the clause" or "make it shorter" or "formal"))
            .Should().BeInAscendingOrder("the check gets the texts in the order in which the prompt holds them");
    }

    [Theory]
    [MemberData(nameof(Unanswered))]
    public async Task AnyOtherAnswer_EndsTheDispatch_BeforeTheModelAndTheStores(string answer, string code, string sentence)
    {
        var h = await Harness.CreateAsync();
        h.Answer(answer);

        var chunks = await h.DispatchAsync(new { selectionText = "the clause" });

        var error = chunks.Should().ContainSingle().Which;
        error.Should().BeEquivalentTo(new { Type = "error", Done = true, Error = sentence, ErrorCode = code });
        await h.ShouldHaveLeftNothingAsync();
    }

    [Fact]
    public async Task ATextInTwoFields_IsRefusedAsOneText()
    {
        var h = await Harness.CreateAsync();
        // The two parts are one text for the check only when it gets both, one after the other.
        h.RefuseWhenBothAreIn("first half", "second half");

        (await h.DispatchAsync(new { selectionText = "first half", instruction = "second half" }))
            .Should().ContainSingle(c => c.ErrorCode == SessionDispatchOrchestrator.TextRefusedErrorCode);
        (await h.DispatchAsync(new { selectionText = "first half", instruction = "other" })).Should().NotContain(c => c.Type == "error");
    }

    [Fact]
    public async Task AReferenceToAStoredOutput_IsNotAText()
    {
        var h = await Harness.CreateAsync();

        await h.Orchestrator.CheckTextsAsync(
            BindingId, JsonSerializer.SerializeToElement(new { ledger_resolution = new { key = "earlier@t1" }, instruction = "make it shorter" }), default);

        h.Shield.Checked.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Unanswered))]
    public async Task ADispatchThatNeedsAYes_IsNotStoredAsWaiting_WhenItsTextsDoNotGoOn(string answer, string code, string sentence)
    {
        var h = await Harness.CreateAsync(BindingRisk.AlwaysConfirm);
        h.Answer(answer);

        var chunks = await h.DispatchAsync(new { selectionText = "the clause" });

        chunks.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Error = sentence, ErrorCode = code });
        await h.ShouldHaveLeftNothingAsync();
    }

    [Theory]
    [MemberData(nameof(Unanswered))]
    public async Task AWaitingDispatch_IsCheckedAgainWhenItGoesOn_AndKeepsWaitingUntilItsTextsAreAllowed(string answer, string code, string sentence)
    {
        var h = await Harness.CreateAsync(BindingRisk.AlwaysConfirm);
        (await h.DispatchAsync(new { selectionText = "the clause" })).Should().NotContain(c => c.Type == "error");
        var gate = (await h.SessionAsync()).Gates.Should().ContainSingle().Which;
        h.Shield.Checked.Should().Equal("the clause", "selectionText\nthe clause");
        h.Prompts.Should().BeEmpty();

        var yes = new Dictionary<string, object> { ["selectionText"] = "the clause", ["confirmGateId"] = gate.GateId };
        h.NextRequest();
        h.Answer(answer);
        (await h.DispatchAsync(yes)).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Error = sentence, ErrorCode = code });

        h.Prompts.Should().BeEmpty();
        (await h.Pending.GetInvocationAsync(TenantId, SessionId, gate.GateId, default)).Should().NotBeNull("the yes can be given again");

        h.NextRequest();
        h.Shield.Answer = null;
        (await h.DispatchAsync(yes)).Should().NotContain(c => c.Type == "error");
        h.Prompts.Should().ContainSingle();
    }

    [Theory]
    [MemberData(nameof(Unanswered))]
    public async Task TheCapabilityTool_AnswersOnlyThatItWasNotRun_AndTheSentence(string answer, string code, string sentence)
    {
        var h = await Harness.CreateAsync();
        h.Answer(answer);

        var told = await h.Tool().InvokeAsync(new AIFunctionArguments { ["selectionText"] = "the clause" });

        told!.ToString().Should().Be($"The capability was not run. {sentence}").And.NotContain(code);
        await h.ShouldHaveLeftNothingAsync();
    }

    [Theory]
    [MemberData(nameof(Unanswered))]
    public async Task TheCapabilityTool_DoesNotStoreACallThatWaitsForMore_WhenItsTextsDoNotGoOn(string answer, string code, string sentence)
    {
        var h = await Harness.CreateAsync();
        h.Answer(answer);

        // The required selectionText is missing: the call would wait for it.
        var told = await h.Tool().InvokeAsync(new AIFunctionArguments { ["instruction"] = "make it shorter" });

        told!.ToString().Should().Be($"The capability was not run. {sentence}").And.NotContain(code);
        h.Shield.Checked.Should().Equal("instruction\nmake it shorter");
        await h.ShouldHaveLeftNothingAsync();
    }

    public static TheoryData<string, Dictionary<string, object?>, string> WaitingCalls => new()
    {
        { "an argument that is not declared", new() { ["undeclared"] = "the note" }, "undeclared\nthe note" },
        {
            "a companion over its cap",
            new() { ["options"] = new Dictionary<string, string> { ["tone"] = new string('a', 33_000) } },
            "options\ntone\n" + new string('a', 33_000)
        },
        {
            "an argument beside a ledger reference",
            new() { ["ledger_resolution"] = new { key = "earlier@t1" }, ["instruction"] = "make it shorter" },
            "ledger_resolution\nkey\nearlier@t1\ninstruction\nmake it shorter"
        },
        { "the name of an argument", new() { ["a name of its own"] = 3 }, "a name of its own" },
    };

    [Theory]
    [MemberData(nameof(WaitingCalls))]
    public async Task ACallThatWaitsForMore_IsCheckedOverAllItsArguments(string shape, Dictionary<string, object?> arguments, string expected)
    {
        var h = await Harness.CreateAsync();
        h.Answer("refused");

        var told = await h.Tool().InvokeAsync(new AIFunctionArguments(arguments));

        told!.ToString().Should().Be($"The capability was not run. {SentTextCheck.RefusedDetail}", shape);
        h.Shield.Checked.Should().Equal(expected);
        await h.ShouldHaveLeftNothingAsync();
    }

    [Fact]
    public async Task ADispatchThatNeedsAYes_IsCheckedOverAllItsArguments_BeforeItWaits()
    {
        var h = await Harness.CreateAsync(BindingRisk.AlwaysConfirm);
        h.RefuseWhenBothAreIn("the clause", "the note");

        var chunks = await h.DispatchAsync(new { selectionText = "the clause", undeclared = "the note" });

        chunks.Should().ContainSingle("no confirm chip is offered").Which.ErrorCode.Should().Be(SessionDispatchOrchestrator.TextRefusedErrorCode);
        await h.ShouldHaveLeftNothingAsync();
    }

    [Theory]
    [MemberData(nameof(Unanswered))]
    public async Task AToolCallThatNeedsAYes_IsNotStored_WhenItsTextsDoNotGoOn(string answer, string code, string sentence)
    {
        var h = await Harness.CreateAsync();
        h.Answer(answer);
        var ran = 0;

        var told = await h.Gated(() => ran++).InvokeAsync(new AIFunctionArguments { ["body"] = "the body" });

        told!.ToString().Should().Be($"The action was not run. {sentence}").And.NotContain(code);
        h.Shield.Checked.Should().Equal("body\nthe body");
        ran.Should().Be(0);
        await h.ShouldHaveLeftNothingAsync();
    }

    [Fact]
    public async Task AToolCallThatNeedsAYes_IsStored_WhenItsTextsAreAllowed()
    {
        var h = await Harness.CreateAsync();

        await h.Gated(() => { }).InvokeAsync(new AIFunctionArguments { ["body"] = "the body" });

        (await h.SessionAsync()).Gates.Should().ContainSingle();
    }

    [Fact]
    public async Task TheUploadNotification_IsCheckedOverItsArguments()
    {
        var h = await Harness.CreateAsync();
        h.GivenCoded(new SendUploadNotificationWorkflow());
        h.Answer("refused");

        var chunks = await h.DispatchAsync(new { fileName = "the file" });

        chunks.Should().ContainSingle().Which.ErrorCode.Should().Be(SessionDispatchOrchestrator.TextRefusedErrorCode);
        h.Shield.Checked.Should().Equal("fileName\nthe file");
        await h.ShouldHaveLeftNothingAsync();
    }

    [Fact]
    public async Task TheCapabilityTool_StoresACallThatWaitsForMore_WhenItsTextsAreAllowed()
    {
        var h = await Harness.CreateAsync();

        await h.Tool().InvokeAsync(new AIFunctionArguments { ["instruction"] = "make it shorter" });

        (await h.SessionAsync()).Gates.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACodedAction_IsCheckedWhenItPutsItsArgumentsInAPrompt(bool inPrompt)
    {
        var h = await Harness.CreateAsync();
        var workflow = new CodedDouble(inPrompt);
        h.GivenCoded(workflow);
        h.Answer("refused");

        var chunks = await h.DispatchAsync(new { note = "the note" });

        chunks.Any(c => c.ErrorCode == SessionDispatchOrchestrator.TextRefusedErrorCode).Should().Be(inPrompt);
        workflow.Runs.Should().Be(inPrompt ? 0 : 1);
        h.Shield.Checked.Should().Equal(inPrompt ? ["note\nthe note"] : []);
    }

    private static IEnumerable<int> InOrderOf(string prompt, IEnumerable<string> texts) =>
        texts.Select(text => prompt.IndexOf(text, StringComparison.Ordinal));

    private sealed class CodedDouble(bool inPrompt) : ICodedWorkflow
    {
        public int Runs { get; private set; }

        public string WorkflowClassRef => "double";

        public bool PutsArgumentsInPrompt => inPrompt;

        public bool OnlyReads => true;

        public Task<object?> ExecuteAsync(CodedWorkflowContext context, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult<object?>(new { ok = true });
        }
    }

    private sealed class Harness
    {
        private readonly Mock<IConsumerRoutingService> _routing = new();
        private readonly Mock<ICodedWorkflowRegistry> _workflows = new();
        private readonly Mock<IScopeResolverService> _scope = new();
        private readonly Mock<IOpenAiClient> _model = new();
        private Binding _binding = null!;

        public FakeFileCheck Shield { get; } = new();

        public List<string> Prompts { get; } = [];

        public ChatSessionManager Sessions { get; }

        public PendingPlanManager Pending { get; }

        public SessionDispatchOrchestrator Orchestrator { get; private set; } = null!;

        private Harness()
        {
            var cache = new InMemoryTenantCache();
            Sessions = new ChatSessionManager(cache, Mock.Of<IChatDataverseRepository>(), Mock.Of<ILogger<ChatSessionManager>>());
            Pending = new PendingPlanManager(cache, Sessions, Mock.Of<ILogger<PendingPlanManager>>());
            _routing.Setup(r => r.GetBindingByIdAsync(BindingId, It.IsAny<CancellationToken>())).ReturnsAsync(() => _binding);
            _scope.Setup(s => s.GetActionAsync(ActionId, It.IsAny<CancellationToken>())).ReturnsAsync(new AnalysisAction
            {
                Id = ActionId,
                Name = "Sent text action",
                SystemPrompt = "Answer.",
                OutputSchemaJson = """{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"],"additionalProperties":false}""",
                Temperature = 0.2m,
            });
            _model.Setup(m => m.GetStructuredCompletionRawAsync(
                    It.IsAny<string>(), It.IsAny<BinaryData>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string prompt, BinaryData _, string _, string? _, int? _, float? _, CancellationToken _) =>
                {
                    Prompts.Add(prompt);
                    return """{"answer":"ok"}""";
                });
            NextRequest();
        }

        public static async Task<Harness> CreateAsync(BindingRisk risk = BindingRisk.None)
        {
            var h = new Harness
            {
                _binding = new Binding
                {
                    BindingId = BindingId,
                    ConsumerType = "sent-text",
                    ActionId = ActionId,
                    ActionKind = ActionKind.Prompted,
                    Disposition = BindingDisposition.Informational,
                    InputSchemaJson = Schema,
                    ToolDescription = "Changes a clause.",
                    Risk = risk,
                },
            };
            await h.Sessions.UpdateSessionCacheAsync(new ChatSession(
                SessionId, TenantId, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, Array.Empty<ChatMessage>())
            { OwnerOid = TestSessionOwner.Oid });
            return h;
        }

        /// <summary>The services of one request, as the container makes them for each.</summary>
        public void NextRequest() => Orchestrator = new SessionDispatchOrchestrator(
            Sessions, _routing.Object, _scope.Object,
            new ActionRunner(
                _model.Object, new PromptSchemaRenderer(Mock.Of<ILogger<PromptSchemaRenderer>>()), Mock.Of<ILogger<ActionRunner>>(),
                Options.Create(new DocumentIntelligenceOptions())),
            new ContextBinder(Sessions, Mock.Of<ILogger<ContextBinder>>()),
            _workflows.Object, Mock.Of<ISessionFileTextSource>(),
            new OutputRouter(Sessions, Mock.Of<ILogger<OutputRouter>>()), Pending,
            FakeFileCheck.BuildSent(Shield),
            Options.Create(new EventRulesOptions { ReadinessProbeAttempts = 1, ReadinessProbeDelayMs = 0 }),
            new Sprk.Bff.Api.Telemetry.AiTelemetry(),
            Mock.Of<ILogger<SessionDispatchOrchestrator>>());

        public void Answer(string answer) => Shield.Answer = answer switch
        {
            "refused" => new PromptShieldResult(true, PromptShieldBlockReason.DocumentInjection, "DocumentAttack", [0], 1),
            "not in full" => PromptShieldResult.FailOpenInputNotAccepted(1),
            _ => PromptShieldResult.FailOpen(1),
        };

        public void RefuseWhenBothAreIn(string one, string other) => Shield.WhileChecking = () =>
        {
            var text = Shield.Checked[^1];
            Shield.Answer = text.Contains(one, StringComparison.Ordinal) && text.Contains(other, StringComparison.Ordinal)
                ? new PromptShieldResult(true, PromptShieldBlockReason.DocumentInjection, "DocumentAttack", [0], 1)
                : null;
            return Task.CompletedTask;
        };

        public void GivenCoded(ICodedWorkflow workflow)
        {
            _workflows.Setup(w => w.GetWorkflow("double")).Returns(workflow);
            _binding = _binding with { ActionKind = ActionKind.Coded, WorkflowClass = "double", InputSchemaJson = null };
        }

        public BindingCapabilityTool Tool() => new(_binding, Services(), TenantId, SessionId, Mock.Of<ILogger>());

        /// <summary>A tool behind the confirmation gate.</summary>
        public SideEffectGateAIFunction Gated(Action run) => new(
            AIFunctionFactory.Create((string body) => run(), "send_note"), ToolSideEffectClass.Write, Services(), TenantId, SessionId,
            Mock.Of<ILogger>());

        private ServiceProvider Services()
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => Orchestrator);
            services.AddScoped(_ => Pending);
            services.AddScoped(_ => Sessions);
            services.AddScoped(_ => FakeFileCheck.BuildSent(Shield));
            services.AddHttpContextAccessor();
            return services.BuildServiceProvider();
        }

        public async Task<List<AnalysisChunk>> DispatchAsync(object args)
        {
            var chunks = new List<AnalysisChunk>();
            await foreach (var chunk in Orchestrator.DispatchAsync(
                new SessionDispatchRequest(TenantId, SessionId, BindingId, JsonSerializer.SerializeToElement(args))))
            {
                chunks.Add(chunk);
            }

            return chunks;
        }

        public async Task<ChatSession> SessionAsync() => (await Sessions.GetSessionAsync(TenantId, SessionId))!;

        public async Task ShouldHaveLeftNothingAsync()
        {
            Prompts.Should().BeEmpty("no model was called");
            var session = await SessionAsync();
            (session.Gates ?? []).Should().BeEmpty("nothing waits");
            (session.Outputs ?? []).Should().BeEmpty("nothing was written");
        }
    }
}
