using System.Globalization;
using NodaTime;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

// SA102: can the rule's match tests all be true at once? The tests are a conjunction of unary tests over one fact each, so the
// tests on different facts are independent and each fact's tests can be decided on their own, exactly (no sampling): a fact is
// either null or holds one value, and the tests accept or reject each of those states.
public static partial class StructuralChecks
{
    private static void CheckUnsatisfiableTests(RunContext context, RuleView rule)
    {
        var tests = rule.Rule.Match.Tests;
        var order = new List<string>();
        var byFact = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < tests.Count; i++)
        {
            if (!byFact.TryGetValue(tests[i].Attr, out var indexes))
            {
                indexes = [];
                byFact.Add(tests[i].Attr, indexes);
                order.Add(tests[i].Attr);
            }

            indexes.Add(i);
        }

        foreach (var fact in order)
        {
            var indexes = byFact[fact];
            var group = indexes.Select(i => tests[i]).ToList();
            if (!CanBeNull(group) && !CanHaveValue(group))
            {
                context.Add(
                    rule,
                    UnsatisfiableTests,
                    Item("/match/tests", indexes[0]),
                    "no value of '" + fact + "' passes all " + (group.Count == 1 ? "of its test" : group.Count.ToString(CultureInfo.InvariantCulture) + " tests on it") + ", so the rule can never match",
                    fact);
            }
        }
    }

    /// <summary>True when a null fact passes every test. A null never passes in, bool or range; it passes notIn only when the test says so, and isNull when it asks for null.</summary>
    private static bool CanBeNull(IReadOnlyList<RuleTest> tests) =>
        tests.All(t => t switch
        {
            NotInTest notIn => notIn.MatchesNull,
            IsNullTest isNull => isNull.Value,
            _ => false,
        });

    /// <summary>True when some non-null value passes every test.</summary>
    private static bool CanHaveValue(IReadOnlyList<RuleTest> tests)
    {
        if (tests.Any(t => t is IsNullTest { Value: true }))
        {
            return false;
        }

        // A finite candidate set exists when an in or bool test lists the values.
        HashSet<string>? candidates = null;
        foreach (var test in tests)
        {
            IEnumerable<string>? listed = test switch
            {
                InTest inTest => inTest.Values.Select(ValueToken),
                BoolTest boolTest => [boolTest.Value ? "b:true" : "b:false"],
                _ => null,
            };
            if (listed is null)
            {
                continue;
            }

            if (candidates is null)
            {
                candidates = new HashSet<string>(listed, StringComparer.Ordinal);
            }
            else
            {
                candidates.IntersectWith(listed);
            }
        }

        var forbidden = new HashSet<string>(tests.OfType<NotInTest>().SelectMany(t => t.Values).Select(ValueToken), StringComparer.Ordinal);
        var ranges = tests.OfType<RangeTest>().ToList();
        if (candidates is not null)
        {
            candidates.ExceptWith(forbidden);
            candidates.RemoveWhere(token => !ranges.All(range => RangeAdmits(range, token)));
            return candidates.Count > 0;
        }

        return RangesLeaveAValue(ranges, forbidden);
    }

    private static string ValueToken(RuleTestValue value) =>
        value.Text is { } text ? "s:" + text : "i:" + value.Integer!.Value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A listed value passes a range only when it is an integer inside it: codes, booleans and dates-as-codes are not in a range.</summary>
    private static bool RangeAdmits(RangeTest range, string token)
    {
        if (!token.StartsWith("i:", StringComparison.Ordinal))
        {
            return false;
        }

        var value = long.Parse(token.AsSpan(2), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        return BoundAdmits(range.Min, range.MinInclusive ?? true, value, isMin: true) && BoundAdmits(range.Max, range.MaxInclusive ?? true, value, isMin: false);
    }

    private static bool BoundAdmits(RuleBound? bound, bool inclusive, long value, bool isMin)
    {
        if (bound is not { } present)
        {
            return true;
        }

        if (present.Integer is not { } limit)
        {
            // A date bound: an integer is not in it.
            return false;
        }

        var difference = value.CompareTo(limit);
        var side = isMin ? difference : -difference;
        return side > 0 || (side == 0 && inclusive);
    }

    /// <summary>
    /// With no listed values, any value of the right kind may pass, so only the ranges can leave none: a mixed date and integer range,
    /// bounds that cross, or a small integer interval that the excluded values cover. Integers and days are discrete, so an
    /// exclusive bound is moved to the next whole value first.
    /// </summary>
    private static bool RangesLeaveAValue(IReadOnlyList<RangeTest> ranges, HashSet<string> forbidden)
    {
        var hasInteger = ranges.Any(r => r.Min?.Integer is not null || r.Max?.Integer is not null);
        var hasDate = ranges.Any(r => r.Min?.Date is not null || r.Max?.Date is not null);
        if (hasInteger && hasDate)
        {
            return false;
        }

        return hasDate ? DateRangesLeaveAValue(ranges) : !hasInteger || IntegerRangesLeaveAValue(ranges, forbidden);
    }

    private static bool IntegerRangesLeaveAValue(IReadOnlyList<RangeTest> ranges, HashSet<string> forbidden)
    {
        long? low = null;
        long? high = null;
        foreach (var range in ranges)
        {
            if (range.Min?.Integer is { } min)
            {
                var inclusive = range.MinInclusive ?? true;
                if (!inclusive && min == long.MaxValue)
                {
                    return false;
                }

                var moved = inclusive ? min : min + 1;
                low = low is null ? moved : Math.Max(low.Value, moved);
            }

            if (range.Max?.Integer is { } max)
            {
                var inclusive = range.MaxInclusive ?? true;
                if (!inclusive && max == long.MinValue)
                {
                    return false;
                }

                var moved = inclusive ? max : max - 1;
                high = high is null ? moved : Math.Min(high.Value, moved);
            }
        }

        if (low is not { } lo || high is not { } hi)
        {
            return true;
        }

        if (lo > hi)
        {
            return false;
        }

        var size = (Int128)hi - lo + 1;
        var covered = forbidden
            .Where(token => token.StartsWith("i:", StringComparison.Ordinal))
            .Select(token => long.Parse(token.AsSpan(2), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture))
            .Count(value => value >= lo && value <= hi);
        return size > covered;
    }

    private static bool DateRangesLeaveAValue(IReadOnlyList<RangeTest> ranges)
    {
        LocalDate? low = null;
        LocalDate? high = null;
        foreach (var range in ranges)
        {
            if (range.Min?.Date is { } min)
            {
                var inclusive = range.MinInclusive ?? true;
                if (!inclusive && min == LocalDate.MaxIsoValue)
                {
                    return false;
                }

                var moved = inclusive ? min : min.PlusDays(1);
                low = low is null || moved > low.Value ? moved : low;
            }

            if (range.Max?.Date is { } max)
            {
                var inclusive = range.MaxInclusive ?? true;
                if (!inclusive && max == LocalDate.MinIsoValue)
                {
                    return false;
                }

                var moved = inclusive ? max : max.PlusDays(-1);
                high = high is null || moved < high.Value ? moved : high;
            }
        }

        return low is not { } lo || high is not { } hi || lo <= hi;
    }
}
