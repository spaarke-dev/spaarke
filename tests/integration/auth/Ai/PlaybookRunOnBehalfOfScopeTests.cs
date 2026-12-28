// spaarke-ai-platform-consolidation-r1 task 063f (FR-15, FR-24a; design notes/task-063-design.md §3.2 as overridden by §8 items 2 and 4 and
// §10 item 1): the on-behalf-of person's read scope (onBehalfOfScope in sprk_inputcontextjson v1) and the bounded, caught lookup that also
// reads isdisabled (uac-r2's K-a and K-b).
//
// WHAT IS REAL: PlaybookRunRecordStore (the one writer and the one read decision), PlaybookOrchestrationService (the REST status and detail
// reads), DetachedPlaybookRunner and the MCP tools spaarke_get_playbook_run / spaarke_get_playbook_run_results, RunInputContext, RunArguments.
// SUBSTITUTED at the boundaries only, as in task 031's tests (RunReadAccessWorld): the app-only Dataverse seam, the caller's access data
// source and OBO reads, the clock. The K-b cases put a faulting or hanging systemuser read under the real store.
// KEEP path: auth (who may read a run row, and how much).

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;
using InMemoryDataverse = Sprk.Bff.Api.Tests.Integration.DataMutation.PlaybookRuns.PlaybookRunPersistenceTests.InMemoryDataverse;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

/// <summary>
/// Task 063f: on a run no person started, the person it acts on behalf of reads it fully only when the start decided Full and stored
/// <c>"full"</c>; otherwise status only. A missing or garbled key is status. A disabled or unreadable user reaches nothing. A faulting or
/// hanging lookup matches nobody. A person's run is unchanged.
/// </summary>
public sealed class PlaybookRunOnBehalfOfScopeTests
{
    private const string OnBehalfOid = "0a5e063f-0000-4000-8000-0000000000b0";
    private const string RequestTable = "sprk_servicerequest";
    private static readonly Guid Request = Guid.Parse("7a5e063f-0000-4000-8000-0000000000e0");
    private static readonly Guid OnBehalfSystemUserId = Guid.Parse("5a5e063f-0000-4000-8000-0000000000b0");

    // ── The stored scope decides how far the on-behalf-of person reads ──────────────────────────────────────────────────────────────

    [Fact(DisplayName = "063f full: with onBehalfOfScope \"full\" stored, the on-behalf-of person of a run no person started reads status, detail and results (REST and MCP), and still cannot cancel")]
    public async Task FullScope_ReadsAsTheStarterDoes()
    {
        await using var world = World();
        var runId = SeedOnBehalfRun(world, PlaybookRunState.Failed, StoredScope("full"));

        world.Request(OnBehalfOid);
        var status = await world.Engine().GetRunStatusAsync(runId, CancellationToken.None);
        status.Should().NotBeNull("REST status");
        status!.ErrorMessage.Should().Be("The node failed.", "a Full reader keeps the run's error text, as its starter does");
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().NotBeNull("REST detail");
        ReasonOf(await world.GetToolAsync(world.Request(OnBehalfOid), runId)).Should().BeNull("MCP status");
        ReasonOf(await world.ResultsToolAsync(world.Request(OnBehalfOid), runId)).Should().BeNull("MCP results");

        var running = SeedOnBehalfRun(world, PlaybookRunState.Running, StoredScope("full"));
        var http = world.Request(OnBehalfOid);
        (await world.Runs.ReadAsCallerAsync(http, running, CancellationToken.None)).Should().NotBeNull();
        (await world.Runs.CancelAsCallerAsync(http, running, CancellationToken.None)).Should().BeNull("cancel stays the starter's");
    }

    [Fact(DisplayName = "063f status: with onBehalfOfScope \"status\" stored, the on-behalf-of person reads the status only (REST without errorMessage, MCP status); the detail and the MCP results are the unknown-run answer; cancel is refused")]
    public async Task StatusScope_ReadsTheStatusOnly()
    {
        await using var world = World();
        var runId = SeedOnBehalfRun(world, PlaybookRunState.Failed, StoredScope("status"));
        var unknown = Guid.NewGuid();

        world.Request(OnBehalfOid);
        var status = await world.Engine().GetRunStatusAsync(runId, CancellationToken.None);
        status.Should().NotBeNull("the status read answers");
        status!.ErrorMessage.Should().BeNull("a status-scope reader gets no free-text error, as a subject reader");
        status.FailureCategory.Should().NotBeNull("the failure category says why it failed");
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().BeNull("REST detail: the unknown-run 404");

        var http = world.Request(OnBehalfOid);
        ReasonOf(await world.GetToolAsync(http, runId)).Should().BeNull("MCP status answers");
        var unknownResults = Serialized(await world.ResultsToolAsync(http, unknown));
        Serialized(await world.ResultsToolAsync(http, runId)).Replace(runId.ToString("D"), unknown.ToString("D"))
            .Should().Be(unknownResults, "the results read is the unknown-run answer");

        var running = SeedOnBehalfRun(world, PlaybookRunState.Running, StoredScope("status"));
        http = world.Request(OnBehalfOid);
        (await world.Runs.ReadAsCallerAsync(http, running, CancellationToken.None)).Should().NotBeNull();
        (await world.Runs.CancelAsCallerAsync(http, running, CancellationToken.None)).Should().BeNull();
    }

