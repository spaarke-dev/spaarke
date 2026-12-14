using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Notify;

/// <summary>
/// spaarke-rules-engine-r1 task 407c: a Notify intent whose role is a TEAM role code the settings map to a notice group (owner decision
/// 2026-12-13; uac-r2 round 2 item 9 amended, Path B). Through the real <see cref="NotifyHandler"/>, <see cref="NoticeGroups"/>,
/// <see cref="NotifyRecipients"/>, <see cref="ContactUserRepresentation"/> and <see cref="OutboxService"/>, over an in-memory Dataverse that
/// answers the team, its roles and its members. Every drop, skip and fallback asserts its code (log) and its count.
/// </summary>
public sealed class NoticeGroupNotifyTests
{
    private const string RuleKey = "US-PAT-ANNUITY-NOTICE";
    private const string TeamRole = "ANNUITY_TEAM";

    private static readonly Guid Action = Guid.Parse("4070c000-0000-4000-8000-0000000000a1");
    private static readonly Guid Matter = Guid.Parse("4070c000-0000-4000-8000-0000000000d1");
    private static readonly Guid Team = Guid.Parse("4070c000-0000-4000-8000-0000000000b1");
    private static readonly Guid AttorneyContact = Guid.Parse("4070c000-0000-4000-8000-0000000000c1");
    private static readonly Guid ParalegalContact = Guid.Parse("4070c000-0000-4000-8000-0000000000c2");
    private static readonly Guid Attorney = Guid.Parse("4070c000-0000-4000-8000-0000000000e1");
    private static readonly Guid Paralegal = Guid.Parse("4070c000-0000-4000-8000-0000000000e2");
    private static readonly Guid MemberA = Guid.Parse("4070c000-0000-4000-8000-0000000000f1");
    private static readonly Guid MemberB = Guid.Parse("4070c000-0000-4000-8000-0000000000f2");
    private static readonly Guid MemberC = Guid.Parse("4070c000-0000-4000-8000-0000000000f3");
    private static readonly Guid SecondTeam = Guid.Parse("4070c000-0000-4000-8000-0000000000b2");
    private static readonly Guid Run = Guid.Parse("4070c000-0000-4000-8000-000000000101");
    private static readonly PlanRuleReference Rule = new() { RuleKey = RuleKey, Version = 2, ContentHash = "sha256:" + new string('d', 64) };

    // ── The group: every member, each through the same gates ──────────────────────────────────────────────────────

    [Fact(DisplayName = "407c: a notice group's members each get one rules-notice row, under the deterministic id of (intent, member), then a ping")]
    public async Task AGroup_WritesOneRowPerMember_ThenPingsEach()
    {
        var world = new World();
        var intent = Notify("annuity", TeamRole);

        var result = await world.Handler().ApplyAsync(world.Context(intent), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Outbox.Select(r => (r.Id, r.GetAttributeValue<EntityReference>("ownerid").Id)).Should().BeEquivalentTo(new[]
        {
            (NotifyHandler.OutboxRowIdFor(intent.IntentId, MemberA), MemberA),
            (NotifyHandler.OutboxRowIdFor(intent.IntentId, MemberB), MemberB),
        });
        world.Outbox.Should().OnlyContain(r => r.GetAttributeValue<string>("sprk_kind") == "rules-notice"
            && r.GetAttributeValue<string>("sprk_regardingrecordid") == Matter.ToString("D") && r.GetAttributeValue<string>("sprk_regardingrecordtype") == "sprk_matter");
        world.Pings.Should().Equal((NotifyHandler.OutboxRowIdFor(intent.IntentId, MemberA), MemberA), (NotifyHandler.OutboxRowIdFor(intent.IntentId, MemberB), MemberB));
        world.AccessAsked.Should().Equal((MemberA, "sprk_matter", Matter), (MemberB, "sprk_matter", Matter));
        world.ExternalAsked.Should().Equal(MemberA, MemberB);
        world.Queries.Should().Equal("team", "teamroles", "principalobjectaccess", "systemuser", "sprk_notificationoutbox", "sprk_notificationoutbox");
    }

    [Fact(DisplayName = "407c uac-r2 F1: the share read is app-only, top 1, on the team as principal, and counts only a row that grants a right (direct or inherited)")]
    public async Task TheShareRead_AsksForOneGrantingRowOfTheTeam()
    {
        var world = new World();

        await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        var query = world.ShareQueries.Should().ContainSingle().Subject;
        query.TopCount.Should().Be(1);
        query.ColumnSet.Columns.Should().Equal("principalobjectaccessid");
        query.Criteria.Conditions.Should().ContainSingle(c => c.AttributeName == "principalid" && c.Operator == ConditionOperator.Equal && (Guid)c.Values[0] == Team);
        var granting = query.Criteria.Filters.Should().ContainSingle().Subject;
        granting.FilterOperator.Should().Be(LogicalOperator.Or);
        granting.Conditions.Select(c => (c.AttributeName, c.Operator, c.Values.Single())).Should().BeEquivalentTo(new[]
        {
            ("accessrightsmask", ConditionOperator.GreaterThan, (object)0),
            ("inheritedaccessrightsmask", ConditionOperator.GreaterThan, (object)0),
        });
    }

    [Fact(DisplayName = "407c uac-r2 F1 (must not fire): a revoked share (a zero-mask principalobjectaccess row) does not make the team ineligible")]
    public async Task ARevokedShare_DoesNotMakeTheTeamIneligible()
    {
        var world = new World();
        world.Shares.Add((0, 0));

        var result = await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MemberA, MemberB);
    }

    [Fact(DisplayName = "407c: the members are read app-only, through teammembership of the one team, capped at MaxMembers + 1 and ordered")]
    public async Task TheMembers_AreReadThroughTheTeamMembership_WithTheCapPlusOne()
    {
        var world = new World();

        await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        var members = world.MemberQueries.Should().ContainSingle().Subject;
        members.TopCount.Should().Be(NoticeGroups.DefaultMaxMembers + 1);
        var link = members.LinkEntities.Should().ContainSingle().Subject;
        link.LinkToEntityName.Should().Be("teammembership");
        link.LinkCriteria.Conditions.Should().ContainSingle(c => c.AttributeName == "teamid" && (Guid)c.Values[0] == Team);
        members.Orders.Should().ContainSingle(o => o.AttributeName == "systemuserid");
    }

