using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;
using Runs = Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.DurableRuns;

/// <summary>
/// The workflow runner's job (spaarke-ai-platform-consolidation-r1 task 063h, FR-25): a run from its row through its steps to its end, and every
/// way it stops. What is real and what is not: <see cref="DurableRunWorld"/>. The access rules have their own tests
/// (<c>tests/integration/auth/Ai/DurableRunAccessTests.cs</c>).
/// </summary>
public sealed class DurableRunJobHandlerTests : IDisposable
{
    private const int Pending = (int)ProcessingJobStatus.Pending;
    private const int InProgress = (int)ProcessingJobStatus.InProgress;
    private const int Completed = (int)ProcessingJobStatus.Completed;
    private const int Failed = (int)ProcessingJobStatus.Failed;
    private const int Cancelled = (int)ProcessingJobStatus.Cancelled;

    private static readonly DurableStepDefinition[] WithEngineStep = [new("read"), new("engine", DurableStepKind.ExternalJob), new("report")];

    private DurableRunWorld _world = new();

    public void Dispose() => _world.Dispose();

    // ---- From start to end ------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "063h: a run goes from its row through an outside step to Completed; the delivery that meets the wait ends, and the next one goes on from the recorded result")]
    public async Task Process_WithAWait_ResumesAndCompletes()
    {
        Use(WithEngineStep);
        var runId = await _world.StartAsync();
        _world.SeedRecord(runId, RunInputContext.Serialize([DurableRunWorld.DocumentA, DurableRunWorld.DocumentB], null));

        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Completed);

