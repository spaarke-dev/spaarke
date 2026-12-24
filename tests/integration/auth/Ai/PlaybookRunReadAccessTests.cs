// spaarke-ai-platform-consolidation-r1 task 031 (FR-15; ADR-008 tension Path C, ADR-017, ADR-028): the run-row read rule.
//
// WHAT IS REAL: PlaybookRunRecordStore (the one read decision), PlaybookOrchestrationService (the REST status and detail reads),
// DetachedPlaybookRunner and the MCP tools spaarke_get_playbook_run / spaarke_get_playbook_run_results (their RunAsync), the BFF's own
// authorization registrations (AuthorizationModule: the "SystemAdmin" policy as deployed), AiAuthorizationService (the document check, with
// the external narrowing for an internal caller), Spaarke.Core AuthorizationService (the entity-generic record check), RunInputContext.
// SUBSTITUTED at the boundaries only: the app-only Dataverse seam (PlaybookRunPersistenceTests.InMemoryDataverse), the caller's access data
// source (IAccessDataSource: RetrievePrincipalAccess as the caller), the caller's OBO reads (IDataverseUserClient), the node engine's
// collaborators, the clock and the host lifetime.
// KEEP path: auth (who may read a run row).

using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Playbooks;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.Insights.Routing;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using InMemoryDataverse = Sprk.Bff.Api.Tests.Integration.DataMutation.PlaybookRuns.PlaybookRunPersistenceTests.InMemoryDataverse;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

/// <summary>
/// FR-15: run rows are readable by admins (all runs), by the person who started the run, and, for a run no person started, by anyone who can
/// open the document or matter it worked on: that reader gets the STATUS and failure reason only (coordinator, 2026-12-10), never the detail
/// or the results, and the status without the run's free-text <c>errorMessage</c>. Each reader kind and the denied caller, over REST (the engine's status and detail reads behind
/// <c>GET /api/ai/playbooks/runs/{runId}</c> and <c>/detail</c>) and MCP (<c>spaarke_get_playbook_run</c>, whose result the playbook-run widget
/// renders, and <c>spaarke_get_playbook_run_results</c>).
/// </summary>
public sealed class PlaybookRunReadAccessTests
{
    // ── Reader kinds ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "031 starter: the starter's REST status and detail answers are byte-identical to the pre-031 starter-only read, with the same Dataverse queries and no access check")]
    public async Task Starter_RestAnswer_IsUnchanged()
    {
        await using var world = RunReadAccessWorld.Create();
        var runId = world.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Failed, RunReadAccessWorld.DocumentA);

        world.Request(RunReadAccessWorld.StarterOid);
        var before = world.Rows.QueriedEntities.Count;
        var status = await world.Engine().GetRunStatusAsync(runId, CancellationToken.None);
        var detail = await world.Engine().GetRunDetailAsync(runId, CancellationToken.None);
        var queries = world.Rows.QueriedEntities.Skip(before).ToList();

