using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Onboarding.StageStartWorld;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>
/// Starting a stage of an import batch (spaarke-data-onboarding-r1 task 042, <c>notes/042-stage-start.md</c>): what refuses it, what is written
/// and in which order, who is recorded, and what becomes of the run when the start, or a write before it, goes wrong.
/// </summary>
public sealed class OnboardingStageStartServiceTests
{
    private const int Queued = 0, Running = 1, Completed = 2, Failed = 3;
    private static readonly string[] WholeStart = ["create sprk_processingjob", "update sprk_importbatch", "start"];

    // ---- the start ----

    [Theory(DisplayName = "042: a start records the run and the person, then writes the batch, then starts the job once with these ids")]
    [InlineData("extract", ImportBatchStatus.Draft)]
    [InlineData("extract", ImportBatchStatus.Staged)]
    [InlineData("profile", ImportBatchStatus.Staged)]
    [InlineData("map", ImportBatchStatus.Staged)]
    [InlineData("validate", ImportBatchStatus.Staged)]
    public async Task AStart_RecordsFirst_ThenStartsOnce(string stage, ImportBatchStatus from)
    {
        var world = new StageStartWorld(from);

        var result = await world.StartAsync(stage);

        var run = ImportBatchStageRuns.RunIdFor(Batch, stage, 1);
        result.Should().Be(new OnboardingStageStartResult(OnboardingStageStartOutcome.Accepted, run, Execution, IsConfirmed: true));
        world.Steps.Should().Equal(WholeStart);
        world.Status.Should().Be(ImportBatchStatus.Staged);
        world.BatchRow.GetAttributeValue<EntityReference>("sprk_stagedby").Id.Should().Be(Caller);
        world.BatchRow.GetAttributeValue<EntityReference>("sprk_triggerpolicyrequestedby").Id.Should().Be(Another, "the start never writes who asked for the policy");
        var row = world.Row(Runs, run);
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(Caller);
        row.GetAttributeValue<EntityReference>("sprk_initiatedby").Id.Should().Be(Caller);
        row.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", Team));
        row.Contains("sprk_payload").Should().BeFalse();
        world.Run(run).Should().Be((Queued, null));
        using var body = JsonDocument.Parse(world.Azure.Bodies.Single());
        body.RootElement.GetProperty("containers")[0].GetProperty("args").EnumerateArray().Select(a => a.GetString())
            .Should().Equal("--stage", stage, "--batch", Batch.ToString("D"), "--correlation-id", run.ToString("D"));
    }

    [Theory(DisplayName = "042: a Validated batch goes back to Staged and loses its validation; the next attempt gets the next number")]
    [InlineData("extract")]
    [InlineData("map")]
    [InlineData("validate")]
    public async Task OnAValidatedBatch_TheValidationIsCleared(string stage)
    {
        var world = new StageStartWorld();
        world.Validate();
        world.AddRun(stage, 1, Completed);

        var result = await world.StartAsync(stage);

        result.RunId.Should().Be(ImportBatchStageRuns.RunIdFor(Batch, stage, 2));
        world.Status.Should().Be(ImportBatchStatus.Staged);
        world.BatchRow.GetAttributeValue<object>("sprk_reporthash").Should().BeNull();
        world.BatchRow.GetAttributeValue<object>("sprk_mappingversion").Should().BeNull();
        world.BatchRow.GetAttributeValue<object>("sprk_triggerpolicy").Should().BeNull();
    }

