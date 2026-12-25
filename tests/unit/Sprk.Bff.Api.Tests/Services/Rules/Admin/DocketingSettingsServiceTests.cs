using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Release;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Admin.SettingsTestData;

namespace Sprk.Bff.Api.Tests.Services.Rules.Admin;

/// <summary>spaarke-rules-engine-r1 task 418: propose, preview and apply the docketing settings; the seed; the audit.</summary>
public class DocketingSettingsServiceTests
{
    private static string Tightened() =>
        With(s => s["gateOverrides"] = new JsonArray(new JsonObject { ["ruleKey"] = "US-DES-TERM", ["gate"] = "Confirm" }));

    private static string Disabling() =>
        With(s => s["ruleApplicability"]!["excludedRuleKeys"] = new JsonArray("US-DES-TERM"));

    [Fact]
    public void The_settings_ids_are_the_H12b_seeders()
    {
        // DataverseWebApiDocketingSettingsSeeder.PolicyId / VersionOneId (task 304): the BFF must meet the seeder's rows, never write others.
        ReleaseManifestRow.DocketingSettingsPolicyId.Should().Be(Guid.Parse("f9fef3b6-bc7b-55f6-a4de-15d0988ed373"));
        ReleaseManifestRow.DocketingSettingsVersionIdFor(1).Should().Be(Guid.Parse("69164621-23d0-5508-a764-03766cce15ff"));
        ReleaseManifestRow.DocketingSettingsVersionIdFor(2).Should().NotBe(ReleaseManifestRow.DocketingSettingsVersionIdFor(1));
    }

    [Fact]
    public async Task Before_the_seed_the_current_settings_are_the_defaults_and_nothing_is_written()
    {
        var rig = await SettingsRig.CreateAsync();

        var current = await rig.Service.GetCurrentAsync(CancellationToken.None);

        current.Value!.Seeded.Should().BeFalse();
        current.Value.Settings!["profile"]!.GetValue<string>().Should().Be("Standard");
        rig.Rows.Writes.Should().Be(0);
    }

    [Fact]
    public async Task The_first_proposal_seeds_DK_SETTINGS_once_with_the_seeders_ids_then_saves_version_2_not_in_force()
    {
        var rig = await SettingsRig.CreateAsync();

        var proposal = await rig.ProposeAsync(Tightened());

        rig.Table("sprk_policy").Should().ContainSingle().Which.Id.Should().Be(PolicyId);
        rig.Policy.GetAttributeValue<OptionSetValue>("sprk_domain").Value.Should().Be(100000002);
        rig.CurrentVersionId.Should().Be(VersionId(1));
        var one = rig.Rows.Rows[VersionId(1)];
        JsonNode.DeepEquals(JsonNode.Parse(one.GetAttributeValue<string>("sprk_rulebody")), Defaults()).Should().BeTrue();
        one.GetAttributeValue<DateTime?>("sprk_inforcefrom").Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        proposal.Should().Be(new SettingsProposal(VersionId(2), 2, PreviewRequired: false));
        var two = rig.Rows.Rows[VersionId(2)];
        two.GetAttributeValue<DateTime?>("sprk_inforcefrom").Should().BeNull("a proposal is not in force");
        two.GetAttributeValue<EntityReference>("sprk_authoredby").Id.Should().Be(AdminUser);
        two.GetAttributeValue<OptionSetValue>("sprk_ruletype").Value.Should().Be(100000022);
        two.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(TeamId);
        rig.AuditLog.Count(RulesAdminEvents.SettingsSeeded).Should().Be(1);
        rig.AuditLog.Count(RulesAdminEvents.SettingsProposed).Should().Be(1);
    }

    [Fact]
    public async Task An_existing_DK_SETTINGS_is_found_by_code_and_never_created_again()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();

        await rig.ProposeAsync(Tightened());
        await rig.ProposeAsync(Tightened());

