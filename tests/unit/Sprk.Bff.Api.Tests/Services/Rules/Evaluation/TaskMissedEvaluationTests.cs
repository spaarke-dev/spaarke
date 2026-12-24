using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 411c-3 (H-1), the evaluate job: a TaskMissed Action is evaluated as about its missed member
/// (<see cref="EvaluationAction.Regarding"/>, named by <see cref="TaskMissedRegarding"/> from trusted data only), with the missed Task's block
/// listed although the sweep closed the Task; a missed Task that cannot be named fails the run with its code and nothing is evaluated. An
/// <c>on: missed</c> remedy added to the released US-DES-CPA rule (no released rule has one yet) is how these tests see the regarding reach the
/// planner; a missed watch item is refused (W1, uac-r2 pass 2); an open block whose rule is absent from the release names itself in a diagnostic
/// (as <see cref="OpenBlockHandOffTests"/>).
/// </summary>
public class TaskMissedEvaluationTests
{
    private const string WatchRule = "US-DES-HAGUE-REFUSAL";
    private const string DeadlineRule = "US-DES-CPA";
    private const string AbsentRule = "ZZ.OPEN.BLOCK.RULE";
    private static readonly Guid Right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
    private static readonly Guid OtherRight = Guid.Parse("42000000-0000-4000-8000-00000411c300");
    private static readonly Guid SourceAction = Guid.Parse("ac000000-0000-4000-8000-00000411c301");
    private static readonly DateOnly Due = new(2026, 12, 8); // the day before the rig's as-of (2026-12-09)

