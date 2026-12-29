using System.Runtime.CompilerServices;
using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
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
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Rules;

/// <summary>
/// The Notify outcome seam (spaarke-rules-engine-r1 task 407a; ADR-047: a spine change is gated on a <c>tests/integration/seam/**</c> slice,
/// ADR-038): an outcome plan with Notify intents goes through the REAL rules module wiring (<c>AddRulesModule</c>), the real
/// <see cref="PlanExecutor"/> and its closed handler registry, the real <see cref="NotifyHandler"/> and <see cref="NotifyRecipients"/>, the real
/// role-record read of task 421, the real <see cref="ContactUserRepresentation"/> and the real <see cref="OutboxService"/> (real envelope,
/// real kind wire value, real deterministic row id). Doubled, and only these: the Dataverse boundary (<see cref="IGenericEntityService"/>:
/// the role records and the outbox table with its duplicate-key rule), the claim store (<see cref="IEngineEventCreator"/>: the
/// <c>sprk_event_intentkey</c> alternate key), the recipient access decision, the identity resolver and the SignalR transport.
/// </summary>
/// <remarks>
/// Each test asserts the stored outbox rows and the pings, never a return value alone: a status or a state name never establishes that a
/// notice was written. A green handler unit test is not a substitute (ADR-038: the executor's claim, resume and release rules decide when the
/// handler runs again).
/// </remarks>
public sealed class NotifyOutcomeSeamTests
{
    private static readonly Guid Action = Guid.Parse("40700000-0000-4000-8000-0000000051a1");
    private static readonly Guid Right = Guid.Parse("40700000-0000-4000-8000-0000000051b1");
    private static readonly Guid Matter = Guid.Parse("40700000-0000-4000-8000-0000000051d1");
    private static readonly Guid Run = Guid.Parse("40700000-0000-4000-8000-0000000051f1");
    private static readonly Guid OtherRun = Guid.Parse("40700000-0000-4000-8000-0000000051f2");
    private static readonly Guid AttorneyContact = Guid.Parse("40700000-0000-4000-8000-0000000051c1");
    private static readonly Guid ParalegalContact = Guid.Parse("40700000-0000-4000-8000-0000000051c2");
    private static readonly Guid Attorney = Guid.Parse("40700000-0000-4000-8000-0000000051e1");
    private static readonly Guid Paralegal = Guid.Parse("40700000-0000-4000-8000-0000000051e2");
    private static readonly PlanRuleReference Rule = new() { RuleKey = "US-PAT-OA-NOTICE", Version = 3, ContentHash = "sha256:" + new string('c', 64) };

