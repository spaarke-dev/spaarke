// spaarke-ai-platform-consolidation-r1 task 062 (FR-24a, FR-15; column name agreed with mcp-r2 2026-12-08) - the server-set "on behalf of"
// lookup on the run row (sprk_onbehalfofuser).
//
// WHAT IS REAL: PlaybookRunRecordStore (the one writer and the one read decision), PlaybookOrchestrationService (the engine's person run),
// DetachedPlaybookRunner (the detached coded run, through BindingRunWorld), the MCP tools spaarke_run_playbook / spaarke_get_playbook_run /
// spaarke_get_playbook_run_results and the REST status and detail reads (through RunReadAccessWorld), PlaybookParameterPolicy, RunArguments,
// the solution XML and the column script (read from disk).
// SUBSTITUTED at the module boundaries only: the Dataverse seams, node and scope readers, node executors, the Insights router and the
// caller's access data (as in the 030 and 031 tests).
// KEEP path: data-mutation (ADR-038): the rows a run writes, and who may read them.
//
// Scope beyond the POML's named cases (task-062 notes, "Tests"): the Person-run invariant (the writer never lets a person's run name anyone but
// its starter), the dangling-reference read, cancel staying starter-only for the on-behalf-of person, and the reflection and source guards
// behind "no request path can set it".

using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.Insights.Routing;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Sprk.Bff.Api.Tests.Integration.Auth.Ai;
using Xunit;
using InMemoryDataverse = Sprk.Bff.Api.Tests.Integration.DataMutation.PlaybookRuns.PlaybookRunPersistenceTests.InMemoryDataverse;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.PlaybookRuns;

/// <summary>
/// FR-24a: <c>sprk_onbehalfofuser</c> is written only by server code, through <see cref="PlaybookRunRecordStore"/>; a person's run carries its
/// caller (the starter); no request path sets it. FR-15: the person it names reads the run row as its starter does, except cancel.
/// </summary>
public sealed class PlaybookRunOnBehalfOfTests
{
    private const string CallerOid = "0a5e0062-0000-4000-8000-000000000062";
    private const string TraceId = "trace-task-062";

    private static readonly Guid CallerSystemUserId = Guid.Parse("5a5e0062-0000-4000-8000-000000000062");
    private static readonly Guid OtherUserId = Guid.Parse("5a5e0062-0000-4000-8000-0000000000aa");
    private static readonly Guid TargetUserId = Guid.Parse("5a5e0062-0000-4000-8000-0000000000ff");
    private const string OnBehalfOid = "0a5e0062-0000-4000-8000-0000000000b0";
    private static readonly Guid OnBehalfSystemUserId = Guid.Parse("5a5e0062-0000-4000-8000-0000000000b0");

    private readonly InMemoryDataverse _records = new();
    private readonly Mock<INodeService> _nodeService = new();
    private readonly Mock<INodeExecutorRegistry> _executorRegistry = new();
    private readonly Mock<IScopeResolverService> _scopeResolver = new();
    private readonly Mock<IInsightsActionRouter> _insightsRouter = new();
    private readonly Mock<INodeExecutor> _executor = new();
    private readonly Guid _playbookId = Guid.NewGuid();

    public PlaybookRunOnBehalfOfTests()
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

