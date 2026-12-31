// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `regression`
//   - Issues:   #4300 (two callers at the same moment were both granted the processing lock: the take was a read, then a write) and #984
//               (a Redis fault answered "granted", so both ran).
//   - Doubles:  the Redis connection only (LockRedis: the commands the production store sends, each atomic, with real interleaving between
//               commands). IdempotencyService and RedisProcessingLockStore run unchanged. No Mock<HttpMessageHandler>, no DI assertion.

using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using StackExchange.Redis;
using Xunit;

namespace Sprk.Bff.Api.Tests.Regression;

public class Issue4300_AtomicProcessingLockTests
{
    private const string Event = "job-key";
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero));
    private readonly LockRedis _redis;

    public Issue4300_AtomicProcessingLockTests() => _redis = new LockRedis(_time);

    // ── Two callers at the same moment ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TwoInstancesTakingAtTheSameMoment_ExactlyOneGetsTheLock()
    {
        MeetAt(LockRedis.Take, callers: 2);

        var answers = await Together(
            () => _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "a", Ten),
            () => _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "b", Ten));

        answers.Should().BeEquivalentTo([true, false]);
        _redis.LockOf(Event).Should().StartWith(answers[0] ? "a|" : "b|");
    }

    [Fact]
    public async Task TwoRedeliveriesTakingOverTheSameStaleLock_ExactlyOneGetsIt()
    {
        (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "job", Ten)).Should().BeTrue();
        _time.Advance(TimeSpan.FromMinutes(1));
        MeetAt(LockRedis.Replace, callers: 2); // both have read the stale value

        var answers = await Together(
            () => _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "job", Ten),
            () => _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "job", Ten));

        answers.Should().BeEquivalentTo([true, false], "a takeover replaces exactly the value it read");
    }

    [Fact]
    public async Task ARenewalAndAnotherOwnersTakeAtTheSameMoment_LeaveOneHolder_AndOnlyItIsToldItHoldsTheLock()
    {
        var a = _redis.NewInstance();
        (await a.TryAcquireProcessingLockAsync(Event, "a", Ten)).Should().BeTrue();
        BeforeTheFirst(LockRedis.Replace, async () =>
        {
            // The renewal has read its own live lock. It expires now, and another instance takes it.
            _time.Advance(Ten);
            (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "b", Ten)).Should().BeTrue();
        });

        (await a.RenewProcessingLockAsync(Event, "a", Ten)).Should().BeFalse("the lock is b's now");

        _redis.LockOf(Event).Should().StartWith("b|");
    }

    [Fact]
    public async Task TwoRenewalsOfTheSameHolderAtTheSameMoment_BothSayTheLockIsHeld()
    {
        // A heartbeat beside a checkpoint: losing the compare to one's own renewal is not losing the lock.
        var locks = _redis.NewInstance();
        (await locks.TryAcquireProcessingLockAsync(Event, "a", Ten)).Should().BeTrue();
        MeetAt(LockRedis.Replace, callers: 2);

        (await Together(
            () => locks.RenewProcessingLockAsync(Event, "a", Ten),
            () => locks.RenewProcessingLockAsync(Event, "a", Ten))).Should().Equal(true, true);
    }

    [Fact]
    public async Task ReleasesAtTheSameMomentAsAnotherOwnersTake_LeaveTheNewHolderItsLock()
    {
        var a = _redis.NewInstance();
        (await a.TryAcquireProcessingLockAsync(Event, "a", Ten)).Should().BeTrue();
        BeforeTheFirst(LockRedis.Remove, async () =>
        {
            _time.Advance(Ten);
            (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "b", Ten)).Should().BeTrue();
        });

        await a.ReleaseProcessingLockAsync(Event, "a");

        _redis.LockOf(Event).Should().StartWith("b|", "a release removes exactly the value it read");
    }

    [Fact]
    public async Task AReleaseAtTheSameMomentAsARenewalOfTheSameHolder_StillReleases()
    {
        var locks = _redis.NewInstance();
        (await locks.TryAcquireProcessingLockAsync(Event, "a", Ten)).Should().BeTrue();
        BeforeTheFirst(LockRedis.Remove, async () => (await locks.RenewProcessingLockAsync(Event, "a", Ten)).Should().BeTrue());

        await locks.ReleaseProcessingLockAsync(Event, "a");

        _redis.LockOf(Event).Should().BeNull();
    }

    // ── The takeover rule ─────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("job", 59, false)]  // a duplicate send of the same job, while the first copy still runs
    [InlineData("job", 60, true)]   // a redelivery after a crash
    [InlineData("other", 60, false)]
    public async Task AHeldLock_IsTakenOverOnlyByItsOwnOwner_AfterAMinute(string owner, int secondsLater, bool taken)
    {
        (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "job", Ten)).Should().BeTrue();
        _time.Advance(TimeSpan.FromSeconds(secondsLater));

        (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, owner, Ten)).Should().Be(taken);
    }

    [Fact]
    public async Task ALockThatExpiresBetweenTheRefusalAndTheRead_IsTaken()
    {
        (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "a", Ten)).Should().BeTrue();
        BeforeTheFirst(LockRedis.Read, () =>
        {
            _time.Advance(Ten);
            return Task.CompletedTask;
        });

        (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "b", Ten)).Should().BeTrue();
    }

    // ── The store gives no answer ─────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> Outages => new() { "time-out", "refused command", "connection lost", "cancelled by the client", "not connected" };

    [Theory]
    [MemberData(nameof(Outages))]
    public async Task ATakeWithoutAnAnswer_IsTheTypedException_NeverAGrant_AndNeverACancellation(string outage)
    {
        switch (outage)
        {
            case "refused command": _redis.Fault = () => new RedisCommandException("no connection is available"); break;
            case "connection lost": _redis.Fault = () => new RedisConnectionException(ConnectionFailureType.SocketFailure, "lost"); break;
            case "cancelled by the client": _redis.Fault = () => new TaskCanceledException("closed"); break;
        }

        (_redis.Down, _redis.Connected) = (true, outage != "not connected");
        var locks = _redis.NewInstance();

        var take = () => locks.TryAcquireProcessingLockAsync(Event, "a", Ten);

        (await take.Should().ThrowExactlyAsync<ProcessingLockUnavailableException>()).Which.Should().NotBeAssignableTo<OperationCanceledException>();
        (await locks.RenewProcessingLockAsync(Event, "a", Ten)).Should().BeFalse();
        (await locks.IsProcessingLockHeldAsync(Event)).Should().BeNull();
        await locks.ReleaseProcessingLockAsync(Event, "a"); // never throws
    }

    [Fact]
    public async Task ATakeThatLandedWithoutAnAnswer_IsTakenBack_SoARedeliveryWithinTheMinuteGetsTheLock()
    {
        _redis.LoseAnswerOf = LockRedis.Take;
        var first = () => _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "job", Ten);
        await first.Should().ThrowAsync<ProcessingLockUnavailableException>();
        _redis.LockOf(Event).Should().BeNull("the call removed exactly the value it wrote");

        _time.Advance(TimeSpan.FromSeconds(5));
        (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "job", Ten)).Should().BeTrue();
    }

    [Fact]
    public async Task ATakeoverThatLandedWithoutAnAnswer_IsTakenBackToo()
    {
        (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "job", Ten)).Should().BeTrue();
        _time.Advance(TimeSpan.FromMinutes(1));
        _redis.LoseAnswerOf = LockRedis.Replace;

        var takeover = () => _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "job", Ten);

        await takeover.Should().ThrowAsync<ProcessingLockUnavailableException>();
        _redis.LockOf(Event).Should().BeNull();
    }

    [Fact]
    public async Task ATakeThatLanded_AndCouldNotBeTakenBack_IsTakenOverAfterAMinute()
    {
        (_redis.LoseAnswerOf, _redis.Refuse) = (LockRedis.Take, LockRedis.Remove);
        var first = () => _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "job", Ten);
        await first.Should().ThrowAsync<ProcessingLockUnavailableException>("the clean-up's own fault is not the answer");
        _redis.Sent(LockRedis.Remove).Should().Be(1, "one try");
        _redis.Refuse = null;

        (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "job", Ten)).Should().BeFalse("the retry within the minute is refused, never told the work is done");
        _time.Advance(TimeSpan.FromMinutes(1));
        (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "job", Ten)).Should().BeTrue();
    }

    [Fact]
    public async Task TheCleanUpAfterAFault_NeverRemovesAnotherCallersLock()
    {
        (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "a", Ten)).Should().BeTrue();
        _redis.Refuse = LockRedis.Take;

        var second = () => _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "a", Ten); // the same owner: the token tells them apart

        await second.Should().ThrowAsync<ProcessingLockUnavailableException>();
        _redis.LockOf(Event).Should().NotBeNull();
    }

    [Fact]
    public async Task ACleanUpThatHangs_DelaysTheAnswerOnlyBriefly()
    {
        _redis.LoseAnswerOf = LockRedis.Take;
        _redis.BeforeCommand = command => command == LockRedis.Remove ? Task.Delay(Timeout.Infinite) : Task.CompletedTask;

        var take = () => _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "a", Ten).WaitAsync(IdempotencyService.FaultedTakeCleanupTimeout * 5);

        await take.Should().ThrowAsync<ProcessingLockUnavailableException>();
    }

    [Fact]
    public async Task ARefusedTakeWhoseHolderCannotBeRead_IsHeld_NotUnavailable()
    {
        // A caller that goes on without the lock on the exception must not run beside a holder the store just named.
        (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "a", Ten)).Should().BeTrue();
        _redis.Refuse = LockRedis.Read;

        (await _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "b", Ten)).Should().BeFalse();
    }

    [Fact]
    public async Task TheCallersOwnCancellation_StaysACancellation_AndTakesNothing()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var take = () => _redis.NewInstance().TryAcquireProcessingLockAsync(Event, "a", Ten, cancelled.Token);

        await take.Should().ThrowAsync<OperationCanceledException>();
        _redis.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task ARelease_IgnoresCancellation()
    {
        var locks = _redis.NewInstance();
        (await locks.TryAcquireProcessingLockAsync(Event, "a", Ten)).Should().BeTrue();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await locks.ReleaseProcessingLockAsync(Event, "a", cancelled.Token);

        _redis.LockOf(Event).Should().BeNull();
    }

    [Fact]
    public async Task TheProcessedMarker_StaysFailOpen()
    {
        var cache = new Mock<IDistributedCache>();
        cache.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());

        (await _redis.NewInstance(cache.Object).IsEventProcessedAsync(Event)).Should().BeFalse();
    }

    // ── Redis switched off ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheInProcessStore_GrantsOneOfManyCallers_AndExpires()
    {
        IProcessingLockStore store = new InProcessProcessingLockStore(_time);

        var answers = await Task.WhenAll(Enumerable.Range(0, 32).Select(i => Task.Run(() => store.TakeAsync("k", $"v{i}", Ten))));

        answers.Count(a => a).Should().Be(1);
        var value = (await store.ReadAsync("k"))!;
        (await store.ReplaceAsync("k", "someone else's", "x", Ten)).Should().BeFalse();
        (await store.RemoveAsync("k", "someone else's")).Should().BeFalse();
        (await store.ReplaceAsync("k", value, "renewed", Ten)).Should().BeTrue();
        _time.Advance(Ten);
        (await store.ReadAsync("k")).Should().BeNull();
        (await store.ReplaceAsync("k", "renewed", "x", Ten)).Should().BeFalse("an expired lock is nobody's");
        (await store.TakeAsync("k", "next", Ten)).Should().BeTrue();
        (await store.RemoveAsync("k", "next")).Should().BeTrue();
    }

    // ── Interleaving ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Holds every caller before its first <paramref name="command"/> until <paramref name="callers"/> of them are there.</summary>
    private void MeetAt(string command, int callers)
    {
        var arrived = 0;
        var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _redis.BeforeCommand = async c =>
        {
            if (c != command) return;
            if (Interlocked.Increment(ref arrived) == callers) all.TrySetResult();
            await all.Task.WaitAsync(TimeSpan.FromSeconds(30));
        };
    }

    /// <summary>Runs <paramref name="then"/> just before the first <paramref name="command"/> is carried out; its own commands pass.</summary>
    private void BeforeTheFirst(string command, Func<Task> then) =>
        _redis.BeforeCommand = c =>
        {
            if (c != command) return Task.CompletedTask;
            _redis.BeforeCommand = null;
            return then();
        };

    private static Task<bool[]> Together(params Func<Task<bool>>[] callers) => Task.WhenAll(callers.Select(c => Task.Run(c)));
}
