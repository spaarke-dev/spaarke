using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405b part 2: <see cref="IpRenewalCompletionIntake.RaiseAsync"/> checks a raise against IP's own row of the period and the engine's own
/// rows, app-only; the access check of the person who recorded the period is IP's own, before its gateway raises. So its callers are pinned here, read
/// from the COMPILED IL (<see cref="IlCallScan"/>), as <see cref="IpActionEntryCallerGuardTests"/> pins the creating Action's entry: no BFF method
/// outside <see cref="AllowedCallers"/> references it, whether as a call, a method group or a delegate.
/// <para><b>The allow-list holds two types.</b> IP's gateway to the engine (<see cref="RulesEngineIpGateway"/>): IP adds the method that calls it in its own
/// task, so this pin does not ask that the call exists yet. And <see cref="IpRenewalCorrectionIntake"/> (task 405ad), which the same gateway calls with the true
/// outcome of a period that was closed by mistake: it hands on the right, the period and the record of that raise, and the intake checks them against IP's own row
/// as it does every raise. Another caller is a uac-r2 review item.</para>
/// <para><b>Receivers.</b> A call through a subclass-typed receiver references the method itself, so it is seen. A call through an interface would
/// reference the interface's method, so the intake implements none and no BFF type derives from it (both pinned here).</para>
/// <para>Not visible to a scan: reflection, or a call assembled at run time.</para>
/// Enforced by: this IL scan (CI and the Stop hook), with must-fire controls (a call, a method group, a delegate, an awaited call in an async method, a
/// subclass-typed receiver, an interface bridge) and must-not-fire controls (the intake itself, a name only, an interface-typed caller).
/// </summary>
public sealed class IpRenewalCompletionIntakeCallerGuardTests
{
    private static readonly Type[] AllowedCallers = [typeof(RulesEngineIpGateway), typeof(IpRenewalCorrectionIntake)];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    /// <summary>The outermost types (not on <see cref="AllowedCallers"/>) that reference <see cref="IpRenewalCompletionIntake.RaiseAsync"/>.</summary>
    private static Type[] CallersOutside(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.ToArray())
            .Where(r => r.Target.DeclaringType == typeof(IpRenewalCompletionIntake) && r.Target.Name == nameof(IpRenewalCompletionIntake.RaiseAsync))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(t => !AllowedCallers.Contains(t))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

    [Fact(DisplayName = "405b part 2: no BFF method calls IpRenewalCompletionIntake.RaiseAsync except IP's gateway to the engine and the intake of a corrected period")]
    public void OnlyTheIpGateway_RaisesARenewalCompletion()
    {
        var outside = CallersOutside(BffTypes.Value);
        Assert.True(outside.Length == 0,
            "IpRenewalCompletionIntake.RaiseAsync is raised by IP's gateway after IP's own access check, or by the intake that gateway calls for a corrected period. Another caller needs uac-r2's review. Called by:\n"
            + string.Join("\n", outside.Select(o => o.FullName)));
        Assert.Contains(typeof(IpRenewalCompletionIntake), BffTypes.Value); // the scan reads the assembly the intake is in
        Assert.Empty(typeof(IpRenewalCompletionIntake).GetInterfaces());
        Assert.DoesNotContain(BffTypes.Value, t => t != typeof(IpRenewalCompletionIntake) && typeof(IpRenewalCompletionIntake).IsAssignableFrom(t));
    }

    [Fact(DisplayName = "405b part 2 controls: a call, a method group, a delegate, an async await, a subclass receiver and an interface bridge fire; the intake itself, a name only and an interface-typed caller do not")]
    public void TheCallerScan_MustFireAndMustNotFire()
    {
        foreach (var control in new[]
                 {
                     typeof(RenewalIntakeControlDirect), typeof(RenewalIntakeControlMethodGroup), typeof(RenewalIntakeControlDelegate),
                     typeof(RenewalIntakeControlAsync), typeof(RenewalIntakeControlSubclassReceiver), typeof(RenewalIntakeControlInterfaceBridge),
                 })
            Assert.Equal([control], CallersOutside(IlCallScan.WithNested(control)));

        foreach (var quiet in new[]
                 {
                     typeof(IpRenewalCompletionIntake), typeof(RenewalIntakeControlSubclass), typeof(RenewalIntakeControlNameOnly),
                     typeof(RenewalIntakeControlThroughTheInterface),
                 })
            Assert.Empty(CallersOutside(IlCallScan.WithNested(quiet)));
    }
}