    // ── Writes ───────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "062 person engine run: sprk_onbehalfofuser = the caller = sprk_triggeredby, on the start write and the final write")]
    public async Task PersonEngineRun_WritesTheCaller_AsOnBehalfOf()
    {
        OneNode();

        var (runId, events) = await RunAsPersonAsync(Engine(_records));

        events.Last().Type.Should().Be(PlaybookEventType.RunCompleted);
        var row = _records.Row(PlaybookRunRecordStore.RunEntity, runId);
        row.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.OnBehalfOfColumn).Id.Should().Be(CallerSystemUserId);
        row.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.OnBehalfOfColumn).LogicalName.Should().Be("systemuser");
        row.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.TriggeredByColumn).Id.Should().Be(CallerSystemUserId);
        _records.Writes.Where(w => w.LogicalName == PlaybookRunRecordStore.RunEntity)
            .Should().HaveCountGreaterThan(1).And.OnlyContain(w => w.Contains(PlaybookRunRecordStore.OnBehalfOfColumn), "every write carries the whole run");
    }

    [Fact(DisplayName = "062 detached coded run: sprk_onbehalfofuser = the caller's Dataverse user = sprk_triggeredby")]
    public async Task DetachedCodedRun_WritesTheCaller_AsOnBehalfOf()
    {
        await using var world = new BindingRunWorld();
        var started = await world.Runs.StartBindingRunAsCallerAsync(
            world.CallerContext(), "chat-summarize", "matter-summary", "sprk_matter", world.WritableMatter(), null, CancellationToken.None);
        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        var writes = world.RunRecordWrites(started.Run!.RunId);
        writes.Should().NotBeEmpty().And.OnlyContain(w =>
            w.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.OnBehalfOfColumn).Id == BindingRunWorld.SystemUserOf(BindingRunWorld.CallerOid)
            && w.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.TriggeredByColumn).Id == BindingRunWorld.SystemUserOf(BindingRunWorld.CallerOid));
    }

    [Fact(DisplayName = "062 scheduled run (no producer wired yet): no sprk_onbehalfofuser is written, so no schedule or request invents one")]
    public async Task ScheduledRun_WritesNoOnBehalfOf()
    {
        OneNode();
        var request = new PlaybookRunRequest
        {
            PlaybookId = _playbookId,
            DocumentIds = [],
            StartedBy = PlaybookRunStartedBy.System,
            TriggerSource = PlaybookRunTriggerSource.Schedule,
            Parameters = new Dictionary<string, string> { ["userId"] = TargetUserId.ToString() },
        };

        await DrainAsync(Engine(_records, systemRunsOn: true).ExecuteAppOnlyAsync(request, "tenant-062", CancellationToken.None));

        var writes = _records.Writes.Where(w => w.LogicalName == PlaybookRunRecordStore.RunEntity).ToList();
        writes.Should().NotBeEmpty();
        writes.Should().OnlyContain(w => !w.Contains(PlaybookRunRecordStore.OnBehalfOfColumn));
    }

    [Fact(DisplayName = "062 no value: a run record with no on-behalf-of writes no lookup, and the row still writes")]
    public async Task NoOnBehalfOf_WritesNoLookup_AndTheRowWrites()
    {
        var store = new PlaybookRunRecordStore(_records);
        var runId = Guid.NewGuid();

        await store.WriteRunAsync(NonPersonRecord(runId), CancellationToken.None);

        var row = _records.Row(PlaybookRunRecordStore.RunEntity, runId);
        row.Contains(PlaybookRunRecordStore.OnBehalfOfColumn).Should().BeFalse();
        row.Contains(PlaybookRunRecordStore.TriggerSourceColumn).Should().BeTrue("the row itself is written");
    }

    [Fact(DisplayName = "062 internal way for server code: a run no person started carries the on-behalf-of user its server-side producer passes (tasks 063 and 064)")]
    public async Task NonPersonRun_CarriesTheServerSuppliedOnBehalfOf()
    {
        var store = new PlaybookRunRecordStore(_records);
        var runId = Guid.NewGuid();

        await store.WriteRunAsync(NonPersonRecord(runId) with { OnBehalfOf = OnBehalfSystemUserId }, CancellationToken.None);

        var row = _records.Row(PlaybookRunRecordStore.RunEntity, runId);
        row.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.OnBehalfOfColumn).Id.Should().Be(OnBehalfSystemUserId);
        row.Contains(PlaybookRunRecordStore.TriggeredByColumn).Should().BeFalse("the on-behalf-of user did not start the run");
    }

    [Theory(DisplayName = "062 person run invariant: the writer never lets a person's run name anyone but its starter, and an empty id writes nothing")]
    [InlineData("other-user")]
    [InlineData("no-starter")]
    [InlineData("empty-id")]
    public async Task PersonRun_OnBehalfOf_IsAlwaysTheStarter(string scenario)
    {
        var store = new PlaybookRunRecordStore(_records);
        var runId = Guid.NewGuid();
        var record = PersonRecord(runId) with
        {
            TriggeredBy = scenario == "no-starter" ? null : CallerSystemUserId,
            OnBehalfOf = scenario == "empty-id" ? Guid.Empty : OtherUserId,
        };

        await store.WriteRunAsync(record, CancellationToken.None);

        var row = _records.Row(PlaybookRunRecordStore.RunEntity, runId);
        if (scenario == "no-starter")
        {
            row.Contains(PlaybookRunRecordStore.OnBehalfOfColumn).Should().BeFalse();
        }
        else
        {
            row.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.OnBehalfOfColumn).Id.Should().Be(CallerSystemUserId);
        }
    }

    [Theory(DisplayName = "062 fail-safe: a person run whose run-row writes throw or hang still completes with its own events; the failure log carries identifiers only")]
    [InlineData("throws")]
    [InlineData("hangs")]
    public async Task PersonRun_WhenTheWriteFails_StillCompletes(string failure)
    {
        OneNode();
        var baseline = await RunAsPersonAsync(Engine(null));
        var store = failure == "throws" ? new InMemoryDataverse { FailWrites = true } : new InMemoryDataverse { HangAfterFirstRunWrite = true };
        var logger = new CapturingLogger<PlaybookOrchestrationService>();

        var (_, events) = await RunAsPersonAsync(Engine(store, logger));

        events.Select(e => (e.Type, e.NodeId)).Should().Equal(baseline.Events.Select(e => (e.Type, e.NodeId)));
        events.Last().Type.Should().Be(PlaybookEventType.RunCompleted);
        store.WriteAttempts.Should().BeGreaterThan(0);
        logger.Text.Should().Contain(PlaybookOrchestrationService.PersistFailedOutcome);
        logger.Text.Should().NotContain(CallerSystemUserId.ToString(), "the log never names the user; ids of the run only (ADR-015)");
    }

    [Fact(DisplayName = "062 fail-safe: TryWriteRunAsync returns false and does not throw; its log names neither the on-behalf-of user nor a token")]
    public async Task TryWriteRunAsync_WhenTheWriteThrows_LogsIdentifiersOnly()
    {
        var store = new PlaybookRunRecordStore(new InMemoryDataverse { FailWrites = true });
        var logger = new CapturingLogger<PlaybookRunOnBehalfOfTests>();

        var written = await store.TryWriteRunAsync(NonPersonRecord(Guid.NewGuid()) with { OnBehalfOf = OnBehalfSystemUserId }, "start", logger);

        written.Should().BeFalse();
        logger.Text.Should().Contain(PlaybookRunRecordStore.WriteFailedOutcome);
        logger.Text.Should().NotContain(OnBehalfSystemUserId.ToString());
    }

    // ── No request path can set it ───────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "062 negative: an on-behalf-of key in a REST or MCP run's parameters is refused by the allow-list, and is a reserved run-argument name")]
    [InlineData("sprk_onbehalfofuser")]
    [InlineData("onBehalfOf")]
    [InlineData("onBehalfOfUserId")]
    [InlineData("SPRK_ONBEHALFOFUSER")]
    [InlineData("run.onBehalfOf")]
    public void OnBehalfOfKey_IsRefused_AsParameterAndReservedAsArgument(string key)
    {
        var parameters = new Dictionary<string, string> { [key] = Guid.NewGuid().ToString() };

        PlaybookParameterPolicy.Evaluate(parameters).IsValid.Should().BeFalse("the global allow-list refuses an undeclared or server-owned key");
        RunArgumentNames.IsReserved(key).Should().BeTrue("a playbook can never declare it, and a start never accepts it");
    }

    [Fact(DisplayName = "062 negative (MCP): spaarke_run_playbook with sprk_onbehalfofuser in parameters is refused and nothing starts")]
    public async Task McpRun_WithOnBehalfOfParameter_StartsNothing()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();

        var refused = await world.RunToolAsync(world.CallerContext(), new
        {
            playbookId,
            documentIds = new[] { documentId },
            parameters = new Dictionary<string, string> { ["sprk_onbehalfofuser"] = OtherUserId.ToString() },
            idempotencyKey = "obo-062",
        });

        refused.IsError.Should().BeTrue();
        world.VerifyNothingStarted();
        world.RunRecords.Verify(r => r.UpsertAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never(), "no run row");
    }

    [Fact(DisplayName = "062 negative: no request, body, tool-input or run-request type carries an on-behalf-of member; PlaybookRunRecord is the only one")]
    public void NoRequestType_HasAnOnBehalfOfMember()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var holders = typeof(PlaybookRunRecordStore).Assembly.GetTypes()
            .Where(t => t.GetProperties(all).Any(p => p.Name.Contains("OnBehalfOf", StringComparison.OrdinalIgnoreCase))
                        || t.GetConstructors(all).Any(c => c.GetParameters().Any(p => p.Name!.Contains("OnBehalfOf", StringComparison.OrdinalIgnoreCase))))
            .Select(t => t.Name)
            .Order()
            .ToList();

        // RunIdentity is task 061's server-set identity on the durable step context (the runner builds it; no request deserializes into it).
        // StoredRunInput (task 063f) is the READ of the stored sprk_inputcontextjson: its OnBehalfOfScope is what the server wrote, never a
        // request's value (RunInputContext.Read builds it from the row; no request, body or tool input deserializes into it).
        holders.Should().Equal(
            [nameof(PlaybookRunRecord), nameof(RunIdentity), nameof(StoredRunInput)],
            "both are server-built; a request, body, tool input or run request type here would be a caller path");
    }

    [Fact(DisplayName = "062 negative: only the engine's and the detached runner's person-run builders and the durable run recorder set OnBehalfOf; only the store names the column; none reads a request")]
    public void OnBehalfOf_HasExactlyTheAllowedSetSites()
    {
        var root = Path.Combine(RepoRoot(), "src", "server");
        var sources = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToDictionary(f => f, f => File.ReadAllText(f), StringComparer.Ordinal);

        var setSites = sources
            .Where(kv => Regex.IsMatch(kv.Value, @"^\s*OnBehalfOf\s*=", RegexOptions.Multiline))
            .Select(kv => Path.GetFileName(kv.Key)).Order().ToList();
        setSites.Should().Equal(
            ["DetachedPlaybookRunner.cs", "DurableRunRecorder.cs", "PlaybookOrchestrationService.cs"], "task 064 adds its producer here, with its own tests");

        // The engine's site is the person-run builder, from the verified run user; never a request member.
        string Source(string file) => sources.Single(kv => Path.GetFileName(kv.Key) == file).Value;
        Regex.Matches(Source("PlaybookOrchestrationService.cs"), @"^\s*OnBehalfOf\s*=\s*(.+?),\s*$", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value)
            .Should().ContainSingle().Which.Should().Be("context.StartedBy == PlaybookRunStartedBy.Person ? context.UserId : null");
        Regex.Matches(Source("DetachedPlaybookRunner.cs"), @"^\s*OnBehalfOf\s*=\s*([\w.]+),", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value)
            .Should().ContainSingle().Which.Should().Be("target.SystemUserId");
        // The recorder's site is the resolver's decision, never the principal it was given.
        Regex.Matches(Source("DurableRunRecorder.cs"), @"^\s*OnBehalfOf\s*=\s*([\w.]+),", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value)
            .Should().ContainSingle().Which.Should().Be("decision.UserId");

        var namesTheColumn = sources
            .Where(kv => kv.Value.Contains("OnBehalfOfColumn", StringComparison.Ordinal) || kv.Value.Contains("\"sprk_onbehalfofuser\"", StringComparison.Ordinal))
            .Select(kv => Path.GetFileName(kv.Key)).Order().ToList();
        // RecordTableRules.cs names it only to REFUSE it to every generic writer (uac-r2 review, WriterOnlyColumns); it writes nothing.
        namesTheColumn.Should().Equal(["PlaybookRunRecordStore.cs", "RecordTableRules.cs"], "only the run-record store reads or writes the column");
    }

    // ── Reads: the on-behalf-of person reads the run as its starter does (FR-15) ─────────────────────────────────────────────────

    [Fact(DisplayName = "062 read seam: PersonReaderColumns names sprk_triggeredby and sprk_onbehalfofuser, in that order")]
    public void ReadSeam_NamesBothColumns() =>
        PlaybookRunRecordStore.PersonReaderColumns.Should().Equal(PlaybookRunRecordStore.TriggeredByColumn, PlaybookRunRecordStore.OnBehalfOfColumn);

    [Fact(DisplayName = "062 read: the on-behalf-of person of a run no person started reads its status (REST, MCP), detail and results like a starter; a stranger and a document reader do not get more than before")]
    public async Task OnBehalfOfPerson_ReadsAsTheStarterDoes_OverRestAndMcp()
    {
        await using var world = WorldWithOnBehalfUser();
        world.Grant(RunReadAccessWorld.ReaderOid, RunReadAccessWorld.DocumentB);
        var runId = world.SeedSystemRun(PlaybookRunState.Completed, documents: [RunReadAccessWorld.DocumentB]);
        OnBehalfOf(world, runId, OnBehalfSystemUserId);
        // Task 063f (mcp-r2's binding): a run no person started reads Full for its on-behalf-of person only when "full" is stored.
        world.Rows.Row(PlaybookRunRecordStore.RunEntity, runId)[PlaybookRunRecordStore.InputContextColumn] = RunInputContext.Serialize(
            [RunReadAccessWorld.DocumentB], null, onBehalfOfScope: RunOnBehalfOfScope.Full);

        world.Request(OnBehalfOid);
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().NotBeNull("REST status");
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().NotBeNull("REST detail: a starter's read, which a document reader does not get");
        var http = world.Request(OnBehalfOid);
        (await world.GetToolAsync(http, runId)).IsError.Should().NotBe(true, "MCP status");
        (await world.ResultsToolAsync(world.Request(OnBehalfOid), runId)).IsError.Should().NotBe(true, "MCP results: a starter's read");

        // Unchanged for everyone else.
        world.Request(RunReadAccessWorld.StrangerOid);
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().BeNull();
        world.Request(RunReadAccessWorld.ReaderOid);
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().NotBeNull("a document reader still reads the status");
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().BeNull("and still not the detail");
    }

    [Fact(DisplayName = "062 read: the on-behalf-of person of a run with NO document or record access still reads it (the grant is the column, not an access check); a stranger does not")]
    public async Task OnBehalfOfPerson_NeedsNoAccessCheck()
    {
        await using var world = WorldWithOnBehalfUser();
        var runId = world.SeedSystemRun(PlaybookRunState.Failed, documents: [RunReadAccessWorld.DocumentA]);
        OnBehalfOf(world, runId, OnBehalfSystemUserId);

        world.Request(OnBehalfOid);
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().NotBeNull();
        world.AccessCalls.Should().BeEmpty("the on-behalf-of grant is decided before any access check");

        world.Request(RunReadAccessWorld.StrangerOid);
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().BeNull();
    }

    [Fact(DisplayName = "062 cancel stays the starter's: the on-behalf-of person may read a running run and cannot cancel it")]
    public async Task OnBehalfOfPerson_CannotCancel()
    {
        await using var world = WorldWithOnBehalfUser();
        var runId = world.SeedSystemRun(PlaybookRunState.Running, documents: [RunReadAccessWorld.DocumentA]);
        OnBehalfOf(world, runId, OnBehalfSystemUserId);

        var onBehalf = world.Request(OnBehalfOid);
        (await world.Runs.ReadAsCallerAsync(onBehalf, runId, CancellationToken.None)).Should().NotBeNull();
        (await world.Runs.CancelAsCallerAsync(onBehalf, runId, CancellationToken.None)).Should().BeNull();
    }

    [Fact(DisplayName = "062 nothing new opens for a person's run: it is written with the starter as on-behalf-of, so a third user (and a document reader) still gets the unknown-run answer")]
    public async Task PersonRun_OpensNothingNew()
    {
        await using var world = WorldWithOnBehalfUser();
        world.Grant(RunReadAccessWorld.ReaderOid, RunReadAccessWorld.DocumentA);
        var runId = Guid.NewGuid();
        var store = new PlaybookRunRecordStore(world.Rows);
        // A caller of the store tries to name the third user on a person's run; the writer keeps the starter.
        await store.WriteRunAsync(
            PersonRecord(runId) with
            {
                PlaybookId = RunReadAccessWorld.PlaybookId,
                TriggeredBy = RunReadAccessWorld.StarterSystemUserId,
                OnBehalfOf = OnBehalfSystemUserId,
                DocumentIds = [RunReadAccessWorld.DocumentA],
            },
            CancellationToken.None);

        world.Request(RunReadAccessWorld.StarterOid);
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().NotBeNull("the starter reads their run");
        foreach (var oid in new[] { OnBehalfOid, RunReadAccessWorld.StrangerOid, RunReadAccessWorld.ReaderOid })
        {
            world.Request(oid);
            (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().BeNull($"{oid} is neither the starter nor an administrator");
        }

        world.Request(RunReadAccessWorld.AdminOid, "SystemAdmin");
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().NotBeNull("an administrator reads any run");
    }

    [Fact(DisplayName = "062 read: a starter's own read makes no extra user lookup (the on-behalf-of user is the starter); a row with no value or a dangling reference reads as before")]
    public async Task Read_NoValue_OrDanglingReference_ReadsAsBefore()
    {
        await using var world = WorldWithOnBehalfUser();
        var personRun = world.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Completed, RunReadAccessWorld.DocumentA);
        OnBehalfOf(world, personRun, RunReadAccessWorld.StarterSystemUserId);
        world.Request(RunReadAccessWorld.StarterOid);
        world.Rows.QueriedEntities.Clear();
        (await world.Engine().GetRunStatusAsync(personRun, CancellationToken.None)).Should().NotBeNull();
        world.Rows.QueriedEntities.Count(e => e == "systemuser").Should().Be(1, "the starter lookup only");

        var dangling = world.SeedSystemRun(PlaybookRunState.Completed, documents: [RunReadAccessWorld.DocumentA]);
        OnBehalfOf(world, dangling, Guid.NewGuid());
        var noValue = world.SeedSystemRun(PlaybookRunState.Completed, documents: [RunReadAccessWorld.DocumentA]);
        world.Request(OnBehalfOid);
        (await world.Engine().GetRunStatusAsync(dangling, CancellationToken.None)).Should().BeNull("a reference to a user that is not there names nobody");
        (await world.Engine().GetRunStatusAsync(noValue, CancellationToken.None)).Should().BeNull("a row with no value reads as before");
    }

    // ── The solution schema and the script ───────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "062 schema: Entity.xml has sprk_onbehalfofuser (lookup, RequiredLevel none, 'On Behalf Of User') and its systemuser relationship as the script creates it (name, navigation properties, audit off); the script creates it idempotently")]
    public void TheSolutionSchema_AndScript_HaveTheAgreedColumn()
    {
        var entityXml = Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_playbookrun", "Entity.xml");
        var attributes = XDocument.Load(entityXml).Descendants("attribute").ToDictionary(a => (string)a.Attribute("PhysicalName")!, StringComparer.OrdinalIgnoreCase);
        var column = attributes["sprk_onbehalfofuser"];
        ((string?)column.Element("Type")).Should().Be("lookup");
        ((string?)column.Element("RequiredLevel")).Should().Be("none");
        ((string?)column.Element("LogicalName")).Should().Be("sprk_onbehalfofuser");
        column.Descendants("displayname").Single().Attribute("description")!.Value.Should().Be("On Behalf Of User");
        attributes.Keys.Should().NotContain("sprk_onbehalfof", "not the name that reads like CreatedOnBehalfBy");

        var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "dataverse", "Add-PlaybookRunColumns.ps1"));
        script.Should().Contain("Target = \"systemuser\"; Name = \"sprk_onbehalfofuser\"; Display = \"On Behalf Of User\"");

        // uac-r2 review (2026-12-10): the solution XML describes exactly what the script created on DEV, so importing SpaarkeMaster adds no
        // second relationship. The name is computed with the script's own formula (New-LookupRelationship), read from the script's $Lookups
        // entry, so the two cannot drift. The script sets no navigation property names and no audit flag, so Dataverse's defaults apply:
        // the referencing (single-valued) navigation property is the lookup's name, the referenced (collection) one is the relationship's
        // name, and auditing is off.
        script.Should().Contain("$short = $LookupName -replace '^sprk_', ''");
        script.Should().Contain("$relationship = \"sprk_$($Referenced -replace '^sprk_', '')_$($Referencing -replace '^sprk_', '')_$short\"");
        script.Should().NotContain("NavigationPropertyName", "no navigation property is named, so Dataverse's defaults are what DEV has");
        script.Should().NotContain("IsAuditEnabled", "no audit flag is set, so the lookup is created with auditing off");
        var entry = Regex.Match(script, @"@\{ Entity = ""(?<entity>\w+)""; Target = ""(?<target>\w+)""; Name = ""sprk_onbehalfofuser""; Display = ""[^""]*""; Description = ""(?<description>[^""]*)"" \}");
        entry.Success.Should().BeTrue("the script's $Lookups entry for the column");
        static string Short(string name) => Regex.Replace(name, "^sprk_", string.Empty);
        var expectedName = $"sprk_{Short(entry.Groups["target"].Value)}_{Short(entry.Groups["entity"].Value)}_{Short("sprk_onbehalfofuser")}";
        expectedName.Should().Be("sprk_systemuser_playbookrun_onbehalfofuser", "the name DEV has (Add-PlaybookRunColumns.ps1, run 2026-12-10)");

        ((string?)column.Element("IsAuditEnabled")).Should().Be("0", "the script created the lookup with auditing off");
        column.Descendants("Description").Single().Attribute("description")!.Value.Should().Be(entry.Groups["description"].Value);

        var relationships = XDocument.Load(Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Other", "Relationships", "SystemUser.xml"));
        var onTheRun = relationships.Descendants("EntityRelationship")
            .Where(r => (string?)r.Element("ReferencingAttributeName") == "sprk_onbehalfofuser").ToList();
        var relationship = onTheRun.Should().ContainSingle("one relationship, so an import adds no second one").Which;
        ((string?)relationship.Attribute("Name")).Should().Be(expectedName);
        ((string?)relationship.Element("ReferencingEntityName")).Should().Be(entry.Groups["entity"].Value);
        ((string?)relationship.Element("ReferencedEntityName")).Should().BeEquivalentTo(entry.Groups["target"].Value);
        ((string?)relationship.Element("CascadeDelete")).Should().Be("RemoveLink", "a run row is an audit row");
        var roles = relationship.Descendants("EntityRelationshipRole")
            .ToDictionary(r => (string?)r.Element("RelationshipRoleType") ?? string.Empty, r => (string?)r.Element("NavigationPropertyName"));
        roles["1"].Should().Be("sprk_onbehalfofuser", "the referencing navigation property defaults to the lookup's name");
        roles["0"].Should().Be(expectedName, "the referenced navigation property defaults to the relationship's name");
        File.ReadAllText(Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Other", "Relationships.xml"))
            .Should().Contain($"<EntityRelationship Name=\"{expectedName}\" />");
        // The idempotent create, the -WhatIf list and the verify list all walk $Lookups, where the column sits.
        script.Should().Contain("foreach ($lookup in $Lookups)");
        script.Should().Contain("would add $($lookup.Entity).$($lookup.Name) (Lookup -> $($lookup.Target))");
        script.Should().Contain("Get-AttributeTypeAfterPublish $lookup.Entity $lookup.Name \"Lookup\"");
        script.Should().Contain("\"RequiredLevel\" = @{ \"Value\" = \"None\" }");
        script.Should().NotContain("Name = \"sprk_onbehalfofuser\" }", "it is created optional, not a relaxed existing lookup");
    }

    // ── Harness ──────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static RunReadAccessWorld WorldWithOnBehalfUser()
    {
        var world = RunReadAccessWorld.Create();
        world.Rows.Seed(new Entity(PlaybookRunRecordStore.SystemUserEntity, OnBehalfSystemUserId)
        {
            [PlaybookRunRecordStore.SystemUserOidColumn] = Guid.Parse(OnBehalfOid),
            // Task 063f (K-a): the on-behalf-of lookup reads isdisabled; an enabled user, as Dataverse always returns the flag.
            [PlaybookRunRecordStore.SystemUserDisabledColumn] = false,
        });
        return world;
    }

    private static void OnBehalfOf(RunReadAccessWorld world, Guid runId, Guid userId) =>
        world.Rows.Row(PlaybookRunRecordStore.RunEntity, runId)[PlaybookRunRecordStore.OnBehalfOfColumn] =
            new EntityReference(PlaybookRunRecordStore.SystemUserEntity, userId);

    private static PlaybookRunRecord NonPersonRecord(Guid runId) => new()
    {
        RunId = runId,
        TriggerSource = PlaybookRunTriggerSource.Schedule,
        State = PlaybookRunState.Completed,
        StartedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
        CompletedAt = DateTimeOffset.UtcNow,
    };

    private static PlaybookRunRecord PersonRecord(Guid runId) => NonPersonRecord(runId) with { TriggerSource = PlaybookRunTriggerSource.Person };

    private PlaybookOrchestrationService Engine(InMemoryDataverse? records, ILogger<PlaybookOrchestrationService>? logger = null, bool systemRunsOn = false) => new(
        _nodeService.Object,
        _executorRegistry.Object,
        _scopeResolver.Object,
        Mock.Of<IAnalysisOrchestrationService>(),
        _insightsRouter.Object,
        new TemplateEngine(NullLogger<TemplateEngine>.Instance),
        logger ?? NullLogger<PlaybookOrchestrationService>.Instance,
        contextEventEmitter: null,
        runRecordStore: records is null ? null : new PlaybookRunRecordStore(records, Options.Create(new AnalysisOptions { SystemRunRecordsEnabled = systemRunsOn })),
        httpContextAccessor: new HttpContextAccessor { HttpContext = CallerContext() });

    private PlaybookNodeDto OneNode()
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
        _nodeService.Setup(x => x.GetNodesAsync(_playbookId, It.IsAny<CancellationToken>())).ReturnsAsync([node]);
        _scopeResolver.Setup(x => x.ResolveNodeScopesAsync(node.Id, It.IsAny<CancellationToken>())).ReturnsAsync(new ResolvedScopes([], [], []));
        _scopeResolver.Setup(x => x.GetActionAsync(node.ActionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AnalysisAction { Id = node.ActionId, Name = node.Name, SystemPrompt = "Test." });
        _executor.Setup(x => x.ExecuteAsync(It.IsAny<NodeExecutionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((NodeExecutionContext ctx, CancellationToken _) => NodeOutput.Ok(ctx.Node.Id, ctx.Node.OutputVariable, data: null, confidence: 0.9));
        return node;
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

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "dataverse")))
        {
            dir = dir.Parent;
        }

        return dir!.FullName;
    }

    /// <summary>Records each log entry's rendered text and structured values, so a test can assert what never reaches the logs.</summary>
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly object _gate = new();
        private readonly List<string> _entries = [];

        public string Text
        {
            get
            {
                lock (_gate)
                {
                    return string.Join('\n', _entries);
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join(' ', pairs.Select(p => $"{p.Key}={p.Value}")) : string.Empty;
            lock (_gate)
            {
                _entries.Add(formatter(state, exception) + " " + values);
            }
        }
    }
}
