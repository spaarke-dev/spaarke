using NodaTime;

namespace Spaarke.Rules.Model;

/// <summary>The declared type of a parameter (parameters schema <c>parameter.valueType</c>).</summary>
public enum ParametersValueType
{
    /// <summary>A canonical period (<c>P6M</c>).</summary>
    [ContentSchemaName("period")]
    Period = 0,

    /// <summary>An integer.</summary>
    [ContentSchemaName("integer")]
    Integer = 1,

    /// <summary>A calendar date.</summary>
    [ContentSchemaName("date")]
    Date = 2,

    /// <summary>A boolean.</summary>
    [ContentSchemaName("boolean")]
    Boolean = 3,

    /// <summary>A code.</summary>
    [ContentSchemaName("code")]
    Code = 4,
}

/// <summary>How a reminder is delivered.</summary>
public enum ParametersDelivery
{
    /// <summary>In the application.</summary>
    [ContentSchemaName("inApp")]
    InApp = 0,

    /// <summary>By email.</summary>
    [ContentSchemaName("email")]
    Email = 1,

    /// <summary>In a digest.</summary>
    [ContentSchemaName("digest")]
    Digest = 2,
}

/// <summary>A parameter value of one declared type. Exactly one subtype exists per <see cref="ParametersValueType"/>.</summary>
public abstract record ParametersTypedValue
{
    /// <summary>The declared type this value has.</summary>
    public abstract ParametersValueType ValueType { get; }
}

/// <summary>A period value (PCT 30 months, Hague refusal 6 or 12 months).</summary>
/// <param name="Value">The period.</param>
public sealed record ParametersPeriodValue(ParametersPeriod Value) : ParametersTypedValue
{
    /// <inheritdoc />
    public override ParametersValueType ValueType => ParametersValueType.Period;
}

/// <summary>An integer value (a count, a term number, a fee amount in minor units).</summary>
/// <param name="Value">The integer.</param>
public sealed record ParametersIntegerValue(long Value) : ParametersTypedValue
{
    /// <inheritdoc />
    public override ParametersValueType ValueType => ParametersValueType.Integer;
}

/// <summary>A date value.</summary>
/// <param name="Value">The office-local calendar date.</param>
public sealed record ParametersDateValue(LocalDate Value) : ParametersTypedValue
{
    /// <inheritdoc />
    public override ParametersValueType ValueType => ParametersValueType.Date;

    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    protected override bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Value = ").Append(ContentDates.Iso(Value));
        return true;
    }
}

/// <summary>A boolean value.</summary>
/// <param name="Value">The boolean.</param>
public sealed record ParametersBooleanValue(bool Value) : ParametersTypedValue
{
    /// <inheritdoc />
    public override ParametersValueType ValueType => ParametersValueType.Boolean;
}

/// <summary>A code value.</summary>
/// <param name="Value">The code.</param>
public sealed record ParametersCodeValue(string Value) : ParametersTypedValue
{
    /// <inheritdoc />
    public override ParametersValueType ValueType => ParametersValueType.Code;
}

/// <summary>One dated value of a parameter for one office or Contracting Party.</summary>
/// <param name="Office">ST.3 office code, or <c>ANY</c> for the default for offices not listed.</param>
/// <param name="Effective">The window in which this value applies.</param>
/// <param name="Value">The typed value; its type is the parameter's <see cref="ParametersDefinition.ValueType"/>.</param>
/// <param name="SourceAuthority">The <c>authorityCode</c> of an entry in the set's sources, or null.</param>
/// <param name="Provisional">True when the value is provisional (written only as <c>true</c> in the file).</param>
public sealed record ParametersValue(
    string Office,
    ContentEffective Effective,
    ParametersTypedValue Value,
    string? SourceAuthority,
    bool Provisional);

