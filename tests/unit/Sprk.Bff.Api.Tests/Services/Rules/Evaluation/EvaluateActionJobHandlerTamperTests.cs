using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 401, uac-r2 access review F1: the Action's owning team can create, write, delete and share run rows
/// (<c>sprk_processingjob</c>) directly in Dataverse and the run id is predictable. The job trusts its payload, never the row: a row a person
/// created or changed is Failed <c>rules.run.tampered</c> and never completed, a run id edited to another run's never writes that run, and a
/// deleted row is evaluated anew (never passed).
/// </summary>
public class EvaluateActionJobHandlerTamperTests
{
    private const string Tampered = "rules.run.tampered";
    private const string UnknownTrigger = "ZZ.NO.SUCH.TRIGGER";
    private static readonly DateTime BaseDate = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static EvaluateActionPayload Payload(string? passKey = null, string? asOf = null) =>
        new(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf("patent-us-continuation"), null, passKey, asOf);

    private static Entity Run(EvaluationRig rig, Guid runId) => rig.Rows.Rows[runId];

    private static int StatusOf(EvaluationRig rig, Guid runId) =>
        Run(rig, runId).GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value;

    private static string ResultOf(EvaluationRig rig, Guid runId) => Run(rig, runId).GetAttributeValue<string>(RunRecorder.ResultColumn);

