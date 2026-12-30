using System.Text;
using System.Text.Json.Nodes;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;
using Xunit;

namespace Spaarke.Rules.Tests.Validation;

/// <summary>
/// A rule for a closed right (task 405ah slice E1, rules E1.1 to E1.3): the marker is true or absent, what a marked rule may be is a
/// closed list, and the closing codes and the marker go together. Which types the model has is read from the model, so a new rule type or
/// outcome type fails here until it is named.
/// </summary>
public class ClosedRightRuleTests
{
    private const string Cycle = "rule.valid.cycle-schedule.json";

    private static readonly string[] MarkedCodes =
    [
        DiagnosticCodes.ClosedRightRuleType,
        DiagnosticCodes.ClosedRightOutcome,
        DiagnosticCodes.ClosedRightBlockClosing,
        DiagnosticCodes.ClosedRightTrigger,
        DiagnosticCodes.ClosingTriggerWithoutMarker,
    ];

    [Theory(DisplayName = "A marked rule that only plans Tasks is accepted, at load and at publish, and is written back with its marker")]
    [InlineData("SYS.RIGHT.LAPSED_FEE")]
    [InlineData("SYS.RIGHT.LAPSED_ANSWER")]
    [InlineData("SYS.RIGHT.GIVEN_UP")]
    public void AMarkedTaskRule_IsAccepted(string trigger)
    {
        var rule = ClosedRightFixture.MarkedRule(trigger);
        Assert.Contains(rule["members"]!.AsArray(), member => member!["finalDueMember"] is not null);
        var references = ReferenceFixtures.For(rule, []);

        foreach (var stage in new[] { RuleValidationStage.Load, RuleValidationStage.Publish })
        {
            var report = ValidatorTestSupport.Validate(rule, references.Context(stage));
            Assert.True(report.Diagnostics.Count == 0, ValidatorTestSupport.Describe(report));
        }

        var document = RuleJson.Parse(rule.ToJsonString());
        Assert.True(document.ClosedRight);
        Assert.Contains("\"closedRight\":true", Encoding.UTF8.GetString(CanonicalJson.Serialize(document)), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "The closing codes a rule may name are the three of rule E1.3")]
    public void TheClosingCodesAreTheThree() =>
        Assert.Equal(["SYS.RIGHT.LAPSED_FEE", "SYS.RIGHT.LAPSED_ANSWER", "SYS.RIGHT.GIVEN_UP"], ClosedRightTriggers.All);

    // ── Every rule type ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Every rule type of the model with an example of it, and whether a marked rule may have it.</summary>
    private static readonly Dictionary<RuleType, (string Example, bool Allowed)> RuleTypes = new()
    {
        [RuleType.DeadlineFamily] = (ClosedRightFixture.Example, true),
        [RuleType.Watch] = ("rule.valid.watch.json", false),
        [RuleType.CycleSchedule] = (Cycle, false),
        [RuleType.FieldDerivation] = ("rule.valid.field-derivation.json", false),
        [RuleType.Notice] = ("rule.valid.notice.json", false),
    };

    [Fact(DisplayName = "Every rule type of the model is named as allowed or refused for a marked rule")]
    public void EveryRuleTypeIsNamed() => Assert.Equal(Enum.GetValues<RuleType>().Order(), RuleTypes.Keys.Order());

    public static IEnumerable<object[]> RuleTypeRows() => Enum.GetValues<RuleType>().Select(type => new object[] { type });

    [Theory(DisplayName = "A marked rule of a type other than DeadlineFamily is refused (ACycleSchedule_IsRefused among them)")]
    [MemberData(nameof(RuleTypeRows))]
    public void OnlyADeadlineFamilyMayBeMarked(RuleType type)
    {
        var (example, allowed) = RuleTypes[type];
        var rule = ValidatorTestSupport.Example(example);
        ClosedRightFixture.Mark(rule);

        var found = ValidatorTestSupport.Validate(rule).Of(DiagnosticCodes.ClosedRightRuleType).ToList();

        if (allowed)
        {
            Assert.Empty(found);
        }
        else
        {
            var finding = Assert.Single(found);
            Assert.Equal(ContentSeverity.Error, finding.Severity);
            Assert.Equal("/closedRight", finding.Pointer);
        }
    }

