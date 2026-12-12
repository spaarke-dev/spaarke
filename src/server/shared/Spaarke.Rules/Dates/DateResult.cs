using System.Globalization;
using System.Text;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Calendars;

namespace Spaarke.Rules.Dates;

/// <summary>Whether a date computation produced a date.</summary>
public enum DateOutcome
{
    /// <summary>A computed date.</summary>
    Date = 0,

    /// <summary>An anchor fact is missing: no date, and <see cref="DateResult.MissingAttributes"/> names the facts (spec FR-03).</summary>
    CannotEvaluate = 1,

    /// <summary>
    /// The roll had to judge a day outside the calendar's coverage: the computed date is known, there is no rolled date, and
    /// <see cref="DateResult.RollReason"/> names the day (<see cref="RollReason.OutsideCoverageOn"/>). Never a guess.
    /// </summary>
    OutsideCalendarCoverage = 2,
}

/// <summary>
/// One step of a date derivation, for the trace every date carries (spec FR-02, FR-03). Rendered as
/// <c>anchor 2018-09-05</c>, <c>anniversary 8 -> 2026-09-05</c>, <c>endOfMonth -> due 2026-09-30</c> (golden case-027).
/// </summary>
public sealed class DateTraceStep
{
    /// <summary>The anchor operator's name.</summary>
    public const string AnchorOperator = "anchor";

    /// <summary>The roll operator's name.</summary>
    public const string RollOperator = "roll";

    /// <summary>The notification-fiction operator's name.</summary>
    public const string NotificationFictionOperator = "notificationFiction";

    /// <summary>Creates a trace step.</summary>
    public DateTraceStep(string operatorName, string? argument, string? savedAs, LocalDate? value)
        : this(operatorName, argument, savedAs, value, null, null)
    {
    }

    internal DateTraceStep(string operatorName, string? argument, string? savedAs, LocalDate? value, NotificationFictionTrace? fiction, RollReason? roll)
    {
        ArgumentException.ThrowIfNullOrEmpty(operatorName);
        Operator = operatorName;
        Argument = argument;
        SavedAs = savedAs;
        Value = value;
        Fiction = fiction;
        Roll = roll;
    }

    /// <summary>The operator (<c>anchor</c>, <c>plus</c>, <c>endOfMonth</c> ...).</summary>
    public string Operator { get; }

    /// <summary>The operator's argument as text (a period, a year count, a fact or saved name); null when it takes none.</summary>
    public string? Argument { get; }

    /// <summary>The name the value was saved under; null when not saved.</summary>
    public string? SavedAs { get; }

    /// <summary>
    /// The value after the step; null for an anchor or a notification fiction whose facts are missing, and for a roll that left
    /// the calendar's coverage.
    /// </summary>
    public LocalDate? Value { get; }

    /// <summary>What a <c>notificationFiction</c> step applied; null for every other step and for a fiction whose facts are missing.</summary>
    public NotificationFictionTrace? Fiction { get; }

    /// <summary>The roll reason of a <c>roll</c> step; null for every other step.</summary>
    public RollReason? Roll { get; }

    /// <summary>
    /// The step as one line of text, culture-independent (dates in ISO <c>uuuu-MM-dd</c>). An anchor reads
    /// <c>anchor [name] date</c> (or <c>anchor facts missing</c>); a notification fiction reads like the golden corpus
    /// (<c>10-day fiction -> deemed 2023-11-06</c>, <c>received 9 days after the date: excess 2 days -> 2027-06-12</c>); every other
    /// step reads <c>op [argument] -> [name] date</c> (<c>roll forward -> 2027-06-14</c>).
    /// </summary>
    public string Render()
    {
        if (Fiction is { } fiction && Value is { } deemed)
        {
            return RenderFiction(fiction, deemed);
        }

        var text = new StringBuilder(Operator);
        if (Operator == AnchorOperator)
        {
            AppendWord(text, SavedAs);
            if (Value is { } anchorDate)
            {
                AppendWord(text, LocalDatePattern.Iso.Format(anchorDate));
            }
            else
            {
                AppendWord(text, Argument);
                AppendWord(text, "missing");
            }

            return text.ToString();
        }

        AppendWord(text, Argument);
        text.Append(" ->");
        AppendWord(text, SavedAs);
        var missing = Roll?.OutsideCoverageOn is not null ? "outside calendar coverage" : "missing";
        AppendWord(text, Value is { } value ? LocalDatePattern.Iso.Format(value) : missing);
        return text.ToString();
    }

    /// <inheritdoc cref="Render"/>
    public override string ToString() => Render();

