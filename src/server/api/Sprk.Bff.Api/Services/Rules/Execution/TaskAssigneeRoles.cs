using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>One of an engine Task's three assignee slots (task 421): <c>sprk_assignedto</c>, <c>sprk_assignedto1</c>, <c>sprk_assignedto2</c>.</summary>
internal enum TaskAssigneeSlot
{
    AssignedTo,
    AssignedTo1,
    AssignedTo2,
}

/// <summary>
/// The role CODE named for each slot of one Task, as text (task 421): the rule's <see cref="RuleTaskAssignees"/> in its schema spelling, or a
/// docketing settings override. Text, not the enum, so a code the closed map does not know (a settings body changed outside the settings
/// service) reaches the creator and leaves its slot blank with a warning (uac-r2 condition 2), instead of failing the run. Null: not mapped.
/// </summary>
internal sealed record TaskAssigneeCodes(string? AssignedTo, string? AssignedTo1, string? AssignedTo2)
{
    /// <summary>The rule's map in its schema spelling, or null when the rule maps no slot.</summary>
    public static TaskAssigneeCodes? Of(RuleTaskAssignees? assignees) => assignees is null || assignees.IsEmpty
        ? null
        : new(Name(assignees.AssignedTo), Name(assignees.AssignedTo1), Name(assignees.AssignedTo2));

    /// <summary>The code named for <paramref name="slot"/>, or null.</summary>
    public string? CodeOf(TaskAssigneeSlot slot) => slot switch
    {
        TaskAssigneeSlot.AssignedTo => AssignedTo,
        TaskAssigneeSlot.AssignedTo1 => AssignedTo1,
        TaskAssigneeSlot.AssignedTo2 => AssignedTo2,
        _ => null,
    };

    private static string? Name(RuleAssigneeRole? role) => role is { } value ? ContentEnumNames.ToSchemaName(value) : null;
}

/// <summary>
/// The customer's assignee overrides one run applies (task 421; docketing settings <c>taskAssignment.overrides</c>, task 418's settings
/// home): a whole slot map per Task type and per rule key. Built by <c>DocketingRunSettingsLoader</c> with the run's gates; carried on
/// <c>GateSettings</c>, the per-run settings snapshot, so no new registration is needed.
/// </summary>
internal sealed record TaskAssigneeSettings
{
    /// <summary>No overrides: every Task uses its rule's map.</summary>
    public static TaskAssigneeSettings None { get; } = new();

    /// <summary>A slot map per Task type code (ordinal).</summary>
    public IReadOnlyDictionary<string, TaskAssigneeCodes> ByTaskType { get; init; } = new Dictionary<string, TaskAssigneeCodes>(StringComparer.Ordinal);

    /// <summary>A slot map per rule key (ordinal).</summary>
    public IReadOnlyDictionary<string, TaskAssigneeCodes> ByRuleKey { get; init; } = new Dictionary<string, TaskAssigneeCodes>(StringComparer.Ordinal);

    /// <summary>True when there is no override.</summary>
    public bool IsEmpty => ByTaskType.Count == 0 && ByRuleKey.Count == 0;
}

