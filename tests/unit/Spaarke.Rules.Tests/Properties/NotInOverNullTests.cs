using System.Text.Json.Nodes;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Properties;

/// <summary>
/// The G11 must-fire / must-not-fire pair (migration spike §22, carried to task 113 by the task 005 constraint): a <c>notIn</c> test
/// over a fact that is present but null fires only when the test says <c>matchesNull: true</c> (the legacy "not equal" over an empty
/// value), and a fact that is absent is reported as missing either way (task 107 notes, "Missing vs null").
/// </summary>
public sealed class NotInOverNullTests
{
    private const string RouteCode = "asset.parent.routeCode";

    private static OutcomePlan Evaluate(bool matchesNull, FactValue? routeCode)
    {
        var rule = Variant(NonFinal(), "US-PAT-OA-NONFINAL", r => r["match"]!["tests"] = new JsonArray(new JsonObject
        {
            ["attr"] = RouteCode,
            ["test"] = "notIn",
            ["values"] = new JsonArray("PCT_INTL"),
            ["matchesNull"] = matchesNull,
        }));
        var facts = routeCode is null ? UsPatent() : UsPatent((RouteCode, routeCode));
        var plan = Evaluator.Evaluate(Context(Action(NonFinalAction, Mailed), facts, [Compile(rule)]));
        plan.Validate();
        return plan;
    }

    [Fact(DisplayName = "G11 must-fire: notIn with matchesNull true over a null fact plans the block")]
    public void NotIn_MatchesNullTrue_FiresOnNull()
    {
        var plan = Evaluate(matchesNull: true, FactValue.Null);
        Assert.Equal(["ssp", "ext1", "ext2", "bar"], plan.Intents.OfType<CreateTaskIntent>().Select(t => t.MemberKey));
        Assert.Empty(plan.Diagnostics);
    }

    [Fact(DisplayName = "G11 must-not-fire: notIn with matchesNull false over a null fact plans nothing and reports nothing")]
    public void NotIn_MatchesNullFalse_DoesNotFireOnNull()
    {
        var plan = Evaluate(matchesNull: false, FactValue.Null);
        Assert.Empty(plan.Intents);
        Assert.Empty(plan.Diagnostics);
    }

    [Theory(DisplayName = "G11: the null rule changes nothing for a present value (an excluded code never fires, another code always fires)")]
    [InlineData(true)]
    [InlineData(false)]
    public void NotIn_PresentValue_IgnoresTheNullRule(bool matchesNull)
    {
        Assert.Empty(Evaluate(matchesNull, FactValue.OfText("PCT_INTL")).Intents);
        Assert.Equal(4, Evaluate(matchesNull, FactValue.OfText("US_NATIONAL")).Intents.Count);
    }

    [Theory(DisplayName = "G11: an absent fact is missing, not null: nothing planned and the fact reported, whatever matchesNull says")]
    [InlineData(true)]
    [InlineData(false)]
    public void NotIn_AbsentFact_IsReportedMissing(bool matchesNull)
    {
        var plan = Evaluate(matchesNull, routeCode: null);
        Assert.Empty(plan.Intents);
        var missing = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.MissingFact, missing.Kind);
        Assert.Equal([RouteCode], missing.MissingFacts);
    }
}
