using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Services.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Onboarding;

/// <summary>
/// What a baseline pass stores (spaarke-data-onboarding-r1 task 045): the progress on its run, the counts on its batch, the end of a run without
/// progress, and what the stores let nobody else do to a batch in Baselining. The rows are in memory, with conditional writes (ADR-038).
///
/// KEEP path: tests/unit/domain/** (ADR-038 — pure domain logic).
/// </summary>
public class ImportBatchBaselinePassTests
{
    private const int Queued = ImportBatchStageRuns.StatusQueued;
    private const int Running = ImportBatchStageRuns.StatusRunning;
    private const int Completed = ImportBatchStageRuns.StatusCompleted;
    private const int Failed = ImportBatchStageRuns.StatusFailed;

    private static readonly Guid Batch = StageStartWorld.Batch;

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(StageStartWorld.Now));

    private ImportBatchStore StoreOf(StageStartWorld world) => new(world.Entities, _clock, NullLogger<ImportBatchStore>.Instance);

    private ImportBatchStageRuns RunsOf(StageStartWorld world) => new(world.Entities, _clock, NullLogger<ImportBatchStageRuns>.Instance);

    private static (StageStartWorld World, Guid Run) WithRun(int status, string stage = ImportBatchStageRuns.BaselineStage)
    {
        var world = new StageStartWorld(ImportBatchStatus.Baselining);
        return (world, world.AddRun(stage, 1, status));
    }

    // ── The counts on the batch ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RecordBaselinePass_WritesTheThreeColumns_AndLeavesTheStatus()
    {
        var world = new StageStartWorld(ImportBatchStatus.Baselining);
        var before = world.BatchRow.Attributes.ToDictionary(a => a.Key, a => a.Value);

        var result = await StoreOf(world).RecordBaselinePassAsync((await StoreOf(world).ReadAsync(Batch, null, default))!, 7, 3, default);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        world.BatchRow.Attributes.Where(a => !before.ContainsKey(a.Key) || !Equals(before[a.Key], a.Value)).ToDictionary(a => a.Key, a => a.Value).Should()
            .BeEquivalentTo(new Dictionary<string, object>
            {
                ["sprk_baselinedcount"] = 7,
                ["sprk_willraisecount"] = 3,
                ["sprk_baselinepasscompletedon"] = StageStartWorld.Now,
            });
        var batch = (await StoreOf(world).ReadAsync(Batch, null, default))!;
        (batch.BaselinedCount, batch.WillRaiseCount, batch.BaselinePassCompletedOn, batch.Status).Should()
            .Be((7, 3, StageStartWorld.Now, ImportBatchStatus.Baselining));
    }

    [Fact]
    public async Task RecordBaselinePass_OnAVersionThatIsNotTheStoredOne_WritesNothing()
    {
        var world = new StageStartWorld(ImportBatchStatus.Baselining);
        var counted = (await StoreOf(world).ReadAsync(Batch, null, default))!;
        world.Change(StageStartWorld.Batches, Batch, ("sprk_name", "touched"));

        (await StoreOf(world).RecordBaselinePassAsync(counted, 7, 3, default)).Outcome.Should().Be(ImportBatchTransitionOutcome.Changed);

        world.BatchRow.Contains("sprk_baselinedcount").Should().BeFalse();
    }

    [Fact]
    public async Task RecordBaselinePass_OutsideBaselining_WritesNothing()
    {
        foreach (var status in Enum.GetValues<ImportBatchStatus>().Where(s => s != ImportBatchStatus.Baselining))
        {
            var world = new StageStartWorld(status);

            (await StoreOf(world).RecordBaselinePassAsync((await StoreOf(world).ReadAsync(Batch, null, default))!, 7, 3, default))
                .Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState, status.ToString());

            world.Steps.Should().BeEmpty();
        }
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    public async Task RecordBaselinePass_OfANegativeNumber_Throws(int n, int m)
    {
        var world = new StageStartWorld(ImportBatchStatus.Baselining);
        var batch = (await StoreOf(world).ReadAsync(Batch, null, default))!;

        var act = () => StoreOf(world).RecordBaselinePassAsync(batch, n, m, default);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    // ── Who else can touch a batch in Baselining ──────────────────────────────────────────────────────

    /// <summary>Loading writes rows, a stage changes the batch, and the two settings decide what the rows mean: none of them goes while the pass
    /// counts. Only the ends of a batch are open: Released, Failed and RolledBack.</summary>
    [Fact]
    public void Baselining_LeadsOnlyToAnEndOfTheBatch()
    {
        ImportBatchStateMachine.AllowedMoves.Where(m => m.From == ImportBatchStatus.Baselining).Select(m => m.To).Should()
            .BeEquivalentTo([ImportBatchStatus.Failed, ImportBatchStatus.RolledBack]);
        ImportBatchStateMachine.Check(ImportBatchStatus.Baselining, ImportBatchStatus.Loading, approvedFieldsMatch: true).Allowed.Should().BeFalse();
    }

    [Fact]
    public async Task Baselining_LetsNoStageStart_AndNoSettingChange()
    {
        var world = new StageStartWorld(ImportBatchStatus.Baselining);
        var batch = (await StoreOf(world).ReadAsync(
            Batch, [ImportBatchStore.FallbackTeamColumn, ImportBatchStore.TriggerPolicyRequestColumn, ImportBatchStore.CreatedByPersonColumn], default))!;

        foreach (var stage in ImportBatchStageStarts.Stages)
        {
            (await world.StartAsync(stage)).Outcome.Should().Be(OnboardingStageStartOutcome.WrongState, stage);
        }

        (await StoreOf(world).SetTriggerPolicyRequestAsync(batch, "{}", StageStartWorld.Caller, default)).Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        (await StoreOf(world).SetFallbackTeamAsync(batch, StageStartWorld.Team, StageStartWorld.Caller, default)).Outcome.Should()
            .Be(ImportBatchTransitionOutcome.WrongState);
        world.Steps.Should().BeEmpty();
    }

    [Fact]
    public void TheBaselineStage_IsNoStageThatAStartRouteTakes() => ImportBatchStageStarts.Stages.Should().NotContain(ImportBatchStageRuns.BaselineStage);

    // ── The progress on the run ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ReadBaseline_GivesOnlyTheBaselineRunOfTheBatch()
    {
        var (world, run) = WithRun(Running);
        var runs = RunsOf(world);

        (await runs.ReadBaselineAsync(run, Batch, default)).Should().Be(
            new ImportBatchBaselineRun(run, Batch, Running, StageStartWorld.Another, new ImportBatchBaselineProgress()));
        (await runs.ReadBaselineAsync(run, Guid.NewGuid(), default)).Should().BeNull("it is a run of another batch");
        (await runs.ReadBaselineAsync(Guid.NewGuid(), Batch, default)).Should().BeNull();
        (await runs.ReadBaselineAsync(world.AddRun("map", 1, Running), Batch, default)).Should().BeNull("it is a run of another stage");
    }

    [Theory]
    [InlineData(Queued, false)]
    [InlineData(Running, true)]
    [InlineData(Completed, false)]
    [InlineData(Failed, false)]
    public async Task NoteBaseline_WritesOnARunningRunOnly(int status, bool written)
    {
        var (world, run) = WithRun(status);

        var noted = await RunsOf(world).NoteBaselineAsync(run, Batch, p => p with { DonePage = 2, Written = 40 }, default);

        (noted is not null).Should().Be(written);
        var stored = (await RunsOf(world).ReadBaselineAsync(run, Batch, default))!;
        stored.Progress.Should().BeEquivalentTo(written
            ? new ImportBatchBaselineProgress { DonePage = 2, Written = 40, BeganOn = StageStartWorld.Now, LastSignOn = StageStartWorld.Now }
            : new ImportBatchBaselineProgress());
        world.Run(run).Should().Be((status, null));
    }

    [Fact]
    public async Task NoteBaseline_ThatAnotherMessageOvertakes_BuildsOnWhatThatOneWrote()
    {
        var (world, run) = WithRun(Running);
        var overtaken = false;
        world.Before = (call, _) =>
        {
            if (call != "update" || overtaken) return;
            overtaken = true;
            world.Change(StageStartWorld.Runs, run, ("sprk_result", """{"donePage":1,"written":5}"""));
        };

        var noted = await RunsOf(world).NoteBaselineAsync(run, Batch, p => p with { Written = p.Written + 10 }, default);

        (noted!.Progress.DonePage, noted.Progress.Written).Should().Be((1, 15));
        world.Steps.Should().ContainSingle();
    }

    [Theory]
    [InlineData(Queued, null, true, Completed)]
    [InlineData(Running, null, true, Completed)]
    [InlineData(Running, "SOME_CODE", true, Failed)]
    [InlineData(Completed, "SOME_CODE", false, Completed)]
    [InlineData(Failed, null, false, Failed)]
    public async Task EndBaseline_EndsAnOpenRun_InOneWrite(int status, string? code, bool ends, int after)
    {
        var (world, run) = WithRun(status);

        (await RunsOf(world).EndBaselineAsync(run, Batch, code, p => p with { DonePage = 3 }, default)).Should().Be(ends);

        world.Run(run).Should().Be((after, ends ? code : null));
        world.Steps.Should().HaveCount(ends ? 1 : 0);
        (await RunsOf(world).ReadBaselineAsync(run, Batch, default))!.Progress.DonePage.Should().Be(ends ? 3 : 0);
    }

    // ── A run without progress ────────────────────────────────────────────────────────────────────────

    private async Task<ImportBatchOpenRun> OpenRunAsync(StageStartWorld world) => (await RunsOf(world).ReadBatchRunsAsync(Batch, default)).Open.Single();

    /// <summary>A run that noted something <paramref name="silentFor"/> ago. It is older than that.</summary>
    private async Task<(StageStartWorld World, Guid Run)> SilentAsync(TimeSpan silentFor)
    {
        var (world, run) = WithRun(Running);
        world.Change(StageStartWorld.Runs, run, ("createdon", StageStartWorld.Now.AddDays(-3)));
        await RunsOf(world).NoteBaselineAsync(run, Batch, p => p, default);
        _clock.Advance(silentFor);
        return (world, run);
    }

    [Theory]
    [InlineData(13, 0, false)]
    [InlineData(13, 1, true)]
    public async Task ARunWithoutProgress_IsOneThatWasSilentLongerThanAnyWait(int hours, int minutes, bool hasNone)
    {
        var (world, run) = await SilentAsync(new TimeSpan(hours, minutes, 0));
        var open = await OpenRunAsync(world);

        ImportBatchStageRuns.HasNoProgress(open, _clock.GetUtcNow().UtcDateTime).Should().Be(hasNone);
        (await RunsOf(world).CloseOpenAsync(open, "ONBOARDING_BASELINE_NO_PROGRESS", default)).Should().Be(hasNone);

        world.Run(run).Should().Be(hasNone ? (Failed, "ONBOARDING_BASELINE_NO_PROGRESS") : (Running, null));
    }

    [Fact]
    public async Task ARunWithoutProgress_IsEndedWithItsOwnCodeOnly()
    {
        var (world, run) = await SilentAsync(TimeSpan.FromHours(20));

        (await RunsOf(world).CloseOpenAsync(await OpenRunAsync(world), ImportBatchStageRuns.NeverStartedCode, default)).Should().BeFalse();

        world.Run(run).Should().Be((Running, null));
    }

    [Fact]
    public async Task ARunThatGaveASignAfterItWasRead_IsNotEnded()
    {
        var (world, run) = await SilentAsync(TimeSpan.FromHours(20));
        var open = await OpenRunAsync(world);
        await RunsOf(world).NoteBaselineAsync(run, Batch, p => p, default);

        (await RunsOf(world).CloseOpenAsync(open, ImportBatchStageRuns.BaselineNoProgressCode, default)).Should().BeFalse();

        world.Run(run).Should().Be((Running, null));
    }

    /// <summary>A message that never came, and a progress that cannot be read: the run's own times count.</summary>
    [Theory]
    [InlineData(Queued, null)]
    [InlineData(Running, "{")]
    public async Task ARunThatNotedNothing_IsJudgedByItsOwnTimes(int status, string? progress)
    {
        var (world, run) = WithRun(status);
        world.Change(StageStartWorld.Runs, run, ("sprk_result", progress), ("createdon", StageStartWorld.Now));
        ImportBatchStageRuns.HasNoProgress(await OpenRunAsync(world), StageStartWorld.Now.AddHours(13)).Should().BeFalse();
        _clock.Advance(TimeSpan.FromHours(14));

        (await RunsOf(world).CloseOpenAsync(await OpenRunAsync(world), ImportBatchStageRuns.BaselineNoProgressCode, default)).Should().BeTrue();

        world.Run(run).Should().Be((Failed, ImportBatchStageRuns.BaselineNoProgressCode));
    }

    [Fact]
    public async Task ARunOfAnotherStage_HasNoSuchRule()
    {
        var (world, _) = WithRun(Running, "map");
        _clock.Advance(TimeSpan.FromDays(2));
        var open = await OpenRunAsync(world);

        open.LastSignOn.Should().BeNull();
        ImportBatchStageRuns.HasNoProgress(open, _clock.GetUtcNow().UtcDateTime).Should().BeFalse();
    }
}
