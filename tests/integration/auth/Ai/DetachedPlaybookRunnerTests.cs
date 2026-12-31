// AUTH — the detached caller run (spaarkeai-mcp-bff-api-r2 task 030; owner decision D-030-run-model; ADR-052 amendment 2026-11-26).
// KEEP path: auth (the run acts as the caller after the caller's request has answered: OBO, the caller's token, fail-closed).
//
// WHAT RUNS: the REAL DetachedPlaybookRunner and task 007's REAL authorization over PlaybookRunWorld's boundary substitutes (a scripted
// engine, the OBO factories, FakeTimeProvider, a test host lifetime). Each test names the amendment condition it proves.

using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Identity.Client;
using Moq;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Api.Ai;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

public sealed class DetachedPlaybookRunnerTests
{
    // ---- conditions 1, 4, 6: the detached context, the untouched request accessor, the authorized instances -------------------

    [Fact(DisplayName = "030 detach: the original request's IHttpContextAccessor still holds the request after the run detached, set and cleared its own")]
    public async Task Start_LeavesTheRequestsAccessorUnchanged()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var http = world.CallerContext();
        world.Accessor.HttpContext = http;

        var started = await world.Runs.StartAsCallerAsync(http, playbookId, [documentId], null, null, CancellationToken.None);
        started.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        world.Gate.SetResult();
        await world.RunFinished();

