// REGRESSION — GitHub #3231: the idempotency in-flight lock was get-then-set. McpIdempotency.TryLockAsync (the MCP tools' retry key)
// and IdempotencyFilter.TryAcquireLockAsync (X-Idempotency-Key routes) read the lock key and then wrote it, so two requests with one
// key that arrived within one round trip both saw "no lock" and both ran the write (two sprk_analysis rows; a handler run twice).
// Fixed by ITenantCache.TrySetIfAbsentAsync (atomic), used by both. Also covers McpIdempotency's fail-closed mode (D-040-1): a cache
// fault before the write refuses the call and nothing runs; the default stays fail-open.
// Review of #3231 (lock ownership): the lock held the constant "locked" and was released by an unconditional delete, so a call whose
// lock had expired, or a fail-open call that never took it, deleted the current holder's lock. Fixed with a per-call token and
// ITenantCache.RemoveIfValueAsync (compare-and-delete), released only by the call that took the lock.
// Adversarial review of task 040: (a) a fail-closed call wrote its retry entry only after the write, so a process that died (or a remember
// that faulted) between the write and the remember lost the key and the retry wrote again: now a PENDING entry is stored before the run;
// (b) a lock whose set committed but whose reply was lost held the key until it expired: now removed by compare-and-delete of the call's
// own token; (c) IdempotencyFilter took the lock without reading the response cache again, so a request that read "nothing cached" before
// another ran and released ran the handler a second time: now it re-reads once it holds the lock.
// GitHub #3535: (b) was fixed in McpIdempotency only. IdempotencyFilter still left a lock whose take committed but whose reply was lost,
// so retries were refused 409 until it expired: now the filter, too, removes it by compare-and-delete of its own token.
//
// WHAT RUNS: the production McpIdempotency, IdempotencyFilter and TenantCache over a real MemoryDistributedCache (the in-memory mode
// Development and Testing use). The only stand-in is a gate at the IDistributedCache boundary: it answers a lock-key read with what
// the store held WHEN THE READ WAS MADE, but only once the test opens the gate, so two reads made before either write are reproduced
// exactly (the race window). A TaskCompletionSource drives the overlap; no delays or clocks.

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Protocol;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Cache;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3231_IdempotencyLockAtomicityTests
{
    private const string TenantId = "tenant-3231";
    private const string Oid = "3231aaaa-0000-4000-8000-000000000001";

    private static readonly McpIdempotencyScope Scope = new("issue3231_tool", "issue3231-retry", "issue3231-lock");

    // ---- McpIdempotency.RunOnceAsync ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task RunOnce_TwoOverlappingCallsWithOneKey_BothReadTheLockBeforeEitherWrites_RunTheWriteOnce()
    {
        var gate = new LockReadGate(NewMemoryCache(), key => key.Contains($":{Scope.LockResource}:", StringComparison.Ordinal));
        var cache = NewTenantCache(gate);
        var write = new GatedWrite();

        var first = RunOnceAsync(cache, "same-key", write);
        await gate.FirstArrival;
        var second = RunOnceAsync(cache, "same-key", write);
        gate.Open();
        await write.FirstStarted;
        write.Release();
        var results = await Task.WhenAll(first, second);

        write.Runs.Should().Be(1, "of two calls racing for one key, exactly one may take the lock");
        results.Count(r => r.IsError != true).Should().Be(1);
        results.Where(r => r.IsError == true).Should().ContainSingle()
            .Which.Should().Match<CallToolResult>(r => ReasonCode(r) == McpIdempotency.KeyInProgressReasonCode);
    }

    [Fact]
    public async Task RunOnce_TwoOverlappingCallsWithDifferentKeys_BothRun()
    {
        var cache = NewTenantCache(NewMemoryCache());
        var write = new GatedWrite();

        var first = RunOnceAsync(cache, "key-one", write);
        var second = RunOnceAsync(cache, "key-two", write);
        await write.BothStarted;
        write.Release();
        var results = await Task.WhenAll(first, second);

        write.Runs.Should().Be(2, "two keys are two writes; neither holds the other's lock");
        results.Should().OnlyContain(r => r.IsError != true);
    }

    [Fact]
    public async Task RunOnce_FailClosed_CacheDown_RefusesWith503Unavailable_AndRunsNothing()
    {
        var cache = NewTenantCache(new ThrowingDistributedCache());
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write, failClosed: true);

        write.Runs.Should().Be(0, "a fault before the write refuses the call: nothing is sent");
        result.IsError.Should().BeTrue();
        ReasonCode(result).Should().Be(McpIdempotency.UnavailableReasonCode);
        result.StructuredContent!.Value.GetProperty("status").GetInt32().Should().Be(503);
        ((TextContentBlock)result.Content.Single()).Text.Should().Contain("Try again with the same");
    }

    [Fact]
    public async Task RunOnce_FailClosed_OnlyTheLockFaults_RefusesWith503Unavailable_AndRunsNothing()
    {
        var cache = new FaultingTenantCache(NewTenantCache(NewMemoryCache())) { FailReservation = true };
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write, failClosed: true);

        write.Runs.Should().Be(0);
        ReasonCode(result).Should().Be(McpIdempotency.UnavailableReasonCode);
    }

    [Fact]
    public async Task RunOnce_FailClosed_RememberFaultsAfterTheWrite_ReturnsTheWritesResult_AndALaterCallDoesNotRunAgain()
    {
        // The pending entry is stored (the first set); the remember that should replace it faults (every later set).
        var cache = new FaultingTenantCache(NewTenantCache(NewMemoryCache())) { FailSetsAfterTheFirst = true };
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write, failClosed: true);
        var later = await RunOnceAsync(cache, "k", write, failClosed: true);

        result.IsError.Should().NotBe(true, "the write happened; a failed remember cannot un-run it");
        TextOf(result).Should().Be("written");
        write.Runs.Should().Be(1, "the pending entry outlived the failed remember, so the retry never writes a second time");
        TextOf(later).Should().Be(ReplayedPendingText, "the retry answers 'may have written' from the pending entry");
    }

    // ---- McpIdempotency: the pending entry (fail closed) ---------------------------------------------------------------------------
    // The retry entry was written only after the run returned, so "one write per key" rested on the lock outliving every step after the
    // write, and a process that died between the write and the remember lost the key: the retry wrote again. Now a fail-closed call
    // stores a PENDING entry before it runs.

    [Fact]
    public async Task RunOnce_FailClosed_ThePendingEntryIsStoredBeforeTheRun_AndReplacedByTheRunsEntry()
    {
        var cache = NewTenantCache(NewMemoryCache());
        var write = new GatedWrite();

        var call = RunOnceAsync(cache, "k", write, failClosed: true);
        await write.FirstStarted;
        var whileRunning = await StoredAsync(cache, "k");
        write.Release();
        await call;

        whileRunning.Should().Be(new RetryEntry(FingerprintFor("k"), 0, IsPending: true), "the key is held in the store before the write runs");
        (await StoredAsync(cache, "k")).Should().Be(new RetryEntry(FingerprintFor("k"), 1), "the run's own entry replaces the pending one");
    }

    [Fact]
    public async Task RunOnce_FailOpen_StoresNoPendingEntry()
    {
        var cache = NewTenantCache(NewMemoryCache());
        var write = new GatedWrite();

        var call = RunOnceAsync(cache, "k", write);
        await write.FirstStarted;
        var whileRunning = await StoredAsync(cache, "k");
        write.Release();
        await call;

        whileRunning.Should().BeNull("fail-open callers keep today's behaviour: only a finished write is stored");
        (await StoredAsync(cache, "k")).Should().Be(new RetryEntry(FingerprintFor("k"), 1));
    }

    [Fact]
    public async Task RunOnce_FailClosed_PendingEntryWriteFails_Refuses503_AndRunsNothing()
    {
        var cache = new FaultingTenantCache(NewTenantCache(NewMemoryCache())) { FailSet = true };
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write, failClosed: true);

        write.Runs.Should().Be(0, "without the pending entry the key could not outlive the call, so nothing runs");
        ReasonCode(result).Should().Be(McpIdempotency.UnavailableReasonCode);
        result.StructuredContent!.Value.GetProperty("status").GetInt32().Should().Be(503);
        (await LockHeldAsync(cache, Scope.LockResource, McpIdempotency.RetryIdOf(Caller(), "k"))).Should().BeNull("the refused call released its lock");
    }

    [Fact]
    public async Task RunOnce_FailClosed_PendingEntryWithTheLockHeld_IsInProgress409_AndRunsNothing()
    {
        var cache = NewTenantCache(NewMemoryCache());
        await SeedAsync(cache, "k", new RetryEntry(FingerprintFor("k"), 0, IsPending: true));
        await cache.SetAsync(TenantId, Scope.LockResource, McpIdempotency.RetryIdOf(Caller(), "k"), 1, "the-writers-token");
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write, failClosed: true);

        write.Runs.Should().Be(0);
        ReasonCode(result).Should().Be(McpIdempotency.KeyInProgressReasonCode, "its writer still holds the lock: it may still be running");
        (await LockHeldAsync(cache, Scope.LockResource, McpIdempotency.RetryIdOf(Caller(), "k"))).Should().Be("the-writers-token");
    }

    [Fact]
    public async Task RunOnce_FailClosed_PendingEntryWithTheLockGone_TheProcessDied_ReplaysMayHaveWritten_AndRunsNothing()
    {
        // A process that stored its pending entry, wrote, and died before the remember: the lock has gone, the pending entry stays.
        var cache = NewTenantCache(NewMemoryCache());
        await SeedAsync(cache, "k", new RetryEntry(FingerprintFor("k"), 0, IsPending: true));
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write, failClosed: true);

        write.Runs.Should().Be(0, "the dead writer may have written: never a new run");
        TextOf(result).Should().Be(ReplayedPendingText);
        (await StoredAsync(cache, "k"))!.IsPending.Should().BeTrue("the replay keeps the pending entry");
        (await LockHeldAsync(cache, Scope.LockResource, McpIdempotency.RetryIdOf(Caller(), "k"))).Should().BeNull("the replaying call released its lock");
    }

    [Fact]
    public async Task RunOnce_FailClosed_TheWritersLockLapsesWhileItRuns_ALaterCallReplaysThePendingEntry_AndNeverRunsAgain()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        var cache = NewTenantCache(NewMemoryCache(time));
        var slow = new GatedWrite();
        var write = GatedWrite.Open();

        var first = RunOnceAsync(cache, "k", slow, failClosed: true);
        await slow.FirstStarted;
        time.Advance(McpIdempotency.LockDuration + TimeSpan.FromSeconds(1));
        var second = await RunOnceAsync(cache, "k", write, failClosed: true);
        slow.Release();
        await first;

        write.Runs.Should().Be(0, "the first call's lock expired, but its pending entry still holds the key");
        TextOf(second).Should().Be(ReplayedPendingText);
        (await StoredAsync(cache, "k")).Should().Be(new RetryEntry(FingerprintFor("k"), 1), "the first call's own entry lands when it finishes");
    }

    [Fact]
    public async Task RunOnce_FailClosed_PendingEntryWithAnotherFingerprint_IsKeyReused409()
    {
        var cache = NewTenantCache(NewMemoryCache());
        await SeedAsync(cache, "k", new RetryEntry(McpIdempotency.FingerprintOf("k", "another payload"), 0, IsPending: true));
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write, failClosed: true);

        write.Runs.Should().Be(0);
        ReasonCode(result).Should().Be(McpIdempotency.KeyReusedReasonCode);
    }

    [Fact]
    public async Task RunOnce_FailClosed_RunReturnsNoEntry_RemovesThePendingEntry_AndTheSameKeyRunsAgain()
    {
        var cache = NewTenantCache(NewMemoryCache());
        var write = GatedWrite.Open();

        var refused = await RunOnceAsync(cache, "k", write, failClosed: true, writes: false);
        var storedAfterRefusal = await StoredAsync(cache, "k");
        var retried = await RunOnceAsync(cache, "k", write, failClosed: true);

        TextOf(refused).Should().Be("refused");
        storedAfterRefusal.Should().BeNull("a definite 'did not write' keeps nothing: the pending entry is removed");
        TextOf(retried).Should().Be("written");
        write.Runs.Should().Be(2);
    }

    // ---- McpIdempotency: a lock whose set committed but whose reply was lost (#3231 review) ---------------------------------------

    [Fact]
    public async Task RunOnce_FailClosed_LockCommittedButItsReplyWasLost_IsRefused_AndRemovesItsOwnLock_SoTheRetryRuns()
    {
        var inner = NewTenantCache(NewMemoryCache());
        var lossy = new FaultingTenantCache(inner) { CommitThenFailReservation = true };
        var write = GatedWrite.Open();

        var refused = await RunOnceAsync(lossy, "k", write, failClosed: true);
        var orphan = await LockHeldAsync(inner, Scope.LockResource, McpIdempotency.RetryIdOf(Caller(), "k"));
        var retried = await RunOnceAsync(inner, "k", write, failClosed: true);

        ReasonCode(refused).Should().Be(McpIdempotency.UnavailableReasonCode);
        orphan.Should().BeNull("the refused call removed the lock it may have taken (its own token only)");
        TextOf(retried).Should().Be("written", "the retry is not refused in progress by an orphaned lock");
        write.Runs.Should().Be(1);
    }

    [Fact]
    public async Task RunOnce_FailOpen_LockCommittedButItsReplyWasLost_RunsAndThenRemovesItsOwnLock()
    {
        var inner = NewTenantCache(NewMemoryCache());
        var lossy = new FaultingTenantCache(inner) { CommitThenFailReservation = true };
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(lossy, "k", write);

        TextOf(result).Should().Be("written", "fail open: a lock fault still runs the write");
        (await LockHeldAsync(inner, Scope.LockResource, McpIdempotency.RetryIdOf(Caller(), "k")))
            .Should().BeNull("the call removed the lock its lost reply had taken, so the key is not held until the lock expires");
    }

    [Fact]
    public async Task RunOnce_DefaultFailOpen_CacheDown_StillRunsTheWrite()
    {
        var cache = NewTenantCache(new ThrowingDistributedCache());
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write);

        write.Runs.Should().Be(1, "the default (every tool but spaarke_send_email) fails open");
        result.IsError.Should().NotBe(true);
    }

    [Fact]
    public async Task RunOnce_DefaultFailOpen_OnlyTheLockFaults_StillRunsTheWrite()
    {
        var cache = new FaultingTenantCache(NewTenantCache(NewMemoryCache())) { FailReservation = true };
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write);

        write.Runs.Should().Be(1);
        result.IsError.Should().NotBe(true);
    }

    // ---- McpIdempotency: only the holder releases the lock (#3231 review) ------------------------------------------------------------
    // The lock held the constant "locked" and was released with an unconditional delete, so a call whose lock had expired (it ran past
    // the lock duration) deleted the lock of the call that took the key after it, and a fail-open call that never took the lock deleted
    // the holder's. Either let a third call with the same key run too. Now the lock holds a per-call token and is released by
    // compare-and-delete, only by a call that took it.

    [Fact]
    public async Task RunOnce_RunOutlivesItsLock_ReleaseLeavesTheNextHoldersLockInPlace()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        var cache = NewTenantCache(NewMemoryCache(time));
        var slow = new GatedWrite();
        var next = new GatedWrite();

        var first = RunOnceAsync(cache, "same-key", slow);
        await slow.FirstStarted;
        time.Advance(McpIdempotency.LockDuration + TimeSpan.FromSeconds(1));
        var second = RunOnceAsync(cache, "same-key", next);
        await next.FirstStarted;
        var secondsLock = await LockHeldAsync(cache, Scope.LockResource, McpIdempotency.RetryIdOf(Caller(), "same-key"));

        slow.Release();
        await first;

        secondsLock.Should().NotBeNull("the second call took the key once the first call's lock expired");
        (await LockHeldAsync(cache, Scope.LockResource, McpIdempotency.RetryIdOf(Caller(), "same-key")))
            .Should().Be(secondsLock, "the first call's release must not delete the lock the second call holds now");

        next.Release();
        await second;
        (await LockHeldAsync(cache, Scope.LockResource, McpIdempotency.RetryIdOf(Caller(), "same-key")))
            .Should().BeNull("the holder releases its own lock");
    }

    [Fact]
    public async Task RunOnce_FailOpen_LockFaulted_ReleasesNothing_AndTheHoldersLockStays()
    {
        var inner = NewTenantCache(NewMemoryCache());
        var retryId = McpIdempotency.RetryIdOf(Caller(), "same-key");
        await inner.SetAsync(TenantId, Scope.LockResource, retryId, 1, "another-calls-token");
        var cache = new FaultingTenantCache(inner) { FailReservation = true };
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "same-key", write);

        write.Runs.Should().Be(1, "fail open: a lock fault still runs the write");
        result.IsError.Should().NotBe(true);
        // A call whose lock faulted tries one compare-and-delete of its OWN token (the reply may have been lost after the set
        // committed); it never matches another call's lock.
        cache.Releases.Should().Be(1);
        (await LockHeldAsync(inner, Scope.LockResource, retryId)).Should().Be("another-calls-token", "a call that never took the lock deletes no one's");
    }

    [Fact]
    public async Task RunOnce_LockDurationGiven_KeyStaysLockedForThatLong_SecondCallIsRefusedInProgress()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        var cache = NewTenantCache(NewMemoryCache(time));
        var slow = new GatedWrite();
        var write = GatedWrite.Open();

        var first = RunOnceAsync(cache, "same-key", slow, lockDuration: TimeSpan.FromMinutes(10));
        await slow.FirstStarted;
        time.Advance(TimeSpan.FromMinutes(5));
        var second = await RunOnceAsync(cache, "same-key", write);
        slow.Release();
        await first;

        write.Runs.Should().Be(0, "past the default two minutes, a fail-closed caller's longer lock still holds the key");
        ReasonCode(second).Should().Be(McpIdempotency.KeyInProgressReasonCode);
        ((TextContentBlock)second.Content.Single()).Text.Should().Contain("Try again shortly");
    }

    // ---- IdempotencyFilter ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task IdempotencyFilter_RequestOutlivesItsLock_ReleaseLeavesTheNextHoldersLockInPlace()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        var cache = NewTenantCache(NewMemoryCache(time));
        var filter = new IdempotencyFilter(cache, NullLogger<IdempotencyFilter>.Instance);
        var slow = new GatedWrite();
        var next = new GatedWrite();
        var lockId = $"{CallerResolution.ResolveObjectId(Caller().User)}:same-key";

        var first = filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), Handler(slow)).AsTask();
        await slow.FirstStarted;
        time.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));
        var second = filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), Handler(next)).AsTask();
        await next.FirstStarted;
        var secondsLock = await LockHeldAsync(cache, "idempotency-lock", lockId);

        slow.Release();
        await first;

        secondsLock.Should().NotBeNull();
        (await LockHeldAsync(cache, "idempotency-lock", lockId))
            .Should().Be(secondsLock, "the first request's release must not delete the lock the second request holds now");

        next.Release();
        await second;
        (await LockHeldAsync(cache, "idempotency-lock", lockId)).Should().BeNull("the holder releases its own lock");
    }

    [Fact]
    public async Task IdempotencyFilter_FailOpen_LockFaulted_RemovesOnlyItsOwnToken_AndTheHoldersLockStays()
    {
        var inner = NewTenantCache(NewMemoryCache());
        var lockId = $"{CallerResolution.ResolveObjectId(Caller().User)}:same-key";
        await inner.SetAsync(TenantId, "idempotency-lock", lockId, 1, "another-requests-token");
        var cache = new FaultingTenantCache(inner) { FailReservation = true };
        var filter = new IdempotencyFilter(cache, NullLogger<IdempotencyFilter>.Instance);
        var handler = GatedWrite.Open();

        await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), Handler(handler));

        handler.Runs.Should().Be(1, "fail open: a lock fault still runs the handler");
        // #3535: a request whose take faulted tries one compare-and-delete of its OWN token (the reply may have been lost after the
        // take committed); it never matches another request's lock.
        cache.Releases.Should().Be(1);
        (await LockHeldAsync(inner, "idempotency-lock", lockId))
            .Should().Be("another-requests-token", "a request that never took the lock deletes no one's");
    }

    // ---- IdempotencyFilter: a lock whose take committed but whose reply was lost (#3535) -------------------------------------------
    // The filter treated a faulted take as "no lock of its own" and never removed its token, so a take that committed in Redis though
    // its reply was lost held the key: every retry was refused 409 until the lock expired. Now, as McpIdempotency does, the request
    // removes the lock by compare-and-delete of its own token when it finishes.

    [Fact]
    public async Task IdempotencyFilter_FailOpen_LockCommittedButItsReplyWasLost_RunsAndThenRemovesItsOwnLock_SoTheRetryIsNotRefused409()
    {
        var inner = NewTenantCache(NewMemoryCache());
        var lossy = new FaultingTenantCache(inner) { CommitThenFailReservation = true };
        var lockId = $"{CallerResolution.ResolveObjectId(Caller().User)}:same-key";
        var runs = 0;
        // The handler fails, so no response is cached: the retry's outcome then depends only on the lock.
        EndpointFilterDelegate failing = _ =>
        {
            Interlocked.Increment(ref runs);
            return ValueTask.FromResult<object?>(Results.StatusCode(StatusCodes.Status500InternalServerError));
        };

        var first = await new IdempotencyFilter(lossy, NullLogger<IdempotencyFilter>.Instance)
            .InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), failing);
        var orphan = await LockHeldAsync(inner, "idempotency-lock", lockId);
        var retry = await new IdempotencyFilter(inner, NullLogger<IdempotencyFilter>.Instance)
            .InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), failing);

        first.Should().BeAssignableTo<IStatusCodeHttpResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status500InternalServerError, "fail open: the request's own answer is unchanged");
        orphan.Should().BeNull("the request removed the lock its lost reply had taken (its own token only)");
        runs.Should().Be(2, "the retry ran: it was not refused while the orphaned lock lingered");
        retry.Should().BeAssignableTo<IStatusCodeHttpResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status500InternalServerError, "the handler's own answer, not 409 in progress");
    }

    [Fact]
    public async Task IdempotencyFilter_FailOpen_LockReplyLost_AndTheRemovalFaults_StillReturnsTheHandlersResult()
    {
        var inner = NewTenantCache(NewMemoryCache());
        var lossy = new FaultingTenantCache(inner) { CommitThenFailReservation = true, FailRemove = true };
        var filter = new IdempotencyFilter(lossy, NullLogger<IdempotencyFilter>.Instance);
        var handler = GatedWrite.Open();

        var result = await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), Handler(handler));

        handler.Runs.Should().Be(1);
        lossy.Releases.Should().Be(1, "the request tried to remove its own lock");
        result.Should().BeAssignableTo<IStatusCodeHttpResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status200OK, "a fault removing the orphaned lock is swallowed; the lock then expires");
    }

    [Fact]
    public async Task IdempotencyFilter_ClientAbortsWhileTheHandlerRuns_ReleasesItsLock_SoTheRetryIsNotRefusedInProgress()
    {
        // The release used the request's own token: once the client aborted it threw, was caught, and the lock stayed for its whole
        // TTL, so the user's retry was refused 409 for up to two minutes. The handler returns a failure so nothing is cached: the
        // retry's outcome then depends only on the lock.
        var cache = NewTenantCache(NewMemoryCache());
        var filter = new IdempotencyFilter(cache, NullLogger<IdempotencyFilter>.Instance);
        var lockId = $"{CallerResolution.ResolveObjectId(Caller().User)}:same-key";
        using var abort = new CancellationTokenSource();
        var abortedRequest = PostWithKey("same-key");
        abortedRequest.RequestAborted = abort.Token;
        var runs = 0;
        EndpointFilterDelegate failing = async _ =>
        {
            Interlocked.Increment(ref runs);
            await abort.CancelAsync();
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        };

        await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(abortedRequest), failing);

        (await LockHeldAsync(cache, "idempotency-lock", lockId)).Should().BeNull("an aborted request still frees its key");
        var retry = await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), failing);
        runs.Should().Be(2, "the retry ran: it was not refused while the aborted request's lock lingered");
        retry.Should().BeAssignableTo<IStatusCodeHttpResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status500InternalServerError, "the handler's own answer, not 409 in progress");
    }

    [Fact]
    public async Task IdempotencyFilter_ClientAbortsAfterTheHandlerSucceeds_StillKeepsTheResponse_SoTheRetryReplaysAndDoesNotRunAgain()
    {
        // The response was kept with the request's own token: once the client aborted, the write threw, was caught, and nothing was
        // kept, so the retry (now free to run, the lock being released) ran the handler a second time: a duplicate write.
        var cache = NewTenantCache(NewMemoryCache());
        var filter = new IdempotencyFilter(cache, NullLogger<IdempotencyFilter>.Instance);
        using var abort = new CancellationTokenSource();
        var abortedRequest = PostWithKey("same-key");
        abortedRequest.RequestAborted = abort.Token;
        var runs = 0;
        EndpointFilterDelegate succeeding = async _ =>
        {
            Interlocked.Increment(ref runs);
            await abort.CancelAsync();
            return Results.Ok(new { sent = true });
        };

        await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(abortedRequest), succeeding);
        var retry = PostWithKey("same-key");
        await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(retry), succeeding);

        runs.Should().Be(1, "the first request's work was done; the retry replays it instead of doing it again");
        retry.Response.Headers["X-Idempotency-Status"].ToString().Should().Be("cached");
    }

    [Fact]
    public async Task IdempotencyFilter_TwoOverlappingPostsWithOneKey_BothReadTheLockBeforeEitherWrites_RunTheHandlerOnce()
    {
        var gate = new LockReadGate(NewMemoryCache(), key => key.Contains(":idempotency-lock:", StringComparison.Ordinal));
        var filter = new IdempotencyFilter(NewTenantCache(gate), NullLogger<IdempotencyFilter>.Instance);
        var handler = new GatedWrite();
        EndpointFilterDelegate next = async _ =>
        {
            await handler.RunAsync();
            return Results.Ok(new { sent = true });
        };

        var first = filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), next).AsTask();
        await gate.FirstArrival;
        var second = filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), next).AsTask();
        gate.Open();
        await handler.FirstStarted;
        handler.Release();
        var results = await Task.WhenAll(first, second);

        handler.Runs.Should().Be(1, "of two requests racing for one key, exactly one may take the lock");
        results.OfType<IStatusCodeHttpResult>().Select(r => r.StatusCode)
            .Should().ContainSingle(code => code == StatusCodes.Status409Conflict);
    }

    [Fact]
    public async Task IdempotencyFilter_ARequestReadsNoResponse_ThenAnotherRunsAndReleases_TheFirstReplaysAfterTakingTheLock_AndTheHandlerRunsOnce()
    {
        // The filter took the lock without reading the response cache again: request B read "nothing cached" and was descheduled, A
        // took the lock, ran, cached and released, then B took the free lock and ran the handler a second time.
        var gate = new FirstReadGate(NewMemoryCache(), key => key.Contains(":idempotency-request:", StringComparison.Ordinal));
        var filter = new IdempotencyFilter(NewTenantCache(gate), NullLogger<IdempotencyFilter>.Instance);
        var handler = GatedWrite.Open();
        var requestB = PostWithKey("same-key");
        var requestA = PostWithKey("same-key");

        var b = filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(requestB), Handler(handler)).AsTask();
        await gate.FirstArrival;
        await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(requestA), Handler(handler));
        gate.Open();
        await b;

        handler.Runs.Should().Be(1, "B read before A ran, but re-reads once it holds the lock and replays A's response");
        requestA.Response.Headers["X-Idempotency-Status"].ToString().Should().Be("new");
        requestB.Response.Headers["X-Idempotency-Status"].ToString().Should().Be("cached");
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------------------

    private static IDistributedCache NewMemoryCache() =>
        new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

    /// <summary>The in-memory store on a test clock, so a lock's expiry is reached by advancing time, not by waiting.</summary>
    private static IDistributedCache NewMemoryCache(TimeProvider time) =>
        new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions { Clock = new FakeClock(time) }));

    private static TenantCache NewTenantCache(IDistributedCache inner) => new(inner, NullLogger<TenantCache>.Instance);

    /// <summary>The value the lock entry holds now (the holder's token), or <c>null</c> when nothing holds it.</summary>
    private static Task<string?> LockHeldAsync(ITenantCache cache, string lockResource, string id) =>
        cache.GetAsync<string>(TenantId, lockResource, id, 1);

    private static EndpointFilterDelegate Handler(GatedWrite handler) => async _ =>
    {
        await handler.RunAsync();
        return Results.Ok(new { sent = true });
    };

    /// <summary>
    /// One call of the production RunOnceAsync. A fail-closed call supplies its pending entry (as spaarke_send_email does). <c>writes</c>
    /// false: the run returns no entry (a definite "did not write", which keeps nothing).
    /// </summary>
    private static Task<CallToolResult> RunOnceAsync(
        ITenantCache cache, string key, GatedWrite write, bool failClosed = false, TimeSpan? lockDuration = null, bool writes = true)
    {
        var fingerprint = FingerprintFor(key);
        return McpIdempotency.RunOnceAsync<RetryEntry>(
            Scope,
            cache,
            Caller(),
            key,
            fingerprint,
            replay: earlier => new CallToolResult
            {
                Content = [new TextContentBlock { Text = earlier.IsPending ? ReplayedPendingText : $"replayed {earlier.Value}" }],
            },
            run: async () =>
            {
                await write.RunAsync();
                return writes
                    ? (new CallToolResult { Content = [new TextContentBlock { Text = "written" }] }, new RetryEntry(fingerprint, 1))
                    : (new CallToolResult { Content = [new TextContentBlock { Text = "refused" }], IsError = true }, null);
            },
            NullLogger.Instance,
            CancellationToken.None,
            failClosed,
            lockDuration,
            pendingEntry: failClosed ? () => new RetryEntry(fingerprint, 0, IsPending: true) : null);
    }

    /// <summary>What a replay of a pending entry answers in these tests: the caller's "may have written".</summary>
    private const string ReplayedPendingText = "replayed pending: may have written";

    private static string FingerprintFor(string key) => McpIdempotency.FingerprintOf(key, "payload");

    private static string TextOf(CallToolResult result) => ((TextContentBlock)result.Content.Single()).Text;

    /// <summary>The retry entry stored under the caller's <paramref name="key"/>, or <c>null</c>.</summary>
    private static Task<RetryEntry?> StoredAsync(ITenantCache cache, string key) =>
        cache.GetAsync<RetryEntry>(TenantId, Scope.RetryResource, McpIdempotency.RetryIdOf(Caller(), key), McpIdempotency.CacheVersion);

    /// <summary>Stores <paramref name="entry"/> under the caller's <paramref name="key"/>, as an earlier call (or a dead process) left it.</summary>
    private static Task SeedAsync(ITenantCache cache, string key, RetryEntry entry) =>
        cache.SetAsync(TenantId, Scope.RetryResource, McpIdempotency.RetryIdOf(Caller(), key), McpIdempotency.CacheVersion, entry, McpIdempotency.RetryWindow);

    private static HttpContext Caller() => new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", Oid), new Claim("tid", TenantId)], "Issue3231")),
        TraceIdentifier = "trace-3231",
    };

    private static HttpContext PostWithKey(string key)
    {
        var http = Caller();
        http.Request.Method = HttpMethods.Post;
        http.Request.Headers["X-Idempotency-Key"] = key;
        return http;
    }

    private static string? ReasonCode(CallToolResult result) =>
        result.StructuredContent is { } body && body.TryGetProperty("reasonCode", out var code) ? code.GetString() : null;

    internal sealed record RetryEntry(string Fingerprint, int Value, bool IsPending = false) : IMcpRetryEntry;

    /// <summary>A write that counts its runs and waits until the test releases it, so two calls overlap while it runs.</summary>
    private sealed class GatedWrite
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _bothStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _runs;

        public static GatedWrite Open()
        {
            var write = new GatedWrite();
            write.Release();
            return write;
        }

        public int Runs => Volatile.Read(ref _runs);

        public Task FirstStarted => _firstStarted.Task;

        public Task BothStarted => _bothStarted.Task;

        public void Release() => _release.TrySetResult();

        public async Task RunAsync()
        {
            var runs = Interlocked.Increment(ref _runs);
            _firstStarted.TrySetResult();
            if (runs == 2)
            {
                _bothStarted.TrySetResult();
            }

            await _release.Task;
        }
    }

    /// <summary>
    /// The race window, made exact: a read of a lock key takes its answer from the store at once (the read has been made), then waits
    /// for <see cref="Open"/> before returning it. Two reads made before the gate opens both answer "no lock", as two requests within one
    /// round trip do. Every other call passes straight through.
    /// </summary>
    private sealed class LockReadGate(IDistributedCache inner, Func<string, bool> isLockKey) : IDistributedCache
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstArrival = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task FirstArrival => _firstArrival.Task;

        public void Open() => _open.TrySetResult();

        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            var answer = await inner.GetAsync(key, token);
            if (isLockKey(key))
            {
                _firstArrival.TrySetResult();
                await _open.Task;
            }

            return answer;
        }

        public byte[]? Get(string key) => inner.Get(key);

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => inner.Set(key, value, options);

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) =>
            inner.SetAsync(key, value, options, token);

        public void Refresh(string key) => inner.Refresh(key);

        public Task RefreshAsync(string key, CancellationToken token = default) => inner.RefreshAsync(key, token);

        public void Remove(string key) => inner.Remove(key);

        public Task RemoveAsync(string key, CancellationToken token = default) => inner.RemoveAsync(key, token);
    }

    /// <summary>
    /// A request descheduled between its read and its lock, made exact: the FIRST read of a matching key takes its answer from the store
    /// at once, then waits for <see cref="Open"/> before returning it; every later read (and every other call) passes straight through.
    /// </summary>
    private sealed class FirstReadGate(IDistributedCache inner, Func<string, bool> isGatedKey) : IDistributedCache
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstArrival = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _gatedReads;

        public Task FirstArrival => _firstArrival.Task;

        public void Open() => _open.TrySetResult();

        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            var answer = await inner.GetAsync(key, token);
            if (isGatedKey(key) && Interlocked.Increment(ref _gatedReads) == 1)
            {
                _firstArrival.TrySetResult();
                await _open.Task;
            }

            return answer;
        }

        public byte[]? Get(string key) => inner.Get(key);

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => inner.Set(key, value, options);

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) =>
            inner.SetAsync(key, value, options, token);

        public void Refresh(string key) => inner.Refresh(key);

        public Task RefreshAsync(string key, CancellationToken token = default) => inner.RefreshAsync(key, token);

        public void Remove(string key) => inner.Remove(key);

        public Task RemoveAsync(string key, CancellationToken token = default) => inner.RemoveAsync(key, token);
    }

    /// <summary>A cache store that is down: every call throws, as a Redis outage does.</summary>
    private sealed class ThrowingDistributedCache : IDistributedCache
    {
        private static InvalidOperationException Down() => new("cache unavailable");

        public byte[]? Get(string key) => throw Down();

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => throw Down();

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw Down();

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => throw Down();

        public void Refresh(string key) => throw Down();

        public Task RefreshAsync(string key, CancellationToken token = default) => throw Down();

        public void Remove(string key) => throw Down();

        public Task RemoveAsync(string key, CancellationToken token = default) => throw Down();
    }

    /// <summary>An <see cref="Microsoft.Extensions.Internal.ISystemClock"/> over a <see cref="TimeProvider"/>, for the memory cache's expiry.</summary>
    private sealed class FakeClock(TimeProvider time) : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }

    /// <summary>
    /// The real cache with one step made to fault: the reservation (the lock), every set, or every set after the first (the pending
    /// entry stores, the remember faults). <see cref="CommitThenFailReservation"/>: the reservation is made in the store and THEN
    /// faults, as a Redis reply lost after the command committed. Counts removes (compare-and-delete and plain), so a test can show a
    /// call released nothing.
    /// </summary>
    private sealed class FaultingTenantCache(ITenantCache inner) : ITenantCache
    {
        private int _releases;
        private int _sets;

        public bool FailReservation { get; init; }

        public bool CommitThenFailReservation { get; init; }

        public bool FailSet { get; init; }

        public bool FailSetsAfterTheFirst { get; init; }

        /// <summary>Every compare-and-delete faults (after it is counted).</summary>
        public bool FailRemove { get; init; }

        public int Releases => Volatile.Read(ref _releases);

        public Task<bool> RemoveIfValueAsync<T>(string tenantId, string resource, string id, int version, T expected, string cacheInstance = "default", CancellationToken ct = default)
        {
            Interlocked.Increment(ref _releases);
            return FailRemove
                ? throw new InvalidOperationException("cache remove failed")
                : inner.RemoveIfValueAsync(tenantId, resource, id, version, expected, cacheInstance, ct);
        }

        public Task<T?> GetAsync<T>(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.GetAsync<T>(tenantId, resource, id, version, cacheInstance, ct);

        public Task SetAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default)
        {
            var set = Interlocked.Increment(ref _sets);
            return FailSet || (FailSetsAfterTheFirst && set > 1)
                ? throw new InvalidOperationException("cache write failed")
                : inner.SetAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);
        }

        public Task RemoveAsync(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default)
        {
            Interlocked.Increment(ref _releases);
            return inner.RemoveAsync(tenantId, resource, id, version, cacheInstance, ct);
        }

        public Task<T> GetOrCreateAsync<T>(string tenantId, string resource, string id, int version, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.GetOrCreateAsync(tenantId, resource, id, version, factory, ttl, cacheInstance, ct);

        public async Task<bool> TrySetIfAbsentAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan ttl, string cacheInstance = "default", CancellationToken ct = default)
        {
            if (FailReservation)
            {
                throw new InvalidOperationException("cache reservation failed");
            }

            var taken = await inner.TrySetIfAbsentAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);
            return CommitThenFailReservation ? throw new InvalidOperationException("reply lost after the reservation committed") : taken;
        }
    }
}
