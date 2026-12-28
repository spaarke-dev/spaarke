using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;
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
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Notify;

/// <summary>
/// spaarke-rules-engine-r1 task 407b: the EmailDraft outcome handler, through the real <see cref="ContactUserRepresentation"/> (over the
/// in-memory link store and identity store), the real role-record read of task 421 and the #4177 per-recipient helpers, over an in-memory
/// Dataverse. The one server create is recorded through <see cref="EmailDraftHandler.CreateOverride"/>; the seam tests run it for real.
/// Rulings: D1-D5 (owner and uac-r2, 2026-12-13), uac-r2 option A, field-mapping-r1's review of the id-taken read.
/// </summary>
public sealed class EmailDraftHandlerTests
{
    private const string RuleKey = "US-PAT-OA-DRAFT";
    private const string Template = "OA_REPORT_LETTER";

    private static readonly Guid Action = Guid.Parse("407b0000-0000-4000-8000-0000000000a1");
    private static readonly Guid Matter = Guid.Parse("407b0000-0000-4000-8000-0000000000d1");
    private static readonly Guid Contact = Guid.Parse("407b0000-0000-4000-8000-0000000000c1");
    private static readonly Guid User = Guid.Parse("407b0000-0000-4000-8000-0000000000e1");
    private static readonly Guid OtherUser = Guid.Parse("407b0000-0000-4000-8000-0000000000e2");
    private static readonly Guid App = Guid.Parse("407b0000-0000-4000-8000-0000000000b1");
    private static readonly Guid Planter = Guid.Parse("407b0000-0000-4000-8000-0000000000b9");
    private static readonly Guid Run = Guid.Parse("407b0000-0000-4000-8000-0000000000f1");

    /// <summary>A value only a planted row holds: it must never reach the result or a log.</summary>
    private const string PlantedSecret = "PLANTED-ROW-SECRET-SUBJECT";

    // ── The draft ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "407b: an EmailDraft intent makes one Draft-status communication for the role's one person, through the one server create, create-only")]
    public async Task AnEmailDraftIntent_MakesOneDraft()
    {
        var world = new World();

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        var (request, principal) = world.Creates.Should().ContainSingle().Subject;
        request.Table.Should().Be("sprk_communication");
        request.CreateOnlyId!.Value.Should().Be(CreateOnlyRecordId.ForEngineDraft(world.Intent.IntentId, User).Value);
        request.PreChosenId.Should().BeNull();
        request.Grantor.Should().Be(AssignedAccessGrantor.None);
        request.ServerSetLookupColumns.Should().BeEquivalentTo(["sprk_sentby"], "the sender is the one server-set lookup");
        request.CorrelationId.Should().Be("corr-1");
        principal.Should().Be(RecordCreationPrincipal.ForSystem(), "a system create with no requesting person (D2)");

        var columns = Columns(request);
        columns["statuscode"].GetInt32().Should().Be(1, "a draft is never sent automatically: Draft status only");
        columns["statecode"].GetInt32().Should().Be(0);
        columns["sprk_SentBy@odata.bind"].GetString().Should().Be($"/systemusers({User:D})");
        columns["sprk_RegardingMatter@odata.bind"].GetString().Should().Be($"/sprk_matters({Matter:D})");
        columns.Keys.Should().NotContain(k => k.StartsWith("sprk_to", StringComparison.Ordinal) || k.StartsWith("sprk_cc", StringComparison.Ordinal)
                                              || k.StartsWith("ownerid", StringComparison.Ordinal), "no address; the resolver decides the owner (D2)");
        columns["sprk_subject"].GetString().Should().Be("Rules engine draft: " + Template);
        var body = columns["sprk_body"].GetString()!;
        body.Should().Contain("It has not been sent.").And.Contain(RuleKey).And.Contain(Template)
            .And.Contain($"/main.aspx?pagetype=entityrecord&etn=sprk_matter&id={Matter:D}");
        world.Journal.Should().Equal("resolve", "lookup", "external", "access", "create");
        world.AccessAsked.Should().Equal((User, "sprk_matter", Matter));
    }

