using System.Globalization;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Explanation;

/// <summary>
/// The derivation trace of a created intent as English (design 7.3, FR-09): one line per operator step, the facts the derivation read,
/// and the authorities it cites. The trace is rendered as it is given. A date in a line is the date the step carries, never one worked
/// out again here (task 106: <c>TraceStep.Render()</c> is the date library's own line, and the date library is the only place a
/// date is computed).
/// </summary>
/// <remarks>
/// The argument of each operator is the text the date library writes (<c>DateChain</c>): <c>P3M</c> for plus, minus and graceAfter,
/// the years (and <c>leapDay=mar1</c>) for anniversary, a comma list for earliestOf and latestOf, <c>open..close</c> for window, a
/// saved name for cap, the fact name for anchor (<c>a|b</c> when facts are missing), the number of days for shiftDays. The roll
/// (task 104) writes <c>mode calendar</c>, for example <c>forward USPTO 2027.1</c>; any other argument is shown as written.
/// </remarks>
internal static class TraceText
{
    /// <summary>One step as a sentence: what it did, then the date it gave.</summary>
    internal static string Step(TraceStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        var saved = string.IsNullOrEmpty(step.SavedAs) ? string.Empty : " (saved as " + step.SavedAs + ")";
        var argument = step.Argument;

        switch (step.Operator)
        {
            case "anchor":
                return step.Value is { } start
                    ? "Start from " + (string.IsNullOrEmpty(argument) ? "the anchor" : argument) + ": " + ExplanationFormat.Date(start) + saved
                    : "Cannot start: no date for " + ExplanationFormat.OrList(SplitFacts(argument)) + saved;

            case "plus":
                return "Add " + ExplanationFormat.Period(argument) + ": " + Result(step) + saved;

            case "minus":
                return "Subtract " + ExplanationFormat.Period(argument) + ": " + Result(step) + saved;

            case "graceAfter":
                return "Add a grace period of " + ExplanationFormat.Period(argument) + ": " + Result(step) + saved;

            case "shiftDays":
                return ShiftDays(argument) + ": " + Result(step) + saved;

            case "endOfMonth":
                return "Move to the last day of the month: " + Result(step) + saved;

            case "anniversary":
                return Anniversary(argument) + ": " + Result(step) + saved;

            case "earliestOf":
                return "Take the earliest of the saved dates " + ExplanationFormat.AndList(SplitList(argument, ',')) + ": " + Result(step) + saved;

            case "latestOf":
                return "Take the latest of the saved dates " + ExplanationFormat.AndList(SplitList(argument, ',')) + ": " + Result(step) + saved;

            case "cap":
                return "Cap at the saved date " + (string.IsNullOrEmpty(argument) ? "(no bound stated)" : argument) + ": " + Result(step) + saved;

            case "window":
                return Window(argument) + ": " + Result(step) + saved;

            case "roll":
                return Roll(argument, step.Roll) + ": " + (step.Value is { } rolled ? ExplanationFormat.DateWithWeekday(rolled) : step.Roll?.OutsideCoverageOn is not null ? "no date (outside calendar coverage)" : "no date") + saved;

            case "notificationFiction":
                return "Apply the notification fiction " + (string.IsNullOrEmpty(argument) ? "(none named)" : argument) + Fiction(step.Fiction) + ": " + Result(step) + saved;

            default:
                // An operator this renderer has no sentence for: the date library's own line, unchanged. It is never dropped.
                return step.Render();
        }
    }

    /// <summary>The numbered derivation lines of a trace (empty when the trace has no step).</summary>
    internal static IReadOnlyList<string> Steps(DerivationTrace trace)
    {
        var lines = new ExplanationLines();
        lines.AddNumbered(trace.Steps.Select(Step).ToList());
        return lines.ToList();
    }

    /// <summary>
    /// The block every explanation of a derivation carries: the rule stamp, the tier, the steps, the facts and the authorities. A fact named by
    /// <paramref name="notShown"/> keeps its name without its value, and a derivation that starts from one is not written: each of its dates follows
    /// from that value.
    /// </summary>
    internal static IReadOnlyList<string> Block(DerivationTrace trace, ContentAssurance? assurance, string? release, IReadOnlySet<string>? notShown = null)
    {
        ArgumentNullException.ThrowIfNull(trace);

        // The tier first: a trace with no readable tier is refused before any line of it is written. A caller that passes none gets
        // the tier the plan itself carries on the rule reference (task 213); a plan written before that carries none and is refused.
        var tier = AssuranceText.Require(assurance ?? trace.Rule.Assurance, "rule " + trace.Rule.RuleKey + " version " + ExplanationFormat.Number(trace.Rule.Version));

        var lines = new ExplanationLines();
        lines.Add("Rule: " + trace.Rule.RuleKey + " version " + ExplanationFormat.Number(trace.Rule.Version));
        lines.Add("Release: " + RuleText.Release(release));
        lines.Add("Content hash: " + trace.Rule.ContentHash);
        lines.Add("Assurance: " + tier);
        lines.Add("Effective date used: " + ExplanationFormat.Date(trace.EffectiveDate));

        if (notShown is not null && trace.Steps.Any(step => step.Operator == DateTraceStep.AnchorOperator && SplitFacts(step.Argument).Any(notShown.Contains)))
        {
            lines.Add("Derivation: " + RuleExplainer.ValueNotShown);
        }
        else if (trace.Steps.Count > 0)
        {
            lines.Add("Derivation:");
            lines.AddAll(Steps(trace), 1);
        }
        else
        {
            lines.Add("Derivation: no date is worked out for this outcome");
        }

        if (trace.Facts.Count > 0)
        {
            lines.Add("Facts read:");
            foreach (var fact in trace.Facts)
            {
                lines.Add("- " + fact.Name + " = " + (notShown?.Contains(fact.Name) == true ? RuleExplainer.ValueNotShown
                    : fact.Value is null ? "(does not apply)" : ExplanationFormat.Text(fact.Value)), 1);
            }
        }

        lines.Add("Sources: " + RuleText.SourceSummary(trace.Authorities.Count));
        for (var i = 0; i < trace.Authorities.Count; i++)
        {
            var authority = trace.Authorities[i];
            lines.Add(ExplanationFormat.Number(i + 1) + ". " + ExplanationFormat.Text(authority.Locator + " (" + authority.AuthorityCode + ")"), 1);
            if (!string.IsNullOrEmpty(authority.Quote))
            {
                lines.Add("Quote: " + ExplanationFormat.Quoted(authority.Quote), 2);
            }
        }

        return lines.ToList();
    }

