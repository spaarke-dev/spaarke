// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/DocumentContainer/**`
//   - Justification: the ADR-004 processing lock is what keeps two relocations of one document from both copying and
//     re-pointing it (unified-access-control-r2 task 166, owner rounds 37 and 54 item 2). These tests pin the lock store's
//     renewal and owner-checked release on the REAL IdempotencyService: a renewal extends only its owner's lock and
//     fails CLOSED; a release never removes another owner's lock.
//
// Doubles: the Redis connection only (LockRedis: the lock store's own commands, atomic, expiring on a FakeTimeProvider, and
// able to give no answer; #4300). No Mock<HttpMessageHandler>, no DI assertion.

using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.DocumentContainer;

public class ProcessingLockRenewalTests
{
    private const string Event = "document-relocate-0123456789abcdef0123456789abcdef";
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 5, 9, 0, 0, TimeSpan.Zero));
    private readonly LockRedis _redis;
    private readonly IdempotencyService _locks;

    public ProcessingLockRenewalTests()
    {
        _redis = new LockRedis(_time);
        _locks = _redis.NewInstance();
    }

    [Fact]
    public async Task ARenewal_ExtendsTheOwnersLock_PastItsFirstExpiry()
    {
        (await _locks.TryAcquireProcessingLockAsync(Event, "owner-a", Ten)).Should().BeTrue();
        _time.Advance(TimeSpan.FromMinutes(8));

        (await _locks.RenewProcessingLockAsync(Event, "owner-a", Ten)).Should().BeTrue();
        _time.Advance(TimeSpan.FromMinutes(8)); // 16 minutes after the take: past the first expiry, inside the renewed one

        _redis.LockOf(Event).Should().NotBeNull();
        (await _locks.TryAcquireProcessingLockAsync(Event, "owner-b", Ten)).Should().BeFalse("the renewed lock is still held");
    }

    [Fact]
    public async Task WithoutARenewal_TheLockExpires_AndAnotherOwnerTakesIt()
    {
        // The control for the test above: the expiry is real, so the renewal is what kept the lock.
        (await _locks.TryAcquireProcessingLockAsync(Event, "owner-a", Ten)).Should().BeTrue();
        _time.Advance(TimeSpan.FromMinutes(16));

        (await _locks.TryAcquireProcessingLockAsync(Event, "owner-b", Ten)).Should().BeTrue();
        (await _locks.RenewProcessingLockAsync(Event, "owner-a", Ten)).Should().BeFalse("the lock is owner-b's now");
    }

    [Fact]
    public async Task ARenewal_OfALockAnotherOwnerHolds_OrNoOneHolds_IsRefused_AndChangesNothing()
    {
        (await _locks.RenewProcessingLockAsync(Event, "owner-a", Ten)).Should().BeFalse("no one holds it");
        _redis.LockOf(Event).Should().BeNull("a refused renewal never creates the lock");

        (await _locks.TryAcquireProcessingLockAsync(Event, "owner-b", Ten)).Should().BeTrue();
        (await _locks.RenewProcessingLockAsync(Event, "owner-a", Ten)).Should().BeFalse("another owner holds it");
        _redis.LockOf(Event).Should().StartWith("owner-b|");
    }

    [Fact]
    public async Task ARenewal_WhenTheStoreGivesNoAnswer_IsRefused_NotAssumed()
    {
        // A renewal must fail CLOSED, or a holder would run on unlocked.
        (await _locks.TryAcquireProcessingLockAsync(Event, "owner-a", Ten)).Should().BeTrue();
        _redis.Down = true;

        (await _locks.RenewProcessingLockAsync(Event, "owner-a", Ten)).Should().BeFalse();
    }

    [Fact]
    public async Task AnOwnersRelease_RemovesOnlyItsOwnLock()
    {
        (await _locks.TryAcquireProcessingLockAsync(Event, "owner-b", Ten)).Should().BeTrue();

        await _locks.ReleaseProcessingLockAsync(Event, "owner-a");
        _redis.LockOf(Event).Should().NotBeNull("owner-a lost this lock to owner-b; its release leaves owner-b's lock");

        await _locks.ReleaseProcessingLockAsync(Event, "owner-b");
        _redis.LockOf(Event).Should().BeNull();
    }
}
