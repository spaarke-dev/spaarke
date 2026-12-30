using System.Runtime.CompilerServices;
using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Rules;

/// <summary>
/// The notice group seam (spaarke-rules-engine-r1 task 407c; ADR-047, ADR-038): an outcome plan whose Notify intent names a TEAM role code
/// the settings map to a notice group goes through the REAL rules module wiring (<c>AddRulesModule</c>), the real <see cref="PlanExecutor"/>
/// and its closed registry, the real <see cref="NotifyHandler"/>, <see cref="NoticeGroups"/>, <see cref="NotifyRecipients"/>,
/// <see cref="ContactUserRepresentation"/> and <see cref="OutboxService"/>. Doubled at the boundary only: Dataverse (role records, the team,
/// its roles and members, the outbox with its duplicate-key rule), the claim store, the access decision, the identity resolver, the SignalR
/// transport, and the per-run settings snapshot (<see cref="GateSettings"/>, which the loader builds from the stored body; the loader's
/// reading of <c>noticeGroups</c> is unit-tested in <c>DocketingRunSettingsLoaderTests</c>). Each test asserts the stored rows.
/// </summary>
public sealed class NoticeGroupSeamTests
{
    private static readonly Guid Action = Guid.Parse("4070c000-0000-4000-8000-0000000051a1");
    private static readonly Guid Right = Guid.Parse("4070c000-0000-4000-8000-0000000051b1");
    private static readonly Guid Matter = Guid.Parse("4070c000-0000-4000-8000-0000000051d1");
    private static readonly Guid Team = Guid.Parse("4070c000-0000-4000-8000-0000000051b2");
    private static readonly Guid Run = Guid.Parse("4070c000-0000-4000-8000-0000000051f1");
    private static readonly Guid AttorneyContact = Guid.Parse("4070c000-0000-4000-8000-0000000051c1");
    private static readonly Guid ParalegalContact = Guid.Parse("4070c000-0000-4000-8000-0000000051c2");
    private static readonly Guid Attorney = Guid.Parse("4070c000-0000-4000-8000-0000000051e1");
    private static readonly Guid Paralegal = Guid.Parse("4070c000-0000-4000-8000-0000000051e2");
    private static readonly Guid Member = Guid.Parse("4070c000-0000-4000-8000-0000000051e3");
    private static readonly PlanRuleReference Rule = new() { RuleKey = "US-PAT-ANNUITY-NOTICE", Version = 2, ContentHash = "sha256:" + new string('e', 64) };

