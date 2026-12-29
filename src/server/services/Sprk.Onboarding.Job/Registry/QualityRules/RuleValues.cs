using System.Globalization;
using Sprk.Onboarding.Job.Mapping.Transforms;

namespace Sprk.Onboarding.Job.Registry.QualityRules;

/// <summary>What the quality rules share: the words for a column the table does not have, and how a staged number compares with one of the
/// definition.</summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="TransformValues"/>. Extension: it reads values and compares
/// none. Cost of doing nothing: two rules take one staged number for two values.</remarks>
internal static class RuleValues
{
    /// <summary>The reasons for the <paramref name="columns"/> that <paramref name="table"/> does not have.</summary>
    public static IEnumerable<string> Missing(TableDescriptor table, IEnumerable<string> columns) =>
        columns.Where(column => !table.Holds(column)).Select(column => $"the table has no column '{column}'");

    /// <summary>The number that an argument writes in digits, with a point before decimals, or null.</summary>
    public static decimal? Number(string argument) =>
        decimal.TryParse(argument, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>How a staged number stands to <paramref name="other"/>, or null when the value is no number. Staging gives a decimal without
    /// decimals back as a whole number.</summary>
    public static int? Compare(object? value, decimal other) => value switch
    {
        long number => ((decimal)number).CompareTo(other),
        decimal number => number.CompareTo(other),
        double number => number.CompareTo((double)other),
        _ => null,
    };
}