    private static string Edited(string json, string property, string value)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        node[property] = value;
        return node.ToJsonString();
    }

    private static void ShouldBeFailedTampered(EvaluationRig rig, Guid runId)
    {
        StatusOf(rig, runId).Should().Be((int)ProcessingJobStatus.Failed);
        Run(rig, runId).GetAttributeValue<string>(RunRecorder.ErrorCodeColumn).Should().Be(Tampered);
        var state = rig.StoredState(runId);
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.ErrorCode.Should().Be(Tampered);
        state.PlanHash.Should().BeNull("the mark is written from the payload, never from the stored state");
    }

    // (a) A person pre-creates the run as Completed: the job would do nothing and UndoService's "evaluation complete" check would pass.
    [Fact]
    public async Task Run_row_a_person_pre_created_as_Completed_is_failed_tampered_and_never_completed()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        var runId = EvaluationRig.RunId(payload);
        var forged = new RulesRunState
        {
            RunId = runId,
            ActionEventId = payload.ActionEventId,
            RightId = payload.RightId,
            PassKey = EvaluateActionJobHandler.DefaultPassKey,
            AsOf = "2026-12-09",
            EvaluatedAt = "2026-12-09T12:00:00Z",
            Status = RulesRunStatus.Completed,
            PlanHash = "sha256:" + new string('f', 64),
        };
        rig.Rows.PersonCreate(new Entity(RunRecorder.RunEntity, runId)
        {
            [RunRecorder.JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation),
            [RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed),
            [RunRecorder.ResultColumn] = forged.Serialize(),
        });

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(Tampered);
        ShouldBeFailedTampered(rig, runId);

        // The mark is the application's own write, yet the run is never taken up again: a later delivery is refused too.
        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Poisoned);
        ShouldBeFailedTampered(rig, runId);
        rig.Executor.Requests.Should().BeEmpty();
    }

    // (b) A person edits asOf / evaluatedAt on an open or Failed run, so the retry would evaluate on the wrong date.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Edited_as_of_on_an_open_or_failed_run_is_refused_and_the_run_never_completes(bool failedFirst)
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        var runId = EvaluationRig.RunId(payload);
        await rig.RunAsync(payload, deliveryCount: failedFirst ? JobContract.MaxDeliveryCount : 1);
        rig.StoredState(runId).Status.Should().Be(failedFirst ? RulesRunStatus.Failed : RulesRunStatus.InProgress);

        rig.Rows.PersonWrite(runId, new Dictionary<string, object>
        {
            [RunRecorder.ResultColumn] = Edited(Edited(ResultOf(rig, runId), "asOf", "2020-01-01"), "evaluatedAt", "2020-01-01T00:00:00Z"),
        });
        (await rig.Store.ImportAsync()).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);

        var outcome = await rig.RunAsync(payload, deliveryCount: 2);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        ShouldBeFailedTampered(rig, runId);
        rig.StoredState(runId).AsOf.Should().NotBe("2020-01-01");
    }

    // (b) during a delivery: the edit lands between the job's read and its finish write.
    [Fact]
    public async Task Person_edit_landing_during_a_delivery_is_refused_at_the_finish_write_and_never_completed()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        var runId = EvaluationRig.RunId(payload);
        rig.Rows.BeforeConditionalUpdate = () => rig.Rows.PersonWrite(runId, new Dictionary<string, object>
        {
            [RunRecorder.ResultColumn] = Edited(ResultOf(rig, runId), "asOf", "2020-01-01"),
        });

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        ShouldBeFailedTampered(rig, runId);
    }

    // (b) before the hand-off: a person's edit after the start and before the plan is executed stops the execution (review F2).
    [Fact]
    public async Task Person_edit_before_the_hand_off_is_refused_and_the_plan_is_not_executed()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(found.Value.Fixture));
        var runId = EvaluationRig.RunId(payload);
        rig.Facts = new ThrowingFactResolver(null, () => rig.Rows.PersonWrite(runId, new Dictionary<string, object>
        {
            [RunRecorder.ResultColumn] = Edited(ResultOf(rig, runId), "asOf", "2020-01-01"),
        }), inner: rig.Facts);

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(Tampered);
        rig.Executor.Requests.Should().BeEmpty("a run a person changed is not executed");
        ShouldBeFailedTampered(rig, runId);
    }

    // (a) with the Action gone: a forged Completed row is not taken as "already complete" (review F2).
    [Fact]
    public async Task Forged_completed_row_of_a_deleted_action_is_failed_tampered_not_taken_as_complete()
    {
        var rig = await EvaluationRig.CreateAsync();
        var payload = Payload();
        var runId = EvaluationRig.RunId(payload);
        rig.Rows.PersonCreate(new Entity(RunRecorder.RunEntity, runId)
        {
            [RunRecorder.JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation),
            [RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed),
            [RunRecorder.ResultColumn] = new RulesRunState
            {
                RunId = runId,
                ActionEventId = payload.ActionEventId,
                RightId = payload.RightId,
                PassKey = EvaluateActionJobHandler.DefaultPassKey,
                AsOf = "2026-12-09",
                EvaluatedAt = "2026-12-09T12:00:00Z",
                Status = RulesRunStatus.Completed,
            }.Serialize(),
        });

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(Tampered);
        ShouldBeFailedTampered(rig, runId);
    }

    // (a) with another job type: a person's row at the run's id is refused as tampered, not retried as a fault (review K2).
    [Fact]
    public async Task Person_row_of_another_job_type_at_the_run_id_is_refused_as_tampered_and_left_as_it_is()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        var runId = EvaluationRig.RunId(payload);
        rig.Rows.PersonCreate(new Entity(RunRecorder.RunEntity, runId)
        {
            [RunRecorder.JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation - 1),
            [RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed),
        });

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(Tampered);
        rig.Rows.Calls.Should().NotContain(c => c.StartsWith("conditional", StringComparison.Ordinal), "a row that is not a rules run is never written");
    }

    // The payload is trusted: a genuine run whose as-of is not the one the job names is refused and left as it is.
    [Fact]
    public async Task Genuine_run_whose_as_of_differs_from_the_payloads_is_refused_and_left_as_it_is()
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var first = Payload(asOf: "2026-12-01");
        var runId = EvaluationRig.RunId(first);
        await rig.RunAsync(first);
        (await rig.Store.ImportAsync()).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
        var before = ResultOf(rig, runId);

        var outcome = await rig.RunAsync(Payload(asOf: "2026-12-05"), deliveryCount: 2);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be("rules.run.payload_conflict");
        ResultOf(rig, runId).Should().Be(before);
        StatusOf(rig, runId).Should().Be((int)ProcessingJobStatus.InProgress);

        // The run's own job still completes it, on its own as-of.
        (await rig.RunAsync(first, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);
        rig.StoredState(runId).AsOf.Should().Be("2026-12-01");
    }

    // (c) A person edits runId, so the job would write its result onto another run.
    [Fact]
    public async Task Edited_run_id_never_writes_the_result_onto_another_run()
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var victim = Payload(passKey: "victim");
        var victimId = EvaluationRig.RunId(victim);
        await rig.RunAsync(victim);
        var payload = Payload();
        var runId = EvaluationRig.RunId(payload);
        await rig.RunAsync(payload);
        var victimBefore = ResultOf(rig, victimId);

        rig.Rows.PersonWrite(runId, new Dictionary<string, object>
        {
            [RunRecorder.ResultColumn] = Edited(ResultOf(rig, runId), "runId", victimId.ToString("D")),
        });
        (await rig.Store.ImportAsync()).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);

        var outcome = await rig.RunAsync(payload, deliveryCount: 2);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        ResultOf(rig, victimId).Should().Be(victimBefore, "the other run is never written");
        StatusOf(rig, victimId).Should().Be((int)ProcessingJobStatus.InProgress);
        ShouldBeFailedTampered(rig, runId);
        rig.StoredState(runId).RunId.Should().Be(runId);
    }

    // (d) A person deletes the row between deliveries: the next delivery creates it anew and evaluates (never a silent pass).
    [Fact]
    public async Task Run_row_deleted_after_completion_is_created_anew_and_evaluated_by_the_next_delivery()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        var runId = EvaluationRig.RunId(payload);
        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);
        rig.Rows.Rows.TryRemove(runId, out _).Should().BeTrue();

        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        rig.Rows.Creates.Should().Be(2);
        Run(rig, runId).GetAttributeValue<EntityReference>("createdby").Id.Should().Be(RunRowsFake.AppIdentity);
        rig.StoredState(runId).Status.Should().Be(RulesRunStatus.Completed);
        rig.StoredState(runId).PlanHash.Should().NotBeNull();
    }

    // (d) during a delivery: the plan is not executed for a run whose row is gone; the next delivery creates it anew and executes once.
    [Fact]
    public async Task Run_row_deleted_during_a_delivery_is_not_executed_and_the_next_delivery_creates_it_anew()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(found.Value.Fixture));
        var runId = EvaluationRig.RunId(payload);
        var fixture = rig.Facts;
        rig.Facts = new ThrowingFactResolver(null, () => rig.Rows.Rows.TryRemove(runId, out _), inner: fixture);

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Failed, "a retryable fault: the next delivery creates the run anew");
        rig.Executor.Requests.Should().BeEmpty("a run whose row is gone is not executed");
        rig.Rows.Runs.Should().BeEmpty();

        rig.Facts = fixture;
        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);
        rig.Executor.Requests.Should().ContainSingle();
        rig.StoredState(runId).Status.Should().NotBe(RulesRunStatus.Failed);
    }

    // Normal runs: the row is the application's alone and nothing changes.
    [Fact]
    public async Task Normal_run_is_written_by_the_application_alone_and_a_redelivery_changes_nothing()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        var runId = EvaluationRig.RunId(payload);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);
        var before = ResultOf(rig, runId);
        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        Run(rig, runId).GetAttributeValue<EntityReference>("createdby").Id.Should().Be(RunRowsFake.AppIdentity);
        Run(rig, runId).GetAttributeValue<EntityReference>("modifiedby").Id.Should().Be(RunRowsFake.AppIdentity);
        ResultOf(rig, runId).Should().Be(before);
        rig.StoredState(runId).Status.Should().Be(RulesRunStatus.Completed);
        rig.Rows.Creates.Should().Be(1);
    }
}