        // ReferenceEquals: FluentAssertions cannot format an HttpContext in a failure message.
        var held = world.Accessor.HttpContext;
        ReferenceEquals(held, http).Should().BeTrue(
            $"the detached flow's accessor write and its clear-on-exit never reach the request's own holder (#3224); it holds {(held is null ? "null" : "another context")}");
        ReferenceEquals(world.Calls.Single().AccessorDuringRun, world.Calls.Single().Context).Should().BeTrue(
            "inside the run the accessor is the detached context, not the request's");
    }

    [Fact(DisplayName = "030 detach: the engine runs on a new context carrying the caller's principal, bearer header and trace id, in a new scope")]
    public async Task Start_RunsOnADetachedContextActingAsTheCaller()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var http = world.CallerContext(traceId: "trace-detach-1");

        await world.Runs.StartAsCallerAsync(http, playbookId, [documentId], null, null, CancellationToken.None);

        var call = world.Calls.Single();
        ReferenceEquals(call.Context, http).Should().BeFalse("the run has its own context");
        ReferenceEquals(call.Context.RequestServices, http.RequestServices).Should().BeFalse("a new DI scope that outlives the request");
        ReferenceEquals(call.User, http.User).Should().BeTrue("the run acts as the caller's principal");
        call.Authorization.Should().Be(PlaybookRunWorld.Bearer);
        call.TraceIdentifier.Should().Be("trace-detach-1");
        call.Token.Should().NotBe(http.RequestAborted, "the run is not ended by the request ending");
    }

    [Fact(DisplayName = "030 authorized first: the run gets the exact documentIds and parameters instances 007 decided on, 007's RunUserId and StartedBy=Person")]
    public async Task Start_HandsTheRunTheAuthorizedInstances()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var documents = new[] { documentId };
        var parameters = new Dictionary<string, string> { ["timeWindowHours"] = "24" };

        await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, documents, RunArguments.FromStringMap(parameters), null, CancellationToken.None);

        var request = world.Calls.Single().Request;
        request.PlaybookId.Should().Be(playbookId);
        request.DocumentIds.Should().BeSameAs(documents);
        request.Parameters.Should().BeSameAs(parameters);
        request.RunUserId.Should().Be(world.Host.Probe.SystemUserId);
        request.StartedBy.Should().Be(PlaybookRunStartedBy.Person);
    }

    [Theory(DisplayName = "038 user context: the run request carries the caller's text as UserContext, or none; it never reaches a log (the helper logs outcomes and codes only)")]
    [InlineData("Focus on indemnity FOCUS-SECRET-038-runner")]
    [InlineData(null)]
    public async Task Start_HandsTheRunTheUserContext_AndLogsNoText(string? userContext)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();

        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, userContext, CancellationToken.None);
        started.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        world.Gate.SetResult();
        await world.RunFinished();

        world.Calls.Single().Request.UserContext.Should().Be(userContext);
        world.Logs.Entries.Should().NotBeEmpty().And.NotContain(e => e.Contains("FOCUS-SECRET-038-runner", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "030 authorized first: a 007 refusal (no document ids) refuses the start; no token is fetched and nothing runs")]
    public async Task Start_RefusedByTask007_StartsNothing()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, _) = world.AllowedRun();

        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [], null, null, CancellationToken.None);

        started.Outcome.Should().Be(PlaybookRunStartOutcome.Refused);
        started.Authorization.Should().BeSameAs(PlaybookRunAuthorization.DocumentIdsRequired);
        world.VerifyNothingStarted();
        world.Graph.Verify(g => g.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    // ---- task 037a (D-037-engine): the caller's analysis, created before the run -------------------------------------------------

    [Fact(DisplayName = "037a: the start creates the caller's analysis on the FIRST document, before the run; the run gets its id and its records are linked to it")]
    public async Task Start_CreatesTheCallersAnalysisFirst_AndHandsTheRunItsId()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        world.Host.NodesOf(playbookId, ExecutorType.AiCompletion);  // #5051: only a playbook that reads no document takes several
        var documents = new[] { documentId, world.Host.ReadableDocument() };
        var http = world.CallerContext();
        var runsBeforeCreate = -1;
        world.Analyses
            .Setup(a => a.StartAsCallerAsync(It.IsAny<HttpContext?>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback(() => runsBeforeCreate = world.Calls.Count)
            .ReturnsAsync(AnalysisStartResult.Created(PlaybookRunWorld.AnalysisId, 0));

        var started = await world.Runs.StartAsCallerAsync(http, playbookId, documents, null, null, CancellationToken.None);

        started.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        started.Analysis!.AnalysisId.Should().Be(PlaybookRunWorld.AnalysisId);
        runsBeforeCreate.Should().Be(0, "the analysis is created before the run starts");
        world.Analyses.Verify(a => a.StartAsCallerAsync(
            http, DetachedPlaybookRunner.AnalysisNameOf(world.Time.GetUtcNow()), documentId, playbookId, It.IsAny<CancellationToken>()), Times.Once());
        var call = world.Calls.Single();
        call.Request.AnalysisId.Should().Be(PlaybookRunWorld.AnalysisId, "the id comes from the create, and only from it");
        call.LinkedAnalysis.Should().Be(PlaybookRunWorld.AnalysisId, "the run's scope writes its records regarding the analysis");
    }

    [Theory(DisplayName = "037a refusal: a refused or failed analysis create starts nothing and answers AnalysisRefused with the create's outcome")]
    [InlineData(AnalysisStartOutcome.Refused, "insufficient_rights", 403)]
    [InlineData(AnalysisStartOutcome.Refused, "record_owner.unresolved", 409)]
    [InlineData(AnalysisStartOutcome.Failed, AnalysisStartReasonCodes.CreateFailed, 500)]
    public async Task Start_AnalysisCreateRefused_StartsNothing(AnalysisStartOutcome outcome, string reasonCode, int status)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var refused = AnalysisStartResult.Failure(outcome, reasonCode, status, null);
        world.Analyses
            .Setup(a => a.StartAsCallerAsync(It.IsAny<HttpContext?>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(refused);

        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);

        started.Outcome.Should().Be(PlaybookRunStartOutcome.AnalysisRefused);
        started.Run.Should().BeNull();
        started.Analysis.Should().BeSameAs(refused);
        world.VerifyNothingStarted();

        // The caller's per-run reservation is released: a later start is not counted against a run that never began.
        world.Analyses
            .Setup(a => a.StartAsCallerAsync(It.IsAny<HttpContext?>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AnalysisStartResult.Created(PlaybookRunWorld.AnalysisId, 0));
        for (var i = 0; i < PlaybookRunLimits.MaxConcurrentRunsPerCaller; i++)
        {
            (await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None))
                .Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        }
    }

    [Fact(DisplayName = "037 review K-1: with AI off (the null engine) the start answers Unavailable BEFORE the create, so no empty analysis is left")]
    public async Task Start_AiDisabled_IsUnavailable_AndCreatesNoAnalysis()
    {
        await using var world = await PlaybookRunWorld.StartAsync(aiDisabled: true);
        var (playbookId, documentId) = world.AllowedRun();

        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);

        started.Outcome.Should().Be(PlaybookRunStartOutcome.Unavailable);
        started.Run.Should().BeNull();
        world.Analyses.Verify(
            a => a.StartAsCallerAsync(It.IsAny<HttpContext?>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never(), "no analysis is created for a run that cannot start");
    }

    [Fact(DisplayName = "037a order: a 007 refusal or a failed pre-warm creates no analysis")]
    public async Task Start_RefusedBeforeTheCreate_CreatesNoAnalysis()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();

        (await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [], null, null, CancellationToken.None))
            .Outcome.Should().Be(PlaybookRunStartOutcome.Refused);

        world.DataverseUser.Setup(d => d.GetAsync("WhoAmI", It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataverseUserResponse.Fail(401, DataverseUserClientErrorCodes.OboExchangeFailed, "refused"));
        (await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None))
            .Outcome.Should().Be(PlaybookRunStartOutcome.AuthUnavailable);

        world.Analyses.Verify(
            a => a.StartAsCallerAsync(It.IsAny<HttpContext?>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never());
        world.VerifyNothingStarted();
    }

    // ---- condition 5: bounded --------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "030 bounded: an engine that never accepts the run within the 5 s budget is NotAccepted, and its run is cancelled")]
    public async Task Start_EngineNeverAccepts_IsNotAccepted_AndTheRunIsStopped()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Wait until the engine listens on its token before the clock passes the budget: otherwise the stop can land before the detached
        // run reaches the engine, and "its run is cancelled" is never observed (a cold-run flake, 037d review K1).
        var engineListening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Script = NeverAcceptsOnceListening(cancelled, engineListening);

        var start = world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        await engineListening.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await world.Time.TimerArmed(PlaybookRunLimits.AcceptBudget);
        start.IsCompleted.Should().BeFalse("the start waits out the accept budget on the fake clock");
        world.Time.Advance(PlaybookRunLimits.AcceptBudget);

        (await start.WaitAsync(TimeSpan.FromSeconds(15))).Outcome.Should().Be(PlaybookRunStartOutcome.NotAccepted);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await world.RunFinished();
    }

    [Theory(DisplayName = "030 bounded: the 50-minute cap ends the run as failed with playbook.run-time-limit (engine throws, or ends with RunCancelled)")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_ReachingTheCap_FailsWithTimeLimit(bool engineEndsWithEvent)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        world.Script = PlaybookRunWorld.RunsUntilCancelled(engineEndsWithEvent);

        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        started.Run!.Phase.Should().Be(PlaybookRunPhase.Running);

        world.Time.Advance(PlaybookRunLimits.MaxRunDuration - TimeSpan.FromSeconds(1));
        (await world.Runs.ReadAsCallerAsync(world.CallerContext(), started.Run.RunId, CancellationToken.None))!.Phase
            .Should().Be(PlaybookRunPhase.Running, "the cap has not been reached yet");

        world.Time.Advance(TimeSpan.FromSeconds(1));
        var ended = await world.ReadFinishedAsync(started.Run.RunId);

        ended.Phase.Should().Be(PlaybookRunPhase.Failed);
        ended.ReasonCode.Should().Be(PlaybookRunReasonCodes.TimeLimit);
        world.Calls.Single().Token.IsCancellationRequested.Should().BeTrue();
    }

    [Theory(DisplayName = "030 bounded: ApplicationStopping ends the run as cancelled with playbook.run-host-stopping")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_HostStopping_IsCancelled(bool engineEndsWithEvent)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        world.Script = PlaybookRunWorld.RunsUntilCancelled(engineEndsWithEvent);

        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        world.Lifetime.StopApplication();
        var ended = await world.ReadFinishedAsync(started.Run!.RunId);

        ended.Phase.Should().Be(PlaybookRunPhase.Cancelled);
        ended.ReasonCode.Should().Be(PlaybookRunReasonCodes.HostStopping);
    }

    [Fact(DisplayName = "030 bounded: a caller may have 3 runs running at once; a 4th is refused (playbook.run-limit) before 007 or any token; once one finishes a new start is allowed")]
    public async Task Start_BeyondThePerCallerCap_IsRefused_UntilARunFinishes()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var gates = Enumerable.Range(0, 5).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var next = -1;
        world.Script = (request, ct) => PlaybookRunWorld.GatedRunOn(gates[Interlocked.Increment(ref next)], request, ct);

        var running = new List<Guid>();
        for (var i = 0; i < PlaybookRunLimits.MaxConcurrentRunsPerCaller; i++)
        {
            var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
            started.Outcome.Should().Be(PlaybookRunStartOutcome.Started, $"run {i + 1} of {PlaybookRunLimits.MaxConcurrentRunsPerCaller} is within the cap");
            running.Add(started.Run!.RunId);
        }

        world.Graph.Invocations.Clear();
        var refused = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);

        refused.Outcome.Should().Be(PlaybookRunStartOutcome.RunLimit);
        refused.Authorization.Should().BeNull("the cap is checked before 007's authorization");
        refused.Run.Should().BeNull();
        world.Calls.Should().HaveCount(PlaybookRunLimits.MaxConcurrentRunsPerCaller, "the refused start ran nothing");
        world.Graph.Verify(g => g.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()), Times.Never());

        var otherCaller = await world.Runs.StartAsCallerAsync(
            world.CallerContext(PlaybookRunWorld.OtherOid), playbookId, [documentId], null, null, CancellationToken.None);
        otherCaller.Outcome.Should().NotBe(PlaybookRunStartOutcome.RunLimit, "the cap is per caller, not per instance");

        gates[0].SetResult();
        await world.RunFinished();
        (await world.Runs.ReadAsCallerAsync(world.CallerContext(), running[0], CancellationToken.None))!.Phase
            .Should().Be(PlaybookRunPhase.Completed);

        var afterOneFinished = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        afterOneFinished.Outcome.Should().Be(PlaybookRunStartOutcome.Started, "a finished run frees its place");
    }

    [Fact(DisplayName = "030 bounded: starts still in flight count towards the per-caller cap, so starts that arrive together cannot pass it; a released start frees its place")]
    public async Task Start_ConcurrentStartsInFlight_CountTowardsTheCap()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Script = PlaybookRunWorld.NeverAccepts(cancelled);

        // Three starts in flight: none accepted yet, so none is in the run table. Each holds a reservation.
        using var inFlight = new CancellationTokenSource();
        var starts = Enumerable.Range(0, PlaybookRunLimits.MaxConcurrentRunsPerCaller)
            .Select(_ => world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, inFlight.Token))
            .ToList();

        // Refused at once, before any await; without the reservation this start would pass the cap and wait out the accept budget
        // on the fake clock, so the bound below turns that regression into a failure instead of a hang.
        using var fourthWait = new CancellationTokenSource();
        var fourthStart = world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, fourthWait.Token);
        fourthStart.IsCompleted.Should().BeTrue("a start beyond the cap is refused before any await");
        var fourth = await fourthStart;
        fourth.Outcome.Should().Be(PlaybookRunStartOutcome.RunLimit, "the three starts in flight already hold the caller's places");

        // The caller goes away: the three starts end and release their reservations.
        inFlight.Cancel();
        foreach (var start in starts)
        {
            await FluentActions.Awaiting(() => start.WaitAsync(TimeSpan.FromSeconds(15))).Should().ThrowAsync<OperationCanceledException>();
        }

        using var again = new CancellationTokenSource();
        var afterRelease = world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, again.Token);
        if (afterRelease.IsCompleted)
        {
            (await afterRelease).Outcome.Should().NotBe(PlaybookRunStartOutcome.RunLimit, "released starts free their places");
        }

        again.Cancel();
        await FluentActions.Awaiting(() => afterRelease.WaitAsync(TimeSpan.FromSeconds(15))).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact(DisplayName = "030 bounded: the tool answers a start beyond the per-caller cap as isError playbook.run-limit, status 429, and keeps no retry key")]
    public async Task Tool_BeyondThePerCallerCap_Is429RunLimit()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        for (var i = 0; i < PlaybookRunLimits.MaxConcurrentRunsPerCaller; i++)
        {
            (await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None))
                .Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        }

        var refused = await world.RunToolAsync(world.CallerContext(), new { playbookId, documentIds = new[] { documentId }, idempotencyKey = "over-cap" });

        refused.IsError.Should().BeTrue();
        var body = refused.StructuredContent!.Value;
        body.GetProperty("reasonCode").GetString().Should().Be(PlaybookRunReasonCodes.RunLimit);
        body.GetProperty("status").GetInt32().Should().Be(StatusCodes.Status429TooManyRequests);
        ((ModelContextProtocol.Protocol.TextContentBlock)refused.Content.Single()).Text.Should().Contain("Wait for a run to finish");

        // The refusal kept no entry: once a run finishes, the same key starts a run.
        world.Gate.SetResult();
        await world.RunFinished(count: PlaybookRunLimits.MaxConcurrentRunsPerCaller);
        var retried = await world.RunToolAsync(world.CallerContext(), new { playbookId, documentIds = new[] { documentId }, idempotencyKey = "over-cap" });
        retried.IsError.Should().NotBe(true, retried.StructuredContent?.ToString());
    }

    public enum PrewarmFailure
    {
        GraphOboThrows,
        DataverseWhoAmIRefused,
        DataverseOboThrows,
    }

    [Theory(DisplayName = "030 bounded: a Graph or Dataverse OBO pre-warm failure refuses the start (AuthUnavailable); nothing runs")]
    [InlineData(PrewarmFailure.GraphOboThrows)]
    [InlineData(PrewarmFailure.DataverseWhoAmIRefused)]
    [InlineData(PrewarmFailure.DataverseOboThrows)]
    public async Task Start_PrewarmFails_IsAuthUnavailable(PrewarmFailure failure)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        switch (failure)
        {
            case PrewarmFailure.GraphOboThrows:
                world.Graph.Setup(g => g.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new MsalUiRequiredException("invalid_grant", "AADSTS50013 " + PlaybookRunWorld.TokenSecret));
                break;
            case PrewarmFailure.DataverseWhoAmIRefused:
                world.DataverseUser.Setup(d => d.GetAsync("WhoAmI", It.IsAny<CancellationToken>()))
                    .ReturnsAsync(DataverseUserResponse.Fail(401, DataverseUserClientErrorCodes.OboExchangeFailed, "refused"));
                break;
            default:
                world.DataverseUser.Setup(d => d.GetAsync("WhoAmI", It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new HttpRequestException("token " + PlaybookRunWorld.TokenSecret));
                break;
        }

        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);

        started.Outcome.Should().Be(PlaybookRunStartOutcome.AuthUnavailable);
        world.VerifyNothingStarted();
        world.VerifyNoAppOnlyRun();
        string.Join("\n", world.Logs.Entries).Should().NotContain(PlaybookRunWorld.TokenSecret);
    }

    [Theory(DisplayName = "030 fail closed: an authentication failure mid-run ends it failed (playbook.run-auth-expired); nothing is retried, never app-only")]
    [InlineData("ui-required")]
    [InlineData("expired-assertion")]
    public async Task Run_AuthFailureMidRun_FailsClosed(string kind)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        Exception failure = kind == "ui-required"
            ? new MsalUiRequiredException("invalid_grant", "AADSTS70043 " + PlaybookRunWorld.TokenSecret)
            : new InvalidOperationException("node failed", new MsalServiceException("invalid_request", "AADSTS500133: Assertion is not within its valid time range " + PlaybookRunWorld.TokenSecret));
        world.Script = world.ThrowsAfterStart(failure);

        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        world.Gate.SetResult();
        var ended = await world.ReadFinishedAsync(started.Run!.RunId);

        ended.Phase.Should().Be(PlaybookRunPhase.Failed);
        ended.ReasonCode.Should().Be(PlaybookRunReasonCodes.AuthExpired);
        world.Engine.Verify(e => e.ExecuteAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()), Times.Once());
        world.VerifyNoAppOnlyRun();
        string.Join("\n", world.Logs.Entries).Should().NotContain(PlaybookRunWorld.TokenSecret, "only the exception type is logged");
    }

    [Fact(DisplayName = "030 fail closed: the engine's own RunFailed ends the run failed with its code; nothing is retried")]
    public async Task Run_EngineReportsFailure_IsFailedWithTheEnginesCode()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        world.Script = (request, _) => new[]
        {
            PlaybookStreamEvent.RunStarted(Guid.Parse("00000000-0030-4030-8030-00000000f001"), request.PlaybookId, 1),
            PlaybookStreamEvent.BuildRunFailedEvent(Guid.Parse("00000000-0030-4030-8030-00000000f001"), request.PlaybookId, "trace"),
        }.ToAsyncEnumerable();

        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        var ended = await world.ReadFinishedAsync(started.Run!.RunId);

        ended.Phase.Should().Be(PlaybookRunPhase.Failed);
        ended.ReasonCode.Should().Be(PlaybookStreamEvent.RunFailedErrorCode);
        world.VerifyNoAppOnlyRun();
    }

    // ---- condition 3: memory only ----------------------------------------------------------------------------------------------

    // ---- task 037d (D-037-cleanup): a start that does not start deletes the empty analysis it created, as the caller ---------------

    private const string DeleteSecret = "DELETE-SECRET-037d";

    private static string AnalysisPath => $"sprk_analysises({PlaybookRunWorld.AnalysisId:D})";

    /// <summary>One cleanup delete as the caller's OBO client saw it: the path, whether its token was already cancelled, and whether the run was already stopped.</summary>
    private sealed record DeleteCall(string Path, CancellationToken Token, bool TokenCancelledAtCall, bool RunStoppedAtCall);

    private static List<DeleteCall> RecordDeletes(PlaybookRunWorld world, TaskCompletionSource? runCancelled)
    {
        var calls = new List<DeleteCall>();
        world.DataverseUser.Setup(d => d.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((string path, CancellationToken token) =>
                calls.Add(new DeleteCall(path, token, token.IsCancellationRequested, runCancelled?.Task.IsCompleted ?? false)))
            .ReturnsAsync(DataverseUserResponse.Ok(204, null));
        return calls;
    }

    /// <summary>A start whose engine never accepts, driven to the accept budget on the fake clock (the NotAccepted exit).</summary>
    private static async Task<PlaybookRunStartResult> StartUntilNotAcceptedAsync(PlaybookRunWorld world, TaskCompletionSource runCancelled)
    {
        var (playbookId, documentId) = world.AllowedRun();
        var engineListening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Script = NeverAcceptsOnceListening(runCancelled, engineListening);
        var start = world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        await engineListening.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await world.Time.TimerArmed(PlaybookRunLimits.AcceptBudget);
        world.Time.Advance(PlaybookRunLimits.AcceptBudget);
        return await start.WaitAsync(TimeSpan.FromSeconds(15));
    }

    /// <summary>
    /// As <see cref="PlaybookRunWorld.NeverAccepts"/>, and says when the engine is listening on its token (so a test that checks "the run was already
    /// stopped" is not racing the detached thread's start).
    /// </summary>
    private static Func<PlaybookRunRequest, CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>> NeverAcceptsOnceListening(
        TaskCompletionSource cancelled, TaskCompletionSource listening) =>
        (_, ct) => ListenAsync(cancelled, listening, ct);

    private static async IAsyncEnumerable<PlaybookStreamEvent> ListenAsync(
        TaskCompletionSource cancelled, TaskCompletionSource listening, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        // One registration both records the stop and releases the wait, so the wait cannot end (and dispose the registration) before the stop is recorded.
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (ct.Register(() =>
        {
            cancelled.TrySetResult();
            stopped.TrySetResult();
        }))
        {
            listening.TrySetResult();
            await stopped.Task;
        }

        yield break;
    }

    private static async IAsyncEnumerable<PlaybookStreamEvent> EndsWithoutEvents()
    {
        await Task.CompletedTask;
        yield break;
    }

    [Fact(DisplayName = "037d NotAccepted: the run is stopped, then the created analysis is deleted once as the caller, at exactly its own path; the outcome is unchanged")]
    public async Task Start_NotAccepted_DeletesTheCreatedAnalysis_AsTheCaller()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var runCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deletes = RecordDeletes(world, runCancelled);

        var result = await StartUntilNotAcceptedAsync(world, runCancelled);
        await world.RunFinished();

        result.Outcome.Should().Be(PlaybookRunStartOutcome.NotAccepted);
        var delete = deletes.Should().ContainSingle().Subject;
        delete.Path.Should().Be(AnalysisPath);
        delete.RunStoppedAtCall.Should().BeTrue("the run is abandoned BEFORE its analysis is deleted");
        delete.TokenCancelledAtCall.Should().BeFalse();
        world.Logs.Entries.Should().Contain(e =>
            e.Contains(DetachedPlaybookRunner.EmptyAnalysisDeletedOutcome, StringComparison.Ordinal)
            && e.Contains(PlaybookRunWorld.AnalysisId.ToString("D"), StringComparison.Ordinal)
            && e.Contains("trace-030", StringComparison.Ordinal));
        world.Graph.Verify(g => g.ForApp(), Times.Never(), "the cleanup is the caller's delegated delete, never an app-only one");
    }

    [Fact(DisplayName = "037d caller cancel: the analysis is deleted once on a token that is not the cancelled one, and the cancellation still propagates")]
    public async Task Start_CallerCancels_DeletesTheCreatedAnalysis_AndStillThrows()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var runCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engineListening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Script = NeverAcceptsOnceListening(runCancelled, engineListening);
        var deletes = RecordDeletes(world, runCancelled);
        using var caller = new CancellationTokenSource();

        var start = world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, caller.Token);
        await engineListening.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await world.Time.TimerArmed(PlaybookRunLimits.AcceptBudget);
        await caller.CancelAsync();

        await FluentActions.Awaiting(() => start.WaitAsync(TimeSpan.FromSeconds(15))).Should().ThrowAsync<OperationCanceledException>();
        await world.RunFinished();
        var delete = deletes.Should().ContainSingle().Subject;
        delete.Path.Should().Be(AnalysisPath);
        delete.TokenCancelledAtCall.Should().BeFalse("the delete must not run on the caller's cancelled token");
        delete.Token.Should().NotBe(caller.Token);
        delete.Token.CanBeCanceled.Should().BeTrue("and it is bounded, never CancellationToken.None");
        delete.RunStoppedAtCall.Should().BeTrue();
    }

    [Fact(DisplayName = "037d Unavailable: a run that ended before the engine named it deletes the created analysis once")]
    public async Task Start_RunEndsUnnamed_IsUnavailable_AndDeletesTheCreatedAnalysis()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        world.Script = (_, _) => EndsWithoutEvents();
        var deletes = RecordDeletes(world, null);

        var result = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);

        result.Outcome.Should().Be(PlaybookRunStartOutcome.Unavailable);
        deletes.Should().ContainSingle().Which.Path.Should().Be(AnalysisPath);
    }

    [Fact(DisplayName = "037d Started: the analysis is the run's results holder and is NEVER deleted")]
    public async Task Start_Started_NeverDeletesTheAnalysis()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var deletes = RecordDeletes(world, null);

        var result = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        world.Gate.SetResult();
        await world.RunFinished();

        result.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        deletes.Should().BeEmpty();
        world.DataverseUser.Verify(d => d.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact(DisplayName = "037d no analysis, no delete: a refused create and AI switched off (answered before the create) never call DeleteAsync")]
    public async Task Start_NoAnalysisCreated_NeverDeletes()
    {
        await using var refused = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = refused.AllowedRun();
        refused.Analyses
            .Setup(a => a.StartAsCallerAsync(It.IsAny<HttpContext?>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AnalysisStartResult.Failure(AnalysisStartOutcome.Refused, "insufficient_rights", 403, null));
        (await refused.Runs.StartAsCallerAsync(refused.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None))
            .Outcome.Should().Be(PlaybookRunStartOutcome.AnalysisRefused);
        refused.DataverseUser.Verify(d => d.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());

        await using var aiOff = await PlaybookRunWorld.StartAsync(aiDisabled: true);
        var (offPlaybook, offDocument) = aiOff.AllowedRun();
        (await aiOff.Runs.StartAsCallerAsync(aiOff.CallerContext(), offPlaybook, [offDocument], null, null, CancellationToken.None))
            .Outcome.Should().Be(PlaybookRunStartOutcome.Unavailable);
        aiOff.DataverseUser.Verify(d => d.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Theory(DisplayName = "037d failed delete: the start's outcome is unchanged; the warning carries the outcome code, analysis id, correlation id and the error code or type, and no message text")]
    [InlineData("refused")]
    [InlineData("throws")]
    [InlineData("noResponse")]
    public async Task Start_CleanupDeleteFails_DoesNotChangeTheAnswer_AndLogsNoMessage(string failure)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var delete = world.DataverseUser.Setup(d => d.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()));
        switch (failure)
        {
            case "refused":
                delete.ReturnsAsync(DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, DeleteSecret));
                break;
            case "throws":
                delete.ThrowsAsync(new InvalidOperationException(DeleteSecret));
                break;
            default:
                delete.ReturnsAsync((DataverseUserResponse)null!);
                break;
        }

        var result = await StartUntilNotAcceptedAsync(world, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        await world.RunFinished();

        result.Outcome.Should().Be(PlaybookRunStartOutcome.NotAccepted, "a failed cleanup never changes the tool's answer");
        var warning = world.Logs.Entries.Should().ContainSingle(e => e.Contains(DetachedPlaybookRunner.EmptyAnalysisDeleteFailedOutcome, StringComparison.Ordinal)).Subject;
        warning.Should().StartWith("Warning ")
            .And.Contain(PlaybookRunWorld.AnalysisId.ToString("D")).And.Contain("trace-030")
            .And.Contain(failure switch
            {
                "refused" => DataverseUserClientErrorCodes.AccessDenied,
                "throws" => nameof(InvalidOperationException),
                _ => "NoResponse",
            });
        world.Logs.Entries.Should().NotContain(e => e.Contains(DeleteSecret, StringComparison.Ordinal), "no message text and no exception object reach a log (ADR-015)");
        world.Logs.Entries.Should().NotContain(e => e.Contains(DetachedPlaybookRunner.EmptyAnalysisDeletedOutcome, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "037d bounded: a cleanup delete that never answers is cut off after its own budget, logged as failed, and the answer is unchanged")]
    public async Task Start_CleanupDeleteHangs_IsCutOffByItsOwnBudget()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        world.DataverseUser.Setup(d => d.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string _, CancellationToken ct) =>
                new TaskCompletionSource<DataverseUserResponse>(TaskCreationOptions.RunContinuationsAsynchronously).Task.WaitAsync(ct));
        var (playbookId, documentId) = world.AllowedRun();
        world.Script = PlaybookRunWorld.NeverAccepts(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        var start = world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        await world.Time.TimerArmed(PlaybookRunLimits.AcceptBudget);
        world.Time.Advance(PlaybookRunLimits.AcceptBudget);
        await world.Time.TimerArmed(DetachedPlaybookRunner.EmptyAnalysisDeleteBudget);
        start.IsCompleted.Should().BeFalse("the start waits for its cleanup, within the budget");
        world.Time.Advance(DetachedPlaybookRunner.EmptyAnalysisDeleteBudget);

        (await start.WaitAsync(TimeSpan.FromSeconds(15))).Outcome.Should().Be(PlaybookRunStartOutcome.NotAccepted);
        world.Logs.Entries.Should().ContainSingle(e =>
            e.Contains(DetachedPlaybookRunner.EmptyAnalysisDeleteFailedOutcome, StringComparison.Ordinal)
            && e.Contains("CanceledException", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "030 memory only: the caller's token appears in no log line, cache entry, run view or tool result, across a run and a failed run")]
    public async Task Token_NeverLeavesMemory()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var http = world.CallerContext();

        var first = await world.RunToolAsync(http, new { playbookId, documentIds = new[] { documentId }, idempotencyKey = "k-1" });
        world.Gate.SetResult();
        await world.RunFinished();
        var runId = Guid.Parse(first.StructuredContent!.Value.GetProperty("runId").GetString()!);
        var status = await world.GetToolAsync(http, runId);
        var view = await world.Runs.ReadAsCallerAsync(http, runId, CancellationToken.None);

        world.Script = world.ThrowsAfterStart(new MsalUiRequiredException("invalid_grant", "expired " + PlaybookRunWorld.Bearer));
        var second = await world.RunToolAsync(http, new { playbookId, documentIds = new[] { documentId }, idempotencyKey = "k-2" });
        await world.RunFinished(count: 2);
        var secondStatus = await world.GetToolAsync(http, Guid.Parse(second.StructuredContent!.Value.GetProperty("runId").GetString()!));

        var everything = string.Join("\n", world.Logs.Entries.Concat(world.Cache.Writes).Concat(new[]
        {
            Serialize(first), Serialize(status), Serialize(second), Serialize(secondStatus), System.Text.Json.JsonSerializer.Serialize(view),
        }));
        world.Logs.Entries.Should().Contain(e => e.Contains("Detached playbook run finished", StringComparison.Ordinal), "the capture saw the run's logs");
        world.Cache.Writes.Should().NotBeEmpty("the capture saw the retry-key writes");
        everything.Should().NotContain(PlaybookRunWorld.TokenSecret);
    }

    [Fact(DisplayName = "030 IsAuthenticationFailure: MSAL UI-required, a claims challenge, invalid_grant and AADSTS500133 anywhere in the chain; nothing else")]
    public void IsAuthenticationFailure_Classifies()
    {
        DetachedPlaybookRunner.IsAuthenticationFailure(new MsalUiRequiredException("invalid_grant", "x")).Should().BeTrue();
        DetachedPlaybookRunner.IsAuthenticationFailure(new AggregateException(new MsalServiceException("invalid_grant", "x"))).Should().BeTrue();
        DetachedPlaybookRunner.IsAuthenticationFailure(new MsalServiceException("invalid_request", "AADSTS500133: expired")).Should().BeTrue();
        DetachedPlaybookRunner.IsAuthenticationFailure(new MsalServiceException("temporarily_unavailable", "busy")).Should().BeFalse();
        DetachedPlaybookRunner.IsAuthenticationFailure(new HttpRequestException("500")).Should().BeFalse();
    }

    [Fact(DisplayName = "032 review IsAuthenticationFailure: the caller client's failed exchange (DataverseCallerTokenException) when only the caller can clear it, anywhere in the chain; not the server's own fault")]
    public void IsAuthenticationFailure_RecognisesTheCallerClientsFailedExchange()
    {
        var expired = DataverseUserResponse.Fail(0, DataverseUserClientErrorCodes.OboExchangeFailed, "x") with { IsCallerFixable = true };
        var policy = DataverseUserResponse.Fail(0, DataverseUserClientErrorCodes.OboExchangeFailed, "x") with { IsRefusedByPolicy = true };
        var server = DataverseUserResponse.Fail(0, DataverseUserClientErrorCodes.OboExchangeFailed, "x");

        DetachedPlaybookRunner.IsAuthenticationFailure(new DataverseCallerTokenException("a.b: x", expired)).Should().BeTrue();
        DetachedPlaybookRunner.IsAuthenticationFailure(new DataverseCallerTokenException("a.b: x", policy)).Should().BeTrue();
        DetachedPlaybookRunner.IsAuthenticationFailure(
            new InvalidOperationException("save failed", new DataverseCallerTokenException("a.b: x", expired))).Should().BeTrue();
        DetachedPlaybookRunner.IsAuthenticationFailure(new DataverseCallerTokenException("a.b: x", server)).Should().BeFalse();
    }

    [Fact(DisplayName = "032 review SafeFailureCodeOf: only a leading 'area.code:' token, never the text after it")]
    public void SafeFailureCodeOf_ReturnsTheLeadingCodeOnly()
    {
        DetachedPlaybookRunner.SafeFailureCodeOf(new InvalidOperationException("matter-summary.narrate-action-missing: the Action X is not in the catalog."))
            .Should().Be("matter-summary.narrate-action-missing");
        DetachedPlaybookRunner.SafeFailureCodeOf(new InvalidOperationException("Jane Smith: matter-summary.output-invalid")).Should().BeNull();
        DetachedPlaybookRunner.SafeFailureCodeOf(new InvalidOperationException("Matter.Summary: upper case is not a code")).Should().BeNull();
        DetachedPlaybookRunner.SafeFailureCodeOf(new InvalidOperationException("no code here")).Should().BeNull();
    }

    private static string Serialize(ModelContextProtocol.Protocol.CallToolResult result) =>
        System.Text.Json.JsonSerializer.Serialize(result, ModelContextProtocol.McpJsonUtilities.DefaultOptions);

    // ---- task 013 (FR-04, #3658): the starter's cancel, from any instance -------------------------------------------------------------

    /// <summary>A three-step run's moments: step Two is held in flight until <see cref="StepTwoGate"/> opens; <see cref="Started"/> lists the steps begun.</summary>
    private sealed class SteppedRun
    {
        public TaskCompletionSource StepTwoInFlight { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource StepTwoGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public System.Collections.Concurrent.ConcurrentQueue<string> Started { get; } = new();
    }

    /// <summary>
    /// The engine's step loop as PlaybookOrchestrationService.ExecuteNodeBasedModeAsync runs it for a person run: before each step it reads the
    /// shared stop through the run's own context (the SAME helper the engine calls), and on a stop ends the stream with RunCancelled.
    /// Run id <paramref name="runId"/>, so a second instance can find the run's durable status.
    /// </summary>
    private static Func<PlaybookRunRequest, CancellationToken, IAsyncEnumerable<PlaybookStreamEvent>> SteppedRunReadingTheStop(
        PlaybookRunWorld world, SteppedRun steps, Guid runId) =>
        (request, ct) => SteppedRunAsync(world, steps, runId, request, ct);

    private static async IAsyncEnumerable<PlaybookStreamEvent> SteppedRunAsync(
        PlaybookRunWorld world, SteppedRun steps, Guid runId, PlaybookRunRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return PlaybookStreamEvent.RunStarted(runId, request.PlaybookId, 3);
        var runContext = world.Calls.Single(c => ReferenceEquals(c.Request, request)).Context;
        foreach (var step in new[] { "One", "Two", "Three" })
        {
            if (await PlaybookRunRecordStore.IsCancelRequestedAsync(runContext, runId, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance))
            {
                yield return PlaybookStreamEvent.RunCancelled(runId, request.PlaybookId);
                yield break;
            }

            steps.Started.Enqueue(step);
            if (step == "Two")
            {
                steps.StepTwoInFlight.TrySetResult();
                await steps.StepTwoGate.Task.WaitAsync(ct);
            }

            yield return PlaybookStreamEvent.NodeCompleted(runId, request.PlaybookId, Guid.NewGuid(), step, null!);
        }

        yield return PlaybookStreamEvent.RunCompleted(runId, request.PlaybookId, new PlaybookRunMetrics { TotalNodes = 3, CompletedNodes = 3 });
    }

    /// <summary>A second BFF instance: its own run table, the same shared cache and durable run status as <paramref name="world"/>'s.</summary>
    private static IPlaybookRunAi SecondInstance(PlaybookRunWorld world)
    {
        var services = world.CallerContext().RequestServices;
        return new DetachedPlaybookRunner(
            services.GetRequiredService<IServiceScopeFactory>(),
            world.Lifetime,
            world.Time,
            world.Analyses.Object,
            services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<DetachedPlaybookRunner>>());
    }

    /// <summary>The run's durable status as another instance's status read sees it (the engine reads the sprk_playbookrun row).</summary>
    private static void StoreRunning(PlaybookRunWorld world, Guid runId, Guid playbookId, string startedByOid) =>
        world.StoredRuns[runId] = new PlaybookRunStatus
        {
            RunId = runId,
            PlaybookId = playbookId,
            State = PlaybookRunState.Running,
            StartedAt = world.Time.GetUtcNow(),
            StartedByOid = startedByOid,
        };

    private static string[] CancelWrites(PlaybookRunWorld world) =>
        world.Cache.Writes.Where(w => w.Contains(":" + PlaybookRunRecordStore.CancelRequestResource + ":", StringComparison.Ordinal)).ToArray();

    [Fact(DisplayName = "013 cancel: a run started on instance A and cancelled by its starter on instance B stops before the next step; the step in flight finishes but no further step starts; the run ends Cancelled (playbook.run-cancelled)")]
    public async Task Cancel_FromAnotherInstance_StopsBeforeTheNextStep()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var runId = Guid.Parse("00000000-0013-4013-8013-00000000c001");
        var steps = new SteppedRun();
        world.Script = SteppedRunReadingTheStop(world, steps, runId);

        var started = await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        started.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        await steps.StepTwoInFlight.Task.WaitAsync(TimeSpan.FromSeconds(15));
        StoreRunning(world, runId, playbookId, PlaybookRunWorld.CallerOid);

        var cancel = await SecondInstance(world).CancelAsCallerAsync(world.CallerContext(), runId, CancellationToken.None);

        cancel.Should().NotBeNull();
        cancel!.Cancelled.Should().BeTrue();
        cancel.Run.Phase.Should().Be(PlaybookRunPhase.Running);
        world.Calls.Single().Token.IsCancellationRequested.Should().BeFalse("the step in flight is not aborted: its AI call finishes (FR-04)");
        CancelWrites(world).Should().ContainSingle()
            .Which.Should().Be($"{PlaybookAuthzTestAuthHandler.TenantId}:{PlaybookRunRecordStore.CancelRequestResource}:{runId:D} 1", "the stop carries the run id and nothing else");

        steps.StepTwoGate.SetResult();
        var ended = await world.ReadFinishedAsync(runId);

        ended.Phase.Should().Be(PlaybookRunPhase.Cancelled);
        ended.ReasonCode.Should().Be(PlaybookRunReasonCodes.Cancelled);
        ended.FailureCategory.Should().BeNull("a caller's cancel is not a failure");
        steps.Started.Should().Equal(["One", "Two"], "no step starts after the cancel");
        world.Logs.Entries.Should().Contain(e => e.Contains(DetachedPlaybookRunner.CancelRequestedOutcome, StringComparison.Ordinal));
        string.Join("\n", world.Logs.Entries).Should().NotContain(PlaybookRunWorld.TokenSecret);
    }

    [Fact(DisplayName = "013 cancel: a run spaarke_run_playbook started (detached) is cancelled through CancelAsCallerAsync by the same user on ANOTHER HttpContext and principal instance; it stops before the next step and ends Cancelled (playbook.run-cancelled)")]
    public async Task Cancel_ARunStartedByTheMcpTool_FromAnotherContextOfTheSameUser_StopsBeforeTheNextStep()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var runId = Guid.Parse("00000000-0013-4013-8013-00000000c004");
        var steps = new SteppedRun();
        world.Script = SteppedRunReadingTheStop(world, steps, runId);

        var startContext = world.CallerContext(traceId: "trace-013-mcp-start");
        var started = await world.RunToolAsync(startContext, new { playbookId, documentIds = new[] { documentId }, idempotencyKey = "cancel-013" });
        started.IsError.Should().NotBe(true, started.StructuredContent?.ToString());
        await steps.StepTwoInFlight.Task.WaitAsync(TimeSpan.FromSeconds(15));

        var cancelContext = world.CallerContext(traceId: "trace-013-rest-cancel");
        ReferenceEquals(cancelContext, startContext).Should().BeFalse();
        ReferenceEquals(cancelContext.User, startContext.User).Should().BeFalse("a different principal instance for the same oid and tid");
        var cancel = await world.Runs.CancelAsCallerAsync(cancelContext, runId, CancellationToken.None);
        cancel!.Cancelled.Should().BeTrue();

        steps.StepTwoGate.SetResult();
        var ended = await world.ReadFinishedAsync(runId);
        ended.Phase.Should().Be(PlaybookRunPhase.Cancelled);
        ended.ReasonCode.Should().Be(PlaybookRunReasonCodes.Cancelled);
        steps.Started.Should().Equal(["One", "Two"]);
    }

    /// <summary>The caller's principal as a token with an oid and NO tenant claim would give it.</summary>
    private static System.Security.Claims.ClaimsPrincipal WithoutTenant(string oid) =>
        new(new System.Security.Claims.ClaimsIdentity(new[] { new System.Security.Claims.Claim("oid", oid) }, "Test"));

    [Fact(DisplayName = "013 cancel edge: a run this instance holds whose principal has NO tid cannot read a stop, so a cancel by its starter (who has a tid) is a fault (playbook_run_cancel_unavailable), not Cancelled=true; nothing is recorded and the run completes")]
    public async Task Cancel_ALocalRunWithNoTenant_IsAFault_NotCancelled()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var runId = Guid.Parse("00000000-0013-4013-8013-00000000c005");
        var steps = new SteppedRun();
        world.Script = SteppedRunReadingTheStop(world, steps, runId);

        var started = await world.Runs.StartAsCallerAsync(
            world.CallerContext(principal: WithoutTenant(PlaybookRunWorld.CallerOid)), playbookId, [documentId], null, null, CancellationToken.None);
        started.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        await steps.StepTwoInFlight.Task.WaitAsync(TimeSpan.FromSeconds(15));

        var act = () => world.Runs.CancelAsCallerAsync(world.CallerContext(), runId, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().StartWith(DetachedPlaybookRunner.CancelUnavailableOutcome);
        CancelWrites(world).Should().BeEmpty();
        steps.StepTwoGate.SetResult();
        (await world.ReadFinishedAsync(runId)).Phase.Should().Be(PlaybookRunPhase.Completed);
    }

    [Fact(DisplayName = "013 cancel KNOWN LIMIT (pinned): a run with NO tid held by ANOTHER instance is read from its durable status, which carries no tenant; the cancel answers Cancelled=true but the run cannot read the stop and completes")]
    public async Task Cancel_ARemoteRunWithNoTenant_IsAKnownLimit()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var runId = Guid.Parse("00000000-0013-4013-8013-00000000c006");
        var steps = new SteppedRun();
        world.Script = SteppedRunReadingTheStop(world, steps, runId);

        await world.Runs.StartAsCallerAsync(
            world.CallerContext(principal: WithoutTenant(PlaybookRunWorld.CallerOid)), playbookId, [documentId], null, null, CancellationToken.None);
        await steps.StepTwoInFlight.Task.WaitAsync(TimeSpan.FromSeconds(15));
        StoreRunning(world, runId, playbookId, PlaybookRunWorld.CallerOid);

        var cancel = await SecondInstance(world).CancelAsCallerAsync(world.CallerContext(), runId, CancellationToken.None);

        cancel!.Cancelled.Should().BeTrue("instance B cannot know the run's tenant (task 013 notes, Known limits)");
        steps.StepTwoGate.SetResult();
        (await world.ReadFinishedAsync(runId)).Phase.Should().Be(PlaybookRunPhase.Completed, "the run reads under its own (absent) tenant");
    }

    [Fact(DisplayName = "013 cancel ADR-008: a caller who did not start the run gets not-found from the facade on either instance; nothing is recorded and the run completes")]
    public async Task Cancel_ByANonStarter_IsNotFound_AndTheRunContinues()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var runId = Guid.Parse("00000000-0013-4013-8013-00000000c002");
        var steps = new SteppedRun();
        world.Script = SteppedRunReadingTheStop(world, steps, runId);

        await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None);
        await steps.StepTwoInFlight.Task.WaitAsync(TimeSpan.FromSeconds(15));
        StoreRunning(world, runId, playbookId, PlaybookRunWorld.CallerOid);

        (await world.Runs.CancelAsCallerAsync(world.CallerContext(PlaybookRunWorld.OtherOid), runId, CancellationToken.None))
            .Should().BeNull("instance A holds the run, and it is another caller's");
        (await SecondInstance(world).CancelAsCallerAsync(world.CallerContext(PlaybookRunWorld.OtherOid), runId, CancellationToken.None))
            .Should().BeNull("instance B reads the durable status, and it is another caller's");
        CancelWrites(world).Should().BeEmpty();

        steps.StepTwoGate.SetResult();
        var ended = await world.ReadFinishedAsync(runId);
        ended.Phase.Should().Be(PlaybookRunPhase.Completed);
        steps.Started.Should().Equal(["One", "Two", "Three"]);
    }

    [Theory(DisplayName = "013 cancel: a completed, failed or cancelled run answers Cancelled=false with its phase; nothing is recorded")]
    [InlineData(PlaybookRunState.Completed, PlaybookRunPhase.Completed)]
    [InlineData(PlaybookRunState.Failed, PlaybookRunPhase.Failed)]
    [InlineData(PlaybookRunState.Cancelled, PlaybookRunPhase.Cancelled)]
    public async Task Cancel_AFinishedRun_IsNotCancelled(PlaybookRunState state, PlaybookRunPhase phase)
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var runId = world.SeedStoredRun(playbookId, state, PlaybookRunWorld.CallerOid, null, documentId);

        var cancel = await world.Runs.CancelAsCallerAsync(world.CallerContext(), runId, CancellationToken.None);

        cancel.Should().NotBeNull();
        cancel!.Cancelled.Should().BeFalse();
        cancel.Run.Phase.Should().Be(phase);
        CancelWrites(world).Should().BeEmpty("a finished run is left as it is");
        world.Logs.Entries.Should().Contain(e => e.Contains(DetachedPlaybookRunner.CancelNotRunningOutcome, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "013 cancel: an unknown run id, or a caller with no oid, is not-found; nothing is recorded")]
    public async Task Cancel_AnUnknownRun_IsNotFound()
    {
        await using var world = await PlaybookRunWorld.StartAsync();

        (await world.Runs.CancelAsCallerAsync(world.CallerContext(), Guid.NewGuid(), CancellationToken.None)).Should().BeNull();
        (await world.Runs.CancelAsCallerAsync(world.CallerContext(), Guid.Empty, CancellationToken.None)).Should().BeNull();
        (await world.Runs.CancelAsCallerAsync(
            world.CallerContext(principal: new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity())), Guid.NewGuid(), CancellationToken.None))
            .Should().BeNull();
        CancelWrites(world).Should().BeEmpty();
    }

    [Fact(DisplayName = "013 cancel: once the cancelled run has ended, the caller's running-run count is one lower, so a start refused at the cap is allowed")]
    public async Task Cancel_FreesThePlaceUnderTheCap()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var runId = Guid.Parse("00000000-0013-4013-8013-00000000c003");
        var steps = new SteppedRun();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var next = -1;
        world.Script = (request, ct) => Interlocked.Increment(ref next) == 0
            ? SteppedRunReadingTheStop(world, steps, runId)(request, ct)
            : PlaybookRunWorld.GatedRunOn(held, request, ct);

        for (var i = 0; i < PlaybookRunLimits.MaxConcurrentRunsPerCaller; i++)
        {
            (await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None))
                .Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        }

        (await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None))
            .Outcome.Should().Be(PlaybookRunStartOutcome.RunLimit);

        await steps.StepTwoInFlight.Task.WaitAsync(TimeSpan.FromSeconds(15));
        (await world.Runs.CancelAsCallerAsync(world.CallerContext(), runId, CancellationToken.None))!.Cancelled.Should().BeTrue();
        steps.StepTwoGate.SetResult();
        (await world.ReadFinishedAsync(runId)).Phase.Should().Be(PlaybookRunPhase.Cancelled);

        (await world.Runs.StartAsCallerAsync(world.CallerContext(), playbookId, [documentId], null, null, CancellationToken.None))
            .Outcome.Should().Be(PlaybookRunStartOutcome.Started, "the cancelled run no longer counts as running");
        held.SetResult();
    }

    [Fact(DisplayName = "013 cancel: with no tenant cache the stop cannot be recorded, so the cancel fails loudly (not a silent success)")]
    public async Task Cancel_WithNowhereToRecordTheStop_Throws()
    {
        await using var world = await PlaybookRunWorld.StartAsync();
        var (playbookId, documentId) = world.AllowedRun();
        var runId = world.SeedStoredRun(playbookId, PlaybookRunState.Running, PlaybookRunWorld.CallerOid, null, documentId);
        var http = world.CallerContext();
        http.RequestServices = new ServiceCollection()
            .AddSingleton(world.Engine.Object)
            .BuildServiceProvider();

        var act = () => world.Runs.CancelAsCallerAsync(http, runId, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().StartWith(DetachedPlaybookRunner.CancelUnavailableOutcome);
    }
}
