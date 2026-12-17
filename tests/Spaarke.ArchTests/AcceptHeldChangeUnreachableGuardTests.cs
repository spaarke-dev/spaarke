using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.DI;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 413a-3 (unified-access-control-r2 ruling on F1-4, 2026-12-11): the held-change acceptance
/// (<c>AcceptHeldChangeService.AcceptAsync</c>) has no production path today, and must not get one without two preconditions. A recalculation
/// rollback leaves open the held changes its run's apply raised (no decline path exists), so accepting one later would write the rolled-back
/// value; and a held change can outlive the value it was raised against.
/// </summary>
/// <remarks>
/// <para><b>What is pinned.</b> The acceptance's only caller is the accept endpoint (<see cref="AcceptHeldChangeCallerGuardTests"/>, 422 K1), and
/// that route is mapped only when <see cref="RulesModule.AddUpdateFieldOutcomeHandler"/> ran
/// (<c>RulesFieldOutcomesEndpoints.RegisterFieldOutcomesRoutes</c>). So this guard pins that NO method of the BFF assembly calls
/// <see cref="RulesModule.AddUpdateFieldOutcomeHandler"/>: no route maps the acceptance and nothing reaches it outside tests (BootedBff and the
/// accept-route auth tests call it from test assemblies, which are not scanned). The task that adds the call (413a-4 / 405) ships the two
/// preconditions in <see cref="Preconditions"/> with it and changes this guard in the same change.</para>
/// <para><b>No way around the gate (uac-r2 pass 2 F3).</b> The route could be mapped without the gate: <c>MapPost(..., RulesEndpoints.AcceptHeldChange)</c>
/// anywhere else (which would also skip the route's auth filters), or the marker the route checks
/// (<see cref="RulesModule.UpdateFieldOutcomeHandlerRegistered"/>) registered directly. So the guard also fails on any reference to the
/// handler outside <c>RegisterFieldOutcomesRoutes</c>, and on any reference to the marker (a method on it, a generic argument such as
/// <c>AddSingleton&lt;Marker&gt;</c>, a <c>typeof</c>) outside its two known sites, <see cref="RulesModule.AddUpdateFieldOutcomeHandler"/> and
/// <c>RegisterFieldOutcomesRoutes</c>. Pinned by metadata identity, not by name.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> and <see cref="BypassDetectors_MustFireAndMustNotFire"/> run the same
/// detectors over the <c>AcceptHeldChangeGateControl*</c> fixtures below. Enforced by: this guard (ArchTests in CI and the Stop hook) and the notes of task 413a-3, section 13.</para>
/// </remarks>
public class AcceptHeldChangeUnreachableGuardTests
{
    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    /// <summary>The preconditions binding on the first production caller of the acceptance (uac-r2, 2026-12-11; pre-master rulings 2026-12-13).</summary>
    internal const string Preconditions =
        "The first production caller of the held-change acceptance (RulesModule.AddUpdateFieldOutcomeHandler, which maps the accept route) must ship, "
        + "in the same change, an accept path that REFUSES (1) a held change whose run belongs to a recalculation change set in a rolled-back state, "
        + "and (2) a held change whose field's current value or engine stamp no longer matches what the held change was raised against "
        + "(uac-r2 ruling on 413a-3 F1-4; notes/task-413a-3-compute-apply-rollback.md section 13). "
        + "(3) The accept path refuses a run of a rolled-back change set: RollbackService leaves those held changes open, and that refusal is NOT "
        + "built yet (uac-r2 pre-master ruling 2026-12-13). "
        + "(4) Unlock condition: field security on the engine columns (Q-305-2) or the 413c token must exist before AddUpdateFieldOutcomeHandler is "
        + "registered in production (uac-r2 pre-master ruling 2026-12-13). Then update this guard.";

    [Fact(DisplayName = "413a-3 F1-4: nothing in the BFF calls AddUpdateFieldOutcomeHandler, so the held-change acceptance has no production path")]
    public void NothingInTheBff_MapsTheAcceptRoute()
    {
        var callers = Callers(BffTypes.Value);

        Assert.True(callers.Length == 0, Preconditions + " Callers:\n" + string.Join("\n", callers));
    }

