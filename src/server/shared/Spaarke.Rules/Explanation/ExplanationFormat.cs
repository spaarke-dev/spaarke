using System.Globalization;
using System.Text;
using NodaTime;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Explanation;

/// <summary>
/// The one place the renderer turns a value into text: dates, periods, numbers, lists. Everything here is culture-free (the month and
/// day names are fixed English tables, numbers are formatted with the invariant culture), so the same input gives the same bytes under
/// any thread culture (FR-01, FR-03; the .editorconfig of this project makes an unnamed culture a build error).
/// </summary>
internal static class ExplanationFormat
{
    private static readonly string[] MonthNames = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    // Indexed by IsoDayOfWeek (1 = Monday ... 7 = Sunday); index 0 is unused.
    private static readonly string[] DayNames = ["", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

    /// <summary>The one date format: <c>12 Mar 2027</c> (day without padding, three-letter English month, four-digit year).</summary>
    internal static string Date(LocalDate date) =>
        Number(date.Day) + " " + MonthNames[date.Month - 1] + " " + date.Year.ToString("D4", CultureInfo.InvariantCulture);

    /// <summary><c>Monday 15 Mar 2027</c>.</summary>
    internal static string DateWithWeekday(LocalDate date) => DayNames[(int)date.DayOfWeek] + " " + Date(date);

    internal static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    internal static string Bool(bool value) => value ? "true" : "false";

    /// <summary>
    /// Free text from a model (a title, a quote, a roll reason) with every line break replaced by one space, so a stray break in
    /// legacy text cannot split a line of the explanation. Nothing else is changed: a quote stays verbatim.
    /// </summary>
    internal static string Text(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var text = new StringBuilder(value.Length);
        var inBreak = false;
        foreach (var character in value)
        {
            if (character is '\r' or '\n')
            {
                if (!inBreak)
                {
                    text.Append(' ');
                }

                inBreak = true;
                continue;
            }

            inBreak = false;
            text.Append(character);
        }

        return text.ToString();
    }

    /// <summary><c>"the quote"</c>, with the quote itself verbatim apart from line breaks.</summary>
    internal static string Quoted(string value) => "\"" + Text(value) + "\"";

    /// <summary>One, two or more items as <c>a</c>, <c>a and b</c>, <c>a, b and c</c>.</summary>
    internal static string AndList(IReadOnlyList<string> items) => items.Count switch
    {
        0 => string.Empty,
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
    };

    /// <summary>One, two or more items as <c>a</c>, <c>a or b</c>, <c>a, b or c</c>.</summary>
    internal static string OrList(IReadOnlyList<string> items) => items.Count switch
    {
        0 => string.Empty,
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " or " + items[^1],
    };

    internal static string Plural(long count, string singular, string plural) =>
        Number(count) + " " + (count == 1 ? singular : plural);

    /// <summary>
    /// An ISO-8601 period (<c>P3M</c>, <c>P1Y6M</c>, <c>P14D</c>) as English (<c>3 months</c>, <c>1 year and 6 months</c>,
    /// <c>14 days</c>). Text that is not a period is shown as it is: the explanation never hides what the rule says.
    /// </summary>
    internal static string Period(string? period)
    {
        if (string.IsNullOrWhiteSpace(period))
        {
            return "(no period stated)";
        }

        if (!DatePeriod.TryParse(period, out var parsed))
        {
            return Text(period);
        }

        var parts = new List<string>(4);
        if (parsed.Years > 0)
        {
            parts.Add(Plural(parsed.Years, "year", "years"));
        }

        if (parsed.Months > 0)
        {
            parts.Add(Plural(parsed.Months, "month", "months"));
        }

        if (parsed.Weeks > 0)
        {
            parts.Add(Plural(parsed.Weeks, "week", "weeks"));
        }

        if (parsed.Days > 0)
        {
            parts.Add(Plural(parsed.Days, "day", "days"));
        }

        return AndList(parts);
    }

    internal static string Period(ParametersPeriod period) => Period(period.Text);

    /// <summary>An office or document code list: the codes as written, in file order.</summary>
    internal static string Codes(IReadOnlyList<string> codes) => codes.Count == 0 ? "(none)" : string.Join(", ", codes);

    internal static string Gate(ContentGate gate) => gate switch
    {
        ContentGate.Auto => "Auto (applied without a person)",
        ContentGate.Confirm => "Confirm (a person confirms first)",
        ContentGate.Draft => "Draft (prepared as a draft)",
        ContentGate.Manual => "Manual (a person does it)",
        _ => throw new ExplanationException("The gate is not one of Auto, Confirm, Draft or Manual."),
    };

    internal static string CloseMode(ContentCloseMode mode, string? decisionFlow) => mode switch
    {
        ContentCloseMode.Quick => "quick (one-click close)",
        ContentCloseMode.Confirm => "confirm (close with a confirmation)",
        ContentCloseMode.Decision => "decision (a guided decision" + (string.IsNullOrEmpty(decisionFlow) ? string.Empty : ", flow " + decisionFlow) + ")",
        _ => throw new ExplanationException("The close mode is not one of quick, confirm or decision."),
    };

    internal static string TaskClass(ContentTaskClass taskClass) => taskClass switch
    {
        ContentTaskClass.Mandatory => "Mandatory",
        ContentTaskClass.Recommended => "Recommended",
        ContentTaskClass.Optional => "Optional",
        _ => throw new ExplanationException("The task class is not one of Mandatory, Recommended or Optional."),
    };

    internal static string Outcome(ContentCompletionOutcome outcome) => outcome switch
    {
        ContentCompletionOutcome.Completed => "Completed",
        ContentCompletionOutcome.Extended => "Extended",
        ContentCompletionOutcome.Waived => "Waived",
        ContentCompletionOutcome.Abandoned => "Abandoned",
        ContentCompletionOutcome.Missed => "Date passed", // owner decision 2026-12-14: no user text says "missed" (the enum stays)
        ContentCompletionOutcome.NotApplicable => "Not applicable",
        _ => throw new ExplanationException("The completion outcome is not one of the closed set."),
    };

    internal static string IpType(ContentIpType type) => type switch
    {
        ContentIpType.Patent => "PATENT",
        ContentIpType.UtilityModel => "UTILITY_MODEL",
        ContentIpType.Design => "DESIGN",
        ContentIpType.Trademark => "TRADEMARK",
        ContentIpType.Spc => "SPC",
        _ => throw new ExplanationException("The IP type is not one of the closed set."),
    };

    internal static string CitationPart(ContentCitationPart part) => part switch
    {
        ContentCitationPart.Trigger => "the trigger",
        ContentCitationPart.Offset => "the offset",
        ContentCitationPart.Extension => "an extension",
        ContentCitationPart.Exception => "an exception",
        ContentCitationPart.General => "the rule in general",
        _ => throw new ExplanationException("The citation part is not one of the closed set."),
    };
}
