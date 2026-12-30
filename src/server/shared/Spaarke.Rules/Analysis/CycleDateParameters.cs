using System.Globalization;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

/// <summary>
/// The <c>cycle</c> members that move a cycle date, as invariant text, in one list: SA204 compares them between versions of one rule
/// key (<see cref="FirstDifference"/>) and the normal form gives each distinct set its own cycle-date dimension (<see cref="Key"/>), so
/// the two never disagree about which members count (R3b-13).
/// <para>The cycle date is the unrolled due date of the period a rule plans (<c>CycleGoverning</c>): the base, the term numbering and
/// offsets, the date that decides the first term, the stop, the grace (it selects the period with no renewal history), the end of month, the roll (it selects the period at
/// the edge of the as-of date), the terms accumulated at grant, the block size, the inherited paid terms and the granularity (a series
/// per item is not evaluated, so no date). Task members, the window opening and the regime range do not move it.</para>
/// </summary>
internal static class CycleDateParameters
{
    /// <summary>The members that move the cycle date, in schema order: the schema name and the value as invariant text.</summary>
    internal static IReadOnlyList<(string Member, string Text)> Members(ParametersCycleSchedule cycle) =>
    [
        ("granularity", cycle.Granularity.ToString()),
        ("base", cycle.Base.Kind + "|" + cycle.Base.Fact + "|" + cycle.Base.OrElse + "|" + Number(cycle.Base.ShiftDays)),
        ("firstTermNumber", Number(cycle.FirstTermNumber)),
        ("firstTermOnOrAfter", cycle.FirstTermOnOrAfter ?? string.Empty),
        ("firstPeriod", cycle.FirstPeriod.Text),
        ("period", cycle.Period?.Text ?? string.Empty),
        ("instalments", string.Join(",", cycle.Instalments.Select(i => Number(i.Term) + ":" + i.Offset.Text))),
        ("until", cycle.Until.Kind + "|" + Number(cycle.Until.Count) + "|" + cycle.Until.Fact + "|" + cycle.Until.Period?.Text),
        ("grace", cycle.Grace?.Period.Text ?? string.Empty),
        ("endOfMonth", cycle.EndOfMonth ? "true" : "false"),
        ("roll", cycle.Roll.Mode + "|" + cycle.Roll.Calendar),
        ("accumulatedAtGrant", cycle.AccumulatedAtGrant is { } accumulated ? Accumulated(accumulated) : string.Empty),
        ("termsPerBlock", Number(cycle.TermsPerBlock)),
        ("inheritPaidTermsFromParent", cycle.InheritPaidTermsFromParent ? "true" : "false"),
    ];

    /// <summary>
    /// A canonical text of the members: equal for two cycles exactly when <see cref="FirstDifference"/> finds none. The names it joins
    /// are schema names and the values invariant text, so it does not depend on the culture.
    /// </summary>
    internal static string Key(ParametersCycleSchedule cycle) => string.Join(";", Members(cycle).Select(m => m.Member + "=" + m.Text));

    /// <summary>The first member (schema name) that moves the cycle date and differs between two cycles, or null when none does.</summary>
    internal static string? FirstDifference(ParametersCycleSchedule a, ParametersCycleSchedule b)
    {
        var left = Members(a);
        var right = Members(b);
        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].Text, right[i].Text, StringComparison.Ordinal))
            {
                return left[i].Member;
            }
        }

        return null;
    }

    /// <summary>The payment after the grant. Its two optional members are in the text only when they move a date, so a stated <c>through: grant</c> is no difference.</summary>
    private static string Accumulated(ParametersCycleAccumulatedAtGrant accumulated) =>
        accumulated.Mode + "|" + accumulated.DueOffset.Text + "|" + Number(accumulated.TermCount)
        + (accumulated.Through == ParametersCycleAccumulatedThrough.DueDay ? "|dueDay" : string.Empty)
        + (accumulated.EndOfMonth ? "|endOfMonth" : string.Empty);

    private static string Number(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
}
