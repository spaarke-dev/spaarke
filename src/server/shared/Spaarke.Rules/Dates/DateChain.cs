using System.Collections.Immutable;
using System.Globalization;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Dates;

/// <summary>
/// A date computation in progress: a flat, ordered list of date steps (spec FR-01; design 6.1) applied to a current date, each
/// recorded in the trace. Immutable: every step returns a new chain, so tiers can branch from one anchored chain.
/// </summary>
/// <remarks>
/// <para><b>Shape.</b> A chain starts with <see cref="Anchor"/>. Each later step transforms the current date. A step given a
/// <c>saveAs</c> name also saves its result; <see cref="EarliestOf"/>, <see cref="LatestOf"/>, <see cref="Cap"/> and
/// <see cref="Window"/> refer to saved names. A later <see cref="Anchor"/> starts a new tier from its own anchor; nothing is
/// chained from a running value except through the step that names it. The window open a <see cref="Window"/> step sets lasts only
/// until the next step: a later anchor or any other step clears it, so a result never pairs one tier's open with another's date.
/// The roll keeps it.</para>
/// <para><b>Missing facts.</b> An anchor whose facts are all missing makes the chain "cannot evaluate" (spec FR-03): later
/// anchors are still resolved (so every missing fact is named) and traced, every other step is skipped, and
/// <see cref="ToResult"/> returns <see cref="DateOutcome.CannotEvaluate"/> with the missing facts. A notification fiction whose
/// document date (or, for the excess kind, receipt date) is missing does the same.</para>
/// <para><b>Roll.</b> <see cref="Roll"/> is the last step: the current date at that point is the computed date, and the roll gives
/// the rolled date and its reason (FR-02). It adds a trace line only when it moves the date or leaves the calendar's coverage
/// (golden case-019, case-020, case-027). No step may follow it.</para>
/// </remarks>
public sealed class DateChain
{
    private readonly LocalDate? current;
    private readonly LocalDate? windowOpen;
    private readonly ImmutableSortedDictionary<string, LocalDate> saved;
    private readonly ImmutableList<string> missing;
    private readonly ImmutableList<DateTraceStep> trace;
    private readonly bool isRolled;
    private readonly LocalDate? rolled;
    private readonly RollReason? rollReason;

    private DateChain(
        LocalDate? current,
        LocalDate? windowOpen,
        ImmutableSortedDictionary<string, LocalDate> saved,
        ImmutableList<string> missing,
        ImmutableList<DateTraceStep> trace,
        bool isRolled = false,
        LocalDate? rolled = null,
        RollReason? rollReason = null)
    {
        this.current = current;
        this.windowOpen = windowOpen;
        this.saved = saved;
        this.missing = missing;
        this.trace = trace;
        this.isRolled = isRolled;
        this.rolled = rolled;
        this.rollReason = rollReason;
    }

    /// <summary>A chain with no step yet; the first step must be <see cref="Anchor"/>.</summary>
    public static DateChain Empty { get; } = new(
        null,
        null,
        ImmutableSortedDictionary.Create<string, LocalDate>(StringComparer.Ordinal),
        [],
        []);

    /// <summary>True when an anchor or fiction fact is missing; the chain then yields no date.</summary>
    public bool CannotEvaluate => !missing.IsEmpty;

    /// <summary>The current date (before the roll); null before the first anchor or when the chain cannot evaluate.</summary>
    public LocalDate? Current => CannotEvaluate ? null : current;

    /// <summary><c>anchor</c>: sets the current date to <paramref name="anchor"/>'s date, or marks the chain "cannot evaluate".</summary>
    public DateChain Anchor(Anchor anchor, string? saveAs = null)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        EnsureNotRolled();
        if (anchor.Date is not { } date)
        {
            var step = new DateTraceStep(DateTraceStep.AnchorOperator, string.Join("|", anchor.Requested), saveAs, null);
            return new DateChain(current, null, saved, NameMissing(anchor), trace.Add(step));
        }

