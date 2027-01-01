using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Api.Insights;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.PublicContracts;
using Sprk.Bff.Api.Models.Insights;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Insights;
using Sprk.Bff.Api.Services.Ai.Insights.Ingest;
using Sprk.Bff.Api.Services.Ai.Insights.Nodes;
using Sprk.Bff.Api.Services.Ai.Insights.Routing;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Ai.Sessions.ModelFileNameTests;
using ExecutorType = Sprk.Bff.Api.Services.Ai.Nodes.ExecutorType;

namespace Sprk.Bff.Api.Tests.Services.Ai.Insights;

/// <summary>
/// Unit tests for <see cref="InsightsOrchestrator"/> — the Phase 1.5 Zone A implementation of
/// <see cref="Sprk.Bff.Api.Services.Ai.PublicContracts.IInsightsAi"/> (the §3.5 facade boundary).
/// </summary>
/// <remarks>
/// <para>
/// <b>Post Wave C-G4 (task 022)</b>: the legacy <c>IIngestOrchestrator</c> code path has been
/// retired. <see cref="InsightsOrchestrator.RunIngestAsync"/> invokes the universal-ingest@v1
/// JPS playbook directly via <see cref="IPlaybookOrchestrationService.ExecuteAppOnlyAsync"/>;
/// the per-env playbook Guid is resolved through the <c>insights-ask</c>
/// <c>sprk_playbookconsumer</c> Binding rows via
/// <see cref="IConsumerRoutingService.ResolveBindingAsync"/> (FR-P3-01 hard cutover — the
/// config name map was deleted). Tests covering the legacy fallback
/// (RunFailed / PlaybookThrows / PlaybookPathDisabled / PlaybookGuidEmpty) have been deleted.
/// </para>
/// </remarks>
public class InsightsOrchestratorTests
{
    private static readonly Guid Question = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
    private const string Subject = "matter:M-9999";
    private const string TenantId = "tenant-test";
    private const string ScopeHash = "scope-hash-test";

    /// <summary>
    /// Canonical name (the Binding row's <c>sprk_consumercode</c>) used by
    /// <see cref="InsightsOrchestrator"/> to resolve the universal-ingest@v1 playbook
    /// through the insights-ask Binding rows (FR-P3-01). Matches the private constant
    /// in <c>InsightsOrchestrator</c>; kept in sync by tests.
    /// </summary>
    private const string UniversalIngestPlaybookCanonicalName = "universal-ingest@v1";

    private static readonly Guid UniversalIngestPlaybookId =
        Guid.Parse("11111111-2222-3333-4444-555555555555");

    // FR-P3-05 (task 044): the engine shell was deleted — the orchestrator invokes the
    // frozen IPlaybookOrchestrationService directly with the request-scoped HttpContext.
    private readonly Mock<Microsoft.AspNetCore.Http.IHttpContextAccessor> _httpContextAccessorMock = new();
    private readonly Mock<IInsightsPlaybookExecutionCache> _cacheMock = new(MockBehavior.Strict);
    private readonly Mock<IOpenAiClient> _openAiMock = new(MockBehavior.Strict);
    private readonly Mock<IPlaybookOrchestrationService> _playbookOrchestrationMock = new();
    private readonly Mock<IIngestDocumentSource> _ingestDocumentSourceMock = new();
    // IRagService dependency added in Wave E task 040 for SearchAsync. Loose by default
    // so existing AnswerQuestionAsync / RunIngestAsync tests don't need to wire the mock.
    private readonly Mock<IRagService> _ragServiceMock = new();
    // Wave E3 task 042 — AssistantToolCallHandler dependency added for AssistantQueryAsync.
    // Loose because none of the existing orchestrator tests cover AssistantQueryAsync (those
    // live in dedicated AssistantToolCallHandlerTests / InsightsAssistantEndpointTests).
    private readonly Mock<IInsightsIntentClassifier> _classifierMock = new();
    // FR-P3-01: the insights-ask Binding catalog replaces the deleted config name map.
    // The default mock registers universal-ingest@v1 → UniversalIngestPlaybookId (an
    // EXACT-consumer-code row, mirroring the seeded catalog shape). Tests can substitute
    // a null/default-row-fallback return to exercise the "unregistered" failure path.
    private readonly Mock<IConsumerRoutingService> _consumerRoutingMock = new();

    // Task 163 — the run guard reads the playbook's node list. Default: a node list with NO node that can write to the
    // subject, so the existing synthesis tests run unchanged; the guard tests below state the shape they rely on.
    private readonly Mock<INodeService> _nodeServiceMock = new();

    public InsightsOrchestratorTests()
    {
        _nodeServiceMock
            .Setup(n => n.GetNodesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PlaybookNodeDto { SprkExecutortype = ExecutorType.LiveFact, ConfigJson = "{\"subject\":\"matter:{{matterId}}\"}" }]);

        // Task 044: the orchestrator resolves the request-scoped HttpContext itself
        // (the deleted engine shell used to do this) — supply one for the synthesis path.
        _httpContextAccessorMock
            .Setup(a => a.HttpContext)
            .Returns(new Microsoft.AspNetCore.Http.DefaultHttpContext());

        _consumerRoutingMock
            .Setup(r => r.ResolveBindingAsync(
                ConsumerTypes.InsightsAsk,
                UniversalIngestPlaybookCanonicalName,
                It.IsAny<IRoutingContext?>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Binding
            {
                BindingId = Guid.Parse("99999999-8888-7777-6666-555555555555"),
                ConsumerType = ConsumerTypes.InsightsAsk,
                ConsumerCode = UniversalIngestPlaybookCanonicalName,
                PlaybookId = UniversalIngestPlaybookId
            });
    }

    private AssistantToolCallHandler BuildAssistantHandler()
        => new(
            _classifierMock.Object,
            _consumerRoutingMock.Object,
            new TestOptionsMonitor<Sprk.Bff.Api.Configuration.AssistantCitationHrefOptions>(
                new Sprk.Bff.Api.Configuration.AssistantCitationHrefOptions()),
            NullLogger<AssistantToolCallHandler>.Instance);

    private InsightsOrchestrator CreateSut(IRetrievalAccessTrim? accessTrim = null)
        => new(
            _httpContextAccessorMock.Object,
            _cacheMock.Object,
            _openAiMock.Object,
            _playbookOrchestrationMock.Object,
            _ingestDocumentSourceMock.Object,
            _consumerRoutingMock.Object,
            _ragServiceMock.Object,
            accessTrim ?? PermitAllRetrievalAccessTrim.Instance,
            BuildAssistantHandler(),
            _nodeServiceMock.Object,
            NullLogger<InsightsOrchestrator>.Instance);

