using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 405h slice 5: the rows a run met and did not use because they are not verified are counted in its result, each once, whatever
/// check met them and however often the job is delivered; a secure row is not in the result. The real handler, recorder and secure check over the rig's rows.
/// </summary>
public sealed class EngineSealRefusalCountTests
{
    private const string Code = "rules.exec.seal_refused";
    private static readonly Guid RowA = Guid.Parse("405a0000-0000-4000-8000-0000000005a1");
    private static readonly Guid RowB = Guid.Parse("405a0000-0000-4000-8000-0000000005a2");

    private readonly RecalculationWorld _records = new();
    private readonly CapturingLogger<EngineSealRefusalCountTests> _log = new();
    private readonly CapturingLogger<RunRecorder> _recorderLog = new();

    public EngineSealRefusalCountTests()
    {
        foreach (var row in new[] { RowA, RowB })
            _records.Rows[row] = new Entity(EngineEventColumns.Table, row) { ["owningteam"] = new EntityReference("team", RecalculationWorld.OrdinaryTeam) };
    }

    private void MakeSecure(Guid row) => _records.Rows[row]["sprk_regardingmatter"] = new EntityReference("sprk_matter", RecalculationWorld.SecureMatter);

    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload)> RigAsync()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        return (rig, new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(found.Value.Fixture)));
    }

    /// <summary>One delivery whose executor meets <paramref name="met"/> (the row and the check) and answers <paramref name="state"/>.</summary>
    private Task<JobOutcome> DeliverAsync(
        EvaluationRig rig, EvaluateActionPayload payload, int delivery, PlanExecutionState state, params (Guid Row, string Path)[] met)
    {
        var services = new ServiceCollection()
            .AddSingleton(rig.Rows.Service).AddSingleton<RenewalInputsReader>(new RenewalInputsDouble(rig.Rows.Service))
            .AddSingleton(new RunRecorder(rig.Rows.Service, new RecordOwnershipResolverDouble(), rig.Time, _recorderLog)).AddSingleton(rig.Store.Store)
            .AddSingleton(rig.Facts).AddSingleton<UpdateFieldHandler>(_ => _records.Fields())
            .AddSingleton<IPlanExecutor>(new MeetingExecutor(_log, state, met))
            .BuildServiceProvider();
        return rig.Handler(services).ProcessAsync(rig.JobFor(payload, delivery), CancellationToken.None);
    }

    private static string ResultOf(EvaluationRig rig) => rig.Rows.Runs.Single().GetAttributeValue<string>(RunRecorder.ResultColumn);

    private static RunRefusedRows? CountOf(EvaluationRig rig) => RulesRunState.TryParse(ResultOf(rig))!.RefusedRows;

    [Fact(DisplayName = "405h must-fire: rows that are not verified are in the run's result under rules.exec.seal_refused; one met by two checks, or twice by one, counts once and each check logs it once")]
    public async Task RowsAreCountedOnce()
    {
        var (rig, payload) = await RigAsync();

        (await DeliverAsync(rig, payload, 1, PlanExecutionState.Executed, (RowB, "period Task"), (RowA, "period Task"), (RowB, "period Task"), (RowB, "renewal inputs")))
            .Status.Should().Be(JobStatus.Completed);

        CountOf(rig).Should().BeEquivalentTo(new RunRefusedRows(Code, 2, [RowA, RowB]), o => o.WithStrictOrdering());
        _log.Count(RulesExecutionEvents.EngineSealRefused).Should().Be(3, "row A by one check, row B by two");
        rig.StoredState(EvaluationRig.RunId(payload)).Status.Should().NotBe(RulesRunStatus.Failed, "the count does not change the run's status");
    }

    [Fact(DisplayName = "405h must-fire: a later delivery of the run adds only a row the run does not have yet")]
    public async Task ARetryDoesNotAddUp()
    {
        var (rig, payload) = await RigAsync();

        (await DeliverAsync(rig, payload, 1, PlanExecutionState.Failed, (RowA, "period Task"))).Status.Should().Be(JobStatus.Failed);
        CountOf(rig)!.Count.Should().Be(1);
        (await DeliverAsync(rig, payload, 2, PlanExecutionState.Failed, (RowA, "period Task"))).Status.Should().Be(JobStatus.Failed);
        CountOf(rig)!.Count.Should().Be(1);
        (await DeliverAsync(rig, payload, 3, PlanExecutionState.Executed, (RowA, "period Task"), (RowB, "period Task"))).Status.Should().Be(JobStatus.Completed);

        CountOf(rig).Should().BeEquivalentTo(new RunRefusedRows(Code, 2, [RowA, RowB]));
    }

    [Fact(DisplayName = "405h must-fire: a secure row is not counted, and nothing in the result says so")]
    public async Task ASecureRowIsNotInTheResult()
    {
        var (rig, payload) = await RigAsync();
        MakeSecure(RowB);

        await DeliverAsync(rig, payload, 1, PlanExecutionState.Executed, (RowA, "period Task"), (RowB, "period Task"));
        CountOf(rig).Should().BeEquivalentTo(new RunRefusedRows(Code, 1, [RowA]));
        ResultOf(rig).Should().NotContain(RowB.ToString());

        var (other, otherPayload) = await RigAsync();
        await DeliverAsync(other, otherPayload, 1, PlanExecutionState.Executed, (RowB, "period Task"));
        ResultOf(other).Should().NotContain("refusedRows").And.NotContain(Code);
        _recorderLog.Entries.Should().BeEmpty();
    }

    [Theory(DisplayName = "405h must-fire: when it cannot be told whether a row is secure it is not counted, and the run ends as it would")]
    [InlineData("the read faults")]
    [InlineData("the row is gone")]
    public async Task ARowThatCannotBeTold_IsNotCounted(string how)
    {
        var (rig, payload) = await RigAsync();
        if (how == "the row is gone")
            _records.Rows.Remove(RowA);
        else
            _records.BeforeQuery = _ => throw new TimeoutException("throttled");

        (await DeliverAsync(rig, payload, 1, PlanExecutionState.Executed, (RowA, "period Task"))).Status.Should().Be(JobStatus.Completed);

        ResultOf(rig).Should().NotContain("refusedRows").And.NotContain(RowA.ToString());
        _recorderLog.Entries.Select(e => e.Message).Should().NotContain(m => m.Contains(RowA.ToString()));
    }

    [Fact(DisplayName = "405h must-fire: an evaluated Action that is not verified is logged once with its id and reason and counted in the run an earlier delivery left open")]
    public async Task TheEvaluatedAction_IsLoggedAndCounted()
    {
        var (rig, payload) = await RigAsync();
        (await DeliverAsync(rig, payload, 1, PlanExecutionState.Failed)).Status.Should().Be(JobStatus.Failed);
        CountOf(rig).Should().BeNull();
        var action = rig.Rows.Rows[EvaluationRig.ActionId];
        foreach (var (column, value) in Execution.Outcomes.Events.EventOutcomeTestData.EngineRow(action.Id).Attributes)
        {
            if (!action.Contains(column))
                action[column] = value;
        }

        action["createdby"] = new EntityReference("systemuser", RunRowsFake.AppIdentity);
        action[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, payload.RightId);
        action.Sealed();
        action[EngineEventColumns.RuleVersion] = "9";
        _records.Rows[action.Id] = new Entity(EngineEventColumns.Table, action.Id) { ["owningteam"] = new EntityReference("team", RecalculationWorld.OrdinaryTeam) };
        var log = new CapturingLogger<EvaluateActionJobHandler>();
        var services = new ServiceCollection()
            .AddSingleton(rig.Rows.Service).AddSingleton<RenewalInputsReader>(new RenewalInputsDouble(rig.Rows.Service)).AddSingleton(rig.Recorder)
            .AddSingleton(rig.Store.Store).AddSingleton(rig.Facts).AddSingleton<UpdateFieldHandler>(_ => _records.Fields()).AddSingleton<IPlanExecutor>(rig.Executor)
            .BuildServiceProvider();

        var outcome = await rig.Handler(services, log).ProcessAsync(EvaluationRig.Job(payload, 2), CancellationToken.None);

        (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Poisoned, Code));
        rig.Executor.Requests.Should().BeEmpty();
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.RefusedRows.Should().BeEquivalentTo(new RunRefusedRows(Code, 1, [action.Id]));
        log.Entries.Where(e => e.Event == RulesExecutionEvents.EngineSealRefused).Should().ContainSingle()
            .Which.Message.Should().Contain(action.Id.ToString()).And.Contain(EngineRowSeal.SealMismatch).And.NotContain((string)action[EngineEventColumns.EngineSeal]);

        action.Sealed();
        (await rig.Handler(services, log).ProcessAsync(EvaluationRig.Job(payload, 3), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        CountOf(rig).Should().BeNull("a delivery that has the Action verified takes it out");
    }

    [Fact(DisplayName = "405h: outside a run a refusal is logged as before and collected nowhere; a run inside another keeps its own rows")]
    public async Task ScopesAreTheirOwn()
    {
        var state = NewState();
        EngineRowSeal.LogRefused(_log, RowA, EngineRowSeal.SealMissing, "close");
        EngineRowSeal.LogRefused(_log, RowA, EngineRowSeal.SealMissing, "close");
        await EngineSealRefusals.CountAsync(state, _log, CancellationToken.None);
        _log.Count(RulesExecutionEvents.EngineSealRefused).Should().Be(2);
        state.RefusedRows.Should().BeNull();

        using (EngineSealRefusals.Begin((_, _) => Task.FromResult(HeldSecureAnswer.NotSecure)))
        {
            using (EngineSealRefusals.Begin((_, _) => Task.FromResult(HeldSecureAnswer.NotSecure)))
                EngineRowSeal.LogRefused(_log, RowB, EngineRowSeal.SealMissing, "period Task");
            EngineRowSeal.LogRefused(_log, RowA, EngineRowSeal.SealMissing, "period Task");
            await EngineSealRefusals.CountAsync(state, _log, CancellationToken.None);
        }

        state.RefusedRows.Should().BeEquivalentTo(new RunRefusedRows(Code, 1, [RowA]));
    }

    [Fact(DisplayName = "405h: a run keeps fifty ids and every row's count; above fifty a repeat never raises it; a row that is verified now is taken out")]
    public void TheStoredIds_AreBounded()
    {
        var rows = Enumerable.Range(1, 60).Select(i => new Guid(i, 0, 0, new byte[8])).ToList();

        var stored = RunRefusedRows.Of(null, rows)!;
        (stored.Count, stored.RowIds!.Count).Should().Be((60, RunRefusedRows.MaxRowIds));
        RunRefusedRows.Of(stored, rows)!.Count.Should().Be(60);
        RunRefusedRows.Of(stored with { RowIds = null }, rows.Take(3))!.Count.Should().Be(60, "a result that was too long keeps the count alone");
        RunRefusedRows.Of(null, []).Should().BeNull();

        var two = RunRefusedRows.Of(null, [RowA, RowB])!;
        two.Without(RowA).Should().BeEquivalentTo(new RunRefusedRows(Code, 1, [RowB]));
        two.Without(RowA)!.Without(RowB).Should().BeNull();
        two.Without(rows[0]).Should().BeSameAs(two);
    }

    [Fact(DisplayName = "405h: a result that is too long loses the ids before anything else and keeps the count; an attempt that evaluates again starts its own")]
    public void TheIds_AreTheFirstToGo()
    {
        var state = NewState();
        state.PlanStored = true;
        state.RefusedRows = RunRefusedRows.Of(null, Enumerable.Range(1, 50).Select(i => new Guid(i, 0, 0, new byte[8])));
        state.ErrorCode = string.Empty;
        state.ErrorCode = new string('x', RulesRunState.MaxLength - state.Serialize().Length + 1);

        var stored = RulesRunState.TryParse(state.Serialize())!;

        stored.RefusedRows.Should().BeEquivalentTo(new RunRefusedRows(Code, 50));
        stored.PlanStored.Should().BeTrue();

        state.ResetForAttempt();
        state.RefusedRows.Should().BeNull();
    }

    private static RulesRunState NewState() => new() { RunId = Guid.NewGuid(), ActionEventId = EvaluationRig.ActionId, RightId = Guid.NewGuid(), PassKey = "default" };

    private sealed class MeetingExecutor(ILogger log, PlanExecutionState state, (Guid Row, string Path)[] met) : IPlanExecutor
    {
        public async Task<PlanExecutionResult> ExecuteAsync(PlanExecutionRequest request, CancellationToken ct)
        {
            await Task.Yield();
            foreach (var (row, path) in met)
                EngineRowSeal.LogRefused(log, row, EngineRowSeal.SealMismatch, path);
            return new PlanExecutionResult(state, state == PlanExecutionState.Failed ? "rules.exec.partial" : null);
        }
    }
}