        var anchored = new DateTraceStep(DateTraceStep.AnchorOperator, anchor.Source, saveAs, date);
        return new DateChain(date, null, Save(saved, saveAs, date), missing, trace.Add(anchored));
    }

    /// <summary><c>plus</c>: the current date + <paramref name="period"/> (<see cref="DateOperators.Plus"/>).</summary>
    public DateChain Plus(DatePeriod period, string? saveAs = null)
    {
        ArgumentNullException.ThrowIfNull(period);
        return Apply("plus", period.ToString(), saveAs, date => DateOperators.Plus(date, period));
    }

    /// <summary><c>minus</c>: the current date − <paramref name="period"/> (<see cref="DateOperators.Minus"/>).</summary>
    public DateChain Minus(DatePeriod period, string? saveAs = null)
    {
        ArgumentNullException.ThrowIfNull(period);
        return Apply("minus", period.ToString(), saveAs, date => DateOperators.Minus(date, period));
    }

    /// <summary><c>endOfMonth</c>: the last day of the current date's month.</summary>
    public DateChain EndOfMonth(string? saveAs = null) => Apply("endOfMonth", null, saveAs, DateOperators.EndOfMonth);

    /// <summary><c>anniversary</c>: the <paramref name="years"/>-th anniversary of the current date (<see cref="DateOperators.Anniversary"/>).</summary>
    public DateChain Anniversary(int years, LeapDayPolicy leapDay = LeapDayPolicy.February28, string? saveAs = null)
    {
        var argument = years.ToString(CultureInfo.InvariantCulture) + (leapDay == LeapDayPolicy.March1 ? " leapDay=mar1" : string.Empty);
        return Apply("anniversary", argument, saveAs, date => DateOperators.Anniversary(date, years, leapDay));
    }

    /// <summary><c>earliestOf</c>: the earliest of the saved dates <paramref name="references"/>.</summary>
    public DateChain EarliestOf(IReadOnlyList<string> references, string? saveAs = null) =>
        Apply("earliestOf", JoinNames(references), saveAs, _ => DateOperators.EarliestOf(references.Select(Saved)));

    /// <summary><c>latestOf</c>: the latest of the saved dates <paramref name="references"/>.</summary>
    public DateChain LatestOf(IReadOnlyList<string> references, string? saveAs = null) =>
        Apply("latestOf", JoinNames(references), saveAs, _ => DateOperators.LatestOf(references.Select(Saved)));

    /// <summary><c>cap</c>: the current date, but never later than the saved date <paramref name="maximum"/>.</summary>
    public DateChain Cap(string maximum, string? saveAs = null) =>
        Apply("cap", maximum, saveAs, date => DateOperators.Cap(date, Saved(maximum)));

    /// <summary>
    /// <c>window</c>: the window from the saved date <paramref name="open"/> to the saved date <paramref name="close"/>. The
    /// current date becomes the close; the result's <see cref="DateResult.WindowOpen"/> is the open.
    /// </summary>
    public DateChain Window(string open, string close, string? saveAs = null)
    {
        if (!IsComputing())
        {
            return Skip();
        }

        var window = DateOperators.Window(Saved(open), Saved(close));
        var step = new DateTraceStep("window", open + ".." + close, saveAs, window.Close);
        return new DateChain(window.Close, window.Open, Save(saved, saveAs, window.Close), missing, trace.Add(step));
    }

    /// <summary><c>graceAfter</c>: the end of a grace period of <paramref name="grace"/> after the current (due) date.</summary>
    public DateChain GraceAfter(DatePeriod grace, string? saveAs = null)
    {
        ArgumentNullException.ThrowIfNull(grace);
        return Apply("graceAfter", grace.ToString(), saveAs, date => DateOperators.GraceAfter(date, grace));
    }

    /// <summary><c>shiftDays</c>: the current date moved by <paramref name="days"/> (non-zero).</summary>
    public DateChain ShiftDays(int days, string? saveAs = null) =>
        Apply("shiftDays", days.ToString(CultureInfo.InvariantCulture), saveAs, date => DateOperators.ShiftDays(date, days));

    /// <summary>
    /// <c>notificationFiction</c>: applies fiction <paramref name="fictionCode"/> of <paramref name="calendar"/> (FR-02; the
    /// fiction is data in the calendar). The document date selects the entry by its effective window. Both kinds act on the current
    /// date, so the step's position in the chain decides what it extends:
    /// <list type="bullet">
    ///   <item><see cref="NotificationFictionKind.DocumentDatePlusDays"/> adds the entry's days (EPO ten-day rule; placed directly
    ///   after the anchor on the document date, the result is the deemed notification date).</item>
    ///   <item><see cref="NotificationFictionKind.DocumentDateWithExcessExtension"/> adds the days receipt came later than the
    ///   threshold, or 0 (EPO R.126(2) from 2023-11-01; placed after the period, it extends the end of the period, golden case-020).</item>
    /// </list>
    /// A missing document date, or a missing receipt date for the excess kind, makes the chain "cannot evaluate" naming the facts.
    /// </summary>
    /// <param name="calendar">The calendar that defines the fiction (the rule step's <c>calendar</c>).</param>
    /// <param name="fictionCode">The fiction code (<c>EPO.R126</c>).</param>
    /// <param name="documentDate">The document date fact.</param>
    /// <param name="receivedDate">The receipt date fact; required when the selected entry is the excess kind.</param>
    /// <exception cref="InvalidOperationException">The calendar has no entry of the code effective on the document date (a content defect).</exception>
    public DateChain NotificationFiction(OfficeCalendar calendar, string fictionCode, Anchor documentDate, Anchor? receivedDate)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentException.ThrowIfNullOrEmpty(fictionCode);
        ArgumentNullException.ThrowIfNull(documentDate);
        if (!IsComputing())
        {
            return Skip();
        }

        if (documentDate.Date is not { } document)
        {
            return MissingFiction(fictionCode, documentDate);
        }

        var fiction = calendar.FindNotificationFiction(fictionCode, document)
            ?? throw new InvalidOperationException(
                "Calendar '" + calendar.CalendarId + "' has no notification fiction '" + fictionCode + "' effective for a document dated "
                + NodaTime.Text.LocalDatePattern.Iso.Format(document) + ".");

        int added;
        LocalDate? received = null;
        int? daysAfter = null;
        if (fiction.Kind == NotificationFictionKind.DocumentDatePlusDays)
        {
            added = fiction.Days!.Value;
        }
        else
        {
            if (receivedDate is null)
            {
                throw new ArgumentNullException(nameof(receivedDate), "Fiction '" + fictionCode + "' extends by the receipt delay; pass the receipt date fact.");
            }

            if (receivedDate.Date is not { } receipt)
            {
                return MissingFiction(fictionCode, receivedDate);
            }

            received = receipt;
            daysAfter = Period.DaysBetween(document, receipt);
            added = Math.Max(0, daysAfter.Value - fiction.ThresholdDays!.Value);
        }

        var value = current!.Value.PlusDays(added);
        var detail = new NotificationFictionTrace(calendar.CalendarId, fiction, document, received, daysAfter, added);
        var step = new DateTraceStep(DateTraceStep.NotificationFictionOperator, fictionCode, null, value, detail, null);
        return new DateChain(value, null, saved, missing, trace.Add(step));
    }

    /// <summary>
    /// <c>roll</c>: the last step. The current date is the computed date; the roll gives the rolled date on
    /// <paramref name="calendar"/> as of its instant (<see cref="CalendarView.Roll"/>), or the computed date unchanged for
    /// <see cref="RuleRollMode.None"/>. A roll that leaves the calendar's coverage yields
    /// <see cref="DateOutcome.OutsideCalendarCoverage"/>.
    /// </summary>
    /// <param name="mode">Forward, none or backward.</param>
    /// <param name="calendar">The calendar, as of the lookup instant; null exactly when <paramref name="mode"/> is none (rule schema).</param>
    public DateChain Roll(RuleRollMode mode, CalendarView? calendar)
    {
        if (trace.IsEmpty)
        {
            throw new InvalidOperationException("A date computation starts with an anchor.");
        }

        EnsureNotRolled();
        if ((mode == RuleRollMode.None) != (calendar is null))
        {
            throw new ArgumentException("A roll of mode none names no calendar; a forward or backward roll names one.", nameof(calendar));
        }

        if (CannotEvaluate)
        {
            return new DateChain(current, windowOpen, saved, missing, trace, isRolled: true);
        }

        var result = calendar is null ? new RollResult(current, RollReason.NotRolled) : calendar.Roll(current!.Value, mode);
        var traced = trace;
        if (result.Reason.Moved || result.Reason.OutsideCoverageOn is not null)
        {
            traced = trace.Add(new DateTraceStep(DateTraceStep.RollOperator, RollModeName(mode), null, result.Rolled, null, result.Reason));
        }

        return new DateChain(current, windowOpen, saved, missing, traced, isRolled: true, result.Rolled, result.Reason);
    }

    /// <summary>The date saved under <paramref name="name"/>; throws when no step saved it.</summary>
    public LocalDate Saved(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return saved.TryGetValue(name, out var date)
            ? date
            : throw new ArgumentException("No earlier step saved a date as '" + name + "'.", nameof(name));
    }

    /// <summary>
    /// The computed date, the rolled date and the roll reason (once <see cref="Roll"/> ran) with the trace; or "cannot evaluate"
    /// with the missing facts; or "outside calendar coverage". Throws before the first anchor.
    /// </summary>
    public DateResult ToResult()
    {
        if (trace.IsEmpty)
        {
            throw new InvalidOperationException("A date computation starts with an anchor.");
        }

        if (CannotEvaluate)
        {
            return DateResult.CannotEvaluate(missing, trace);
        }

        return DateResult.ForDate(current!.Value, rolled, rollReason, windowOpen, trace);
    }

    /// <summary>The schema spelling of a roll mode, for the trace.</summary>
    private static string RollModeName(RuleRollMode mode) => mode switch
    {
        RuleRollMode.Forward => "forward",
        RuleRollMode.Backward => "backward",
        _ => "none",
    };

    /// <summary>True when the chain has an anchor date to work on; false after a missing fact. Throws before the first anchor or after the roll.</summary>
    private bool IsComputing()
    {
        if (trace.IsEmpty)
        {
            throw new InvalidOperationException("A date computation starts with an anchor.");
        }

        EnsureNotRolled();
        return !CannotEvaluate;
    }

    private void EnsureNotRolled()
    {
        if (isRolled)
        {
            throw new InvalidOperationException("The roll is the last step of a date computation; no step follows it.");
        }
    }

    private DateChain Apply(string operatorName, string? argument, string? saveAs, Func<LocalDate, LocalDate> operation)
    {
        if (!IsComputing())
        {
            return Skip();
        }

        var value = operation(current!.Value);
        var step = new DateTraceStep(operatorName, argument, saveAs, value);
        // A window open belongs to the window step that set it; any other step makes the current date something else.
        return new DateChain(value, null, Save(saved, saveAs, value), missing, trace.Add(step));
    }

    private DateChain MissingFiction(string fictionCode, Anchor fact)
    {
        var step = new DateTraceStep(DateTraceStep.NotificationFictionOperator, fictionCode + " " + string.Join("|", fact.Requested), null, null);
        return new DateChain(current, null, saved, NameMissing(fact), trace.Add(step));
    }

    private ImmutableList<string> NameMissing(Anchor fact) =>
        missing.AddRange(fact.Requested.Distinct(StringComparer.Ordinal).Where(name => !missing.Contains(name, StringComparer.Ordinal)));

    /// <summary>A step after a missing fact computes nothing and is not traced.</summary>
    private DateChain Skip() => this;

    private static ImmutableSortedDictionary<string, LocalDate> Save(ImmutableSortedDictionary<string, LocalDate> saved, string? name, LocalDate date) =>
        string.IsNullOrEmpty(name) ? saved : saved.SetItem(name, date);

    private static string JoinNames(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count == 0)
        {
            throw new ArgumentException("At least one saved name is needed.", nameof(names));
        }

        return string.Join(",", names);
    }
}