/// <summary>A parameter: a code, a type, and its dated values per office (design 6.1, OpenFisca style).</summary>
/// <param name="Code">Dotted upper-case code (HAGUE.REFUSAL_PERIOD).</param>
/// <param name="ValueType">Declared type of every value.</param>
/// <param name="Description">Display text, or null.</param>
/// <param name="Values">The values, in file order. Windows for one office do not overlap (checked at load).</param>
public sealed record ParametersDefinition(
    string Code,
    ParametersValueType ValueType,
    string? Description,
    IReadOnlyList<ParametersValue> Values)
{
    /// <summary>
    /// The value for <paramref name="office"/> on <paramref name="date"/>: the office's own value in force on that date, else the
    /// <c>ANY</c> value in force; null when neither exists. A specific office wins over <c>ANY</c> (parameters schema). The date is
    /// the rule's governing date (design 7.1). Deterministic: the schema forbids overlapping windows, and if a hand-built set
    /// has two, the one that starts latest wins.
    /// </summary>
    public ParametersValue? Resolve(string office, LocalDate date)
    {
        return Pick(office) ?? (string.Equals(office, "ANY", StringComparison.Ordinal) ? null : Pick("ANY"));

        ParametersValue? Pick(string wanted) =>
            Values
                .Where(v => string.Equals(v.Office, wanted, StringComparison.Ordinal) && v.Effective.Contains(date))
                .OrderByDescending(v => v.Effective.From)
                .FirstOrDefault();
    }
}

/// <summary>One reminder of a reminder set: how long before the Task's due date, how, and to whom.</summary>
/// <param name="Before">Offset before the Task's due date.</param>
/// <param name="Delivery">Delivery channel.</param>
/// <param name="RecipientRole">Recipient role code.</param>
public sealed record ParametersReminder(ParametersPeriod Before, ParametersDelivery Delivery, string RecipientRole);

/// <summary>A rule-default reminder template (design 8.3), resolved rule, then profile overlay, then task override.</summary>
/// <param name="Code">Hyphenated upper-case code (STD-PATENT-RESPONSE).</param>
/// <param name="Reminders">The reminders, in file order.</param>
public sealed record ParametersReminderSet(string Code, IReadOnlyList<ParametersReminder> Reminders);

/// <summary>
/// One parameter-set file: dated per-office parameters (treaty periods, fees as integers, series values) and reminder sets. They
/// change without a rule-text edit (design 6.1). A formula reads a period with <c>{op: plus, param: CODE}</c>; <see cref="ParametersDefinition.Resolve"/>
/// returns the value for the right's office on the rule's governing date.
/// </summary>
/// <param name="ParameterSetId">Id (TREATY-PERIODS, US-PAT).</param>
/// <param name="Description">Display text, or null.</param>
/// <param name="Assurance">Assurance level.</param>
/// <param name="MigratedFrom">Legacy rule ids (empty when none).</param>
/// <param name="HeliosFrom">Helios seed references <c>table:key</c> (empty when none).</param>
/// <param name="Gaps">Open gap ids (empty when none).</param>
/// <param name="Sources">Authorities for the values. May be empty only on migrated or Helios drafts.</param>
/// <param name="Parameters">Parameters, in file order (empty when the set has only reminder sets).</param>
/// <param name="ReminderSets">Reminder sets, in file order (empty when none).</param>
public sealed record ParametersDocument(
    string ParameterSetId,
    string? Description,
    ContentAssurance Assurance,
    IReadOnlyList<int> MigratedFrom,
    IReadOnlyList<string> HeliosFrom,
    IReadOnlyList<string> Gaps,
    IReadOnlyList<ContentSourceCitation> Sources,
    IReadOnlyList<ParametersDefinition> Parameters,
    IReadOnlyList<ParametersReminderSet> ReminderSets)
{
    /// <summary>The parameter with exactly this code (ordinal), or null.</summary>
    public ParametersDefinition? FindParameter(string? code) =>
        Parameters.FirstOrDefault(p => string.Equals(p.Code, code, StringComparison.Ordinal));

    /// <summary>The reminder set with exactly this code (ordinal), or null.</summary>
    public ParametersReminderSet? FindReminderSet(string? code) =>
        ReminderSets.FirstOrDefault(s => string.Equals(s.Code, code, StringComparison.Ordinal));
}
