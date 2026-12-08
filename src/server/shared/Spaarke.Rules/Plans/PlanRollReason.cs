using System.Text;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Plans;

/// <summary>
/// Why a rolled date is what it is, as the plan carries it (spec FR-02, FR-09): the structured <see cref="RollReason"/> of the date
/// library (task 104) in a form the plan JSON can hold. Nothing here is prose; the explanation renderer turns it into the clause after
/// "because" (<c>RuleExplainer.ExplainRollReason</c>, task 112), and the evaluator stores that clause in
/// <see cref="CreateTaskIntent.RollReason"/>.
/// </summary>
public sealed record PlanRollReason
{
    /// <summary>Forward, none or backward.</summary>
    public required RuleRollMode Mode { get; init; }

    /// <summary>The calendar rolled on; absent for mode none.</summary>
    public string? CalendarId { get; init; }

    /// <summary>The calendar release label (stamped on outcomes, design 6.4); absent for mode none.</summary>
    public string? CalendarVersion { get; init; }

    /// <summary>The calendar's ST.3 office code; absent for mode none.</summary>
    public string? Office { get; init; }

    /// <summary>The bitemporal as-of instant of the calendar lookup, ISO-8601 UTC (<c>2026-12-08T00:00:00Z</c>); absent for mode none.</summary>
    public string? CalendarKnownAt { get; init; }

    /// <summary>The closed days stepped over, in roll order; empty when the date did not move.</summary>
    public required IReadOnlyList<PlanClosedDate> SkippedDays { get; init; }

    /// <summary>The first date outside the calendar's coverage the roll had to judge; absent unless the roll left the coverage.</summary>
    public LocalDate? OutsideCoverageOn { get; init; }

    /// <summary>The plan form of a date-library roll reason, unchanged.</summary>
    public static PlanRollReason From(RollReason reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return new PlanRollReason
        {
            Mode = reason.Mode,
            CalendarId = reason.CalendarId,
            CalendarVersion = reason.CalendarVersion,
            Office = reason.Office,
            CalendarKnownAt = reason.CalendarKnownAt is { } knownAt ? InstantPattern.ExtendedIso.Format(knownAt) : null,
            SkippedDays = reason.SkippedDays.Select(PlanClosedDate.From).ToArray(),
            OutsideCoverageOn = reason.OutsideCoverageOn,
        };
    }

    /// <summary>
    /// Back to the date library's form, for <see cref="TraceStep.Render"/>. The line reads only whether the roll left the coverage, so
    /// the skipped days and the as-of instant are not rebuilt.
    /// </summary>
    internal RollReason ToDateReason() =>
        new(Mode, CalendarId, CalendarVersion, Office, null, null, Array.Empty<ClosedDate>(), OutsideCoverageOn);

    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Mode = ").Append(Mode)
            .Append(", CalendarId = ").Append(CalendarId)
            .Append(", CalendarVersion = ").Append(CalendarVersion)
            .Append(", Office = ").Append(Office)
            .Append(", CalendarKnownAt = ").Append(CalendarKnownAt)
            .Append(", SkippedDays = ").Append(SkippedDays.Count)
            .Append(", OutsideCoverageOn = ").Append(RuleDateText.Iso(OutsideCoverageOn));
        return true;
    }
}

/// <summary>A day the roll stepped over, with every reason it is closed (at least one).</summary>
public sealed record PlanClosedDate
{
    /// <summary>The office-local date.</summary>
    public required LocalDate Date { get; init; }

    /// <summary>Why it is closed: the weekend, listed closed days, or both (for a union, per member).</summary>
    public required IReadOnlyList<PlanCalendarClosure> Closures { get; init; }

    /// <summary>The plan form of a date-library closed date.</summary>
    public static PlanClosedDate From(ClosedDate day)
    {
        ArgumentNullException.ThrowIfNull(day);
        return new PlanClosedDate { Date = day.Date, Closures = day.Closures.Select(PlanCalendarClosure.From).ToArray() };
    }

    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Date = ").Append(RuleDateText.Iso(Date)).Append(", Closures = ").Append(Closures.Count);
        return true;
    }
}

