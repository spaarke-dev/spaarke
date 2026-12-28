using Spaarke.Rules.Model;

namespace Spaarke.Rules.Explanation;

/// <summary>
/// One template per kind of unary test of a rule's match, and the trigger (design 6.1 part 1). A rule matches on codes and facts, never
/// on labels (design 6.7), so the explanation names the code or the fact path exactly as the rule does.
/// </summary>
internal static class MatchText
{
    /// <summary>The trigger as a clause: <c>the Action X is recorded</c>; for a list, <c>the Action X or the Action Y is recorded</c>.</summary>
    internal static string Trigger(RuleTrigger trigger) => trigger switch
    {
        ActionTypeTrigger action => Actions(action.Codes) + " is recorded",
        UnrecognizedTrigger unknown => "a trigger this build does not know (" + ExplanationFormat.Text(unknown.UnknownDiagnostic) + ")",
        _ => throw new ExplanationException("There is no template for the trigger type " + trigger.GetType().Name + "."),
    };

    private static string Actions(IReadOnlyList<string> codes)
    {
        var last = "the Action " + codes[^1];
        return codes.Count == 1 ? last : string.Join(", ", codes.Take(codes.Count - 1).Select(code => "the Action " + code)) + " or " + last;
    }

    /// <summary>One test as a clause: <c>asset.ipType is one of PATENT</c>.</summary>
    internal static string Test(RuleTest test)
    {
        ArgumentNullException.ThrowIfNull(test);
        return test switch
        {
            InTest inTest => test.Attr + " is one of " + Values(inTest.Values),
            NotInTest notIn => test.Attr + " is none of " + Values(notIn.Values)
                + (notIn.MatchesNull ? " (a missing value matches)" : " (a missing value does not match)"),
            BoolTest boolean => test.Attr + " is " + ExplanationFormat.Bool(boolean.Value),
            IsNullTest isNull => test.Attr + (isNull.Value ? " has no value" : " has a value"),
            RangeTest range => test.Attr + " " + Range(range),
            _ => throw new ExplanationException("There is no template for the test type " + test.GetType().Name + "."),
        };
    }

    private static string Values(IReadOnlyList<RuleTestValue> values) =>
        string.Join(", ", values.Select(value => value.Text ?? (value.Integer is { } integer ? ExplanationFormat.Number(integer) : "(no value)")));

    private static string Range(RangeTest range)
    {
        var parts = new List<string>(2);
        if (range.Min is { } min)
        {
            parts.Add(Bound(min, range.MinInclusive, lower: true));
        }

        if (range.Max is { } max)
        {
            parts.Add(Bound(max, range.MaxInclusive, lower: false));
        }

        return parts.Count == 0 ? "has no bound stated" : "is " + string.Join(" and ", parts);
    }

    private static string Bound(RuleBound bound, bool? inclusive, bool lower)
    {
        var isDate = bound.Date is not null;
        var value = bound.Date is { } date ? ExplanationFormat.Date(date) : ExplanationFormat.Number(bound.Integer ?? 0);
        if (inclusive is null)
        {
            return (lower ? "from " : "up to ") + value + " (inclusivity not stated)";
        }

        var word = (lower, inclusive.Value, isDate) switch
        {
            (true, true, true) => "on or after ",
            (true, false, true) => "after ",
            (false, true, true) => "on or before ",
            (false, false, true) => "before ",
            (true, true, false) => "at least ",
            (true, false, false) => "more than ",
            (false, true, false) => "at most ",
            (false, false, false) => "less than ",
        };
        return word + value;
    }
}
