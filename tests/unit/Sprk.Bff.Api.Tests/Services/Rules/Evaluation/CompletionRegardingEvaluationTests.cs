using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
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
/// spaarke-rules-engine-r1 H-4, the evaluate job: a completion Action (the Action <see cref="CompletionActionEnqueuer.RecordAsync"/> records when a
/// person closes an engine Task with an outcome) is evaluated as about its completed member, the regarding <c>CompletionActions.Decide</c> builds,
/// named from trusted engine data only, so the release's <c>on: outcome</c> remedies fire. An <c>on: outcome</c> remedy added to the released
/// US-DES-CPA rule (no released rule has one yet) is how these tests see the regarding reach the planner, as <see cref="TaskMissedEvaluationTests"/>
/// does for <c>on: missed</c>.
/// </summary>
public class CompletionRegardingEvaluationTests
{
    private const string DeadlineRule = "US-DES-CPA";
    private const string CompletionCode = "US.DES.CPA.FILED"; // DES.CPA.FILE, outcome Completed (catalog US-DES)
    private static readonly Guid Right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
    private static readonly Guid SourceAction = Guid.Parse("ac000000-0000-4000-8000-0000000004a4");
    private static readonly DateOnly CompletedOn = new(2026, 12, 8); // the day before the rig's as-of (2026-12-09)

