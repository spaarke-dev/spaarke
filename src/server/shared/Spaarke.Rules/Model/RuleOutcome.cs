using System.Text.Json;
using System.Text.Json.Serialization;

namespace Spaarke.Rules.Model;

// The R1 outcome catalog (design 8.1, FR-18): one type per `type` of $defs/outcome in rule.schema.json. Which types a rule type may
// use, and which fields each type requires or forbids beyond what its class declares, are validator rules (task 105).
//
// RESERVED outcome types (UpdateRecordFamily: R2; CalendarEntry: Phase 4; CreateTodo: the to-do domain) deserialise to a marker so
// a document that uses one is reported precisely. Their fields are kept verbatim.

/// <summary>One typed intent. Discriminated by the schema's "type" property.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(CreateEventOutcome), "CreateEvent")]
[JsonDerivedType(typeof(CloseEventOutcome), "CloseEvent")]
[JsonDerivedType(typeof(SupersedeEventOutcome), "SupersedeEvent")]
[JsonDerivedType(typeof(UpdateFieldOutcome), "UpdateField")]
[JsonDerivedType(typeof(CreateRecordOutcome), "CreateRecord")]
[JsonDerivedType(typeof(CreateFamilyMembersOutcome), "CreateFamilyMembers")]
[JsonDerivedType(typeof(NotifyOutcome), "Notify")]
[JsonDerivedType(typeof(EmailOutcome), "Email")]
[JsonDerivedType(typeof(ReservedUpdateRecordFamilyOutcome), "UpdateRecordFamily")]
[JsonDerivedType(typeof(ReservedCalendarEntryOutcome), "CalendarEntry")]
[JsonDerivedType(typeof(ReservedCreateTodoOutcome), "CreateTodo")]
public abstract record RuleOutcome
{
    /// <summary>The schema's name for this outcome type (the value of the "type" property).</summary>
    [JsonIgnore]
    public string Type => RuleDiscriminator.Of(GetType(), typeof(RuleOutcome));
}

/// <summary>An outcome of an implemented type. Every one carries a gate (design 8.1).</summary>
public abstract record RuleGatedOutcome : RuleOutcome
{
    public required ContentGate Gate { get; init; }
}

/// <summary>Records a system Action (for example a lapse).</summary>
public sealed record CreateEventOutcome : RuleGatedOutcome
{
    public required RuleEventKind EventKind { get; init; }

    public required string ActionTypeCode { get; init; }
}

/// <summary>Closes open Tasks of the listed types with an outcome.</summary>
public sealed record CloseEventOutcome : RuleGatedOutcome
{
    public required IReadOnlyList<string> TaskTypes { get; init; }

    /// <summary>Completed or NotApplicable (validator rule).</summary>
    public required ContentCompletionOutcome CloseOutcome { get; init; }
}

/// <summary>Supersedes open Tasks of the listed types.</summary>
public sealed record SupersedeEventOutcome : RuleGatedOutcome
{
    public required IReadOnlyList<string> TaskTypes { get; init; }
}

/// <summary>Writes an allow-listed asset field, from a literal or from a date formula.</summary>
public sealed record UpdateFieldOutcome : RuleGatedOutcome
{
    /// <summary>An asset.* field path. The validator checks the allow-list (design 8.2).</summary>
    public required string Field { get; init; }

    public required RuleValueKind ValueKind { get; init; }

    /// <summary>The literal. Present unless the value kind is date (validator rule).</summary>
    public RuleOutcomeValue? Value { get; init; }

    /// <summary>The date formula. Present iff the value kind is date (validator rule).</summary>
    public IReadOnlyList<RuleStep>? Formula { get; init; }
}

/// <summary>Proposes a related record (gate Confirm only, validator rule).</summary>
public sealed record CreateRecordOutcome : RuleGatedOutcome
{
    public required string RecordKind { get; init; }

    public string? FilingTypeCode { get; init; }

    public required string Relation { get; init; }
}

/// <summary>Proposes a family of related records, one per listed member (gate Confirm only, validator rule; design 8.6).</summary>
public sealed record CreateFamilyMembersOutcome : RuleGatedOutcome
{
    public required string Purpose { get; init; }

    /// <summary>The Action fact that lists the members. The rule never guesses the set.</summary>
    public required string MemberSource { get; init; }

    public required RuleFamilyMemberKey MemberKey { get; init; }

    public required string FilingTypeCode { get; init; }

    public IReadOnlyList<RuleFilingTypeOverride>? FilingTypeOverrides { get; init; }

    public required string Relation { get; init; }
}

/// <summary>A filing-type override for one office of a family.</summary>
public sealed record RuleFilingTypeOverride
{
    public required string Office { get; init; }

    public required string FilingTypeCode { get; init; }
}

/// <summary>Notifies a role in-app or in a digest.</summary>
public sealed record NotifyOutcome : RuleGatedOutcome
{
    public required string Template { get; init; }

    public required string RecipientRole { get; init; }

    public required RuleNotifyChannel Channel { get; init; }
}

/// <summary>Drafts an email (gate Draft only in R1, validator rule; D-DK-08).</summary>
public sealed record EmailOutcome : RuleGatedOutcome
{
    public required string Template { get; init; }

    public required string RecipientRole { get; init; }

    public required bool External { get; init; }
}

/// <summary>
/// An outcome whose type is reserved in v1. It deserialises (so a document that uses it can be reported precisely) and is never
/// evaluated; task 105 rejects it. Every field is kept verbatim.
/// </summary>
public abstract record RuleReservedOutcome : RuleOutcome
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Fields { get; init; }
}

/// <summary>Reserved: organization rules (R2).</summary>
public sealed record ReservedUpdateRecordFamilyOutcome : RuleReservedOutcome;

/// <summary>Reserved: calendar entries (Phase 4).</summary>
public sealed record ReservedCalendarEntryOutcome : RuleReservedOutcome;

/// <summary>Reserved: to-do creation (the to-do rules domain).</summary>
public sealed record ReservedCreateTodoOutcome : RuleReservedOutcome;

/// <summary>The literal value of an UpdateField outcome: a string (a code), a boolean or an integer.</summary>
[JsonConverter(typeof(RuleOutcomeValueConverter))]
public readonly record struct RuleOutcomeValue
{
    private RuleOutcomeValue(string? text, bool? boolean, long? integer)
    {
        Text = text;
        Boolean = boolean;
        Integer = integer;
    }

    public string? Text { get; }

    public bool? Boolean { get; }

    public long? Integer { get; }

    public static RuleOutcomeValue FromText(string text) => new(text ?? throw new ArgumentNullException(nameof(text)), null, null);

    public static RuleOutcomeValue FromBoolean(bool value) => new(null, value, null);

    public static RuleOutcomeValue FromInteger(long value) => new(null, null, value);
}
