using NodaTime;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Calendars;

/// <summary>
/// A calendar as it was on record at one instant (bitemporal lookup, design 6.4, NFR-05): a closed day counts only when it was
/// recorded at or before <see cref="AsOf"/> and not withdrawn by then. A union is closed on any day a member is closed
/// (EPC R.134(1)). Get one from <see cref="CalendarSet.AsOf"/>.
/// </summary>
public sealed class CalendarView
{
    internal CalendarView(OfficeCalendar calendar, IReadOnlyList<OfficeCalendar> members, Instant asOf)
    {
        Calendar = calendar;
        Members = members;
        AsOf = asOf;
    }

    /// <summary>The calendar looked up (an office calendar or a union).</summary>
    public OfficeCalendar Calendar { get; }

    /// <summary>A union's member calendars, in the union's order; empty for an office calendar.</summary>
    public IReadOnlyList<OfficeCalendar> Members { get; }

    /// <summary>The bitemporal as-of instant: closed days recorded later are invisible.</summary>
    public Instant AsOf { get; }

    /// <summary>True when the calendar, and for a union every member, is maintained for <paramref name="date"/>.</summary>
    public bool IsCovered(LocalDate date) => Calendar.Coverage.Contains(date) && Members.All(member => member.Coverage.Contains(date));

    /// <summary>True when the office (for a union, any member office) is closed on <paramref name="date"/> as of <see cref="AsOf"/>.</summary>
    public bool IsClosed(LocalDate date) => ClosuresOn(date).Count > 0;

    /// <summary>
    /// Every reason the calendar is closed on <paramref name="date"/> as of <see cref="AsOf"/>; empty when it is open. For a union:
    /// the union's own weekend first, then, per member in order, the member's weekend (when the union's weekend does not already
    /// cover the day) and the member's listed closed day.
    /// </summary>
    public IReadOnlyList<CalendarClosure> ClosuresOn(LocalDate date)
    {
        var closures = new List<CalendarClosure>();
        var weekend = Calendar.IsWeekend(date);
        if (weekend)
        {
            closures.Add(new CalendarClosure(Calendar.CalendarId, Calendar.Office, CalendarClosureKind.Weekend, null, null, false));
        }

        if (Calendar.Kind == CalendarKind.Office)
        {
            AddClosedDay(closures, Calendar, date);
            return closures;
        }

        foreach (var member in Members)
        {
            if (!weekend && member.IsWeekend(date))
            {
                closures.Add(new CalendarClosure(member.CalendarId, member.Office, CalendarClosureKind.Weekend, null, null, false));
            }

            AddClosedDay(closures, member, date);
        }

        return closures;
    }

    /// <summary>
    /// Rolls <paramref name="date"/> onto the nearest open day: <c>forward</c> to the next, <c>backward</c> to the previous, <c>none</c>
    /// not at all (the date is returned unchanged). The date itself counts: an open date does not move. Every date the roll judges
    /// must be inside the coverage; the first one outside stops the roll with no rolled date (never a guess).
    /// </summary>
    public RollResult Roll(LocalDate date, RuleRollMode mode)
    {
        if (mode == RuleRollMode.None)
        {
            return new RollResult(date, RollReason.NotRolled);
        }

        if (mode is not (RuleRollMode.Forward or RuleRollMode.Backward))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), "The roll modes are forward, none and backward.");
        }

        var step = mode == RuleRollMode.Forward ? 1 : -1;
        var skipped = new List<ClosedDate>();
        var current = date;

        // Terminates: the coverage is a finite range and every iteration moves one day towards its edge.
        while (true)
        {
            if (!IsCovered(current))
            {
                return new RollResult(null, Reason(mode, skipped, current));
            }

            var closures = ClosuresOn(current);
            if (closures.Count == 0)
            {
                return new RollResult(current, Reason(mode, skipped, null));
            }

            skipped.Add(new ClosedDate(current, closures));
            current = current.PlusDays(step);
        }
    }

    private RollReason Reason(RuleRollMode mode, IReadOnlyList<ClosedDate> skipped, LocalDate? outsideCoverageOn) =>
        new(mode, Calendar.CalendarId, Calendar.CalendarVersion, Calendar.Office, Calendar.TimeZone.Id, AsOf, skipped, outsideCoverageOn);

    private void AddClosedDay(List<CalendarClosure> closures, OfficeCalendar calendar, LocalDate date)
    {
        if (calendar.ClosedDayKnownAt(date, AsOf) is { } day)
        {
            closures.Add(new CalendarClosure(calendar.CalendarId, calendar.Office, CalendarClosureKind.ClosedDay, day.Label, day.SourceRef, day.Provisional));
        }
    }
}
