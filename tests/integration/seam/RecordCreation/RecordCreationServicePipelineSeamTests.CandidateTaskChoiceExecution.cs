using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

// Task 408b-2: from a confirmation that leaves out a Task to the Tasks of its Action. The choice row is the one the real recorder writes, the job is the one it submits, and the real evaluate
// job runs it over the committed release and the real plan executor.
public sealed partial class RecordCreationServicePipelineSeamTests
{
    /// <summary>What the evaluation creates its Tasks in, when it is not <see cref="_tasks"/>.</summary>
    private IEngineEventCreator? _creator;

    private Guid ActionOf(DocketCandidate candidate) => ActionIdOf(candidate.Id);

    private Guid EvaluatedChoiceRowOf(DocketCandidate candidate) => RunRecorder.RunIdFor(ActionOf(candidate), _evaluatedRight, RunRecorder.TaskChoicePassKey);

    /// <summary>A person confirmed a candidate and left out the second Task of its plan. The Action and its choice row are where the evaluation reads them.</summary>
    private async Task<(DocketCandidate Candidate, IReadOnlyList<CreateTaskIntent> Tasks, CreateTaskIntent LeftOut, JobContract Job)> AConfirmationWithoutOneTask()
    {
        await TheActionCanBeEvaluated();
        _candidateAccess.ReadableUsers.UnionWith([Cand.Person, Cand.Reviewer]);
        var open = OpenChoiceDoor.Over(await EvaluationRig.CreateAsync(), RulesFactTestSupport.FixtureNames().Single(f => RulesFactTestSupport.RightIdOf(f) == _evaluatedRight));
        _door = open.Door;
        var candidate = AWaitingCandidate();
        await _candidates.RegisterAsync(candidate.Id, candidate.RightId);
        var tasks = await open.TasksAsync(candidate);
        tasks.Should().HaveCountGreaterThan(1);

        (await ConfirmWith(candidate, 1, Cand.Person, tasks[1])).Outcome.Should().Be(DispositionOutcome.Applied);

        TheEvaluatedAction(candidate.Id);
        var row = _candidates.Entries.Single(e => e.Id == EvaluatedChoiceRowOf(candidate));
        _eval.Rows.Rows[row.Id] = row;
        _eval.Rows.Versions[row.Id] = 1;
        return (candidate, tasks, tasks[1], _evaluations.Should().ContainSingle().Subject);
    }

    /// <summary>One delivery of <paramref name="job"/> to the real evaluate job and the real plan executor, which reads and marks the choice row.</summary>
    private Task<JobOutcome> EvaluateWithChoice(JobContract job, CancellationToken ct = default)
    {
        var runs = new WithTheRegister(_candidates, _eval);
        var services = new ServiceCollection()
            .AddSingleton(_eval.Rows.Service)
            .AddSingleton<RenewalInputsReader>(new RenewalInputsDouble(_eval.Rows.Service))
            .AddSingleton<RunRecorder>(runs)
            .AddSingleton(_eval.Store.Store)
            .AddSingleton(_eval.Facts)
            .AddSingleton<IPlanExecutor>(RenewalGuards.Executor(new OutcomeHandlerRegistry([new CreateTaskHandler()]), _creator ?? _tasks, runs: runs))
            .BuildServiceProvider();
        return _eval.Handler(services, _evaluationLog).ProcessAsync(job, ct);
    }

    private RulesRunState RunOf(DocketCandidate candidate, string? passKey = null) => _eval.StoredState(EvaluationRig.RunId(new EvaluateActionPayload(ActionOf(candidate), _evaluatedRight, PassKey: passKey)));

    private RunLeftOutTask StoredEntry(DocketCandidate candidate) => ChoiceIn(_eval.Rows.Rows[EvaluatedChoiceRowOf(candidate)]).Tasks.Should().ContainSingle().Subject;

    private void EveryTaskBut(CreateTaskIntent leftOut, IReadOnlyList<CreateTaskIntent> tasks) =>
        _tasks.Rows.Keys.Should().BeEquivalentTo(tasks.Where(t => t != leftOut).Select(t => t.IntentId));

