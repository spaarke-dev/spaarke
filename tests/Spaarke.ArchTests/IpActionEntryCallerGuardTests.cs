using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 412 (uac-r2 ruling 1): <see cref="IpActionEntry.RaiseAsync"/> checks the IP module's creating Action and its right
/// app-only and enqueues its evaluation; it never checks the user. The only access gate is IP's own: AppendTo on the right as the acting user,
/// checked before IP writes the Action. So a raise is exactly as trusted as its caller, and its callers are pinned here, read from the COMPILED
/// IL (<see cref="IlCallScan"/>): no BFF method outside <see cref="AllowedCallers"/> references <see cref="IpActionEntry.RaiseAsync"/>, whether as
/// a call, a method group or a delegate.
/// <para><b>The allow-list is empty in task 412.</b> It will hold exactly one pinned caller, added by IP task 062 with uac-r2's review: IP chose
/// shape B, so the expected entry is <c>Sprk.Bff.Api.Services.Ip.Engine.RulesEngineIpGateway</c> (the IP raise path, which runs in the request
/// after the as-user AppendTo check and the Action write; under shape A it would be an IP job handler instead). A future re-raise-only sweep
/// (it may only RE-RAISE existing app-created Actions that have no trusted run; it never creates Actions) needs its own entry, reviewed by uac-r2.
/// Whoever adds an entry tests that caller's as-user check (or, for the sweep, its re-raise-only selection) in the same change.</para>
/// <para>Not visible to a scan: reflection, or a call assembled at run time. Tests are outside the scan (it reads the BFF assembly only).</para>
/// Enforced by: this IL scan (CI and the Stop hook), with must-fire controls (a call, a method group, a delegate) and must-not-fire controls
/// (the entry point itself, a name only, a test caller).
/// </summary>
public sealed class IpActionEntryCallerGuardTests
{
    /// <summary>The BFF types allowed to call <see cref="IpActionEntry.RaiseAsync"/>. EMPTY until IP task 062 (see the class summary).</summary>
    private static readonly Type[] AllowedCallers = [];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    /// <summary>The outermost types (not on <see cref="AllowedCallers"/>) that reference <see cref="IpActionEntry.RaiseAsync"/>.</summary>
    private static Type[] CallersOutside(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .Where(r => r.Target.DeclaringType == typeof(IpActionEntry) && r.Target.Name == nameof(IpActionEntry.RaiseAsync))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(t => !AllowedCallers.Contains(t))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

    [Fact(DisplayName = "412 ruling 1: no BFF method calls IpActionEntry.RaiseAsync except the allow-list (empty until IP 062)")]
    public void OnlyTheAllowList_CallsTheIpEntryPoint()
    {
        var outside = CallersOutside(BffTypes.Value);
        Assert.True(outside.Length == 0,
            "IpActionEntry.RaiseAsync never checks the user: IP's AppendTo check as the acting user is the only gate. A caller is added to " +
            "AllowedCallers only with uac-r2's review and its as-user check tested. Called by:\n" + string.Join("\n", outside.Select(o => o.FullName)));
        Assert.Empty(AllowedCallers);
    }

    [Fact(DisplayName = "412 ruling 1 controls: a call, a method group and a delegate fire; the entry point itself, a name only and a test caller do not")]
    public void TheCallerScan_MustFireAndMustNotFire()
    {
        foreach (var control in new[] { typeof(IpEntryCallerControlDirect), typeof(IpEntryCallerControlMethodGroup), typeof(IpEntryCallerControlDelegate) })
            Assert.Equal([control], CallersOutside(IlCallScan.WithNested(control)));

        // Must not fire: the entry point (it never calls itself), a nameof, and the BFF scan never reads a test assembly.
        Assert.Empty(CallersOutside(IlCallScan.WithNested(typeof(IpActionEntry))));
        Assert.Empty(CallersOutside(IlCallScan.WithNested(typeof(IpEntryCallerControlNameOnly))));
        Assert.DoesNotContain(BffTypes.Value, t => t.Assembly != typeof(Program).Assembly);
        Assert.DoesNotContain(typeof(IpEntryCallerControlDirect), BffTypes.Value);
    }
}

/// <summary>MUST FIRE: a direct call.</summary>
internal static class IpEntryCallerControlDirect
{
    internal static Task<IpActionEntryResult> Run(IpActionEntry entry, Guid action, Guid right) =>
        entry.RaiseAsync(action, right, null, IpActionTrigger.Created, null, CancellationToken.None);
}

/// <summary>MUST FIRE: the method as a method group.</summary>
internal static class IpEntryCallerControlMethodGroup
{
    internal static Func<Guid, Guid, Guid?, IpActionTrigger, Guid?, CancellationToken, Task<IpActionEntryResult>> Run(IpActionEntry entry) => entry.RaiseAsync;
}

/// <summary>MUST FIRE: a call inside a lambda (a compiler-generated closure), later invoked.</summary>
internal static class IpEntryCallerControlDelegate
{
    internal static Func<Task<IpActionEntryResult>> Run(IpActionEntry entry, Guid action, Guid right) =>
        () => entry.RaiseAsync(action, right, null, IpActionTrigger.Confirmed, Guid.Empty, CancellationToken.None);
}

/// <summary>MUST NOT FIRE: names the method without calling it.</summary>
internal static class IpEntryCallerControlNameOnly
{
    internal static string Run() => nameof(IpActionEntry.RaiseAsync);
}
