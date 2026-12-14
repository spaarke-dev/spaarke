using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Admin.SettingsTestData;

namespace Sprk.Bff.Api.Tests.Services.Rules.Admin;

/// <summary>spaarke-rules-engine-r1 task 418: the settings version and gate snapshot one run uses (the 401 and 402 hand-offs), and the index cache.</summary>
public class DocketingRunSettingsLoaderTests
{
    private static string WithOverrides(params JsonObject[] overrides) => With(s => s["gateOverrides"] = new JsonArray(overrides));

    [Fact]
    public async Task No_settings_policy_is_the_unversioned_run_with_no_gates()
    {
        var rows = new RuleSetFake();
        var settings = new DocketingRunSettingsLoader(new DocketingSettingsStore(rows.Service));

        (await settings.CurrentVersionAsync(CancellationToken.None)).Should().Be(EvaluateActionJobHandler.UnversionedSettings);
        settings.Gates.Should().BeSameAs(GateSettings.None);
    }

    [Fact]
    public async Task The_version_in_force_is_the_run_version_and_its_overrides_are_the_gates()
    {
        var rows = new RuleSetFake();
        rows.Add(Version(1, Text(Defaults()), DateTime.UtcNow));
        rows.Add(Version(2, WithOverrides(
            new JsonObject { ["ruleKey"] = "US-DES-TERM", ["gate"] = "Confirm" },
            new JsonObject { ["ruleKey"] = "US-TM-OA-RESPONSE", ["outcomeType"] = "SupersedeEvent", ["gate"] = "Manual" }), DateTime.UtcNow));
        rows.Add(Policy(VersionId(2)));
        var settings = new DocketingRunSettingsLoader(new DocketingSettingsStore(rows.Service));

        var version = await settings.CurrentVersionAsync(CancellationToken.None);

        version.Should().Be(VersionId(2).ToString("D"));
        settings.Gates.ByRuleKey.Should().Equal(new Dictionary<string, ContentGate> { ["US-DES-TERM"] = ContentGate.Confirm });
        settings.Gates.ByRuleKeyAndKind.Should().Equal(new Dictionary<(string, IntentKind), ContentGate> { [("US-TM-OA-RESPONSE", IntentKind.CloseTask)] = ContentGate.Manual });

        // A redelivery recorded under version 1 executes under version 1's gates (none), not the ones in force now.
        await settings.LoadGatesForAsync(VersionId(1).ToString("D"), CancellationToken.None);
        settings.Gates.Should().BeSameAs(GateSettings.None);
    }

    [Fact]
    public async Task A_recorded_version_that_is_not_a_settings_version_fails_closed()
    {
        var rows = new RuleSetFake();
        rows.Add(Version(1, Text(Defaults()), DateTime.UtcNow));
        rows.Add(Policy(VersionId(1)));
        var settings = new DocketingRunSettingsLoader(new DocketingSettingsStore(rows.Service));

        var unknown = () => settings.LoadGatesForAsync(Guid.NewGuid().ToString("D"), CancellationToken.None);
        var unreadable = () => settings.LoadGatesForAsync("v1", CancellationToken.None);

        await unknown.Should().ThrowAsync<DocketingSettingsUnavailableException>();
        await unreadable.Should().ThrowAsync<DocketingSettingsUnavailableException>();
    }

    // ── Task 421: the Task assignee overrides ride on the run's snapshot ──────────────────────────────────────────

    [Fact]
    public void The_assignee_overrides_are_read_by_task_type_and_by_rule_key_as_role_codes()
    {
        var body = With(s => s["taskAssignment"] = JsonNode.Parse("""
            { "overrides": [
                { "taskType": "DES.TERM.END", "assignees": { "assignedTo": "assignedParalegal1", "assignedTo2": "assignedToExternal" } },
                { "ruleKey": "US-TM-OA-RESPONSE", "assignees": { "assignedTo1": "assignedAttorney2" } } ] }
            """));

        var gates = DocketingRunSettingsLoader.GatesOf(body);

        gates.Should().NotBeSameAs(GateSettings.None, "an assignee override alone is a snapshot");
        gates.ByRuleKey.Should().BeEmpty();
        gates.Assignees.ByTaskType.Should().Equal(new Dictionary<string, TaskAssigneeCodes> { ["DES.TERM.END"] = new("assignedParalegal1", null, "assignedToExternal") });
        gates.Assignees.ByRuleKey.Should().Equal(new Dictionary<string, TaskAssigneeCodes> { ["US-TM-OA-RESPONSE"] = new(null, "assignedAttorney2", null) });
    }

