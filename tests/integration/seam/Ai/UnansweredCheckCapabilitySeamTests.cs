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
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.EventRules;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Ai.Workflows;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.TestSupport;
using Xunit;
using ChatMessage = Sprk.Bff.Api.Models.Ai.Chat.ChatMessage;

namespace Sprk.Bff.Api.Tests.Seam.Ai;

/// <summary>
/// Which capabilities start in a turn whose message check gave no answer, and what is left of one that does not: through the real
/// capability tool, orchestrator, binder, workflow registry, router and pending store, with doubles for the model, the catalog, the
/// workflows and the record store.
/// </summary>
public sealed class UnansweredCheckCapabilitySeamTests
{
    private const string TenantId = "tenant-unanswered-check";
    private const string SessionId = "session-unanswered-check";
    private const string ReadsClass = "ReadsDouble";
    private const string WritesClass = "WritesDouble";
    private static readonly Guid BindingId = Guid.Parse("5b1f0a52-0000-4000-8000-000000000001");
    private static readonly Guid ActionId = Guid.Parse("5b1f0a52-0000-4000-8000-000000000002");

    private static readonly Binding Plain = new()
    {
        BindingId = BindingId,
        ConsumerType = "unanswered-check",
        ActionId = ActionId,
        ActionKind = ActionKind.Prompted,
        Disposition = BindingDisposition.Informational,
        InputSchemaJson = """{"type":"object","properties":{"selectionText":{"type":"string"}},"required":["selectionText"]}""",
        ToolDescription = "Answers about a clause.",
    };

    private static Binding Coded(string? workflowClass, BindingDisposition disposition = BindingDisposition.Informational) =>
        Plain with { ActionKind = ActionKind.Coded, WorkflowClass = workflowClass, Disposition = disposition, InputSchemaJson = null };

    /// <summary>The disposition, the workflow and the target of the matter summary.</summary>
    private static readonly Binding MatterSummary = Coded(nameof(MatterSummaryWorkflow), BindingDisposition.WorkProduct);

    // ── The rule ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Every disposition, and whether it writes nothing. A new one fails here until it is listed. Compose writes: the page saves a
    /// Compose tab with unsaved work when it is closed.
    /// </summary>
    private static readonly Dictionary<BindingDisposition, bool> WritesNothing = new()
    {
        [BindingDisposition.Informational] = true,
        [BindingDisposition.Compose] = false,
        [BindingDisposition.SurfaceLaunch] = true,
        [BindingDisposition.WorkProduct] = false,
        [BindingDisposition.Email] = false,
        [BindingDisposition.Notification] = false,
        [BindingDisposition.Overlay] = false,
        [BindingDisposition.Record] = false,
    };

    [Fact]
    public void EveryDisposition_IsClassified()
    {
        WritesNothing.Keys.Should().BeEquivalentTo(Enum.GetValues<BindingDisposition>());
        foreach (var (disposition, writesNothing) in WritesNothing)
        {
            DispositionRoutability.WritesNothing(disposition).Should().Be(writesNothing, $"{disposition} is listed so");
            BindingCapabilityTool.StartsWithoutAnswer(Plain with { Disposition = disposition }, null)
                .Should().Be(writesNothing, $"that decides for {disposition}");
        }
    }

    [Fact]
    public void WhatIsNotKnown_DoesNotStart()
    {
        DispositionRoutability.WritesNothing((BindingDisposition)999).Should().BeFalse();
        Starts(Plain with { Disposition = (BindingDisposition)999 }).Should().BeFalse("the disposition is not registered");
        Starts(Plain with { HasKnownDisposition = false }).Should().BeFalse("the row names no disposition");
        Starts(Plain with { ActionKind = (ActionKind)999 }).Should().BeFalse("the kind is not known");
        Starts(Coded("NotRegistered")).Should().BeFalse("there is no such workflow");
        Starts(Plain).Should().BeTrue();

        static bool Starts(Binding binding) => BindingCapabilityTool.StartsWithoutAnswer(binding, null);
    }

    [Fact]
    public void ABindingThatNamesAPlaybook_DoesNotStart() =>
        BindingCapabilityTool.StartsWithoutAnswer(Plain with { PlaybookId = Guid.NewGuid() }, null).Should().BeFalse();