    private static InsightsAgentRequest MakeAgentRequest(
        IReadOnlyDictionary<string, string>? parameters = null)
        => new(
            Question: Question,
            Subject: Subject,
            Parameters: parameters,
            TenantId: TenantId,
            AccessibleScopeHash: ScopeHash);

    private static InsightArtifact MakeArtifact()
        => new InferenceArtifact
        {
            Id = "inf:M-9999:predictedCost",
            Subject = Subject,
            Predicate = "predictedCost",
            Value = new Value
            {
                Raw = JsonDocument.Parse("280000").RootElement.Clone(),
                DisplayHint = "currency-usd"
            },
            Confidence = 0.74,
            AsOf = DateTimeOffset.UtcNow,
            ProducedBy = new ProducedBy { Kind = "agent", Id = "agent://insights-v1", Version = "v1" },
            Scope = new Scope { TenantId = TenantId, MatterId = "M-9999" },
            TenantId = TenantId,
            Reasoning = "Synthesised from 14 comparable matters."
        };

    // ─────────────────────────────────────────────────────────────────────────
    // AnswerQuestionAsync — happy path
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnswerQuestionAsync_NullRequest_Throws()
    {
        var sut = CreateSut();
        Func<Task> act = () => sut.AnswerQuestionAsync(null!);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Theory]
    [InlineData("", TenantId, ScopeHash, "Subject")]
    [InlineData("   ", TenantId, ScopeHash, "Subject")]
    [InlineData(Subject, "", ScopeHash, "TenantId")]
    [InlineData(Subject, TenantId, "", "AccessibleScopeHash")]
    public async Task AnswerQuestionAsync_BlankRequiredFields_Throws(
        string subject, string tenantId, string scopeHash, string expectedField)
    {
        var sut = CreateSut();
        var req = new InsightsAgentRequest(Question, subject, null, tenantId, scopeHash);

        Func<Task> act = () => sut.AnswerQuestionAsync(req);
        await act.Should().ThrowAsync<ArgumentException>();
        _ = expectedField;
    }

