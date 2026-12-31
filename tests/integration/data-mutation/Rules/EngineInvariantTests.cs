using System.Data;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Events;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Events;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using CreateEventRequest = Sprk.Bff.Api.Api.Events.Dtos.CreateEventRequest;

namespace Sprk.Bff.Api.Tests.DataMutation.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 305 (FR-14; ontology D-27 / D-63 Path A; ADR-002 one owner, fail closed): the engine's write invariants on
/// <c>sprk_event</c>.
/// <list type="bullet">
/// <item>The engine stamps (<see cref="EngineEventColumns.WriterOnly"/>) are <c>RecordTableRule.WriterOnlyColumns</c>: every generic writer
/// (the Update Record node, the action seam's confirmed proposal, a playbook's output mapping, the field-mapping push, a person's create and the
/// app-only create) refuses a payload naming one; an edit of any other column of an engine Task is still written and leaves the stamps alone.</item>
/// <item>The origin (<c>sprk_source</c>) is fixed after create on every BFF update path and mapping-protected.</item>
/// <item>The user due-date route never names the final due date or a stamp; the engine route (<see cref="EngineEventWriter"/>) writes both,
/// only on an engine Task, only with a known route and a complete stamp, and never over a value the manual-value guard holds.</item>
/// </list>
/// Seeding proofs (each guard removed, the named test fails) are recorded in <c>projects/spaarke-rules-engine-r1/notes/task-305-engine-write-invariants.md</c>.
/// </summary>
public class EngineInvariantTests
{
    private const string Event = EngineEventColumns.Table;
    private static readonly string Code = RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode;

    private static readonly Guid Row = Guid.Parse("e3050000-0000-0000-0000-0000000e0e01");
    private static readonly Guid Caller = Guid.Parse("e3050000-0000-0000-0000-0000000e0eca");
    private static readonly Guid App = Guid.Parse("e3050000-0000-0000-0000-0000000e0ea9");
    private static readonly Guid RunId = Guid.Parse("e3050000-0000-0000-0000-0000000e0e7a");

    private const string Hash = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string OtherHash = "sha256:fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

    private static readonly EngineRunRoute Route = new(EngineRunKind.Recalculation, RunId);
    private static readonly EngineEventStamp Stamp = new("US-PAT-NONFINAL-RESPONSE", "3", "docketing/us/2027.Q1.1", Hash);

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    /// <summary>The rule key in every form a writer sends it.</summary>
    public static TheoryData<string> RuleKeyForms() => new()
    {
        EngineEventColumns.RuleKey,
        $" {EngineEventColumns.RuleKey.ToUpperInvariant()} ",
        "sprk_RuleKey",
        $"{EngineEventColumns.RuleKey}@odata.bind",
        $"_{EngineEventColumns.RuleKey}_value",
        EngineEventColumns.EngineSeal, // task 405h
        "sprk_EngineSeal",
    };

    /// <summary>Every writer-only column.</summary>
    public static TheoryData<string> EveryStamp()
    {
        var data = new TheoryData<string>();
        foreach (var column in EngineEventColumns.WriterOnly)
            data.Add(column);
        return data;
    }

    // ── The registry ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "305: sprk_event declares the engine stamps writer-only and mapping-protected, and its origin fixed after create")]
    public void TheRegistry_DeclaresTheEngineInvariants()
    {
        var rule = RecordTableRules.Get(Event);

        // Data-onboarding task 041: beside the engine's own columns, the Don't Monitor flag, which the engine does not write either.
        rule.WriterOnlyColumns.Should().BeEquivalentTo([.. EngineEventColumns.WriterOnly, "sprk_dontmonitor"]);
        EngineEventColumns.WriterOnly.Should().NotContain("sprk_dontmonitor");
        rule.WriterOnlyColumns.Should().Contain(["sprk_rulekey", "sprk_ruleversion", "sprk_releaseid", "sprk_contenthash", "sprk_runid",
            "sprk_blockid", "sprk_intentkey", "sprk_engineseal", "sprk_completionoutcome", "sprk_intakechannel", "sprk_confidenceband", "sprk_officetimezone"]);
        rule.WriterOnlyColumns.Should().NotContain(["sprk_source", "sprk_finalduedate", "sprk_duedate", "sprk_description"],
            "a person still names the origin at create (User), and these are ordinary columns");
        rule.MappingProtectedColumns.Should().Contain("sprk_eventnumber").And.Contain("sprk_source").And.Contain(EngineEventColumns.WriterOnly);
        rule.FixedAfterCreateColumns.Should().BeEquivalentTo(["sprk_source"]);
        rule.TableServerOwnedColumns.Should().BeEquivalentTo(["sprk_dontmonitor"], "the origin is not on it: the events create names its origin (User) as the caller");
        rule.CreatedOnlyByItsWriter.Should().BeFalse("only the stamps are the engine's: a person still creates and edits events");
    }

    // ── The one refusal every generic writer asks ──────────────────────────────────────────────────────────────

    [Theory(DisplayName = "305: every stamp column is refused to every write identity (app-only, the push's caller, a playbook)")]
    [MemberData(nameof(EveryStamp))]
    public void EveryStamp_IsRefused_ForEveryIdentity(string column)
    {
        foreach (var identity in new[]
                 {
                     InheritedAccessPermission.WriteIdentity.AppOnly, InheritedAccessPermission.WriteIdentity.Caller,
                     InheritedAccessPermission.WriteIdentity.Playbook,
                 })
        {
            // Non-null first: `?.RefusalCode.Should()` would skip the assertion on a null refusal (task 411-pre).
            var refusal = InheritedAccessPermission.RefuseAppOnlyWrite(Event, [column], identity);
            refusal.Should().NotBeNull($"{column} as {identity}");
            refusal!.RefusalCode.Should().Be(Code, $"{column} as {identity}");
        }

        RecordTableRules.RefuseWriterOnlyColumns(Event, [column])!.Reason.Should().StartWith($"{column} of a {Event} ");
    }

