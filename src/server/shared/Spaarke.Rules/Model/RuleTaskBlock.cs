using System.Text.Json.Serialization;

namespace Spaarke.Rules.Model;

/// <summary>
/// One member of a DeadlineFamily block (schema $defs/member): one Task (one sprk_event) with its type, class, close mode,
/// activation, gate and date formula. The members of a document together are its task block (<see cref="RuleDocument.Members"/>).
/// </summary>
public sealed record RuleTaskMember
{
    /// <summary>The member key inside the rule (ssp, ext1, bar, reportClient).</summary>
    public required string Key { get; init; }

    public required string TaskType { get; init; }

    public required ContentTaskClass Class { get; init; }

    /// <summary>The closure group this member belongs to: exactly one, by construction.</summary>
    public required string ClosureGroup { get; init; }

    public required ContentCloseMode CloseMode { get; init; }

    /// <summary>The guided decision flow. Present iff the close mode is decision (validator rule).</summary>
    public string? DecisionFlow { get; init; }

    public required RuleActivation Activation { get; init; }

    public required ContentGate Gate { get; init; }

    /// <summary>The date formula: a flat ordered list of operator steps.</summary>
    public required IReadOnlyList<RuleStep> Formula { get; init; }

    /// <summary>The statutory bar of its group. A flag: present means true, absent means not terminal (no false spelling).</summary>
    [JsonConverter(typeof(RuleConstTrueConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Terminal { get; init; }

    /// <summary>The member whose date this Task shows as its final due date. Must be terminal in the same group (static check).</summary>
    public string? FinalDueMember { get; init; }

    public string? Reminders { get; init; }

    /// <summary>Task 421: which role fills each of this Task's assignee slots. Absent: the rule maps no slot.</summary>
    public RuleTaskAssignees? Assignees { get; init; }
}

/// <summary>When a member becomes live (FR-04). Discriminated by the schema's "on" property.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "on")]
[JsonDerivedType(typeof(TriggerActivation), "trigger")]
[JsonDerivedType(typeof(ActionActivation), "action")]
[JsonDerivedType(typeof(MissedActivation), "missed")]
[JsonDerivedType(typeof(OutcomeActivation), "outcome")]
public abstract record RuleActivation
{
    /// <summary>The schema's name for this activation (the value of the "on" property).</summary>
    [JsonIgnore]
    public string On => RuleDiscriminator.Of(GetType(), typeof(RuleActivation));
}

/// <summary>With the block, on the rule's trigger.</summary>
public sealed record TriggerActivation : RuleActivation;

/// <summary>On a later Action of the block (a remedy anchored on a new Action).</summary>
public sealed record ActionActivation : RuleActivation
{
    public required string ActionTypeCode { get; init; }
}

/// <summary>On Missed(member): the system TaskMissed Action for that member.</summary>
public sealed record MissedActivation : RuleActivation
{
    public required string Member { get; init; }
}

/// <summary>On Outcome(member, value) inside the same block (design 8.8).</summary>
public sealed record OutcomeActivation : RuleActivation
{
    public required string Member { get; init; }

    public required ContentCompletionOutcome Outcome { get; init; }
}