    [Fact(DisplayName = "407b (D3): a retry of a delivered draft finds this application's row: Done, no second create, no recheck, not counted")]
    public async Task ARetry_MakesNoSecondDraft()
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        var handler = world.Handler();
        (await handler.ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);
        world.Journal.Clear();
        world.External = true; // a recheck would now drop the recipient; none may run
        world.Access = NotificationRecipientDecision.Refused;

        var result = await handler.ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Creates.Should().ContainSingle();
        world.Rows.Should().ContainSingle();
        world.Journal.Should().Equal("resolve", "lookup");
        metrics.Skipped.Should().BeEmpty();
    }

    // ── D3 / uac-r2 condition 3: the row at the id ─────────────────────────────────────────────────────────────

    public static TheoryData<string, Guid?, Guid?> NotOurs() => new()
    {
        { "planted by a user", Planter, User },
        { "the app's row for another recipient (createdby alone is not enough)", App, OtherUser },
        { "another creator and another recipient", Planter, OtherUser },
        { "no creator", null, User },
        { "no sentby", App, null },
    };

    [Theory(DisplayName = "407b (D3, must fire): a row at the id that is not this application's draft for this recipient is id_taken: coded, counted, nothing created, the row untouched")]
    [MemberData(nameof(NotOurs))]
    public async Task ARowThatIsNotOurs_IsIdTaken(string @case, Guid? createdBy, Guid? sentBy)
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        var planted = world.Plant(createdBy, sentBy);
        var before = Snapshot(planted);

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.IdTaken), @case);
        world.Creates.Should().BeEmpty();
        world.Journal.Should().Equal("resolve", "lookup");
        Snapshot(planted).Should().Equal(before, "nothing writes to that row");
        world.Writes.Should().BeEmpty("the handler only reads");
        metrics.Skipped.Should().Equal((EmailDraftHandler.Producer, EmailDraftHandler.ReasonIdTaken));
        world.Logs.Should().Contain(l => l.Contains(EmailDraftHandler.Codes.IdTaken));
        world.Logs.Should().NotContain(l => l.Contains(PlantedSecret) || l.Contains(Planter.ToString()) || (sentBy == OtherUser && l.Contains(OtherUser.ToString())),
            "none of the row's values reach a log (ids of the run and the code only)");
    }

    [Fact(DisplayName = "407b (uac-r2 pass 1 F1-b, must fire): a read of the row at the id that faults is retried (407a ruling 4): thrown, nothing created or counted, the message never logged")]
    public async Task AReadFault_IsRetried_NotDropped()
    {
        using var metrics = new SkippedMetrics();
        var world = new World { LookupFaults = true };

        await FluentActions.Awaiting(() => world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None))
            .Should().ThrowAsync<EmailDraftTransientFaultException>()
            .Where(e => e.Code == EmailDraftHandler.Codes.IdTaken && e.InnerException is TimeoutException);
        world.Creates.Should().BeEmpty();
        world.Journal.Should().Equal("resolve", "lookup");
        metrics.Skipped.Should().BeEmpty("a retried fault is not a drop");
        world.Logs.Should().Contain(l => l.Contains(nameof(TimeoutException))).And.NotContain(l => l.Contains("Simulated"));
    }

    [Fact(DisplayName = "407b (F1-b, must not fire): once the read recovers, the retried delivery makes the draft")]
    public async Task AReadFault_ThenARecoveredRead_MakesTheDraft()
    {
        var world = new World { LookupFaults = true };
        var handler = world.Handler();
        await FluentActions.Awaiting(() => handler.ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None))
            .Should().ThrowAsync<EmailDraftTransientFaultException>();
        world.LookupFaults = false;

        (await handler.ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);
        world.Creates.Should().ContainSingle();
    }

    [Fact(DisplayName = "407b (F1-b, as ruled): on the FINAL delivery a read that faults is the coded, counted drop id_taken (fail closed)")]
    public async Task AReadFault_OnTheFinalDelivery_IsIdTaken()
    {
        using var metrics = new SkippedMetrics();
        var world = new World { LookupFaults = true, FinalDelivery = true };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.IdTaken));
        world.Creates.Should().BeEmpty();
        metrics.Skipped.Should().Equal((EmailDraftHandler.Producer, EmailDraftHandler.ReasonIdTaken));
        world.Logs.Should().NotContain(l => l.Contains("Simulated"));
    }

    [Fact(DisplayName = "407b (D3, must not fire): this application's own draft for this recipient is delivered: Done, no create, no recheck")]
    public async Task OurOwnRow_IsDelivered()
    {
        var world = new World();
        world.Plant(App, User);

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Creates.Should().BeEmpty();
        world.Journal.Should().Equal("resolve", "lookup");
    }

    [Fact(DisplayName = "407b (option A, must fire): a row planted after the lookup makes the create-only write refuse; the re-read finds it is not ours: id_taken, the row untouched")]
    public async Task ARowPlantedBeforeTheCreate_IsIdTaken()
    {
        var world = new World { PlantOnCreate = (Planter, User) };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.IdTaken));
        world.Creates.Should().ContainSingle("one create-only attempt, never retried");
        world.Journal.Should().Equal("resolve", "lookup", "external", "access", "create", "lookup");
        world.Rows.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_subject").Should().Be(PlantedSecret);
        world.Writes.Should().BeEmpty();
        world.Logs.Should().NotContain(l => l.Contains(PlantedSecret) || l.Contains(Planter.ToString()));
    }

    [Fact(DisplayName = "407b (option A, must not fire): a concurrent delivery of the same draft makes the create refuse; the re-read finds this application's row: Done")]
    public async Task AConcurrentDeliveryOfTheSameDraft_IsDone()
    {
        var world = new World { PlantOnCreate = (App, User) };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Done);
        world.Rows.Should().ContainSingle();
    }

    [Fact(DisplayName = "407b (option A, field-mapping-r1 (3), must fire): on the create's id-taken answer, createdby = the app alone with another sprk_sentby is id_taken")]
    public async Task OnTheCreatesAnswer_TheAppAloneIsNotEnough()
    {
        var world = new World { PlantOnCreate = (App, OtherUser) };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.IdTaken));
    }

    [Fact(DisplayName = "407b (F1-b, must fire): on the create's id-taken answer, a re-read that faults is retried: thrown, not counted")]
    public async Task OnTheCreatesAnswer_AReadFault_IsRetried()
    {
        using var metrics = new SkippedMetrics();
        var world = new World { PlantOnCreate = (App, User), FaultAfterCreate = true };

        await FluentActions.Awaiting(() => world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None))
            .Should().ThrowAsync<EmailDraftTransientFaultException>().Where(e => e.Code == EmailDraftHandler.Codes.IdTaken);
        metrics.Skipped.Should().BeEmpty();
        world.Creates.Should().ContainSingle("one create-only attempt; the retry reads again before any create");
    }

    [Fact(DisplayName = "407b (F1-b, as ruled): on the create's id-taken answer, a re-read that faults on the FINAL delivery is id_taken")]
    public async Task OnTheCreatesAnswer_AReadFault_OnTheFinalDelivery_IsIdTaken()
    {
        var world = new World { PlantOnCreate = (App, User), FaultAfterCreate = true, FinalDelivery = true };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.IdTaken));
    }

    [Fact(DisplayName = "407b (D3 uac-r2 condition): the draft id is derived from the intent key AND the recipient, and never equals a notice row's id")]
    public void TheDraftId_IsPerIntentAndRecipient()
    {
        var world = new World();
        var id = CreateOnlyRecordId.ForEngineDraft(world.Intent.IntentId, User).Value;

        CreateOnlyRecordId.ForEngineDraft(world.Intent.IntentId, User).Value.Should().Be(id);
        CreateOnlyRecordId.ForEngineDraft(world.Intent.IntentId, OtherUser).Value.Should().NotBe(id);
        CreateOnlyRecordId.ForEngineDraft(world.Intent.IntentId + "x", User).Value.Should().NotBe(id);
        id.Should().NotBe(NotifyHandler.OutboxRowIdFor(world.Intent.IntentId, User));
        id.ToString("D")[14].Should().Be('5', "a version 5 (name-based) Guid");
        FluentActions.Invoking(() => CreateOnlyRecordId.ForEngineDraft(" ", User)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => CreateOnlyRecordId.ForEngineDraft("k", Guid.Empty)).Should().Throw<ArgumentException>();
    }

    // ── D5: an external-intended draft ─────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "407b (D5, owner 2026-12-13): External = true drafts to the internal person with the fixed marker; the same gates, reads, owner and columns; no external identity")]
    public async Task AnExternalIntendedDraft_IsMarked_AndOtherwiseTheSame()
    {
        var external = new World { ExternalIntended = true };
        var internalOnly = new World();

        (await external.Handler().ApplyAsync(external.Context(), OutcomeApplyMode.Draft, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);
        (await internalOnly.Handler().ApplyAsync(internalOnly.Context(), OutcomeApplyMode.Draft, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        var marked = Columns(external.Creates.Single().Request);
        var plain = Columns(internalOnly.Creates.Single().Request);
        marked["sprk_subject"].GetString().Should().Be(EmailDraftHandler.ExternalSubjectPrefix + "Rules engine draft: " + Template);
        marked["sprk_body"].GetString().Should().Contain("Intended for an external recipient: review before sending");
        marked.Keys.Should().BeEquivalentTo(plain.Keys, "the same columns: no address column is added");
        marked.Where(c => c.Key is not "sprk_subject" and not "sprk_body").Select(c => (c.Key, c.Value.ToString()))
            .Should().Equal(plain.Where(c => c.Key is not "sprk_subject" and not "sprk_body").Select(c => (c.Key, c.Value.ToString())));
        external.Creates.Single().Principal.Should().Be(internalOnly.Creates.Single().Principal);
        external.Journal.Should().Equal(internalOnly.Journal);
        external.Reads.Should().Equal(internalOnly.Reads, "no read for the external side (no contact or external lookup)");
        external.AccessAsked.Should().Equal(internalOnly.AccessAsked);
        external.ContactStore.Invocations.Count.Should().Be(internalOnly.ContactStore.Invocations.Count, "one contact read: the internal role's");
        external.Writes.Should().BeEmpty();

        var everything = string.Join("|", marked.Values.Select(v => v.ToString()));
        everything.Should().NotContain(Contact.ToString("D"), "no external party identity anywhere").And.NotContain("@");
    }

    [Fact(DisplayName = "407b (D5, must not fire): External = false carries no marker")]
    public async Task AnInternalDraft_CarriesNoMarker()
    {
        var world = new World();

        await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        var columns = Columns(world.Creates.Single().Request);
        columns["sprk_subject"].GetString().Should().NotContain(EmailDraftHandler.ExternalSubjectPrefix.Trim());
        columns["sprk_body"].GetString().Should().NotContain("external recipient");
    }

    // ── Recipient gates (407a's pipeline) ──────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "407b (ruling B, must fire): a role outside the closed map is coded; nothing read or created")]
    [InlineData("RESPONSIBLE_ATTORNEY")]
    [InlineData("assignedattorney1")]
    public async Task ARoleOutsideTheMap_IsCoded(string role)
    {
        var world = new World { Role = role };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.RoleNotInMap));
        world.Reads.Should().BeEmpty();
        world.Creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "407b (ruling B, must fire): assignedToExternal never gets a draft: coded, nothing read or created")]
    public async Task TheExternalAssignee_GetsNoDraft()
    {
        var world = new World { Role = "assignedToExternal", Column = "sprk_assignedtoexternal" };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.ExternalRole));
        world.Reads.Should().BeEmpty();
        world.Creates.Should().BeEmpty();
    }

    [Theory(DisplayName = "407b (ruling C, must fire): a contact that is not exactly one enabled person: coded, counted, nothing created")]
    [InlineData("none")]
    [InlineData("several")]
    [InlineData("disabled")]
    [InlineData("role-empty")]
    public async Task NotExactlyOnePerson_IsUnresolved(string @case)
    {
        using var metrics = new SkippedMetrics();
        var world = new World();
        world.Arrange(@case);

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.RecipientUnresolved));
        world.Creates.Should().BeEmpty();
        metrics.Skipped.Should().ContainSingle().Which.Producer.Should().Be(EmailDraftHandler.Producer);
    }

    [Fact(DisplayName = "407b (must fire): a read that fails is retried (thrown); on the final delivery it is the coded drop")]
    public async Task AReadThatFails_IsRetried_ThenDropped()
    {
        var world = new World();
        world.Arrange("record-read-fails");

        await FluentActions.Awaiting(() => world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None))
            .Should().ThrowAsync<EmailDraftTransientFaultException>().Where(e => e.Code == EmailDraftHandler.Codes.RecipientUnreadable);

        var final = new World { FinalDelivery = true };
        final.Arrange("record-read-fails");
        (await final.Handler().ApplyAsync(final.Context(), OutcomeApplyMode.Draft, CancellationToken.None))
            .Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.RecipientUnreadable));
        world.Creates.Should().BeEmpty();
        final.Creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "407b (must fire): an external (or unreadable-flag) user is skipped: coded, nothing created")]
    public async Task AnExternalUser_IsSkipped()
    {
        var world = new World { External = true };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.RecipientExternal));
        world.Creates.Should().BeEmpty();
        world.AccessAsked.Should().BeEmpty();
    }

    [Fact(DisplayName = "407b (P2, must fire): a refused access check on the record the draft names is a definite drop; nothing created")]
    public async Task ARefusedAccessCheck_CreatesNothing()
    {
        var world = new World { Access = NotificationRecipientDecision.Refused };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        result.Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.AccessRefused));
        world.Creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "407b (P2, must fire): an access check that cannot be made is retried; on the final delivery it is the coded drop")]
    public async Task AnUnverifiedAccessCheck_IsRetried_ThenDropped()
    {
        var world = new World { Access = NotificationRecipientDecision.Unverified };
        await FluentActions.Awaiting(() => world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None))
            .Should().ThrowAsync<EmailDraftTransientFaultException>().Where(e => e.Code == EmailDraftHandler.Codes.AccessUnverified);

        var final = new World { Access = NotificationRecipientDecision.Unverified, FinalDelivery = true };
        (await final.Handler().ApplyAsync(final.Context(), OutcomeApplyMode.Draft, CancellationToken.None))
            .Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.AccessUnverified));
        world.Creates.Should().BeEmpty();
        final.Creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "407b: with no core record the draft is filed under, and checked on, the source Action")]
    public async Task NoCoreRecord_TheSourceActionIsTheRecord()
    {
        var world = new World { CoreRecord = false };

        (await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        world.AccessAsked.Should().Equal((User, "sprk_event", Action));
        Columns(world.Creates.Single().Request)["sprk_RegardingEvent@odata.bind"].GetString().Should().Be($"/sprk_events({Action:D})");
    }

    [Theory(DisplayName = "405ag: who gets a draft is judged on the record the source Action names now; the family the run names is asked about nowhere")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SecureStateAndRecipients_FollowTheRecordTheActionNamesNow(bool allowed)
    {
        var world = new World
        {
            RunFamily = Guid.Parse("40700000-0000-4000-8000-0000000000f9"),
            Access = allowed ? NotificationRecipientDecision.Allowed : NotificationRecipientDecision.Refused,
        };

        var result = await world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);

        (result == OutcomeApplyResult.Done).Should().Be(allowed);
        world.AccessAsked.Should().Equal((User, "sprk_matter", Matter));
        world.Reads.Should().OnlyContain(table => table == "sprk_event" || table == "sprk_matter");
    }

    // ── The create's answers ───────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "407b: a create that faults is retried (thrown); on the final delivery it is the coded drop")]
    public async Task ACreateFault_IsRetried_ThenDropped()
    {
        var world = new World { CreateFault = new HttpRequestException("Simulated create fault") };
        await FluentActions.Awaiting(() => world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None))
            .Should().ThrowAsync<EmailDraftTransientFaultException>().Where(e => e.Code == EmailDraftHandler.Codes.CreateFailed);

        var final = new World { CreateFault = new HttpRequestException("Simulated create fault"), FinalDelivery = true };
        (await final.Handler().ApplyAsync(final.Context(), OutcomeApplyMode.Draft, CancellationToken.None))
            .Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.CreateFailed));
        final.Logs.Should().NotContain(l => l.Contains("Simulated"));
    }

    [Theory(DisplayName = "407b: a create refusal is a definite drop when definite, retried when transient")]
    [InlineData("Forbidden", false, EmailDraftHandler.Codes.CreateRefused)]
    [InlineData("OwnerUnresolved", false, EmailDraftHandler.Codes.CreateRefused)]
    [InlineData("Unavailable", true, EmailDraftHandler.Codes.CreateFailed)]
    [InlineData("Undecided", true, EmailDraftHandler.Codes.CreateFailed)]
    public async Task ACreateRefusal(string kind, bool transient, string code)
    {
        var refusal = new RecordCreationRefusal(Enum.Parse<RecordCreationRefusalKind>(kind), "record_creation.x", "detail");
        var world = new World { CreateRefusal = refusal };
        var apply = () => world.Handler().ApplyAsync(world.Context(), OutcomeApplyMode.Draft, CancellationToken.None);
        if (transient)
            await FluentActions.Awaiting(apply).Should().ThrowAsync<EmailDraftTransientFaultException>().Where(e => e.Code == code);
        else
            (await apply()).Should().Be(OutcomeApplyResult.Refused(code));

        var final = new World { CreateRefusal = refusal, FinalDelivery = true };
        (await final.Handler().ApplyAsync(final.Context(), OutcomeApplyMode.Draft, CancellationToken.None)).Should().Be(OutcomeApplyResult.Refused(code));
    }

    // ── The contract ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "407b: a Draft gate runs the handler in Draft mode; a Manual gate is held; no source Action is coded; compensation has nothing to undo")]
    public async Task Contract()
    {
        var world = new World();
        var handler = world.Handler();

        handler.Kind.Should().Be(IntentKind.EmailDraft);
        handler.CanDraft.Should().BeTrue();
        PlanExecutor.ModeOf(ContentGate.Draft, handler).Should().Be(OutcomeApplyMode.Draft);
        PlanExecutor.ModeOf(ContentGate.Manual, handler).Should().BeNull("a Manual EmailDraft is a review item; the handler is not called");
        handler.ClaimColumns(world.Context())[PlanExecutor.NameColumn].Should().Be($"Email draft: assignedAttorney1 ({RuleKey})");

        (await handler.ApplyAsync(world.Context(Guid.Empty), OutcomeApplyMode.Draft, CancellationToken.None))
            .Should().Be(OutcomeApplyResult.Refused(EmailDraftHandler.Codes.NoSourceAction));
        await handler.CompensateAsync(world.Context(), CancellationToken.None);
        world.Creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "407b: every EmailDraft code fits sprk_errorcode (50) and is unique; the withdrawn external_intent drop does not exist")]
    public void Codes_FitTheColumn()
    {
        EmailDraftHandler.Codes.All.Should().OnlyHaveUniqueItems();
        EmailDraftHandler.Codes.All.Should().OnlyContain(c => c.Length <= 50 && c.StartsWith("rules.email.", StringComparison.Ordinal));
        EmailDraftHandler.Codes.All.Should().NotContain("rules.email.external_intent");
        typeof(EmailDraftHandler.Codes).GetFields().Select(f => f.GetValue(null)).OfType<string>().Should().BeEquivalentTo(EmailDraftHandler.Codes.All);
    }

    [Fact(DisplayName = "407b: the Notify area registers the EmailDraft handler, scoped")]
    public void TheArea_RegistersTheHandler()
    {
        var services = new ServiceCollection();
        Sprk.Bff.Api.Infrastructure.DI.RulesModule.AddRulesModule(services);

        services.Single(d => d.ImplementationType == typeof(EmailDraftHandler)).Lifetime.Should().Be(ServiceLifetime.Scoped);
        services.Single(d => d.ImplementationType == typeof(EmailDraftHandler)).ServiceType.Should().Be(typeof(IOutcomeHandler));
    }

    // ── The world ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static Dictionary<string, JsonElement> Columns(RecordCreationRequest request) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(((RecordCreationPayload.Mapped)request.Payload).Item.JsonBody)!;

    private static List<string> Snapshot(Entity row) =>
        [.. row.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Key + "=" + (a.Value is EntityReference r ? r.Id.ToString() : a.Value?.ToString()))];

    private static AssignedLinkCandidate Person(Guid id, bool disabled = false, bool external = false) =>
        new(id, Contact, null, disabled, 0, null, external);

    private sealed class World
    {
        public string Role { get; init; } = "assignedAttorney1";
        public string Column { get; init; } = "sprk_assignedattorney1";
        public bool CoreRecord { get; init; } = true;

        /// <summary>The family the run names.</summary>
        public Guid? RunFamily { get; init; }

        public bool ExternalIntended { get; init; }
        public bool External { get; set; }
        public NotificationRecipientDecision Access { get; set; } = NotificationRecipientDecision.Allowed;
        public bool FinalDelivery { get; init; }
        public bool LookupFaults { get; set; }
        public bool RecordReadFails { get; set; }
        public bool RoleEmpty { get; set; }
        public Exception? CreateFault { get; init; }
        public RecordCreationRefusal? CreateRefusal { get; init; }

        /// <summary>When set, a row with these (createdby, sentby) appears at the id just before the create, which then answers id-taken.</summary>
        public (Guid? CreatedBy, Guid? SentBy)? PlantOnCreate { get; init; }

        /// <summary>The re-read after the create's id-taken answer faults.</summary>
        public bool FaultAfterCreate { get; init; }

        public AssignedAccessTestDoubles.FakeAssignedAccessStore Links { get; } = new();
        public Mock<IContactIdentityStore> ContactStore { get; } = new();
        public Mock<ISystemUserIdentityResolver> Identities { get; } = new();
        public List<Entity> Rows { get; } = [];
        public List<(RecordCreationRequest Request, RecordCreationPrincipal Principal)> Creates { get; } = [];
        public List<string> Journal { get; } = [];
        public List<string> Reads { get; } = [];
        private readonly List<Mock<IGenericEntityService>> _services = [];

        /// <summary>Every call the handler made to Dataverse that is not one of its three reads.</summary>
        public List<string> Writes =>
            [.. _services.SelectMany(s => s.Invocations).Select(i => i.Method.Name)
                .Where(n => n is not (nameof(IGenericEntityService.RetrieveAsync) or nameof(IGenericEntityService.RetrieveMultipleAsync) or nameof(IGenericEntityService.GetCurrentIdentityIdAsync)))];
        public List<(Guid User, string Table, Guid Id)> AccessAsked { get; } = [];
        public List<string> Logs { get; } = [];

        public EmailDraftIntent Intent { get; }

        public World()
        {
            Links.UsersByLink[Contact] = [Person(User)];
            ContactStore.Setup(s => s.GetContactAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Callback(() => Journal.Add("resolve"))
                .ReturnsAsync((Guid id, CancellationToken _) => ContactLookup.Of(new ContactBindingRow(id, 0, null, null)));
            Identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Callback(() => Journal.Add("external"))
                .ReturnsAsync(() => External);
            var rule = new PlanRuleReference { RuleKey = RuleKey, Version = 2, ContentHash = "sha256:" + new string('c', 64) };
            Intent = new EmailDraftIntent
            {
                IntentId = IntentId.Compute(Action.ToString("D"), rule, IntentKind.EmailDraft, Template),
                MemberKey = Template,
                Gate = ContentGate.Draft,
                Trace = new DerivationTrace { Rule = rule, EffectiveDate = new LocalDate(2026, 12, 1), Steps = [], Facts = [], Authorities = [] },
                Template = Template,
                RecipientRole = "assignedAttorney1",
                External = false,
            };
        }

        public Entity Plant(Guid? createdBy, Guid? sentBy)
        {
            var row = new Entity("sprk_communication", CreateOnlyRecordId.ForEngineDraft(Intent.IntentId, User).Value)
            {
                ["sprk_subject"] = PlantedSecret,
                ["ownerid"] = new EntityReference("systemuser", Planter),
            };
            if (createdBy is { } c)
                row["createdby"] = new EntityReference("systemuser", c);
            if (sentBy is { } s)
                row["sprk_sentby"] = new EntityReference("systemuser", s);
            Rows.Add(row);
            return row;
        }

        public void Arrange(string @case)
        {
            switch (@case)
            {
                case "none": Links.UsersByLink[Contact] = []; break;
                case "several": Links.UsersByLink[Contact] = [Person(User), Person(OtherUser)]; break;
                case "disabled": Links.UsersByLink[Contact] = [Person(User, disabled: true)]; break;
                case "record-read-fails": RecordReadFails = true; break;
                case "role-empty": RoleEmpty = true; break;
                default: throw new ArgumentOutOfRangeException(nameof(@case));
            }
        }

        public OutcomeContext Context(Guid? action = null)
        {
            var intent = Intent with { RecipientRole = Role, External = ExternalIntended };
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
            return new OutcomeContext(request, intent, ContentGate.Draft, new EngineRunRoute(EngineRunKind.Evaluation, Run));
        }

        public EmailDraftHandler Handler()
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
            var createdOnce = false;
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                {
                    q.EntityName.Should().Be("sprk_communication", "the lookup reads only the draft table");
                    q.ColumnSet.Columns.Should().BeEquivalentTo("createdby", "sprk_sentby");
                    Journal.Add("lookup");
                    if (LookupFaults || (FaultAfterCreate && createdOnce))
                        throw new TimeoutException("Simulated lookup fault");
                    var id = (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_communicationid").Values.Single();
                    // A copy: a reader cannot change the stored row.
                    var found = Rows.Where(r => r.Id == id).Select(r =>
                    {
                        var copy = new Entity(r.LogicalName, r.Id);
                        foreach (var column in q.ColumnSet.Columns.Where(r.Contains))
                            copy[column] = r[column];
                        return copy;
                    }).ToList();
                    return new EntityCollection(found);
                });
            dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
            _services.Add(dataverse);

            var access = new RecordingAccess(this);
            var scopes = new ServiceCollection().AddScoped<NotificationRecipientAccess>(_ => access).BuildServiceProvider()
                .GetRequiredService<IServiceScopeFactory>();
            return new EmailDraftHandler(
                dataverse.Object,
                AssignedAccessTestDoubles.Representation(Links, ContactStore.Object),
                Identities.Object,
                scopes,
                (RecordCreationService)RuntimeHelpers.GetUninitializedObject(typeof(RecordCreationService)), // never called: CreateOverride
                new ListLogger(Logs))
            {
                CreateOverride = (request, principal, _) =>
                {
                    Journal.Add("create");
                    Creates.Add((request, principal));
                    createdOnce = true;
                    if (CreateFault is not null)
                        throw CreateFault;
                    if (CreateRefusal is not null)
                        return Task.FromResult(new RecordCreationOutcome { Refusal = CreateRefusal });
                    if (PlantOnCreate is { } plant)
                        Plant(plant.CreatedBy, plant.SentBy);
                    var id = request.CreateOnlyId!.Value;
                    if (Rows.Any(r => r.Id == id))
                    {
                        return Task.FromResult(new RecordCreationOutcome
                        {
                            Refusal = new RecordCreationRefusal(RecordCreationRefusalKind.Conflict, RecordCreationService.RecordIdTakenCode, "held"),
                        });
                    }

                    Rows.Add(new Entity("sprk_communication", id)
                    {
                        ["createdby"] = new EntityReference("systemuser", App),
                        ["sprk_sentby"] = new EntityReference("systemuser", User),
                    });
                    return Task.FromResult(new RecordCreationOutcome { CreatedId = id });
                },
            };
        }

        private sealed class RecordingAccess(World world) : NotificationRecipientAccess(null!, null!, null!, null!, null!, null!, null!, NullLogger<NotificationRecipientAccess>.Instance)
        {
            public override Task<NotificationRecipientDecision> CheckAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct)
            {
                world.Journal.Add("access");
                world.AccessAsked.Add((recipientId, recordTable!, recordId));
                return Task.FromResult(world.Access);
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

    private sealed class ListLogger(List<string> lines) : ILogger<EmailDraftHandler>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add(formatter(state, exception) + (exception is null ? string.Empty : " EXCEPTION:" + exception.Message));
    }
}
