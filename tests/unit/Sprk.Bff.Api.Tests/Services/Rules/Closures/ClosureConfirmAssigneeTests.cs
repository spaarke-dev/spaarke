using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Admin.SettingsTestData;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 421 K3 (the binding hand-off to 409b; notes/task-421-task-assignment.md 2.7 and 3.3): a confirmed held item gets the
/// assignee slots its create would have had, from the role map of the run's OWN settings version, and only in slots that are still blank (a person
/// may assign the held item while it waits). Over the real confirm service, the real engine writer and the real role decision
/// (<see cref="EngineEventCreator.DecideAssigneesAsync"/>); the source Action names no core record, so it is the record its Tasks are about.
/// </summary>
public sealed class ClosureConfirmAssigneeTests
{
    private static readonly Guid Attorney1 = Guid.Parse("42100000-0000-4000-8000-00000000a001");
    private static readonly Guid Attorney2 = Guid.Parse("42100000-0000-4000-8000-00000000a002");
    private static readonly Guid Paralegal1 = Guid.Parse("42100000-0000-4000-8000-00000000b001");
    private static readonly Guid Paralegal2 = Guid.Parse("42100000-0000-4000-8000-00000000b002");
    private static readonly Guid External = Guid.Parse("42100000-0000-4000-8000-00000000e001");
    private static readonly Guid SomeoneElse = Guid.Parse("42100000-0000-4000-8000-0000000000c9");

    private readonly ClosureTestRig _rig = new();
    private readonly CapturingLogger<EngineEventWriter> _writerLog = new();
    private readonly CapturingLogger<ClosureService> _serviceLog = new();

    public ClosureConfirmAssigneeTests()
    {
        _rig.WriterLogger = _writerLog;
        _rig.ServiceLogger = _serviceLog;
        _rig.ActionRoles["sprk_assignedattorney1"] = Attorney1;
        _rig.ActionRoles["sprk_assignedattorney2"] = Attorney2;
        _rig.ActionRoles["sprk_assignedparalegal1"] = Paralegal1;
        _rig.ActionRoles["sprk_assignedparalegal2"] = Paralegal2;
        _rig.ActionRoles["sprk_assignedtoexternal"] = External;

        // The rule's own map on the held intent: every slot mapped.
        _rig.HeldAssignees = new RuleTaskAssignees
        {
            AssignedTo = RuleAssigneeRole.AssignedAttorney1,
            AssignedTo1 = RuleAssigneeRole.AssignedParalegal1,
            AssignedTo2 = RuleAssigneeRole.AssignedToExternal,
        };
    }

    private Entity Held => _rig.Rows[ClosureTestRig.HeldItem];

    private Guid? Slot(string column) => Held.GetAttributeValue<EntityReference>(column)?.Id;