    [Fact(DisplayName = "407c: each member passes the same gates: an external member and a member refused access are dropped with their codes and counts; the rest are delivered")]
    public async Task EachMember_PassesTheSameGates()
    {
        using var metrics = new SkippedMetrics();
        var third = Guid.Parse("4070c000-0000-4000-8000-0000000000f3");
        var world = new World();
        world.Members.Add((third, false));
        world.External.Add(MemberA);
        world.Access[MemberB] = NotificationRecipientDecision.Refused;

        var result = await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(third);
        world.Logs.Should().Contain(l => l.Contains(NotifyHandler.Codes.RecipientExternal) && l.Contains(MemberA.ToString()));
        world.Logs.Should().Contain(l => l.Contains(NotificationOwnerRefusal.AccessRefusedCode) && l.Contains(MemberB.ToString()));
        metrics.Skipped.Should().BeEquivalentTo(new[]
        {
            (NotificationOwnerRefusal.ProducerRulesNotice, NotificationOwnerTelemetry.ReasonExternalRecipient),
            (NotificationOwnerRefusal.ProducerRulesNotice, NotificationOwnerTelemetry.ReasonAccessRefused),
        });
    }

    [Fact(DisplayName = "407c (must fire): a member that is not an enabled person is dropped, coded and counted, and never written")]
    public async Task ADisabledMember_IsDropped_CodedAndCounted()
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        world.Members[1] = (MemberB, true);

