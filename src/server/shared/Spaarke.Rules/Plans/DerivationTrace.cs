using System.Text;
using NodaTime;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Plans;

/// <summary>
/// The rule version that produced an intent: the three stamp values the executor writes on the row (design 7.3, FR-14).
/// <see cref="ContentHash"/> is the <c>sha256:</c> string of <c>Canonical/ContentHash</c>; this type never computes one.
/// </summary>
public sealed record PlanRuleReference
{
    /// <summary>The stable rule key (<c>US-PAT-OA-NONFINAL</c>).</summary>
    public required string RuleKey { get; init; }

    /// <summary>The rule version that applied on the governing date.</summary>
    public required int Version { get; init; }

    /// <summary>The content hash of that version (<c>sha256:</c> and 64 lowercase hex digits).</summary>
    public required string ContentHash { get; init; }

    /// <summary>
    /// The assurance tier of that version (<c>migrated-draft</c>, <c>helios-draft</c>, <c>authored-draft</c>): the warning an intent
    /// carries that the rule behind it is not counsel-verified (owner direction 2026-12-09, task 213). The evaluator always sets it;
    /// absent only in a plan written before task 213. It is not part of the intent id (<see cref="IntentId"/>), so adding it changes no id.
    /// </summary>
    public ContentAssurance? Assurance { get; init; }
}

/// <summary>
/// One step of the derivation, one line of the "show me where this came from" view (design 7.3, FR-09). It maps onto
/// <see cref="DateTraceStep"/> field for field, so the date library's trace goes into a plan without loss.
/// </summary>
public sealed record TraceStep
{
    /// <summary>The operator (<c>anchor</c>, <c>plus</c>, <c>endOfMonth</c>, <c>roll</c> ...).</summary>
    public required string Operator { get; init; }

    /// <summary>The operator's argument as text (a period, a fact or saved name); absent when it takes none.</summary>
    public string? Argument { get; init; }

    /// <summary>The name the value was saved under; absent when not saved.</summary>
    public string? SavedAs { get; init; }

    /// <summary>The value after the step; absent only for an anchor whose facts are missing.</summary>
    public LocalDate? Value { get; init; }

    /// <summary>
    /// The structured roll reason of a <c>roll</c> step (calendar, version, office, as-of instant, each closed day stepped over);
    /// absent for every other step (FR-02, FR-09; tasks 104 and 112).
    /// </summary>
    public PlanRollReason? Roll { get; init; }

    /// <summary>
    /// What a <c>notificationFiction</c> step applied (the fiction, the document and receipt dates, the days added); absent for every
    /// other step and for a fiction whose facts are missing (FR-09; tasks 104 and 107).
    /// </summary>
    public PlanNotificationFiction? Fiction { get; init; }

    /// <summary>
    /// The step of a date computation. Every field is carried over unchanged, including the structured roll reason
    /// (<see cref="Roll"/>) and the fiction applied (<see cref="Fiction"/>), so <see cref="Render"/> writes the same line as
    /// <see cref="DateTraceStep.Render"/>. The explanation renderer reads the calendar of a roll from <see cref="Roll"/> (task 112).
    /// </summary>
    public static TraceStep From(DateTraceStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return new TraceStep
        {
            Operator = step.Operator,
            Argument = step.Argument,
            SavedAs = step.SavedAs,
            Value = step.Value,
            Roll = step.Roll is { } reason ? PlanRollReason.From(reason) : null,
            Fiction = step.Fiction is { } fiction ? PlanNotificationFiction.From(fiction) : null,
        };
    }

    /// <summary>
    /// The step as one line of text, exactly as <see cref="DateTraceStep.Render"/> writes it (ISO dates, no culture): a fiction reads
    /// <c>10-day fiction -> deemed 2023-11-06</c>, a roll that left the calendar's coverage reads <c>roll forward -> outside calendar coverage</c>.
    /// </summary>
    public string Render() => new DateTraceStep(Operator, Argument, SavedAs, Value, Fiction?.ToDateTrace(), Roll?.ToDateReason()).Render();

    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Operator = ").Append(Operator)
            .Append(", Argument = ").Append(Argument)
            .Append(", SavedAs = ").Append(SavedAs)
            .Append(", Value = ").Append(RuleDateText.Iso(Value))
            .Append(", Roll = ").Append(Roll)
            .Append(", Fiction = ").Append(Fiction);
        return true;
    }
}

/// <summary>A fact the derivation read: its name and its value as text.</summary>
public sealed record TraceFact
{
    /// <summary>The fact name (<c>action.baseDate</c>, <c>asset.filingDate</c>).</summary>
    public required string Name { get; init; }

    /// <summary>
    /// The value as text (an ISO date, a code, a number). Absent when the fact was read and does not apply (for example no parent):
    /// a value tests can match, not a missing fact (FR-03). A missing fact is a <see cref="PlanDiagnostic"/>, never a trace fact.
    /// </summary>
    public string? Value { get; init; }
}

/// <summary>An authority the rule cites for the derivation, with the verbatim quote when the rule carries one (FR-09).</summary>
public sealed record TraceAuthority
{
    /// <summary>The authority document code (<c>35USC133</c>).</summary>
    public required string AuthorityCode { get; init; }

    /// <summary>The passage locator ("35 U.S.C. 133").</summary>
    public required string Locator { get; init; }

    /// <summary>The verbatim passage, when the rule carries one.</summary>
    public string? Quote { get; init; }
}

/// <summary>
/// Why an intent exists: the rule version, the date that selected it, the operator steps and the facts used (design 7.3, FR-03,
/// FR-09). Every intent carries one, so every created row can show where it came from.
/// </summary>
public sealed record DerivationTrace
{
    /// <summary>The rule version that produced the intent.</summary>
    public required PlanRuleReference Rule { get; init; }

    /// <summary>The effective date used: the governing date that selected <see cref="Rule"/> (design 7.1).</summary>
    public required LocalDate EffectiveDate { get; init; }

    /// <summary>The operator steps in the order they were applied. Empty for an intent that derives no date.</summary>
    public required IReadOnlyList<TraceStep> Steps { get; init; }

    /// <summary>The facts the derivation read, in the order they were read.</summary>
    public required IReadOnlyList<TraceFact> Facts { get; init; }

    /// <summary>The authorities cited, in the order the rule lists them. May be empty.</summary>
    public required IReadOnlyList<TraceAuthority> Authorities { get; init; }

    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Rule = ").Append(Rule)
            .Append(", EffectiveDate = ").Append(RuleDateText.Iso(EffectiveDate))
            .Append(", Steps = ").Append(Steps.Count)
            .Append(", Facts = ").Append(Facts.Count)
            .Append(", Authorities = ").Append(Authorities.Count);
        return true;
    }
}
