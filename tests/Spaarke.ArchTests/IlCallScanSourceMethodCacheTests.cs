using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Pins <see cref="IlCallScan.SourceMethod"/>'s per-process cache to the uncached lookup it replaced
/// (bff-test-host-sharing-r1 design §13, R1). Every IL guard attributes a reference made from a closure or an async /
/// iterator state machine to the source method it belongs to through <c>SourceMethod</c>; if the cache ever returned a
/// different method than the lookup, those guards would attribute calls to the wrong method and could pass or fail on
/// the wrong evidence. This test makes the cache an optimisation only.
/// </summary>
/// <remarks>
/// <para><b>What is compared.</b> For every nested type in the assemblies the IL guards scan (closures, state machines,
/// ordinary nested types), the answer <c>SourceMethod</c> gives — asked twice, so the second answer comes from the cache — against
/// <see cref="UncachedSourceMethod"/>, a verbatim copy of the lookup as it was before the cache. The copy lives here on
/// purpose: it is the reference the cache must match, so it must not change when <c>IlCallScan</c> does.</para>
/// <para><b>Controls.</b> Negative: a candidate that returns a wrong owner, or none, for one state machine is reported
/// by name. Positive: the uncached lookup compared with itself reports nothing. The main test also requires both
/// kinds of answer (an owner and <c>null</c>) to occur many times, so it cannot pass on an empty or one-sided set.</para>
/// <para><b>Maintenance.</b> If this fails after a change to <c>IlCallScan.SourceMethod</c>, the cache no longer gives
/// the lookup's answer: fix the cache, not this test. Change <see cref="UncachedSourceMethod"/> only when the
/// attribution rule itself is meant to change, and then in the same PR as the matching change to <c>IlCallScan</c>,
/// with the reason in both.</para>
/// </remarks>
public sealed class IlCallScanSourceMethodCacheTests
{
    private const BindingFlags Declared =
        BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    /// <summary>Not used for nested types (the answer for a type's own body is the body itself); any method will do.</summary>
    private static readonly MethodBase AnyMethod = typeof(IlCallScanSourceMethodCacheTests).GetMethod(nameof(AnyMethodTarget), Declared)!;

    /// <summary>
    /// Every nested type of the assemblies the IL guards scan: the BFF, <c>Spaarke.Core</c>, <c>Spaarke.Dataverse</c>, the onboarding job
    /// and this test assembly (its seeded-violation types are scanned by the guards' negative controls).
    /// </summary>
    private static readonly Lazy<IReadOnlyList<Type>> NestedBffTypes = new(() =>
        new[]
        {
            typeof(Program).Assembly,
            typeof(Spaarke.Core.Auth.AuthorizationService).Assembly,
            typeof(Spaarke.Dataverse.IGenericEntityService).Assembly,
            OnboardingJobHostAssembly.Value,
            typeof(IlCallScanSourceMethodCacheTests).Assembly,
        }
        .Distinct()
        .SelectMany(a => a.GetTypes())
        .Where(t => t.DeclaringType is not null)
        .ToList());

    /// <summary>The uncached lookup's answer for every nested BFF type, computed once for this class.</summary>
    private static readonly Lazy<IReadOnlyDictionary<Type, MethodBase?>> Lookup = new(() =>
        NestedBffTypes.Value.ToDictionary(t => t, UncachedSourceMethod));

    [Fact]
    public void SourceMethod_ForEveryNestedTypeTheGuardsScan_EqualsTheUncachedLookup()
    {
        var nested = NestedBffTypes.Value;

        var firstAsk = Mismatches(nested, t => IlCallScan.SourceMethod(t, AnyMethod));
        var cachedAsk = Mismatches(nested, t => IlCallScan.SourceMethod(t, AnyMethod));

        Assert.True(firstAsk.Count == 0, "SourceMethod differs from the uncached lookup for:\n" + string.Join("\n", firstAsk));
        Assert.True(cachedAsk.Count == 0, "SourceMethod (cached answer) differs from the uncached lookup for:\n" + string.Join("\n", cachedAsk));

        var owned = nested.Count(t => Lookup.Value[t] is not null);
        var unowned = nested.Count - owned;
        Assert.True(owned >= 500, $"Only {owned} nested types have a source-method owner; the comparison would prove little.");
        Assert.True(unowned >= 500, $"Only {unowned} nested types have no source-method owner; the comparison would prove little.");
    }

    [Fact]
    public void Mismatches_WhenACandidateReturnsTheWrongOwnerOrNone_ReportsThatType()
    {
        var owned = NestedBffTypes.Value.Where(t => Lookup.Value[t] is not null).Take(3).ToList();
        Assert.Equal(3, owned.Count);
        var (wrongOwner, noOwner, donor) = (owned[0], owned[1], owned[2]);

        var reported = Mismatches(
            NestedBffTypes.Value,
            t => t == wrongOwner ? Lookup.Value[donor]
                : t == noOwner ? null
                : Lookup.Value[t]);

        Assert.Equal(new[] { wrongOwner.FullName, noOwner.FullName }.OrderBy(n => n), reported.Select(r => r.Split(':')[0]).OrderBy(n => n));
    }

    [Fact]
    public void Mismatches_WhenTheCandidateIsTheUncachedLookup_ReportsNothing()
    {
        Assert.Empty(Mismatches(NestedBffTypes.Value, UncachedSourceMethod));
        Assert.Equal(NestedBffTypes.Value.Count, Lookup.Value.Count);
    }

    /// <summary>The nested types whose candidate answer differs from <see cref="UncachedSourceMethod"/>, as "type: candidate vs lookup".</summary>
    private static List<string> Mismatches(IEnumerable<Type> nested, Func<Type, MethodBase?> candidate) =>
        nested
            .Select(t => (Type: t, Got: candidate(t), Want: Lookup.Value[t]))
            .Where(x => !SameMethod(x.Got, x.Want))
            .Select(x => $"{x.Type.FullName}: {Describe(x.Got)} vs {Describe(x.Want)}")
            .ToList();

    private static bool SameMethod(MethodBase? a, MethodBase? b) =>
        a is null ? b is null : b is not null && a.HasSameMetadataDefinitionAs(b) && a.DeclaringType == b.DeclaringType;

    private static string Describe(MethodBase? m) => m is null ? "(none)" : $"{m.DeclaringType?.FullName}.{m.Name}";

    /// <summary>
    /// <c>IlCallScan.SourceMethod</c> as it was before the cache (master at 9c5d97d638), for a nested type: the
    /// outermost type's method whose <see cref="StateMachineAttribute"/> names the type's definition, else <c>null</c>.
    /// </summary>
    private static MethodBase? UncachedSourceMethod(Type caller)
    {
        var outermost = IlCallScan.Outermost(caller);
        if (caller == outermost)
        {
            return AnyMethod;
        }

        var stateMachine = caller.IsGenericType ? caller.GetGenericTypeDefinition() : caller;
        var owner = IlCallScan.WithNested(outermost)
            .SelectMany(t => t.GetMethods(Declared))
            .FirstOrDefault(m => m.GetCustomAttribute<StateMachineAttribute>()?.StateMachineType == stateMachine);

        return owner is not null && owner.DeclaringType == outermost ? owner : null;
    }

    private static void AnyMethodTarget()
    {
    }
}