        _world.Workflow.Ran.Should().Equal("read", "engine");
        _world.Status(runId).Should().Be(InProgress);
        _world.Run(runId).GetAttributeValue<string>("sprk_currentstage").Should().Be("engine");
        _world.Run(runId).GetAttributeValue<string>("sprk_engineexecutionid").Should().Be("engine-engine");
        _world.State(runId).Awaiting.Should().BeEquivalentTo(new { Step = "engine", Dispatched = true });
        ((IDurableRunState)_world.State(runId)).Claim.Should().BeNull("the delivery released the run");

        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Completed);
        _world.Workflow.Ran.Should().Equal(["read", "engine"], "the result is not there yet");

        var engineRecord = new StepResultReference("record", Guid.NewGuid().ToString("D"));
        (await _world.RecordExternalResult(runId, "engine", engineRecord)).Should().Be(DurableExternalResultOutcome.Stored);
        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Completed);

        _world.Workflow.Ran.Should().Equal("read", "engine", "report");
        _world.Workflow.Contexts[^1].CompletedSteps.Should().BeEquivalentTo(new Dictionary<string, StepResultReference>
        {
            ["read"] = ScriptedWorkflow.FileOf(runId, "read"),
            ["engine"] = engineRecord,
        });
        _world.Workflow.Contexts[^1].Identity.Should().Be(new RunIdentity(DurableRunWorld.Starter, null));
        _world.Workflow.Contexts.Should().OnlyContain(c => c.DocumentIds.SequenceEqual(new[] { DurableRunWorld.DocumentA, DurableRunWorld.DocumentB }));
        _world.Status(runId).Should().Be(Completed);
        _world.Run(runId).GetAttributeValue<DateTime>("sprk_completeddate").Should().Be(_world.Time.GetUtcNow().UtcDateTime);
        ((IDurableRunState)_world.State(runId)).Claim.Should().BeNull();
        var record = _world.Rows.Row(Runs.RunEntity, runId)!;
        record.GetAttributeValue<OptionSetValue>(Runs.StatusColumn).Value.Should().Be(Runs.ToRunOption(PlaybookRunState.Completed));
    }

    [Fact(DisplayName = "063h: a run without a record ends the same, and no record is made for it")]
    public async Task Process_WithoutARecord_Completes()
    {
        var runId = await _world.StartAsync();

        await _world.Deliver(runId);

        _world.Status(runId).Should().Be(Completed);
        _world.Rows.Row(Runs.RunEntity, runId).Should().BeNull();

        using var bare = new DurableRunWorld();
        var other = await bare.StartAsync();
        await bare.Deliver(other, withRecords: false);
        bare.Status(other).Should().Be(Completed, "the run records are optional");
    }

    [Fact(DisplayName = "063h: a job delivered twice, and a job after a delivery that stopped between two steps, run no step twice")]
    public async Task Process_DeliveredAgain_RunsNoStepTwice()
    {
        var runId = await _world.StartAsync();
        var fail = true;
        _world.Workflow.Steps["compare"] = context => fail
            ? throw new InvalidOperationException("SECRET-TEXT")
            : DurableStepOutcome.Completed(ScriptedWorkflow.FileOf(context.RunId, "compare"));

        var first = await _world.Deliver(runId);
        first.Status.Should().Be(JobStatus.Failed);
        first.ErrorMessage.Should().Be("durable.processing_failed");
        _world.Status(runId).Should().Be(InProgress);

        fail = false;
        await _world.Deliver(runId);
        await _world.Deliver(runId);

        _world.Workflow.Ran.Should().Equal("read", "compare", "compare", "report");
        _world.Status(runId).Should().Be(Completed);
        _world.Logs.AllText().Should().NotContain("SECRET-TEXT");
    }

    [Fact(DisplayName = "063h: a step that is started again after an ended wait gets the next attempt; one whose start was not recorded keeps its own")]
    public async Task Process_ExternalStep_AttemptNumbers()
    {
        Use([new("engine", DurableStepKind.ExternalJob)]);
        var runId = await _world.StartAsync();
        var fail = true;
        _world.Workflow.Steps["engine"] = _ => fail ? throw new InvalidOperationException() : DurableStepOutcome.Waiting(DurableWaitKind.ExternalJob, "engine-engine");

        await _world.Deliver(runId);
        fail = false;
        await _world.Deliver(runId);

        _world.Workflow.Contexts.Select(c => c.Attempt).Should().Equal(1, 1);
        var state = _world.State(runId);
        state.EndWait();
        state.BeginExternalStep("engine", _world.Time.GetUtcNow()).Should().Be(2);
    }

    // ---- Cancel and switch ------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "063h: a cancel asked for while a step runs drops that step's result and ends the run Cancelled before the next step")]
    public async Task Process_CancelDuringAStep_EndsTheRun()
    {
        var runId = await _world.StartAsync();
        _world.SeedRecord(runId, RunInputContext.Serialize([DurableRunWorld.DocumentA, DurableRunWorld.DocumentB], null));
        _world.Workflow.Steps["compare"] = context =>
        {
            _world.RequestCancel(runId);
            return DurableStepOutcome.Completed(ScriptedWorkflow.FileOf(context.RunId, "compare"));
        };

        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Completed);

        _world.Workflow.Ran.Should().Equal("read", "compare");
        _world.Status(runId).Should().Be(Cancelled);
        _world.State(runId).Results.Keys.Should().Equal("read");
        _world.Rows.Row(Runs.RunEntity, runId)!.GetAttributeValue<OptionSetValue>(Runs.StatusColumn).Value
            .Should().Be(Runs.ToRunOption(PlaybookRunState.Cancelled));
    }

    [Fact(DisplayName = "063h: a cancel asked for during a wait ends the run at its next delivery, with no step and no access question")]
    public async Task Process_CancelDuringAWait_EndsTheRun()
    {
        Use(WithEngineStep);
        var runId = await _world.StartAsync();
        await _world.Deliver(runId);
        _world.RequestCancel(runId);
        var asked = _world.Asked.Count;

        await _world.Deliver(runId);

        _world.Status(runId).Should().Be(Cancelled);
        _world.State(runId).Awaiting.Should().BeNull();
        _world.Workflow.Ran.Should().Equal("read", "engine");
        _world.Asked.Should().HaveCount(asked);
    }

    [Theory(DisplayName = "063h: a workflow that is switched off, or not named in the settings, is held before its step; switched on, the run goes on where it was")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Process_SwitchedOff_Holds(bool named)
    {
        var runId = await _world.StartAsync();
        _world.Workflow.Steps["read"] = context =>
        {
            if (named)
            {
                _world.Options.CurrentValue.Workflows[DurableRunWorld.WorkflowKey].Enabled = false;
            }
            else
            {
                _world.Options.CurrentValue.Workflows.Clear();
            }

            return DurableStepOutcome.Completed(ScriptedWorkflow.FileOf(context.RunId, "read"));
        };

        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Poisoned);

        AssertHeld(runId, "compare", "durable.workflow_disabled");
        _world.Workflow.Ran.Should().Equal("read");

        _world.Options.CurrentValue.Workflows["COMPARE"] = new DurableWorkflowSwitch { Enabled = true };
        await _world.Deliver(runId);
        _world.Workflow.Ran.Should().Equal("read", "compare", "report");
        _world.Status(runId).Should().Be(Completed);
        _world.ErrorCode(runId).Should().BeNull("the hold is over");
    }

    // ---- What a step may answer -------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "063h: a step that answers outside its declaration holds the run with a contract code")]
    [InlineData("fan-out", "durable.step_contract")]
    [InlineData("wait-until", "durable.step_contract")]
    [InlineData("wait-of-an-inline-step", "durable.step_contract")]
    [InlineData("hold-code-with-text", "durable.step_contract")]
    [InlineData("hold-code-with-a-document", "durable.step_contract")]
    [InlineData("hold-code-too-long", "durable.step_contract")]
    [InlineData("hold", "compare.needs_attention")]
    public async Task Process_OtherAnswers_Hold(string answer, string code)
    {
        var runId = await _world.StartAsync();
        _world.Workflow.Steps["read"] = _ => answer switch
        {
            "fan-out" => DurableStepOutcome.FanOut(["a", "b"]),
            "wait-until" => DurableStepOutcome.WaitUntil(_world.Time.GetUtcNow().AddHours(1)),
            "wait-of-an-inline-step" => DurableStepOutcome.Waiting(DurableWaitKind.ExternalJob, "x"),
            "hold-code-with-text" => DurableStepOutcome.Held("the document says so"),
            "hold-code-with-a-document" => DurableStepOutcome.Held($"d{DurableRunWorld.DocumentA:N}"),
            "hold-code-too-long" => DurableStepOutcome.Held(new string('c', 51)),
            _ => DurableStepOutcome.Held("compare.needs_attention"),
        };

        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Poisoned);

        AssertHeld(runId, "read", code);
    }

    [Theory(DisplayName = "063h: a wait of another kind, without an id, or whose id has spaces or a document in it holds the run; nothing of it is stored")]
    [InlineData("other-kind")]
    [InlineData("no-id")]
    [InlineData("text")]
    [InlineData("document")]
    public async Task Process_WaitOutsideTheContract_Holds(string wait)
    {
        Use([new("engine", DurableStepKind.ExternalJob)]);
        var runId = await _world.StartAsync();
        _world.Workflow.Steps["engine"] = _ => wait switch
        {
            "other-kind" => DurableStepOutcome.Waiting(DurableWaitKind.PersonDecision, "x"),
            "no-id" => DurableStepOutcome.Waiting(DurableWaitKind.ExternalJob, null),
            "text" => DurableStepOutcome.Waiting(DurableWaitKind.ExternalJob, "some words"),
            _ => DurableStepOutcome.Waiting(DurableWaitKind.ExternalJob, $"job-{DurableRunWorld.DocumentB:D}"),
        };

        await _world.Deliver(runId);

        AssertHeld(runId, "engine", "durable.step_contract");
        _world.Run(runId).Contains("sprk_engineexecutionid").Should().BeFalse();
    }

    [Theory(DisplayName = "063h: a result that is not an accepted reference holds the run; the value is neither stored nor logged")]
    [InlineData("file", "durable-runs/{run}/../SECRET-NAME")]
    [InlineData("file", "durable-runs/0000000000004000800000000000beef/read.json")]
    [InlineData("file", "durable-runs/{run}/SECRET-NAME.docx")]
    [InlineData("note", "SECRET-NAME")]
    public async Task Process_ResultOutsideTheContract_Holds(string kind, string reference)
    {
        var runId = await _world.StartAsync();
        var value = reference.Replace("{run}", runId.ToString("N"), StringComparison.Ordinal);
        _world.Workflow.Steps["read"] = _ => DurableStepOutcome.Completed(new StepResultReference(kind, value));

        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Poisoned);

        AssertHeld(runId, "read", "durable.result_not_accepted");
        _world.State(runId).Results.Should().BeEmpty();
        string.Join("\n", _world.Rows.ConditionalUpdates.SelectMany(u => u.Fields.Values)).Should().NotContain(value);
        _world.Logs.AllText().Should().NotContain(value).And.NotContain("SECRET-NAME");
    }

    [Fact(DisplayName = "063h: a delivery that another one took the run over from during a step stores nothing of that step and writes nothing more")]
    public async Task Process_TakenOverDuringAStep_StoresNothing()
    {
        var runId = await _world.StartAsync();
        var writes = -1;
        _world.Workflow.Steps["read"] = context =>
        {
            _world.SetClaim(runId, "another delivery");
            writes = _world.Rows.ConditionalUpdates.Count;
            return DurableStepOutcome.Completed(ScriptedWorkflow.FileOf(context.RunId, "read"));
        };

        (await _world.Deliver(runId, final: true)).Status.Should().Be(JobStatus.Poisoned);

        _world.Rows.ConditionalUpdates.Should().HaveCount(writes);
        var state = _world.State(runId);
        state.Completed.Should().BeEmpty();
        state.Results.Should().BeEmpty();
        state.Held.Should().BeNull();
        ((IDurableRunState)state).Claim!.Owner.Should().Be("another delivery");
        _world.Workflow.Ran.Should().Equal("read");
    }

    // ---- Rows and payloads that are not this job's --------------------------------------------------------------------------------------

    [Theory(DisplayName = "063h: a row that names a service request, has another job type or harness key, or has a state of another shape is refused without a write")]
    [InlineData("request")]
    [InlineData("job-type")]
    [InlineData("harness-key")]
    [InlineData("no-harness-key")]
    [InlineData("state")]
    public async Task Process_AnotherRow_IsPoisonedWithoutAWrite(string kind)
    {
        var runId = await _world.StartAsync();
        _world.Rows.ChangeBehindTheBack(DurableRunWorld.RunTable, runId, kind switch
        {
            "request" => new() { ["sprk_servicerequest"] = new EntityReference("sprk_servicerequest", Guid.NewGuid()) },
            "job-type" => new() { ["sprk_jobtype"] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation) },
            "harness-key" => new() { ["sprk_harnesskey"] = "wf:other" },
            "no-harness-key" => new() { ["sprk_harnesskey"] = DBNull.Value },
            _ => new() { ["sprk_stagestatus"] = """{"completed":{"read":true}}""" },
        });

        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Poisoned);

        _world.Rows.ConditionalUpdates.Should().BeEmpty();
        _world.Workflow.Ran.Should().BeEmpty();
        _world.Asked.Should().BeEmpty();
    }

    [Theory(DisplayName = "063h: a job whose workflow is not registered, or that has no run id or key, is refused before the row is read")]
    [InlineData("""{"runId":"1a5e063a-0000-4000-8000-000000000001","harnessKey":"wf:unknown"}""")]
    [InlineData("""{"runId":"1a5e063a-0000-4000-8000-000000000001","harnessKey":"compare"}""")]
    [InlineData("""{"runId":"1a5e063a-0000-4000-8000-000000000001"}""")]
    [InlineData("""{"harnessKey":"wf:compare"}""")]
    [InlineData("""[]""")]
    public async Task Process_AnotherPayload_IsPoisoned(string payload)
    {
        var job = DurableRunJobHandler.CreateJob(Guid.NewGuid(), DurableRunWorld.HarnessKey, DurableRunWorld.Correlation);
        job.Payload = JsonDocument.Parse(payload);

        (await _world.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Poisoned);

        _world.Entities.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "063h: a run that is gone, or ended, is done: nothing is written and no step runs")]
    public async Task Process_GoneOrEnded_DoesNothing()
    {
        (await _world.Deliver(Guid.NewGuid())).Status.Should().Be(JobStatus.Completed);

        var runId = await _world.StartAsync();
        _world.Rows.ChangeBehindTheBack(DurableRunWorld.RunTable, runId, new() { ["sprk_status"] = new OptionSetValue(Failed) });
        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Completed);

        _world.Rows.ConditionalUpdates.Should().BeEmpty();
        _world.Workflow.Ran.Should().BeEmpty();
    }

    // ---- A stored state the run cannot go on from ---------------------------------------------------------------------------------------

    [Theory(DisplayName = "063h: a stored document list that is empty, has eleven documents or one twice, a stored run without a starter and a stored result of another shape hold the run; no document is asked about")]
    [InlineData("empty")]
    [InlineData("eleven")]
    [InlineData("twice")]
    [InlineData("no-starter")]
    [InlineData("result")]
    public async Task Process_StateNotSound_Holds(string kind)
    {
        var runId = await _world.StartAsync();
        var json = _world.Run(runId).GetAttributeValue<string>("sprk_stagestatus");
        Guid[] documents = kind switch
        {
            "empty" => [],
            "eleven" => Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray(),
            "twice" => [DurableRunWorld.DocumentA, DurableRunWorld.DocumentA],
            _ => [DurableRunWorld.DocumentA],
        };
        var stored = new DurableRunState(runId, kind == "no-starter" ? Guid.Empty : DurableRunWorld.Starter, documents).Serialize(runId);
        if (kind == "result")
        {
            stored = stored[..^1] + ""","completed":["read"],"results":{"read":{"kind":"file","reference":"durable-runs/../x"}}}""";
        }

        stored.Should().NotBe(json);
        _world.Rows.ChangeBehindTheBack(DurableRunWorld.RunTable, runId, new() { ["sprk_stagestatus"] = stored });

        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Poisoned);

        _world.ErrorCode(runId).Should().Be("durable.state_not_sound");
        _world.Status(runId).Should().Be(Pending);
        _world.Asked.Should().BeEmpty();
        _world.Workflow.Ran.Should().BeEmpty();
    }

    // ---- Arguments ----------------------------------------------------------------------------------------------------------------------

    private static readonly RunArgumentSchema Arguments = new("test",
    [
        new("mode", RunArgumentType.Token, Required: true),
        new("limit", RunArgumentType.Integer) { Min = 1, Max = 9 },
        new("strict", RunArgumentType.Boolean),
        new("since", RunArgumentType.IsoDateTime),
    ]);

    [Fact(DisplayName = "063h: a step gets the arguments of the run's record; a missing optional one is accepted, and every delivery keeps the hash of the first")]
    public async Task Arguments_FromTheRecord()
    {
        Use(WithEngineStep, Arguments);
        var runId = await _world.StartAsync();
        _world.SeedRecord(runId, Input("""{"mode":{"type":"token","value":"full"},"limit":{"type":"integer","value":4},"strict":{"type":"boolean","value":true}}"""));

        await _world.Deliver(runId);

        var given = _world.Workflow.Contexts[0].Arguments;
        given.ToArgumentsJson().Should().Contain("full").And.Contain("4");
        var hash = _world.State(runId).ArgumentsHash;
        hash.Should().MatchRegex("^[0-9a-f]{64}$");

        await _world.RecordExternalResult(runId, "engine", new("record", Guid.NewGuid().ToString("D")));
        await _world.Deliver(runId);
        _world.Status(runId).Should().Be(Completed);
        _world.State(runId).ArgumentsHash.Should().Be(hash);
    }

    [Fact(DisplayName = "063h: arguments that differ from the ones the run first ran with hold it")]
    public async Task Arguments_Changed_Hold()
    {
        Use(WithEngineStep, Arguments);
        var runId = await _world.StartAsync();
        _world.SeedRecord(runId, Input("""{"mode":{"type":"token","value":"full"}}"""));
        await _world.Deliver(runId);
        await _world.RecordExternalResult(runId, "engine", new("record", Guid.NewGuid().ToString("D")));
        _world.SeedRecord(runId, Input("""{"mode":{"type":"token","value":"short"}}"""));

        await _world.Deliver(runId);

        AssertHeld(runId, "report", "durable.arguments_changed");
        _world.Workflow.Ran.Should().Equal("read", "engine");
    }

    public static TheoryData<string, string?> NotReadable() => new()
    {
        { "blank", "  " },
        { "no column", null },
        { "malformed", "{" },
        { "another shape", "[]" },
        { "another version", Input("""{"mode":{"type":"token","value":"full"}}""").Replace("\"version\":1", "\"version\":2", StringComparison.Ordinal) },
        { "no version", Input("""{"mode":{"type":"token","value":"full"}}""").Replace("\"version\":1", "\"v\":1", StringComparison.Ordinal) },
        { "left out for size", Input("""{"mode":{"type":"token","value":"full"}}""").Replace("\"version\":1", "\"version\":1,\"argumentsOmitted\":true", StringComparison.Ordinal) },
        { "no arguments member", Input("{}").Replace("\"arguments\":{}", "\"x\":1", StringComparison.Ordinal) },
        { "required missing", Input("""{"limit":{"type":"integer","value":4}}""") },
        { "not declared", Input("""{"mode":{"type":"token","value":"full"},"other":{"type":"token","value":"x"}}""") },
        { "another type", Input("""{"mode":{"type":"token","value":"full"},"limit":{"type":"token","value":"4"}}""") },
        { "value not of its type", Input("""{"mode":{"type":"token","value":"full"},"limit":{"type":"integer","value":"4"}}""") },
        { "out of range", Input("""{"mode":{"type":"token","value":"full"},"limit":{"type":"integer","value":40}}""") },
        { "a text", Input("""{"mode":{"type":"text","length":4}}""") },
        { "twice", Input("""{"mode":{"type":"token","value":"full"},"Mode":{"type":"token","value":"short"}}""") },
    };

    [Theory(DisplayName = "063h: arguments that cannot be read in full are never \"no arguments\": tried again, and the final delivery holds the run")]
    [MemberData(nameof(NotReadable))]
    public async Task Arguments_NotReadable_TriedAgainThenHeld(string form, string? stored)
    {
        Use([new("read")], Arguments);
        var runId = await _world.StartAsync();
        _world.SeedRecord(runId, stored);

        (await _world.Deliver(runId)).Should().Match<JobOutcome>(o => o.Status == JobStatus.Failed && o.ErrorMessage == "durable.arguments_not_readable", form);
        _world.Status(runId).Should().Be(Pending);

        (await _world.Deliver(runId, final: true)).Status.Should().Be(JobStatus.Poisoned);
        _world.ErrorCode(runId).Should().Be("durable.arguments_not_readable");
        _world.Workflow.Ran.Should().BeEmpty();
    }

    [Theory(DisplayName = "063h: with declared arguments and no record, or no run records at all, the run is tried again and then held; with none declared no record is needed")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Arguments_NoRecord(bool withRecords)
    {
        Use([new("read")], Arguments);
        var runId = await _world.StartAsync();

        (await _world.Deliver(runId, withRecords: withRecords)).Status.Should().Be(JobStatus.Failed);
        await _world.Deliver(runId, final: true, withRecords: withRecords);

        _world.ErrorCode(runId).Should().Be("durable.arguments_not_readable");
        _world.Workflow.Ran.Should().BeEmpty();
    }

    [Theory(DisplayName = "063h: a record of another starter, document list, document order, kind or trigger source is not this run's: the run is held")]
    [InlineData("starter")]
    [InlineData("list")]
    [InlineData("order")]
    [InlineData("kind")]
    [InlineData("no-kind")]
    [InlineData("source")]
    public async Task Arguments_RecordOfAnotherRun_Holds(string other)
    {
        Use([new("read")], Arguments);
        var runId = await _world.StartAsync();
        const string arguments = """{"mode":{"type":"token","value":"full"}}""";
        _world.SeedRecord(
            runId,
            other switch
            {
                "list" => Input(arguments, DurableRunWorld.DocumentA),
                "order" => Input(arguments, DurableRunWorld.DocumentB, DurableRunWorld.DocumentA),
                _ => Input(arguments),
            },
            startedBy: other == "starter" ? Guid.NewGuid() : null,
            kind: other switch { "kind" => PlaybookRunKind.Engine, "no-kind" => null, _ => PlaybookRunKind.Coded },
            source: other == "source" ? PlaybookRunTriggerSource.Schedule : PlaybookRunTriggerSource.Person);

        (await _world.Deliver(runId)).Status.Should().Be(JobStatus.Poisoned);

        AssertHeld(runId, "read", "durable.record_mismatch", Pending);
        _world.Workflow.Ran.Should().BeEmpty();
    }

    // ---- What is stored -----------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "063h: after its create, the writes of a run use exactly these columns, and stage, error text and name hold no document id")]
    public async Task Writes_UseExactlyTheseColumns()
    {
        Use(WithEngineStep, Arguments);
        var runId = await _world.StartAsync();
        _world.SeedRecord(runId, Input("""{"mode":{"type":"token","value":"full"}}"""));
        await _world.Deliver(runId);
        await _world.RecordExternalResult(runId, "engine", new("record", Guid.NewGuid().ToString("D")));
        _world.Options.CurrentValue.Workflows.Clear();
        await _world.Deliver(runId);
        var held = _world.Run(runId);
        _world.Options.CurrentValue.Workflows[DurableRunWorld.WorkflowKey] = new DurableWorkflowSwitch { Enabled = true };
        _world.Unreadable.Add(DurableRunWorld.DocumentB);
        await _world.Deliver(runId);

        _world.UpdatedColumns().Should().BeEquivalentTo(
            "sprk_stagestatus", "sprk_currentstage", "sprk_status", "sprk_starteddate", "sprk_completeddate", "sprk_engineexecutionid",
            "sprk_errorcode", "sprk_errormessage");
        var failed = _world.Run(runId);
        failed.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(Failed);
        foreach (var text in new[] { held, failed }.SelectMany(r => new[] { "sprk_name", "sprk_currentstage", "sprk_errorcode", "sprk_errormessage", "sprk_engineexecutionid" }
            .Select(r.GetAttributeValue<string>)))
        {
            foreach (var document in new[] { DurableRunWorld.DocumentA, DurableRunWorld.DocumentB })
            {
                text.Should().NotContain(document.ToString("D")).And.NotContain(document.ToString("N"));
            }
        }

        failed.GetAttributeValue<string>("sprk_errormessage").Should().Be($"Workflow run {runId:D} stopped at report (durable.access_refused).");
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------------------------

    private void Use(DurableStepDefinition[] steps, RunArgumentSchema? arguments = null)
    {
        _world.Dispose();
        _world = new DurableRunWorld(steps, arguments);
    }

    private static string Input(string arguments, params Guid[] documents) =>
        RunInputContext.Serialize(documents.Length == 0 ? [DurableRunWorld.DocumentA, DurableRunWorld.DocumentB] : documents, null)
            .Replace("\"arguments\":{}", "\"arguments\":" + arguments, StringComparison.Ordinal);

    private void AssertHeld(Guid runId, string step, string code, int status = InProgress)
    {
        var state = _world.State(runId);
        state.Held.Should().BeEquivalentTo(new { Code = code }, o => o.ExcludingMissingMembers());
        ((IDurableRunState)state).Claim.Should().BeNull();
        _world.ErrorCode(runId).Should().Be(code);
        _world.Status(runId).Should().Be(status, "a held run is not ended");
        _world.Run(runId).GetAttributeValue<string>("sprk_currentstage").Should().Be(step);
        _world.Run(runId).Contains("sprk_completeddate").Should().BeFalse();
    }
}
