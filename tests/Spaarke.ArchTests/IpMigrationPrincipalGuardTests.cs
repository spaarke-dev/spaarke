using System.Reflection;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 029e (uac-r2 condition, 2026-12-10): the <see cref="InvariantPrincipal.Migration"/> principal, the only one
/// that may land an IP right closed without a Decision (<c>IpStatusDerivation</c>), is built only by onboarding's server-side import job
/// from a batch the server recorded. The IP code consumes it and never builds it: no type of the IP routes, the IP services, the MCP
/// handlers or the shared IP cores constructs it (an IL scan for its constructor, so a request-driven path in these namespaces cannot
/// reach the Migration branch with a principal of its own making).
/// </summary>
/// <remarks>
/// The single-producer pin itself (the task 062 pattern) belongs to the producer, onboarding's import job, which adds it with the
/// producer. <b>Not covered</b>: a constructor reached by reflection or run-time binding, and code outside the scanned namespaces
/// (the producer pin covers those). Enforced by: this guard (CI and the Stop hook), with must-fire and must-not-fire controls.
/// </remarks>
public sealed class IpMigrationPrincipalGuardTests
{
    /// <summary>The namespaces a request reaches IP code through, and the shared cores.</summary>
    private static readonly string[] ScannedNamespaces =
    [
        "Sprk.Bff.Api.Api.Ip", "Sprk.Bff.Api.Services.Ip", "Sprk.Bff.Api.Api.Mcp", "Spaarke.Dataverse.Ip",
    ];

    private static bool InScope(Type type) =>
        type.Namespace is { } ns && ScannedNamespaces.Any(s => ns == s || ns.StartsWith(s + ".", StringComparison.Ordinal));

    [Fact(DisplayName = "Task 029e: no IP route, IP service, MCP handler or shared IP core constructs the Migration principal")]
    public void NoIpOrMcpCode_ConstructsTheMigrationPrincipal()
    {
        var scanned = typeof(Program).Assembly.GetTypes().Concat(typeof(Spaarke.Dataverse.Ip.IpInvariants).Assembly.GetTypes())
            .Where(InScope)
            .ToList();
        Assert.Contains(scanned, t => t.Namespace == "Sprk.Bff.Api.Api.Mcp");
        Assert.Contains(scanned, t => t.Namespace == "Sprk.Bff.Api.Services.Ip");
        Assert.Empty(Constructors(scanned));
    }

    [Fact(DisplayName = "Task 029e: the Migration-principal scan fires on a constructor call (must-fire) and not on a reader of one (must-not-fire)")]
    public void TheMigrationScanFires_AndAllowsAReader()
    {
        Assert.Equal([typeof(IpMigrationBuildsThePrincipal)], Constructors(IlCallScan.WithNested(typeof(IpMigrationBuildsThePrincipal))));
        Assert.Empty(Constructors(IlCallScan.WithNested(typeof(IpMigrationReadsThePrincipal))));
    }

    /// <summary>The outermost types that call a constructor of <see cref="InvariantPrincipal.Migration"/>.</summary>
    private static IReadOnlyList<Type> Constructors(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target is ConstructorInfo && r.Target.DeclaringType == typeof(InvariantPrincipal.Migration))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct()
            .ToList();
}

// Compiled control fixtures for IpMigrationPrincipalGuardTests. Top-level types; never run, only their IL is read.

/// <summary>MUST FIRE: builds the principal from an argument.</summary>
internal static class IpMigrationBuildsThePrincipal
{
    internal static InvariantPrincipal FromRequest(Guid batch) => new InvariantPrincipal.Migration("request", batch, batch, null);
}

/// <summary>MUST NOT FIRE: only reads one it was given.</summary>
internal static class IpMigrationReadsThePrincipal
{
    internal static Guid? Batch(InvariantWriteContext context) =>
        context.Principal is InvariantPrincipal.Migration migration ? migration.BatchId : null;
}
