using System.Runtime.CompilerServices;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S4): what a gateway says the rules engine takes
/// (<see cref="IpRulesEngineCapabilities"/>) is what it does take. Read from the compiled IL:
/// <list type="bullet">
/// <item><b>Decided when compiled.</b> The getter of <c>Capabilities</c> holds constants only: no field, no call, no branch.</item>
/// <item><b>True only when taken.</b> <c>TakesNotPayable</c> needs <c>RaisePeriodNotPayableAsync</c>, and <c>TakesClosedByMistake</c> needs both
/// <c>RaiseClosedByMistakeAsync</c> and <c>RaisePeriodCompletedAsync</c>, to call the engine (a method of <c>Services.Rules</c>, in the raise's own body) and to
/// name no answer that ends in <c>_not_taken</c>. <c>TakesReinstatement</c> needs the same of <c>RaiseReinstatementAsync</c>; the change that sets it is the one that
/// completes rules-engine task 405d.</item>
/// <item><b>No raise to show it.</b> <c>TakesDecisionChange</c> stands for conditions outside this code (notes/release-order.md, "Before TakesDecisionChange"): it is false
/// in every gateway, and the change that sets it edits this test.</item>
/// <item><b>By its own entry.</b> <c>TakesClosedByMistake</c> also needs <c>RaiseClosedByMistakeAsync</c> to call
/// <see cref="IpRenewalCorrectionIntake.RaiseAsync"/>; another entry of the engine is not enough.</item>
/// <item><b>The gateway without an engine</b> takes nothing.</item>
/// <item><b>Nothing else says so.</b> The server has these two gateways and no third, and no other code makes or changes an answer, so no setting, environment
/// value or hook in the product can turn one on. A test's own gateway lives in the test assembly.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire and must-not-fire controls. Not covered: whether the engine does the right thing with a
/// raise, which is the engine's tests' to show.
/// </summary>
public sealed class IpEngineCapabilityGuardTests
{
    private const string EngineNamespace = "Sprk.Bff.Api.Services.Rules.";
    private const string NotTaken = "_not_taken";

    /// <summary>The value a gateway answers. No constructor runs: the getter holds constants only, which <see cref="TheAnswer_IsDecidedWhenCompiled"/> pins.</summary>
    private static IpRulesEngineCapabilities Of(Type gateway) => ((IIpRulesEngineGateway)RuntimeHelpers.GetUninitializedObject(gateway)).Capabilities;

    private static readonly OpCode[] ConstantOnly =
    [
        OpCodes.Nop, OpCodes.Ldc_I4_0, OpCodes.Ldc_I4_1, OpCodes.Ret, OpCodes.Stloc_0, OpCodes.Ldloc_0, OpCodes.Ldloca_S, OpCodes.Initobj, OpCodes.Br_S,
    ];

    /// <summary>The instructions of <paramref name="gateway"/>'s getter that are not a constant or the value's own constructor.</summary>
    private static List<string> NotConstant(Type gateway)
    {
        using var module = ModuleDefinition.ReadModule(gateway.Assembly.Location);
        var getter = module.GetType(gateway.FullName!.Replace('+', '/')).Methods.Single(m => m.Name == "get_" + nameof(IIpRulesEngineGateway.Capabilities));
        return getter.Body.Instructions
            .Where(i => !ConstantOnly.Contains(i.OpCode)
                        && !(i.OpCode == OpCodes.Newobj && i.Operand is MethodReference c && c.DeclaringType.Name == nameof(IpRulesEngineCapabilities)))
            .Select(i => i.ToString()).ToList();
    }

    /// <summary>Whether <paramref name="raise"/> of <paramref name="gateway"/> hands its raise to the engine.</summary>
    private static bool Takes(Type gateway, string raise)
    {
        var types = IlCallScan.WithNested(gateway).ToArray();
        bool Mine(Type caller, System.Reflection.MethodBase method) => IlCallScan.SourceMethodName(caller, method) == raise;

        return IlCallScan.MethodReferences(types).Any(r => Mine(r.Caller, r.CallerMethod)
                                                           && r.Target.DeclaringType?.FullName?.StartsWith(EngineNamespace, StringComparison.Ordinal) == true)
               && !IlCallScan.StringLoads(types).Any(s => Mine(s.Caller, s.CallerMethod) && s.Value.EndsWith(NotTaken, StringComparison.Ordinal));
    }

