using System.Reflection;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1, uac-r2 pre-master route pass K1 (2026-12-13): nothing in the BFF may wire a <c>RightSource</c> into
/// <see cref="InteractiveRulesService"/> or <see cref="ClosureService"/> until every item of <see cref="Preconditions"/> holds. The first one, the caller's rights on the source Action, was met by
/// task 409c; the ban stays.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> The close path enqueues <c>rules.evaluate</c> for the Task type's completion Action through <c>CompletionActionEnqueuer</c>, and
/// until task 409c it never asked whether the caller may read or write the source Action that the Task was raised by. 409c added that check to the close and the
/// confirm (and the enqueuer refuses a Task re-pointed after it); the other preconditions below are still open. Nothing sets <c>RightSource</c>: the default is
/// <see cref="InteractiveRulesService.NoActionRightSource"/>, which answers Unavailable, so the close, the confirm and the commit all answer 503 before they record anything; the
/// close and the confirm first answer 409c's 403 to a caller who may not change the source Action.</para>
/// <para><b>What is pinned (IL).</b> <see cref="IlCallScan"/> reads every compiled body of the BFF assembly (lambdas, async state machines and object
/// initializers included) and fails on any call to the <c>init</c> accessor <c>set_RightSource</c> of either service. Tests set it from the test
/// assembly (the auth and unit tests), which is not scanned. The task that wires a source ships <see cref="Preconditions"/> with it and changes this
/// guard in the same change.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over the <c>RightSourceControl*</c> fixtures below: an
/// object initializer on the real <see cref="InteractiveRulesService"/> or <see cref="ClosureService"/>, in a method or in a lambda, fires; reading the
/// property, naming it, or a look-alike type that has its own <c>RightSource</c> does not. <see cref="TheGuard_IsArmed"/> fails when either property is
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
        "Before anyone wires a RightSource into InteractiveRulesService or ClosureService, the close checks the caller for Read/Write on the source Action "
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
        + "The same precondition applies to ClosureService (the confirm) if it ever evaluates facts; and "
        + "(4) update this guard and its auth tests (ClosureAuthTests, InteractiveAuthTests) in the same change. "
        + "OPEN DESIGN QUESTION (needs a uac-r2 ruling, likely with the owner, before any RightSource is wired): "
        + "What does an interactive commit do when the background plan differs from what the caller previewed (because of rights the caller cannot see), "
        + "and how do the Tasks it writes avoid showing that caller a date derived from rights hidden from them? "
        + "STATUS (task 409c, 2026-12-22): the Read/Write check on the source Action is in place for the close and the confirm (ClosureService, "
        + "rules.closure.source_action_not_writable; ClosureAuthTests 409c); items (1)-(4) and the open design question still hold.";

    [Fact(DisplayName = "uac-r2 pre-master K1: nothing in the BFF sets RightSource on InteractiveRulesService or ClosureService, so close, confirm and commit stay unavailable")]
    public void NothingInTheBff_SetsARightSource()
    {
        var setters = Setters(BffTypes.Value);

        Assert.True(setters.Length == 0, Preconditions + " RightSource is set in:\n" + string.Join("\n", setters));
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
    }

    /// <summary>Every body in <paramref name="types"/> that calls the <c>init</c> accessor of either service's <c>RightSource</c>.</summary>
    private static string[] Setters(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.Name == Accessor && Owners.Contains(r.Target.DeclaringType))
            .Select(r => $"{IlCallScan.Outermost(r.Caller).FullName}.{IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)} -> {r.Target.DeclaringType!.Name}.RightSource")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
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
        new(null!, null!, null!, null!, null!, null!) { RightSource = (_, _, _) => Task.FromResult(ActionRightCheck.Matches) };
}

/// <summary>MUST FIRE: the closure service's initializer inside a lambda.</summary>
internal static class RightSourceControlClosureLambda
{
    internal static Func<ClosureService> Factory() =>
        () => new ClosureService(null!, null!, null!, null!, null!, null!) { RightSource = (_, _, _) => Task.FromResult(ActionRightCheck.Matches) };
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
    internal static ActionRightSource Read(InteractiveRulesService interactive, ClosureService closure) =>
        interactive.RightSource == InteractiveRulesService.NoActionRightSource ? closure.RightSource : InteractiveRulesService.NoActionRightSource;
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
