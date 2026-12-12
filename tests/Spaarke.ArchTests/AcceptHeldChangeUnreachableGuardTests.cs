using Microsoft.Extensions.DependencyInjection;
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
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over the <c>AcceptHeldChangeGateControl*</c>
/// fixtures below. Enforced by: this guard (ArchTests in CI and the Stop hook) and the notes of task 413a-3, section 13.</para>
/// </remarks>
public class AcceptHeldChangeUnreachableGuardTests
{
    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    /// <summary>The preconditions binding on the first production caller of the acceptance (uac-r2, 2026-12-11).</summary>
    internal const string Preconditions =
        "The first production caller of the held-change acceptance (RulesModule.AddUpdateFieldOutcomeHandler, which maps the accept route) must ship, "
        + "in the same change, an accept path that REFUSES (1) a held change whose run belongs to a recalculation change set in a rolled-back state, "
        + "and (2) a held change whose field's current value or engine stamp no longer matches what the held change was raised against "
        + "(uac-r2 ruling on 413a-3 F1-4; notes/task-413a-3-compute-apply-rollback.md section 13). Then update this guard.";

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

/// <summary>MUST NOT FIRE: only names the method.</summary>
internal static class AcceptHeldChangeGateControlNameOnly
{
    internal static string Name() => nameof(RulesModule.AddUpdateFieldOutcomeHandler);
}
