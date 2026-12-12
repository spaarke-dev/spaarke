using Spaarke.Rules.Explanation;
using Xunit;

namespace Spaarke.Rules.Tests.Explanation;

/// <summary>
/// One snapshot per operator template (FR-09): each date-formula operator and anchor kind, each kind of match test, each outcome type
/// (reserved ones included) and each operator of a derivation trace. The snapshot is the sentence the renderer writes for that input.
/// </summary>
public class OperatorSnapshotTests
{
    public static IEnumerable<object[]> StepNames() => ExplanationCases.Steps.Keys.Select(name => new object[] { name });

    public static IEnumerable<object[]> TestNames() => ExplanationCases.Tests.Keys.Select(name => new object[] { name });

    public static IEnumerable<object[]> OutcomeNames() => ExplanationCases.Outcomes.Keys.Select(name => new object[] { name });

    public static IEnumerable<object[]> TraceStepNames() => ExplanationCases.TraceSteps.Keys.Select(name => new object[] { name });

    [Theory(DisplayName = "FR-09 snapshot: a date-formula operator reads as one sentence")]
    [MemberData(nameof(StepNames))]
    public void Step_EveryOperator_MatchesItsSnapshot(string name) =>
        Snapshot.Assert("operator." + name, RuleExplainer.ExplainStep(ExplanationCases.Steps[name]));

    [Theory(DisplayName = "FR-09 snapshot: a match test reads as one clause")]
    [MemberData(nameof(TestNames))]
    public void Test_EveryKind_MatchesItsSnapshot(string name) =>
        Snapshot.Assert("match." + name, RuleExplainer.ExplainTest(ExplanationCases.Tests[name]));

    [Theory(DisplayName = "FR-09 snapshot: an outcome type reads as a sentence ending with its gate")]
    [MemberData(nameof(OutcomeNames))]
    public void Outcome_EveryType_MatchesItsSnapshot(string name) =>
        Snapshot.Assert("outcome." + name, string.Join("\n", RuleExplainer.ExplainOutcome(ExplanationCases.Outcomes[name])));

    [Theory(DisplayName = "FR-09 snapshot: a trace step reads as one sentence with its date")]
    [MemberData(nameof(TraceStepNames))]
    public void TraceStep_EveryOperator_MatchesItsSnapshot(string name) =>
        Snapshot.Assert("trace-step." + name, RuleExplainer.ExplainTraceStep(ExplanationCases.TraceSteps[name]));
}
