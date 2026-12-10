// spaarke-ai-platform-consolidation-r1 task 030 (FR-14, #3660; NFR-02; FR-05) — every AI run kind writes its sprk_playbookrun row, with its
// trigger source, through the one writer (PlaybookRunRecordStore). A write failure never fails the run. Runs no person started are recorded
// only while the System-run switch (Analysis:SystemRunRecordsEnabled) is on; it is off by default.
//
// WHAT IS REAL: PlaybookRunRecordStore (over PlaybookRunPersistenceTests' in-memory row store), PlaybookOrchestrationService (the engine),
// PlaybookSchedulerJob (the scheduler's per-user fan-out), AppOnlyAnalysisService (app-only document analysis: the direct-Action spine, the
// tool path and the node path), DetachedPlaybookRunner (the detached coded run, through DetachedBindingRunTests' BindingRunWorld).
// SUBSTITUTED at the module boundaries only: the Dataverse seams (IGenericEntityService, IDataverseService), node and scope readers, node
// executors, the Insights router, SPE, text extraction, Binding routing, the direct-Action resolver and runner (the LLM boundary).
//
// Scope beyond the POML's named cases (task-030 notes, "Tests"): TriggerSourceOf's "a System run that names Person is System" edge, and the
// 24-hour limit still catching a lost unattended run.

using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Insights.Routing;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Integration.Auth.Ai;
using Xunit;
using InMemoryDataverse = Sprk.Bff.Api.Tests.Integration.DataMutation.PlaybookRuns.PlaybookRunPersistenceTests.InMemoryDataverse;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.PlaybookRuns;

/// <summary>
/// FR-14: each run kind (a person's engine run, the scheduler's System engine run, the detached coded run, app-only document analysis)
/// writes one <c>sprk_playbookrun</c> row with its run kind and trigger source; a run no person started has no <c>sprk_triggeredby</c> and no
/// owner read returns it; a failed or slow write leaves the run's outcome alone; the System-run switch is off by default and, off, writes nothing.
/// </summary>
/// <remarks>KEEP data-mutation path (ADR-038): the tests assert the rows each run writes, or that a failed write leaves the run unchanged.</remarks>
public sealed class PlaybookRunEveryKindTests
{
    private const string CallerOid = "0a5e0030-0000-4000-8000-000000000030";

    /// <summary>Task 031: the store's owner reads take the request's principal (the run-row read rule, FR-15), not an oid string.</summary>
    private static readonly ClaimsPrincipal Caller = new(new ClaimsIdentity([new Claim("oid", CallerOid)], "Test"));
    private const string TraceId = "trace-task-030";

    private const int EngineKind = (int)PlaybookRunKind.Engine;
    private const int PromptedKind = (int)PlaybookRunKind.Prompted;
    private const int CodedKind = (int)PlaybookRunKind.Coded;

    private static readonly Guid CallerSystemUserId = Guid.Parse("5a5e0030-0000-4000-8000-000000000030");
    private static readonly Guid TargetUserId = Guid.Parse("5a5e0030-0000-4000-8000-0000000000ff");
    private static readonly Guid ProfilePlaybookId = Guid.Parse("bc71facf-0030-4030-8030-000000000030");

    /// <summary>The six optional columns specialist-legal-agents-r1 adds later through this writer; task 030 must not add them.</summary>
    private static readonly string[] SpecialistColumns =
        ["sprk_profileversion", "sprk_gatedecision", "sprk_routecode", "sprk_reviewref", "sprk_conversationhash", "sprk_agenthash"];

    private readonly InMemoryDataverse _records = new();
    private readonly Mock<INodeService> _nodeService = new();
    private readonly Mock<INodeExecutorRegistry> _executorRegistry = new();
    private readonly Mock<IScopeResolverService> _scopeResolver = new();
    private readonly Mock<IInsightsActionRouter> _insightsRouter = new();
    private readonly Mock<INodeExecutor> _executor = new();
    private readonly Guid _playbookId = Guid.NewGuid();

    public PlaybookRunEveryKindTests()
    {
        _insightsRouter
            .Setup(r => r.ResolveLayer1ActionAsync(It.IsAny<string?>(), It.IsAny<AnalysisAction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? _, AnalysisAction action, CancellationToken _) => action);
        _insightsRouter
            .Setup(r => r.ResolveLayer2ActionAsync(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AnalysisAction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? _, string? __, AnalysisAction action, CancellationToken _) => InsightsLayer2RoutingResult.PassThrough(action));
        _executor.Setup(x => x.Validate(It.IsAny<NodeExecutionContext>())).Returns(NodeValidationResult.Success());
        _executorRegistry.Setup(x => x.GetExecutor(ExecutorType.AiAnalysis)).Returns(_executor.Object);
        _records.Seed(new Entity("systemuser", CallerSystemUserId) { ["azureactivedirectoryobjectid"] = Guid.Parse(CallerOid) });
    }

    // ── Each run kind writes one row with its run kind and trigger source ─────────────────────────────────────────────────────────────