/// <summary>One calendar's reason for being closed on a day (<see cref="CalendarClosure"/>).</summary>
public sealed record PlanCalendarClosure
{
    /// <summary>The calendar that is closed (a union's member, or the calendar itself).</summary>
    public required string CalendarId { get; init; }

    /// <summary>That calendar's ST.3 office code.</summary>
    public required string Office { get; init; }

    /// <summary>Weekend or listed closed day.</summary>
    public required CalendarClosureKind Kind { get; init; }

    /// <summary>The closed day's display label; absent for a weekend.</summary>
    public string? Label { get; init; }

    /// <summary>The closed day's source id in that calendar; absent for a weekend.</summary>
    public string? SourceRef { get; init; }

    /// <summary>True when the closed day is not yet published by the office.</summary>
    public required bool Provisional { get; init; }

    /// <summary>The plan form of a date-library closure.</summary>
    public static PlanCalendarClosure From(CalendarClosure closure)
    {
        ArgumentNullException.ThrowIfNull(closure);
        return new PlanCalendarClosure
        {
            CalendarId = closure.CalendarId,
            Office = closure.Office,
            Kind = closure.Kind,
            Label = closure.Label,
            SourceRef = closure.SourceRef,
            Provisional = closure.Provisional,
        };
    }
}

/// <summary>
/// What a <c>notificationFiction</c> step applied, as the plan carries it: the date library's <see cref="Dates.NotificationFictionTrace"/>
/// (task 104) in a form the plan JSON can hold, so the trace line and the explanation keep the fiction's detail (FR-09).
/// </summary>
public sealed record PlanNotificationFiction
{
    /// <summary>The calendar that defines the fiction.</summary>
    public required string CalendarId { get; init; }

    /// <summary>The fiction code (<c>EPO.R126</c>).</summary>
    public required string Code { get; init; }

    /// <summary>The kind of the entry the document date selected.</summary>
    public required NotificationFictionKind Kind { get; init; }

    /// <summary>The entry's fixed days (plus-days kind); absent otherwise.</summary>
    public int? Days { get; init; }

    /// <summary>The entry's threshold (excess kind); absent otherwise.</summary>
    public int? ThresholdDays { get; init; }

    /// <summary>The source id of the entry in its calendar.</summary>
    public required string SourceRef { get; init; }

    /// <summary>The document date that selected the entry.</summary>
    public required LocalDate DocumentDate { get; init; }

    /// <summary>The receipt date (excess kind); absent otherwise.</summary>
    public LocalDate? ReceivedDate { get; init; }

    /// <summary>Days from the document date to receipt (excess kind); absent otherwise.</summary>
    public int? DaysAfterDocument { get; init; }

    /// <summary>The days the step added: the fixed days, or the excess over the threshold (0 when none).</summary>
    public required int AddedDays { get; init; }

    /// <summary>The plan form of a date-library fiction trace, unchanged.</summary>
    public static PlanNotificationFiction From(Dates.NotificationFictionTrace fiction)
    {
        ArgumentNullException.ThrowIfNull(fiction);
        return new PlanNotificationFiction
        {
            CalendarId = fiction.CalendarId,
            Code = fiction.Code,
            Kind = fiction.Kind,
            Days = fiction.Days,
            ThresholdDays = fiction.ThresholdDays,
            SourceRef = fiction.SourceRef,
            DocumentDate = fiction.DocumentDate,
            ReceivedDate = fiction.ReceivedDate,
            DaysAfterDocument = fiction.DaysAfterDocument,
            AddedDays = fiction.AddedDays,
        };
    }

    /// <summary>Back to the date library's form, so a plan trace line renders exactly as the date library renders it.</summary>
    internal Dates.NotificationFictionTrace ToDateTrace() =>
        new(CalendarId, new NotificationFiction(Code, Kind, Days, ThresholdDays, DocumentDate, null, SourceRef), DocumentDate, ReceivedDate, DaysAfterDocument, AddedDays);

    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("CalendarId = ").Append(CalendarId)
            .Append(", Code = ").Append(Code)
            .Append(", Kind = ").Append(Kind)
            .Append(", DocumentDate = ").Append(RuleDateText.Iso(DocumentDate))
            .Append(", ReceivedDate = ").Append(RuleDateText.Iso(ReceivedDate))
            .Append(", AddedDays = ").Append(AddedDays.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return true;
    }
}
