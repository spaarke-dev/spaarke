using System.Security.Claims;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 408 review K2: <see cref="InteractiveRulesService"/>'s <c>PreviewAsync</c> and <c>CommitAsync</c> are called only by
/// the two handlers of the interactive endpoints file (<c>Api/Rules/RulesInteractiveEndpoints.cs</c>: <c>PreviewAction</c> and <c>CommitAction</c>),
/// which run behind the record-route filter (the caller's Write on the Action). The service trusts that filter for the caller's access to the
/// Action and widens <see cref="EngineEventWriterCallerGuardTests"/>' plan-runner guard (uac-r2 C1), so a second caller (a tool, a job, another
/// endpoint without the filter) would reach the executor without the gate.
/// </summary>
/// <remarks>
/// <para><b>Why IL.</b> <see cref="IlCallScan"/> reads compiled method references, so a call inside an async state machine or a lambda counts, and a
/// comment, string or <c>nameof</c> does not. <c>RulesEndpoints</c> is one partial class over thirty files, so the allow-list is by method, and the
/// two methods are declared only in the interactive endpoints file.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over the <c>InteractiveCallerControl*</c> fixtures.</para>
/// </remarks>
public class InteractiveRulesCallerGuardTests
{
    private static readonly string[] Entries = [nameof(InteractiveRulesService.PreviewAsync), nameof(InteractiveRulesService.CommitAsync)];

    /// <summary>The only callers: the two route handlers of <c>RulesInteractiveEndpoints.cs</c>.</summary>
    private static readonly (Type Type, string Method)[] Allowed =
    [
        (typeof(RulesEndpoints), nameof(RulesEndpoints.PreviewAction)),
        (typeof(RulesEndpoints), nameof(RulesEndpoints.CommitAction)),
    ];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    [Fact(DisplayName = "408 review K2: the interactive preview and commit are called only by the interactive endpoints' two route handlers")]
    public void OnlyTheInteractiveEndpointsCallTheService()
    {
        var callers = Callers(BffTypes.Value);
        var outside = callers.Where(c => !Allowed.Contains(c)).Select(c => $"{c.Type.FullName}.{c.Method}").Distinct(StringComparer.Ordinal).ToArray();

        Assert.True(outside.Length == 0,
            "InteractiveRulesService.PreviewAsync/CommitAsync trust the record-route filter of RulesInteractiveEndpoints.cs (the caller's Write on the " +
            "Action) and reach the plan executor; call them only from PreviewAction/CommitAction there. Outside:\n" + string.Join("\n", outside));

        // The guard is armed: both handlers are found calling the service.
        Assert.Contains(Allowed[0], callers);
        Assert.Contains(Allowed[1], callers);
    }

    [Fact(DisplayName = "408 review K2 guard controls: a call from any other class fires (directly and in a lambda); naming the methods does not")]
    public void Detector_MustFireAndMustNotFire()
    {
        Assert.Contains(Callers(IlCallScan.WithNested(typeof(InteractiveCallerControlOutsider))), c => c.Type == typeof(InteractiveCallerControlOutsider));
        Assert.Contains(Callers(IlCallScan.WithNested(typeof(InteractiveCallerControlLambda))), c => c.Type == typeof(InteractiveCallerControlLambda));
        Assert.Empty(Callers([typeof(InteractiveCallerControlNameOnly)]));
        Assert.DoesNotContain(Allowed, a => a.Type == typeof(InteractiveCallerControlOutsider) || a.Type == typeof(InteractiveCallerControlLambda));
    }

    private static IReadOnlyList<(Type Type, string Method)> Callers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(InteractiveRulesService) && Entries.Contains(r.Target.Name)
                        && IlCallScan.Outermost(r.Caller) != typeof(InteractiveRulesService))
            .Select(r => (IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)))
            .Distinct()
            .ToArray();
}

// Compiled control fixtures for InteractiveRulesCallerGuardTests.Detector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>MUST FIRE: a class outside the interactive endpoints commits a plan.</summary>
internal static class InteractiveCallerControlOutsider
{
    internal static Task<InteractiveResult<InteractiveCommitResponse>> Run(InteractiveRulesService service, InteractiveCommitRequest request) =>
        service.CommitAsync(Guid.Empty, request, new ClaimsPrincipal(), "corr", CancellationToken.None);
}

/// <summary>MUST FIRE: the call inside a lambda (a closure class) is still the outer class's.</summary>
internal static class InteractiveCallerControlLambda
{
    internal static Func<Task<InteractiveResult<InteractivePreviewResponse>>> Run(InteractiveRulesService service, InteractivePreviewRequest request) =>
        () => service.PreviewAsync(Guid.Empty, request, new ClaimsPrincipal(), CancellationToken.None);
}

/// <summary>MUST NOT FIRE: naming the methods is not calling them.</summary>
internal static class InteractiveCallerControlNameOnly
{
    internal static string Name() => nameof(InteractiveRulesService.PreviewAsync) + nameof(InteractiveRulesService.CommitAsync);
}