/// <summary>MUST FIRE: a direct call.</summary>
internal static class RenewalIntakeControlDirect
{
    internal static Task<IpRenewalCompletionResult> Run(IpRenewalCompletionIntake intake, IpRenewalCompletion raise) => intake.RaiseAsync(raise, "c", CancellationToken.None);
}

/// <summary>MUST FIRE: the method as a method group.</summary>
internal static class RenewalIntakeControlMethodGroup
{
    internal static Func<IpRenewalCompletion, string, CancellationToken, Task<IpRenewalCompletionResult>> Run(IpRenewalCompletionIntake intake) => intake.RaiseAsync;
}

/// <summary>MUST FIRE: a call inside a lambda (a compiler-generated closure), later invoked.</summary>
internal static class RenewalIntakeControlDelegate
{
    internal static Func<Task<IpRenewalCompletionResult>> Run(IpRenewalCompletionIntake intake, IpRenewalCompletion raise) =>
        () => intake.RaiseAsync(raise, "c", CancellationToken.None);
}

/// <summary>MUST FIRE: an awaited call in an async method (the call sits in the compiler-generated state machine).</summary>
internal static class RenewalIntakeControlAsync
{
    internal static async Task<bool> Run(IpRenewalCompletionIntake intake, IpRenewalCompletion raise, CancellationToken ct) =>
        (await intake.RaiseAsync(raise, "c", ct).ConfigureAwait(false)).State == IpRenewalCompletionState.Enqueued;
}

/// <summary>MUST NOT FIRE: names the method without calling it.</summary>
internal static class RenewalIntakeControlNameOnly
{
    internal static string Run() => nameof(IpRenewalCompletionIntake.RaiseAsync);
}

/// <summary>A subclass of the intake that only passes its constructor through (MUST NOT FIRE by itself).</summary>
internal class RenewalIntakeControlSubclass(
    IGenericEntityService dataverse, EngineEventWriter writer, CompletionActionEnqueuer actions, RenewalMistakeStatements mistakes, RightNotice notices,
    IOptions<IpRenewalsOptions> options, ILogger<IpRenewalCompletionIntake> logger)
    : IpRenewalCompletionIntake(dataverse, writer, actions, mistakes, notices, options, logger);

/// <summary>MUST FIRE: a call through a subclass-typed receiver.</summary>
internal static class RenewalIntakeControlSubclassReceiver
{
    internal static Task<IpRenewalCompletionResult> Run(RenewalIntakeControlSubclass intake, IpRenewalCompletion raise) => intake.RaiseAsync(raise, "c", CancellationToken.None);
}

/// <summary>An interface a caller could raise through.</summary>
internal interface IRenewalIntakeControlRaise
{
    Task<IpRenewalCompletionResult> Raise(IpRenewalCompletion raise, CancellationToken ct);
}

/// <summary>MUST FIRE: a subclass bridging an interface to the intake (the type a call through an interface needs).</summary>
internal sealed class RenewalIntakeControlInterfaceBridge(
    IGenericEntityService dataverse, EngineEventWriter writer, CompletionActionEnqueuer actions, RenewalMistakeStatements mistakes, RightNotice notices,
    IOptions<IpRenewalsOptions> options, ILogger<IpRenewalCompletionIntake> logger)
    : RenewalIntakeControlSubclass(dataverse, writer, actions, mistakes, notices, options, logger), IRenewalIntakeControlRaise
{
    Task<IpRenewalCompletionResult> IRenewalIntakeControlRaise.Raise(IpRenewalCompletion raise, CancellationToken ct) => RaiseAsync(raise, "c", ct);
}

/// <summary>An interface-typed caller: it references the interface's method only (MUST NOT FIRE by itself; its bridge fires).</summary>
internal static class RenewalIntakeControlThroughTheInterface
{
    internal static Task<IpRenewalCompletionResult> Run(IRenewalIntakeControlRaise intake, IpRenewalCompletion raise) => intake.Raise(raise, CancellationToken.None);
}
