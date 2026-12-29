using System.Globalization;
using Sprk.Onboarding.Job.Mapping.Transforms;

namespace Sprk.Onboarding.Job.Registry.QualityRules;

/// <summary>
/// <c>range(column, lowest, highest)</c>: the value is not below the lowest and not above the highest. Both are numbers, or both are dates
/// (<c>2026-01-31</c>). An empty text in the place of a bound is no bound, and the highest may be left out. A blank value passes.
/// </summary>
/// <remarks>
/// <para>A date is judged by the day the source shows, whatever its time and offset, so the whole last day is in the range.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="RequiredRule"/>. Extension: it asks for a value and judges
/// none. Cost of doing nothing: a value that fits its column and cannot be right goes unseen.</para>
/// </remarks>
internal sealed class RangeRule : IQualityRule
{
    public string Name => "range";

    public IReadOnlyList<string> CheckArguments(TableDescriptor table, IReadOnlyList<string> arguments)
    {
        if (arguments.Count is < 2 or > 3)
        {
            return ["it takes a column, the lowest value and the highest value; one of the two may be an empty text"];
        }

        List<string> reasons = [.. RuleValues.Missing(table, arguments.Take(1))];
        var bounds = arguments.Skip(1).Select(Bound).ToList();
        reasons.AddRange(Enumerable.Range(1, bounds.Count).Where(index => arguments[index].Length > 0 && bounds[index - 1] is null)
            .Select(index => $"argument {index + 1} is neither a number nor a date such as 2026-01-31"));
        if (arguments.Skip(1).All(bound => bound.Length == 0))
        {
            reasons.Add("it has neither a lowest nor a highest value");
        }

        if (bounds is [{ } lowest, { } highest])
        {
            if (lowest.GetType() != highest.GetType())
            {
                reasons.Add("one of the two values is a number and the other a date");
            }
            else if (Comparer<object>.Default.Compare(lowest, highest) > 0)
            {
                reasons.Add("the lowest value is above the highest");
            }
        }

        return reasons;
    }

    public IReadOnlyList<string> ColumnsOf(IReadOnlyList<string> arguments) => [.. arguments.Take(1)];

    public string? Judge(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> arguments)
    {
        var value = row.GetValueOrDefault(arguments[0]);
        return Compare(value, arguments[1]) < 0 ? $"{arguments[0]} is below the lowest value."
            : arguments.Count > 2 && Compare(value, arguments[2]) > 0 ? $"{arguments[0]} is above the highest value."
            : null;
    }

    public bool Compares(IReadOnlyDictionary<string, object?> row, IReadOnlyList<string> arguments) =>
        row.GetValueOrDefault(arguments[0]) is var value
        && (TransformValues.Trimmed(value) is null || arguments.Skip(1).Any(bound => Compare(value, bound) is not null));

    /// <summary>How the value stands to the bound, or null when there is no bound or the value is not of its type.</summary>
    private static int? Compare(object? value, string bound) => Bound(bound) switch
    {
        decimal number => RuleValues.Compare(value, number),
        DateOnly day when TransformValues.Moment(value) is { } moment => DateOnly.FromDateTime(moment.DateTime).CompareTo(day),
        _ => null,
    };

    /// <summary>The number or the day that an argument states, or null.</summary>
    private static object? Bound(string argument) =>
        RuleValues.Number(argument) is { } number ? number
        : DateOnly.TryParseExact(argument, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day
        : null;
}
