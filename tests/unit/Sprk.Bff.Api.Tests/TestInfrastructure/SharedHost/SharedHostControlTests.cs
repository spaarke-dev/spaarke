using FluentAssertions;
using Moq;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Xunit;

namespace Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

/// <summary>
/// Control tests for the shared-host building blocks (bff-test-host-sharing-r1 FR-01, FR-02, FR-03). They drive the
/// contract directly on minimal fixtures (no BFF host is needed to prove it); <see cref="SharedHostTestLifetimeControlTests"/>
/// proves the same reset through xUnit's real class-fixture lifetime.
/// </summary>
public sealed class SharedHostControlTests
{
    private const string Tenant = "tenant-a";

    // ── FR-01 reset ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void BeginTest_AfterPreviousTestChangedRegisteredState_RestoresInitialState()
    {
        var fixture = new CountingHostFixture();
        fixture.SharedHost.BeginTest();
        fixture.Value = 42;
        fixture.SharedHost.EndTest();

        fixture.SharedHost.BeginTest();

        fixture.Value.Should().Be(CountingHostFixture.InitialValue);
    }

    [Fact]
    public void BeginTest_WithNoResettablesRegistered_BeginsAndEndsWithoutError()
    {
        var shared = new SharedHostFixture(typeof(SharedHostControlTests));

        var act = () =>
        {
            shared.BeginTest();
            shared.EndTest();
        };

        act.Should().NotThrow();
    }

    [Fact]
    public async Task BeginTest_WithRegisteredTenantCache_RemovesEntryWrittenByPreviousTest()
    {
        var shared = new SharedHostFixture(typeof(SharedHostControlTests));
        var cache = new InMemoryTenantCache();
        shared.Register(cache.Clear);
        shared.BeginTest();
        await cache.SetStringAsync(Tenant, "finalization", "doc-1", 1, "processed");
        shared.EndTest();

        shared.BeginTest();

        (await cache.GetStringAsync(Tenant, "finalization", "doc-1", 1)).Should().BeNull();
    }

    // Beyond the listed criteria: BeginTest's documented failure path. Without it a throwing reset would leave the
    // fixture marked in use and every later test of the class would report a misleading overlap instead.
    [Fact]
    public void BeginTest_WhenRegisteredResetThrows_ClearsInUseMarkAndRethrows()
    {
        var shared = new SharedHostFixture(typeof(SharedHostControlTests));
        shared.Register(() => throw new InvalidDataException("reset failed"));

        var act = () => shared.BeginTest();

        act.Should().Throw<InvalidDataException>().WithMessage("reset failed");
        shared.IsInUse.Should().BeFalse();
    }

    // ── FR-02 overlap guard ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void BeginTest_WhenPreviousTestHasNotEnded_ThrowsOverlapErrorNamingFixture()
    {
        var fixture = new CountingHostFixture();
        fixture.SharedHost.BeginTest();

        var act = () => fixture.SharedHost.BeginTest();

        act.Should().Throw<SharedHostOverlapException>()
            .WithMessage($"*{typeof(CountingHostFixture).FullName}*")
            .Which.FixtureName.Should().Be(typeof(CountingHostFixture).FullName);
    }

    // Task 008 fix round 1: a test-class constructor that throws after base(fixture) is never disposed, so the fixture stays
    // in use and every later test of the class throws the overlap error. The error must point at that class and name the
    // likely cause, not only "parallel collections".
    [Fact]
    public void BeginTest_AfterAConstructorThrewAfterBase_NamesThatTestClassAndTheCause()
    {
        var fixture = new CountingHostFixture();
        var broken = () => new ThrowingConstructorTest(fixture);
        broken.Should().Throw<InvalidDataException>();

        var next = () => new PlainTest(fixture);

        next.Should().Throw<SharedHostOverlapException>()
            .WithMessage($"*begun by {typeof(ThrowingConstructorTest).FullName}*")
            .WithMessage("*or the previous test's constructor threw after base(fixture) — see the first failure in this class*")
            .Which.OpenTestOwner.Should().Be(typeof(ThrowingConstructorTest).FullName);
    }

    [Fact]
    public void BeginTest_WhenEachSequentialTestEnded_NeverThrowsOverlapError()
    {
        var fixture = new CountingHostFixture();

        var act = () =>
        {
            for (var test = 0; test < 5; test++)
            {
                fixture.SharedHost.BeginTest();
                fixture.Value = test;
                fixture.SharedHost.EndTest();
            }
        };

        act.Should().NotThrow();
    }

    // Beyond the listed criteria: SharedHostTest documents that EndTest runs even when the derived clean-up throws; if it
    // did not, the next test of the class would fail with an overlap error instead of the real cause.
    [Fact]
    public void Dispose_WhenDerivedCleanUpThrows_StillEndsTest()
    {
        var fixture = new CountingHostFixture();
        var test = new ThrowingCleanUpTest(fixture);
        fixture.SharedHost.IsInUse.Should().BeTrue();

        var act = () => test.Dispose();

        act.Should().Throw<InvalidDataException>();
        fixture.SharedHost.IsInUse.Should().BeFalse();
    }