    [Theory(DisplayName = "063f fail closed: a missing, garbled or unknown onBehalfOfScope on a run no person started reads as Status (detail refused, status answered)")]
    [InlineData("missing")]
    [InlineData("FULL")]
    [InlineData("Full ")]
    [InlineData("yes")]
    [InlineData("number")]
    [InlineData("object")]
    [InlineData("malformed-json")]
    [InlineData("bad-document-id")]
    public async Task MissingOrGarbledKey_ReadsAsStatus(string variant)
    {
        await using var world = World();
        var document = RunReadAccessWorld.DocumentA.ToString("D");
        var json = variant switch
        {
            "missing" => RunInputContext.Serialize([RunReadAccessWorld.DocumentA], null),
            "number" => $$"""{"version":1,"documentIds":["{{document}}"],"onBehalfOfScope":1}""",
            "object" => $$$"""{"version":1,"documentIds":["{{{document}}}"],"onBehalfOfScope":{"value":"full"}}""",
            "malformed-json" => $$"""{"version":1,"documentIds":["{{document}}"],"onBehalfOfScope":"full" """,
            "bad-document-id" => """{"version":1,"documentIds":["not-a-guid"],"onBehalfOfScope":"full"}""",
            _ => $$"""{"version":1,"documentIds":["{{document}}"],"onBehalfOfScope":{{JsonSerializer.Serialize(variant)}}}""",
        };
        var runId = SeedOnBehalfRun(world, PlaybookRunState.Completed, json);

        world.Request(OnBehalfOid);
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().NotBeNull("the status read still answers the person");
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().BeNull($"'{variant}' is not \"full\": status only");
        ReasonOf(await world.ResultsToolAsync(world.Request(OnBehalfOid), runId))
            .Should().Be(DocumentToolSupport.NotFound.ReasonCode, "no results without a stored Full");
    }

    [Fact(DisplayName = "063f an administrator who is also the status-scope on-behalf-of person still reads the detail (the Full read falls through to the admin step)")]
    public async Task StatusScope_FullRead_FallsThroughToAdmin()
    {
        await using var world = World();
        var runId = SeedOnBehalfRun(world, PlaybookRunState.Completed, StoredScope("status"));

        world.Request(OnBehalfOid, "SystemAdmin");
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().NotBeNull("the admin step answers a Full read");
        world.Request(OnBehalfOid);
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().BeNull("without the role, status scope only");
    }

    // ── uac-r2 F1: an administrator who is also the status-scope person reads as an administrator ───────────────────────────────

    [Fact(DisplayName = "063f F1 (must fire): an administrator who is also the status-scope on-behalf-of person gets the administrator's read: REST status WITH errorMessage, the detail and the MCP results; without the role, status only")]
    public async Task AdminWhoIsTheStatusScopePerson_ReadsAsAnAdministrator()
    {
        await using var world = World();
        var runId = SeedOnBehalfRun(world, PlaybookRunState.Failed, StoredScope("status"));

        world.Request(OnBehalfOid, "SystemAdmin");
        var status = await world.Engine().GetRunStatusAsync(runId, CancellationToken.None);
        status.Should().NotBeNull();
        status!.ErrorMessage.Should().Be("The node failed.", "the admin step answers, not the status-scope grant");
        status.ReadGrant.Should().Be(PlaybookRunReadGrant.Admin);
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().NotBeNull();
        ReasonOf(await world.ResultsToolAsync(world.Request(OnBehalfOid, "SystemAdmin"), runId)).Should().BeNull("MCP results: an administrator's read");

        world.Request(OnBehalfOid);
        var plain = await world.Engine().GetRunStatusAsync(runId, CancellationToken.None);
        plain!.ErrorMessage.Should().BeNull();
        plain.ReadGrant.Should().Be(PlaybookRunReadGrant.OnBehalfOfStatus);
        ReasonOf(await world.ResultsToolAsync(world.Request(OnBehalfOid), runId)).Should().Be(DocumentToolSupport.NotFound.ReasonCode);
    }

    [Fact(DisplayName = "063f F1/F2: with no request (no admin policy, no No Access step), a status-scope or stored-full person's Status read is the status-only grant (never more), and a Full read is refused")]
    public async Task NoRequest_StatusScopePerson_IsStatusOnly()
    {
        var rows = new InMemoryDataverse();
        rows.Seed(OnBehalfUser(disabled: false));
        var store = new PlaybookRunRecordStore(rows);
        var runId = Guid.NewGuid();
        rows.Seed(RunRow(runId, PlaybookRunTriggerSource.Intake, StoredScope("status"), onBehalfOf: OnBehalfSystemUserId));

        (await store.GetOwnedRunAsync(runId, Caller(OnBehalfOid), PlaybookRunReadScope.Status, CancellationToken.None))!
            .ReadGrant.Should().Be(PlaybookRunReadGrant.OnBehalfOfStatus);
        (await store.GetOwnedRunAsync(runId, Caller(OnBehalfOid), PlaybookRunReadScope.Full, CancellationToken.None)).Should().BeNull();

        // F2 fails closed: with "full" stored but no request to ask the No Access step with, the person is status-scope too.
        var fullRun = Guid.NewGuid();
        rows.Seed(RunRow(fullRun, PlaybookRunTriggerSource.Intake, StoredScope("full"), onBehalfOf: OnBehalfSystemUserId));
        (await store.GetOwnedRunAsync(fullRun, Caller(OnBehalfOid), PlaybookRunReadScope.Full, CancellationToken.None)).Should().BeNull();
        (await store.GetOwnedRunAsync(fullRun, Caller(OnBehalfOid), PlaybookRunReadScope.Status, CancellationToken.None))!
            .ReadGrant.Should().Be(PlaybookRunReadGrant.OnBehalfOfStatus);
    }