    /// <summary>Whether <paramref name="raise"/> of <paramref name="gateway"/> calls the engine's entry for a period that was closed by mistake.</summary>
    private static bool CallsTheCorrectionIntake(Type gateway, string raise) =>
        IlCallScan.MethodReferences(IlCallScan.WithNested(gateway).ToArray()).Any(r =>
            IlCallScan.SourceMethodName(r.Caller, r.CallerMethod) == raise
            && r.Target.DeclaringType == typeof(IpRenewalCorrectionIntake) && r.Target.Name == nameof(IpRenewalCorrectionIntake.RaiseAsync));

    private static List<string> Problems(Type gateway, IpRulesEngineCapabilities says)
    {
        var problems = new List<string>();
        void Needs(bool capability, string name, params string[] raises) => problems.AddRange(
            raises.Where(r => capability && !Takes(gateway, r)).Select(r => $"{gateway.Name} says {name}, and {r} does not hand its raise to the engine"));

        Needs(says.TakesNotPayable, nameof(says.TakesNotPayable), nameof(IIpRulesEngineGateway.RaisePeriodNotPayableAsync));
        Needs(says.TakesClosedByMistake, nameof(says.TakesClosedByMistake),
            nameof(IIpRulesEngineGateway.RaiseClosedByMistakeAsync), nameof(IIpRulesEngineGateway.RaisePeriodCompletedAsync));
        if (says.TakesClosedByMistake && !CallsTheCorrectionIntake(gateway, nameof(IIpRulesEngineGateway.RaiseClosedByMistakeAsync)))
        {
            problems.Add($"{gateway.Name} says {nameof(says.TakesClosedByMistake)}, and {nameof(IIpRulesEngineGateway.RaiseClosedByMistakeAsync)} does not call "
                         + $"{nameof(IpRenewalCorrectionIntake)}.{nameof(IpRenewalCorrectionIntake.RaiseAsync)}");
        }

        Needs(says.TakesReinstatement, nameof(says.TakesReinstatement), nameof(IIpRulesEngineGateway.RaiseReinstatementAsync));
        if (says.TakesDecisionChange)
            problems.Add($"{gateway.Name} says {nameof(says.TakesDecisionChange)}: the change that meets its conditions in notes/release-order.md edits this test");
        return problems;
    }

    [Fact(DisplayName = "IP engine capabilities: each gateway's answer is decided when it is compiled")]
    public void TheAnswer_IsDecidedWhenCompiled()
    {
        Assert.Equal(Gateways.OrderBy(t => t.Name, StringComparer.Ordinal), typeof(IIpRulesEngineGateway).Assembly.GetTypes()
            .Where(t => t is { IsInterface: false } && t.IsAssignableTo(typeof(IIpRulesEngineGateway))).OrderBy(t => t.Name, StringComparer.Ordinal));
        foreach (var gateway in Gateways)
            Assert.Empty(NotConstant(gateway));
    }

    private static readonly Type[] Gateways = [typeof(RulesEngineIpGateway), typeof(NoEngineGateway)];

    /// <summary>What else of <paramref name="types"/> could answer: a type that is a gateway too, and code that makes or changes an answer outside
    /// <paramref name="gateways"/>' own getters.</summary>
    private static List<string> OtherAnswers(IEnumerable<Type> types, Type[] gateways)
    {
        var all = types.ToArray();
        var problems = all.Where(t => t.IsClass && typeof(IIpRulesEngineGateway).IsAssignableFrom(t) && !gateways.Contains(t)).Select(t => $"{t.FullName} is a gateway too").ToList();
        problems.AddRange(IlCallScan.MethodReferences(all)
            .Where(r => r.Target.DeclaringType == typeof(IpRulesEngineCapabilities) && (r.Target.IsConstructor || r.Target.Name.StartsWith("set_", StringComparison.Ordinal)))
            .Where(r => r.Caller != typeof(IpRulesEngineCapabilities)
                        && !(gateways.Contains(r.Caller) && r.CallerMethod.Name == "get_" + nameof(IIpRulesEngineGateway.Capabilities)))
            .Select(r => $"{r.Caller.FullName}.{r.CallerMethod.Name} makes or changes an answer"));
        return problems;
    }

    [Fact(DisplayName = "IP engine capabilities: the server has the two gateways, and nothing else makes or changes an answer")]
    public void NothingElseAnswers()
    {
        var problems = OtherAnswers(typeof(Program).Assembly.GetTypes(), Gateways);
        Assert.True(problems.Count == 0, "What the engine takes is said by the gateways, when they are compiled:\n  " + string.Join("\n  ", problems));
        Assert.All(Gateways, g => Assert.True(g.IsSealed));
    }

