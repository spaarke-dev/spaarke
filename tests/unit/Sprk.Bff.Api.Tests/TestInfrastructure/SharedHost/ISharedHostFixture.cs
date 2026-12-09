namespace Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

/// <summary>
/// Marks an xUnit fixture (usually a <c>WebApplicationFactory&lt;Program&gt;</c> subclass) as one host shared by every
/// test of a class (<c>IClassFixture</c>) or collection (<c>ICollectionFixture</c>), with per-test state reset through
/// <see cref="SharedHost"/>. A test class that takes such a fixture derives from <see cref="SharedHostTest{TFixture}"/>
/// (bff-test-host-sharing-r1 FR-01, FR-11).
/// </summary>
/// <remarks>
/// This is an interface, not a base class, because a factory already derives from <c>WebApplicationFactory&lt;Program&gt;</c>
/// (often through a base factory) and C# allows one base class. The factory composes one <see cref="SharedHostFixture"/>:
/// <code>
/// public sealed class XFactory : WebApplicationFactory&lt;Program&gt;, ISharedHostFixture
/// {
///     public XFactory() => SharedHost = new SharedHostFixture(GetType());
///     public SharedHostFixture SharedHost { get; }
/// }
/// </code>
/// A fixture that needs no host can derive from <see cref="SharedHostFixture"/> directly; it implements this interface.
/// </remarks>
public interface ISharedHostFixture
{
    /// <summary>The reset registry and overlap guard for this fixture.</summary>
    SharedHostFixture SharedHost { get; }
}
