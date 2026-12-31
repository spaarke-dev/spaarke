using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.DurableRuns;

/// <summary>
/// The runner core's row store (spaarke-ai-platform-consolidation-r1 task 063b; design notes/task-063-design.md §2.1, §5 "New tests":
/// <c>DurableRunRowStoreTests</c>). Two kinds of test, both over the in-memory Dataverse intake's own tests use (row versions and
/// conditional writes modelled as Dataverse does):
/// <list type="bullet">
/// <item><b>Byte-equal writes.</b> The same operation runs against <see cref="IntakeRunStore"/> and against
/// <see cref="DurableRunRowStore{TState}"/> over an intake-shaped state, on the same recorded row. Every call each makes on
/// <c>IGenericEntityService</c> (reads with their column lists, conditional writes with their row versions, fields, field order and
/// values, the state JSON character for character) and the row each leaves are compared with each other and with
/// <c>tests/fixtures/durable-runs/intake-store-transcript.txt</c>. That file was RECORDED from intake's store before task 063c made it
/// delegate to the core (master b2f4973fe0), so it holds both to the earlier behaviour (design §5 rule). Do not re-record it to make a
/// change pass: a difference is a change to how stored intake runs are read or written, and needs intake's agreement.
/// One line was edited by hand: the request read has <c>statecode</c> (intake task 040); intake's unmoved store passes with it.</item>
/// <item><b>Behaviour.</b> Claim race, takeover ages, fenced retry three times, release no-op, an external result bound to its
/// execution id, the stop fence and the terminal write after it, the continuation marker, and the re-drive's <c>requireHeld</c>.</item>
/// </list>
/// <para>The intake-shaped state (<see cref="IntakeShapedState"/>) wraps <see cref="IntakeRunState"/> and maps each core member onto it,
/// written here apart from <c>IntakeRunState</c>'s own explicit <see cref="IDurableRunState"/> implementation.</para>
/// </summary>
public sealed class DurableRunRowStoreTests
{
    private static readonly Guid RunId = Guid.Parse("063b0000-0000-4000-8000-0000000000a1");
    private const string Owner = "0000000000000000000000000000a001.0000000000000000000000000000b001";
    private const string OtherJobOwner = "0000000000000000000000000000a002.0000000000000000000000000000b002";

    private static readonly DurableRunDispatchRules<IntakeShapedState> IntakeRules = new(
        (state, step, execution) => !IntakeEngineDispatchId.TryParseKey(execution, out var dispatch) || state.Inner.StepRunsDispatch(step, dispatch),
        (state, step, execution) => !state.Inner.DispatchAttempts.TryGetValue(step, out var current)
                                    || !IntakeEngineDispatchId.TryParseKey(execution, out var dispatch)
                                    || dispatch.DispatchAttempt == current);

    private static string RedlineKey(int attempt = 1) => new IntakeEngineDispatchId(RunId, IntakeEngineOperations.Redline, attempt).Key;

    // =============================================================================================
    // Byte-equal writes: intake's store, the core, and the recorded transcript
    // =============================================================================================

    [Fact(DisplayName = "063b byte-equal: a claim of a free run reads and writes exactly what intake's store does")]
    public async Task Claim_FreeRun_IsByteEqual() => await AssertByteEqual(
        seed: (bed, _) => SeedRun(bed, RecordedState(bed)),
        intake: async (store, _) => await store.TryClaimAsync((await store.ReadRunAsync(RunId, default))!, Owner, default),
        core: async (store, _) => await store.TryClaimAsync((await store.ReadRunAsync(RunId, default))!, Owner, default));

    [Fact(DisplayName = "063b byte-equal: a claim of a held run clears the hold and the attention columns in the same write, as intake's does")]
    public async Task Claim_HeldRun_IsByteEqual() => await AssertByteEqual(
        seed: (bed, _) => SeedRun(bed, Held(RecordedState(bed), bed), errorCode: "intake.retries_exhausted"),
        intake: async (store, _) => await store.TryClaimAsync((await store.ReadRunAsync(RunId, default))!, Owner, default),
        core: async (store, _) => await store.TryClaimAsync((await store.ReadRunAsync(RunId, default))!, Owner, default));

    [Fact(DisplayName = "063b byte-equal: a claim refused for another job's live claim, and one that lost the race, write nothing, as intake's")]
    public async Task Claim_RefusedAndRaced_IsByteEqual()
    {
        await AssertByteEqual(
            seed: (bed, _) => SeedRun(bed, Claimed(RecordedState(bed), OtherJobOwner, bed.Time.GetUtcNow())),
            intake: async (store, _) => (await store.TryClaimAsync((await store.ReadRunAsync(RunId, default))!, Owner, default)).Should().BeNull(),
            core: async (store, _) => (await store.TryClaimAsync((await store.ReadRunAsync(RunId, default))!, Owner, default))
                .Outcome.Should().Be(DurableRunClaimOutcome.ClaimedByAnother));

        await AssertByteEqual(
            seed: (bed, _) => SeedRun(bed, RecordedState(bed)),
            intake: async (store, bed) =>
            {
                var run = await store.ReadRunAsync(RunId, default);
                ConcurrentWrites(bed, 1);
                (await store.TryClaimAsync(run!, Owner, default)).Should().BeNull();
            },
            core: async (store, bed) =>
            {
                var run = await store.ReadRunAsync(RunId, default);
                ConcurrentWrites(bed, 1);
                (await store.TryClaimAsync(run!, Owner, default)).Outcome.Should().Be(DurableRunClaimOutcome.Changed);
            });
    }

    [Fact(DisplayName = "063b byte-equal: a fenced write (mutate, stage field, refresh) and a releasing write are intake's writes")]
    public async Task FencedWrite_AndRelease_AreByteEqual() => await AssertByteEqual(
        seed: (bed, _) => SeedRun(bed, Claimed(RecordedState(bed), Owner, bed.Time.GetUtcNow())),
        intake: async (store, bed) =>
        {
            bed.Time.Advance(TimeSpan.FromSeconds(7));
            await store.WriteRunAsync(RunId, Owner, s => s.MarkCompleted(IntakeRunStage.Analyse),
                new Dictionary<string, object> { [IntakeRunStore.RunCurrentStage] = "Analyse" }, release: false, default);
            await store.WriteRunAsync(RunId, Owner, s => s.Markers["intake-persist"] = $"intake-persist:{RunId:N}",
                new Dictionary<string, object> { [IntakeRunStore.RunStatus] = new OptionSetValue(2), [IntakeRunStore.RunCompleted] = bed.Time.GetUtcNow().UtcDateTime },
                release: true, default);
        },
        core: async (store, bed) =>
        {
            bed.Time.Advance(TimeSpan.FromSeconds(7));
            (await store.WriteFencedAsync(RunId, Owner, s => s.Inner.MarkCompleted(IntakeRunStage.Analyse),
                new Dictionary<string, object> { [IntakeRunStore.RunCurrentStage] = "Analyse" }, release: false, default)).ClaimLost.Should().BeFalse();
            (await store.WriteFencedAsync(RunId, Owner, s => s.Markers["intake-persist"] = $"intake-persist:{RunId:N}",
                new Dictionary<string, object> { [IntakeRunStore.RunStatus] = new OptionSetValue(2), [IntakeRunStore.RunCompleted] = bed.Time.GetUtcNow().UtcDateTime },
                release: true, default)).State!.Claim.Should().BeNull();
        });

