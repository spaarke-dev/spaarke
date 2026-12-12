// REGRESSION - issue #3178: a playbook run interrupted by a BFF restart, or whose final write failed, stayed "Running" in sprk_playbookrun, and
// the status reads (REST and spaarke_get_playbook_run) reported it as running forever.
//
// FIX: one read-time rule in the shared stored-run read (PlaybookOrchestrationService.ReadOwnedStoredRunAsync, behind the REST status and
// detail routes and the MCP tool): a run still Pending/Running with no update (the row's modifiedon, its start, or its last node row) for
// longer than PlaybookRunLimits.StaleRunningAfter (the 50-minute run cap plus a 10-minute margin) reads Failed, timed out (category
// transient). The row is not rewritten; no background worker (ADR-052). The tool's own start-based "interrupted" mapping is gone: REST and
// MCP now agree because both read the one rule.
//
// WHAT RUNS: the REAL PlaybookOrchestrationService and PlaybookRunRecordStore over an in-memory Dataverse row store, a FakeTimeProvider, and
// (MCP) the REAL DetachedPlaybookRunner and tool in PlaybookRunWorld with the engine delegating to that service.
// KEEP path: regression (ADR-038): one file per past production bug.

using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using ModelContextProtocol.Protocol;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3178_StaleRunningRunTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static DateTime Ago(TimeSpan span) => Now.UtcDateTime - span;

    private static FakeTimeProvider Clock() => new(Now);

    [Fact(DisplayName = "3178 limit: the staleness limit is the run cap plus its margin, 60 minutes")]
    public void StaleRunningAfter_IsTheRunCapPlusItsMargin() =>
        PlaybookRunLimits.StaleRunningAfter.Should().Be(PlaybookRunLimits.MaxRunDuration + PlaybookRunLimits.InterruptedMargin).And.Be(TimeSpan.FromMinutes(60));

    // ---- REST: the engine's status and detail read -----------------------------------------------------------------------------

    [Theory(DisplayName = "3178 REST: a Running run with no update past the limit reads Failed, timed out (transient); within it, still Running; the row is not rewritten")]
    [InlineData(30, false)]
    [InlineData(59, false)]
    [InlineData(60, false)]
    [InlineData(61, true)]
    [InlineData(600, true)]
    public async Task RestStatus_RunningRun_ReadsTimedOutOnlyPastTheLimit(int minutesSinceUpdate, bool timedOut)
    {
        var harness = new PlaybookRunReadHarness();
        var runId = harness.SeedRun(status: 1, startedOn: Ago(TimeSpan.FromMinutes(minutesSinceUpdate)));
        var writesBefore = harness.Dataverse.Writes.Count;

        var service = harness.NewService(time: Clock());
        var status = (await service.GetRunStatusAsync(runId, CancellationToken.None))!;
        var detail = (await service.GetRunDetailAsync(runId, CancellationToken.None))!;

        status.State.Should().Be(timedOut ? PlaybookRunState.Failed : PlaybookRunState.Running);
        detail.State.Should().Be(timedOut ? "Failed" : "Running");
        var body = PlaybookRunReadHarness.Body(status);
        if (timedOut)
        {
            status.ErrorMessage.Should().Be("The run did not finish and was marked timed out.");
            status.CompletedAt.Should().BeNull();
            body.GetProperty("failureCategory").GetString().Should().Be("transient");
            body.TryGetProperty("failureCode", out _).Should().BeFalse();
            detail.ErrorMessage.Should().Be("The run did not finish and was marked timed out.");
        }
        else
        {
            body.TryGetProperty("failureCategory", out _).Should().BeFalse("a fresh Running run reads as it always did");
            status.ErrorMessage.Should().BeNull();
        }

        harness.Dataverse.Writes.Count.Should().Be(writesBefore, "the rule is read-time only: the stored row is never rewritten");
        harness.Dataverse.Row("sprk_playbookrun", runId).GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(1);
    }

    [Fact(DisplayName = "3178 REST: the row's modifiedon or its last node row keeps an old run alive; the newest of them counts")]
    public async Task RestStatus_RecentUpdateKeepsAnOldRunRunning()
    {
        var harness = new PlaybookRunReadHarness();
        var old = TimeSpan.FromHours(3);
        var byModified = harness.SeedRun(1, Ago(old), modifiedOn: Ago(TimeSpan.FromMinutes(10)));
        var byNode = harness.SeedRun(1, Ago(old), nodeCompletedOn: [Ago(TimeSpan.FromHours(2)), Ago(TimeSpan.FromMinutes(20))]);
        var nothingRecent = harness.SeedRun(1, Ago(old), modifiedOn: Ago(TimeSpan.FromHours(2)), nodeCompletedOn: [Ago(TimeSpan.FromHours(2))]);

        var service = harness.NewService(time: Clock());

        (await service.GetRunStatusAsync(byModified, CancellationToken.None))!.State.Should().Be(PlaybookRunState.Running);
        (await service.GetRunStatusAsync(byNode, CancellationToken.None))!.State.Should().Be(PlaybookRunState.Running);
        (await service.GetRunStatusAsync(nothingRecent, CancellationToken.None))!.State.Should().Be(PlaybookRunState.Failed);
    }

    [Fact(DisplayName = "3178 REST: a run with no recorded time at all is never judged stale")]
    public async Task RestStatus_RunWithNoTime_StaysRunning()
    {
        var harness = new PlaybookRunReadHarness();
        var runId = harness.SeedRun(1, startedOn: null);

        (await harness.NewService(time: Clock()).GetRunStatusAsync(runId, CancellationToken.None))!.State.Should().Be(PlaybookRunState.Running);
    }

    [Fact(DisplayName = "3178 REST: a completed run and a failed run, however old, are unaffected; a failed run keeps its own category")]
    public async Task RestStatus_FinishedRuns_AreUnaffected()
    {
        var harness = new PlaybookRunReadHarness();
        var completed = harness.SeedRun(2, Ago(TimeSpan.FromDays(2)));
        var failed = harness.SeedRun(3, Ago(TimeSpan.FromDays(2)), errorCode: "playbook_node_failed:INVALID_NODE_CONFIGURATION");

        var service = harness.NewService(time: Clock());
        var completedStatus = (await service.GetRunStatusAsync(completed, CancellationToken.None))!;
        var failedStatus = (await service.GetRunStatusAsync(failed, CancellationToken.None))!;

        completedStatus.State.Should().Be(PlaybookRunState.Completed);
        completedStatus.ErrorMessage.Should().BeNull();
        PlaybookRunReadHarness.Body(completedStatus).TryGetProperty("failureCategory", out _).Should().BeFalse();
        failedStatus.State.Should().Be(PlaybookRunState.Failed);
        failedStatus.ErrorMessage.Should().BeNull("a failed run is not rewritten as timed out");
        failedStatus.FailureCategory.Should().Be("configuration");
    }

    [Fact(DisplayName = "3178 REST: another caller's stale run is still not found (the rule never widens the owner scope)")]
    public async Task RestStatus_AnotherCallersStaleRun_IsStillNull()
    {
        var harness = new PlaybookRunReadHarness();
        var runId = harness.SeedRun(1, Ago(TimeSpan.FromHours(5)));

        (await harness.NewService(PlaybookRunReadHarness.OtherOid, Clock()).GetRunStatusAsync(runId, CancellationToken.None)).Should().BeNull();
    }

    // ---- MCP: the status tool reads the same rule through the engine ---------------------------------------------------------------

    /// <summary>
    /// Wires the world's engine to a REAL service over the harness's rows. Called from the test method itself (not an async helper): the service
    /// holds an AsyncLocal-backed HttpContextAccessor, which must be set in the context the test's later awaits inherit.
    /// </summary>
    private static (PlaybookOrchestrationService Service, Guid SystemUser) WireEngine(PlaybookRunWorld world, PlaybookRunReadHarness harness)
    {
        var systemUser = Guid.NewGuid();
        harness.Dataverse.Seed(new Entity("systemuser", systemUser) { ["azureactivedirectoryobjectid"] = Guid.Parse(PlaybookRunWorld.CallerOid) });
        var service = harness.NewService(PlaybookRunWorld.CallerOid, world.Time);
        world.Engine.Setup(e => e.GetRunStatusAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid id, CancellationToken ct) => service.GetRunStatusAsync(id, ct));
        return (service, systemUser);
    }

    [Theory(DisplayName = "3178 MCP: a stale Running run reads failed/timed_out (playbook.run-timed-out, transient) through the tool, as REST reports it; a fresh one reads running; a completed one is unaffected")]
    [InlineData(1, 120, "failed", "timed_out")]
    [InlineData(1, 20, "running", "running")]
    [InlineData(2, 600, "completed", "completed")]
    public async Task McpStatus_ReadsTheSharedRule(int storedStatus, int minutesOld, string expectedStatus, string expectedOutcome)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var harness = new PlaybookRunReadHarness();
        var (service, systemUser) = WireEngine(world, harness);
        var runId = harness.SeedRun(storedStatus, world.Time.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(minutesOld), systemUser: systemUser);

        var result = await world.GetToolAsync(world.CallerContext(), runId);

        result.IsError.Should().NotBe(true, result.StructuredContent?.ToString());
        var body = result.StructuredContent!.Value;
        body.GetProperty("status").GetString().Should().Be(expectedStatus);
        var run = body.GetProperty("result");
        run.GetProperty("outcome").GetString().Should().Be(expectedOutcome);
        var rest = (await service.GetRunStatusAsync(runId, CancellationToken.None))!;
        if (expectedOutcome == "timed_out")
        {
            run.GetProperty("reasonCode").GetString().Should().Be(PlaybookRunReasonCodes.TimedOut);
            run.GetProperty("failureCategory").GetString().Should().Be("transient");
            ((TextContentBlock)result.Content.Single()).Text.Should().Contain("timed out").And.Contain("start it again");
            rest.State.Should().Be(PlaybookRunState.Failed, "REST and MCP agree on the same stored run");
        }
        else
        {
            run.TryGetProperty("failureCategory", out _).Should().BeFalse();
            rest.State.Should().Be(expectedOutcome == "running" ? PlaybookRunState.Running : PlaybookRunState.Completed);
        }
    }

    // ---- MCP: a Binding (coded) run has no playbook id and never passes the engine's read; the same rule applies to its row -----------

    [Theory(DisplayName = "3178 MCP Binding: a stored Binding run (no playbook id) left Running past the limit reads failed/timed_out through the tool and the run view; a fresh one, one with a recent modifiedon, and a completed one are unaffected")]
    [InlineData(PlaybookRunState.Running, 120, null, "failed", "timed_out")]
    [InlineData(PlaybookRunState.Pending, 120, null, "failed", "timed_out")]
    [InlineData(PlaybookRunState.Running, 59, null, "running", "running")]
    [InlineData(PlaybookRunState.Running, 61, null, "failed", "timed_out")]
    [InlineData(PlaybookRunState.Running, 180, 10, "running", "running")]
    [InlineData(PlaybookRunState.Completed, 600, null, "completed", "completed")]
    [InlineData(PlaybookRunState.Failed, 600, null, "failed", "failed")]
    public async Task McpStatus_BindingRun_ReadsTheSameRule(
        PlaybookRunState storedState, int minutesSinceStart, int? minutesSinceModified, string expectedStatus, string expectedOutcome)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var now = world.Time.GetUtcNow().UtcDateTime;
        var runId = world.SeedStoredCodedRun(
            storedState,
            PlaybookRunWorld.CallerOid,
            startedOn: now - TimeSpan.FromMinutes(minutesSinceStart),
            modifiedOn: minutesSinceModified is { } m ? now - TimeSpan.FromMinutes(m) : null);

        var result = await world.GetToolAsync(world.CallerContext(), runId);
        var view = (await world.Runs.ReadAsCallerAsync(world.CallerContext(), runId, CancellationToken.None))!;

        result.IsError.Should().NotBe(true, result.StructuredContent?.ToString());
        var body = result.StructuredContent!.Value;
        body.GetProperty("status").GetString().Should().Be(expectedStatus);
        body.GetProperty("result").GetProperty("outcome").GetString().Should().Be(expectedOutcome);
        if (expectedOutcome == "timed_out")
        {
            body.GetProperty("result").GetProperty("reasonCode").GetString().Should().Be(PlaybookRunReasonCodes.TimedOut);
            body.GetProperty("result").GetProperty("failureCategory").GetString().Should().Be("transient");
            view.Phase.Should().Be(PlaybookRunPhase.Failed);
            view.ReasonCode.Should().Be(PlaybookRunReasonCodes.TimedOut);
        }
        else if (expectedOutcome == "running")
        {
            view.Phase.Should().Be(PlaybookRunPhase.Running);
        }
    }

    [Theory(DisplayName = "3178 shared rule: a playbook run row and a Binding run row with the same times agree on stale, at the limit and past it")]
    [InlineData(60, false)]
    [InlineData(61, true)]
    public void SharedRule_PlaybookAndBindingRows_Agree(int minutes, bool stale)
    {
        var started = Now - TimeSpan.FromMinutes(minutes);
        var playbookRow = new Sprk.Bff.Api.Services.Ai.PlaybookRuns.StoredPlaybookRun(
            Guid.NewGuid(), Guid.NewGuid(), PlaybookRunState.Running, started, null, null, [], null, []);
        var bindingRow = new Sprk.Bff.Api.Services.Ai.PlaybookRuns.StoredCodedRun(
            Guid.NewGuid(), Guid.NewGuid(), PlaybookRunState.Running, started, null, null, null);

        (playbookRow.AsTimedOutIfStale(Now, PlaybookRunLimits.StaleRunningAfter) is not null).Should().Be(stale);
        (bindingRow.AsTimedOutIfStale(Now, PlaybookRunLimits.StaleRunningAfter) is not null).Should().Be(stale);
    }

    [Fact(DisplayName = "3178 MCP Binding: another caller's stale Binding run is still not found")]
    public async Task McpStatus_AnotherCallersStaleBindingRun_IsNotFound()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var runId = world.SeedStoredCodedRun(
            PlaybookRunState.Running, "6f0c1a52-0000-4000-8000-0000000000ff", startedOn: world.Time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(5));

        (await world.Runs.ReadAsCallerAsync(world.CallerContext(), runId, CancellationToken.None)).Should().BeNull();
    }

}
