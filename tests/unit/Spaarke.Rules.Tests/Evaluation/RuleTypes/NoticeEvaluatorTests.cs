using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Evaluation.RuleTypes;

/// <summary>
/// Notice rules (design 6.5, 8.1 Notify and Email; task 108): a Notify intent and an EmailDraft intent, each with its template id. The
/// rule is the schema example <c>rule.valid.notice.json</c> (US patent granted: tell the team, draft the client report).
/// </summary>
public sealed class NoticeEvaluatorTests
{
    private static readonly LocalDate GrantedOn = new(2026, 11, 10);

    private static JsonObject GrantNotice() => ExampleRule("rule.valid.notice.json");

    private static OutcomePlan Evaluate(JsonObject rule) =>
        Evaluator.Evaluate(Context(Action("US.PAT.GRANTED", GrantedOn), UsPatent(), [Compile(rule)]));

    [Fact(DisplayName = "Notice: Notify and EmailDraft intents with their template ids, recipient roles and gates, in declared order")]
    public void Trigger_PlansNotifyAndEmailDraft()
    {
        var plan = Evaluate(GrantNotice());

        Assert.Empty(plan.Diagnostics);
        var notify = Assert.IsType<NotifyIntent>(plan.Intents[0]);
        Assert.Equal("PAT-GRANT-INTERNAL", notify.Template);
        Assert.Equal("PAT-GRANT-INTERNAL", notify.MemberKey);
        Assert.Equal("assignedAttorney1", notify.RecipientRole);
        Assert.Equal(RuleNotifyChannel.InApp, notify.Channel);
        Assert.Equal(ContentGate.Auto, notify.Gate);

        var email = Assert.IsType<EmailDraftIntent>(plan.Intents[1]);
        Assert.Equal("PAT-GRANT-CLIENT", email.Template);
        Assert.Equal("assignedToExternal", email.RecipientRole);
        Assert.True(email.External);
        Assert.Equal(ContentGate.Draft, email.Gate);
        Assert.Equal(GrantedOn, email.Trace.EffectiveDate);
        Assert.Contains(email.Trace.Facts, f => f.Name == "action.typeCode" && f.Value == "US.PAT.GRANTED");
        Assert.Equal(IntentId.Compute("action-0001", email.Rule, IntentKind.EmailDraft, "PAT-GRANT-CLIENT"), email.IntentId);
        Assert.Equal(2, plan.Intents.Count);
    }

    [Fact(DisplayName = "Notice: a Manual email gate is kept (a person writes and sends it)")]
    public void ManualEmail_IsKept()
    {
        var rule = GrantNotice();
        rule["outcomes"]![1]!["gate"] = "Manual";

        Assert.Equal(ContentGate.Manual, Assert.IsType<EmailDraftIntent>(Evaluate(rule).Intents[1]).Gate);
    }

    [Theory(DisplayName = "Notice negative: an email gated Auto or Confirm is never sent or loosened; it is a content defect and nothing is planned")]
    [InlineData("Auto")]
    [InlineData("Confirm")]
    public void AutoOrConfirmEmail_IsADefect(string gate)
    {
        var rule = GrantNotice();
        rule["outcomes"]![1]!["gate"] = gate;
        rule["outcomes"]![1]!["external"] = false;

        var plan = Evaluate(rule);

        Assert.Empty(plan.Intents);
        var diagnostic = Assert.Single(plan.Diagnostics);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, diagnostic.Kind);
        Assert.Equal("PAT-GRANT-CLIENT", diagnostic.MemberKey);
    }

    [Fact(DisplayName = "Notice negative: an outcome type a Notice may not use is a content defect")]
    public void ForeignOutcome_IsADefect()
    {
        var rule = GrantNotice();
        rule["outcomes"]!.AsArray().Add(JsonNode.Parse("""{ "type": "UpdateField", "gate": "Auto", "field": "asset.status.stageCode", "valueKind": "code", "value": "GRANTED" }"""));

        var plan = Evaluate(rule);

        Assert.Empty(plan.Intents);
        Assert.Equal(PlanDiagnosticKind.ContentDefect, Assert.Single(plan.Diagnostics).Kind);
    }

    [Fact(DisplayName = "Notice negative: out of scope (a trademark) plans and reports nothing")]
    public void OutOfScope_PlansNothing()
    {
        var plan = Evaluator.Evaluate(Context(
            Action("US.PAT.GRANTED", GrantedOn),
            Facts([("asset.office.st3Code", FactValue.OfText("US")), ("asset.ipType", FactValue.OfText("TRADEMARK"))]),
            [Compile(GrantNotice())]));

        Assert.Empty(plan.Intents);
        Assert.Empty(plan.Diagnostics);
    }
}