        await using var legacy = RunReadAccessWorld.Create(legacyStore: true);
        var legacyRun = legacy.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Failed, RunReadAccessWorld.DocumentA, runId);
        legacy.Request(RunReadAccessWorld.StarterOid);
        var legacyBefore = legacy.Rows.QueriedEntities.Count;
        var legacyStatus = await legacy.Engine().GetRunStatusAsync(legacyRun, CancellationToken.None);
        var legacyDetail = await legacy.Engine().GetRunDetailAsync(legacyRun, CancellationToken.None);

        status.Should().NotBeNull();
        Json(status!).Should().Be(Json(legacyStatus!));
        Json(detail!).Should().Be(Json(legacyDetail!));
        queries.Should().Equal(legacy.Rows.QueriedEntities.Skip(legacyBefore).ToList());
        world.AccessCalls.Should().BeEmpty("the starter is decided before any admin or access check");
    }

    [Fact(DisplayName = "031 starter: the starter's MCP answers (spaarke_get_playbook_run, the widget's result, spaarke_get_playbook_run_results) are byte-identical to the pre-031 read")]
    public async Task Starter_McpAnswers_AreUnchanged()
    {
        var runId = Guid.NewGuid();
        await using var world = RunReadAccessWorld.Create();
        world.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Failed, RunReadAccessWorld.DocumentA, runId);
        var http = world.Request(RunReadAccessWorld.StarterOid);
        var status = Serialized(await world.GetToolAsync(http, runId));
        var results = Serialized(await world.ResultsToolAsync(http, runId));

        await using var legacy = RunReadAccessWorld.Create(legacyStore: true);
        legacy.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Failed, RunReadAccessWorld.DocumentA, runId);
        var legacyHttp = legacy.Request(RunReadAccessWorld.StarterOid);

        status.Should().Be(Serialized(await legacy.GetToolAsync(legacyHttp, runId)));
        results.Should().Be(Serialized(await legacy.ResultsToolAsync(legacyHttp, runId)));
        status.Should().Contain("\"failureCategory\"");
        world.AccessCalls.Should().BeEmpty();
    }

    [Theory(DisplayName = "031 admin: a caller with the SystemAdmin or Admin app role (the registered policy) reads another user's Person run and a System run, over REST and MCP, with no access check")]
    [InlineData("SystemAdmin")]
    [InlineData("Admin")]
    public async Task Admin_ReadsEveryRun(string role)
    {
        await using var world = RunReadAccessWorld.Create();
        var personRun = world.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Failed, RunReadAccessWorld.DocumentA);
        var systemRun = world.SeedSystemRun(PlaybookRunState.Completed, documents: [RunReadAccessWorld.DocumentB]);

        var http = world.Request(RunReadAccessWorld.AdminOid, role);
        foreach (var runId in new[] { personRun, systemRun })
        {
            (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().NotBeNull();
            (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().NotBeNull("an administrator reads the detail too");
            ReasonOf(await world.GetToolAsync(http, runId)).Should().BeNull("an administrator reads every run over MCP too");
        }

        world.AccessCalls.Should().BeEmpty("the policy is evaluated on the principal's claims");
    }

    [Fact(DisplayName = "031 admin negative: a scope containing 'admin' is not an administrator (the policy admits app roles only)")]
    public async Task AdminScope_IsNotAnAdministrator()
    {
        await using var world = RunReadAccessWorld.Create();
        var personRun = world.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Completed, RunReadAccessWorld.DocumentA);

        world.Request(RunReadAccessWorld.AdminOid, scope: "user_impersonation Files.ReadAdmin");
        (await world.Engine().GetRunStatusAsync(personRun, CancellationToken.None)).Should().BeNull();
    }

    [Theory(DisplayName = "031 document reader: a caller with Read on the document a System run worked on reads its status and failure category, REST and MCP (v0 and v1 input context); detail and results are the unknown-run answer")]
    [InlineData(PlaybookRunTriggerSource.Schedule, 1)]
    [InlineData(PlaybookRunTriggerSource.AppOnly, 1)]
    [InlineData(PlaybookRunTriggerSource.System, 0)]
    [InlineData(PlaybookRunTriggerSource.Intake, 1)]
    public async Task DocumentReader_ReadsASystemRun(PlaybookRunTriggerSource source, int inputContextVersion)
    {
        await using var world = RunReadAccessWorld.Create();
        world.Grant(RunReadAccessWorld.ReaderOid, RunReadAccessWorld.DocumentB);
        var runId = world.SeedSystemRun(
            PlaybookRunState.Failed, source, documents: [RunReadAccessWorld.DocumentB], errorCode: "playbook_node_failed:MODEL_ERROR", inputContextVersion: inputContextVersion);

        var http = world.Request(RunReadAccessWorld.ReaderOid);
        var status = await world.Engine().GetRunStatusAsync(runId, CancellationToken.None);
        status.Should().NotBeNull();
        status!.State.Should().Be(PlaybookRunState.Failed);
        status.FailureCategory.Should().Be(PlaybookFailureCategories.FromCode("playbook_node_failed:MODEL_ERROR"));
        status.ErrorMessage.Should().BeNull("the run's free-text error is left out for a document reader");
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().BeNull("the detail is the starter's and administrators' only");

        var tool = await world.GetToolAsync(http, runId);
        ReasonOf(tool).Should().BeNull();
        tool.StructuredContent!.Value.GetProperty("result").GetProperty("failureCategory").GetString().Should().Be(status.FailureCategory,
            "the widget renders this result: the same status and category as REST");
        ReasonOf(await world.ResultsToolAsync(http, runId)).Should().Be(DocumentToolSupport.NotFound.ReasonCode, "results are the starter's and administrators' only");
    }

    [Fact(DisplayName = "031 status only: a document or matter reader's detail and results reads (engine and coded runs) are the unknown-run answer, identical to an unknown id, while the status reads answer")]
    public async Task SubjectReader_DetailAndResults_AreTheUnknownRunAnswer()
    {
        await using var world = RunReadAccessWorld.Create();
        world.Grant(RunReadAccessWorld.ReaderOid, RunReadAccessWorld.DocumentB);
        world.GrantRecord(RunReadAccessWorld.ReaderOid, "sprk_matters", RunReadAccessWorld.MatterM);
        var documentRun = world.SeedSystemRun(PlaybookRunState.Completed, documents: [RunReadAccessWorld.DocumentB]);
        var matterRun = world.SeedSystemRun(PlaybookRunState.Failed, regarding: ("sprk_matter", RunReadAccessWorld.MatterM));
        var codedRun = world.SeedCodedSystemRun(PlaybookRunState.Completed, ("sprk_matter", RunReadAccessWorld.MatterM));
        var unknown = Guid.NewGuid();

        var http = world.Request(RunReadAccessWorld.ReaderOid);
        var unknownResults = Serialized(await world.ResultsToolAsync(http, unknown));
        foreach (var runId in new[] { documentRun, matterRun, codedRun })
        {
            ReasonOf(await world.GetToolAsync(http, runId)).Should().BeNull("the status read answers the reader");
            Serialized(await world.ResultsToolAsync(http, runId)).Replace(runId.ToString("D"), unknown.ToString("D"))
                .Should().Be(unknownResults, "the results read is the unknown-run answer for a document or matter reader");
        }

        foreach (var runId in new[] { documentRun, matterRun })
        {
            (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().NotBeNull();
            (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().BeNull("REST detail: the same 404 as an unknown run");
        }
    }

    [Fact(DisplayName = "031 status fields: a document reader's REST status is an administrator's with errorMessage null, and nothing else; the starter and an administrator keep it")]
    public async Task SubjectReader_Status_LeavesOutTheErrorMessageOnly()
    {
        await using var world = RunReadAccessWorld.Create();
        world.Grant(RunReadAccessWorld.ReaderOid, RunReadAccessWorld.DocumentB);
        var runId = world.SeedSystemRun(PlaybookRunState.Failed, documents: [RunReadAccessWorld.DocumentB]);

        world.Request(RunReadAccessWorld.AdminOid, "SystemAdmin");
        var admin = await world.Engine().GetRunStatusAsync(runId, CancellationToken.None);
        world.Request(RunReadAccessWorld.ReaderOid);
        var reader = await world.Engine().GetRunStatusAsync(runId, CancellationToken.None);

        admin!.ErrorMessage.Should().Be("The node failed.", "an administrator reads everything");
        var expected = System.Text.Json.Nodes.JsonNode.Parse(Json(admin))!.AsObject();
        expected["errorMessage"] = null; // the body keeps its shape: "errorMessage": null, as for any run with no error
        System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(Json(reader!)), expected)
            .Should().BeTrue("the reader's status is the administrator's with errorMessage null, and nothing else differs: {0}", Json(reader!));
    }

    [Fact(DisplayName = "031 matter reader: a caller with Read on the matter a System run is regarding reads it, REST and MCP; the record check asks as the caller")]
    public async Task MatterReader_ReadsASystemRun()
    {
        await using var world = RunReadAccessWorld.Create();
        world.GrantRecord(RunReadAccessWorld.ReaderOid, "sprk_matters", RunReadAccessWorld.MatterM);
        var runId = world.SeedSystemRun(PlaybookRunState.Completed, regarding: ("sprk_matter", RunReadAccessWorld.MatterM));

        var http = world.Request(RunReadAccessWorld.ReaderOid);
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().NotBeNull();
        ReasonOf(await world.GetToolAsync(http, runId)).Should().BeNull();
        world.AccessCalls.Should().AllSatisfy(c => c.Token.Should().Be(RunReadAccessWorld.TokenOf(RunReadAccessWorld.ReaderOid), "the check runs as the caller, in the request"));
    }

    [Fact(DisplayName = "031 coded System run: GetOwnedCodedRunAsync applies the same decision (MCP): the matter reader reads it, a stranger gets the not-found")]
    public async Task CodedSystemRun_UsesTheSameDecision()
    {
        await using var world = RunReadAccessWorld.Create();
        world.GrantRecord(RunReadAccessWorld.ReaderOid, "sprk_matters", RunReadAccessWorld.MatterM);
        var runId = world.SeedCodedSystemRun(PlaybookRunState.Completed, ("sprk_matter", RunReadAccessWorld.MatterM));

        ReasonOf(await world.GetToolAsync(world.Request(RunReadAccessWorld.ReaderOid), runId)).Should().BeNull();
        ReasonOf(await world.GetToolAsync(world.Request(RunReadAccessWorld.StrangerOid), runId)).Should().Be(DocumentToolSupport.NotFound.ReasonCode);
    }

    // ── Denied callers ───────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "031 negative: a caller without document or matter access gets the unknown-run answer for a System run (REST null, MCP the #3178 not-found, identical to an unknown id)")]
    public async Task Stranger_GetsTheUnknownRunAnswer_ForASystemRun()
    {
        await using var world = RunReadAccessWorld.Create();
        var documentRun = world.SeedSystemRun(PlaybookRunState.Failed, documents: [RunReadAccessWorld.DocumentB]);
        var matterRun = world.SeedSystemRun(PlaybookRunState.Failed, regarding: ("sprk_matter", RunReadAccessWorld.MatterM));
        var unknown = Guid.NewGuid();

        var http = world.Request(RunReadAccessWorld.StrangerOid);
        var unknownStatus = Serialized(await world.GetToolAsync(http, unknown));
        var unknownResults = Serialized(await world.ResultsToolAsync(http, unknown));
        foreach (var runId in new[] { documentRun, matterRun })
        {
            (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().BeNull();
            (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().BeNull();
            Serialized(await world.GetToolAsync(http, runId)).Replace(runId.ToString("D"), unknown.ToString("D"))
                .Should().Be(unknownStatus, "existence is never disclosed");
            Serialized(await world.ResultsToolAsync(http, runId)).Replace(runId.ToString("D"), unknown.ToString("D"))
                .Should().Be(unknownResults);
        }

        world.Rows.QueriedEntities.Should().NotContain(PlaybookRunRecordStore.NodeRunEntity, "a refused caller's read costs no node query");
    }

    [Fact(DisplayName = "031 negative: a non-admin non-starter gets the unknown-run answer for a Person run, even with Read on its document, and no access check is made")]
    public async Task DocumentReader_CannotReadAPersonRun()
    {
        await using var world = RunReadAccessWorld.Create();
        world.Grant(RunReadAccessWorld.ReaderOid, RunReadAccessWorld.DocumentA);
        var runId = world.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Failed, RunReadAccessWorld.DocumentA);

        var http = world.Request(RunReadAccessWorld.ReaderOid);
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().BeNull();
        ReasonOf(await world.GetToolAsync(http, runId)).Should().Be(DocumentToolSupport.NotFound.ReasonCode);
        ReasonOf(await world.ResultsToolAsync(http, runId)).Should().Be(DocumentToolSupport.NotFound.ReasonCode);
        world.AccessCalls.Should().BeEmpty("a person's run is never decided by document access");
    }

    [Fact(DisplayName = "031 negative: a row with a System source but a recorded starter, and a legacy row with no source, stay starter-and-admins only")]
    public async Task OnlyARunNoPersonStarted_GetsTheDocumentBranch()
    {
        await using var world = RunReadAccessWorld.Create();
        world.Grant(RunReadAccessWorld.ReaderOid, RunReadAccessWorld.DocumentA);
        var withStarter = world.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Completed, RunReadAccessWorld.DocumentA, source: PlaybookRunTriggerSource.System);
        var legacy = world.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Completed, RunReadAccessWorld.DocumentA, source: null);

        world.Request(RunReadAccessWorld.ReaderOid);
        (await world.Engine().GetRunStatusAsync(withStarter, CancellationToken.None)).Should().BeNull();
        (await world.Engine().GetRunStatusAsync(legacy, CancellationToken.None)).Should().BeNull();
    }

    [Fact(DisplayName = "031 cancel stays the starter's: an administrator and a document reader who may READ a running run cannot cancel it")]
    public async Task Cancel_StaysStarterOnly()
    {
        await using var world = RunReadAccessWorld.Create();
        world.Grant(RunReadAccessWorld.ReaderOid, RunReadAccessWorld.DocumentB);
        var personRun = world.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Running, RunReadAccessWorld.DocumentA);
        var systemRun = world.SeedSystemRun(PlaybookRunState.Running, documents: [RunReadAccessWorld.DocumentB]);

        var admin = world.Request(RunReadAccessWorld.AdminOid, "SystemAdmin");
        (await world.Runs.ReadAsCallerAsync(admin, personRun, CancellationToken.None)).Should().NotBeNull();
        (await world.Runs.CancelAsCallerAsync(admin, personRun, CancellationToken.None)).Should().BeNull();

        var reader = world.Request(RunReadAccessWorld.ReaderOid);
        (await world.Runs.ReadAsCallerAsync(reader, systemRun, CancellationToken.None)).Should().NotBeNull();
        (await world.Runs.CancelAsCallerAsync(reader, systemRun, CancellationToken.None)).Should().BeNull();
    }

    // ── mcp-r2's conditions: one check per read, within the budget; same answer on both surfaces ────────────────────────────────────

    [Fact(DisplayName = "031 budget: a System run with many documents costs ONE access check per read (its first document), never one per document")]
    public async Task OneAccessCheckPerRead()
    {
        await using var world = RunReadAccessWorld.Create();
        var documents = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        world.Grant(RunReadAccessWorld.ReaderOid, documents[0]);
        var runId = world.SeedSystemRun(PlaybookRunState.Completed, documents: documents);

        world.Request(RunReadAccessWorld.ReaderOid);
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().NotBeNull();

        world.AccessCalls.Should().ContainSingle().Which.Resource.Should().Be(documents[0].ToString());
    }

    [Fact(DisplayName = "031 budget: an access check that never answers is a refusal after the read check budget, not a fault (no existence oracle)")]
    public async Task AHungAccessCheck_IsARefusal()
    {
        await using var world = RunReadAccessWorld.Create();
        world.HangAccess = true;
        var runId = world.SeedSystemRun(PlaybookRunState.Completed, documents: [RunReadAccessWorld.DocumentB]);

        world.Request(RunReadAccessWorld.ReaderOid);
        // A null answer (the unknown-run refusal) is itself the proof that the 3 s check budget fired before the 5 s store
        // bound: the store bound ends a read as a fault (it throws), never as null. No wall-clock assertion: on a loaded
        // test host the elapsed time overshoots both budgets without either changing order.
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().BeNull();
    }

    [Theory(DisplayName = "031 fault (uac-r2 review): an access check that THROWS, the document check (IAiAuthorizationService) or the record check (AuthorizationService), is a refusal: the unknown-run answer on REST and MCP, and the error's text reaches neither the answer nor the store's log")]
    [InlineData("document")]
    [InlineData("record")]
    public async Task AThrowingAccessCheck_IsARefusal_AndDoesNotLeak(string check)
    {
        // The document seam is the store's own call, IAiAuthorizationService.AuthorizeAsync, throwing. The record seam is Spaarke.Core
        // AuthorizationService.GetCallerRecordAccessAsync, which passes its access data source's fault straight through (no catch of its own).
        await using var world = RunReadAccessWorld.Create(throwingDocumentCheck: check == "document");
        world.ThrowAccess = check == "record";

        // The reader holds Read on both subjects, so only the fault can refuse it.
        world.Grant(RunReadAccessWorld.ReaderOid, RunReadAccessWorld.DocumentB);
        world.GrantRecord(RunReadAccessWorld.ReaderOid, "sprk_matters", RunReadAccessWorld.MatterM);
        var runId = check == "document"
            ? world.SeedSystemRun(PlaybookRunState.Failed, documents: [RunReadAccessWorld.DocumentB])
            : world.SeedSystemRun(PlaybookRunState.Failed, regarding: ("sprk_matter", RunReadAccessWorld.MatterM));
        var unknown = Guid.NewGuid();

        var http = world.Request(RunReadAccessWorld.ReaderOid);
        var unknownStatus = Serialized(await world.GetToolAsync(http, unknown));
        var unknownResults = Serialized(await world.ResultsToolAsync(http, unknown));

        // REST: null is the route's 404. A throw here would be the route's 500, which an unknown id never gets (an existence oracle).
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().BeNull("a faulted check refuses; it does not fault the read");

        var status = Serialized(await world.GetToolAsync(http, runId));
        var results = Serialized(await world.ResultsToolAsync(http, runId));
        status.Replace(runId.ToString("D"), unknown.ToString("D")).Should().Be(unknownStatus, "a fault answers exactly as an unknown id");
        results.Replace(runId.ToString("D"), unknown.ToString("D")).Should().Be(unknownResults);
        status.Should().NotContain(RunReadAccessWorld.FaultText);
        results.Should().NotContain(RunReadAccessWorld.FaultText);

        world.AccessFaults.Should().BeGreaterThan(0, "the check really threw (seeding proof for this test)");
        world.Rows.QueriedEntities.Should().NotContain(PlaybookRunRecordStore.NodeRunEntity, "a refused read costs no node query");

        var storeLog = world.Logs.Entries.Where(e => e.Contains(typeof(PlaybookRunRecordStore).FullName!, StringComparison.Ordinal)).ToList();
        storeLog.Should().NotBeEmpty().And.AllSatisfy(entry =>
        {
            entry.Should().Contain(PlaybookRunRecordStore.ReadAccessCheckFailedOutcome);
            entry.Should().Contain(nameof(InvalidOperationException), "the error TYPE is logged");
            entry.Should().NotContain(RunReadAccessWorld.FaultText, "the error text is not (ADR-015)");
        });
    }

    [Theory(DisplayName = "031 parity: for the same caller, a run is readable or unknown identically over REST and MCP")]
    [InlineData(RunReadAccessWorld.StarterOid, null)]
    [InlineData(RunReadAccessWorld.AdminOid, "SystemAdmin")]
    [InlineData(RunReadAccessWorld.ReaderOid, null)]
    [InlineData(RunReadAccessWorld.StrangerOid, null)]
    public async Task RestAndMcp_AnswerTheSameCallerTheSameWay(string oid, string? role)
    {
        await using var world = RunReadAccessWorld.Create();
        world.Grant(RunReadAccessWorld.ReaderOid, RunReadAccessWorld.DocumentB);
        var runs = new[]
        {
            world.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Completed, RunReadAccessWorld.DocumentA),
            world.SeedSystemRun(PlaybookRunState.Failed, documents: [RunReadAccessWorld.DocumentB]),
            world.SeedSystemRun(PlaybookRunState.Completed, regarding: ("sprk_matter", RunReadAccessWorld.MatterM)),
        };

        var http = world.Request(oid, role);
        foreach (var runId in runs)
        {
            var rest = await world.Engine().GetRunStatusAsync(runId, CancellationToken.None) is not null;
            var mcp = ReasonOf(await world.GetToolAsync(http, runId)) is null;
            mcp.Should().Be(rest, "caller {0}, run {1}", oid, runId);
        }
    }

    // ── Security proof (POML acceptance: the denial must depend on the document branch) ─────────────────────────────────────────────

    [Fact(DisplayName = "031 seeding proof: with the document check forced to allow, the stranger reads the System run (so the denial test would fail); the Person run stays refused; restored, the stranger is refused")]
    public async Task SeedingProof_TheDenialDependsOnTheDocumentCheck()
    {
        await using (var forced = RunReadAccessWorld.Create(forceDocumentAllow: true))
        {
            var systemRun = forced.SeedSystemRun(PlaybookRunState.Failed, documents: [RunReadAccessWorld.DocumentB]);
            var personRun = forced.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Failed, RunReadAccessWorld.DocumentA);
            var http = forced.Request(RunReadAccessWorld.StrangerOid);
            (await forced.Engine().GetRunStatusAsync(systemRun, CancellationToken.None)).Should().NotBeNull("the forced check allows");
            ReasonOf(await forced.GetToolAsync(http, systemRun)).Should().BeNull();
            (await forced.Engine().GetRunStatusAsync(personRun, CancellationToken.None)).Should().BeNull("a Person run never reaches the document check");
        }

        await using var restored = RunReadAccessWorld.Create();
        var run = restored.SeedSystemRun(PlaybookRunState.Failed, documents: [RunReadAccessWorld.DocumentB]);
        restored.Request(RunReadAccessWorld.StrangerOid);
        (await restored.Engine().GetRunStatusAsync(run, CancellationToken.None)).Should().BeNull();
    }

    // ── Shape of the decision ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "031 subject: the first document of v0 and v1 input contexts, else a document or authorizable record regarding; nothing else")]
    public void SubjectOf_PicksOneRecord()
    {
        var first = Guid.NewGuid();
        Entity Row(string? json, (string Type, Guid Id)? regarding = null)
        {
            var row = new Entity(PlaybookRunRecordStore.RunEntity, Guid.NewGuid()) { [PlaybookRunRecordStore.InputContextColumn] = json };
            if (regarding is { } r)
            {
                row[PlaybookRunRecordStore.RegardingEntityTypeColumn] = r.Type;
                row[PlaybookRunRecordStore.RegardingRecordIdColumn] = r.Id.ToString("D");
            }

            return row;
        }

        PlaybookRunRecordStore.SubjectOf(Row(RunInputContext.Serialize([first, Guid.NewGuid()], null), ("sprk_matter", RunReadAccessWorld.MatterM)))
            .Should().Be(new PlaybookRunRegarding(PlaybookRunRecordStore.DocumentEntity, first));
        PlaybookRunRecordStore.SubjectOf(Row(JsonSerializer.Serialize(new { documentIds = new[] { first } })))
            .Should().Be(new PlaybookRunRegarding(PlaybookRunRecordStore.DocumentEntity, first));
        PlaybookRunRecordStore.SubjectOf(Row(null, ("sprk_matter", RunReadAccessWorld.MatterM))).Should().Be(new PlaybookRunRegarding("sprk_matter", RunReadAccessWorld.MatterM));
        PlaybookRunRecordStore.SubjectOf(Row("{}", ("sprk_document", first))).Should().Be(new PlaybookRunRegarding("sprk_document", first));
        PlaybookRunRecordStore.SubjectOf(Row("{}", ("sprk_analysis", first))).Should().BeNull("an analysis is not a document or matter");
        PlaybookRunRecordStore.SubjectOf(Row("not json")).Should().BeNull();
    }

    [Fact(DisplayName = "031 seam, filled by 062: the people who read as the starter are named by sprk_triggeredby and sprk_onbehalfofuser, and no other column")]
    public void OnBehalfOfSeam_NamesTheStarterAndOnBehalfOfColumnsOnly() =>
        // Beyond the stated contract: pins the seam so another reader column cannot be added silently (task 062 filled it).
        PlaybookRunRecordStore.PersonReaderColumns.Should().Equal(PlaybookRunRecordStore.TriggeredByColumn, PlaybookRunRecordStore.OnBehalfOfColumn);

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static string Json(object value) => JsonSerializer.Serialize(value, value.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static string Serialized(CallToolResult result) => JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions);

    /// <summary>The error reason code of a tool result, or null when the tool answered.</summary>
    private static string? ReasonOf(CallToolResult result) =>
        result.IsError == true ? result.StructuredContent!.Value.GetProperty("reasonCode").GetString() : null;
}

