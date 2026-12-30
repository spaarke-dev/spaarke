using System.Reflection;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 422 (unified-access-control-r2 condition K1, 2026-12-11): <see cref="AcceptHeldChangeService.AcceptAsync"/> writes a
/// person's accepted value app-only through the engine route and does NOT check the caller's access itself (task 404 D-404-6): it trusts the
/// <c>targetId</c> its caller authorized. So its only caller is the accept endpoint, <see cref="RulesEndpoints.AcceptHeldChange"/>, whose route filters
/// refuse non-internal callers and ask, as the caller, for Read on the held-change Task and Write on the target row. A second caller would write a
/// row nobody authorized.
/// </summary>
/// <remarks>
/// <para><b>Why IL.</b> <see cref="IlCallScan"/> reads compiled method references, so a call inside an async state machine, a lambda or a method group
/// counts, and a comment, a string or a <c>nameof</c> does not. The pin is by metadata identity of the handler method, so another method of
/// <see cref="RulesEndpoints"/> (a partial class shared by every Rules area) or a lambda inside it does not satisfy it.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over the <c>AcceptHeldChangeControl*</c> fixtures below.
/// Enforced by: this guard (ArchTests in CI and the Stop hook) and the remarks on <see cref="AcceptHeldChangeService"/>.</para>
/// </remarks>
public class AcceptHeldChangeCallerGuardTests
{
    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    /// <summary>The accept endpoint's handler: the one allowed caller.</summary>
    private static readonly MethodInfo Endpoint =
        typeof(RulesEndpoints).GetMethod(nameof(RulesEndpoints.AcceptHeldChange), BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new InvalidOperationException("RulesEndpoints.AcceptHeldChange is missing.");

    [Fact(DisplayName = "422 K1: only the accept endpoint (RulesEndpoints.AcceptHeldChange) calls AcceptHeldChangeService.AcceptAsync")]
    public void OnlyTheAcceptEndpoint_CallsTheAcceptance()
    {
        var callers = Callers(BffTypes.Value);
        var outside = callers.Where(c => !c.IsEndpoint).Select(c => c.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        Assert.True(outside.Length == 0,
            "AcceptHeldChangeService.AcceptAsync writes app-only and trusts the target row its caller authorized; only the accept endpoint, behind its "
            + "internal-caller, held-change Read and target Write filters, may call it (uac-r2 K1). Outside:\n" + string.Join("\n", outside));

        // The guard is armed: the endpoint itself is found calling it.
        Assert.Contains(callers, c => c.IsEndpoint);
    }

    [Fact(DisplayName = "422 K1 guard controls: a call from any other method fires (directly, in a lambda, as a method group, from a method named like the endpoint); naming it does not")]
    public void Detector_MustFireAndMustNotFire()
    {
        Type[] fire =
        [
            typeof(AcceptHeldChangeControlDirectCall), typeof(AcceptHeldChangeControlLambdaCall), typeof(AcceptHeldChangeControlMethodGroup),
            typeof(AcceptHeldChangeControlSameName),
        ];
        foreach (var type in fire)
            Assert.True(Callers(IlCallScan.WithNested(type)).Any(c => !c.IsEndpoint), type.Name + " must fire");

        Assert.Empty(Callers(IlCallScan.WithNested(typeof(AcceptHeldChangeControlNameOnly))));
    }

    private static IReadOnlyList<(string Name, bool IsEndpoint)> Callers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(AcceptHeldChangeService) && r.Target.Name == nameof(AcceptHeldChangeService.AcceptAsync)
                        && IlCallScan.Outermost(r.Caller) != typeof(AcceptHeldChangeService))
            .Select(r =>
            {
                var outermost = IlCallScan.Outermost(r.Caller);
                var source = IlCallScan.SourceMethod(r.Caller, r.CallerMethod);
                var isEndpoint = outermost == typeof(RulesEndpoints) && source is not null && source.HasSameMetadataDefinitionAs(Endpoint);
                return ($"{outermost.FullName}.{IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)}", isEndpoint);
            })
            .ToArray();
}

// Compiled control fixtures for AcceptHeldChangeCallerGuardTests.Detector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>MUST FIRE: a direct call outside the endpoint.</summary>
internal static class AcceptHeldChangeControlDirectCall
{
    internal static Task<FieldWriteResult> Run(AcceptHeldChangeService service) =>
        service.AcceptAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, CancellationToken.None);
}

/// <summary>MUST FIRE: a call inside a lambda.</summary>
internal static class AcceptHeldChangeControlLambdaCall
{
    internal static Func<Task<FieldWriteResult>> Run(AcceptHeldChangeService service, Guid heldChange, Guid target, Guid person) =>
        () => service.AcceptAsync(heldChange, target, person, null, CancellationToken.None);
}

/// <summary>MUST FIRE: the method as a method group (a delegate handed elsewhere).</summary>
internal static class AcceptHeldChangeControlMethodGroup
{
    internal static Func<Guid, Guid, Guid, string?, CancellationToken, Task<FieldWriteResult>> Run(AcceptHeldChangeService service) => service.AcceptAsync;
}

/// <summary>MUST FIRE: a method with the endpoint's name on another type (the pin is the handler's metadata identity, not its name).</summary>
internal static class AcceptHeldChangeControlSameName
{
    internal static Task<FieldWriteResult> AcceptHeldChange(AcceptHeldChangeService service, Guid heldChange, Guid target, Guid person) =>
        service.AcceptAsync(heldChange, target, person, null, CancellationToken.None);
}

/// <summary>MUST NOT FIRE: only names the method and its codes.</summary>
internal static class AcceptHeldChangeControlNameOnly
{
    internal static string Name() => nameof(AcceptHeldChangeService.AcceptAsync) + AcceptHeldChangeService.HeldChangeStaleCode;
}