    [Fact(DisplayName = "407c seam: a group intent delivers one row per member under (intent, member); a member the person intent of the same rule notifies gets one notice, not two")]
    public async Task AGroupIntent_DeliversEachMemberOnce_DedupedAgainstThePersonIntent()
    {
        using var world = new World();
        world.Members.AddRange([Attorney, Member]);
        var attorney = Notify("attorney", "assignedAttorney1");
        var group = Notify("annuity", "ANNUITY_TEAM");

        var result = await world.Executor().ExecuteAsync(Request(false, attorney, group), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Select(i => (i.State, i.Code)).Should().Equal(("Applied", (string?)null), ("Applied", (string?)null));
        world.Outbox.Select(r => (r.Id, r.GetAttributeValue<EntityReference>("ownerid").Id)).Should().Equal(
            (NotifyHandler.OutboxRowIdFor(attorney.IntentId, Attorney), Attorney),
            (NotifyHandler.OutboxRowIdFor(group.IntentId, Member), Member));
        world.Outbox.Should().OnlyContain(r => r.GetAttributeValue<string>("sprk_kind") == "rules-notice"
            && r.GetAttributeValue<string>("sprk_regardingrecordid") == Matter.ToString("D"));
        world.Pings.Should().OnlyContain(p => p.RowWasWritten).And.HaveCount(2);
    }

    [Fact(DisplayName = "407c seam (owner decision 4): a group over the cap falls back to Assigned Paralegal 1 under the group intent's row id, never truncated; the plan goes on")]
    public async Task AGroupOverTheCap_FallsBack_ThePlanGoesOn()
    {
        using var world = new World();
        for (var i = 0; i < NoticeGroups.DefaultMaxMembers + 1; i++)
            world.Members.Add(Guid.Parse($"4070c000-0000-4000-8001-{i + 1:D12}"));
        var group = Notify("annuity", "ANNUITY_TEAM");

        var result = await world.Executor().ExecuteAsync(Request(false, group, Notify("attorney", "assignedAttorney1")), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Select(i => i.State).Should().Equal("Applied", "Applied");
        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().BeEquivalentTo([Paralegal, Attorney], "the fallback and the person, no member");
        world.Outbox.Should().Contain(r => r.Id == NotifyHandler.OutboxRowIdFor(group.IntentId, Paralegal));
    }

    [Fact(DisplayName = "407c seam: a missing group falls back to Assigned Paralegal 1 under the group intent's row id")]
    public async Task AMissingGroup_FallsBackToTheParalegal()
    {
        using var world = new World { TeamExists = false };
        var group = Notify("annuity", "ANNUITY_TEAM");

        var result = await world.Executor().ExecuteAsync(Request(false, group), CancellationToken.None);

        result.Intents!.Single().State.Should().Be("Applied");
        world.Outbox.Select(r => (r.Id, r.GetAttributeValue<EntityReference>("ownerid").Id)).Should().Equal((NotifyHandler.OutboxRowIdFor(group.IntentId, Paralegal), Paralegal));
    }

    [Fact(DisplayName = "407c seam: a uac-r2 security team named as a notice group is never used: its members get nothing, the notice falls back")]
    public async Task ASecurityTeam_IsNeverUsed()
    {
        using var world = new World { TeamName = "Secure Record Owners", TeamType = 0 };
        world.Members.Add(Member);

        await world.Executor().ExecuteAsync(Request(false, Notify("annuity", "ANNUITY_TEAM")), CancellationToken.None);

        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(Paralegal);
        world.MembersRead.Should().Be(0, "an ineligible team's members are never read");
    }

    [Fact(DisplayName = "407c uac-r2 F1 seam: a team a record is shared with is never used (its members would get access through it): no member is read, the notice falls back")]
    public async Task ASharedTeam_IsNeverUsed()
    {
        using var world = new World { LiveShare = true };
        world.Members.Add(Member);
        var group = Notify("annuity", "ANNUITY_TEAM");

        var result = await world.Executor().ExecuteAsync(Request(false, group), CancellationToken.None);

        result.Intents!.Single().State.Should().Be("Applied");
        world.Outbox.Select(r => (r.Id, r.GetAttributeValue<EntityReference>("ownerid").Id)).Should().Equal((NotifyHandler.OutboxRowIdFor(group.IntentId, Paralegal), Paralegal));
        world.MembersRead.Should().Be(0, "a team with a live share is ineligible before its members are read");
        world.ShareReads.Should().Be(1);
    }

    [Fact(DisplayName = "407c seam: an unreadable group fails the run for a retry; the retry delivers each member once")]
    public async Task AnUnreadableGroup_IsRetried_ThenDelivered()
    {
        using var world = new World { MembersFail = true };
        world.Members.AddRange([Member, Attorney]);
        var group = Notify("annuity", "ANNUITY_TEAM");

        var first = await world.Executor().ExecuteAsync(Request(false, group), CancellationToken.None);
        first.State.Should().Be(PlanExecutionState.Failed);
        world.Outbox.Should().BeEmpty();

        world.MembersFail = false;
        var second = await world.Executor().ExecuteAsync(Request(false, group), CancellationToken.None);

        second.State.Should().Be(PlanExecutionState.Executed);
        world.Outbox.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Should().BeEquivalentTo([Member, Attorney]);
        world.Pings.Should().HaveCount(2);
    }

    // ── The plan ──────────────────────────────────────────────────────────────────────────────────────────────────

    private static NotifyIntent Notify(string member, string role) => new()
    {
        IntentId = IntentId.Compute(Action.ToString("D"), Rule, IntentKind.Notify, member),
        MemberKey = member,
        Gate = ContentGate.Auto,
        Trace = new DerivationTrace { Rule = Rule, EffectiveDate = new LocalDate(2026, 12, 1), Steps = [], Facts = [], Authorities = [] },
        Template = "NOTICE_ANNUITY",
        RecipientRole = role,
        Channel = RuleNotifyChannel.InApp,
    };

    private static PlanExecutionRequest Request(bool finalDelivery, params PlanIntent[] intents) =>
        new(Run, Action, Right, null, "2027.Q1-full-draft", "settings-1", "corr-407c-seam", new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = Action.ToString("D"), ActionTypeCode = "US.PAT.MAINT.DUE" },
            AsOf = new LocalDate(2026, 12, 1),
            Release = "2027.Q1-full-draft",
            EngineVersion = "engine-1",
            CalendarVersions = [],
            Intents = intents,
            Diagnostics = [],
        }, finalDelivery);