    [Fact(DisplayName = "063b byte-equal: a fenced write retried after one concurrent change, and one lost after three, read and write as intake's")]
    public async Task FencedWrite_RetriesAndLoss_AreByteEqual()
    {
        await AssertByteEqual(
            seed: (bed, _) => SeedRun(bed, Claimed(RecordedState(bed), Owner, bed.Time.GetUtcNow())),
            intake: async (store, bed) =>
            {
                ConcurrentWrites(bed, 1);
                await store.WriteRunAsync(RunId, Owner, s => s.Markers["m"] = "k", null, release: false, default);
            },
            core: async (store, bed) =>
            {
                ConcurrentWrites(bed, 1);
                (await store.WriteFencedAsync(RunId, Owner, s => s.Markers["m"] = "k", null, release: false, default)).ClaimLost.Should().BeFalse();
            });

        await AssertByteEqual(
            seed: (bed, _) => SeedRun(bed, Claimed(RecordedState(bed), Owner, bed.Time.GetUtcNow())),
            intake: async (store, bed) =>
            {
                ConcurrentWrites(bed, 3);
                await FluentActions.Awaiting(() => store.WriteRunAsync(RunId, Owner, null, null, release: false, default))
                    .Should().ThrowAsync<IntakeClaimLostException>();
            },
            core: async (store, bed) =>
            {
                ConcurrentWrites(bed, 3);
                (await store.WriteFencedAsync(RunId, Owner, null, null, release: false, default)).ClaimLost.Should().BeTrue();
            });
    }

    [Fact(DisplayName = "063b byte-equal: a write by a delivery that lost the claim, a refresh, and a release (own and another's) are intake's")]
    public async Task LostClaim_Refresh_Release_AreByteEqual()
    {
        await AssertByteEqual(
            seed: (bed, _) => SeedRun(bed, Claimed(RecordedState(bed), OtherJobOwner, bed.Time.GetUtcNow())),
            intake: async (store, _) =>
            {
                await FluentActions.Awaiting(() => store.WriteRunAsync(RunId, Owner, null, null, false, default)).Should().ThrowAsync<IntakeClaimLostException>();
                await FluentActions.Awaiting(() => store.RefreshClaimAsync(RunId, Owner, default)).Should().ThrowAsync<IntakeClaimLostException>();
                await store.ReleaseClaimAsync(RunId, Owner, default);
            },
            core: async (store, _) =>
            {
                (await store.WriteFencedAsync(RunId, Owner, null, null, false, default)).ClaimLost.Should().BeTrue();
                (await store.RefreshClaimAsync(RunId, Owner, default)).Should().BeFalse();
                await store.ReleaseClaimAsync(RunId, Owner, default);
            });

        await AssertByteEqual(
            seed: (bed, _) => SeedRun(bed, Claimed(RecordedState(bed), Owner, bed.Time.GetUtcNow())),
            intake: async (store, bed) =>
            {
                bed.Time.Advance(TimeSpan.FromSeconds(20));
                await store.RefreshClaimAsync(RunId, Owner, default);
                await store.ReleaseClaimAsync(RunId, Owner, default);
            },
            core: async (store, bed) =>
            {
                bed.Time.Advance(TimeSpan.FromSeconds(20));
                (await store.RefreshClaimAsync(RunId, Owner, default)).Should().BeTrue();
                await store.ReleaseClaimAsync(RunId, Owner, default);
            });
    }

    [Fact(DisplayName = "063b byte-equal: an external result bound to its dispatch is recorded, and one of another dispatch is refused, as intake's")]
    public async Task ExternalResult_IsByteEqual()
    {
        var result = new IntakeHarnessResultReference { Kind = "redline", Reference = new IntakeEngineDispatchId(RunId, IntakeEngineOperations.Redline, 1).OutPrefix };
        foreach (var execution in new[] { RedlineKey(1), RedlineKey(2) })
        {
            await AssertByteEqual(
                seed: (bed, _) => SeedRun(bed, Awaiting(RecordedState(bed), bed, dispatched: true), engineExecution: RedlineKey(1)),
                intake: async (store, _) => await store.RecordExternalStepResultAsync(RunId, IntakeEngineOperations.Redline, result, default, execution),
                core: async (store, _) => await store.RecordExternalStepResultAsync(RunId, IntakeEngineOperations.Redline,
                    s => s.Inner.Steps[IntakeEngineOperations.Redline] = result, IntakeRules, default, execution));
        }

        // The timeout's skip of a dispatch whose execution id was never recorded (task 015b, #3353: only the current attempt).
        foreach (var execution in new[] { RedlineKey(1), RedlineKey(2) })
        {
            await AssertByteEqual(
                seed: (bed, _) => SeedRun(bed, Awaiting(RecordedState(bed), bed, dispatched: false)),
                intake: async (store, _) => await store.RecordExternalStepResultAsync(RunId, IntakeEngineOperations.Redline, result, default, execution,
                    acceptUnrecordedExecution: true),
                core: async (store, _) => await store.RecordExternalStepResultAsync(RunId, IntakeEngineOperations.Redline,
                    s => s.Inner.Steps[IntakeEngineOperations.Redline] = result, IntakeRules, default, execution, acceptUnrecordedExecution: true));
        }
    }

