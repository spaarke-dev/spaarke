using System.Reflection;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 606b (owner decision 2026-12-15): the rule-level <c>stage</c> is browsing and grouping metadata ONLY. Matching,
/// evaluation and planning never read it; automation keys on triggers and on asset facts (<c>asset.status.stageCode</c>), which already exist. A rule
/// that behaved differently by its stage would make a label drive docketing, and a stage backfilled from a legacy classification (with conflicts
/// left unset) is not fit to drive anything.
/// </summary>
/// <remarks>
/// <para><b>How.</b> The compiled IL of every type (nested ones, closures and state machines included) of the evaluator and planner, read through
/// <see cref="IlCallScan"/>: no call of <c>RuleDocument.Stage</c> (get or set) and no reference to <see cref="RuleStage"/> or
/// <see cref="RuleStageNames"/>. The scope is the pure core's <c>Spaarke.Rules.Evaluation</c> and <c>Spaarke.Rules.Plans</c> namespaces (the matcher, the
/// per-rule-type evaluators, the cycle planner, the plan types) and the BFF's <c>Sprk.Bff.Api.Services.Rules.Evaluation</c> namespace plus
/// <c>CompiledRuleIndex</c> (the trigger index the evaluation job reads). The rules browser (<c>ReleaseRulesReader</c>) reads it, by design, and is out of scope.</para>
/// <para><b>Enforced by this test.</b> A MUST-FIRE control (a fixture that reads <c>RuleDocument.Stage</c>, one that names <see cref="RuleStage"/>, and one that
/// sets it) and a MUST-NOT-FIRE control (a fixture that reads other fields of the rule), read by the same function; and a floor on the scan so it cannot pass
/// by reading nothing.</para>
/// <para><b>Not covered (known limits):</b> a read through reflection, a serializer or a <c>dynamic</c> call; a string compare on the JSON property name
/// <c>"stage"</c>; a copy of the document through a generic helper that reads every property. None exists in the scoped code.</para>
/// </remarks>
public sealed class RuleStageNotReadGuardTests
{
    private static readonly Assembly CoreAssembly = typeof(Spaarke.Rules.PinnedTimeZoneData).Assembly;
    private static readonly Assembly BffAssembly = typeof(Sprk.Bff.Api.Services.Rules.Store.CompiledRuleIndex).Assembly;

    private static readonly string[] CoreNamespaces = ["Spaarke.Rules.Evaluation", "Spaarke.Rules.Plans"];
    private const string BffEvaluationNamespace = "Sprk.Bff.Api.Services.Rules.Evaluation";

    private static bool InNamespace(Type type, string root) =>
        type.Namespace is { } ns && (ns == root || ns.StartsWith(root + ".", StringComparison.Ordinal));

    private static List<Type> EvaluationTypes() =>
        CoreAssembly.GetTypes().Where(t => CoreNamespaces.Any(n => InNamespace(t, n)))
            .Concat(BffAssembly.GetTypes().Where(t => InNamespace(t, BffEvaluationNamespace) || t.FullName == typeof(Sprk.Bff.Api.Services.Rules.Store.CompiledRuleIndex).FullName))
            .Select(IlCallScan.Outermost)
            .Distinct()
            .SelectMany(IlCallScan.WithNested)
            .ToList();

    private static IEnumerable<string> Violations(IEnumerable<Type> types)
    {
        var scanned = types.ToList();
        foreach (var (caller, method, target) in IlCallScan.MethodReferences(scanned))
        {
            if (target.DeclaringType == typeof(RuleDocument) && target.Name is "get_Stage" or "set_Stage"
                || target.DeclaringType == typeof(RuleStageNames))
            {
                yield return $"{IlCallScan.Outermost(caller).Name}::{method.Name} calls {target.DeclaringType!.Name}::{target.Name}";
            }
            else if (GenericArguments(target).Contains(typeof(RuleStage)))
            {
                // Enum.GetValues<RuleStage>(), Nullable<RuleStage>, a list of stages: the stage as a type argument.
                yield return $"{IlCallScan.Outermost(caller).Name}::{method.Name} references RuleStage as a type argument of {target.DeclaringType?.Name}::{target.Name}";
            }
        }

        foreach (var (caller, method, target) in IlCallScan.TypeReferences(scanned))
        {
            if (target == typeof(RuleStage) || target == typeof(RuleStageNames))
            {
                yield return $"{IlCallScan.Outermost(caller).Name}::{method.Name} references {target.Name}";
            }
        }
    }

