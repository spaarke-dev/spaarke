using Spaarke.Rules.Calendars;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Explanation;

/// <summary>
/// The structured roll reason (task 104, carried in the plan as <see cref="PlanRollReason"/>) as the clause after "because" in the
/// due-date sentence (<c>IntentText.DueLine</c>): for example <c>the USPTO 2027.1 calendar (office US, as known at
/// 2026-12-08T00:00:00Z) is closed on Saturday 27 Feb 2027 (weekend) and Sunday 28 Feb 2027 (weekend)</c>. Built from the data only:
/// no calendar, office or holiday is hard-coded, and the days and labels are the ones the roll recorded (FR-09).
/// </summary>
internal static class RollReasonText
{
    internal static string Clause(PlanRollReason reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        if (reason.Mode == RuleRollMode.None)
        {
            return "the rule does not roll this date";
        }

        var calendar = Calendar(reason);
        if (reason.OutsideCoverageOn is { } outside)
        {
            return calendar + " does not cover " + ExplanationFormat.DateWithWeekday(outside) + ", so there is no rolled date";
        }

        if (reason.SkippedDays.Count == 0)
        {
            return "the date is an open day on " + calendar;
        }

        var days = reason.SkippedDays.Select(day => Day(day, reason.CalendarId)).ToList();
        return calendar + " is closed on " + ExplanationFormat.AndList(days);
    }

    private static string Calendar(PlanRollReason reason)
    {
        var name = ExplanationFormat.Text(reason.CalendarId ?? "(unnamed)")
            + (reason.CalendarVersion is { } version ? " " + ExplanationFormat.Text(version) : string.Empty);
        var details = new List<string>();
        if (reason.Office is { } office)
        {
            details.Add("office " + ExplanationFormat.Text(office));
        }

        if (reason.CalendarKnownAt is { } knownAt)
        {
            details.Add("as known at " + ExplanationFormat.Text(knownAt));
        }

        return "the " + name + " calendar" + (details.Count == 0 ? string.Empty : " (" + string.Join(", ", details) + ")");
    }

    private static string Day(PlanClosedDate day, string? rolledOn) =>
        ExplanationFormat.DateWithWeekday(day.Date) + " (" + string.Join("; ", day.Closures.Select(closure => Closure(closure, rolledOn))) + ")";

    private static string Closure(PlanCalendarClosure closure, string? rolledOn)
    {
        var what = closure.Kind == CalendarClosureKind.Weekend
            ? "weekend"
            : ExplanationFormat.Text(closure.Label ?? closure.SourceRef ?? "closed day");

        // A union's member is named; the calendar rolled on is already named in the clause.
        var where = string.Equals(closure.CalendarId, rolledOn, StringComparison.Ordinal) ? string.Empty : " at " + ExplanationFormat.Text(closure.CalendarId);
        return what + where + (closure.Provisional ? ", provisional" : string.Empty);
    }
}
