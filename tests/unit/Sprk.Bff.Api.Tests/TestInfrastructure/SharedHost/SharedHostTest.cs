namespace Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

/// <summary>
/// Base class for a test class whose tests share one host (bff-test-host-sharing-r1 FR-01, FR-11). The constructor calls
/// <see cref="SharedHostFixture.BeginTest"/> (per-test state is reset before the derived constructor runs, so the derived
/// constructor and the test can set slots); <see cref="Dispose"/> calls <see cref="SharedHostFixture.EndTest"/>.
/// </summary>
/// <remarks>
/// xUnit creates the test class once per test and disposes it after the test, also when the test body throws, so
/// <c>EndTest</c> runs for a failing test too. <see cref="Dispose"/> is not virtual: a derived class puts its own
/// clean-up in <see cref="OnTestEnd"/>, and <c>EndTest</c> runs even if that throws.
/// <code>
/// public sealed class XTests : SharedHostTest&lt;XFactory&gt;, IClassFixture&lt;XFactory&gt;
/// {
///     public XTests(XFactory fixture) : base(fixture) { }
/// }
/// </code>
/// </remarks>
public abstract class SharedHostTest<TFixture> : IDisposable
    where TFixture : class, ISharedHostFixture
{
    private bool _disposed;

    protected SharedHostTest(TFixture fixture)
    {
        Fixture = fixture;
        // Named, so an overlap error points at this class if its constructor throws after this line (no Dispose follows).
        fixture.SharedHost.BeginTest(GetType().FullName ?? GetType().Name);
    }

    /// <summary>The shared fixture (the class or collection fixture xUnit passed in).</summary>
    protected TFixture Fixture { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            OnTestEnd();
        }
        finally
        {
            Fixture.SharedHost.EndTest();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>Per-test clean-up of the derived class; runs before <see cref="SharedHostFixture.EndTest"/>.</summary>
    protected virtual void OnTestEnd()
    {
    }
}
