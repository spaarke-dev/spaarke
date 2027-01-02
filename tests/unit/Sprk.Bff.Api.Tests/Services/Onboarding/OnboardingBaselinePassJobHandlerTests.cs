using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Onboarding.BaselinePassWorld;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>spaarke-data-onboarding-r1 task 045: the pages of a batch's baseline pass, every way it ends, and the nightly run beside it.</summary>
public sealed class OnboardingBaselinePassJobHandlerTests
{
    private const int Queued = ImportBatchStageRuns.StatusQueued;
    private const int Running = ImportBatchStageRuns.StatusRunning;
    private const int Completed = ImportBatchStageRuns.StatusCompleted;
    private const int Failed = ImportBatchStageRuns.StatusFailed;

    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);

    private static SignalBaselineResult Refused(string reason, int written = 0) => new(SignalBaselineOutcome.Refused, reason) { Baselined = written };

    private static SignalBaselineResult Fails(string reason, string? cursor = null, int written = 0) =>
        new(SignalBaselineOutcome.Failed, reason) { Cursor = cursor, Baselined = written };

    private static SignalBaselineResult Busy(string? cursor = null) => new(SignalBaselineOutcome.Busy) { Cursor = cursor };

    private static void ShouldHaveCountedNothing(BaselinePassWorld world)
    {
        world.Counts.Should().Be(((int?)null, (int?)null, (DateTime?)null));
        world.BatchWrites.Should().Be(0);
        world.Data.Status.Should().Be(ImportBatchStatus.Baselining);
    }

    // ── The message ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AMessage_HoldsTheseFieldsOnly_AndItsKeyIsRunAndPage()
    {
        var page = new OnboardingBaselinePage(Guid.NewGuid(), Guid.NewGuid(), "abc", 3, "POL-1", 2, Noon);

        var job = OnboardingBaselinePassJobHandler.JobFor(page);

        job.Payload!.RootElement.EnumerateObject().Select(p => p.Name).Should()
            .Equal("RunId", "BatchId", "PolicyHash", "Page", "Cursor", "Attempt", "WaitingSince");
        job.IdempotencyKey.Should().Be($"onboarding-baseline-{page.RunId:N}-3");
        OnboardingBaselinePassJobHandler.JobFor(page with { Attempt = 5, Cursor = "POL-2", WaitingSince = null }).IdempotencyKey.Should().Be(job.IdempotencyKey, "a copy is the same page");
        OnboardingBaselinePassJobHandler.JobFor(page with { Page = 4 }).IdempotencyKey.Should().NotBe(job.IdempotencyKey);
        job.JobType.Should().Be("OnboardingBaselinePass");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"RunId":"04500000-0000-4000-8000-0000000000b1","BatchId":"04500000-0000-4000-8000-0000000000b2"}""")]
    [InlineData("""{"RunId":"04500000-0000-4000-8000-0000000000b1","BatchId":"04500000-0000-4000-8000-0000000000b2","PolicyHash":"a","Page":0}""")]
    public async Task AnUnreadableMessage_IsPoisoned(string payload)
    {
        var world = new BaselinePassWorld();

        var outcome = await world.Handler.ProcessAsync(new JobContract { JobType = world.Handler.JobType, Payload = JsonDocument.Parse(payload) }, default);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        world.Ended.Should().Be((Queued, null));
    }

    // ── A pass that goes through ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AFirstPageThatCountsEverything_StoresTheFileAndTheCounts_AndEndsTheRun()
    {
        var world = new BaselinePassWorld();
        var countedVersion = world.Data.BatchRow.RowVersion;
        var (second, first) = (new SignalBaselineItem("POL-2", "sprk_event", Guid.NewGuid()), new SignalBaselineItem("POL-1", "sprk_matter", Guid.NewGuid()));
        world.Answer(() => world.Counted(7, 3) with { Refused = 2, PassedOver = ["POL-9"], PastDue = [second, first], LiveButBaselined = [second] });

        await world.RunPassAsync();

        world.Ended.Should().Be((Completed, null));
        world.Data.Status.Should().Be(ImportBatchStatus.Baselining, "a person confirms the release");
        world.Counts.Should().Be((7, 3, Noon));
        world.Calls.Should().Equal((null, 250, Policy.Hash));
        world.Sent.Should().BeEmpty();

        var progress = await world.ProgressAsync();
        var numbers = progress.Numbers!;
        numbers.Should().BeEquivalentTo(new ImportBatchBaselineNumbers
        {
            BaselinedCount = 7,
            WillRaiseCount = 3,
            RefusedCount = 2,
            PassedOverCount = 1,
            PastDueCount = 2,
            LiveButBaselinedCount = 1,
            FileId = numbers.FileId,
            FileSha256 = numbers.FileSha256,
            CountedOn = Noon,
            CountedVersion = countedVersion!,
            RecordedVersion = world.Data.BatchRow.RowVersion,
        });
        numbers.RecordedVersion.Should().NotBe(countedVersion);
        (progress.DonePage, progress.CallSince, progress.StopReason, progress.BeganOn).Should().Be((1, null, null, Noon));

        var row = world.FileRows.Should().ContainSingle().Which;
        row.Id.Should().Be(numbers.FileId);
        row.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value.Should().Be((int)StoredFilePurpose.ImportReport);
        row.GetAttributeValue<EntityReference>("sprk_importbatch").Id.Should().Be(Batch);
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(Person, "the person who releases");
        row.GetAttributeValue<string>(StoredFileSchema.Sha256).Should().Be(numbers.FileSha256);

        var (content, sha256) = world.FileOf(numbers.FileId);
        sha256.Should().Be(numbers.FileSha256);
        content.EnumerateObject().Select(p => p.Name).Should().Equal(
            "schemaVersion", "batchId", "runId", "policyHash", "batchVersion", "countedOn", "n", "m", "refused", "passedOver", "pastDue", "liveButBaselined");
        (content.GetProperty("n").GetInt32(), content.GetProperty("m").GetInt32(), content.GetProperty("batchVersion").GetString()).Should().Be((7, 3, countedVersion));
        content.GetProperty("pastDue").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Should().Equal([first.Id, second.Id], "in one order");
        content.GetProperty("pastDue")[0].EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("policyCode", "table", "id");
        content.GetProperty("liveButBaselined").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task ThreePagesThatGoOn_AndOneThatCounts_StoreTheCountsOnce()
    {
        var world = new BaselinePassWorld();
        world.Answer(() => More("POL-1"), () => More("POL-2"), () => More("POL-3"), () => Through(), () => world.Counted(760, 4));

        await world.RunPassAsync();

        world.Calls.Select(c => c.Cursor).Should().Equal(null, "POL-1", "POL-2", "POL-3", null);
        world.PagesSent.Select(p => (p.Page.Page, p.Page.Cursor, p.Page.Attempt, p.At)).Should().Equal(
            (2, "POL-1", 1, null), (3, "POL-2", 1, null), (4, "POL-3", 1, null), (5, null, 1, null));
        world.Counts.Should().Be((760, 4, Noon));
        world.BatchWrites.Should().Be(1, "the counts are stored once, and nothing else of the batch is written");
        world.Ended.Should().Be((Completed, null));
        world.Data.Status.Should().Be(ImportBatchStatus.Baselining);
        var progress = await world.ProgressAsync();
        (progress.Written, progress.DonePage, progress.CountingCalls).Should().Be((760, 5, 1));
        world.FileRows.Should().ContainSingle();
    }

    [Fact]
    public async Task APassThatMustCountTooOften_Ends()
    {
        var world = new BaselinePassWorld();
        // Each counting call has something to write, so the one that comes to the end never began at the first policy.
        world.Answer([.. Enumerable.Range(0, 30).SelectMany(_ => new Func<SignalBaselineResult>[] { () => More("POL-1", 1), () => Through(0) })]);

        await world.RunPassAsync();

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_COUNT_LIMIT"));
        world.Calls.Count(c => c.Cursor is null).Should().Be(1 + OnboardingBaselinePassJobHandler.MaxCountingCalls);
        ShouldHaveCountedNothing(world);
    }

    // ── A message that comes again ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task APageThatIsDone_IsNotDoneAgain()
    {
        var world = new BaselinePassWorld().Answer(() => More("POL-1"));
        await world.DeliverAsync(world.First);
        world.Sent.Should().ContainSingle();

        await world.DeliverAsync(world.First with { Attempt = 2 });

        world.Calls.Should().ContainSingle();
        world.Sent.Should().ContainSingle();
    }

    [Fact]
    public async Task ACompletedRun_IsNotCountedAgain()
    {
        var world = new BaselinePassWorld();
        world.Answer(() => world.Counted(7, 3), () => world.Counted(99, 99));
        await world.RunPassAsync();
        var version = world.Data.BatchRow.RowVersion;

        await world.DeliverAsync(world.First);
        await world.DeliverAsync(world.First with { Page = 9 });

        world.Calls.Should().ContainSingle();
        (world.Counts, world.Data.BatchRow.RowVersion).Should().Be(((7, 3, Noon), version));
        world.FileRows.Should().ContainSingle();
    }

    /// <summary>A page that runs longer than the lock of its message is delivered a second time meanwhile: that delivery finds the lease taken and
    /// schedules a copy, and the first one sends the next page.</summary>
    [Fact]
    public async Task TwoDeliveriesOfOneLongPage_GiveOneNextPage()
    {
        var world = new BaselinePassWorld();
        world.Answer(
            () =>
            {
                world.DeliverAsync(world.First, delivery: 2).GetAwaiter().GetResult().Status.Should().Be(JobStatus.Completed);
                return More("POL-1");
            },
            () => world.Counted(250));

        await world.DeliverAsync(world.First);
        world.PagesSent.Select(p => (p.Page.Page, p.At)).Should().Equal((1, Noon + FiveMinutes), (2, null));
        await world.DrainAsync();

        world.PagesSent.Count(p => p.Page.Page == 2).Should().Be(1);
        (await world.ProgressAsync()).WrittenIsMinimum.Should().BeFalse("the second delivery never had the lease");
        world.Calls.Select(c => c.Cursor).Should().Equal([null, "POL-1", null], "the second delivery met the lease that the first one's call held");
        world.Ended.Should().Be((Completed, null));
    }

    /// <summary>A call that fails after the lock of its message has run out: the copy that waited for it carries the old attempt and does nothing.</summary>
    [Theory]
    [InlineData(30)]
    [InlineData(90)]
    public async Task APageThatFailsForLongerThanItsLock_IsEvaluatedFiveTimes(int minutes)
    {
        var world = new BaselinePassWorld(new DateTime(2026, 12, 30, 4, 0, 0, DateTimeKind.Utc));
        world.Answer(world.Long(minutes, () => Fails(SignalBaseline.PolicyFailed, "POL-1")));

        await world.RunPassAsync();

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_FAILED"));
        world.Seen.Evaluations.Should().Be(5);
        world.Seen.MostWaiting.Should().Be(1, "one copy waits while a call runs, however many calls there were");
        ShouldHaveCountedNothing(world);
    }

    /// <summary>A copy of the page begins its call between the end of this one's call and its note: that call stays open on the run.</summary>
    [Fact]
    public async Task ACallThatBeganAfterThisOneEnded_StaysOpen()
    {
        var world = new BaselinePassWorld();
        using var stopping = new CancellationTokenSource();
        world.Answer(() => More("POL-1"), () =>
        {
            stopping.Cancel();
            throw new OperationCanceledException(stopping.Token);
        });
        world.BeforeSend = _ =>
        {
            world.Clock.Advance(TimeSpan.FromSeconds(1));
            world.DeliverAsync(world.First, delivery: 2, stopping.Token).GetAwaiter().GetResult();
        };

        await world.DeliverAsync(world.First);

        var progress = await world.ProgressAsync();
        progress.Calls.Should().ContainSingle().Which.Since.Should().Be(Noon.AddSeconds(1));
        (progress.DonePage, progress.WrittenIsMinimum, progress.MayHaveWrittenMore).Should().Be((1, false, true));
    }

    /// <summary>A copy that could not ask for the lease leaves the first delivery's call open, and the nightly run that call skips is made up for.</summary>
    [Fact]
    public async Task ACopyThatCannotAskForTheLease_LeavesTheRunningCallOpen()
    {
        var world = BeforeTheNightly();
        var during = Array.Empty<DateTime>();
        world.Answer(() =>
        {
            world.Clock.Advance(TimeSpan.FromMinutes(5));
            world.Lease.IsUnavailable = true;
            world.DeliverAsync(world.First, delivery: 2).GetAwaiter().GetResult();
            world.Lease.IsUnavailable = false;
            during = [.. world.ProgressAsync().GetAwaiter().GetResult().Calls.Select(c => c.Since)];
            world.Clock.Advance(TimeSpan.FromHours(1));
            return More("POL-1");
        });
        var start = world.Now;

        await world.DeliverAsync(world.First);

        during.Should().Equal(start);
        await world.Nightly.ShouldRunAsync();
        world.Nightly.Runs.Should().Be(1);
        (await world.ProgressAsync()).WrittenIsMinimum.Should().BeFalse();
    }

    /// <summary>A copy notes its call before the first call ends and gets the lease after it: the first delivery leaves that call open.</summary>
    [Fact]
    public async Task ACallNotedBeforeThisOneEnded_StaysOpen_AndItsSkippedNightlyRunIsMadeUpFor()
    {
        var world = BeforeTheNightly();
        var gate = new TaskCompletionSource();
        Task? copy = null;
        world.Answer(() =>
        {
            world.Clock.Advance(TimeSpan.FromMinutes(5));
            world.BeforeLease = () => gate.Task;
            copy = world.DeliverAsync(world.First, delivery: 2);
            return More("POL-1");
        }, () =>
        {
            world.Clock.Advance(TimeSpan.FromHours(1));
            return More("POL-1", 0);
        });
        var start = world.Now;

        await world.DeliverAsync(world.First);
        (await world.ProgressAsync()).Calls.Should().ContainSingle().Which.Since.Should().Be(start.AddMinutes(5));
        gate.SetResult();
        await copy!;

        await world.Nightly.ShouldRunAsync();
        world.Nightly.Runs.Should().Be(1);
        (await world.ProgressAsync()).Calls.Should().BeEmpty();
    }

    /// <summary>The call of a process that stopped is closed by the next message that has the lease, and the pass may have written more.</summary>
    [Fact]
    public async Task ACallWhoseProcessStopped_IsClosedByTheNextThatHasTheLease()
    {
        var world = new BaselinePassWorld();
        using var stopping = new CancellationTokenSource();
        world.Answer(() =>
        {
            stopping.Cancel();
            throw new OperationCanceledException(stopping.Token);
        }, () => More("POL-1"));
        await world.DeliverAsync(world.First, ct: stopping.Token);
        (await world.ProgressAsync()).Calls.Should().ContainSingle();
        world.Clock.Advance(TimeSpan.FromMinutes(1));

        await world.DeliverAsync(world.First, delivery: 2);

        var progress = await world.ProgressAsync();
        progress.Calls.Should().BeEmpty();
        progress.WrittenIsMinimum.Should().BeTrue();
    }

    /// <summary>The update that notes what a call wrote lands, and its answer is a conflict: the number is counted once.</summary>
    [Fact]
    public async Task ANoteThatLandedAndAnswersWithAConflict_CountsWhatWasWrittenOnce()
    {
        var world = new BaselinePassWorld().Answer(() => More("POL-1", 250));
        var conflicts = 0;
        world.Data.After = (call, table) =>
        {
            if (conflicts == 0 && (call, table) == ("update", StageStartWorld.Runs)
                && world.Data.Row(StageStartWorld.Runs, world.Run).GetAttributeValue<string>("sprk_result")?.Contains("\"written\":250", StringComparison.Ordinal) == true)
            {
                conflicts++;
                throw new System.Data.DBConcurrencyException("the repeated update");
            }
        };

        (await world.DeliverAsync(world.First)).Status.Should().Be(JobStatus.Completed);

        conflicts.Should().Be(1);
        var progress = await world.ProgressAsync();
        (progress.Written, progress.DonePage, progress.WrittenIsMinimum).Should().Be((250, 1, false));
    }

    [Fact]
    public async Task ALowerAttemptOfAPage_DoesNothing_AndTheNextPageStartsAtItsFirst()
    {
        var world = new BaselinePassWorld();
        world.Answer(() => Fails(SignalBaseline.PolicyFailed), () => More("POL-1"), () => world.Counted(7));
        await world.DeliverAsync(world.First);
        var progress = await world.ProgressAsync();
        (progress.AttemptPage, progress.Attempt).Should().Be((1, 2));

        await world.DeliverAsync(world.First, delivery: 5);
        world.Calls.Should().ContainSingle();
        await world.DrainAsync();

        world.Ended.Should().Be((Completed, null));
        world.PagesSent.Select(p => (p.Page.Page, p.Page.Attempt)).Should().Equal((1, 2), (2, 1), (3, 1));
    }

    /// <summary>The next page is sent and that cannot be noted: the message ends all the same, because another delivery would send it twice.</summary>
    [Fact]
    public async Task ASentPageThatCannotBeNoted_IsNotSentAgain()
    {
        var world = new BaselinePassWorld().Answer(() => Fails(SignalBaseline.PolicyFailed), () => More("POL-1"));
        world.Data.Before = (call, table) =>
        {
            if ((call, table, world.Sent.Count) == ("update", StageStartWorld.Runs, 1)) throw new TimeoutException("Dataverse timed out.");
        };

        (await world.DeliverAsync(world.First)).Status.Should().Be(JobStatus.Completed);

        world.Sent.Should().ContainSingle();
        world.PassLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("could not be noted"));
    }

    /// <summary>The run row changes while the first message adopts it: the run is still Queued, so the queue delivers the message again.</summary>
    [Fact]
    public async Task ARunThatCouldNotBeAdopted_IsAdoptedByTheNextDelivery()
    {
        var world = new BaselinePassWorld();
        world.Answer(() => world.Counted(7, 3));
        var touched = false;
        world.Data.Before = (call, table) =>
        {
            if (touched || (call, table) != ("update", StageStartWorld.Runs)) return;
            touched = true;
            world.Data.Change(StageStartWorld.Runs, world.Run, ("sprk_name", "touched"));
        };

        (await world.DeliverAsync(world.First)).Status.Should().Be(JobStatus.Failed);
        (world.Ended, world.Calls.Count, world.Sent.Count).Should().Be(((Queued, null), 0, 0));
        (await world.DeliverAsync(world.First, delivery: 2)).Status.Should().Be(JobStatus.Completed);

        (world.Ended, world.Counts.N).Should().Be(((Completed, null), 7));
    }

    /// <summary>A run row that is read without its version is not written. The run is open, so the message is delivered again, and the last delivery
    /// says that the run stays open.</summary>
    [Fact]
    public async Task ARunThatIsReadWithoutItsVersion_IsNotTakenForAnEndedOne()
    {
        var world = new BaselinePassWorld();
        world.Answer(() => world.Counted(7, 3));
        world.Data.Change(StageStartWorld.Runs, world.Run, ("sprk_status", new OptionSetValue(Running)));
        var version = world.Data.Row(StageStartWorld.Runs, world.Run).RowVersion;
        world.Data.Row(StageStartWorld.Runs, world.Run).RowVersion = null;

        (await world.DeliverAsync(world.First)).Status.Should().Be(JobStatus.Failed);
        (world.Calls.Count, world.Sent.Count).Should().Be((0, 0), "no attempt of the page is used");
        (await world.DeliverAsync(world.First, delivery: 5)).Status.Should().Be(JobStatus.Failed);
        world.PassLog.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("stays open"));

        world.Data.Row(StageStartWorld.Runs, world.Run).RowVersion = version;
        await world.RunPassAsync();
        (world.Ended, world.Counts.N).Should().Be(((Completed, null), 7));
    }

    [Fact]
    public async Task AStopAfterTheCounts_IsFinishedByTheNextDelivery_WithoutAnotherCall()
    {
        var world = new BaselinePassWorld();
        world.Answer(() => world.Counted(7, 3), () => world.Counted(99, 99));
        using var stopping = new CancellationTokenSource();
        world.Data.After = (call, table) =>
        {
            if ((call, table) == ("update", StageStartWorld.Batches)) stopping.Cancel();
        };

        (await world.DeliverAsync(world.First, ct: stopping.Token)).Status.Should().Be(JobStatus.Failed);
        world.Ended.Should().Be((Running, null));

        (await world.DeliverAsync(world.First, delivery: 2)).Status.Should().Be(JobStatus.Completed);

        world.Ended.Should().Be((Completed, null));
        world.Calls.Should().ContainSingle("the numbers are stored already");
        world.BatchWrites.Should().Be(1);
        world.Counts.Should().Be((7, 3, Noon));
        (await world.ProgressAsync()).Numbers!.RecordedVersion.Should().Be(world.Data.BatchRow.RowVersion);
    }

    /// <summary>The process stops after the file and before the counts. The page runs again: with the same numbers it meets its own file, and with a
    /// changed one it writes another file. The file the run names, its hash and the batch always agree.</summary>
    [Theory]
    [InlineData(7, 1)]
    [InlineData(8, 2)]
    public async Task AStopBetweenTheFileAndTheCounts_LeavesFileHashAndCountsInAgreement(int secondN, int files)
    {
        var world = new BaselinePassWorld();
        world.Answer(() => world.Counted(7, 3), () => world.Counted(secondN, 3));
        using var stopping = new CancellationTokenSource();
        world.Data.Before = (call, table) =>
        {
            if ((call, table) != ("update", StageStartWorld.Batches) || stopping.IsCancellationRequested) return;
            stopping.Cancel();
            throw new OperationCanceledException(stopping.Token);
        };
        (await world.DeliverAsync(world.First, ct: stopping.Token)).Status.Should().Be(JobStatus.Failed);
        world.FileRows.Should().ContainSingle();
        world.Counts.N.Should().BeNull();
        world.Clock.Advance(FiveMinutes);

        await world.DeliverAsync(world.First, delivery: 2);

        world.Ended.Should().Be((Completed, null));
        world.Counts.Should().Be((secondN, 3, Noon + FiveMinutes));
        world.FileRows.Should().HaveCount(files);
        var numbers = (await world.ProgressAsync()).Numbers!;
        var (content, sha256) = world.FileOf(numbers.FileId);
        (sha256, content.GetProperty("n").GetInt32(), content.GetProperty("m").GetInt32(), numbers.BaselinedCount).Should()
            .Be((numbers.FileSha256, secondN, 3, secondN));
        numbers.CountedOn.Should().Be(files == 1 ? Noon : Noon + FiveMinutes, "an equal file keeps its time");
    }

    /// <summary>The batch has equal counts of an earlier pass, and the process stops before this pass stored its file. Neither a row that was touched
    /// meanwhile nor an earlier pass in the same second makes them the counts of this one.</summary>
    [Theory]
    [InlineData(-3600, true)]
    [InlineData(0, false)]
    public async Task EqualCountsOfAnEarlierPass_DoNotCompleteTheRun_WhenItsFileIsNotStored(int secondsAgo, bool touched)
    {
        var world = new BaselinePassWorld();
        world.Data.Change(StageStartWorld.Batches, Batch, ("sprk_baselinedcount", 7), ("sprk_willraisecount", 3), ("sprk_baselinepasscompletedon", Noon.AddSeconds(secondsAgo)));
        world.Answer(() => world.Counted(7, 3));
        using var stopping = new CancellationTokenSource();
        world.Data.After = (call, table) =>
        {
            if ((call, table) == ("update", StageStartWorld.Runs) && world.ProgressAsync().GetAwaiter().GetResult().Numbers is not null) stopping.Cancel();
        };
        (await world.DeliverAsync(world.First, ct: stopping.Token)).Status.Should().Be(JobStatus.Failed);
        world.FileRows.Should().BeEmpty();
        if (touched) world.Data.Change(StageStartWorld.Batches, Batch, ("sprk_name", "touched"));

        await world.DeliverAsync(world.First, delivery: 2);

        world.Calls.Should().HaveCount(2);
        world.Ended.Should().Be((Completed, null));
        world.FileRows.Should().ContainSingle().Which.Id.Should().Be((await world.ProgressAsync()).Numbers!.FileId, "the run names a file that is there");
        world.Counts.Should().Be((7, 3, Noon));
    }

    [Fact]
    public async Task APersonWhoChangesAfterTheCountsWereStored_EndsTheRunWithoutOne()
    {
        var world = new BaselinePassWorld();
        world.Answer(() => world.Counted(7, 3));
        world.Data.After = (call, table) =>
        {
            if ((call, table) == ("update", StageStartWorld.Batches)) SpoilPerson(world, "another person releases");
        };

        await world.RunPassAsync();

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_NO_PERSON"));
        world.Counts.Should().Be((7, 3, Noon));
    }

    /// <summary>A copy of the page is in its call when the other one stores the counts. What changed the batch was the pass itself.</summary>
    [Fact]
    public async Task ACopyThatMeetsTheStoredCounts_CompletesTheRun()
    {
        var world = new BaselinePassWorld();
        var copied = false;
        world.Answer(
            () => world.Counted(7, 3),
            () =>
            {
                world.Data.Change(StageStartWorld.Batches, Batch, ("sprk_baselinedcount", 7), ("sprk_willraisecount", 3), ("sprk_baselinepasscompletedon", Noon));
                return Refused(SignalBaseline.BatchChanged);
            });
        world.Data.Before = (call, table) =>
        {
            if (copied || (call, table) != ("update", StageStartWorld.Batches)) return;
            copied = true;
            world.DeliverAsync(world.First, delivery: 2).GetAwaiter().GetResult().Status.Should().Be(JobStatus.Completed);
        };

        await world.RunPassAsync();

        world.Ended.Should().Be((Completed, null));
        world.Calls.Should().HaveCount(2);
        world.Counts.Should().Be((7, 3, Noon));
        (await world.ProgressAsync()).Numbers!.RecordedVersion.Should().Be(world.Data.BatchRow.RowVersion);
    }

    // ── What a call wrote that did not come to say so ─────────────────────────────────────────────────

    private static async Task LoseTheNumberAsync(BaselinePassWorld world, string how)
    {
        using var stopping = new CancellationTokenSource();
        world.Answer(() =>
        {
            switch (how)
            {
                case "the process stopped": stopping.Cancel(); throw new OperationCanceledException(stopping.Token);
                case "the call threw": throw new TimeoutException();
                default:
                    var first = true;
                    world.Data.Before = (call, table) =>
                    {
                        if (!first || (call, table) != ("update", StageStartWorld.Runs)) return;
                        first = false;
                        throw new TimeoutException("Dataverse timed out.");
                    };
                    return More("POL-1");
            }
        });
        await world.DeliverAsync(world.First, ct: stopping.Token);
        if (how == "the process stopped") world.Queue.Add((OnboardingBaselinePassJobHandler.JobFor(world.First), null));
    }

    /// <summary>A code that says "nothing was written" is used only when that is known.</summary>
    [Theory]
    [InlineData("the process stopped", "another status")]
    [InlineData("the call threw", "another status")]
    [InlineData("the number was not noted", "another status")]
    [InlineData("the process stopped", "another policy hash")]
    public async Task ABatchThatChangesAfterACallWithoutANumber_StopsThePass(string how, string change)
    {
        var world = new BaselinePassWorld();
        await LoseTheNumberAsync(world, how);
        Arrange(world, change);

        await world.DrainAsync();

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_STOPPED"));
        world.Calls.Should().ContainSingle();
        var progress = await world.ProgressAsync();
        (progress.Written, progress.WrittenIsMinimum, progress.CallSince).Should().Be((0, true, null));
    }

    [Theory]
    [InlineData("the process stopped", false)]
    [InlineData("the call threw", false)]
    [InlineData("the number was not noted", true)]
    public async Task ACallWithoutANumber_MakesTheNumberOfThePassAMinimum(string how, bool refuses)
    {
        var world = new BaselinePassWorld();
        await LoseTheNumberAsync(world, how);
        world.Answer(refuses ? () => Refused(SignalBaseline.BatchChanged) : () => world.Counted(7));

        await world.DrainAsync();

        world.Ended.Should().Be(refuses ? (Failed, "ONBOARDING_BASELINE_STOPPED") : (Completed, null));
        (await world.ProgressAsync()).WrittenIsMinimum.Should().BeTrue();
    }

    // ── The batch and its policy ──────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string> Refusals() => new()
    {
        { "another status", "ONBOARDING_BATCH_WRONG_STATE" },
        { "no batch", "ONBOARDING_BATCH_WRONG_STATE" },
        { "another policy hash", "ONBOARDING_TRIGGER_POLICY_CHANGED" },
        { "another policy", "ONBOARDING_TRIGGER_POLICY_CHANGED" },
        { "an unreadable policy", "ONBOARDING_TRIGGER_POLICY_CHANGED" },
        { "no policy", "ONBOARDING_TRIGGER_POLICY_CHANGED" },
        { "a message of another policy", "ONBOARDING_TRIGGER_POLICY_CHANGED" },
        { "no cap", "ONBOARDING_BASELINE_NOT_CONFIGURED" },
    };

    private static OnboardingBaselinePage Arrange(BaselinePassWorld world, string what)
    {
        void Set(string column, object? value) => world.Data.Change(StageStartWorld.Batches, Batch, (column, value));
        switch (what)
        {
            case "another status": Set("sprk_batchstatus", new OptionSetValue((int)ImportBatchStatus.Failed)); break;
            case "no batch": world.Data.Remove(StageStartWorld.Batches, Batch); break;
            case "another policy hash": Set("sprk_triggerpolicyhash", new string('a', 64)); break;
            case "another policy": Set("sprk_triggerpolicy", Policy.ToCanonicalJson().Replace("open", "other", StringComparison.Ordinal)); break;
            case "an unreadable policy": Set("sprk_triggerpolicy", "{"); break;
            case "no policy": Set("sprk_triggerpolicy", null); break;
            case "a message of another policy": return world.First with { PolicyHash = new string('a', 64) };
            case "no cap": world.Options.BaselineCap = null; break;
            default: throw new ArgumentOutOfRangeException(nameof(what), what, null);
        }

        return world.First;
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task ABatchThatIsNotTheApprovedOne_OrNoCap_EndsTheRunBeforeAnyCall(string what, string code)
    {
        var world = new BaselinePassWorld();
        world.Answer(() => world.Counted(7));
        var page = Arrange(world, what);

        (await world.DeliverAsync(page)).Status.Should().Be(JobStatus.Completed);

        world.Ended.Should().Be((Failed, code));
        world.Calls.Should().BeEmpty();
        world.Sent.Should().BeEmpty();
        world.FileRows.Should().BeEmpty();
        world.BatchWrites.Should().Be(0);
    }

    [Theory]
    [InlineData("another status")]
    [InlineData("another policy hash")]
    public async Task ABatchThatChangesAfterSignalsWereWritten_StopsThePass(string what)
    {
        var world = new BaselinePassWorld().Answer(() => More("POL-1"));
        await world.DeliverAsync(world.First);
        Arrange(world, what);

        await world.DrainAsync();

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_STOPPED"));
        world.Calls.Should().ContainSingle();
        world.Counts.N.Should().BeNull();
        (await world.ProgressAsync()).StopReason.Should().Be(
            what == "another status" ? "ONBOARDING_BATCH_WRONG_STATE" : "ONBOARDING_TRIGGER_POLICY_CHANGED");
    }

    [Theory]
    [InlineData("before the file")]
    [InlineData("at the counts")]
    public async Task ABatchThatChangesAfterItWasCounted_GetsNoCounts(string when)
    {
        var world = new BaselinePassWorld();
        void Touch() => world.Data.Change(StageStartWorld.Batches, Batch, ("sprk_name", "touched"));
        world.Answer(() =>
        {
            var counted = world.Counted(7, 3);
            if (when == "before the file") Touch();
            return counted;
        });
        world.Data.Before = (call, table) =>
        {
            if (when == "at the counts" && (call, table) == ("update", StageStartWorld.Batches)) Touch();
        };

        await world.RunPassAsync();

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_STOPPED"));
        (await world.ProgressAsync()).StopReason.Should().Be("batch_changed");
        ShouldHaveCountedNothing(world);
        world.FileRows.Should().HaveCount(when == "at the counts" ? 1 : 0);
    }

    [Fact]
    public async Task ARunThatAPersonEndsDuringACall_SendsNothingMore_AndCountsNothing()
    {
        var world = new BaselinePassWorld();
        world.Answer(() =>
        {
            world.Runs.EndBaselineAsync(world.Run, Batch, ImportBatchStageRuns.BaselineNoProgressCode, change: null, default).GetAwaiter().GetResult().Should().BeTrue();
            return world.Counted(7, 3);
        });

        await world.RunPassAsync();

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_NO_PROGRESS"));
        world.Sent.Should().BeEmpty();
        world.FileRows.Should().BeEmpty();
        ShouldHaveCountedNothing(world);
    }

    /// <summary>A message that arrives after a person ended its run, for a first or a later page; the last one when a page of an open run would wait.</summary>
    [Theory]
    [InlineData(1, 1, 12)]
    [InlineData(4, 5, 12)]
    [InlineData(4, 1, 2)]
    public async Task AMessageOfAnEndedRun_DoesNothing(int page, int delivery, int hour)
    {
        var world = new BaselinePassWorld(new DateTime(2026, 12, 30, hour, 10, 0, DateTimeKind.Utc));
        world.Answer(() => world.Counted(7));
        await world.Runs.EndBaselineAsync(world.Run, Batch, ImportBatchStageRuns.BaselineNoProgressCode, change: null, default);

        (await world.DeliverAsync(world.First with { Page = page }, delivery)).Status.Should().Be(JobStatus.Completed);

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_NO_PROGRESS"));
        (world.Calls.Count, world.Sent.Count, world.Nightly.Runs).Should().Be((0, 0, 0));
        ShouldHaveCountedNothing(world);
    }

    [Fact]
    public async Task AMessageOfARunThatIsNotThere_DoesNothing()
    {
        var world = new BaselinePassWorld();

        (await world.DeliverAsync(world.First with { RunId = Guid.NewGuid() })).Status.Should().Be(JobStatus.Completed);

        world.Calls.Should().BeEmpty();
        world.Ended.Should().Be((Queued, null));
    }

    // ── The person ────────────────────────────────────────────────────────────────────────────────────

    private static void SpoilPerson(BaselinePassWorld world, string what)
    {
        switch (what)
        {
            case "nobody releases": world.Data.Change(StageStartWorld.Batches, Batch, ("sprk_releasedby", null)); break;
            case "another person releases":
                world.Data.Add(new Entity("systemuser", StageStartWorld.Another) { ["isdisabled"] = false, ["accessmode"] = new OptionSetValue(0) });
                world.Data.Change(StageStartWorld.Batches, Batch, ("sprk_releasedby", new EntityReference("systemuser", StageStartWorld.Another)));
                break;
            case "the run has no person": world.Data.Change(StageStartWorld.Runs, world.Run, ("sprk_createdbyperson", null)); break;
            case "disabled": world.Data.Change("systemuser", Person, ("isdisabled", true)); break;
            case "an application user": world.Data.Change("systemuser", Person, ("applicationid", Guid.NewGuid())); break;
            case "no person's access mode": world.Data.Change("systemuser", Person, ("accessmode", new OptionSetValue(4))); break;
            case "deleted": world.Data.Remove("systemuser", Person); break;
            default: throw new ArgumentOutOfRangeException(nameof(what), what, null);
        }
    }

    [Theory]
    [InlineData("nobody releases")]
    [InlineData("another person releases")]
    [InlineData("the run has no person")]
    [InlineData("disabled")]
    [InlineData("an application user")]
    [InlineData("no person's access mode")]
    [InlineData("deleted")]
    public async Task WithoutItsEnabledPerson_ThePassDoesNotRun(string what)
    {
        var world = new BaselinePassWorld();
        world.Answer(() => world.Counted(7));
        SpoilPerson(world, what);

        await world.RunPassAsync();

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_NO_PERSON"));
        world.Calls.Should().BeEmpty();
        ShouldHaveCountedNothing(world);
    }

    [Fact]
    public async Task APersonWhoIsDisabledDuringTheCall_GetsNoFile()
    {
        var world = new BaselinePassWorld();
        world.Answer(() =>
        {
            SpoilPerson(world, "disabled");
            return world.Counted(7);
        });

        await world.RunPassAsync();

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_NO_PERSON"));
        world.FileRows.Should().BeEmpty();
        ShouldHaveCountedNothing(world);
    }

    // ── Waiting ───────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(1, 59, true, false)]
    [InlineData(2, 1, true, true)]   // less than 30 minutes before the nightly run
    [InlineData(2, 29, true, true)]
    [InlineData(2, 31, true, false)] // it has started
    [InlineData(2, 1, false, false)] // it is switched off
    public async Task NoCallStartsShortlyBeforeTheNightlyRun(int hour, int minute, bool isOn, bool waits)
    {
        var world = new BaselinePassWorld(new DateTime(2026, 12, 30, hour, minute, 0, DateTimeKind.Utc));
        world.Answer(() => world.Counted(7));
        await world.Jobs.SetEnabledAsync(SignalReevaluationJob.JobIdConstant, isOn, default);

        await world.DeliverAsync(world.First);

        world.Calls.Should().HaveCount(waits ? 0 : 1);
        world.PagesSent.Should().Equal(waits
            ? [(world.First with { WaitingSince = world.Now }, (DateTime?)new DateTime(2026, 12, 30, 2, 35, 0, DateTimeKind.Utc))] : []);
        await world.DrainAsync();
        world.Ended.Should().Be((Completed, null));
    }

    [Fact]
    public async Task WhileAnotherEvaluationRuns_ThePageWaits_AndUsesNoAttempt()
    {
        var world = new BaselinePassWorld();
        world.Answer(() => Busy(), () => Busy(), () => world.Counted(7));

        await world.RunPassAsync();

        world.PagesSent.Should().Equal(
            (world.First with { WaitingSince = Noon }, Noon + FiveMinutes),
            (world.First with { WaitingSince = Noon }, Noon + (2 * FiveMinutes)));
        world.Ended.Should().Be((Completed, null));
    }

    [Fact]
    public async Task APageThatWaitsTwelveHours_EndsThePass()
    {
        var world = new BaselinePassWorld(new DateTime(2026, 12, 30, 4, 0, 0, DateTimeKind.Utc)).Answer(() => Busy());

        await world.RunPassAsync();

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_BUSY"));
        world.Calls.Should().HaveCount(145);
        world.Now.Should().Be(new DateTime(2026, 12, 30, 16, 0, 0, DateTimeKind.Utc));
        ShouldHaveCountedNothing(world);
        world.Nightly.Runs.Should().Be(0);
    }

    private static async Task WaitUntilAsync(BaselinePassWorld world, TimeSpan hours)
    {
        var began = world.Now;
        world.Lease.IsHeld = true;
        await world.DeliverAsync(world.First);
        while (world.Now < began + hours) await world.DeliverNextAsync();
        world.Lease.IsHeld = false;
    }

    /// <summary>The page waited for another evaluation for nearly the whole limit. Then its own call runs, and its message is delivered again.</summary>
    [Fact]
    public async Task APageDoesNotEndAsBusy_WhileItsOwnCallRuns()
    {
        var world = new BaselinePassWorld(new DateTime(2026, 12, 30, 4, 0, 0, DateTimeKind.Utc));
        world.Answer(world.Long(60, () => world.Counted(7, 3)));
        await WaitUntilAsync(world, new TimeSpan(11, 40, 0));

        await world.DrainAsync();

        world.Ended.Should().Be((Completed, null));
        world.Seen.Evaluations.Should().Be(1);
        world.Counts.Should().Be((7, 3, new DateTime(2026, 12, 30, 16, 45, 0, DateTimeKind.Utc)));
    }

    /// <summary>The process of that call stopped. The page waits for as long as the call could have run, and then ends.</summary>
    [Fact]
    public async Task APageWhoseOwnCallStopped_EndsAsBusy_WhenThatCallCannotRunAnyMore()
    {
        var world = new BaselinePassWorld(new DateTime(2026, 12, 30, 4, 0, 0, DateTimeKind.Utc));
        using var stopping = new CancellationTokenSource();
        world.Answer(() =>
        {
            stopping.Cancel();
            throw new OperationCanceledException(stopping.Token);
        });
        await WaitUntilAsync(world, new TimeSpan(11, 40, 0));
        var (job, _) = world.Queue.Single();
        world.Queue.Clear();
        var page = PageOf(job);
        await world.DeliverAsync(page, ct: stopping.Token);
        var stopped = world.Now;
        world.Lease.IsHeld = true;

        await world.DeliverAsync(page, delivery: 2);
        await world.DrainAsync();

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_BUSY"));
        world.Now.Should().Be(stopped + OnboardingBaselinePassJobHandler.CallLimit);
        (await world.ProgressAsync()).WrittenIsMinimum.Should().BeTrue();
    }

    // ── Failures ──────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, "ONBOARDING_BASELINE_TOO_LONG", 1)]
    [InlineData(40, null, 3)] // it goes on where the call stopped
    public async Task ACallThatRanTooLong_GoesOnOnlyWhenItWroteSomething(int written, string? code, int calls)
    {
        var world = new BaselinePassWorld();
        world.Answer(() => Fails(SignalBaseline.RanTooLong, "POL-1", written), () => Through(), () => world.Counted(50));

        await world.RunPassAsync();

        world.Ended.Should().Be((code is null ? Completed : Failed, code));
        world.Calls.Should().HaveCount(calls);
        if (code is null) world.PagesSent.First().Should().Be((world.First with { Page = 2, Cursor = "POL-1" }, null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APageThatFails_IsTriedFiveTimes_FromWhereItStopped(bool throws)
    {
        var world = new BaselinePassWorld().Answer(() => throws ? throw new TimeoutException(RecordValue) : Fails(SignalBaseline.PolicyFailed, "POL-1", 1));

        await world.RunPassAsync();

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_FAILED"));
        (await world.ProgressAsync()).StopReason.Should().Be(throws ? null : "policy_failed");
        world.Calls.Should().HaveCount(5);
        world.PagesSent.Select(p => (p.Page.Page, p.Page.Attempt, p.At)).Should().Equal(
            Enumerable.Range(2, 4).Select(attempt => (1, attempt, (DateTime?)(Noon + ((attempt - 1) * FiveMinutes)))));
        world.PagesSent.Should().OnlyContain(p => p.Page.Cursor == (throws ? null : "POL-1"));
        ShouldHaveCountedNothing(world);
    }

    [Fact]
    public async Task APageThatFailsOnce_GoesOn()
    {
        var world = new BaselinePassWorld();
        world.Answer(() => throw new TimeoutException(), () => world.Counted(7));

        await world.RunPassAsync();

        (world.Ended, world.Counts.N).Should().Be(((Completed, null), 7));
    }

    [Theory]
    [InlineData(SignalBaseline.BatchNotFound, 0, "ONBOARDING_BATCH_WRONG_STATE")]
    [InlineData(SignalBaseline.BatchNotBaselining, 0, "ONBOARDING_BATCH_WRONG_STATE")]
    [InlineData(SignalBaseline.BatchNotBaselining, 3, "ONBOARDING_BASELINE_STOPPED")]
    [InlineData(SignalBaseline.TriggerPolicyChanged, 0, "ONBOARDING_TRIGGER_POLICY_CHANGED")]
    [InlineData(SignalBaseline.TriggerPolicyChanged, 3, "ONBOARDING_BASELINE_STOPPED")]
    [InlineData(SignalBaseline.BatchChanged, 0, "ONBOARDING_BATCH_CHANGED")]
    [InlineData(SignalBaseline.BatchChanged, 3, "ONBOARDING_BASELINE_STOPPED")]
    [InlineData(SignalBaseline.CodeColumnNotComparable, 3, "ONBOARDING_BASELINE_CODE_COLUMN_NOT_COMPARABLE")]
    [InlineData(SignalBaseline.CodeColumnMismatch, 3, "ONBOARDING_BASELINE_CODE_COLUMN_MISMATCH")]
    [InlineData(SignalBaseline.PolicyColumnNotProven, 3, "ONBOARDING_BASELINE_POLICY_COLUMN_NOT_PROVEN")]
    [InlineData(SignalBaseline.CodeNotResolved, 3, "ONBOARDING_BASELINE_CODE_NOT_RESOLVED")]
    public async Task ARefusedCall_EndsThePass_WithTheCodeOfItsReason(string reason, int written, string code)
    {
        var world = new BaselinePassWorld().Answer(() => Refused(reason, written));

        await world.RunPassAsync();

        world.Ended.Should().Be((Failed, code));
        (await world.ProgressAsync()).StopReason.Should().Be(reason);
        world.Calls.Should().ContainSingle();
        ShouldHaveCountedNothing(world);
    }

    /// <summary>The proof of the reads was refused, or could not be read, which is tried again: no Signal, no counts, so the release cannot be
    /// confirmed.</summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 5)]
    public async Task AnEvaluationWhoseReadsAreNotProven_EndsThePass(bool faulted, int calls)
    {
        var world = new BaselinePassWorld().Answer(() => throw new SignalEvaluationRefusedException("not_proven", "a table", faulted ? new TimeoutException() : null));

        await world.RunPassAsync();

        world.Ended.Should().Be((Failed, "SIGNALS_DONTMONITOR_UNREADABLE"));
        var progress = await world.ProgressAsync();
        (progress.StopReason, progress.Written, progress.WrittenIsMinimum).Should().Be(("not_proven", 0, false));
        world.Calls.Should().HaveCount(calls);
        world.PassLog.Entries.Should().ContainSingle(e => e.Message.Contains("ended at page 1: SIGNALS_DONTMONITOR_UNREADABLE not_proven"));
        ShouldHaveCountedNothing(world);
    }

    /// <summary>The code is the same for every reason, so the reason of a failed attempt is in the log and on the run.</summary>
    [Fact]
    public async Task AReadOfTheProofThatFailsOnce_IsTriedAgain()
    {
        var world = new BaselinePassWorld();
        world.Answer(() => throw new SignalEvaluationRefusedException("read_faulted", "a table", new TimeoutException()), () => world.Counted(7));

        await world.DeliverAsync(world.First);

        (world.Ended.Status, (await world.ProgressAsync()).StopReason).Should().Be((Running, "read_faulted"));
        world.PassLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("SIGNALS_DONTMONITOR_UNREADABLE read_faulted, attempt 1 of 5"));
        await world.DrainAsync();
        (world.Ended, world.Counts.N, (await world.ProgressAsync()).StopReason).Should().Be(((Completed, null), 7, null));
    }

    /// <summary>The attempts are those of a page: four failures of each of two pages do not end the pass.</summary>
    [Fact]
    public async Task EachPageHasItsOwnAttempts()
    {
        var world = new BaselinePassWorld();
        SignalBaselineResult Failing() => Fails(SignalBaseline.PolicyFailed, "POL-1");
        world.Answer(Failing, Failing, Failing, Failing, () => More("POL-1"), Failing, Failing, Failing, Failing, () => Through(), () => world.Counted(7));

        await world.RunPassAsync();

        world.Ended.Should().Be((Completed, null));
        world.PagesSent.Select(p => (p.Page.Page, p.Page.Attempt)).Should().Equal(
            (1, 2), (1, 3), (1, 4), (1, 5), (2, 1), (2, 2), (2, 3), (2, 4), (2, 5), (3, 1));
    }

    /// <summary>The next page arrives before the page that sent it is marked done, which is at its second attempt.</summary>
    [Fact]
    public async Task TheAttemptOfAPage_DoesNotEndTheNextOne()
    {
        var world = new BaselinePassWorld();
        world.Answer(() => Fails(SignalBaseline.PolicyFailed), () => world.Counted(7));
        await world.DeliverAsync(world.First);

        await world.DeliverAsync(world.First with { Page = 2 });

        world.Ended.Should().Be((Completed, null));
    }

    [Theory]
    [InlineData(4, Running, null)]
    [InlineData(5, Failed, "ONBOARDING_BASELINE_MESSAGE_FAILED")]
    public async Task AMessageThatCannotBeFinished_EndsTheRunAtItsLastDelivery(int delivery, int status, string? code)
    {
        var world = new BaselinePassWorld().Answer(() => More("POL-1"));
        world.BeforeSend = _ => throw new TimeoutException("the queue is not reached");

        (await world.DeliverAsync(world.First, delivery)).Status.Should().Be(JobStatus.Failed);

        world.Ended.Should().Be((status, code));
        (await world.ProgressAsync()).DonePage.Should().Be(0, "the next page was not sent");
        ShouldHaveCountedNothing(world);
    }

    [Fact]
    public async Task ARunWhoseProgressCannotBeRead_IsEndedAtTheLastDelivery()
    {
        var world = new BaselinePassWorld().Answer(() => More("POL-1"));
        world.Data.Change(StageStartWorld.Runs, world.Run, ("sprk_result", "{"));

        (await world.DeliverAsync(world.First, delivery: 1)).Status.Should().Be(JobStatus.Failed);
        world.Ended.Should().Be((Queued, null));
        (await world.DeliverAsync(world.First, delivery: 5)).Status.Should().Be(JobStatus.Failed);

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_MESSAGE_FAILED"));
        world.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ARunThatCannotBeEnded_StaysOpen_AndIsInTheLog()
    {
        var world = new BaselinePassWorld().Answer(() => More("POL-1"));
        world.Data.Before = (call, _) =>
        {
            if (call == "update") throw new TimeoutException("Dataverse timed out.");
        };

        (await world.DeliverAsync(world.First, delivery: 5)).Status.Should().Be(JobStatus.Failed);

        world.Ended.Should().Be((Queued, null));
        world.PassLog.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("stays open"));
    }

    // ── The nightly run ───────────────────────────────────────────────────────────────────────────────

    private static BaselinePassWorld BeforeTheNightly() => new(new DateTime(2026, 12, 30, 1, 50, 0, DateTimeKind.Utc));

    /// <summary>An answer that comes after the start time of the nightly run.</summary>
    private static Func<SignalBaselineResult> Late(BaselinePassWorld world, Func<SignalBaselineResult> answer) => () =>
    {
        world.Clock.Advance(TimeSpan.FromHours(1));
        return answer();
    };

    [Theory]
    [InlineData("completed", Completed)]
    [InlineData("failed", Failed)]
    [InlineData("stopped", Failed)]
    [InlineData("refused", Failed)]
    [InlineData("ended by a person", Failed)]
    public async Task ANightlyRunThatACallMadeBeSkipped_IsStartedWhenThePassEnds(string how, int status)
    {
        var world = BeforeTheNightly();
        world.Answer(Late(world, () =>
        {
            switch (how)
            {
                case "failed": return Fails(SignalBaseline.RanTooLong);
                case "stopped": return Refused(SignalBaseline.BatchChanged, written: 5);
                case "refused": throw new SignalEvaluationRefusedException("not_proven", "a table");
                case "ended by a person":
                    world.Runs.EndBaselineAsync(world.Run, Batch, ImportBatchStageRuns.BaselineNoProgressCode, change: null, default).GetAwaiter().GetResult();
                    break;
            }

            return world.Counted(7);
        }));

        await world.DeliverAsync(world.First);

        world.Ended.Status.Should().Be(status);
        await world.Nightly.ShouldRunAsync();
        world.Nightly.Runs.Should().Be(1);
        world.Sent.Should().ContainSingle().Which.Job.JobType.Should().Be(OnboardingBaselineCatchUp.JobTypeName, "its result is read later");
    }

    [Fact]
    public async Task ANightlyRunThatWasSkipped_IsStartedOnce_BeforeTheNextPage()
    {
        var world = BeforeTheNightly();
        world.Answer(Late(world, () => More("POL-1")), () => Through(), () => world.Counted(7));

        await world.DeliverAsync(world.First);
        await world.Nightly.ShouldRunAsync();
        world.Nightly.Runs.Should().Be(1);
        world.Sent.Select(s => s.Job.JobType).Should().Equal(OnboardingBaselineCatchUp.JobTypeName, OnboardingBaselinePassJobHandler.JobTypeName);
        (await world.ProgressAsync()).CaughtUpTo.Should().Be(new DateTime(2026, 12, 30, 2, 30, 0, DateTimeKind.Utc));
        await world.DrainAsync();

        world.Nightly.Runs.Should().Be(1);
        world.Ended.Should().Be((Completed, null));
    }

    /// <summary>The next call starts so soon after the skipped start that it seems to have held the lease at that time too.</summary>
    [Fact]
    public async Task ASkippedStartThatIsMadeUpFor_IsNotMadeUpForAgainByTheNextPage()
    {
        var world = BeforeTheNightly();
        world.Answer(
            () =>
            {
                world.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 30, 2, 30, 10, TimeSpan.Zero));
                return More("POL-1");
            },
            () => world.Counted(7));

        await world.DeliverAsync(world.First);
        await world.Nightly.ShouldRunAsync();
        await world.DeliverAsync(world.First with { Page = 2 });

        world.Ended.Should().Be((Completed, null));
        world.Sent.Should().ContainSingle(s => s.Job.JobType == OnboardingBaselineCatchUp.JobTypeName);
    }

    [Fact]
    public async Task ACallWhoseProcessStopped_CountsForTheNextMessage()
    {
        var world = BeforeTheNightly();
        using var stopping = new CancellationTokenSource();
        world.Answer(
            Late(world, () =>
            {
                stopping.Cancel();
                throw new OperationCanceledException(stopping.Token);
            }),
            () => world.Counted(7));
        (await world.DeliverAsync(world.First, ct: stopping.Token)).Status.Should().Be(JobStatus.Failed);
        (world.Nightly.Runs, (await world.ProgressAsync()).CallSince).Should().Be((0, new DateTime(2026, 12, 30, 1, 50, 0, DateTimeKind.Utc)));

        await world.DeliverAsync(world.First, delivery: 2);

        await world.Nightly.ShouldRunAsync();
        world.Nightly.Runs.Should().Be(1);
        world.Ended.Should().Be((Completed, null));
    }

    [Theory]
    [InlineData("no start time in the call")]
    [InlineData("another evaluation had the lease")]
    [InlineData("switched off")]
    public async Task WithoutASkippedNightlyRun_NoneIsStarted(string what)
    {
        var world = BeforeTheNightly();
        if (what == "switched off") await world.Jobs.SetEnabledAsync(SignalReevaluationJob.JobIdConstant, false, default);
        world.Answer(
            what == "no start time in the call" ? () => world.Counted(7)
            : Late(world, () => what == "switched off" ? world.Counted(7) : Busy()),
            () => world.Counted(7));

        await world.RunPassAsync();

        world.Nightly.Runs.Should().Be(0);
        world.Ended.Should().Be((Completed, null));
        world.CatchUpLog.Entries.Should().HaveCount(what == "switched off" ? 1 : 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANightlyRunThatCannotStartNow_IsTriedAgain_AndDoesNotHoldThePass(bool unavailable)
    {
        var world = BeforeTheNightly();
        world.Answer(Late(world, () =>
        {
            (world.Lease.IsHeld, world.Lease.IsUnavailable) = (!unavailable, unavailable);
            return world.Counted(7);
        }));
        await world.DeliverAsync(world.First);
        world.Ended.Should().Be((Completed, null));
        await world.DeliverNextAsync();
        world.Nightly.Runs.Should().Be(0);

        (world.Lease.IsHeld, world.Lease.IsUnavailable) = (false, false);
        await world.DeliverNextAsync();

        await world.Nightly.ShouldRunAsync();
        world.Nightly.Runs.Should().Be(1);
        world.Sent.Select(s => s.Job.IdempotencyKey).Distinct().Should().ContainSingle();
    }

    /// <summary>The run is started and the message that would read its result is not sent. The start stands, and no delivery repeats it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStartWhoseResultMessageIsNotSent_IsNotRepeated(bool byMessage)
    {
        var world = BeforeTheNightly();
        world.Answer(Late(world, () =>
        {
            world.Lease.IsHeld = byMessage;
            return More("POL-1");
        }));
        var fails = !byMessage;
        world.BeforeSend = _ =>
        {
            if (fails) throw new TimeoutException("the queue is not reached");
        };
        await world.DeliverAsync(world.First);
        if (byMessage)
        {
            var catchUp = world.Queue.Single(m => m.Job.JobType == OnboardingBaselineCatchUp.JobTypeName).Job;
            (world.Lease.IsHeld, fails) = (false, true);
            (await world.CatchUp.ProcessAsync(catchUp, default)).Status.Should().Be(JobStatus.Completed);
            (await world.CatchUp.ProcessAsync(catchUp, default)).Status.Should().Be(JobStatus.Completed);
        }
        else
        {
            for (var delivery = 2; delivery <= 5; delivery++) (await world.DeliverAsync(world.First, delivery)).Status.Should().Be(JobStatus.Failed);
        }

        await world.Nightly.ShouldRunAsync();
        world.CatchUpLog.Entries.Count(e => e.Message.Contains("makes up for it")).Should().Be(1);
        world.CatchUpLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.Contains("will not be read"));
        (await world.ProgressAsync()).CaughtUpTo.Should().Be(new DateTime(2026, 12, 30, 2, 30, 0, DateTimeKind.Utc));
    }

    /// <summary>While a skipped run waits for the lease, each page leaves it free for longer than the message of that run waits.</summary>
    [Fact]
    public async Task WhileANightlyRunWaits_TheNextPageLeavesItTime()
    {
        var world = BeforeTheNightly();
        SignalBaselineResult HeldAfter(string cursor)
        {
            world.Lease.IsHeld = true;
            return More(cursor);
        }

        world.Answer(Late(world, () => HeldAfter("POL-1")), () => HeldAfter("POL-2"), () => More("POL-3"), () => Through(), () => world.Counted(7));
        await world.DeliverAsync(world.First);
        var progress = await world.ProgressAsync();
        (progress.CaughtUpTo, progress.CatchUpWaitsFor).Should().Be((null, new DateTime(2026, 12, 30, 2, 30, 0, DateTimeKind.Utc)), "no run was started");
        world.PagesSent.Last().Should().Be((world.First with { Page = 2, Cursor = "POL-1" }, world.Now + (2 * FiveMinutes)));

        await world.DeliverNextAsync(); // the lease is still taken
        world.Lease.IsHeld = false;
        world.Queue.RemoveAll(m => m.Job.JobType == OnboardingBaselineCatchUp.JobTypeName);
        world.Sent.Clear();
        await world.DeliverNextAsync();
        world.Sent.Should().ContainSingle("one message waits for the skipped start already");
        world.PagesSent.Single().Should().Be((world.First with { Page = 3, Cursor = "POL-2" }, world.Now + (2 * FiveMinutes)));

        world.Lease.IsHeld = false;
        await world.CatchUp.ProcessAsync(new JobContract
        {
            JobType = OnboardingBaselineCatchUp.JobTypeName,
            Payload = JsonSerializer.SerializeToDocument(new OnboardingBaselineCatchUpPayload(world.Run, Batch, progress.CatchUpWaitsFor!.Value, world.Now, null)),
        }, default);
        await world.Nightly.ShouldRunAsync();
        progress = await world.ProgressAsync();
        (progress.CaughtUpTo, progress.CatchUpWaitsFor).Should().Be((new DateTime(2026, 12, 30, 2, 30, 0, DateTimeKind.Utc), null));
        await world.DrainAsync();

        world.PagesSent.Should().Contain(p => p.Page.Page == 4 && p.At == null, "nothing waits any more");
        world.Ended.Should().Be((Completed, null));
        world.Nightly.Runs.Should().Be(1);
    }

    [Fact]
    public async Task ANightlyRunThatCannotStartForTwelveHours_IsGivenUp_WithAnError()
    {
        var world = BeforeTheNightly();
        world.Answer(Late(world, () =>
        {
            world.Lease.IsHeld = true;
            return world.Counted(7);
        }));

        await world.DeliverAsync(world.First);
        await world.DrainAsync();

        world.Nightly.Runs.Should().Be(0);
        world.Now.Should().Be(new DateTime(2026, 12, 30, 14, 50, 0, DateTimeKind.Utc));
        world.CatchUpLog.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Error);
    }

    [Theory]
    [InlineData("succeeded", LogLevel.Information)]
    [InlineData("failed", LogLevel.Error)]
    [InlineData("running", null)]
    [InlineData("unknown", LogLevel.Warning)]
    public async Task TheResultOfTheStartedRun_IsReadLater(string result, LogLevel? level)
    {
        var world = new BaselinePassWorld();
        var started = result == "unknown" ? Guid.NewGuid()
            : await world.Jobs.RecordRunStartAsync(SignalReevaluationJob.JobIdConstant, Spaarke.Scheduling.JobRunTrigger.ManualAdmin, "c", null, default);
        if (result is "succeeded" or "failed")
        {
            await world.Jobs.RecordRunCompleteAsync(started, new Spaarke.Scheduling.JobRunResult(result == "succeeded", null, 0, TimeSpan.Zero), default);
        }

        var outcome = await world.CatchUp.ProcessAsync(new JobContract
        {
            JobType = OnboardingBaselineCatchUp.JobTypeName,
            Payload = JsonSerializer.SerializeToDocument(new OnboardingBaselineCatchUpPayload(world.Run, Batch, Noon.AddHours(-9), Noon, started)),
        }, default);

        outcome.Status.Should().Be(JobStatus.Completed);
        world.CatchUpLog.Entries.Select(e => (LogLevel?)e.Level).Should().Equal(level is null ? [] : [level]);
        world.Queue.Should().HaveCount(result == "running" ? 1 : 0);
        world.Nightly.Runs.Should().Be(0);
    }

    [Fact]
    public async Task ACatchUpMessageThatCannotBeRead_IsPoisoned()
    {
        var world = new BaselinePassWorld();

        (await world.CatchUp.ProcessAsync(new JobContract { JobType = OnboardingBaselineCatchUp.JobTypeName, Payload = JsonDocument.Parse("{}") }, default))
            .Status.Should().Be(JobStatus.Poisoned);
    }

    // ── What is logged and sent ───────────────────────────────────────────────────────────────────────

    /// <summary>A person ends the run just before the handler would: the log does not say that the handler did.</summary>
    [Fact]
    public async Task AnEndThatSomebodyElseMade_IsNotLoggedAsOnesOwn()
    {
        var world = new BaselinePassWorld().Answer(() => Refused(SignalBaseline.CodeNotResolved));
        var isEnded = false;
        world.Data.After = (call, table) =>
        {
            if (isEnded || (call, table) != ("update", StageStartWorld.Runs) || !world.ProgressAsync().GetAwaiter().GetResult().Calls.Any(c => c.IsNoted)) return;
            isEnded = true;
            world.Runs.EndBaselineAsync(world.Run, Batch, ImportBatchStageRuns.BaselineNoProgressCode, change: null, default).GetAwaiter().GetResult();
        };

        (await world.DeliverAsync(world.First)).Status.Should().Be(JobStatus.Completed);

        world.Ended.Should().Be((Failed, "ONBOARDING_BASELINE_NO_PROGRESS"));
        world.PassLog.Entries.Should().NotContain(e => e.Message.Contains("ended at page"));
    }

    /// <summary>The exceptions of the code itself are in it: a refused file and a run that was not written. A fault of a service is logged as it is,
    /// as every handler does (<see cref="SignalEvaluationTriggerHandler"/>).</summary>
    [Fact]
    public async Task NoLogLine_NoMessageAndNoProgress_HoldsAValueOfARecord()
    {
        var world = BeforeTheNightly();
        var item = new SignalBaselineItem("POL-1", "sprk_event", Guid.NewGuid());
        world.Answer(
            () => throw new SignalBaselineTestFault(), Late(world, () => More("POL-1")), () => Through(),
            () =>
            {
                world.Files.OwnerAnswer = new(RecordOwnerOutcome.Refused, null, RecordOwnerRefusal.ParentUnresolved, RecordValue);
                return world.Counted(7) with { PastDue = [item], LiveButBaselined = [item] };
            },
            () =>
            {
                world.Files.OwnerAnswer = RecordOwnerResolution.Owned(StoredFileRig.TeamId);
                return world.Counted(7) with { PastDue = [item], LiveButBaselined = [item] };
            });
        var touched = false;
        world.Data.Before = (call, table) =>
        {
            if (touched || (call, table) != ("update", StageStartWorld.Runs)) return;
            touched = true;
            world.Data.Change(StageStartWorld.Runs, world.Run, ("sprk_name", RecordValue));
        };
        (await world.DeliverAsync(world.First)).Status.Should().Be(JobStatus.Failed);

        await world.RunPassAsync();

        world.Ended.Should().Be((Completed, null));
        var lines = world.PassLog.Entries.Concat(world.CatchUpLog.Entries).ToList();
        lines.Should().NotBeEmpty();
        string[] texts =
        [
            .. lines.Select(e => e.Message), .. lines.Select(e => e.Exception?.ToString() ?? string.Empty),
            .. lines.SelectMany(e => e.Fields.Values).Select(v => v?.ToString() ?? string.Empty),
            .. world.Sent.Select(s => s.Job.Payload!.RootElement.GetRawText()),
            world.Data.Row(StageStartWorld.Runs, world.Run).GetAttributeValue<string>("sprk_result"),
        ];
        lines.Select(e => e.Exception?.Message).Should().Contain(m => m != null && m.Contains("was not written")).And.Contain(m => m != null && m.Contains("was refused"));
        texts.Should().NotContain(text => text.Contains(RecordValue) || text.Contains(item.Id.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    private sealed class SignalBaselineTestFault() : Exception("made up");
}
