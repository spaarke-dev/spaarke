using System.Text.Json.Serialization;

namespace Spaarke.Rules.Model;

/// <summary>
/// A closure group of a DeadlineFamily block (design 6.2, schema $defs/closureGroup): how its members close. Each member names
/// exactly one group (<see cref="RuleTaskMember.ClosureGroup"/>).
/// </summary>
public sealed record RuleClosureGroup
{
    public required string Code { get; init; }

    public required RuleClosurePolicy Policy { get; init; }

    /// <summary>Gate on the automatic sibling and Action closes of this group (Auto or Confirm).</summary>
    public required ContentGate CloseGate { get; init; }

    /// <summary>Actions that close members of the group. Required when the policy is closedByAction (validator rule).</summary>
    public IReadOnlyList<RuleClosingAction>? ClosingActions { get; init; }

    /// <summary>The group was inferred by migration from legacy label pairs (design 12.1). A flag: present means true.</summary>
    [JsonConverter(typeof(RuleConstTrueConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Inferred { get; init; }

    /// <summary>A reviewer confirmed the inferred group. A flag: present means true; requires <see cref="Inferred"/>.</summary>
    [JsonConverter(typeof(RuleConstTrueConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Reviewed { get; init; }
}