    [Theory]
    [InlineData(true, BindingDisposition.Informational, true)]
    [InlineData(false, BindingDisposition.Informational, false)]
    [InlineData(true, BindingDisposition.WorkProduct, false)]
    public void ACodedCapability_StartsWhenItsWorkflowAndItsDispositionOnlyRead(bool onlyReads, BindingDisposition disposition, bool starts) =>
        BindingCapabilityTool.StartsWithoutAnswer(Coded("Any", disposition), new WorkflowDouble("Any", onlyReads)).Should().Be(starts);

    // ── No answer ────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, Binding> NotStarted => new()
    {
        { "the matter summary", MatterSummary },
        { "a work product", Plain with { Disposition = BindingDisposition.WorkProduct } },
        { "an email", Plain with { Disposition = BindingDisposition.Email } },
        { "a notification", Plain with { Disposition = BindingDisposition.Notification } },
        { "a prompted compose capability, whose draft the page saves", Plain with { Disposition = BindingDisposition.Compose } },
        { "a workflow that writes", Coded(WritesClass) },
        { "a workflow that is not registered", Coded("NotRegistered") },
        { "a coded Action without a workflow", Coded(null) },
        { "a playbook", Plain with { PlaybookId = Guid.NewGuid() } },
        { "a row without a disposition", Plain with { HasKnownDisposition = false } },
        { "a capability that asks for a confirmation", Plain with { Disposition = BindingDisposition.WorkProduct, Risk = BindingRisk.AlwaysConfirm } },
    };

    [Theory]
    [MemberData(nameof(NotStarted))]
    public async Task NoAnswer_NothingRunsIsStoredOrWaits(string what, Binding binding)
    {
        var h = await Harness.CreateAsync(binding);
        h.Signal.Set(degraded: true);

        (await h.CallAsync("the clause")).Should().Be(BindingCapabilityTool.NotStarted, what);

        h.Signal.NotStarted.Should().BeTrue("the person is told");
        await h.ShouldHaveLeftNothingAsync();
    }

    [Fact]
    public async Task NoAnswer_ACallWithoutItsRequiredFields_DoesNotWaitForThem()
    {
        var h = await Harness.CreateAsync(Plain with { Disposition = BindingDisposition.WorkProduct });
        h.Signal.Set(degraded: true);

        (await h.CallAsync(null)).Should().Be(BindingCapabilityTool.NotStarted);

        await h.ShouldHaveLeftNothingAsync();
    }

    [Fact]
    public async Task NoAnswer_TheLogNamesTheBinding_AndHoldsNoText()
    {
        var h = await Harness.CreateAsync(MatterSummary);
        h.Signal.Set(degraded: true);

        await h.CallAsync("the clause");

        h.LogLines.Should().ContainSingle().Which.Should()
            .Contain(BindingId.ToString()).And.Contain(nameof(BindingDisposition.WorkProduct)).And.Contain(SessionId)
            .And.NotContain("the clause");
    }

    public static TheoryData<string, Binding> Started => new()
    {
        { "informational", Plain },
        { "surface launch", Plain with { Disposition = BindingDisposition.SurfaceLaunch } },
        { "a workflow that only reads", Coded(ReadsClass) },
    };

    [Theory]
    [MemberData(nameof(Started))]
    public async Task NoAnswer_ACapabilityThatWritesNothing_Runs(string what, Binding binding)
    {
        var h = await Harness.CreateAsync(binding);
        h.Signal.Set(degraded: true);

        await h.CallAsync("the clause");

        h.Runs.Should().Be(1, what);
        h.Signal.NotStarted.Should().BeFalse();
    }

    // ── An answer, and no check ──────────────────────────────────────────────────────────────────

