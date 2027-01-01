using Microsoft.Extensions.Logging.Abstractions;
using Mono.Cecil;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405a (uac-r2 pass 1 F4): IP's W3 pin names <c>RaiseRenewalHandler.RaiseAsync</c> as its one caller
/// (<see cref="IpRenewalPeriodWriterCallerGuardTests"/>); this guard pins the hop before it, so the intent a handler is handed comes only from
/// the executor's run of a job-verified plan. In the BFF assembly:
/// <list type="bullet">
/// <item><c>IOutcomeHandler.ApplyAsync</c> (any handler, through the interface) is called only by <c>PlanExecutor.ApplyAsync</c>;</item>
/// <item><c>IRenewalOutcomeHandler.RaiseAsync</c> (task 405n: the raise, which takes the guard's proof) is called only by <c>PlanExecutor.ApplyAsync</c>;</item>
/// <item><c>RaiseRenewalHandler.RaiseAsync</c> and its <c>ApplyAsync</c> are called directly by no method, and no method constructs a <c>RaiseRenewalHandler</c> (DI
/// activates it);</item>
/// <item>an <c>OutcomeContext</c> is constructed, cloned (<c>with</c>) and its init members set only by <c>PlanExecutor.RunIntentAsync</c>,
/// which sets only <c>ClaimEventId</c>; inside <c>OutcomeContext</c> itself only its compiler-generated members are exempt, so a factory
/// written there is reported (uac-r2 re-check hardening);</item>
/// <item><c>PlanExecutor.RunIntentAsync</c> is called only by <c>PlanExecutor.ExecuteAsync</c>, and <c>PlanExecutor.ApplyAsync</c> only by
/// <c>RunIntentAsync</c>.</item>
/// </list>
/// Not covered: <c>dynamic</c>, reflection, and callers outside the BFF assembly. <c>CompensateAsync</c> callers are not pinned (K: a no-op for
/// RaiseRenewal).
/// Each pin is a full signature, never a type or a name. Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire controls (a
/// forged intent through the interface, through the concrete class resolved from DI and through a constructed handler; a sibling method of an
/// allowed caller, which fails if the shared matcher is ever widened to a whole class) and must-not-fire controls (the executor in the real
/// assembly; the allowed method of the control).
/// </summary>
public sealed class RulesOutcomeHandlerCallerGuardTests
{
    private const string CoreNs = "Sprk.Bff.Api.Services.Rules.Execution.Core";
    private const string Executor = CoreNs + ".PlanExecutor";
    private const string HandlerInterface = CoreNs + ".IOutcomeHandler";
    private const string Context = CoreNs + ".OutcomeContext";
    private const string Mode = CoreNs + ".OutcomeApplyMode";
    private const string RenewalInterface = CoreNs + ".IRenewalOutcomeHandler";
    private const string Proof = CoreNs + ".RenewalWriteProof";
    private const string RenewalHandler = "Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.RaiseRenewalHandler";
    private const string Request = "Sprk.Bff.Api.Services.Rules.Evaluation.PlanExecutionRequest";
    private const string Route = "Sprk.Bff.Api.Services.Rules.Execution.EngineRunRoute";
    private const string Token = "System.Threading.CancellationToken";

    internal static readonly MemberSig HandlerApply = Sig(HandlerInterface, "ApplyAsync", Context, Mode, Token);
    internal static readonly MemberSig RenewalApply = Sig(RenewalHandler, "ApplyAsync", Context, Mode, Token);
    internal static readonly MemberSig RenewalRaise = Sig(RenewalHandler, "RaiseAsync", Context, Proof, Token);

    /// <summary>The raise through its interface (task 405n).</summary>
    internal static readonly MemberSig InterfaceRaise = Sig(RenewalInterface, "RaiseAsync", Context, Proof, Token);

    /// <summary>The one method that hands an intent to a handler.</summary>
    internal static readonly MemberSig ExecutorApply = Sig(Executor, "ApplyAsync", Request, Route, Context, HandlerInterface, Mode, Proof, "System.Boolean", Token);

    /// <summary>The one method that builds (and re-stamps the claim of) an <c>OutcomeContext</c>.</summary>
    internal static readonly MemberSig ExecutorRunIntent = Sig(Executor, "RunIntentAsync", Request, Route, "Spaarke.Rules.Plans.PlanIntent",
        "Spaarke.Rules.Model.ContentGate", HandlerInterface, Proof, "System.Nullable`1<System.DateTime>", "System.Boolean",
        "System.Collections.Generic.IReadOnlySet`1<System.String>", "System.Collections.Generic.List`1<Sprk.Bff.Api.Services.Rules.Evaluation.RunDiagnostic>", Token);

    /// <summary>The one caller of <see cref="ExecutorRunIntent"/>.</summary>
    internal static readonly MemberSig ExecutorExecute = Sig(Executor, "ExecuteAsync", Request, Token);

