using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Admin;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Admin.SettingsTestData;

namespace Sprk.Bff.Api.Tests.Services.Rules.Admin;

/// <summary>spaarke-rules-engine-r1 task 418: the settings checks (schema, Mandatory rules, gates only tighten).</summary>
public class DocketingSettingsValidatorTests
{
    // US-TM-OA-RESPONSE: Mandatory members (gate Auto), a closure group RESPONSE closed at Confirm, a block close.
    private static CompiledRule Mandatory(Action<JsonObject>? edit = null) => Rule("US-TM-OA-RESPONSE", edit);

    // US-DES-TERM: one Recommended member at Auto.
    private static CompiledRule Optional(Action<JsonObject>? edit = null) => Rule("US-DES-TERM", edit);

    private static JsonObject Settings(Action<JsonObject> edit)
    {
        var settings = Defaults();
        edit(settings);
        DocketingSettingsValidator.CheckShape(settings.ToJsonString(), out var parsed).Should().BeEmpty();
        return parsed!;
    }

    private static JsonObject Override(string ruleKey, string gate, string? outcomeType = null)
    {
        var entry = new JsonObject { ["ruleKey"] = ruleKey, ["gate"] = gate };
        if (outcomeType is not null)
        {
            entry["outcomeType"] = outcomeType;
        }

        return entry;
    }