    [Fact(DisplayName = "042: an extract on an Approved batch, with voidApproval, clears the approval and the run names it")]
    public async Task OnAnApprovedBatch_TheRunNamesTheVoidedApproval()
    {
        var world = new StageStartWorld();
        world.Approve();

        var result = await world.StartAsync("extract", voidApproval: true);

        result.Outcome.Should().Be(OnboardingStageStartOutcome.Accepted);
        ImportBatchStore.ApprovalColumns.Should().OnlyContain(column => world.BatchRow.GetAttributeValue<object>(column) == null);
        using var payload = JsonDocument.Parse(world.Row(Runs, result.RunId!.Value).GetAttributeValue<string>("sprk_payload"));
        var voided = payload.RootElement.GetProperty("voidedApproval");
        voided.GetProperty("decisionRecordId").GetGuid().Should().Be(Approval);
        voided.GetProperty("reportHash").GetString().Should().Be("aaaa");
        voided.GetProperty("triggerPolicyHash").GetString().Should().Be("bbbb");
        voided.GetProperty("mappingVersion").GetInt32().Should().Be(4);
    }

    [Fact(DisplayName = "042: voidApproval on a batch that is not Approved changes nothing and is no error")]
    public async Task VoidApproval_OnAnotherBatch_CountsForNothing()
    {
        var world = new StageStartWorld();

        var result = await world.StartAsync("map", voidApproval: true);

        result.Outcome.Should().Be(OnboardingStageStartOutcome.Accepted);
        world.Row(Runs, result.RunId!.Value).Contains("sprk_payload").Should().BeFalse();
    }

    // ---- what refuses it: nothing is written and nothing is started ----

    [Theory(DisplayName = "042: a stage that is not started here, or not on this status, is refused before anything is written")]
    [InlineData("load", ImportBatchStatus.Approved, OnboardingStageStartOutcome.UnknownStage)]
    [InlineData("rollback", ImportBatchStatus.Staged, OnboardingStageStartOutcome.UnknownStage)]
    [InlineData("Extract", ImportBatchStatus.Staged, OnboardingStageStartOutcome.UnknownStage)]
    [InlineData("noop", ImportBatchStatus.Staged, OnboardingStageStartOutcome.UnknownStage)]
    [InlineData("map", ImportBatchStatus.Draft, OnboardingStageStartOutcome.WrongState)]
    [InlineData("profile", ImportBatchStatus.Validated, OnboardingStageStartOutcome.WrongState)]
    [InlineData("map", ImportBatchStatus.Approved, OnboardingStageStartOutcome.WrongState)]
    [InlineData("extract", ImportBatchStatus.Approved, OnboardingStageStartOutcome.ApprovalWouldBeVoided)]
    [InlineData("extract", ImportBatchStatus.Loading, OnboardingStageStartOutcome.WrongState)]
    [InlineData("extract", null, OnboardingStageStartOutcome.WrongState)]
    public async Task AnotherStageOrStatus_IsRefused(string stage, ImportBatchStatus? status, OnboardingStageStartOutcome expected) =>
        await RefusesAsync(new StageStartWorld(status), stage, expected);

    [Fact(DisplayName = "042: without the job, or without the batch, nothing is written")]
    public async Task WithoutTheJobOrTheBatch_NothingIsWritten()
    {
        var world = new StageStartWorld();
        world.Options.JobResourceId = " ";
        await RefusesAsync(world, "extract", OnboardingStageStartOutcome.NotConfigured);

        world = new StageStartWorld();
        world.Remove(Batches, Batch);
        await RefusesAsync(world, "extract", OnboardingStageStartOutcome.NotFound);
    }

    [Theory(DisplayName = "042: while the migration user holds the rollback role, or that cannot be told, no stage starts")]
    [InlineData("own")]
    [InlineData("team")]
    [InlineData("other-case")]
    [InlineData("fault")]
    [InlineData("hidden")]
    [InlineData("no-role")]
    [InlineData("not-configured")]
    public async Task TheRollbackRole_RefusesEveryStage(string how)
    {
        foreach (var stage in ImportBatchStageStarts.Stages)
        {
            var world = new StageStartWorld();
            var role = Guid.NewGuid();
            world.Roles[role] = how == "other-case" ? "SPAARKE ONBOARDING ROLLBACK" : RollbackRole.Name;
            switch (how)
            {
                case "own" or "other-case": world.OwnRoles.Add(role); break;
                case "team": world.TeamRoles[Guid.NewGuid()] = []; world.TeamRoles[Guid.NewGuid()] = [role]; break;
                case "fault": world.Before = (_, table) => { if (table == "teammembership") throw new TimeoutException("slow"); }; break;
                case "hidden": world.HiddenRoles.Add(world.OwnRoles[0]); break;
                case "no-role": world.OwnRoles.Clear(); break;
                default: world.Options.MigrationApplicationUserId = null; break;
            }

            await RefusesAsync(world, stage, OnboardingStageStartOutcome.RollbackRoleHeld);
        }
    }