    [Fact(DisplayName = "063b byte-equal: the stop fence (hold), a busy run and a stop of another dispatch are intake's reads and writes")]
    public async Task StopFence_IsByteEqual()
    {
        var hold = new IntakeExternalStop(IntakeExternalStopKind.Hold, IntakeRunStage.Build, "intake.engine_timeout", $"Intake run {RunId:D} stopped at Build.");
        var stop = new DurableRunStop("Build", hold.Code, hold.Message);

        await AssertByteEqual(
            seed: (bed, _) => SeedRun(bed, Awaiting(RecordedState(bed), bed, dispatched: true), engineExecution: RedlineKey(1)),
            intake: async (store, _) => (await store.StopAwaitedStepAsync(RunId, IntakeEngineOperations.Redline, RedlineKey(1), false, hold, default))
                .Should().Be(IntakeExternalWriteResult.Written),
            core: async (store, _) => (await store.StopAwaitedStepAsync(RunId, IntakeEngineOperations.Redline, RedlineKey(1), false, stop, IntakeRules, default))
                .Outcome.Should().Be(DurableRunStopOutcome.Held));

        await AssertByteEqual(
            seed: (bed, _) => SeedRun(bed, Claimed(Awaiting(RecordedState(bed), bed, dispatched: true), OtherJobOwner, bed.Time.GetUtcNow()),
                engineExecution: RedlineKey(1)),
            intake: async (store, _) => (await store.StopAwaitedStepAsync(RunId, IntakeEngineOperations.Redline, RedlineKey(1), false, hold, default))
                .Should().Be(IntakeExternalWriteResult.Busy),
            core: async (store, _) => (await store.StopAwaitedStepAsync(RunId, IntakeEngineOperations.Redline, RedlineKey(1), false, stop, IntakeRules, default))
                .Outcome.Should().Be(DurableRunStopOutcome.Busy));

        await AssertByteEqual(
            seed: (bed, _) => SeedRun(bed, Awaiting(RecordedState(bed), bed, dispatched: true), engineExecution: RedlineKey(1)),
            intake: async (store, _) => (await store.StopAwaitedStepAsync(RunId, IntakeEngineOperations.Redline, RedlineKey(2), false, hold, default))
                .Should().Be(IntakeExternalWriteResult.NotApplicable),
            core: async (store, _) => (await store.StopAwaitedStepAsync(RunId, IntakeEngineOperations.Redline, RedlineKey(2), false, stop, IntakeRules, default))
                .Outcome.Should().Be(DurableRunStopOutcome.NotApplicable));
    }

    [Fact(DisplayName = "063b byte-equal: a fail's terminal write after its fence is intake's last write (status, completed, state)")]
    public async Task FailAfterFence_TerminalWrite_IsIntakesLastWrite()
    {
        var fail = new IntakeExternalStop(IntakeExternalStopKind.Fail, IntakeRunStage.Build, "intake.draft_unreadable", $"Intake run {RunId:D} failed at Build.");
        var intakeBed = new IntakeRunTestBed();
        SeedRun(intakeBed, Awaiting(RecordedState(intakeBed), intakeBed, dispatched: true), engineExecution: RedlineKey(1));
        (await intakeBed.Store.StopAwaitedStepAsync(RunId, IntakeEngineOperations.Redline, RedlineKey(1), false, fail, default))
            .Should().Be(IntakeExternalWriteResult.Written);

        var coreBed = new IntakeRunTestBed();
        SeedRun(coreBed, Awaiting(RecordedState(coreBed), coreBed, dispatched: true), engineExecution: RedlineKey(1));
        var core = CoreStore(coreBed);
        var fenced = await core.StopAwaitedStepAsync(RunId, IntakeEngineOperations.Redline, RedlineKey(1), false,
            new DurableRunStop("Build", fail.Code, fail.Message), IntakeRules, default);
        fenced.Outcome.Should().Be(DurableRunStopOutcome.Held);
        DurableRunRowStore<IntakeShapedState>.IsFencedForFail(await core.ReadRunAsync(RunId, default), fail.Code, RedlineKey(1)).Should().BeTrue();
        (await core.FailHeldRunAsync(RunId, fail.Code, default)).Should().Be(DurableRunFailHeldOutcome.Failed);

        // The fence is each one's first run write and the terminal write each one's last (intake's triage writes sit between them).
        Render(coreBed.Dataverse.RunWrites(RunId)[0]).Should().Be(Render(intakeBed.Dataverse.RunWrites(RunId)[0]));
        Render(coreBed.Dataverse.RunWrites(RunId)[^1]).Should().Be(Render(intakeBed.Dataverse.RunWrites(RunId)[^1]));
        ((OptionSetValue)coreBed.Dataverse.Get(IntakeRunStore.RunEntity, RunId)[IntakeRunStore.RunStatus]).Value.Should().Be((int)ProcessingJobStatus.Failed);
        AssertAsRecorded(nameof(FailAfterFence_TerminalWrite_IsIntakesLastWrite), [.. Calls(intakeBed), $"row: {RowOf(intakeBed)}"]);
    }

    [Fact(DisplayName = "063b byte-equal: the continuation marker (new, already there, terminal run) is intake's write or no write")]
    public async Task ContinuationMarker_IsByteEqual()
    {
        foreach (var (marker, status) in new[] { ("engine-continued:redline:1", 1), ("engine-continued:segment:1", 1), ("engine-continued:redline:1", 2) })
        {
            await AssertByteEqual(
                seed: (bed, _) => SeedRun(bed, RecordedState(bed), status: status),
                intake: async (store, _) => await store.MarkContinuationEnqueuedAsync(RunId, marker, $"intake-run-continue:{RunId:N}", default),
                core: async (store, _) => await store.MarkContinuationAsync(RunId, marker, $"intake-run-continue:{RunId:N}", default));
        }
    }

    [Fact(DisplayName = "063b byte-equal: the re-drive marker (held, not held, terminal, another job type, missing) reads and writes as intake's")]
    public async Task RedriveMarker_IsByteEqual()
    {
        var cases = new (Action<IntakeRunTestBed> Seed, bool RequireHeld, IntakeRedriveMarkOutcome Expected)[]
        {
            (bed => SeedRun(bed, Held(RecordedState(bed), bed), redriveCount: 2), true, IntakeRedriveMarkOutcome.Marked),
            (bed => SeedRun(bed, RecordedState(bed)), true, IntakeRedriveMarkOutcome.NotHeld),
            (bed => SeedRun(bed, RecordedState(bed)), false, IntakeRedriveMarkOutcome.Marked),
            (bed => SeedRun(bed, RecordedState(bed), status: 3), false, IntakeRedriveMarkOutcome.Terminal),
            (bed => SeedRun(bed, RecordedState(bed), jobType: 9), false, IntakeRedriveMarkOutcome.NotFound),
            (bed => SeedRun(bed, RecordedState(bed), rawState: "{not json"), true, IntakeRedriveMarkOutcome.NotHeld),
            (_ => { }, false, IntakeRedriveMarkOutcome.NotFound),
        };

        foreach (var (seed, requireHeld, expected) in cases)
        {
            await AssertByteEqual(
                seed: (bed, _) => seed(bed),
                intake: async (store, _) => (await store.RecordRedriveAsync(RunId, default, requireHeld)).Outcome.Should().Be(expected),
                core: async (store, _) => ((int)(await store.RecordRedriveAsync(RunId, default, requireHeld)).Outcome).Should().Be((int)expected));
        }
    }

