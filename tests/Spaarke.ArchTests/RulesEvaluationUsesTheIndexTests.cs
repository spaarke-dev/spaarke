using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Issue #4435 (spaarke-rules-engine-r1 piece 414a): a type of the BFF or the rules job that evaluates an Action takes its rules from
/// <see cref="CompiledRuleIndex.RulesForAction"/>. The index was built and cached for months with no host using it, and every Action was
/// evaluated against the whole release; nothing failed, it was only slow.
/// </summary>
/// <remarks>
/// <para><b>How.</b> The compiled IL (<see cref="IlCallScan"/>): each type that references <c>Evaluator.Evaluate</c> must also reference
/// <c>CompiledRuleIndex.RulesForAction</c>. A must-fire and a must-not-fire control.</para>
/// <para><b>Not covered:</b> a type that calls both and still passes the whole release; the timeline projector, which is in the core and narrows its rules itself.</para>
/// </remarks>
public sealed class RulesEvaluationUsesTheIndexTests
{
    [Fact(DisplayName = "4435: every BFF type that evaluates an Action takes its rules from the release index")]
    public void EveryEvaluatingTypeUsesTheIndex()
    {
        var (evaluating, violations) = Scan(typeof(Sprk.Bff.Api.Services.Rules.Store.CompiledIndexCache).Assembly.GetTypes());

        Assert.Contains("EvaluateActionJobHandler", evaluating);
        Assert.Contains("ActionPlanEvaluator", evaluating);
        Assert.True(violations.Count == 0,
            "These types call Evaluator.Evaluate without CompiledRuleIndex.RulesForAction, so each Action is evaluated against every rule of the release: "
            + string.Join(", ", violations));
    }

    [Fact(DisplayName = "4435: every rules job type that evaluates an Action takes its rules from the release index")]
    public void EveryEvaluatingTypeOfTheRulesJobUsesTheIndex()
    {
        var job = System.Reflection.Assembly.Load("Sprk.Rules.Job").GetTypes();

        // The job evaluates nothing yet (piece 414b), so an empty result alone would not show that it was scanned.
        Assert.Contains(job, t => t.Name == "RunProcessor");
        Assert.Empty(Scan(job).Violations);
    }

    [Fact(DisplayName = "4435: a type of the library Spaarke.Rules.Data that evaluated an Action would take its rules from the release index too")]
    public void EveryEvaluatingTypeOfTheDataLibraryUsesTheIndex()
    {
        Assert.Contains(typeof(IpRenewalHistory), RulesDataLibrary.Types);
        Assert.Empty(Scan(RulesDataLibrary.Types).Violations);
    }

    [Fact(DisplayName = "4435: the guard fires on a type that evaluates with its own rule list, and not on one that uses the index (controls)")]
    public void TheGuardFires_AndDoesNotOverfire()
    {
        Assert.Equal([nameof(EvaluatesWithEveryRuleControl)], Scan([typeof(EvaluatesWithEveryRuleControl)]).Violations);
        Assert.Empty(Scan([typeof(EvaluatesWithTheIndexControl)]).Violations);
    }

    private static (List<string> Evaluating, List<string> Violations) Scan(IEnumerable<Type> types)
    {
        var references = IlCallScan.MethodReferences(types.SelectMany(IlCallScan.WithNested).Distinct()).ToList();
        List<string> CallersOf(Type type, string method) => references
            .Where(r => r.Target.DeclaringType == type && r.Target.Name == method)
            .Select(r => IlCallScan.Outermost(r.Caller).Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var evaluating = CallersOf(typeof(Evaluator), nameof(Evaluator.Evaluate));
        return (evaluating, evaluating.Except(CallersOf(typeof(CompiledRuleIndex), nameof(CompiledRuleIndex.RulesForAction)), StringComparer.Ordinal).ToList());
    }
}

/// <summary>Evaluates with the rules it is given: the guard must flag it.</summary>
internal static class EvaluatesWithEveryRuleControl
{
    internal static object Run(EvaluationContext context) => Evaluator.Evaluate(context);
}

/// <summary>Evaluates and asks the index: the guard must accept it.</summary>
internal static class EvaluatesWithTheIndexControl
{
    internal static object Run(CompiledRuleIndex index, EvaluationContext context) =>
        index.RulesForAction(context.Action.TypeCode, context.OpenBlocks, context.LeftOut).Count > 0 ? Evaluator.Evaluate(context) : index;
}
