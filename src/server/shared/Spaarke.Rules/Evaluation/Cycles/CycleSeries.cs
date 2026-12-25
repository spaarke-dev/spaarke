using System.Globalization;
using System.Text;
using NodaTime;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Evaluation.Cycles;

/// <summary>
/// A payable period of a cycle: one term, a block of terms payable together (Helios parameter 12) or the terms that fell due before
/// grant and are payable together after it (parameter 11). Its due date is the computed (unrolled) date; rolls are applied later.
/// </summary>
/// <remarks>A class, not a record: a record's PrintMembers would format the date with the thread culture (RulesPurityTests).</remarks>
internal sealed class CyclePeriod
{
    internal CyclePeriod(
        int firstTerm,
        int lastTerm,
        LocalDate due,
        bool accumulated,
        IReadOnlyList<DateTraceStep> trace,
        LocalDate anchor,
        IReadOnlyList<DateTraceStep> anchorTrace,
        int offsetMonths,
        int offsetDays)
    {
        FirstTerm = firstTerm;
        LastTerm = lastTerm;
        Due = due;
        Accumulated = accumulated;
        Trace = trace;
        Anchor = anchor;
        AnchorTrace = anchorTrace;
        OffsetMonths = offsetMonths;
        OffsetDays = offsetDays;
    }

    /// <summary>The number of the first term the period pays.</summary>
    internal int FirstTerm { get; }

    /// <summary>The number of the last term the period pays (equal to <see cref="FirstTerm"/> for one term).</summary>
    internal int LastTerm { get; }

    /// <summary>
    /// The computed (unrolled) due date: the instruction deadline counts back from it. By default the grace end and the window opening
    /// do not count from it but from <see cref="Anchor"/> with their own offset in one step, so a clamped due date (31 December + 7 years
    /// 6 months = 30 June) never moves them (D-206-1); a cycle with <c>graceAndWindowFrom: due</c> counts them from it (R4c-3).
    /// </summary>
    internal LocalDate Due { get; }

    /// <summary>True for the terms accumulated at grant (parameter 11).</summary>
    internal bool Accumulated { get; }

    /// <summary>How <see cref="Due"/> was derived: the anchor, the offset from the base and the end-of-month move.</summary>
    internal IReadOnlyList<DateTraceStep> Trace { get; }

    /// <summary>The date the due offset counts from: the base date (after any shift), or the grant date for the accumulated period.</summary>
    internal LocalDate Anchor { get; }

    /// <summary>How <see cref="Anchor"/> was read (anchor and shift steps).</summary>
    internal IReadOnlyList<DateTraceStep> AnchorTrace { get; }

    /// <summary>The months of the due offset from <see cref="Anchor"/> (before any end-of-month move).</summary>
    internal int OffsetMonths { get; }

    /// <summary>The days of the due offset from <see cref="Anchor"/>.</summary>
    internal int OffsetDays { get; }

    internal bool Contains(int term) => FirstTerm <= term && term <= LastTerm;
}

/// <summary>
/// The full projected series of a CycleSchedule (design 8.8, FR-04): every payable period from the base date to the stop, computed
/// read-only. Only the period the planner selects is materialised.
/// </summary>
/// <remarks>
/// <para><b>No month-end drift (FR-04).</b> Term <c>k</c> (0-based) is due at base + <c>firstPeriod</c> + k × <c>period</c>, applied
/// from the base in one step with <see cref="DateOperators.Plus"/>. Where no short month clamps a date this is the previous term's
/// unrolled due date plus <c>period</c>, the FR-04 wording; where one does (31 August + 6 months = 28 February), chaining from the
/// clamped date would drift every later term to the 28th, the Helios defect this avoids. A rolled date never feeds a later term.</para>
/// <para><b>Instalments</b> (parameter 4, legacy G10): the first term is <c>firstTermNumber</c> at <c>firstPeriod</c>; the table lists
/// the later terms, each with its offset from the base. A row that repeats the first term with the same offset is that term.</para>
/// </remarks>
internal static class CycleSeries
{
    /// <summary>The most terms a series may have before it is a content defect (the schema's count and table caps are 100).</summary>
    internal const int MaxTerms = 200;