    [Fact(DisplayName = "408b-2 must-fire, the whole way: a person confirms a candidate without one Task; the evaluation creates the others once, also after a second delivery and in a later pass")]
    public async Task ConfirmWithoutOneTask_ToTasks()
    {
        var (candidate, tasks, leftOut, job) = await AConfirmationWithoutOneTask();

        var outcome = await EvaluateWithChoice(job);

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        EveryTaskBut(leftOut, tasks);
        var run = RunOf(candidate);
        run.Status.Should().Be(RulesRunStatus.Completed, "a Task that was left out is no review item");
        run.Execution!.Intents!.Single(i => i.IntentId == leftOut.IntentId).Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.TaskLeftOut);

        var made = _tasks.Creates;
        (await EvaluateWithChoice(job)).Status.Should().Be(JobStatus.Completed);
        (await EvaluateWithChoice(EvaluationRig.Job(new EvaluateActionPayload(ActionOf(candidate), _evaluatedRight, PassKey: "docket-build:1")))).Status.Should().Be(JobStatus.Completed);

        RunOf(candidate, "docket-build:1").Execution!.Intents!.Single(i => i.IntentId == leftOut.IntentId).Code.Should().Be(ExecutorCodes.TaskLeftOut);
        _tasks.Creates.Should().Be(made);
        EveryTaskBut(leftOut, tasks);
        _evaluationLog.Entries.Should().NotContain(e => e.Message.Contains(leftOut.MemberKey));
        (await Cases()).Should().BeEmpty();
    }

    [Theory(DisplayName = "408b-2 must-fire: an evaluation that ends after its first Task goes on in the next delivery with the choice: the others are created once, the left-out one is not")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnInterruptedEvaluation_KeepsTheChoice(bool theProcessEnds)
    {
        var (_, tasks, leftOut, job) = await AConfirmationWithoutOneTask();
        tasks.Should().HaveCountGreaterThan(2, "a Task is still to be made after the first");
        using var stopping = new CancellationTokenSource();
        var creates = 0;
        _tasks.BeforeCreate = () =>
        {
            if (++creates != 2)
                return;
            if (!theProcessEnds)
                throw new TimeoutException("down");
            stopping.Cancel();
            stopping.Token.ThrowIfCancellationRequested();
        };

        if (theProcessEnds)
            await FluentActions.Awaiting(() => EvaluateWithChoice(job, stopping.Token)).Should().ThrowAsync<OperationCanceledException>();
        else
            (await EvaluateWithChoice(job)).Status.Should().Be(JobStatus.Failed);
        _tasks.Creates.Should().Be(1);

        _tasks.BeforeCreate = null;
        (await EvaluateWithChoice(job)).Status.Should().Be(JobStatus.Completed);

        EveryTaskBut(leftOut, tasks);
        _tasks.Creates.Should().Be(tasks.Count - 1);
    }

    [Fact(DisplayName = "408b-2 must-fire: when the first run gives the Task another date than the person saw, every Task is created and the choice says that it does not count")]
    public async Task AnotherDateThanSeen_CreatesEveryTask()
    {
        var (candidate, tasks, leftOut, job) = await AConfirmationWithoutOneTask();
        var row = _eval.Rows.Rows[EvaluatedChoiceRowOf(candidate)];
        var state = RulesRunState.TryParse(row.GetAttributeValue<string>("sprk_result"))!;
        state.TaskChoice = state.TaskChoice! with { Tasks = [state.TaskChoice.Tasks[0] with { SeenDueDate = "2020-01-15" }] };
        row["sprk_result"] = state.Serialize();

        (await EvaluateWithChoice(job)).Status.Should().Be(JobStatus.Completed);

        _tasks.Rows.Keys.Should().BeEquivalentTo(tasks.Select(t => t.IntentId)).And.Contain(leftOut.IntentId);
        StoredEntry(candidate).Should().Match<RunLeftOutTask>(t => t.NotCounted && t.SeenDueDate == "2020-01-15");
        RunOf(candidate).Status.Should().Be(RulesRunStatus.Completed);
    }

    [Theory(DisplayName = "408b-2 must-fire: while the choice cannot be read no Task is created and the evaluation is retried; the last delivery ends the run with the code; run again, the choice counts")]
    [InlineData(1)]
    [InlineData(JobContract.MaxDeliveryCount)]
    public async Task AnUnreadableChoice_IsRetried(int delivery)
    {
        var (candidate, tasks, leftOut, job) = await AConfirmationWithoutOneTask();
        var down = true;
        var row = EvaluatedChoiceRowOf(candidate);
        _eval.Rows.Mock.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, row, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(() => down ? throw new TimeoutException("down") : Task.FromResult(_eval.Rows.Rows[row]));
        job.DeliveryCount = delivery;

        var outcome = await EvaluateWithChoice(job);

        (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Failed, ExecutorCodes.TaskChoiceUnavailable));
        _tasks.Rows.Should().BeEmpty();
        RunOf(candidate).Status.Should().Be(delivery == 1 ? RulesRunStatus.InProgress : RulesRunStatus.Failed);

        down = false;
        job.DeliveryCount = 1;
        (await EvaluateWithChoice(job)).Status.Should().Be(JobStatus.Completed);
        EveryTaskBut(leftOut, tasks);
    }

    [Fact(DisplayName = "408b-2 must-fire: a choice that somebody else changed creates every Task, is a review item of the run, and is on the administrators' list with ids and a code; when that cannot be written, the job is retried")]
    public async Task AnUntrustedChoice_IsOnTheList()
    {
        var (candidate, tasks, leftOut, job) = await AConfirmationWithoutOneTask();
        _eval.Rows.PersonWrite(EvaluatedChoiceRowOf(candidate), new() { ["sprk_name"] = "x" });
        _candidates.UnwritableEntries.Add(candidate.Id);

        var first = await EvaluateWithChoice(job);

        (first.Status, first.ErrorMessage).Should().Be((JobStatus.Failed, EvaluateActionJobHandler.CandidateUnavailableCode));
        _tasks.Rows.Keys.Should().BeEquivalentTo(tasks.Select(t => t.IntentId));

        _candidates.UnwritableEntries.Clear();
        (await EvaluateWithChoice(job)).Status.Should().Be(JobStatus.Completed);

        _tasks.Creates.Should().Be(tasks.Count);
        var run = RunOf(candidate);
        run.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        run.Diagnostics!.Single(d => d.Kind == RunDiagnostics.TaskChoiceNotTrustedKind).RowIds.Should().Equal(ActionOf(candidate));
        (await Cases()).Should().ContainSingle().Which.Should().Be(new CandidateCase(candidate.Id, CandidateCaseKind.ChoiceNotUsed, TaskChoiceNotUsed.NotTrusted, _evaluatedRight));
        _evaluationLog.Entries.Should().NotContain(e => e.Message.Contains(leftOut.MemberKey));
    }

    [Fact(DisplayName = "408b-2 must-fire, the whole way: a recalculation after the evaluation names the left-out Task apart and proposes no create of it")]
    public async Task ARecalculationAfterwards_LeavesItOut()
    {
        var (candidate, tasks, leftOut, job) = await AConfirmationWithoutOneTask();
        var world = new RecalculationWorld { Runs = _eval.Rows };
        world.Rows[ActionOf(candidate)] = new Entity(EngineEventColumns.Table, ActionOf(candidate)) { ["statecode"] = new OptionSetValue(0), RowVersion = "1" };
        world.IpRights[_evaluatedRight] = new Entity("sprk_ipright", _evaluatedRight) { ["owningteam"] = world.IpRights[RecalculationWorld.Right]["owningteam"], ["sprk_issecure"] = false };
        _creator = world.Creator;
        (await EvaluateWithChoice(job)).Status.Should().Be(JobStatus.Completed);
        world.EngineRows.Where(r => r.Id != ActionOf(candidate)).Should().HaveCount(tasks.Count - 1);
        var run = RunOf(candidate);
        var plan = EvaluateActionJobHandler.StoredPlanOf(run)!;

        var set = await world.Service().ComputeAsync(Guid.Parse("408b5000-0000-4000-8000-0000000f0001"), run.ReleaseId!, ChangeSetOrigin.Release,
            [new RecalculationInput(ActionOf(candidate), plan, run.ReleaseId!, _evaluatedRight)], [], CancellationToken.None);

        set.Items.Should().NotContain(i => i.Kind == ChangeSetItemKind.Created);
        set.LeftOutByPerson.Should().ContainSingle().Which.Key.MemberKey.Should().Be(leftOut.MemberKey);
    }
}