    /// <summary>The record's own compiler-generated members (clone, copy constructor, equality, accessors), read from the BFF: the only
    /// members inside <c>OutcomeContext</c> that may build or set one.</summary>
    internal static IReadOnlySet<string> GeneratedContextMembers { get; } = ReadGeneratedContextMembers();

    private static IReadOnlySet<string> ReadGeneratedContextMembers()
    {
        using var module = Bff();
        return module.GetType(Context).Methods
            .Where(m => m.Name.StartsWith('<')
                        || m.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.CompilerGeneratedAttribute"))
            .Select(m => SigOf(m).ToString())
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>What <see cref="ExecutorRunIntent"/> may do to an <c>OutcomeContext</c>: build it, and <c>with { ClaimEventId = ... }</c>.</summary>
    private static readonly IReadOnlySet<string> AllowedContextMembers = new HashSet<string>(StringComparer.Ordinal) { ".ctor", "<Clone>$", "set_ClaimEventId" };

    /// <summary>Every reference in <paramref name="references"/> that breaks one of the pins.</summary>
    internal static List<string> Problems(IReadOnlyList<Reference> references, ModuleDefinition? callers = null)
    {
        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, HandlerApply, new HashSet<MemberSig> { ExecutorApply }, callers);
        problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, InterfaceRaise, new HashSet<MemberSig> { ExecutorApply }, callers));
        problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, RenewalApply, new HashSet<MemberSig>()));
        problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, RenewalRaise, new HashSet<MemberSig>()));
        problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, ExecutorRunIntent, new HashSet<MemberSig> { ExecutorExecute }, callers));
        problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, ExecutorApply, new HashSet<MemberSig> { ExecutorRunIntent }, callers));
        problems.AddRange(references
            .Where(r => r.TargetType == RenewalHandler && r.TargetName == ".ctor")
            .Select(r => $"{r.Source} constructs {RenewalHandler} ({r.Opcode}); allowed: none (DI activates it)"));
        problems.AddRange(references
            .Where(r => r.TargetType == Context && !(r.Outer == Context && GeneratedContextMembers.Contains(r.Source))
                        && (r.TargetName is ".ctor" or "<Clone>$" || r.TargetName.StartsWith("set_", StringComparison.Ordinal))
                        && !(r.Source == ExecutorRunIntent.ToString() && AllowedContextMembers.Contains(r.TargetName)))
            .Select(r => $"{r.Source} references {r.Target} ({r.Opcode}); allowed: {ExecutorRunIntent} building it or setting ClaimEventId"));
        return problems.Distinct(StringComparer.Ordinal).ToList();
    }

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(RaiseRenewalForgedIntentProbes).Assembly.Location);

    [Fact(DisplayName = "405a F4 (must not fire): in the BFF, only the executor hands an intent to an outcome handler, and only its claim run builds the context")]
    public void OnlyTheExecutorHandsAnIntentToAHandler()
    {
        using var module = Bff();
        var references = References(module);

        var problems = Problems(references, callers: module);

        Assert.True(problems.Count == 0, "uac-r2 405a pass 1 F4: a handler's intent comes only from the executor's run of a job-verified plan:\n  "
                                         + string.Join("\n  ", problems));
        Assert.Contains(references, r => r.Source == ExecutorRunIntent.ToString() && r.TargetType == Context && r.TargetName == ".ctor");
        Assert.Contains(references, r => r.Source == ExecutorRunIntent.ToString() && r.TargetType == Context && r.TargetName == "set_ClaimEventId");
    }

    [Theory(DisplayName = "405a F4 (must fire): a forged intent handed to the RaiseRenewal handler is reported, through the interface, the concrete class and a constructed handler")]
    [InlineData(nameof(RaiseRenewalForgedIntentProbes.ThroughTheInterface), "IOutcomeHandler::ApplyAsync(")]
    [InlineData(nameof(RaiseRenewalForgedIntentProbes.ThroughTheInterface), "OutcomeContext::set_Intent(")]
    [InlineData(nameof(RaiseRenewalForgedIntentProbes.ThroughTheConcreteClass), "RaiseRenewalHandler::ApplyAsync(")]
    [InlineData(nameof(RaiseRenewalForgedIntentProbes.ThroughTheConcreteClass), "OutcomeContext::.ctor(")]
    [InlineData(nameof(RaiseRenewalForgedIntentProbes.RaisedThroughTheInterface), "IRenewalOutcomeHandler::RaiseAsync(")]
    [InlineData(nameof(RaiseRenewalForgedIntentProbes.RaisedOnTheConcreteClass), "RaiseRenewalHandler::RaiseAsync(")]
    [InlineData(nameof(RaiseRenewalForgedIntentProbes.ThroughAConstructedHandler), "constructs " + RenewalHandler)]
    [InlineData(nameof(RaiseRenewalForgedIntentProbes.ThroughAConstructedHandler), "RaiseRenewalHandler::ApplyAsync(")]
    public void AForgedIntentIsReported(string probe, string expected)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Probes).ToList();

        Assert.Contains(Problems(references), p => p.StartsWith($"{Probes}::{probe}(", StringComparison.Ordinal) && p.Contains(expected, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "405a F4 control (must fire): a sibling method of an allowed caller is reported, so the shared matcher can never be widened to a whole class")]
    public void ASiblingOfAnAllowedCallerIsReported()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Widening).ToList();
        var allowed = new HashSet<MemberSig> { Sig(Widening, nameof(PinWideningControl.Allowed), HandlerInterface, Context, Token) };

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, HandlerApply, allowed, callers: module);

        Assert.Contains(problems, p => p.StartsWith($"{Widening}::{nameof(PinWideningControl.Sibling)}(", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.StartsWith($"{Widening}::{nameof(PinWideningControl.Allowed)}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "405a hardening (must fire): a hand-written factory inside OutcomeContext is reported; its generated clone is not")]
    public void AFactoryInsideTheContextIsReported()
    {
        var clone = GeneratedContextMembers.Single(m => m.StartsWith($"{Context}::<Clone>$(", StringComparison.Ordinal));
        var copy = $"{Context}::.ctor({Context})";
        Assert.Contains(copy, GeneratedContextMembers); // the copy constructor <Clone>$ calls is generated, so the real assembly passes
        var forged = new Reference(Context, $"{Context}::Forge({Request})", Context, ".ctor", $"{Context}::.ctor({Request},x)", "Newobj", null);
        var generated = new Reference(Context, clone, Context, ".ctor", copy, "Newobj", null);

        var problems = Problems([forged, generated]);

        Assert.Contains(problems, p => p.StartsWith($"{Context}::Forge(", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.StartsWith(clone, StringComparison.Ordinal));
    }

    private const string Probes = "Spaarke.ArchTests.RaiseRenewalForgedIntentProbes";
    private const string Widening = "Spaarke.ArchTests.PinWideningControl";
}

/// <summary>CONTROLS (must fire, task 405a F4): the shapes a forged renewal period could take to reach W3 past the executor. Never called.</summary>
internal static class RaiseRenewalForgedIntentProbes
{
    /// <summary>Resolves every handler and hands the RaiseRenewal one a genuine context carrying a forged intent.</summary>
    internal static Task<OutcomeApplyResult> ThroughTheInterface(IOutcomeHandler handler, OutcomeContext genuine, RaiseRenewalIntent forged, CancellationToken ct) =>
        handler.ApplyAsync(genuine with { Intent = forged }, OutcomeApplyMode.Apply, ct);

    /// <summary>Task 405n: raises with a proof it was handed, through the raise's own interface.</summary>
    internal static Task<OutcomeApplyResult> RaisedThroughTheInterface(IRenewalOutcomeHandler handler, OutcomeContext context, RenewalWriteProof proof, CancellationToken ct) =>
        handler.RaiseAsync(context, proof, ct);

    /// <summary>Task 405n: the same on the concrete class.</summary>
    internal static Task<OutcomeApplyResult> RaisedOnTheConcreteClass(RaiseRenewalHandler handler, OutcomeContext context, RenewalWriteProof proof, CancellationToken ct) =>
        handler.RaiseAsync(context, proof, ct);

    /// <summary>Resolves the concrete handler from DI and calls it with a context it built.</summary>
    internal static Task<OutcomeApplyResult> ThroughTheConcreteClass(IServiceProvider services, PlanExecutionRequest request, RaiseRenewalIntent forged, CancellationToken ct) =>
        ((RaiseRenewalHandler)services.GetService(typeof(RaiseRenewalHandler))!).ApplyAsync(
            new OutcomeContext(request, forged, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, request.RunId)), OutcomeApplyMode.Apply, ct);

    /// <summary>Constructs a handler over a W3 writer it was given.</summary>
    internal static Task<OutcomeApplyResult> ThroughAConstructedHandler(IpRenewalPeriodWriter writer, OutcomeContext context, CancellationToken ct) =>
        new RaiseRenewalHandler(null!, writer, null!, null!, Microsoft.Extensions.Options.Options.Create(new IpRenewalsOptions()), NullLogger<RaiseRenewalHandler>.Instance).ApplyAsync(context, OutcomeApplyMode.Apply, ct);
}

/// <summary>CONTROL (task 405a F4): two methods of one type call a handler; only <see cref="Allowed"/> is listed. Never called.</summary>
internal static class PinWideningControl
{
    internal static Task<OutcomeApplyResult> Allowed(IOutcomeHandler handler, OutcomeContext context, CancellationToken ct) =>
        handler.ApplyAsync(context, OutcomeApplyMode.Apply, ct);

    internal static Task<OutcomeApplyResult> Sibling(IOutcomeHandler handler, OutcomeContext context, CancellationToken ct) =>
        handler.ApplyAsync(context, OutcomeApplyMode.Apply, ct);
}