    // ── uac-r2 F2: a No Access veto at read time ────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "063f F2: with \"full\" stored and nothing walling the person off, the read is Full; the No Access step is asked for THAT person on the regarding record and on each stored document")]
    public async Task FullScope_NoWall_AsksTheSubject()
    {
        await using var world = World();
        var runId = SeedOnBehalfRun(world, PlaybookRunState.Failed, StoredScope("full"), regarding: (RequestTable, Request));

        world.Request(OnBehalfOid);
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().NotBeNull();
        world.NoAccessCalls.Should().Contain((OnBehalfSystemUserId, RequestTable, Request))
            .And.Contain((OnBehalfSystemUserId, "sprk_document", RunReadAccessWorld.DocumentA))
            .And.OnlyContain(c => c.User == OnBehalfSystemUserId);
    }

    [Theory(DisplayName = "063f F2 (must fire): a No Access entry added AFTER the start (Walled), an unverifiable answer, or a fault, on the request or on a document, drops the person to status: no errorMessage, no detail, no MCP results")]
    [InlineData("request", "walled")]
    [InlineData("document", "walled")]
    [InlineData("document", "unverifiable")]
    [InlineData("request", "throws")]
    public async Task WallAfterStart_DropsToStatus(string where, string answer)
    {
        await using var world = World();
        var runId = SeedOnBehalfRun(world, PlaybookRunState.Failed, StoredScope("full"), regarding: (RequestTable, Request));
        var target = where == "request" ? Request : RunReadAccessWorld.DocumentA;
        world.NoAccess = (_, id) => id != target
            ? Task.FromResult(NotificationRecipientDecision.Allowed)
            : answer switch
            {
                "walled" => Task.FromResult(NotificationRecipientDecision.Refused),
                "unverifiable" => Task.FromResult(NotificationRecipientDecision.Unverified),
                _ => Task.FromException<NotificationRecipientDecision>(new InvalidOperationException("SECRET-063f no-access fault")),
            };

        world.Request(OnBehalfOid);
        var status = await world.Engine().GetRunStatusAsync(runId, CancellationToken.None);
        status.Should().NotBeNull("the person still reads the status");
        status!.ErrorMessage.Should().BeNull("status scope: no free-text error");
        status.ReadGrant.Should().Be(PlaybookRunReadGrant.OnBehalfOfStatus);
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().BeNull();
        ReasonOf(await world.ResultsToolAsync(world.Request(OnBehalfOid), runId)).Should().Be(DocumentToolSupport.NotFound.ReasonCode);

        if (answer == "throws")
        {
            var logged = world.Logs.Entries.Where(e => e.Contains(PlaybookRunRecordStore.OnBehalfOfNoAccessCheck, StringComparison.Ordinal)).ToList();
            logged.Should().NotBeEmpty().And.OnlyContain(e => e.Contains(nameof(InvalidOperationException)) && !e.Contains("SECRET"));
        }
    }

    [Fact(DisplayName = "063f F2 (must fire): a No Access step that never answers is cut off by the 3 s budget and drops the person to status")]
    public async Task HangingNoAccess_DropsToStatus_WithinTheBudget()
    {
        await using var world = World();
        var runId = SeedOnBehalfRun(world, PlaybookRunState.Failed, StoredScope("full"));
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.NoAccess = (_, _) =>
        {
            asked.TrySetResult();
            return new TaskCompletionSource<NotificationRecipientDecision>().Task;
        };

        world.Request(OnBehalfOid);
        var reading = world.Engine().GetRunStatusAsync(runId, CancellationToken.None);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(15));
        while (!reading.IsCompleted) // #4548: the budget runs on the world's clock; the engine's own limit ends the loop if it never does
        {
            world.Advance(TimeSpan.FromSeconds(3));
            await Task.Delay(10);
        }