/// <summary>
/// One test's world: the real store, engine read, detached runner and tools over boundary substitutes (see the file header).
/// <see cref="Request"/> is synchronous on purpose: it sets the AsyncLocal-backed <see cref="IHttpContextAccessor"/> in the test method's
/// own execution context, which the test's later awaits inherit.
/// </summary>
internal sealed class RunReadAccessWorld : IAsyncDisposable
{
    public const string StarterOid = "0a5e0031-0000-4000-8000-000000000001";
    public const string AdminOid = "0a5e0031-0000-4000-8000-000000000002";
    public const string ReaderOid = "0a5e0031-0000-4000-8000-000000000003";
    public const string StrangerOid = "0a5e0031-0000-4000-8000-000000000004";

    public static readonly Guid StarterSystemUserId = Guid.Parse("5a5e0031-0000-4000-8000-000000000001");
    public static readonly Guid PlaybookId = Guid.Parse("6a5e0031-0000-4000-8000-000000000001");
    public static readonly Guid DocumentA = Guid.Parse("7a5e0031-0000-4000-8000-00000000000a");
    public static readonly Guid DocumentB = Guid.Parse("7a5e0031-0000-4000-8000-00000000000b");
    public static readonly Guid MatterM = Guid.Parse("8a5e0031-0000-4000-8000-00000000000c");

