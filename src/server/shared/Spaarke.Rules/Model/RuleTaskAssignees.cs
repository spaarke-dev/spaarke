using System.Text;
using System.Text.Json.Serialization;

namespace Spaarke.Rules.Model;

/// <summary>
/// Which role fills each of a Task's three assignee slots (task 421; rule schema <c>$defs/taskAssignees</c>; owner decision 2026-12-10):
/// <c>assignedTo</c>, <c>assignedTo1</c>, <c>assignedTo2</c>, each a <see cref="RuleAssigneeRole"/> or absent (that slot is not mapped and
/// stays blank). Carried by a block member, a watch and a cycle schedule, and copied onto the Task's <c>CreateTaskIntent</c>. The core
/// never resolves a role to a person: the engine creator reads the role's contact from the record the Task is about, at create time.
/// At least one slot is mapped (schema <c>minProperties</c>; validator RV004): an empty map is spelled by leaving it out.
/// </summary>
public sealed record RuleTaskAssignees
{
    /// <summary>The role for <c>sprk_assignedto</c> (Assigned To).</summary>
    public RuleAssigneeRole? AssignedTo { get; init; }

    /// <summary>The role for <c>sprk_assignedto1</c> (Assigned To 1).</summary>
    public RuleAssigneeRole? AssignedTo1 { get; init; }

    /// <summary>The role for <c>sprk_assignedto2</c> (Assigned To 2).</summary>
    public RuleAssigneeRole? AssignedTo2 { get; init; }

    /// <summary>True when no slot is mapped (the schema refuses that spelling; the validator reports it).</summary>
    [JsonIgnore]
    public bool IsEmpty => AssignedTo is null && AssignedTo1 is null && AssignedTo2 is null;

    // Schema spellings, so a plan's text form does not depend on the enum's C# names.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("AssignedTo = ").Append(Name(AssignedTo))
            .Append(", AssignedTo1 = ").Append(Name(AssignedTo1))
            .Append(", AssignedTo2 = ").Append(Name(AssignedTo2));
        return true;
    }

    private static string? Name(RuleAssigneeRole? role) => role is { } value ? ContentEnumNames.ToSchemaName(value) : null;
}
