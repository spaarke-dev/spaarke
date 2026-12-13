using System.Text.Json;
using System.Text.Json.Serialization;

namespace Spaarke.Rules.Model;

// The closed operator set (FR-01), one type per `op` of $defs/step in rule.schema.json. A formula is a flat ordered list of these.
//
// Polymorphism is System.Text.Json's: the discriminator is the schema's own "op" property, read in any key position
// (RuleJson sets AllowOutOfOrderMetadataProperties, so key order never changes meaning or hash). Which fields an operator may
// carry is the type's property list; which are required is C# `required`. The conditional rules (anchor kind -> per-kind
// fields, one roll, step order, plus xor param) are the validator's, task 105.
//
// RESERVED operators (plusBusinessDays, nextFixedDate, statedPeriod; legacy review R6 c, d, e) are registered with their own
// marker types so a document using one deserialises, and RuleMarkers can name it. Their fields are kept verbatim.

/// <summary>One step of a date formula. Never constructed directly: use a sealed step type.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "op")]
[JsonDerivedType(typeof(AnchorStep), "anchor")]
[JsonDerivedType(typeof(PlusStep), "plus")]
[JsonDerivedType(typeof(MinusStep), "minus")]
[JsonDerivedType(typeof(ShiftDaysStep), "shiftDays")]
[JsonDerivedType(typeof(EndOfMonthStep), "endOfMonth")]
[JsonDerivedType(typeof(AnniversaryStep), "anniversary")]
[JsonDerivedType(typeof(EarliestOfStep), "earliestOf")]
[JsonDerivedType(typeof(LatestOfStep), "latestOf")]
[JsonDerivedType(typeof(WindowStep), "window")]
[JsonDerivedType(typeof(CapStep), "cap")]
[JsonDerivedType(typeof(RollStep), "roll")]
[JsonDerivedType(typeof(NotificationFictionStep), "notificationFiction")]
[JsonDerivedType(typeof(GraceAfterStep), "graceAfter")]
[JsonDerivedType(typeof(ReservedPlusBusinessDaysStep), "plusBusinessDays")]
[JsonDerivedType(typeof(ReservedNextFixedDateStep), "nextFixedDate")]
[JsonDerivedType(typeof(ReservedStatedPeriodStep), "statedPeriod")]
public abstract record RuleStep
{
    /// <summary>The schema's name for this operator (the value of the "op" property).</summary>
    [JsonIgnore]
    public string Op => RuleDiscriminator.Of(GetType(), typeof(RuleStep));
}

/// <summary>
/// The date-reference fields shared by the anchor step and the bounded operators (schema $defs/dateRefRules). Which of them each
/// <see cref="Kind"/> requires or forbids is a validator rule.
/// </summary>
public abstract record RuleDateRefStep : RuleStep
{
    public required RuleDateRefKind Kind { get; init; }

    /// <summary>An asset date fact (assetDate, firstNonEmpty).</summary>
    public string? Fact { get; init; }

    /// <summary>The fallback asset date fact of firstNonEmpty.</summary>
    public string? OrElse { get; init; }

    /// <summary>A member key of the same block (memberDate, ruleOutput).</summary>
    public string? Member { get; init; }

    public RuleMemberDateKind? Date { get; init; }

    public RuleDateBasis? Basis { get; init; }

    public string? LinkTypeCode { get; init; }

    public RuleLinkSelect? Select { get; init; }

    public string? RuleKey { get; init; }
}

/// <summary>The first step of every formula: where the computation starts.</summary>
public sealed record AnchorStep : RuleDateRefStep;

/// <summary>A period or a period parameter. Exactly one of the two is set in a valid document (validator rule).</summary>
public abstract record RuleOffsetStep : RuleStep
{
    /// <summary>Canonical ISO-8601 period text (for example P3M). Parsed by the date library, never here.</summary>
    public string? Period { get; init; }

    /// <summary>A period parameter code resolved per office from a parameter set.</summary>
    public string? Param { get; init; }
}

/// <summary>Adds a period to the anchor.</summary>
public sealed record PlusStep : RuleOffsetStep;

/// <summary>Subtracts a period from the anchor.</summary>
public sealed record MinusStep : RuleOffsetStep;

/// <summary>Adds a grace period after the date so far.</summary>
public sealed record GraceAfterStep : RuleOffsetStep;

/// <summary>Moves the date by a small number of days (legacy G2 "day before"). Days are -31..31 and never 0 (validator rule).</summary>
public sealed record ShiftDaysStep : RuleStep
{
    public required int Days { get; init; }
}

/// <summary>Moves the date to the last day of its month.</summary>
public sealed record EndOfMonthStep : RuleStep;

/// <summary>The next anniversary of an asset date.</summary>
public sealed record AnniversaryStep : RuleStep
{
    /// <summary>The asset date fact the anniversary is of.</summary>
    public required string Of { get; init; }

    public required bool Strict { get; init; }

    public required RuleLeapDay LeapDay { get; init; }
}

/// <summary>earliestOf, latestOf and cap: a date reference that bounds the date so far, with null handling and an optional offset.</summary>
public abstract record RuleBoundStep : RuleDateRefStep
{
    public string? Period { get; init; }

    public string? Param { get; init; }

    public RuleSign? Sign { get; init; }

    public required RuleWhenNull WhenNull { get; init; }
}

/// <summary>The earlier of the date so far and a bound.</summary>
public sealed record EarliestOfStep : RuleBoundStep;

/// <summary>The later of the date so far and a bound.</summary>
public sealed record LatestOfStep : RuleBoundStep;

/// <summary>The date so far, capped at a bound.</summary>
public sealed record CapStep : RuleBoundStep;

/// <summary>A window around the date. Only the open edge is named; the close edge is the formula's result (SV-02).</summary>
public sealed record WindowStep : RuleStep
{
    public required RuleWindowEdge Edge { get; init; }

    public string? Period { get; init; }

    public string? Param { get; init; }

    public required RuleSign Sign { get; init; }

    public required RuleWindowFrom From { get; init; }
}

/// <summary>Rolls the date onto a working day of a calendar. Exactly one per formula; the calendar is absent iff the mode is none.</summary>
public sealed record RollStep : RuleStep
{
    public required RuleRollMode Mode { get; init; }

    public string? Calendar { get; init; }
}

/// <summary>Applies a notification fiction (for example EPO.R126) defined in a calendar file.</summary>
public sealed record NotificationFictionStep : RuleStep
{
    public required string Fiction { get; init; }

    public required string Calendar { get; init; }
}

/// <summary>
/// A step whose operator is reserved in v1. It deserialises (so a document that uses it can be reported precisely) and is never
/// evaluated: task 105 rejects it and task 103 throws <c>ReservedOperatorException</c>. Every other field is kept verbatim, so the
/// document still serialises to the same canonical bytes it was read from.
/// </summary>
public abstract record RuleReservedStep : RuleStep
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Fields { get; init; }
}

/// <summary>Reserved: add business days (legacy review R6 c).</summary>
public sealed record ReservedPlusBusinessDaysStep : RuleReservedStep;

/// <summary>Reserved: next fixed month and day (legacy review R6 d).</summary>
public sealed record ReservedNextFixedDateStep : RuleReservedStep;

/// <summary>Reserved: a period stated by the Action (legacy review R6 e).</summary>
public sealed record ReservedStatedPeriodStep : RuleReservedStep;