    // =============================================================================================
    // Behaviour
    // =============================================================================================

    [Fact(DisplayName = "063b claim race: of two deliveries that read the same version, exactly one claims the run")]
    public async Task Claim_TwoDeliveriesSameVersion_ExactlyOneWins()
    {
        var bed = new IntakeRunTestBed();
        SeedRun(bed, RecordedState(bed));
        var store = CoreStore(bed);
        var first = await store.ReadRunAsync(RunId, default);
        var second = await store.ReadRunAsync(RunId, default);

        (await store.TryClaimAsync(first!, Owner, default)).Outcome.Should().Be(DurableRunClaimOutcome.Claimed);
        (await store.TryClaimAsync(second!, OtherJobOwner, default)).Outcome.Should().Be(DurableRunClaimOutcome.Changed);
        (await store.ReadRunAsync(RunId, default))!.State.Claim!.Owner.Should().Be(Owner);
    }

    [Fact(DisplayName = "063b takeover: the same job takes a claim over after one minute, another job only after fifteen, never before")]
    public async Task Claim_TakeoverAges()
    {
        var bed = new IntakeRunTestBed();
        var claimedAt = bed.Time.GetUtcNow();
        SeedRun(bed, Claimed(RecordedState(bed), Owner, claimedAt));
        var store = CoreStore(bed);
        var sameJobNextDelivery = "0000000000000000000000000000a001.0000000000000000000000000000c001";

        bed.Time.Advance(TimeSpan.FromSeconds(59));
        (await store.TryClaimAsync((await store.ReadRunAsync(RunId, default))!, sameJobNextDelivery, default)).Outcome
            .Should().Be(DurableRunClaimOutcome.ClaimedByAnother);
        store.IsClaimedByAnother((await store.ReadRunAsync(RunId, default))!, sameJobNextDelivery).Should().BeTrue();
        bed.Time.Advance(TimeSpan.FromSeconds(1));
        store.IsClaimedByAnother((await store.ReadRunAsync(RunId, default))!, sameJobNextDelivery).Should().BeFalse();
        store.IsClaimedByAnother((await store.ReadRunAsync(RunId, default))!, OtherJobOwner).Should().BeTrue();
        bed.Time.Advance(TimeSpan.FromMinutes(14) - TimeSpan.FromTicks(1));
        (await store.TryClaimAsync((await store.ReadRunAsync(RunId, default))!, OtherJobOwner, default)).Outcome
            .Should().Be(DurableRunClaimOutcome.ClaimedByAnother);
        bed.Time.Advance(TimeSpan.FromTicks(1));
        (await store.TryClaimAsync((await store.ReadRunAsync(RunId, default))!, OtherJobOwner, default)).Outcome
            .Should().Be(DurableRunClaimOutcome.Claimed);
    }

    [Fact(DisplayName = "063b fail closed: a run read with no row version is never claimed, written or marked")]
    public async Task NoRowVersion_NothingWritten()
    {
        var bed = new IntakeRunTestBed();
        SeedRun(bed, RecordedState(bed));
        var store = CoreStore(bed);
        var run = (await store.ReadRunAsync(RunId, default))! with { RowVersion = null };

        (await store.TryClaimAsync(run, Owner, default)).Outcome.Should().Be(DurableRunClaimOutcome.NoRowVersion);
        bed.Dataverse.RunWrites(RunId).Should().BeEmpty();
    }

