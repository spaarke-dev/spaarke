using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation.RuleTypes;

/// <summary>
/// FieldDerivation rules (design 6.5, 8.1 UpdateField; task 108): each UpdateField outcome becomes an UpdateField intent with the
/// derived value and a trace. The rule is the schema example <c>rule.valid.field-derivation.json</c> (US utility patent granted: stage
/// GRANTED and expiry = filing + 20 years).
/// </summary>
public sealed class FieldDerivationEvaluatorTests
{
    private const string Granted = "US.PAT.GRANTED";

    private static readonly LocalDate GrantedOn = new(2026, 11, 10);

    private static JsonObject GrantFields() => ExampleRule("rule.valid.field-derivation.json");

    private static FactSnapshot Utility(LocalDate? filing) => UsPatent(
        ("asset.filingType.subtypeCode", FactValue.OfText("UTILITY")),
        ("asset.dates.filing", FactValue.OfDate(filing)));

    private static OutcomePlan Evaluate(JsonObject rule, FactSnapshot facts) =>
        Evaluator.Evaluate(Context(Action(Granted, GrantedOn), facts, [Compile(rule)]));

    [Fact(DisplayName = "FieldDerivation: a code write and a date write, in declared order, with the derived values and a trace")]
    public void Trigger_PlansEachFieldWrite()
    {
        var plan = Evaluate(GrantFields(), Utility(new LocalDate(2019, 4, 15)));

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(["asset.status.stageCode", "asset.dates.expiry"], plan.Intents.Select(i => i.MemberKey));

        var stage = Assert.IsType<UpdateFieldIntent>(plan.Intents[0]);
        Assert.Equal(RuleValueKind.Code, stage.ValueKind);
        Assert.Equal("GRANTED", stage.Value!.Value.Text);
        Assert.Null(stage.DateValue);
        Assert.Equal(ContentGate.Confirm, stage.Gate);
        Assert.Contains(stage.Trace.Facts, f => f.Name == "asset.filingType.subtypeCode" && f.Value == "UTILITY");

        var expiry = Assert.IsType<UpdateFieldIntent>(plan.Intents[1]);
        Assert.Equal(RuleValueKind.Date, expiry.ValueKind);
        Assert.Equal("2039-04-15", Iso(expiry.DateValue));
        Assert.Null(expiry.Value);
        Assert.Equal("anchor 2019-04-15", expiry.Trace.Steps[0].Render());
        Assert.Contains(expiry.Trace.Facts, f => f.Name == "asset.dates.filing" && f.Value == "2019-04-15");
        Assert.Equal(new LocalDate(2019, 4, 15), expiry.Trace.EffectiveDate); // governed by the filing date (assetDate)
        Assert.Equal(IntentId.Compute("action-0001", expiry.Rule, IntentKind.UpdateField, "asset.dates.expiry"), expiry.IntentId);
    }

    [Fact(DisplayName = "FieldDerivation: two agreeing writes to one field get distinct member keys (#n), so distinct intent ids")]
    public void RepeatedField_GetsDistinctKeys()
    {
        var rule = GrantFields();
        rule["outcomes"]!.AsArray().Add(JsonNode.Parse("""{ "type": "UpdateField", "gate": "Auto", "field": "asset.status.stageCode", "valueKind": "code", "value": "GRANTED" }"""));

        var plan = Evaluate(rule, Utility(new LocalDate(2019, 4, 15)));

        Assert.Equal(["asset.status.stageCode", "asset.dates.expiry", "asset.status.stageCode#2"], plan.Intents.Select(i => i.MemberKey));
        Assert.Equal(3, plan.Intents.Select(i => i.IntentId).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact(DisplayName = "FieldDerivation: two disagreeing writes to one field plan no write to it and report the conflict (R3b-5)")]
    public void RepeatedField_Disagreeing_DropsEveryWrite()
    {
        var rule = GrantFields();
        rule["outcomes"]!.AsArray().Add(JsonNode.Parse("""{ "type": "UpdateField", "gate": "Auto", "field": "asset.status.stageCode", "valueKind": "code", "value": "IN_FORCE" }"""));

        var plan = Evaluate(rule, Utility(new LocalDate(2019, 4, 15)));

        Assert.Equal(["asset.dates.expiry"], plan.Intents.Select(i => i.MemberKey));
        var defect = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, defect.Kind);
        Assert.Contains("asset.status.stageCode", defect.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FieldDerivation: boolean and integer literals are written as given")]
    public void Literals_AreWrittenAsGiven()
    {
        var rule = GrantFields();
        rule["outcomes"] = JsonNode.Parse("""
            [
              { "type": "UpdateField", "gate": "Auto", "field": "asset.flags.granted", "valueKind": "boolean", "value": true },
              { "type": "UpdateField", "gate": "Auto", "field": "asset.claimsCount", "valueKind": "integer", "value": 20 }
            ]
            """);

        var plan = Evaluate(rule, Utility(new LocalDate(2019, 4, 15)));

        Assert.True(Assert.IsType<UpdateFieldIntent>(plan.Intents[0]).Value!.Value.Boolean);
        Assert.Equal(20, Assert.IsType<UpdateFieldIntent>(plan.Intents[1]).Value!.Value.Integer);
    }

    [Fact(DisplayName = "FieldDerivation negative: a null filing date stops the version choice and plans no write")]
    public void MissingDate_PlansNothing()
    {
        var plan = Evaluate(GrantFields(), Utility(null));

        Assert.Empty(plan.Intents);
        Assert.Equal(["asset.dates.filing"], Assert.Single(plan.Diagnostics).MissingFacts);
    }

    [Fact(DisplayName = "FieldDerivation negative: a date write whose anchor is missing plans nothing of the rule, not even the code write")]
    public void MissingAnchor_PlansNothingOfTheRule()
    {
        var rule = GrantFields();
        rule["outcomes"]![1]!["formula"]![0]!["fact"] = "asset.dates.grant";

        var plan = Evaluate(rule, Utility(new LocalDate(2019, 4, 15)));

        Assert.Empty(plan.Intents);
        var diagnostic = Assert.Single(plan.Diagnostics);
        Assert.Equal(["asset.dates.grant"], diagnostic.MissingFacts);
        Assert.Equal("asset.dates.expiry", diagnostic.MemberKey);
    }

    [Fact(DisplayName = "FieldDerivation negative: an outcome type it may not use, or a value of the wrong kind, is a content defect")]
    public void ContentDefects_PlanNothing()
    {
        var foreign = GrantFields();
        foreign["outcomes"]!.AsArray().Add(JsonNode.Parse("""{ "type": "Notify", "gate": "Auto", "template": "T", "recipientRole": "assignedAttorney1", "channel": "inApp" }"""));
        var wrongKind = GrantFields();
        wrongKind["outcomes"]![0]!["valueKind"] = "integer";

        foreach (var rule in new[] { foreign, wrongKind })
        {
            var plan = Evaluate(rule, Utility(new LocalDate(2019, 4, 15)));
            Assert.Empty(plan.Intents);
            Assert.Equal(PlanDiagnosticKind.ContentDefect, Assert.Single(plan.Diagnostics).Kind);
        }
    }

    [Fact(DisplayName = "FieldDerivation: the same inputs give byte-identical plans")]
    public void Deterministic()
    {
        var facts = Utility(new LocalDate(2019, 4, 15));

        Assert.Equal(PlanJson.Canonical(Evaluate(GrantFields(), facts)), PlanJson.Canonical(Evaluate(GrantFields(), facts)));
    }
}
