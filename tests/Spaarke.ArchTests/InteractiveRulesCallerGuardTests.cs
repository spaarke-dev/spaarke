using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Rules;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 408 review K2: <see cref="InteractiveRulesService"/>'s <c>PreviewAsync</c> is called only by
/// the handler of the interactive endpoints file (<c>Api/Rules/RulesInteractiveEndpoints.cs</c>: <c>PreviewAction</c>),
/// which runs behind the record-route filter (the caller's Write on the Action), and by the tools' one path to it. The service trusts its caller for the person's access to the
/// Action, so a second caller (a job, another endpoint without the filter) would show a plan without the gate. The same holds for <c>DraftAsync</c> (task 408b-2), the plan of an
/// Action that is about to be recorded: only a door that has decided already that the person may record it asks, and only the
/// preview of a docket candidate and the preview of a close show it.
/// </summary>
/// <remarks>
/// <para><b>Why IL.</b> <see cref="IlCallScan"/> reads compiled method references, so a call inside an async state machine or a lambda counts, and a
/// comment, string or <c>nameof</c> does not. <c>RulesEndpoints</c> is one partial class over thirty files, so the allow-list is by method.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over the <c>InteractiveCallerControl*</c> fixtures.</para>
/// </remarks>
public class InteractiveRulesCallerGuardTests
{
    private static readonly string[] Entries = [nameof(InteractiveRulesService.PreviewAsync), nameof(InteractiveRulesService.DraftAsync)];

    /// <summary>
    /// The only callers: the route handler of <c>RulesInteractiveEndpoints.cs</c>, and (task 604, FR-38) the read-only MCP tools' one path to the
    /// PREVIEW, <see cref="RulesToolSupport.PreviewAsCallerAsync"/>, which runs the route's own decisions first (pinned by
    /// <see cref="TheToolPath_PreviewsOnly_AfterTheRoutesOwnDecisions"/>). Task 408b-2: <c>TaskChoiceDoor.PlanAsync</c> drafts the plan as the caller,
    /// for <see cref="TaskChoiceDoor.CheckAsync"/>, which compares the Tasks the caller names with it and answers an outcome, and for <see cref="TaskChoiceDoor.PreviewAsync"/> and
    /// <see cref="TaskChoiceDoor.PreviewClosingAsync"/>, which show it and have one caller each (<see cref="ThePreviewOfACandidate_FollowsTheConfirmsDecisions"/>, <see cref="ThePreviewOfAClose_FollowsTheClosesDecisions"/>).
    /// </summary>
    private static readonly (Type Type, string Method)[] Allowed =
    [
        (typeof(RulesEndpoints), nameof(RulesEndpoints.PreviewAction)),
        (typeof(RulesToolSupport), nameof(RulesToolSupport.PreviewAsCallerAsync)),
        (typeof(TaskChoiceDoor), "PlanAsync"),
    ];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    [Fact(DisplayName = "408 review K2: the interactive preview and the draft of a plan are called only from the listed places")]
    public void OnlyTheInteractiveEndpointsCallTheService()
    {
        var callers = Callers(BffTypes.Value);
        var outside = callers.Where(c => !Allowed.Contains(c)).Select(c => $"{c.Type.FullName}.{c.Method}").Distinct(StringComparer.Ordinal).ToArray();

        Assert.True(outside.Length == 0,
            "InteractiveRulesService.PreviewAsync and DraftAsync trust their caller for the person's access to the Action; the preview is called only from " +
            "PreviewAction and the tools' path, a draft only from a door that has decided the person may record the Action. Outside:\n" + string.Join("\n", outside));

        // The guard is armed: every allowed caller is found calling the service.
        Assert.All(Allowed, allowed => Assert.Contains(allowed, callers));
    }

