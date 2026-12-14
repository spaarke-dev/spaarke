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

    // ── Task 421: Task assignee overrides name role codes of the closed set only (uac-r2 condition 2) ────────────

    private static JsonObject Assignment(params JsonObject[] overrides) =>
        Settings(s => s["taskAssignment"] = new JsonObject { ["overrides"] = new JsonArray(overrides) });

    private static JsonObject ByType(string taskType, string slot, string role) =>
        new() { ["taskType"] = taskType, ["assignees"] = new JsonObject { [slot] = role } };

    private static JsonObject ByRule(string ruleKey, string slot, string role) =>
        new() { ["ruleKey"] = ruleKey, ["assignees"] = new JsonObject { [slot] = role } };

    [Fact]
    public void Assignee_overrides_by_task_type_and_by_rule_of_the_release_pass()
    {
        var settings = Assignment(ByType("TM.RESP.OA", "assignedTo", "assignedParalegal1"), ByRule("US-DES-TERM", "assignedTo2", "assignedToExternal"));

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory(), Optional()]).Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{ "taskType": "TM.RESP.OA", "assignees": { "assignedTo": "assignedLawFirm1" } }""", "/taskAssignment/overrides/0/assignees/assignedTo")]
    [InlineData("""{ "taskType": "TM.RESP.OA", "assignees": { "assignedTo": "sprk_assignedattorney1" } }""", "/taskAssignment/overrides/0/assignees/assignedTo")]
    [InlineData("""{ "taskType": "TM.RESP.OA", "assignees": { "assignedTo1": "6a1f0000-0000-4000-8000-0000000c0001" } }""", "/taskAssignment/overrides/0/assignees/assignedTo1")]
    [InlineData("""{ "taskType": "TM.RESP.OA", "assignees": { "sprk_assignedto": "assignedAttorney1" } }""", "/taskAssignment/overrides/0/assignees/sprk_assignedto")]
    [InlineData("""{ "taskType": "TM.RESP.OA", "assignees": {} }""", "/taskAssignment/overrides/0/assignees")]
    [InlineData("""{ "taskType": "TM.RESP.OA", "ruleKey": "US-DES-TERM", "assignees": { "assignedTo": "assignedAttorney1" } }""", "/taskAssignment/overrides/0")]
    [InlineData("""{ "assignees": { "assignedTo": "assignedAttorney1" } }""", "/taskAssignment/overrides/0")]
    [InlineData("""{ "taskType": "TM.RESP.OA", "contact": "6a1f0000-0000-4000-8000-0000000c0001", "assignees": { "assignedTo": "assignedAttorney1" } }""", "/taskAssignment/overrides/0")]
    public void The_schema_refuses_a_column_a_contact_a_law_firm_an_unknown_slot_and_an_unscoped_override(string entry, string pointer)
    {
        var text = With(s => s["taskAssignment"] = new JsonObject { ["overrides"] = new JsonArray(JsonNode.Parse(entry)) });

        var problems = DocketingSettingsValidator.CheckShape(text, out var parsed);

        parsed.Should().BeNull();
        problems.Should().OnlyContain(p => p.Code == DocketingSettingsErrors.Invalid);
        problems.Should().Contain(p => p.Pointer == pointer);
        problems.Should().NotContain(p => p.Message.Contains("6a1f0000"), "never the value");
    }

    [Fact]
    public void The_server_closed_set_refuses_a_role_even_when_the_schema_let_it_through()
    {
        // CheckShape normally stops this. The C# check guards a schema that grew a code the server does not map (the two cannot drift).
        var settings = Defaults();
        settings["taskAssignment"] = JsonNode.Parse("""{ "overrides": [ { "ruleKey": "US-DES-TERM", "assignees": { "assignedTo": "assignedLawFirm1" } } ] }""");

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Optional()]).Should().ContainSingle().Which.Should().Be(new SettingsProblem(
            DocketingSettingsErrors.UnknownAssigneeRole, "/taskAssignment/overrides/0/assignees/assignedTo",
            "The value is not one of the assignee roles (assignedAttorney1, assignedAttorney2, assignedParalegal1, assignedParalegal2, assignedToInternal, assignedToExternal)."));
        DocketingSettingsValidator.CheckAgainstRelease(settings, null).Select(p => p.Code)
            .Should().BeEquivalentTo([DocketingSettingsErrors.UnknownAssigneeRole, DocketingSettingsErrors.NoRelease]);
    }

    [Fact]
    public void A_task_type_no_rule_creates_and_a_rule_not_in_the_release_are_refused()
    {
        var settings = Assignment(ByType("PAT.NOT.CREATED", "assignedTo", "assignedAttorney1"), ByRule("US-NOT-IN-RELEASE", "assignedTo", "assignedAttorney1"));

        var problems = DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory(), Optional()]);

        problems.Should().BeEquivalentTo(new[]
        {
            new SettingsProblem(DocketingSettingsErrors.UnknownTaskType, "/taskAssignment/overrides/0/taskType",
                "No rule of the applied rules release creates a Task of type PAT.NOT.CREATED, so the override covers nothing."),
            new SettingsProblem(DocketingSettingsErrors.UnknownRule, "/taskAssignment/overrides/1/ruleKey", "The rule US-NOT-IN-RELEASE is not in the applied rules release."),
        });
    }

    [Fact]
    public void The_same_task_type_or_rule_twice_is_refused()
    {
        var settings = Assignment(
            ByType("TM.RESP.OA", "assignedTo", "assignedAttorney1"), ByType("TM.RESP.OA", "assignedTo1", "assignedAttorney2"),
            ByRule("US-DES-TERM", "assignedTo", "assignedAttorney1"), ByRule("US-DES-TERM", "assignedTo", "assignedParalegal1"));

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory(), Optional()]).Should().BeEquivalentTo(new[]
        {
            new SettingsProblem(DocketingSettingsErrors.DuplicateAssigneeOverride, "/taskAssignment/overrides/1", "Another assignee override already names the same Task type."),
            new SettingsProblem(DocketingSettingsErrors.DuplicateAssigneeOverride, "/taskAssignment/overrides/3", "Another assignee override already names the same rule."),
        });
    }

    [Fact]
    public void An_assignee_override_with_no_release_cannot_be_checked()
    {
        DocketingSettingsValidator.CheckAgainstRelease(Assignment(ByType("TM.RESP.OA", "assignedTo", "assignedAttorney1")), null)
            .Should().ContainSingle().Which.Code.Should().Be(DocketingSettingsErrors.NoRelease);
    }

    [Fact]
    public void The_task_types_of_a_rule_are_its_members_watch_and_cycle_tasks()
    {
        DocketingSettingsValidator.TaskTypesOf(Mandatory().Document).Should().OnlyContain(t => t == "TM.RESP.OA");
        DocketingSettingsValidator.TaskTypesOf(Optional().Document).Should().Equal("DES.TERM.END");
    }

    // ── Task 407c: notice groups name a team role once, never a person role ─────────────────────────────────────

    private static JsonObject Group(string role, string teamId = "4070c000-0000-4000-8000-0000000000a1") => new() { ["role"] = role, ["teamId"] = teamId };

    [Fact(DisplayName = "407c (must not fire): notice groups for two team roles pass the schema and the service checks, with or without a release")]
    public void Notice_groups_for_team_roles_pass()
    {
        var settings = Settings(s => s["noticeGroups"] = new JsonObject { ["groups"] = new JsonArray(Group("ANNUITY_TEAM"), Group("DOCKETING_TEAM", "4070c000-0000-4000-8000-0000000000d1")) });

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Mandatory(), Optional()]).Should().BeEmpty();
        DocketingSettingsValidator.CheckAgainstRelease(settings, null).Should().BeEmpty("a notice group needs no release");
    }

    [Theory(DisplayName = "407c (must fire): the schema refuses a person role, a team named by name, an upper-case id and an unknown key")]
    [InlineData("""{ "role": "assignedParalegal1", "teamId": "4070c000-0000-4000-8000-0000000000a1" }""", "/noticeGroups/groups/0/role")]
    [InlineData("""{ "role": "ANNUITY_TEAM", "teamId": "Annuity Team" }""", "/noticeGroups/groups/0/teamId")]
    [InlineData("""{ "role": "ANNUITY_TEAM", "teamId": "4070C000-0000-4000-8000-0000000000A1" }""", "/noticeGroups/groups/0/teamId")]
    [InlineData("""{ "role": "ANNUITY_TEAM", "teamId": "4070c000-0000-4000-8000-0000000000a1", "roles": [] }""", "/noticeGroups/groups/0/roles")]
    public void The_schema_refuses_a_notice_group_that_is_not_a_team_role_and_a_team_id(string entry, string pointer)
    {
        var text = With(s => s["noticeGroups"] = new JsonObject { ["groups"] = new JsonArray(JsonNode.Parse(entry)) });

        var problems = DocketingSettingsValidator.CheckShape(text, out var parsed);

        parsed.Should().BeNull();
        problems.Should().OnlyContain(p => p.Code == DocketingSettingsErrors.Invalid);
        problems.Should().Contain(p => p.Pointer == pointer);
    }

    [Fact(DisplayName = "407c (must fire): a role named by two notice groups is refused at save")]
    public void A_role_named_twice_is_refused()
    {
        var settings = Settings(s => s["noticeGroups"] = new JsonObject { ["groups"] = new JsonArray(Group("ANNUITY_TEAM"), Group("ANNUITY_TEAM", "4070c000-0000-4000-8000-0000000000d1")) });

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Optional()]).Should().ContainSingle().Which.Should().Be(new SettingsProblem(
            DocketingSettingsErrors.DuplicateNoticeGroup, "/noticeGroups/groups/1/role", "Another notice group already names the same role."));
        DocketingSettingsValidator.CheckAgainstRelease(settings, null).Select(p => p.Code).Should().Equal(DocketingSettingsErrors.DuplicateNoticeGroup);
    }

    [Fact(DisplayName = "407c (must fire): the server refuses a person role in a notice group even when the schema let it through")]
    public void The_server_refuses_a_person_role_in_a_notice_group()
    {
        var settings = Defaults();
        settings["noticeGroups"] = new JsonObject { ["groups"] = new JsonArray(Group("assignedParalegal1")) };

        DocketingSettingsValidator.CheckAgainstRelease(settings, [Optional()]).Select(p => (p.Code, p.Pointer))
            .Should().Equal((DocketingSettingsErrors.NoticeGroupPersonRole, "/noticeGroups/groups/0/role"));
    }

    [Theory(DisplayName = "407c uac-r2 K5c (must fire): an upper-case code that names one person is refused as a notice group role, by the schema and by the service")]
    [InlineData("RESPONSIBLE_ATTORNEY")]
    [InlineData("CLIENT_CONTACT")]
    [InlineData("ASSIGNED_ATTORNEY_1")]
    [InlineData("ASSIGNED_ATTORNEY_2")]
    [InlineData("ASSIGNED_PARALEGAL_1")]
    [InlineData("ASSIGNED_PARALEGAL_2")]
    [InlineData("ASSIGNED_TO_INTERNAL")]
    [InlineData("ASSIGNED_TO_EXTERNAL")]
    public void An_upper_case_person_code_is_refused_as_a_notice_group_role(string role)
    {
        var settings = Defaults();
        settings["noticeGroups"] = new JsonObject { ["groups"] = new JsonArray(Group("ANNUITY_TEAM"), Group(role, "4070c000-0000-4000-8000-0000000000d1")) };

        DocketingSettingsValidator.CheckShape(settings.ToJsonString(), out _).Should().Contain(p => p.Code == DocketingSettingsErrors.Invalid && p.Pointer == "/noticeGroups/groups/1/role",
            "the schema closes the role to the teamRole list (RV074 follow-up)");
        DocketingSettingsValidator.CheckAgainstRelease(settings, [Optional()]).Select(p => (p.Code, p.Pointer))
            .Should().Equal((DocketingSettingsErrors.NoticeGroupPersonRole, "/noticeGroups/groups/1/role"));
        DocketingSettingsValidator.CheckAgainstRelease(settings, null).Select(p => p.Code).Should().Equal(DocketingSettingsErrors.NoticeGroupPersonRole);
    }

    [Theory(DisplayName = "407c owner decision 3 / uac-r2 hard maximum: noticeGroups.maxMembers is a whole number in 1..500 (must fire outside, must not fire inside)")]
    [InlineData("0", false)]
    [InlineData("501", false)]
    [InlineData("100000", false)]
    [InlineData("2.5", false)]
    [InlineData("\"50\"", false)]
    [InlineData("1", true)]
    [InlineData("50", true)]
    [InlineData("500", true)]
    public void The_notice_group_cap_is_bounded(string cap, bool valid)
    {
        var settings = Defaults();
        settings["noticeGroups"] = new JsonObject { ["groups"] = new JsonArray(Group("ANNUITY_TEAM")), ["maxMembers"] = JsonNode.Parse(cap) };

        var shape = DocketingSettingsValidator.CheckShape(settings.ToJsonString(), out _);

        if (valid)
            shape.Should().BeEmpty();
        else
            shape.Should().Contain(p => p.Code == DocketingSettingsErrors.Invalid && p.Pointer == "/noticeGroups/maxMembers");
    }

    [Theory(DisplayName = "407c RV074 follow-up (must not fire): each closed notice team role code passes the schema and the service")]
    [InlineData("ANNUITY_TEAM")]
    [InlineData("DOCKETING_TEAM")]
    public void A_team_code_passes(string role)
    {
        var settings = Settings(s => s["noticeGroups"] = new JsonObject { ["groups"] = new JsonArray(Group(role)) });

        DocketingSettingsValidator.CheckShape(settings.ToJsonString(), out _).Should().BeEmpty();
        DocketingSettingsValidator.CheckAgainstRelease(settings, [Optional()]).Should().BeEmpty();
    }

    [Theory(DisplayName = "407c RV074 follow-up (must fire): a code outside the closed notice team list is refused by the schema and by the service (no free text)")]
    [InlineData("RESPONSIBLE_ATTORNEY_TEAM")]
    [InlineData("LEGAL_TEAM")]
    [InlineData("annuity_team")]
    public void An_unknown_team_code_is_refused(string role)
    {
        var settings = Defaults();
        settings["noticeGroups"] = new JsonObject { ["groups"] = new JsonArray(Group(role)) };

        DocketingSettingsValidator.CheckShape(settings.ToJsonString(), out _).Should().Contain(p => p.Code == DocketingSettingsErrors.Invalid && p.Pointer == "/noticeGroups/groups/0/role");
        DocketingSettingsValidator.CheckAgainstRelease(settings, [Optional()]).Select(p => (p.Code, p.Pointer))
            .Should().Equal((DocketingSettingsErrors.NoticeGroupUnknownRole, "/noticeGroups/groups/0/role"));
    }
}