    [Fact]
    public void No_task_assignment_or_no_overrides_is_no_assignee_override()
    {
        DocketingRunSettingsLoader.GatesOf(Text(Defaults())).Should().BeSameAs(GateSettings.None);
        DocketingRunSettingsLoader.GatesOf(With(s => s["taskAssignment"] = JsonNode.Parse("""{ "overrides": [] }"""))).Should().BeSameAs(GateSettings.None);
    }

    [Fact]
    public void An_unknown_role_code_in_a_stored_body_is_kept_as_text_so_the_creator_leaves_its_slot_blank()
    {
        // A body changed outside the settings service: the code is not guessed at or dropped here; TaskAssigneeRoles refuses it at create time
        // (blank slot, warning with the code: uac-r2 condition 2).
        var gates = DocketingRunSettingsLoader.GatesOf(With(s => s["taskAssignment"] = JsonNode.Parse("""
            { "overrides": [ { "ruleKey": "US-DES-TERM", "assignees": { "assignedTo": "assignedLawFirm1" } } ] }
            """)));

        gates.Assignees.ByRuleKey["US-DES-TERM"].AssignedTo.Should().Be("assignedLawFirm1");
        TaskAssigneeRoles.TryColumnOf("assignedLawFirm1", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("""{ "overrides": {} }""")]
    [InlineData("""[]""")]
    [InlineData("""{ "overrides": [ { "assignees": { "assignedTo": "assignedAttorney1" } } ] }""")]
    [InlineData("""{ "overrides": [ { "taskType": "DES.TERM.END", "ruleKey": "US-DES-TERM", "assignees": { "assignedTo": "assignedAttorney1" } } ] }""")]
    [InlineData("""{ "overrides": [ { "taskType": "DES.TERM.END", "assignees": {} } ] }""")]
    [InlineData("""{ "overrides": [ { "taskType": "DES.TERM.END", "assignees": { "assignedTo3": "assignedAttorney1" } } ] }""")]
    [InlineData("""{ "overrides": [ { "taskType": "DES.TERM.END", "assignees": { "assignedTo": 7 } } ] }""")]
    [InlineData("""{ "overrides": [ { "taskType": "DES.TERM.END", "assignees": { "assignedTo": "assignedAttorney1" } }, { "taskType": "DES.TERM.END", "assignees": { "assignedTo": "assignedAttorney2" } } ] }""")]
    public void A_task_assignment_section_that_does_not_read_fails_closed(string section)
    {
        var act = () => DocketingRunSettingsLoader.GatesOf(With(s => s["taskAssignment"] = JsonNode.Parse(section)));

        act.Should().Throw<DocketingSettingsUnavailableException>();
    }

    // ── Task 407c: the notice groups ride on the run's snapshot ─────────────────────────────────────────────────────

    [Fact(DisplayName = "407c: the notice groups are read as a team role code to its team id, and alone make a snapshot")]
    public void The_notice_groups_are_read_by_role_code()
    {
        var gates = DocketingRunSettingsLoader.GatesOf(With(s => s["noticeGroups"] = JsonNode.Parse("""
            { "groups": [ { "role": "ANNUITY_TEAM", "teamId": "4070c000-0000-4000-8000-0000000000a1" },
                          { "role": "DOCKETING_TEAM", "teamId": "4070c000-0000-4000-8000-0000000000d1" } ] }
            """)));

        gates.Should().NotBeSameAs(GateSettings.None, "a notice group alone is a snapshot");
        gates.NoticeGroups.TeamByRole.Should().Equal(new Dictionary<string, Guid>
        {
            ["ANNUITY_TEAM"] = Guid.Parse("4070c000-0000-4000-8000-0000000000a1"),
            ["DOCKETING_TEAM"] = Guid.Parse("4070c000-0000-4000-8000-0000000000d1"),
        });
        gates.NoticeGroups.TryTeamOf("annuity_team", out _).Should().BeFalse("ordinal: no case folding");
    }

    [Fact(DisplayName = "407c: no noticeGroups section, or no groups, is no notice group")]
    public void No_notice_groups_is_none()
    {
        DocketingRunSettingsLoader.GatesOf(Text(Defaults())).NoticeGroups.Should().BeSameAs(Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify.NoticeGroupSettings.None);
        DocketingRunSettingsLoader.GatesOf(With(s => s["noticeGroups"] = JsonNode.Parse("""{ "groups": [] }"""))).Should().BeSameAs(GateSettings.None);
    }

    [Theory(DisplayName = "407c (must fire): a noticeGroups section that does not read fails closed, never an empty snapshot")]
    [InlineData("""{ "groups": {} }""")]
    [InlineData("""[]""")]
    [InlineData("""{ "groups": [ { "teamId": "4070c000-0000-4000-8000-0000000000a1" } ] }""")]
    [InlineData("""{ "groups": [ { "role": "ANNUITY_TEAM" } ] }""")]
    [InlineData("""{ "groups": [ { "role": "ANNUITY_TEAM", "teamId": "Annuity Team" } ] }""")]
    [InlineData("""{ "groups": [ { "role": "ANNUITY_TEAM", "teamId": "00000000-0000-0000-0000-000000000000" } ] }""")]
    [InlineData("""{ "groups": [ { "role": "ANNUITY_TEAM", "teamId": "4070c000-0000-4000-8000-0000000000a1" }, { "role": "ANNUITY_TEAM", "teamId": "4070c000-0000-4000-8000-0000000000d1" } ] }""")]
    public void A_notice_groups_section_that_does_not_read_fails_closed(string section)
    {
        var act = () => DocketingRunSettingsLoader.GatesOf(With(s => s["noticeGroups"] = JsonNode.Parse(section)));

        act.Should().Throw<DocketingSettingsUnavailableException>().Which.Message.Should().Contain("notice-groups-unreadable");
    }

    [Theory(DisplayName = "407c uac-r2 pass 2 (must fire): a body edited outside the settings service that maps an upper-case person code to a team fails closed")]
    [InlineData("RESPONSIBLE_ATTORNEY")]
    [InlineData("CLIENT_CONTACT")]
    [InlineData("ASSIGNED_PARALEGAL_1")]
    public void An_upper_case_person_code_as_a_notice_group_key_fails_closed(string role)
    {
        var act = () => DocketingRunSettingsLoader.GatesOf(With(s => s["noticeGroups"] = new JsonObject
        {
            ["groups"] = new JsonArray(
                new JsonObject { ["role"] = "ANNUITY_TEAM", ["teamId"] = "4070c000-0000-4000-8000-0000000000a1" },
                new JsonObject { ["role"] = role, ["teamId"] = "4070c000-0000-4000-8000-0000000000d1" }),
        }));

        act.Should().Throw<DocketingSettingsUnavailableException>().Which.Message.Should().Contain("notice-groups-unreadable");
    }

    [Theory(DisplayName = "407c owner decision 3 (must not fire): noticeGroups.maxMembers is read within 1..500; absent is the default 50")]
    [InlineData(null, 50)]
    [InlineData("1", 1)]
    [InlineData("120", 120)]
    [InlineData("120.0", 120)]
    [InlineData("500", 500)]
    public void The_notice_group_cap_is_read(string? cap, int expected)
    {
        var section = new JsonObject
        {
            ["groups"] = new JsonArray(new JsonObject { ["role"] = "ANNUITY_TEAM", ["teamId"] = "4070c000-0000-4000-8000-0000000000a1" }),
        };
        if (cap is not null)
            section["maxMembers"] = JsonNode.Parse(cap);

        var gates = DocketingRunSettingsLoader.GatesOf(With(s => s["noticeGroups"] = section));

        gates.NoticeGroups.MaxMembers.Should().Be(expected);
    }

    [Theory(DisplayName = "407c uac-r2 hard maximum (must fire): a cap above 500, below 1, fractional or not a number fails closed at load")]
    [InlineData("501")]
    [InlineData("100000")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("2.5")]
    [InlineData("\"50\"")]
    [InlineData("true")]
    public void A_cap_outside_the_hard_range_fails_closed(string cap)
    {
        var act = () => DocketingRunSettingsLoader.GatesOf(With(s => s["noticeGroups"] = new JsonObject
        {
            ["groups"] = new JsonArray(new JsonObject { ["role"] = "ANNUITY_TEAM", ["teamId"] = "4070c000-0000-4000-8000-0000000000a1" }),
            ["maxMembers"] = JsonNode.Parse(cap),
        }));

        act.Should().Throw<DocketingSettingsUnavailableException>().Which.Message.Should().Contain("notice-groups-unreadable");
    }

    [Theory(DisplayName = "407c RV074 follow-up (must not fire): each closed notice team role code is a notice group key")]
    [InlineData("ANNUITY_TEAM")]
    [InlineData("DOCKETING_TEAM")]
    public void A_closed_team_code_is_read(string role)
    {
        var gates = DocketingRunSettingsLoader.GatesOf(With(s => s["noticeGroups"] = new JsonObject
        {
            ["groups"] = new JsonArray(new JsonObject { ["role"] = role, ["teamId"] = "4070c000-0000-4000-8000-0000000000a1" }),
        }));

        gates.NoticeGroups.TryTeamOf(role, out var team).Should().BeTrue();
        team.Should().Be(Guid.Parse("4070c000-0000-4000-8000-0000000000a1"));
    }

    [Theory(DisplayName = "407c RV074 follow-up (must fire): a body edited outside the settings service that keys a group by a code outside the closed team list fails closed")]
    [InlineData("RESPONSIBLE_ATTORNEY_TEAM")]
    [InlineData("LEGAL_TEAM")]
    [InlineData("annuity_team")]
    public void An_unknown_team_code_as_a_notice_group_key_fails_closed(string role)
    {
        var act = () => DocketingRunSettingsLoader.GatesOf(With(s => s["noticeGroups"] = new JsonObject
        {
            ["groups"] = new JsonArray(new JsonObject { ["role"] = role, ["teamId"] = "4070c000-0000-4000-8000-0000000000a1" }),
        }));

        act.Should().Throw<DocketingSettingsUnavailableException>().Which.Message.Should().Contain("notice-groups-unreadable");
    }

    [Theory]
    [InlineData("CloseEvent", IntentKind.CloseTask)]
    [InlineData("SupersedeEvent", IntentKind.CloseTask)]
    [InlineData("UpdateField", IntentKind.UpdateField)]
    [InlineData("CreateRecord", IntentKind.CreateRecord)]
    [InlineData("CreateFamilyMembers", IntentKind.CreateFamilyMembers)]
    [InlineData("Notify", IntentKind.Notify)]
    [InlineData("Email", IntentKind.EmailDraft)]
    public void Every_settings_outcome_type_governs_its_intent_kind(string outcomeType, IntentKind kind)
    {
        DocketingRunSettingsLoader.IntentKindsOf(outcomeType).Should().Equal(kind);
    }

    [Fact]
    public void A_CreateEvent_override_governs_the_rules_Tasks_and_Actions_and_a_cycles_renewal()
    {
        // A watch's lapse Action is a CreateTask intent (a system Action); a cycle schedule raises its renewal as RaiseRenewal under the
        // same Cycle.Gate as its Task, so a CreateEvent override of a cycle rule must reach both (uac-r2 pass 1 item 4).
        DocketingRunSettingsLoader.IntentKindsOf("CreateEvent").Should().BeEquivalentTo([IntentKind.CreateTask, IntentKind.RaiseRenewal]);

        var body = new System.Text.Json.Nodes.JsonObject
        {
            ["gateOverrides"] = new System.Text.Json.Nodes.JsonArray(
                new System.Text.Json.Nodes.JsonObject { ["ruleKey"] = "CYCLE-1", ["outcomeType"] = "CreateEvent", ["gate"] = "Confirm" }),
        }.ToJsonString();
        var gates = DocketingRunSettingsLoader.GatesOf(body);

        gates.ByRuleKeyAndKind.Should().Contain(new KeyValuePair<(string, IntentKind), ContentGate>(("CYCLE-1", IntentKind.RaiseRenewal), ContentGate.Confirm));
        gates.ByRuleKeyAndKind.Should().Contain(new KeyValuePair<(string, IntentKind), ContentGate>(("CYCLE-1", IntentKind.CreateTask), ContentGate.Confirm));
        GatePolicy.Effective(Intent<CreateTaskIntent>("CYCLE-1", ContentGate.Auto), gates).Should().Be(ContentGate.Confirm);
    }

    [Fact]
    public void An_unknown_outcome_type_governs_nothing() =>
        DocketingRunSettingsLoader.IntentKindsOf("Nonsense").Should().BeEmpty();

    [Fact]
    public void A_rule_and_kind_override_tightens_only_that_kind_of_that_rule()
    {
        var gates = new GateSettings { ByRuleKeyAndKind = new Dictionary<(string, IntentKind), ContentGate> { [("R1", IntentKind.CloseTask)] = ContentGate.Confirm } };

        GatePolicy.Effective(Intent<CloseTaskIntent>("R1", ContentGate.Auto), gates).Should().Be(ContentGate.Confirm);
        GatePolicy.Effective(Intent<CreateTaskIntent>("R1", ContentGate.Auto), gates).Should().Be(ContentGate.Auto);
        GatePolicy.Effective(Intent<CloseTaskIntent>("R2", ContentGate.Auto), gates).Should().Be(ContentGate.Auto);
        GatePolicy.Effective(Intent<CloseTaskIntent>("R1", ContentGate.Manual), gates).Should().Be(ContentGate.Manual, "a setting never loosens");
    }

    [Fact]
    public async Task The_run_gate_snapshot_is_the_one_the_executor_gets_in_the_scope()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new RuleSetFake().Service);
        services.TryAddGateSettingsNoneForTest();
        services.AddRulesAdminForTest();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        // Nothing seeded: the run records "none" and the executor gets no tenant gates.
        var loader = scope.ServiceProvider.GetRequiredService<DocketingRunSettingsLoader>();
        (await loader.CurrentVersionAsync(CancellationToken.None)).Should().Be(EvaluateActionJobHandler.UnversionedSettings);
        await loader.LoadGatesForAsync(EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        scope.ServiceProvider.GetRequiredService<GateSettings>().Should().BeSameAs(GateSettings.None, "nothing is loaded");
    }

