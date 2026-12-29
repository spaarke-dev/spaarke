using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// spaarke-rules-engine-r1 task 403: undo of a completion decides to cancel only engine-created rows nobody has touched since, and refuses
/// the whole undo, naming the touched rows, when any was changed (never forced).
/// </summary>
public sealed class UndoServiceTests
{
    private static readonly Guid Completion = Guid.Parse("40300000-0000-4000-8000-000000000201");
    private static readonly Guid NextRenewal = Guid.Parse("40300000-0000-4000-8000-000000000202");
    private static readonly Guid Person = Guid.Parse("40300000-0000-4000-8000-0000000000e2");

    private static readonly Guid Right = Guid.Parse("40300000-0000-4000-8000-0000000000f1");

    /// <summary>The BFF's own systemuser: the run rows it writes carry it as <c>createdby</c> and <c>modifiedby</c>.</summary>
    private static readonly Guid App = Guid.Parse("40300000-0000-4000-8000-0000000000a1");

    private static readonly Guid RunId = RunRecorder.RunIdFor(Completion, Right, EvaluateActionJobHandler.DefaultPassKey);

    private readonly Mock<IGenericEntityService> _dataverse = new();

    // The run is read by the real RunRecorder (uac-r2 access review F1: who wrote the row is part of the answer).
    private readonly Mock<IGenericEntityService> _runRows = new();

    private Entity _action = EventOutcomeTestData.EngineRow(Completion,
        (UndoService.CreatedByColumn, new EntityReference("systemuser", App)),
        (EngineEventColumns.SourceAction, SourceDeletedTestData.Reference(SourceDeletedTestData.Source)));
    private readonly List<Entity> _created = [];
    private Entity? _run = RunRow(RulesRunStatus.Completed);

    public UndoServiceTests()
    {
        _runRows.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        _runRows.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, RunId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(() => _run is { } row
                ? Task.FromResult(row)
                : Task.FromException<Entity>(new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" })));
        _dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                var condition = q.Criteria.Conditions.Single();
                condition.Values.Single().Should().Be(Completion);
                return condition.AttributeName == EngineEventColumns.SourceAction
                    ? new EntityCollection(_created.ToList())
                    : new EntityCollection([_action]);
            });
    }

    [Fact]
    public async Task Undo_CancelsTheNextRenewalTheCompletionCreated()
    {
        _created.Add(Untouched(NextRenewal));

        var decision = await Service().DecideAsync(Completion, Right, CancellationToken.None);

        decision.State.Should().Be(UndoState.Ready);
        decision.Rows.Should().Equal([NextRenewal]);
        decision.Touched.Should().BeEmpty();
    }