    /// <summary>
    /// A rig whose completion Action (<see cref="EvaluationRig.ActionId"/>) is the one <see cref="CompletionActionEnqueuer.RecordAsync"/> records
    /// for <paramref name="completed"/>: an engine row about <see cref="Right"/>, filed under the Task's source Action, its intent key
    /// <c>CompletionActions.ActionId</c>(Task, outcome, code), its base date the completion date.
    /// </summary>
    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload, Entity Action)> RigAsync(
        Entity completed, bool withOutcomeRemedy = true, ContentCompletionOutcome outcome = ContentCompletionOutcome.Completed)
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: !withOutcomeRemedy);
        if (withOutcomeRemedy)
        {
            var (bundle, manifest) = WithOutcomeRemedy();
            (await rig.Store.ImportAsync(bundle, manifest)).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
        }

        rig.Rows.Rows[completed.Id] = completed;
        var action = new Entity(EngineEventColumns.Table, EvaluationRig.ActionId)
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.RuleKey] = completed.GetAttributeValue<string>(EngineEventColumns.RuleKey),
            [EngineEventColumns.RuleVersion] = completed.GetAttributeValue<string>(EngineEventColumns.RuleVersion),
            [EngineEventColumns.ReleaseId] = "2027.Q1-draft2",
            [EngineEventColumns.ContentHash] = "sha256:abc",
            [EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Right),
            [RunRecorder.CreatedByColumn] = new EntityReference("systemuser", RunRowsFake.AppIdentity),
            ["sprk_eventtypecode"] = CompletionCode,
            [EngineEventColumns.BaseDate] = CompletedOn.ToDateTime(TimeOnly.MinValue),
            [EngineEventColumns.IntentKey] = CompletionActions.ActionId(completed.Id.ToString("D"), outcome, CompletionCode),
            [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, SourceAction),
        };
        rig.Rows.Rows[action.Id] = action;
        rig.Rows.Versions[action.Id] = 1;
        AnswerTheCompletedTaskLookup(rig.Rows);
        return (rig, new EvaluateActionPayload(EvaluationRig.ActionId, Right), action);
    }

    /// <summary>A block member a person closed with <paramref name="outcome"/> on <see cref="CompletedOn"/>, as the closure's write leaves it.</summary>
    private static Entity CompletedMember(
        string member = "ssp", ContentCompletionOutcome outcome = ContentCompletionOutcome.Completed, Guid? right = null, Guid? createdBy = null)
    {
        var choice = CompletionOutcomeChoice.Of(outcome);
        var row = EngineOpenBlockReaderTests.Member(SourceAction, member, EngineEventWriter.ClosureStatusFor(choice), right: right ?? Right,
            ruleKey: DeadlineRule, createdBy: createdBy ?? RunRowsFake.AppIdentity, due: new DateTime(2027, 3, 9));
        row[EngineEventColumns.CompletionOutcome] = new OptionSetValue(choice);
        row[EventStateColumns.CompletedDate] = CompletedOn.ToDateTime(TimeOnly.MinValue);
        return row;
    }

    /// <summary>The resolver's lookup (engine rows under the source Action, filtered to the application's own), answered from the rig's rows.</summary>
    private static void AnswerTheCompletedTaskLookup(RunRowsFake rows) =>
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsTheLookup(q)), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) => Task.FromResult(new EntityCollection(rows.Rows.Values
                .Where(r => r.LogicalName == EngineEventColumns.Table && q.Criteria.Conditions.All(c => Matches(r, c)))
                .OrderBy(r => r.Id).Take(q.TopCount ?? int.MaxValue).ToList())));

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
            _ => throw new InvalidOperationException($"not modelled: {c.Operator}"),
        };
    }

    private static OutcomePlan PlanOf(EvaluationRig rig, EvaluateActionPayload payload) =>
        EvaluateActionJobHandler.StoredPlanOf(rig.StoredState(EvaluationRig.RunId(payload)))!;

    private static IEnumerable<CreateTaskIntent> FollowUps(OutcomePlan plan, Entity completed) =>
        plan.Intents.OfType<CreateTaskIntent>()
            .Where(i => i.MemberKey == BlockKeys.Remedy(completed.GetAttributeValue<string>(EngineEventColumns.BlockId), "followUp"));

    /// <summary>
    /// The committed release with an <c>on: outcome</c> remedy added to the released deadline rule (<see cref="DeadlineRule"/>): "followUp", on
    /// <c>ssp</c> closed Completed, one month after its completion date; re-cut with its own artifact hash and manifest (as
    /// <c>RulesReleaseFiles.WithStages</c> does). No released rule has an <c>on: outcome</c> remedy yet.
    /// </summary>
    private static (byte[] Bundle, byte[] Manifest) WithOutcomeRemedy()
    {
        string? path = null, hash = null;
        var bundle = RulesReleaseFiles.Edited(root =>
        {
            var artifact = root["artifacts"]!.AsArray().Select(a => a!.AsObject())
                .Single(a => a["kind"]!.GetValue<string>() == "rule" && a["content"]!["ruleKey"]!.GetValue<string>() == DeadlineRule);
            artifact["content"]!["members"]!.AsArray().Add(JsonNode.Parse("""
                { "key": "followUp", "taskType": "DES.CPA.FILE", "class": "Recommended", "closureGroup": "CPA", "closeMode": "quick",
                  "activation": { "on": "outcome", "member": "ssp", "outcome": "Completed" }, "gate": "Auto",
                  "formula": [ { "op": "anchor", "kind": "memberDate", "member": "ssp", "date": "completion" }, { "op": "plus", "period": "P1M" }, { "op": "roll", "mode": "none" } ] }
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

    // ── Must fire: the regarding reaches the planner ──

    [Fact(DisplayName = "H-4 job (must fire): a completion Action about a completed deadline member fires that block's on-outcome remedy (the regarding reaches the planner)")]
    public async Task Job_TheCompletedMember_FiresItsOnOutcomeRemedy()
    {
        var completed = CompletedMember();
        var (rig, payload, _) = await RigAsync(completed);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        var remedy = FollowUps(PlanOf(rig, payload), completed).Should().ContainSingle(
            "the regarded member is ssp, outcome Completed, and its block is listed although the person closed its last open member").Subject;
        remedy.DueDate.Should().Be(new NodaTime.LocalDate(2027, 1, 8), "anchored on the member's completion date (2026-12-08 + 1 month)");
    }

    // ── Must not fire: no regarding, no lookup ──

    [Fact(DisplayName = "H-4 job (must not fire): a person's Action of the completion code is evaluated with no regarding and no lookup")]
    public async Task Job_APersonsActionOfTheCompletionCode_HasNoRegarding()
    {
        var completed = CompletedMember();
        var (rig, payload, _) = await RigAsync(completed);
        rig.Rows.Rows[EvaluationRig.ActionId] = new Entity(EngineEventColumns.Table, EvaluationRig.ActionId)
        {
            ["sprk_eventtypecode"] = CompletionCode,
            [EngineEventColumns.BaseDate] = CompletedOn.ToDateTime(TimeOnly.MinValue),
            [EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", Right),
            [RunRecorder.CreatedByColumn] = new EntityReference("systemuser", RunRowsFake.Person),
            [EngineEventColumns.IntentKey] = CompletionActions.ActionId(completed.Id.ToString("D"), ContentCompletionOutcome.Completed, CompletionCode),
            [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, SourceAction),
        };

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        FollowUps(PlanOf(rig, payload), completed).Should().BeEmpty("a person's Action is about no member, whatever its columns say");
        rig.Rows.Mock.Verify(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsTheLookup(q)), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "H-4 job (must not fire): an engine Action whose code is not a completion Action code of the release is evaluated with no regarding and no lookup")]
    public async Task Job_AnEngineActionOfAnotherCode_HasNoLookup()
    {
        var completed = CompletedMember();
        var (rig, payload, action) = await RigAsync(completed);
        action["sprk_eventtypecode"] = "SYS.COMPLETION";
        action[EngineEventColumns.IntentKey] = CompletionActions.ActionId(completed.Id.ToString("D"), ContentCompletionOutcome.Completed, "SYS.COMPLETION");

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        FollowUps(PlanOf(rig, payload), completed).Should().BeEmpty();
        rig.Rows.Mock.Verify(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsTheLookup(q)), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "H-4 job (must not fire): a completion Action of a Task with no block id (a cycle's Task) is evaluated with no regarding and no refusal, as Decide")]
    public async Task Job_ACompletedTaskInNoBlock_HasNoRegarding()
    {
        var completed = CompletedMember();
        completed.Attributes.Remove(EngineEventColumns.BlockId);
        var (rig, payload, _) = await RigAsync(completed);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.ErrorCode.Should().BeNull();
        PlanOf(rig, payload).Intents.OfType<CreateTaskIntent>().Should().NotContain(i => i.MemberKey.EndsWith("/followUp", StringComparison.Ordinal));
    }

    // ── Must fire: each refusal ──

    [Theory(DisplayName = "H-4 job (must fire): a completed Task that cannot be named from trusted data fails the run with its code; nothing evaluated or executed")]
    [InlineData("noKey", CompletionRegardingCodes.ActionUntrusted)]
    [InlineData("noSource", CompletionRegardingCodes.ActionUntrusted)]
    [InlineData("keyEdited", CompletionRegardingCodes.TaskNotFound)]
    [InlineData("deleted", CompletionRegardingCodes.TaskNotFound)]
    [InlineData("person", CompletionRegardingCodes.TaskNotFound)]
    [InlineData("unstamped", CompletionRegardingCodes.TaskUntrusted)]
    [InlineData("otherRight", CompletionRegardingCodes.OtherRight)]
    [InlineData("reopened", CompletionRegardingCodes.NotCompleted)]
    [InlineData("otherOutcome", CompletionRegardingCodes.NotCompleted)]
    [InlineData("otherDate", CompletionRegardingCodes.NotCompleted)]
    [InlineData("identity", CompletionRegardingCodes.Identity)]
    [InlineData("tooMany", CompletionRegardingCodes.TooMany)]
    public async Task Job_AnUnnamedCompletedTask_FailsTheRun(string how, string code)
    {
        var completed = CompletedMember(
            right: how == "otherRight" ? Guid.Parse("42000000-0000-4000-8000-0000000004a4") : null,
            createdBy: how == "person" ? RunRowsFake.Person : null);
        var (rig, payload, action) = await RigAsync(completed,
            outcome: how == "otherOutcome" ? ContentCompletionOutcome.Waived : ContentCompletionOutcome.Completed);
        switch (how)
        {
            case "noKey":
                action.Attributes.Remove(EngineEventColumns.IntentKey);
                break;
            case "noSource":
                action.Attributes.Remove(EngineEventColumns.SourceAction);
                break;
            case "keyEdited":
                action[EngineEventColumns.IntentKey] = CompletionActions.ActionId(Guid.NewGuid().ToString("D"), ContentCompletionOutcome.Completed, CompletionCode);
                break;
            case "deleted":
                rig.Rows.Rows.TryRemove(completed.Id, out _);
                break;
            case "unstamped":
                completed.Attributes.Remove(EngineEventColumns.EngineRight);
                break;
            case "reopened":
                completed[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
                break;
            case "otherDate":
                completed[EventStateColumns.CompletedDate] = CompletedOn.AddDays(-7).ToDateTime(TimeOnly.MinValue);
                break;
            case "identity":
                completed[EngineEventColumns.BlockId] = EngineOpenBlockReaderTests.BlockOf(Guid.NewGuid(), DeadlineRule);
                break;
            case "tooMany":
                for (var i = 0; i < CompletionRegarding.MaxCandidates; i++)
                {
                    var closed = CompletedMember("bar");
                    rig.Rows.Rows[closed.Id] = closed;
                }

                break;
        }

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Poisoned, "the same rows give the same answer: not redelivered");

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.ErrorCode.Should().Be(code);
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.PlanStored.Should().BeFalse("nothing is planned from untrusted data");
        rig.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "H-4 job (must fire): a lookup fault is retried with its code, never evaluated without the regarding")]
    public async Task Job_ALookupFault_IsRetried()
    {
        var (rig, payload, _) = await RigAsync(CompletedMember());
        rig.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsTheLookup(q)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("throttled"));

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.ErrorCode.Should().Be(CompletionRegardingCodes.Unavailable);
        state.Status.Should().Be(RulesRunStatus.InProgress, "a fault is retried");
        state.PlanStored.Should().BeFalse();
        rig.Executor.Requests.Should().BeEmpty();
    }

    // ── The resolver's pieces ──

    [Fact(DisplayName = "H-4: the regarding is the open-block read's classification with the key's outcome; left out by that read, refused identity; no block, none")]
    public void TheRegarding_IsTheReadersClassification()
    {
        var block = EngineOpenBlockReaderTests.BlockOf(SourceAction, DeadlineRule);
        var read = new CompletionRegardingRead(Guid.NewGuid(), InBlock: true, ContentCompletionOutcome.Abandoned, null);

        var (regarding, code) = read.RegardingOf(new EngineRegardedMember(block, "ssp"));
        code.Should().BeNull();
        (regarding!.BlockId, regarding.MemberKey, regarding.Outcome).Should().Be((block, "ssp", ContentCompletionOutcome.Abandoned));

        read.RegardingOf(null).Should().Be(((ActionRegarding?)null, CompletionRegardingCodes.Identity));
        (read with { InBlock = false }).RegardingOf(null).Should().Be(((ActionRegarding?)null, (string?)null), "a cycle's Task: nothing to regard, no refusal");
    }

    [Fact(DisplayName = "H-4: a completion Action code is one a Task type's outcome records in the catalog; nothing else is")]
    public async Task ACompletionCode_IsTheCatalogs()
    {
        var rig = await EvaluationRig.CreateAsync();
        var catalog = (await rig.Store.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None))
            .Index!.Content.Catalog;

        CompletionRegarding.IsCompletionCode(catalog, CompletionCode).Should().BeTrue();
        CompletionRegarding.IsCompletionCode(catalog, TaskMissedAction.TypeCode).Should().BeFalse();
        CompletionRegarding.IsCompletionCode(catalog, "SYS.COMPLETION").Should().BeFalse();
        CompletionRegarding.IsCompletionCode(catalog, null).Should().BeFalse();
    }

    [Fact(DisplayName = "H-4: every refusal code fits sprk_errorcode (50) and is distinct")]
    public void TheCodes_FitTheColumn()
    {
        CompletionRegardingCodes.All.Should().OnlyHaveUniqueItems();
        CompletionRegardingCodes.All.Should().OnlyContain(c => c.Length <= 50);
    }
}
