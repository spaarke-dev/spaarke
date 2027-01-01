using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.EventRules;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.TestSupport;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Ai;

/// <summary>
/// #4635 (ADR-039: every AI run is recorded on <c>sprk_playbookrun</c>): what a run started from chat leaves behind. Drives the production
/// <see cref="SessionDispatchOrchestrator"/>, <see cref="PlaybookRunRecordStore"/>, session store and output router; only Dataverse, the
/// catalog reads and the two executors are doubles. The assertions read the row that reached Dataverse.
/// </summary>
public sealed class ChatDispatchRunRecordSeamTests
{
    private const string TenantId = "00000000-0000-0000-0000-000000004635";
    private const string SessionId = "46354635-4635-4635-4635-463546354635";
    private const string WorkflowClassRef = "test-4635-workflow";
    private const string SecretText = "CONFIDENTIAL clause text";
    private static readonly Guid BindingId = Guid.Parse("5b1870b9-0000-0000-0000-000000004635");
    private static readonly Guid ActionId = Guid.Parse("57651aad-0000-0000-0000-000000004635");
    private static readonly Guid StarterId = Guid.Parse("a1a1a1a1-0000-0000-0000-000000004635");
    private static readonly Guid MatterId = Guid.Parse("b2b2b2b2-0000-0000-0000-000000004635");