    // ── Every outcome kind ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One outcome of every kind of the model. A marked rule may have none of them.</summary>
    private static readonly Dictionary<string, string> Outcomes = new(StringComparer.Ordinal)
    {
        ["CreateEvent"] = """{ "type": "CreateEvent", "gate": "Auto", "eventKind": "SystemAction", "actionTypeCode": "US.PAT.LAPSED" }""",
        ["CloseEvent"] = """{ "type": "CloseEvent", "gate": "Auto", "taskTypes": ["PAT.RESP.OA"], "closeOutcome": "NotApplicable" }""",
        ["SupersedeEvent"] = """{ "type": "SupersedeEvent", "gate": "Auto", "taskTypes": ["PAT.RESP.OA"] }""",
        ["UpdateField"] = """{ "type": "UpdateField", "gate": "Auto", "field": "asset.status.stageCode", "valueKind": "code", "value": "PENDING" }""",
        ["CreateRecord"] = """{ "type": "CreateRecord", "gate": "Confirm", "recordKind": "FILING", "relation": "CHILD" }""",
        ["CreateFamilyMembers"] = """{ "type": "CreateFamilyMembers", "gate": "Confirm", "purpose": "national-phase", "memberSource": "offices", "memberKey": "office", "filingTypeCode": "US-NP", "relation": "CHILD" }""",
        ["Notify"] = """{ "type": "Notify", "gate": "Auto", "template": "LAPSE", "recipientRole": "assignedAttorney1", "channel": "inApp" }""",
        ["Email"] = """{ "type": "Email", "gate": "Draft", "template": "LAPSE", "recipientRole": "assignedAttorney1", "external": false }""",
        ["UpdateRecordFamily"] = """{ "type": "UpdateRecordFamily" }""",
        ["CalendarEntry"] = """{ "type": "CalendarEntry" }""",
        ["CreateTodo"] = """{ "type": "CreateTodo" }""",
    };

    [Fact(DisplayName = "Every outcome kind of the model is named as refused for a marked rule")]
    public void EveryOutcomeKindIsNamed() =>
        Assert.Equal(
            RuleJson.Options.GetTypeInfo(typeof(RuleOutcome)).PolymorphismOptions!.DerivedTypes.Select(d => (string)d.TypeDiscriminator!).Order(StringComparer.Ordinal),
            Outcomes.Keys.Order(StringComparer.Ordinal));

    public static IEnumerable<object[]> OutcomeRows() => Outcomes.Keys.Select(kind => new object[] { kind });

    [Theory(DisplayName = "A marked rule with an outcome is refused, whatever its kind: a field and a stage among them")]
    [MemberData(nameof(OutcomeRows))]
    public void EachForbiddenOutcome_IsRefused(string kind)
    {
        var rule = ClosedRightFixture.MarkedRule();
        rule["outcomes"] = new JsonArray(JsonNode.Parse(Outcomes[kind]));

        var finding = Assert.Single(ValidatorTestSupport.Validate(rule).Of(DiagnosticCodes.ClosedRightOutcome));

        Assert.Equal(ContentSeverity.Error, finding.Severity);
        Assert.Equal("/outcomes/0/type", finding.Pointer);
        Assert.Equal(kind, finding.Value);
    }