    [Fact(DisplayName = "407a seam: a plan's Notify intents write one rules-notice row per resolved recipient, under the deterministic id, each before its ping")]
    public async Task ANotifyPlan_WritesOneRowPerResolvedRecipient_ThenPingsEach()
    {
        using var world = new World();
        var attorney = Notify("attorney", "assignedAttorney1");
        var paralegal = Notify("paralegal", "assignedParalegal1");

        var result = await world.Executor().ExecuteAsync(Request(Run, attorney, paralegal), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Select(i => (i.Kind, i.State, i.Code)).Should().Equal(
            (nameof(IntentKind.Notify), "Applied", (string?)null),
            (nameof(IntentKind.Notify), "Applied", (string?)null));

        world.Outbox.Should().HaveCount(2, "one row per recipient, never one per plan");
        var attorneyRow = world.Outbox.Single(r => r.GetAttributeValue<EntityReference>("ownerid").Id == Attorney);
        var paralegalRow = world.Outbox.Single(r => r.GetAttributeValue<EntityReference>("ownerid").Id == Paralegal);
        attorneyRow.Id.Should().Be(NotifyHandler.OutboxRowIdFor(attorney.IntentId, Attorney));
        paralegalRow.Id.Should().Be(NotifyHandler.OutboxRowIdFor(paralegal.IntentId, Paralegal));
        attorneyRow.Id.Should().NotBe(paralegalRow.Id);
        foreach (var row in world.Outbox)
        {
            row.GetAttributeValue<string>("sprk_kind").Should().Be("rules-notice");
            row.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(Matter.ToString("D"));
            row.GetAttributeValue<string>("sprk_regardingrecordtype").Should().Be("sprk_matter");
        }

        world.Pings.Should().Equal(
            new[] { (attorneyRow.Id, Attorney, true), (paralegalRow.Id, Paralegal, true) },
            "each ping names its own row and comes after that row was written (ADR-047: write before ping)");
        world.Claims.Rows.Keys.Should().BeEquivalentTo(new[] { attorney.IntentId, paralegal.IntentId });
    }

    [Fact(DisplayName = "407a seam: a re-delivery of the same run writes no second row and no second ping; the delivered rows are found first, so no create is attempted")]
    public async Task AReDeliveryOfTheSameRun_WritesNoSecondRow_AndNoSecondPing()
    {
        using var world = new World();
        var request = Request(Run, Notify("attorney", "assignedAttorney1"), Notify("paralegal", "assignedParalegal1"));
        var executor = world.Executor();

        (await executor.ExecuteAsync(request, CancellationToken.None)).State.Should().Be(PlanExecutionState.Executed);
        var rowIds = world.Outbox.Select(r => r.Id).ToList();
        world.CreateAttempts.Should().Be(2);

        var again = await executor.ExecuteAsync(request, CancellationToken.None);

        again.State.Should().Be(PlanExecutionState.Executed);
        again.Intents!.Select(i => i.State).Should().OnlyContain(s => s == "Applied");
        world.CreateAttempts.Should().Be(2, "the delivered rows were found by id, so the second delivery created nothing");
        world.Outbox.Select(r => r.Id).Should().Equal(rowIds, "no second row");
        world.Pings.Should().HaveCount(2, "no second ping for a notice already delivered");
    }

    [Fact(DisplayName = "407a seam: a re-delivery the lookup cannot see (a race) still writes no second row and no second ping; the duplicate create is read as delivered")]
    public async Task AReDeliveryTheLookupMissed_StillWritesNoSecondRow_AndNoSecondPing()
    {
        using var world = new World { LookupSeesNothing = true };
        var request = Request(Run, Notify("attorney", "assignedAttorney1"), Notify("paralegal", "assignedParalegal1"));
        var executor = world.Executor();

        (await executor.ExecuteAsync(request, CancellationToken.None)).State.Should().Be(PlanExecutionState.Executed);
        var rowIds = world.Outbox.Select(r => r.Id).ToList();
        world.CreateAttempts.Should().Be(2);

        // The same run delivered again (a retry after a stop): the claims are this run's, so the executor calls the handler again.
        var again = await executor.ExecuteAsync(request, CancellationToken.None);

        again.State.Should().Be(PlanExecutionState.Executed);
        again.Intents!.Select(i => i.State).Should().OnlyContain(s => s == "Applied", "a duplicate row is the notice already delivered");
        world.CreateAttempts.Should().Be(4, "the second delivery really tried to create each row again, and the store refused the duplicate key");
        world.Outbox.Select(r => r.Id).Should().Equal(rowIds, "no second row");
        world.Pings.Should().HaveCount(2, "no second ping for a notice already delivered");
    }

    [Fact(DisplayName = "407a seam (uac-r2 pass 1, must fire): on the retry a delivered recipient is skipped before any recheck: even with its external and access checks set to throw or refuse it stays applied, uncounted and unpinged, while the faulted recipient is delivered")]
    public async Task ADeliveredRecipient_IsNotRejudgedOnTheRetry_WhileTheFaultedOneIsDelivered()
    {
        using var metrics = new SkippedMetrics();
        using var world = new World();
        var attorney = Notify("attorney", "assignedAttorney1");
        var paralegal = Notify("paralegal", "assignedParalegal1");
        var request = Request(Run, attorney, paralegal);
        var executor = world.Executor();
        world.CreateFaultFor.Add(Paralegal);

        (await executor.ExecuteAsync(request, CancellationToken.None)).State.Should().Be(PlanExecutionState.Failed);
        world.Pings.Should().ContainSingle().Which.Item2.Should().Be(Attorney);

        // Between the deliveries recipient 1 would now fail both rechecks (external read throws, access refused); recipient 2 is fine.
        world.CreateFaultFor.Clear();
        world.ExternalThrowsFor.Add(Attorney);
        world.Access[Attorney] = NotificationRecipientDecision.Refused;
        world.AccessAsked.Clear();
        world.ExternalAsked.Clear();

        var retry = await executor.ExecuteAsync(request, CancellationToken.None);

        retry.State.Should().Be(PlanExecutionState.Executed);
        retry.Intents!.Select(i => (i.State, i.Code)).Should().Equal(("Applied", (string?)null), ("Applied", (string?)null));
        world.Outbox.Should().HaveCount(2);
        world.Outbox.Count(r => r.GetAttributeValue<EntityReference>("ownerid").Id == Attorney).Should().Be(1);
        world.Pings.Select(p => p.User).Should().BeEquivalentTo(new[] { Attorney, Paralegal }, "recipient 1 is not pinged again; recipient 2 is pinged once");
        world.ExternalAsked.Should().Equal(new[] { Paralegal }, "recipient 1's external check did not run on the retry");
        world.AccessAsked.Should().Equal(new[] { Paralegal }, "recipient 1's access check did not run on the retry");
        metrics.Skipped.Should().BeEmpty("a delivered notice is never counted as a drop");
    }

    [Fact(DisplayName = "407a seam (uac-r2 pass 1, must not fire): a delivered-row lookup that faults never skips: the full path runs and the recheck's refusal is honoured")]
    public async Task ALookupThatFaults_NeverSkips_TheRecheckRuns()
    {
        using var world = new World { LookupFaults = true };
        world.Access[Attorney] = NotificationRecipientDecision.Refused;

        var result = await world.Executor().ExecuteAsync(Request(Run, Notify("attorney", "assignedAttorney1")), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Code.Should().Be(NotifyHandler.Codes.AccessRefused);
        world.AccessAsked.Should().Equal(new[] { Attorney });
        world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "407a seam: a delivery of another run finds the claims held and writes, reads and pings nothing")]
    public async Task ADeliveryOfAnotherRun_TouchesNothing()
    {
        using var world = new World();
        var intents = new[] { Notify("attorney", "assignedAttorney1"), Notify("paralegal", "assignedParalegal1") };
        var executor = world.Executor();
        await executor.ExecuteAsync(Request(Run, intents), CancellationToken.None);
        var reads = world.Reads.Count;

        var other = await executor.ExecuteAsync(Request(OtherRun, intents), CancellationToken.None);

        other.Intents!.Select(i => i.State).Should().OnlyContain(s => s == "AlreadyApplied");
        world.CreateAttempts.Should().Be(2);
        world.Outbox.Should().HaveCount(2);
        world.Pings.Should().HaveCount(2);
        world.Reads.Skip(reads).Should().Equal(["sprk_event", "sprk_event"],
            "the handler is not called for a claim another run holds: the Action alone is read, once before each claim (task 405ag)");
    }

    [Fact(DisplayName = "405ag seam (must fire): the run's Action is about another right just before a notice is claimed: no claim, no row and no ping, and the run fails with that code")]
    public async Task AnActionOfAnotherRight_GetsNoNotice()
    {
        using var world = new World { ActionRight = Guid.Parse("40700000-0000-4000-8000-0000000051b2") };

        var result = await world.Executor().ExecuteAsync(Request(Run, Notify("attorney", "assignedAttorney1")), CancellationToken.None);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, "rules.evaluate.right_mismatch"));
        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == "Failed" && i.Code == "rules.evaluate.right_mismatch");
        world.CreateAttempts.Should().Be(0);
        world.Outbox.Should().BeEmpty();
        world.Pings.Should().BeEmpty();
    }

    [Theory(DisplayName = "407a seam: a refused role is recorded with its code on the intent; no row, no ping, its claim released; the plan goes on")]
    [InlineData("LEGAL_TEAM", NotifyHandler.Codes.RoleNotInMap)] // outside the closed notice team list (a closed team code falls back: task 407c)
    [InlineData("assignedToExternal", NotifyHandler.Codes.ExternalRole)]
    public async Task ARefusedRole_IsCoded_WritesNothing_AndThePlanGoesOn(string role, string code)
    {
        using var world = new World();
        var refused = Notify("refused", role);
        var attorney = Notify("attorney", "assignedAttorney1");

        var result = await world.Executor().ExecuteAsync(Request(Run, refused, attorney), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed, "a refusal is permanent and recorded; it never stops the plan");
        result.Intents!.Select(i => (i.State, i.Code)).Should().Equal(("Refused", (string?)code), ("Applied", (string?)null));

        world.Outbox.Should().ContainSingle("only the attorney's notice was written").Which.Id
            .Should().Be(NotifyHandler.OutboxRowIdFor(attorney.IntentId, Attorney));
        world.CreateAttempts.Should().Be(1, "the refused intent never reached the outbox");
        world.Pings.Should().ContainSingle().Which.Item2.Should().Be(Attorney);
        world.Claims.Rows.Keys.Should().BeEquivalentTo(new[] { attorney.IntentId }, "the refused intent's claim was released, so no row stands without its effect");
        world.Claims.Released.Should().Be(1);
    }

    [Fact(DisplayName = "407a seam, negative access (ADR-047): a recipient refused access to the record gets no row and no ping, for good; the other recipient still does")]
    public async Task ARecipientWhoCannotReadTheRecord_GetsNoNotice_ThroughTheExecutor()
    {
        const NotificationRecipientDecision decision = NotificationRecipientDecision.Refused;
        const string code = NotifyHandler.Codes.AccessRefused;
        using var world = new World();
        world.Access[Paralegal] = decision;
        var attorney = Notify("attorney", "assignedAttorney1");
        var paralegal = Notify("paralegal", "assignedParalegal1");

        var result = await world.Executor().ExecuteAsync(Request(Run, attorney, paralegal), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Select(i => (i.State, i.Code)).Should().Equal(("Applied", (string?)null), ("Refused", (string?)code));
        world.Outbox.Should().ContainSingle().Which.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(Attorney);
        world.Pings.Should().ContainSingle().Which.Item2.Should().Be(Attorney);
        world.Claims.Rows.Keys.Should().BeEquivalentTo(new[] { attorney.IntentId }, "the refused notice's claim was released");
    }

    // ── uac-r2 rulings 2026-12-13: a transient fault fails the run for a retry; the retry re-attempts only the undelivered recipient ──

    [Fact(DisplayName = "407a seam (uac-r2 2026-12-13): a fault after recipient 1 was written fails the run; the retry gives recipient 1 exactly one row and one ping, and delivers recipient 2")]
    public async Task AFaultAfterTheFirstRecipient_IsRetried_WithoutNotifyingTheFirstTwice()
    {
        using var world = new World();
        var attorney = Notify("attorney", "assignedAttorney1");
        var paralegal = Notify("paralegal", "assignedParalegal1");
        var request = Request(Run, attorney, paralegal);
        var executor = world.Executor();
        world.CreateFaultFor.Add(Paralegal);

        var first = await executor.ExecuteAsync(request, CancellationToken.None);

        first.State.Should().Be(PlanExecutionState.Failed, "a transient fault is a handler fault: the job retries the run");
        first.Intents!.Select(i => (i.State, i.Code)).Should().Equal(("Applied", (string?)null), ("Failed", (string?)ExecutorCodes.HandlerFault));
        world.Outbox.Should().ContainSingle().Which.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(Attorney);
        world.Pings.Should().ContainSingle().Which.Item2.Should().Be(Attorney);
        world.Claims.Rows.Keys.Should().BeEquivalentTo(new[] { attorney.IntentId }, "the faulted intent's claim was released, so the retry claims it again");

        world.CreateFaultFor.Clear();
        var retry = await executor.ExecuteAsync(request, CancellationToken.None);

        retry.State.Should().Be(PlanExecutionState.Executed);
        retry.Intents!.Select(i => i.State).Should().OnlyContain(s => s == "Applied");
        world.Outbox.Should().HaveCount(2);
        world.Outbox.Count(r => r.GetAttributeValue<EntityReference>("ownerid").Id == Attorney).Should().Be(1, "recipient 1 has exactly one row");
        world.Pings.Count(p => p.User == Attorney).Should().Be(1, "recipient 1 was pinged exactly once: the retry found the row (a duplicate) and did not ping again");
        world.Pings.Count(p => p.User == Paralegal).Should().Be(1);
        world.CreateAttempts.Should().Be(3, "attorney, paralegal (fault), then paralegal again: the attorney's delivered row is found by id, so it is not created again");
    }

    [Fact(DisplayName = "407a seam (uac-r2 2026-12-13): an access check that cannot be made fails the run for a retry; the retry delivers once the check answers")]
    public async Task AnUnverifiedAccessCheck_FailsTheRun_ThenTheRetryDelivers()
    {
        using var world = new World();
        world.Access[Paralegal] = NotificationRecipientDecision.Unverified;
        var attorney = Notify("attorney", "assignedAttorney1");
        var paralegal = Notify("paralegal", "assignedParalegal1");
        var request = Request(Run, attorney, paralegal);
        var executor = world.Executor();

        var first = await executor.ExecuteAsync(request, CancellationToken.None);

        first.State.Should().Be(PlanExecutionState.Failed);
        first.Intents!.Select(i => i.State).Should().Equal("Applied", "Failed");
        world.Outbox.Should().ContainSingle();

        world.Access.Remove(Paralegal);
        (await executor.ExecuteAsync(request, CancellationToken.None)).State.Should().Be(PlanExecutionState.Executed);

        world.Outbox.Should().HaveCount(2);
        world.Pings.Select(p => p.User).Should().BeEquivalentTo(new[] { Attorney, Paralegal }, "one ping per recipient across both deliveries");
    }

    [Fact(DisplayName = "407a seam (uac-r2 2026-12-13): a read that fails fails the run for a retry; the retry delivers once the read answers")]
    public async Task AReadThatFails_FailsTheRun_ThenTheRetryDelivers()
    {
        using var world = new World { FailMatterRead = true };
        var attorney = Notify("attorney", "assignedAttorney1");
        var request = Request(Run, attorney);
        var executor = world.Executor();

        var first = await executor.ExecuteAsync(request, CancellationToken.None);

        first.State.Should().Be(PlanExecutionState.Failed);
        first.Intents!.Single().Code.Should().Be(ExecutorCodes.HandlerFault);
        world.Outbox.Should().BeEmpty();
        world.Pings.Should().BeEmpty();

        world.FailMatterRead = false;
        (await executor.ExecuteAsync(request, CancellationToken.None)).State.Should().Be(PlanExecutionState.Executed);

        world.Outbox.Should().ContainSingle();
        world.Pings.Should().ContainSingle();
    }

    [Theory(DisplayName = "407a seam (uac-r2 2026-12-13): on the FINAL delivery the same faults end as coded drops: the run completes, the recipient is dropped with its code, the plan goes on")]
    [InlineData("outbox")]
    [InlineData("access")]
    [InlineData("read")]
    public async Task OnTheFinalDelivery_ATransientFault_IsADroppedCodedRecipient_AndThePlanGoesOn(string fault)
    {
        using var world = new World();
        var attorney = Notify("attorney", "assignedAttorney1");
        var paralegal = Notify("paralegal", "assignedParalegal1");
        var code = fault switch
        {
            "outbox" => NotifyHandler.Codes.OutboxWriteFailed,
            "access" => NotifyHandler.Codes.AccessUnverified,
            _ => NotifyHandler.Codes.RecipientUnreadable,
        };
        switch (fault)
        {
            case "outbox": world.CreateFaultFor.Add(Attorney); break;
            case "access": world.Access[Attorney] = NotificationRecipientDecision.Unverified; break;
            default: world.FailMatterRead = true; break;
        }

        var result = await world.Executor().ExecuteAsync(Request(Run, finalDelivery: true, attorney, paralegal), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed, "the retry budget is spent: the run completes with the recipient dropped");
        result.Intents!.Select(i => (i.State, i.Code)).Should().Equal(("Refused", (string?)code), ("Applied", (string?)null));
        world.Outbox.Should().ContainSingle().Which.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(Paralegal);
        world.Pings.Should().ContainSingle().Which.Item2.Should().Be(Paralegal);
        world.Claims.Rows.Keys.Should().BeEquivalentTo(new[] { paralegal.IntentId }, "the dropped intent's claim was released");
    }

    [Fact(DisplayName = "407a seam (uac-r2 2026-12-13, must not fire): a definite answer is never retried: a refused role and a refused access check end the intent for good on a non-final delivery")]
    public async Task ADefiniteAnswer_IsNotRetried()
    {
        using var world = new World();
        world.Access[Paralegal] = NotificationRecipientDecision.Refused;

        var result = await world.Executor().ExecuteAsync(
            Request(Run, Notify("team", "LEGAL_TEAM"), Notify("external", "assignedToExternal"), Notify("paralegal", "assignedParalegal1")), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Select(i => (i.State, i.Code)).Should().Equal(
            ("Refused", (string?)NotifyHandler.Codes.RoleNotInMap), ("Refused", (string?)NotifyHandler.Codes.ExternalRole), ("Refused", (string?)NotifyHandler.Codes.AccessRefused));
    }

    // ── The plan ──────────────────────────────────────────────────────────────────────────────────────────────────
    private static NotifyIntent Notify(string member, string role) => new()
    {
        IntentId = IntentId.Compute(Action.ToString("D"), Rule, IntentKind.Notify, member),
        MemberKey = member,
        Gate = ContentGate.Auto,
        Trace = new DerivationTrace { Rule = Rule, EffectiveDate = new LocalDate(2026, 12, 1), Steps = [], Facts = [], Authorities = [] },
        Template = "NOTICE_FINAL",
        RecipientRole = role,
        Channel = RuleNotifyChannel.InApp,
    };

    private static PlanExecutionRequest Request(Guid run, params PlanIntent[] intents) => Request(run, finalDelivery: false, intents);

    private static PlanExecutionRequest Request(Guid run, bool finalDelivery, params PlanIntent[] intents) =>
        new(run, Action, Right, null, "2027.Q1-full-draft", "settings-1", "corr-407a-seam", new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = Action.ToString("D"), ActionTypeCode = "US.PAT.OA.FINAL.MAILED" },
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

        public List<Entity> Outbox { get; } = [];
        public int CreateAttempts { get; private set; }

        /// <summary>The delivered-row lookup sees nothing (a race, or a seeded break): the duplicate-key catch must hold on its own.</summary>
        public bool LookupSeesNothing { get; init; }

        /// <summary>The delivered-row lookup faults: it must never skip.</summary>
        public bool LookupFaults { get; init; }

        /// <summary>Recipients whose external check throws (an identity read fault).</summary>
        public HashSet<Guid> ExternalThrowsFor { get; } = [];

        public List<Guid> ExternalAsked { get; } = [];
        public List<Guid> AccessAsked { get; } = [];
        public List<string> Reads { get; } = [];

        /// <summary>The right the run's Action is about: the run's, unless a test says another (task 405ag).</summary>
        public Guid ActionRight { get; init; } = Right;
        public List<(Guid Row, Guid User, bool RowWasWritten)> Pings { get; } = [];
        public ClaimStore Claims { get; } = new();

        /// <summary>Owners whose outbox create faults (a transient fault, not a duplicate-key answer).</summary>
        public HashSet<Guid> CreateFaultFor { get; } = [];

        /// <summary>The matter read that carries the attorney role faults (a transient read fault).</summary>
        public bool FailMatterRead { get; set; }

        /// <summary>The recipient access decision, per recipient (default Allowed): the negative-access case (ADR-047).</summary>
        public Dictionary<Guid, NotificationRecipientDecision> Access { get; } = [];

        public World()
        {
            var dataverse = new Mock<IGenericEntityService>();
            dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] columns, CancellationToken _) =>
                {
                    Reads.Add(table);
                    var row = new Entity(table, id);
                    if (table == "sprk_event")
                        row["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter);
                    if (id == Action)
                        row["sprk_regardingipright"] = new EntityReference("sprk_ipright", ActionRight);
                    if (table == "sprk_matter")
                    {
                        if (FailMatterRead && columns.Contains("sprk_assignedattorney1"))
                            throw new TimeoutException("Simulated record read fault");
                        if (columns.Contains("sprk_assignedattorney1"))
                            row["sprk_assignedattorney1"] = new EntityReference("contact", AttorneyContact);
                        if (columns.Contains("sprk_assignedparalegal1"))
                            row["sprk_assignedparalegal1"] = new EntityReference("contact", ParalegalContact);
                    }

                    return row;
                });
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Microsoft.Xrm.Sdk.Query.QueryExpression q, CancellationToken _) =>
                {
                    q.EntityName.Should().Be("sprk_notificationoutbox", "the lookup reads only the outbox");
                    if (LookupFaults)
                        throw new TimeoutException("Simulated lookup fault");
                    var row = (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_notificationoutboxid").Values.Single();
                    var owner = (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "ownerid").Values.Single();
                    return new EntityCollection(LookupSeesNothing
                        ? []
                        : Outbox.Where(o => o.Id == row && o.GetAttributeValue<EntityReference>("ownerid").Id == owner).ToList());
                });
            dataverse.Setup(d => d.CreateAsync(It.Is<Entity>(e => e.LogicalName == "sprk_notificationoutbox"), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Entity e, CancellationToken _) =>
                {
                    CreateAttempts++;
                    if (CreateFaultFor.Contains(e.GetAttributeValue<EntityReference>("ownerid").Id))
                        throw new InvalidOperationException("Dataverse create failed", new TimeoutException("Simulated socket fault"));
                    if (Outbox.Any(o => o.Id == e.Id))
                        throw new InvalidOperationException("Dataverse create failed", new FaultException<OrganizationServiceFault>(
                            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040237) }, new FaultReason("Cannot insert duplicate key")));
                    Outbox.Add(e);
                    return e.Id;
                });

            var links = new AssignedAccessTestDoubles.FakeAssignedAccessStore();
            links.UsersByLink[AttorneyContact] = [Person(Attorney, AttorneyContact)];
            links.UsersByLink[ParalegalContact] = [Person(Paralegal, ParalegalContact)];
            var identities = new Mock<ISystemUserIdentityResolver>();
            identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid user, CancellationToken _) =>
                {
                    ExternalAsked.Add(user);
                    return ExternalThrowsFor.Contains(user) ? throw new TimeoutException("Simulated identity read fault") : false;
                });

            // The boundary doubles go in FIRST: the module's TryAdd registrations (IEngineEventCreator) then keep them.
            var services = new ServiceCollection().AddLogging();
            services.AddSingleton(dataverse.Object);
            services.AddSingleton<IEngineEventCreator>(Claims);
            // The run recorder's create door resolves the owner (AddDataverseMetadataServices in the host).
            services.AddSingleton<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>(new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble());
            services.AddSingleton(identities.Object);
            services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
            services.AddSingleton(sp => new OutboxService(sp.GetRequiredService<IGenericEntityService>(), NullLogger<OutboxService>.Instance));
            services.AddSingleton<SignalRDeliveryService>(new RecordingDelivery(this));
            services.AddScoped<NotificationRecipientAccess>(_ => new DecidingAccess(this));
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
            _provider = services.BuildServiceProvider();
        }

        private IServiceScope? _scope;

        public IPlanExecutor Executor() => (_scope ??= _provider.CreateScope()).ServiceProvider.GetRequiredService<IPlanExecutor>();

        public void Dispose()
        {
            _scope?.Dispose();
            _provider.Dispose();
        }

        private static AssignedLinkCandidate Person(Guid user, Guid contact) => new(user, contact, null, false, 0, null, false);

        private sealed class DecidingAccess(World world) : NotificationRecipientAccess(null!, null!, null!, null!, null!, null!, null!, NullLogger<NotificationRecipientAccess>.Instance)
        {
            public override Task<NotificationRecipientDecision> CheckAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct)
            {
                world.AccessAsked.Add(recipientId);
                return Task.FromResult(world.Access.GetValueOrDefault(recipientId, NotificationRecipientDecision.Allowed));
            }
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

    /// <summary><c>notification.recipient_skipped</c> counts on this async flow only (the Meter is process-global; the NotificationOwnerRefusalTests pattern).</summary>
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

    /// <summary>The <c>sprk_event_intentkey</c> alternate key in memory: the first create of an intent key holds it; a second says who does.</summary>
    private sealed class ClaimStore : IEngineEventCreator
    {
        public Dictionary<string, (Guid Id, Guid Run)> Rows { get; } = new(StringComparer.Ordinal);

        public int Released { get; private set; }

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            if (Rows.TryGetValue(create.IntentKey, out var held))
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, held.Id));
            var id = Guid.NewGuid();
            Rows[create.IntentKey] = (id, route.RunId);
            return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row) ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) { Verified = true, Resumable = true } : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct)
        {
            var removed = Rows.Remove(intentKey);
            if (removed)
                Released++;
            return Task.FromResult(removed);
        }
    }
}