    private static IEnumerable<Type> GenericArguments(MethodBase target) =>
        (target.IsGenericMethod ? target.GetGenericArguments() : [])
        .Concat(target.DeclaringType is { IsGenericType: true } declaring ? declaring.GetGenericArguments() : []);

    [Fact(DisplayName = "Task 606b: matching, evaluation and planning never read a rule's stage (it is browsing metadata only)")]
    public void TheEvaluatorAndPlannerNeverReadTheRuleStage()
    {
        var types = EvaluationTypes();
        var ruleReads = IlCallScan.MethodReferences(types).Count(r => r.Target.DeclaringType == typeof(RuleDocument) && r.Target.Name.StartsWith("get_", StringComparison.Ordinal));
        var violations = Violations(types).ToList();

        Assert.True(types.Count > 30, $"the scan covers only {types.Count} types; it is not reading the evaluator and planner");
        Assert.True(ruleReads > 10, $"the scan found only {ruleReads} reads of a rule's fields; it is not reading the evaluator");
        Assert.Contains(types, t => t.Name == "RuleMatcher");
        Assert.Contains(types, t => t.Name == "CyclePlanner");
        Assert.Contains(types, t => t.Name == "CompiledRuleIndex");
        Assert.True(violations.Count == 0,
            "Evaluation or planning reads the rule stage. Stage is metadata for browsing; key automation on the trigger and on asset facts "
            + "(asset.status.stageCode): " + string.Join("; ", violations));
    }

    [Fact(DisplayName = "Task 606b: the stage guard fires on a read, a write and a type reference of the rule stage (must-fire control)")]
    public void TheGuardFiresOnAStageRead()
    {
        var violations = Violations([typeof(RuleStageGuardControlReads)]).ToList();

        Assert.Contains(violations, v => v.Contains("RuleDocument::get_Stage", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("RuleDocument::set_Stage", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("references RuleStage", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("as a type argument", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("RuleStageNames::", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 606b: the stage guard does not fire on code that reads the other fields of a rule (must-not-fire control)")]
    public void TheGuardDoesNotFireOnOtherFields() => Assert.Empty(Violations([typeof(RuleStageGuardControlClean)]));
}

/// <summary>MUST-FIRE control for <see cref="RuleStageNotReadGuardTests"/>: never called. Reads, writes and names the stage.</summary>
internal static class RuleStageGuardControlReads
{
    internal static bool IsMaintenance(RuleDocument rule) => rule.Stage == RuleStage.Maintenance;

    internal static RuleDocument Moved(RuleDocument rule) => rule with { Stage = RuleStage.Grant };

    internal static Type StageType() => typeof(RuleStage);

    internal static RuleStage[] AllStages() => Enum.GetValues<RuleStage>();

    internal static string Label(RuleDocument rule) => rule.Stage is { } stage ? RuleStageNames.ToSchemaName(stage) : string.Empty;
}

/// <summary>MUST-NOT-FIRE control: reads the fields evaluation does read.</summary>
internal static class RuleStageGuardControlClean
{
    internal static string Key(RuleDocument rule) => rule.RuleKey + "/" + rule.Version + "/" + rule.Slot;

    internal static bool IsWatch(RuleDocument rule) => rule.RuleType == RuleType.Watch && rule.Match.Trigger is not null;
}