    [Fact(DisplayName = "An unmarked rule keeps its outcomes (must not fire)")]
    public void AnUnmarkedRuleKeepsItsOutcomes()
    {
        var rule = ValidatorTestSupport.Example(ClosedRightFixture.Example);
        rule["outcomes"] = new JsonArray(JsonNode.Parse(Outcomes["CloseEvent"]));

        var report = ValidatorTestSupport.Validate(rule);

        Assert.DoesNotContain(report.Diagnostics, finding => MarkedCodes.Contains(finding.Code, StringComparer.Ordinal));
    }

    [Fact(DisplayName = "A marked rule with a block-closing Action is refused")]
    public void ABlockClosingAction_IsRefused()
    {
        var rule = ClosedRightFixture.MarkedRule();
        rule["blockClosingActions"] = ValidatorTestSupport.Example(ClosedRightFixture.Example)["blockClosingActions"]!.DeepClone();

        var finding = Assert.Single(ValidatorTestSupport.Validate(rule).Diagnostics, f => f.Code == DiagnosticCodes.ClosedRightBlockClosing);

        Assert.Equal(ContentSeverity.Error, finding.Severity);
        Assert.Equal("/blockClosingActions", finding.Pointer);
    }

    // ── The trigger and the marker go together ───────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "A marked rule on any other Action is refused, also on the closing code no rule may name")]
    [InlineData("US.PAT.OA.NONFINAL.MAILED")]
    [InlineData("SYS.TASK.MISSED")]
    [InlineData("SYS.RIGHT.CLOSED_UNKNOWN")]
    [InlineData("SYS.RIGHT.LAPSED_FEE.AGAIN")]
    public void AnotherTrigger_IsRefused(string trigger)
    {
        var finding = Assert.Single(ValidatorTestSupport.Validate(ClosedRightFixture.MarkedRule(trigger)).Of(DiagnosticCodes.ClosedRightTrigger));

        Assert.Equal(ContentSeverity.Error, finding.Severity);
        Assert.Equal("/match/trigger", finding.Pointer);
        Assert.Equal(trigger, finding.Value);
    }

    [Theory(DisplayName = "An unmarked rule on a SYS.RIGHT code is refused")]
    [InlineData("SYS.RIGHT.LAPSED_FEE")]
    [InlineData("SYS.RIGHT.LAPSED_ANSWER")]
    [InlineData("SYS.RIGHT.GIVEN_UP")]
    [InlineData("SYS.RIGHT.CLOSED_UNKNOWN")]
    public void AnUnmarkedRuleOnAClosingCode_IsRefused(string trigger)
    {
        var rule = ValidatorTestSupport.Example(ClosedRightFixture.Example);
        rule["match"]!["trigger"] = trigger;

        var finding = Assert.Single(ValidatorTestSupport.Validate(rule).Of(DiagnosticCodes.ClosingTriggerWithoutMarker));

        Assert.Equal(ContentSeverity.Error, finding.Severity);
        Assert.Equal("/match/trigger", finding.Pointer);
    }

    [Fact(DisplayName = "An unmarked rule with a closing code second in a list of triggers is refused at that place")]
    public void AClosingCodeInATriggerList_IsRefused()
    {
        var rule = ValidatorTestSupport.Example(Cycle);
        rule["match"]!["trigger"] = new JsonArray("US.PAT.GRANTED", ClosedRightTriggers.GivenUp);

        var finding = Assert.Single(ValidatorTestSupport.Validate(rule).Of(DiagnosticCodes.ClosingTriggerWithoutMarker));

        Assert.Equal("/match/trigger/1", finding.Pointer);
    }

    [Theory(DisplayName = "closedRight is true or absent: any other value does not load")]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("\"true\"")]
    public void False_IsRefused(string value)
    {
        var rule = ClosedRightFixture.MarkedRule();
        rule["closedRight"] = JsonNode.Parse(value);

        var finding = Assert.Single(ValidatorTestSupport.Validate(rule).Diagnostics);

        Assert.Equal(DiagnosticCodes.SchemaViolation, finding.Code);
        Assert.Equal("/closedRight", finding.Pointer);
    }
}