    // ── The world: the production module wiring, doubled at the boundaries only ───────────────────────────────────

    private sealed class World : IDisposable
    {
        private readonly ServiceProvider _provider;
        private IServiceScope? _scope;

        public List<Entity> Outbox { get; } = [];
        public List<(Guid Row, Guid User, bool RowWasWritten)> Pings { get; } = [];
        public ClaimStore Claims { get; } = new();
        public List<Guid> Members { get; } = [];
        public bool TeamExists { get; init; } = true;
        public string TeamName { get; init; } = "Annuity Notices";
        public int TeamType { get; init; } = NoticeGroups.AccessTeamType;
        public bool MembersFail { get; set; }
        public bool LiveShare { get; init; }
        public int ShareReads { get; private set; }
        public int MembersRead { get; private set; }

        public World()
        {
            var dataverse = new Mock<IGenericEntityService>();
            dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] columns, CancellationToken _) =>
                {
                    var row = new Entity(table, id);
                    if (table == "sprk_event")
                        row["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter);
                    if (id == Action)
                        row["sprk_regardingipright"] = new EntityReference("sprk_ipright", Right); // The run's Action is about the run's right (task 405ag).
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
                    switch (q.EntityName)
                    {
                        case "team":
                            return new EntityCollection(TeamExists
                                ? [new Entity("team", Team) { ["name"] = TeamName, ["teamtype"] = new OptionSetValue(TeamType), ["isdefault"] = false, ["systemmanaged"] = false }]
                                : []);
                        case "teamroles":
                            return new EntityCollection();
                        case "principalobjectaccess":
                            ShareReads++;
                            return new EntityCollection(LiveShare ? [new Entity("principalobjectaccess", Guid.NewGuid())] : []);
                        case "systemuser":
                            MembersRead++;
                            if (MembersFail)
                                throw new TimeoutException("Simulated member read fault");
                            return new EntityCollection(Members.Take(q.TopCount ?? int.MaxValue)
                                .Select(m => new Entity("systemuser", m) { ["isdisabled"] = false, ["accessmode"] = new OptionSetValue(0) }).ToList());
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
                    if (Outbox.Any(o => o.Id == e.Id))
                        throw new InvalidOperationException("Dataverse create failed", new FaultException<OrganizationServiceFault>(
                            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040237) }, new FaultReason("Cannot insert duplicate key")));
                    Outbox.Add(e);
                    return e.Id;
                });

            var links = new AssignedAccessTestDoubles.FakeAssignedAccessStore();
            links.UsersByLink[AttorneyContact] = [new AssignedLinkCandidate(Attorney, AttorneyContact, null, false, 0, null, false)];
            links.UsersByLink[ParalegalContact] = [new AssignedLinkCandidate(Paralegal, ParalegalContact, null, false, 0, null, false)];
            var identities = new Mock<ISystemUserIdentityResolver>();
            identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

            var services = new ServiceCollection().AddLogging();
            services.AddSingleton(dataverse.Object);
            services.AddSingleton<IEngineEventCreator>(Claims);
            // The run recorder's create door resolves the owner (AddDataverseMetadataServices in the host).
            services.AddSingleton<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>(new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble());
            services.AddSingleton(identities.Object);
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddSingleton(sp => new OutboxService(sp.GetRequiredService<IGenericEntityService>(), NullLogger<OutboxService>.Instance));
            services.AddSingleton<SignalRDeliveryService>(new RecordingDelivery(this));
            services.AddScoped<NotificationRecipientAccess>(_ => new AllowingAccess());
            services.AddScoped(_ => AssignedAccessTestDoubles.Representation(links));
            // Task 407b: the EmailDraft handler takes the one server create (OfficeModule in the host); no plan here has an EmailDraft intent.
            services.AddScoped(_ => (RecordCreationService)RuntimeHelpers.GetUninitializedObject(typeof(RecordCreationService)));
            // Task 405a: the RaiseRenewal handler takes IP's W3 writer (IpModule in the host); no plan here has a RaiseRenewal intent.
            services.AddScoped(_ => (Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter)RuntimeHelpers.GetUninitializedObject(
                typeof(Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter)));
            // Task 405d: the executor's renewal guard takes IP's reader of a right's reinstatement (IpModule in the host); no plan here asks it.
            services.AddScoped(_ => (Sprk.Bff.Api.Services.Ip.IpReinstatementReader)RuntimeHelpers.GetUninitializedObject(
                typeof(Sprk.Bff.Api.Services.Ip.IpReinstatementReader)));
            // Task 405ad: the RaiseRenewal handler also asks IP's reader of mistaken closes (IpModule in the host); no plan here has such an intent.
            services.AddScoped(_ => (Sprk.Bff.Api.Services.Ip.IpClosedByMistakeReader)RuntimeHelpers.GetUninitializedObject(
                typeof(Sprk.Bff.Api.Services.Ip.IpClosedByMistakeReader)));
            // Tasks 405b and 405n: that handler also records a completion Action, and the executor's renewal guard takes the scheduling lease
            // (SchedulingModule in the host); no plan here uses either.
            services.AddScoped(_ => (Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events.CompletionActionEnqueuer)RuntimeHelpers.GetUninitializedObject(
                typeof(Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events.CompletionActionEnqueuer)));
            services.AddSingleton<Spaarke.Scheduling.IScheduledJobLease>(new Spaarke.Scheduling.ProcessLocalScheduledJobLease());
            services.AddRulesModule();

            // The per-run settings snapshot: the loader builds it from the stored body; here the body's noticeGroups section is given directly.
            services.AddScoped(_ => new GateSettings
            {
                NoticeGroups = new NoticeGroupSettings { TeamByRole = new Dictionary<string, Guid>(StringComparer.Ordinal) { ["ANNUITY_TEAM"] = Team } },
            });
            _provider = services.BuildServiceProvider();
        }

        public IPlanExecutor Executor() => (_scope ??= _provider.CreateScope()).ServiceProvider.GetRequiredService<IPlanExecutor>();

        public void Dispose()
        {
            _scope?.Dispose();
            _provider.Dispose();
        }

        private sealed class AllowingAccess() : NotificationRecipientAccess(null!, null!, null!, null!, null!, null!, null!, NullLogger<NotificationRecipientAccess>.Instance)
        {
            public override Task<NotificationRecipientDecision> CheckAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct) =>
                Task.FromResult(NotificationRecipientDecision.Allowed);
        }

        private sealed class RecordingDelivery(World world) : SignalRDeliveryService(null, NullLogger<SignalRDeliveryService>.Instance)
        {
            public override Task PingUserAsync(Guid outboxRowId, Guid recipientSystemUserId, NotificationKind kind, CancellationToken ct = default)
            {
                kind.Should().Be(NotificationKind.RulesNotice);
                world.Pings.Add((outboxRowId, recipientSystemUserId, world.Outbox.Any(o => o.Id == outboxRowId)));
                return Task.CompletedTask;
            }
        }
    }

    /// <summary>The <c>sprk_event_intentkey</c> alternate key in memory (the NotifyOutcomeSeamTests claim store).</summary>
    private sealed class ClaimStore : IEngineEventCreator
    {
        private readonly Dictionary<string, (Guid Id, Guid Run)> _rows = new(StringComparer.Ordinal);

        public int Released { get; private set; }

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            if (_rows.TryGetValue(create.IntentKey, out var held))
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, held.Id));
            var id = Guid.NewGuid();
            _rows[create.IntentKey] = (id, route.RunId);
            return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            Task.FromResult(_rows.TryGetValue(intentKey, out var row) ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) { Verified = true, Resumable = true } : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct)
        {
            var removed = _rows.Remove(intentKey);
            if (removed)
                Released++;
            return Task.FromResult(removed);
        }
    }
}