    [Fact(DisplayName = "063b fenced retry: two concurrent changes are retried on the new version and the stored state is kept; three lose the claim")]
    public async Task FencedWrite_RetriesThreeTimes_KeepingTheStoredState()
    {
        var bed = new IntakeRunTestBed();
        SeedRun(bed, Claimed(RecordedState(bed), Owner, bed.Time.GetUtcNow()));
        var store = CoreStore(bed);
        var external = new IntakeHarnessResultReference { Kind = "segmentation", Reference = "token-1" };
        var changes = 2;
        bed.Dataverse.BeforeConditionalUpdate = (table, id) =>
        {
            if (changes-- > 0)
            {
                // A completion records a step result between the fenced write's read and its write.
                var row = bed.Dataverse.Get(table, id);
                var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState), id);
                state.Steps[$"external-{changes}"] = external;
                row[IntakeRunStore.RunState] = state.Serialize(id);
                bed.Dataverse.Seed(row);
            }
        };

        var written = await store.WriteFencedAsync(RunId, Owner, s => s.Markers["after"] = "k", null, release: false, default);

        written.ClaimLost.Should().BeFalse();
        var stored = IntakeRunState.Parse(bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId).GetAttributeValue<string>(IntakeRunStore.RunState), RunId);
        stored.Steps.Keys.Should().Contain(["external-1", "external-0"], "the change is applied to the state AS STORED");
        stored.Markers["after"].Should().Be("k");

        changes = 3;
        (await store.WriteFencedAsync(RunId, Owner, s => s.Markers["lost"] = "k", null, release: false, default)).ClaimLost.Should().BeTrue();
        IntakeRunState.Parse(bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId).GetAttributeValue<string>(IntakeRunStore.RunState), RunId)
            .Markers.Should().NotContainKey("lost");
    }

    [Fact(DisplayName = "063b release no-op: releasing a claim this delivery does not hold, or a run that is gone, writes nothing")]
    public async Task Release_NotHeld_IsANoOp()
    {
        var bed = new IntakeRunTestBed();
        SeedRun(bed, Claimed(RecordedState(bed), OtherJobOwner, bed.Time.GetUtcNow()));
        var store = CoreStore(bed);

        await store.ReleaseClaimAsync(RunId, Owner, default);
        await store.ReleaseClaimAsync(Guid.NewGuid(), Owner, default);

        bed.Dataverse.RunWrites(RunId).Should().BeEmpty();
        (await store.ReadRunAsync(Guid.NewGuid(), default)).Should().BeNull();
    }

    [Fact(DisplayName = "063b external result: only the awaited, dispatched step with the run's execution id records; a terminal run never does")]
    public async Task ExternalResult_BoundToItsExecution()
    {
        var bed = new IntakeRunTestBed();
        SeedRun(bed, Awaiting(RecordedState(bed), bed, dispatched: true), engineExecution: RedlineKey(1));
        var store = CoreStore(bed);
        var recorded = 0;
        void Record(IntakeShapedState s)
        {
            recorded++;
            s.Inner.Steps[IntakeEngineOperations.Redline] = new IntakeHarnessResultReference { Kind = "redline", Reference = "r" };
        }

        (await store.RecordExternalStepResultAsync(RunId, IntakeEngineOperations.Segment, Record, IntakeRules, default)).Should().BeFalse("not the awaited step");
        (await store.RecordExternalStepResultAsync(RunId, IntakeEngineOperations.Redline, Record, IntakeRules, default, RedlineKey(2)))
            .Should().BeFalse("another dispatch's execution id");
        (await store.RecordExternalStepResultAsync(RunId, IntakeEngineOperations.Redline, Record, IntakeRules, default, RedlineKey(1))).Should().BeTrue();
        (await store.RecordExternalStepResultAsync(RunId, IntakeEngineOperations.Redline, Record, IntakeRules, default, RedlineKey(1)))
            .Should().BeFalse("the step has its result and the wait is cleared");
        recorded.Should().Be(1);
        (await store.ReadRunAsync(RunId, default))!.State.Awaiting.Should().BeNull();

        var terminal = new IntakeRunTestBed();
        SeedRun(terminal, Awaiting(RecordedState(terminal), terminal, dispatched: true), engineExecution: RedlineKey(1), status: 2);
        (await CoreStore(terminal).RecordExternalStepResultAsync(RunId, IntakeEngineOperations.Redline, Record, IntakeRules, default, RedlineKey(1)))
            .Should().BeFalse();
    }

    [Fact(DisplayName = "063b stop fence: an already-held run is not stopped again; a fail is finished only while the hold stands, and the terminal write is last")]
    public async Task StopFence_ThenFail_TerminalLast()
    {
        var bed = new IntakeRunTestBed();
        SeedRun(bed, Awaiting(RecordedState(bed), bed, dispatched: true), engineExecution: RedlineKey(1));
        var store = CoreStore(bed);
        var stop = new DurableRunStop("Build", "intake.draft_unreadable", "attention");

        (await store.StopAwaitedStepAsync(RunId, IntakeEngineOperations.Redline, RedlineKey(1), false, stop, IntakeRules, default))
            .Outcome.Should().Be(DurableRunStopOutcome.Held);
        (await store.StopAwaitedStepAsync(RunId, IntakeEngineOperations.Redline, RedlineKey(1), false, stop, IntakeRules, default))
            .Outcome.Should().Be(DurableRunStopOutcome.NotApplicable, "already held: nothing waits any more");
        (await store.FailHeldRunAsync(RunId, "another.code", default)).Should().Be(DurableRunFailHeldOutcome.HoldStands);

        // A re-drive claimed the run between the fence and the fail: the hold stands.
        var claimed = await store.TryClaimAsync((await store.ReadRunAsync(RunId, default))!, Owner, default);
        claimed.Outcome.Should().Be(DurableRunClaimOutcome.Claimed);
        (await store.FailHeldRunAsync(RunId, stop.Code, default)).Should().Be(DurableRunFailHeldOutcome.HoldStands);
        ((OptionSetValue)bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId)[IntakeRunStore.RunStatus]).Value.Should().Be(1);

        var failing = new IntakeRunTestBed();
        SeedRun(failing, Awaiting(RecordedState(failing), failing, dispatched: true), engineExecution: RedlineKey(1));
        var failingStore = CoreStore(failing);
        await failingStore.StopAwaitedStepAsync(RunId, IntakeEngineOperations.Redline, RedlineKey(1), false, stop, IntakeRules, default);
        (await failingStore.FailHeldRunAsync(RunId, stop.Code, default)).Should().Be(DurableRunFailHeldOutcome.Failed);
        (await failingStore.FailHeldRunAsync(RunId, stop.Code, default)).Should().Be(DurableRunFailHeldOutcome.HoldStands, "terminal: never written again");
        failing.Dataverse.RunWrites(RunId).Should().HaveCount(2);
        failing.Dataverse.RunWrites(RunId)[^1].Fields.Should().ContainKey(IntakeRunStore.RunStatus);
    }

    [Fact(DisplayName = "063b re-drive: requireHeld refuses a run that was resumed meanwhile; the count increments from the stored one")]
    public async Task Redrive_RequireHeld_AndCount()
    {
        var bed = new IntakeRunTestBed();
        SeedRun(bed, Held(RecordedState(bed), bed), redriveCount: 4);
        var store = CoreStore(bed);

        var mark = await store.RecordRedriveAsync(RunId, default, requireHeld: true);
        mark.Should().Be(new DurableRunRedriveMark(DurableRunRedriveOutcome.Marked, 5));

        // Resumed (a delivery claimed it, which clears the hold): the run re-drive is refused, the DLQ re-drive is not.
        await store.TryClaimAsync((await store.ReadRunAsync(RunId, default))!, Owner, default);
        (await store.RecordRedriveAsync(RunId, default, requireHeld: true)).Outcome.Should().Be(DurableRunRedriveOutcome.NotHeld);
        (await store.RecordRedriveAsync(RunId, default)).Should().Be(new DurableRunRedriveMark(DurableRunRedriveOutcome.Marked, 6));
    }

    [Fact(DisplayName = "063b generic: a store with no parent lookup reads only the run's own columns and exposes no parent")]
    public async Task GenericStore_ReadsNoParent()
    {
        var bed = new IntakeRunTestBed();
        SeedRun(bed, RecordedState(bed));
        var store = new DurableRunRowStore<IntakeShapedState>(bed.Dataverse.Object, bed.Time, IntakeShapedState.Codec);

        var run = await store.ReadRunAsync(RunId, default);

        run!.Parents.Should().BeEmpty();
        run.Parent(IntakeRunStore.RunRequest).Should().BeNull();
        run.JobType.Should().Be(7);
        bed.Dataverse.Mock.Invocations.Select(i => i.Arguments.OfType<string[]>().SingleOrDefault()).OfType<string[]>().Single()
            .Should().NotContain(IntakeRunStore.RunRequest);
        FluentActions.Invoking(() => new DurableRunRowStore<IntakeShapedState>(bed.Dataverse.Object, bed.Time, IntakeShapedState.Codec, ["sprk_status"]))
            .Should().Throw<ArgumentException>("a parent lookup is never one of the run's own columns");
    }

    // =============================================================================================
    // Arrangement
    // =============================================================================================

    /// <summary>What intake's store did before 063c, per scenario (<see cref="AssertAsRecorded"/>).</summary>
    private static readonly Lazy<Dictionary<string, List<string>>> Recorded = new(ReadTranscript);

    /// <summary>How many comparisons this test has made (xUnit makes a new instance per test).</summary>
    private int _comparison;

    private static DurableRunRowStore<IntakeShapedState> CoreStore(IntakeRunTestBed bed) =>
        new(bed.Dataverse.Object, bed.Time, IntakeShapedState.Codec, [IntakeRunStore.RunRequest]);

    /// <summary>
    /// Runs one scenario on a fresh bed per store, seeded identically, and asserts the two made the same <c>IGenericEntityService</c>
    /// calls with the same arguments (rendered exactly) and left the same run row.
    /// </summary>
    private async Task AssertByteEqual(
        Action<IntakeRunTestBed, object?> seed,
        Func<IntakeRunStore, IntakeRunTestBed, Task> intake,
        Func<DurableRunRowStore<IntakeShapedState>, IntakeRunTestBed, Task> core,
        [CallerMemberName] string scenario = "")
    {
        var intakeBed = new IntakeRunTestBed();
        var coreBed = new IntakeRunTestBed();
        seed(intakeBed, null);
        seed(coreBed, null);
        intakeBed.Dataverse.Mock.Invocations.Clear();
        coreBed.Dataverse.Mock.Invocations.Clear();

        await intake(intakeBed.Store, intakeBed);
        await core(CoreStore(coreBed), coreBed);

        var intakeCalls = Calls(intakeBed);
        var coreCalls = Calls(coreBed);
        coreCalls.Should().Equal(intakeCalls, "the core reads and writes exactly what intake's store does (design §5: pure delegation)");
        intakeCalls.Should().NotBeEmpty();
        RowOf(coreBed).Should().Be(RowOf(intakeBed));
        AssertAsRecorded(scenario, [.. intakeCalls, $"row: {RowOf(intakeBed)}"]);
    }

    /// <summary>Holds a scenario's calls and row to the transcript recorded from intake's store before 063c. The n-th comparison of a test is <c>name#n</c>.</summary>
    private void AssertAsRecorded(string scenario, string[] actual)
    {
        var key = $"{scenario}#{++_comparison}";
        Recorded.Value.Should().ContainKey(key, "every comparison has its recorded transcript");
        actual.Should().Equal(Recorded.Value[key], "the stored runs are read and written as before intake's store moved onto the core ({0})", key);
    }

    private static Dictionary<string, List<string>> ReadTranscript()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "tests", "fixtures", "durable-runs", "intake-store-transcript.txt")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("tests/fixtures/durable-runs/intake-store-transcript.txt is in the repository");
        var scenarios = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        List<string>? current = null;
        foreach (var line in File.ReadLines(Path.Combine(directory!.FullName, "tests", "fixtures", "durable-runs", "intake-store-transcript.txt")))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                scenarios.Add(line[3..], current = []);
            }
            else if (line.Length > 0)
            {
                current?.Add(line);
            }
        }

        return scenarios;
    }

    private static List<string> Calls(IntakeRunTestBed bed) =>
        bed.Dataverse.Mock.Invocations
            .Select(i => $"{i.Method.Name}({string.Join(", ", i.Arguments.Where(a => a is not CancellationToken).Select(Render))})")
            .ToList();

    private static string RowOf(IntakeRunTestBed bed)
    {
        try
        {
            var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId);
            return string.Join("; ", row.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={Render(a.Value)}"));
        }
        catch (KeyNotFoundException)
        {
            return "<no row>";
        }
    }

    // =============================================================================================
    // Create (task 063e)
    // =============================================================================================

    private static readonly Guid SubjectId = Guid.Parse("063e0000-0000-4000-8000-0000000000d1");

    /// <summary>A generic run (it has a workflow harness key), filed under a service request.</summary>
    private static DurableRunCreate<IntakeShapedState> GenericRun(bool withSubject = true) => new(
        RunId,
        "Durable run",
        withSubject
            ? new Dictionary<string, EntityReference> { ["sprk_servicerequest"] = new("sprk_servicerequest", SubjectId) }
            : new Dictionary<string, EntityReference>(),
        "corr-063e",
        "durable-run-1",
        new IntakeShapedState(new IntakeRunState()),
        InitiatedBy: null,
        IsSameRun: row => row.HarnessKey == "wf:test",
        HarnessKey: "wf:test");

    private static DurableRunRowStore<IntakeShapedState> CoreOf(IntakeRunTestBed bed) =>
        new(bed.Dataverse.Object, bed.Time, IntakeShapedState.Codec, ["sprk_servicerequest"]);

    [Fact(DisplayName = "063e: an intake run is created with exactly these columns, values and column order")]
    public async Task Create_IntakeRun_WritesExactlyItsColumns()
    {
        var bed = new IntakeRunTestBed();
        var user = Guid.Parse("063e0000-0000-4000-8000-0000000000e1");

        var created = await bed.Store.TryCreateRunAsync(
            IntakeRunTestBed.RequestId, "frontdoor", [IntakeRunTestBed.DocumentId], "corr-063e", initiatedBy: user, default);

        var write = bed.Dataverse.Writes.Should().ContainSingle(w => w.Entity == IntakeRunStore.RunEntity).Subject;
        var state = write.Fields["sprk_stagestatus"].Should().BeOfType<string>().Subject;
        IntakeRunState.Parse(state, created.RunId).ContentDocumentIds.Should().Equal(IntakeRunTestBed.DocumentId);
        Render(write).Should().Be(
            $"sprk_processingjob/{created.RunId:D}: sprk_name=\"Intake run {created.RunId:N}\", sprk_jobtype=OSV(7), sprk_status=OSV(0), "
            + $"sprk_servicerequest=ER(sprk_servicerequest,{IntakeRunTestBed.RequestId:D}), sprk_correlationid=\"corr-063e\", "
            + $"sprk_idempotencykey=\"intake-run-{created.RunId:N}\", sprk_stagestatus=\"{state}\", "
            + $"sprk_initiatedby=ER(systemuser,{user:D}), ownerid=ER(team,{IntakeRunTestBed.RunOwnerTeamId:D})");
    }

    [Fact(DisplayName = "063e: a parent column the store does not read is refused, since a replay could not recognise the run by it")]
    public async Task Create_WithAParentTheStoreDoesNotRead_Throws()
    {
        var bed = new IntakeRunTestBed();
        var store = new DurableRunRowStore<IntakeShapedState>(bed.Dataverse.Object, bed.Time, IntakeShapedState.Codec);

        var create = () => store.TryCreateRunAsync(GenericRun(), bed.Ownership.Object, default);

        await create.Should().ThrowAsync<ArgumentException>().WithMessage("*sprk_servicerequest*");
        bed.Dataverse.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "063e: a run is not created under a parent column outside the closed set, alone or beside an accepted one")]
    [InlineData("sprk_document", "sprk_document", false)]
    [InlineData("sprk_document", "sprk_document", true)]
    [InlineData("sprk_outputdocument", "sprk_document", false)]
    [InlineData("sprk_importbatch", "sprk_importbatch", false)]
    public async Task Create_UnderAParentThatIsNotAccepted_IsRefusedBeforeTheOwnerQuestion(string column, string table, bool besideAnAcceptedOne)
    {
        var bed = new IntakeRunTestBed();
        var parents = new Dictionary<string, EntityReference>(GenericRun(besideAnAcceptedOne).Parents) { [column] = new(table, SubjectId) };
        var store = new DurableRunRowStore<IntakeShapedState>(
            bed.Dataverse.Object, bed.Time, IntakeShapedState.Codec, ["sprk_servicerequest", column]);

        var created = await store.TryCreateRunAsync(GenericRun() with { Parents = parents }, bed.Ownership.Object, default);

        created.Should().Be(new DurableRunCreation(DurableRunCreateOutcome.OwnerRefused, "durable_run_parent_not_accepted"));
        bed.OwnershipQuestions.Should().BeEmpty();
        bed.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "063e: a create its caller cancelled is not read back")]
    public async Task Create_CancelledByItsCaller_DoesNotReadBack()
    {
        var bed = new IntakeRunTestBed();
        using var cancelled = new CancellationTokenSource();
        var entities = new Mock<Spaarke.Dataverse.IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                cancelled.Cancel();
                return Task.FromCanceled<Guid>(cancelled.Token);
            });
        var store = new DurableRunRowStore<IntakeShapedState>(entities.Object, bed.Time, IntakeShapedState.Codec, ["sprk_servicerequest"]);

        var create = () => store.TryCreateRunAsync(GenericRun(), bed.Ownership.Object, cancelled.Token);

        await create.Should().ThrowAsync<OperationCanceledException>();
        entities.Invocations.Should().ContainSingle();
    }

    [Fact(DisplayName = "063e: a generic run is created Pending, owned as a child of the record it names")]
    public async Task Create_GenericRun_IsOwnedFromItsParent()
    {
        var bed = new IntakeRunTestBed();

        var created = await CoreOf(bed).TryCreateRunAsync(GenericRun(), bed.Ownership.Object, default);

        created.Should().Be(new DurableRunCreation(DurableRunCreateOutcome.Created));
        var question = bed.OwnershipQuestions.Should().ContainSingle().Subject;
        IntakeRunTestBed.ParentsAsked(question).Distinct().Should().Equal(new RecordOwnershipParent("sprk_servicerequest", SubjectId));
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId);
        row.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", IntakeRunTestBed.RunOwnerTeamId));
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be((int)ProcessingJobStatus.Pending);
        row.GetAttributeValue<OptionSetValue>("sprk_jobtype").Value.Should().Be(7);
        row.GetAttributeValue<string>("sprk_harnesskey").Should().Be("wf:test");
        row.Contains("sprk_initiatedby").Should().BeFalse();
    }

    [Fact(DisplayName = "063e: a run whose parents give no owner is refused, and nothing is written")]
    public async Task Create_WithoutAParent_IsRefusedAndWritesNothing()
    {
        var bed = new IntakeRunTestBed();

        var created = await CoreOf(bed).TryCreateRunAsync(GenericRun(withSubject: false), bed.Ownership.Object, default);

        created.Outcome.Should().Be(DurableRunCreateOutcome.OwnerRefused);
        created.OwnerRefusal.Should().Be("test_question_names_no_parent");
        bed.Dataverse.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "063e: a second create of the same id reports the row that is there and never writes it")]
    [InlineData("wf:test", DurableRunCreateOutcome.AlreadyExists)]
    [InlineData("wf:other", DurableRunCreateOutcome.AnotherRun)]
    public async Task Create_WhenTheIdIsTaken_ReportsWhoseItIs(string rowHarnessKey, DurableRunCreateOutcome expected)
    {
        var bed = new IntakeRunTestBed();
        await CoreOf(bed).TryCreateRunAsync(GenericRun() with { HarnessKey = rowHarnessKey }, bed.Ownership.Object, default);
        var writes = bed.Dataverse.Writes.Count;

        var again = await CoreOf(bed).TryCreateRunAsync(GenericRun(), bed.Ownership.Object, default);

        again.Outcome.Should().Be(expected);
        bed.Dataverse.Writes.Count.Should().Be(writes);
        bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId).GetAttributeValue<string>("sprk_harnesskey").Should().Be(rowHarnessKey);
    }

    [Fact(DisplayName = "063e: a create that failed with no row left behind throws its own fault, not a duplicate")]
    public async Task Create_WhenTheWriteFails_ThrowsTheOriginalFault()
    {
        var bed = new IntakeRunTestBed();
        var fault = new TimeoutException("create");
        var entities = new Mock<Spaarke.Dataverse.IGenericEntityService>();
        entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).ThrowsAsync(fault);
        entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken ct) => bed.Dataverse.Object.RetrieveAsync(table, id, columns, ct));
        var store = new DurableRunRowStore<IntakeShapedState>(entities.Object, bed.Time, IntakeShapedState.Codec, ["sprk_servicerequest"]);

        var create = () => store.TryCreateRunAsync(GenericRun(), bed.Ownership.Object, default);

        (await create.Should().ThrowAsync<TimeoutException>()).Which.Should().BeSameAs(fault);
    }

    private static string Render(WriteRecord write) =>
        $"{write.Entity}/{write.Id:D}: " + string.Join(", ", write.Fields.Select(f => $"{f.Key}={Render(f.Value)}"));

    private static string Render(object? value) => value switch
    {
        null => "null",
        DBNull => "DBNull",
        string s => $"\"{s}\"",
        string[] columns => $"[{string.Join(",", columns)}]",
        Guid g => g.ToString("D"),
        OptionSetValue o => $"OSV({o.Value})",
        EntityReference r => $"ER({r.LogicalName},{r.Id:D})",
        DateTime d => $"DT({d.ToString("O", CultureInfo.InvariantCulture)},{d.Kind})",
        DateTimeOffset d => $"DTO({d.ToString("O", CultureInfo.InvariantCulture)})",
        IDictionary<string, object> fields => "{" + string.Join(", ", fields.Select(f => $"{f.Key}={Render(f.Value)}")) + "}",
        Entity e => $"Entity({e.LogicalName},{e.Id:D},{{{string.Join(", ", e.Attributes.Select(a => $"{a.Key}={Render(a.Value)}"))}}})",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>The next <paramref name="count"/> conditional updates find the row changed (another writer bumped its version).</summary>
    private static void ConcurrentWrites(IntakeRunTestBed bed, int count)
    {
        bed.Dataverse.BeforeConditionalUpdate = (table, id) =>
        {
            if (count-- > 0)
            {
                bed.Dataverse.Seed(bed.Dataverse.Get(table, id));
            }
        };
    }

    /// <summary>
    /// A recorded intake run state in its realistic shape: content and a fixed subject, a classification, a requester's note with
    /// characters the relaxed encoder writes as themselves, completed stages, a route, a stored engine result under the run's staging
    /// root (stored relative), dispatch attempts and a continuation marker.
    /// </summary>
    private static IntakeRunState RecordedState(IntakeRunTestBed bed)
    {
        var state = new IntakeRunState
        {
            ContentDocumentIds = [IntakeRunTestBed.DocumentId],
            SubjectDocumentIds = [IntakeRunTestBed.DocumentId],
            Classifications = new Dictionary<Guid, IntakeClassification?> { [IntakeRunTestBed.DocumentId] = new(true, "nda", 0.93) },
            AssertionReasons = new Dictionary<Guid, string> { [IntakeRunTestBed.DocumentId] = "It's the counterparty's NDA & <draft> + \"v2\"" },
            Classification = new IntakeClassification(true, "nda", 0.93),
            Route = new IntakeRouteDecision("nda", "nda", "nda", null),
        };
        foreach (var stage in new[] { IntakeRunStage.Receive, IntakeRunStage.Store, IntakeRunStage.Classify, IntakeRunStage.Route })
        {
            state.MarkCompleted(stage);
        }

        var segment = new IntakeEngineDispatchId(RunId, IntakeEngineOperations.Segment, 1);
        state.Steps[IntakeEngineOperations.Segment] = new IntakeHarnessResultReference { Kind = "segmentation", Reference = segment.OutPrefix };
        state.DispatchAttempts[IntakeEngineOperations.Segment] = 1;
        state.DispatchAttempts[IntakeEngineOperations.Redline] = 1;
        state.Markers[segment.ContinuationMarker] = $"intake-run-continue:{RunId:N}";
        return state;
    }

    private static IntakeRunState Awaiting(IntakeRunState state, IntakeRunTestBed bed, bool dispatched)
    {
        state.Awaiting = new IntakeAwaitingStep(IntakeEngineOperations.Redline, bed.Time.GetUtcNow().AddMinutes(-3), dispatched);
        return state;
    }

    private static IntakeRunState Held(IntakeRunState state, IntakeRunTestBed bed)
    {
        state.Held = new IntakeRunHold("Build", "intake.retries_exhausted", bed.Time.GetUtcNow().AddMinutes(-30));
        return state;
    }

    private static IntakeRunState Claimed(IntakeRunState state, string owner, DateTimeOffset at)
    {
        state.Claim = new IntakeRunClaim(owner, at);
        return state;
    }

    private static void SeedRun(
        IntakeRunTestBed bed, IntakeRunState state, int status = 1, string? engineExecution = null, int jobType = 7, int? redriveCount = null,
        string? errorCode = null, string? rawState = null)
    {
        var row = new Entity(IntakeRunStore.RunEntity, RunId)
        {
            [IntakeRunStore.RunRequest] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
            [IntakeRunStore.RunJobType] = new OptionSetValue(jobType),
            [IntakeRunStore.RunStatus] = new OptionSetValue(status),
            [IntakeRunStore.RunCurrentStage] = "Analyse",
            [IntakeRunStore.RunState] = rawState ?? state.Serialize(RunId),
            [IntakeRunStore.RunCorrelation] = IntakeRunTestBed.CorrelationId,
            [IntakeRunStore.RunHarnessKey] = "nda",
        };
        if (engineExecution is not null)
        {
            row[IntakeRunStore.RunEngineExecution] = engineExecution;
        }

        if (redriveCount is { } count)
        {
            row[IntakeRunStore.RunRedriveCount] = count;
        }

        if (errorCode is not null)
        {
            row[IntakeRunStore.RunErrorCode] = errorCode;
            row[IntakeRunStore.RunErrorMessage] = $"Intake run {RunId:D} stopped at Build ({errorCode}).";
        }

        bed.Dataverse.Seed(row);
    }

    /// <summary>
    /// An intake-shaped core state: <see cref="IntakeRunState"/> with every <see cref="IDurableRunState"/> member mapped onto it, as task 063c
    /// writes it on <c>IntakeRunState</c> itself (explicitly). Its codec is intake's parse, serialize and cap.
    /// </summary>
    internal sealed class IntakeShapedState(IntakeRunState inner) : IDurableRunState
    {
        public static readonly DurableRunStateCodec<IntakeShapedState> Codec =
            new((json, runId) => new IntakeShapedState(IntakeRunState.Parse(json, runId)), (state, runId) => state.Inner.Serialize(runId),
                IntakeRunStore.MaxStateLength);

        public IntakeRunState Inner { get; } = inner;

        public DurableRunClaim? Claim
        {
            get => Inner.Claim is { } c ? new DurableRunClaim(c.Owner, c.At) : null;
            set => Inner.Claim = value is null ? null : new IntakeRunClaim(value.Owner, value.At);
        }

        public DurableRunHold? Held
        {
            get => Inner.Held is { } h ? new DurableRunHold(h.Stage, h.Code, h.At) : null;
            set => Inner.Held = value is null ? null : new IntakeRunHold(value.Stage, value.Code, value.At);
        }

        public DurableRunAwaiting? Awaiting
        {
            get => Inner.Awaiting is { } a ? new DurableRunAwaiting(a.Step, a.Since, a.Dispatched) : null;
            set => Inner.Awaiting = value is null ? null : new IntakeAwaitingStep(value.Step, value.Since, value.Dispatched);
        }

        public IDictionary<string, string> Markers => Inner.Markers;
        public IReadOnlyList<string> Completed => Inner.Completed;
        public IReadOnlyCollection<string> Steps => Inner.Steps.Keys;
        public IReadOnlyDictionary<string, int> DispatchAttempts => Inner.DispatchAttempts;
        public bool HasStepResult(string step) => Inner.Steps.ContainsKey(step);
    }
}