    private async Task<ConfirmResult> ConfirmAsync() =>
        await _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, ClosureTestRig.ConfirmRequest(), ClosureTestRig.Person, CancellationToken.None);

    /// <summary>
    /// Confirmed in one write. <paramref name="notFilled"/>: the code the answer must carry when the slots were NOT filled (uac-r2 ruling, 421 K3-a), and
    /// then the counted event is logged exactly once; null (must-not-fire): the answer carries no code and the event is never logged.
    /// </summary>
    private void ConfirmedInOneWrite(ConfirmResult result, string? notFilled = null)
    {
        result.Refusal.Should().BeNull("assignment never fails the confirmation");
        result.Value.Should().Be(new TaskConfirmResponse(ClosureTestRig.HeldItem, "Confirmed", Repeated: false, AssigneesNotFilled: notFilled));
        _rig.Writes.Should().ContainSingle("the slots ride on the confirmation's one conditional write");
        Held.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)!.Value.Should().Be((int)EngineConfirmationState.Confirmed);
        _serviceLog.Count(RulesClosureEvents.ConfirmAssigneesNotFilled).Should().Be(notFilled is null ? 0 : 1);
    }

    /// <summary>Two settings versions whose Task-type override maps Assigned To 1 differently; version 2 is in force.</summary>
    private static DocketingRunSettingsLoader TwoSettingsVersions()
    {
        static string Body(string role) => With(s => s["taskAssignment"] = JsonNode.Parse(
            $$"""{ "overrides": [ { "taskType": "{{EventOutcomeTestData.RenewalTaskType}}", "assignees": { "assignedTo1": "{{role}}" } } ] }"""));

        var rows = new RuleSetFake();
        rows.Add(Version(1, Body("assignedAttorney2"), DateTime.UtcNow.AddDays(-2)));
        rows.Add(Version(2, Body("assignedParalegal2"), DateTime.UtcNow));
        rows.Add(Policy(VersionId(2)));
        return new DocketingRunSettingsLoader(new DocketingSettingsStore(rows.Service));
    }

    // ── must-fire ──

    [Fact(DisplayName = "421 K3 must-fire: a confirmed held Task with every slot blank gets the mapped assignees, one per slot, from the record it is about")]
    public async Task AllSlotsBlank_GetTheMappedAssignees()
    {
        ConfirmedInOneWrite(await ConfirmAsync());

        Slot("sprk_assignedto").Should().Be(Attorney1);
        Slot("sprk_assignedto1").Should().Be(Paralegal1);
        Slot("sprk_assignedto2").Should().Be(External);
        _rig.ContactQueries.Should().ContainSingle("one active-contact query, as at create");
    }

    [Theory(DisplayName = "421 K3 must-fire: the settings version the RUN recorded decides the override, even when a newer one is in force")]
    [InlineData(1, "attorney2")]
    [InlineData(2, "paralegal2")]
    public async Task TheRunsSettingsVersion_IsUsed_NotTheOneInForce(int recorded, string expected)
    {
        _rig.SettingsLoader = TwoSettingsVersions();
        _rig.RunSettingsVersion = VersionId(recorded).ToString("D");

        ConfirmedInOneWrite(await ConfirmAsync());

        Slot("sprk_assignedto1").Should().Be(expected == "attorney2" ? Attorney2 : Paralegal2);
        // An override replaces the rule's whole map: Assigned To falls back to task 404's rule, Assigned To 2 is not mapped.
        Slot("sprk_assignedto").Should().Be(ClosureTestRig.Responsible);
        Slot("sprk_assignedto2").Should().BeNull();
    }

    // ── must-not-fire: a slot a person filled while the item was held ──

    [Theory(DisplayName = "421 K3 must-not-fire: a slot a person filled while the item was held is never overwritten (per slot); the other slots are still filled")]
    [InlineData("sprk_assignedto")]
    [InlineData("sprk_assignedto1")]
    [InlineData("sprk_assignedto2")]
    public async Task ASlotAPersonFilled_IsNotOverwritten(string filled)
    {
        _rig.ProjectHeldItemReads = true; // Dataverse returns only the columns asked: an unread slot would look blank.
        Held[filled] = new EntityReference("contact", SomeoneElse);

        ConfirmedInOneWrite(await ConfirmAsync());

        Slot(filled).Should().Be(SomeoneElse);
        _rig.Writes.Single().Single().Fields.Should().NotContainKey(filled, "the write does not name a slot a person filled");
        var expected = new Dictionary<string, Guid> { ["sprk_assignedto"] = Attorney1, ["sprk_assignedto1"] = Paralegal1, ["sprk_assignedto2"] = External };
        foreach (var (column, contact) in expected.Where(e => e.Key != filled))
            Slot(column).Should().Be(contact, $"{column} was blank, so it is filled");
    }

    [Fact(DisplayName = "421 K3 must-not-fire: every slot filled by a person: nothing is read for, decided or written to any slot")]
    public async Task EverySlotFilled_NothingIsDecided()
    {
        _rig.ProjectHeldItemReads = true;
        foreach (var column in new[] { "sprk_assignedto", "sprk_assignedto1", "sprk_assignedto2" })
            Held[column] = new EntityReference("contact", SomeoneElse);

        ConfirmedInOneWrite(await ConfirmAsync());

        _rig.ContactQueries.Should().BeEmpty();
        _rig.Writes.Single().Single().Fields.Keys.Should().NotContain(["sprk_assignedto", "sprk_assignedto1", "sprk_assignedto2"]);
    }

    // ── the 421 F1 rule: an inactive or removed contact is never assigned ──

    [Theory(DisplayName = "421 K3 (421 F1 rule): an inactive contact, or one whose external access was removed, is never assigned; the slot stays blank")]
    [InlineData("inactive")]
    [InlineData("external-access-removed")]
    public async Task AnInactiveOrRemovedContact_IsNeverAssigned(string how)
    {
        (how == "inactive" ? _rig.InactiveContacts : _rig.RemovedContacts).Add(External);
        (how == "inactive" ? _rig.InactiveContacts : _rig.RemovedContacts).Add(Attorney1);

        ConfirmedInOneWrite(await ConfirmAsync());

        Slot("sprk_assignedto2").Should().BeNull();
        Slot("sprk_assignedto").Should().Be(ClosureTestRig.Responsible, "Assigned To falls back to task 404's rule, never to the refused contact");
        Slot("sprk_assignedto1").Should().Be(Paralegal1);
        _rig.ContactQueries.Single().Criteria.Conditions.Should().Contain(c =>
            c.AttributeName == ContactBindingDecision.ExternalAccessRemovedOnColumn && c.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Null);
        Warnings().Should().Contain(m => m.Contains("reason=contact_inactive_or_missing") && m.Contains("slot=AssignedTo2"));
    }

    // ── faults: blank with a code, the confirmation goes on (421 K2) ──

    [Fact(DisplayName = "421 K3 (uac-r2 pass 1 F2): a failed role read leaves the slots blank; the answer carries role_read_failed, the event is counted, the log is coded; still confirmed")]
    public async Task ARoleReadFault_LeavesTheSlotsBlank_Coded()
    {
        _rig.FailRoleReads = true;

        ConfirmedInOneWrite(await ConfirmAsync(), notFilled: EngineEventCreator.RoleReadFailedCode);

        Slot("sprk_assignedto").Should().BeNull();
        Slot("sprk_assignedto1").Should().BeNull();
        Slot("sprk_assignedto2").Should().BeNull();
        Warnings().Should().Contain(m => m.StartsWith("task_assignee_read_failed", StringComparison.Ordinal))
            .And.Contain(m => m.Contains("reason=role_read_failed") && m.Contains("slot=AssignedTo1"));
    }

    [Fact(DisplayName = "421 K3 (uac-r2 pass 1 F2): a failed active-contact query assigns nobody; the answer carries contact_state_read_failed, the event is counted; still confirmed")]
    public async Task AContactStateFault_AssignsNobody_Coded()
    {
        _rig.FailContactQueries = true;

        ConfirmedInOneWrite(await ConfirmAsync(), notFilled: EngineEventCreator.ContactStateReadFailedCode);

        Slot("sprk_assignedto").Should().BeNull("an unchecked contact is never assigned, the fallback included");
        Slot("sprk_assignedto1").Should().BeNull();
        Slot("sprk_assignedto2").Should().BeNull();
        Warnings().Should().Contain(m => m.StartsWith("task_assignee_state_read_failed", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "421 K3-b (uac-r2 pass 1 F1): Assigned To filled by a person and the source Action naming no internal contact: the fallback (its first attorney) is not computed, not in the state query, and no Assigned To warning")]
    public async Task AFilledAssignedTo_IsNotDecided_NoFallbackInTheQuery()
    {
        // No internal contact: task 404's fallback would be the source Action's first attorney (Attorney1), who is no slot's role once Assigned To is filled.
        _rig.ActionNamesResponsible = false;
        Held["sprk_assignedto"] = new EntityReference("contact", SomeoneElse);

        ConfirmedInOneWrite(await ConfirmAsync());

        Slot("sprk_assignedto").Should().Be(SomeoneElse);
        Slot("sprk_assignedto1").Should().Be(Paralegal1);
        Slot("sprk_assignedto2").Should().Be(External);
        _rig.ContactQueries.Single().Criteria.Conditions.Single(c => c.AttributeName == "contactid").Values.Cast<Guid>()
            .Should().BeEquivalentTo([Paralegal1, External], "only the blank mapped slots' candidates are checked; no fallback id");
        Warnings().Should().NotContain(m => m.Contains("slot=AssignedTo ", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "421 K3-a must-fire (uac-r2): when the run's settings version cannot be read, no slot is filled; the answer carries the code, the event is counted once, the log is coded; still confirmed")]
    [InlineData("version-missing-from-store", ClosureService.AssigneeSettingsUnreadable)]
    [InlineData("no-version-recorded", ClosureService.AssigneeSettingsVersionMissing)]
    [InlineData("no-settings-service", ClosureService.AssigneeSettingsUnreadable)]
    public async Task UnreadableRunSettings_LeaveEverySlotBlank_Coded(string how, string code)
    {
        switch (how)
        {
            case "version-missing-from-store":
                _rig.SettingsLoader = TwoSettingsVersions();
                _rig.RunSettingsVersion = VersionId(9).ToString("D");
                break;
            case "no-version-recorded":
                _rig.SettingsLoader = TwoSettingsVersions();
                _rig.RunSettingsVersion = null;
                break;
            default:
                _rig.RunSettingsVersion = VersionId(1).ToString("D");
                break;
        }

        var result = await ConfirmAsync();

        ConfirmedInOneWrite(result, notFilled: code);
        _rig.Writes.Single().Single().Fields.Keys.Should().NotContain(["sprk_assignedto", "sprk_assignedto1", "sprk_assignedto2"]);
        Slot("sprk_assignedto").Should().BeNull("not even task 404's fallback: the map the run applied is unknown");
        Slot("sprk_assignedto1").Should().BeNull();
        Slot("sprk_assignedto2").Should().BeNull();
        _rig.ContactQueries.Should().BeEmpty();
        Warnings().Where(m => m.Contains("reason=" + code)).Should().HaveCount(3, "one coded warning per blank slot");
        _serviceLog.Entries.Single(e => e.Event.Id == RulesClosureEvents.ConfirmAssigneesNotFilled.Id).Message.Should().Contain(code).And.Contain("NOT filled");

        // The answer as the route writes it (web JSON): the code is there.
        JsonSerializer.Serialize(result.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)).Should().Contain($"\"assigneesNotFilled\":\"{code}\"");
    }

    [Theory(DisplayName = "421 K3-a must-not-fire (uac-r2): readable settings (unversioned, the run's version) carry no code, count nothing, and the JSON answer keeps its 409b shape")]
    [InlineData("unversioned")]
    [InlineData("recorded-version")]
    public async Task ReadableRunSettings_CarryNoCode(string how)
    {
        if (how == "recorded-version")
        {
            _rig.SettingsLoader = TwoSettingsVersions();
            _rig.RunSettingsVersion = VersionId(1).ToString("D");
        }

        var result = await ConfirmAsync();

        ConfirmedInOneWrite(result);
        Slot("sprk_assignedto1").Should().NotBeNull();
        JsonSerializer.Serialize(result.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)).Should()
            .NotContain("assigneesNotFilled", "an unset code is omitted, so the 409b answer is unchanged");
    }

    // ── 421 K3-b (uac-r2): a filled Assigned To is not decided, so no blank warning names it ──

    [Theory(DisplayName = "421 K3-b (uac-r2): with Assigned To filled by a person and no fallback person, no 'slot=AssignedTo' blank warning is logged; with it blank, it is (control)")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFilledAssignedTo_LogsNoBlankWarningForIt(bool filledByAPerson)
    {
        // No responsible person on the source Action: task 404's fallback has nobody, so a blank Assigned To is warned about.
        _rig.ActionNamesResponsible = false;
        _rig.ActionRoles.Remove("sprk_assignedattorney1");
        if (filledByAPerson)
            Held["sprk_assignedto"] = new EntityReference("contact", SomeoneElse);

        ConfirmedInOneWrite(await ConfirmAsync());

        Slot("sprk_assignedto1").Should().Be(Paralegal1, "a blank mapped slot is still filled");
        var aboutAssignedTo = Warnings().Where(m => m.Contains("slot=AssignedTo ", StringComparison.Ordinal)).ToList();
        if (filledByAPerson)
        {
            Slot("sprk_assignedto").Should().Be(SomeoneElse);
            aboutAssignedTo.Should().BeEmpty("Assigned To was filled, so nothing about it is blank");
        }
        else
        {
            Slot("sprk_assignedto").Should().BeNull();
            aboutAssignedTo.Should().Contain(m => m.Contains("reason=no_person_to_name"), "the control: a really blank Assigned To is still warned about");
        }
    }

    private IEnumerable<string> Warnings() => _writerLog.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message);
}
