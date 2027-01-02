// AUTH — the detached Binding run (spaarkeai-mcp-bff-api-r2 task 032c; ADR-052 amendment row 1b: a Binding's coded composite on ONE
// record, run as the caller after the caller's request has answered). KEEP path: auth (OBO, the caller's token, fail-closed, the
// caller's Read and Write decided before anything runs).
//
// WHAT IS REAL: DetachedPlaybookRunner (the one detached-run helper), CodedWorkflowRegistry, OutputRouter over a real ChatSessionManager,
// TopicRegistryWorkProductPersister (the work-product write), RecordTopicReader (the results read), PlaybookRunRecordStore,
// HttpContextAccessor; and, in the tests that ask for it (realMatterSummary), the production MatterSummaryWorkflow over the caller's
// client, with only its catalog read and its prompted executor (the LLM boundary) substituted. SUBSTITUTED at the boundaries only: the
// Binding catalog (IConsumerRoutingService), the coded workflow elsewhere (a scripted ICodedWorkflow), the caller's Dataverse (IDataverseUserClient, scripted: it records the bearer each write was made with),
// the caller's rights probe (CallerRecordAccessProbe's documented substitution point), the run record's Dataverse seam
// (IGenericEntityService), the Graph OBO factory (the pre-warm), the clock and the host lifetime.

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
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Handoff;
using Sprk.Bff.Api.Services.Ai.Insights;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Workflows;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

public sealed class DetachedBindingRunTests
{
    private const string ConsumerType = "chat-summarize";
    private const string ConsumerCode = "matter-summary";
    private const string Matter = "sprk_matter";

    private static Task<PlaybookRunStartResult> StartAsync(BindingRunWorld world, HttpContext http, Guid matterId) =>
        world.Runs.StartBindingRunAsCallerAsync(http, ConsumerType, ConsumerCode, Matter, matterId, null, CancellationToken.None);

    // ---- one run, the right run ----------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "032c missing: exactly one run; the coded workflow gets the record as its host on THE detached context; the envelope is saved as the caller; results Available")]
    public async Task Missing_StartsOneRun_SavesAsTheCaller_AndReadsAvailable()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();
        var http = world.CallerContext();
        world.Accessor.HttpContext = http;

        var started = await StartAsync(world, http, matterId);

        started.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        var runId = started.Run!.RunId;
        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        var call = world.Workflow.Calls.Single();
        call.Context.HostRecord.Should().NotBeNull();
        call.Context.HostRecord!.RecordId.Should().Be(matterId);
        call.Context.HostRecord.IsEntityType(Matter).Should().BeTrue();
        call.Context.ArgumentsJson.Should().Be("{}", "the host record comes from the server, never from arguments");
        ReferenceEquals(call.AccessorContext, http).Should().BeFalse("the workflow runs on the detached context, not the request's");
        call.AccessorAuthorization.Should().Be(world.BearerOf(BindingRunWorld.CallerOid), "the detached context carries the caller's bearer");
        ReferenceEquals(world.Accessor.HttpContext, http).Should().BeTrue("the request's own accessor is untouched (condition 4)");

        var patch = world.UserClient.Patches.Single();
        patch.Path.Should().Be($"sprk_matters({matterId:D})");
        patch.Authorization.Should().Be(world.BearerOf(BindingRunWorld.CallerOid), "the persister writes AS THE CALLER (OBO)");

        var view = await world.Runs.ReadAsCallerAsync(world.CallerContext(), runId, CancellationToken.None);
        view!.Phase.Should().Be(PlaybookRunPhase.Completed);
        view.ReasonCode.Should().BeNull();