    [Theory(DisplayName = "305: the rule key is refused in every key form a writer sends")]
    [MemberData(nameof(RuleKeyForms))]
    public void TheRuleKey_IsRefused_InEveryForm(string key)
    {
        var refusal = RecordTableRules.RefuseWriterOnlyColumns($"  {Event.ToUpperInvariant()} ", [key]);
        refusal.Should().NotBeNull(key);
        refusal!.RefusalCode.Should().Be(Code, key);
    }

    [Fact(DisplayName = "305 must-not-fire: ordinary event columns, neighbouring names and the same names on another table are not refused")]
    public void OtherWrites_AreNotRefused()
    {
        foreach (var column in new[] { "sprk_description", "sprk_duedate", "sprk_finalduedate", "sprk_basedate", "sprk_rulekeys", "xsprk_rulekey" })
            RecordTableRules.RefuseWriterOnlyColumns(Event, [column]).Should().BeNull(column);

        // The release row carries a release id and a content hash of its own (task 302): not this table's rule.
        RecordTableRules.RefuseWriterOnlyColumns("sprk_ruleset", [EngineEventColumns.ReleaseId, EngineEventColumns.ContentHash]).Should().BeNull();
        RecordTableRules.RefuseWriterOnlyColumns("sprk_todo", [EngineEventColumns.RuleKey]).Should().BeNull();
    }

    // ── Creates: the person's create (the chat create tool, the child-record route, the Do-lane create) and the typed builders ──────────

    [Fact(DisplayName = "305: a person's create of an event naming a stamp is refused before anything is written; one naming only ordinary columns is not")]
    public void APersonsCreate_NamingAStamp_IsRefused()
    {
        var rule = RecordTableRules.Get(Event);

        var refused = RecordCreationService.CallerBlockedColumnRefusal(rule, "event", ["sprk_eventname", EngineEventColumns.RuleKey]);
        refused.Should().NotBeNull();
        refused!.Code.Should().Be(Code);

        RecordCreationService.CallerBlockedColumnRefusal(rule, "event", ["sprk_eventname", "sprk_duedate", "sprk_source"]).Should().BeNull(
            "the events create names its origin (User) and ordinary columns");
    }

    [Fact(DisplayName = "305: the events create builder never names a stamp, and names the origin User whatever the request")]
    public void TheEventsCreateBuilder_NamesNoStamp()
    {
        var payload = EventsCapability.BuildCreatePayload(
            new CreateEventRequest("Respond", "d", Guid.NewGuid(), Guid.NewGuid(), "M", 1,
                new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 2), new DateOnly(2027, 1, 3), 2),
            regarding: null, assignedToContactId: Guid.NewGuid());