    private readonly ServiceProvider _root;
    private readonly ConcurrentDictionary<(string Oid, string Resource), bool> _grants = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));

    /// <summary>Moves the clock every service here runs on; nothing in this world waits on real time.</summary>
    public void Advance(TimeSpan by) => _time.Advance(by);

    private RunReadAccessWorld(bool legacyStore, bool forceDocumentAllow, bool throwingDocumentCheck)
    {
        Rows.Seed(new Entity(PlaybookRunRecordStore.SystemUserEntity, StarterSystemUserId)
        {
            [PlaybookRunRecordStore.SystemUserOidColumn] = Guid.Parse(StarterOid),
        });

        var access = new Mock<IAccessDataSource>();
        access.Setup(a => a.GetUserAccessAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((string oid, string resource, string? token, CancellationToken _) => Answer(oid, resource, token));
        access.Setup(a => a.GetRecordAccessAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((string oid, string set, Guid id, string? token, CancellationToken _) => Answer(oid, $"{set}({id:D})", token));

        DataverseUser.Setup(d => d.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataverseUserResponse.Fail(404, "DATAVERSE_NOT_FOUND", "not found"));
        DataverseUser.Setup(d => d.GetAsync(It.Is<string>(p => p.StartsWith("sprk_documents?", StringComparison.Ordinal)), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, CancellationToken _) => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new
            {
                value = new[] { DocumentA, DocumentB }
                    .Where(id => path.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase))
                    .Select(id => new Dictionary<string, object?> { ["sprk_documentid"] = id.ToString("D"), ["sprk_documentname"] = "Doc" })
                    .ToArray(),
            })));

        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning).AddProvider(Logs));
        services.AddSingleton<IGenericEntityService>(Rows);
        services.AddHttpContextAccessor();
        services.AddSingleton<TimeProvider>(_time);

        // The BFF's own authorization registrations, so the "SystemAdmin" policy is the one the app deploys.
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureAd:Instance"] = "https://login.microsoftonline.com/",
            ["AzureAd:TenantId"] = "11111111-1111-4111-8111-111111111111",
            ["AzureAd:ClientId"] = "22222222-2222-4222-8222-222222222222",
            ["AzureAd:Audience"] = "api://22222222-2222-4222-8222-222222222222",
        }).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddAuthorizationModule(configuration);

        // The existing access checks: the document check (AiAuthorizationService, with the external narrowing for an internal caller) and
        // the entity-generic record check (AuthorizationService), both over the caller's access data source.
        services.AddSingleton(access.Object);
        services.AddScoped<IAuthorizationRule, OperationAccessRule>();
        services.AddScoped<AuthorizationService>();
        services.AddStatedNarrowingCaller(() => NarrowingCallerMode.Internal, () => new AppOnlyDocumentWorld());
        if (forceDocumentAllow)
        {
            var allow = new Mock<IAiAuthorizationService>();
            allow.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((ClaimsPrincipal _, IReadOnlyList<Guid> ids, HttpContext _, CancellationToken _) => global::Sprk.Bff.Api.Services.Ai.AuthorizationResult.Authorized(ids));
            services.AddSingleton(allow.Object);
        }
        else if (throwingDocumentCheck)
        {
            // The document check itself faults (the seam the store calls), with a message that must not leave the store.
            var faulting = new Mock<IAiAuthorizationService>();
            faulting.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    Interlocked.Increment(ref _accessFaults);
                    return Task.FromException<global::Sprk.Bff.Api.Services.Ai.AuthorizationResult>(new InvalidOperationException(FaultText));
                });
            services.AddSingleton(faulting.Object);
        }
        else
        {
            services.AddScoped<IAiAuthorizationService, AiAuthorizationService>();
        }

        if (legacyStore)
        {
            // Before task 031: the store had no request, so only the starter read a row.
            services.AddScoped(sp => new PlaybookRunRecordStore(sp.GetRequiredService<IGenericEntityService>()));
        }
        else
        {
            services.AddScoped<PlaybookRunRecordStore>();
        }

        services.AddScoped<IPlaybookOrchestrationService>(sp => new PlaybookOrchestrationService(
            Mock.Of<INodeService>(),
            Mock.Of<INodeExecutorRegistry>(),
            Mock.Of<IScopeResolverService>(),
            Mock.Of<IAnalysisOrchestrationService>(),
            Mock.Of<IInsightsActionRouter>(),
            new TemplateEngine(NullLogger<TemplateEngine>.Instance),
            NullLogger<PlaybookOrchestrationService>.Instance,
            contextEventEmitter: null,
            runRecordStore: sp.GetRequiredService<PlaybookRunRecordStore>(),
            httpContextAccessor: sp.GetRequiredService<IHttpContextAccessor>(),
            timeProvider: _time));

        // Task 063f (uac-r2 F2): the evaluator's shared No Access step, which the store asks for the on-behalf-of person of a run no person
        // started whose stored scope is "full". Scripted by NoAccess (default: nothing walls anyone); its own composition is pinned in
        // NotificationRecipientAccessTests and RunOnBehalfOfResolverCompositionTests.
        var noAccess = new Mock<NotificationRecipientAccess>(MockBehavior.Loose, null!, null!, null!, null!, null!, null!, null!, null!);
        noAccess.Setup(a => a.CheckNoAccessAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid user, string? table, Guid id, CancellationToken _) =>
            {
                NoAccessCalls.Enqueue((user, table!, id));
                return NoAccess?.Invoke(table!, id) ?? Task.FromResult(NotificationRecipientDecision.Allowed);
            });
        services.AddSingleton(noAccess.Object);

        services.AddSingleton(DataverseUser.Object);
        services.AddSingleton(Mock.Of<IHostApplicationLifetime>());
        services.AddSingleton(Mock.Of<IAnalysisStartAi>());
        services.AddSingleton<IPlaybookRunAi, DetachedPlaybookRunner>();
        _root = services.BuildServiceProvider();
        Runs = _root.GetRequiredService<IPlaybookRunAi>();
        Accessor = _root.GetRequiredService<IHttpContextAccessor>();
    }

    public static RunReadAccessWorld Create(bool legacyStore = false, bool forceDocumentAllow = false, bool throwingDocumentCheck = false) =>
        new(legacyStore, forceDocumentAllow, throwingDocumentCheck);

    /// <summary>The text of a faulted access check: it must reach neither a caller's answer nor the store's log.</summary>
    public const string FaultText = "SECRET-031 access source fault: row 'Project Falcon' for caller-token-x";

    private int _accessFaults;

    public InMemoryDataverse Rows { get; } = new();

    /// <summary>Every log entry of the world's services (formatted message, structured values, exception text).</summary>
    public PlaybookRunWorld.LogCapture Logs { get; } = new();

    /// <summary>How many access checks faulted (the throwing document check, or the access data source under <see cref="ThrowAccess"/>).</summary>
    public int AccessFaults => Volatile.Read(ref _accessFaults);

    public Mock<IDataverseUserClient> DataverseUser { get; } = new();

    public IPlaybookRunAi Runs { get; }

    public IHttpContextAccessor Accessor { get; }

    /// <summary>Every access question the caller's checks asked: who, about what, with which token.</summary>
    public ConcurrentQueue<(string Oid, string Resource, string? Token)> AccessCalls { get; } = new();

    /// <summary>The access data source never answers (it ignores its token), as a hung Dataverse would.</summary>
    public bool HangAccess { get; set; }

    /// <summary>The access data source throws (<see cref="FaultText"/>), as a faulted Dataverse call would.</summary>
    public bool ThrowAccess { get; set; }

    /// <summary>Task 063f: the No Access step's answer per (table, record); <see langword="null"/> answers Allowed for every record.</summary>
    public Func<string, Guid, Task<NotificationRecipientDecision>>? NoAccess { get; set; }

    /// <summary>Task 063f: every No Access question the store asked: for whom, about which record.</summary>
    public ConcurrentQueue<(Guid User, string Table, Guid Id)> NoAccessCalls { get; } = new();

    public static string TokenOf(string oid) => "caller-token-" + oid;

    /// <summary>The caller's own request (principal, bearer, services from a new scope), set as the current request.</summary>
    public HttpContext Request(string oid, string? role = null, string? scope = null)
    {
        var claims = new List<Claim> { new("oid", oid), new("tid", "11111111-1111-4111-8111-111111111111") };
        if (role is not null)
        {
            claims.Add(new Claim("roles", role));
        }

        if (scope is not null)
        {
            claims.Add(new Claim("scp", scope));
        }

        var http = new DefaultHttpContext
        {
            RequestServices = _root.CreateScope().ServiceProvider,
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test", "name", "roles")),
            TraceIdentifier = "trace-031",
        };
        http.Request.Headers.Authorization = "Bearer " + TokenOf(oid);
        Accessor.HttpContext = http;
        return http;
    }

    /// <summary>The engine of the current request (scoped, like the REST route's).</summary>
    public IPlaybookOrchestrationService Engine() =>
        Accessor.HttpContext!.RequestServices.GetRequiredService<IPlaybookOrchestrationService>();

    public void Grant(string oid, Guid documentId) => _grants[(oid, documentId.ToString())] = true;

    public void GrantRecord(string oid, string entitySet, Guid recordId) => _grants[(oid, $"{entitySet}({recordId:D})")] = true;

    public Task<CallToolResult> GetToolAsync(HttpContext http, Guid runId) =>
        GetPlaybookRunTool.RunAsync(PlaybookRunWorld.Args(new { runId }), http, Runs, _time, NullLogger.Instance, CancellationToken.None);

    public Task<CallToolResult> ResultsToolAsync(HttpContext http, Guid runId) =>
        GetPlaybookRunResultsTool.RunAsync(PlaybookRunWorld.Args(new { runId }), http, Runs, _time, NullLogger.Instance, CancellationToken.None);

    /// <summary>A person's run (started by <paramref name="starterOid"/>'s systemuser) over <paramref name="document"/>.</summary>
    public Guid SeedPersonRun(
        string starterOid, PlaybookRunState state, Guid document, Guid? runId = null, PlaybookRunTriggerSource? source = PlaybookRunTriggerSource.Person)
    {
        var row = RunRow(runId ?? Guid.NewGuid(), state, source, RunInputContext.Serialize([document], null), "playbook_node_failed:MODEL_ERROR");
        row[PlaybookRunRecordStore.TriggeredByColumn] = new EntityReference(PlaybookRunRecordStore.SystemUserEntity, StarterSystemUserId);
        starterOid.Should().Be(StarterOid, "the world seeds one starter");
        Rows.Seed(row);
        SeedNode(row.Id);
        return row.Id;
    }

    /// <summary>A run no person started: no <c>sprk_triggeredby</c>, the given source, documents (v1 or v0 input context) and/or a regarding record.</summary>
    public Guid SeedSystemRun(
        PlaybookRunState state,
        PlaybookRunTriggerSource source = PlaybookRunTriggerSource.Schedule,
        Guid[]? documents = null,
        (string Type, Guid Id)? regarding = null,
        string? errorCode = null,
        int inputContextVersion = 1)
    {
        var ids = documents ?? [];
        var json = inputContextVersion == 0 ? JsonSerializer.Serialize(new { documentIds = ids }) : RunInputContext.Serialize(ids, null);
        var row = RunRow(Guid.NewGuid(), state, source, json, errorCode);
        if (regarding is { } r)
        {
            row[PlaybookRunRecordStore.RegardingEntityTypeColumn] = r.Type;
            row[PlaybookRunRecordStore.RegardingRecordIdColumn] = r.Id.ToString("D");
        }

        Rows.Seed(row);
        SeedNode(row.Id);
        return row.Id;
    }

    /// <summary>A coded Binding run no person started, regarding <paramref name="regarding"/>.</summary>
    public Guid SeedCodedSystemRun(PlaybookRunState state, (string Type, Guid Id) regarding)
    {
        var row = new Entity(PlaybookRunRecordStore.RunEntity, Guid.NewGuid())
        {
            [PlaybookRunRecordStore.RunKindColumn] = new OptionSetValue((int)PlaybookRunKind.Coded),
            [PlaybookRunRecordStore.BindingColumn] = new EntityReference(PlaybookRunRecordStore.BindingEntity, Guid.NewGuid()),
            [PlaybookRunRecordStore.StatusColumn] = new OptionSetValue(PlaybookRunRecordStore.ToRunOption(state)),
            [PlaybookRunRecordStore.StartedOnColumn] = _time.GetUtcNow().UtcDateTime.AddMinutes(-10),
            [PlaybookRunRecordStore.TriggerSourceColumn] = new OptionSetValue((int)PlaybookRunTriggerSource.AppOnly),
            [PlaybookRunRecordStore.RegardingEntityTypeColumn] = regarding.Type,
            [PlaybookRunRecordStore.RegardingRecordIdColumn] = regarding.Id.ToString("D"),
        };
        Rows.Seed(row);
        return row.Id;
    }

    private Entity RunRow(Guid runId, PlaybookRunState state, PlaybookRunTriggerSource? source, string inputContext, string? errorCode)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var row = new Entity(PlaybookRunRecordStore.RunEntity, runId)
        {
            [PlaybookRunRecordStore.PlaybookColumn] = new EntityReference(PlaybookRunRecordStore.PlaybookEntity, PlaybookId),
            [PlaybookRunRecordStore.StatusColumn] = new OptionSetValue(PlaybookRunRecordStore.ToRunOption(state)),
            [PlaybookRunRecordStore.StartedOnColumn] = now.AddMinutes(-10),
            [PlaybookRunRecordStore.ModifiedOnColumn] = now.AddMinutes(-5),
            [PlaybookRunRecordStore.InputContextColumn] = inputContext,
        };
        if (source is { } value)
        {
            row[PlaybookRunRecordStore.TriggerSourceColumn] = new OptionSetValue((int)value);
        }

        if (state is PlaybookRunState.Completed or PlaybookRunState.Failed)
        {
            row[PlaybookRunRecordStore.CompletedOnColumn] = now.AddMinutes(-5);
        }

        if (state == PlaybookRunState.Failed)
        {
            row[PlaybookRunRecordStore.ErrorCodeColumn] = errorCode ?? "playbook_node_failed:MODEL_ERROR";
            row[PlaybookRunRecordStore.ErrorMessageColumn] = "The node failed.";
        }

        return row;
    }

    private void SeedNode(Guid runId)
    {
        var completed = _time.GetUtcNow().UtcDateTime.AddMinutes(-6);
        Rows.Seed(new Entity(PlaybookRunRecordStore.NodeRunEntity, Guid.NewGuid())
        {
            [PlaybookRunRecordStore.NameColumn] = "extract",
            [PlaybookRunRecordStore.NodeRunRunColumn] = new EntityReference(PlaybookRunRecordStore.RunEntity, runId),
            [PlaybookRunRecordStore.StatusColumn] = new OptionSetValue(PlaybookRunRecordStore.ToNodeOption(PlaybookNodeRunOutcome.Completed)),
            [PlaybookRunRecordStore.SequenceColumn] = 0,
            [PlaybookRunRecordStore.StartedOnColumn] = completed.AddSeconds(-5),
            [PlaybookRunRecordStore.CompletedOnColumn] = completed,
        });
    }

    private Task<AccessSnapshot> Answer(string oid, string resource, string? token)
    {
        AccessCalls.Enqueue((oid, resource, token));
        if (HangAccess)
        {
            return new TaskCompletionSource<AccessSnapshot>().Task;
        }

        if (ThrowAccess)
        {
            Interlocked.Increment(ref _accessFaults);
            throw new InvalidOperationException(FaultText);
        }

        var granted = token == TokenOf(oid) && _grants.ContainsKey((oid, resource));
        return Task.FromResult(new AccessSnapshot { UserId = oid, ResourceId = resource, AccessRights = granted ? AccessRights.Read : AccessRights.None });
    }

    public ValueTask DisposeAsync() => _root.DisposeAsync();
}