    private static string RenderFiction(NotificationFictionTrace fiction, LocalDate deemed)
    {
        var date = LocalDatePattern.Iso.Format(deemed);
        if (fiction.Kind == NotificationFictionKind.DocumentDatePlusDays)
        {
            return Number(fiction.AddedDays) + "-day fiction -> deemed " + date;
        }

        return "received " + Days(fiction.DaysAfterDocument ?? 0) + " after the date: excess " + Days(fiction.AddedDays) + " -> " + date;
    }

    private static string Days(int count) => Number(count) + (count == 1 ? " day" : " days");

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static void AppendWord(StringBuilder text, string? word)
    {
        if (!string.IsNullOrEmpty(word))
        {
            text.Append(' ').Append(word);
        }
    }
}

/// <summary>
/// The result of a date computation: the <b>computed</b> date, the <b>rolled</b> date with its roll reason, and the step trace
/// (spec FR-02: "every computed date carries both the computed and the rolled date with the roll reason").
/// </summary>
/// <remarks>
/// <see cref="Computed"/> is the value just before the roll, <see cref="Rolled"/> the value after it (forward, none or backward,
/// SV-01; <see cref="DateChain.Roll"/>). A rolled date may be earlier than the computed one (backward roll), so the pair has no
/// ordering invariant. A computation whose chain applied no roll step has <see cref="Rolled"/> and <see cref="RollReason"/> null:
/// every rule formula has exactly one roll (rule schema), so that happens only for a bare date computation. A next cycle runs from
/// <see cref="Computed"/>, the unrolled date (FR-04, golden case-044), never from <see cref="Rolled"/>.
/// </remarks>
public sealed class DateResult
{
    private DateResult(
        DateOutcome outcome,
        LocalDate? computed,
        LocalDate? rolled,
        RollReason? rollReason,
        LocalDate? windowOpen,
        IReadOnlyList<string> missingAttributes,
        IReadOnlyList<DateTraceStep> trace)
    {
        if (trace.Count == 0)
        {
            throw new ArgumentException("Every date result carries a non-empty trace.", nameof(trace));
        }

        Outcome = outcome;
        Computed = computed;
        Rolled = rolled;
        RollReason = rollReason;
        WindowOpen = windowOpen;
        MissingAttributes = missingAttributes;
        Trace = trace;
    }

    /// <summary><see cref="DateOutcome.Date"/>, or <see cref="DateOutcome.CannotEvaluate"/> when an anchor fact is missing.</summary>
    public DateOutcome Outcome { get; }

    /// <summary>The computed (unrolled) date; null when the outcome is <see cref="DateOutcome.CannotEvaluate"/>.</summary>
    public LocalDate? Computed { get; }

    /// <summary>
    /// The rolled date (equal to <see cref="Computed"/> for roll none or an open day); null when no roll step was applied, when the
    /// outcome is <see cref="DateOutcome.CannotEvaluate"/>, or when it is <see cref="DateOutcome.OutsideCalendarCoverage"/>.
    /// </summary>
    public LocalDate? Rolled { get; }

    /// <summary>
    /// Why the rolled date differs, or not, from the computed one: mode, calendar, version, as-of instant and every closed day
    /// stepped over (structured, <see cref="Calendars.RollReason"/>). Null when no roll step was applied.
    /// </summary>
    public RollReason? RollReason { get; }

    /// <summary>The first day of the window when the computation used <c>window</c>; the computed date is its close.</summary>
    public LocalDate? WindowOpen { get; }

    /// <summary>The missing anchor facts, in the order they were asked for; empty when the outcome is a date.</summary>
    public IReadOnlyList<string> MissingAttributes { get; }

    /// <summary>The derivation, one step per operator applied; never empty.</summary>
    public IReadOnlyList<DateTraceStep> Trace { get; }

    /// <summary>The trace as text lines (<see cref="DateTraceStep.Render"/>).</summary>
    public IReadOnlyList<string> RenderTrace() => Trace.Select(step => step.Render()).ToArray();

    internal static DateResult ForDate(LocalDate computed, LocalDate? rolled, RollReason? rollReason, LocalDate? windowOpen, IReadOnlyList<DateTraceStep> trace) =>
        rollReason?.OutsideCoverageOn is not null
            ? new(DateOutcome.OutsideCalendarCoverage, computed, null, rollReason, windowOpen, [], trace)
            : new(DateOutcome.Date, computed, rolled, rollReason, windowOpen, [], trace);

    internal static DateResult CannotEvaluate(IReadOnlyList<string> missingAttributes, IReadOnlyList<DateTraceStep> trace) =>
        new(DateOutcome.CannotEvaluate, null, null, null, null, missingAttributes, trace);
}