    [Fact]
    public void The_committed_default_settings_pass_the_schema()
    {
        DocketingSettingsValidator.CheckShape(DocketingSettingsValidator.DefaultSettingsText, out var parsed).Should().BeEmpty();
        parsed.Should().NotBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"profile\":\"Standard\",\"profile\":\"Essential\"}")]
    public void A_body_that_is_not_one_settings_object_is_invalid(string text)
    {
        DocketingSettingsValidator.CheckShape(text, out var parsed).Should().ContainSingle().Which.Code.Should().Be(DocketingSettingsErrors.Invalid);
        parsed.Should().BeNull();
    }

    [Fact]
    public void A_schema_violation_is_invalid_with_its_pointer_and_never_the_value()
    {
        var text = With(s => s["profile"] = "Everything-SECRET");

        var problems = DocketingSettingsValidator.CheckShape(text, out _);

        problems.Should().NotBeEmpty();
        problems.Should().OnlyContain(p => p.Code == DocketingSettingsErrors.Invalid);
        problems.Should().Contain(p => p.Pointer == "/profile");
        problems.Should().NotContain(p => p.Message.Contains("SECRET"));
    }

    [Fact]
    public void manualValuesWin_cannot_be_turned_off()
    {
        DocketingSettingsValidator.CheckShape(With(s => s["manualValuesWin"] = false), out _).Should().NotBeEmpty();
    }

    [Fact]
    public void A_body_over_the_column_limit_is_invalid()
    {
        var text = With(s => s["description"] = new string('x', 100_001));
        DocketingSettingsValidator.CheckShape(text, out _).Should().ContainSingle().Which.Code.Should().Be(DocketingSettingsErrors.Invalid);
    }

    [Fact]
    public void Excluding_a_Mandatory_rule_is_refused()
    {
        var settings = Settings(s => s["ruleApplicability"]!["excludedRuleKeys"] = new JsonArray("US-TM-OA-RESPONSE"));

        var problems = DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory(), Optional()]);

        problems.Should().ContainSingle().Which.Should().Be(new SettingsProblem(
            DocketingSettingsErrors.MandatoryRule, "/ruleApplicability/excludedRuleKeys/0", "The rule US-TM-OA-RESPONSE is Mandatory and cannot be switched off."));
    }

    [Theory]
    [InlineData("jurisdiction", "US")]
    [InlineData("ipType", "TRADEMARK")]
    [InlineData("practiceGroup", "TRADEMARKS")]
    public void A_bulk_disable_that_reaches_a_Mandatory_rule_is_refused(string scopeKind, string value)
    {
        // uac-r2 pass 1, 418b: the schema's "never reaches a Mandatory rule" is a 400. A practice group is not a property of a rule, so its
        // disable reaches every rule (fail closed).
        var settings = Settings(s => s["ruleApplicability"]!["entries"] = new JsonArray(Entry(scopeKind, value, enabled: false)));

        var problems = DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory(), Optional()]);

        problems.Should().ContainSingle().Which.Should().Match<SettingsProblem>(p =>
            p.Code == DocketingSettingsErrors.MandatoryRule && p.Pointer == "/ruleApplicability/entries/0" && p.Message.Contains("US-TM-OA-RESPONSE"));
    }

    [Fact]
    public void A_bulk_disable_of_the_Mandatory_rules_rule_type_is_refused()
    {
        var ruleType = Mandatory().Document.RuleType.ToString();
        var settings = Settings(s => s["ruleApplicability"]!["entries"] = new JsonArray(Entry("ruleType", ruleType, enabled: false)));

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory()]).Should().ContainSingle()
            .Which.Code.Should().Be(DocketingSettingsErrors.MandatoryRule);
    }

    [Theory]
    [InlineData("jurisdiction", "EP", false)]
    [InlineData("ipType", "DESIGN", false)]
    [InlineData("jurisdiction", "US", true)]
    [InlineData("practiceGroup", "TRADEMARKS", true)]
    public void A_bulk_entry_that_reaches_no_Mandatory_rule_or_enables_passes(string scopeKind, string value, bool enabled)
    {
        var settings = Settings(s => s["ruleApplicability"]!["entries"] = new JsonArray(Entry(scopeKind, value, enabled)));

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory(), Optional()]).Should().BeEmpty();
    }

    [Fact]
    public void A_bulk_disable_with_no_release_applied_cannot_be_checked()
    {
        var settings = Settings(s => s["ruleApplicability"]!["entries"] = new JsonArray(Entry("ipType", "DESIGN", enabled: false)));

        DocketingSettingsValidator.CheckAgainstRelease(settings, null).Should().ContainSingle()
            .Which.Code.Should().Be(DocketingSettingsErrors.NoRelease);
    }

    private static JsonObject Entry(string scopeKind, string value, bool enabled) =>
        new() { ["scopeKind"] = scopeKind, ["values"] = new JsonArray(value), ["enabled"] = enabled };

    [Fact]
    public void Excluding_a_rule_that_is_not_Mandatory_passes()
    {
        var settings = Settings(s => s["ruleApplicability"]!["excludedRuleKeys"] = new JsonArray("US-DES-TERM"));

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory(), Optional()]).Should().BeEmpty();
    }

    [Fact]
    public void A_rule_key_not_in_the_release_is_refused()
    {
        var settings = Settings(s => s["ruleApplicability"]!["excludedRuleKeys"] = new JsonArray("US-NO-SUCH-RULE"));

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory()]).Should().ContainSingle()
            .Which.Code.Should().Be(DocketingSettingsErrors.UnknownRule);
    }

    [Fact]
    public void Suppressing_a_Mandatory_rules_reminder_set_is_refused_and_another_set_passes()
    {
        var mandatory = Mandatory(doc => doc["members"]![0]!["reminders"] = "OA-RESPONSE");
        var optional = Optional(doc => doc["members"]![0]!["reminders"] = "DES-TERM");

        var refused = DocketingSettingsValidator.CheckAgainstRelease(
            Settings(s => s["reminders"]!["suppressedReminderSets"] = new JsonArray("OA-RESPONSE")), [mandatory, optional]);
        var allowed = DocketingSettingsValidator.CheckAgainstRelease(
            Settings(s => s["reminders"]!["suppressedReminderSets"] = new JsonArray("DES-TERM")), [mandatory, optional]);

        refused.Should().ContainSingle().Which.Code.Should().Be(DocketingSettingsErrors.MandatoryReminders);
        allowed.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Auto")]
    [InlineData("Draft")]
    public void A_gate_override_looser_than_a_Confirm_outcome_is_refused(string gate)
    {
        // The rule's RESPONSE closure group closes at Confirm: Confirm to Auto and Confirm to Draft both loosen it (GatePolicy.Rank).
        var settings = Settings(s => s["gateOverrides"] = new JsonArray(Override("US-TM-OA-RESPONSE", gate, "CloseEvent")));

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory()]).Should().ContainSingle()
            .Which.Code.Should().Be(DocketingSettingsErrors.GateLooserThanRule);
    }

    [Fact]
    public void A_gate_override_with_no_outcome_type_is_checked_against_every_gate_of_the_rule()
    {
        // Draft is stricter than the members' Auto but looser than the closure group's Confirm.
        var settings = Settings(s => s["gateOverrides"] = new JsonArray(Override("US-TM-OA-RESPONSE", "Draft")));

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory()]).Should().ContainSingle()
            .Which.Code.Should().Be(DocketingSettingsErrors.GateLooserThanRule);
    }

    [Theory]
    [InlineData("Confirm", "CloseEvent")]
    [InlineData("Manual", "CloseEvent")]
    [InlineData("Draft", "CreateEvent")]
    [InlineData("Confirm", null)]
    public void A_gate_override_as_strict_or_stricter_passes(string gate, string? outcomeType)
    {
        var settings = Settings(s => s["gateOverrides"] = new JsonArray(Override("US-TM-OA-RESPONSE", gate, outcomeType)));

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory()]).Should().BeEmpty();
    }

    [Fact]
    public void A_gate_override_on_an_outcome_type_the_rule_does_not_have_is_refused()
    {
        var settings = Settings(s => s["gateOverrides"] = new JsonArray(Override("US-DES-TERM", "Manual", "Email")));

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Optional()]).Should().ContainSingle()
            .Which.Code.Should().Be(DocketingSettingsErrors.GateScopeEmpty);
    }

    [Fact]
    public void Settings_that_name_rules_with_no_release_applied_are_refused_and_plain_settings_pass()
    {
        var naming = Settings(s => s["gateOverrides"] = new JsonArray(Override("US-DES-TERM", "Manual")));

        var suppressing = Settings(s => s["reminders"]!["suppressedReminderSets"] = new JsonArray("OA-RESPONSE"));

        DocketingSettingsValidator.CheckAgainstRelease(naming, null).Should().ContainSingle().Which.Code.Should().Be(DocketingSettingsErrors.NoRelease);
        DocketingSettingsValidator.CheckAgainstRelease(suppressing, null).Should().ContainSingle().Which.Code.Should().Be(DocketingSettingsErrors.NoRelease);
        DocketingSettingsValidator.CheckAgainstRelease(Defaults(), null).Should().BeEmpty();
    }

    [Fact]
    public void Every_gate_the_evaluator_assigns_is_covered()
    {
        var gates = DocketingSettingsValidator.GatesOf(Mandatory().Document).ToList();

        gates.Should().Contain(("CreateEvent", Spaarke.Rules.Model.ContentGate.Auto));
        gates.Should().Contain(("CloseEvent", Spaarke.Rules.Model.ContentGate.Confirm), "the RESPONSE closure group and the block close of a Mandatory block");
    }
}
