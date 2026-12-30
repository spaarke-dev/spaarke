using Sprk.Bff.Api.Services.Rules.Intake.DualPath;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 500b: nothing in the BFF calls <see cref="DualPathVerifier"/> yet. It writes facts and reasons of two readings on one candidate, and
/// a candidate from an office feed is shown one way. Whoever adds the first caller settles, with uac-r2's review, what the review card of such a candidate shows.
/// Enforced by: this IL scan of the BFF assembly, with a must-fire control.
/// </summary>
public sealed class DualPathVerifierCallerGuardTests
{
    private static string[] Callers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(DualPathVerifier) && r.Target.Name == nameof(DualPathVerifier.Verify))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(t => t != typeof(DualPathVerifier))
            .Select(t => t.FullName!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    [Fact(DisplayName = "500b: no BFF code calls DualPathVerifier.Verify")]
    public void NobodyCallsTheVerifier()
    {
        var callers = Callers(typeof(Program).Assembly.GetTypes());
        Assert.True(callers.Length == 0,
            "The caller keeps the verifier's own fact names and reasons off the card of a candidate from an office feed, tests that, and asks uac-r2 for a review " +
            "before it is allowed here. Called by:\n" + string.Join("\n", callers));
    }

    [Fact(DisplayName = "500b must-fire: the scan sees a call and a method group")]
    public void TheScan_SeesACall()
    {
        Assert.Equal(typeof(DualPathVerifierCallerGuardTests).FullName, Assert.Single(Callers([typeof(Calls)])));
        Assert.Equal(typeof(DualPathVerifierCallerGuardTests).FullName, Assert.Single(Callers([typeof(Hands)])));
    }

    private static class Calls
    {
        internal static object Run(DualPathVerifier verifier) => verifier.Verify(null!, null!);
    }

    private static class Hands
    {
        internal static Delegate Run(DualPathVerifier verifier) => verifier.Verify;
    }
}