        rig.Table("sprk_policy").Should().ContainSingle();
        rig.Rows.Calls.Should().NotContain(c => c.StartsWith("create sprk_policy ", StringComparison.Ordinal));
        rig.Table("sprk_policyversion").Select(v => v.GetAttributeValue<int>("sprk_versionnumber")).Should().BeEquivalentTo([1, 2, 3]);
        rig.AuditLog.Count(RulesAdminEvents.SettingsSeeded).Should().Be(0);
    }

    [Fact]
    public async Task A_seed_interrupted_after_the_policy_is_completed_with_version_1()
    {
        var rig = await SettingsRig.CreateAsync();
        rig.Rows.Add(Policy(currentVersion: null));

        await rig.ProposeAsync(Tightened());

        rig.Table("sprk_policy").Should().ContainSingle();
        rig.CurrentVersionId.Should().Be(VersionId(1));
    }

    [Fact]
    public async Task A_DK_SETTINGS_policy_the_seed_did_not_write_and_with_no_version_is_not_completed()
    {
        var rig = await SettingsRig.CreateAsync();
        rig.Rows.Add(Policy(currentVersion: null, id: Guid.NewGuid()));

        var result = await rig.Service.ProposeAsync(Tightened(), Caller, CancellationToken.None);

        result.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        rig.Table("sprk_policyversion").Should().BeEmpty();
    }

    [Fact]
    public async Task Another_domains_DK_SETTINGS_is_never_read_as_the_docketing_one()
    {
        var rig = await SettingsRig.CreateAsync();
        rig.Rows.Add(Policy(currentVersion: null, id: Guid.NewGuid(), domain: 100000001));

        var current = await rig.Service.GetCurrentAsync(CancellationToken.None);

        current.Value!.Seeded.Should().BeFalse();
        current.Value.PolicyId.Should().BeNull();
    }

    [Fact]
    public async Task A_Mandatory_disable_is_400_and_saves_nothing()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();

        var result = await rig.Service.ProposeAsync(
            With(s => s["ruleApplicability"]!["excludedRuleKeys"] = new JsonArray("US-TM-OA-RESPONSE")), Caller, CancellationToken.None);

        result.Status.Should().Be(StatusCodes.Status400BadRequest);
        result.ErrorCode.Should().Be(DocketingSettingsErrors.MandatoryRule);
        rig.Rows.Writes.Should().Be(0);
    }

    // ── Task 407c owner decision 8: a wrong notice group team id is caught at save (advisory; delivery re-checks) ──

    private static readonly Guid NoticeTeam = Guid.Parse("4070c000-0000-4000-8000-0000000000b1");

    private static string WithNoticeGroup() =>
        With(s => s["noticeGroups"] = new JsonObject
        {
            ["groups"] = new JsonArray(new JsonObject { ["role"] = "ANNUITY_TEAM", ["teamId"] = NoticeTeam.ToString("D") }),
        });

    private static Entity NoticeTeamRow(int teamType = 1) => new("team", NoticeTeam)
    {
        ["name"] = "Annuity Notices",
        ["teamtype"] = new OptionSetValue(teamType),
        ["isdefault"] = false,
        ["systemmanaged"] = false,
    };

    [Fact(DisplayName = "407c owner decision 8 (must not fire): an eligible notice group team is saved; the check reads the team app-only")]
    public async Task An_eligible_notice_group_team_is_saved()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        rig.Rows.Add(NoticeTeamRow());

        var result = await rig.Service.ProposeAsync(WithNoticeGroup(), Caller, CancellationToken.None);

        result.Status.Should().Be(StatusCodes.Status201Created);
        rig.Rows.Calls.Should().Contain("query team");
    }

    [Fact(DisplayName = "407c owner decision 8 (must fire): a team id no team has is 400 notice_group_team_missing at save; nothing is saved")]
    public async Task A_missing_notice_group_team_is_400()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();

        var result = await rig.Service.ProposeAsync(WithNoticeGroup(), Caller, CancellationToken.None);

        result.Status.Should().Be(StatusCodes.Status400BadRequest);
        result.ErrorCode.Should().Be(DocketingSettingsErrors.NoticeGroupTeamMissing);
        result.Problems!.Should().ContainSingle().Which.Pointer.Should().Be("/noticeGroups/groups/0/teamId");
        rig.Rows.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "407c owner decision 8 (must fire): a team that may not be a notice group (an Owner team) is 400 notice_group_team_ineligible at save")]
    public async Task An_ineligible_notice_group_team_is_400()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        rig.Rows.Add(NoticeTeamRow(teamType: 0));

        var result = await rig.Service.ProposeAsync(WithNoticeGroup(), Caller, CancellationToken.None);

        result.Status.Should().Be(StatusCodes.Status400BadRequest);
        result.ErrorCode.Should().Be(DocketingSettingsErrors.NoticeGroupTeamIneligible);
        result.Detail.Should().Contain("not-access-team");
        rig.Rows.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "407c owner decision 8 (must fire): a team that cannot be read refuses the save, 503 notice_group_team_unverified; never saved unchecked")]
    public async Task An_unreadable_notice_group_team_refuses_the_save()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        rig.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "team"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Simulated read fault"));

        var result = await rig.Service.ProposeAsync(WithNoticeGroup(), Caller, CancellationToken.None);

        result.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        result.ErrorCode.Should().Be(DocketingSettingsErrors.NoticeGroupTeamUnverified);
        rig.Rows.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "407c owner decision 8 (must not fire): settings without notice groups read no team")]
    public async Task Settings_without_notice_groups_read_no_team()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();

        (await rig.Service.ProposeAsync(Tightened(), Caller, CancellationToken.None)).Status.Should().Be(StatusCodes.Status201Created);

        rig.Rows.Calls.Should().NotContain("query team");
    }

    [Fact]
    public async Task Confirm_to_Auto_is_400()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();

        // US-TM-OA-RESPONSE's RESPONSE closure group closes at Confirm in the committed release.
        var result = await rig.Service.ProposeAsync(
            With(s => s["gateOverrides"] = new JsonArray(new JsonObject { ["ruleKey"] = "US-TM-OA-RESPONSE", ["outcomeType"] = "CloseEvent", ["gate"] = "Auto" })),
            Caller, CancellationToken.None);

        result.Status.Should().Be(StatusCodes.Status400BadRequest);
        result.ErrorCode.Should().Be(DocketingSettingsErrors.GateLooserThanRule);
    }

    [Fact]
    public async Task Apply_bumps_the_version_stamps_both_versions_and_drops_the_compiled_index()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var proposal = await rig.ProposeAsync(Tightened());
        await rig.Release.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, DocketingSettingsStore.SettingsVersionOf(VersionId(1)), CancellationToken.None);
        var builds = rig.Release.Cache.Builds;

        var applied = await rig.Service.ApplyAsync(proposal.ProposalId, null, Caller, CancellationToken.None);

        applied.ErrorCode.Should().BeNull(applied.Detail);
        applied.Value.Should().Be(new SettingsApplied(VersionId(2), 2, VersionId(1), VersionId(2).ToString("D")));
        rig.CurrentVersionId.Should().Be(VersionId(2));
        rig.Rows.Rows[VersionId(2)].GetAttributeValue<DateTime?>("sprk_inforcefrom").Should().Be(rig.Now);
        rig.Rows.Rows[VersionId(1)].GetAttributeValue<DateTime?>("sprk_inforceto").Should().Be(rig.Now);
        rig.AuditLog.Count(RulesAdminEvents.SettingsApplied).Should().Be(1);

        // The next load builds anew (the index was dropped), and the one after reuses it.
        await rig.Release.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, applied.Value!.SettingsVersion, CancellationToken.None);
        await rig.Release.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, applied.Value.SettingsVersion, CancellationToken.None);
        rig.Release.Cache.Builds.Should().Be(builds + 1);
    }

    [Fact]
    public async Task Apply_drops_the_index_even_when_the_next_load_asks_the_old_key()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var proposal = await rig.ProposeAsync(Tightened());
        var oldKey = DocketingSettingsStore.SettingsVersionOf(VersionId(1));
        await rig.Release.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, oldKey, CancellationToken.None);
        var builds = rig.Release.Cache.Builds;

        (await rig.Service.ApplyAsync(proposal.ProposalId, null, Caller, CancellationToken.None)).ErrorCode.Should().BeNull();
        await rig.Release.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, oldKey, CancellationToken.None);

        rig.Release.Cache.Builds.Should().Be(builds + 1, "an apply invalidates the tenant's index");
    }

    [Fact]
    public async Task Every_change_writes_an_audit_entry()
    {
        var rig = await SettingsRig.CreateAsync();

        var first = await rig.ProposeAsync(Tightened());
        (await rig.Service.ApplyAsync(first.ProposalId, null, Caller, CancellationToken.None)).ErrorCode.Should().BeNull();
        await rig.ProposeAsync(Tightened());

        rig.AuditLog.Count(RulesAdminEvents.SettingsSeeded).Should().Be(1);
        rig.AuditLog.Count(RulesAdminEvents.SettingsProposed).Should().Be(2);
        rig.AuditLog.Count(RulesAdminEvents.SettingsApplied).Should().Be(1);
        rig.AuditLog.Entries.Should().OnlyContain(e => e.Message.Contains(AdminUser.ToString()));
    }

    [Fact]
    public async Task A_disable_needs_a_preview_id()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var proposal = await rig.ProposeAsync(Disabling());

        proposal.PreviewRequired.Should().BeTrue();
        var result = await rig.Service.ApplyAsync(proposal.ProposalId, null, Caller, CancellationToken.None);

        result.Status.Should().Be(StatusCodes.Status400BadRequest);
        result.ErrorCode.Should().Be(DocketingSettingsErrors.PreviewRequired);
        rig.CurrentVersionId.Should().Be(VersionId(1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(29)]
    public async Task A_disable_with_a_completed_preview_younger_than_30_minutes_is_applied(int minutesOld)
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var proposal = await rig.ProposeAsync(Disabling());
        var previewId = Guid.NewGuid();
        rig.Rows.Add(Preview(previewId, proposal.ProposalId, AdminUser, rig.Now.AddMinutes(-minutesOld)));

        var result = await rig.Service.ApplyAsync(proposal.ProposalId, previewId, Caller, CancellationToken.None);

        result.ErrorCode.Should().BeNull(result.Detail);
        rig.CurrentVersionId.Should().Be(proposal.ProposalId);
    }

    [Theory]
    [InlineData(31)]
    [InlineData(600)]
    public async Task A_disable_with_a_preview_older_than_30_minutes_is_refused(int minutesOld)
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var proposal = await rig.ProposeAsync(Disabling());
        var previewId = Guid.NewGuid();
        rig.Rows.Add(Preview(previewId, proposal.ProposalId, AdminUser, rig.Now.AddMinutes(-minutesOld)));

        var result = await rig.Service.ApplyAsync(proposal.ProposalId, previewId, Caller, CancellationToken.None);

        result.ErrorCode.Should().Be(DocketingSettingsErrors.PreviewExpired);
        rig.CurrentVersionId.Should().Be(VersionId(1));
    }

    public static TheoryData<string> PreviewMismatches => new()
    {
        "kind", "status", "domain", "version", "person", "missing", "uncompleted", "future", "created-by-a-person", "created-on-behalf", "app-identity-unknown",
        "changed-by-a-person", "changed-on-behalf", "modifier-missing",
    };

    private static Entity Stamped(Entity row, string column, Guid? person)
    {
        row[column] = person is { } id ? new EntityReference("systemuser", id) : null;
        return row;
    }

    private static Entity Unknown(SettingsRig rig, Entity row)
    {
        rig.AppIdentity = Guid.Empty;
        return row;
    }

    [Theory]
    [MemberData(nameof(PreviewMismatches))]
    public async Task A_preview_that_is_not_a_completed_settings_preview_of_this_proposal_by_the_caller_is_refused(string mismatch)
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var proposal = await rig.ProposeAsync(Disabling());
        var previewId = Guid.NewGuid();
        var now = rig.Now;
        var row = mismatch switch
        {
            "kind" => Preview(previewId, proposal.ProposalId, AdminUser, now, kind: 100000000),
            "status" => Preview(previewId, proposal.ProposalId, AdminUser, now, status: 100000001),
            "domain" => Preview(previewId, proposal.ProposalId, AdminUser, now, domain: 100000001),
            "version" => Preview(previewId, VersionId(1), AdminUser, now),
            "person" => Preview(previewId, proposal.ProposalId, OtherPerson, now),
            "uncompleted" => Preview(previewId, proposal.ProposalId, AdminUser, null),
            "future" => Preview(previewId, proposal.ProposalId, AdminUser, now.AddMinutes(5)),
            "created-by-a-person" => Preview(previewId, proposal.ProposalId, AdminUser, now, createdBy: AdminUser),
            "created-on-behalf" => Stamped(Preview(previewId, proposal.ProposalId, AdminUser, now), "createdonbehalfby", OtherPerson),
            "changed-by-a-person" => Stamped(Preview(previewId, proposal.ProposalId, AdminUser, now), "modifiedby", AdminUser),
            "changed-on-behalf" => Stamped(Preview(previewId, proposal.ProposalId, AdminUser, now), "modifiedonbehalfby", OtherPerson),
            "modifier-missing" => Stamped(Preview(previewId, proposal.ProposalId, AdminUser, now), "modifiedby", null),
            "app-identity-unknown" => Unknown(rig, Preview(previewId, proposal.ProposalId, AdminUser, now)),
            _ => null,
        };
        if (row is not null)
        {
            rig.Rows.Add(row);
        }

        var result = await rig.Service.ApplyAsync(proposal.ProposalId, previewId, Caller, CancellationToken.None);

        result.Status.Should().Be(StatusCodes.Status400BadRequest);
        result.ErrorCode.Should().Be(DocketingSettingsErrors.PreviewInvalid);
        rig.CurrentVersionId.Should().Be(VersionId(1));
    }

    [Fact]
    public async Task The_preview_read_asks_for_every_column_its_check_compares()
    {
        // The in-memory rows are returned whole; Dataverse returns only the columns asked for, and an unread column reads as empty.
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var proposal = await rig.ProposeAsync(Disabling());
        var previewId = Guid.NewGuid();
        rig.Rows.Add(Preview(previewId, proposal.ProposalId, AdminUser, rig.Now));

        var result = await rig.Service.ApplyAsync(proposal.ProposalId, previewId, Caller, CancellationToken.None);

        result.ErrorCode.Should().BeNull(result.Detail);
        rig.Rows.Queries.Should().ContainSingle(q => q.EntityName == "sprk_rulesimulation").Which.ColumnSet.Columns.Should().BeEquivalentTo(
            "sprk_rulesimulationid", "sprk_domain", "sprk_kind", "sprk_status", "sprk_settingsversion", "sprk_createdbyperson", "sprk_completedon",
            "createdby", "createdonbehalfby", "modifiedby", "modifiedonbehalfby");
    }

    [Fact]
    public async Task A_proposal_made_before_another_apply_is_stale()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var first = await rig.ProposeAsync(Tightened());
        var second = await rig.ProposeAsync(Tightened());
        rig.Release.Time.Advance(TimeSpan.FromMinutes(1));
        (await rig.Service.ApplyAsync(second.ProposalId, null, Caller, CancellationToken.None)).ErrorCode.Should().BeNull();

        var stale = await rig.Service.ApplyAsync(first.ProposalId, null, Caller, CancellationToken.None);
        var again = await rig.Service.ApplyAsync(second.ProposalId, null, Caller, CancellationToken.None);

        stale.ErrorCode.Should().Be(DocketingSettingsErrors.StaleProposal);
        again.ErrorCode.Should().Be(DocketingSettingsErrors.StaleProposal);
        rig.CurrentVersionId.Should().Be(second.ProposalId);
    }

    [Fact]
    public async Task A_concurrent_change_of_the_policy_is_409_and_writes_nothing()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var proposal = await rig.ProposeAsync(Tightened());
        rig.Rows.BeforeNextConditionalUpdate = row => row["sprk_name"] = "changed by another request";
        var calls = rig.Rows.Calls.Count;

        var result = await rig.Service.ApplyAsync(proposal.ProposalId, null, Caller, CancellationToken.None);

        result.Status.Should().Be(StatusCodes.Status409Conflict);
        result.ErrorCode.Should().Be(DocketingSettingsErrors.ConcurrentChange);
        rig.CurrentVersionId.Should().Be(VersionId(1));
        rig.Rows.Calls.Skip(calls).Where(c => c.StartsWith("create", StringComparison.Ordinal) || c.StartsWith("update", StringComparison.Ordinal))
            .Should().ContainSingle("the pointer move is the first write, and it lost").Which.Should().StartWith("updateif sprk_policy ");
        rig.Rows.Rows[VersionId(2)].GetAttributeValue<DateTime?>("sprk_inforcefrom").Should().BeNull();
        rig.Rows.Rows[VersionId(1)].GetAttributeValue<DateTime?>("sprk_inforceto").Should().BeNull();
        rig.AuditLog.Count(RulesAdminEvents.SettingsApplied).Should().Be(0);
    }

    [Fact]
    public async Task Of_two_concurrent_applies_the_loser_writes_nothing_and_the_winners_stamps_survive()
    {
        // uac-r2 pass 1 item 3: both requests read the policy before either moved the pointer. The loser stamped first and undid its
        // stamps after losing, which wiped the stamp the winner had put on the version it replaced.
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var winner = await rig.ProposeAsync(Tightened());
        var loser = await rig.ProposeAsync(Tightened());
        SettingsResult<SettingsApplied>? won = null;
        rig.Rows.BeforeNextConditionalUpdate = _ =>
            won = rig.Service.ApplyAsync(winner.ProposalId, null, Caller, CancellationToken.None).GetAwaiter().GetResult();

        var lost = await rig.Service.ApplyAsync(loser.ProposalId, null, Caller, CancellationToken.None);

        won!.ErrorCode.Should().BeNull(won.Detail);
        lost.Status.Should().Be(StatusCodes.Status409Conflict);
        lost.ErrorCode.Should().Be(DocketingSettingsErrors.ConcurrentChange);
        rig.CurrentVersionId.Should().Be(winner.ProposalId);
        rig.Rows.Rows[winner.ProposalId].GetAttributeValue<DateTime?>("sprk_inforcefrom").Should().Be(rig.Now, "the winner's stamp survives");
        rig.Rows.Rows[VersionId(1)].GetAttributeValue<DateTime?>("sprk_inforceto").Should().Be(rig.Now, "the replaced version's stamp survives");
        rig.Rows.Rows[loser.ProposalId].GetAttributeValue<DateTime?>("sprk_inforcefrom").Should().BeNull();
        rig.AuditLog.Count(RulesAdminEvents.SettingsApplied).Should().Be(1);
    }

    [Fact]
    public async Task A_proposal_made_before_another_proposal_was_applied_is_stale_by_its_creation_time()
    {
        // The stale check's created-on clause (uac-r2 pass 1 item 7): v3 has the higher number, but it was made before v2 went in force.
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var v2 = await rig.ProposeAsync(Tightened());
        var v3 = await rig.ProposeAsync(Tightened());
        v3.VersionNumber.Should().Be(3);
        rig.Release.Time.Advance(TimeSpan.FromMinutes(1));
        (await rig.Service.ApplyAsync(v2.ProposalId, null, Caller, CancellationToken.None)).ErrorCode.Should().BeNull();
        var writes = rig.Rows.Writes;

        var stale = await rig.Service.ApplyAsync(v3.ProposalId, null, Caller, CancellationToken.None);

        stale.Status.Should().Be(StatusCodes.Status409Conflict);
        stale.ErrorCode.Should().Be(DocketingSettingsErrors.StaleProposal);
        rig.CurrentVersionId.Should().Be(v2.ProposalId);
        rig.Rows.Writes.Should().Be(writes);
    }

    [Fact]
    public async Task A_later_version_in_force_without_its_in_force_stamp_has_its_stamps_completed_and_another_proposal_is_stale()
    {
        // The pointer moved but its stamps never landed (a crash between the writes). uac-r2 pass 2 K-5: the next apply completes the stamps
        // (idempotently), and a different proposal is still refused as stale (when the earlier apply happened is not known).
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var applied = await rig.ProposeAsync(Tightened());
        var next = await rig.ProposeAsync(Tightened());
        rig.Policy["sprk_currentversion"] = new EntityReference("sprk_policyversion", applied.ProposalId);

        var result = await rig.Service.ApplyAsync(next.ProposalId, null, Caller, CancellationToken.None);

        result.Status.Should().Be(StatusCodes.Status409Conflict);
        result.ErrorCode.Should().Be(DocketingSettingsErrors.StaleProposal);
        rig.CurrentVersionId.Should().Be(applied.ProposalId);
        rig.Rows.Rows[applied.ProposalId].GetAttributeValue<DateTime?>("sprk_inforcefrom").Should().Be(rig.Now);
        rig.Rows.Rows[VersionId(1)].GetAttributeValue<DateTime?>("sprk_inforceto").Should().Be(rig.Now);
        rig.Rows.Rows[next.ProposalId].GetAttributeValue<DateTime?>("sprk_inforcefrom").Should().BeNull("the stale proposal is not applied");
    }

    [Fact]
    public async Task A_stamp_failure_after_the_pointer_moved_is_a_retryable_503_not_a_500_and_a_retry_completes_the_stamps()
    {
        // uac-r2 pass 2 K-5: the pointer moved, then the new version's InForceFrom write failed.
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var proposal = await rig.ProposeAsync(Tightened());
        rig.Rows.UpdateFaultWhen = (table, id) => table == DocketingSettingsStore.VersionTable && id == proposal.ProposalId;

        var failed = await rig.Service.ApplyAsync(proposal.ProposalId, null, Caller, CancellationToken.None);

        failed.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        failed.ErrorCode.Should().Be(DocketingSettingsErrors.StampsPending).And.Be("rules.settings.stamps_pending");
        failed.Detail.Should().Contain("in force").And.Contain("Apply again");
        rig.CurrentVersionId.Should().Be(proposal.ProposalId, "the settings are in force");
        rig.Rows.Rows[proposal.ProposalId].GetAttributeValue<DateTime?>("sprk_inforcefrom").Should().BeNull("its stamp is pending");
        rig.Rows.Rows[VersionId(1)].GetAttributeValue<DateTime?>("sprk_inforceto").Should().Be(rig.Now, "the replaced version is stamped first");

        // The retry (the same apply) completes the stamps and answers as applied, writing the replaced version's stamp only once.
        rig.Rows.UpdateFaultWhen = null;
        rig.Release.Time.Advance(TimeSpan.FromMinutes(2));
        var stampedTo = rig.Rows.Rows[VersionId(1)].GetAttributeValue<DateTime?>("sprk_inforceto");

        var retried = await rig.Service.ApplyAsync(proposal.ProposalId, null, Caller, CancellationToken.None);

        retried.ErrorCode.Should().BeNull(retried.Detail);
        retried.Value.Should().Be(new SettingsApplied(proposal.ProposalId, 2, VersionId(1), proposal.ProposalId.ToString("D")));
        rig.Rows.Rows[proposal.ProposalId].GetAttributeValue<DateTime?>("sprk_inforcefrom").Should().Be(rig.Now);
        rig.Rows.Rows[VersionId(1)].GetAttributeValue<DateTime?>("sprk_inforceto").Should().Be(stampedTo, "an existing stamp is not rewritten");

        // Once complete, applying it again is the ordinary already-applied refusal.
        (await rig.Service.ApplyAsync(proposal.ProposalId, null, Caller, CancellationToken.None)).ErrorCode.Should().Be(DocketingSettingsErrors.StaleProposal);
    }

    [Fact]
    public async Task A_failure_of_the_replaced_versions_stamp_is_also_503_and_a_retry_completes_both()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var proposal = await rig.ProposeAsync(Tightened());
        rig.Rows.UpdateFaultWhen = (table, id) => table == DocketingSettingsStore.VersionTable && id == VersionId(1);

        var failed = await rig.Service.ApplyAsync(proposal.ProposalId, null, Caller, CancellationToken.None);

        failed.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        failed.ErrorCode.Should().Be(DocketingSettingsErrors.StampsPending);
        rig.CurrentVersionId.Should().Be(proposal.ProposalId);

        rig.Rows.UpdateFaultWhen = null;
        var retried = await rig.Service.ApplyAsync(proposal.ProposalId, null, Caller, CancellationToken.None);

        retried.ErrorCode.Should().BeNull(retried.Detail);
        rig.Rows.Rows[proposal.ProposalId].GetAttributeValue<DateTime?>("sprk_inforcefrom").Should().Be(rig.Now);
        rig.Rows.Rows[VersionId(1)].GetAttributeValue<DateTime?>("sprk_inforceto").Should().Be(rig.Now);
    }

    [Fact]
    public async Task A_policy_with_later_versions_and_no_pointer_is_unavailable_and_is_never_reseeded()
    {
        // uac-r2 pass 1 K2: read as "not seeded", the seed would put version 1 back in force.
        var rig = await SettingsRig.CreateAsync();
        rig.Rows.Add(Version(1, Text(Defaults()), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        rig.Rows.Add(Version(2, Text(Defaults()), new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc)));
        rig.Rows.Add(Policy(currentVersion: null));

        (await rig.Service.GetCurrentAsync(CancellationToken.None)).Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        (await rig.Service.ProposeAsync(Tightened(), Caller, CancellationToken.None)).Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        rig.CurrentVersionId.Should().BeNull();
        rig.Rows.Writes.Should().Be(0);
    }

    [Fact]
    public async Task A_version_id_that_is_not_a_DK_SETTINGS_version_is_404()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        var foreignPolicy = Guid.NewGuid();
        rig.Rows.Add(Policy(currentVersion: null, id: foreignPolicy, code: "BL-RATES"));
        var foreign = new Entity("sprk_policyversion", Guid.NewGuid())
        {
            ["sprk_policy"] = new EntityReference("sprk_policy", foreignPolicy),
            ["sprk_versionnumber"] = 1,
            ["sprk_ruletype"] = new OptionSetValue(100000022),
            ["sprk_rulebody"] = "{}",
        };
        rig.Rows.Add(foreign);

        foreach (var id in new[] { foreign.Id, Guid.NewGuid() })
        {
            (await rig.Service.GetVersionAsync(id, CancellationToken.None)).Status.Should().Be(StatusCodes.Status404NotFound);
            (await rig.Service.ApplyAsync(id, null, Caller, CancellationToken.None)).Status.Should().Be(StatusCodes.Status404NotFound);
        }

        (await rig.Service.GetVersionAsync(VersionId(1), CancellationToken.None)).Value!.InForce.Should().BeTrue();
    }

    [Fact]
    public async Task No_owner_writes_nothing()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        rig.OwnerAnswer = RecordOwnerResolution.Refused("record_owner_unresolved", "no team");

        var result = await rig.Service.ProposeAsync(Tightened(), Caller, CancellationToken.None);

        result.Status.Should().Be(StatusCodes.Status409Conflict, "a missing owner team is configuration, not a server fault (uac-r2 pass 1 item 6)");
        result.ErrorCode.Should().Be(DocketingSettingsErrors.OwnerUnresolved);
        rig.Rows.Writes.Should().Be(0);
    }

    [Fact]
    public async Task Two_DK_SETTINGS_policies_are_unavailable_and_nothing_is_written()
    {
        var rig = (await SettingsRig.CreateAsync()).Seeded();
        rig.Rows.Add(Policy(currentVersion: VersionId(1), id: Guid.NewGuid()));

        (await rig.Service.GetCurrentAsync(CancellationToken.None)).Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        (await rig.Service.ProposeAsync(Tightened(), Caller, CancellationToken.None)).Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        rig.Rows.Writes.Should().Be(0);
    }

    [Fact]
    public void A_change_of_profile_applicability_or_kill_switches_needs_a_preview_and_a_gate_change_does_not()
    {
        var current = Text(Defaults());

        DocketingSettingsService.PreviewRequired(current, With(s => s["profile"] = "Essential")).Should().BeTrue();
        DocketingSettingsService.PreviewRequired(current, Disabling()).Should().BeTrue();
        DocketingSettingsService.PreviewRequired(current, With(s => s["killSwitches"]!["engine"] = false)).Should().BeTrue();
        DocketingSettingsService.PreviewRequired(current, Tightened()).Should().BeFalse();
        DocketingSettingsService.PreviewValidity.Should().Be(TimeSpan.FromMinutes(30));
    }
}
