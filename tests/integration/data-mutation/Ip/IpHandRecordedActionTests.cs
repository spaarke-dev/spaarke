using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Facts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: an Action with a creating code that a person recorded by hand on a right, through the engine's own evaluate job, the real
/// release and the real executor: it is evaluated as a person's Action, and its Tasks are created once however often the job is delivered.
/// </summary>
public sealed class IpHandRecordedActionTests
{
    private const string Dev = "https://spaarkedev1.crm.dynamics.com";
    private static readonly Guid Right = SyntheticPortfolioTests.Rights["SYNTHETIC-US-PAT-0001"];

    [Fact]
    public async Task APersonsActionWithACreatingCode_IsEvaluated_AndGetsItsTasksOnce()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Facts = SyntheticPortfolioTests.Selector(SyntheticPortfolioTests.Portfolio(enabled: true, Dev, Dev));
        rig.Rows.PersonCreate(new Entity(RunRecorder.ActionEntity, EvaluationRig.ActionId)
        {
            ["sprk_eventtypecode"] = IpCreatingActionRaiser.FilingCode,
            ["sprk_basedate"] = new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc),
            [EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", Right),
        });
        IpCreatingActionWriter.ActionIdsOf(Right).Select(a => a.Id).Should().NotContain(EvaluationRig.ActionId, "a hand-recorded Action has its own id");
        var tasks = new Claims();
        var services = new ServiceCollection()
            .AddSingleton(rig.Rows.Service)
            .AddSingleton<RenewalInputsReader>(new RenewalInputsDouble(rig.Rows.Service))
            .AddSingleton(rig.Recorder)
            .AddSingleton(rig.Store.Store)
            .AddSingleton(rig.Facts)
            .AddSingleton<IPlanExecutor>(RenewalGuards.Executor(new OutcomeHandlerRegistry([new ClaimOnlyTasks()]), tasks))
            .BuildServiceProvider();
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, Right);

        var first = await rig.Handler(services).ProcessAsync(EvaluationRig.Job(payload), CancellationToken.None);
        var created = tasks.Rows.Count;
        var again = await rig.Handler(services).ProcessAsync(EvaluationRig.Job(payload, deliveryCount: 2), CancellationToken.None);

        first.Status.Should().Be(JobStatus.Completed, first.ErrorMessage);
        again.Status.Should().Be(JobStatus.Completed, again.ErrorMessage);
        rig.StoredState(EvaluationRig.RunId(payload)).RightId.Should().Be(Right);
        created.Should().BeGreaterThan(0, "the filing rules plan at least one Task");
        tasks.Creates.Should().Be(created, "a second delivery creates nothing");
        rig.Rows.Runs.Should().ContainSingle();
    }

    /// <summary>A Task outcome that only claims its row.</summary>
    private sealed class ClaimOnlyTasks : IOutcomeHandler
    {
        public IntentKind Kind => IntentKind.CreateTask;

        public bool CanDraft => false;

        public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context) => new Dictionary<string, object?> { ["sprk_eventname"] = "Task" };

        public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct) => Task.FromResult(OutcomeApplyResult.Done);

        public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>The engine's Task rows by their claim key, in memory: one row per key.</summary>
    private sealed class Claims : IEngineEventCreator
    {
        private int _creates;

        public ConcurrentDictionary<string, (Guid Id, Guid Run)> Rows { get; } = new();

        public int Creates => _creates;

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            var id = Guid.NewGuid();
            if (!Rows.TryAdd(create.IntentKey, (id, route.RunId)))
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, Rows[create.IntentKey].Id));
            Interlocked.Increment(ref _creates);
            return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row)
                ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) { Verified = true, Resumable = true }
                : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row) && row.Id == eventId && row.Run == route.RunId && Rows.TryRemove(intentKey, out _));
    }
}