    [Fact(DisplayName = "042 (control): other roles, of the user and of its teams, refuse nothing")]
    public async Task OtherRoles_RefuseNothing()
    {
        var world = new StageStartWorld();
        var other = Guid.NewGuid();
        world.Roles[other] = "Spaarke Onboarding Rollback Reader";
        world.TeamRoles[Guid.NewGuid()] = [other];

        (await world.StartAsync()).Outcome.Should().Be(OnboardingStageStartOutcome.Accepted);
    }

    [Fact(DisplayName = "042: a refused owner is answered as such; no run and no start")]
    public async Task WithoutAnOwner_NothingIsWritten()
    {
        var world = new StageStartWorld { Owner = new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, "record_owner_unresolved", "none") };

        await RefusesAsync(world, "extract", OnboardingStageStartOutcome.OwnerUnresolved);
    }

    [Theory(DisplayName = "042: a read that fails before the run is created refuses the start")]
    [InlineData("read", Batches)]
    [InlineData("list", Runs)]
    [InlineData("create", Runs)]
    public async Task AFaultBeforeTheRun_WritesNothing(string call, string table)
    {
        var world = new StageStartWorld();
        world.Before = (c, t) => { if (c == call && t == table) throw new TimeoutException("slow"); };

        await RefusesAsync(world, "extract", OnboardingStageStartOutcome.Unavailable);
    }

    [Fact(DisplayName = "042: runs with a gap in their attempts, or as many as can be judged, refuse the start")]
    public async Task UnclearOrTooManyRuns_Refuse()
    {
        var world = new StageStartWorld();
        world.AddRun("profile", 2, Completed);
        await RefusesAsync(world, "extract", OnboardingStageStartOutcome.RunsUnclear);

        world = new StageStartWorld();
        for (var attempt = 1; attempt <= ImportBatchStageRuns.MaxRunsPerStage; attempt++)
        {
            world.AddRun("map", attempt, Completed);
        }

        await RefusesAsync(world, "extract", OnboardingStageStartOutcome.RunsUnclear);
    }

    // ---- an open run ----

    public static TheoryData<string, int, double, double?, string?, bool> StillOpen() => new()
    {
        // stage, status, age in minutes, started minutes ago, the state of its execution, whether Azure's list fails
        { "map", Queued, 14.9, null, null, false },
        { "map", Queued, 60, 30, null, false },            // started, and set back to Queued
        { "map", Running, 90, 60, "Running", false },
        { "map", Running, 90, 60, "Processing", false },
        { "map", Running, 90, 60, "SomethingNew", false }, // a state nobody knows
        { "map", Running, 9000, 1499, null, false },       // not found, within 24 hours and one more
        { "map", Running, 9000, null, null, false },       // not found, and when it started is not known
        { "map", Running, 9000, 8000, null, true },        // Azure cannot be read
        { "map", 7, 9000, null, null, false },             // a status nobody knows
        { "load", Queued, 9000, null, null, false },       // a stage that is not started here
        { "load", Running, 9000, 8000, "Succeeded", false },
    };

    [Theory(DisplayName = "042: an open run of any stage that may still work refuses the start and is left as it is")]
    [MemberData(nameof(StillOpen))]
    public async Task ARunThatMayStillWork_Refuses(string stage, int status, double age, double? started, string? execution, bool isFault)
    {
        var world = new StageStartWorld();
        var old = world.AddRun(stage, 1, status, TimeSpan.FromMinutes(age), started is { } s ? TimeSpan.FromMinutes(s) : null);
        if (execution is not null)
        {
            world.Azure.Executions.Add((old, execution));
        }

        if (isFault)
        {
            world.Azure.List = () => FakeAzure.Json(HttpStatusCode.ServiceUnavailable, "{}");
        }

        await RefusesAsync(world, "extract", OnboardingStageStartOutcome.AlreadyRunning);
        world.Run(old).Should().Be((status, null));
    }

    [Theory(DisplayName = "042: a run whose work cannot go on is closed with its own code before the start")]
    [InlineData(Queued, 15, null, null, 43200, ImportBatchStageRuns.NeverStartedCode)]
    [InlineData(Running, 90, 60.0, "Succeeded", 43200, ImportBatchStageRuns.ExecutionEndedCode)]
    [InlineData(Running, 90, 60.0, "Failed", 43200, ImportBatchStageRuns.ExecutionEndedCode)]
    [InlineData(Running, 90, 60.0, "Stopped", 43200, ImportBatchStageRuns.ExecutionEndedCode)]
    [InlineData(Running, 9000, 1501.0, null, 43200, ImportBatchStageRuns.ExecutionNotFoundCode)]
    [InlineData(Running, 9000, 2941.0, null, 172800, ImportBatchStageRuns.ExecutionNotFoundCode)] // a time limit of 48 hours counts
    public async Task ARunThatIsOver_IsClosedFirst(int status, double age, double? started, string? execution, int limit, string code)
    {
        var world = new StageStartWorld();
        world.Azure.ReplicaTimeout = limit;
        var old = world.AddRun("extract", 1, status, TimeSpan.FromMinutes(age), started is { } s ? TimeSpan.FromMinutes(s) : null);
        if (execution is not null)
        {
            world.Azure.Executions.Add((old, execution));
        }

        var result = await world.StartAsync();

        result.RunId.Should().Be(ImportBatchStageRuns.RunIdFor(Batch, "extract", 2), "a new start is a new run");
        world.Run(old).Should().Be((Failed, code));
        world.Steps.Should().Equal(["update sprk_processingjob", .. WholeStart]);
    }

    [Fact(DisplayName = "042: the job's longer time limit is waited for")]
    public async Task ALongerTimeLimit_IsWaitedFor()
    {
        var world = new StageStartWorld();
        world.Azure.ReplicaTimeout = 172800;
        world.AddRun("extract", 1, Running, TimeSpan.FromDays(9), TimeSpan.FromMinutes(2939));

        await RefusesAsync(world, "extract", OnboardingStageStartOutcome.AlreadyRunning);
    }

    [Fact(DisplayName = "042: of two open runs, one that is over is not closed while the other may still work")]
    public async Task WithOneRunThatMayWork_NothingIsClosed()
    {
        var world = new StageStartWorld();
        var over = world.AddRun("extract", 1, Queued, TimeSpan.FromHours(2));
        world.AddRun("map", 1, Queued, TimeSpan.FromMinutes(1));

        await RefusesAsync(world, "extract", OnboardingStageStartOutcome.AlreadyRunning);
        world.Run(over).Should().Be((Queued, null));
    }

    [Fact(DisplayName = "042: a run that is adopted while it is judged is not closed, and nothing starts")]
    public async Task ARunAdoptedMeanwhile_IsNotClosed()
    {
        var world = new StageStartWorld();
        var old = world.AddRun("extract", 1, Queued, TimeSpan.FromHours(2));
        world.Before = (call, table) =>
        {
            if (call == "update" && table == Runs)
            {
                world.Change(Runs, old, ("sprk_status", new OptionSetValue(Running)), ("sprk_starteddate", Now));
            }
        };

        await RefusesAsync(world, "extract", OnboardingStageStartOutcome.AlreadyRunning);
        world.Run(old).Should().Be((Running, null));
    }

    // ---- two at once ----

    [Theory(DisplayName = "042: two starts of a stage at once, by the same or by two persons, make one run and one start; the second changes nothing")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoStartsOfAStage_AreOne(bool isSamePerson)
    {
        var world = new StageStartWorld();
        OnboardingStageStartResult? second = null;
        var isNested = false;
        world.Before = (call, table) =>
        {
            // The second request comes in whole just before the first one writes the batch: it read the runs before the first created its own.
            if (call == "create" && !isNested)
            {
                isNested = true;
                second = world.StartAsync(caller: isSamePerson ? Caller : Another).GetAwaiter().GetResult();
            }
        };

        var first = await world.StartAsync();

        second!.Outcome.Should().Be(OnboardingStageStartOutcome.Accepted);
        first.Should().Be(new OnboardingStageStartResult(OnboardingStageStartOutcome.AlreadyRunning));
        world.RunRows.Should().ContainSingle();
        world.Run(second.RunId!.Value).Should().Be((Queued, null), "the request that did not create the run does not close it");
        world.Steps.Should().Equal(WholeStart);
    }

    [Theory(DisplayName = "042: a whole start that comes between the reads of another one, before or after the first, leaves one start")]
    [InlineData("read", Batches)]
    [InlineData("list", Runs)]
    public async Task AStartBetweenTheReads_LeavesOneStart(string call, string table)
    {
        // The batch is read before its runs: read the other way round, both would be new here, and both would start.
        var world = new StageStartWorld();
        OnboardingStageStartResult? second = null;
        var (isNested, isFirstReadDone) = (false, false);
        world.Before = (c, t) =>
        {
            if (isNested || (c, t) is not ("read", Batches) and not ("list", Runs)) return;
            if ((c, t) == (call, table) && (isFirstReadDone || c == "read"))
            {
                isNested = true;
                second = world.StartAsync(caller: Another).GetAwaiter().GetResult();
            }

            isFirstReadDone = true;
        };

        var first = await world.StartAsync("map");

        second!.Outcome.Should().Be(OnboardingStageStartOutcome.Accepted);
        first.Should().Be(new OnboardingStageStartResult(OnboardingStageStartOutcome.AlreadyRunning));
        world.Azure.Bodies.Should().ContainSingle();
    }

    [Fact(DisplayName = "042: a start reads the batch before its runs")]
    public async Task TheBatch_IsReadBeforeItsRuns()
    {
        var world = new StageStartWorld();
        var reads = new List<string>();
        world.Before = (c, t) => { if ((c is "read" or "list") && (t is Batches or Runs)) reads.Add(t); };

        await world.StartAsync();

        reads.Take(2).Should().Equal(Batches, Runs);
    }

    [Fact(DisplayName = "042: a run whose create landed but whose answer was lost is not started by the request that sent it")]
    public async Task ACreateWithoutAnAnswer_StartsNothing()
    {
        var world = new StageStartWorld();
        world.After = (c, _) => { if (c == "create") throw new TimeoutException("slow"); };

        var result = await world.StartAsync();

        result.Outcome.Should().BeOneOf(OnboardingStageStartOutcome.AlreadyRunning, OnboardingStageStartOutcome.Unavailable);
        world.Azure.Bodies.Should().BeEmpty();
        world.Status.Should().Be(ImportBatchStatus.Staged);
        world.Run(world.RunRows.Single().Id).Should().Be((Queued, null), "the next start closes it after 15 minutes");
    }

    [Fact(DisplayName = "042: two starts of two stages at once: the one that loses the batch closes its own run only, and starts nothing")]
    public async Task TwoStages_TheLoserClosesItsOwnRun()
    {
        var world = new StageStartWorld();
        OnboardingStageStartResult? second = null;
        var isNested = false;
        world.Before = (call, _) =>
        {
            if (call == "create" && !isNested)
            {
                isNested = true;
                second = world.StartAsync("map", caller: Another).GetAwaiter().GetResult();
            }
        };

        var first = await world.StartAsync("extract");

        second!.Outcome.Should().Be(OnboardingStageStartOutcome.Accepted);
        first.Outcome.Should().Be(OnboardingStageStartOutcome.Changed);
        world.Run(first.RunId!.Value).Should().Be((Failed, ImportBatchStageRuns.BatchNotChangedCode));
        world.Run(second.RunId!.Value).Should().Be((Queued, null));
        world.Azure.Bodies.Should().ContainSingle();
        world.BatchRow.GetAttributeValue<EntityReference>("sprk_stagedby").Id.Should().Be(Another);
    }

    // ---- after the run is created ----

    [Theory(DisplayName = "042: a batch write that fails, before or after it landed, closes the run and starts nothing")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFaultOnTheBatchWrite_ClosesTheRun(bool isAfter)
    {
        var world = new StageStartWorld();
        void Throw(string call, string table)
        {
            if (call == "update" && table == Batches) throw new TimeoutException("slow");
        }

        if (isAfter) world.After = Throw; else world.Before = Throw;

        var result = await world.StartAsync();

        result.Outcome.Should().Be(OnboardingStageStartOutcome.Unavailable);
        world.Run(result.RunId!.Value).Should().Be((Failed, ImportBatchStageRuns.StartFailedCode));
        world.Azure.Bodies.Should().BeEmpty();
    }

    [Theory(DisplayName = "042: a start that is not accepted closes the run; the batch stays Staged, with the person, and there is no second start")]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task AFailedStart_ClosesTheRun(HttpStatusCode answer)
    {
        var world = new StageStartWorld();
        world.Validate();
        world.Azure.Start = () => FakeAzure.Json(answer, "{}");

        var result = await world.StartAsync();

        result.Outcome.Should().Be(OnboardingStageStartOutcome.StartFailed);
        world.Run(result.RunId!.Value).Should().Be((Failed, ImportBatchStageRuns.StartFailedCode));
        world.Azure.Bodies.Should().ContainSingle();
        world.Status.Should().Be(ImportBatchStatus.Staged);
        world.BatchRow.GetAttributeValue<EntityReference>("sprk_stagedby").Id.Should().Be(Caller);

        world.Azure.Start = () => FakeAzure.Json(HttpStatusCode.OK, "{}");
        (await world.StartAsync()).RunId.Should().Be(ImportBatchStageRuns.RunIdFor(Batch, "extract", 2), "a new start is a new run");
    }

    [Fact(DisplayName = "042: a start that is answered as failed, though the job took the run, did work")]
    public async Task AFailedAnswer_WithTheRunAdopted_IsAccepted()
    {
        var world = new StageStartWorld();
        world.Azure.OnStart = run => world.Change(Runs, run, ("sprk_status", new OptionSetValue(Running)), ("sprk_starteddate", Now));
        world.Azure.Start = () => FakeAzure.Json(HttpStatusCode.GatewayTimeout, "{}");

        var result = await world.StartAsync();

        result.Should().Be(new OnboardingStageStartResult(OnboardingStageStartOutcome.Accepted, result.RunId, null, IsConfirmed: true));
        world.Run(result.RunId!.Value).Should().Be((Running, null));
    }

    [Fact(DisplayName = "042: a failed start whose run cannot be closed is not confirmed, never failed")]
    public async Task AFailedAnswer_WithTheRunNotClosed_IsNotConfirmed()
    {
        var world = new StageStartWorld();
        world.Before = (call, table) => { if (call == "update" && table == Runs) throw new TimeoutException("slow"); };
        world.Azure.Start = () => FakeAzure.Json(HttpStatusCode.GatewayTimeout, "{}");

        var result = await world.StartAsync();

        result.Should().Be(new OnboardingStageStartResult(OnboardingStageStartOutcome.Accepted, result.RunId, null, IsConfirmed: false));
        world.Run(result.RunId!.Value).Should().Be((Queued, null));
    }

    [Fact(DisplayName = "042: a start that Azure accepted and whose execution is not found is not confirmed; its run stays Queued")]
    public async Task AnAcceptedStart_WithoutItsExecution_IsNotConfirmed()
    {
        var world = new StageStartWorld();
        world.Azure.Start = () => FakeAzure.Json(HttpStatusCode.Accepted, "");

        var result = await world.StartAsync();

        result.Should().Be(new OnboardingStageStartResult(OnboardingStageStartOutcome.Accepted, result.RunId, null, IsConfirmed: false));
        world.Run(result.RunId!.Value).Should().Be((Queued, null));
        world.Azure.Bodies.Should().ContainSingle();
    }

    [Fact(DisplayName = "042: a request that is given up after its run was created is carried to its end; one given up before writes nothing")]
    public async Task ACancelledRequest_LeavesNoRunBehind()
    {
        using var gone = new CancellationTokenSource();
        var world = new StageStartWorld();
        world.After = (call, _) => { if (call == "create") gone.Cancel(); };

        (await world.StartAsync(ct: gone.Token)).Outcome.Should().Be(OnboardingStageStartOutcome.Accepted);
        world.Steps.Should().Equal(WholeStart);

        world = new StageStartWorld();
        await ((Func<Task>)(() => world.StartAsync(ct: gone.Token))).Should().ThrowAsync<OperationCanceledException>();
        world.Steps.Should().BeEmpty();
    }

    [Theory(DisplayName = "042: the migration user's setting is a user id or empty; the failure names the setting, not the value")]
    [InlineData(null, true)]
    [InlineData("04200000-0000-4000-8000-0000000000d1", true)]
    [InlineData("00000000-0000-0000-0000-000000000000", false)]
    [InlineData("not-a-user", false)]
    public void TheMigrationUser_IsAnIdOrEmpty(string? value, bool isValid)
    {
        var result = new OnboardingAdminOptionsValidator().Validate(null, new OnboardingAdminOptions { MigrationApplicationUserId = value });

        result.Succeeded.Should().Be(isValid);
        if (!isValid)
        {
            result.FailureMessage.Should().Contain("OnboardingAdmin:MigrationApplicationUserId").And.NotContain(value!);
        }
    }

    // ---- the person ----

    [Fact(DisplayName = "042: only a granted decision that names a person starts a stage")]
    public async Task WithoutAGrant_NobodyStarts()
    {
        foreach (var decision in new[]
                 {
                     new OnboardingCapabilityDecision(Caller, OnboardingCapabilityReason.NotAMember),
                     new OnboardingCapabilityDecision(null, OnboardingCapabilityReason.Granted),
                     new OnboardingCapabilityDecision(Guid.Empty, OnboardingCapabilityReason.Granted),
                 })
        {
            var world = new StageStartWorld();
            await ((Func<Task>)(() => world.Service().StartAsync(Batch, "extract", false, decision, CancellationToken.None))).Should().ThrowAsync<ArgumentException>();
            world.Steps.Should().BeEmpty();
        }
    }

    [Fact(DisplayName = "042: the service takes no owner and no person beside the decision")]
    public void TheService_TakesNoOwner() =>
        typeof(OnboardingStageStartService).GetMethods().Where(m => m.DeclaringType == typeof(OnboardingStageStartService))
            .SelectMany(m => m.GetParameters()).Select(p => (p.Name, p.ParameterType)).Should().Equal(
                ("batchId", typeof(Guid)), ("stage", typeof(string)), ("voidApproval", typeof(bool)),
                ("caller", typeof(OnboardingCapabilityDecision)), ("ct", typeof(CancellationToken)));

    private static async Task RefusesAsync(StageStartWorld world, string stage, OnboardingStageStartOutcome expected)
    {
        var version = world.RunRows.Select(run => run.RowVersion).ToList();

        var result = await world.StartAsync(stage);

        result.Should().Be(new OnboardingStageStartResult(expected));
        world.Steps.Should().BeEmpty();
        world.Azure.Bodies.Should().BeEmpty();
        world.RunRows.Should().HaveSameCount(version);
    }
}
