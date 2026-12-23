using System.Reflection;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1, uac-r2 pre-master route pass K1 (2026-12-13) and its rulings of 2026-12-22 (task 408b B1): the closure service's right source is set
/// in ONE place, to the reviewed source, and nothing in the BFF may wire one into <see cref="InteractiveRulesService"/> until every item of
/// <see cref="Preconditions"/> holds.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> A <c>RightSource</c> that answers Matches is what lets a request write. For the close and the confirm the reviewed source is
/// <see cref="ClosureRight.Over"/>: the row's own K3-checked stamp, against its Action's right, against the request's; the caller's rights on the source
/// Action (task 409c) are asked before it. The interactive commit still has none (task 408b B2): its default is
/// <see cref="InteractiveRulesService.NoActionRightSource"/>, which answers Unavailable, so a commit is 503 before it records anything.</para>
/// <para><b>What is pinned (IL).</b> <see cref="IlCallScan"/> reads every compiled body of the BFF assembly (lambdas, async state machines and object
/// initializers included). (1) The only call to the <c>init</c> accessor <c>set_RightSource</c> of either service, besides a constructor's own default, is
/// one in <c>RulesModule.AddClosures</c>, on <see cref="ClosureService"/>. (2) A <see cref="ClosureRightSource"/> is built only inside
/// <see cref="ClosureRight"/>, so that one call cannot be given a lambda that answers Matches. (3) <c>ClosureRight.Over</c> is called only there. Tests set
/// a source from the test assembly, which is not scanned.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over the <c>RightSourceControl*</c> fixtures below: an
/// object initializer on the real <see cref="InteractiveRulesService"/> or <see cref="ClosureService"/>, in a method or in a lambda, fires; reading the
/// property, naming it, or a look-alike type that has its own <c>RightSource</c> does not. <see cref="SourceBuilders"/> has its own two controls there. <see cref="TheGuard_IsArmed"/> fails when either property is
/// renamed or loses its <c>init</c> accessor, so a rename cannot disarm the scan. Enforced by: this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class RightSourceWiringGuardTests
{
    private const string Accessor = "set_RightSource";

    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    private static readonly Type[] Owners = [typeof(InteractiveRulesService), typeof(ClosureService)];

    /// <summary>The preconditions binding on the first production code that sets a <c>RightSource</c> (uac-r2 pre-master route pass, 2026-12-13).</summary>
    internal const string Preconditions =
        "Before anyone wires a RightSource into InteractiveRulesService, the close checks the caller for Read/Write on the source Action "
        + "before recording the completion Action (CompletionActionEnqueuer enqueues rules.evaluate for it; met by task 409c, see STATUS below). "
        + "The same change must also: "
        + "(1) answer ActionRightCheck.Matches only for the Action's OWN right. The sprk_event Action row now carries a right link (sprk_regardingipright, "
        + "and sprk_engineright on an engine row), but a person can write the first, so the link alone is never trusted: the right is the one recorded on "
        + "the Action's own intact rules.evaluate run, checked against that link, as ActionPlanEvaluator.CheckRightAsync derives it (review F1). "
        + "uac-r2 ruling of 2026-12-17: the FactCaller.ForUser callers are allowed as they are (Timeline and FactResolverCandidateAccess), and "
        + "InteractiveRulesService.EvaluateAsync only while RightSource is unset; "
        + "(2) keep the internal-callers-only filter first on every route that reaches the source; "
        + "(3) commit re-evaluates with background-path facts (FactCaller.ForBackgroundRun) before executing; the caller-path evaluation is preview only. "
        + "The background re-evaluation comes AFTER the caller checks (internal caller, Write on the Action, and Read/Write on the source Action), never instead of them. "
        + "The same precondition applies to ClosureService (the close and the confirm) if it ever evaluates facts; and "
        + "(4) update this guard and its auth tests (InteractiveAuthTests) in the same change. "
        + "OPEN DESIGN QUESTION (needs a uac-r2 ruling, likely with the owner, before any RightSource is wired): "
        + "What does an interactive commit do when the background plan differs from what the caller previewed (because of rights the caller cannot see), "
        + "and how do the Tasks it writes avoid showing that caller a date derived from rights hidden from them? "
        + "STATUS (task 409c, 2026-12-22): the Read/Write check on the source Action is in place for the close and the confirm (ClosureService, "
        + "rules.closure.source_action_not_writable; ClosureAuthTests 409c). STATUS (task 408b B1): ClosureService has its own reviewed source (ClosureRight), "
        + "which evaluates no facts; it is not this seam and must not be given to InteractiveRulesService. For the commit, items (1)-(4) and the open design question still hold.";

    /// <summary>The one production setter (task 408b B1), as <see cref="Setters"/> names it.</summary>
    private const string TheOneSetter = "Sprk.Bff.Api.Infrastructure.DI.RulesModule.AddClosures -> ClosureService.RightSource";

    /// <summary>The one caller of <see cref="ClosureRight.Over"/>.</summary>
    private const string TheOneCaller = "Sprk.Bff.Api.Infrastructure.DI.RulesModule.AddClosures";

    [Fact(DisplayName = "uac-r2 K1, 408b B1: the only RightSource set in the BFF is ClosureService's, once, in RulesModule.AddClosures; the interactive commit has none and stays unavailable")]
    public void OnlyTheClosureModule_SetsARightSource()
    {
        var setters = Setters(BffTypes.Value);

        Assert.True(setters.SequenceEqual([TheOneSetter], StringComparer.Ordinal),
            Preconditions + " Expected exactly one setter, " + TheOneSetter + "; RightSource is set in:\n" + string.Join("\n", setters));
    }

    [Fact(DisplayName = "408b B1: a ClosureRightSource is built only inside ClosureRight, and ClosureRight.Over is called only by RulesModule.AddClosures, so the wired source is the reviewed one")]
    public void TheWiredSource_IsTheReviewedOne()
    {
        var builders = SourceBuilders(BffTypes.Value);
        Assert.NotEmpty(builders); // armed: ClosureRight's own are seen
        Assert.All(builders, b => Assert.StartsWith(typeof(ClosureRight).FullName + ".", b, StringComparison.Ordinal));

        var callers = IlCallScan.MethodReferences(BffTypes.Value)
            .Where(r => r.Target.DeclaringType == typeof(ClosureRight) && r.Target.Name == nameof(ClosureRight.Over))
            .Select(r => Site(r.Caller, r.CallerMethod))
            .ToArray();
        Assert.Equal(TheOneCaller, Assert.Single(callers));
    }

    [Fact(DisplayName = "uac-r2 pre-master K1: the guard is armed - both services still have an init-only RightSource whose setter is set_RightSource")]
    public void TheGuard_IsArmed()
    {
        foreach (var owner in Owners)
        {
            var property = owner.GetProperty("RightSource", All) ?? throw new InvalidOperationException($"{owner.FullName}.RightSource is missing; update this guard.");
            var setter = property.SetMethod ?? throw new InvalidOperationException($"{owner.FullName}.RightSource has no setter; update this guard.");
            Assert.Equal(Accessor, setter.Name);
            Assert.Contains(setter.ReturnParameter.GetRequiredCustomModifiers(), m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit");
        }
    }

    [Fact(DisplayName = "uac-r2 pre-master K1: the Preconditions carry the Read/Write check, the background re-evaluation order and the open design question, and not the withdrawn uniform-refusal sentence")]
    public void Preconditions_NameWhatMustHoldBeforeAnyWiring()
    {
        Assert.Contains("the close checks the caller for Read/Write on the source Action before recording the completion Action", Preconditions);
        Assert.Contains("commit re-evaluates with background-path facts (FactCaller.ForBackgroundRun) before executing; the caller-path evaluation is preview only. "
            + "The background re-evaluation comes AFTER the caller checks (internal caller, Write on the Action, and Read/Write on the source Action), never instead of them.", Preconditions);
        Assert.Contains("OPEN DESIGN QUESTION (needs a uac-r2 ruling, likely with the owner, before any RightSource is wired)", Preconditions);
        Assert.Contains("how do the Tasks it writes avoid showing that caller a date derived from rights hidden from them?", Preconditions);
        // Task 409c: the status line names the close's check by its code, which must still exist.
        Assert.Contains(ClosureCodes.SourceActionNotWritable, Preconditions);
        // Withdrawn by uac-r2: a refusal that happens only when hidden rights change the result is itself the signal.
        Assert.DoesNotContain("commit refuses with one uniform code that reveals nothing about why", Preconditions);
    }

    [Fact(DisplayName = "uac-r2 pre-master K1 guard controls: an initializer on either service fires (in a method, in a lambda, as a method group); a read, a name or a look-alike does not")]
    public void Detector_MustFireAndMustNotFire()
    {
        Type[] fire =
        [
            typeof(RightSourceControlInteractiveInitializer), typeof(RightSourceControlInteractiveLambda),
            typeof(RightSourceControlClosureInitializer), typeof(RightSourceControlClosureLambda), typeof(RightSourceControlMethodGroup),
        ];
        foreach (var type in fire)
            Assert.True(Setters(IlCallScan.WithNested(type)).Length > 0, type.Name + " must fire");

        foreach (var type in new[] { typeof(RightSourceControlReadsIt), typeof(RightSourceControlNameOnly), typeof(RightSourceControlLookAlike) })
            Assert.Empty(Setters(IlCallScan.WithNested(type)));

        Assert.NotEmpty(SourceBuilders(IlCallScan.WithNested(typeof(RightSourceControlClosureLambda))));
        Assert.Empty(SourceBuilders(IlCallScan.WithNested(typeof(RightSourceControlInteractiveLambda))));
    }

    /// <summary>
    /// Every call of the <c>init</c> accessor of either service's <c>RightSource</c> in <paramref name="types"/>, one entry per call (a second one in the same
    /// method is a second entry). The property's own default is a field store, not a call.
    /// </summary>
    private static string[] Setters(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.Name == Accessor && Owners.Contains(r.Target.DeclaringType))
            .Select(r => $"{Site(r.Caller, r.CallerMethod)} -> {r.Target.DeclaringType!.Name}.RightSource")
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>Every body in <paramref name="types"/> that builds a <see cref="ClosureRightSource"/> (a lambda or a method group).</summary>
    private static string[] SourceBuilders(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.IsConstructor && r.Target.DeclaringType == typeof(ClosureRightSource))
            .Select(r => Site(r.Caller, r.CallerMethod))
            .ToArray();

    /// <summary>The source type and method of a body; a lambda (<c>&lt;AddClosures&gt;b__…</c>) is named by the method it is written in.</summary>
    private static string Site(Type caller, MethodBase method)
    {
        var name = method.Name.StartsWith('<') && method.Name.IndexOf('>') is > 1 and var end ? method.Name[1..end] : method.Name;
        return $"{IlCallScan.Outermost(caller).FullName}.{name}";
    }
}

// Compiled control fixtures for RightSourceWiringGuardTests.Detector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>MUST FIRE: an object initializer on the real interactive service.</summary>
internal static class RightSourceControlInteractiveInitializer
{
    internal static InteractiveRulesService Build() =>
        new(null!, null!, null!, null!, null!, null!, null!, null!) { RightSource = (_, _, _) => Task.FromResult(ActionRightCheck.Matches) };
}

/// <summary>MUST FIRE: the same inside a lambda (a DI factory).</summary>
internal static class RightSourceControlInteractiveLambda
{
    internal static Func<InteractiveRulesService> Factory() =>
        () => new InteractiveRulesService(null!, null!, null!, null!, null!, null!, null!, null!) { RightSource = (_, _, _) => Task.FromResult(ActionRightCheck.Matches) };
}

/// <summary>MUST FIRE: an object initializer on the real closure service.</summary>
internal static class RightSourceControlClosureInitializer
{
    internal static ClosureService Build() =>
        new(null!, null!, null!, null!, null!, null!) { RightSource = (_, _, _, _, _) => Task.FromResult(ClosureRightCheck.Matches) };
}

/// <summary>MUST FIRE: the closure service's initializer inside a lambda.</summary>
internal static class RightSourceControlClosureLambda
{
    internal static Func<ClosureService> Factory() =>
        () => new ClosureService(null!, null!, null!, null!, null!, null!) { RightSource = (_, _, _, _, _) => Task.FromResult(ClosureRightCheck.Matches) };
}

/// <summary>MUST FIRE: the source given as a method group.</summary>
internal static class RightSourceControlMethodGroup
{
    internal static InteractiveRulesService Build() => new(null!, null!, null!, null!, null!, null!, null!, null!) { RightSource = Source };

    private static Task<ActionRightCheck> Source(Guid actionId, Guid rightId, CancellationToken ct) => Task.FromResult(ActionRightCheck.Matches);
}

/// <summary>MUST NOT FIRE: reads the property and the default source; sets nothing.</summary>
internal static class RightSourceControlReadsIt
{
    internal static bool Read(InteractiveRulesService interactive, ClosureService closure) =>
        interactive.RightSource == InteractiveRulesService.NoActionRightSource && closure.RightSource == ClosureRight.None;
}

/// <summary>MUST NOT FIRE: only names the property.</summary>
internal static class RightSourceControlNameOnly
{
    internal static string Name() => nameof(InteractiveRulesService.RightSource) + nameof(ClosureService.RightSource);
}

/// <summary>A type with its own <c>RightSource</c> that is not one of the two services.</summary>
internal sealed class RightSourceControlOtherService
{
    internal ActionRightSource RightSource { get; init; } = InteractiveRulesService.NoActionRightSource;
}

/// <summary>MUST NOT FIRE: sets a look-alike's own <c>RightSource</c>.</summary>
internal static class RightSourceControlLookAlike
{
    internal static RightSourceControlOtherService Build() => new() { RightSource = (_, _, _) => Task.FromResult(ActionRightCheck.Matches) };
}
