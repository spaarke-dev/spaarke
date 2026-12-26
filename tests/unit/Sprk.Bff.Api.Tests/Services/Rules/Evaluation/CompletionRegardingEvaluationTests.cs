using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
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
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 H-4, the evaluate job: a completion Action (the Action <see cref="CompletionActionEnqueuer.RecordAsync"/> records when a
/// person closes an engine Task with an outcome) is evaluated as about its completed member, the regarding <c>CompletionActions.Decide</c> builds,
/// named from trusted engine data only, so the release's <c>on: outcome</c> remedies fire. An <c>on: outcome</c> remedy added to the released
/// US-DES-CPA rule (no released rule has one yet) is how these tests see the regarding reach the planner, as <see cref="TaskMissedEvaluationTests"/>
/// does for <c>on: missed</c>. uac-r2 pass 1 F2: a completed Task that cannot be named leaves the Action evaluated with no regarding (the other
/// rules its code triggers still planned); the lookup fake returns only the columns asked for (F3).
/// </summary>
public class CompletionRegardingEvaluationTests
{
    private const string DeadlineRule = "US-DES-CPA";
    private const string CompletionCode = "US.DES.CPA.FILED"; // DES.CPA.FILE, outcome Completed (catalog US-DES)
    private static readonly Guid Right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
    private static readonly Guid SourceAction = Guid.Parse("ac000000-0000-4000-8000-0000000004a4");
    private static readonly DateOnly CompletedOn = new(2026, 12, 8); // the day before the rig's as-of (2026-12-09)
    private static readonly string Block = EngineOpenBlockReaderTests.BlockOf(SourceAction, DeadlineRule);

    /// <summary>
    /// A rig whose completion Action (<see cref="EvaluationRig.ActionId"/>) is the one <see cref="CompletionActionEnqueuer.RecordAsync"/> records
    /// for <paramref name="completed"/> with <paramref name="outcome"/>: an engine row about <see cref="Right"/>, filed under the Task's source
    /// Action, its intent key <c>CompletionActions.ActionId</c>(Task, outcome, code), its base date the completion date. The released US-DES-CPA
    /// rule carries an <c>on: outcome</c> remedy for <paramref name="remedyOn"/> (default: <paramref name="outcome"/>).
    /// </summary>
    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload, Entity Action)> RigAsync(
        Entity completed, ContentCompletionOutcome outcome = ContentCompletionOutcome.Completed, ContentCompletionOutcome? remedyOn = null)
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        var (bundle, manifest) = WithOutcomeRemedy(remedyOn ?? outcome);
        (await rig.Store.ImportAsync(bundle, manifest)).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);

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
        rig.Rows.Rows[action.Id] = action.Sealed();
        rig.Rows.Versions[action.Id] = 1;
        AnswerTheCompletedTaskLookup(rig.Rows);
        return (rig, new EvaluateActionPayload(EvaluationRig.ActionId, Right), action);
    }

    /// <summary>
    /// A block member a person closed with <paramref name="outcome"/> on <see cref="CompletedOn"/>, as the closure's write leaves it
    /// (<c>EngineEventWriter.CloseFields</c>): the status the outcome gives, <c>sprk_completeddate</c> only with Completed, the outcome choice,
    /// and the outcome's provenance entry with the person and the close date (<c>ClosedOn</c>, <c>yyyy-MM-dd</c>).
    /// </summary>
    private static Entity CompletedMember(
        string member = "ssp", ContentCompletionOutcome outcome = ContentCompletionOutcome.Completed, Guid? right = null, Guid? createdBy = null)
    {
        var choice = CompletionOutcomeChoice.Of(outcome);
        var status = EngineEventWriter.ClosureStatusFor(choice);
        var row = EngineOpenBlockReaderTests.Member(SourceAction, member, status, right: right ?? Right,
            ruleKey: DeadlineRule, createdBy: createdBy ?? RunRowsFake.AppIdentity, due: new DateTime(2027, 3, 9));
        row[EngineEventColumns.CompletionOutcome] = new OptionSetValue(choice);
        if (status == EventStatusCode.Completed)
            row[EventStateColumns.CompletedDate] = CompletedOn.ToDateTime(TimeOnly.MinValue);
        row[EngineEventColumns.FieldProvenance] = FieldProvenance.With(null,
        [(EngineEventColumns.CompletionOutcome, FieldProvenanceEntry.For(FieldValueSource.Human, choice, Guid.NewGuid()) with
        {
            ClosedBy = RunRowsFake.Person.ToString("D"),
            ClosedOn = CompletedOn.ToString(EngineEventWriter.ClosedOnFormat, System.Globalization.CultureInfo.InvariantCulture),
        })]);
        return row;
    }

    /// <summary>An open member of the same block: it keeps the block listed whatever happens to the completed one.</summary>
    private static Entity OpenSibling() =>
        EngineOpenBlockReaderTests.Member(SourceAction, "bar", EventStatusCode.Open, right: Right, ruleKey: DeadlineRule,
            createdBy: RunRowsFake.AppIdentity, due: new DateTime(2027, 6, 9));

    /// <summary>
    /// The resolver's lookup (engine rows under the source Action, filtered to the application's own), answered from the rig's rows with ONLY the
    /// columns the query asks for (uac-r2 pass 1 F3: a column the resolver forgets to ask for is absent, as in Dataverse).
    /// </summary>
    private static void AnswerTheCompletedTaskLookup(RunRowsFake rows) =>
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsTheLookup(q)), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) => Task.FromResult(new EntityCollection(rows.Rows.Values
                .Where(r => r.LogicalName == EngineEventColumns.Table && q.Criteria.Conditions.All(c => Matches(r, c)))
                .OrderBy(r => r.Id).Take(q.TopCount ?? int.MaxValue).Select(r => Project(r, q.ColumnSet)).ToList())));

    private static Entity Project(Entity row, ColumnSet columns)
    {
        if (columns.AllColumns)
            return row;
        var projected = new Entity(row.LogicalName, row.Id);
        foreach (var column in columns.Columns)
        {
            if (row.Attributes.TryGetValue(column, out var value))
                projected[column] = value;
        }

        return projected;
    }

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

    private static IEnumerable<CreateTaskIntent> FollowUps(OutcomePlan plan, string block) =>
        plan.Intents.OfType<CreateTaskIntent>().Where(i => i.MemberKey == BlockKeys.Remedy(block, "followUp"));

    private static async Task<(JobOutcome Outcome, CapturingLogger<EvaluateActionJobHandler> Log)> RunLoggedAsync(EvaluationRig rig, EvaluateActionPayload payload)
    {
        var log = new CapturingLogger<EvaluateActionJobHandler>();
        var outcome = await rig.Handler(logger: log).ProcessAsync(rig.JobFor(payload), CancellationToken.None);
        return (outcome, log);
    }

    /// <summary>
    /// The committed release with an <c>on: outcome</c> remedy added to the released deadline rule (<see cref="DeadlineRule"/>): "followUp", on
    /// <c>ssp</c> closed with <paramref name="outcome"/>, one month after its completion date; re-cut with its own artifact hash and manifest (as
    /// <c>RulesReleaseFiles.WithStages</c> does). No released rule has an <c>on: outcome</c> remedy yet.
    /// </summary>
    private static (byte[] Bundle, byte[] Manifest) WithOutcomeRemedy(ContentCompletionOutcome outcome)
    {
        string? path = null, hash = null;
        var bundle = RulesReleaseFiles.Edited(root =>
        {
            var artifact = root["artifacts"]!.AsArray().Select(a => a!.AsObject())
                .Single(a => a["kind"]!.GetValue<string>() == "rule" && a["content"]!["ruleKey"]!.GetValue<string>() == DeadlineRule);
            artifact["content"]!["members"]!.AsArray().Add(JsonNode.Parse("""
                { "key": "followUp", "taskType": "DES.CPA.FILE", "class": "Recommended", "closureGroup": "CPA", "closeMode": "quick",
                  "activation": { "on": "outcome", "member": "ssp", "outcome": "OUTCOME" }, "gate": "Auto",
                  "formula": [ { "op": "anchor", "kind": "memberDate", "member": "ssp", "date": "completion" }, { "op": "plus", "period": "P1M" }, { "op": "roll", "mode": "none" } ] }
                """.Replace("OUTCOME", ContentEnumNames.ToSchemaName(outcome), StringComparison.Ordinal)));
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

    [Theory(DisplayName = "H-4 job (must fire): a completion Action about a completed deadline member fires that block's on-outcome remedy for its outcome (Completed: sprk_completeddate; the rest: the close's provenance ClosedOn)")]
    [InlineData(ContentCompletionOutcome.Completed)]
    [InlineData(ContentCompletionOutcome.Extended)]
    [InlineData(ContentCompletionOutcome.Waived)]
    [InlineData(ContentCompletionOutcome.Abandoned)]
    public async Task Job_TheCompletedMember_FiresItsOnOutcomeRemedy(ContentCompletionOutcome outcome)
    {
        var completed = CompletedMember(outcome: outcome);
        var (rig, payload, _) = await RigAsync(completed, outcome);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        rig.StoredState(EvaluationRig.RunId(payload)).ErrorCode.Should().BeNull();
        var remedy = FollowUps(PlanOf(rig, payload), Block).Should().ContainSingle(
            "the regarded member is ssp, with the key's outcome, and its block is listed although the person closed its last open member").Subject;
        remedy.DueDate.Should().Be(new NodaTime.LocalDate(2027, 1, 8), "anchored on the member's completion date (2026-12-08 + 1 month)");
    }

    // ── Must not fire: no regarding, no lookup ──

    [Theory(DisplayName = "405b job (must not fire): a completion Action keyed on a renewal period is evaluated with no regarding, no Task lookup and no Warning, whether it names a source Action or not (uac-r2)")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Job_APeriodKeyedCompletion_IsRegardedAsNothing(bool sourceAction)
    {
        var (rig, payload, action) = await RigAsync(CompletedMember(), ContentCompletionOutcome.Completed);
        action[EngineEventColumns.IntentKey] = CompletionActionKey.For(Right, CompletionCode, 3);
        if (!sourceAction)
            action.Attributes.Remove(EngineEventColumns.SourceAction);
        action.Sealed();
        var sibling = OpenSibling(); // open work of the right that the code's own rules close: something to plan
        rig.Rows.Rows[sibling.Id] = sibling;

        var (outcome, log) = await RunLoggedAsync(rig, payload);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StoredState(EvaluationRig.RunId(payload)).ErrorCode.Should().BeNull();
        FollowUps(PlanOf(rig, payload), Block).Should().BeEmpty();
        PlanOf(rig, payload).Intents.OfType<CloseTaskIntent>().Should().Contain(i => i.MemberKey.StartsWith(Block, StringComparison.Ordinal),
            "the rules its code triggers are planned");
        rig.Executor.Requests.Should().ContainSingle("and executed");
        rig.Rows.Mock.Verify(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsTheLookup(q) && q.ColumnSet.Columns.Contains(EngineEventColumns.CompletionOutcome)),
            It.IsAny<CancellationToken>()), Times.Never);
        log.Entries.Should().NotContain(e => e.Level >= Microsoft.Extensions.Logging.LogLevel.Warning);
    }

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

        FollowUps(PlanOf(rig, payload), Block).Should().BeEmpty("a person's Action is about no member, whatever its columns say");
        rig.Rows.Mock.Verify(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsTheLookup(q)), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "H-4 job (must not fire): an engine Action whose code is not a completion Action code of the release is evaluated with no regarding and no lookup")]
    public async Task Job_AnEngineActionOfAnotherCode_HasNoLookup()
    {
        var completed = CompletedMember();
        var (rig, payload, action) = await RigAsync(completed);
        action["sprk_eventtypecode"] = "SYS.COMPLETION";
        action[EngineEventColumns.IntentKey] = CompletionActions.ActionId(completed.Id.ToString("D"), ContentCompletionOutcome.Completed, "SYS.COMPLETION");
        action.Sealed();

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        FollowUps(PlanOf(rig, payload), Block).Should().BeEmpty();
        rig.Rows.Mock.Verify(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsTheLookup(q)), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "H-4 job (must not fire): a completion Action of a Task with no block id (a cycle's Task) is evaluated with no regarding and no code, as Decide")]
    public async Task Job_ACompletedTaskInNoBlock_HasNoRegarding()
    {
        var completed = CompletedMember();
        completed.Attributes.Remove(EngineEventColumns.BlockId);
        completed.Sealed();
        var (rig, payload, _) = await RigAsync(completed);

        var (outcome, log) = await RunLoggedAsync(rig, payload);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StoredState(EvaluationRig.RunId(payload)).ErrorCode.Should().BeNull();
        PlanOf(rig, payload).Intents.OfType<CreateTaskIntent>().Should().NotContain(i => i.MemberKey.EndsWith("/followUp", StringComparison.Ordinal));
        log.Count(RulesEvaluationEvents.CompletionRegardingDropped).Should().Be(0, "no block is not a Task-side code");
    }

    // ── uac-r2 pass 1 F2: a Task-side code evaluates with no regarding ──

    [Theory(DisplayName = "H-4 job (must fire, uac-r2 pass 1 F2): a completed Task that cannot be named leaves the Action evaluated with NO regarding: the rules its code triggers still planned, no on-outcome remedy, the code counted at Warning")]
    [InlineData("keyEdited", CompletionRegardingCodes.TaskNotFound)]
    [InlineData("deleted", CompletionRegardingCodes.TaskNotFound)]
    [InlineData("person", CompletionRegardingCodes.TaskNotFound)]
    [InlineData("unstamped", CompletionRegardingCodes.TaskUntrusted)]
    [InlineData("notVerified", CompletionRegardingCodes.TaskUntrusted)] // task 405h
    [InlineData("otherRight", CompletionRegardingCodes.OtherRight)]
    [InlineData("reopened", CompletionRegardingCodes.NotCompleted)]
    [InlineData("otherOutcome", CompletionRegardingCodes.NotCompleted)]
    [InlineData("waivedKeyAbandonedClose", CompletionRegardingCodes.NotCompleted)]
    [InlineData("otherDate", CompletionRegardingCodes.NotCompleted)]
    [InlineData("otherClosedOn", CompletionRegardingCodes.NotCompleted)]
    [InlineData("identity", CompletionRegardingCodes.Identity)]
    [InlineData("tooMany", CompletionRegardingCodes.TooMany)]
    public async Task Job_AnUnnamedCompletedTask_IsEvaluatedWithNoRegarding(string how, string code)
    {
        // waivedKeyAbandonedClose (F3, M3b): both outcomes close as Closed with the same provenance date, so only the outcome choice tells them
        // apart; the remedy is on Waived, so a regarding taken from the key alone would fire it. otherClosedOn: a Waived close whose provenance
        // ClosedOn is not the base date (M11).
        var (taskOutcome, keyOutcome) = how switch
        {
            "otherOutcome" => (ContentCompletionOutcome.Completed, ContentCompletionOutcome.Waived),
            "waivedKeyAbandonedClose" => (ContentCompletionOutcome.Abandoned, ContentCompletionOutcome.Waived),
            "otherClosedOn" => (ContentCompletionOutcome.Waived, ContentCompletionOutcome.Waived),
            _ => (ContentCompletionOutcome.Completed, ContentCompletionOutcome.Completed),
        };
        var completed = CompletedMember(outcome: taskOutcome,
            right: how == "otherRight" ? Guid.Parse("42000000-0000-4000-8000-0000000004a4") : null,
            createdBy: how == "person" ? RunRowsFake.Person : null);
        var (rig, payload, action) = await RigAsync(completed, keyOutcome);
        var sibling = OpenSibling();
        rig.Rows.Rows[sibling.Id] = sibling;
        switch (how)
        {
            case "keyEdited":
                action[EngineEventColumns.IntentKey] = CompletionActions.ActionId(Guid.NewGuid().ToString("D"), ContentCompletionOutcome.Completed, CompletionCode);
                action.Sealed();
                break;
            case "deleted":
                rig.Rows.Rows.TryRemove(completed.Id, out _);
                break;
            case "unstamped":
                completed.Attributes.Remove(EngineEventColumns.EngineRight);
                completed.Sealed();
                break;
            case "notVerified":
                completed[EngineEventColumns.ReleaseId] = "another-release";
                break;
            case "reopened":
                completed[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
                break;
            case "otherDate":
                completed[EventStateColumns.CompletedDate] = CompletedOn.AddDays(-7).ToDateTime(TimeOnly.MinValue);
                break;
            case "otherClosedOn":
                completed[EngineEventColumns.FieldProvenance] = FieldProvenance.With(null,
                [(EngineEventColumns.CompletionOutcome, FieldProvenanceEntry.For(FieldValueSource.Human, CompletionOutcomeChoice.Of(taskOutcome), Guid.NewGuid()) with
                {
                    ClosedBy = RunRowsFake.Person.ToString("D"),
                    ClosedOn = CompletedOn.AddDays(-7).ToString(EngineEventWriter.ClosedOnFormat, System.Globalization.CultureInfo.InvariantCulture),
                })]);
                break;
            case "identity":
                completed[EngineEventColumns.BlockId] = EngineOpenBlockReaderTests.BlockOf(Guid.NewGuid(), DeadlineRule);
                completed.Sealed();
                break;
            case "tooMany":
                for (var i = 0; i < CompletionRegarding.MaxCandidates; i++)
                {
                    var closed = CompletedMember("ext1");
                    rig.Rows.Rows[closed.Id] = closed;
                }

                break;
        }

        var (outcome, log) = await RunLoggedAsync(rig, payload);

        outcome.Status.Should().Be(JobStatus.Completed, "evaluated as master evaluates it: the Action's other rules are not dropped");
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.ErrorCode.Should().BeNull();
        var plan = PlanOf(rig, payload);
        plan.Intents.OfType<CloseTaskIntent>().Should().Contain(i => i.MemberKey.StartsWith(Block, StringComparison.Ordinal),
            "the code still closes its closure group (US-DES-CPA's CPA group lists US.DES.CPA.FILED): the other rules it triggers are planned");
        FollowUps(plan, Block).Should().BeEmpty("no regarding from untrusted data, so no on-outcome remedy");
        rig.Executor.Requests.Should().ContainSingle("the plan is executed");
        log.Entries.Where(e => e.Event.Id == RulesEvaluationEvents.CompletionRegardingDropped.Id)
            .Should().ContainSingle().Which.Should().Match<(LogLevel Level, EventId Event, string Message)>(e => e.Level == LogLevel.Warning && e.Message.Contains(code));
    }

    // ── Must fire: the Action-side refusal and the retried fault ──

    [Theory(DisplayName = "H-4 job (must fire): a completion Action that is not trusted (no intent key; no source Action, unless its key is a renewal period's of its own right and code) fails the run; nothing evaluated or executed")]
    [InlineData("noKey")]
    [InlineData("noSource")]
    [InlineData("noSource, another right's period key")]
    [InlineData("noSource, another code's period key")]
    [InlineData("noSource, a period past the last")]
    public async Task Job_AnUntrustedCompletionAction_FailsTheRun(string how)
    {
        var (rig, payload, action) = await RigAsync(CompletedMember());
        action.Attributes.Remove(how == "noKey" ? EngineEventColumns.IntentKey : EngineEventColumns.SourceAction);
        action[EngineEventColumns.IntentKey] = how switch
        {
            "noSource, another right's period key" => CompletionActionKey.For(Guid.NewGuid(), CompletionCode, 3),
            "noSource, another code's period key" => CompletionActionKey.For(Right, "US.TM.RENEWAL.OTHER", 3),
            "noSource, a period past the last" => CompletionActionKey.For(Right, CompletionCode, Spaarke.Dataverse.Ip.IpRenewalRowId.MaxPeriod + 1),
            _ => action.GetAttributeValue<string>(EngineEventColumns.IntentKey),
        };
        action.Sealed();

        var (outcome, log) = await RunLoggedAsync(rig, payload);

        outcome.Status.Should().Be(JobStatus.Poisoned, "the same rows give the same answer: not redelivered");
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.ErrorCode.Should().Be(CompletionRegardingCodes.ActionUntrusted);
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.PlanStored.Should().BeFalse("nothing is planned from untrusted data");
        rig.Executor.Requests.Should().BeEmpty();
        log.Count(RulesEvaluationEvents.CompletionRegardingDropped).Should().Be(0, "an untrusted Action is refused, never evaluated without its regarding");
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

    [Fact(DisplayName = "H-4: the regarding is the open-block read's classification with the key's outcome; left out by that read, identity; no block, none")]
    public void TheRegarding_IsTheReadersClassification()
    {
        var read = new CompletionRegardingRead(Guid.NewGuid(), InBlock: true, ContentCompletionOutcome.Abandoned, null);

        var (regarding, code) = read.RegardingOf(new EngineRegardedMember(Block, "ssp"));
        code.Should().BeNull();
        (regarding!.BlockId, regarding.MemberKey, regarding.Outcome).Should().Be((Block, "ssp", ContentCompletionOutcome.Abandoned));

        read.RegardingOf(null).Should().Be(((ActionRegarding?)null, CompletionRegardingCodes.Identity));
        (read with { InBlock = false }).RegardingOf(null).Should().Be(((ActionRegarding?)null, (string?)null), "a cycle's Task: nothing to regard, no code");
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

    [Fact(DisplayName = "405ad: the notPayableAction of a Task type is a completion Action code too, and only where the catalog has it")]
    public void ANotPayableCode_IsACompletionCode()
    {
        CompletionRegarding.IsCompletionCode(RenewalReleaseTestData.CatalogWithNotPayable(), RenewalReleaseTestData.NotPayableAction).Should().BeTrue();
        CompletionRegarding.IsCompletionCode(RenewalReleaseTestData.CatalogWithNotPayable(), RenewalReleaseTestData.PaidAction).Should().BeTrue();
        CompletionRegarding.IsCompletionCode(RenewalReleaseTestData.CatalogWithNotPayable(), TaskMissedAction.TypeCode).Should().BeFalse();
        CompletionRegarding.IsCompletionCode(MissWorld.Release.Value.Catalog, RenewalReleaseTestData.NotPayableAction).Should().BeFalse();
    }

    [Fact(DisplayName = "H-4: every code fits sprk_errorcode (50) and is distinct; the Task-side codes are the final codes about the Task, never the Action's or the fault's")]
    public void TheCodes_FitTheColumn()
    {
        CompletionRegardingCodes.All.Should().OnlyHaveUniqueItems();
        CompletionRegardingCodes.All.Should().OnlyContain(c => c.Length <= 50);
        CompletionRegardingCodes.TaskSide.Should().BeEquivalentTo(
        [
            CompletionRegardingCodes.TaskNotFound, CompletionRegardingCodes.TaskUntrusted, CompletionRegardingCodes.OtherRight,
            CompletionRegardingCodes.NotCompleted, CompletionRegardingCodes.Identity, CompletionRegardingCodes.TooMany,
        ]);
    }
}