    [Fact(DisplayName = "030 Person engine run: one row, Engine / Person, sprk_triggeredby = the caller (switch off: a person's run is always recorded)")]
    public async Task PersonEngineRun_WritesOneRow_EnginePerson_WithItsStarter()
    {
        OneNode();

        var (runId, events) = await RunAsPersonAsync(Engine(_records, systemRunsOn: false));

        events.Last().Type.Should().Be(PlaybookEventType.RunCompleted);
        var row = SingleRunRow(runId);
        Option(row, PlaybookRunRecordStore.RunKindColumn).Should().Be(EngineKind);
        Option(row, PlaybookRunRecordStore.TriggerSourceColumn).Should().Be((int)PlaybookRunTriggerSource.Person);
        row.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.TriggeredByColumn).Id.Should().Be(CallerSystemUserId);
        EveryRunWriteCarriesATriggerSource();
    }

    [Fact(DisplayName = "030 scheduled run, through the REAL scheduler: one row per user run, Engine / Schedule, no sprk_triggeredby (the target user is not its starter), its node rows")]
    public async Task ScheduledRun_ThroughTheRealScheduler_WritesOneRow_EngineSchedule_WithNoStarter()
    {
        OneNode();

        var result = await RunSchedulerAsync(systemRunsOn: true);

        result.Success.Should().BeTrue();
        var row = _records.Rows(PlaybookRunRecordStore.RunEntity).Should().ContainSingle("one user, one scheduled run, one row").Which;
        Option(row, PlaybookRunRecordStore.RunKindColumn).Should().Be(EngineKind);
        Option(row, PlaybookRunRecordStore.TriggerSourceColumn).Should().Be((int)PlaybookRunTriggerSource.Schedule);
        Option(row, PlaybookRunRecordStore.StatusColumn).Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Completed));
        row.Contains(PlaybookRunRecordStore.TriggeredByColumn).Should().BeFalse("no person started a scheduled run; its userId parameter is the user it targets");
        row.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.PlaybookColumn).Id.Should().Be(_playbookId);
        _records.Rows(PlaybookRunRecordStore.NodeRunEntity).Should().ContainSingle("a recorded System run writes its node rows as a person's run does");
        EveryRunWriteCarriesATriggerSource();
    }

    [Fact(DisplayName = "030 System run with no user (a background job naming no source): one row, Engine / System, no sprk_triggeredby")]
    public async Task SystemRunWithNoUser_WritesARow_WithNoTriggeredBy()
    {
        OneNode();
        var request = new PlaybookRunRequest { PlaybookId = _playbookId, DocumentIds = [], StartedBy = PlaybookRunStartedBy.System };

        var (runId, events) = await DrainAsync(Engine(_records, systemRunsOn: true).ExecuteAppOnlyAsync(request, "tenant-030", CancellationToken.None));

        events.Last().Type.Should().Be(PlaybookEventType.RunCompleted);
        var row = SingleRunRow(runId);
        Option(row, PlaybookRunRecordStore.TriggerSourceColumn).Should().Be((int)PlaybookRunTriggerSource.System);
        row.Contains(PlaybookRunRecordStore.TriggeredByColumn).Should().BeFalse();
        _records.Writes.Where(w => w.LogicalName == PlaybookRunRecordStore.RunEntity)
            .Should().OnlyContain(w => !w.Contains(PlaybookRunRecordStore.TriggeredByColumn), "neither the start nor the final write names a starter");
    }

    [Fact(DisplayName = "030 detached coded run: one row, Coded / Person, sprk_triggeredby = the caller's Dataverse user")]
    public async Task DetachedCodedRun_WritesOneRow_CodedPerson()
    {
        await using var world = new BindingRunWorld();
        var started = await world.Runs.StartBindingRunAsCallerAsync(
            world.CallerContext(), "chat-summarize", "matter-summary", "sprk_matter", world.WritableMatter(), null, CancellationToken.None);
        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        var writes = world.RunRecordWrites(started.Run!.RunId);
        writes.Select(w => w.Id).Distinct().Should().ContainSingle("the start and final writes are upserts of one row");
        writes.Should().OnlyContain(w =>
            Option(w, PlaybookRunRecordStore.RunKindColumn) == CodedKind
            && Option(w, PlaybookRunRecordStore.TriggerSourceColumn) == (int)PlaybookRunTriggerSource.Person
            && w.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.TriggeredByColumn).Id == BindingRunWorld.SystemUserOf(BindingRunWorld.CallerOid));
    }

    [Fact(DisplayName = "030 app-only analysis, direct-Action spine: one row, Prompted / AppOnly, the Action, no playbook, no starter, regarding the document")]
    public async Task AppOnlyAnalysis_DirectActionSpine_WritesOneRow_PromptedAppOnly()
    {
        var app = new AppOnlyWorld(this, systemRunsOn: true);
        var documentId = app.ExtractableDocument();
        var actionId = app.DirectActionSpine();

        var result = await app.Service().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeTrue();
        var row = _records.Rows(PlaybookRunRecordStore.RunEntity).Should().ContainSingle().Which;
        Option(row, PlaybookRunRecordStore.RunKindColumn).Should().Be(PromptedKind);
        Option(row, PlaybookRunRecordStore.TriggerSourceColumn).Should().Be((int)PlaybookRunTriggerSource.AppOnly);
        Option(row, PlaybookRunRecordStore.StatusColumn).Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Completed));
        row.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.ActionColumn).Id.Should().Be(actionId);
        row.Contains(PlaybookRunRecordStore.PlaybookColumn).Should().BeFalse("a prompted run has no playbook");
        row.Contains(PlaybookRunRecordStore.TriggeredByColumn).Should().BeFalse();
        row.GetAttributeValue<string>(PlaybookRunRecordStore.RegardingEntityTypeColumn).Should().Be("sprk_document");
        row.GetAttributeValue<string>(PlaybookRunRecordStore.RegardingRecordIdColumn).Should().Be(documentId.ToString("D"));
        row.GetAttributeValue<DateTime?>(PlaybookRunRecordStore.CompletedOnColumn).Should().NotBeNull();
        _records.Writes.Count(w => w.LogicalName == PlaybookRunRecordStore.RunEntity).Should().Be(2, "a start write (Running) and a final write");
        EveryRunWriteCarriesATriggerSource();
    }

    [Fact(DisplayName = "030 app-only analysis, tool path (no nodes): one row, Engine / AppOnly, with the playbook")]
    public async Task AppOnlyAnalysis_ToolPath_WritesOneRow_EngineAppOnly()
    {
        var app = new AppOnlyWorld(this, systemRunsOn: true);
        var documentId = app.ExtractableDocument();
        app.ToolPath(succeeds: true);

        var result = await app.Service().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeTrue();
        var row = _records.Rows(PlaybookRunRecordStore.RunEntity).Should().ContainSingle().Which;
        Option(row, PlaybookRunRecordStore.RunKindColumn).Should().Be(EngineKind);
        Option(row, PlaybookRunRecordStore.TriggerSourceColumn).Should().Be((int)PlaybookRunTriggerSource.AppOnly);
        Option(row, PlaybookRunRecordStore.StatusColumn).Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Completed));
        row.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.PlaybookColumn).Id.Should().Be(ProfilePlaybookId);
        row.Contains(PlaybookRunRecordStore.TriggeredByColumn).Should().BeFalse();
    }

    [Fact(DisplayName = "030 app-only analysis, node path: the engine writes the one row (Engine / AppOnly); the analysis writes no second row")]
    public async Task AppOnlyAnalysis_NodePath_TheEngineWritesTheOneRow()
    {
        var app = new AppOnlyWorld(this, systemRunsOn: true);
        var documentId = app.ExtractableDocument();
        app.RoutesToProfilePlaybook();
        OneNode(ProfilePlaybookId);

        var result = await app.Service(engine: Engine(_records, systemRunsOn: true)).AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeTrue();
        var row = _records.Rows(PlaybookRunRecordStore.RunEntity).Should().ContainSingle("the node path is recorded once, by the engine").Which;
        Option(row, PlaybookRunRecordStore.RunKindColumn).Should().Be(EngineKind);
        Option(row, PlaybookRunRecordStore.TriggerSourceColumn).Should().Be((int)PlaybookRunTriggerSource.AppOnly);
        row.Contains(PlaybookRunRecordStore.TriggeredByColumn).Should().BeFalse();
    }

    // ── A failed or slow write never changes the run ─────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "030 fail-safe: a scheduled System run whose writes throw, or whose first write never returns, has the same events and outcome; the failure is logged")]
    [InlineData("throws")]
    [InlineData("hangs")]
    public async Task SystemRun_WhenTheWriteFailsOrHangs_TheRunHasItsOwnOutcome(string failure)
    {
        OneNode();
        var baseline = await DrainAsync(Engine(null, systemRunsOn: true).ExecuteAppOnlyAsync(ScheduledRequest(), "tenant-030", CancellationToken.None));
        var store = failure == "throws" ? new InMemoryDataverse { FailWrites = true } : new InMemoryDataverse { HangAfterFirstRunWrite = true };
        var logger = new CapturingLogger<PlaybookOrchestrationService>();

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (_, events) = await DrainAsync(Engine(store, systemRunsOn: true, logger).ExecuteAppOnlyAsync(ScheduledRequest(), "tenant-030", CancellationToken.None));
        clock.Stop();

        events.Select(e => (e.Type, e.NodeId)).Should().Equal(baseline.Events.Select(e => (e.Type, e.NodeId)));
        events.Last().Type.Should().Be(PlaybookEventType.RunCompleted);
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20), "each record call is bounded at 5 s");
        logger.Has(PlaybookOrchestrationService.PersistFailedOutcome).Should().BeTrue();
        store.WriteAttempts.Should().BeGreaterThan(0, "the switch is on, so the run tried to write");
    }

    [Theory(DisplayName = "030 fail-safe: app-only analysis whose run-row writes throw, or whose first write never returns, still succeeds and updates the document")]
    [InlineData("throws")]
    [InlineData("hangs")]
    public async Task AppOnlyAnalysis_WhenTheWriteFailsOrHangs_StillSucceeds(string failure)
    {
        var records = failure == "throws" ? new InMemoryDataverse { FailWrites = true } : new InMemoryDataverse { HangAfterFirstRunWrite = true };
        var app = new AppOnlyWorld(this, systemRunsOn: true, records);
        var documentId = app.ExtractableDocument();
        app.DirectActionSpine();

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await app.Service().AnalyzeDocumentAsync(documentId);
        clock.Stop();

        result.IsSuccess.Should().BeTrue("a run-row write never fails the analysis");
        app.Dataverse.Verify(x => x.UpdateDocumentFieldsAsync(documentId.ToString(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()), Times.Once);
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20), "each write is bounded at 5 s");
        app.Logger.Has(PlaybookRunRecordStore.WriteFailedOutcome).Should().BeTrue();
        records.WriteAttempts.Should().Be(2, "the start write and the final write are each attempted once");
    }

    [Fact(DisplayName = "030 fail-safe: a detached coded run whose run-row writes throw still completes")]
    public async Task DetachedCodedRun_WhenTheWriteThrows_StillCompletes()
    {
        await using var world = new BindingRunWorld();
        world.RunRecords.Setup(e => e.UpsertAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Dataverse unavailable (test)."));
        var http = world.CallerContext();

        var started = await world.Runs.StartBindingRunAsCallerAsync(http, "chat-summarize", "matter-summary", "sprk_matter", world.WritableMatter(), null, CancellationToken.None);
        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        (await world.Runs.ReadAsCallerAsync(world.CallerContext(), started.Run!.RunId, CancellationToken.None))!.Phase.Should().Be(PlaybookRunPhase.Completed);
    }

    // ── The System-run switch ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "030 switch: Analysis:SystemRunRecordsEnabled defaults OFF (unset in configuration, and with no options at all); a person's run is recorded either way")]
    public void TheSystemRunSwitch_DefaultsOff()
    {
        new AnalysisOptions().SystemRunRecordsEnabled.Should().BeFalse();
        var bound = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Analysis:Enabled"] = "true" }).Build()
            .GetSection(AnalysisOptions.SectionName).Get<AnalysisOptions>()!;
        bound.SystemRunRecordsEnabled.Should().BeFalse();

        foreach (var store in new[] { new PlaybookRunRecordStore(_records), new PlaybookRunRecordStore(_records, Options.Create(bound)) })
        {
            store.Records(PlaybookRunTriggerSource.Person).Should().BeTrue();
            Enum.GetValues<PlaybookRunTriggerSource>().Where(s => s != PlaybookRunTriggerSource.Person)
                .Should().OnlyContain(s => !store.Records(s), "a run no person started is not recorded until the switch is turned on");
        }

        var on = new PlaybookRunRecordStore(_records, Options.Create(new AnalysisOptions { SystemRunRecordsEnabled = true }));
        Enum.GetValues<PlaybookRunTriggerSource>().Should().OnlyContain(s => on.Records(s));
    }

    [Fact(DisplayName = "030 switch OFF: the real scheduler's runs write nothing and succeed")]
    public async Task SwitchOff_ScheduledRun_WritesNothing_AndSucceeds()
    {
        OneNode();

        var result = await RunSchedulerAsync(systemRunsOn: false);

        result.Success.Should().BeTrue();
        _executor.Verify(x => x.ExecuteAsync(It.IsAny<NodeExecutionContext>(), It.IsAny<CancellationToken>()), Times.Once, "the run ran");
        _records.WriteAttempts.Should().Be(0, "no run row and no node row");
    }

    [Fact(DisplayName = "030 switch OFF: app-only analysis writes nothing and succeeds")]
    public async Task SwitchOff_AppOnlyAnalysis_WritesNothing_AndSucceeds()
    {
        var app = new AppOnlyWorld(this, systemRunsOn: false);
        var documentId = app.ExtractableDocument();
        app.DirectActionSpine();

        var result = await app.Service().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeTrue();
        _records.WriteAttempts.Should().Be(0);
    }

    // ── A failed run of a new kind stores a code from the shipped failure-category vocabulary (FR-05, ADR-017) ──────────────────────────

    [Fact(DisplayName = "030 failed scheduled run: Failed, its node's code on sprk_errorcode, which maps to a shipped failure category")]
    public async Task FailedScheduledRun_StoresACodeOfTheShippedVocabulary()
    {
        var node = OneNode();
        _executor.Setup(x => x.ExecuteAsync(It.IsAny<NodeExecutionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(NodeOutput.Error(node.Id, node.OutputVariable, "model refused", NodeErrorCodes.ModelError));

        var (runId, _) = await DrainAsync(Engine(_records, systemRunsOn: true).ExecuteAppOnlyAsync(ScheduledRequest(), "tenant-030", CancellationToken.None));

        var row = SingleRunRow(runId);
        Option(row, PlaybookRunRecordStore.StatusColumn).Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Failed));
        var code = row.GetAttributeValue<string>(PlaybookRunRecordStore.ErrorCodeColumn);
        code.Should().Be("playbook_node_failed:MODEL_ERROR");
        PlaybookFailureCategories.All.Should().Contain(PlaybookFailureCategories.FromCode(code));
    }

    [Fact(DisplayName = "030 failed app-only analysis (tool path, no tool succeeds): Failed with a stable code that maps to a shipped category; no analysis text is stored")]
    public async Task FailedAppOnlyAnalysis_StoresACodeOfTheShippedVocabulary()
    {
        var app = new AppOnlyWorld(this, systemRunsOn: true);
        var documentId = app.ExtractableDocument();
        app.ToolPath(succeeds: false);

        var result = await app.Service().AnalyzeDocumentAsync(documentId);

        result.IsSuccess.Should().BeFalse();
        var row = _records.Rows(PlaybookRunRecordStore.RunEntity).Should().ContainSingle().Which;
        Option(row, PlaybookRunRecordStore.StatusColumn).Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Failed));
        var code = row.GetAttributeValue<string>(PlaybookRunRecordStore.ErrorCodeColumn);
        code.Should().Be(PlaybookRunReasonCodes.Failed);
        PlaybookFailureCategories.All.Should().Contain(PlaybookFailureCategories.FromCode(code));
        row.Contains(PlaybookRunRecordStore.ErrorMessageColumn).Should().BeFalse("the analysis's own message can carry exception text (ADR-015)");
    }

    // ── Reads: no starter, no owner read; a row with no source reads as Person; staleness follows the source ────────────────────────────

    [Fact(DisplayName = "030 negative: the owner reads return null for a row with no sprk_triggeredby (GetOwnedRunAsync, GetOwnedRunLinkAsync, GetOwnedCodedRunAsync)")]
    public async Task OwnerReads_ReturnNull_ForARowWithNoStarter()
    {
        var store = new PlaybookRunRecordStore(_records);
        var engineRun = Guid.NewGuid();
        var codedRun = Guid.NewGuid();
        await store.WriteRunAsync(SystemRecord(engineRun) with { PlaybookId = _playbookId }, CancellationToken.None);
        await store.WriteRunAsync(SystemRecord(codedRun) with { Kind = PlaybookRunKind.Coded, BindingId = Guid.NewGuid() }, CancellationToken.None);

        (await store.GetOwnedRunAsync(engineRun, Caller, CancellationToken.None)).Should().BeNull();
        (await store.GetOwnedRunLinkAsync(engineRun, Caller, CancellationToken.None)).Should().BeNull();
        (await store.GetOwnedCodedRunAsync(codedRun, Caller, CancellationToken.None)).Should().BeNull();
        (await Engine(_records, systemRunsOn: true).GetRunStatusAsync(engineRun, CancellationToken.None)).Should().BeNull(
            "the REST status read answers it as an unknown run");
    }

    [Fact(DisplayName = "030 legacy row: a row written before sprk_triggersource (or with an unknown value) reads as Person; every new write carries the column")]
    public async Task ARowWithNoTriggerSource_ReadsAsPerson()
    {
        var legacy = Guid.NewGuid();
        _records.Seed(new Entity(PlaybookRunRecordStore.RunEntity, legacy)
        {
            [PlaybookRunRecordStore.PlaybookColumn] = new EntityReference(PlaybookRunRecordStore.PlaybookEntity, _playbookId),
            [PlaybookRunRecordStore.StatusColumn] = new OptionSetValue(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Completed)),
            [PlaybookRunRecordStore.StartedOnColumn] = DateTime.UtcNow.AddMinutes(-5),
            [PlaybookRunRecordStore.TriggeredByColumn] = new EntityReference("systemuser", CallerSystemUserId),
        });
        var store = new PlaybookRunRecordStore(_records);

        (await store.GetOwnedRunAsync(legacy, Caller, CancellationToken.None))!.TriggerSource.Should().Be(PlaybookRunTriggerSource.Person);
        PlaybookRunRecordStore.ReadTriggerSource(new Entity(PlaybookRunRecordStore.RunEntity)).Should().Be(PlaybookRunTriggerSource.Person);
        PlaybookRunRecordStore.ReadTriggerSource(new Entity(PlaybookRunRecordStore.RunEntity) { [PlaybookRunRecordStore.TriggerSourceColumn] = new OptionSetValue(42) })
            .Should().Be(PlaybookRunTriggerSource.Person);

        foreach (var source in Enum.GetValues<PlaybookRunTriggerSource>())
        {
            var runId = Guid.NewGuid();
            await store.WriteRunAsync(SystemRecord(runId) with { TriggerSource = source }, CancellationToken.None);
            Option(_records.Row(PlaybookRunRecordStore.RunEntity, runId), PlaybookRunRecordStore.TriggerSourceColumn).Should().Be((int)source);
            PlaybookRunRecordStore.ReadTriggerSource(_records.Row(PlaybookRunRecordStore.RunEntity, runId)).Should().Be(source);
        }
    }

    [Theory(DisplayName = "030 staleness (mcp-r2 watch 1): a run no person started, still Running after 2 hours, does not read as timed out; a person's does; 25 hours does for every source")]
    [InlineData(PlaybookRunTriggerSource.Schedule)]
    [InlineData(PlaybookRunTriggerSource.AppOnly)]
    [InlineData(PlaybookRunTriggerSource.System)]
    [InlineData(PlaybookRunTriggerSource.Intake)]
    public void AnUnattendedRunPast60Minutes_IsNotReadAsTimedOut(PlaybookRunTriggerSource source)
    {
        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        StoredRun(now.AddHours(-2), source).AsTimedOutIfStale(now, StoredRunStaleness.LimitFor(source)).Should().BeNull();
        StoredCoded(now.AddHours(-2), source).AsTimedOutIfStale(now, StoredRunStaleness.LimitFor(source)).Should().BeNull();
        StoredRun(now.AddHours(-2), PlaybookRunTriggerSource.Person)
            .AsTimedOutIfStale(now, StoredRunStaleness.LimitFor(PlaybookRunTriggerSource.Person))!.ErrorCode.Should().Be(PlaybookRunReasonCodes.TimedOut);
        StoredRun(now.AddHours(-25), source).AsTimedOutIfStale(now, StoredRunStaleness.LimitFor(source))!.State
            .Should().Be(PlaybookRunState.Failed, "a run lost to a restart is still found, after a day");
        StoredRunStaleness.LimitFor(PlaybookRunTriggerSource.Person).Should().Be(PlaybookRunLimits.StaleRunningAfter);
    }

    [Fact(DisplayName = "030 staleness through the read path: a stored Running run of a non-Person source, 2 hours old, reads Running on the REST status read")]
    public async Task TheStatusRead_UsesTheSourcesLimit()
    {
        var runId = Guid.NewGuid();
        // A run a person started for the intake pipeline (task 063): it has a starter, so the owner read returns it, and its source's limit.
        await new PlaybookRunRecordStore(_records).WriteRunAsync(new PlaybookRunRecord
        {
            RunId = runId,
            PlaybookId = _playbookId,
            TriggerSource = PlaybookRunTriggerSource.Intake,
            TriggeredBy = CallerSystemUserId,
            State = PlaybookRunState.Running,
            StartedAt = DateTimeOffset.UtcNow.AddHours(-2),
        }, CancellationToken.None);

        var status = await Engine(_records, systemRunsOn: false).GetRunStatusAsync(runId, CancellationToken.None);

        status!.State.Should().Be(PlaybookRunState.Running, "the 60-minute rule is a person's; this run's source gets the unattended limit");
    }

    [Theory(DisplayName = "030 edge: the app-only entry's trigger source; a person's run is Person, a System run naming none or Person is System")]
    [InlineData(PlaybookRunStartedBy.Person, PlaybookRunTriggerSource.Schedule, PlaybookRunTriggerSource.Person)]
    [InlineData(PlaybookRunStartedBy.System, null, PlaybookRunTriggerSource.System)]
    [InlineData(PlaybookRunStartedBy.System, PlaybookRunTriggerSource.Person, PlaybookRunTriggerSource.System)]
    [InlineData(PlaybookRunStartedBy.System, PlaybookRunTriggerSource.Schedule, PlaybookRunTriggerSource.Schedule)]
    [InlineData(PlaybookRunStartedBy.System, PlaybookRunTriggerSource.AppOnly, PlaybookRunTriggerSource.AppOnly)]
    public void TriggerSourceOf_TheAppOnlyEntry(PlaybookRunStartedBy startedBy, PlaybookRunTriggerSource? named, PlaybookRunTriggerSource expected) =>
        PlaybookOrchestrationService.TriggerSourceOf(new PlaybookRunRequest
        {
            PlaybookId = _playbookId,
            DocumentIds = [],
            StartedBy = startedBy,
            TriggerSource = named,
        }).Should().Be(expected);

    // ── The solution schema ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "030 schema: Entity.xml has sprk_triggeredby RequiredLevel none and the sprk_triggersource choice, and none of the six specialist columns; the script adds the same")]
    public void TheSolutionSchema_HasTheAgreedColumns_AndNoSpecialistColumn()
    {
        var entityXml = Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_playbookrun", "Entity.xml");
        var attributes = XDocument.Load(entityXml).Descendants("attribute").ToDictionary(a => (string)a.Attribute("PhysicalName")!, StringComparer.OrdinalIgnoreCase);

        ((string?)attributes["sprk_triggeredby"].Element("RequiredLevel")).Should().Be("none");
        var source = attributes["sprk_triggersource"];
        ((string?)source.Element("Type")).Should().Be("picklist");
        ((string?)source.Element("RequiredLevel")).Should().Be("none");
        source.Descendants("option")
            .Select(o => ((int)o.Attribute("value")!, (string)o.Descendants("label").First().Attribute("description")!))
            .Should().Equal(Enum.GetValues<PlaybookRunTriggerSource>().Select(s => ((int)s, s.ToString())), "the choice and the enum are one list");
        attributes.Keys.Should().NotContain(SpecialistColumns);

        var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "dataverse", "Add-PlaybookRunColumns.ps1"));
        script.Should().Contain("New-PicklistColumn \"sprk_triggersource\"");
        script.Should().Contain("@{ Entity = \"sprk_playbookrun\"; Name = \"sprk_triggeredby\" }", "the script relaxes sprk_triggeredby as the solution does");
        foreach (var source2 in Enum.GetValues<PlaybookRunTriggerSource>())
        {
            script.Should().Contain($"@{{ Value = {(int)source2}; Label = \"{source2}\";");
        }

        foreach (var column in SpecialistColumns)
        {
            script.Should().NotContain($"\"{column}\"");
        }
    }

    // ── Harness ──────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private PlaybookOrchestrationService Engine(InMemoryDataverse? records, bool systemRunsOn, ILogger<PlaybookOrchestrationService>? logger = null) => new(
        _nodeService.Object,
        _executorRegistry.Object,
        _scopeResolver.Object,
        Mock.Of<IAnalysisOrchestrationService>(),
        _insightsRouter.Object,
        new TemplateEngine(NullLogger<TemplateEngine>.Instance),
        logger ?? NullLogger<PlaybookOrchestrationService>.Instance,
        contextEventEmitter: null,
        runRecordStore: records is null ? null : Store(records, systemRunsOn),
        httpContextAccessor: new HttpContextAccessor { HttpContext = CallerContext() });

    private static PlaybookRunRecordStore Store(InMemoryDataverse records, bool systemRunsOn) =>
        new(records, Options.Create(new AnalysisOptions { SystemRunRecordsEnabled = systemRunsOn }));

    private PlaybookNodeDto OneNode(Guid? playbookId = null)
    {
        var node = new PlaybookNodeDto
        {
            Id = Guid.NewGuid(),
            Name = "Notify",
            ActionId = Guid.NewGuid(),
            OutputVariable = "notify",
            ExecutionOrder = 1,
            DependsOn = [],
            IsActive = true,
            NodeType = NodeType.AIAnalysis,
            SprkExecutortype = ExecutorType.AiAnalysis,
        };
        _nodeService.Setup(x => x.GetNodesAsync(playbookId ?? _playbookId, It.IsAny<CancellationToken>())).ReturnsAsync([node]);
        _scopeResolver.Setup(x => x.ResolveNodeScopesAsync(node.Id, It.IsAny<CancellationToken>())).ReturnsAsync(new ResolvedScopes([], [], []));
        _scopeResolver.Setup(x => x.GetActionAsync(node.ActionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AnalysisAction { Id = node.ActionId, Name = node.Name, SystemPrompt = "Test." });
        _executor.Setup(x => x.ExecuteAsync(It.IsAny<NodeExecutionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((NodeExecutionContext ctx, CancellationToken _) => NodeOutput.Ok(ctx.Node.Id, ctx.Node.OutputVariable, data: null, confidence: 0.9));
        return node;
    }

    /// <summary>A request as <c>PlaybookSchedulerJob</c> builds it for one user.</summary>
    private PlaybookRunRequest ScheduledRequest() => new()
    {
        PlaybookId = _playbookId,
        DocumentIds = [],
        StartedBy = PlaybookRunStartedBy.System,
        TriggerSource = PlaybookRunTriggerSource.Schedule,
        Parameters = new Dictionary<string, string> { ["userId"] = TargetUserId.ToString() },
    };

    private static PlaybookRunRecord SystemRecord(Guid runId) => new()
    {
        RunId = runId,
        TriggerSource = PlaybookRunTriggerSource.System,
        State = PlaybookRunState.Completed,
        StartedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
        CompletedAt = DateTimeOffset.UtcNow,
    };

    /// <summary>The REAL scheduler over one due notification playbook and one active user; its scope's engine writes to <see cref="_records"/>.</summary>
    private async Task<JobRunResult> RunSchedulerAsync(bool systemRunsOn)
    {
        var schedulerDataverse = new Mock<IGenericEntityService>();
        schedulerDataverse.Setup(s => s.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_analysisplaybook"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity> { new("sprk_analysisplaybook", _playbookId) { ["sprk_name"] = "Tasks Overdue" } }));
        schedulerDataverse.Setup(s => s.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "systemuser"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity> { new("systemuser", TargetUserId) { ["fullname"] = "Target User" } }));
        schedulerDataverse.Setup(s => s.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var services = new ServiceCollection();
        services.AddSingleton(schedulerDataverse.Object);
        services.AddScoped<IPlaybookOrchestrationService>(_ => Engine(_records, systemRunsOn));
        await using var provider = services.BuildServiceProvider();

        var scheduler = new PlaybookSchedulerJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["TENANT_ID"] = "tenant-030" }).Build(),
            NullLogger<PlaybookSchedulerJob>.Instance);
        return await scheduler.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), Guid.NewGuid().ToString("N"), JobRunTrigger.Scheduled, new Dictionary<string, object>()),
            CancellationToken.None);
    }

    private async Task<(Guid RunId, List<PlaybookStreamEvent> Events)> RunAsPersonAsync(PlaybookOrchestrationService engine) =>
        await DrainAsync(engine.ExecuteAsync(
            new PlaybookRunRequest { PlaybookId = _playbookId, DocumentIds = [], RunUserId = CallerSystemUserId },
            CallerContext(),
            CancellationToken.None));

    private static async Task<(Guid RunId, List<PlaybookStreamEvent> Events)> DrainAsync(IAsyncEnumerable<PlaybookStreamEvent> run)
    {
        var events = new List<PlaybookStreamEvent>();
        await foreach (var evt in run)
        {
            events.Add(evt);
        }

        return (events.First().RunId, events);
    }

    private static DefaultHttpContext CallerContext() => new()
    {
        TraceIdentifier = TraceId,
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", CallerOid)], "TestAuth")),
    };

    private Entity SingleRunRow(Guid runId)
    {
        _records.Rows(PlaybookRunRecordStore.RunEntity).Should().ContainSingle();
        return _records.Row(PlaybookRunRecordStore.RunEntity, runId);
    }

    private void EveryRunWriteCarriesATriggerSource() =>
        _records.Writes.Where(w => w.LogicalName == PlaybookRunRecordStore.RunEntity)
            .Should().NotBeEmpty().And.OnlyContain(w => w.Contains(PlaybookRunRecordStore.TriggerSourceColumn), "every new row carries sprk_triggersource");

    private static int? Option(Entity row, string column) => row.GetAttributeValue<OptionSetValue>(column)?.Value;

    private StoredPlaybookRun StoredRun(DateTimeOffset startedAt, PlaybookRunTriggerSource source) =>
        new(Guid.NewGuid(), _playbookId, PlaybookRunState.Running, startedAt, null, null, [], CallerOid, [], TriggerSource: source);

    private static StoredCodedRun StoredCoded(DateTimeOffset startedAt, PlaybookRunTriggerSource source) =>
        new(Guid.NewGuid(), Guid.NewGuid(), PlaybookRunState.Running, startedAt, null, null, null, TriggerSource: source);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "dataverse")))
        {
            dir = dir.Parent;
        }

        return dir!.FullName;
    }

    /// <summary>App-only document analysis over this test's run-record rows, with the document, SPE and AI boundaries substituted.</summary>
    private sealed class AppOnlyWorld
    {
        private readonly PlaybookRunEveryKindTests _test;
        private readonly InMemoryDataverse _records;
        private readonly bool _systemRunsOn;
        private readonly Mock<ISpeFileOperations> _spe = new();
        private readonly Mock<ITextExtractor> _extractor = new();
        private readonly Mock<IConsumerRoutingService> _routing = new();
        private readonly Mock<IPlaybookLookupService> _playbookLookup = new();
        private readonly Mock<IToolHandlerRegistry> _registry = new();
        private readonly Mock<IScopeResolverService> _scopes = new();
        private IActionResolver? _resolver;
        private IActionRunner? _runner;

        public AppOnlyWorld(PlaybookRunEveryKindTests test, bool systemRunsOn, InMemoryDataverse? records = null)
        {
            _test = test;
            _systemRunsOn = systemRunsOn;
            _records = records ?? test._records;
        }

        public Mock<IDataverseService> Dataverse { get; } = new();

        public CapturingLogger<AppOnlyAnalysisService> Logger { get; } = new();

        public AppOnlyAnalysisService Service(IPlaybookOrchestrationService? engine = null) => new(
            Dataverse.Object,
            Dataverse.Object,
            _spe.Object,
            _extractor.Object,
            Mock.Of<IPlaybookService>(),
            _playbookLookup.Object,
            _routing.Object,
            _scopes.Object,
            _registry.Object,
            _test._nodeService.Object,
            engine ?? Mock.Of<IPlaybookOrchestrationService>(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            Logger,
            TestRecordContainerResolver.ForBusinessUnitContainers("drive-030"),
            _resolver,
            _runner,
            Store(_records, _systemRunsOn));

        public Guid ExtractableDocument()
        {
            var documentId = Guid.NewGuid();
            var document = new DocumentEntity
            {
                Id = documentId.ToString(),
                Name = "nda.pdf",
                FileName = "nda.pdf",
                GraphDriveId = "drive-030",
                GraphItemId = $"item-{documentId:N}",
                Status = DocumentStatus.Active,
            };
            Dataverse.Setup(x => x.GetDocumentAsync(documentId.ToString(), It.IsAny<CancellationToken>())).ReturnsAsync(document);
            _extractor.Setup(x => x.IsSupported(It.IsAny<string>())).Returns(true);
            _spe.Setup(x => x.DownloadFileAsync(document.GraphDriveId!, document.GraphItemId!, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new MemoryStream("contract text"u8.ToArray()));
            _extractor.Setup(x => x.ExtractAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new TextExtractionResult { Success = true, Text = "contract text" });
            Dataverse.Setup(x => x.CreateAnalysisAsync(It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(),
                    It.IsAny<AnalysisRegardingTarget?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Guid.NewGuid());
            return documentId;
        }

        /// <summary>The direct-Action profiling spine (ADR-043): the "Document Profiler" Action, one structured LLM call.</summary>
        public Guid DirectActionSpine()
        {
            var actionId = Guid.NewGuid();
            var resolver = new Mock<IActionResolver>();
            resolver.Setup(r => r.ResolveAsync(ConsumerTypes.DocumentProfile, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction { Id = actionId, Name = "Document Profiler", SystemPrompt = "profile", OutputSchemaJson = "{\"type\":\"object\"}" });
            var runner = new Mock<IActionRunner>();
            runner.Setup(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<DocumentText>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(JsonDocument.Parse("{\"sprk_filesummary\":\"A summary\",\"sprk_filetldr\":\"tldr\"}").RootElement.Clone());
            _resolver = resolver.Object;
            _runner = runner.Object;
            return actionId;
        }

        /// <summary>"Document Profile" resolves through the Binding table to <see cref="ProfilePlaybookId"/>.</summary>
        public void RoutesToProfilePlaybook()
        {
            _routing.Setup(x => x.ResolveAsync(ConsumerTypes.DocumentProfile, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ProfilePlaybookId);
            _playbookLookup.Setup(x => x.GetByIdAsync(ProfilePlaybookId.ToString(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PlaybookResponse { Id = ProfilePlaybookId, Name = "Document Profile", IsPublic = true, ToolIds = [Guid.NewGuid()] });
        }

        /// <summary>The playbook's legacy tool path (no nodes): one tool, whose handler succeeds with output or fails.</summary>
        public void ToolPath(bool succeeds)
        {
            RoutesToProfilePlaybook();
            _test._nodeService.Setup(x => x.GetNodesAsync(ProfilePlaybookId, It.IsAny<CancellationToken>())).ReturnsAsync([]);
            var tool = new AnalysisTool { Id = Guid.NewGuid(), Name = "Summary", Type = ToolType.Summary, HandlerClass = "SummaryHandler" };
            _scopes.Setup(x => x.ResolvePlaybookScopesAsync(ProfilePlaybookId, It.IsAny<CancellationToken>())).ReturnsAsync(new ResolvedScopes([], [], [tool]));
            var handler = new Mock<IAnalysisToolHandler>();
            handler.Setup(h => h.Validate(It.IsAny<ToolExecutionContext>(), It.IsAny<AnalysisTool>())).Returns(ToolValidationResult.Success());
            handler.Setup(h => h.ExecuteAsync(It.IsAny<ToolExecutionContext>(), It.IsAny<AnalysisTool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((ToolExecutionContext ctx, AnalysisTool t, CancellationToken ct) => succeeds
                    ? ToolResult.Ok(handlerId: "SummaryHandler", toolId: t.Id, toolName: t.Name, data: new { fullText = "The agreement is mutual." }, summary: "profile", confidence: 0.95)
                    : ToolResult.Error(handlerId: "SummaryHandler", toolId: t.Id, toolName: t.Name, errorMessage: "SECRET-TOOL-FAILURE-TEXT"));
            _registry.Setup(x => x.GetHandler("SummaryHandler")).Returns(handler.Object);
        }
    }

    /// <summary>Records each log entry's structured properties (identifiers and codes only reach the logs; ADR-015).</summary>
    internal sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly object _gate = new();
        private readonly List<IReadOnlyDictionary<string, object?>> _entries = new();

        public bool Has(string outcome)
        {
            lock (_gate)
            {
                return _entries.Any(e => Equals(e.GetValueOrDefault("Outcome"), outcome));
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var properties = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.ToDictionary(p => p.Key, p => p.Value)
                : new Dictionary<string, object?>();
            lock (_gate)
            {
                _entries.Add(properties);
            }
        }
    }
}