    [Fact]
    public async Task AnswerQuestionAsync_CacheHit_ReturnsArtifactAndDoesNotInvokeEngine()
    {
        var artifact = MakeArtifact();
        _cacheMock.Setup(c => c.GetOrExecuteAsync(
                It.IsAny<InsightsPlaybookExecutionRequest>(),
                It.IsAny<Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(InsightsEngineRunResult.FromArtifact(artifact));

        var sut = CreateSut();
        var req = MakeAgentRequest();

        var result = await sut.AnswerQuestionAsync(req);

        result.Should().NotBeNull();
        result.Artifact.Should().BeSameAs(artifact);
        result.Decline.Should().BeNull();
        result.CacheHit.Should().BeTrue("factory was not invoked");

        _playbookOrchestrationMock.Verify(o => o.ExecuteAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<Microsoft.AspNetCore.Http.HttpContext>(), It.IsAny<CancellationToken>()),
            Times.Never, "cache hit must not invoke the engine");
    }

    [Fact]
    public async Task AnswerQuestionAsync_CacheMiss_InvokesEngineAndReturnsArtifact()
    {
        var artifact = MakeArtifact();

        _cacheMock.Setup(c => c.GetOrExecuteAsync(
                It.IsAny<InsightsPlaybookExecutionRequest>(),
                It.IsAny<Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>>(),
                It.IsAny<CancellationToken>()))
            .Returns<InsightsPlaybookExecutionRequest, Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>, CancellationToken>(
                async (req, factory, ct) =>
                {
                    await foreach (var _ in factory(ct).WithCancellation(ct)) { }
                    return InsightsEngineRunResult.FromArtifact(artifact);
                });

        _playbookOrchestrationMock.Setup(o => o.ExecuteAsync(
                It.IsAny<PlaybookRunRequest>(),
                It.IsAny<Microsoft.AspNetCore.Http.HttpContext>(),
                It.IsAny<CancellationToken>()))
            .Returns<PlaybookRunRequest, Microsoft.AspNetCore.Http.HttpContext, CancellationToken>((req, http, ct) => SyntheticEngineStreamAsync(ct));

        var sut = CreateSut();
        var req = MakeAgentRequest(new Dictionary<string, string> { ["matterType"] = "ip-licensing" });

        var result = await sut.AnswerQuestionAsync(req);

        result.Artifact.Should().BeSameAs(artifact);
        result.Decline.Should().BeNull();
        result.CacheHit.Should().BeFalse("the factory was invoked (cache miss)");
        _playbookOrchestrationMock.Verify(o => o.ExecuteAsync(
                It.Is<PlaybookRunRequest>(r => r.PlaybookId == Question
                                            && r.DocumentIds.Length == 0
                                            && r.Parameters!.ContainsKey("matterType")),
                It.IsAny<Microsoft.AspNetCore.Http.HttpContext>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task AnswerQuestionAsync_RealDeclineFromEngine_PropagatesStructuredDecline()
    {
        var realDecline = new DeclineResponse
        {
            Reason = "insufficient-evidence",
            Explanation = "Only 5 comparable matters were found; need 12 per rule 'comparableMatters.min'.",
            MinimumEvidenceNeeded = new Dictionary<string, object>
            {
                ["comparableMatters"] = new { have = 5, need = 7, from = "retrieveCohortObservations" }
            },
            SuggestedActions = new[] { "Broaden the matter-type filter", "Author a Precedent" },
            ConfidenceInDecline = 0.95
        };

        _cacheMock.Setup(c => c.GetOrExecuteAsync(
                It.IsAny<InsightsPlaybookExecutionRequest>(),
                It.IsAny<Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(InsightsEngineRunResult.FromDecline(realDecline));

        var sut = CreateSut();
        var req = MakeAgentRequest();

        var result = await sut.AnswerQuestionAsync(req);

        result.Artifact.Should().BeNull();
        result.Decline.Should().NotBeNull();
        result.Decline!.Reason.Should().Be("insufficient-evidence");
        result.Decline.MinimumEvidenceNeeded.Should().ContainKey("comparableMatters");
        result.Decline.ConfidenceInDecline.Should().Be(0.95);
        result.CacheHit.Should().BeFalse("declines are never cached; CacheHit is always false on decline path");
    }

    [Fact]
    public async Task AnswerQuestionAsync_EngineProducesNothing_ReturnsScaffoldDeclineAsDefensiveFallback()
    {
        _cacheMock.Setup(c => c.GetOrExecuteAsync(
                It.IsAny<InsightsPlaybookExecutionRequest>(),
                It.IsAny<Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(InsightsEngineRunResult.Empty);

        var sut = CreateSut();
        var req = MakeAgentRequest();

        var result = await sut.AnswerQuestionAsync(req);

        result.Artifact.Should().BeNull();
        result.Decline.Should().NotBeNull();
        result.Decline!.Reason.Should().Be("no-artifact-produced");
        result.Decline.MinimumEvidenceNeeded.Should().BeEmpty();
        result.Decline.SuggestedActions.Should().BeEmpty();
        result.Decline.ConfidenceInDecline.Should().Be(0.0, "scaffold sentinel: 'not a real decline verdict'");
    }

    [Fact]
    public async Task AnswerQuestionAsync_RunFailed_SaysSoWithTheRunsOwnSentence()
    {
        _cacheMock.Setup(c => c.GetOrExecuteAsync(
                It.IsAny<InsightsPlaybookExecutionRequest>(),
                It.IsAny<Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(InsightsEngineRunResult.Empty with { FailureMessage = "Node 'Collect' failed: The index is not available." });

        var result = await CreateSut().AnswerQuestionAsync(MakeAgentRequest());

        result.Artifact.Should().BeNull();
        result.CacheHit.Should().BeFalse();
        result.Decline!.Reason.Should().Be("run-failed");
        result.Decline.Explanation.Should().Be(
            "The question could not be answered because the playbook run failed. Node 'Collect' failed: The index is not available.");
        result.Decline.ConfidenceInDecline.Should().Be(0.0);
    }

    [Fact]
    public async Task AnswerQuestionAsync_PropagatesCancellation()
    {
        using var cts = new CancellationTokenSource();

        _cacheMock.Setup(c => c.GetOrExecuteAsync(
                It.IsAny<InsightsPlaybookExecutionRequest>(),
                It.IsAny<Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>>(),
                It.IsAny<CancellationToken>()))
            .Returns<InsightsPlaybookExecutionRequest, Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>, CancellationToken>(
                (req, factory, ct) => Task.FromCanceled<InsightsEngineRunResult>(ct));

        var sut = CreateSut();
        cts.Cancel();

        Func<Task> act = () => sut.AnswerQuestionAsync(MakeAgentRequest(), cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task AnswerQuestionAsync_CacheRequest_CarriesAllInputFieldsCorrectly()
    {
        InsightsPlaybookExecutionRequest? captured = null;
        _cacheMock.Setup(c => c.GetOrExecuteAsync(
                It.IsAny<InsightsPlaybookExecutionRequest>(),
                It.IsAny<Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>>(),
                It.IsAny<CancellationToken>()))
            .Callback<InsightsPlaybookExecutionRequest, Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>, CancellationToken>(
                (req, _, _) => captured = req)
            .ReturnsAsync(InsightsEngineRunResult.FromArtifact(MakeArtifact()));

        var parameters = new Dictionary<string, string> { ["k1"] = "v1", ["k2"] = "v2" };
        var sut = CreateSut();

        await sut.AnswerQuestionAsync(MakeAgentRequest(parameters));

        captured.Should().NotBeNull();
        captured!.PlaybookId.Should().Be(Question);
        captured.Subject.Should().Be(Subject);
        captured.TenantId.Should().Be(TenantId);
        captured.AccessibleScopeHash.Should().Be(ScopeHash);
        captured.Parameters.Should().NotBeNull();
        captured.Parameters!.Should().Contain("k1", "v1");
        captured.Parameters.Should().Contain("k2", "v2");
        captured.Parameters.Should().Contain("matterId", "M-9999");
        captured.Parameters.Should().Contain("tenantId", TenantId,
            "task 163: tenantId is server-owned (the shared parameter policy refuses it from a caller) and is bound here");
        captured.Ttl.Should().BeNull("orchestrator defers to cache DefaultTtl");
    }

    [Fact]
    public async Task AnswerQuestionAsync_TheRunsTenantId_IsTheRequestsTenant_NeverAParameterValue()
    {
        PlaybookRunRequest? run = null;
        ArrangeCacheMissThatDrainsTheEngine();
        _playbookOrchestrationMock.Setup(o => o.ExecuteAsync(
                It.IsAny<PlaybookRunRequest>(), It.IsAny<Microsoft.AspNetCore.Http.HttpContext>(), It.IsAny<CancellationToken>()))
            .Callback<PlaybookRunRequest, Microsoft.AspNetCore.Http.HttpContext, CancellationToken>((r, _, _) => run = r)
            .Returns<PlaybookRunRequest, Microsoft.AspNetCore.Http.HttpContext, CancellationToken>((_, _, ct) => SyntheticEngineStreamAsync(ct));

        await CreateSut().AnswerQuestionAsync(MakeAgentRequest(new Dictionary<string, string> { ["TENANTID"] = "someone-elses-tenant" }));

        run.Should().NotBeNull();
        run!.Parameters.Should().ContainKey("tenantId").WhoseValue.Should().Be(TenantId);
        run.Parameters!.Values.Should().NotContain("someone-elses-tenant");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Task 163 — the run guard (owner round 16 item 1: "Read suffices only for non-persisting playbooks")
    // ─────────────────────────────────────────────────────────────────────────

    private static PlaybookNodeDto Node(ExecutorType? type, string configJson) =>
        new() { Id = Guid.NewGuid(), SprkExecutortype = type, ConfigJson = configJson };

    /// <summary>matter-health-single's shape: an UpdateRecord whose recordId is the subject's {{matterId}}.</summary>
    private static PlaybookNodeDto[] WritesToTheMatterSubject() =>
    [
        Node(ExecutorType.LiveFact, "{\"subject\":\"matter:{{matterId}}\"}"),
        Node(ExecutorType.UpdateRecord, "{\"entityLogicalName\":\"sprk_matter\",\"recordId\":\"{{matterId}}\"}"),
    ];

    /// <summary>A cache MISS whose engine stream records whether it was ever enumerated.</summary>
    private StrongBox<bool> ArrangeCacheMissThatDrainsTheEngine()
    {
        var engineEnumerated = new StrongBox<bool>(false);
        _cacheMock.Setup(c => c.GetOrExecuteAsync(
                It.IsAny<InsightsPlaybookExecutionRequest>(),
                It.IsAny<Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>>(),
                It.IsAny<CancellationToken>()))
            .Returns<InsightsPlaybookExecutionRequest, Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>, CancellationToken>(
                async (_, factory, ct) =>
                {
                    await foreach (var drained in factory(ct).WithCancellation(ct)) { }
                    return InsightsEngineRunResult.FromArtifact(MakeArtifact());
                });
        _playbookOrchestrationMock.Setup(o => o.ExecuteAsync(
                It.IsAny<PlaybookRunRequest>(), It.IsAny<Microsoft.AspNetCore.Http.HttpContext>(), It.IsAny<CancellationToken>()))
            .Returns<PlaybookRunRequest, Microsoft.AspNetCore.Http.HttpContext, CancellationToken>(
                (_, _, ct) => RecordingEngineStreamAsync(engineEnumerated, ct));
        return engineEnumerated;
    }

    [Theory]
    [InlineData("writes to the subject")]
    [InlineData("an unclassifiable node names the subject")]
    [InlineData("no nodes")]
    [InlineData("unreadable node list")]
    public async Task AnswerQuestionAsync_WithoutEstablishedSubjectWrite_ARunThatCanWriteTheSubject_IsRefusedBeforeItsFirstNode(string shape)
    {
        var engineEnumerated = ArrangeCacheMissThatDrainsTheEngine();
        PlaybookNodeDto[]? nodes = shape switch
        {
            "writes to the subject" => WritesToTheMatterSubject(),
            "an unclassifiable node names the subject" => [Node(null, "{\"recordId\":\"{{matterId}}\"}")],
            "no nodes" => [],
            _ => null,
        };
        _nodeServiceMock.Setup(n => n.GetNodesAsync(Question, It.IsAny<CancellationToken>())).ReturnsAsync(nodes!);

        var act = () => CreateSut().AnswerQuestionAsync(MakeAgentRequest());

        (await act.Should().ThrowAsync<Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException>())
            .Which.Code.Should().Be(InsightsAgentRequest.SubjectWriteRequiredCode, shape);
        engineEnumerated.Value.Should().BeFalse("no node of the run may execute");
    }

    [Fact]
    public async Task AnswerQuestionAsync_WithEstablishedSubjectWrite_ThePersistingRunExecutes_AndNoNodesAreReadForTheGuard()
    {
        var engineEnumerated = ArrangeCacheMissThatDrainsTheEngine();
        _nodeServiceMock.Setup(n => n.GetNodesAsync(Question, It.IsAny<CancellationToken>())).ReturnsAsync(WritesToTheMatterSubject());

        var result = await CreateSut().AnswerQuestionAsync(MakeAgentRequest() with { SubjectWriteAuthorized = true });

        result.Artifact.Should().NotBeNull();
        engineEnumerated.Value.Should().BeTrue();
        _nodeServiceMock.Verify(n => n.GetNodesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("a side-effecting node that does not name the subject")]
    [InlineData("a writer that names another subject's key")]
    public async Task AnswerQuestionAsync_WithoutEstablishedSubjectWrite_ARunThatCannotWriteTheSubject_Executes(string shape)
    {
        var engineEnumerated = ArrangeCacheMissThatDrainsTheEngine();
        PlaybookNodeDto[] nodes = shape.StartsWith("a side-effecting", StringComparison.Ordinal)
            ? [Node(ExecutorType.LiveFact, "{\"subject\":\"matter:{{matterId}}\"}"), Node(ExecutorType.AgentService, "{\"tenantId\":\"{{tenantId}}\"}")]
            : [Node(ExecutorType.UpdateRecord, "{\"recordId\":\"{{projectId}}\"}")];
        _nodeServiceMock.Setup(n => n.GetNodesAsync(Question, It.IsAny<CancellationToken>())).ReturnsAsync(nodes);

        var result = await CreateSut().AnswerQuestionAsync(MakeAgentRequest());

        result.Artifact.Should().NotBeNull(shape);
        engineEnumerated.Value.Should().BeTrue(shape);
    }

    [Fact]
    public async Task AnswerQuestionAsync_AProjectSubject_IsGuardedThroughItsOwnKey()
    {
        var engineEnumerated = ArrangeCacheMissThatDrainsTheEngine();
        _nodeServiceMock.Setup(n => n.GetNodesAsync(Question, It.IsAny<CancellationToken>()))
            .ReturnsAsync([Node(ExecutorType.UpdateRecord, "{\"recordId\":\"{{projectId}}\"}")]);
        var projectRequest = new InsightsAgentRequest(Question, $"project:{Guid.NewGuid()}", null, TenantId, ScopeHash);

        var act = () => CreateSut().AnswerQuestionAsync(projectRequest);

        (await act.Should().ThrowAsync<Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException>())
            .Which.Code.Should().Be(InsightsAgentRequest.SubjectWriteRequiredCode);
        engineEnumerated.Value.Should().BeFalse();
    }

    [Fact]
    public async Task AnswerQuestionAsync_ACacheHit_RunsNothing_SoTheGuardReadsNoNodes()
    {
        _cacheMock.Setup(c => c.GetOrExecuteAsync(
                It.IsAny<InsightsPlaybookExecutionRequest>(),
                It.IsAny<Func<CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(InsightsEngineRunResult.FromArtifact(MakeArtifact()));

        await CreateSut().AnswerQuestionAsync(MakeAgentRequest());

        _nodeServiceMock.Verify(n => n.GetNodesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssistantQuery_PlaybookPath_CarriesTheRoutesEstablishedSubjectWrite_SingleShotAndStreaming(bool streaming)
    {
        // forceMode "playbook" → the default insights-ask Binding → a playbook that writes to the matter subject.
        var defaultPlaybook = Guid.NewGuid();
        _consumerRoutingMock
            .Setup(r => r.ResolveBindingAsync(ConsumerTypes.InsightsAsk, "default",
                It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Binding
            {
                BindingId = Guid.NewGuid(),
                ConsumerType = ConsumerTypes.InsightsAsk,
                ConsumerCode = "default",
                PlaybookId = defaultPlaybook,
            });
        _nodeServiceMock.Setup(n => n.GetNodesAsync(defaultPlaybook, It.IsAny<CancellationToken>())).ReturnsAsync(WritesToTheMatterSubject());
        var engineEnumerated = ArrangeCacheMissThatDrainsTheEngine();

        AssistantQueryFacadeRequest Request(bool writeEstablished) => new(
            Query: "how healthy is this matter?", ParentEntityType: "matter", ParentEntityId: Guid.NewGuid().ToString(),
            Subject: $"matter:{Guid.NewGuid()}", ForceMode: "playbook", ConversationId: null, PreviousTurnSummary: null,
            TenantId: TenantId, CallerOid: "caller-oid", CallerPrincipal: new System.Security.Claims.ClaimsPrincipal())
        {
            SubjectWriteAuthorized = writeEstablished,
        };

        async Task RunAsync(AssistantQueryFacadeRequest request)
        {
            if (streaming)
            {
                await foreach (var _ in CreateSut().AssistantQueryStreamAsync(request)) { }
            }
            else
            {
                await CreateSut().AssistantQueryAsync(request);
            }
        }

        var refused = () => RunAsync(Request(writeEstablished: false));
        (await refused.Should().ThrowAsync<Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException>())
            .Which.Code.Should().Be(InsightsAgentRequest.SubjectWriteRequiredCode);
        engineEnumerated.Value.Should().BeFalse("a caller without Write on the subject never runs a playbook that writes to it");

        await RunAsync(Request(writeEstablished: true));
        engineEnumerated.Value.Should().BeTrue("the same playbook runs once the route established the caller's Write");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // RunIngestAsync — argument validation + Wave C5 parameter validation
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RunIngestAsync_NullRequest_Throws()
    {
        var sut = CreateSut();
        Func<Task> act = () => sut.RunIngestAsync(null!);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Theory]
    [InlineData("", "M-1", TenantId)]
    [InlineData("doc-1", "", TenantId)]
    [InlineData("doc-1", "M-1", "")]
    public async Task RunIngestAsync_BlankRequiredFields_Throws(string docId, string matterId, string tenantId)
    {
        var sut = CreateSut();
        var req = new InsightsIngestRequest(docId, matterId, tenantId);

        Func<Task> act = () => sut.RunIngestAsync(req);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RunIngestAsync_BlankPracticeAreaHint_ThrowsArgumentException(string hint)
    {
        var req = new InsightsIngestRequest("doc-1", "M-1", TenantId, PracticeAreaHint: hint);
        var sut = CreateSut();

        Func<Task> act = () => sut.RunIngestAsync(req);

        await act.Should().ThrowAsync<ArgumentException>()
            .Where(ex => ex.Message.Contains("PracticeAreaHint", StringComparison.Ordinal));
        _playbookOrchestrationMock.Verify(
            o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "validation rejects bad input before any work is dispatched (no LLM cost)");
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.01)]
    [InlineData(-100.0)]
    public async Task RunIngestAsync_NonPositiveCostCapOverride_ThrowsArgumentException(double capValue)
    {
        var req = new InsightsIngestRequest(
            "doc-1", "M-1", TenantId,
            CostCapOverride: (decimal)capValue);
        var sut = CreateSut();

        Func<Task> act = () => sut.RunIngestAsync(req);

        await act.Should().ThrowAsync<ArgumentException>()
            .Where(ex => ex.Message.Contains("CostCapOverride", StringComparison.Ordinal));
        _playbookOrchestrationMock.Verify(
            o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(2.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public async Task RunIngestAsync_OutOfRangeLayer2Threshold_ThrowsArgumentException(double threshold)
    {
        var req = new InsightsIngestRequest(
            "doc-1", "M-1", TenantId,
            Layer2Threshold: threshold);
        var sut = CreateSut();

        Func<Task> act = () => sut.RunIngestAsync(req);

        await act.Should().ThrowAsync<ArgumentException>()
            .Where(ex => ex.Message.Contains("Layer2Threshold", StringComparison.Ordinal));
        _playbookOrchestrationMock.Verify(
            o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(0.7)]
    [InlineData(1.0)]
    public async Task RunIngestAsync_BoundaryLayer2ThresholdValues_Accepted(double threshold)
    {
        var req = new InsightsIngestRequest("doc-1", "M-1", TenantId, Layer2Threshold: threshold);
        _ingestDocumentSourceMock
            .Setup(s => s.FetchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeIngestContent());
        _playbookOrchestrationMock
            .Setup(o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<PlaybookRunRequest, string, CancellationToken>((r, _, _) => BuildEmissionStream(
                new ObservationEmissionResult { ObservationsEmitted = 0, Layer1Classification = null, Layer2Triggered = false },
                r.PlaybookId));

        var sut = CreateSut();
        Func<Task> act = () => sut.RunIngestAsync(req);

        await act.Should().NotThrowAsync();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // EmbedTextAsync — delegation to IOpenAiClient
    // ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task EmbedTextAsync_BlankOrNullText_Throws(string? text)
    {
        var sut = CreateSut();
        Func<Task> act = () => sut.EmbedTextAsync(text!);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task EmbedTextAsync_DelegatesToOpenAiClientWithNullModelAndDimensions()
    {
        var expectedVector = new float[] { 0.1f, 0.2f, 0.3f };
        ReadOnlyMemory<float> capturedReturn = expectedVector;

        _openAiMock.Setup(c => c.GenerateEmbeddingAsync(
                "precedent statement text",
                null,
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(capturedReturn);

        var sut = CreateSut();
        var result = await sut.EmbedTextAsync("precedent statement text");

        result.ToArray().Should().BeEquivalentTo(expectedVector);
        _openAiMock.Verify(c => c.GenerateEmbeddingAsync(
                "precedent statement text",
                null,
                null,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task EmbedTextAsync_PropagatesCancellation()
    {
        using var cts = new CancellationTokenSource();

        _openAiMock.Setup(c => c.GenerateEmbeddingAsync(
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .Returns<string, string?, int?, CancellationToken>(
                (_, _, _, ct) => Task.FromCanceled<ReadOnlyMemory<float>>(ct));

        var sut = CreateSut();
        cts.Cancel();

        Func<Task> act = () => sut.EmbedTextAsync("text", cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // RunIngestAsync — universal-ingest@v1 JPS playbook path
    //
    // Post Wave C-G4 (task 022), this is the ONLY runtime path. Tests for the
    // retired legacy fallback (PlaybookPathDisabled / PlaybookGuidEmpty /
    // PlaybookThrows_FallsBackToLegacy / RunFailed_FallsBackToLegacy) have been
    // removed; failures now propagate instead of falling back.
    // ─────────────────────────────────────────────────────────────────────────

    private static IngestDocumentContent MakeIngestContent(
        string documentRef = "doc:M-1:test.pdf",
        string fullText = "Document body text.",
        int chunkCount = 2)
    {
        var chunks = new List<Sprk.Bff.Api.Services.Ai.CitationVerification.ChunkRef>();
        for (int i = 0; i < chunkCount; i++)
        {
            chunks.Add(new Sprk.Bff.Api.Services.Ai.CitationVerification.ChunkRef(
                ChunkId: $"chunk-{i}",
                Text: $"chunk text {i}"));
        }
        return new IngestDocumentContent(documentRef, fullText, chunks);
    }

    /// <summary>
    /// Build a 4-event stream that mimics the universal-ingest@v1 happy-path:
    /// RunStarted → NodeCompleted(layer1) → NodeCompleted(emitObservations) → RunCompleted.
    /// </summary>
    private static IAsyncEnumerable<PlaybookStreamEvent> BuildEmissionStream(
        ObservationEmissionResult emission,
        Guid playbookId,
        string layer1Classification = "Settlement")
    {
        var runId = Guid.NewGuid();
        var layer1NodeId = Guid.NewGuid();
        var emissionNodeId = Guid.NewGuid();

        var layer1Output = NodeOutput.Ok(
            nodeId: layer1NodeId,
            outputVariable: "layer1",
            data: new { classification = layer1Classification, confidence = 0.85 });
        var emissionOutput = NodeOutput.Ok(
            nodeId: emissionNodeId,
            outputVariable: "emission",
            data: emission);

        var events = new[]
        {
            PlaybookStreamEvent.RunStarted(runId, playbookId, 6),
            PlaybookStreamEvent.NodeCompleted(runId, playbookId, layer1NodeId, "layer1Classify", layer1Output),
            PlaybookStreamEvent.NodeCompleted(runId, playbookId, emissionNodeId, "emitObservations", emissionOutput),
            PlaybookStreamEvent.RunCompleted(runId, playbookId, new PlaybookRunMetrics())
        };
        return ToAsyncEnumerable(events);
    }

    private static async IAsyncEnumerable<PlaybookStreamEvent> ToAsyncEnumerable(
        IEnumerable<PlaybookStreamEvent> events,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var evt in events)
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            yield return evt;
        }
    }

    [Fact]
    public async Task RunIngestAsync_HappyPath_AdaptsEmissionToInsightsIngestResult()
    {
        var req = new InsightsIngestRequest("doc-1", "M-1", TenantId);
        var content = MakeIngestContent();
        var expectedEmission = new ObservationEmissionResult
        {
            ObservationsEmitted = 3,
            Layer1Classification = "Settlement",
            Layer2Triggered = true
        };

        _ingestDocumentSourceMock
            .Setup(s => s.FetchAsync("doc-1", TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(content);

        PlaybookRunRequest? capturedRequest = null;
        string? capturedTenantId = null;
        _playbookOrchestrationMock
            .Setup(o => o.ExecuteAppOnlyAsync(
                It.IsAny<PlaybookRunRequest>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns<PlaybookRunRequest, string, CancellationToken>((r, t, _) =>
            {
                capturedRequest = r;
                capturedTenantId = t;
                return BuildEmissionStream(expectedEmission, r.PlaybookId);
            });

        var sut = CreateSut();

        var result = await sut.RunIngestAsync(req);

        result.ObservationsEmitted.Should().Be(3);
        result.Layer1Classification.Should().Be("Settlement");
        result.Layer2Triggered.Should().BeTrue();

        capturedRequest.Should().NotBeNull();
        capturedRequest!.PlaybookId.Should().Be(UniversalIngestPlaybookId,
            "facade resolves the universal-ingest@v1 Guid through the insights-ask Binding row (FR-P3-01)");
        capturedRequest.DocumentIds.Should().BeEmpty("playbook reads from parameters, not ad-hoc DocumentIds");
        capturedTenantId.Should().Be(TenantId);
    }

    [Fact]
    public async Task RunIngestAsync_AssemblesRequiredParametersPerDesignA5()
    {
        var req = new InsightsIngestRequest("doc-42", "M-42", TenantId);
        var content = MakeIngestContent("doc:M-42:contract.pdf", "Some contract content.", chunkCount: 1);

        _ingestDocumentSourceMock
            .Setup(s => s.FetchAsync("doc-42", TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(content);

        IReadOnlyDictionary<string, string>? capturedParams = null;
        _playbookOrchestrationMock
            .Setup(o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<PlaybookRunRequest, string, CancellationToken>((r, _, _) =>
            {
                capturedParams = r.Parameters;
                return BuildEmissionStream(new ObservationEmissionResult
                {
                    ObservationsEmitted = 1,
                    Layer1Classification = null,
                    Layer2Triggered = false
                }, r.PlaybookId);
            });

        var sut = CreateSut();
        await sut.RunIngestAsync(req);

        capturedParams.Should().NotBeNull();
        capturedParams!.Should().ContainKey("documentId").WhoseValue.Should().Be("doc-42");
        capturedParams.Should().ContainKey("matterId").WhoseValue.Should().Be("M-42");
        capturedParams.Should().ContainKey("tenantId").WhoseValue.Should().Be(TenantId);
        capturedParams.Should().ContainKey("documentText").WhoseValue.Should().Be("Some contract content.");
        capturedParams.Should().ContainKey("documentRef").WhoseValue.Should().Be("doc:M-42:contract.pdf");
        capturedParams.Should().ContainKey("chunksJson");
        var chunksJsonValue = capturedParams!["chunksJson"];
        chunksJsonValue.Should().StartWith("[");
        chunksJsonValue.Should().Contain("chunk-0");
    }

    [Fact]
    public async Task RunIngestAsync_OptionalOverridesFlowThroughAsInvariantStrings()
    {
        var req = new InsightsIngestRequest(
            DocumentId: "doc-1", MatterId: "M-1", TenantId: TenantId,
            PracticeAreaHint: "CTRNS",
            CostCapOverride: 1.50m,
            Layer2Threshold: 0.82);
        _ingestDocumentSourceMock
            .Setup(s => s.FetchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeIngestContent());

        IReadOnlyDictionary<string, string>? capturedParams = null;
        _playbookOrchestrationMock
            .Setup(o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<PlaybookRunRequest, string, CancellationToken>((r, _, _) =>
            {
                capturedParams = r.Parameters;
                return BuildEmissionStream(new ObservationEmissionResult
                { ObservationsEmitted = 0, Layer1Classification = null, Layer2Triggered = false }, r.PlaybookId);
            });

        var sut = CreateSut();
        await sut.RunIngestAsync(req);

        capturedParams.Should().NotBeNull();
        capturedParams!.Should().ContainKey("practiceAreaHint").WhoseValue.Should().Be("CTRNS");
        capturedParams.Should().ContainKey("costCapOverride").WhoseValue.Should().Be("1.50");
        capturedParams.Should().ContainKey("layer2Threshold").WhoseValue.Should().Be("0.82");
    }

    [Fact]
    public async Task RunIngestAsync_OmittedOverridesAreAbsentFromParameters()
    {
        var req = new InsightsIngestRequest("doc-1", "M-1", TenantId);
        _ingestDocumentSourceMock
            .Setup(s => s.FetchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeIngestContent());

        IReadOnlyDictionary<string, string>? capturedParams = null;
        _playbookOrchestrationMock
            .Setup(o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<PlaybookRunRequest, string, CancellationToken>((r, _, _) =>
            {
                capturedParams = r.Parameters;
                return BuildEmissionStream(new ObservationEmissionResult
                { ObservationsEmitted = 0, Layer1Classification = null, Layer2Triggered = false }, r.PlaybookId);
            });

        var sut = CreateSut();
        await sut.RunIngestAsync(req);

        capturedParams.Should().NotBeNull();
        capturedParams!.Should().NotContainKey("practiceAreaHint");
        capturedParams.Should().NotContainKey("costCapOverride");
        capturedParams.Should().NotContainKey("layer2Threshold");
    }

    [Fact]
    public async Task RunIngestAsync_DocumentNotIndexable_ReturnsEmptyResultWithoutInvokingPlaybook()
    {
        var req = new InsightsIngestRequest("doc-skip", "M-1", TenantId);
        _ingestDocumentSourceMock
            .Setup(s => s.FetchAsync("doc-skip", TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IngestDocumentContent?)null);

        var sut = CreateSut();
        var result = await sut.RunIngestAsync(req);

        result.ObservationsEmitted.Should().Be(0);
        result.Layer1Classification.Should().BeNull();
        result.Layer2Triggered.Should().BeFalse();

        _playbookOrchestrationMock.Verify(
            o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "non-indexable document short-circuits BEFORE the playbook engine is invoked");
    }

    [Fact]
    public async Task RunIngestAsync_NoEmissionNodeOutput_SurfacesEmptyResultWithLayer1Fallback()
    {
        var req = new InsightsIngestRequest("doc-1", "M-1", TenantId);
        _ingestDocumentSourceMock
            .Setup(s => s.FetchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeIngestContent());

        _playbookOrchestrationMock
            .Setup(o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<PlaybookRunRequest, string, CancellationToken>((r, _, _) =>
            {
                var runId = Guid.NewGuid();
                var layer1NodeId = Guid.NewGuid();
                var layer1 = NodeOutput.Ok(layer1NodeId, "layer1",
                    new { classification = "Correspondence", confidence = 0.95 });
                var events = new[]
                {
                    PlaybookStreamEvent.RunStarted(runId, r.PlaybookId, 6),
                    PlaybookStreamEvent.NodeCompleted(runId, r.PlaybookId, layer1NodeId, "layer1Classify", layer1),
                    PlaybookStreamEvent.RunCompleted(runId, r.PlaybookId, new PlaybookRunMetrics())
                };
                return ToAsyncEnumerable(events);
            });

        var sut = CreateSut();
        var result = await sut.RunIngestAsync(req);

        result.ObservationsEmitted.Should().Be(0);
        result.Layer1Classification.Should().Be("Correspondence",
            "fallback path surfaces Layer 1 classification when captured");
        result.Layer2Triggered.Should().BeFalse();
    }

    [Fact]
    public async Task RunIngestAsync_RunFailed_PropagatesAsException()
    {
        // Wave C-G4 (task 022): retired the legacy fallback. RunFailed events now
        // propagate as InvalidOperationException; ADR-004 retry/dead-letter policy
        // applies at the InsightsIngestJobHandler / ServiceBusJobProcessor layer.
        var req = new InsightsIngestRequest("doc-1", "M-1", TenantId);

        _ingestDocumentSourceMock
            .Setup(s => s.FetchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeIngestContent());

        _playbookOrchestrationMock
            .Setup(o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<PlaybookRunRequest, string, CancellationToken>((r, _, _) =>
            {
                var runId = Guid.NewGuid();
                var events = new[]
                {
                    PlaybookStreamEvent.RunStarted(runId, r.PlaybookId, 6),
                    PlaybookStreamEvent.RunFailed(runId, r.PlaybookId, "Simulated playbook engine failure")
                };
                return ToAsyncEnumerable(events);
            });

        var sut = CreateSut();
        Func<Task> act = () => sut.RunIngestAsync(req);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .Where(ex => ex.Message.Contains("universal-ingest@v1", StringComparison.Ordinal)
                      && ex.Message.Contains("Simulated playbook engine failure", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunIngestAsync_PlaybookThrows_PropagatesException()
    {
        // Wave C-G4 (task 022): retired the legacy fallback. Engine exceptions now
        // propagate; the orchestrator does NOT swallow them.
        var req = new InsightsIngestRequest("doc-1", "M-1", TenantId);

        _ingestDocumentSourceMock
            .Setup(s => s.FetchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeIngestContent());

        _playbookOrchestrationMock
            .Setup(o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<PlaybookRunRequest, string, CancellationToken>((r, _, _) =>
                ThrowingStreamAsync(new InvalidOperationException("Simulated engine boom")));

        var sut = CreateSut();
        Func<Task> act = () => sut.RunIngestAsync(req);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .Where(ex => ex.Message.Contains("Simulated engine boom", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunIngestAsync_NoExactBindingRow_ThrowsInvalidOperationException()
    {
        // FR-P3-01: when no enabled insights-ask Binding row with sprk_consumercode
        // 'universal-ingest@v1' exists, RunIngestAsync MUST fail loudly — not silently
        // fall back. ResolveBindingAsync's 'default'-row fallback (a row whose
        // ConsumerCode != the requested name) is REJECTED by the exact-code check —
        // running the wrong playbook would be worse than failing.
        _consumerRoutingMock
            .Setup(r => r.ResolveBindingAsync(
                ConsumerTypes.InsightsAsk,
                UniversalIngestPlaybookCanonicalName,
                It.IsAny<IRoutingContext?>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Binding
            {
                BindingId = Guid.NewGuid(),
                ConsumerType = ConsumerTypes.InsightsAsk,
                ConsumerCode = "default", // fallback row — NOT the requested exact code
                PlaybookId = Guid.NewGuid()
            });

        _ingestDocumentSourceMock
            .Setup(s => s.FetchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeIngestContent());

        var sut = CreateSut();
        var req = new InsightsIngestRequest("doc-1", "M-1", TenantId);
        Func<Task> act = () => sut.RunIngestAsync(req);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .Where(ex => ex.Message.Contains("universal-ingest@v1", StringComparison.Ordinal)
                      && ex.Message.Contains("sprk_playbookconsumer", StringComparison.Ordinal));
        _playbookOrchestrationMock.Verify(
            o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "playbook is never invoked when its Binding row is unregistered");
    }

    [Fact]
    public async Task RunIngestAsync_NullBindingResolution_ThrowsInvalidOperationException()
    {
        // Null resolution (no insights-ask rows at all) fails the same honest way.
        _consumerRoutingMock
            .Setup(r => r.ResolveBindingAsync(
                ConsumerTypes.InsightsAsk,
                UniversalIngestPlaybookCanonicalName,
                It.IsAny<IRoutingContext?>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Binding?)null);

        _ingestDocumentSourceMock
            .Setup(s => s.FetchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeIngestContent());

        var sut = CreateSut();
        Func<Task> act = () => sut.RunIngestAsync(new InsightsIngestRequest("doc-1", "M-1", TenantId));

        await act.Should().ThrowAsync<InvalidOperationException>()
            .Where(ex => ex.Message.Contains("universal-ingest@v1", StringComparison.Ordinal));
        _playbookOrchestrationMock.Verify(
            o => o.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public void AssemblePlaybookParameters_ChunksSerializedAsJsonArray()
    {
        var req = new InsightsIngestRequest("doc-1", "M-1", TenantId);
        var content = MakeIngestContent(chunkCount: 3);

        var parameters = InsightsOrchestrator.AssemblePlaybookParameters(req, content);

        parameters.Should().ContainKey("chunksJson");
        var chunksJson = parameters["chunksJson"];
        using var doc = JsonDocument.Parse(chunksJson);
        doc.RootElement.ValueKind.Should().Be(JsonValueKind.Array);
        doc.RootElement.GetArrayLength().Should().Be(3);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Helpers
    // ─────────────────────────────────────────────────────────────────────────

    private static async IAsyncEnumerable<PlaybookStreamEvent> SyntheticEngineStreamAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var runId = Guid.NewGuid();
        var playbookId = Question;
        yield return PlaybookStreamEvent.RunStarted(runId, playbookId, 1);
        await Task.Yield();
        yield return PlaybookStreamEvent.RunCompleted(runId, playbookId, new PlaybookRunMetrics());
    }

    private static async IAsyncEnumerable<PlaybookStreamEvent> RecordingEngineStreamAsync(
        StrongBox<bool> enumerated,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        enumerated.Value = true;
        await foreach (var playbookEvent in SyntheticEngineStreamAsync(ct))
        {
            yield return playbookEvent;
        }
    }

    private static async IAsyncEnumerable<PlaybookStreamEvent> ThrowingStreamAsync(
        Exception ex,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.Yield();
        ct.ThrowIfCancellationRequested();
        yield return PlaybookStreamEvent.RunStarted(Guid.NewGuid(), Guid.NewGuid(), 0);
        throw ex;
    }

    private sealed class TestOptionsMonitor<T> : IOptionsMonitor<T>
    {
        private readonly T _value;
        public TestOptionsMonitor(T value) { _value = value; }
        public T CurrentValue => _value;
        public T Get(string? name) => _value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Task 176 (#1511): Insights search rows are trimmed to the caller's readable documents
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SearchAsync_DocumentTheCallerCannotRead_IsNotReturnedOrSummarized()
    {
        const string callerOid = "0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0";
        const string secret = "SECRET-1511-insights";
        var unreadable = Guid.NewGuid();
        var httpContext = TestHttpContexts.Authenticated(callerOid);
        var trim = new RetrievalAccessTrim(
            new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = httpContext },
            new ReadableDocumentsUserClient(/* nothing readable */),
            // Task 188 round 3: nothing is readable, so no externality lookup and no narrowing may run.
            new Mock<Sprk.Bff.Api.Services.Ai.Context.ICallerSystemUserResolver>(MockBehavior.Strict).Object,
            new Mock<Sprk.Bff.Api.Services.Identity.ISystemUserIdentityResolver>(MockBehavior.Strict).Object,
            Sprk.Bff.Api.Tests.Services.Ai.Handlers.DocumentNarrowingReads.NeverCalled,
            Sprk.Bff.Api.Tests.TestInfrastructure.ExternalVisibilitySeams.Throws,
            NullLogger<RetrievalAccessTrim>.Instance);
        _ragServiceMock
            .Setup(r => r.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RagSearchResponse
            {
                Query = "q",
                Results = new[]
                {
                    new RagSearchResult { Id = "c1", DocumentId = unreadable.ToString(), DocumentName = "Restricted.docx", Content = secret, Score = 0.9 },
                },
                TotalCount = 1,
            });

        // Strict IOpenAiClient: a synthesis call over a leaked hit would throw here.
        var result = await CreateSut(trim).SearchAsync(new InsightsSearchFacadeRequest(
            Query: "q", ParentEntityType: "sprk_matter", ParentEntityId: Guid.NewGuid().ToString(), ArtifactType: null,
            Predicate: null, TopK: 10, TenantId: "tenant-1", CallerPrincipal: httpContext.User));

        result.Results.Should().BeEmpty();
        JsonSerializer.Serialize(result).Should().NotContain(secret).And.NotContain("Restricted.docx");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GroundedPrompt_NamesTheDocumentInOneForm(bool streaming)
    {
        _ragServiceMock
            .Setup(r => r.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RagSearchResponse
            {
                Query = "q",
                Results = [new RagSearchResult { Id = "c1", DocumentId = Guid.NewGuid().ToString(), DocumentName = Name, Content = "Text.", Score = 0.9 }],
                TotalCount = 1,
            });
        var prompts = new List<string>();
        _openAiMock
            .Setup(o => o.GetCompletionAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .Callback((string prompt, string? _, int? _, CancellationToken _) => prompts.Add(prompt))
            .ReturnsAsync("Answer [1].");
        _openAiMock
            .Setup(o => o.StreamCompletionAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .Callback((string prompt, string? _, int? _, CancellationToken _) => prompts.Add(prompt))
            .Returns(NoTokens());

        if (streaming)
        {
            var request = new AssistantQueryFacadeRequest(
                Query: "what is the rent?", ParentEntityType: "matter", ParentEntityId: Guid.NewGuid().ToString(),
                Subject: $"matter:{Guid.NewGuid()}", ForceMode: "rag", ConversationId: null, PreviousTurnSummary: null,
                TenantId: TenantId, CallerOid: "caller-oid", CallerPrincipal: new System.Security.Claims.ClaimsPrincipal());
            await foreach (var _ in CreateSut().AssistantQueryStreamAsync(request)) { }
        }
        else
        {
            await CreateSut().SearchAsync(new InsightsSearchFacadeRequest(
                Query: "q", ParentEntityType: "sprk_matter", ParentEntityId: Guid.NewGuid().ToString(), ArtifactType: null,
                Predicate: null, TopK: 10, TenantId: TenantId, CallerPrincipal: new System.Security.Claims.ClaimsPrincipal()));
        }

        var sent = prompts.First();
        ShouldNameTheFileThisWay(sent);
        sent.Should().Contain($"[1] {Shown} — Text.");
    }

    private static async IAsyncEnumerable<string> NoTokens()
    {
        await Task.CompletedTask;
        yield break;
    }
}