    [Fact]
    public void The_cache_and_the_job_agree_on_the_unversioned_settings_key()
    {
        CompiledIndexCache.UnversionedSettings.Should().Be(EvaluateActionJobHandler.UnversionedSettings).And.Be("none");
    }

    [Fact]
    public async Task An_unversioned_load_reuses_the_index_of_the_same_release_and_a_versioned_load_does_not_rebuild_after_it()
    {
        var rig = new RulesStoreRig();
        await rig.ImportAsync();
        var store = rig.Store;
        await store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, VersionId(2).ToString("D"), CancellationToken.None);
        var builds = rig.Cache.Builds;

        // A job (versioned) and an interactive request (unversioned) alternating: no rebuild.
        for (var i = 0; i < 3; i++)
        {
            (await store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None))
                .State.Should().Be(RuleStoreLoadState.Loaded);
            await store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, VersionId(2).ToString("D"), CancellationToken.None);
        }

        rig.Cache.Builds.Should().Be(builds);

        // A versioned request is never served another version's index.
        await store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, VersionId(3).ToString("D"), CancellationToken.None);
        rig.Cache.Builds.Should().Be(builds + 1);
    }

    private static PlanIntent Intent<T>(string ruleKey, ContentGate gate) where T : PlanIntent
    {
        var trace = new DerivationTrace
        {
            Rule = new PlanRuleReference { RuleKey = ruleKey, Version = 1, ContentHash = "sha256:" + new string('a', 64) },
            EffectiveDate = new NodaTime.LocalDate(2026, 12, 11),
            Steps = [],
            Facts = [],
            Authorities = [],
        };
        return typeof(T) == typeof(CloseTaskIntent)
            ? new CloseTaskIntent { IntentId = "i", MemberKey = "m", Gate = gate, Trace = trace, Disposition = CloseDisposition.Close, TaskTypes = [], Outcome = ContentCompletionOutcome.Completed }
            : new CreateTaskIntent { IntentId = "i", MemberKey = "m", Gate = gate, Trace = trace, EventKind = PlanEventKind.Task, TypeCode = "T" };
    }
}

internal static class RulesAdminTestRegistration
{
    public static void TryAddGateSettingsNoneForTest(this IServiceCollection services) =>
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, GateSettings.None);

    /// <summary>What <c>RulesModule.Admin.cs</c> registers, through the module's own entry point.</summary>
    public static void AddRulesAdminForTest(this IServiceCollection services)
    {
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        var addAdmin = typeof(RulesModule).GetMethod("AddAdmin", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        addAdmin.Invoke(null, [services]);
    }
}
