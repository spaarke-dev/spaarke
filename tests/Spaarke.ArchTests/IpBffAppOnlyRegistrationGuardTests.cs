using System.Reflection;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip.Registration;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 029f (uac-r2 ruling, 2026-12-16, Q3 condition; design G5): nothing in <c>Sprk.Bff.Api</c> calls
/// <see cref="IpInvariantReads.FromQuery"/> or <see cref="IpInvariantRegistration.Loaders"/>. Those are the app-only reads and loaders of a
/// registry host (onboarding's import job). The BFF checks as the user: it builds its loaders from the caller's reader through
/// <c>IpRuleFactAdapters</c> (the loader constructors), so a request path never reads reference data with the application's identity
/// through them. The registration's members are public only because onboarding is a separate assembly; this guard is the condition
/// that keeps them from being reached by the BFF.
/// </summary>
/// <remarks>
/// An IL scan (<see cref="IlCallScan"/>): every call, <c>newobj</c>, method-group conversion and <c>ldtoken</c> of those two methods, in
/// any type of the BFF assembly, lambdas and state machines included. The same scan runs over <c>Spaarke.Dataverse</c> and flags a
/// caller outside the <c>Spaarke.Dataverse.Ip.Registration</c> namespace, so a library wrapper that the BFF could call cannot reach the
/// app-only reads either. <b>Not covered</b>: reflection and run-time binding. Enforced by:
/// this guard (CI and the Stop hook), with a must-fire control per method and a must-not-fire control (the loader constructors the BFF
/// does use). Maintenance: a BFF caller needs uac-r2's sign-off first (it would add an app-only read to a request path).
/// </remarks>
public sealed class IpBffAppOnlyRegistrationGuardTests
{
    [Fact(DisplayName = "Task 029f: nothing in the BFF calls IpInvariantReads.FromQuery or IpInvariantRegistration.Loaders")]
    public void TheBffNeverCallsTheAppOnlyReadsOrTheRegistrationLoaders()
    {
        var bff = typeof(Program).Assembly.GetTypes().ToList();
        Assert.Contains(bff, t => t.Name == "IpRuleFactAdapters");
        Assert.Empty(Callers(bff));
    }

    [Fact(DisplayName = "Task 029f: nor does the library Spaarke.Rules.Data, whose code the BFF calls; the scan does see what the library calls of Spaarke.Dataverse.Ip")]
    public void TheRulesDataLibraryNeverCallsTheAppOnlyReadsOrTheRegistrationLoaders()
    {
        Assert.Contains(typeof(IpRenewalHistory), RulesDataLibrary.Types);
        Assert.Contains(IlCallScan.MethodReferences(RulesDataLibrary.Types), r => r.Target.DeclaringType == typeof(Spaarke.Dataverse.Ip.IpRenewalRowId));
        Assert.Empty(Callers(RulesDataLibrary.Types));
    }

    private const string RegistrationNamespace = "Spaarke.Dataverse.Ip.Registration";

    [Fact(DisplayName = "Task 029f: nothing in Spaarke.Dataverse outside the Registration namespace references FromQuery or Loaders")]
    public void NoLibraryWrapperOutsideTheRegistrationReachesTheAppOnlyReads()
    {
        var library = typeof(IpInvariantReads).Assembly.GetTypes().ToList();
        Assert.Contains(library, t => t.Namespace == RegistrationNamespace);
        Assert.Empty(Callers(OutsideNamespace(library, RegistrationNamespace)));
    }

    [Fact(DisplayName = "Task 029f: the library scan fires on a caller outside the namespace (must-fire) and spares one inside it (must-not-fire)")]
    public void TheLibraryScan_FiresOutsideTheNamespace_AndSparesInsideIt()
    {
        var fixture = IlCallScan.WithNested(typeof(IpBffCallsFromQuery));
        Assert.Equal([typeof(IpBffCallsFromQuery)], Callers(OutsideNamespace(fixture, RegistrationNamespace)));
        Assert.Empty(Callers(OutsideNamespace(fixture, typeof(IpBffCallsFromQuery).Namespace!)));
    }

    [Fact(DisplayName = "Task 029f: the scan fires on FromQuery (must-fire) and on Loaders (must-fire)")]
    public void TheScanFires_OnBothMethods()
    {
        Assert.Equal([typeof(IpBffCallsFromQuery)], Callers(IlCallScan.WithNested(typeof(IpBffCallsFromQuery))));
        Assert.Equal([typeof(IpBffCallsRegistrationLoaders)], Callers(IlCallScan.WithNested(typeof(IpBffCallsRegistrationLoaders))));
    }

    [Fact(DisplayName = "Task 029f: the scan does not fire on the loader constructors the BFF uses (must-not-fire)")]
    public void TheScanAllows_TheLoaderConstructors()
    {
        Assert.Empty(Callers(IlCallScan.WithNested(typeof(IpBffBuildsItsOwnLoaders))));
    }

    private static IReadOnlyList<Type> OutsideNamespace(IEnumerable<Type> types, string ns) =>
        [.. types.Where(t => t.Namespace != ns)];

    /// <summary>The outermost types that reference <c>IpInvariantReads.FromQuery</c> or <c>IpInvariantRegistration.Loaders</c>.</summary>
    private static IReadOnlyList<Type> Callers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => (r.Target.DeclaringType == typeof(IpInvariantReads) && r.Target.Name == nameof(IpInvariantReads.FromQuery))
                        || (r.Target.DeclaringType == typeof(IpInvariantRegistration) && r.Target.Name == nameof(IpInvariantRegistration.Loaders)))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct()
            .ToList();
}

// Compiled control fixtures for IpBffAppOnlyRegistrationGuardTests. Top-level types; never run, only their IL is read.

/// <summary>MUST FIRE: builds app-only reads from a query function.</summary>
internal static class IpBffCallsFromQuery
{
    internal static IpInvariantReads Reads() =>
        IpInvariantReads.FromQuery((_, _) => Task.FromResult(new EntityCollection()), DateTimeOffset.UnixEpoch);
}

/// <summary>MUST FIRE: takes the registration's loaders (here through a lambda, which the scan attributes to the outer type).</summary>
internal static class IpBffCallsRegistrationLoaders
{
    internal static Func<IpInvariantReads, int> Count => reads => IpInvariantRegistration.Loaders(reads).Count;
}

/// <summary>MUST NOT FIRE: builds loaders from the caller's own reads through the constructors, as the BFF's adapter does.</summary>
internal static class IpBffBuildsItsOwnLoaders
{
    internal static object Build() => new IpRuleFactLoaders(null, null);

    internal static object Numbering(IpNumberReads reads) => new IpNumberingFactLoaders(reads, DateTimeOffset.UnixEpoch);
}
