using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 405h (uac-r2, 2026-12-23), the whole way: the real completion enqueuer creates a paid period's completion Action through the
/// real engine creator and the real <c>RecordCreationService</c>; its source Action is then deleted, so both links are empty and the rest of the row is as it
/// was created; the job that create submitted is evaluated, and the next period is there.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private const string RenewalFeePaid = "US.PAT.MAINT.FEE.PAID";

    /// <summary>The completion Action of period 1, created by the real enqueuer, as Dataverse then holds it, and the job it submitted.</summary>
    private async Task<(Entity Row, IReadOnlyDictionary<string, object?> Body, JobContract Job)> ThePaidPeriodsActionAsync()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var submitted = new List<JobContract>();

        var result = await RaiseThePaidPeriodAsync(submitted);

        result.State.Should().Be(CompletionRecordState.Enqueued, result.Code);
        var (_, id, fields) = _creates.Should().ContainSingle("the Action, its seal and its provenance are one write").Subject;
        result.ActionEventId.Should().Be(id);
        return (Stored(id, fields), fields, submitted.Should().ContainSingle().Subject);
    }

    /// <summary>Period 1 of the right was paid, raised by <paramref name="recorder"/> through the real enqueuer and the real creator.</summary>
    private Task<CompletionRecordResult> RaiseThePaidPeriodAsync(List<JobContract> submitted, string recorder = "ip-raise")
    {
        var reads = ReadsOfWhatWasCreated();
        var actions = new CompletionActionEnqueuer(reads.Object, Creator(reads), RenewalReleaseTestData.Jobs(submitted),
            new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance), TrustedRightTestSupport.Over(reads.Object),
            new Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder(reads.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>.Instance), NullLogger<CompletionActionEnqueuer>.Instance);
        return actions.RecordPeriodAsync(
            new RenewalPeriodCompletion(ParentEvent, DoNotRenewExecutionTests.RenewalRight, 1, RenewalFeePaid, new LocalDate(2026, 12, 8), EngineStamp, recorder),
            FixedCorrelation, CancellationToken.None);
    }

    /// <summary>The run rows there are, by id. The marks of a deletion are such rows (task 405an).</summary>
    private readonly Dictionary<Guid, Entity> _runRows = [];

    /// <summary>
    /// The engine's reads over what this class holds: who holds a claim, from the rows the real create wrote; a run row by its id, with Dataverse's own "does not exist" for one
    /// that is not there; and the row of a type code, of which there is none, so the Action is created without its type lookup. Any other query is not answered.
    /// </summary>
    private Mock<IGenericEntityService> ReadsOfWhatWasCreated()
    {
        var reads = ReadsAs(EngineApp);
        reads.Setup(r => r.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) => query.EntityName == "sprk_eventtype_ref"
                ? TypeRows().Object.RetrieveMultipleAsync(query, ct)
                : Task.FromResult(HoldersOfTheClaim(query)));
        reads.Setup(r => r.RetrieveAsync(RunRecorder.RunEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string[] columns, CancellationToken _) =>
                _runRows.TryGetValue(id, out var run) ? Task.FromResult(run.To(columns)) : SourceDeletedTestData.NotFound());
        return reads;
    }

    private EntityCollection HoldersOfTheClaim(QueryExpression query)
    {
        if (query is not { EntityName: EngineEventColumns.Table, LinkEntities.Count: 0, Criteria: { Filters.Count: 0, Conditions: [var asked] } }
            || asked is not { AttributeName: EngineEventColumns.IntentKey, Operator: ConditionOperator.Equal, Values: [string key] })
            throw new NotSupportedException($"No answer to this query of {query.EntityName}.");

        return new EntityCollection([.. _creates
            .Where(c => c.Table == EngineEventColumns.Table && string.Equals(StringOf(c.Fields, EngineEventColumns.IntentKey), key, StringComparison.OrdinalIgnoreCase))
            .Select(c =>
            {
                var row = Stored(c.Id, c.Fields);
                row[RunRecorder.ModifiedByColumn] = row[RunRecorder.CreatedByColumn];
                row[EngineEventColumns.RunId] = StringOf(c.Fields, EngineEventColumns.RunId);
                row[EngineEventColumns.ConfirmationState] = new OptionSetValue(IntOf(c.Fields, EngineEventColumns.ConfirmationState)!.Value);
                return row.To(query.ColumnSet);
            })]);
    }

    [Fact(DisplayName = "405an, over the real create: a period that is raised again finds the Action the first raise created and creates no second one; its own recorder submits the evaluation again, another one does not")]
    public async Task ThePeriodsAction_IsFoundByARepeat_AndNotCreatedAgain()
    {
        var (row, _, job) = await ThePaidPeriodsActionAsync();
        var again = new List<JobContract>();

        var own = await RaiseThePaidPeriodAsync(again);
        var others = await RaiseThePaidPeriodAsync(again, "another-recorder");

        own.Should().Be(new CompletionRecordResult(CompletionRecordState.Enqueued, null, row.Id));
        others.Should().Be(new CompletionRecordResult(CompletionRecordState.AlreadyRecorded, null, row.Id));
        again.Should().ContainSingle().Which.IdempotencyKey.Should().Be(job.IdempotencyKey);
        _createAttempts.Should().ContainSingle();
    }

    [Fact(DisplayName = "405an, over the real create: a period whose Action a person deleted is not recorded again by a repeat; nothing is created or submitted")]
    public async Task ThePeriodsAction_DeletedByAPerson_IsNotCreatedAgain()
    {
        var (row, _, _) = await ThePaidPeriodsActionAsync();
        _creates.Clear(); // the delete, and in its transaction the mark of what the Action had recorded
        var mark = RunRecorder.DeletionMarkRequest(
            new ActionDeletionMark(row.Id, DoNotRenewExecutionTests.RenewalRight, 1, [], null, Instant.FromUtc(2026, 12, 20, 9, 0))
            {
                Outcome = new ActionDeletionOutcome(row.GetAttributeValue<string>(EngineEventColumns.IntentKey), ParentEvent, RunId: null),
            }, ofPeriod: false, Guid.Parse("405a0000-0000-4000-8000-0000000003bb")).Target;
        mark[RunRecorder.CreatedByColumn] = mark[RunRecorder.ModifiedByColumn] = new EntityReference("systemuser", EngineApp);
        _runRows[mark.Id] = mark;
        var again = new List<JobContract>();

        var result = await RaiseThePaidPeriodAsync(again);

        result.Should().Be(new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.DeletedByPerson));
        again.Should().BeEmpty();
        _creates.Should().BeEmpty();
        _createAttempts.Should().ContainSingle("only the first raise created it");
    }

    [Fact(DisplayName = "405h (uac-r2 2026-12-23) must-fire: a period's completion Action keeps the id of its source Action in its provenance, the same value as in its two links and its seal, in the one create")]
    public async Task ThePeriodsAction_IsCreatedWithItsSourceActionsId()
    {
        var (row, body, _) = await ThePaidPeriodsActionAsync();

        FieldProvenance.SourceActionIdOf(StringOf(body, "sprk_fieldprovenance")).Should().Be(ParentEvent);
        row.GetAttributeValue<EntityReference>("sprk_sourceaction").Id.Should().Be(ParentEvent);
        row.GetAttributeValue<EntityReference>("sprk_regardingevent").Id.Should().Be(ParentEvent);
        EngineRowSeal.Verify(row, EngineApp).Verified!.SourceActionId.Should().Be(ParentEvent);
    }

    [Theory(DisplayName = "405h must-not-fire: a row whose create does not ask for it keeps no such id")]
    [MemberData(nameof(EngineRowShapes))]
    public async Task AnyOtherEngineRow_IsCreatedWithoutTheId(string shape)
    {
        TheSourceActionUnder(OrdinaryMatter);

        (await Creator(ReadsAs(EngineApp)).CreateAsync(EngineRoute, TheRow(shape), FixedCorrelation, CancellationToken.None)).Outcome.Should().Be(EngineEventCreateOutcome.Created);

        (StringOf(_creates.Single().Fields, "sprk_fieldprovenance") ?? string.Empty).Should().NotContainEquivalentOf("sourceaction");
    }

    [Theory(DisplayName = "405h (uac-r2 2026-12-23), the whole way: the engine creates a paid period's completion Action, its source Action is deleted, and its evaluation plans and writes the next period, as when that Action is there")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThePeriodsAction_WhoseSourceActionIsDeleted_StillPlansTheNextPeriod(bool deleted)
    {
        var (row, _, job) = await ThePaidPeriodsActionAsync();
        if (deleted)
            row["sprk_sourceaction"] = row["sprk_regardingevent"] = null; // what Dataverse does to the links; nothing else of the row changes

        var (outcome, members) = await DoNotRenewExecutionTests.EvaluateThePaidPeriodAsync(row, job);

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        members.Should().Equal("period:1", "period:2", "period:2/due");
    }

    [Theory(DisplayName = "405h (uac-r2 2026-12-23) must-fire, the whole way to the period after the next: the next period's Task is closed as paid, or IP records it paid elsewhere, IP's raise ends with one completion Action, that one plans the period after, and its Task is closed too; as when the source Action is there")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ThePeriodsAfter_ArePlannedClosedAndRecorded(bool deleted, bool closedByAPerson)
    {
        var (row, _, job) = await ThePaidPeriodsActionAsync();
        if (deleted)
            row["sprk_sourceaction"] = row["sprk_regardingevent"] = null;
        var before = row.Attributes.Where(a => a.Key is not ("createdby" or "versionnumber")).ToDictionary(a => a.Key, a => a.Value);

        var steps = await DoNotRenewExecutionTests.TheTwoPeriodsAfterAsync(row, job, closedByAPerson);

        steps.Should().Equal(
        [
            "evaluate period 1: Completed",
            .. closedByAPerson ? ["close period:2/due: Enqueued", "raise period 2: AlreadyRecorded"] : new[] { "raise period 2: Enqueued" },
            "period:2/due is completed",
            "evaluate period 2: Completed",
            "close period:3/due: Enqueued",
            "period:3/due is completed",
            "completion Actions of period 3: 1",
        ]);
        row.Attributes.Where(a => a.Key is not ("createdby" or "versionnumber")).ToDictionary(a => a.Key, a => a.Value).Should().BeEquivalentTo(before, "the completion Action is left as it is");
    }

    [Theory(DisplayName = "405an (uac-r2 2026-12-26) must-fire, the whole way when every Action of the right is a kept one: a stated mistake makes no Task, its true outcome is taken all the same, and the next period follows it")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMistakeOfAKeptActionsPeriod_IsSettled_AndTheNextPeriodFollows(bool filedUnderItsRight)
    {
        var (row, _, job) = await ThePaidPeriodsActionAsync();
        row["sprk_sourceaction"] = row["sprk_regardingevent"] = null;
        if (filedUnderItsRight)
            row["sprk_regardingipright"] = new EntityReference("sprk_ipright", row.GetAttributeValue<EntityReference>("sprk_engineright").Id);

        var steps = await DoNotRenewExecutionTests.TheTwoPeriodsAfterAsync(row, job, closedByAPerson: false, mistake: true);

        steps.Should().Equal(
            "evaluate period 1: Completed",
            "state the mistake: rules.ip_correction.no_source_action",
            "record the true outcome: Taken, an Action: True",
            "period:2/due is completed",
            "evaluate period 2: Completed",
            "close period:3/due: Enqueued",
            "period:3/due is completed",
            "completion Actions of period 3: 1");
    }

    [Theory(DisplayName = "405h (uac-r2 2026-12-24) must-fire, the whole way for an Action of no renewal period: a Task is closed, the real create makes its completion Action, the Action that Task came from is deleted, and a Task the completion Action raised is closed, as when it is there")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATaskOfAnOrdinaryCompletionAction_IsClosed_AfterItsSourceActionIsDeleted(bool deleted)
    {
        TheSourceActionUnder(OrdinaryMatter);
        var rig = new ClosureTestRig();
        rig.Rows[ParentEvent] = new Entity("sprk_event", ParentEvent) { ["sprk_regardingipright"] = new EntityReference("sprk_ipright", ClosureTestRig.Right) };
        var first = TaskOf(rig, ParentEvent, Guid.Parse("405a0000-0000-4000-8000-0000000003d1"));

        (await CloseAsync(first)).Refusal.Should().BeNull();

        var (_, id, fields) = _creates.Should().ContainSingle("the completion Action, its seal and its provenance are one write").Subject;
        var action = Stored(id, fields);
        action["createdby"] = new EntityReference("systemuser", ClosureTestRig.Engine);
        FieldProvenance.SourceActionIdOf(action.GetAttributeValue<string>("sprk_fieldprovenance")).Should().Be(ParentEvent);
        CompletionRegarding.IsPeriodKey(action.GetAttributeValue<string>("sprk_intentkey"), ClosureTestRig.Right, EventOutcomeTestData.RenewalFiled).Should().BeFalse();
        rig.Rows[id] = action;
        var second = TaskOf(rig, id, Guid.Parse("405a0000-0000-4000-8000-0000000003d2"));
        if (deleted)
        {
            rig.Rows.TryRemove(ParentEvent, out _);
            action["sprk_sourceaction"] = action["sprk_regardingevent"] = null;
        }

        var closed = await CloseAsync(second);

        closed.Refusal.Should().BeNull();
        rig.Status(second).Should().Be(EventStatusCode.Completed);
        EngineRowSeal.Verify(action, ClosureTestRig.Engine).Reason.Should().Be(deleted ? EngineRowSeal.SealMismatch : null, "the completion Action is left as it is");

        Task<ClosureResult> CloseAsync(Guid task) => rig.Service(creator: task == first ? Creator(ReadsOfWhatWasCreated()) : null).CloseAsync(
            task, ClosureTestRig.Request(), rig.Caller(), bulk: false, FixedCorrelation, CancellationToken.None);

        // An open Task the engine raised from the given Action.
        static Guid TaskOf(ClosureTestRig rig, Guid source, Guid id)
        {
            rig.Rows[id] = rig.LoneTask(id);
            rig.Repoint(id, source, "lone-" + id.ToString("N")[^4..]);
            rig.Rows[id].Sealed();
            return id;
        }
    }
}
