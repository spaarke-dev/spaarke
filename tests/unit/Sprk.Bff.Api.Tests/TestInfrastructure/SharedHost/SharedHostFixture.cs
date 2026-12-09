namespace Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

/// <summary>
/// The shared-host contract (bff-test-host-sharing-r1 FR-01, FR-02; design §4.3, §4.5): one host serves every test of a
/// class or collection, and everything a test varies is reset before the next test starts.
/// </summary>
/// <remarks>
/// <para><b>Registration shape.</b> Whatever a test can change is registered once, by the fixture, as a reset action:</para>
/// <list type="bullet">
///   <item><see cref="CreateSlot{T}"/> — a <see cref="Slot{T}"/> double, created and registered in one call; reset = unset.</item>
///   <item><see cref="Register(Action)"/> — anything else: <c>Register(() =&gt; { mock.Reset(); ApplyDefaults(mock); })</c>
///     for a Moq double whose class defaults are re-applied, <c>Register(tenantCache.Clear)</c> for an
///     <c>InMemoryTenantCache</c>, <c>Register(() =&gt; World = new())</c> for an in-memory world.</item>
/// </list>
/// <para>Registration is allowed at any time, also while a test runs: a <c>WebApplicationFactory</c> builds its host lazily
/// on the first <c>CreateClient()</c>, which happens inside the first test, so registrations made while the host is built
/// land mid-test. A new registration is first reset at the next <see cref="BeginTest"/>.</para>
/// <para><b>Lifecycle.</b> <see cref="BeginTest"/> marks the fixture in use, then runs every registered reset in
/// registration order. <see cref="EndTest"/> clears the mark. <see cref="SharedHostTest{TFixture}"/> calls them from its
/// constructor and <c>Dispose</c>, so a test class gets both by deriving from it.</para>
/// <para><b>Overlap guard.</b> <see cref="BeginTest"/> throws <see cref="SharedHostOverlapException"/> when the previous
/// test on this fixture has not ended. xUnit runs the tests of one class or collection one after another, so this fires
/// only when a fixture is shared across parallel collections, or a test begins without ending — the misuse that would
/// otherwise leak state between tests silently.</para>
/// <para><b>Use.</b> A factory composes an instance (<see cref="ISharedHostFixture"/>); a fixture with no host can derive
/// from this class. Works as an <c>IClassFixture</c> and as an <c>ICollectionFixture</c>. Creates no process-wide or
/// cross-process resource (NFR-01): the state is two fields of this object.</para>
/// </remarks>
public class SharedHostFixture : ISharedHostFixture
{
    private readonly object _gate = new();
    private readonly List<Action> _resets = new();
    private readonly string _ownerName;
    private int _inUse;

    /// <summary>For a fixture deriving from this class; errors name the derived type.</summary>
    protected SharedHostFixture()
    {
        _ownerName = GetType().FullName ?? GetType().Name;
    }

    /// <summary>For a factory that composes the contract; errors name <paramref name="ownerType"/> (pass <c>GetType()</c>).</summary>
    public SharedHostFixture(Type ownerType)
    {
        _ownerName = ownerType.FullName ?? ownerType.Name;
    }

    /// <summary>This instance: a fixture deriving from this class is its own contract.</summary>
    public SharedHostFixture SharedHost => this;

    /// <summary>True between <see cref="BeginTest"/> and <see cref="EndTest"/>.</summary>
    public bool IsInUse => Volatile.Read(ref _inUse) == 1;

    /// <summary>Registers an action that restores per-test state; it runs at every <see cref="BeginTest"/>.</summary>
    public void Register(Action reset)
    {
        lock (_gate)
        {
            _resets.Add(reset);
        }
    }

    /// <summary>Creates a <see cref="Slot{T}"/> and registers its reset, so every test starts with the slot unset.</summary>
    public Slot<T> CreateSlot<T>() where T : class
    {
        var slot = new Slot<T>();
        Register(slot.Reset);
        return slot;
    }

    /// <summary>
    /// Marks the fixture in use, then runs every registered reset. Throws <see cref="SharedHostOverlapException"/> when the
    /// previous test has not called <see cref="EndTest"/>. If a reset throws, the mark is cleared before the exception
    /// propagates, so the failure is reported once rather than as an overlap in every later test of the class.
    /// </summary>
    public void BeginTest()
    {
        if (Interlocked.CompareExchange(ref _inUse, 1, 0) != 0)
        {
            throw new SharedHostOverlapException(_ownerName);
        }

        Action[] resets;
        lock (_gate)
        {
            resets = _resets.ToArray();
        }

        try
        {
            foreach (var reset in resets)
            {
                reset();
            }
        }
        catch
        {
            Interlocked.Exchange(ref _inUse, 0);
            throw;
        }
    }

    /// <summary>Clears the in-use mark set by <see cref="BeginTest"/>.</summary>
    public void EndTest() => Interlocked.Exchange(ref _inUse, 0);
}

/// <summary>
/// Two tests used one shared host at once (bff-test-host-sharing-r1 FR-02). The message names the fixture type.
/// </summary>
public sealed class SharedHostOverlapException : InvalidOperationException
{
    public SharedHostOverlapException(string fixtureName)
        : base(
            $"{fixtureName}: BeginTest() was called while the previous test on this shared host has not called EndTest(). " +
            "Two tests are using one shared host at once: the fixture is shared across parallel collections, or a test " +
            "class takes it without deriving from SharedHostTest<TFixture>.")
    {
        FixtureName = fixtureName;
    }

    /// <summary>Full name of the fixture type whose host was used twice at once.</summary>
    public string FixtureName { get; }
}
