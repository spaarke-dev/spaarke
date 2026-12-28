using System.ServiceModel;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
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
/// spaarke-rules-engine-r1 task 407a: the Notify outcome handler, through the real <see cref="OutboxService"/>, the real
/// <see cref="ContactUserRepresentation"/> (over the in-memory link store and identity store), the real role-record read of task 421 and
/// the #4177 per-recipient helpers, over an in-memory Dataverse. Rulings: uac-r2 P2/P3/C, main session P3/P4, owner B (2026-12-13).
/// </summary>
public sealed class NotifyHandlerTests
{
    private const string RuleKey = "US-PAT-OA-NOTICE";

    private static readonly Guid Action = Guid.Parse("40700000-0000-4000-8000-0000000000a1");
    private static readonly Guid Matter = Guid.Parse("40700000-0000-4000-8000-0000000000d1");
    private static readonly Guid Contact = Guid.Parse("40700000-0000-4000-8000-0000000000c1");
    private static readonly Guid User = Guid.Parse("40700000-0000-4000-8000-0000000000e1");
    private static readonly Guid OtherUser = Guid.Parse("40700000-0000-4000-8000-0000000000e2");
    private static readonly Guid Run = Guid.Parse("40700000-0000-4000-8000-0000000000f1");

    // ── Acceptance: a Notify intent creates one outbox item; a retry creates no second ──────────────────────────

    [Fact(DisplayName = "407a: a Notify intent creates one rules-notice outbox row for the role's one person, under the deterministic id, then pings")]
    public async Task ANotifyIntent_CreatesOneOutboxItem_ThenPings()
    {
        var world = new World();

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        var row = world.Outbox.Should().ContainSingle().Subject;
        row.Id.Should().Be(NotifyHandler.OutboxRowIdFor(world.Intent.IntentId, User));
        row.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(User);
        row.GetAttributeValue<string>("sprk_kind").Should().Be("rules-notice");
        row.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(Matter.ToString("D"));
        row.GetAttributeValue<string>("sprk_regardingrecordtype").Should().Be("sprk_matter");
        world.Pings.Should().Equal((row.Id, User));
        world.Journal.Should().Equal("resolve", "external", "access", "outbox", "ping");
    }

    [Fact(DisplayName = "407a (P4): the envelope is ids only: the record, its table, the rule key and the outcome kind, and nothing else")]
    public async Task TheEnvelope_IsIdsOnly()
    {
        var world = new World();

        await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        using var json = JsonDocument.Parse(world.Outbox.Single().GetAttributeValue<string>("sprk_envelope"));
        json.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            new[] { "kind", "regardingRecordId", "regardingRecordType", "ruleKey", "outcomeKind" });
        json.RootElement.GetProperty("kind").GetString().Should().Be("rules-notice");
        json.RootElement.GetProperty("ruleKey").GetString().Should().Be(RuleKey);
        json.RootElement.GetProperty("outcomeKind").GetString().Should().Be("Notify");
        json.RootElement.GetRawText().Should().NotContain(world.Intent.Template, "no template text");

