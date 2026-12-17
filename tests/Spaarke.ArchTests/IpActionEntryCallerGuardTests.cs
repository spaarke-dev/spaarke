using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 412 (uac-r2 ruling 1): <see cref="IpActionEntry.RaiseAsync"/> checks the IP module's creating Action and its right
/// app-only and enqueues its evaluation; it never checks the user. The only access gate is IP's own: AppendTo on the right as the acting user,
/// checked before IP writes the Action. So a raise is exactly as trusted as its caller, and its callers are pinned here, read from the COMPILED
/// IL (<see cref="IlCallScan"/>): no BFF method outside <see cref="AllowedCallers"/> references <see cref="IpActionEntry.RaiseAsync"/>, whether as
/// a call, a method group or a delegate.
/// <para><b>The allow-list holds exactly one pinned caller</b> (IP task 062, with uac-r2's review): IP chose shape B, so it is
/// <see cref="RulesEngineIpGateway"/> (<c>Sprk.Bff.Api.Services.Ip.Engine</c>), the IP raise path, which runs in the request after the as-user
/// AppendTo check and the Action write (<c>IpCreatingActionRaiser</c>, whose own callers <c>IpCreatingActionWriterGuardTests</c> pins). It landed
/// empty in task 412. A future re-raise-only sweep
/// (it may only RE-RAISE existing app-created Actions that have no trusted run; it never creates Actions) needs its own entry, reviewed by
/// uac-r2. Whoever adds an entry tests that caller's as-user check (or, for the sweep, its selection) in the same change.</para>
/// <para><b>Before a sweep is added to <see cref="AllowedCallers"/></b> (uac-r2's amended criterion, pass 1), its path must also require:
/// (a) a positive IP marker: IP's deterministic creating-Action id recomputed from (right, trigger) and matched, or a field-secured IP marker;
/// (b) <c>modifiedby</c> the application and <c>modifiedonbehalfby</c> empty; (c) an active right and an active filing type (the entry point
/// checks neither row's state).</para>
/// <para><b>Receivers.</b> A call through a subclass-typed receiver references <see cref="IpActionEntry.RaiseAsync"/> itself, so it is seen.
/// A call through an interface would reference the interface's method instead, so the entry point implements no interface and no BFF type
/// derives from it (both pinned here): an interface could then only be bridged by a type whose own body calls the method, and the scan sees
/// that bridge (uac-r2 pass 1 F3-1).</para>
/// <para>Not visible to a scan: reflection, or a call assembled at run time. Tests are outside the scan (it reads the BFF assembly only).</para>
/// Enforced by: this IL scan (CI and the Stop hook), with must-fire controls (a call, a method group, a delegate, an awaited call in an async
/// method, a subclass-typed receiver, an interface bridge) and must-not-fire controls (the entry point itself, a name only, a test caller).
/// </summary>
public sealed class IpActionEntryCallerGuardTests
{
    /// <summary>
    /// The BFF types allowed to call <see cref="IpActionEntry.RaiseAsync"/>: <see cref="RulesEngineIpGateway"/> only (IP task 062; see the class
    /// summary). It is the sole caller: the IP raiser reaches the engine only through it. A sweep entry
    /// needs (a) a positive IP marker, (b) <c>modifiedby</c> the application with <c>modifiedonbehalfby</c> empty, and (c) an active right and
    /// filing type, each tested, before it is added here.
    /// </summary>
    private static readonly Type[] AllowedCallers = [typeof(RulesEngineIpGateway)];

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

    [Fact(DisplayName = "412 ruling 1: no BFF method calls IpActionEntry.RaiseAsync except the allow-list (the one engine-backed IP gateway, IP 062)")]
    public void OnlyTheAllowList_CallsTheIpEntryPoint()
    {
        var outside = CallersOutside(BffTypes.Value);
        Assert.True(outside.Length == 0,
            "IpActionEntry.RaiseAsync never checks the user: IP's AppendTo check as the acting user is the only gate. A caller is added to " +
            "AllowedCallers only with uac-r2's review and its as-user check tested. Called by:\n" + string.Join("\n", outside.Select(o => o.FullName)));
        Assert.Equal([typeof(RulesEngineIpGateway)], AllowedCallers);

        // The entry is live, not stale: the unfiltered scan does see the gateway call the entry point, and sees nothing else (IP 062: ONE caller).
        var all = IlCallScan.MethodReferences(BffTypes.Value.ToArray())
            .Where(r => r.Target.DeclaringType == typeof(IpActionEntry) && r.Target.Name == nameof(IpActionEntry.RaiseAsync))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct()
            .ToArray();
        Assert.Equal([typeof(RulesEngineIpGateway)], all);

        // A call through an interface would not reference RaiseAsync, and a subclass could override it: neither exists in the BFF.
        Assert.Empty(typeof(IpActionEntry).GetInterfaces());
        Assert.DoesNotContain(BffTypes.Value, t => t != typeof(IpActionEntry) && typeof(IpActionEntry).IsAssignableFrom(t));
    }

