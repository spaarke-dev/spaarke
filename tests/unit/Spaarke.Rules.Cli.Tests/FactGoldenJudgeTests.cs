using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Cli.Golden;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>
/// The verdict of the golden fact suite on one evaluation (spec NFR-01): no throw, a valid plan, and the same bytes when the same
/// inputs run twice. A failing branch cannot be reached through real content (the engine reports content defects as diagnostics, not
/// as throws), so the verdict is tested directly.
/// </summary>
public sealed class FactGoldenJudgeTests
{
    private static OutcomePlan PlanOn(int day) => Evaluator.Evaluate(new EvaluationContext
    {
        Action = new EvaluationAction { ActionId = "judge-test", TypeCode = "US.TEST.ACTION", BaseDate = new LocalDate(2026, 12, day) },
        Facts = FactSnapshot.Empty,
        Rules = [],
        Settings = new EvaluationSettings { EngineVersion = "cli-test" },
        AsOf = new LocalDate(2026, 12, day),
        CalendarKnownAt = Instant.FromUtc(2026, 12, day, 0, 0),
    });

    [Fact(DisplayName = "Fact golden verdict: an evaluation that gives a valid plan twice the same passes")]
    public void SamePlanTwice_Passes() =>
        FactGoldenSuite.Judge(() => PlanOn(8)).Should().BeNull();

    [Fact(DisplayName = "Fact golden verdict (negative): an evaluation that throws fails and names the exception")]
    public void Throw_Fails() =>
        FactGoldenSuite.Judge(() => throw new InvalidOperationException("boom")).Should().Be("the evaluation threw InvalidOperationException: boom");

    [Fact(DisplayName = "Fact golden verdict (negative): two evaluations that give different plans fail")]
    public void DifferentPlans_Fail()
    {
        var calls = 0;

        var verdict = FactGoldenSuite.Judge(() => PlanOn(++calls % 2 == 1 ? 8 : 9));

        verdict.Should().Be("two evaluations of the same inputs gave different plans");
    }
}