        // uac-r2 2026-12-13: every record whose id the notice shows must be readable by the recipient. The envelope names one record (the
        // regarding columns repeat it), and the access check was asked about exactly that record: no other record's id or title is shown.
        var named = (json.RootElement.GetProperty("regardingRecordType").GetString(), Guid.Parse(json.RootElement.GetProperty("regardingRecordId").GetString()!));
        world.AccessAsked.Should().ContainSingle().Which.Should().Be((User, named.Item1!, named.Item2));
    }

    [Fact(DisplayName = "407a (P3): a retry of the same intent creates no second row and no second ping; the duplicate create (a race the lookup did not see) is already delivered")]
    public async Task ARetry_CreatesNoSecondItem()
    {
        var world = new World { Lookup = RowLookup.SeesNothing };
        var handler = world.Handler();

        (await handler.ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);
        (await handler.ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        world.Outbox.Should().ContainSingle("the second create with the same id is the duplicate");
        world.CreateAttempts.Should().Be(2);
        world.Pings.Should().ContainSingle();
    }

    // ── uac-r2 pass 1 (2026-12-13): a delivered notice is skipped before any recheck on a retry ─────────────────

    [Fact(DisplayName = "407a (uac-r2 pass 1, must fire): a recipient whose row already exists is skipped: no external check, no access check, no create, no ping, no count")]
    public async Task ADeliveredRecipient_IsSkipped_BeforeAnyRecheck()
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        var handler = world.Handler();
        (await handler.ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);
        world.Journal.Clear();
        world.AccessAsked.Clear();
        world.Logs.Clear();
        world.Lookups.Clear();
        world.CreateAttempts = 0;
        // On the retry both rechecks would now drop the recipient; neither may run.
        world.External = true;
        world.AccessOverride = NotificationRecipientDecision.Refused;

        var result = await handler.ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Journal.Should().Equal("resolve");
        world.AccessAsked.Should().BeEmpty();
        world.CreateAttempts.Should().Be(0);
        world.Outbox.Should().ContainSingle();
        world.Pings.Should().ContainSingle("the retry sends no second ping");
        world.Lookups.Should().Equal((NotifyHandler.OutboxRowIdFor(world.Intent.IntentId, User), User));
        metrics.Skipped.Should().BeEmpty();
        world.Logs.Should().NotContain(l => l.Contains(NotifyHandler.Codes.RecipientExternal) || l.Contains(NotifyHandler.Codes.AccessRefused));
    }

    [Fact(DisplayName = "407a (uac-r2 pass 1, must not fire): a recipient with no row yet takes the full path: every check runs, then the row and the ping")]
    public async Task AnUndeliveredRecipient_TakesTheFullPath()
    {
        var world = new World();

        (await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        world.Lookups.Should().ContainSingle();
        world.Journal.Should().Equal("resolve", "external", "access", "outbox", "ping");
    }

    [Fact(DisplayName = "407a (uac-r2 pass 1, must not fire): a lookup that faults never skips and never throws: the full path runs, and a refusal still refuses")]
    public async Task ALookupThatFaults_TakesTheFullPath()
    {
        var world = new World { Lookup = RowLookup.Faults, External = true };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.RecipientExternal), "the external check ran: a fault is not a skip");
        world.Journal.Should().Contain("external");
        world.Logs.Should().Contain(l => l.Contains("lookup failed") && l.Contains(nameof(TimeoutException))).And.NotContain(l => l.Contains("Simulated"));

        var delivering = new World { Lookup = RowLookup.Faults };
        (await delivering.Handler().ApplyAsync(delivering.Context(), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);
        delivering.Journal.Should().Equal("resolve", "external", "access", "outbox", "ping");
    }

    [Fact(DisplayName = "407a (P3 uac-r2 condition): the row id is derived from the intent key AND the recipient, so one recipient never suppresses another")]
    public void TheRowId_IsPerIntentAndRecipient()
    {
        var intent = new World().Intent.IntentId;

        NotifyHandler.OutboxRowIdFor(intent, User).Should().Be(NotifyHandler.OutboxRowIdFor(intent, User));
        NotifyHandler.OutboxRowIdFor(intent, User).Should().NotBe(NotifyHandler.OutboxRowIdFor(intent, OtherUser));
        NotifyHandler.OutboxRowIdFor(intent, User).Should().NotBe(NotifyHandler.OutboxRowIdFor(intent + "x", User));
    }

    // ── Owner ruling B: closed role codes only; teams are not resolved; the external assignee never notifies ──────

    [Theory(DisplayName = "407a (ruling B, must fire): a role outside the closed map (a team, a content label) is not mapped: coded, nothing read or written")]
    [InlineData("RESPONSIBLE_ATTORNEY")]
    [InlineData("LEGAL_TEAM")] // outside the closed notice team list (a closed team code falls back: NoticeGroupNotifyTests)
    [InlineData("assignedattorney1")] // ordinal: no case folding
    [InlineData("sprk_assignedattorney1")] // a column is not a role code
    public async Task ARoleOutsideTheClosedMap_IsCoded_AndNothingIsReadOrWritten(string role)
    {
        var world = new World { Role = role };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.RoleNotInMap));
        world.Reads.Should().BeEmpty();
        world.Journal.Should().BeEmpty();
        world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "407a (ruling B, must fire): assignedToExternal never notifies: a coded external skip, nothing read or written")]
    public async Task TheExternalAssignee_NeverNotifies()
    {
        var world = new World { Role = "assignedToExternal" };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.ExternalRole));
        world.Reads.Should().BeEmpty();
        world.Outbox.Should().BeEmpty();
        world.Logs.Should().Contain(l => l.Contains(NotifyHandler.Codes.ExternalRole) && l.Contains(NotifyRecipients.Outcomes.ExternalRole));
    }

    [Theory(DisplayName = "407a (ruling B, must not fire): every internal role code of the closed map resolves on its own column")]
    [InlineData("assignedAttorney1", "sprk_assignedattorney1")]
    [InlineData("assignedAttorney2", "sprk_assignedattorney2")]
    [InlineData("assignedParalegal1", "sprk_assignedparalegal1")]
    [InlineData("assignedParalegal2", "sprk_assignedparalegal2")]
    [InlineData("assignedToInternal", "sprk_assignedtointernal")]
    public async Task EveryInternalRole_Resolves(string role, string column)
    {
        var world = new World { Role = role, Column = column };

        (await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        world.Outbox.Should().ContainSingle();
    }

    // ── uac-r2 ruling C: contact to user, through the stored link only ───────────────────────────────────────────

    public static TheoryData<string, string, string> ContactDrops() => new()
    {
        // case, expected intent code, expected outcome word
        { "none", NotifyHandler.Codes.RecipientUnresolved, NotifyRecipients.Outcomes.NoUser },
        { "several", NotifyHandler.Codes.RecipientUnresolved, NotifyRecipients.Outcomes.SeveralUsers },
        { "internal-and-external", NotifyHandler.Codes.RecipientUnresolved, NotifyRecipients.Outcomes.SeveralUsers },
        { "disabled", NotifyHandler.Codes.RecipientUnresolved, NotifyRecipients.Outcomes.IneligibleUser },
        { "application-user", NotifyHandler.Codes.RecipientUnresolved, NotifyRecipients.Outcomes.IneligibleUser },
        { "removed", NotifyHandler.Codes.RecipientUnresolved, NotifyRecipients.Outcomes.ContactRemoved },
        { "removal-marker-unreadable", NotifyHandler.Codes.RecipientUnresolved, NotifyRecipients.Outcomes.ContactRemoved },
        { "inactive", NotifyHandler.Codes.RecipientUnresolved, NotifyRecipients.Outcomes.ContactInactive },
        { "contact-missing", NotifyHandler.Codes.RecipientUnresolved, NotifyRecipients.Outcomes.ContactInactive },
        // A binding column that is not provisioned is a settled answer (a retry reads the same), so it stays a permanent drop (uac-r2 2026-12-13).
        { "binding-column-missing", NotifyHandler.Codes.RecipientUnreadable, NotifyRecipients.Outcomes.BindingColumnMissing },
        { "role-empty", NotifyHandler.Codes.RecipientUnresolved, NotifyRecipients.Outcomes.RoleEmpty },
    };

    /// <summary>The reads that FAIL (a fault, not an answer): the case, and the outcome word the log carries.</summary>
    public static TheoryData<string, string> ReadFaults() => new()
    {
        { "link-read-fails", NotifyRecipients.Outcomes.Unreadable },
        { "contact-read-fails", NotifyRecipients.Outcomes.Unreadable },
        { "record-read-fails", NotifyRecipients.Outcomes.ParentUnreadable },
    };

    [Theory(DisplayName = "407a (ruling C, must fire): a contact that is not exactly one enabled person drops the recipient for good: coded, counted, ids only, nothing written, never thrown")]
    [MemberData(nameof(ContactDrops))]
    public async Task AContactThatIsNotExactlyOneEnabledPerson_DropsTheRecipient(string @case, string code, string outcome)
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        world.Arrange(@case);

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(code), "a definite answer is permanent on any delivery, not retried");
        world.Outbox.Should().BeEmpty();
        world.Pings.Should().BeEmpty();
        world.Journal.Should().NotContain(new[] { "external", "access", "outbox" }, "a dropped contact reaches no later step");
        var line = world.Logs.Should().ContainSingle(l => l.Contains(code)).Subject;
        line.Should().Contain(outcome).And.Contain(Action.ToString());
        line.Should().NotContain("Simulated", "the exception's message is never logged, only its type");
        metrics.Skipped.Should().ContainSingle("a drop is counted once");
    }

    // ── uac-r2 rulings 2026-12-13: a transient fault is retried (thrown), and dropped, coded and counted only on the final delivery ──

    [Theory(DisplayName = "407a (uac-r2 2026-12-13, must fire): a read that fails throws a transient fault so the run is retried: nothing written, pinged or counted")]
    [MemberData(nameof(ReadFaults))]
    public async Task AReadThatFails_IsRetried_NotDropped(string @case, string outcome)
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        world.Arrange(@case);

        var act = () => world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        (await act.Should().ThrowAsync<NotifyTransientFaultException>()).Which.Code.Should().Be(NotifyHandler.Codes.RecipientUnreadable);
        world.Outbox.Should().BeEmpty();
        world.Pings.Should().BeEmpty();
        world.Journal.Should().NotContain(new[] { "external", "access", "outbox" });
        metrics.Skipped.Should().BeEmpty("a fault that will be retried is not a drop; the final delivery counts it");
        var line = world.Logs.Should().ContainSingle(l => l.Contains(NotifyHandler.Codes.RecipientUnreadable)).Subject;
        line.Should().Contain(outcome).And.Contain("retried").And.NotContain("Simulated");
    }

    [Theory(DisplayName = "407a (uac-r2 2026-12-13, must fire): on the FINAL delivery a read that fails ends as the coded, counted drop, so the run completes with the recipient dropped")]
    [MemberData(nameof(ReadFaults))]
    public async Task AReadThatFails_OnTheFinalDelivery_IsDroppedCodedAndCounted(string @case, string outcome)
    {
        using var metrics = new SkippedMetrics();
        var world = new World { FinalDelivery = true };
        world.Arrange(@case);

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.RecipientUnreadable));
        world.Outbox.Should().BeEmpty();
        world.Pings.Should().BeEmpty();
        metrics.Skipped.Should().Equal(new (string?, string?)[] { (NotificationOwnerRefusal.ProducerRulesNotice, NotifyHandler.ReasonRecipientUnreadable) });
        world.Logs.Should().ContainSingle(l => l.Contains(NotifyHandler.Codes.RecipientUnreadable)).Which.Should().Contain(outcome).And.NotContain("retried");
    }

    [Fact(DisplayName = "407a (ruling C, must not fire): a contact representing exactly one active, enabled internal user notifies that user")]
    public async Task ExactlyOneActiveInternalUser_IsNotified()
    {
        var world = new World();

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Outbox.Single().GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(User);
    }

    [Fact(DisplayName = "407a (ruling C): one user reached through the link twice is de-duplicated before the count, so it is one, not several")]
    public async Task OneUserListedTwice_IsOneUser()
    {
        var world = new World();
        world.Links.UsersByLink[Contact] = [Person(User), Person(User)];

        (await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        world.Outbox.Should().ContainSingle();
    }

    // ── The per-recipient gates after resolution, in the fixed order ─────────────────────────────────────────────

    [Theory(DisplayName = "407a (must fire): a flagged-external recipient, or one whose externality cannot be read, is skipped before the access check")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnExternalRecipient_IsSkipped(bool readThrows)
    {
        var world = new World();
        if (readThrows)
            world.Identities.Setup(i => i.IsExternalAsync(User, It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("Simulated"));
        else
            world.External = true;

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.RecipientExternal));
        world.Journal.Should().NotContain("access").And.NotContain("outbox");
        world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "407a (P2, must fire): only Allowed delivers: a refused recipient access check is a definite answer, dropped for good (never thrown), nothing written")]
    public async Task ARefusedAccessCheck_WritesNothing()
    {
        using var metrics = new SkippedMetrics();
        var world = new World { Access = NotificationRecipientDecision.Refused };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.AccessRefused));
        world.Outbox.Should().BeEmpty();
        world.Pings.Should().BeEmpty();
        world.AccessAsked.Should().Equal((User, "sprk_matter", Matter));
        metrics.Skipped.Should().Equal(new (string?, string?)[] { (NotificationOwnerRefusal.ProducerRulesNotice, NotificationOwnerTelemetry.ReasonAccessRefused) });
    }

    [Fact(DisplayName = "407a (P2, uac-r2 2026-12-13, must fire): an access check that cannot be made is a fault: thrown so the run is retried, nothing written, pinged or counted")]
    public async Task AnUnverifiedAccessCheck_IsRetried_NotDropped()
    {
        using var metrics = new SkippedMetrics();
        var world = new World { Access = NotificationRecipientDecision.Unverified };

        var act = () => world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        (await act.Should().ThrowAsync<NotifyTransientFaultException>()).Which.Code.Should().Be(NotifyHandler.Codes.AccessUnverified);
        world.Outbox.Should().BeEmpty();
        world.Pings.Should().BeEmpty();
        world.AccessAsked.Should().Equal((User, "sprk_matter", Matter));
        metrics.Skipped.Should().BeEmpty("the final delivery counts it");
        world.Logs.Should().ContainSingle(l => l.Contains(NotificationOwnerRefusal.AccessUnverifiedCode)).Which.Should().Contain("retried");
    }

    [Fact(DisplayName = "407a (P2, uac-r2 2026-12-13, must fire): on the FINAL delivery an unverified access check ends as the coded, counted drop")]
    public async Task AnUnverifiedAccessCheck_OnTheFinalDelivery_IsDroppedCodedAndCounted()
    {
        using var metrics = new SkippedMetrics();
        var world = new World { Access = NotificationRecipientDecision.Unverified, FinalDelivery = true };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.AccessUnverified));
        world.Outbox.Should().BeEmpty();
        world.Pings.Should().BeEmpty();
        metrics.Skipped.Should().Equal(new (string?, string?)[] { (NotificationOwnerRefusal.ProducerRulesNotice, NotificationOwnerTelemetry.ReasonAccessUnverified) });
    }

    [Fact(DisplayName = "407a (P2): the access check is asked on the record the notice names: the source Action itself when it has no core record")]
    public async Task NoCoreRecord_TheSourceActionIsTheRecord()
    {
        var world = new World { CoreRecord = false };

        (await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        world.AccessAsked.Should().Equal((User, "sprk_event", Action));
        world.Outbox.Single().GetAttributeValue<string>("sprk_regardingrecordtype").Should().Be("sprk_event");
    }

    [Theory(DisplayName = "405ag: who gets a notice is judged on the record the source Action names now; the family the run names is asked about nowhere")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SecureStateAndRecipients_FollowTheRecordTheActionNamesNow(bool allowed)
    {
        var world = new World
        {
            RunFamily = Guid.Parse("40700000-0000-4000-8000-0000000000f9"),
            Access = allowed ? NotificationRecipientDecision.Allowed : NotificationRecipientDecision.Refused,
        };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        (result == OutcomeApplyResult.Done).Should().Be(allowed);
        world.AccessAsked.Should().Equal((User, "sprk_matter", Matter));
        world.Reads.Should().OnlyContain(table => table == "sprk_event" || table == "sprk_matter");
    }

    [Fact(DisplayName = "407a (#4177 reuse): an owner-Read refusal is coded and counted; no ping")]
    public async Task AnOwnerReadRefusal_IsCoded()
    {
        var world = new World
        {
            CreateFault = new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040299) }, new FaultReason("Simulated"))
        };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.OwnerReadMissing));
        world.Pings.Should().BeEmpty();
        world.Logs.Should().Contain(l => l.Contains(NotificationOwnerRefusal.OwnerReadMissingCode));
    }

    [Fact(DisplayName = "407a (uac-r2 2026-12-13, must fire): any other outbox write fault is thrown so the run is retried (the exception's message is never logged); no ping, not counted")]
    public async Task AnOutboxWriteFault_IsRetried_NotDropped()
    {
        using var metrics = new SkippedMetrics();
        var world = new World { CreateFault = new TimeoutException("Simulated socket fault") };

        var act = () => world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        var thrown = (await act.Should().ThrowAsync<NotifyTransientFaultException>()).Which;
        thrown.Code.Should().Be(NotifyHandler.Codes.OutboxWriteFailed);
        thrown.Message.Should().Be(NotifyHandler.Codes.OutboxWriteFailed, "no message that could carry content");
        world.Pings.Should().BeEmpty();
        metrics.Skipped.Should().BeEmpty("the final delivery counts it");
        world.Logs.Should().Contain(l => l.Contains(NotificationOwnerRefusal.OutboxWriteFailedCode) && l.Contains("retried")).And.NotContain(l => l.Contains("Simulated socket"));
    }

    [Fact(DisplayName = "407a (uac-r2 2026-12-13, must fire): on the FINAL delivery an outbox write fault ends as the coded, counted drop (never thrown); no ping")]
    public async Task AnOutboxWriteFault_OnTheFinalDelivery_IsDroppedCodedAndCounted()
    {
        using var metrics = new SkippedMetrics();
        var world = new World { CreateFault = new TimeoutException("Simulated socket fault"), FinalDelivery = true };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Apply, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.OutboxWriteFailed));
        world.Pings.Should().BeEmpty();
        metrics.Skipped.Should().Equal(new (string?, string?)[] { (NotificationOwnerRefusal.ProducerRulesNotice, NotificationOwnerTelemetry.ReasonOutboxWriteFailed) });
        world.Logs.Should().Contain(l => l.Contains(NotificationOwnerRefusal.OutboxWriteFailedCode)).And.NotContain(l => l.Contains("Simulated socket"));
    }

    [Fact(DisplayName = "407a: no draft form (Draft is held by the executor), no source Action is coded, compensation has nothing to undo")]
    public async Task Contract()
    {
        var world = new World();
        var handler = world.Handler();

        handler.Kind.Should().Be(IntentKind.Notify);
        handler.CanDraft.Should().BeFalse();
        PlanExecutor.ModeOf(ContentGate.Draft, handler).Should().BeNull("a Draft-gated Notify is held for confirmation");
        handler.ClaimColumns(world.Context())[PlanExecutor.NameColumn].Should().Be($"Notify: assignedAttorney1 ({RuleKey})");

        (await handler.ApplyAsync(world.Context(Guid.Empty), OutcomeApplyMode.Apply, CancellationToken.None))
            .Should().Be(OutcomeApplyResult.Refused(NotifyHandler.Codes.NoSourceAction));
        await handler.CompensateAsync(world.Context(), CancellationToken.None);
        world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "407a: every Notify code fits sprk_errorcode (50) and is unique")]
    public void Codes_FitTheColumn()
    {
        NotifyHandler.Codes.All.Should().OnlyHaveUniqueItems();
        NotifyHandler.Codes.All.Should().OnlyContain(c => c.Length <= 50 && c.StartsWith("rules.notify.", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "407a: the Notify area registers the handler in the closed registry, and only it")]
    public void TheArea_RegistersTheHandler()
    {
        var services = new ServiceCollection();
        Sprk.Bff.Api.Infrastructure.DI.RulesModule.AddRulesModule(services);

        services.Where(d => d.ServiceType == typeof(IOutcomeHandler)).Select(d => d.ImplementationType)
            .Should().Contain(typeof(NotifyHandler));
        services.Single(d => d.ImplementationType == typeof(NotifyHandler)).Lifetime.Should().Be(ServiceLifetime.Scoped);
    }

    // ── The world ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static AssignedLinkCandidate Person(Guid id, bool disabled = false, bool external = false, Guid? application = null) =>
        new(id, Contact, null, disabled, 0, application, external);

    /// <summary>What the delivered-row lookup answers: the real rows, never anything (a seeded break), or a fault.</summary>
    private enum RowLookup
    {
        Real,
        SeesNothing,
        Faults,
    }

    private sealed class World
    {
        public string Role { get; init; } = "assignedAttorney1";
        public string Column { get; init; } = "sprk_assignedattorney1";
        public bool CoreRecord { get; init; } = true;

        /// <summary>The family the run names.</summary>
        public Guid? RunFamily { get; init; }

        public bool External { get; set; }
        public NotificationRecipientDecision Access { get; init; } = NotificationRecipientDecision.Allowed;
        public Exception? CreateFault { get; init; }
        public bool RecordReadFails { get; set; }
        public bool RoleEmpty { get; set; }

        /// <summary>What the delivered-row lookup (<see cref="OutboxService.ExistsAsync"/>) answers.</summary>
        public RowLookup Lookup { get; init; } = RowLookup.Real;

        /// <summary>When set, the access check answers this instead of <see cref="Access"/> (a change between two deliveries).</summary>
        public NotificationRecipientDecision? AccessOverride { get; set; }

        public List<(Guid Row, Guid Owner)> Lookups { get; } = [];

        /// <summary>The job's last delivery (no retry follows): a transient fault ends as a coded, counted drop instead of a throw.</summary>
        public bool FinalDelivery { get; init; }

        public AssignedAccessTestDoubles.FakeAssignedAccessStore Links { get; } = new();
        public Mock<IContactIdentityStore> ContactStore { get; } = new();
        public Mock<ISystemUserIdentityResolver> Identities { get; } = new();
        public List<Entity> Outbox { get; } = [];
        public int CreateAttempts { get; set; }
        public List<(Guid Row, Guid User)> Pings { get; } = [];
        public List<string> Journal { get; } = [];
        public List<string> Reads { get; } = [];
        public List<(Guid User, string Table, Guid Id)> AccessAsked { get; } = [];
        public List<string> Logs { get; } = [];

        public NotifyIntent Intent { get; }

        public World()
        {
            Links.UsersByLink[Contact] = [Person(User)];
            ContactStore.Setup(s => s.GetContactAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Callback(() => Journal.Add("resolve"))
                .ReturnsAsync((Guid id, CancellationToken _) => ContactLookup.Of(new ContactBindingRow(id, 0, null, null)));
            Identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Callback(() => Journal.Add("external"))
                .ReturnsAsync(() => External);
            var rule = new PlanRuleReference { RuleKey = RuleKey, Version = 3, ContentHash = "sha256:" + new string('b', 64) };
            Intent = new NotifyIntent
            {
                IntentId = IntentId.Compute(Action.ToString("D"), rule, IntentKind.Notify, "NOTICE_FINAL"),
                MemberKey = "NOTICE_FINAL",
                Gate = ContentGate.Auto,
                Trace = new DerivationTrace { Rule = rule, EffectiveDate = new LocalDate(2026, 12, 1), Steps = [], Facts = [], Authorities = [] },
                Template = "NOTICE_FINAL",
                RecipientRole = "assignedAttorney1",
                Channel = RuleNotifyChannel.InApp,
            };
        }

        public void Arrange(string @case)
        {
            switch (@case)
            {
                case "none": Links.UsersByLink[Contact] = []; break;
                case "several": Links.UsersByLink[Contact] = [Person(User), Person(OtherUser)]; break;
                case "internal-and-external": Links.UsersByLink[Contact] = [Person(User), Person(OtherUser, external: true)]; break;
                case "disabled": Links.UsersByLink[Contact] = [Person(User, disabled: true)]; break;
                case "application-user": Links.UsersByLink[Contact] = [Person(User, application: Guid.NewGuid())]; break;
                case "removed": Contact_(new ContactBindingRow(Contact, 0, null, null) { RemovedOn = DateTimeOffset.UnixEpoch }); break;
                case "removal-marker-unreadable": Contact_(new ContactBindingRow(Contact, 0, null, null) { RemovedMarkerUnproven = true }); break;
                case "inactive": Contact_(new ContactBindingRow(Contact, 1, null, null)); break;
                case "contact-missing": ContactLookup_(ContactLookup.Of()); break;
                case "link-read-fails": Links.FailLinkRead = true; break;
                case "contact-read-fails": ContactLookup_(ContactLookup.Failed); break;
                case "binding-column-missing": ContactLookup_(new ContactLookup(LookupStatus.ColumnMissing, [])); break;
                case "record-read-fails": RecordReadFails = true; break;
                case "role-empty": RoleEmpty = true; break;
                default: throw new ArgumentOutOfRangeException(nameof(@case));
            }
        }

        private void Contact_(ContactBindingRow row) => ContactLookup_(ContactLookup.Of(row));

        private void ContactLookup_(ContactLookup lookup) =>
            ContactStore.Setup(s => s.GetContactAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Callback(() => Journal.Add("resolve"))
                .ReturnsAsync(lookup);

        public OutcomeContext Context(Guid? action = null)
        {
            var intent = Intent with { RecipientRole = Role };
            var plan = new OutcomePlan
            {
                SchemaVersion = OutcomePlan.SupportedSchemaVersion,
                Source = new PlanSource { ActionId = Action.ToString("D"), ActionTypeCode = "US.PAT.OA.FINAL.MAILED" },
                AsOf = new LocalDate(2026, 12, 1),
                Release = "2027.Q1-full-draft",
                EngineVersion = "engine-1",
                CalendarVersions = [],
                Intents = [intent],
                Diagnostics = [],
            };
            var request = new PlanExecutionRequest(Run, action ?? Action, Guid.NewGuid(), RunFamily, "2027.Q1-full-draft", "settings-1", "corr-1", plan, FinalDelivery);
            return new OutcomeContext(request, intent, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, Run));
        }

        public NotifyHandler Handler()
        {
            var dataverse = new Mock<IGenericEntityService>();
            dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] columns, CancellationToken _) =>
                {
                    Reads.Add(table);
                    if (RecordReadFails && table == "sprk_matter")
                        throw new TimeoutException("Simulated record read fault");
                    var row = new Entity(table, id);
                    if (table == "sprk_event" && CoreRecord)
                        row["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter);
                    if (!RoleEmpty && columns.Contains(Column) && (table == "sprk_matter" || !CoreRecord))
                        row[Column] = new EntityReference("contact", Contact);
                    return row;
                });
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Microsoft.Xrm.Sdk.Query.QueryExpression q, CancellationToken _) =>
                {
                    q.EntityName.Should().Be("sprk_notificationoutbox", "the lookup reads only the outbox");
                    var conditions = q.Criteria.Conditions;
                    var row = (Guid)conditions.Single(c => c.AttributeName == "sprk_notificationoutboxid").Values.Single();
                    var owner = (Guid)conditions.Single(c => c.AttributeName == "ownerid").Values.Single();
                    Lookups.Add((row, owner));
                    if (Lookup == RowLookup.Faults)
                        throw new TimeoutException("Simulated lookup fault");
                    var found = Lookup == RowLookup.Real
                        ? Outbox.Where(o => o.Id == row && o.GetAttributeValue<EntityReference>("ownerid").Id == owner).ToList()
                        : [];
                    return new EntityCollection(found);
                });
            dataverse.Setup(d => d.CreateAsync(It.Is<Entity>(e => e.LogicalName == "sprk_notificationoutbox"), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Entity e, CancellationToken _) =>
                {
                    CreateAttempts++;
                    Journal.Add("outbox");
                    if (CreateFault is not null)
                        throw new InvalidOperationException("Dataverse create failed", CreateFault);
                    if (Outbox.Any(o => o.Id == e.Id))
                        throw new InvalidOperationException("Dataverse create failed", new FaultException<OrganizationServiceFault>(
                            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040237) }, new FaultReason("Cannot insert duplicate key")));
                    Outbox.Add(e);
                    return e.Id;
                });

            var access = new RecordingAccess(this);
            var scopes = new ServiceCollection().AddScoped<NotificationRecipientAccess>(_ => access).BuildServiceProvider()
                .GetRequiredService<IServiceScopeFactory>();
            var logger = new ListLogger(Logs);
            return new NotifyHandler(
                dataverse.Object,
                AssignedAccessTestDoubles.Representation(Links, ContactStore.Object),
                Identities.Object,
                scopes,
                new OutboxService(dataverse.Object, NullLogger<OutboxService>.Instance),
                new RecordingDelivery(this),
                logger,
                GateSettings.None,
                new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        }

        private sealed class RecordingAccess(World world) : NotificationRecipientAccess(null!, null!, null!, null!, null!, null!, null!, NullLogger<NotificationRecipientAccess>.Instance)
        {
            public override Task<NotificationRecipientDecision> CheckAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct)
            {
                world.Journal.Add("access");
                world.AccessAsked.Add((recipientId, recordTable!, recordId));
                return Task.FromResult(world.AccessOverride ?? world.Access);
            }
        }

        private sealed class RecordingDelivery(World world) : SignalRDeliveryService(null, NullLogger<SignalRDeliveryService>.Instance)
        {
            public override Task PingUserAsync(Guid outboxRowId, Guid recipientSystemUserId, NotificationKind kind, CancellationToken ct = default)
            {
                world.Journal.Add("ping");
                world.Pings.Add((outboxRowId, recipientSystemUserId));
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

    private sealed class ListLogger(List<string> lines) : ILogger<NotifyHandler>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add(formatter(state, exception) + (exception is null ? string.Empty : " EXCEPTION:" + exception.Message));
    }
}