    /// <summary>
    /// A rig whose TaskMissed Action (<see cref="EvaluationRig.ActionId"/>) is the engine's, about <see cref="Right"/>, for <paramref name="missed"/>
    /// (a block member closed as missed), as the miss sweep records it: intent key = the (Task, due date) key, filed under the Task's source Action.
    /// </summary>
    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload, Entity Action)> RigAsync(Entity missed, bool withMissedRemedy = false)
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: !withMissedRemedy);
        if (withMissedRemedy)
        {
            var (bundle, manifest) = WithMissedRemedy();
            (await rig.Store.ImportAsync(bundle, manifest)).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
        }

        rig.Rows.Rows[missed.Id] = missed;
        var action = new Entity(EngineEventColumns.Table, EvaluationRig.ActionId)
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.RuleKey] = missed.GetAttributeValue<string>(EngineEventColumns.RuleKey),
            [EngineEventColumns.RuleVersion] = missed.GetAttributeValue<string>(EngineEventColumns.RuleVersion),
            [EngineEventColumns.ReleaseId] = "2027.Q1-draft2",
            [EngineEventColumns.ContentHash] = "sha256:abc",
            [EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Right),
            [RunRecorder.CreatedByColumn] = new EntityReference("systemuser", RunRowsFake.AppIdentity),
            ["sprk_eventtypecode"] = TaskMissedAction.TypeCode,
            [EngineEventColumns.BaseDate] = Due.ToDateTime(TimeOnly.MinValue),
            [EngineEventColumns.IntentKey] = TaskMissedAction.KeyFor(missed.Id, Due),
            [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, SourceAction),
        };
        rig.Rows.Rows[action.Id] = action.Sealed();
        rig.Rows.Versions[action.Id] = 1;
        AnswerTheMissedTaskLookup(rig.Rows);
        return (rig, new EvaluateActionPayload(EvaluationRig.ActionId, Right), action);
    }

    /// <summary>A block member closed as missed, as the sweep's mark leaves it (Closed, outcome Missed).</summary>
    private static Entity MissedMember(string ruleKey, string member, Guid? right = null, Guid? createdBy = null)
    {
        var row = EngineOpenBlockReaderTests.Member(SourceAction, member, EventStatusCode.Closed, right: right ?? Right, ruleKey: ruleKey,
            createdBy: createdBy ?? RunRowsFake.AppIdentity, due: Due.ToDateTime(TimeOnly.MinValue));
        row[EngineEventColumns.CompletionOutcome] = new OptionSetValue(CompletionOutcomeChoice.Of(Spaarke.Rules.Model.ContentCompletionOutcome.Missed));
        row[EngineEventColumns.OfficeTimeZone] = "America/New_York"; // the rig's run, 2026-12-09 12:00 UTC, is 07:00 there: the 12-08 date has passed
        return row.Sealed();
    }

    /// <summary>The resolver's lookup (engine rows under the source Action, filtered to the application's own), answered from the rig's rows.</summary>
    private static void AnswerTheMissedTaskLookup(RunRowsFake rows) =>
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsTheLookup(q)), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) => Task.FromResult(new EntityCollection(rows.Rows.Values
                .Where(r => r.LogicalName == EngineEventColumns.Table && q.Criteria.Conditions.All(c => Matches(r, c)))
                .OrderBy(r => r.Id).ToList())));

    private static bool IsTheLookup(QueryExpression q) =>
        q.EntityName == EngineEventColumns.Table
        && q.Criteria.Conditions.Any(c => c.AttributeName == EngineEventColumns.SourceAction && c.Operator == ConditionOperator.Equal);

    private static bool Matches(Entity row, ConditionExpression c)
    {
        var stored = row.GetAttributeValue<object>(c.AttributeName) switch
        {
            EntityReference r => (object)r.Id,
            OptionSetValue o => o.Value,
            var v => v,
        };
        return c.Operator switch
        {
            ConditionOperator.Equal => Equals(stored, c.Values.Single()),
            ConditionOperator.Null => stored is null,
            ConditionOperator.NotNull => stored is not null,
            ConditionOperator.On => stored is DateTime day && day.Date == ((DateTime)c.Values.Single()).Date,
            _ => throw new InvalidOperationException($"not modelled: {c.Operator}"),
        };
    }

    private static OutcomePlan PlanOf(EvaluationRig rig, EvaluateActionPayload payload) =>
        EvaluateActionJobHandler.StoredPlanOf(rig.StoredState(EvaluationRig.RunId(payload)))!;

    /// <summary>
    /// The committed release with an <c>on: missed</c> remedy added to the released deadline rule (<see cref="DeadlineRule"/>): "revival", anchored
    /// on the missed <c>ssp</c> member's due date (the schema example's shape), re-cut with its own artifact hash and manifest (as
    /// <c>RulesReleaseFiles.WithStages</c> does). No released rule has an <c>on: missed</c> remedy yet.
    /// </summary>
    private static (byte[] Bundle, byte[] Manifest) WithMissedRemedy()
    {
        string? path = null, hash = null;
        var bundle = RulesReleaseFiles.Edited(root =>
        {
            var artifact = root["artifacts"]!.AsArray().Select(a => a!.AsObject())
                .Single(a => a["kind"]!.GetValue<string>() == "rule" && a["content"]!["ruleKey"]!.GetValue<string>() == DeadlineRule);
            artifact["content"]!["members"]!.AsArray().Add(JsonNode.Parse("""
                { "key": "revival", "taskType": "DES.CPA.FILE", "class": "Recommended", "closureGroup": "CPA", "closeMode": "quick",
                  "activation": { "on": "missed", "member": "ssp" }, "gate": "Auto",
                  "formula": [ { "op": "anchor", "kind": "memberDate", "member": "ssp", "date": "due", "basis": "rolled" }, { "op": "plus", "period": "P2M" }, { "op": "roll", "mode": "none" } ] }
                """));
            hash = ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(artifact["content"]!.ToJsonString())));
            artifact["hash"] = hash;
            path = artifact["path"]!.GetValue<string>();
        });
        var manifest = RulesReleaseFiles.EditedManifest(root =>
        {
            root["artifacts"]!.AsArray().Select(a => a!.AsObject()).Single(a => a["path"]!.GetValue<string>() == path)["hash"] = hash;
            root["bundleHash"] = ContentHash.OfCanonicalBytes(bundle);
            root["bundleBytes"] = bundle.Length;
        });
        return (bundle, manifest);
    }

    [Fact(DisplayName = "411c-3 H-1 job (must fire): a TaskMissed Action about a missed deadline member fires that block's on-missed remedy (the regarding reaches the planner)")]
    public async Task Job_TheMissedDeadlineMember_FiresItsRemedy()
    {
        var missed = MissedMember(DeadlineRule, "ssp");
        var (rig, payload, _) = await RigAsync(missed, withMissedRemedy: true);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        var block = missed.GetAttributeValue<string>(EngineEventColumns.BlockId);
        var remedy = PlanOf(rig, payload).Intents.OfType<CreateTaskIntent>().Should().ContainSingle(
            "the regarded member is ssp, outcome Missed, and its block is listed although the sweep closed it").Subject;
        remedy.MemberKey.Should().Be(BlockKeys.Remedy(block, "revival"));
        remedy.DueDate.Should().Be(new NodaTime.LocalDate(2027, 2, 8), "anchored on the missed member's own due date (2026-12-08 + 2 months)");
    }

    [Fact(DisplayName = "411c-3 H-1 job (must not fire, uac-r2 pass 2 on W1): a TaskMissed Action about a past-due watch item is refused watch_held; nothing evaluated, no lapse")]
    public async Task Job_AMissedWatchItem_IsHeld()
    {
        var (rig, payload, _) = await RigAsync(MissedMember(WatchRule, "watch"));

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Poisoned);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.ErrorCode.Should().Be(TaskMissedRegardingCodes.WatchHeld);
        state.PlanStored.Should().BeFalse("a watch lapses, it is never missed (W1, until Q-404-1)");
        rig.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c-3 H-1 job (must fire): the missed Task's block, closed by the sweep, still reaches the evaluation")]
    public async Task Job_TheMissedTasksClosedBlock_ReachesTheEvaluation()
    {
        var (rig, payload, _) = await RigAsync(MissedMember(AbsentRule, "respond"));

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        PlanOf(rig, payload).Diagnostics.Should().Contain(d => d.RuleKey == AbsentRule);
    }

    [Fact(DisplayName = "411c-3 H-1 job (must not fire): an Action that is not SYS.TASK.MISSED is evaluated with no regarding (no lookup)")]
    public async Task Job_AnotherActionType_HasNoRegarding()
    {
        var missed = MissedMember(DeadlineRule, "ssp");
        var (rig, payload, action) = await RigAsync(missed, withMissedRemedy: true);
        action["sprk_eventtypecode"] = "SYS.COMPLETION";
        action.Sealed();

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        PlanOf(rig, payload).Intents.OfType<CreateTaskIntent>().Should().BeEmpty("no regarding, so the on-missed remedy does not fire");
        rig.Rows.Mock.Verify(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsTheLookup(q)), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory(DisplayName = "411c-3 H-1 job (must fire): a missed Task that is untrusted, on another right, not found, not missed or not a member the open-block read keeps fails the run with its code; nothing evaluated or executed")]
    [InlineData("person", TaskMissedRegardingCodes.TaskNotFound)]
    [InlineData("otherRight", TaskMissedRegardingCodes.OtherRight)]
    [InlineData("unstamped", TaskMissedRegardingCodes.TaskUntrusted)]
    [InlineData("identity", TaskMissedRegardingCodes.Identity)]
    [InlineData("memberEdited", TaskMissedRegardingCodes.Identity)]
    [InlineData("ruleKeyEdited", TaskMissedRegardingCodes.Identity)]
    [InlineData("unanchoredRemedy", TaskMissedRegardingCodes.Identity)]
    [InlineData("completed", TaskMissedRegardingCodes.NotMissed)]
    [InlineData("deleted", TaskMissedRegardingCodes.TaskNotFound)]
    public async Task Job_AnUnnamedMissedTask_FailsTheRun(string how, string code)
    {
        var missed = MissedMember(DeadlineRule, "ssp",
            right: how == "otherRight" ? OtherRight : null, createdBy: how == "person" ? RunRowsFake.Person : null);
        var (rig, payload, _) = await RigAsync(missed);
        if (how == "unstamped")
            missed.Attributes.Remove(EngineEventColumns.EngineRight);
        if (how == "identity")
            missed[EngineEventColumns.BlockId] = EngineOpenBlockReaderTests.BlockOf(Guid.NewGuid(), DeadlineRule);
        if (how == "memberEdited")
            missed[EngineEventColumns.MemberKey] = "respond";
        if (how == "ruleKeyEdited")
            missed[EngineEventColumns.RuleKey] = AbsentRule;
        if (how == "unanchoredRemedy")
        {
            // A remedy of a block no base member anchors: its intent key binds the remedy key, so only the reader's anchoring refuses it.
            var block = EngineOpenBlockReaderTests.BlockOf(Guid.NewGuid(), DeadlineRule);
            var remedy = BlockKeys.Remedy(block, "revival");
            missed[EngineEventColumns.BlockId] = block;
            missed[EngineEventColumns.MemberKey] = remedy;
            missed[EngineEventColumns.IntentKey] = IntentId.Compute(SourceAction.ToString("D"), DeadlineRule, 1, IntentKind.CreateTask, remedy);
        }

        missed.Sealed(); // task 405h: this path's own checks refuse it, not the seal
        if (how == "completed")
            missed[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
        if (how == "deleted")
            rig.Rows.Rows.TryRemove(missed.Id, out _);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Poisoned, "the same rows give the same answer: not redelivered");

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.ErrorCode.Should().Be(code);
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.PlanStored.Should().BeFalse("nothing is planned from untrusted data");
        rig.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c-3 H-1 job (must fire): a lookup fault is retried with its code, never evaluated without the regarding")]
    public async Task Job_ALookupFault_IsRetried()
    {
        var (rig, payload, _) = await RigAsync(MissedMember(DeadlineRule, "ssp"));
        rig.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsTheLookup(q)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("throttled"));

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.ErrorCode.Should().Be(TaskMissedRegardingCodes.Unavailable);
        state.Status.Should().Be(RulesRunStatus.InProgress, "a fault is retried");
        state.PlanStored.Should().BeFalse();
        rig.Executor.Requests.Should().BeEmpty();
    }
}
