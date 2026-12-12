using NodaTime;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Calendars;

/// <summary>Why a calendar is closed on a day.</summary>
public enum CalendarClosureKind
{
    /// <summary>A weekly non-working day of the calendar (<c>weekendDays</c>).</summary>
    Weekend = 0,

    /// <summary>A listed closed day (holiday, office closure), visible at the as-of instant.</summary>
    ClosedDay = 1,
}

/// <summary>
/// One calendar's reason for being closed on a day: which calendar (for a union, the member that is closed), which office, and the
/// cited entry. Structured data for the explanation renderer (task 112), not prose.
/// </summary>
/// <param name="CalendarId">The calendar that is closed (a union's member, or the union itself for its weekend days).</param>
/// <param name="Office">That calendar's ST.3 office code.</param>
/// <param name="Kind">Weekend or listed closed day.</param>
/// <param name="Label">The closed day's display label; null for a weekend.</param>
/// <param name="SourceRef">The closed day's source id in that calendar; null for a weekend.</param>
/// <param name="Provisional">True when the closed day is not yet published by the office.</param>
public sealed record CalendarClosure(string CalendarId, string Office, CalendarClosureKind Kind, string? Label, string? SourceRef, bool Provisional);

/// <summary>A day the roll stepped over, with every reason it is closed (at least one).</summary>
public sealed class ClosedDate
{
    /// <summary>Creates a closed date.</summary>
    public ClosedDate(LocalDate date, IReadOnlyList<CalendarClosure> closures)
    {
        ArgumentNullException.ThrowIfNull(closures);
        if (closures.Count == 0)
        {
            throw new ArgumentException("A closed date has at least one closure.", nameof(closures));
        }

        Date = date;
        Closures = closures;
    }

    /// <summary>The office-local date.</summary>
    public LocalDate Date { get; }

    /// <summary>Why it is closed: the calendar's weekend, listed closed days, or both (for a union, per member).</summary>
    public IReadOnlyList<CalendarClosure> Closures { get; }
}

/// <summary>
/// Why the rolled date is what it is (spec FR-02: "every computed date carries both the computed and the rolled date with the roll
/// reason"). Structured: the mode, the calendar with its version and office, the as-of instant of the lookup, and every closed day
/// the roll stepped over, in roll order. The explanation renderer turns it into text; nothing here is prose.
/// </summary>
public sealed class RollReason
{
    internal RollReason(
        RuleRollMode mode,
        string? calendarId,
        string? calendarVersion,
        string? office,
        string? timeZoneId,
        Instant? calendarKnownAt,
        IReadOnlyList<ClosedDate> skippedDays,
        LocalDate? outsideCoverageOn)
    {
        Mode = mode;
        CalendarId = calendarId;
        CalendarVersion = calendarVersion;
        Office = office;
        TimeZoneId = timeZoneId;
        CalendarKnownAt = calendarKnownAt;
        SkippedDays = skippedDays;
        OutsideCoverageOn = outsideCoverageOn;
    }

    /// <summary>The reason for a roll of mode <c>none</c>: the date does not roll, and no calendar is involved.</summary>
    public static RollReason NotRolled { get; } = new(RuleRollMode.None, null, null, null, null, null, [], null);

    /// <summary>Forward, none or backward.</summary>
    public RuleRollMode Mode { get; }

    /// <summary>The calendar rolled on; null for mode none.</summary>
    public string? CalendarId { get; }

    /// <summary>The calendar release label (design 6.4: the calendar release is stamped on outcomes); null for mode none.</summary>
    public string? CalendarVersion { get; }

    /// <summary>The calendar's ST.3 office code; null for mode none.</summary>
    public string? Office { get; }

    /// <summary>The calendar's IANA time zone id; null for mode none.</summary>
    public string? TimeZoneId { get; }

    /// <summary>The bitemporal as-of instant of the calendar lookup; null for mode none.</summary>
    public Instant? CalendarKnownAt { get; }

    /// <summary>The closed days stepped over, in roll order (ascending forward, descending backward); empty when the date did not move.</summary>
    public IReadOnlyList<ClosedDate> SkippedDays { get; }

    /// <summary>
    /// The first date the roll had to judge that lies outside the calendar's coverage (or a member's), or null. When set there is no
    /// rolled date: a roll that leaves the coverage is "cannot evaluate", never a guess (<c>calendar.schema.json</c> coverage).
    /// </summary>
    public LocalDate? OutsideCoverageOn { get; }

    /// <summary>True when the roll produced a date different from the computed one.</summary>
    public bool Moved => SkippedDays.Count > 0 && OutsideCoverageOn is null;
}

/// <summary>The result of rolling one date: the rolled date (null when the roll left the calendar's coverage) and the reason.</summary>
public sealed class RollResult
{
    internal RollResult(LocalDate? rolled, RollReason reason)
    {
        Rolled = rolled;
        Reason = reason;
    }

    /// <summary>The rolled date; null when <see cref="RollReason.OutsideCoverageOn"/> is set.</summary>
    public LocalDate? Rolled { get; }

    /// <summary>Why.</summary>
    public RollReason Reason { get; }
}
