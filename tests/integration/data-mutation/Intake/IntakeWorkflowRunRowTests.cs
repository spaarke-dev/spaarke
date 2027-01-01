using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// A workflow's run is a row of the same table and job type as an intake run, and names no service request (task 063h): intake's readers of the
/// job type leave it alone, and an intake run beside it reads as always.
/// </summary>
public sealed class IntakeWorkflowRunRowTests
{
    private static readonly Guid WorkflowRun = Guid.Parse("1a5e063f-0000-4000-8000-0000000000e1");

    private readonly IntakeRunTestBed _bed = new();

    public IntakeWorkflowRunRowTests() => _bed.Dataverse.Seed(new Entity(IntakeRunStore.RunEntity, WorkflowRun)
    {
        [IntakeRunStore.RunJobType] = new OptionSetValue((int)ProcessingJobType.IntakeRun),
        [IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.InProgress),
        [IntakeRunStore.RunCurrentStage] = IntakeRunStage.Analyse.ToString(),
        [IntakeRunStore.RunHarnessKey] = "wf:compare",
        [IntakeRunStore.RunState] = new DurableRunState(WorkflowRun, Guid.NewGuid(), [Guid.NewGuid()]).Serialize(WorkflowRun),
    });

    [Fact(DisplayName = "063h intake: the run list and the run detail show the intake run and not the workflow's run")]
    public async Task AdminReads_LeaveAWorkflowRunOut()
    {
        var intakeRun = await _bed.CreateRunAsync();

        (await ListedAsync()).Should().Equal(intakeRun);
        (await _bed.Store.ReadRunAdminAsync(WorkflowRun, CancellationToken.None)).Should().BeNull();
        (await _bed.Store.ReadRunAdminAsync(intakeRun, CancellationToken.None)).Should().NotBeNull();
    }

    [Fact(DisplayName = "063h intake: a re-drive and an engine timeout aimed at a workflow's run write nothing and send nothing")]
    public async Task RedriveAndTimeout_LeaveAWorkflowRunAlone()
    {
        var timeout = new IntakeEngineTimeoutJobHandler(_bed.Store, _bed.Jobs.Object, NullLogger<IntakeEngineTimeoutJobHandler>.Instance);
        var job = IntakeEngineTimeoutJobHandler.CreateJob(
            new IntakeEngineDispatchId(WorkflowRun, IntakeEngineOperations.Segment, 1), IntakeRunTestBed.CorrelationId, _bed.Time.GetUtcNow());

        // The timeout finds the very step it is about: only its harness key and the missing request tell that the run is not intake's.
        var row = _bed.Dataverse.Get(IntakeRunStore.RunEntity, WorkflowRun);
        row[IntakeRunStore.RunState] = new IntakeRunState
        {
            Awaiting = new IntakeAwaitingStep(IntakeEngineOperations.Segment, _bed.Time.GetUtcNow(), Dispatched: true),
            DispatchAttempts = { [IntakeEngineOperations.Segment] = 1 },
        }.Serialize();
        row[IntakeRunStore.RunEngineExecution] = new IntakeEngineDispatchId(WorkflowRun, IntakeEngineOperations.Segment, 1).Key;
        _bed.Dataverse.Seed(row);

        (await timeout.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        (await _bed.Store.RecordRedriveAsync(WorkflowRun, CancellationToken.None)).Outcome.Should().Be(IntakeRedriveMarkOutcome.NotFound);

        _bed.Dataverse.RunWrites(WorkflowRun).Should().BeEmpty();
        _bed.Enqueued.Should().BeEmpty();
    }

    [Theory(DisplayName = "063h intake: a run whose request was deleted stays in the list and the detail, and an engine timeout still holds it")]
    [InlineData(null)]
    [InlineData("nda")]
    public async Task RunWithoutItsRequest_StaysAnIntakeRun(string? harnessKey)
    {
        var intakeRun = await _bed.CreateRunAsync();
        var dispatch = new IntakeEngineDispatchId(intakeRun, IntakeEngineOperations.Segment, 1);
        var row = _bed.Dataverse.Get(IntakeRunStore.RunEntity, intakeRun);
        row.Attributes.Remove(IntakeRunStore.RunRequest);
        row.Attributes.Remove(IntakeRunStore.RunHarnessKey);
        if (harnessKey is not null)
        {
            row[IntakeRunStore.RunHarnessKey] = harnessKey;
        }

        row[IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.InProgress);
        row[IntakeRunStore.RunState] = new IntakeRunState
        {
            Awaiting = new IntakeAwaitingStep(IntakeEngineOperations.Segment, _bed.Time.GetUtcNow(), Dispatched: true),
            DispatchAttempts = { [IntakeEngineOperations.Segment] = 1 },
        }.Serialize();
        row[IntakeRunStore.RunEngineExecution] = dispatch.Key;
        _bed.Dataverse.Seed(row);

        (await ListedAsync()).Should().Equal(intakeRun);
        (await _bed.Store.ReadRunAdminAsync(intakeRun, CancellationToken.None)).Should().NotBeNull();

        var timeout = new IntakeEngineTimeoutJobHandler(_bed.Store, _bed.Jobs.Object, NullLogger<IntakeEngineTimeoutJobHandler>.Instance);
        var job = IntakeEngineTimeoutJobHandler.CreateJob(dispatch, IntakeRunTestBed.CorrelationId, _bed.Time.GetUtcNow());
        (await timeout.ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        _bed.Dataverse.Get(IntakeRunStore.RunEntity, intakeRun).GetAttributeValue<string>(IntakeRunStore.RunErrorCode)
            .Should().Be(IntakeEngineCodes.Timeout);
    }

    /// <summary>The ids the list shows. The test bed answers a query's own conditions; its nested filters are answered here.</summary>
    private async Task<IReadOnlyList<Guid>> ListedAsync()
    {
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns(async (QueryExpression query, CancellationToken ct) =>
            {
                var rows = await _bed.Dataverse.Object.RetrieveMultipleAsync(query, ct);
                return new EntityCollection(rows.Entities.Where(row => query.Criteria.Filters.All(f => Meets(row, f))).ToList());
            });
        var store = new IntakeRunStore(
            entities.Object, _bed.Ownership.Object, _bed.Signals.Object, _bed.Status.Notifier, _bed.Time, NullLogger<IntakeRunStore>.Instance);
        return (await store.ListRunsAsync(status: null, stage: null, pageSize: 50, page: 1, CancellationToken.None)).Runs.Select(r => r.RunId).ToList();
    }

    /// <summary>As Dataverse answers: an empty column meets no text condition, also not a negative one.</summary>
    private static bool Meets(Entity row, FilterExpression filter)
    {
        filter.Filters.Should().BeEmpty();
        var answers = filter.Conditions.Select(c =>
        {
            var value = row.Contains(c.AttributeName) ? row[c.AttributeName] : null;
            return c.Operator switch
            {
                ConditionOperator.Null => value is null,
                ConditionOperator.NotNull => value is not null,
                ConditionOperator.DoesNotBeginWith => value is string text && !text.StartsWith((string)c.Values[0], StringComparison.OrdinalIgnoreCase),
                _ => throw new NotSupportedException($"{c.Operator} is not answered here."),
            };
        });
        return filter.FilterOperator == LogicalOperator.Or ? answers.Any(a => a) : answers.All(a => a);
    }
}
