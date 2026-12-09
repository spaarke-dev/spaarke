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
    private static readonly Guid Engine = Guid.Parse("40300000-0000-4000-8000-0000000000e1");
    private static readonly Guid Person = Guid.Parse("40300000-0000-4000-8000-0000000000e2");

    private static readonly Guid Right = Guid.Parse("40300000-0000-4000-8000-0000000000f1");

    private readonly Mock<IGenericEntityService> _dataverse = new();
    private readonly Mock<RunRecorder> _runs = new(
        Mock.Of<IGenericEntityService>(), Mock.Of<IRecordOwnershipResolver>(), TimeProvider.System, NullLogger<RunRecorder>.Instance);

    private Entity _action = EventOutcomeTestData.EngineRow(Completion);
    private readonly List<Entity> _created = [];
    private RulesRunStatus? _runStatus = RulesRunStatus.Completed;

    public UndoServiceTests()
    {
        _runs.Setup(r => r.ReadAsync(RunRecorder.RunIdFor(Completion, Right, EvaluateActionJobHandler.DefaultPassKey), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _runStatus is { } status ? new StoredRun(status, null) : null);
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

    [Theory]
    [InlineData(null)]
    [InlineData(RulesRunStatus.InProgress)]
    [InlineData(RulesRunStatus.Failed)]
    public async Task BeforeTheCompletionsEvaluationHasCompleted_UndoIsPending_NeverAnEmptyReady(RulesRunStatus? status)
    {
        _runStatus = status;

        var decision = await Service().DecideAsync(Completion, Right, CancellationToken.None);

        decision.Should().BeEquivalentTo(new UndoDecision(UndoState.Pending, [], [], UndoCodes.EvaluationPending),
            "what the queued evaluation will create is not known yet (review F1)");
    }

    private UndoService Service() => new(_dataverse.Object, _runs.Object, NullLogger<UndoService>.Instance);

    private static Entity Untouched(Guid id, params (string Column, object? Value)[] overrides)
    {
        var row = EventOutcomeTestData.EngineRow(id,
            (UndoService.StateColumn, new OptionSetValue(0)),
            (UndoService.CreatedByColumn, new EntityReference("systemuser", Engine)),
            (UndoService.ModifiedByColumn, new EntityReference("systemuser", Engine)),
            (EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, Completion)),
            (EngineEventCreator.RegardingEventColumn, new EntityReference(EngineEventColumns.Table, Completion)));
        foreach (var (column, value) in overrides)
            row[column] = value;
        return row;
    }
}