        var results = await world.Runs.ReadResultsAsCallerAsync(world.CallerContext(), runId, CancellationToken.None);
        results!.State.Should().Be(PlaybookRunResultsState.Available);
        results.WorkingDocument.Should().Contain("Fresh summary").And.Contain("- Point A");
        results.AnalysisId.Should().BeNull();
    }

    [Fact(DisplayName = "032c visible: the run record is Kind=Coded with the Binding and its Action, regarding the matter, triggered by the caller's Dataverse user; Running then Completed")]
    public async Task RunRecord_IsCoded_RegardingTheMatter()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();

        var started = await StartAsync(world, world.CallerContext(), matterId);
        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        var writes = world.RunRecordWrites(started.Run!.RunId);
        writes.Should().HaveCount(2, "one write at the start and one at the end");
        writes.Select(w => w.GetAttributeValue<OptionSetValue>(PlaybookRunRecordStore.StatusColumn).Value)
            .Should().Equal(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Running), PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Completed));
        var last = writes[^1];
        last.GetAttributeValue<OptionSetValue>(PlaybookRunRecordStore.RunKindColumn).Value.Should().Be((int)PlaybookRunKind.Coded);
        last.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.BindingColumn).Id.Should().Be(BindingRunWorld.BindingId);
        last.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.ActionColumn).Id.Should().Be(BindingRunWorld.ActionId);
        last.GetAttributeValue<string>(PlaybookRunRecordStore.RegardingEntityTypeColumn).Should().Be(Matter);
        last.GetAttributeValue<string>(PlaybookRunRecordStore.RegardingRecordIdColumn).Should().Be(matterId.ToString("D"));
        last.GetAttributeValue<EntityReference>(PlaybookRunRecordStore.TriggeredByColumn).Id.Should().Be(BindingRunWorld.SystemUserOf(BindingRunWorld.CallerOid));
        last.Contains(PlaybookRunRecordStore.PlaybookColumn).Should().BeFalse("a coded run has no playbook");
    }

    // ---- in-flight dedupe -------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "032c in flight: a second start while the run is running answers AlreadyRunning with the SAME runId; nothing new runs")]
    public async Task SecondStart_WhileRunning_IsTheSameRun()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();

        var first = await StartAsync(world, world.CallerContext(), matterId);
        await world.Workflow.Entered(1);
        var second = await StartAsync(world, world.CallerContext(), matterId);

        first.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        second.Outcome.Should().Be(PlaybookRunStartOutcome.AlreadyRunning);
        second.Run!.RunId.Should().Be(first.Run!.RunId);
        world.Workflow.Gate.SetResult();
        await world.RunFinished();
        world.Workflow.Calls.Should().HaveCount(1);
    }

    [Fact(DisplayName = "032c in flight: two concurrent FIRST starts give one run (the subject is reserved while a start is pending)")]
    public async Task TwoConcurrentFirstStarts_GiveOneRun()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();
        world.HoldPrewarm();

        var a = StartAsync(world, world.CallerContext(), matterId);
        await world.PrewarmEntered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var b = StartAsync(world, world.CallerContext(), matterId);
        await Task.Delay(50); // b reaches the reservation and waits on a's start
        world.ReleasePrewarm();
        var answers = await Task.WhenAll(a, b);

        answers.Select(r => r.Outcome).Should().BeEquivalentTo([PlaybookRunStartOutcome.Started, PlaybookRunStartOutcome.AlreadyRunning]);
        answers[0].Run!.RunId.Should().Be(answers[1].Run!.RunId);
        world.PrewarmCount.Should().Be(1, "the second start never pre-warmed: it waited for the first");
        world.Workflow.Gate.SetResult();
        await world.RunFinished();
        world.Workflow.Calls.Should().HaveCount(1);
    }

    [Fact(DisplayName = "032c per caller: another caller on the same matter gets a separate run")]
    public async Task AnotherCaller_GetsASeparateRun()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();

        var mine = await StartAsync(world, world.CallerContext(), matterId);
        var theirs = await StartAsync(world, world.CallerContext(BindingRunWorld.OtherOid), matterId);

        mine.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        theirs.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        theirs.Run!.RunId.Should().NotBe(mine.Run!.RunId);
        world.Workflow.Gate.SetResult();
        await world.RunFinished(2);
        world.Workflow.Calls.Should().HaveCount(2);
        (await world.Runs.ReadAsCallerAsync(world.CallerContext(), theirs.Run.RunId, CancellationToken.None))
            .Should().BeNull("another caller's run is the uniform not-found");
    }

    // ---- authorized first -------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "032c authorized first: without Read AND Write on the matter the start is Refused (RecordAccessDenied); no token, no run, no record")]
    [InlineData(AccessRights.Read)]
    [InlineData(AccessRights.Write)]
    [InlineData(AccessRights.None)]
    public async Task WithoutReadAndWrite_NothingRuns(AccessRights rights)
    {
        await using var world = new BindingRunWorld();
        var matterId = Guid.NewGuid();
        world.Probe.Grant(matterId, rights);

        var started = await StartAsync(world, world.CallerContext(), matterId);

        started.Outcome.Should().Be(PlaybookRunStartOutcome.Refused);
        started.Authorization.Should().Be(PlaybookRunAuthorization.RecordAccessDenied);
        world.PrewarmCount.Should().Be(0);
        world.Workflow.Calls.Should().BeEmpty();
        world.RunRecords.Invocations.Should().BeEmpty();
        world.Probe.Questions.Single().Should().Be((world.BearerOf(BindingRunWorld.CallerOid)["Bearer ".Length..], "sprk_matters", matterId),
            "the caller's own rights, asked with the caller's own token");
    }

    [Theory(DisplayName = "032c authorized first: a Binding that is missing, not coded, not a work product or with no registered workflow is Refused (PlaybookUnavailable)")]
    [InlineData("missing")]
    [InlineData("prompted")]
    [InlineData("informational")]
    [InlineData("unregistered")]
    public async Task ABindingThatIsNotACodedWorkProduct_IsRefused(string shape)
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();
        world.BindingAnswer = shape switch
        {
            "missing" => null,
            "prompted" => world.Binding with { ActionKind = ActionKind.Prompted },
            "informational" => world.Binding with { Disposition = BindingDisposition.Informational },
            _ => world.Binding with { WorkflowClass = "NoSuchWorkflow" },
        };

        var started = await StartAsync(world, world.CallerContext(), matterId);

        started.Outcome.Should().Be(PlaybookRunStartOutcome.Refused);
        started.Authorization.Should().Be(PlaybookRunAuthorization.PlaybookUnavailable);
        world.Workflow.Calls.Should().BeEmpty();
        world.Probe.Questions.Should().BeEmpty("the Binding is checked before the record");
    }

    [Fact(DisplayName = "032c AI off: the null engine answers Unavailable; nothing is asked or run")]
    public async Task AiOff_IsUnavailable()
    {
        await using var world = new BindingRunWorld(aiDisabled: true);
        var matterId = world.WritableMatter();

        var started = await StartAsync(world, world.CallerContext(), matterId);

        started.Outcome.Should().Be(PlaybookRunStartOutcome.Unavailable);
        world.Probe.Questions.Should().BeEmpty();
        world.Workflow.Calls.Should().BeEmpty();
    }

    // ---- bounded ----------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "032c bounded: the per-caller cap of 3 is shared with the run table; a 4th Binding run is RunLimit and runs nothing")]
    public async Task PerCallerCap_IsRunLimit()
    {
        await using var world = new BindingRunWorld();
        for (var i = 0; i < PlaybookRunLimits.MaxConcurrentRunsPerCaller; i++)
        {
            (await StartAsync(world, world.CallerContext(), world.WritableMatter())).Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        }

        var fourth = await StartAsync(world, world.CallerContext(), world.WritableMatter());

        fourth.Outcome.Should().Be(PlaybookRunStartOutcome.RunLimit);
        await world.Workflow.Entered(PlaybookRunLimits.MaxConcurrentRunsPerCaller);
        world.Workflow.Gate.SetResult();
        await world.RunFinished(PlaybookRunLimits.MaxConcurrentRunsPerCaller);
        world.Workflow.Calls.Should().HaveCount(PlaybookRunLimits.MaxConcurrentRunsPerCaller);
    }

    [Fact(DisplayName = "032c bounded: the 50-minute cap stops the run (playbook.run-time-limit) and the record says Cancelled; nothing is saved")]
    public async Task TheCap_IsRecordedCancelled()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();
        world.Workflow.RunsUntilCancelled = true;

        var started = await StartAsync(world, world.CallerContext(), matterId);
        await world.Time.TimerArmed(PlaybookRunLimits.MaxRunDuration);
        await world.Workflow.Entered(1);
        world.Time.Advance(PlaybookRunLimits.MaxRunDuration);
        await world.RunFinished();

        var view = await world.Runs.ReadAsCallerAsync(world.CallerContext(), started.Run!.RunId, CancellationToken.None);
        view!.Phase.Should().Be(PlaybookRunPhase.Failed, "the run table keeps 030's in-memory shape for the cap");
        view.ReasonCode.Should().Be(PlaybookRunReasonCodes.TimeLimit);
        var last = world.RunRecordWrites(started.Run.RunId)[^1];
        last.GetAttributeValue<OptionSetValue>(PlaybookRunRecordStore.StatusColumn).Value.Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Cancelled));
        last.GetAttributeValue<string>(PlaybookRunRecordStore.ErrorCodeColumn).Should().Be(PlaybookRunReasonCodes.TimeLimit);
        world.UserClient.Patches.Should().BeEmpty();
    }

    [Fact(DisplayName = "032c bounded: ApplicationStopping ends the run Cancelled (playbook.run-host-stopping), recorded Cancelled")]
    public async Task Shutdown_IsCancelled()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();
        world.Workflow.RunsUntilCancelled = true;

        var started = await StartAsync(world, world.CallerContext(), matterId);
        await world.Workflow.Entered(1);
        world.Lifetime.StopApplication();
        await world.RunFinished();

        var view = await world.Runs.ReadAsCallerAsync(world.CallerContext(), started.Run!.RunId, CancellationToken.None);
        view!.Phase.Should().Be(PlaybookRunPhase.Cancelled);
        view.ReasonCode.Should().Be(PlaybookRunReasonCodes.HostStopping);
        world.RunRecordWrites(started.Run.RunId)[^1].GetAttributeValue<OptionSetValue>(PlaybookRunRecordStore.StatusColumn).Value
            .Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Cancelled));
    }

    [Fact(DisplayName = "013 cancel: the starter's cancel on another instance (found by the run's record) drops the coded workflow's result; nothing is saved; the record says Cancelled (playbook.run-cancelled)")]
    public async Task Cancel_FromAnotherInstance_DropsTheResult_RecordedCancelled()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();
        var started = await StartAsync(world, world.CallerContext(), matterId);
        var runId = started.Run!.RunId;
        await world.Workflow.Entered(1);

        var other = world.NewRunner();
        (await other.CancelAsCallerAsync(world.CallerContext(BindingRunWorld.OtherOid), runId, CancellationToken.None))
            .Should().BeNull("another caller's run is not found");
        var cancel = await other.CancelAsCallerAsync(world.CallerContext(), runId, CancellationToken.None);
        cancel!.Cancelled.Should().BeTrue();
        cancel.Run.FromDurableRecord.Should().BeTrue("instance B has never held the run");

        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        var view = await world.Runs.ReadAsCallerAsync(world.CallerContext(), runId, CancellationToken.None);
        view!.Phase.Should().Be(PlaybookRunPhase.Cancelled);
        view.ReasonCode.Should().Be(PlaybookRunReasonCodes.Cancelled);
        view.FailureCategory.Should().BeNull();
        var last = world.RunRecordWrites(runId)[^1];
        last.GetAttributeValue<OptionSetValue>(PlaybookRunRecordStore.StatusColumn).Value.Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Cancelled));
        last.GetAttributeValue<string>(PlaybookRunRecordStore.ErrorCodeColumn).Should().Be(PlaybookRunReasonCodes.Cancelled);
        world.UserClient.Patches.Should().BeEmpty("the in-flight result is dropped: nothing is saved");
        (await other.CancelAsCallerAsync(world.CallerContext(), runId, CancellationToken.None))!.Cancelled
            .Should().BeFalse("a run that has ended is left as it is");
    }

    // ---- fail closed ------------------------------------------------------------------------------------------------------------------

    /// <summary>The real workflow's caller reads: the matter itself, then two of its secondary sections.</summary>
    public static TheoryData<string> CallerReadsOfTheWorkflow() => new() { "matter", "sprk_events?", "sprk_documents?" };

    [Theory(DisplayName = "032 review fail closed: the caller's token expiring mid-run (the client's OboExchangeFailed) on any read of the REAL MatterSummaryWorkflow ends the run Failed (playbook.run-auth-expired); nothing is narrated, saved or retried, never app-only")]
    [MemberData(nameof(CallerReadsOfTheWorkflow))]
    public async Task AuthExpired_MidRun_FailsClosed(string read)
    {
        await using var world = new BindingRunWorld(realMatterSummary: true);
        var matterId = world.WritableMatter();
        world.UserClient.TokenExchangeFailsFor = read == "matter" ? $"sprk_matters({matterId:D})?$select=sprk_mattername" : read;

        var started = await StartAsync(world, world.CallerContext(), matterId);
        await world.RunFinished();

        var view = await world.Runs.ReadAsCallerAsync(world.CallerContext(), started.Run!.RunId, CancellationToken.None);
        view!.Phase.Should().Be(PlaybookRunPhase.Failed);
        view.ReasonCode.Should().Be(PlaybookRunReasonCodes.AuthExpired);
        world.ActionRunner.Invocations.Should().BeEmpty("nothing is narrated without the caller's data");
        world.UserClient.Patches.Should().BeEmpty();
        world.VerifyNoAppOnlyAccess();
        world.RunRecordWrites(started.Run.RunId)[^1].GetAttributeValue<OptionSetValue>(PlaybookRunRecordStore.StatusColumn).Value
            .Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Failed));
        world.RunRecordWrites(started.Run.RunId)[^1].GetAttributeValue<string>(PlaybookRunRecordStore.ErrorCodeColumn)
            .Should().Be(PlaybookRunReasonCodes.AuthExpired);
        world.Logs.Entries.Should().NotContain(e => e.Contains("invalid_grant"), "the exception type only (NFR-05)");
    }

    // The save makes three caller-token reads before its PATCH (registry entity set, registry rows, host entity set);
    // after a long narration the first of them is where an expired grant usually shows (re-check of the 032 fixes).
    [Theory(DisplayName = "032 review fail closed: the caller's token expiring at any of the work-product save's calls ends the run Failed (playbook.run-auth-expired), not run-save-failed")]
    [InlineData("patch")]
    [InlineData("EntityDefinitions(LogicalName='sprk_aitopicregistry')")]
    [InlineData("sprk_aitopicregistries?")]
    [InlineData("EntityDefinitions(LogicalName='sprk_matter')")]
    public async Task AuthExpired_AtTheSave_IsAuthExpired_NotSaveFailed(string failingCall)
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();

        var started = await StartAsync(world, world.CallerContext(), matterId);

        // The grant expires while the workflow runs: only the save's calls see it.
        if (failingCall == "patch")
        {
            world.UserClient.PatchTokenExchangeFails = true;
        }
        else
        {
            world.UserClient.TokenExchangeFailsFor = failingCall;
        }

        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        var view = await world.Runs.ReadAsCallerAsync(world.CallerContext(), started.Run!.RunId, CancellationToken.None);
        view!.Phase.Should().Be(PlaybookRunPhase.Failed);
        view.ReasonCode.Should().Be(PlaybookRunReasonCodes.AuthExpired);
        world.UserClient.Patches.Should().HaveCount(failingCall == "patch" ? 1 : 0, "nothing is retried, and a failed read stops the save before any write");
        world.VerifyNoAppOnlyAccess();
    }

    [Fact(DisplayName = "032 review: a workflow failure is logged with the workflow's own leading code (matter-summary.narrate-action-missing) and none of the message after it")]
    public async Task AWorkflowFailure_LogsItsSafeCode()
    {
        await using var world = new BindingRunWorld(realMatterSummary: true);
        world.NarrateActionExists = false;
        var matterId = world.WritableMatter();

        var started = await StartAsync(world, world.CallerContext(), matterId);
        await world.RunFinished();

        var view = await world.Runs.ReadAsCallerAsync(world.CallerContext(), started.Run!.RunId, CancellationToken.None);
        view!.Phase.Should().Be(PlaybookRunPhase.Failed);
        view.ReasonCode.Should().Be(PlaybookRunReasonCodes.Failed);
        world.Logs.Entries.Should().Contain(e => e.Contains("Detached playbook run ended") && e.Contains("FailureCode=matter-summary.narrate-action-missing"));
        world.Logs.Entries.Should().NotContain(e => e.Contains("is not in the catalog"), "the code only, never the rest of the message (NFR-05)");
    }

    [Fact(DisplayName = "032 review: with two enabled registry rows for the topic on different tables, the save and the results read resolve the SAME (matter) row")]
    public async Task TwoRegistryRows_TheSaveAndTheReadResolveTheSameRow()
    {
        await using var world = new BindingRunWorld();
        world.UserClient.RegistryRowsJson =
            """{"value":[{"sprk_topicname":"matter-summary","sprk_mode":2,"sprk_hostentity":"sprk_project","sprk_targetfield":"sprk_projectsummary"},{"sprk_topicname":"matter-summary","sprk_mode":1,"sprk_hostentity":"sprk_matter","sprk_targetfield":"sprk_recordsummary"}]}""";
        var matterId = world.WritableMatter();

        var started = await StartAsync(world, world.CallerContext(), matterId);
        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        world.UserClient.Patches.Single().Path.Should().Be($"sprk_matters({matterId:D})");
        world.UserClient.Matters[matterId].Should().Contain("Fresh summary", "the persister wrote the matter row's column");
        var results = await world.Runs.ReadResultsAsCallerAsync(world.CallerContext(), started.Run!.RunId, CancellationToken.None);
        results!.State.Should().Be(PlaybookRunResultsState.Available, "the read took the row the save wrote by");
        results.WorkingDocument.Should().Contain("Fresh summary");
    }

    [Fact(DisplayName = "032 review: a run whose scope cannot be created (the provider is already disposed at shutdown) ends Failed and is never left Running")]
    public async Task ADisposedProvider_EndsTheRun_NeverLeftRunning()
    {
        await using var world = new BindingRunWorld();
        var dead = new ServiceCollection().BuildServiceProvider();
        var scopes = dead.GetRequiredService<IServiceScopeFactory>();
        await dead.DisposeAsync();
        var runner = world.NewRunner(scopes);
        var matterId = world.WritableMatter();

        var started = await runner.StartBindingRunAsCallerAsync(world.CallerContext(), ConsumerType, ConsumerCode, Matter, matterId, null, CancellationToken.None);
        started.Outcome.Should().Be(PlaybookRunStartOutcome.Started);
        await world.RunFinished();

        var view = await runner.ReadAsCallerAsync(world.CallerContext(), started.Run!.RunId, CancellationToken.None);
        view!.Phase.Should().Be(PlaybookRunPhase.Failed);
        view.ReasonCode.Should().Be(PlaybookRunReasonCodes.Failed);
        world.Workflow.Calls.Should().BeEmpty();
        world.Logs.Entries.Should().Contain(e => e.Contains("Detached playbook run record not written"), "with no scope the end record cannot be written, and says so");
    }

    [Fact(DisplayName = "032c no app-only Dataverse write beyond the run record: the summary is written through the caller's client; its session ledger entry (Redis/Cosmos, no owner, unreachable by any route) is written app-side as for every routed output; Graph is never asked for the app")]
    public async Task ThePersister_WritesAsTheCaller_RunRecordIsTheOnlyAppOnlyDataverseWrite()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();

        await StartAsync(world, world.CallerContext(), matterId);
        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        world.UserClient.Patches.Should().ContainSingle().Which.Authorization.Should().Be(world.BearerOf(BindingRunWorld.CallerOid));
        world.VerifyNoAppOnlyAccess();
    }

    // ---- results: Available after the save, Unsaved when it fails ---------------------------------------------------------------------

    [Fact(DisplayName = "032c save failure: the run completes with playbook.run-save-failed, the record says so, and the results are Unsaved (the older value stays)")]
    public async Task SaveFailure_IsRecorded_AndUnsaved()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter(older: true);
        world.UserClient.PatchFails = true;

        var started = await StartAsync(world, world.CallerContext(), matterId);
        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        var runId = started.Run!.RunId;
        var view = await world.Runs.ReadAsCallerAsync(world.CallerContext(), runId, CancellationToken.None);
        view!.Phase.Should().Be(PlaybookRunPhase.Completed);
        view.ReasonCode.Should().Be(PlaybookRunReasonCodes.SaveFailed);
        var last = world.RunRecordWrites(runId)[^1];
        last.GetAttributeValue<OptionSetValue>(PlaybookRunRecordStore.StatusColumn).Value.Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Completed));
        last.GetAttributeValue<string>(PlaybookRunRecordStore.ErrorCodeColumn).Should().Be(PlaybookRunReasonCodes.SaveFailed);

        var results = await world.Runs.ReadResultsAsCallerAsync(world.CallerContext(), runId, CancellationToken.None);
        results!.State.Should().Be(PlaybookRunResultsState.Unsaved);
        results.WorkingDocument.Should().BeNull();
    }

    [Theory(DisplayName = "#4635 a completed coded run whose Binding saves nothing onto its record (a run started from chat) has no results (None); only a work-product Binding reads Unsaved")]
    [InlineData(BindingDisposition.Informational, PlaybookRunResultsState.None)]
    [InlineData(BindingDisposition.SurfaceLaunch, PlaybookRunResultsState.None)]
    [InlineData(BindingDisposition.WorkProduct, PlaybookRunResultsState.Unsaved)]
    public async Task ReadResults_CompletedRunWithNoNewSavedValue_IsUnsavedOnlyForAWorkProductBinding(
        BindingDisposition disposition, PlaybookRunResultsState expected)
    {
        await using var world = new BindingRunWorld();
        world.BindingByIdAnswer = world.Binding with { Disposition = disposition };
        var matterId = world.WritableMatter(older: true);
        var runId = Guid.NewGuid();
        var http = world.CallerContext();

        // The row a chat dispatch writes: never in the run table, so it is read from its record only.
        await http.RequestServices.GetRequiredService<PlaybookRunRecordStore>().WriteRunAsync(
            new PlaybookRunRecord
            {
                RunId = runId,
                Kind = PlaybookRunKind.Coded,
                TriggerSource = PlaybookRunTriggerSource.Person,
                State = PlaybookRunState.Completed,
                StartedAt = world.Time.GetUtcNow(),
                CompletedAt = world.Time.GetUtcNow(),
                TriggeredBy = BindingRunWorld.SystemUserOf(BindingRunWorld.CallerOid),
                Regarding = new PlaybookRunRegarding(Matter, matterId),
                ActionId = BindingRunWorld.ActionId,
                BindingId = BindingRunWorld.BindingId,
            },
            CancellationToken.None);

        var results = await world.Runs.ReadResultsAsCallerAsync(http, runId, CancellationToken.None);

        results!.State.Should().Be(expected);
        results.WorkingDocument.Should().BeNull("the older summary is not this run's result");
        (await world.Runs.ReadResultsAsCallerAsync(world.CallerContext(BindingRunWorld.OtherOid), runId, CancellationToken.None))
            .Should().BeNull("another caller's run is the uniform not-found");
    }

    [Fact(DisplayName = "032c pending: while the run runs, the results are Pending with no content")]
    public async Task WhileRunning_ResultsArePending()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();

        var started = await StartAsync(world, world.CallerContext(), matterId);
        await world.Workflow.Entered(1);

        var results = await world.Runs.ReadResultsAsCallerAsync(world.CallerContext(), started.Run!.RunId, CancellationToken.None);
        results!.State.Should().Be(PlaybookRunResultsState.Pending);
        results.WorkingDocument.Should().BeNull();
        world.Workflow.Gate.SetResult();
        await world.RunFinished();
    }

    [Fact(DisplayName = "032c durable: a coded run no longer in the run table is read from its own record for its starter only, and its results from the matter")]
    public async Task ARunNoLongerInTheTable_IsReadFromItsRecord()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();
        var started = await StartAsync(world, world.CallerContext(), matterId);
        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        // Another instance: its run table has never seen this run.
        var other = world.NewRunner();
        var runId = started.Run!.RunId;

        var view = await other.ReadAsCallerAsync(world.CallerContext(), runId, CancellationToken.None);
        view!.FromDurableRecord.Should().BeTrue();
        view.Phase.Should().Be(PlaybookRunPhase.Completed);
        view.CompletedNodes.Should().Be(1);
        (await other.ReadAsCallerAsync(world.CallerContext(BindingRunWorld.OtherOid), runId, CancellationToken.None)).Should().BeNull();

        var results = await other.ReadResultsAsCallerAsync(world.CallerContext(), runId, CancellationToken.None);
        results!.State.Should().Be(PlaybookRunResultsState.Available);
        results.WorkingDocument.Should().Contain("Fresh summary");
        (await other.ReadResultsAsCallerAsync(world.CallerContext(BindingRunWorld.OtherOid), runId, CancellationToken.None)).Should().BeNull();
    }

    // ---- memory only ------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "032c memory only: the caller's token appears in no log line, cache entry, run record or run view")]
    public async Task TheToken_IsNeverStoredOrLogged()
    {
        await using var world = new BindingRunWorld();
        var matterId = world.WritableMatter();

        var started = await StartAsync(world, world.CallerContext(), matterId);
        world.Workflow.Gate.SetResult();
        await world.RunFinished();

        world.Logs.Entries.Should().NotContain(e => e.Contains(PlaybookRunWorld.TokenSecret));
        world.Cache.Writes.Should().NotContain(w => w.Contains(PlaybookRunWorld.TokenSecret));
        world.RunRecordWrites(started.Run!.RunId).SelectMany(e => e.Attributes.Values).Select(v => v?.ToString() ?? string.Empty)
            .Should().NotContain(v => v.Contains(PlaybookRunWorld.TokenSecret));
        JsonSerializer.Serialize(started.Run).Should().NotContain(PlaybookRunWorld.TokenSecret);
    }
}