    // ── FR-03 Slot<T> ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Proxy_WhenSlotUnset_ThrowsErrorNamingSlotType()
    {
        var slot = new Slot<ITenantCache>();

        Action act = () => slot.Proxy.GetStringAsync(Tenant, "r", "id", 1);

        act.Should().Throw<SlotNotSetException>()
            .WithMessage($"*{typeof(ITenantCache).FullName}*")
            .Which.SlotType.Should().Be(typeof(ITenantCache));
    }

    [Fact]
    public void Current_WhenSlotUnset_ThrowsErrorNamingSlotType()
    {
        var slot = new Slot<InMemoryTenantCache>();

        var act = () => slot.Current;

        act.Should().Throw<SlotNotSetException>().WithMessage($"*{typeof(InMemoryTenantCache).FullName}*");
    }

    [Fact]
    public async Task Proxy_WhenSlotSet_ForwardsCallsToImplementation()
    {
        var slot = new Slot<ITenantCache>();
        var implementation = new InMemoryTenantCache();
        slot.Set(implementation);

        await slot.Proxy.SetAsync(Tenant, "matter", "m-1", 1, new CachedName("Acme v. Beta"));

        (await implementation.GetAsync<CachedName>(Tenant, "matter", "m-1", 1)).Should().Be(new CachedName("Acme v. Beta"));
    }

    // Beyond the listed criteria: converted tests assert on exceptions their doubles throw, so the proxy must surface the
    // implementation's exception itself, not a reflection wrapper (TargetInvocationException).
    [Fact]
    public void Proxy_WhenImplementationThrows_PropagatesOriginalException()
    {
        var slot = new Slot<ITenantCache>();
        var implementation = new Mock<ITenantCache>();
        implementation
            .Setup(c => c.GetStringAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Throws(new TimeoutException("cache down"));
        slot.Set(implementation.Object);

        Action act = () => slot.Proxy.GetStringAsync(Tenant, "r", "id", 1);

        act.Should().Throw<TimeoutException>().WithMessage("cache down");
    }

    [Fact]
    public void BeginTest_WithCreatedSlotSetByPreviousTest_UnsetsSlot()
    {
        var shared = new SharedHostFixture(typeof(SharedHostControlTests));
        var slot = shared.CreateSlot<ITenantCache>();
        shared.BeginTest();
        slot.Set(new InMemoryTenantCache());
        shared.EndTest();

        shared.BeginTest();

        slot.IsSet.Should().BeFalse();
        Action act = () => slot.Proxy.GetStringAsync(Tenant, "r", "id", 1);
        act.Should().Throw<SlotNotSetException>();
    }

    // ── Minimal fixtures ─────────────────────────────────────────────────────────────────────────

    private sealed record CachedName(string Name);

    private sealed class ThrowingCleanUpTest : SharedHostTest<CountingHostFixture>
    {
        public ThrowingCleanUpTest(CountingHostFixture fixture)
            : base(fixture)
        {
        }

        protected override void OnTestEnd() => throw new InvalidDataException("clean-up failed");
    }

    private sealed class ThrowingConstructorTest : SharedHostTest<CountingHostFixture>
    {
        public ThrowingConstructorTest(CountingHostFixture fixture)
            : base(fixture) => throw new InvalidDataException("arrange failed in the constructor");
    }

    private sealed class PlainTest : SharedHostTest<CountingHostFixture>
    {
        public PlainTest(CountingHostFixture fixture)
            : base(fixture)
        {
        }
    }
}

/// <summary>A fixture with no host and one registered piece of per-test state.</summary>
public sealed class CountingHostFixture : SharedHostFixture
{
    public const int InitialValue = 0;

    public CountingHostFixture()
    {
        Register(() => Value = InitialValue);
    }

    public int Value { get; set; } = InitialValue;
}

/// <summary>
/// FR-01 through xUnit's real lifetime: both tests share one class fixture, and each checks that it starts from the
/// initial value and then changes it. Whichever runs second fails unless <see cref="SharedHostFixture.BeginTest"/>, called
/// by the <see cref="SharedHostTest{TFixture}"/> constructor, reset the state the first one left.
/// </summary>
public sealed class SharedHostTestLifetimeControlTests : SharedHostTest<CountingHostFixture>, IClassFixture<CountingHostFixture>
{
    public SharedHostTestLifetimeControlTests(CountingHostFixture fixture)
        : base(fixture)
    {
    }

    [Fact]
    public void Constructor_ForClassFixtureTestA_StartsFromInitialState()
    {
        Fixture.Value.Should().Be(CountingHostFixture.InitialValue);
        Fixture.SharedHost.IsInUse.Should().BeTrue();

        Fixture.Value = 1;
    }

    [Fact]
    public void Constructor_ForClassFixtureTestB_StartsFromInitialState()
    {
        Fixture.Value.Should().Be(CountingHostFixture.InitialValue);
        Fixture.SharedHost.IsInUse.Should().BeTrue();

        Fixture.Value = 2;
    }
}
