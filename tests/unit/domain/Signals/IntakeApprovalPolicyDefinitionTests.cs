using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// spaarke-intake-pipeline-r1 tasks 017 and 016: the intake Decide-lane policy definition (<c>config/intake-approval.policies.json</c>,
/// applied by <c>scripts/intake/Apply-IntakeApprovalPolicy.ps1</c>) passes the gates the evaluator applies at run time: the rule-body
/// schema and compiler with the literal template (<see cref="PolicyVersionValidator.ValidateForSave"/>), and the decision plan against the
/// closed Decide-lane catalog (<see cref="DecisionPlanService.Resolve"/>). It pins what the run relies on: two Decide-lane policies on the
/// service request, the approval matching on the Awaiting approval stage only and offering exactly the two intake actions, the triage
/// matching on the Needs triage stage only and offering complete-triage alone; neither counts toward suppression.
/// </summary>
/// <remarks>Maintain-class (ADR-038, <c>tests/unit/domain/**</c>).</remarks>
[Trait("status", "new")]
public class IntakeApprovalPolicyDefinitionTests
{
    private const string Approval = "POL-INTAKE-APPROVAL";
    private const string Triage = "POL-INTAKE-TRIAGE";

    private static readonly DateTimeOffset RunAt = new(2026, 11, 28, 3, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> Codes => new() { Approval, Triage };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "server", "api", "Sprk.Bff.Api", "Program.cs"))) return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate the repository root from " + AppContext.BaseDirectory);
    }

    [Fact]
    public void TheTriggersContextPolicyCode_IsTheSeededApprovalPolicy()
    {
        Sprk.Bff.Api.Services.Intake.IntakeRunJobHandler.ApprovalPolicyCode.Should().Be(Approval);
        Policy(Sprk.Bff.Api.Services.Intake.IntakeRunJobHandler.ApprovalPolicyCode).Should().NotBeNull("the code names a policy in config/intake-approval.policies.json");
    }

    private static JsonObject Definition() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "config", "intake-approval.policies.json")))!.AsObject();

    private static JsonObject Policy(string code) =>
        Definition()["policies"]!.AsArray().Select(p => p!.AsObject()).Single(p => p["code"]!.GetValue<string>() == code);

    private static JsonObject Version(string code) =>
        Policy(code)["versions"]!.AsArray().Select(v => v!.AsObject()).Single(v => (int)v["versionNumber"]! == (int)Policy(code)["currentVersion"]!);

    private static PredicateCompiler Compiler() => new(new RuleBodySchemaValidator(), new FakeTimeProvider(RunAt));

    private static PolicyVersionValidator Validator() =>
        new(new RuleBodySchemaValidator(), Compiler(), NullLogger<PolicyVersionValidator>.Instance);

    private static string Compact(JsonNode node) =>
        node.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static DecisionPlanResolution Plan(string code) => DecisionPlanService.Resolve(Compact(Version(code)["decisionPlan"]!), DecisionLane.Decide);

    [Fact]
    public void TheDefinition_HoldsTheApprovalAndTheTriagePolicies_WithDistinctFixedIds()
    {
        Definition()["kind"]!.GetValue<string>().Should().Be("intake-approval-policies");
        var policies = Definition()["policies"]!.AsArray().Select(p => p!.AsObject()).ToList();
        policies.Select(p => p["code"]!.GetValue<string>()).Should().Equal(Approval, Triage);
        policies.Select(p => p["policyId"]!.GetValue<string>()).Should().OnlyHaveUniqueItems();
        policies.SelectMany(p => p["versions"]!.AsArray()).Select(v => v!["versionId"]!.GetValue<string>()).Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [MemberData(nameof(Codes))]
    public void EachPolicy_IsADecideLanePolicy_OnTheServiceRequest_ThatNeverCountsTowardSuppression(string code)
    {
        var policy = Policy(code);
        policy["lane"]!.GetValue<string>().Should().Be("Decide");
        policy["subjectType"]!.GetValue<string>().Should().Be("Service Request");
        policy["countsTowardSuppression"]!.GetValue<bool>().Should().BeFalse("D-11: an intake item is never suppressed by other Signals");
        // Task 019: both policies carry the intake work type (label of sprk_worktype 100000006), so the Console counts them under their own card.
        policy["workType"]!.GetValue<string>().Should().Be("Review intake requests");
        // The script creates the policy disabled; the owner turns it on.
        policy.ContainsKey("enabled").Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(Codes))]
    public void TheCurrentVersion_PassesValidateForSave_WithALiteralTemplate(string code)
    {
        var version = Version(code);

        var result = Validator().ValidateForSave(version["ruleType"]!.GetValue<string>(), Compact(version["ruleBody"]!), version["messageTemplate"]!.GetValue<string>());

        result.IsValid.Should().BeTrue(string.Join("; ", result.Errors));
        version["messageTemplate"]!.GetValue<string>().Should().NotContain("{{", "ADR-015: the Signal text names no request content");
        version["shortHeadline"]!.GetValue<string>().Should().NotContain("{{");
    }

    [Theory]
    [InlineData(Approval, IntakeRequestStages.AwaitingApproval, 100000003)]
    [InlineData(Triage, IntakeRequestStages.NeedsTriage, 100000002)]
    public void TheCompiledQuery_MatchesTheServiceRequest_OnItsStageOnly(string code, int stage, int literal)
    {
        var compiled = Compiler().Compile(Compact(Version(code)["ruleBody"]!));

        compiled.SubjectEntity.Should().Be(IntakeRunStore.RequestEntity);
        var entity = XElement.Parse(compiled.FetchXml).Element("entity")!;
        entity.Elements("link-entity").Should().BeEmpty();
        entity.Element("filter")!.Elements("condition")
            .Select(c => (c.Attribute("attribute")!.Value, c.Attribute("operator")!.Value, (string?)c.Attribute("value")))
            .Should().Equal(("sprk_intakestage", "eq", stage.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        stage.Should().Be(literal);
    }

    [Fact]
    public void TheApprovalPlan_OffersExactlyApproveAndReject_AsMutuallyExclusiveActions_WithNoNextSteps()
    {
        var resolution = Plan(Approval);

        resolution.IsRefused.Should().BeFalse(resolution.RefusalReason);
        resolution.Plan!.Actions.Select(a => a.Code).Should().Equal(DecisionActionCatalog.ApproveIntakeCode, DecisionActionCatalog.RejectIntakeCode);
        resolution.Plan.NextSteps.Should().BeEmpty();
        DecisionActionCatalog.FirstConflict([DecisionActionCatalog.ApproveIntakeCode, DecisionActionCatalog.RejectIntakeCode])
            .Should().NotBeNull("exactly one of the two is taken");
        DecisionActionCatalog.IsIntakeDecisionPlan(resolution.Plan.Actions.Select(a => a.Code)).Should().BeTrue();
    }

    [Fact]
    public void TheTriagePlan_OffersCompleteTriageAlone_WithNoNextSteps_AndItNeverResolvesTheSignal()
    {
        var resolution = Plan(Triage);

        resolution.IsRefused.Should().BeFalse(resolution.RefusalReason);
        resolution.Plan!.Actions.Select(a => a.Code).Should().Equal(DecisionActionCatalog.CompleteTriageCode);
        resolution.Plan.NextSteps.Should().BeEmpty();
        DecisionActionCatalog.IsIntakeDecisionPlan(resolution.Plan.Actions.Select(a => a.Code)).Should().BeTrue();

        // The Signal closes ConditionCleared on the re-evaluation, never Acted, so a later Needs triage raises a new item.
        var action = DecisionActionCatalog.All.Single(a => a.Code == DecisionActionCatalog.CompleteTriageCode);
        action.PlanLane.Should().Be(DecisionLane.Decide);
        action.ResolvesSignal.Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(Codes))]
    public void ThePlan_OffersNoDismissalReason_BecauseTheCommitRouteNeverDismissesAnIntakeItem(string code)
    {
        Plan(code).Plan!.DismissalReasons.Should().BeEmpty("the commit route refuses every dismissal of an intake item, so none is offered");
    }

    [Fact]
    public void AnOrdinaryDecidePlan_StillOffersItsDismissalReasons_AndIsNotAnIntakePlan()
    {
        var resolution = DecisionPlanService.Resolve("""{"actions":["send-budget-inquiry","approve-variance"],"nextSteps":[]}""", DecisionLane.Decide);

        resolution.Plan!.DismissalReasons.Should().Equal(DecisionActionCatalog.DismissalReasons(DecisionLane.Decide)).And.NotBeEmpty();
        DecisionActionCatalog.IsIntakeDecisionPlan(["send-budget-inquiry", "approve-variance"]).Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(Codes))]
    public void ThePlan_IsRefusedAsADoLanePlan(string code)
    {
        DecisionPlanService.Resolve(Compact(Version(code)["decisionPlan"]!), DecisionLane.Do).IsRefused.Should().BeTrue();
    }

    [Theory]
    [InlineData(Approval, new[] { DecisionActionCatalog.ApproveIntakeCode, DecisionActionCatalog.RejectIntakeCode })]
    [InlineData(Triage, new[] { DecisionActionCatalog.CompleteTriageCode })]
    public void TheProposedAction_NamesOnlyPlanCodes(string code, string[] expected)
    {
        var proposed = Version(code)["proposedAction"]!.GetValue<string>();
        var named = DecisionActionCatalog.All.Where(a => proposed.Contains(a.Code, StringComparison.Ordinal)).Select(a => a.Code);

        named.Should().BeEquivalentTo(expected);
    }
}