    public static TheoryData<bool, Binding> Answered
    {
        get
        {
            var data = new TheoryData<bool, Binding>();
            foreach (var checkIsOn in new[] { true, false })
            {
                data.Add(checkIsOn, MatterSummary);
                data.Add(checkIsOn, Plain with { Disposition = BindingDisposition.WorkProduct });
                data.Add(checkIsOn, Plain with { Disposition = BindingDisposition.Compose });
                data.Add(checkIsOn, Coded(WritesClass));
                data.Add(checkIsOn, Plain with { HasKnownDisposition = false });
                data.Add(checkIsOn, Plain with { PlaybookId = Guid.NewGuid() });
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Answered))]
    public async Task AnAnsweredCheck_AndACheckThatIsOff_StartEveryCapability(bool checkIsOn, Binding binding)
    {
        var h = await Harness.CreateAsync(binding, checkIsOn);

        await h.CallAsync("the clause");

        h.Runs.Should().Be(1);
        h.Records.Invocations.Should().HaveCount(binding.Disposition == BindingDisposition.WorkProduct ? 1 : 0);
        (await h.SessionAsync()).Outputs.Should().ContainSingle();
    }

    [Fact]
    public async Task TheAnswer_IsReadAtEachCall()
    {
        var h = await Harness.CreateAsync(MatterSummary);

        h.Signal.Set(degraded: true);
        await h.CallAsync("the clause");
        h.Runs.Should().Be(0);

        h.Signal.Set(degraded: false);
        await h.CallAsync("the clause");
        h.Runs.Should().Be(1);
        h.Signal.NotStarted.Should().BeFalse("a turn starts without it");
    }

    // ── A dispatch that waits for a confirmation ─────────────────────────────────────────────────

    public static TheoryData<Binding> Confirmed => new()
    {
        Plain with { Risk = BindingRisk.AlwaysConfirm },
        Plain with { Risk = BindingRisk.AlwaysConfirm, Disposition = BindingDisposition.WorkProduct },
        Coded(WritesClass) with { Risk = BindingRisk.AlwaysConfirm },
    };

    [Theory]
    [MemberData(nameof(Confirmed))]
    public async Task ADispatchThatWaitsForAConfirmation_IsReportedAsNotRun(Binding binding)
    {
        var h = await Harness.CreateAsync(binding);

        var result = await h.CallAsync("the clause");

        result.Should().StartWith("The capability was not run.").And.Contain(BindingCapabilityTool.WaitsForConfirmation)
            .And.NotContain("finished");
        h.Runs.Should().Be(0);
        var session = await h.SessionAsync();
        (session.Outputs ?? []).Should().BeEmpty();
        session.Gates.Should().ContainSingle(g => g.Status == PendingPlanManager.GateStatusPending);
    }

    private sealed class WorkflowDouble(string classRef, bool onlyReads) : ICodedWorkflow
    {
        public int Runs { get; private set; }

        public string WorkflowClassRef => classRef;

        public bool PutsArgumentsInPrompt => false;

        public bool OnlyReads => onlyReads;

        public Task<object?> ExecuteAsync(CodedWorkflowContext context, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult<object?>(new { ok = true });
        }
    }

    private sealed class Harness
    {
        private readonly WorkflowDouble[] _workflows =
            [new(ReadsClass, true), new(WritesClass, false), new(nameof(MatterSummaryWorkflow), true)];
        private readonly Mock<ILogger> _logger = new();
        private readonly ChatSessionManager _sessions;
        private int _modelRuns;
        private BindingCapabilityTool _tool = null!;