    private static string Result(TraceStep step) => step.Value is { } value ? ExplanationFormat.Date(value) : "no date";

    // What the fiction applied, from the data the step carries (task 104): nothing when the step carries none.
    private static string Fiction(PlanNotificationFiction? fiction)
    {
        if (fiction is null)
        {
            return string.Empty;
        }

        var where = " of the " + ExplanationFormat.Text(fiction.CalendarId) + " calendar (" + ExplanationFormat.Text(fiction.SourceRef) + ")";
        if (fiction.Kind == NotificationFictionKind.DocumentDatePlusDays)
        {
            return where + ", the document dated " + ExplanationFormat.Date(fiction.DocumentDate) + " is deemed notified "
                + Days(fiction.AddedDays) + " later";
        }

        return where + ", the document dated " + ExplanationFormat.Date(fiction.DocumentDate) + " was received "
            + (fiction.ReceivedDate is { } received ? ExplanationFormat.Date(received) : "(no date)") + ", "
            + Days(fiction.DaysAfterDocument ?? 0) + " after its date; " + Days(fiction.AddedDays) + " beyond the "
            + Days(fiction.ThresholdDays ?? 0) + " allowed are added to the period";
    }

    private static string Days(int count) => ExplanationFormat.Number(count) + (count == 1 ? " day" : " days");

    private static IReadOnlyList<string> SplitFacts(string? argument) => SplitList(argument, '|');

    private static IReadOnlyList<string> SplitList(string? argument, char separator) =>
        string.IsNullOrEmpty(argument) ? ["(none named)"] : argument.Split(separator);

    private static string ShiftDays(string? argument)
    {
        if (!long.TryParse(argument, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var days))
        {
            return "Move the date by " + (string.IsNullOrEmpty(argument) ? "(no days stated)" : ExplanationFormat.Text(argument)) + " days";
        }

        return days < 0
            ? "Move the date " + ExplanationFormat.Plural(-days, "day", "days") + " earlier"
            : "Move the date " + ExplanationFormat.Plural(days, "day", "days") + " later";
    }

    private static string Anniversary(string? argument)
    {
        if (string.IsNullOrEmpty(argument))
        {
            return "Take the anniversary";
        }

        var parts = argument.Split(' ');
        var years = long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? ExplanationFormat.Number(count) + "-year"
            : ExplanationFormat.Text(parts[0]);
        var leap = parts.Contains("leapDay=mar1", StringComparer.Ordinal) ? " (a 29 February falls on 1 Mar)" : string.Empty;
        return "Take the " + years + " anniversary of the date so far" + leap;
    }

    private static string Window(string? argument)
    {
        var parts = string.IsNullOrEmpty(argument) ? Array.Empty<string>() : argument.Split("..", StringSplitOptions.None);
        return parts.Length == 2
            ? "Take the window from the saved date " + parts[0] + " to the saved date " + parts[1] + "; it closes"
            : "Take the window " + (string.IsNullOrEmpty(argument) ? "(no bounds stated)" : ExplanationFormat.Text(argument)) + "; it closes";
    }

    // The date library writes the mode (task 104) and carries the calendar in the structured reason; an argument written as
    // "mode calendar" is read the same way. A first word that is not a mode means the argument is shown as written.
    private static string Roll(string? argument, PlanRollReason? reason)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            return "Roll";
        }

        var space = argument.IndexOf(' ', StringComparison.Ordinal);
        var mode = space < 0 ? argument : argument[..space];
        var calendar = space < 0 ? string.Empty : argument[(space + 1)..];
        if (calendar.Length == 0 && reason is { CalendarId: { } calendarId })
        {
            calendar = calendarId + (reason.CalendarVersion is { } version ? " " + version : string.Empty);
        }
        var onto = calendar.Length == 0 ? string.Empty : " of the " + ExplanationFormat.Text(calendar) + " calendar";
        return mode switch
        {
            "forward" => "Roll forward to the next open day" + onto,
            "backward" => "Roll back to the previous open day" + onto,
            "none" => "No roll" + (calendar.Length == 0 ? string.Empty : " (" + ExplanationFormat.Text(calendar) + ")"),
            _ => "Roll (" + ExplanationFormat.Text(argument) + ")",
        };
    }
}