    [Fact(DisplayName = "413a-3 F1-4 guard controls: a call to AddUpdateFieldOutcomeHandler fires (directly, in a lambda, as a method group); naming it does not")]
    public void Detector_MustFireAndMustNotFire()
    {
        Type[] fire = [typeof(AcceptHeldChangeGateControlDirectCall), typeof(AcceptHeldChangeGateControlLambdaCall), typeof(AcceptHeldChangeGateControlMethodGroup)];
        foreach (var type in fire)
            Assert.True(Callers(IlCallScan.WithNested(type)).Length > 0, type.Name + " must fire");

        Assert.Empty(Callers(IlCallScan.WithNested(typeof(AcceptHeldChangeGateControlNameOnly))));
    }

    private const BindingFlags Statics = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly MethodInfo Handler = typeof(RulesEndpoints).GetMethod(nameof(RulesEndpoints.AcceptHeldChange), Statics)
        ?? throw new InvalidOperationException("RulesEndpoints.AcceptHeldChange is missing.");

    private static readonly MethodInfo RouteRegistration = typeof(RulesEndpoints).GetMethod("RegisterFieldOutcomesRoutes", Statics)
        ?? throw new InvalidOperationException("RulesEndpoints.RegisterFieldOutcomesRoutes is missing.");

    private static readonly MethodInfo Gate = typeof(RulesModule).GetMethod(nameof(RulesModule.AddUpdateFieldOutcomeHandler), Statics)
        ?? throw new InvalidOperationException("RulesModule.AddUpdateFieldOutcomeHandler is missing.");

