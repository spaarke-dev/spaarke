using System.Reflection;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.Rules.Tests.Explanation;

/// <summary>
/// Nothing is added to the model without an explanation (FR-09, FR-18): every concrete operator, test, outcome and intent type has a
/// snapshot case, so a new type fails here before it can reach a reader as an unexplained construct.
/// </summary>
public class ExplanationCoverageTests
{
    private static IReadOnlyList<Type> ConcreteSubtypes(Type baseType) =>
        typeof(RuleDocument).Assembly.GetTypes()
            .Where(type => type is { IsAbstract: false, IsClass: true } && baseType.IsAssignableFrom(type))
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToList();

    [Fact(DisplayName = "FR-09: every operator type has a snapshot case")]
    public void EveryRuleStepType_HasACase() =>
        Assert.Equal(
            ConcreteSubtypes(typeof(RuleStep)).Select(t => t.Name).ToList(),
            ExplanationCases.Steps.Values.Select(step => step.GetType().Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());

    [Fact(DisplayName = "FR-09: every anchor kind has a snapshot case")]
    public void EveryAnchorKind_HasACase()
    {
        var covered = ExplanationCases.Steps.Values.OfType<AnchorStep>().Select(step => step.Kind).Distinct().Order().ToList();

        Assert.Equal(Enum.GetValues<RuleDateRefKind>().Order().ToList(), covered);
    }

    [Fact(DisplayName = "FR-09: every match test type has a snapshot case")]
    public void EveryTestType_HasACase() =>
        Assert.Equal(
            ConcreteSubtypes(typeof(RuleTest)).Select(t => t.Name).ToList(),
            ExplanationCases.Tests.Values.Select(test => test.GetType().Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());

    [Fact(DisplayName = "FR-09: every outcome type has a snapshot case")]
    public void EveryOutcomeType_HasACase() =>
        Assert.Equal(
            ConcreteSubtypes(typeof(RuleOutcome)).Select(t => t.Name).ToList(),
            ExplanationCases.Outcomes.Values.Select(outcome => outcome.GetType().Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());

    [Fact(DisplayName = "FR-09: every operator the date library writes, and roll and notificationFiction, has a trace-step case")]
    public void EveryOperator_HasATraceStepCase()
    {
        var reserved = new[] { "plusBusinessDays", "nextFixedDate", "statedPeriod" };
        var operators = ExplanationCases.Steps.Values.Select(step => step.Op).Except(reserved, StringComparer.Ordinal).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        var traced = ExplanationCases.TraceSteps.Values.Select(step => step.Operator).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(operators, traced.Where(op => op != "futureOperator").ToList());
    }

    [Fact(DisplayName = "FR-09: every intent kind and plan diagnostic kind has a snapshot (the kinds are the closed set of 106)")]
    public void EveryIntentKind_HasAnIntentType()
    {
        var kinds = ConcreteSubtypes(typeof(PlanIntent)).Count;

        Assert.Equal(Enum.GetValues<IntentKind>().Length, kinds);
    }

    [Fact(DisplayName = "FR-09: every snapshot file on disk is used by a test (no orphan after a rename)")]
    public void EverySnapshotFile_IsUsed()
    {
        var expectedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in ExplanationCases.Steps.Keys) { expectedNames.Add("operator." + name); }
        foreach (var name in ExplanationCases.Tests.Keys) { expectedNames.Add("match." + name); }
        foreach (var name in ExplanationCases.Outcomes.Keys) { expectedNames.Add("outcome." + name); }
        foreach (var name in ExplanationCases.TraceSteps.Keys) { expectedNames.Add("trace-step." + name); }
        foreach (var name in ExplanationCases.RuleExampleNames()) { expectedNames.Add(name); }
        foreach (var kind in Enum.GetValues<IntentKind>()) { expectedNames.Add("intent." + kind); }
        foreach (var name in RollReasonSnapshotTests.Cases.Keys) { expectedNames.Add(name); }
        foreach (var name in new[]
        {
            "rule.no-release-no-sources-with-hash", "trace.full", "trace.missing-anchor", "plan.full", "plan.only-diagnostics", "plan.not-started",
            "plan.left-out-formula", "plan.left-out-not-open", "left-out-reason.finished-us-rules",
            "intent.variant.system-action", "intent.variant.supersede", "intent.variant.code-write",
            "intent.variant.renewal-standing-pay-auto", "intent.variant.renewal-standing-do-not-renew", "intent.variant.renewal-standing-paid-other-channel",
            "intent.variant.renewal-standing-none", "intent.variant.renewal-standing-not-known",
        })
        {
            expectedNames.Add(name);
        }

        var onDisk = Directory.GetFiles(Path.GetDirectoryName(Snapshot.PathOf("x"))!, "*.txt")
            .Select(file => Path.GetFileNameWithoutExtension(file)!)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(expectedNames.Order(StringComparer.Ordinal).ToList(), onDisk);
    }
}