    [Fact]
    public async Task Undo_LeavesOutATaskMissedChild_ButStillListsAnOrdinaryOne()
    {
        // #4365: SYS.TASK.MISSED records that a deadline passed; undoing the completion must not cancel that record.
        var missed = Guid.Parse("40300000-0000-4000-8000-000000000204");
        _created.Add(Untouched(NextRenewal, (CreateTaskHandler.TypeCodeColumn, "RENEWAL.NEXT")));
        _created.Add(Untouched(missed, (CreateTaskHandler.TypeCodeColumn, TaskMissedAction.TypeCode)));

        var decision = await Service().DecideAsync(Completion, Right, CancellationToken.None);

        decision.State.Should().Be(UndoState.Ready);
        decision.Rows.Should().Equal([NextRenewal], "the ordinary child is listed and the missed record is not");
        // The fake ignores column sets, so pin that the read asks for the type code the filter reads.
        _dataverse.Verify(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.Criteria.Conditions.Single().AttributeName == EngineEventColumns.SourceAction
            && q.ColumnSet.Columns.Contains(CreateTaskHandler.TypeCodeColumn)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Undo_ATaskMissedChildAPersonChanged_DoesNotRefuseTheUndo()
    {
        // The record is left out whether touched or not: a person's edit of it must not hold the undo of the real children.
        var missed = Guid.Parse("40300000-0000-4000-8000-000000000204");
        _created.Add(Untouched(NextRenewal));
        _created.Add(Untouched(missed, (CreateTaskHandler.TypeCodeColumn, TaskMissedAction.TypeCode), (UndoService.ModifiedByColumn, new EntityReference("systemuser", Person))));

        var decision = await Service().DecideAsync(Completion, Right, CancellationToken.None);

        decision.State.Should().Be(UndoState.Ready);
        decision.Rows.Should().Equal([NextRenewal]);
        decision.Touched.Should().BeEmpty();
    }

    [Theory(DisplayName = "405h must-fire: a row that says it is a record of a passed date and is not verified is not left out: it refuses the undo and is named")]
    [InlineData("its type code was changed to say so")]
    [InlineData("it has no seal")]
    public async Task Undo_ARowThatOnlySaysItIsATaskMissedRecord_RefusesTheUndo(string how)
    {
        var other = Guid.Parse("40300000-0000-4000-8000-000000000204");
        var row = Untouched(other, (CreateTaskHandler.TypeCodeColumn, how == "it has no seal" ? TaskMissedAction.TypeCode : "RENEWAL.NEXT"));
        row[CreateTaskHandler.TypeCodeColumn] = TaskMissedAction.TypeCode;
        if (how == "it has no seal")
            row[EngineEventColumns.EngineSeal] = null;
        _created.Add(Untouched(NextRenewal));
        _created.Add(row);

        var decision = await Service().DecideAsync(Completion, Right, CancellationToken.None);

        decision.Should().BeEquivalentTo(new UndoDecision(UndoState.Refused, [], [other], UndoCodes.Touched));
    }

    [Theory(DisplayName = "405d must-fire: a notice on a right that the completion caused is left out of its undo, touched by a person or not")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_LeavesOutARightNotice(bool touched)
    {
        var notice = Untouched(Guid.Parse("40300000-0000-4000-8000-000000000205")).AsNotice(RightNoticeSamples.Open);
        if (touched)
            notice[UndoService.ModifiedByColumn] = new EntityReference("systemuser", Person);
        _created.Add(Untouched(NextRenewal));
        _created.Add(notice);

        (await Service().DecideAsync(Completion, Right, CancellationToken.None)).Should().BeEquivalentTo(new UndoDecision(UndoState.Ready, [NextRenewal], [], null));

        // The fake ignores column sets, so pin that the read asks for what tells a notice.
        _dataverse.Verify(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.Criteria.Conditions.Single().AttributeName == EngineEventColumns.SourceAction
            && q.ColumnSet.Columns.Contains(CreateTaskHandler.TypeCodeColumn) && q.ColumnSet.Columns.Contains(EngineEventColumns.MemberKey)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "405d must-fire: a row that only says it is a notice, and is not verified, refuses the undo and is named")]
    public async Task Undo_ARowThatOnlySaysItIsANotice_RefusesTheUndo()
    {
        var other = Guid.Parse("40300000-0000-4000-8000-000000000205");
        var row = Untouched(other).AsNotice(RightNoticeSamples.Open);
        row[EngineEventColumns.EngineSeal] = null;
        _created.Add(Untouched(NextRenewal));
        _created.Add(row);

        (await Service().DecideAsync(Completion, Right, CancellationToken.None)).Should().BeEquivalentTo(new UndoDecision(UndoState.Refused, [], [other], UndoCodes.Touched));
    }

    [Fact]
    public async Task Undo_RefusesWhenThatRenewalHasBeenEdited_AndNamesIt()
    {
        _created.Add(Untouched(NextRenewal, (UndoService.ModifiedByColumn, new EntityReference("systemuser", Person))));

        var decision = await Service().DecideAsync(Completion, Right, CancellationToken.None);

        decision.Should().BeEquivalentTo(new UndoDecision(UndoState.Refused, [], [NextRenewal], UndoCodes.Touched), "never forced (the brief's escalation)");
    }

    [Theory]
    [InlineData("rescheduled")]
    [InlineData("reassigned")]
    [InlineData("closed")]
    [InlineData("not-engine")]
    [InlineData("no-modifiedby")]
    [InlineData("refiled")]
    [InlineData("not-verified")] // task 405h
    public async Task AnyOtherSignOfATouch_RefusesTheWholeUndo(string touch)
    {
        var other = Guid.Parse("40300000-0000-4000-8000-000000000203");
        var row = Untouched(other);
        switch (touch)
        {
            case "rescheduled":
                row[UndoService.RescheduledByColumn] = new EntityReference("systemuser", Person);
                break;
            case "reassigned":
                row[UndoService.ReassignedByColumn] = new EntityReference("systemuser", Person);
                break;
            case "closed":
                row[UndoService.StateColumn] = new OptionSetValue(1);
                break;
            case "not-engine":
                row.Attributes.Remove(EngineEventColumns.RuleKey);
                break;
            case "not-verified":
                row[EngineEventColumns.MemberKey] = "another-member";
                break;
            case "refiled":
                // Review F1: a re-file whose app-only restamp set modifiedby back to the engine identity is still a person's change.
                row[EngineEventCreator.RegardingEventColumn] = new EntityReference("sprk_matter", Guid.NewGuid());
                break;
            default:
                row.Attributes.Remove(UndoService.ModifiedByColumn);
                break;
        }

        _created.Add(Untouched(NextRenewal));
        _created.Add(row);

        var decision = await Service().DecideAsync(Completion, Right, CancellationToken.None);

        decision.State.Should().Be(UndoState.Refused);
        decision.Rows.Should().BeEmpty("one touched row refuses the whole undo");
        decision.Touched.Should().Equal([other]);
    }

    [Fact]
    public async Task ACompletionActionThatIsNotAnEngineRow_IsRefused()
    {
        _action = new Entity(EngineEventColumns.Table, Completion);
        _created.Add(Untouched(NextRenewal));

        var decision = await Service().DecideAsync(Completion, Right, CancellationToken.None);

        decision.Code.Should().Be(UndoCodes.NotEngineAction);
        decision.Rows.Should().BeEmpty();
    }

    [Fact(DisplayName = "405h must-fire: a completion Action that does not match its seal is refused with the seal code, and names no row; one with its source link has no text of its own")]
    public async Task ACompletionActionThatIsNotVerified_IsRefused()
    {
        _action[EngineEventColumns.MemberKey] = "another-member";
        _created.Add(Untouched(NextRenewal));

        (await Service().DecideAsync(Completion, Right, CancellationToken.None))
            .Should().BeEquivalentTo(new UndoDecision(UndoState.Refused, [], [], Sprk.Bff.Api.Services.Rules.Execution.Core.ExecutorCodes.SealRefused,
                "This can't be undone here: the rules engine cannot use the Action, because its record is not verified. Ask the rules administrator."));
    }

    [Fact(DisplayName = "405h must-fire: a row the completion created that is not verified is named as touched, and logged once with its id and the reason")]
    public async Task ACreatedRowThatIsNotVerified_IsLogged()
    {
        var row = Untouched(NextRenewal);
        row[EngineEventColumns.MemberKey] = "another-member";
        _created.Add(row);
        var log = new Sprk.Bff.Api.Tests.Services.Rules.Admin.CapturingLogger<UndoService>();

        var decision = await Service(log).DecideAsync(Completion, Right, CancellationToken.None);

        decision.State.Should().NotBe(UndoState.Ready);
        log.Entries.Where(e => e.Event == Sprk.Bff.Api.Services.Rules.Execution.Core.RulesExecutionEvents.EngineSealRefused).Should().ContainSingle()
            .Which.Message.Should().Contain(row.Id.ToString()).And.Contain(EngineRowSeal.SealMismatch).And.NotContain("another-member");
    }

    [Fact(DisplayName = "405h must-fire: a completion Action whose source link is empty is refused with a code and a text of its own, and no source Action is asked for")]
    public async Task ACompletionActionWithoutItsSourceLink_IsRefusedInPlainWords()
    {
        _action = SourceDeletedTestData.CompletionAction(Completion, Right, App);
        _created.Add(Untouched(NextRenewal));

        var decision = await Service().DecideAsync(Completion, Right, CancellationToken.None);

        decision.Should().BeEquivalentTo(new UndoDecision(UndoState.Refused, [], [], UndoCodes.SourceActionDeleted, UndoCodes.SourceActionDeletedDetail));
        decision.Detail.Should().Contain("deleted").And.Contain("can't be undone here").And.Contain("one by one").And.NotContainEquivalentOf("missed");
        _dataverse.Verify(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(RulesRunStatus.InProgress)]
    [InlineData(RulesRunStatus.Failed)]
    public async Task BeforeTheCompletionsEvaluationHasCompleted_UndoIsPending_NeverAnEmptyReady(RulesRunStatus? status)
    {
        _run = status is { } s ? RunRow(s) : null;

        var decision = await Service().DecideAsync(Completion, Right, CancellationToken.None);

        decision.Should().BeEquivalentTo(new UndoDecision(UndoState.Pending, [], [], UndoCodes.EvaluationPending),
            "what the queued evaluation will create is not known yet (review F1)");
    }

    /// <summary>
    /// uac-r2 access review F1: a team member can create, write and share run rows at Basic depth and the run id is predictable, so a
    /// Completed run row they created, or one they changed after the job wrote it, is not evidence the evaluation completed.
    /// </summary>
    [Theory]
    [InlineData("foreign-created")]
    [InlineData("foreign-modified")]
    [InlineData("created-on-behalf")]
    [InlineData("no-creator")]
    [InlineData("another-run")]
    [InlineData("marked-tampered")]
    [InlineData("foreign-other-job-type")]
    public async Task ACompletedRunRowThisApplicationDidNotWriteAlone_IsRefused_NeverReady(string how)
    {
        _created.Add(Untouched(NextRenewal));
        var person = new EntityReference("systemuser", Person);
        switch (how)
        {
            case "foreign-created":
                _run = RunRow(RulesRunStatus.Completed, createdBy: Person, modifiedBy: Person);
                break;
            case "foreign-modified":
                _run = RunRow(RulesRunStatus.Completed, modifiedBy: Person);
                break;
            case "created-on-behalf":
                _run = RunRow(RulesRunStatus.Completed);
                _run["createdonbehalfby"] = person;
                break;
            case "no-creator":
                _run = RunRow(RulesRunStatus.Completed);
                _run.Attributes.Remove("createdby");
                break;
            case "another-run":
                _run = RunRow(RulesRunStatus.Completed, stateRunId: Guid.Parse("40300000-0000-4000-8000-0000000000b1"));
                break;
            case "foreign-other-job-type":
                _run = RunRow(RulesRunStatus.Completed, createdBy: Person, modifiedBy: Person);
                _run[RunRecorder.JobTypeColumn] = new OptionSetValue((int)Sprk.Bff.Api.Models.ProcessingJobType.RulesEvaluation - 1);
                break;
            default:
                _run = RunRow(RulesRunStatus.Failed, errorCode: "rules.run.tampered");
                break;
        }

        var decision = await Service().DecideAsync(Completion, Right, CancellationToken.None);

        decision.State.Should().Be(UndoState.Refused);
        decision.Code.Should().Be("rules.undo.run_tampered");
        decision.Rows.Should().BeEmpty("nothing is cancelled on the word of a run row the job did not write");
    }

    private UndoService Service(Microsoft.Extensions.Logging.ILogger<UndoService>? log = null) =>
        new(_dataverse.Object, new RunRecorder(_runRows.Object, Mock.Of<IRecordOwnershipResolver>(), TimeProvider.System, NullLogger<RunRecorder>.Instance),
            log ?? NullLogger<UndoService>.Instance);

    /// <summary>The completion's run row as the job writes it (job type 9, the run document, the application as creator and modifier).</summary>
    private static Entity RunRow(RulesRunStatus status, Guid? createdBy = null, Guid? modifiedBy = null, Guid? stateRunId = null, string? errorCode = null)
    {
        var state = new RulesRunState
        {
            RunId = stateRunId ?? RunId,
            ActionEventId = Completion,
            RightId = Right,
            PassKey = EvaluateActionJobHandler.DefaultPassKey,
            AsOf = "2026-12-09",
            EvaluatedAt = "2026-12-09T12:00:00Z",
            Status = status,
            ErrorCode = errorCode,
        };
        return new Entity(RunRecorder.RunEntity, RunId)
        {
            [RunRecorder.JobTypeColumn] = new OptionSetValue((int)Sprk.Bff.Api.Models.ProcessingJobType.RulesEvaluation),
            [RunRecorder.ResultColumn] = state.Serialize(),
            ["createdby"] = new EntityReference("systemuser", createdBy ?? App),
            ["modifiedby"] = new EntityReference("systemuser", modifiedBy ?? App),
        };
    }

    private static Entity Untouched(Guid id, params (string Column, object? Value)[] overrides)
    {
        var row = EventOutcomeTestData.EngineRow(id,
            (UndoService.StateColumn, new OptionSetValue(0)),
            (UndoService.CreatedByColumn, new EntityReference("systemuser", App)),
            (UndoService.ModifiedByColumn, new EntityReference("systemuser", App)),
            (EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, Completion)),
            (EngineEventCreator.RegardingEventColumn, new EntityReference(EngineEventColumns.Table, Completion)));
        foreach (var (column, value) in overrides)
            row[column] = value;
        return row.Sealed();
    }
}