/// <summary>One test's world for a detached Binding run: the real runner, router, persister and reader over boundary substitutes.</summary>
internal sealed class BindingRunWorld : IAsyncDisposable
{
    public const string CallerOid = PlaybookRunWorld.CallerOid;
    public const string OtherOid = PlaybookRunWorld.OtherOid;

    public static readonly Guid BindingId = Guid.Parse("0320c000-0000-4000-8000-00000000b001");
    public static readonly Guid ActionId = Guid.Parse("0320c000-0000-4000-8000-00000000a001");

    private readonly ServiceProvider _root;
    private readonly TaskCompletionSource _prewarmGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<Guid, List<Entity>> _records = new();
    private bool _holdPrewarm;
    private int _prewarms;

    /// <param name="aiDisabled">The null engine (AI off).</param>
    /// <param name="realMatterSummary">
    /// Task 032 review: the Binding runs the PRODUCTION <see cref="MatterSummaryWorkflow"/> over this world's caller client, with the
    /// catalog read (<see cref="Actions"/>) and the prompted executor (<see cref="ActionRunner"/>, the LLM boundary) substituted.
    /// </param>
    public BindingRunWorld(bool aiDisabled = false, bool realMatterSummary = false)
    {
        Binding = new Binding
        {
            BindingId = BindingId,
            ConsumerType = "chat-summarize",
            ConsumerCode = "matter-summary",
            ActionId = ActionId,
            ActionKind = ActionKind.Coded,
            WorkflowClass = realMatterSummary ? nameof(MatterSummaryWorkflow) : ScriptedWorkflow.ClassRef,
            Disposition = BindingDisposition.WorkProduct,
            Ucid = "UC-MS-1",
        };
        BindingAnswer = Binding;

        Routing.Setup(r => r.ResolveBindingAsync("chat-summarize", "matter-summary", It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => BindingAnswer);
        Routing.Setup(r => r.GetBindingByIdAsync(BindingId, It.IsAny<CancellationToken>())).ReturnsAsync(() => BindingByIdAnswer ?? Binding);

        Graph.Setup(g => g.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .Returns(async (HttpContext _, CancellationToken ct) =>
            {
                Interlocked.Increment(ref _prewarms);
                PrewarmEntered.TrySetResult();
                if (_holdPrewarm)
                {
                    await _prewarmGate.Task.WaitAsync(ct);
                }

                return null!;
            });

        RunRecords.Setup(e => e.UpsertAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity entity, CancellationToken _) =>
            {
                var copy = new Entity(entity.LogicalName, entity.Id);
                foreach (var attribute in entity.Attributes)
                {
                    copy[attribute.Key] = attribute.Value;
                }

                lock (_records)
                {
                    _records.GetOrAdd(entity.Id, _ => new List<Entity>()).Add(copy);
                }

                return (entity.Id, true);
            });
        RunRecords.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => AnswerRecordQuery(query));

        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace).AddProvider(Logs));
        services.AddHttpContextAccessor();
        if (aiDisabled)
        {
            services.AddSingleton<IPlaybookOrchestrationService, NullPlaybookOrchestrationService>();
        }
        else
        {
            services.AddSingleton(Engine.Object);
        }

        services.AddSingleton(Routing.Object);
        services.AddSingleton<ICodedWorkflow>(Workflow);
        if (realMatterSummary)
        {
            Actions.Setup(a => a.GetActionByCodeAsync(MatterSummaryWorkflow.NarrateActionCode, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => NarrateActionExists
                    ? new AnalysisAction { Id = Guid.NewGuid(), Name = MatterSummaryWorkflow.NarrateActionCode, SystemPrompt = "Summarize.", OutputSchemaJson = "{}" }
                    : null);
            ActionRunner
                .Setup(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => JsonDocument.Parse(
                    """{"tldr":["Point A"],"summary":"Fresh summary","keywords":"k","entities":{"organizations":[],"persons":[]}}""").RootElement.Clone());
            services.AddSingleton<ICodedWorkflow>(sp => new MatterSummaryWorkflow(
                sp.GetRequiredService<IDataverseUserClient>(), Actions.Object, ActionRunner.Object, new Mock<IFinanceSummaryService>().Object,
                sp.GetRequiredService<IHttpContextAccessor>(), sp.GetRequiredService<ILogger<MatterSummaryWorkflow>>()));
        }

        services.AddSingleton<ICodedWorkflowRegistry, CodedWorkflowRegistry>();
        services.AddSingleton<ITenantCache>(Cache);
        services.AddSingleton(new ChatSessionManager(Cache, new Mock<IChatDataverseRepository>().Object, NullLogger<ChatSessionManager>.Instance));
        services.AddSingleton<IDataverseUserClient>(sp => UserClient.Bind(sp.GetRequiredService<IHttpContextAccessor>()));
        services.AddScoped<IWorkProductRecordPersister, TopicRegistryWorkProductPersister>();
        services.AddScoped<IOutputRouter>(sp => new OutputRouter(
            sp.GetRequiredService<ChatSessionManager>(),
            sp.GetRequiredService<ILogger<OutputRouter>>(),
            workProductPersister: sp.GetRequiredService<IWorkProductRecordPersister>()));
        services.AddSingleton<CallerRecordAccessProbe>(Probe);
        services.AddSingleton(Graph.Object);
        services.AddSingleton(new HandoffUrlBuilder(PlaybookRunWorld.EnvironmentUrl));
        services.AddSingleton<TimeProvider>(Time);
        services.AddSingleton<IHostApplicationLifetime>(Lifetime);
        services.AddSingleton(new Mock<IAnalysisStartAi>().Object);
        services.AddSingleton(RunRecords.Object);
        services.AddScoped<PlaybookRunRecordStore>();
        services.AddSingleton<IInsightsAi>(sp => new ReaderInsights(new RecordTopicReader(
            sp.GetRequiredService<IDataverseUserClient>(),
            new TopicRegistryTtlLookup(new Mock<IDataverseService>().Object, sp.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<TopicRegistryTtlLookup>.Instance, Time),
            Probe, Time, NullLogger<RecordTopicReader>.Instance)));
        services.AddSingleton<IPlaybookRunAi, DetachedPlaybookRunner>();
        _root = services.BuildServiceProvider();
        Runs = _root.GetRequiredService<IPlaybookRunAi>();
        Accessor = _root.GetRequiredService<IHttpContextAccessor>();
    }

    public Binding Binding { get; }

    /// <summary>What the Binding catalog answers for the matter-summary consumer (default: <see cref="Binding"/>).</summary>
    public Binding? BindingAnswer { get; set; }

    /// <summary>What the Binding catalog answers for the run's Binding id (the results read), instead of <see cref="Binding"/>.</summary>
    public Binding? BindingByIdAnswer { get; set; }

    // A start before the real clock (the envelope's generatedAt is the real time): a saved envelope is always at or after the run start.
    public PlaybookRunWorld.WatchedTimeProvider Time { get; } = new(new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero));

    public PlaybookRunWorld.TestLifetime Lifetime { get; } = new();

    public PlaybookRunWorld.LogCapture Logs { get; } = new();

    public PlaybookRunWorld.RecordingTenantCache Cache { get; } = new();

    public Mock<IPlaybookOrchestrationService> Engine { get; } = new();

    public Mock<IConsumerRoutingService> Routing { get; } = new();

    public Mock<IGraphClientFactory> Graph { get; } = new();

    public Mock<IGenericEntityService> RunRecords { get; } = new();

    public ScriptedWorkflow Workflow { get; } = new();

    /// <summary>The catalog read of the real workflow's narrate Action (with <c>realMatterSummary</c>).</summary>
    public Mock<AnalysisActionService> Actions { get; } = new(
        MockBehavior.Loose,
        new HttpClient { BaseAddress = new Uri("https://example.crm.dynamics.com/api/data/v9.2/") },
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Dataverse:ServiceUrl"] = "https://example.crm.dynamics.com/api/data/v9.2/",
        }).Build(),
        new NoTokenCredential(),
        NullLogger<AnalysisActionService>.Instance);

    /// <summary>Whether the catalog has the narrate Action (with <c>realMatterSummary</c>).</summary>
    public bool NarrateActionExists { get; set; } = true;

    /// <summary>The real workflow's prompted executor (the LLM boundary; with <c>realMatterSummary</c>).</summary>
    public Mock<IActionRunner> ActionRunner { get; } = new();

    public ScriptedUserClient UserClient { get; } = new();

    public RightsProbe Probe { get; } = new();

    public IPlaybookRunAi Runs { get; }

    public IHttpContextAccessor Accessor { get; }

    public TaskCompletionSource PrewarmEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int PrewarmCount => Volatile.Read(ref _prewarms);

    public void HoldPrewarm() => _holdPrewarm = true;

    public void ReleasePrewarm() => _prewarmGate.TrySetResult();

    /// <summary>A matter the caller may read and write, with no summary (or, <paramref name="older"/>, one saved before any run here).</summary>
    public Guid WritableMatter(bool older = false)
    {
        var matterId = Guid.NewGuid();
        Probe.Grant(matterId, AccessRights.Read | AccessRights.Write);
        UserClient.Matters[matterId] = older
            ? JsonSerializer.Serialize(new
            {
                schemaVersion = "1.0",
                generatedAt = new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero),
                payload = new { tldr = new[] { "Old point" }, summary = "Old summary" },
            })
            : null;
        return matterId;
    }

    public string BearerOf(string oid) => $"Bearer caller-{oid}-{PlaybookRunWorld.TokenSecret}";

    public static Guid SystemUserOf(string oid) => new(Enumerable.Reverse(Guid.Parse(oid).ToByteArray()).ToArray());

    public HttpContext CallerContext(string oid = CallerOid)
    {
        var http = new DefaultHttpContext
        {
            RequestServices = _root.CreateScope().ServiceProvider,
            User = PlaybookRunWorld.Principal(oid),
            TraceIdentifier = "trace-032c",
        };
        http.Request.Headers.Authorization = BearerOf(oid);
        return http;
    }

    /// <summary>
    /// A second runner over the same services (another BFF instance: an empty run table), or, with <paramref name="scopes"/>, one whose
    /// detached runs take their scope from that factory.
    /// </summary>
    public IPlaybookRunAi NewRunner(IServiceScopeFactory? scopes = null) => new DetachedPlaybookRunner(
        scopes ?? _root.GetRequiredService<IServiceScopeFactory>(), Lifetime, Time, new Mock<IAnalysisStartAi>().Object,
        _root.GetRequiredService<ILogger<DetachedPlaybookRunner>>());

    public Task RunFinished(int count = 1) => Logs.WaitForAsync("Detached playbook run finished", count);

    public IReadOnlyList<Entity> RunRecordWrites(Guid runId)
    {
        lock (_records)
        {
            return _records.TryGetValue(runId, out var writes) ? writes.ToList() : [];
        }
    }

    /// <summary>No app-only Dataverse path: the run record (and its owner read) is the only use of the app-only Dataverse seam; Graph is never asked for the app. The router's session-ledger entry (Redis/Cosmos, no owner, unreachable by any route) is written app-side and is outside this check.</summary>
    public void VerifyNoAppOnlyAccess()
    {
        Graph.Verify(g => g.ForApp(), Times.Never());
        RunRecords.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.UpsertAsync))
            .Select(i => ((Entity)i.Arguments[0]).LogicalName)
            .Should().OnlyContain(n => n == PlaybookRunRecordStore.RunEntity);
        RunRecords.Invocations.Select(i => i.Method.Name)
            .Should().OnlyContain(n => n == nameof(IGenericEntityService.UpsertAsync) || n == nameof(IGenericEntityService.RetrieveMultipleAsync));
        Engine.Verify(e => e.ExecuteAppOnlyAsync(It.IsAny<PlaybookRunRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    private EntityCollection AnswerRecordQuery(QueryExpression query)
    {
        var id = query.Criteria.Conditions.Single().Values.Single() is Guid value ? value : Guid.Empty;
        var answer = new EntityCollection();
        if (query.EntityName == PlaybookRunRecordStore.RunEntity)
        {
            Entity? last;
            lock (_records)
            {
                last = _records.TryGetValue(id, out var writes) ? writes[^1] : null;
            }

            if (last is not null)
            {
                var selected = new Entity(last.LogicalName, last.Id);
                foreach (var column in query.ColumnSet.Columns.Where(last.Attributes.ContainsKey))
                {
                    var stored = last[column];
                    selected[column] = stored is DateTimeOffset offset ? offset.UtcDateTime : stored;
                }

                answer.Entities.Add(selected);
            }
        }
        else if (query.EntityName == PlaybookRunRecordStore.SystemUserEntity)
        {
            foreach (var oid in new[] { CallerOid, OtherOid })
            {
                if (SystemUserOf(oid) == id)
                {
                    answer.Entities.Add(new Entity(PlaybookRunRecordStore.SystemUserEntity, id)
                    {
                        [PlaybookRunRecordStore.SystemUserOidColumn] = Guid.Parse(oid),
                    });
                }
            }
        }

        return answer;
    }

    public async ValueTask DisposeAsync()
    {
        Workflow.Gate.TrySetResult();
        _prewarmGate.TrySetResult();
        Lifetime.StopApplication();
        await _root.DisposeAsync();
    }

    /// <summary>The coded workflow: records each call (its context and the accessor's context), held by <see cref="Gate"/>.</summary>
    internal sealed class ScriptedWorkflow : ICodedWorkflow
    {
        public const string ClassRef = "ScriptedSummaryWorkflow";

        private readonly object _gate = new();
        private readonly List<(int Count, TaskCompletionSource Done)> _waits = new();
        private readonly List<WorkflowCall> _calls = new();

        public string WorkflowClassRef => ClassRef;

        public bool OnlyReads => true;

        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool RunsUntilCancelled { get; set; }

        public Exception? Failure { get; set; }

        public IReadOnlyList<WorkflowCall> Calls
        {
            get
            {
                lock (_gate)
                {
                    return _calls.ToList();
                }
            }
        }

        public Task Entered(int count)
        {
            lock (_gate)
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waits.Add((count, done));
                Check();
                return done.Task.WaitAsync(TimeSpan.FromSeconds(15));
            }
        }

        public async Task<object?> ExecuteAsync(CodedWorkflowContext context, CancellationToken cancellationToken)
        {
            var http = AccessorOf()?.HttpContext;
            lock (_gate)
            {
                _calls.Add(new WorkflowCall(context, http, http?.Request.Headers.Authorization.ToString()));
                Check();
            }

            if (RunsUntilCancelled)
            {
                await new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task.WaitAsync(cancellationToken);
            }

            await Gate.Task.WaitAsync(cancellationToken);
            if (Failure is not null)
            {
                throw Failure;
            }

            return new { tldr = new[] { "Point A" }, summary = "Fresh summary", keywords = "k", entities = new { } };
        }

        private static IHttpContextAccessor AccessorOf() => new HttpContextAccessor();

        private void Check()
        {
            foreach (var (count, done) in _waits)
            {
                if (_calls.Count >= count)
                {
                    done.TrySetResult();
                }
            }
        }
    }

    internal sealed record WorkflowCall(CodedWorkflowContext Context, HttpContext? AccessorContext, string? AccessorAuthorization);

    /// <summary>
    /// The caller's own Dataverse: metadata, the topic registry, the matter's summary column (read and PATCH). Each PATCH records the bearer
    /// on the context it was made from (the detached context, when the run writes).
    /// </summary>
    internal sealed class ScriptedUserClient : IDataverseUserClient
    {
        private readonly ConcurrentQueue<(string Path, string? Authorization)> _patches = new();
        private IHttpContextAccessor? _accessor;

        public ConcurrentDictionary<Guid, string?> Matters { get; } = new();

        public bool PatchFails { get; set; }

        /// <summary>Task 032 review: the PATCH answers as the real client does when the caller's token exchange fails mid-run.</summary>
        public bool PatchTokenExchangeFails { get; set; }

        /// <summary>Task 032 review: reads whose path starts with this prefix answer with a failed token exchange (WhoAmI never does).</summary>
        public string? TokenExchangeFailsFor { get; set; }

        /// <summary>Task 032 review: the topic registry's rows (JSON), instead of the one matter row.</summary>
        public string? RegistryRowsJson { get; set; }

        /// <summary>What the real client answers when the caller's grant has expired (MSAL invalid_grant, caught by the client).</summary>
        public static DataverseUserResponse TokenExchangeFailed() =>
            DataverseUserResponse.Fail(0, DataverseUserClientErrorCodes.OboExchangeFailed,
                "On-Behalf-Of token exchange for Dataverse failed (invalid_grant).") with
            { IsCallerFixable = true };

        public IReadOnlyList<(string Path, string? Authorization)> Patches => _patches.ToList();

        public ScriptedUserClient Bind(IHttpContextAccessor accessor)
        {
            _accessor = accessor;
            return this;
        }

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            if (relativePath == "WhoAmI")
            {
                return Ok("{}");
            }

            if (TokenExchangeFailsFor is { } failing && relativePath.StartsWith(failing, StringComparison.Ordinal))
            {
                return Task.FromResult(TokenExchangeFailed());
            }

            if (relativePath.StartsWith("EntityDefinitions(LogicalName='sprk_aitopicregistry')", StringComparison.Ordinal))
            {
                return Ok("""{"EntitySetName":"sprk_aitopicregistries"}""");
            }

            if (relativePath.StartsWith("EntityDefinitions(LogicalName='sprk_matter')", StringComparison.Ordinal))
            {
                return Ok("""{"EntitySetName":"sprk_matters"}""");
            }

            if (relativePath.StartsWith("sprk_aitopicregistries?", StringComparison.Ordinal))
            {
                return Ok(RegistryRowsJson
                          ?? """{"value":[{"sprk_topicname":"matter-summary","sprk_mode":1,"sprk_hostentity":"sprk_matter","sprk_targetfield":"sprk_recordsummary"}]}""");
            }

            // The real MatterSummaryWorkflow's section reads: none of the matters here has events or documents.
            if (relativePath.StartsWith("sprk_events?", StringComparison.Ordinal) || relativePath.StartsWith("sprk_documents?", StringComparison.Ordinal))
            {
                return Ok("""{"value":[]}""");
            }

            if (relativePath.StartsWith("sprk_matters(", StringComparison.Ordinal))
            {
                var id = Guid.Parse(relativePath["sprk_matters(".Length..relativePath.IndexOf(')')]);
                return Matters.TryGetValue(id, out var column)
                    ? Ok(column is null ? "{}" : JsonSerializer.Serialize(new Dictionary<string, string> { ["sprk_recordsummary"] = column }))
                    : Task.FromResult(DataverseUserResponse.Fail(404, "DATAVERSE_NOT_FOUND", "not found"));
            }

            throw new InvalidOperationException("Unscripted Dataverse read: " + relativePath);
        }

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken)
        {
            _patches.Enqueue((relativePath, _accessor?.HttpContext?.Request.Headers.Authorization.ToString()));
            if (PatchTokenExchangeFails)
            {
                return Task.FromResult(TokenExchangeFailed());
            }

            if (PatchFails)
            {
                return Task.FromResult(DataverseUserResponse.Fail(500, "DATAVERSE_ERROR", "write failed"));
            }

            var id = Guid.Parse(relativePath["sprk_matters(".Length..relativePath.IndexOf(')')]);
            using var body = JsonDocument.Parse(jsonBody);
            Matters[id] = body.RootElement.GetProperty("sprk_recordsummary").GetString();
            return Task.FromResult(DataverseUserResponse.Ok(204, null));
        }

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException("A Binding run posts nothing.");

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw new NotSupportedException("A Binding run posts nothing.");

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new NotSupportedException("A Binding run deletes nothing.");

        private static Task<DataverseUserResponse> Ok(string json) =>
            Task.FromResult(DataverseUserResponse.Ok(200, JsonDocument.Parse(json).RootElement.Clone()));
    }

    /// <summary>The rights probe's substitution point: scripted rights per record, the caller's Dataverse user per token; records each question.</summary>
    internal sealed class RightsProbe()
        : CallerRecordAccessProbe(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        private readonly ConcurrentDictionary<Guid, AccessRights> _rights = new();
        private readonly ConcurrentQueue<(string? Token, string EntitySet, Guid RecordId)> _questions = new();

        public IReadOnlyList<(string? Token, string EntitySet, Guid RecordId)> Questions => _questions.ToList();

        public void Grant(Guid recordId, AccessRights rights) => _rights[recordId] = rights;

        public override Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            _questions.Enqueue((callerBearerToken, entitySet, recordId));
            return Task.FromResult(_rights.TryGetValue(recordId, out var rights) ? rights : AccessRights.None);
        }

        public override Task<Guid?> GetCallerSystemUserIdAsync(string? callerBearerToken, CancellationToken ct = default)
        {
            foreach (var oid in new[] { CallerOid, OtherOid })
            {
                if (callerBearerToken is not null && callerBearerToken.Contains(oid, StringComparison.Ordinal))
                {
                    return Task.FromResult<Guid?>(SystemUserOf(oid));
                }
            }

            return Task.FromResult<Guid?>(null);
        }
    }

    /// <summary>The narrate Action's catalog read is substituted, so no token is ever asked for.</summary>
    private sealed class NoTokenCredential : Azure.Core.TokenCredential
    {
        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The catalog read is substituted.");

        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The catalog read is substituted.");
    }

    /// <summary><see cref="IInsightsAi"/> with the production <see cref="RecordTopicReader"/> behind the read member (the results read).</summary>
    private sealed class ReaderInsights(RecordTopicReader reader) : IInsightsAi
    {
        public Task<RecordTopicReadResult> ReadRecordTopicAsCallerAsync(
            HttpContext http, string topicName, string hostEntity, Guid recordId, CancellationToken cancellationToken = default) =>
            reader.ReadAsync(http, topicName, hostEntity, recordId, cancellationToken);

        public Task<InsightsAgentResult> AnswerQuestionAsync(InsightsAgentRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<InsightsIngestResult> RunIngestAsync(InsightsIngestRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ReadOnlyMemory<float>> EmbedTextAsync(string text, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<InsightsSearchFacadeResult> SearchAsync(InsightsSearchFacadeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AssistantQueryFacadeResult> AssistantQueryAsync(AssistantQueryFacadeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<AssistantQueryChunk> AssistantQueryStreamAsync(AssistantQueryFacadeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