    [Fact(DisplayName = "408b-2: the plan of an Action that is not recorded yet is shown by the preview of a docket candidate only, which asks what a confirm asks about the person")]
    public void ThePreviewOfACandidate_FollowsTheConfirmsDecisions()
    {
        Assert.Equal([(typeof(CandidateDispositions), nameof(CandidateDispositions.PreviewAsync))], PreviewCallers(BffTypes.Value, nameof(TaskChoiceDoor.PreviewAsync)));

        var asked = IlCallScan.MethodReferences(IlCallScan.WithNested(typeof(CandidateDispositions)))
            .Where(r => WrittenIn(r.Caller, r.CallerMethod) == nameof(CandidateDispositions.PreviewAsync) && r.Target.DeclaringType == typeof(CandidateDispositions))
            .Select(r => r.Target.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Superset(new HashSet<string>(["RunAsync", "ChangedSinceChecked", "NotPermittedAsync", "RightClosedAsync"], StringComparer.Ordinal), asked);

        foreach (var preview in new[] { nameof(TaskChoiceDoor.PreviewAsync), nameof(TaskChoiceDoor.PreviewClosingAsync) })
        {
            Assert.Equal([(typeof(PreviewCallerControlOutsider), nameof(PreviewCallerControlOutsider.Run))], PreviewCallers(IlCallScan.WithNested(typeof(PreviewCallerControlOutsider)), preview));
            Assert.Empty(PreviewCallers(IlCallScan.WithNested(typeof(InteractiveCallerControlNameOnly)), preview));
        }
    }

    [Fact(DisplayName = "408b-2: the plan of a completion Action that is not recorded yet is shown by the preview of a close only, after the one check that a close makes before its first write")]
    public void ThePreviewOfAClose_FollowsTheClosesDecisions()
    {
        const string Preview = "PreviewCoreAsync", Close = "CloseCoreAsync", Check = "JudgeAsync";
        Assert.Equal([(typeof(ClosureService), Preview)], PreviewCallers(BffTypes.Value, nameof(TaskChoiceDoor.PreviewClosingAsync)));

        var callers = IlCallScan.MethodReferences(IlCallScan.WithNested(typeof(ClosureService)))
            .Where(r => r.Target.DeclaringType == typeof(ClosureService) && r.Target.Name == Check)
            .Select(r => WrittenIn(r.Caller, r.CallerMethod)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        Assert.Equal([Close, Preview], callers);
    }

    private static IReadOnlyList<(Type Type, string Method)> PreviewCallers(IEnumerable<Type> types, string preview) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(TaskChoiceDoor) && r.Target.Name == preview && IlCallScan.Outermost(r.Caller) != typeof(TaskChoiceDoor))
            .Select(r => (IlCallScan.Outermost(r.Caller), WrittenIn(r.Caller, r.CallerMethod)))
            .Distinct()
            .ToArray();

    /// <summary>
    /// The method a call is written in, also when it stands in a lambda of that method: the compiler names the lambda's body, or the state machine of an
    /// async lambda, after the method (<c>&lt;Method&gt;b__0</c>). <see cref="IlCallScan.SourceMethodName"/> does not follow a lambda.
    /// </summary>
    private static string WrittenIn(Type caller, MethodBase callerMethod)
    {
        var lambda = LambdaOf.Match(callerMethod.Name) is { Success: true } body ? body : LambdaOf.Match(caller.Name);
        return lambda.Success ? lambda.Groups[1].Value : IlCallScan.SourceMethodName(caller, callerMethod);
    }

    private static readonly Regex LambdaOf = new(@"<(\w+)>b__", RegexOptions.CultureInvariant);

    [Fact(DisplayName = "604: the MCP tools' path calls PreviewAsync only (never DraftAsync), after the preview route's own decisions (internal caller, then Write on the Action)")]
    public void TheToolPath_PreviewsOnly_AfterTheRoutesOwnDecisions()
    {
        var tool = IlCallScan.WithNested(typeof(RulesToolSupport)).ToList();
        var calls = IlCallScan.MethodReferences(tool)
            .Select(r => (Source: IlCallScan.SourceMethodName(r.Caller, r.CallerMethod), r.Target))
            .ToList();

        // Nothing in the tool support asks for the draft of a plan.
        Assert.DoesNotContain(calls, c => c.Target.DeclaringType == typeof(InteractiveRulesService) && c.Target.Name == nameof(InteractiveRulesService.DraftAsync));

        // The preview path asks the route's decisions (AuthorizeAsync) with the route's operation, and AuthorizeAsync asks exactly the two shared decisions.
        Assert.Contains(calls, c => c.Source == nameof(RulesToolSupport.PreviewAsCallerAsync) && c.Target.DeclaringType == typeof(RulesToolSupport)
                                    && c.Target.Name == nameof(RulesToolSupport.AuthorizeAsync));
        Assert.Contains(IlCallScan.StringLoads(tool), s => IlCallScan.SourceMethodName(s.Caller, s.CallerMethod) == nameof(RulesToolSupport.PreviewAsCallerAsync)
                                                           && s.Value == "write");
        Assert.Contains(calls, c => c.Source == nameof(RulesToolSupport.AuthorizeAsync) && c.Target.DeclaringType == typeof(RulesEndpoints)
                                    && c.Target.Name == nameof(RulesEndpoints.DecideInternalCallerAsync));
        Assert.Contains(calls, c => c.Source == nameof(RulesToolSupport.AuthorizeAsync)
                                    && c.Target.DeclaringType == typeof(RecordRouteAccessAuthorizationFilter)
                                    && c.Target.Name == nameof(RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync));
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

/// <summary>MUST FIRE: a class outside the interactive endpoints asks for the draft of a plan.</summary>
internal static class InteractiveCallerControlOutsider
{
    internal static Task<InteractiveResult<DraftedPlan>> Run(InteractiveRulesService service, Spaarke.Rules.Evaluation.EvaluationAction action) =>
        service.DraftAsync(action, Guid.Empty, new ClaimsPrincipal(), CancellationToken.None);
}

/// <summary>MUST FIRE: the call inside a lambda (a closure class) is still the outer class's.</summary>
internal static class InteractiveCallerControlLambda
{
    internal static Func<Task<InteractiveResult<InteractivePreviewResponse>>> Run(InteractiveRulesService service, InteractivePreviewRequest request) =>
        () => service.PreviewAsync(Guid.Empty, request, new ClaimsPrincipal(), CancellationToken.None);
}

/// <summary>MUST FIRE: a class that is neither the candidate's dispositions nor the closing service shows the plan of an Action that is not recorded.</summary>
internal static class PreviewCallerControlOutsider
{
    internal static Task<TaskChoicePreview?> Run(TaskChoiceDoor door, Spaarke.Rules.Evaluation.EvaluationAction action, bool closing) => closing
        ? door.PreviewClosingAsync(action, Guid.Empty, new ClaimsPrincipal(), Guid.Empty, CancellationToken.None)
        : door.PreviewAsync(action, Guid.Empty, new ClaimsPrincipal(), Guid.Empty, CancellationToken.None);
}

/// <summary>MUST NOT FIRE: naming the methods is not calling them.</summary>
internal static class InteractiveCallerControlNameOnly
{
    internal static string Name() => nameof(InteractiveRulesService.PreviewAsync) + nameof(InteractiveRulesService.DraftAsync) + nameof(TaskChoiceDoor.PreviewAsync) + nameof(TaskChoiceDoor.PreviewClosingAsync);
}
