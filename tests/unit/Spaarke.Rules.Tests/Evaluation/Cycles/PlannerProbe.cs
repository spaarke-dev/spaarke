using System.Reflection;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>
/// The cycle planner's own answer, read by reflection: Spaarke.Rules shows its internals to no assembly. For two questions the plan does not
/// answer: which level of the standing instruction covered the period, with which date (the trace names them only where they decided), and what the
/// planner does with cycle parameter 14b, whose rules are refused before they are planned (RV069).
/// </summary>
internal sealed class PlannerProbe
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly Type Planner = Internal("Spaarke.Rules.Evaluation.Cycles.CyclePlanner");
    private static readonly Type Reader = Internal("Spaarke.Rules.Evaluation.FactReader");

    private readonly object _plan;
    private readonly object _facts;

    private PlannerProbe(object plan, object facts)
    {
        _plan = plan;
        _facts = facts;
    }

    /// <summary>What the planner answers, the refusals included.</summary>
    internal static PlannerProbe Plan(EvaluationContext context, ParametersCycleSchedule cycle)
    {
        var facts = NewReader(context);
        return new PlannerProbe(Method("Plan").Invoke(null, [context, cycle, facts])!, facts);
    }

    /// <summary>What the planner does with a rule once it is accepted: the step after the refusal of parameter 14b, which stays in place.</summary>
    internal static PlannerProbe PlanAccepted(EvaluationContext context, ParametersCycleSchedule cycle, bool monitorOnly = false)
    {
        var facts = NewReader(context);
        return new PlannerProbe(Method("PlanAccepted").Invoke(null, [context, cycle, facts, NewReader(context), monitorOnly, new List<string>()])!, facts);
    }

    /// <summary>What the daily check says of a planned period. Asked directly: no rule set gives its rule a diagnostic about another member.</summary>
    internal static ExpectedRenewalResult ExpectedOf(OutcomePlan plan) =>
        (ExpectedRenewalResult)typeof(ExpectedRenewal).GetMethod("Planned", Members)!.Invoke(null, ["slot", plan.Intents.OfType<RaiseRenewalIntent>().Single(), plan])!;

    internal string Kind => Get(_plan, "Kind")!.ToString()!;

    internal IReadOnlyList<string> Missing => (IReadOnlyList<string>)Get(_plan, "Missing")!;

    internal string StandingDecision => (string)Get(_plan, "StandingDecision")!;

    internal bool PaidOtherChannel => (bool)Get(_plan, "PaidOtherChannel")!;

    internal bool DoNotRenew => (bool)Get(_plan, "DoNotRenew")!;

    internal bool InstructionTask => (bool)Get(_plan, "InstructionTask")!;

    /// <summary>The names of the facts the plan's trace gets from the planner.</summary>
    internal IReadOnlyList<string> Traced => ((IEnumerable<TraceFact>)Get(_facts, "Read")!).Select(fact => fact.Name).ToList();

    /// <summary>The covering level's code, as the facts give it.</summary>
    internal string Code => (string)Get(Standing, "Code")!;

    /// <summary>The covering level's service start date.</summary>
    internal LocalDate? ServiceStart => (LocalDate?)Get(Standing, "ServiceStart");

    /// <summary>The name of the covering level's code fact; null when no level covers the period.</summary>
    internal string? LevelCodeFact => Get(Standing, "Level") is { } level ? (string)Get(level, "Code")! : null;

    /// <summary>Whether the standing instruction decides the period when its row holds this due date.</summary>
    internal bool Decides(LocalDate? rolledDue) => (bool)Standing.GetType().GetMethod("Decides", Members)!.Invoke(Standing, [rolledDue])!;

    private object Standing => Get(_plan, "Standing")!;

    private static object? Get(object target, string property) => target.GetType().GetProperty(property, Members)!.GetValue(target);

    private static object NewReader(EvaluationContext context) => Activator.CreateInstance(Reader, Members, null, [context], null)!;

    private static MethodInfo Method(string name) => Planner.GetMethod(name, Members)!;

    private static Type Internal(string name) => typeof(Evaluator).Assembly.GetType(name, throwOnError: true)!;
}