    [Fact(DisplayName = "412 ruling 1 controls: a call, a method group, a delegate, an async await, a subclass receiver and an interface bridge fire; the entry point itself, a name only and a test caller do not")]
    public void TheCallerScan_MustFireAndMustNotFire()
    {
        foreach (var control in new[]
                 {
                     typeof(IpEntryCallerControlDirect), typeof(IpEntryCallerControlMethodGroup), typeof(IpEntryCallerControlDelegate),
                     typeof(IpEntryCallerControlAsync), typeof(IpEntryCallerControlSubclassReceiver), typeof(IpEntryCallerControlInterfaceBridge),
                 })
            Assert.Equal([control], CallersOutside(IlCallScan.WithNested(control)));

        // The subclass itself (it only passes its constructor through) and the interface-typed caller do not reference RaiseAsync: the
        // bridge above is what the scan sees, and the pins above keep the BFF from needing one.
        Assert.Empty(CallersOutside(IlCallScan.WithNested(typeof(IpEntryControlSubclass))));
        Assert.Empty(CallersOutside(IlCallScan.WithNested(typeof(IpEntryCallerControlThroughTheInterface))));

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

/// <summary>MUST FIRE: an awaited call in an async method (the shape IP's gateway will use; the call sits in the compiler-generated state machine).</summary>
internal static class IpEntryCallerControlAsync
{
    internal static async Task<bool> Run(IpActionEntry entry, Guid action, Guid right, Guid actor, CancellationToken ct)
    {
        var result = await entry.RaiseAsync(action, right, null, IpActionTrigger.Created, actor, ct).ConfigureAwait(false);
        return result.State == IpActionEntryState.Enqueued;
    }
}

/// <summary>A subclass of the entry point that only passes its constructor through (MUST NOT FIRE by itself).</summary>
internal class IpEntryControlSubclass(IGenericEntityService dataverse, RunRecorder runs, JobSubmissionService jobs, TimeProvider time, ILogger<IpActionEntry> logger)
    : IpActionEntry(dataverse, runs, jobs, time, logger);

/// <summary>MUST FIRE: a call through a subclass-typed receiver.</summary>
internal static class IpEntryCallerControlSubclassReceiver
{
    internal static Task<IpActionEntryResult> Run(IpEntryControlSubclass entry, Guid action, Guid right) =>
        entry.RaiseAsync(action, right, null, IpActionTrigger.Created, null, CancellationToken.None);
}

/// <summary>An interface a caller could raise through.</summary>
internal interface IIpEntryControlRaise
{
    Task<IpActionEntryResult> Raise(Guid action, Guid right, CancellationToken ct);
}

/// <summary>MUST FIRE: a subclass bridging an interface to the entry point (the type a call through an interface needs).</summary>
internal sealed class IpEntryCallerControlInterfaceBridge(
    IGenericEntityService dataverse, RunRecorder runs, JobSubmissionService jobs, TimeProvider time, ILogger<IpActionEntry> logger)
    : IpEntryControlSubclass(dataverse, runs, jobs, time, logger), IIpEntryControlRaise
{
    Task<IpActionEntryResult> IIpEntryControlRaise.Raise(Guid action, Guid right, CancellationToken ct) =>
        RaiseAsync(action, right, null, IpActionTrigger.Confirmed, null, ct);
}

/// <summary>An interface-typed caller: it references the interface's method only (MUST NOT FIRE by itself; its bridge fires).</summary>
internal static class IpEntryCallerControlThroughTheInterface
{
    internal static Task<IpActionEntryResult> Run(IIpEntryControlRaise entry, Guid action, Guid right) => entry.Raise(action, right, CancellationToken.None);
}
