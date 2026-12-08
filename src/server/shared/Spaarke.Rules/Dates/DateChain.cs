using System.Collections.Immutable;
using System.Globalization;
using NodaTime;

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
/// until the next step: a later anchor or any other step clears it, so a result never pairs one tier's open with another's date.</para>
/// <para><b>Missing anchors.</b> An anchor whose facts are all missing makes the chain "cannot evaluate" (spec FR-03): later
/// anchors are still resolved (so every missing fact is named) and traced, every other step is skipped, and
/// <see cref="ToResult"/> returns <see cref="DateOutcome.CannotEvaluate"/> with the missing facts.</para>
/// <para><b>Not here.</b> <c>roll</c> and <c>notificationFiction</c> need calendars (task 104); <see cref="ToResult"/> returns
/// the computed date, the value before the roll.</para>
/// </remarks>
public sealed class DateChain
{
    private readonly LocalDate? current;
    private readonly LocalDate? windowOpen;
    private readonly ImmutableSortedDictionary<string, LocalDate> saved;
    private readonly ImmutableList<string> missing;
    private readonly ImmutableList<DateTraceStep> trace;

    private DateChain(
        LocalDate? current,
        LocalDate? windowOpen,
        ImmutableSortedDictionary<string, LocalDate> saved,
        ImmutableList<string> missing,
        ImmutableList<DateTraceStep> trace)
    {
        this.current = current;
        this.windowOpen = windowOpen;
        this.saved = saved;
        this.missing = missing;
        this.trace = trace;
    }

    /// <summary>A chain with no step yet; the first step must be <see cref="Anchor"/>.</summary>
    public static DateChain Empty { get; } = new(
        null,
        null,
        ImmutableSortedDictionary.Create<string, LocalDate>(StringComparer.Ordinal),
        [],
        []);

    /// <summary>True when an anchor fact is missing; the chain then yields no date.</summary>
    public bool CannotEvaluate => !missing.IsEmpty;

    /// <summary>The current date; null before the first anchor or when the chain cannot evaluate.</summary>
    public LocalDate? Current => CannotEvaluate ? null : current;

    /// <summary><c>anchor</c>: sets the current date to <paramref name="anchor"/>'s date, or marks the chain "cannot evaluate".</summary>
    public DateChain Anchor(Anchor anchor, string? saveAs = null)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        if (anchor.Date is not { } date)
        {
            var named = missing.AddRange(anchor.Requested.Distinct(StringComparer.Ordinal).Where(fact => !missing.Contains(fact, StringComparer.Ordinal)));
            var step = new DateTraceStep(DateTraceStep.AnchorOperator, string.Join("|", anchor.Requested), saveAs, null);
            return new DateChain(current, null, saved, named, trace.Add(step));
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

    /// <summary>The date saved under <paramref name="name"/>; throws when no step saved it.</summary>
    public LocalDate Saved(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return saved.TryGetValue(name, out var date)
            ? date
            : throw new ArgumentException("No earlier step saved a date as '" + name + "'.", nameof(name));
    }

    /// <summary>The computed date with its trace, or "cannot evaluate" with the missing facts. Throws before the first anchor.</summary>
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

        return DateResult.ForDate(current!.Value, windowOpen, trace);
    }

    /// <summary>True when the chain has an anchor date to work on; false after a missing anchor. Throws before the first anchor.</summary>
    private bool IsComputing()
    {
        if (trace.IsEmpty)
        {
            throw new InvalidOperationException("A date computation starts with an anchor.");
        }

        return !CannotEvaluate;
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

    /// <summary>A step after a missing anchor computes nothing and is not traced.</summary>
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