    [Theory]
    [InlineData(ActionKind.Prompted, PlaybookRunKind.Prompted)]
    [InlineData(ActionKind.Coded, PlaybookRunKind.Coded)]
    public async Task ACompletedRun_LeavesOneRow_WithItsStarterBindingActionAndRecord(ActionKind actionKind, PlaybookRunKind runKind)
    {
        var h = await Harness.CreateAsync(actionKind);

        var chunks = await h.DispatchAsync();

        chunks.Should().Contain(c => c.Done);
        var row = h.Rows.Should().ContainSingle("a chat run writes its row once, when it ended").Subject;
        row.LogicalName.Should().Be("sprk_playbookrun");
        row.Id.Should().NotBe(Guid.Empty);
        Option(row, "sprk_runkind").Should().Be((int)runKind);
        Option(row, "sprk_triggersource").Should().Be((int)PlaybookRunTriggerSource.Person);
        Option(row, "sprk_status").Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Completed));
        Reference(row, "sprk_triggeredby").Should().Be(StarterId);
        Reference(row, "sprk_onbehalfofuser").Should().Be(StarterId);
        Reference(row, "sprk_playbookconsumerid").Should().Be(BindingId);
        Reference(row, "sprk_analysisactionid").Should().Be(ActionId);
        row.GetAttributeValue<string>("sprk_correlationid").Should().Be("corr-4635");
        row.GetAttributeValue<string>("sprk_regardingentitytype").Should().Be("sprk_matter", "the row holds the table name, not the session's short form");
        row.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(MatterId.ToString("D"));
        row.Contains("sprk_startedon").Should().BeTrue();
        row.Contains("sprk_completedon").Should().BeTrue();
        ErrorCode(row).Should().BeNull();
    }

    [Fact]
    public async Task ACallerThatSendsNoCorrelationId_GetsTheRequestsTraceId()
    {
        var h = await Harness.CreateAsync(ActionKind.Prompted);

        await h.DispatchAsync(Harness.NewRequest() with { CorrelationId = null });

        h.Rows.Should().ContainSingle().Subject.GetAttributeValue<string>("sprk_correlationid").Should().Be(
            "trace-4635", "the Assistant's capability tool and the confirmation route send none, and the row must still be found from the request");
    }

    [Fact]
    public async Task AnAdvisoryRun_IsRecordedAsPrompted()
    {
        var h = await Harness.CreateAsync(ActionKind.Prompted, groundedTools: ["spaarke.grid_overview"]);

        await h.DispatchAsync();

        h.AdvisoryRuns.Should().Be(1, "the run went through the advisory runner");
        var row = h.Rows.Should().ContainSingle().Subject;
        Option(row, "sprk_runkind").Should().Be((int)PlaybookRunKind.Prompted);
        Option(row, "sprk_status").Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Completed));
    }

    [Theory]
    [InlineData(ActionKind.Prompted)]
    [InlineData(ActionKind.Coded)]
    public async Task AFailedRun_IsRecordedFailed_WithAReasonCodeAndNoMessage(ActionKind actionKind)
    {
        var h = await Harness.CreateAsync(actionKind);
        h.Execute = _ => throw new InvalidOperationException(SecretText);

        await h.DispatchAsync();

        var row = h.Rows.Should().ContainSingle().Subject;
        Option(row, "sprk_status").Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Failed));
        ErrorCode(row).Should().Be(PlaybookRunReasonCodes.Failed);
        AllText(row).Should().NotContain(SecretText);
    }

    [Fact]
    public async Task TheArgumentsAndTheOutput_AreNeverOnTheRow()
    {
        var h = await Harness.CreateAsync(ActionKind.Prompted);
        h.Execute = _ => new { acknowledgement = SecretText };

        await h.DispatchAsync();

        AllText(h.Rows.Should().ContainSingle().Subject).Should().NotContain(SecretText, "both can carry document text (ADR-015)");
    }

    [Fact]
    public async Task ARunTheClientLeft_IsRecordedCancelled()
    {
        var h = await Harness.CreateAsync(ActionKind.Prompted);
        using var client = new CancellationTokenSource();
        h.Execute = token =>
        {
            client.Cancel();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("the dispatch did not pass the client's token to the executor");
        };

        var act = () => h.DispatchAsync(cancellationToken: client.Token);

        await act.Should().ThrowAsync<OperationCanceledException>("the dispatch still ends as it did before");
        var row = h.Rows.Should().ContainSingle("the write does not use the client's cancelled token").Subject;
        Option(row, "sprk_status").Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Cancelled));
        ErrorCode(row).Should().Be(PlaybookRunReasonCodes.Cancelled);
        Reference(row, "sprk_triggeredby").Should().Be(StarterId);
    }

    [Fact]
    public async Task AReaderThatStopsAfterTheAnswer_StillLeavesACompletedRow()
    {
        var h = await Harness.CreateAsync(ActionKind.Prompted);

        await foreach (var _ in h.Orchestrator.DispatchAsync(Harness.NewRequest()))
        {
            h.Rows.Should().BeEmpty("the answer does not wait for the row");
            break;
        }

        Option(h.Rows.Should().ContainSingle().Subject, "sprk_status").Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Completed));
    }

    [Fact]
    public async Task ARunWhoseOutputWasNotStored_IsRecordedAsNotSaved()
    {
        var h = await Harness.CreateAsync(ActionKind.Prompted, router: FailingRouter());

        var act = () => h.DispatchAsync();

        await act.Should().ThrowAsync<InvalidOperationException>("the dispatch still ends as it did before");
        var row = h.Rows.Should().ContainSingle().Subject;
        Option(row, "sprk_status").Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Completed));
        ErrorCode(row).Should().Be(PlaybookRunReasonCodes.SaveFailed);
    }

    [Fact]
    public async Task ADispatchThatNeverRan_WritesNoRow()
    {
        var rejected = await Harness.CreateAsync(ActionKind.Coded, workflowClass: null);
        var act = () => rejected.DispatchAsync();
        await act.Should().ThrowAsync<DispatchRejectedException>();
        rejected.Rows.Should().BeEmpty("a rejected dispatch is not a run");

        var waiting = await Harness.CreateAsync(ActionKind.Prompted, risk: BindingRisk.AlwaysConfirm);
        await waiting.DispatchAsync();
        waiting.Rows.Should().BeEmpty("a dispatch waiting for confirmation has not run");

        var unbound = await Harness.CreateAsync(ActionKind.Prompted, inputsResolve: false);
        await unbound.DispatchAsync();
        unbound.Rows.Should().BeEmpty("no executor started");
    }

    [Fact]
    public async Task AFailedWrite_ChangesNothingForTheUser()
    {
        var h = await Harness.CreateAsync(ActionKind.Prompted, writeFails: true);

        var chunks = await h.DispatchAsync();

        chunks.Should().Contain(c => c.Done);
        h.Rows.Should().ContainSingle("the write was tried");
    }

    [Fact]
    public async Task AFailedWrite_DoesNotReplaceTheDispatchsOwnError()
    {
        var h = await Harness.CreateAsync(ActionKind.Prompted, writeFails: true, router: FailingRouter());

        var act = () => h.DispatchAsync();

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("the ledger is not available");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACallerWhoDoesNotResolve_StillLeavesARow_WithNoStarter(bool resolverThrows)
    {
        var h = await Harness.CreateAsync(ActionKind.Prompted);
        var setup = h.Callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()));
        if (resolverThrows)
        {
            setup.ThrowsAsync(new InvalidOperationException("lookup fault"));
        }
        else
        {
            setup.ReturnsAsync(CallerSystemUserResolution.Unresolved("no-matching-systemuser"));
        }

        await h.DispatchAsync();

        var row = h.Rows.Should().ContainSingle().Subject;
        row.Contains("sprk_triggeredby").Should().BeFalse();
        row.Contains("sprk_onbehalfofuser").Should().BeFalse();
    }

    private static int? Option(Entity row, string column) => row.GetAttributeValue<OptionSetValue>(column)?.Value;

    private static Guid? Reference(Entity row, string column) => row.GetAttributeValue<EntityReference>(column)?.Id;

    private static string? ErrorCode(Entity row) => row.GetAttributeValue<string>("sprk_errorcode");

    private static string AllText(Entity row) => string.Join("|", row.Attributes.Values.OfType<string>());

    private static IOutputRouter FailingRouter()
    {
        var router = new Mock<IOutputRouter>();
        router
            .Setup(r => r.RouteToStoredSessionAsync(
                It.IsAny<ChatSession>(), It.IsAny<Binding>(), It.IsAny<JsonElement>(), It.IsAny<IReadOnlyList<string>?>(),
                It.IsAny<Func<ChatSession, ChatSession>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the ledger is not available"));
        return router.Object;
    }

    private sealed class Harness
    {
        public List<Entity> Rows { get; } = [];

        public Mock<ICallerSystemUserResolver> Callers { get; } = new();

        public int AdvisoryRuns { get; private set; }

        /// <summary>What the prompted or the coded executor does.</summary>
        public Func<CancellationToken, object> Execute { get; set; } = _ => new { acknowledgement = "done" };

        public SessionDispatchOrchestrator Orchestrator { get; private set; } = null!;

        public static async Task<Harness> CreateAsync(
            ActionKind actionKind,
            string? workflowClass = WorkflowClassRef,
            BindingRisk risk = BindingRisk.None,
            bool inputsResolve = true,
            bool writeFails = false,
            IOutputRouter? router = null,
            string[]? groundedTools = null)
        {
            var h = new Harness();
            var sessions = new ChatSessionManager(
                new InMemoryTenantCache(), Mock.Of<IChatDataverseRepository>(), Mock.Of<ILogger<ChatSessionManager>>());
            await sessions.UpdateSessionCacheAsync(new ChatSession(
                SessionId: SessionId,
                TenantId: TenantId,
                DocumentId: null,
                PlaybookId: null,
                CreatedAt: DateTimeOffset.UtcNow,
                LastActivity: DateTimeOffset.UtcNow,
                Messages: Array.Empty<ChatMessage>(),
                HostContext: new ChatHostContext("sprk_matter", MatterId.ToString("D")),
                AdditionalDocumentIds: null,
                UploadedFiles: Array.Empty<ChatSessionFile>())
            { OwnerOid = TestSessionOwner.Oid });

            var routing = new Mock<IConsumerRoutingService>();
            routing
                .Setup(c => c.GetBindingByIdAsync(BindingId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Binding
                {
                    BindingId = BindingId,
                    ConsumerType = "run-record-test",
                    ActionId = ActionId,
                    ActionKind = actionKind,
                    Disposition = BindingDisposition.Informational,
                    WorkflowClass = workflowClass,
                    Risk = risk,
                });
            var scope = new Mock<IScopeResolverService>();
            scope
                .Setup(s => s.GetActionAsync(ActionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction { Id = ActionId, Name = "Run record", SystemPrompt = "n/a", OutputSchemaJson = "{}", GroundedToolAllowList = groundedTools ?? [] });

            var binder = new Mock<IContextBinder>();
            binder.Setup(c => c.HasStructuredOperand(It.IsAny<string?>(), It.IsAny<JsonElement?>())).Returns(true);
            var bind = binder.Setup(c => c.BindAsync(It.IsAny<ContextBindingRequest>(), It.IsAny<CancellationToken>()));
            if (inputsResolve)
            {
                bind.ReturnsAsync(new BoundInputs { Context = ContextEnvelopeReferenceProducer.Assemble(), Operand = ResolvedOperand.None });
            }
            else
            {
                bind.ThrowsAsync(new InvalidOperationException("dangling reference"));
            }

            var runner = new Mock<IActionRunner>();
            runner
                .Setup(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
                .Returns((AnalysisAction _, BoundInputs _, LinearRunContext _, CancellationToken ct) =>
                    Task.FromResult(JsonSerializer.SerializeToElement(h.Execute(ct))));
            var advisory = new Mock<IAdvisoryCapabilityRunner>();
            advisory
                .Setup(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<ChatSession>(), It.IsAny<SessionDispatchRequest>(), It.IsAny<CancellationToken>()))
                .Returns((AnalysisAction _, ChatSession _, SessionDispatchRequest _, CancellationToken ct) =>
                {
                    h.AdvisoryRuns++;
                    return Task.FromResult(JsonSerializer.SerializeToElement(h.Execute(ct)));
                });
            var workflow = new Mock<ICodedWorkflow>();
            workflow
                .Setup(w => w.ExecuteAsync(It.IsAny<CodedWorkflowContext>(), It.IsAny<CancellationToken>()))
                .Returns((CodedWorkflowContext _, CancellationToken ct) => Task.FromResult<object?>(h.Execute(ct)));
            var workflows = new Mock<ICodedWorkflowRegistry>();
            workflows.Setup(r => r.GetWorkflow(WorkflowClassRef)).Returns(workflow.Object);

            var dataverse = new Mock<IGenericEntityService>();
            dataverse
                .Setup(d => d.UpsertAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .Returns((Entity row, CancellationToken ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    h.Rows.Add(row);
                    return writeFails
                        ? Task.FromException<(Guid Id, bool Created)>(new InvalidOperationException("Dataverse is not available"))
                        : Task.FromResult((row.Id, true));
                });

            var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", TestSessionOwner.Oid)], "test"));
            h.Callers
                .Setup(c => c.ResolveAsync(user, It.IsAny<CancellationToken>()))
                .ReturnsAsync(CallerSystemUserResolution.Resolved(StarterId.ToString("D")));

            // A stub, not HttpContextAccessor: that one is async-local, so a value set in this async method would not reach the test.
            HttpContext httpContext = new DefaultHttpContext { User = user, TraceIdentifier = "trace-4635" };
            h.Orchestrator = new SessionDispatchOrchestrator(
                sessions, routing.Object, scope.Object, runner.Object, binder.Object, workflows.Object,
                Mock.Of<ISessionFileTextSource>(),
                router ?? new OutputRouter(sessions, Mock.Of<ILogger<OutputRouter>>(), Mock.Of<IEmailDispositionSender>()),
                new PendingPlanManager(new InMemoryTenantCache(), sessions, Mock.Of<ILogger<PendingPlanManager>>()),
                FakeFileCheck.SentTextsUnchecked,
                Options.Create(new EventRulesOptions { ReadinessProbeAttempts = 1, ReadinessProbeDelayMs = 0 }),
                new Sprk.Bff.Api.Telemetry.AiTelemetry(),
                Mock.Of<ILogger<SessionDispatchOrchestrator>>(),
                advisoryRunner: advisory.Object,
                runRecords: new PlaybookRunRecordStore(dataverse.Object),
                callerResolver: h.Callers.Object,
                httpContextAccessor: Mock.Of<IHttpContextAccessor>(a => a.HttpContext == httpContext));
            return h;
        }

        public static SessionDispatchRequest NewRequest() => new(
            TenantId, SessionId, BindingId, JsonSerializer.SerializeToElement(new { documentText = SecretText }), CorrelationId: "corr-4635");

        public async Task<List<AnalysisChunk>> DispatchAsync(SessionDispatchRequest? request = null, CancellationToken cancellationToken = default)
        {
            var chunks = new List<AnalysisChunk>();
            await foreach (var chunk in Orchestrator.DispatchAsync(request ?? NewRequest(), cancellationToken))
            {
                chunks.Add(chunk);
            }

            return chunks;
        }
    }
}
