using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 421 (owner decision 2026-12-10: "The rules will define which role types to look for to assign the
/// corresponding person (contact) to the 'Assigned To' / 'Assigned To 1' / 'Assigned To 2' field"; uac-r2 conditions 1 to 5 in
/// <c>notes/task-421-task-assignment.md</c>): the engine creator fills a Task's three slots from role CODES of a closed map, reading the
/// record the Task is about (the source Action's FR-26 core record, else the source Action), active contacts only; Assigned To falls back
/// to task 404's rule. The Dataverse reader is a STRICT mock: any read the tests do not set up fails the test, so a read of a sibling or an
/// unrelated record (must-not-fire) cannot pass silently. The full create through the one server create is
/// <c>RecordCreationServicePipelineSeamTests.EngineCreate</c>.
/// </summary>
public sealed class EngineEventCreatorRoleAssignmentTests
{
    private static readonly Guid Action = Guid.Parse("42100000-0000-4000-8000-0000000a5501");
    private static readonly Guid Matter = Guid.Parse("42100000-0000-4000-8000-0000000a7701");
    private static readonly Guid Project = Guid.Parse("42100000-0000-4000-8000-0000000a7702");
    private static readonly Guid SiblingAction = Guid.Parse("42100000-0000-4000-8000-0000000a5502");
    private static readonly Guid Inactive = Guid.Parse("42100000-0000-4000-8000-0000000c0dea");

    /// <summary>An ACTIVE contact whose external access an administrator removed (the marker is set; statecode stays 0).</summary>
    private static readonly Guid RemovedExternal = Guid.Parse("42100000-0000-4000-8000-0000000c0e0d");
    private static readonly Guid SiblingContact = Guid.Parse("42100000-0000-4000-8000-0000000c05b1");

    /// <summary>One distinct contact per role column on the matter, so a slot shows which column it was read from.</summary>
    private static readonly IReadOnlyDictionary<string, Guid> MatterPeople = TaskAssigneeRoles.ColumnByRole.Values
        .Select((column, i) => (column, id: Guid.Parse($"42100000-0000-4000-8000-0000000c00{i + 1:D2}")))
        .ToDictionary(p => p.column, p => p.id, StringComparer.Ordinal);

    /// <summary>The same six columns on the source Action, with other people: used only when there is no core record.</summary>
    private static readonly IReadOnlyDictionary<string, Guid> ActionPeople = TaskAssigneeRoles.ColumnByRole.Values
        .Select((column, i) => (column, id: Guid.Parse($"42100000-0000-4000-8000-0000000c01{i + 1:D2}")))
        .ToDictionary(p => p.column, p => p.id, StringComparer.Ordinal);

    /// <summary>The source Action's internal contact: task 404's Assigned To (AssignedToDefaults, read from the same source Action row).</summary>
    private static readonly Guid ActionInternal = ActionPeople["sprk_assignedtointernal"];

    private readonly Mock<IGenericEntityService> _dataverse = new(MockBehavior.Strict);
    private readonly CapturingLogger<EngineEventCreator> _logger = new();
    private readonly HashSet<Guid> _active = [.. MatterPeople.Values, .. ActionPeople.Values, ActionInternal, SiblingContact, RemovedExternal];

    /// <summary>Contacts with <c>sprk_externalaccessremovedon</c> set: excluded only by a query that asks for the marker to be empty.</summary>
    private readonly HashSet<Guid> _removed = [RemovedExternal];
    private readonly List<QueryExpression> _stateQueries = [];

    public static TheoryData<string, string> EverySlotFromEveryRole()
    {
        var data = new TheoryData<string, string>();
        foreach (var (slot, _, _) in TaskAssigneeRoles.Slots)
        {
            foreach (var code in TaskAssigneeRoles.ColumnByRole.Keys)
                data.Add(slot.ToString(), code);
        }

        return data;
    }

    // ── must-fire: each slot from each role code (uac-r2 condition 5) ────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(EverySlotFromEveryRole))]
    public async Task EachSlot_IsFilledFromEachRole_OnTheCoreMatter(string slotName, string code)
    {
        var slot = Enum.Parse<TaskAssigneeSlot>(slotName);
        TheSourceAction(core: ("sprk_regardingmatter", "sprk_matter", Matter), people: ActionPeople);
        TheRecord("sprk_matter", Matter, MatterPeople);
        ContactStates();

        var picked = await Decide(Map(slot, code));

        picked[slot].Should().Be(MatterPeople[TaskAssigneeRoles.ColumnByRole[code]], "the role's column on the record the Task is about");
        if (slot != TaskAssigneeSlot.AssignedTo)
            picked[TaskAssigneeSlot.AssignedTo].Should().Be(ActionInternal, "an unmapped Assigned To keeps the task 404 rule");
        picked.Should().HaveCount(slot == TaskAssigneeSlot.AssignedTo ? 1 : 2);
    }

    [Fact]
    public async Task TheAcceptanceCase_Attorney1_Paralegal1_Attorney2_FillTheThreeSlots_AndTheFallbackIsNotRead()
    {
        TheSourceAction(core: ("sprk_regardingmatter", "sprk_matter", Matter), people: ActionPeople);
        TheRecord("sprk_matter", Matter, MatterPeople);
        ContactStates();

        var picked = await Decide(new TaskAssigneeCodes("assignedAttorney1", "assignedParalegal1", "assignedAttorney2"));

        picked.Should().BeEquivalentTo(new Dictionary<TaskAssigneeSlot, Guid>
        {
            [TaskAssigneeSlot.AssignedTo] = MatterPeople["sprk_assignedattorney1"],
            [TaskAssigneeSlot.AssignedTo1] = MatterPeople["sprk_assignedparalegal1"],
            [TaskAssigneeSlot.AssignedTo2] = MatterPeople["sprk_assignedattorney2"],
        });
        _dataverse.Verify(d => d.RetrieveAsync(EngineEventColumns.Table, Action,
            It.Is<string[]>(c => c.Contains("sprk_regardingmatter") && c.Contains("sprk_assignedattorney1")), It.IsAny<CancellationToken>()), Times.Once());
        _dataverse.Verify(d => d.RetrieveAsync("sprk_matter", Matter,
            It.Is<string[]>(c => c.OrderBy(x => x).SequenceEqual(new[] { "sprk_assignedattorney1", "sprk_assignedattorney2", "sprk_assignedparalegal1" })),
            It.IsAny<CancellationToken>()), Times.Once());
        _stateQueries.Should().ContainSingle("one state query for every picked contact");
        _dataverse.Verify(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Once());
        _dataverse.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnExternalContact_IsAccepted_FromTheParentsColumn()
    {
        // The owner's decision: external contacts are allowed, read from the record the Task is about.
        TheSourceAction(core: ("sprk_regardingmatter", "sprk_matter", Matter), people: ActionPeople);
        TheRecord("sprk_matter", Matter, MatterPeople);
        ContactStates();

        var picked = await Decide(new TaskAssigneeCodes(null, null, "assignedToExternal"));

        picked[TaskAssigneeSlot.AssignedTo2].Should().Be(MatterPeople["sprk_assignedtoexternal"], "an active contact with no removal marker is assigned");
        _stateQueries.Should().ContainSingle().Which.Criteria.Conditions.Should().Contain(c =>
            c.AttributeName == ContactBindingDecision.ExternalAccessRemovedOnColumn && c.Operator == ConditionOperator.Null);
    }

    [Fact]
    public async Task AContactWhoseExternalAccessWasRemoved_LeavesTheSlotBlank_AndAssignedToFallsBackToTask404()
    {
        // uac-r2 pass 1 F1: ExternalPersonRemovalService leaves the contact active and in the matter's column; it must not be assigned.
        var people = new Dictionary<string, Guid>(MatterPeople, StringComparer.Ordinal) { ["sprk_assignedtoexternal"] = RemovedExternal };
        TheSourceAction(core: ("sprk_regardingmatter", "sprk_matter", Matter), people: ActionPeople);
        TheRecord("sprk_matter", Matter, people);
        ContactStates();

        var picked = await Decide(new TaskAssigneeCodes("assignedToExternal", null, null));

        picked.Should().ContainSingle().Which.Should().Be(new KeyValuePair<TaskAssigneeSlot, Guid>(TaskAssigneeSlot.AssignedTo, ActionInternal),
            "the removed person is refused and task 404's rule decides Assigned To");
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("reason=contact_inactive_or_missing")
            && e.Message.Contains("slot=AssignedTo ") && e.Message.Contains(RemovedExternal.ToString()));
    }

    [Fact]
    public async Task WithNoCoreRecord_TheRolesAreReadFromTheSourceAction()
    {
        TheSourceAction(core: null, people: ActionPeople);
        ContactStates();

        var picked = await Decide(new TaskAssigneeCodes("assignedParalegal2", "assignedToExternal", null));

        picked[TaskAssigneeSlot.AssignedTo].Should().Be(ActionPeople["sprk_assignedparalegal2"]);
        picked[TaskAssigneeSlot.AssignedTo1].Should().Be(ActionPeople["sprk_assignedtoexternal"]);
        _dataverse.Verify(d => d.RetrieveAsync(It.Is<string>(t => t != EngineEventColumns.Table), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task TheCoreLookups_AreConsultedInOrder_AndOnlyTheFirstSetIsRead()
    {
        TheSourceAction(core: ("sprk_regardingproject", "sprk_project", Project), people: ActionPeople);
        TheRecord("sprk_project", Project, MatterPeople);
        ContactStates();

        var picked = await Decide(new TaskAssigneeCodes("assignedAttorney2", null, null));

        picked[TaskAssigneeSlot.AssignedTo].Should().Be(MatterPeople["sprk_assignedattorney2"]);
        _dataverse.Verify(d => d.RetrieveAsync("sprk_matter", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    // ── must-not-fire: a contact on a sibling or an unrelated record (uac-r2 conditions 1 and 5) ─────────────────

    [Fact]
    public async Task AContactOnASiblingOrUnrelatedRecord_IsNeverRead_EvenWhenTheParentsRoleIsEmpty()
    {
        // The source Action is filed under a parent event and names a generic regarding record; the matter's attorney is empty. A sibling Action
        // under the same matter, the parent event and the regarding record each hold an attorney. None of them may be read: the strict mock
        // has no setup for them, and the slot stays blank.
        var people = new Dictionary<string, Guid>(StringComparer.Ordinal);
        TheSourceAction(core: ("sprk_regardingmatter", "sprk_matter", Matter), people: people, extra: row =>
        {
            row["sprk_regardingevent"] = new EntityReference(EngineEventColumns.Table, SiblingAction);
            row["sprk_regardingrecordid"] = SiblingAction.ToString("D");
        });
        TheRecord("sprk_matter", Matter, new Dictionary<string, Guid>(StringComparer.Ordinal));
        ContactStates();

        var picked = await Decide(new TaskAssigneeCodes(null, "assignedAttorney1", "assignedToExternal"));

        picked.Should().NotContainKey(TaskAssigneeSlot.AssignedTo1);
        picked.Should().NotContainKey(TaskAssigneeSlot.AssignedTo2);
        picked.Values.Should().NotContain(SiblingContact);
        _dataverse.Verify(d => d.RetrieveAsync(It.IsAny<string>(), SiblingAction, It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never());
        _logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("reason=role_empty") && e.Message.Contains("assignedAttorney1"));
    }

    [Fact]
    public async Task AnEmptyRoleOnTheMatter_LeavesTheSlotBlank_AndIsNotTakenFromTheSourceAction_ButAssignedToFallsBack()
    {
        // POML acceptance: a mapped role whose field is empty on the matter leaves the slot blank; for Assigned To, AssignedToDefaults decides.
        TheSourceAction(core: ("sprk_regardingmatter", "sprk_matter", Matter), people: ActionPeople);
        TheRecord("sprk_matter", Matter, new Dictionary<string, Guid>(StringComparer.Ordinal));
        ContactStates();

        var picked = await Decide(new TaskAssigneeCodes("assignedParalegal1", "assignedParalegal1", null));

        picked.Should().ContainSingle().Which.Should().Be(new KeyValuePair<TaskAssigneeSlot, Guid>(TaskAssigneeSlot.AssignedTo, ActionInternal));
        picked.Values.Should().NotContain(ActionPeople["sprk_assignedparalegal1"], "the source Action is the fallback record only when there is no core record");

        // Review F3: the fallback is decided from the source Action row already read (no second read of it), checked in the one state query.
        _dataverse.Verify(d => d.RetrieveAsync(EngineEventColumns.Table, Action,
            It.Is<string[]>(c => c.Contains("sprk_regardingmatter") && AssignedToDefaults.ResponsibleContactColumns.All(c.Contains)), It.IsAny<CancellationToken>()), Times.Once());
        _dataverse.Verify(d => d.RetrieveAsync("sprk_matter", Matter, It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Once());
        _stateQueries.Should().ContainSingle();
        _dataverse.Verify(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Once());
        _dataverse.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AReferenceThatIsNotAContact_LeavesTheSlotBlank()
    {
        TheSourceAction(core: ("sprk_regardingmatter", "sprk_matter", Matter), people: new Dictionary<string, Guid>(StringComparer.Ordinal));
        _dataverse.Setup(d => d.RetrieveAsync("sprk_matter", Matter, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_matter", Matter) { ["sprk_assignedattorney1"] = new EntityReference("account", Guid.NewGuid()) });
        ContactStates();

        var picked = await Decide(new TaskAssigneeCodes(null, "assignedAttorney1", null));

        picked.Should().BeEmpty();
    }

    // ── closed role set (uac-r2 condition 2) ──────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("assignedLawFirm1")]
    [InlineData("sprk_assignedattorney1")]
    [InlineData("sprk_assignedto")]
    [InlineData("42100000-0000-4000-8000-0000000c0001")]
    [InlineData("AssignedAttorney1")]
    public async Task AnUnknownRoleCode_LeavesTheSlotBlank_WithAWarningCarryingTheCode_AndReadsNothingForIt(string code)
    {
        TheFallbackRead(internalContact: ActionInternal);
        ContactStates();

        var picked = await Decide(new TaskAssigneeCodes(null, code, null));

        picked.Should().ContainSingle().Which.Key.Should().Be(TaskAssigneeSlot.AssignedTo, "only the task 404 fallback");
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("reason=unknown_role") && e.Message.Contains("slot=AssignedTo1"));
        _dataverse.Verify(d => d.RetrieveAsync(EngineEventColumns.Table, Action,
            It.Is<string[]>(c => c.Contains("sprk_regardingmatter")), It.IsAny<CancellationToken>()), Times.Never(), "no role column to read");
    }

    [Fact]
    public void TheRoleMap_IsExactlyTheSixContactColumns_TheEnum_AndTheSchemaEnum()
    {
        var six = new[]
        {
            "sprk_assignedattorney1", "sprk_assignedattorney2", "sprk_assignedparalegal1", "sprk_assignedparalegal2",
            "sprk_assignedtointernal", "sprk_assignedtoexternal",
        };

        TaskAssigneeRoles.ColumnByRole.Values.Should().BeEquivalentTo(six, "exactly the six named contact columns, nothing else");
        TaskAssigneeRoles.ColumnByRole.Keys.Should().BeEquivalentTo(ContentEnumNames.AllNames<RuleAssigneeRole>(), "the rule model's closed set");
        using var stream = typeof(DocketingSettingsValidator).Assembly.GetManifestResourceStream(DocketingSettingsValidator.RuleSchemaResource)!;
        var schemaEnum = JsonNode.Parse(stream)!["$defs"]!["assigneeRole"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>());
        TaskAssigneeRoles.ColumnByRole.Keys.Should().BeEquivalentTo(schemaEnum, "the schema's closed set (rules and settings)");

        foreach (var table in new[] { "sprk_matter", "sprk_project", "sprk_workassignment", "sprk_event" })
        {
            var contacts = MembershipOptionsDefaults.CanonicalAccessConferringRegistry[table].Where(c => c.IdentityType == "Contact").Select(c => c.Field);
            contacts.Should().Contain(TaskAssigneeRoles.ColumnByRole.Values, $"every role is a Contact column of {table} (no Organization column)");
        }

        TaskAssigneeRoles.Slots.Select(s => s.Column).Should().NotIntersectWith(TaskAssigneeRoles.ColumnByRole.Values, "a slot is never a role");
    }

    // ── inactive or missing contact (uac-r2 condition 3) ──────────────────────────────────────────────────────────

    [Fact]
    public async Task AnInactiveOrMissingContact_LeavesItsSlotBlank_WithAWarning_AndOnlyAssignedToFallsBack()
    {
        var people = new Dictionary<string, Guid>(MatterPeople, StringComparer.Ordinal) { ["sprk_assignedattorney1"] = Inactive };
        TheSourceAction(core: ("sprk_regardingmatter", "sprk_matter", Matter), people: ActionPeople);
        TheRecord("sprk_matter", Matter, people);
        ContactStates();

        var picked = await Decide(new TaskAssigneeCodes("assignedAttorney1", "assignedAttorney1", null));

        picked.Should().ContainSingle().Which.Should().Be(new KeyValuePair<TaskAssigneeSlot, Guid>(TaskAssigneeSlot.AssignedTo, ActionInternal),
            "Assigned To 1 has no fallback; Assigned To falls back to AssignedToDefaults");
        _logger.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains("reason=contact_inactive_or_missing")).Should().Be(2);
    }

    [Fact]
    public async Task TheFallback_DoesNotReassignAContactTheRoleJustRefusedAsInactive()
    {
        // The source Action carries a field-mapped copy of the matter's inactive attorney: the fallback would pick it; it is state-checked too.
        var people = new Dictionary<string, Guid>(MatterPeople, StringComparer.Ordinal) { ["sprk_assignedattorney1"] = Inactive };
        TheSourceAction(core: ("sprk_regardingmatter", "sprk_matter", Matter),
            people: new Dictionary<string, Guid>(ActionPeople, StringComparer.Ordinal) { ["sprk_assignedtointernal"] = Inactive });
        TheRecord("sprk_matter", Matter, people);
        ContactStates();

        var picked = await Decide(new TaskAssigneeCodes("assignedAttorney1", null, null));

        picked.Should().BeEmpty();
        _logger.Entries.Should().Contain(e => e.Message.Contains("reason=fallback_contact_inactive_or_missing"));
    }

    [Fact]
    public async Task AFailedRoleRead_LeavesTheMappedSlotsBlank_AndNoOtherRecordIsRead()
    {
        TheSourceAction(core: ("sprk_regardingmatter", "sprk_matter", Matter), people: ActionPeople);
        _dataverse.Setup(d => d.RetrieveAsync("sprk_matter", Matter, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("dataverse down"));
        ContactStates();

        var picked = await Decide(new TaskAssigneeCodes(null, "assignedAttorney1", "assignedParalegal1"));

        picked.Should().ContainSingle().Which.Should().Be(new KeyValuePair<TaskAssigneeSlot, Guid>(TaskAssigneeSlot.AssignedTo, ActionInternal),
            "the source Action was read, so task 404's rule still decides Assigned To");
        _logger.Entries.Should().Contain(e => e.Message.Contains("task_assignee_read_failed") && !e.Message.Contains("dataverse down"));
    }

    [Fact]
    public async Task AFailedSourceActionRead_LeavesEverySlotBlank_AndNothingElseIsRead()
    {
        _dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, Action, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("dataverse down"));

        var picked = await Decide(new TaskAssigneeCodes("assignedAttorney1", "assignedParalegal1", null));

        picked.Should().BeEmpty();
        _logger.Entries.Should().Contain(e => e.Message.Contains("reason=fallback_read_failed"));
        _logger.Entries.Count(e => e.Message.Contains("reason=role_read_failed")).Should().Be(2);
        _dataverse.Verify(d => d.RetrieveAsync(EngineEventColumns.Table, Action, It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Once());
        _dataverse.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Cancellation_Propagates_FromTheRoleRead()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, Action, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cancelled.Token));

        var act = () => EngineEventCreator.DecideAssigneesAsync(_dataverse.Object, Action, new TaskAssigneeCodes("assignedAttorney1", null, null), _logger, cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── no map: exactly task 404 ──────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithNoRoleMap_ItIsExactlyTask404_OneSourceActionRead_NoStateQuery(bool emptyMap)
    {
        TheFallbackRead(internalContact: ActionInternal);

        var picked = await Decide(emptyMap ? new TaskAssigneeCodes(null, null, null) : null);

        picked.Should().ContainSingle().Which.Value.Should().Be(ActionInternal);
        _dataverse.Verify(d => d.RetrieveAsync(EngineEventColumns.Table, Action,
            It.Is<string[]>(c => c.SequenceEqual(AssignedToDefaults.ResponsibleContactColumns)), It.IsAny<CancellationToken>()), Times.Once());
        _dataverse.VerifyNoOtherCalls();
    }

    // ── outcomes cannot name any slot (uac-r2 condition 4, must fire per slot) ───────────────────────────────────

    [Theory]
    [InlineData("sprk_assignedto")]
    [InlineData("sprk_assignedto1")]
    [InlineData("sprk_assignedto2")]
    [InlineData("SPRK_AssignedTo1")]
    [InlineData("sprk_AssignedTo1@odata.bind")]
    [InlineData("sprk_AssignedTo2@odata.bind")]
    [InlineData("_sprk_assignedto1_value")]
    [InlineData("_sprk_assignedto2_value")]
    public void AnOutcomeNamingAnySlot_IsRefused(string key)
    {
        var stamp = new EngineEventStamp("US-PAT-OA-NONFINAL", "7", "docketing/us/2027.Q1.1", "sha256:" + new string('a', 64));
        var route = new EngineRunRoute(EngineRunKind.Evaluation, Guid.Parse("42100000-0000-4000-8000-0000000e0e7a"));
        var act = () => EngineEventCreator.BodyOf(route, new EngineEventCreate(Action, Guid.NewGuid(), "intent-1", stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
        {
            Columns = new Dictionary<string, object?> { ["sprk_eventname"] = "Respond", [key] = $"/contacts({SiblingContact:D})" },
            IsTask = true,
            AssigneeRoles = new TaskAssigneeCodes("assignedAttorney1", null, null),
        });

        act.Should().Throw<ArgumentException>().WithMessage("*the assignee*");
    }

    // ── which map applies ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheEffectiveMap_IsTheTaskTypeOverride_ThenTheRuleKeyOverride_ThenTheRulesMap()
    {
        var rule = new RuleTaskAssignees { AssignedTo = RuleAssigneeRole.AssignedToInternal };
        var byType = new TaskAssigneeCodes(null, "assignedParalegal1", null);
        var byRule = new TaskAssigneeCodes("assignedAttorney2", null, null);
        var settings = new TaskAssigneeSettings
        {
            ByTaskType = new Dictionary<string, TaskAssigneeCodes>(StringComparer.Ordinal) { ["PAT.RESP.OA"] = byType },
            ByRuleKey = new Dictionary<string, TaskAssigneeCodes>(StringComparer.Ordinal) { ["US-PAT-OA-NONFINAL"] = byRule },
        };

        TaskAssigneeRoles.Effective("PAT.RESP.OA", "US-PAT-OA-NONFINAL", rule, settings).Should().Be(byType);
        TaskAssigneeRoles.Effective("PAT.OTHER", "US-PAT-OA-NONFINAL", rule, settings).Should().Be(byRule);
        TaskAssigneeRoles.Effective("PAT.OTHER", "US-OTHER", rule, settings).Should().Be(new TaskAssigneeCodes("assignedToInternal", null, null));
        TaskAssigneeRoles.Effective("PAT.OTHER", "US-OTHER", null, settings).Should().BeNull();
        TaskAssigneeRoles.Effective("pat.resp.oa", "US-OTHER", null, settings).Should().BeNull("ordinal: no case folding");
    }

    // ── helpers ───────────────────────────────────────────────────────────────────────────────────────────────────

    private Task<IReadOnlyDictionary<TaskAssigneeSlot, Guid>> Decide(TaskAssigneeCodes? roles) =>
        EngineEventCreator.DecideAssigneesAsync(_dataverse.Object, Action, roles, _logger, CancellationToken.None);

    private static TaskAssigneeCodes Map(TaskAssigneeSlot slot, string code) => slot switch
    {
        TaskAssigneeSlot.AssignedTo => new(code, null, null),
        TaskAssigneeSlot.AssignedTo1 => new(null, code, null),
        _ => new(null, null, code),
    };

    /// <summary>The role read of the source Action (its core lookups are in the column set): the core stamp and its own role columns.</summary>
    private void TheSourceAction((string Attribute, string Entity, Guid Id)? core, IReadOnlyDictionary<string, Guid> people, Action<Entity>? extra = null)
    {
        _dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, Action, It.Is<string[]>(c => c.Contains("sprk_regardingmatter")), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid _, string[] columns, CancellationToken _) =>
            {
                var row = new Entity(EngineEventColumns.Table, Action);
                if (core is { } c)
                    row[c.Attribute] = new EntityReference(c.Entity, c.Id);
                foreach (var column in columns.Where(people.ContainsKey))
                    row[column] = new EntityReference("contact", people[column]);
                extra?.Invoke(row);
                return row;
            });
    }

    /// <summary>A core record's role read: only the asked columns are returned, as Dataverse does.</summary>
    private void TheRecord(string entity, Guid id, IReadOnlyDictionary<string, Guid> people) =>
        _dataverse.Setup(d => d.RetrieveAsync(entity, id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid _, string[] columns, CancellationToken _) =>
            {
                var row = new Entity(entity, id);
                foreach (var column in columns.Where(people.ContainsKey))
                    row[column] = new EntityReference("contact", people[column]);
                return row;
            });

    /// <summary>The source Action read for its two responsible columns only: task 404 (no map), or a map whose every code is unknown.</summary>
    private void TheFallbackRead(Guid? internalContact)
    {
        var row = new Entity(EngineEventColumns.Table, Action);
        if (internalContact is { } contact)
            row["sprk_assignedtointernal"] = new EntityReference("contact", contact);
        _dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, Action,
                It.Is<string[]>(c => c.SequenceEqual(AssignedToDefaults.ResponsibleContactColumns)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(row);
    }

    /// <summary>
    /// The active-contact query: answers the asked ids that are in <see cref="_active"/>, and only for an active-state filter; a contact in
    /// <see cref="_removed"/> is left out only when the query asks for the removal marker to be empty (as Dataverse would).
    /// </summary>
    private void ContactStates() =>
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "contact"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                _stateQueries.Add(query);
                query.Criteria.Conditions.Should().Contain(c => c.AttributeName == "statecode" && c.Operator == ConditionOperator.Equal && Equals(c.Values.Single(), 0));
                var asked = query.Criteria.Conditions.Single(c => c.AttributeName == "contactid").Values.Cast<Guid>();
                var unmarkedOnly = query.Criteria.Conditions.Any(c =>
                    c.AttributeName == ContactBindingDecision.ExternalAccessRemovedOnColumn && c.Operator == ConditionOperator.Null);
                return new EntityCollection([.. asked.Where(_active.Contains).Where(id => !unmarkedOnly || !_removed.Contains(id)).Select(id => new Entity("contact", id))]);
            });
}