    [Fact(DisplayName = "IP engine capabilities control: a third gateway, an answer from a setting and a changed one fire; the gateways' own getters do not")]
    public void NothingElseAnswers_Fires()
    {
        var problems = OtherAnswers(IlCallScan.WithNested(typeof(IpCapabilityControlTaking)).Concat(IlCallScan.WithNested(typeof(IpCapabilityControlHooks))), []);
        Assert.Contains(problems, p => p.EndsWith($"{nameof(IpCapabilityControlTaking)} is a gateway too", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains($"{nameof(IpCapabilityControlHooks)}.{nameof(IpCapabilityControlHooks.FromASetting)} ", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains($"{nameof(IpCapabilityControlHooks)}.{nameof(IpCapabilityControlHooks.Changed)} ", StringComparison.Ordinal));
        Assert.Empty(OtherAnswers(IlCallScan.WithNested(typeof(IpCapabilityControlTaking)), [typeof(IpCapabilityControlTaking)]));
    }

    [Fact(DisplayName = "IP engine capabilities: one is true only when the gateway hands that raise to the engine; the gateway without an engine takes nothing")]
    public void ACapabilityIsTrue_OnlyWhenTheRaiseIsTaken()
    {
        Assert.Equal(default, Of(typeof(NoEngineGateway)));
        var problems = Problems(typeof(RulesEngineIpGateway), Of(typeof(RulesEngineIpGateway)));
        Assert.True(problems.Count == 0, "A capability is set in the change that makes the gateway take the raise:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP engine capabilities control (must fire): a raise that is answered as not taken, one that never reaches the engine, a mistake handed to another entry, an answer that is not a constant")]
    public void Fires()
    {
        var none = new IpRulesEngineCapabilities(false, false);

        Assert.Single(Problems(typeof(IpCapabilityControlNotTaking), none with { TakesNotPayable = true }));
        Assert.Equal(3, Problems(typeof(IpCapabilityControlNotTaking), none with { TakesClosedByMistake = true }).Count);
        Assert.Contains($"{nameof(IpRenewalCorrectionIntake)}.{nameof(IpRenewalCorrectionIntake.RaiseAsync)}",
            Assert.Single(Problems(typeof(IpCapabilityControlOtherEntry), Of(typeof(IpCapabilityControlOtherEntry)))), StringComparison.Ordinal);
        Assert.Single(Problems(typeof(IpCapabilityControlNotTaking), none with { TakesReinstatement = true }));
        Assert.Contains(nameof(none.TakesDecisionChange),
            Assert.Single(Problems(typeof(IpCapabilityControlTaking), none with { TakesDecisionChange = true })), StringComparison.Ordinal);
        Assert.NotEmpty(NotConstant(typeof(IpCapabilityControlNotTaking)));
    }

    [Fact(DisplayName = "IP engine capabilities control (must not fire): raises that reach the engine, and nothing claimed")]
    public void DoesNotFire()
    {
        Assert.Empty(Problems(typeof(IpCapabilityControlTaking), new IpRulesEngineCapabilities(true, true, true)));
        Assert.Empty(Problems(typeof(IpCapabilityControlNotTaking), default));
        Assert.Empty(Problems(typeof(IpCapabilityControlOtherEntry), default));
        Assert.Empty(NotConstant(typeof(IpCapabilityControlTaking)));
        Assert.Equal(new IpRulesEngineCapabilities(true, true, true), Of(typeof(IpCapabilityControlTaking)));
    }
}

/// <summary>CONTROL for <see cref="IpEngineCapabilityGuardTests"/>, never called: what the gateways have in common.</summary>
internal abstract class IpCapabilityControlBase
{
    public Task<IpRaiseOutcome> RaiseCreatingActionAsync(
        Guid actionEventId, Guid rightId, Guid? familyId, IpCreatingTrigger trigger, Guid actingUserId, CancellationToken ct) => Task.FromResult(IpRaiseOutcome.NoEngine);

    public abstract Task<IpRaiseOutcome> RaiseReinstatementAsync(Guid recordId, Guid rightId, Guid actingUserId, CancellationToken ct);

    public Task<IpRaiseOutcome> RaiseReopenedAsync(Guid rightId, long movedFromVersion, Guid actingUserId, CancellationToken ct) => Task.FromResult(IpRaiseOutcome.NoEngine);

    public Task<IpFactsChangedOutcome> FactsChangedAsync(Guid rightId, Guid changeId, DateTimeOffset passStartedOn, Guid? actingUserId, CancellationToken ct) => Task.FromResult(IpFactsChangedOutcome.Unavailable);

    public Task<IReadOnlyDictionary<Guid, IpActionDeletedAnswer>> ReadDeletedByPersonAsync(IReadOnlyCollection<Guid> actionIds, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<IpLapseDateAnswer> LastPayableDateAsync(Guid rightId, Guid renewalId, int period, CancellationToken ct) => throw new NotSupportedException();
}

/// <summary>MUST FIRE: one raise is answered as not taken although the engine is called, one never reaches the engine, and the answer comes from a field.</summary>
internal sealed class IpCapabilityControlNotTaking(bool configured, IpRenewalCompletionIntake intake) : IpCapabilityControlBase, IIpRulesEngineGateway
{
    public IpRulesEngineCapabilities Capabilities => new(configured, configured, configured);

    public override Task<IpRaiseOutcome> RaiseReinstatementAsync(Guid recordId, Guid rightId, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    public Task<IpRaiseOutcome> RaisePeriodCompletedAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) => Task.FromResult(IpRaiseOutcome.NoEngine);

    public Task<IpRaiseOutcome> RaisePeriodNotPayableAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) => Task.FromResult(IpRaiseOutcome.NoEngine);

    public async Task<IpRaiseOutcome> RaiseClosedByMistakeAsync(IpClosedByMistakeRaise raise, Guid actingUserId, CancellationToken ct)
    {
        await intake.RaiseAsync(null!, "c", ct);
        return new IpRaiseOutcome(IpRaiseOutcomeKind.NoEngine, "control" + "_not_taken");
    }
}

/// <summary>MUST FIRE: an answer that a setting decides, and an answer that is changed after the gateway gave it. Never called.</summary>
internal static class IpCapabilityControlHooks
{
    internal static IpRulesEngineCapabilities FromASetting(string? setting) => new(setting == "true", false);

    internal static IpRulesEngineCapabilities Changed(IIpRulesEngineGateway gateway) => gateway.Capabilities with { TakesNotPayable = true };
}

/// <summary>MUST FIRE: every raise reaches the engine, and a mistake is handed to the entry for a completed period.</summary>
internal sealed class IpCapabilityControlOtherEntry(IpRenewalCompletionIntake intake) : IpCapabilityControlBase, IIpRulesEngineGateway
{
    public IpRulesEngineCapabilities Capabilities => new(TakesClosedByMistake: true, TakesNotPayable: false);

    public override Task<IpRaiseOutcome> RaiseReinstatementAsync(Guid recordId, Guid rightId, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    public Task<IpRaiseOutcome> RaisePeriodCompletedAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) => Hand(intake.RaiseAsync(null!, "c", ct));

    public Task<IpRaiseOutcome> RaisePeriodNotPayableAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) => Task.FromResult(IpRaiseOutcome.NoEngine);

    public Task<IpRaiseOutcome> RaiseClosedByMistakeAsync(IpClosedByMistakeRaise raise, Guid actingUserId, CancellationToken ct) => Hand(intake.RaiseAsync(null!, "c", ct));

    private static async Task<IpRaiseOutcome> Hand(Task<IpRenewalCompletionResult> raised) => new(IpRaiseOutcomeKind.Enqueued, (await raised).Code ?? "taken");
}

/// <summary>MUST NOT FIRE: every raise reaches the engine, a mistake by its own entry.</summary>
internal sealed class IpCapabilityControlTaking(IpRenewalCompletionIntake intake, IpRenewalCorrectionIntake corrections) : IpCapabilityControlBase, IIpRulesEngineGateway
{
    public IpRulesEngineCapabilities Capabilities => new(TakesClosedByMistake: true, TakesNotPayable: true, TakesReinstatement: true);

    public override Task<IpRaiseOutcome> RaiseReinstatementAsync(Guid recordId, Guid rightId, Guid actingUserId, CancellationToken ct) =>
        Hand(intake.RaiseAsync(null!, "c", ct));

    public Task<IpRaiseOutcome> RaisePeriodCompletedAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) => Hand(intake.RaiseAsync(null!, "c", ct));

    public async Task<IpRaiseOutcome> RaisePeriodNotPayableAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) =>
        await Hand(intake.RaiseAsync(null!, "c", ct));

    public async Task<IpRaiseOutcome> RaiseClosedByMistakeAsync(IpClosedByMistakeRaise raise, Guid actingUserId, CancellationToken ct) =>
        new(IpRaiseOutcomeKind.Enqueued, (await corrections.RaiseAsync(raise, "c", ct)).Code ?? "taken");

    private static async Task<IpRaiseOutcome> Hand(Task<IpRenewalCompletionResult> raised) => new(IpRaiseOutcomeKind.Enqueued, (await raised).Code ?? "taken");
}