        await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MemberA);
        world.Logs.Should().Contain(l => l.Contains(NotifyHandler.Codes.GroupMemberIneligible) && l.Contains(MemberB.ToString()));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerRulesNotice, NotifyHandler.ReasonGroupMemberIneligible));
        world.ExternalAsked.Should().NotContain(MemberB, "no gate is asked about a member that is not a person");
    }

    [Fact(DisplayName = "407c: when every member is dropped by a gate the intent is refused with group_none_delivered")]
    public async Task EveryMemberDropped_IsRefused()
    {
        var world = new World();
        world.Access[MemberA] = NotificationRecipientDecision.Refused;
        world.Access[MemberB] = NotificationRecipientDecision.Refused;

        var result = await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.GroupNoneDelivered));
        world.Outbox.Should().BeEmpty();
        world.Pings.Should().BeEmpty();
    }

    [Fact(DisplayName = "407c (P3): a retry of a group intent writes no second row and no second ping for a delivered member: the lookup skips it before any recheck")]
    public async Task ARetry_SkipsDeliveredMembers()
    {
        var world = new World();
        var handler = world.Handler();
        var intent = Notify("annuity", TeamRole);
        await handler.ApplyAsync(world.Context(intent), OutcomeApplyMode.Apply, CancellationToken.None);
        world.AccessAsked.Clear();
        world.Access[MemberA] = NotificationRecipientDecision.Refused;

        var result = await handler.ApplyAsync(world.Context(intent), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Outbox.Should().HaveCount(2);
        world.Pings.Should().HaveCount(2, "no second ping");
        world.AccessAsked.Should().BeEmpty("a delivered member is not re-judged");
    }

    [Fact(DisplayName = "407c: a member's transient fault (outbox write) fails the run for a retry; the retry delivers it once and does not repeat the member already written")]
    public async Task AMemberFault_IsRetried_AndTheRetryDeliversEachMemberOnce()
    {
        var world = new World();
        world.CreateFaultFor.Add(MemberB);
        var handler = world.Handler();
        var intent = Notify("annuity", TeamRole);

        var first = () => handler.ApplyAsync(world.Context(intent), OutcomeApplyMode.Apply, CancellationToken.None);
        (await first.Should().ThrowAsync<NotifyTransientFaultException>()).Which.Code.Should().Be(NotifyHandler.Codes.OutboxWriteFailed);
        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MemberA);

        world.CreateFaultFor.Clear();
        (await handler.ApplyAsync(world.Context(intent), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MemberA, MemberB);
        world.Pings.Select(p => p.User).Should().Equal(MemberA, MemberB);
    }

    // ── Dedupe against the other recipients ───────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "407c (must fire): a member who is the resolved person of another Auto Notify intent of the same rule is skipped (one notice per person), coded and counted")]
    public async Task AMemberNotifiedByAnotherIntentOfTheRule_IsDeduped()
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        world.Members[0] = (Attorney, false);
        var attorney = Notify("attorney", "assignedAttorney1");
        var group = Notify("annuity", TeamRole);

        var result = await world.Handler().ApplyAsync(world.Context(group, attorney, group), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MemberB);
        world.Logs.Should().Contain(l => l.Contains(NotifyHandler.Codes.GroupMemberDuplicate) && l.Contains(Attorney.ToString()));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerRulesNotice, NotifyHandler.ReasonGroupMemberDuplicate));
    }

    [Theory(DisplayName = "407c (must not fire): a member is NOT deduped against an intent of another rule, a gated (non-Auto) intent, or a role that resolves to someone else")]
    [InlineData("other-rule")]
    [InlineData("confirm-gate")]
    [InlineData("other-person")]
    public async Task AMember_IsNotDeduped_AgainstAnIntentThatDoesNotNotifyThem(string @case)
    {
        var world = new World();
        world.Members[0] = (Attorney, false);
        var other = @case switch
        {
            "other-rule" => Notify("attorney", "assignedAttorney1", new PlanRuleReference { RuleKey = "US-OTHER", Version = 1, ContentHash = Rule.ContentHash }),
            "confirm-gate" => Notify("attorney", "assignedAttorney1") with { Gate = ContentGate.Confirm },
            _ => Notify("paralegal", "assignedParalegal1"),
        };
        var group = Notify("annuity", TeamRole);

        await world.Handler().ApplyAsync(world.Context(group, other, group), OutcomeApplyMode.Apply, CancellationToken.None);

        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(Attorney, MemberB);
    }

    // ── The size cap (owner decision 2026-12-13: a setting, default 50, hard maximum 500): never truncated; over it falls back ──

    [Fact(DisplayName = "407c owner decision 4 (must fire): a group with more than the default cap (50) falls back to Assigned Paralegal 1 with group_too_large, counted; no member, never truncated")]
    public async Task AGroupOverTheCap_FallsBack_NeverTruncated()
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        world.Members.Clear();
        for (var i = 0; i < NoticeGroups.DefaultMaxMembers + 1; i++)
            world.Members.Add((Guid.Parse($"4070c000-0000-4000-8000-{i + 1:D12}"), false));

        var result = await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal([Paralegal], "the fallback only, never a truncated list");
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerRulesNotice, NotifyHandler.ReasonGroupFallback));
        world.Logs.Should().Contain(l => l.Contains(NotifyHandler.Codes.GroupTooLarge) && l.Contains(NoticeGroups.Outcomes.TooLarge) && l.Contains(NoticeGroups.FallbackRole));
    }

    [Fact(DisplayName = "407c (must not fire): a group of exactly the default cap is delivered to every member")]
    public async Task AGroupAtTheCap_IsDeliveredWhole()
    {
        var world = new World();
        world.Members.Clear();
        for (var i = 0; i < NoticeGroups.DefaultMaxMembers; i++)
            world.Members.Add((Guid.Parse($"4070c000-0000-4000-8000-{i + 1:D12}"), false));

        (await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        world.Outbox.Should().HaveCount(NoticeGroups.DefaultMaxMembers);
    }

    [Theory(DisplayName = "407c owner decision 3: the cap is the settings value: over it falls back (must fire), at it is delivered whole (must not fire)")]
    [InlineData(3, 4, true)]
    [InlineData(4, 4, false)]
    [InlineData(1, 2, true)]
    [InlineData(1, 1, false)]
    public async Task TheCap_IsTheSettingsValue(int cap, int members, bool fallsBack)
    {
        var world = new World { Groups = new NoticeGroupSettings { TeamByRole = new Dictionary<string, Guid>(StringComparer.Ordinal) { [TeamRole] = Team }, MaxMembers = cap } };
        world.Members.Clear();
        for (var i = 0; i < members; i++)
            world.Members.Add((Guid.Parse($"4070c000-0000-4000-8000-{i + 1:D12}"), false));

        (await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        world.MemberQueries.Should().ContainSingle().Which.TopCount.Should().Be(cap + 1);
        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(fallsBack ? [Paralegal] : world.Members.Select(m => m.Id));
        world.Logs.Any(l => l.Contains(NotifyHandler.Codes.GroupTooLarge)).Should().Be(fallsBack);
    }

    [Theory(DisplayName = "407c uac-r2 PR fix (must fire): a page of cap + 1 rows with an empty or a duplicate id is over the cap and falls back; never narrowed to cap members")]
    [InlineData("empty-id")]
    [InlineData("duplicate-id")]
    public async Task APageOverTheCap_WithAnEmptyOrDuplicateId_FallsBack(string @case)
    {
        var world = new World { Groups = new NoticeGroupSettings { TeamByRole = new Dictionary<string, Guid>(StringComparer.Ordinal) { [TeamRole] = Team }, MaxMembers = 3 } };
        world.Members.Clear();
        world.Members.AddRange([(MemberA, false), (MemberB, false), (MemberC, false), (@case == "empty-id" ? Guid.Empty : MemberC, false)]);

        (await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal([Paralegal], "the fallback, never the three members left after the drop");
        world.Logs.Should().Contain(l => l.Contains(NotifyHandler.Codes.GroupTooLarge));
    }

    [Fact(DisplayName = "407c uac-r2 PR fix (must not fire): a page within the cap that carries an empty id is delivered to its real members")]
    public async Task APageWithinTheCap_WithAnEmptyId_IsDelivered()
    {
        var world = new World { Groups = new NoticeGroupSettings { TeamByRole = new Dictionary<string, Guid>(StringComparer.Ordinal) { [TeamRole] = Team }, MaxMembers = 3 } };
        world.Members.Clear();
        world.Members.AddRange([(MemberA, false), (Guid.Empty, false), (MemberB, false)]);

        await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MemberA, MemberB);
        world.Logs.Should().NotContain(l => l.Contains(NotifyHandler.Codes.GroupTooLarge));
    }

    [Theory(DisplayName = "407c uac-r2 hard maximum (runtime): a cap outside 1..500 that reaches the resolver is clamped, so never more than 501 members are read")]
    [InlineData(10_000, NoticeGroups.HardMaxMembers + 1)]
    [InlineData(501, NoticeGroups.HardMaxMembers + 1)]
    [InlineData(0, 2)]
    [InlineData(-5, 2)]
    public async Task ACapOutsideTheHardRange_IsClamped(int cap, int topCount)
    {
        var world = new World { Groups = new NoticeGroupSettings { TeamByRole = new Dictionary<string, Guid>(StringComparer.Ordinal) { [TeamRole] = Team }, MaxMembers = cap } };

        await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        world.MemberQueries.Should().ContainSingle().Which.TopCount.Should().Be(topCount);
    }

    // ── Owner decision 7: a member in two of one rule's groups gets one notice ────────────────────────────────────

    [Fact(DisplayName = "407c owner decision 7 (must fire): a member in two groups of the same rule gets one notice; the later group intent skips them, coded and counted")]
    public async Task AMemberInTwoGroupsOfTheRule_GetsOneNotice()
    {
        using var metrics = new SkippedMetrics();
        var world = TwoGroups();
        var (first, second) = Ordered(Notify("annuity", TeamRole), Notify("docketing", "DOCKETING_TEAM"));

        (await world.Handler().ApplyAsync(world.Context(first, first, second), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);
        (await world.Handler().ApplyAsync(world.Context(second, first, second), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        var owners = world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).ToList();
        owners.Should().OnlyHaveUniqueItems().And.BeEquivalentTo([MemberA, MemberB, MemberC]);
        world.Outbox.Should().ContainSingle(r => r.GetAttributeValue<EntityReference>("ownerid").Id == MemberB)
            .Which.Id.Should().Be(NotifyHandler.OutboxRowIdFor(first.IntentId, MemberB), "the earlier intent (ordinal IntentId) delivers the shared member");
        world.Logs.Should().ContainSingle(l => l.Contains(NotifyHandler.Codes.GroupMemberDuplicate) && l.Contains(MemberB.ToString()));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerRulesNotice, NotifyHandler.ReasonGroupMemberDuplicate));
    }

    [Fact(DisplayName = "407c owner decision 7 (must fire): two unconfigured team roles of one rule fall back to the same paralegal once")]
    public async Task TwoFallbacksToTheSamePerson_GiveOneNotice()
    {
        var world = new World { Groups = NoticeGroupSettings.None };
        var (first, second) = Ordered(Notify("annuity", TeamRole), Notify("docketing", "DOCKETING_TEAM"));

        await world.Handler().ApplyAsync(world.Context(first, first, second), OutcomeApplyMode.Apply, CancellationToken.None);
        await world.Handler().ApplyAsync(world.Context(second, first, second), OutcomeApplyMode.Apply, CancellationToken.None);

        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(Paralegal);
        world.Outbox.Single().Id.Should().Be(NotifyHandler.OutboxRowIdFor(first.IntentId, Paralegal));
    }

    [Theory(DisplayName = "407c owner decision 7 (must not fire): a shared member is NOT deduped against a group intent of another rule, or a gated (non-Auto) one")]
    [InlineData("other-rule")]
    [InlineData("confirm-gate")]
    public async Task ASharedMember_IsNotDeduped_AgainstAGroupIntentThatDoesNotNotifyThem(string @case)
    {
        var world = TwoGroups();
        var other = Notify("docketing", "DOCKETING_TEAM", @case == "other-rule" ? new PlanRuleReference { RuleKey = "US-OTHER", Version = 1, ContentHash = Rule.ContentHash } : null);
        if (@case == "confirm-gate")
            other = other with { Gate = ContentGate.Confirm };
        var group = Notify("annuity", TeamRole);

        await world.Handler().ApplyAsync(world.Context(group, other, group), OutcomeApplyMode.Apply, CancellationToken.None);

        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MemberA, MemberB);
        world.Logs.Should().NotContain(l => l.Contains(NotifyHandler.Codes.GroupMemberDuplicate));
    }

    [Fact(DisplayName = "407c owner decision 7 (must not fire): the EARLIER group intent never skips a shared member for a later one")]
    public async Task TheEarlierGroupIntent_DeliversTheSharedMember()
    {
        var world = TwoGroups();
        var (first, second) = Ordered(Notify("annuity", TeamRole), Notify("docketing", "DOCKETING_TEAM"));

        await world.Handler().ApplyAsync(world.Context(first, first, second), OutcomeApplyMode.Apply, CancellationToken.None);

        world.Outbox.Should().Contain(r => r.GetAttributeValue<EntityReference>("ownerid").Id == MemberB);
        world.Logs.Should().NotContain(l => l.Contains(NotifyHandler.Codes.GroupMemberDuplicate));
    }

    // ── uac-r2 condition (b): the save-time check is advisory; delivery re-checks everything ──────────────────────

    [Theory(DisplayName = "407c uac-r2 (b): a team valid at save that gains a role or a share afterwards is refused at delivery and falls back")]
    [InlineData("has-role", NoticeGroups.Outcomes.HasRole)]
    [InlineData("has-share", NoticeGroups.Outcomes.HasShare)]
    public async Task ATeamValidAtSave_ThatChangesAfterwards_IsRefusedAtDelivery(string change, string outcome)
    {
        var world = new World();
        var settings = new System.Text.Json.Nodes.JsonObject
        {
            ["noticeGroups"] = new System.Text.Json.Nodes.JsonObject
            {
                ["groups"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["role"] = TeamRole, ["teamId"] = Team.ToString("D") }),
            },
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(world.Configuration).Build();
        (await Sprk.Bff.Api.Services.Rules.Admin.DocketingSettingsValidator.CheckNoticeGroupTeamsAsync(world.DataverseMock().Object, configuration, settings, CancellationToken.None))
            .Should().BeEmpty("the team is an eligible notice group when the settings are saved");

        world.Arrange(change);
        var result = await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(Paralegal);
        world.Logs.Should().Contain(l => l.Contains(NotifyHandler.Codes.GroupIneligible) && l.Contains(outcome));
    }

    // ── Fallback: Assigned Paralegal 1, under the same gates, coded and counted ───────────────────────────────────

    [Theory(DisplayName = "407c (must fire): a missing, empty or ineligible group falls back to Assigned Paralegal 1, coded and counted; no member is notified")]
    [InlineData("missing", NotifyHandler.Codes.GroupMissing, NoticeGroups.Outcomes.TeamMissing)]
    [InlineData("no-member", NotifyHandler.Codes.GroupEmpty, NoticeGroups.Outcomes.NoMember)]
    [InlineData("no-enabled-person", NotifyHandler.Codes.GroupEmpty, NoticeGroups.Outcomes.NoEnabledPerson)]
    [InlineData("owner-team", NotifyHandler.Codes.GroupIneligible, NoticeGroups.Outcomes.NotAccessTeam)]
    [InlineData("entra-group-team", NotifyHandler.Codes.GroupIneligible, NoticeGroups.Outcomes.NotAccessTeam)]
    [InlineData("type-unreadable", NotifyHandler.Codes.GroupIneligible, NoticeGroups.Outcomes.NotAccessTeam)]
    [InlineData("system-managed", NotifyHandler.Codes.GroupIneligible, NoticeGroups.Outcomes.SystemManaged)]
    [InlineData("has-role", NotifyHandler.Codes.GroupIneligible, NoticeGroups.Outcomes.HasRole)]
    [InlineData("has-share", NotifyHandler.Codes.GroupIneligible, NoticeGroups.Outcomes.HasShare)]
    [InlineData("has-inherited-share", NotifyHandler.Codes.GroupIneligible, NoticeGroups.Outcomes.HasShare)]
    [InlineData("bu-default-team", NotifyHandler.Codes.GroupIneligible, NoticeGroups.Outcomes.SecurityTeam)]
    [InlineData("secure-record-owners", NotifyHandler.Codes.GroupIneligible, NoticeGroups.Outcomes.SecurityTeam)]
    [InlineData("restricted-content-owners", NotifyHandler.Codes.GroupIneligible, NoticeGroups.Outcomes.SecurityTeam)]
    [InlineData("product-content-owners", NotifyHandler.Codes.GroupIneligible, NoticeGroups.Outcomes.SecurityTeam)]
    [InlineData("configured-secure-record-name", NotifyHandler.Codes.GroupIneligible, NoticeGroups.Outcomes.SecurityTeam)]
    public async Task AGroupThatCannotBeUsed_FallsBackToTheParalegal(string @case, string code, string outcome)
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        world.Arrange(@case);
        var intent = Notify("annuity", TeamRole);

        var result = await world.Handler().ApplyAsync(world.Context(intent), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        var row = world.Outbox.Should().ContainSingle().Subject;
        row.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(Paralegal);
        row.Id.Should().Be(NotifyHandler.OutboxRowIdFor(intent.IntentId, Paralegal));
        world.AccessAsked.Should().Equal((Paralegal, "sprk_matter", Matter));
        world.ExternalAsked.Should().Equal(Paralegal);
        world.Logs.Should().Contain(l => l.Contains(code) && l.Contains(outcome) && l.Contains(NoticeGroups.FallbackRole));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerRulesNotice, NotifyHandler.ReasonGroupFallback));
    }

    [Fact(DisplayName = "407c: the fallback passes the same gates: a paralegal refused access is a coded drop, no row")]
    public async Task TheFallback_PassesTheSameGates()
    {
        var world = new World();
        world.Arrange("missing");
        world.Access[Paralegal] = NotificationRecipientDecision.Refused;

        var result = await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.AccessRefused));
        world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "407c: the fallback paralegal already notified by another Auto intent of the rule is deduped")]
    public async Task TheFallback_IsDeduped()
    {
        var world = new World();
        world.Arrange("missing");
        var group = Notify("annuity", TeamRole);

        var result = await world.Handler().ApplyAsync(world.Context(group, Notify("paralegal", "assignedParalegal1"), group), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Outbox.Should().BeEmpty();
        world.Logs.Should().Contain(l => l.Contains(NotifyHandler.Codes.GroupMemberDuplicate) && l.Contains(Paralegal.ToString()));
    }

    [Theory(DisplayName = "407c: an unreadable group (team, roles or members read faults) fails the run for a retry before the final delivery: no row, no fallback, not counted")]
    [InlineData("team")]
    [InlineData("teamroles")]
    [InlineData("principalobjectaccess")]
    [InlineData("systemuser")]
    public async Task AnUnreadableGroup_IsRetried(string failing)
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        world.FailQueryOf.Add(failing);

        var act = () => world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        (await act.Should().ThrowAsync<NotifyTransientFaultException>()).Which.Code.Should().Be(NotifyHandler.Codes.GroupUnreadable);
        world.Outbox.Should().BeEmpty();
        world.ContactReads.Should().Be(0);
        metrics.Skipped.Should().BeEmpty();
    }

    [Fact(DisplayName = "407c: on the final delivery an unreadable group falls back to the paralegal, coded and counted")]
    public async Task AnUnreadableGroup_OnTheFinalDelivery_FallsBack()
    {
        using var metrics = new SkippedMetrics();
        var world = new World { FinalDelivery = true };
        world.FailQueryOf.Add("systemuser");

        var result = await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(Paralegal);
        world.Logs.Should().Contain(l => l.Contains(NotifyHandler.Codes.GroupUnreadable) && l.Contains(NoticeGroups.FallbackRole));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerRulesNotice, NotifyHandler.ReasonGroupFallback));
    }

    [Fact(DisplayName = "407c uac-r2 F1: a share read that returns no collection is unreadable (retried), never \"no share\"")]
    public async Task AShareReadWithNoCollection_IsRetried()
    {
        var world = new World { NullShareCollection = true };

        var act = () => world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None);

        (await act.Should().ThrowAsync<NotifyTransientFaultException>()).Which.Code.Should().Be(NotifyHandler.Codes.GroupUnreadable);
        world.Outbox.Should().BeEmpty();
    }

    // ── uac-r2 K2: each drop is counted once, by the delivery that settles the intent ─────────────────────────────

    [Fact(DisplayName = "407c uac-r2 K2: a member fault retried does not recount the drops before it (external, not an enabled person, duplicate): each is counted once")]
    public async Task AMemberFaultRetried_CountsEachMemberDropOnce()
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        var external = Guid.Parse("4070c000-0000-4000-8000-0000000000f3");
        var disabled = Guid.Parse("4070c000-0000-4000-8000-0000000000f4");
        var faulting = Guid.Parse("4070c000-0000-4000-8000-0000000000f9");
        world.Members.Clear();
        world.Members.AddRange([(Attorney, false), (external, false), (disabled, true), (faulting, false)]);
        world.External.Add(external);
        world.CreateFaultFor.Add(faulting);
        var handler = world.Handler();
        var group = Notify("annuity", TeamRole);
        var context = world.Context(group, Notify("attorney", "assignedAttorney1"), group);

        var first = () => handler.ApplyAsync(context, OutcomeApplyMode.Apply, CancellationToken.None);
        await first.Should().ThrowAsync<NotifyTransientFaultException>();
        metrics.Skipped.Should().BeEmpty("an attempt that is retried counts nothing");

        world.CreateFaultFor.Clear();
        (await handler.ApplyAsync(context, OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        metrics.Skipped.Select(s => s.Reason).Should().BeEquivalentTo(new[]
        {
            NotifyHandler.ReasonGroupMemberDuplicate,
            NotificationOwnerTelemetry.ReasonExternalRecipient,
            NotifyHandler.ReasonGroupMemberIneligible,
        });
        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(faulting);
    }

    [Fact(DisplayName = "407c uac-r2 K2: a fallback whose delivery is retried is counted once, by the delivery that settles it")]
    public async Task AFallbackRetried_IsCountedOnce()
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        world.Arrange("missing");
        world.CreateFaultFor.Add(Paralegal);
        var handler = world.Handler();
        var intent = Notify("annuity", TeamRole);

        var first = () => handler.ApplyAsync(world.Context(intent), OutcomeApplyMode.Apply, CancellationToken.None);
        await first.Should().ThrowAsync<NotifyTransientFaultException>();
        world.CreateFaultFor.Clear();
        (await handler.ApplyAsync(world.Context(intent), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerRulesNotice, NotifyHandler.ReasonGroupFallback));
    }

    [Fact(DisplayName = "407c uac-r2 K2 (must not fire): an intent that settles on its first delivery counts its drops then, each once")]
    public async Task ASettledIntent_CountsItsDropsAtOnce()
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        world.External.Add(MemberA);

        (await world.Handler().ApplyAsync(world.Context(Notify("annuity", TeamRole)), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerRulesNotice, NotificationOwnerTelemetry.ReasonExternalRecipient));
    }

    // ── Must not fire: 407a's routes are unchanged ────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "407c owner decision 6 (must fire): a notice team role with no group configured falls back to Assigned Paralegal 1, coded and counted; no team read")]
    [InlineData("DOCKETING_TEAM", false)]
    [InlineData("ANNUITY_TEAM", true)]
    public async Task AnUnconfiguredTeamRole_FallsBack(string role, bool otherRoleMapped)
    {
        using var metrics = new SkippedMetrics();
        var world = new World
        {
            Groups = otherRoleMapped
                ? new NoticeGroupSettings { TeamByRole = new Dictionary<string, Guid>(StringComparer.Ordinal) { ["DOCKETING_TEAM"] = Team } }
                : NoticeGroupSettings.None,
        };
        var intent = Notify("docketing", role);

        var result = await world.Handler().ApplyAsync(world.Context(intent), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Queries.Should().NotContain("team");
        world.Outbox.Should().ContainSingle().Which.Id.Should().Be(NotifyHandler.OutboxRowIdFor(intent.IntentId, Paralegal));
        world.Logs.Should().Contain(l => l.Contains(NotifyHandler.Codes.GroupUnconfigured) && l.Contains(NoticeGroups.Outcomes.Unconfigured) && l.Contains(NoticeGroups.FallbackRole));
        metrics.Skipped.Should().Equal((NotificationOwnerRefusal.ProducerRulesNotice, NotifyHandler.ReasonGroupFallback));
    }

    [Theory(DisplayName = "407c owner decision 6 (must not fire): a code outside the closed notice team list is not a notice group: it stays role_not_in_map (407a), no fallback")]
    [InlineData("LEGAL_TEAM")]
    [InlineData("annuity_team")]
    [InlineData("RESPONSIBLE_ATTORNEY")]
    public async Task ACodeOutsideTheClosedTeamList_StaysRoleNotInMap(string role)
    {
        var world = new World { Groups = NoticeGroupSettings.None };

        var result = await world.Handler().ApplyAsync(world.Context(Notify("docketing", role)), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.RoleNotInMap));
        world.Queries.Should().BeEmpty();
        world.Outbox.Should().BeEmpty();
        world.Logs.Should().NotContain(l => l.Contains(NotifyHandler.Codes.GroupUnconfigured));
    }

    [Fact(DisplayName = "407c (must not fire): a person role code is never treated as a notice group, even if a settings body maps it")]
    public async Task APersonRole_IsNeverAGroup()
    {
        var world = new World { Groups = new NoticeGroupSettings { TeamByRole = new Dictionary<string, Guid> { ["assignedAttorney1"] = Team } } };

        await world.Handler().ApplyAsync(world.Context(Notify("attorney", "assignedAttorney1")), OutcomeApplyMode.Apply, CancellationToken.None);

        world.Queries.Should().NotContain("team");
        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(Attorney);
    }

    [Fact(DisplayName = "407c: every new code fits sprk_errorcode (50)")]
    public void EveryCode_Fits() => NotifyHandler.Codes.All.Should().OnlyContain(c => c.Length <= 50).And.OnlyHaveUniqueItems();

    // ── The plan ──────────────────────────────────────────────────────────────────────────────────────────────────

    private static NotifyIntent Notify(string member, string role, PlanRuleReference? rule = null) => new()
    {
        IntentId = IntentId.Compute(Action.ToString("D"), rule ?? Rule, IntentKind.Notify, member),
        MemberKey = member,
        Gate = ContentGate.Auto,
        Trace = new DerivationTrace { Rule = rule ?? Rule, EffectiveDate = new LocalDate(2026, 12, 1), Steps = [], Facts = [], Authorities = [] },
        Template = "NOTICE_ANNUITY",
        RecipientRole = role,
        Channel = RuleNotifyChannel.InApp,
    };

    /// <summary>The two intents in ordinal IntentId order (the order the cross-group dedupe uses).</summary>
    private static (NotifyIntent First, NotifyIntent Second) Ordered(NotifyIntent a, NotifyIntent b) =>
        string.CompareOrdinal(a.IntentId, b.IntentId) < 0 ? (a, b) : (b, a);

    /// <summary>ANNUITY_TEAM is Team (members A, B); DOCKETING_TEAM is SecondTeam (members B, C).</summary>
    private static World TwoGroups()
    {
        var world = new World
        {
            Groups = new NoticeGroupSettings { TeamByRole = new Dictionary<string, Guid>(StringComparer.Ordinal) { [TeamRole] = Team, ["DOCKETING_TEAM"] = SecondTeam } },
        };
        world.SecondMembers.AddRange([(MemberB, false), (MemberC, false)]);
        return world;
    }

    // ── The world ─────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class World
    {
        public NoticeGroupSettings Groups { get; init; } = new() { TeamByRole = new Dictionary<string, Guid>(StringComparer.Ordinal) { [TeamRole] = Team } };
        public bool FinalDelivery { get; init; }

        public bool TeamExists { get; set; } = true;
        public int? TeamType { get; set; } = NoticeGroups.AccessTeamType;
        public bool IsDefault { get; set; }
        public bool SystemManaged { get; set; }
        public string TeamName { get; set; } = "Annuity Notices";
        public bool HasRole { get; set; }
        public List<(int Mask, int Inherited)> Shares { get; } = [];
        public bool NullShareCollection { get; init; }
        public List<QueryExpression> ShareQueries { get; } = [];
        public Dictionary<string, string?> Configuration { get; } = [];
        public List<(Guid Id, bool Disabled)> Members { get; } = [(MemberA, false), (MemberB, false)];

        /// <summary>The members of <see cref="SecondTeam"/>, an eligible Access team (owner decision 7 tests).</summary>
        public List<(Guid Id, bool Disabled)> SecondMembers { get; } = [];
        public HashSet<string> FailQueryOf { get; } = [];

        public HashSet<Guid> External { get; } = [];
        public Dictionary<Guid, NotificationRecipientDecision> Access { get; } = [];
        public HashSet<Guid> CreateFaultFor { get; } = [];

        public List<Entity> Outbox { get; } = [];
        public List<(Guid Row, Guid User)> Pings { get; } = [];
        public List<(Guid User, string Table, Guid Id)> AccessAsked { get; } = [];
        public List<Guid> ExternalAsked { get; } = [];
        public List<string> Queries { get; } = [];
        public List<QueryExpression> MemberQueries { get; } = [];
        public List<string> Logs { get; } = [];
        public int ContactReads { get; private set; }

        public void Arrange(string @case)
        {
            switch (@case)
            {
                case "missing": TeamExists = false; break;
                case "no-member": Members.Clear(); break;
                case "no-enabled-person": Members[0] = (MemberA, true); Members[1] = (MemberB, true); break;
                case "owner-team": TeamType = 0; break;
                case "entra-group-team": TeamType = 2; break;
                case "type-unreadable": TeamType = null; break;
                case "system-managed": SystemManaged = true; break;
                case "has-role": HasRole = true; break;
                case "has-share": Shares.Add((1, 0)); break;
                case "has-inherited-share": Shares.Add((0, 1)); break;
                case "bu-default-team": IsDefault = true; break;
                case "secure-record-owners": TeamName = "Secure Record Owners"; break;
                case "restricted-content-owners": TeamName = "spaarke restricted content owners"; break;
                case "product-content-owners": TeamName = "Spaarke Product Content Owners"; break;
                case "configured-secure-record-name": TeamName = "Acme Secure Owners"; Configuration["SecureRecord:OwnerTeamName"] = "Acme Secure Owners"; break;
                default: throw new ArgumentOutOfRangeException(nameof(@case));
            }
        }

        private static bool Matches(FilterExpression filter, (int Mask, int Inherited) share)
        {
            bool Holds(Microsoft.Xrm.Sdk.Query.ConditionExpression c) =>
                c.Operator == ConditionOperator.GreaterThan
                && (c.AttributeName switch { "accessrightsmask" => share.Mask, "inheritedaccessrightsmask" => share.Inherited, _ => throw new InvalidOperationException(c.AttributeName) })
                > (int)c.Values[0];
            return filter.FilterOperator == LogicalOperator.Or ? filter.Conditions.Any(Holds) : filter.Conditions.All(Holds);
        }

        public OutcomeContext Context(NotifyIntent intent, params PlanIntent[] plan)
        {
            var outcomePlan = new OutcomePlan
            {
                SchemaVersion = OutcomePlan.SupportedSchemaVersion,
                Source = new PlanSource { ActionId = Action.ToString("D"), ActionTypeCode = "US.PAT.MAINT.DUE" },
                AsOf = new LocalDate(2026, 12, 1),
                Release = "2027.Q1-full-draft",
                EngineVersion = "engine-1",
                CalendarVersions = [],
                Intents = plan.Length == 0 ? [intent] : plan,
                Diagnostics = [],
            };
            var request = new PlanExecutionRequest(Run, Action, Guid.NewGuid(), null, "2027.Q1-full-draft", "settings-1", "corr-407c", outcomePlan, FinalDelivery);
            return new OutcomeContext(request, intent, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, Run));
        }

        /// <summary>The in-memory Dataverse (app-only): the handler and the save-time check (DocketingSettingsValidator) read the same team.</summary>
        public Mock<IGenericEntityService> DataverseMock()
        {
            var dataverse = new Mock<IGenericEntityService>();
            dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] columns, CancellationToken _) =>
                {
                    var row = new Entity(table, id);
                    if (table == "sprk_event")
                        row["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter);
                    if (table == "sprk_matter")
                    {
                        if (columns.Contains("sprk_assignedattorney1"))
                            row["sprk_assignedattorney1"] = new EntityReference("contact", AttorneyContact);
                        if (columns.Contains("sprk_assignedparalegal1"))
                            row["sprk_assignedparalegal1"] = new EntityReference("contact", ParalegalContact);
                    }

                    return row;
                });
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                {
                    Queries.Add(q.EntityName);
                    if (FailQueryOf.Contains(q.EntityName))
                        throw new TimeoutException("Simulated read fault");
                    switch (q.EntityName)
                    {
                        case "team" when (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "teamid").Values[0] == SecondTeam:
                            return new EntityCollection([new Entity("team", SecondTeam)
                            {
                                ["name"] = "Docketing Notices", ["isdefault"] = false, ["systemmanaged"] = false, ["teamtype"] = new OptionSetValue(NoticeGroups.AccessTeamType),
                            }]);
                        case "teamroles" or "principalobjectaccess" when q.Criteria.Conditions.Any(c => c.Values.Count > 0 && c.Values[0] is Guid g && g == SecondTeam):
                            return new EntityCollection();
                        case "systemuser" when q.LinkEntities.Single().LinkCriteria.Conditions.Single().Values[0] is Guid g && g == SecondTeam:
                            MemberQueries.Add(q);
                            return new EntityCollection(SecondMembers.Take(q.TopCount ?? int.MaxValue).Select(m => new Entity("systemuser", m.Id)
                            {
                                ["isdisabled"] = m.Disabled,
                                ["accessmode"] = new OptionSetValue(0),
                            }).ToList());
                        case "team":
                            q.Criteria.Conditions.Should().ContainSingle(c => c.AttributeName == "teamid" && (Guid)c.Values[0] == Team);
                            if (!TeamExists)
                                return new EntityCollection();
                            var team = new Entity("team", Team) { ["name"] = TeamName, ["isdefault"] = IsDefault, ["systemmanaged"] = SystemManaged };
                            if (TeamType is { } type)
                                team["teamtype"] = new OptionSetValue(type);
                            return new EntityCollection([team]);
                        case "teamroles":
                            return new EntityCollection(HasRole ? [new Entity("teamroles", Guid.NewGuid())] : []);
                        case "principalobjectaccess":
                            ShareQueries.Add(q);
                            q.Criteria.Conditions.Should().ContainSingle(c => c.AttributeName == "principalid" && (Guid)c.Values[0] == Team);
                            if (NullShareCollection)
                                return null!;
                            return new EntityCollection(Shares.Where(s => q.Criteria.Filters.All(f => Matches(f, s)))
                                .Select(_ => new Entity("principalobjectaccess", Guid.NewGuid())).Take(q.TopCount ?? int.MaxValue).ToList());
                        case "systemuser":
                            MemberQueries.Add(q);
                            return new EntityCollection(Members.Take(q.TopCount ?? int.MaxValue).Select(m => new Entity("systemuser", m.Id)
                            {
                                ["isdisabled"] = m.Disabled,
                                ["accessmode"] = new OptionSetValue(0),
                            }).ToList());
                        case "sprk_notificationoutbox":
                            var row = (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_notificationoutboxid").Values.Single();
                            var owner = (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "ownerid").Values.Single();
                            return new EntityCollection(Outbox.Where(o => o.Id == row && o.GetAttributeValue<EntityReference>("ownerid").Id == owner).ToList());
                        default:
                            throw new InvalidOperationException("Unexpected query of " + q.EntityName);
                    }
                });
            dataverse.Setup(d => d.CreateAsync(It.Is<Entity>(e => e.LogicalName == "sprk_notificationoutbox"), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Entity e, CancellationToken _) =>
                {
                    if (CreateFaultFor.Contains(e.GetAttributeValue<EntityReference>("ownerid").Id))
                        throw new InvalidOperationException("Dataverse create failed", new TimeoutException("Simulated socket fault"));
                    if (Outbox.Any(o => o.Id == e.Id))
                        throw new InvalidOperationException("Dataverse create failed", new FaultException<OrganizationServiceFault>(
                            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040237) }, new FaultReason("Cannot insert duplicate key")));
                    Outbox.Add(e);
                    return e.Id;
                });

            return dataverse;
        }

        public NotifyHandler Handler()
        {
            var dataverse = DataverseMock();
            var links = new AssignedAccessTestDoubles.FakeAssignedAccessStore();
            links.UsersByLink[AttorneyContact] = [new AssignedLinkCandidate(Attorney, AttorneyContact, null, false, 0, null, false)];
            links.UsersByLink[ParalegalContact] = [new AssignedLinkCandidate(Paralegal, ParalegalContact, null, false, 0, null, false)];
            var contacts = new Mock<Sprk.Bff.Api.Infrastructure.ExternalAccess.IContactIdentityStore>();
            contacts.Setup(s => s.GetContactAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Callback(() => ContactReads++)
                .ReturnsAsync((Guid id, CancellationToken _) => Sprk.Bff.Api.Infrastructure.ExternalAccess.ContactLookup.Of(
                    new Sprk.Bff.Api.Infrastructure.ExternalAccess.ContactBindingRow(id, 0, null, null)));
            var identities = new Mock<ISystemUserIdentityResolver>();
            identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid user, CancellationToken _) =>
                {
                    ExternalAsked.Add(user);
                    return External.Contains(user);
                });

            var access = new RecordingAccess(this);
            var scopes = new ServiceCollection().AddScoped<NotificationRecipientAccess>(_ => access).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
            return new NotifyHandler(
                dataverse.Object,
                AssignedAccessTestDoubles.Representation(links, contacts.Object),
                identities.Object,
                scopes,
                new OutboxService(dataverse.Object, NullLogger<OutboxService>.Instance),
                new RecordingDelivery(this),
                new ListLogger(Logs),
                new GateSettings { NoticeGroups = Groups },
                new ConfigurationBuilder().AddInMemoryCollection(Configuration).Build());
        }

        private sealed class RecordingAccess(World world) : NotificationRecipientAccess(null!, null!, null!, null!, null!, null!, null!, NullLogger<NotificationRecipientAccess>.Instance)
        {
            public override Task<NotificationRecipientDecision> CheckAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct)
            {
                world.AccessAsked.Add((recipientId, recordTable!, recordId));
                return Task.FromResult(world.Access.GetValueOrDefault(recipientId, NotificationRecipientDecision.Allowed));
            }
        }

        private sealed class RecordingDelivery(World world) : SignalRDeliveryService(null, NullLogger<SignalRDeliveryService>.Instance)
        {
            public override Task PingUserAsync(Guid outboxRowId, Guid recipientSystemUserId, NotificationKind kind, CancellationToken ct = default)
            {
                kind.Should().Be(NotificationKind.RulesNotice);
                world.Pings.Add((outboxRowId, recipientSystemUserId));
                return Task.CompletedTask;
            }
        }
    }

    /// <summary><c>notification.recipient_skipped</c> counts on this async flow only (the NotifyHandlerTests pattern).</summary>
    private sealed class SkippedMetrics : IDisposable
    {
        private static readonly AsyncLocal<Guid> Scope = new();
        private readonly Guid _scope = Guid.NewGuid();
        private readonly System.Diagnostics.Metrics.MeterListener _listener = new();

        public List<(string? Producer, string? Reason)> Skipped { get; } = [];

        public SkippedMetrics()
        {
            Scope.Value = _scope;
            _listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == NotificationOwnerTelemetry.MeterName && instrument.Name == NotificationOwnerTelemetry.RecipientSkippedInstrument)
                    l.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                if (Scope.Value != _scope)
                    return;
                string? producer = null, reason = null;
                foreach (var tag in tags)
                {
                    if (tag.Key == "producer") producer = tag.Value as string;
                    if (tag.Key == "reason") reason = tag.Value as string;
                }

                lock (Skipped) Skipped.Add((producer, reason));
            });
            _listener.Start();
        }

        public void Dispose() => _listener.Dispose();
    }

    private sealed class ListLogger(List<string> lines) : ILogger<NotifyHandler>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add(formatter(state, exception));
    }
}