        var status = await reading;
        status!.ErrorMessage.Should().BeNull();
        status.ReadGrant.Should().Be(PlaybookRunReadGrant.OnBehalfOfStatus);
        world.Logs.Entries.Should().Contain(e => e.Contains(PlaybookRunRecordStore.OnBehalfOfNoAccessCheck) && e.Contains("TimeoutException"));
    }

    [Fact(DisplayName = "063f F3 (must fire): with \"full\" stored but no subject at all (no regarding record, no document), there is nothing to prove the person is not walled off: status only; the No Access step is not asked")]
    public async Task FullScope_NoSubject_IsStatusOnly()
    {
        await using var world = World();
        var runId = world.SeedSystemRun(PlaybookRunState.Failed, documents: []);
        var row = world.Rows.Row(PlaybookRunRecordStore.RunEntity, runId);
        row[PlaybookRunRecordStore.InputContextColumn] = RunInputContext.Serialize([], null, onBehalfOfScope: RunOnBehalfOfScope.Full);
        row[PlaybookRunRecordStore.OnBehalfOfColumn] = new EntityReference(PlaybookRunRecordStore.SystemUserEntity, OnBehalfSystemUserId);

        world.Request(OnBehalfOid);
        var status = await world.Engine().GetRunStatusAsync(runId, CancellationToken.None);
        status!.ReadGrant.Should().Be(PlaybookRunReadGrant.OnBehalfOfStatus);
        status.ErrorMessage.Should().BeNull();
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().BeNull("a Full read is refused");
        world.NoAccessCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "063f K (must fire): the person's lookup and the read-time No Access step share ONE 3 s budget: after a 2 s lookup a hanging No Access step gets only the rest, so the read ends at status well inside the engine's 5 s store limit")]
    public async Task LookupAndNoAccess_ShareOneBudget()
    {
        var rows = new InMemoryDataverse();
        rows.Seed(OnBehalfUser(disabled: false));
        // #4548: the lookup "takes" 2 s on the store's own clock, so the budget is spent exactly and a busy machine changes nothing.
        var clock = new FakeTimeProvider();
        var dataverse = Recording(rows, [], systemUserRead: async query =>
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            return await rows.RetrieveMultipleAsync(query, CancellationToken.None);
        });
        var noAccess = new Mock<NotificationRecipientAccess>(MockBehavior.Loose, null!, null!, null!, null!, null!, null!, null!, null!);
        noAccess.Setup(a => a.CheckNoAccessAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(new TaskCompletionSource<NotificationRecipientDecision>().Task);
        var accessor = new Microsoft.AspNetCore.Http.HttpContextAccessor
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                RequestServices = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
                    .AddSingleton(noAccess.Object).BuildServiceProvider(),
                User = Caller(OnBehalfOid),
            },
        };
        var logger = new ListLogger();
        var store = new PlaybookRunRecordStore(dataverse.Object, httpContextAccessor: accessor, logger: logger, time: clock);
        var runId = Guid.NewGuid();
        rows.Seed(RunRow(runId, PlaybookRunTriggerSource.Intake, StoredScope("full"), onBehalfOf: OnBehalfSystemUserId));

        var reading = store.GetOwnedRunAsync(runId, Caller(OnBehalfOid), PlaybookRunReadScope.Status, CancellationToken.None);
        noAccess.Invocations.Should().ContainSingle("every step before it answers at once, so the read now waits on the No Access check");
        clock.Advance(TimeSpan.FromSeconds(0.9));
        reading.IsCompleted.Should().BeFalse("0.1 s of the shared budget is left");
        clock.Advance(TimeSpan.FromSeconds(0.1));

        // A second full budget would need 2 s more on the clock, which never comes: that read never ends. The 15 s only stops the test.
        var read = await reading.WaitAsync(TimeSpan.FromSeconds(15));
        read!.ReadGrant.Should().Be(PlaybookRunReadGrant.OnBehalfOfStatus);
        logger.Entries.Should().Contain(e => e.Contains(PlaybookRunRecordStore.OnBehalfOfNoAccessCheck) && e.Contains("TimeoutException"));
    }

    [Fact(DisplayName = "063f F2: an administrator walled off as the on-behalf-of person still reads as an administrator (the veto narrows the on-behalf-of grant only)")]
    public async Task WalledAdmin_StillReadsAsAdmin()
    {
        await using var world = World();
        var runId = SeedOnBehalfRun(world, PlaybookRunState.Failed, StoredScope("full"));
        world.NoAccess = (_, _) => Task.FromResult(NotificationRecipientDecision.Refused);

        world.Request(OnBehalfOid, "SystemAdmin");
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None))!.ReadGrant.Should().Be(PlaybookRunReadGrant.Admin);
    }

    // ── K-a: isdisabled at read time ────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "063f K-a: an on-behalf-of user who is disabled at read time, or whose isdisabled cannot be read, gets no on-behalf-of reach at all, even with \"full\" stored")]
    [InlineData(true)]
    [InlineData(null)]
    public async Task DisabledAtRead_ReachesNothing(bool? disabled)
    {
        await using var world = World(disabled);
        var runId = SeedOnBehalfRun(world, PlaybookRunState.Completed, StoredScope("full"));

        world.Request(OnBehalfOid);
        (await world.Engine().GetRunStatusAsync(runId, CancellationToken.None)).Should().BeNull("not even the status");
        (await world.Engine().GetRunDetailAsync(runId, CancellationToken.None)).Should().BeNull();
        ReasonOf(await world.GetToolAsync(world.Request(OnBehalfOid), runId)).Should().Be(DocumentToolSupport.NotFound.ReasonCode);
    }

    [Fact(DisplayName = "063f K-a: the on-behalf-of lookup selects the oid and isdisabled; the starter's own lookup is unchanged (oid only)")]
    public async Task Lookup_SelectsIsDisabled_StarterLookupUnchanged()
    {
        var rows = new InMemoryDataverse();
        var queries = new List<QueryExpression>();
        var dataverse = Recording(rows, queries);
        rows.Seed(OnBehalfUser(disabled: false));
        rows.Seed(new Entity(PlaybookRunRecordStore.SystemUserEntity, RunReadAccessWorld.StarterSystemUserId)
        {
            [PlaybookRunRecordStore.SystemUserOidColumn] = Guid.Parse(RunReadAccessWorld.StarterOid),
        });
        var store = new PlaybookRunRecordStore(dataverse.Object);
        var runId = Guid.NewGuid();
        rows.Seed(RunRow(runId, PlaybookRunTriggerSource.Intake, StoredScope("full"), onBehalfOf: OnBehalfSystemUserId));

        // No request here, so the read-time No Access step cannot be asked (uac-r2 F2): the person is status-scope; a Status read answers.
        (await store.GetOwnedRunAsync(runId, Caller(OnBehalfOid), PlaybookRunReadScope.Status, CancellationToken.None)).Should().NotBeNull();
        var lookup = queries.Single(q => q.EntityName == PlaybookRunRecordStore.SystemUserEntity);
        lookup.ColumnSet.Columns.Should().Equal(PlaybookRunRecordStore.SystemUserOidColumn, PlaybookRunRecordStore.SystemUserDisabledColumn);

        queries.Clear();
        var personRun = Guid.NewGuid();
        rows.Seed(RunRow(personRun, PlaybookRunTriggerSource.Person, RunInputContext.Serialize([RunReadAccessWorld.DocumentA], null),
            onBehalfOf: RunReadAccessWorld.StarterSystemUserId, triggeredBy: RunReadAccessWorld.StarterSystemUserId));
        (await store.GetOwnedRunAsync(personRun, Caller(RunReadAccessWorld.StarterOid), CancellationToken.None)).Should().NotBeNull();
        queries.Where(q => q.EntityName == PlaybookRunRecordStore.SystemUserEntity).Should().ContainSingle()
            .Which.ColumnSet.Columns.Should().Equal(PlaybookRunRecordStore.SystemUserOidColumn);
    }

    // ── K-b: the lookup is bounded and caught ───────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "063f K-b: an on-behalf-of lookup that THROWS counts as no match: the read is the unknown-run answer, not a fault, and the log carries the outcome code, check and error type only")]
    public async Task ThrowingLookup_IsNoMatch_AndLogsIdsOnly()
    {
        const string secret = "SECRET-063f lookup fault for user 'Pat Jones'";
        var rows = new InMemoryDataverse();
        var dataverse = Recording(rows, [], systemUserRead: _ => throw new InvalidOperationException(secret));
        var logger = new ListLogger();
        var store = new PlaybookRunRecordStore(dataverse.Object, logger: logger);
        var runId = Guid.NewGuid();
        rows.Seed(RunRow(runId, PlaybookRunTriggerSource.Schedule, StoredScope("full"), onBehalfOf: OnBehalfSystemUserId));

        (await store.GetOwnedRunAsync(runId, Caller(OnBehalfOid), PlaybookRunReadScope.Status, CancellationToken.None)).Should().BeNull();

        var entry = logger.Entries.Should().ContainSingle().Subject;
        entry.Should().Contain(PlaybookRunRecordStore.ReadAccessCheckFailedOutcome).And.Contain(PlaybookRunRecordStore.OnBehalfOfCheck)
            .And.Contain(nameof(InvalidOperationException)).And.Contain(runId.ToString("D"));
        entry.Should().NotContain("SECRET").And.NotContain(OnBehalfOid).And.NotContain(OnBehalfSystemUserId.ToString("D"));
    }

    [Fact(DisplayName = "063f K-b: an on-behalf-of lookup that NEVER answers (and ignores its token) is cut off by the 3 s budget and counts as no match")]
    public async Task HangingLookup_IsNoMatch_WithinTheBudget()
    {
        var rows = new InMemoryDataverse();
        var dataverse = Recording(rows, [], systemUserRead: _ => new TaskCompletionSource<EntityCollection>().Task);
        var logger = new ListLogger();
        var store = new PlaybookRunRecordStore(dataverse.Object, logger: logger);
        var runId = Guid.NewGuid();
        rows.Seed(RunRow(runId, PlaybookRunTriggerSource.Intake, StoredScope("full"), onBehalfOf: OnBehalfSystemUserId));

        // The read must end on the check budget (3 s), as a refusal; 15 s is only the test's own safety net.
        var read = store.GetOwnedRunAsync(runId, Caller(OnBehalfOid), PlaybookRunReadScope.Status, CancellationToken.None);
        (await read.WaitAsync(TimeSpan.FromSeconds(15))).Should().BeNull();
        logger.Entries.Should().ContainSingle().Which.Should().Contain(PlaybookRunRecordStore.OnBehalfOfCheck).And.Contain("TimeoutException");
    }

    // ── The writer: explicit for runs no person started; nothing for a person's run; the terminal upsert keeps it ─────────────────────

    [Theory(DisplayName = "063f writer: a run no person started stores onBehalfOfScope explicitly (\"full\" only with an on-behalf-of person AND a Full decision, else \"status\"); a person's run stores none")]
    [InlineData(PlaybookRunTriggerSource.Intake, true, RunOnBehalfOfScope.Full, "full")]
    [InlineData(PlaybookRunTriggerSource.Schedule, true, RunOnBehalfOfScope.Status, "status")]
    [InlineData(PlaybookRunTriggerSource.Intake, true, null, "status")]
    [InlineData(PlaybookRunTriggerSource.System, false, RunOnBehalfOfScope.Full, "status")]
    [InlineData(PlaybookRunTriggerSource.AppOnly, false, null, "status")]
    [InlineData(PlaybookRunTriggerSource.Person, true, RunOnBehalfOfScope.Full, null)]
    [InlineData(PlaybookRunTriggerSource.Person, false, RunOnBehalfOfScope.Status, null)]
    public async Task Writer_StoresTheScopeExplicitly_ForRunsNoPersonStarted(
        PlaybookRunTriggerSource source, bool withPerson, RunOnBehalfOfScope? decided, string? stored)
    {
        var rows = new InMemoryDataverse();
        var store = new PlaybookRunRecordStore(rows);
        var record = Record(source) with
        {
            TriggeredBy = source == PlaybookRunTriggerSource.Person ? RunReadAccessWorld.StarterSystemUserId : null,
            OnBehalfOf = withPerson ? OnBehalfSystemUserId : null,
            OnBehalfOfScope = decided,
        };

        await store.WriteRunAsync(record, CancellationToken.None);

        var json = rows.Writes.Single().GetAttributeValue<string>(PlaybookRunRecordStore.InputContextColumn);
        RunInputContext.Read(json).OnBehalfOfScope.Should().Be(stored switch { "full" => RunOnBehalfOfScope.Full, "status" => RunOnBehalfOfScope.Status, _ => null });
        if (stored is null)
        {
            json.Should().NotContain(RunInputContext.OnBehalfOfScopeMember);
            json.Should().Be(RunInputContext.Serialize(record.DocumentIds, record.Arguments), "a person's run is byte-identical to before 063f");
        }
        else
        {
            json.Should().EndWith($",\"onBehalfOfScope\":\"{stored}\"}}");
        }
    }

    [Theory(DisplayName = "063f terminal upsert: a terminal write built from the start record keeps sprk_inputcontextjson, and its onBehalfOfScope, byte for byte; the read after it still decides the same")]
    [InlineData(RunOnBehalfOfScope.Full)]
    [InlineData(RunOnBehalfOfScope.Status)]
    public async Task TerminalUpsert_KeepsTheKeyByteForByte(RunOnBehalfOfScope decided)
    {
        await using var world = World();
        var store = new PlaybookRunRecordStore(world.Rows);
        var start = Record(PlaybookRunTriggerSource.Intake) with
        {
            State = PlaybookRunState.Running,
            CompletedAt = null,
            PlaybookId = RunReadAccessWorld.PlaybookId,
            OnBehalfOf = OnBehalfSystemUserId,
            OnBehalfOfScope = decided,
            DocumentIds = [RunReadAccessWorld.DocumentA, RunReadAccessWorld.DocumentB],
            Arguments = RunArguments.FromStringMap(new Dictionary<string, string> { ["requestType"] = "3" }),
        };

        await store.WriteRunAsync(start, CancellationToken.None);
        var terminal = start with { State = PlaybookRunState.Completed, CompletedAt = DateTimeOffset.UtcNow, Summary = "done" };
        await store.WriteRunAsync(terminal, CancellationToken.None);

        var writes = world.Rows.Writes.Where(w => w.LogicalName == PlaybookRunRecordStore.RunEntity).ToList();
        writes.Should().HaveCount(2);
        var startJson = writes[0].GetAttributeValue<string>(PlaybookRunRecordStore.InputContextColumn);
        var terminalJson = writes[1].GetAttributeValue<string>(PlaybookRunRecordStore.InputContextColumn);
        terminalJson.Should().Be(startJson, "the terminal upsert never re-decides the scope");
        startJson.Should().Contain($"\"onBehalfOfScope\":\"{(decided == RunOnBehalfOfScope.Full ? "full" : "status")}\"");
        world.Rows.Row(PlaybookRunRecordStore.RunEntity, start.RunId).GetAttributeValue<string>(PlaybookRunRecordStore.InputContextColumn)
            .Should().Be(startJson);

        world.Request(OnBehalfOid);
        var detail = await world.Engine().GetRunDetailAsync(start.RunId, CancellationToken.None);
        (detail is not null).Should().Be(decided == RunOnBehalfOfScope.Full, "the stored decision, read back after the terminal write");
    }

    // ── Spoofed input: no request, argument or review key sets the person or the scope ─────────────────────────────────────────────

    [Theory(DisplayName = "063f spoof: a run argument named like onBehalfOfScope (any case) is a reserved name, is never stored, and cannot raise the stored scope")]
    [InlineData("onBehalfOfScope")]
    [InlineData("OnBehalfOfScope")]
    [InlineData("onbehalfofscope")]
    [InlineData(" onBehalfOfScope ")]
    [InlineData("run.onBehalfOfScope")]
    public async Task SpoofedArgument_IsReserved_AndNeverRaisesTheScope(string name)
    {
        RunArgumentNames.IsReserved(name).Should().BeTrue();

        var rows = new InMemoryDataverse();
        var store = new PlaybookRunRecordStore(rows);
        await store.WriteRunAsync(
            Record(PlaybookRunTriggerSource.Intake) with
            {
                OnBehalfOf = OnBehalfSystemUserId,
                OnBehalfOfScope = RunOnBehalfOfScope.Status,
                Arguments = RunArguments.FromStringMap(new Dictionary<string, string> { [name] = "full", ["onBehalfOf"] = OnBehalfSystemUserId.ToString("D") }),
            },
            CancellationToken.None);

        var json = rows.Writes.Single().GetAttributeValue<string>(PlaybookRunRecordStore.InputContextColumn);
        var read = RunInputContext.Read(json);
        read.OnBehalfOfScope.Should().Be(RunOnBehalfOfScope.Status, "only the server's decision is stored");
        read.Arguments.Keys.Should().NotContain(k => k.Contains("onBehalfOf", StringComparison.OrdinalIgnoreCase));
        rows.Writes.Single().Contains(PlaybookRunRecordStore.OnBehalfOfColumn).Should().BeTrue();
        rows.Writes.Single().GetAttributeValue<EntityReference>(PlaybookRunRecordStore.OnBehalfOfColumn).Id.Should().Be(OnBehalfSystemUserId);
    }

    [Fact(DisplayName = "063f spoof: an argument stored under arguments (an undeclared, untyped map) never reads as the top-level scope; review keys cannot carry it")]
    public void NestedOrReviewKeys_AreNotTheScope()
    {
        var document = RunReadAccessWorld.DocumentA.ToString("D");
        RunInputContext.Read("""{"version":1,"documentIds":[""" + $"\"{document}\"" + """],"arguments":{"onBehalfOfScope":{"type":"token","value":"full"}}}""")
            .OnBehalfOfScope.Should().BeNull();
        var withReview = RunInputContext.Serialize([RunReadAccessWorld.DocumentA], null, new StoredReviewKeys("full", "full", "full"));
        RunInputContext.Read(withReview).OnBehalfOfScope.Should().BeNull();
        PlaybookRunRecordStore.OnBehalfOfScopeOf(new Entity(PlaybookRunRecordStore.RunEntity, Guid.NewGuid())
        {
            [PlaybookRunRecordStore.TriggerSourceColumn] = new OptionSetValue((int)PlaybookRunTriggerSource.Intake),
            [PlaybookRunRecordStore.InputContextColumn] = withReview,
        }).Should().Be(RunOnBehalfOfScope.Status);
    }

    // ── Person runs: unchanged ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "063f person-run parity: a person's run ignores the key (even a stored \"status\"), its starter reads Full with the same single oid lookup, and a third user named on it still reads nothing")]
    public async Task PersonRun_IgnoresTheKey()
    {
        await using var world = World();
        var personRun = world.SeedPersonRun(RunReadAccessWorld.StarterOid, PlaybookRunState.Completed, RunReadAccessWorld.DocumentA);
        world.Rows.Row(PlaybookRunRecordStore.RunEntity, personRun)[PlaybookRunRecordStore.InputContextColumn] = StoredScope("status");
        world.Rows.Row(PlaybookRunRecordStore.RunEntity, personRun)[PlaybookRunRecordStore.OnBehalfOfColumn] =
            new EntityReference(PlaybookRunRecordStore.SystemUserEntity, RunReadAccessWorld.StarterSystemUserId);

        PlaybookRunRecordStore.OnBehalfOfScopeOf(world.Rows.Row(PlaybookRunRecordStore.RunEntity, personRun)).Should().Be(RunOnBehalfOfScope.Full);
        world.NoAccess = (_, _) => Task.FromResult(NotificationRecipientDecision.Refused);
        world.Request(RunReadAccessWorld.StarterOid);
        world.Rows.QueriedEntities.Clear();
        (await world.Engine().GetRunDetailAsync(personRun, CancellationToken.None)).Should().NotBeNull("the starter reads Full");
        world.Rows.QueriedEntities.Count(e => e == PlaybookRunRecordStore.SystemUserEntity).Should().Be(1, "the starter lookup only");

        world.NoAccessCalls.Should().BeEmpty("a person's run reads as before: no read-time No Access step");

        world.Request(OnBehalfOid);
        (await world.Engine().GetRunStatusAsync(personRun, CancellationToken.None)).Should().BeNull("a person's run opens nothing new");
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>031's world, with the on-behalf-of user seeded (enabled unless <paramref name="disabled"/> says otherwise; null leaves the flag out).</summary>
    private static RunReadAccessWorld World(bool? disabled = false)
    {
        var world = RunReadAccessWorld.Create();
        world.Rows.Seed(OnBehalfUser(disabled));
        return world;
    }

    private static Entity OnBehalfUser(bool? disabled)
    {
        var user = new Entity(PlaybookRunRecordStore.SystemUserEntity, OnBehalfSystemUserId)
        {
            [PlaybookRunRecordStore.SystemUserOidColumn] = Guid.Parse(OnBehalfOid),
        };
        if (disabled is { } value)
        {
            user[PlaybookRunRecordStore.SystemUserDisabledColumn] = value;
        }

        return user;
    }

    /// <summary>A Schedule run (no starter) naming the on-behalf-of user, with <paramref name="inputContext"/> as its stored input.</summary>
    private static Guid SeedOnBehalfRun(
        RunReadAccessWorld world, PlaybookRunState state, string inputContext, (string Type, Guid Id)? regarding = null)
    {
        var runId = world.SeedSystemRun(state, documents: [RunReadAccessWorld.DocumentA], regarding: regarding);
        var row = world.Rows.Row(PlaybookRunRecordStore.RunEntity, runId);
        row[PlaybookRunRecordStore.InputContextColumn] = inputContext;
        row[PlaybookRunRecordStore.OnBehalfOfColumn] = new EntityReference(PlaybookRunRecordStore.SystemUserEntity, OnBehalfSystemUserId);
        return runId;
    }

    /// <summary>The v1 input context with the given raw scope text, as the writer stores it.</summary>
    private static string StoredScope(string value) =>
        RunInputContext.Serialize([RunReadAccessWorld.DocumentA], null)[..^1] + $",\"onBehalfOfScope\":\"{value}\"}}";

    private static Entity RunRow(
        Guid runId, PlaybookRunTriggerSource source, string inputContext, Guid? onBehalfOf = null, Guid? triggeredBy = null)
    {
        var row = new Entity(PlaybookRunRecordStore.RunEntity, runId)
        {
            [PlaybookRunRecordStore.PlaybookColumn] = new EntityReference(PlaybookRunRecordStore.PlaybookEntity, RunReadAccessWorld.PlaybookId),
            [PlaybookRunRecordStore.StatusColumn] = new OptionSetValue(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Completed)),
            [PlaybookRunRecordStore.StartedOnColumn] = DateTime.UtcNow.AddMinutes(-2),
            [PlaybookRunRecordStore.CompletedOnColumn] = DateTime.UtcNow.AddMinutes(-1),
            [PlaybookRunRecordStore.TriggerSourceColumn] = new OptionSetValue((int)source),
            [PlaybookRunRecordStore.InputContextColumn] = inputContext,
        };
        if (onBehalfOf is { } person)
        {
            row[PlaybookRunRecordStore.OnBehalfOfColumn] = new EntityReference(PlaybookRunRecordStore.SystemUserEntity, person);
        }

        if (triggeredBy is { } starter)
        {
            row[PlaybookRunRecordStore.TriggeredByColumn] = new EntityReference(PlaybookRunRecordStore.SystemUserEntity, starter);
        }

        return row;
    }

    private static PlaybookRunRecord Record(PlaybookRunTriggerSource source) => new()
    {
        RunId = Guid.NewGuid(),
        TriggerSource = source,
        State = PlaybookRunState.Completed,
        StartedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
        CompletedAt = DateTimeOffset.UtcNow,
        DocumentIds = [RunReadAccessWorld.DocumentA],
    };

    /// <summary>
    /// The in-memory Dataverse behind a recording seam: every query is kept; a <c>systemuser</c> read can be replaced (a fault, a hang).
    /// </summary>
    private static Mock<IGenericEntityService> Recording(
        InMemoryDataverse rows, List<QueryExpression> queries, Func<QueryExpression, Task<EntityCollection>>? systemUserRead = null)
    {
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) =>
            {
                queries.Add(query);
                return systemUserRead is not null && query.EntityName == PlaybookRunRecordStore.SystemUserEntity
                    ? systemUserRead(query)
                    : rows.RetrieveMultipleAsync(query, ct);
            });
        return dataverse;
    }

    private static ClaimsPrincipal Caller(string oid) => new(new ClaimsIdentity([new Claim("oid", oid)], "Test"));

    private static string Serialized(CallToolResult result) => JsonSerializer.Serialize(result, ModelContextProtocol.McpJsonUtilities.DefaultOptions);

    private static string? ReasonOf(CallToolResult result) =>
        result.IsError == true ? result.StructuredContent!.Value.GetProperty("reasonCode").GetString() : null;

    /// <summary>Each log entry's rendered message and structured values.</summary>
    private sealed class ListLogger : ILogger<PlaybookRunRecordStore>
    {
        private readonly List<string> _entries = [];

        public IReadOnlyList<string> Entries
        {
            get
            {
                lock (_entries)
                {
                    return [.. _entries];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join(' ', pairs.Select(p => $"{p.Key}={p.Value}")) : string.Empty;
            lock (_entries)
            {
                _entries.Add(formatter(state, exception) + " " + values + " " + exception);
            }
        }
    }
}