/// <summary>
/// The closed role map of rule-defined Task assignment (spaarke-rules-engine-r1 task 421; owner decision 2026-12-10; uac-r2 conditions
/// 1 and 2 in <c>notes/task-421-task-assignment.md</c>): each role CODE a rule or the docketing settings may name is exactly one of the six
/// Contact columns the record a Task is about carries (MembershipOptions' canonical registry: sprk_matter, sprk_project,
/// sprk_workassignment and sprk_event each list all six as Contact). Nothing else can be named: not a column, not a contact id, not a law
/// firm (an Organization), not <c>sprk_assignedto</c> itself. Pure and static (ADR-010: no interface, no registration).
/// </summary>
/// <remarks>
/// <para><b>Which map applies (<see cref="Effective"/>).</b> A docketing settings override by Task type, else one by rule key, else the
/// rule's own map. An override replaces the rule's whole map (a slot it leaves out is not mapped), so a customer can also unmap a slot.</para>
/// <para>§11: (1) Existing: <c>EligibleApproverResolver.RoleColumns</c> (eBilling approver roles to the same columns) and
/// <see cref="Sprk.Bff.Api.Services.Dataverse.AssignedToDefaults"/> (the responsible-contact precedence for <c>sprk_assignedto</c>).
/// (2) Extension: the billing map is keyed by a Dataverse choice and includes <c>sprk_assignedto</c> (a role on Work Assignment), which a
/// Task slot must never copy; AssignedToDefaults has one fixed precedence shared with TaskActionCore and To Do generation, so a per-rule map
/// cannot live in it. This class only names the closed set; AssignedToDefaults stays the <c>sprk_assignedto</c> fallback, unchanged.
/// (3) Cost of doing nothing: an engine Task can only go to the source Action's responsible contact or nobody, and Assigned To 1 and 2 are
/// never filled (the POML's cost of doing nothing).</para>
/// </remarks>
internal static class TaskAssigneeRoles
{
    /// <summary>The role code to its one Contact column. Exactly the six; a test pins it to <see cref="RuleAssigneeRole"/> and the schema.</summary>
    internal static readonly IReadOnlyDictionary<string, string> ColumnByRole = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["assignedAttorney1"] = "sprk_assignedattorney1",
        ["assignedAttorney2"] = "sprk_assignedattorney2",
        ["assignedParalegal1"] = "sprk_assignedparalegal1",
        ["assignedParalegal2"] = "sprk_assignedparalegal2",
        ["assignedToInternal"] = "sprk_assignedtointernal",
        ["assignedToExternal"] = "sprk_assignedtoexternal",
    };

    /// <summary>The slots in write order, with the column each fills and its navigation property (sprk_event: sprk_AssignedTo, 1, 2).</summary>
    internal static readonly IReadOnlyList<(TaskAssigneeSlot Slot, string Column, string Bind)> Slots =
    [
        (TaskAssigneeSlot.AssignedTo, AssignedToDefaults.AssignedToAttribute, EngineEventCreator.AssignedToBind),
        (TaskAssigneeSlot.AssignedTo1, "sprk_assignedto1", "sprk_AssignedTo1@odata.bind"),
        (TaskAssigneeSlot.AssignedTo2, "sprk_assignedto2", "sprk_AssignedTo2@odata.bind"),
    ];

    /// <summary>
    /// The FR-26 core lookups of the source Action, in the order they are consulted: the record the Task is about. THE list is
    /// AssignedToDefaults' (one list, so the role read and the Assigned To fallback can never consult different core records). There is one
    /// core stamp; the first one set is read and no other.
    /// </summary>
    internal static IReadOnlyList<(string Attribute, string Entity)> CoreLookups => AssignedToDefaults.CoreLookups;

    /// <summary>The Contact column of a role code; false for anything outside the closed set (ordinal: no case folding).</summary>
    internal static bool TryColumnOf(string? code, out string column)
    {
        column = string.Empty;
        if (code is null || !ColumnByRole.TryGetValue(code, out var found))
            return false;
        column = found;
        return true;
    }

    /// <summary>
    /// The slot map a Task uses: a settings override for its Task type, else one for its rule key, else the rule's map; null when nothing
    /// maps a slot (the creator then applies only the task 404 rule to <c>sprk_assignedto</c>).
    /// </summary>
    internal static TaskAssigneeCodes? Effective(string? taskType, string? ruleKey, RuleTaskAssignees? ruleMap, TaskAssigneeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (taskType is not null && settings.ByTaskType.TryGetValue(taskType, out var byType))
            return byType;
        if (ruleKey is not null && settings.ByRuleKey.TryGetValue(ruleKey, out var byRule))
            return byRule;
        return TaskAssigneeCodes.Of(ruleMap);
    }
}