    /// <summary>The series as payable periods, in term order, or the content defect that stops it.</summary>
    /// <param name="cycle">The cycle parameters.</param>
    /// <param name="baseDate">The base date (parameter 1), after any day shift.</param>
    /// <param name="baseTrace">How the base date was read (anchor and shift steps).</param>
    /// <param name="until">The stop date for an <c>assetDate</c> stop; null for a count.</param>
    /// <param name="grant">The grant date, when terms accumulate at grant (parameter 11).</param>
    /// <param name="defect">Why the series cannot be computed; null when it can.</param>
    internal static IReadOnlyList<CyclePeriod> Build(
        ParametersCycleSchedule cycle,
        LocalDate baseDate,
        IReadOnlyList<DateTraceStep> baseTrace,
        LocalDate? until,
        LocalDate? grant,
        out string? defect)
    {
        defect = null;
        var terms = Terms(cycle, baseDate, until, out defect);
        if (defect is not null)
        {
            return [];
        }

        var periods = new List<CyclePeriod>();
        var next = 0;
        if (cycle.AccumulatedAtGrant is { } accumulated && grant is { } grantDate)
        {
            // Working reading of mode toGrantDate (owner question Q-109-3): every term due on or before the grant date is payable
            // together at grant + dueOffset. The other three Helios modes are refused by the planner.
            var before = terms.TakeWhile(term => term.Due <= grantDate).ToList();
            if (before.Count > 0)
            {
                var offset = Period(accumulated.DueOffset.Text, out defect);
                if (defect is not null)
                {
                    return [];
                }

                var due = DateOperators.Plus(grantDate, offset!);
                var grantTrace = new DateTraceStep(DateTraceStep.AnchorOperator, "asset.dates.grant", null, grantDate);
                periods.Add(new CyclePeriod(
                    before[0].Number,
                    before[^1].Number,
                    due,
                    accumulated: true,
                    [grantTrace, new DateTraceStep("plus", offset!.ToString(), null, due)],
                    grantDate,
                    [grantTrace],
                    offset.TotalMonths,
                    offset.TotalDays));
                next = before.Count;
            }
        }

        var perBlock = cycle.TermsPerBlock ?? 1;
        for (var i = next; i < terms.Count; i += perBlock)
        {
            var first = terms[i];
            var last = terms[Math.Min(i + perBlock, terms.Count) - 1];
            periods.Add(new CyclePeriod(first.Number, last.Number, first.Due, accumulated: false, [.. baseTrace, .. first.Trace], baseDate, baseTrace, first.Months, first.Days));
        }

        return periods;
    }

    private static List<Term> Terms(ParametersCycleSchedule cycle, LocalDate baseDate, LocalDate? until, out string? defect)
    {
        defect = null;
        var firstPeriod = Period(cycle.FirstPeriod.Text, out defect);
        if (defect is not null)
        {
            return [];
        }

        // (term number, months from the base, days from the base) of each term, before the stop.
        var offsets = new List<(int Number, int Months, int Days)>();
        if (cycle.Period is { } recurrence)
        {
            var period = Period(recurrence.Text, out defect);
            if (defect is not null)
            {
                return [];
            }

            for (var k = 0; k <= MaxTerms; k++)
            {
                offsets.Add((cycle.FirstTermNumber + k, checked(firstPeriod!.TotalMonths + (k * period!.TotalMonths)), checked(firstPeriod.TotalDays + (k * period.TotalDays))));
            }
        }
        else
        {
            offsets.Add((cycle.FirstTermNumber, firstPeriod!.TotalMonths, firstPeriod.TotalDays));
            foreach (var row in cycle.Instalments)
            {
                var offset = Period(row.Offset.Text, out defect);
                if (defect is not null)
                {
                    return [];
                }

                if (row.Term == cycle.FirstTermNumber && offset!.Equals(firstPeriod))
                {
                    continue; // the table repeats the first term
                }

                if (row.Term <= offsets[^1].Number)
                {
                    defect = "The instalment table's term numbers must increase after the first term (" + Number(cycle.FirstTermNumber) + "); term "
                        + Number(row.Term) + " does not.";
                    return [];
                }

                offsets.Add((row.Term, offset!.TotalMonths, offset.TotalDays));
            }
        }

        var terms = new List<Term>();
        foreach (var (number, months, days) in offsets)
        {
            if (cycle.Until.Kind == ParametersCycleUntilKind.Count && terms.Count >= (cycle.Until.Count ?? 0))
            {
                break;
            }

            var text = Text(months, days);
            var due = DateOperators.Plus(baseDate, DatePeriod.Parse(text));
            var trace = new List<DateTraceStep> { new("plus", text, null, due) };
            if (cycle.EndOfMonth)
            {
                due = DateOperators.EndOfMonth(due);
                trace.Add(new DateTraceStep("endOfMonth", null, null, due));
            }

            if (cycle.Until.Kind == ParametersCycleUntilKind.AssetDate && due > until!.Value)
            {
                break;
            }

            if (terms.Count > 0 && due <= terms[^1].Due)
            {
                defect = "The cycle's term " + Number(number) + " is not due after the term before it; the series does not advance.";
                return [];
            }

            if (terms.Count == MaxTerms)
            {
                defect = "The series does not stop within " + Number(MaxTerms) + " terms.";
                return [];
            }

            terms.Add(new Term(number, due, trace, months, days));
        }

        return terms;
    }

    private static DatePeriod? Period(string text, out string? defect)
    {
        defect = DatePeriod.TryParse(text, out var period) ? null : "The cycle period '" + text + "' cannot be read.";
        return period;
    }

    /// <summary>The period text of an offset from the base, years and months folded (90 months is <c>P7Y6M</c>); both parts non-negative.</summary>
    internal static string Text(int months, int days)
    {
        var text = new StringBuilder("P");
        if (months / 12 != 0)
        {
            text.Append((months / 12).ToString(CultureInfo.InvariantCulture)).Append('Y');
        }

        if (months % 12 != 0)
        {
            text.Append((months % 12).ToString(CultureInfo.InvariantCulture)).Append('M');
        }

        if (days != 0)
        {
            text.Append(days.ToString(CultureInfo.InvariantCulture)).Append('D');
        }

        return text.ToString();
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private sealed class Term(int number, LocalDate due, IReadOnlyList<DateTraceStep> trace, int months, int days)
    {
        internal int Number { get; } = number;

        internal LocalDate Due { get; } = due;

        internal IReadOnlyList<DateTraceStep> Trace { get; } = trace;

        internal int Months { get; } = months;

        internal int Days { get; } = days;
    }
}