        private Harness()
        {
            _sessions = new ChatSessionManager(
                new InMemoryTenantCache(), Mock.Of<IChatDataverseRepository>(), Mock.Of<ILogger<ChatSessionManager>>());
            _logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
            Records.Setup(r => r.PersistAsync(
                    It.IsAny<SessionOutput>(), It.IsAny<Binding>(), It.IsAny<ChatHostContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new WorkProductPersistenceReceipt
                {
                    EntityLogicalName = "sprk_matter",
                    RecordId = Guid.NewGuid(),
                    TargetField = "sprk_summary",
                    LedgerKey = "key",
                });
        }

        public SafetyPerimeterSignal Signal { get; } = new();

        /// <summary>The store of work products.</summary>
        public Mock<IWorkProductRecordPersister> Records { get; } = new();

        /// <summary>Runs of the model and of the workflows.</summary>
        public int Runs => _modelRuns + _workflows.Sum(w => w.Runs);

        public IEnumerable<string> LogLines => _logger.Invocations
            .Where(i => i.Method.Name == nameof(ILogger.Log))
            .Select(i => i.Arguments[2].ToString()!);

        public static async Task<Harness> CreateAsync(Binding binding, bool checkIsOn = true)
        {
            var h = new Harness();
            await h._sessions.UpdateSessionCacheAsync(new ChatSession(
                SessionId, TenantId, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, Array.Empty<ChatMessage>(),
                HostContext: new ChatHostContext("sprk_matter", Guid.NewGuid().ToString()))
            { OwnerOid = TestSessionOwner.Oid });
            h._tool = new BindingCapabilityTool(
                binding, h.Services(binding), TenantId, SessionId, h._logger.Object, safetyPerimeter: checkIsOn ? h.Signal : null);
            return h;
        }

        public async Task<string> CallAsync(string? selectionText) =>
            (await _tool.InvokeAsync(selectionText is null
                ? new AIFunctionArguments()
                : new AIFunctionArguments { ["selectionText"] = selectionText }))!.ToString()!;

        public async Task<ChatSession> SessionAsync() => (await _sessions.GetSessionAsync(TenantId, SessionId))!;

        public async Task ShouldHaveLeftNothingAsync()
        {
            Runs.Should().Be(0, "nothing ran");
            Records.Invocations.Should().BeEmpty("nothing was saved");
            var session = await SessionAsync();
            (session.Gates ?? []).Should().BeEmpty("nothing waits");
            (session.Outputs ?? []).Should().BeEmpty("nothing was written");
        }

        private ServiceProvider Services(Binding binding)
        {
            var routing = new Mock<IConsumerRoutingService>();
            routing.Setup(r => r.GetBindingByIdAsync(BindingId, It.IsAny<CancellationToken>())).ReturnsAsync(binding);
            var scope = new Mock<IScopeResolverService>();
            scope.Setup(s => s.GetActionAsync(ActionId, It.IsAny<CancellationToken>())).ReturnsAsync(new AnalysisAction
            {
                Id = ActionId,
                Name = "Unanswered check action",
                SystemPrompt = "Answer.",
                OutputSchemaJson = """{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"],"additionalProperties":false}""",
                Temperature = 0.2m,
            });
            var model = new Mock<IOpenAiClient>();
            model.Setup(m => m.GetStructuredCompletionRawAsync(
                    It.IsAny<string>(), It.IsAny<BinaryData>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    _modelRuns++;
                    return """{"answer":"ok"}""";
                });

            var registry = new CodedWorkflowRegistry(_workflows, Mock.Of<ILogger<CodedWorkflowRegistry>>());
            var pending = new PendingPlanManager(new InMemoryTenantCache(), _sessions, Mock.Of<ILogger<PendingPlanManager>>());
            var orchestrator = new SessionDispatchOrchestrator(
                _sessions, routing.Object, scope.Object,
                new ActionRunner(
                    model.Object, new PromptSchemaRenderer(Mock.Of<ILogger<PromptSchemaRenderer>>()), Mock.Of<ILogger<ActionRunner>>(),
                    Options.Create(new DocumentIntelligenceOptions())),
                new ContextBinder(_sessions, Mock.Of<ILogger<ContextBinder>>()),
                registry, Mock.Of<ISessionFileTextSource>(),
                new OutputRouter(_sessions, Mock.Of<ILogger<OutputRouter>>(), workProductPersister: Records.Object), pending,
                FakeFileCheck.BuildSent(new FakeFileCheck()),
                Options.Create(new EventRulesOptions { ReadinessProbeAttempts = 1, ReadinessProbeDelayMs = 0 }),
                new Sprk.Bff.Api.Telemetry.AiTelemetry(),
                Mock.Of<ILogger<SessionDispatchOrchestrator>>());

            var services = new ServiceCollection();
            services.AddScoped(_ => orchestrator);
            services.AddScoped(_ => pending);
            services.AddScoped(_ => _sessions);
            services.AddScoped<ICodedWorkflowRegistry>(_ => registry);
            services.AddScoped(_ => FakeFileCheck.BuildSent(new FakeFileCheck()));
            services.AddHttpContextAccessor();
            return services.BuildServiceProvider();
        }
    }
}
