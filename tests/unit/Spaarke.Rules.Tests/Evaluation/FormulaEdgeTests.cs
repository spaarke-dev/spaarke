using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation;

/// <summary>
/// Two formula paths the task 113 suites left untested (hand-off): a <c>linkDate</c> reference when the right has no link of the type, and
/// the period / parameter exclusive-or of an offset step.
/// </summary>
public sealed class FormulaEdgeTests
{
    private static readonly LinkFact[] OtherTypeOnly = [new LinkFact("PCT_PARENT", new LocalDate(2026, 1, 15))];

    private static FactSnapshot UsPatentWith(IEnumerable<LinkFact> links) =>
        Facts([("asset.office.st3Code", FactValue.OfText("US")), ("asset.ipType", FactValue.OfText("PATENT"))], links);

    private static OutcomePlan Evaluate(Action<JsonArray> editSspFormula, FactSnapshot facts)
    {
        var rule = Variant(NonFinal(), "US-PAT-OA-NONFINAL", r => editSspFormula(r["members"]![0]!["formula"]!.AsArray()));
        return Evaluator.Evaluate(Context(Action(NonFinalAction, Mailed), facts, [Compile(rule)]));
    }

    [Fact(DisplayName = "linkDate anchor with no link of the type (only links of another type) is the missing fact asset.links.{type}; nothing is planned for the member")]
    public void LinkDateAnchor_NoLinkOfTheType_IsMissing()
    {
        var plan = Evaluate(
            formula => formula[0] = JsonNode.Parse("""{ "op": "anchor", "kind": "linkDate", "linkTypeCode": "PRIORITY", "select": "earliest" }"""),
            UsPatentWith(OtherTypeOnly));

        Assert.DoesNotContain(plan.Intents, i => i.MemberKey == "ssp");
        var missing = Assert.Single(plan.Diagnostics, d => d.MemberKey == "ssp");
        Assert.Equal(PlanDiagnosticKind.MissingFact, missing.Kind);
        Assert.Equal(["asset.links.PRIORITY"], missing.MissingFacts);
        plan.Validate();
    }

    [Fact(DisplayName = "linkDate anchor with no links at all is the same missing fact")]
    public void LinkDateAnchor_NoLinksAtAll_IsMissing()
    {
        var plan = Evaluate(
            formula => formula[0] = JsonNode.Parse("""{ "op": "anchor", "kind": "linkDate", "linkTypeCode": "PRIORITY", "select": "latest" }"""),
            UsPatentWith([]));

        var missing = Assert.Single(plan.Diagnostics, d => d.MemberKey == "ssp");
        Assert.Equal(["asset.links.PRIORITY"], missing.MissingFacts);
    }

    [Fact(DisplayName = "linkDate latestOf with whenNull ignore and no link of the type leaves the date as it was")]
    public void LinkDateLatestOf_NoLinkOfTheType_IgnoreKeepsTheDate()
    {
        var plan = Evaluate(
            formula => formula.Insert(2, JsonNode.Parse("""{ "op": "latestOf", "kind": "linkDate", "linkTypeCode": "PRIORITY", "select": "earliest", "whenNull": "ignore" }""")),
            UsPatentWith(OtherTypeOnly));

        Assert.DoesNotContain(plan.Diagnostics, d => d.MemberKey == "ssp");
        var ssp = plan.Intents.OfType<CreateTaskIntent>().Single(t => t.MemberKey == "ssp");
        Assert.Equal("2027-02-28", Iso(ssp.ComputedDate));
    }

    [Fact(DisplayName = "linkDate latestOf with whenNull cannotEvaluate and no link of the type is the missing fact")]
    public void LinkDateLatestOf_NoLinkOfTheType_CannotEvaluateIsMissing()
    {
        var plan = Evaluate(
            formula => formula.Insert(2, JsonNode.Parse("""{ "op": "latestOf", "kind": "linkDate", "linkTypeCode": "PRIORITY", "select": "earliest", "whenNull": "cannotEvaluate" }""")),
            UsPatentWith(OtherTypeOnly));

        var missing = Assert.Single(plan.Diagnostics, d => d.MemberKey == "ssp");
        Assert.Equal(PlanDiagnosticKind.MissingFact, missing.Kind);
        Assert.Equal(["asset.links.PRIORITY"], missing.MissingFacts);
    }

    [Fact(DisplayName = "Offset (negative): a plus step with both a period and a parameter is a content defect, not a pick")]
    public void Offset_PeriodAndParam_IsAContentDefect()
    {
        var plan = Evaluate(formula => formula[1] = JsonNode.Parse("""{ "op": "plus", "period": "P3M", "param": "US-PAT-OA-SSP" }"""), UsPatent());

        Assert.DoesNotContain(plan.Intents, i => i.MemberKey == "ssp");
        var defect = Assert.Single(plan.Diagnostics, d => d.MemberKey == "ssp");
        Assert.Equal(PlanDiagnosticKind.ContentDefect, defect.Kind);
        Assert.Contains("not both and not neither", defect.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Offset (negative): a plus step with neither a period nor a parameter is a content defect")]
    public void Offset_Neither_IsAContentDefect()
    {
        var plan = Evaluate(formula => formula[1] = JsonNode.Parse("""{ "op": "plus" }"""), UsPatent());

        var defect = Assert.Single(plan.Diagnostics, d => d.MemberKey == "ssp");
        Assert.Equal(PlanDiagnosticKind.ContentDefect, defect.Kind);
        Assert.Contains("not both and not neither", defect.Message, StringComparison.Ordinal);
    }
}