        payload.Keys.Should().NotIntersectWith(EngineEventColumns.WriterOnly);
        payload.Keys.Should().NotContain(EngineEventColumns.FinalDueDate);
        payload[EngineEventColumns.Source].Should().Be(0, "User; Engine (5) is the engine route's");
    }

    [Fact(DisplayName = "305: the external event PATCH's allow-list (a person's edit) holds no stamp and no final due date")]
    public void TheExternalEventPatch_AllowsNoStamp()
    {
        ExternalDataService.EventUpdateColumns.Select(SecureRootColumn).Should().NotIntersectWith(EngineEventColumns.WriterOnly);
        ExternalDataService.EventUpdateColumns.Select(SecureRootColumn).Should().NotContain([EngineEventColumns.FinalDueDate, EngineEventColumns.Source]);
    }

    private static string SecureRootColumn(string key) => Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(key);

    // ── The Update Record node (configuration) and the action seam's confirmed proposal (AS the person) ───────────────────

    [Theory(DisplayName = "305: the Update Record node is refused a stamp, and nothing is written")]
    [MemberData(nameof(RuleKeyForms))]
    public async Task TheUpdateRecordNode_IsRefusedAStamp(string key)
    {
        var write = () => Core().UpdateAsync(
            new UpdateRecordActionInput(Event, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { ["sprk_description"] = "x", [key] = "FORGED" }, Lookups: null),
            CancellationToken.None);

        (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(Code, key);
        _writes.Invocations.Should().BeEmpty(key);
    }

    [Theory(DisplayName = "305: IActionSeam.UpdateRecordAsync's confirmed proposal, written AS the person, is refused a stamp too (the column check alone)")]
    [MemberData(nameof(EveryStamp))]
    public async Task TheConfirmedProposal_IsRefusedAStamp(string column)
    {
        var write = () => Core().UpdateAsync(
            new UpdateRecordActionInput(Event, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { [column] = "FORGED" }, Lookups: null,
                ImpersonateSystemUserId: Caller, PayloadSource: UpdateRecordPayloadSource.ConfirmedProposal),
            CancellationToken.None);

        var refusal = (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        refusal.RefusalCode.Should().Be(Code, column);
        refusal.Message.Should().StartWith("The update was NOT written: ").And.Contain(column);
        _writes.Invocations.Should().BeEmpty(column);
    }

    [Fact(DisplayName = "305 must-not-fire: a person's confirmed edit of an engine Task's other columns is written and names no stamp")]
    public async Task TheConfirmedProposal_OtherColumns_AreWritten()
    {
        await Core().UpdateAsync(
            new UpdateRecordActionInput(Event, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { ["sprk_description"] = "client called", ["sprk_eventname"] = "Respond" },
                Lookups: null, ImpersonateSystemUserId: Caller, PayloadSource: UpdateRecordPayloadSource.ConfirmedProposal),
            CancellationToken.None);

        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            Event, Row,
            It.Is<Dictionary<string, object?>>(f => f.Count == 2 && f.ContainsKey("sprk_description") && f.ContainsKey("sprk_eventname")
                                                     && !f.Keys.Intersect(EngineEventColumns.WriterOnly).Any()),
            Caller, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "305: the origin of an event is fixed after create on the node and on a confirmed proposal (Engine cannot be set or removed)")]
    public async Task TheOrigin_IsFixedAfterCreate()
    {
        foreach (var (value, source, impersonate) in new (string, UpdateRecordPayloadSource, Guid?)[]
                 {
                     ("5", UpdateRecordPayloadSource.Configuration, null),
                     ("0", UpdateRecordPayloadSource.ConfirmedProposal, Caller),
                 })
        {
            var write = () => Core().UpdateAsync(
                new UpdateRecordActionInput(Event, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { [EngineEventColumns.Source] = value }, Lookups: null,
                    ImpersonateSystemUserId: impersonate, PayloadSource: source),
                CancellationToken.None);

            (await write.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode
                .Should().Be(RecordTableRules.FixedAfterCreateReasonCode, $"{value} via {source}");
        }

        RecordTableRules.RefuseFixedAfterCreateColumns(Event, ["sprk_Source"]).Should().NotBeNull();
        RecordTableRules.RefuseFixedAfterCreateColumns(Event, ["sprk_sourcedocument"])?.RefusalCode.Should().NotBe(RecordTableRules.FixedAfterCreateReasonCode);
        _writes.Invocations.Should().BeEmpty();
    }

    // ── A playbook's output mapping and the field-mapping push ─────────────────────────────────────────────────────

    [Theory(DisplayName = "305: a playbook's output mapping is refused a stamp, and nothing is written")]
    [MemberData(nameof(RuleKeyForms))]
    public async Task TheOutputMapping_IsRefusedAStamp(string key)
    {
        var mapping = () => Handler().UpdateAsync(
            Event, Row, new Dictionary<string, object?> { [key] = "FORGED" }, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);

        (await mapping.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(Code, key);
        _writes.Invocations.Should().BeEmpty(key);
    }

    [Fact(DisplayName = "305: a field-mapping push rule aimed at a stamp is skipped; the rest of the push is written as the caller")]
    public async Task TheFieldMappingPush_SkipsAStampRule()
    {
        var (updated, failed, skipped, errors, results) = await Push(Rule("sprk_name", "sprk_description"), Rule("sprk_name", EngineEventColumns.RuleKey));

        (updated, failed, skipped).Should().Be((1, 0, 0));
        errors.Should().BeEmpty();
        results.Should().ContainSingle(r => r.Status == FieldMappingStatus.Skipped).Which.ErrorMessage.Should().Contain(EngineEventColumns.RuleKey);
        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            Event, Row, It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey("sprk_description")),
            Caller, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "405h: a field-mapping push rule aimed at the seal is skipped; the rest is written")]
    public async Task TheFieldMappingPush_SkipsASealRule()
    {
        var (updated, _, _, _, results) = await Push(Rule("sprk_name", "sprk_description"), Rule("sprk_name", "sprk_engineseal"));

        updated.Should().Be(1);
        results.Should().ContainSingle(r => r.Status == FieldMappingStatus.Skipped).Which.ErrorMessage.Should().Contain("sprk_engineseal");
        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            Event, Row, It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey("sprk_description")), Caller, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "Record number: a field-mapping push rule aimed at the event's number is skipped; the rest is written")]
    public async Task TheFieldMappingPush_SkipsARuleAimedAtTheRecordNumber()
    {
        var (updated, failed, skipped, errors, results) = await Push(Rule("sprk_name", "sprk_description"), Rule("sprk_name", "sprk_eventnumber"));

        (updated, failed, skipped).Should().Be((1, 0, 0));
        errors.Should().BeEmpty();
        results.Should().ContainSingle(r => r.Status == FieldMappingStatus.Skipped).Which.ErrorMessage
            .Should().Contain("sprk_eventnumber").And.Contain("cannot be changed");
        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            Event, Row, It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey("sprk_description")),
            Caller, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "Record number: a playbook's output mapping is refused the event's number, and nothing is written")]
    public async Task TheOutputMapping_IsRefusedTheRecordNumber()
    {
        var mapping = () => Handler().UpdateAsync(
            Event, Row, new Dictionary<string, object?> { ["sprk_EventNumber"] = "EVT-999999" }, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);

        (await mapping.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(RecordTableRules.FixedAfterCreateReasonCode);
        _writes.Invocations.Should().BeEmpty();
    }

    // ── The user due-date route (Path A: it keeps refusing the final due date) ─────────────────────────────────────

    [Fact(DisplayName = "305 Path A: the user due-date route binds only a due date and an assignee, and its PATCH never names the final due date or a stamp")]
    public void TheUserRoute_NeverNamesTheFinalDueDateOrAStamp()
    {
        typeof(UpdateEventDueAssigneeRequest).GetProperties().Select(p => p.Name).Should().BeEquivalentTo(["DueDate", "AssigneeContactId"],
            "a body naming sprk_finalduedate or sprk_rulekey binds nothing");

        var contact = Guid.NewGuid();
        foreach (var request in new[]
                 {
                     new UpdateEventDueAssigneeRequest(new DateOnly(2027, 2, 1), null),
                     new UpdateEventDueAssigneeRequest(null, contact),
                     new UpdateEventDueAssigneeRequest(new DateOnly(2027, 2, 1), contact),
                 })
        {
            var names = JsonDocument.Parse(EventDueAssigneeWrite.BuildPatchJson(request, contact, DateTimeOffset.UnixEpoch))
                .RootElement.EnumerateObject().Select(p => SecureRootColumn(p.Name)).ToList();
            names.Should().NotContain(EngineEventColumns.FinalDueDate).And.NotIntersectWith(EngineEventColumns.WriterOnly)
                .And.NotContain(EngineEventColumns.Source);
        }
    }

    // ── The engine route: EngineEventWriter ───────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "305: an engine write to an engine Task sets the final due date and re-stamps it, conditionally on the row version read")]
    public async Task TheEngineRoute_WritesTheFinalDueDateAndTheStamps()
    {
        var world = new EngineWorld(EngineRow());
        var restamp = Stamp with { RuleVersion = "4", ReleaseId = "docketing/us/2027.Q2.1", ContentHash = OtherHash, EngineVersion = "1.2.0" };

        var result = await world.Writer().UpdateAsync(Route, new EngineEventUpdate(Row, restamp) { FinalDueDate = new DateOnly(2027, 6, 30) },
            CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written);
        result.Held.Should().BeEmpty();
        var fields = world.Written.Should().ContainSingle().Which;
        world.WrittenVersion.Should().Be("42");
        fields[EngineEventColumns.FinalDueDate].Should().Be(new DateTime(2027, 6, 30, 0, 0, 0, DateTimeKind.Unspecified));
        ((DateTime)fields[EngineEventColumns.FinalDueDate]).Kind.Should().Be(DateTimeKind.Unspecified, "a Date Only value is pinned to its date");
        fields[EngineEventColumns.RuleVersion].Should().Be("4");
        fields[EngineEventColumns.ReleaseId].Should().Be("docketing/us/2027.Q2.1");
        fields[EngineEventColumns.ContentHash].Should().Be(OtherHash);
        fields[EngineEventColumns.RunId].Should().Be(RunId.ToString("D"));
        fields[EngineEventColumns.EngineVersion].Should().Be("1.2.0");
        fields.Keys.Should().NotContain([EngineEventColumns.RuleKey, EngineEventColumns.IntentKey, EngineEventColumns.BlockId,
            EngineEventColumns.MemberKey, EngineEventColumns.Source], "identity stamps and the origin are never rewritten");
    }

    [Fact(DisplayName = "305: an engine create's stamp columns carry the four required stamps, the run and the origin Engine")]
    public void TheEngineCreate_StampsComplete()
    {
        var columns = EngineEventWriter.CreateStampColumns(Route, Stamp);

        columns[EngineEventColumns.Source].Should().BeOfType<OptionSetValue>().Which.Value.Should().Be(5);
        columns[EngineEventColumns.RuleKey].Should().Be(Stamp.RuleKey);
        columns[EngineEventColumns.RuleVersion].Should().Be("3");
        columns[EngineEventColumns.ReleaseId].Should().Be(Stamp.ReleaseId);
        columns[EngineEventColumns.ContentHash].Should().Be(Hash);
        columns[EngineEventColumns.RunId].Should().Be(RunId.ToString("D"));

        var unstamped = () => EngineEventWriter.CreateStampColumns(Route, Stamp with { ContentHash = "" });
        unstamped.Should().Throw<InvalidOperationException>().WithMessage(EngineEventWriter.StampIncompleteCode + "*");
        var unrouted = () => EngineEventWriter.CreateStampColumns(new EngineRunRoute(EngineRunKind.Unknown, RunId), Stamp);
        unrouted.Should().Throw<InvalidOperationException>().WithMessage(EngineEventWriter.RouteUnknownCode + "*");
    }

    private static readonly IReadOnlyDictionary<string, EngineRunRoute?> UnknownRouteCases = new Dictionary<string, EngineRunRoute?>
    {
        ["no route"] = null,
        ["kind Unknown"] = new EngineRunRoute(EngineRunKind.Unknown, RunId),
        ["undefined kind"] = new EngineRunRoute((EngineRunKind)99, RunId),
        ["no run id"] = new EngineRunRoute(EngineRunKind.Recalculation, Guid.Empty),
    };

    public static TheoryData<string> UnknownRoutes() => new(UnknownRouteCases.Keys);

    [Theory(DisplayName = "305 fail closed: a write whose engine route cannot be determined is refused before anything is read or written")]
    [MemberData(nameof(UnknownRoutes))]
    public async Task AnUnknownRoute_IsRefused(string why)
    {
        var route = UnknownRouteCases[why];
        var world = new EngineWorld(EngineRow());

        var result = await world.Writer().UpdateAsync(route!, new EngineEventUpdate(Row, Stamp) { FinalDueDate = new DateOnly(2027, 6, 30) },
            CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Refused);
        result.ReasonCode.Should().Be(EngineEventWriter.RouteUnknownCode);
        world.Reads.Should().Be(0);
        world.Written.Should().BeEmpty();
    }

    private static readonly IReadOnlyDictionary<string, EngineEventStamp?> IncompleteStampCases = new Dictionary<string, EngineEventStamp?>
    {
        ["null"] = null,
        ["no rule key"] = Stamp with { RuleKey = " " },
        ["no rule version"] = Stamp with { RuleVersion = "" },
        ["no release"] = Stamp with { ReleaseId = "" },
        ["no content hash"] = Stamp with { ContentHash = "" },
        ["malformed hash"] = Stamp with { ContentHash = "sha256:XYZ" },
        ["rule key too long"] = Stamp with { RuleKey = new string('k', 201) },
        ["empty engine version"] = Stamp with { EngineVersion = "" },
    };

    public static TheoryData<string> IncompleteStamps() => new(IncompleteStampCases.Keys);

    [Theory(DisplayName = "305: an engine write without the rule key, version, release and content hash fails, and nothing is written (FR-14)")]
    [MemberData(nameof(IncompleteStamps))]
    public async Task AnIncompleteStamp_IsRefused(string why)
    {
        var stamp = IncompleteStampCases[why];
        var world = new EngineWorld(EngineRow());

        var result = await world.Writer().UpdateAsync(Route, new EngineEventUpdate(Row, stamp!) { FinalDueDate = new DateOnly(2027, 6, 30) },
            CancellationToken.None);

        result.ReasonCode.Should().Be(EngineEventWriter.StampIncompleteCode, why);
        world.Written.Should().BeEmpty(why);
    }

    public static TheoryData<string, Entity> NotEngineRows()
    {
        var person = EngineRow();
        person[EngineEventColumns.Source] = new OptionSetValue(0);
        var originOnly = EngineRow();
        originOnly.Attributes.Remove(EngineEventColumns.RuleKey);
        var noOrigin = EngineRow();
        noOrigin.Attributes.Remove(EngineEventColumns.Source);
        var migrated = EngineRow();
        migrated[EngineEventColumns.Source] = new OptionSetValue(4);
        var noHash = EngineRow();
        noHash[EngineEventColumns.ContentHash] = "";
        return new()
        {
            { "a person's Task with copied stamps", person },
            { "origin Engine without a rule key", originOnly },
            { "no origin read", noOrigin },
            { "a migrated Task", migrated },
            { "an empty content hash", noHash },
        };
    }

    [Theory(DisplayName = "305 Path A: the engine never writes the final due date of a Task that is not an engine Task")]
    [MemberData(nameof(NotEngineRows))]
    public async Task ANonEngineTask_IsRefused(string why, Entity row)
    {
        var world = new EngineWorld(row);

        var result = await world.Writer().UpdateAsync(Route, new EngineEventUpdate(Row, Stamp) { FinalDueDate = new DateOnly(2027, 6, 30) },
            CancellationToken.None);

        result.ReasonCode.Should().Be(EngineEventWriter.NotEngineEventCode, why);
        world.Written.Should().BeEmpty(why);
    }

    [Fact(DisplayName = "305: an engine write naming another rule's key is refused; a missing event is not found; a missing row version is refused")]
    public async Task OtherRefusals()
    {
        var mismatch = new EngineWorld(EngineRow());
        (await mismatch.Writer().UpdateAsync(Route, new EngineEventUpdate(Row, Stamp with { RuleKey = "US-PAT-OTHER" }), CancellationToken.None))
            .ReasonCode.Should().Be(EngineEventWriter.RuleKeyMismatchCode);
        mismatch.Written.Should().BeEmpty();

        var absent = new EngineWorld(null);
        (await absent.Writer().UpdateAsync(Route, new EngineEventUpdate(Row, Stamp), CancellationToken.None))
            .Outcome.Should().Be(EngineEventWriteOutcome.NotFound);

        var unversioned = EngineRow();
        unversioned.RowVersion = null;
        unversioned.Attributes.Remove("versionnumber");
        var noVersion = new EngineWorld(unversioned);
        (await noVersion.Writer().UpdateAsync(Route, new EngineEventUpdate(Row, Stamp), CancellationToken.None))
            .ReasonCode.Should().Be(EngineEventWriter.RowVersionUnknownCode);
        noVersion.Written.Should().BeEmpty();

        var empty = new EngineWorld(EngineRow());
        (await empty.Writer().UpdateAsync(Route, new EngineEventUpdate(Guid.Empty, Stamp), CancellationToken.None))
            .ReasonCode.Should().Be(EngineEventWriter.InvalidEventCode);
    }

    [Fact(DisplayName = "305 manual values win: a stored final due date the engine cannot prove its own is held, never overwritten")]
    public async Task AStoredValue_IsHeld_ByTheFailClosedGuard()
    {
        var row = EngineRow();
        row[EngineEventColumns.FinalDueDate] = new DateTime(2027, 5, 1);
        var world = new EngineWorld(row);

        var result = await world.Writer().UpdateAsync(Route, new EngineEventUpdate(Row, Stamp) { FinalDueDate = new DateOnly(2027, 6, 30) },
            CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Held);
        result.Held.Should().ContainSingle().Which.Should().Be(
            new EngineHeldField(EngineEventColumns.FinalDueDate, FailClosedManualValueGuard.ProvenanceUnknownCode));
        world.Written.Should().BeEmpty();

        // Must not fire: the same value is no change, so it is written (and the stamps with it).
        var same = new EngineWorld(row);
        (await same.Writer().UpdateAsync(Route, new EngineEventUpdate(Row, Stamp) { FinalDueDate = new DateOnly(2027, 5, 1) }, CancellationToken.None))
            .Outcome.Should().Be(EngineEventWriteOutcome.Written);
    }

    [Fact(DisplayName = "305 hook for 404: the manual-value guard is asked with the stored row and decides; a Write decision is applied")]
    public async Task TheManualValueHook_Decides()
    {
        var row = EngineRow();
        row[EngineEventColumns.FinalDueDate] = new DateTime(2027, 5, 1);
        var guard = new Mock<IEngineManualValueGuard>();
        EngineFieldWrite? asked = null;
        guard.Setup(g => g.DecideAsync(It.IsAny<EngineFieldWrite>(), It.IsAny<CancellationToken>()))
            .Callback<EngineFieldWrite, CancellationToken>((w, _) => asked = w)
            .ReturnsAsync(EngineFieldDecision.Write);
        var world = new EngineWorld(row);

        var result = await world.Writer(guard.Object).UpdateAsync(Route, new EngineEventUpdate(Row, Stamp) { FinalDueDate = new DateOnly(2027, 6, 30) },
            CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written);
        asked!.Column.Should().Be(EngineEventColumns.FinalDueDate);
        asked.CurrentValue.Should().Be(new DateOnly(2027, 5, 1));
        asked.ProposedValue.Should().Be(new DateOnly(2027, 6, 30));
        asked.StoredRow.Should().BeSameAs(row);
        asked.Route.Should().Be(Route);
        world.Written.Single()[EngineEventColumns.FinalDueDate].Should().Be(new DateTime(2027, 6, 30));
    }

    [Fact(DisplayName = "305: a row changed between the read and the write is a conflict, never an overwrite")]
    public async Task AConcurrentEdit_IsAConflict()
    {
        var world = new EngineWorld(EngineRow()) { Concurrent = true };

        var result = await world.Writer().UpdateAsync(Route, new EngineEventUpdate(Row, Stamp) { FinalDueDate = new DateOnly(2027, 6, 30) },
            CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Conflict);
        result.ReasonCode.Should().Be(EngineEventWriter.RowChangedCode);
    }

    [Fact(DisplayName = "305: IsEngineStamped needs the origin Engine and all four stamps")]
    public void IsEngineStamped_MustFireAndMustNotFire()
    {
        EngineEventColumns.IsEngineStamped(EngineRow()).Should().BeTrue();
        foreach (var item in NotEngineRows())
            EngineEventColumns.IsEngineStamped((Entity)item[1]).Should().BeFalse((string)item[0]);
    }

    // ── Task 411-pre: the office zone (sprk_officetimezone) is writer-only ──────────────────────────────────────────

    /// <summary>The office zone column in the key forms a writer sends, named here (not read from the list under test).</summary>
    public static TheoryData<string> OfficeZoneForms() => new()
    {
        "sprk_officetimezone",
        " SPRK_OFFICETIMEZONE ",
        "sprk_OfficeTimeZone",
    };

    [Theory(DisplayName = "411-pre must-fire: the office zone is refused to every write identity, in every key form")]
    [MemberData(nameof(OfficeZoneForms))]
    public void TheOfficeZone_IsRefused_ForEveryIdentity(string key)
    {
        // Not `?.`: a null refusal must fail the assertion, not skip it.
        var column = RecordTableRules.RefuseWriterOnlyColumns(Event, [key]);
        column.Should().NotBeNull(key);
        column!.RefusalCode.Should().Be(Code, key);
        foreach (var identity in new[]
                 {
                     InheritedAccessPermission.WriteIdentity.AppOnly, InheritedAccessPermission.WriteIdentity.Caller,
                     InheritedAccessPermission.WriteIdentity.Playbook,
                 })
        {
            var refusal = InheritedAccessPermission.RefuseAppOnlyWrite(Event, [key], identity);
            refusal.Should().NotBeNull($"{key} as {identity}");
            refusal!.RefusalCode.Should().Be(Code, $"{key} as {identity}");
        }

        RecordTableRules.Get(Event).MappingProtectedColumns.Should().Contain("sprk_officetimezone", "a field-mapping rule never targets it");
    }

    [Fact(DisplayName = "411-pre must-fire: a person's create of an event naming the office zone is refused before anything is written")]
    public void APersonsCreate_NamingTheOfficeZone_IsRefused()
    {
        var refused = RecordCreationService.CallerBlockedColumnRefusal(RecordTableRules.Get(Event), "event", ["sprk_eventname", "sprk_officetimezone"]);
        refused.Should().NotBeNull();
        refused!.Code.Should().Be(Code);
    }

    [Theory(DisplayName = "411-pre must-fire: the Update Record node, a confirmed proposal (AS the person) and a playbook's output mapping are refused the office zone, and nothing is written")]
    [MemberData(nameof(OfficeZoneForms))]
    public async Task EveryGenericUpdate_IsRefusedTheOfficeZone(string key)
    {
        var node = () => Core().UpdateAsync(
            new UpdateRecordActionInput(Event, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { ["sprk_description"] = "x", [key] = "Europe/Berlin" }, Lookups: null),
            CancellationToken.None);
        (await node.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(Code, key);

        var proposal = () => Core().UpdateAsync(
            new UpdateRecordActionInput(Event, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { [key] = "Europe/Berlin" }, Lookups: null,
                ImpersonateSystemUserId: Caller, PayloadSource: UpdateRecordPayloadSource.ConfirmedProposal),
            CancellationToken.None);
        (await proposal.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(Code, key);

        var mapping = () => Handler().UpdateAsync(
            Event, Row, new Dictionary<string, object?> { [key] = "Europe/Berlin" }, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);
        (await mapping.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(Code, key);

        _writes.Invocations.Should().BeEmpty(key);
    }

    [Fact(DisplayName = "411-pre must-fire: a field-mapping push rule aimed at the office zone is skipped; the rest of the push is written")]
    public async Task TheFieldMappingPush_SkipsAnOfficeZoneRule()
    {
        var (updated, failed, skipped, errors, results) = await Push(Rule("sprk_name", "sprk_description"), Rule("sprk_name", "sprk_officetimezone"));

        (updated, failed, skipped).Should().Be((1, 0, 0));
        errors.Should().BeEmpty();
        results.Should().ContainSingle(r => r.Status == FieldMappingStatus.Skipped).Which.ErrorMessage.Should().Contain("sprk_officetimezone");
        _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
            Event, Row, It.Is<Dictionary<string, object?>>(f => f.Count == 1 && f.ContainsKey("sprk_description")),
            Caller, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "411-pre must-fire: an engine outcome's ordinary columns cannot carry the office zone (only the creator's stamps do)")]
    public void AnOutcomeColumn_CannotCarryTheOfficeZone()
    {
        var create = new EngineEventCreate(Guid.NewGuid(), Guid.NewGuid(), "intent-1", Stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
        {
            Columns = new Dictionary<string, object?> { ["sprk_eventname"] = "Respond", ["sprk_officetimezone"] = "Europe/Berlin" },
        };

        var body = () => EngineEventCreator.BodyOf(Route, create);
        body.Should().Throw<ArgumentException>().WithMessage("*sprk_officetimezone*an engine stamp*");
    }

    [Fact(DisplayName = "411-pre must-not-fire: neighbouring names, the platform's zone columns and the same name on another table are not refused")]
    public void OtherZoneColumns_AreNotRefused()
    {
        foreach (var column in new[] { "sprk_officetimezones", "xsprk_officetimezone", "sprk_timezone", "utcconversiontimezonecode", "timezoneruleversionnumber" })
            RecordTableRules.RefuseWriterOnlyColumns(Event, [column]).Should().BeNull(column);

        RecordTableRules.RefuseWriterOnlyColumns("sprk_todo", ["sprk_officetimezone"]).Should().BeNull();
        RecordCreationService.CallerBlockedColumnRefusal(RecordTableRules.Get(Event), "event", ["sprk_eventname", "sprk_duedate"]).Should().BeNull();
    }

    // ── Task 411c R3: the engine right (uac-r2 conditions 1 to 3) ──────────────────────────────────────────────

    /// <summary>The engine right in the key forms a writer sends, named here (not read from the list under test).</summary>
    public static TheoryData<string> EngineRightForms() => new()
    {
        "sprk_engineright",
        " SPRK_ENGINERIGHT ",
        "sprk_EngineRight",
        "sprk_EngineRight@odata.bind",
        "_sprk_engineright_value",
    };

    [Fact(DisplayName = "411c condition 1: the engine right is writer-only and an identity stamp, and every stamp the block id is derived from is writer-only")]
    public void TheEngineRight_IsWriterOnly_AndAnIdentityStamp()
    {
        EngineEventColumns.WriterOnly.Should().Contain("sprk_engineright");
        EngineEventColumns.IdentityStamps.Should().Contain("sprk_engineright", "set once at create, never changed, not even by the engine");
        RecordTableRules.Get(Event).WriterOnlyColumns.Should().Contain("sprk_engineright");
        RecordTableRules.Get(Event).MappingProtectedColumns.Should().Contain("sprk_engineright", "a field-mapping rule never targets it");

        // BlockKeys.BlockId(sourceAction, ruleKey, ruleVersion), stored as sprk_blockid: every input and the result are the engine's alone.
        EngineEventColumns.WriterOnly.Should().Contain(["sprk_sourceaction", "sprk_rulekey", "sprk_ruleversion", "sprk_blockid"]);
    }

    [Theory(DisplayName = "411c condition 3 must-fire: the engine right is refused to every write identity, in every key form")]
    [MemberData(nameof(EngineRightForms))]
    public void TheEngineRight_IsRefused_ForEveryIdentity(string key)
    {
        var column = RecordTableRules.RefuseWriterOnlyColumns(Event, [key]);
        column.Should().NotBeNull(key);
        column!.RefusalCode.Should().Be(Code, key);
        foreach (var identity in new[]
                 {
                     InheritedAccessPermission.WriteIdentity.AppOnly, InheritedAccessPermission.WriteIdentity.Caller,
                     InheritedAccessPermission.WriteIdentity.Playbook,
                 })
        {
            var refusal = InheritedAccessPermission.RefuseAppOnlyWrite(Event, [key], identity);
            refusal.Should().NotBeNull($"{key} as {identity}");
            refusal!.RefusalCode.Should().Be(Code, $"{key} as {identity}");
        }
    }

    [Fact(DisplayName = "411c condition 3 must-fire: a person's create of an event naming the engine right is refused before anything is written")]
    public void APersonsCreate_NamingTheEngineRight_IsRefused()
    {
        var refused = RecordCreationService.CallerBlockedColumnRefusal(RecordTableRules.Get(Event), "event", ["sprk_eventname", "sprk_engineright"]);
        refused.Should().NotBeNull();
        refused!.Code.Should().Be(Code);
    }

    [Theory(DisplayName = "411c condition 2 must-fire: the Update Record node, a confirmed proposal (AS the person) and a playbook's output mapping are refused the engine right, and nothing is written")]
    [MemberData(nameof(EngineRightForms))]
    public async Task EveryGenericUpdate_IsRefusedTheEngineRight(string key)
    {
        var value = $"/sprk_iprights({Guid.NewGuid():D})";
        var node = () => Core().UpdateAsync(
            new UpdateRecordActionInput(Event, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { ["sprk_description"] = "x", [key] = value }, Lookups: null),
            CancellationToken.None);
        (await node.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(Code, key);

        var proposal = () => Core().UpdateAsync(
            new UpdateRecordActionInput(Event, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { [key] = value }, Lookups: null,
                ImpersonateSystemUserId: Caller, PayloadSource: UpdateRecordPayloadSource.ConfirmedProposal),
            CancellationToken.None);
        (await proposal.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(Code, key);

        var mapping = () => Handler().UpdateAsync(
            Event, Row, new Dictionary<string, object?> { [key] = value }, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);
        (await mapping.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(Code, key);

        _writes.Invocations.Should().BeEmpty(key);
    }

    [Fact(DisplayName = "411c condition 2 must-fire: a field-mapping push rule aimed at the engine right is skipped; the rest of the push is written")]
    public async Task TheFieldMappingPush_SkipsAnEngineRightRule()
    {
        var (updated, failed, skipped, errors, results) = await Push(Rule("sprk_name", "sprk_description"), Rule("sprk_name", "sprk_engineright"));

        (updated, failed, skipped).Should().Be((1, 0, 0));
        errors.Should().BeEmpty();
        results.Should().ContainSingle(r => r.Status == FieldMappingStatus.Skipped).Which.ErrorMessage.Should().Contain("sprk_engineright");
    }

    [Fact(DisplayName = "411c condition 2 must-fire: an engine create names its right, bound once; with no right the creator throws; an outcome column cannot carry it")]
    public void TheEngineCreate_BindsItsRight_AndRefusesNone()
    {
        var right = Guid.Parse("e3050000-0000-0000-0000-0000000e0e11");
        var body = EngineEventCreator.BodyOf(Route, new EngineEventCreate(Guid.NewGuid(), right, "intent-1", Stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green));
        body["sprk_EngineRight@odata.bind"].Should().Be($"/sprk_iprights({right:D})");
        body.Keys.Should().NotContain("sprk_engineright", "the lookup is bound by its navigation property, never named as a value");

        var none = () => EngineEventCreator.BodyOf(Route, new EngineEventCreate(Guid.NewGuid(), Guid.Empty, "intent-1", Stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green));
        none.Should().Throw<ArgumentException>().WithMessage("*sprk_engineright*");

        foreach (var key in new[] { "sprk_engineright", "sprk_EngineRight@odata.bind" })
        {
            var outcome = () => EngineEventCreator.BodyOf(Route, new EngineEventCreate(Guid.NewGuid(), right, "intent-1", Stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
            {
                Columns = new Dictionary<string, object?> { ["sprk_eventname"] = "Respond", [key] = $"/sprk_iprights({Guid.NewGuid():D})" },
            });
            outcome.Should().Throw<ArgumentException>(key);
        }
    }

    [Fact(DisplayName = "411c condition 2: no engine update path writes the engine right (the writer's stamp columns never carry it)")]
    public void TheEngineWriter_NeverStampsTheEngineRight()
    {
        EngineEventWriter.CreateStampColumns(Route, Stamp).Keys.Should().NotContain("sprk_engineright");
    }

    [Fact(DisplayName = "411c must-not-fire: the right a person files an event under, and neighbouring names, are not refused")]
    public void OtherRightColumns_AreNotRefused()
    {
        foreach (var column in new[] { "sprk_regardingipright", "sprk_enginerights", "xsprk_engineright", "sprk_ipright" })
            RecordTableRules.RefuseWriterOnlyColumns(Event, [column]).Should().BeNull(column);

        RecordTableRules.RefuseWriterOnlyColumns("sprk_todo", ["sprk_engineright"]).Should().BeNull();
        RecordCreationService.CallerBlockedColumnRefusal(RecordTableRules.Get(Event), "event", ["sprk_eventname", "sprk_regardingipright"]).Should().BeNull();
    }

    // ── Harness ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A stored engine Task: origin Engine, the four stamps, an intent key, row version 42, no final due date.</summary>
    private static Entity EngineRow()
    {
        var row = new Entity(Event, Row)
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.RuleKey] = Stamp.RuleKey,
            [EngineEventColumns.RuleVersion] = Stamp.RuleVersion,
            [EngineEventColumns.ReleaseId] = Stamp.ReleaseId,
            [EngineEventColumns.ContentHash] = Stamp.ContentHash,
            [EngineEventColumns.IntentKey] = "intent-1",
            ["createdby"] = new EntityReference("systemuser", App),
            ["versionnumber"] = 42L,
        };
        row.RowVersion = "42";
        return row.Sealed();
    }

    /// <summary>The app-only Dataverse the engine writer reads and writes: one stored row (or none), the conditional updates captured.</summary>
    private sealed class EngineWorld
    {
        private readonly Mock<IGenericEntityService> _dataverse = new();

        public EngineWorld(Entity? row)
        {
            _dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
            _dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Callback(() => Reads++)
                .ReturnsAsync(() => row is null ? new EntityCollection() : new EntityCollection([row]));
            _dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(Event, Row, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns<string, Guid, string, Dictionary<string, object>, CancellationToken>((_, _, version, fields, _) =>
                {
                    if (Concurrent)
                        throw new DBConcurrencyException("changed");
                    WrittenVersion = version;
                    Written.Add(fields);
                    return Task.CompletedTask;
                });
        }

        public bool Concurrent { get; init; }

        public int Reads { get; private set; }

        public List<Dictionary<string, object>> Written { get; } = [];

        public string? WrittenVersion { get; private set; }

        public EngineEventWriter Writer(IEngineManualValueGuard? guard = null) =>
            new(_dataverse.Object, guard ?? FailClosedManualValueGuard.Instance, NullLogger<EngineEventWriter>.Instance);
    }

    private static FieldMappingRuleDto Rule(string source, string target) =>
        new() { SourceField = source, TargetField = target, SourceFieldType = "Text", TargetFieldType = "Text" };

    private Task<(int Updated, int Failed, int Skipped, PushFieldMappingsError[] Errors, FieldMappingResultDto[] FieldResults)> Push(
        params FieldMappingRuleDto[] rules) =>
        FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping.PermissivePushSourceGate.AllowingEveryChild(),
            _writes.Object,
            new StampWorld().Restamper,
            rules,
            new Dictionary<string, object?> { ["sprk_name"] = "Matter 1" },
            Event,
            new[] { Row },
            Caller,
            NullLogger.Instance,
            CancellationToken.None,
            appOnlyEntities: TheEventRow());

    /// <summary>The app-only reader of the generic writers: the stored event row, with no parents.</summary>
    private static IGenericEntityService TheEventRow()
    {
        var app = new Mock<IGenericEntityService>();
        app.Setup(a => a.RetrieveAsync(Event, Row, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(Event, Row));
        app.Setup(a => a.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        app.Setup(a => a.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, CancellationToken _) => EntitySetNameFixtures.SetOf(table));
        return app.Object;
    }

    private UpdateRecordActionCore Core() => new(
        _writes.Object,
        new ServiceCollection()
            .AddSingleton(TheEventRow())
            .AddSingleton(new StampWorld().Restamper)
            .AddSingleton<IRecordOwnershipResolver>(new RecordOwnershipResolverDouble())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>(),
        NullLogger.Instance);

    private DataverseUpdateHandler Handler() =>
        new(_writes.Object, TheEventRow(), new StampWorld().Restamper, new RecordOwnershipResolverDouble(),
            SecureRootFilingGateFixtures.NothingSecure(), NullLogger<DataverseUpdateHandler>.Instance,
            SecureChildReconcilerFixtures.OverEmptyWorld());
}