    [Fact(DisplayName = "413a-3 F1-4 / pass 2 F3: the accept handler is referenced only where its route is mapped behind the gate")]
    public void TheAcceptHandler_IsReferencedOnlyBehindTheGate()
    {
        var all = HandlerReferences(BffTypes.Value);
        var outside = all.Where(r => !r.Allowed).Select(r => r.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        Assert.True(outside.Length == 0, Preconditions + " The accept handler is referenced outside RegisterFieldOutcomesRoutes:\n" + string.Join("\n", outside));
        Assert.Contains(all, r => r.Allowed); // armed: the route registration is found mapping it
    }

    [Fact(DisplayName = "413a-3 F1-4 / pass 2 F3: the accept route's marker is referenced only at its two known sites")]
    public void TheMarker_IsReferencedOnlyAtItsTwoSites()
    {
        var all = MarkerReferences(BffTypes.Value);
        var outside = all.Where(r => !r.Allowed).Select(r => r.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        Assert.True(outside.Length == 0, Preconditions + " The marker is referenced outside AddUpdateFieldOutcomeHandler and RegisterFieldOutcomesRoutes:\n"
            + string.Join("\n", outside));
        Assert.Equal(2, all.Where(r => r.Allowed).Select(r => r.Name).Distinct(StringComparer.Ordinal).Count()); // armed: both sites found
    }

    [Fact(DisplayName = "413a-3 pass 2 F3 guard controls: mapping the handler elsewhere, or registering or naming the marker's type, fires; nameof does not")]
    public void BypassDetectors_MustFireAndMustNotFire()
    {
        Assert.True(HandlerReferences(IlCallScan.WithNested(typeof(AcceptHeldChangeGateControlMapsTheHandler))).Any(r => !r.Allowed),
            nameof(AcceptHeldChangeGateControlMapsTheHandler) + " must fire");
        foreach (var type in new[] { typeof(AcceptHeldChangeGateControlRegistersTheMarker), typeof(AcceptHeldChangeGateControlTypeofTheMarker) })
            Assert.True(MarkerReferences(IlCallScan.WithNested(type)).Any(r => !r.Allowed), type.Name + " must fire");

        var nameOnly = IlCallScan.WithNested(typeof(AcceptHeldChangeGateControlNameOnly)).ToArray();
        Assert.Empty(HandlerReferences(nameOnly));
        Assert.Empty(MarkerReferences(nameOnly));
    }

    private static bool IsSite(Type caller, MethodBase callerMethod, params MethodInfo[] sites)
    {
        var source = IlCallScan.SourceMethod(caller, callerMethod);
        return source is not null && sites.Any(site => IlCallScan.Outermost(caller) == site.DeclaringType && source.HasSameMetadataDefinitionAs(site));
    }

    private static string NameOf(Type caller, MethodBase callerMethod) =>
        $"{IlCallScan.Outermost(caller).FullName}.{IlCallScan.SourceMethodName(caller, callerMethod)}";

    private static (string Name, bool Allowed)[] HandlerReferences(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.HasSameMetadataDefinitionAs(Handler))
            .Select(r => (NameOf(r.Caller, r.CallerMethod), IsSite(r.Caller, r.CallerMethod, RouteRegistration)))
            .ToArray();

    private static (string Name, bool Allowed)[] MarkerReferences(IEnumerable<Type> types)
    {
        var list = types.ToList();
        var methods = IlCallScan.MethodReferences(list)
            .Where(r => Mentions(r.Target.DeclaringType) || (r.Target is MethodInfo { IsGenericMethod: true } m && m.GetGenericArguments().Any(Mentions)))
            .Select(r => (r.Caller, r.CallerMethod));
        var typeRefs = IlCallScan.TypeReferences(list).Where(r => Mentions(r.Target)).Select(r => (r.Caller, r.CallerMethod));
        return methods.Concat(typeRefs)
            .Where(r => r.Caller != typeof(RulesModule.UpdateFieldOutcomeHandlerRegistered))
            .Select(r => (NameOf(r.Caller, r.CallerMethod), IsSite(r.Caller, r.CallerMethod, Gate, RouteRegistration)))
            .ToArray();
    }

    private static bool Mentions(Type? type) =>
        type is not null
        && (type == typeof(RulesModule.UpdateFieldOutcomeHandlerRegistered)
            || (type.IsGenericType && type.GetGenericArguments().Any(Mentions))
            || (type.HasElementType && Mentions(type.GetElementType())));

    private static string[] Callers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(RulesModule) && r.Target.Name == nameof(RulesModule.AddUpdateFieldOutcomeHandler))
            .Select(r => $"{IlCallScan.Outermost(r.Caller).FullName}.{IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
}

// Compiled control fixtures for AcceptHeldChangeUnreachableGuardTests.Detector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>MUST FIRE: a direct call.</summary>
internal static class AcceptHeldChangeGateControlDirectCall
{
    internal static IServiceCollection Run(IServiceCollection services) => services.AddUpdateFieldOutcomeHandler();
}

/// <summary>MUST FIRE: a call inside a lambda.</summary>
internal static class AcceptHeldChangeGateControlLambdaCall
{
    internal static Action Run(IServiceCollection services) => () => services.AddUpdateFieldOutcomeHandler();
}

/// <summary>MUST FIRE: the method as a method group.</summary>
internal static class AcceptHeldChangeGateControlMethodGroup
{
    internal static Func<IServiceCollection, IServiceCollection> Run() => RulesModule.AddUpdateFieldOutcomeHandler;
}

/// <summary>MUST FIRE (pass 2 F3): the accept handler mapped somewhere else, without the gate or the route's auth filters.</summary>
internal static class AcceptHeldChangeGateControlMapsTheHandler
{
    internal static object Run(IEndpointRouteBuilder routes)
    {
        Delegate handler = RulesEndpoints.AcceptHeldChange;
        return routes.MapPost("/elsewhere/{targetId:guid}/{heldChangeId:guid}", handler);
    }
}

/// <summary>MUST FIRE (pass 2 F3): the route's marker registered directly.</summary>
internal static class AcceptHeldChangeGateControlRegistersTheMarker
{
    internal static IServiceCollection Run(IServiceCollection services) => services.AddSingleton<RulesModule.UpdateFieldOutcomeHandlerRegistered>();
}

/// <summary>MUST FIRE (pass 2 F3): the marker's type named by <c>typeof</c>.</summary>
internal static class AcceptHeldChangeGateControlTypeofTheMarker
{
    internal static IServiceCollection Run(IServiceCollection services) => services.AddSingleton(typeof(RulesModule.UpdateFieldOutcomeHandlerRegistered));
}

/// <summary>MUST NOT FIRE: only names the gate, the handler and the marker.</summary>
internal static class AcceptHeldChangeGateControlNameOnly
{
    internal static string Name() =>
        nameof(RulesModule.AddUpdateFieldOutcomeHandler) + nameof(RulesEndpoints.AcceptHeldChange) + nameof(RulesModule.UpdateFieldOutcomeHandlerRegistered);
}
