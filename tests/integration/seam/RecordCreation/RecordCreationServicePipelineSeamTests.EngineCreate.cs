using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 402 (uac-r2 conditions C2, C3 and C5; owner question Q-305-1): the engine's create of an <c>sprk_event</c>
/// row through the one server create. Only the engine route may name the stamps and the origin Engine; everything else (the owner, the
/// secure flag, the Access Permission floor) runs as for any create; a duplicate intent key is the claim, held.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly Guid EngineRunId = Guid.Parse("a0130000-0000-4000-8000-000000000402");
    private static readonly EngineRunRoute EngineRoute = new(EngineRunKind.Evaluation, EngineRunId);
    private static readonly EngineEventStamp EngineStamp = new("US-PAT-OA-NONFINAL", "7", "2027.Q1-full-draft", "sha256:" + new string('a', 64));
    private const string EngineIntentKey = "sha256:0000000000000000000000000000000000000000000000000000000000000402";

    /// <summary>Task 411c R3: the right every engine row of these tests is about (its <c>sprk_engineright</c>).</summary>
    private static readonly Guid TaskRight = Guid.Parse("a0130000-0000-4000-8000-0000000411e1");

    /// <summary>The source Action (a parent event) filed under <paramref name="matter"/>.</summary>
    private void TheSourceActionUnder(Guid matter)
    {
        _world.WithRecord("sprk_event", ParentEvent, Directory.ChildBu, owningTeam: Directory.ChildTeam,
            extra: new() { ["sprk_regardingmatter"] = new EntityReference("sprk_matter", matter) });
        _stamps.Row("sprk_event", ParentEvent, [("sprk_regardingmatter", "sprk_matter", matter)]);
        _shareWorld.OrdinaryChild("sprk_event", ParentEvent, ("sprk_regardingmatter", "sprk_matter", matter));
    }

    private EngineEventCreator Creator(Mock<Spaarke.Dataverse.IGenericEntityService>? reads = null) =>
        new(Service(), (reads ?? new Mock<Spaarke.Dataverse.IGenericEntityService>()).Object, NullLogger<EngineEventCreator>.Instance);

    private static EngineEventCreate TheTask(IReadOnlyDictionary<string, object?>? columns = null) =>
        new(ParentEvent, TaskRight, EngineIntentKey, EngineStamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
        {
            Columns = columns ?? new Dictionary<string, object?> { ["sprk_eventname"] = "Respond to Office Action" },
            MemberKey = "ssp",
        };

    // ── C5 (1): an engine create under a secure parent is owned by Secure Record Owners and stamped secure ──────────

    [Fact]
    public async Task EngineCreate_UnderASourceActionOfASecureMatter_IsOwnedBySecureRecordOwners_AndBoundToTheSecureMatter()
    {
        TheSourceActionUnder(SecureMatter);

        var result = await Creator().CreateAsync(EngineRoute, TheTask(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created, "the engine route lifts the stamp refusal (C2)");
        var (_, id, fields) = _creates.Should().ContainSingle().Subject;
        Owner(fields).Should().Be(Directory.SecureNamedTeam, "the ownership resolver still decides the owner: secure-if-filed-under-secure (C2)");
        _stamps.Lookup("sprk_event", id, "sprk_regardingmatter").Should().Be(SecureMatter, "the core-ancestor stamp still runs (C2)");
        Bind(fields, EngineEventCreator.RegardingEventBind).Should().Be($"/sprk_events({ParentEvent:D})", "filed under its source Action (C4)");
        IntOf(fields, EngineEventColumns.Source).Should().Be(EngineEventColumns.EngineSourceValue);
        StringOf(fields, EngineEventColumns.RuleKey).Should().Be(EngineStamp.RuleKey);
        StringOf(fields, EngineEventColumns.IntentKey).Should().Be(EngineIntentKey);
        StringOf(fields, EngineEventColumns.RunId).Should().Be(EngineRunId.ToString("D"));
    }

    // ── Task 403: the provenance stamp sprk_sourceaction passes the one server create on the engine route ─────────

    [Fact]
    public async Task EngineCreate_StampsItsSourceAction_ThroughTheOneServerCreate()
    {
        TheSourceActionUnder(OrdinaryMatter);

        var result = await Creator().CreateAsync(EngineRoute, TheTask(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created, "sprk_sourceaction is writer-only and the engine route lifts only that refusal (C2)");
        var (_, _, fields) = _creates.Should().ContainSingle().Subject;
        Bind(fields, EngineEventCreator.SourceActionBind).Should().Be($"/sprk_events({ParentEvent:D})");
    }

    [Fact(DisplayName = "411c R3: an engine create binds its engine right through the one server create; the row is still filed under its source Action only")]
    public async Task EngineCreate_BindsItsEngineRight_ThroughTheOneServerCreate()
    {
        TheSourceActionUnder(OrdinaryMatter);

        var result = await Creator().CreateAsync(EngineRoute, TheTask(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created, "sprk_engineright is writer-only and the engine route lifts only that refusal (C2)");
        var (_, _, fields) = _creates.Should().ContainSingle().Subject;
        Bind(fields, EngineEventCreator.EngineRightBind).Should().Be($"/sprk_iprights({TaskRight:D})");
        Bind(fields, EngineEventCreator.SourceActionBind).Should().Be($"/sprk_events({ParentEvent:D})");
        fields.Keys.Where(k => k.StartsWith("sprk_Regarding", StringComparison.Ordinal))
            .Should().OnlyContain(k => k == "sprk_RegardingEvent@odata.bind", "the right is the engine's own lookup, never a filing lookup");
    }

    // ── Task 404 (owner 2026-12-10; uac-r2 conditions): the engine row's Assigned To, decided from the source Action ──────

    private static readonly Guid ActionInternalContact = Guid.Parse("a0130000-0000-4000-8000-0000000404c1");

    private static Mock<Spaarke.Dataverse.IGenericEntityService> TheSourceActionNames(Guid? assignedToInternal)
    {
        var reads = new Mock<Spaarke.Dataverse.IGenericEntityService>();
        var action = new Entity("sprk_event", ParentEvent);
        if (assignedToInternal is { } contact)
            action["sprk_assignedtointernal"] = new EntityReference("contact", contact);
        reads.Setup(r => r.RetrieveAsync("sprk_event", ParentEvent, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(action);
        return reads;
    }

    [Fact]
    public async Task EngineCreate_AssignedTo_IsTheSourceActionsInternalContact_ThroughTheOneServerCreate()
    {
        TheSourceActionUnder(OrdinaryMatter);

        var result = await Creator(TheSourceActionNames(ActionInternalContact)).CreateAsync(EngineRoute, TheTask() with { IsTask = true }, FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created, "the assignee is an ordinary contact lookup the one server create writes");
        var (_, _, fields) = _creates.Should().ContainSingle().Subject;
        Bind(fields, EngineEventCreator.AssignedToBind).Should().Be($"/contacts({ActionInternalContact:D})");
        Bind(fields, EngineEventCreator.RegardingEventBind).Should().Be($"/sprk_events({ParentEvent:D})", "an assigned engine row is always filed (uac-r2 condition 1)");
    }

    [Fact]
    public async Task EngineCreate_AssignedTo_IsBlank_WhenTheSourceActionNamesNoOne_AndTheCreateSucceeds()
    {
        TheSourceActionUnder(OrdinaryMatter);

        var result = await Creator(TheSourceActionNames(null)).CreateAsync(EngineRoute, TheTask() with { IsTask = true }, FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created, "blank is valid (uac-r2 condition 5)");
        var (_, _, fields) = _creates.Should().ContainSingle().Subject;
        fields.Keys.Should().NotContain(k => k.StartsWith("sprk_AssignedTo", StringComparison.OrdinalIgnoreCase) || k.Equals("sprk_assignedto", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task EngineCreate_AssignedTo_IsNeverWritten_WhenTheRowCannotBeFiled()
    {
        // uac-r2 condition 1: no source Action row to file under. The one server create refuses the whole create, assignee included.
        var result = await Creator(TheSourceActionNames(ActionInternalContact)).CreateAsync(EngineRoute, TheTask() with { IsTask = true }, FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().NotBe(EngineEventCreateOutcome.Created);
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task EngineCreate_AssignedTo_IsNeverDecided_ForAnActionRow_AndNothingIsRead()
    {
        // Must fire (owner 2026-12-10 covers Tasks): an engine row that is not a Task (IsTask defaults to false: a SystemAction, a completion
        // Action, a claim or a held item) stays unassigned, even when its source Action names someone, and no read is made for it.
        TheSourceActionUnder(OrdinaryMatter);
        var reads = TheSourceActionNames(ActionInternalContact);

        var result = await Creator(reads).CreateAsync(EngineRoute, TheTask(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created);
        var (_, _, fields) = _creates.Should().ContainSingle().Subject;
        fields.Keys.Should().NotContain(k => k.StartsWith("sprk_AssignedTo", StringComparison.OrdinalIgnoreCase) || k.Equals("sprk_assignedto", StringComparison.OrdinalIgnoreCase));
        reads.Verify(r => r.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Theory(DisplayName = "405d: people the producer has decided are written as they are, and nobody else is looked up: an empty answer stays empty")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EngineCreate_AssignedTo_OfAnAnswerAlreadyGiven(bool someone)
    {
        TheSourceActionUnder(OrdinaryMatter);
        var reads = TheSourceActionNames(ActionInternalContact);
        var given = Guid.Parse("a0130000-0000-4000-8000-0000000405d1");

        var result = await Creator(reads).CreateAsync(EngineRoute, TheTask() with
        {
            IsTask = true,
            Assignees = someone ? new Dictionary<TaskAssigneeSlot, Guid> { [TaskAssigneeRoles.Slots[0].Slot] = given } : [],
        }, FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created);
        var (_, _, fields) = _creates.Should().ContainSingle().Subject;
        if (someone)
            Bind(fields, EngineEventCreator.AssignedToBind).Should().Be($"/contacts({given:D})");
        else
            fields.Keys.Should().NotContain(k => k.StartsWith("sprk_AssignedTo", StringComparison.OrdinalIgnoreCase));
        reads.Verify(r => r.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task EngineCreate_AssignedTo_OfAHeldFieldChangeTask_IsTheSourceActionsInternalContact()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var held = new HeldFieldChange(Creator(TheSourceActionNames(ActionInternalContact)), NullLogger<HeldFieldChange>.Instance);

        var result = await held.RaiseAsync(EngineRoute, new HeldFieldChangeRequest(
            ParentEvent, TaskRight, EngineStamp, ParentEvent, EngineEventColumns.FinalDueDate, "2027-05-01", "2027-06-30", "trust.manual")
        {
            CorrelationId = FixedCorrelation,
        }, CancellationToken.None);

        result.Outcome.Should().Be(HeldFieldChangeOutcome.Raised, result.Code);
        var (_, _, fields) = _creates.Should().ContainSingle().Subject;
        Bind(fields, EngineEventCreator.AssignedToBind).Should().Be($"/contacts({ActionInternalContact:D})");
    }

    // ── Task 421 (owner 2026-12-10; uac-r2 conditions): Assigned To, 1 and 2 by role, from the record the Task is about ─────────

    private static readonly Guid MatterAttorney = Guid.Parse("a0130000-0000-4000-8000-0000000421a1");
    private static readonly Guid MatterParalegal = Guid.Parse("a0130000-0000-4000-8000-0000000421b1");
    private static readonly Guid MatterExternal = Guid.Parse("a0130000-0000-4000-8000-0000000421e1");

    /// <summary>The source Action's role read names its core matter; the matter names three people; all three are active contacts.</summary>
    private static Mock<Spaarke.Dataverse.IGenericEntityService> TheMatterNamesItsPeople(Guid matter)
    {
        var reads = TheSourceActionNames(ActionInternalContact);
        reads.Setup(r => r.RetrieveAsync("sprk_event", ParentEvent, It.Is<string[]>(c => c.Contains("sprk_regardingmatter")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_event", ParentEvent) { ["sprk_regardingmatter"] = new EntityReference("sprk_matter", matter) });
        reads.Setup(r => r.RetrieveAsync("sprk_matter", matter, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_matter", matter)
            {
                ["sprk_assignedattorney1"] = new EntityReference("contact", MatterAttorney),
                ["sprk_assignedparalegal1"] = new EntityReference("contact", MatterParalegal),
                ["sprk_assignedtoexternal"] = new EntityReference("contact", MatterExternal),
            });
        reads.Setup(r => r.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "contact"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([new Entity("contact", MatterAttorney), new Entity("contact", MatterParalegal), new Entity("contact", MatterExternal)]));
        return reads;
    }

    [Fact]
    public async Task EngineCreate_FillsTheThreeSlots_FromTheCoreMattersRoles_ThroughTheOneServerCreate()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var task = TheTask() with { IsTask = true, AssigneeRoles = new TaskAssigneeCodes("assignedAttorney1", "assignedParalegal1", "assignedToExternal") };

        var result = await Creator(TheMatterNamesItsPeople(OrdinaryMatter)).CreateAsync(EngineRoute, task, FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created, "the three slots are ordinary contact lookups the one server create writes");
        var (_, _, fields) = _creates.Should().ContainSingle().Subject;
        Bind(fields, "sprk_AssignedTo@odata.bind").Should().Be($"/contacts({MatterAttorney:D})");
        Bind(fields, "sprk_AssignedTo1@odata.bind").Should().Be($"/contacts({MatterParalegal:D})");
        Bind(fields, "sprk_AssignedTo2@odata.bind").Should().Be($"/contacts({MatterExternal:D})", "an external contact, read from the parent's column (owner decision)");
        Bind(fields, EngineEventCreator.RegardingEventBind).Should().Be($"/sprk_events({ParentEvent:D})", "an assigned engine row is always filed");
    }

    [Fact]
    public async Task EngineCreate_ARoleMap_OnARowThatIsNotATask_IsIgnored_AndNothingIsRead()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var reads = TheMatterNamesItsPeople(OrdinaryMatter);

        var result = await Creator(reads).CreateAsync(EngineRoute, TheTask() with { AssigneeRoles = new TaskAssigneeCodes("assignedAttorney1", "assignedParalegal1", null) },
            FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created);
        var (_, _, fields) = _creates.Should().ContainSingle().Subject;
        fields.Keys.Should().NotContain(k => k.StartsWith("sprk_AssignedTo", StringComparison.OrdinalIgnoreCase));
        reads.Invocations.Should().BeEmpty("Tasks only (task 404 condition 4)");
    }

    // ── C5 (2): an engine create under a Restricted parent inherits Restricted ─────────────────────────────────────

    [Fact]
    public async Task EngineCreate_UnderASourceActionOfARestrictedMatter_InheritsRestricted()
    {
        TheSourceActionUnder(OrdinaryMatter);
        _stamps.Set("sprk_matter", OrdinaryMatter, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Restricted))
            .Set("sprk_event", ParentEvent, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Restricted))
            .WithColumn("sprk_matter", InheritedAccessPermission.Column)
            .WithColumn("sprk_event", InheritedAccessPermission.Column);

        var result = await Creator().CreateAsync(EngineRoute, TheTask(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created);
        var (_, id, fields) = _creates.Should().ContainSingle().Subject;
        IntOf(fields, InheritedAccessPermission.Column)
            .Should().Be(InheritedAccessPermission.Restricted, "the Access Permission floor still runs for the engine (C2)");
    }

    // ── C3 / Q-305-1: a non-engine create naming a stamp or the origin Engine is refused ──────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NonEngineCreate_NamingTheOriginEngine_IsRefused_AndNothingIsCreated(bool asCaller)
    {
        TheSourceActionUnder(OrdinaryMatter);
        var request = await MappedRequest("sprk_event", new { sprk_eventname = "Forged", sprk_source = EngineEventColumns.EngineSourceValue, sprk_regardingevent = Lookup("sprk_event", ParentEvent) });

        var outcome = await Service().CreateAsync(
            request, asCaller ? AsCaller() : RecordCreationPrincipal.ForSystem(RecordRequester.Of(Caller, CallerOid)), CancellationToken.None);

        outcome.Refusal.Should().NotBeNull("only the engine route names the origin Engine (Q-305-1, must fire)");
        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn);
        outcome.Refusal.Code.Should().Be(RecordCreationService.EngineOriginRefusedCode, "the same check on the caller and the system branch");
        _createAttempts.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{\"sprk_source\":5}", true)]
    [InlineData("{\"sprk_source\":5.0}", true)]
    [InlineData("{\"sprk_source\":5e0}", true)]
    [InlineData("{\" SPRK_SOURCE \":\" 5.0 \"}", true)]
    [InlineData("{\"sprk_source\":4}", false)]
    [InlineData("{\"sprk_source\":null}", false)]
    public void TheOriginCheck_ReadsEveryNumericFormOfEngine(string body, bool refused)
    {
        var item = new DataverseWriteItemMapper.MappedItem(body, [EngineEventColumns.Source]);

        (RecordCreationService.EngineOriginRefusal(EngineEventColumns.Table, new RecordCreationRequest(EngineEventColumns.Table,
            new RecordCreationPayload.Mapped(item)), item, "event") is not null).Should().Be(refused, body);
    }

    [Theory]
    [InlineData("sprk_rulekey")]
    [InlineData("sprk_engineseal")] // task 405h
    public async Task NonEngineSystemCreate_NamingAStamp_IsRefusedAsWriterOnly(string stamp)
    {
        TheSourceActionUnder(OrdinaryMatter);
        var request = await MappedRequest("sprk_event", new Dictionary<string, object?>
        {
            ["sprk_eventname"] = "Forged",
            [stamp] = "X",
            ["sprk_regardingevent"] = Lookup("sprk_event", ParentEvent),
        });

        var outcome = await Service().CreateAsync(request, RecordCreationPrincipal.ForSystem(), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode, "no engine route, no stamps (C3)");
        _createAttempts.Should().BeEmpty();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task NonEngineCreate_NamingAnotherOrigin_IsNotRefusedByTheEngineCheck(int origin)
    {
        TheSourceActionUnder(OrdinaryMatter);
        var request = await MappedRequest("sprk_event", new { sprk_eventname = "Hearing", sprk_source = origin, sprk_regardingevent = Lookup("sprk_event", ParentEvent) });

        var outcome = await Service().CreateAsync(request, RecordCreationPrincipal.ForSystem(), CancellationToken.None);

        outcome.Refusal?.Code.Should().NotBe(RecordCreationService.EngineOriginRefusedCode, "only the Engine value is the engine's (must not fire)");
        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
    }

    [Fact]
    public async Task EngineRoute_OnACallersCreate_OrAnotherTable_OrUnknown_IsAnArgumentError()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var request = await MappedRequest("sprk_event", new { sprk_eventname = "Hearing", sprk_regardingevent = Lookup("sprk_event", ParentEvent) });

        await FluentActions.Awaiting(() => Service().CreateAsync(request with { EngineRoute = EngineRoute }, AsCaller(), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>("a caller never writes the engine's stamps");
        await FluentActions.Awaiting(() => Service().CreateAsync(
                request with { EngineRoute = new EngineRunRoute(EngineRunKind.Unknown, EngineRunId) }, RecordCreationPrincipal.ForSystem(), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        var matter = await MappedRequest("sprk_matter", new { sprk_mattername = "Acme" });
        await FluentActions.Awaiting(() => Service().CreateAsync(matter with { EngineRoute = EngineRoute }, RecordCreationPrincipal.ForSystem(), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        _createAttempts.Should().BeEmpty();
    }

    // ── The claim: a duplicate intent key is "held", never a fault, and nothing is written ─────────────────────────

    [Fact]
    public async Task EngineCreate_WhoseIntentKeyIsTaken_IsTheClaimHeld()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var holder = Guid.Parse("a0130000-0000-4000-8000-0000000004c1");
        _createFaults.Enqueue(NumberTaken());
        _readBack.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([new Entity("sprk_event", holder) { [EngineEventColumns.RunId] = EngineRunId.ToString("D") }]));
        var reads = new Mock<Spaarke.Dataverse.IGenericEntityService>();
        reads.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([new Entity("sprk_event", holder) { [EngineEventColumns.RunId] = EngineRunId.ToString("D") }]));

        var result = await Creator(reads).CreateAsync(EngineRoute, TheTask(), FixedCorrelation, CancellationToken.None);

        result.Should().Be(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, holder));
        _creates.Should().BeEmpty();
        _createAttempts.Should().ContainSingle("a held claim is never retried");
    }

    [Fact]
    public void EngineCreate_ColumnsNamingAStampTheOriginOrAFiling_AreRefusedBeforeAnything()
    {
        // Task 403 (uac-r2 review of 402, F4 and K): the regarding pair, the Access Permission and the event number are not an outcome's
        // either: a second filing would decide nothing about the owner or the Access Permission (C4), and a named number is never retried.
        foreach (var key in new[]
                 {
                     EngineEventColumns.RuleKey, EngineEventColumns.Source, "ownerid", "sprk_RegardingMatter@odata.bind",
                     "sprk_regardingrecordid", "sprk_RegardingRecordType@odata.bind", "sprk_regardingrecordtype",
                     Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column, "sprk_eventnumber", "sprk_AssignedTo@odata.bind",
                     "sprk_eventname.x", "statecode", "SPRK_EventName", " sprk_eventname",
                 })
        {
            var act = () => EngineEventCreator.BodyOf(EngineRoute, TheTask(new Dictionary<string, object?> { [key] = "x" }));
            act.Should().Throw<ArgumentException>(key);
        }

        var unknown = () => EngineEventCreator.BodyOf(new EngineRunRoute(EngineRunKind.Unknown, EngineRunId), TheTask());
        unknown.Should().Throw<InvalidOperationException>("FR-14: never a bare engine row");

        foreach (var key in EngineEventCreator.OutcomeColumns)
        {
            var allowed = () => EngineEventCreator.BodyOf(EngineRoute, TheTask(new Dictionary<string, object?> { [key] = "x" }));
            allowed.Should().NotThrow(key);
        }
    }

    // ── Task 403 (uac-r2 review of 402, F3): compensation deletes only the claim THIS run holds, on the real creator ─────

    private static readonly Guid ClaimRow = Guid.Parse("a0130000-0000-4000-8000-0000000004c1");

    [Theory]
    [InlineData("other-event")]
    [InlineData("other-run")]
    [InlineData("no-holder")]
    public async Task ReleaseClaim_OfARowThisRunDoesNotHold_IsFalse_AndDeletesNothing(string which)
    {
        var reads = new Mock<Spaarke.Dataverse.IGenericEntityService>();
        var holder = TheClaimRow();
        if (which == "other-event")
            holder.Id = Guid.NewGuid();
        else if (which == "other-run")
            holder[EngineEventColumns.RunId] = Guid.NewGuid().ToString("D");
        holder.Sealed();
        reads.Setup(r => r.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(EngineApp);
        reads.Setup(r => r.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(which == "no-holder" ? [] : [holder]));

        var released = await Creator(reads).ReleaseClaimAsync(EngineRoute, ClaimRow, EngineIntentKey, CancellationToken.None);

        released.Should().BeFalse();
        reads.Verify(r => r.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task ReleaseClaim_OfTheRowThisRunHolds_DeletesExactlyIt()
    {
        var reads = new Mock<Spaarke.Dataverse.IGenericEntityService>();
        reads.Setup(r => r.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([TheClaimRow()]));
        reads.Setup(r => r.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(EngineApp);

        var released = await Creator(reads).ReleaseClaimAsync(EngineRoute, ClaimRow, EngineIntentKey, CancellationToken.None);

        released.Should().BeTrue();
        reads.Verify(r => r.DeleteAsync(EngineEventColumns.Table, ClaimRow, It.IsAny<CancellationToken>()), Times.Once());
    }

    /// <summary>The claim row as this run's create left it (task 405h: with its seal).</summary>
    private static Entity TheClaimRow() => new Entity(EngineEventColumns.Table, ClaimRow)
    {
        [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
        [EngineEventColumns.RunId] = EngineRunId.ToString("D"),
        [EngineEventColumns.IntentKey] = EngineIntentKey,
        [EngineEventColumns.RuleKey] = EngineStamp.RuleKey,
        [EngineEventColumns.RuleVersion] = EngineStamp.RuleVersion,
        [EngineEventColumns.ReleaseId] = EngineStamp.ReleaseId,
        [EngineEventColumns.ContentHash] = EngineStamp.ContentHash,
        ["createdby"] = new EntityReference("systemuser", EngineApp),
    }.Sealed();

    private static int? IntOf(IReadOnlyDictionary<string, object?> fields, string key) =>
        fields.TryGetValue(key, out var value)
            ? value switch
            {
                JsonElement { ValueKind: JsonValueKind.Number } element => element.GetInt32(),
                int number => number,
                OptionSetValue choice => choice.Value,
                _ => null,
            }
            : null;

    private static string? StringOf(IReadOnlyDictionary<string, object?> fields, string key) =>
        fields.TryGetValue(key, out var value)
            ? value is JsonElement { ValueKind: JsonValueKind.String } element ? element.GetString() : value?.ToString()
            : null;
}
