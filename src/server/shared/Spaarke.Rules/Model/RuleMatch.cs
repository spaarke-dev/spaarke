using System.Text.Json;
using System.Text.Json.Serialization;
using NodaTime;

namespace Spaarke.Rules.Model;

/// <summary>
/// The match of a rule (schema $defs/match): the trigger and a conjunction of unary tests over declared typed attributes.
/// Empty tests mean the trigger and the scope alone decide.
/// </summary>
public sealed record RuleMatch
{
    /// <summary>The trigger. An open set (task 008, TF-3): today an Action type code; see <see cref="RuleTrigger"/>.</summary>
    public required RuleTrigger Trigger { get; init; }

    public required IReadOnlyList<RuleTest> Tests { get; init; }
}

/// <summary>
/// The trigger of a rule. An OPEN set: schema v1 knows one alternative, an Action type code (a JSON string); a later domain adds
/// others (a schedule, a record event; notes/todo-rules-fit.md TF-3) without a breaking change. A value this build does not know
/// deserialises to <see cref="UnrecognizedTrigger"/> (kept verbatim) and gets a specific diagnostic from <see cref="RuleMarkers"/>,
/// never a crash.
/// </summary>
[JsonConverter(typeof(RuleTriggerConverter))]
public abstract record RuleTrigger
{
    /// <summary>True when this build can evaluate the trigger.</summary>
    [JsonIgnore]
    public abstract bool IsKnown { get; }

    /// <summary>The specific diagnostic for an unknown trigger; null when the trigger is known.</summary>
    [JsonIgnore]
    public abstract string? UnknownDiagnostic { get; }
}

/// <summary>An Action type code (for example US.PAT.OA.NONFINAL.MAILED). Rules trigger only on these in v1 (FR-06).</summary>
public sealed record ActionTypeTrigger(string Code) : RuleTrigger
{
    public override bool IsKnown => true;

    public override string? UnknownDiagnostic => null;
}

/// <summary>A trigger of a shape this build does not know. The raw JSON is kept so the document still hashes as it was written.</summary>
public sealed record UnrecognizedTrigger(JsonElement Raw) : RuleTrigger
{
    public override bool IsKnown => false;

    public override string? UnknownDiagnostic =>
        "Unrecognized match.trigger: this build knows one trigger shape, an Action type code (a JSON string); got a JSON "
        + Raw.ValueKind.ToString().ToLowerInvariant() + ". A new trigger kind is added by a later schema minor version (notes/todo-rules-fit.md TF-3).";
}

/// <summary>One unary test of a match, over one declared fact path. Discriminated by the schema's "test" property.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "test")]
[JsonDerivedType(typeof(InTest), "in")]
[JsonDerivedType(typeof(NotInTest), "notIn")]
[JsonDerivedType(typeof(BoolTest), "bool")]
[JsonDerivedType(typeof(RangeTest), "range")]
[JsonDerivedType(typeof(IsNullTest), "isNull")]
public abstract record RuleTest
{
    /// <summary>A fact path: asset.*, action.* or derived.* (never task.*, FR-06, FR-08).</summary>
    public required string Attr { get; init; }

    /// <summary>The schema's name for this test (the value of the "test" property).</summary>
    [JsonIgnore]
    public string Test => RuleDiscriminator.Of(GetType(), typeof(RuleTest));
}

/// <summary>The fact is one of the values. A null fact never matches.</summary>
public sealed record InTest : RuleTest
{
    public required IReadOnlyList<RuleTestValue> Values { get; init; }
}

/// <summary>The fact is none of the values. <see cref="MatchesNull"/> says whether a null fact matches (legacy G11).</summary>
public sealed record NotInTest : RuleTest
{
    public required IReadOnlyList<RuleTestValue> Values { get; init; }

    public required bool MatchesNull { get; init; }
}

/// <summary>A boolean fact equals <see cref="Value"/>. A null fact never matches.</summary>
public sealed record BoolTest : RuleTest
{
    public required bool Value { get; init; }
}

/// <summary>The fact is null (<c>Value</c> true) or not null (false).</summary>
public sealed record IsNullTest : RuleTest
{
    public required bool Value { get; init; }
}

/// <summary>
/// The fact lies in a range of dates or integers. A bound and its inclusivity flag come together (validator rule); at least one
/// bound is present. A null fact never matches.
/// </summary>
public sealed record RangeTest : RuleTest
{
    public RuleBound? Min { get; init; }

    public RuleBound? Max { get; init; }

    public bool? MinInclusive { get; init; }

    public bool? MaxInclusive { get; init; }
}

/// <summary>A literal in an in/notIn test: a code (a string with no spaces) or an integer. Never a label (design 6.7).</summary>
[JsonConverter(typeof(RuleTestValueConverter))]
public readonly record struct RuleTestValue
{
    private RuleTestValue(string? text, long? integer)
    {
        Text = text;
        Integer = integer;
    }

    /// <summary>The code, when this value is a string.</summary>
    public string? Text { get; }

    /// <summary>The integer, when this value is an integer.</summary>
    public long? Integer { get; }

    public static RuleTestValue FromText(string text) => new(text ?? throw new ArgumentNullException(nameof(text)), null);

    public static RuleTestValue FromInteger(long value) => new(null, value);
}

/// <summary>A bound of a range test: an office-local date or an integer.</summary>
[JsonConverter(typeof(RuleBoundConverter))]
public readonly record struct RuleBound
{
    private RuleBound(LocalDate? date, long? integer)
    {
        Date = date;
        Integer = integer;
    }

    /// <summary>The date, when this bound is a date (a yyyy-MM-dd string in JSON).</summary>
    public LocalDate? Date { get; }

    /// <summary>The integer, when this bound is an integer.</summary>
    public long? Integer { get; }

    public static RuleBound FromDate(LocalDate date) => new(date, null);

    public static RuleBound FromInteger(long value) => new(null, value);

    // Written by hand so the date prints in ISO form whatever the thread culture is.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Date = ").Append(RuleDateText.Iso(Date)).Append(", Integer = ").Append(Integer?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null");
        return true;
    }
}
